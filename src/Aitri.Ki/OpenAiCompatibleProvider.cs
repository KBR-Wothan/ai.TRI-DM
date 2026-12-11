using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// OpenAI-kompatible Dienste (OpenAI selbst, aber auch lokale wie Ollama <c>http://localhost:11434/v1</c> oder LM Studio) über
    /// <c>POST {BaseUrl}/chat/completions</c>: Systemtext als <c>system</c>-Nachricht, Bilder als <c>data:image/png;base64,…</c>-URL,
    /// strukturierte Antwort über <c>response_format: json_schema</c> (strict). Der Schlüssel geht nur mit, wenn einer gespeichert ist.
    /// Den Aufwand schickt dieser Weg nicht mit (viele kompatible Dienste und Modelle lehnen <c>reasoning_effort</c> ab).
    /// HTTP-, Netz- und Zeitfehler kommen als <see cref="HttpRequestException"/> mit übersetzter Meldung.
    /// </summary>
    sealed class OpenAiCompatibleProvider : IKiProvider
    {
        static readonly Lazy<HttpClient> SharedHttp = new(() => KiProviderSupport.CreateHttp(null));

        readonly KiProviderConfig _config;
        readonly ISecretStore _secrets;
        readonly HttpClient _http;
        readonly TimeSpan _timeout;

        public OpenAiCompatibleProvider(KiProviderConfig c, ISecretStore secrets, HttpMessageHandler? handler, TimeSpan? timeout = null)
        {
            _config = c;
            _secrets = secrets;
            _timeout = timeout ?? KiProviderSupport.RequestTimeout;
            _http = handler == null ? SharedHttp.Value : KiProviderSupport.CreateHttp(handler);
        }

        public async Task<KiResult> SendAsync(KiRequest r, string model, string effort, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(r);
            Uri url = Endpoint();
            string? key = Key();

            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(Body(r, model).ToJsonString(), Encoding.UTF8, @"application/json"),
            };
            if (!string.IsNullOrEmpty(key)) req.Headers.Authorization = new AuthenticationHeaderValue(@"Bearer", key);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_timeout);
            HttpStatusCode status;
            string text;
            try
            {
                using HttpResponseMessage res = await _http.SendAsync(req, timeout.Token).ConfigureAwait(false);
                status = res.StatusCode;
                text = await res.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
            {
                throw KiProviderSupport.TimeoutError(_config, e);
            }
            catch (HttpRequestException e)
            {
                throw KiProviderSupport.ConnectionError(_config, e);
            }
            if ((int)status is < 200 or > 299) throw KiProviderSupport.StatusError(_config, model, status, ErrorDetail(text), null);
            return Map(text, model);
        }

        /// <summary>Ein nicht lokaler Anbieter (<see cref="KiProviderConfig.StaysLocal"/>, nie IsLocal allein) ohne Schlüssel sendet nichts, sondern meldet, dass keiner gespeichert ist.</summary>
        public Task<string?> TestAsync(string model, CancellationToken ct, Action<string, KiUsage>? answered = null)
            => !_config.StaysLocal() && string.IsNullOrEmpty(Key())
                ? Task.FromResult<string?>(KiProviderSupport.NoKey(_config))
                : KiProviderSupport.TestAsync(this, model, ct, answered);

        string? Key() => _secrets.Get(KiService.KeyName(_config.Id))?.Trim();

        Uri Endpoint()
            => KiProviderSupport.HttpUrl(_config.BaseUrl) is { } baseUrl ? new Uri(baseUrl + @"/chat/completions") : throw KiProviderSupport.InvalidAddress(_config);

        static JsonObject Body(KiRequest r, string model)
        {
            var content = new JsonArray();
            foreach (KiPart part in r.Parts)
            {
                switch (part)
                {
                    case KiText t:
                        content.Add(new JsonObject { [@"type"] = @"text", [@"text"] = t.Text });
                        break;
                    case KiImage i:
                        content.Add(new JsonObject
                        {
                            [@"type"] = @"image_url",
                            [@"image_url"] = new JsonObject { [@"url"] = @"data:image/png;base64," + Convert.ToBase64String(i.Png) },
                        });
                        break;
                }
            }

            var messages = new JsonArray();
            if (!string.IsNullOrEmpty(r.System)) messages.Add(new JsonObject { [@"role"] = @"system", [@"content"] = r.System });
            messages.Add(new JsonObject { [@"role"] = @"user", [@"content"] = content });

            return new JsonObject
            {
                [@"model"] = model,
                [@"messages"] = messages,
                [@"response_format"] = new JsonObject
                {
                    [@"type"] = @"json_schema",
                    [@"json_schema"] = new JsonObject
                    {
                        // Name: nur Buchstaben, Ziffern, _ und - (Vorgabe der API)
                        [@"name"] = r.Feature.ToString(),
                        [@"schema"] = JsonNode.Parse(r.Schema.GetRawText()),
                        [@"strict"] = true,
                    },
                },
            };
        }

        /// <summary>
        /// Antwort → <see cref="KiResult"/>: Text der ersten Wahl als JSON, Verbrauch aus <c>usage</c> (<c>prompt_tokens</c> enthält die
        /// Cache-Treffer, <see cref="KiUsage.InputTokens"/> zählt ohne sie), Modell der Antwort. Ist der Text des Modells kein gültiges JSON →
        /// Json = null mit Meldung. Ist schon die Antwort keine Chat-Antwort (Webseite unter falscher Adresse …) → <see cref="HttpRequestException"/>.
        /// </summary>
        KiResult Map(string text, string requested)
        {
            JsonElement choice = default, message = default;
            if (!(KiProviderSupport.ParseJson(text) is { ValueKind: JsonValueKind.Object } root
                && root.TryGetProperty(@"choices", out JsonElement choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0
                && (choice = choices[0]).ValueKind == JsonValueKind.Object
                && choice.TryGetProperty(@"message", out message) && message.ValueKind == JsonValueKind.Object))
                throw KiProviderSupport.UnreadableError(_config, null);

            long prompt = 0, completion = 0, cached = 0;
            if (root.TryGetProperty(@"usage", out JsonElement u) && u.ValueKind == JsonValueKind.Object)
            {
                prompt = Number(u, @"prompt_tokens");
                completion = Number(u, @"completion_tokens");
                if (u.TryGetProperty(@"prompt_tokens_details", out JsonElement d) && d.ValueKind == JsonValueKind.Object) cached = Number(d, @"cached_tokens");
            }
            cached = Math.Clamp(cached, 0, prompt);
            var usage = new KiUsage(prompt - cached, completion, cached);

            string answered = root.TryGetProperty(@"model", out JsonElement m) && m.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(m.GetString())
                ? m.GetString()! : requested;

            bool refused = (message.TryGetProperty(@"refusal", out JsonElement refusal) && refusal.ValueKind == JsonValueKind.String)
                || (choice.TryGetProperty(@"finish_reason", out JsonElement finish) && finish.ValueKind == JsonValueKind.String && finish.GetString() == @"content_filter");
            if (refused) return new KiResult(null, usage, answered, KiProviderSupport.Refused(null));

            JsonElement? json = message.TryGetProperty(@"content", out JsonElement c) && c.ValueKind == JsonValueKind.String
                ? KiProviderSupport.ParseJson(c.GetString()) : null;
            return new KiResult(json, usage, answered, json == null ? KiProviderSupport.InvalidAnswer() : null);
        }

        static long Number(JsonElement o, string name)
            => o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) && n > 0 ? n : 0;

        /// <summary>Fehlermeldung des Servers aus <c>{"error": {"message": …}}</c> oder <c>{"error": "…"}</c> (Ollama) – sonst null.</summary>
        static string? ErrorDetail(string text)
        {
            if (KiProviderSupport.ParseJson(text) is not { ValueKind: JsonValueKind.Object } root || !root.TryGetProperty(@"error", out JsonElement e)) return null;
            if (e.ValueKind == JsonValueKind.String) return e.GetString();
            return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(@"message", out JsonElement m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
        }
    }
}
