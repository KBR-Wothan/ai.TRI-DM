using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Anthropic;
using Anthropic.Core;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using AnthropicBeta = Anthropic.Models.Beta.AnthropicBeta;

namespace Aitri
{
    /// <summary>
    /// Claude über das offizielle SDK (Beta-Messages-Endpunkt, nicht streamend): strukturierte Antwort nach dem JSON-Schema der Anfrage,
    /// serverseitige Umleitung bei Ablehnung (<c>fallbacks: "default"</c>), ohne <c>thinking</c> (adaptiv) und ohne Assistant-Prefill.
    /// Der Schlüssel wird bei jeder Anfrage aus dem <see cref="ISecretStore"/> gelesen; fehlt er → <see cref="KiBlockedException"/> (NotConfigured).
    /// SDK-Fehler (Anmeldung, Ratenlimit, Störung, Netz, Zeitüberschreitung) kommen als <see cref="HttpRequestException"/> mit übersetzter Meldung.
    /// Ziel, Anmeldung und Telemetrie sind ausdrücklich gesetzt, damit keine Umgebungsvariable des SDK (<c>ANTHROPIC_BASE_URL</c>,
    /// <c>ANTHROPIC_API_KEY</c>/<c>_AUTH_TOKEN</c>, Profile, <c>ANTHROPIC_OPEN_TELEMETRY*</c>) die Anfrage still umleitet oder mitschreibt.
    /// </summary>
    sealed class AnthropicProvider : IKiProvider
    {
        const int MaxTokens = 16000;
        const string Refusal = @"refusal";
        /// <summary>Ziel ohne eingetragene Adresse – nie aus der Umgebung.</summary>
        const string DefaultBaseUrl = @"https://api.anthropic.com";

        /// <summary>Ein Verbindungs-Pool für alle Anfragen ohne nachgebauten HTTP-Weg (der SDK-Client selbst wird je Anfrage gebaut).</summary>
        static readonly Lazy<HttpClient> SharedHttp = new(() => KiProviderSupport.CreateHttp(null));

        readonly KiProviderConfig _config;
        readonly ISecretStore _secrets;
        readonly HttpClient _http;
        readonly TimeSpan _timeout;

        public AnthropicProvider(KiProviderConfig c, ISecretStore secrets, HttpMessageHandler? handler, TimeSpan? timeout = null)
        {
            _config = c;
            _secrets = secrets;
            _timeout = timeout ?? KiProviderSupport.RequestTimeout;
            _http = handler == null ? SharedHttp.Value : KiProviderSupport.CreateHttp(handler);
        }

        public async Task<KiResult> SendAsync(KiRequest r, string model, string effort, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(r);
            string? key = Key();
            if (string.IsNullOrEmpty(key)) throw new KiBlockedException(KiGateResult.NotConfigured);
            string baseUrl = string.IsNullOrWhiteSpace(_config.BaseUrl) ? DefaultBaseUrl
                : KiProviderSupport.HttpUrl(_config.BaseUrl) ?? throw KiProviderSupport.InvalidAddress(_config);

            // Schlüssel ausdrücklich gesetzt: das SDK liest dann weder ANTHROPIC_API_KEY/_AUTH_TOKEN noch Profile oder Föderation; Adresse
            // ausdrücklich: ANTHROPIC_BASE_URL zählt nicht; OpenTelemetry = false: keine Spans, die ANTHROPIC_OPEN_TELEMETRY*-Variablen zählen
            // nicht. Der Client wird bewusst nicht freigegeben: Dispose gäbe den gemeinsamen HttpClient mit frei (DisposeHttpResources).
            var client = new AnthropicClient
            {
                ApiKey = key,
                BaseUrl = baseUrl,
                HttpClient = _http,
                Timeout = _timeout,
                OpenTelemetry = false,
            };
            // Gesamtwartezeit über alle Wiederholungen des SDK hinweg (Timeout gilt nur je Versuch)
            using var total = CancellationTokenSource.CreateLinkedTokenSource(ct);
            total.CancelAfter(_timeout);
            try
            {
                BetaMessage m = await client.Beta.Messages.Create(Build(r, model, effort), total.Token).ConfigureAwait(false);
                // das SDK liest die Felder erst beim Zugriff: auch Map kann an einer kaputten Antwort scheitern
                return Map(m, model);
            }
            catch (Exception e) when (Translate(e, model, ct) is { } friendly)
            {
                throw friendly;
            }
        }

        /// <summary>Ohne Schlüssel wird nichts gesendet, sondern gemeldet, dass keiner gespeichert ist.</summary>
        public Task<string?> TestAsync(string model, CancellationToken ct, Action<string, KiUsage>? answered = null)
            => string.IsNullOrEmpty(Key()) ? Task.FromResult<string?>(KiProviderSupport.NoKey(_config)) : KiProviderSupport.TestAsync(this, model, ct, answered);

        string? Key() => _secrets.Get(KiService.KeyName(_config.Id))?.Trim();

        static MessageCreateParams Build(KiRequest r, string model, string effort)
        {
            var content = new List<BetaContentBlockParam>();
            foreach (KiPart part in r.Parts)
            {
                switch (part)
                {
                    case KiText t:
                        content.Add(new BetaTextBlockParam { Text = t.Text });
                        break;
                    case KiImage i:
                        content.Add(new BetaImageBlockParam
                        {
                            Source = new BetaBase64ImageSource { Data = Convert.ToBase64String(i.Png), MediaType = MediaType.ImagePng },
                        });
                        break;
                }
            }

            var output = new BetaOutputConfig
            {
                Format = new BetaJsonOutputFormat { Schema = r.Schema.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone()) },
                Effort = string.IsNullOrWhiteSpace(effort) ? null : (ApiEnum<string, Effort>)effort,
            };

            var p = new MessageCreateParams
            {
                Model = model,
                MaxTokens = MaxTokens,
                Messages = [new BetaUserMessageParam { Content = content }],
                Betas = [AnthropicBeta.ServerSideFallback2026_07_01],   // server-side-fallback-2026-07-01
                Fallbacks = new Default(),
                OutputConfig = output,
                System = string.IsNullOrEmpty(r.System) ? null : (MessageCreateParamsSystem)r.System,
            };
            return p;
        }

        /// <summary>
        /// Antwort → <see cref="KiResult"/>. Leitet der Server um, gilt nur der Text nach dem letzten Umleitungsblock, und das Modell der Antwort
        /// ist das der <c>fallback_message</c>-Iteration.
        /// </summary>
        static KiResult Map(BetaMessage m, string requested)
        {
            BetaUsage? u = m.Usage;
            // KiUsage kennt keine Cache-Schreibtokens: sie zählen als Eingabe, damit ihre Kosten nicht fehlen
            var usage = new KiUsage((u?.InputTokens ?? 0) + (u?.CacheCreationInputTokens ?? 0), u?.OutputTokens ?? 0, u?.CacheReadInputTokens ?? 0);

            string answered = string.IsNullOrEmpty(m.Model) ? requested : m.Model;
            foreach (BetaUsageIteration it in u?.Iterations ?? [])
            {
                if (it.TryPickBetaFallbackMessageIterationUsage(out BetaFallbackMessageIterationUsage? f) && !string.IsNullOrEmpty(f.Model))
                    answered = f.Model;
            }

            if (m.StopReason == Refusal)
                return new KiResult(null, usage, answered, KiProviderSupport.Refused(m.StopDetails?.Category));

            var text = new StringBuilder();
            foreach (BetaContentBlock b in m.Content)
            {
                if (b.TryPickFallback(out _)) text.Clear();
                else if (b.TryPickText(out BetaTextBlock? t)) text.Append(t.Text);
            }
            JsonElement? json = KiProviderSupport.ParseJson(text.ToString());
            return new KiResult(json, usage, answered, json == null ? KiProviderSupport.InvalidAnswer() : null);
        }

        /// <summary>SDK-Fehler → <see cref="HttpRequestException"/> mit übersetzter Meldung; null = unverändert weiterreichen (Abbruch durch den Aufrufer).</summary>
        Exception? Translate(Exception e, string model, CancellationToken ct)
        {
            if (ct.IsCancellationRequested && e is OperationCanceledException) return null;
            return e switch
            {
                AnthropicApiException api => KiProviderSupport.StatusError(_config, model, api.StatusCode, api.Message, e),
                AnthropicIOException or HttpRequestException => KiProviderSupport.ConnectionError(_config, e),
                AnthropicInvalidDataException or JsonException => KiProviderSupport.UnreadableError(_config, e),
                OperationCanceledException => KiProviderSupport.TimeoutError(_config, e),
                _ => null,
            };
        }
    }
}
