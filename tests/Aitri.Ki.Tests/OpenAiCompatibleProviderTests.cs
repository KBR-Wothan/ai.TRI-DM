using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using static Aitri.Ki.Tests.KiTestData;

namespace Aitri.Ki.Tests
{
    public class OpenAiCompatibleProviderTests
    {
        const string Key = "sk-oa-test-0123456789";

        static CancellationToken Ct => TestContext.Current.CancellationToken;

        static KiProviderConfig Config(string baseUrl = "http://localhost:11434/v1/", bool local = true)
            => new() { Id = "ollama", Name = "Ollama", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = baseUrl, IsLocal = local, DefaultModel = "llama3" };

        static MemorySecretStore Secrets(string? key)
        {
            var s = new MemorySecretStore();
            if (key != null) s.Set(KiService.KeyName("ollama"), key);
            return s;
        }

        /// <summary>Antwort von chat/completions mit diesem Text der Nachricht und diesem Verbrauch (roh als JSON).</summary>
        static string Completion(string content, string usage = """{"prompt_tokens":10,"completion_tokens":5,"total_tokens":15}""", string model = "llama3")
            => """{"id":"chatcmpl-1","object":"chat.completion","created":1,"model":""" + JsonSerializer.Serialize(model)
                + ""","choices":[{"index":0,"message":{"role":"assistant","content":""" + JsonSerializer.Serialize(content)
                + """},"finish_reason":"stop"}],"usage":""" + usage + "}";

        [Fact]
        public async Task OpenAi_Request_ResponseFormatJsonSchema_ImageDataUrl()
        {
            byte[] png = [0x89, 0x50, 0x4E, 0x47, 9, 8, 7];
            var h = new RecordingHandler().Reply(HttpStatusCode.OK, Completion("""{"name":"Kontoauszug"}"""));
            IKiProvider p = KiProviderFactory.Create(Config(), Secrets(Key), h);

            KiResult r = await p.SendAsync(Request(new KiText("Seite 1"), new KiImage(png)), "llama3", "low", Ct);

            var seen = Assert.Single(h.Requests);
            Assert.Equal(HttpMethod.Post, seen.Method);
            Assert.Equal("http://localhost:11434/v1/chat/completions", seen.Uri.ToString());
            Assert.Equal("Bearer " + Key, seen.Header("Authorization"));

            JsonElement body = seen.Json();
            Assert.Equal("llama3", body.GetProperty("model").GetString());
            JsonElement messages = body.GetProperty("messages");
            Assert.Equal(2, messages.GetArrayLength());
            Assert.Equal("system", messages[0].GetProperty("role").GetString());
            Assert.Equal("Schlage einen Dateinamen vor.", Text(messages[0].GetProperty("content")));
            Assert.Equal("user", messages[1].GetProperty("role").GetString());
            JsonElement content = messages[1].GetProperty("content");
            Assert.Equal(2, content.GetArrayLength());
            Assert.Equal("text", content[0].GetProperty("type").GetString());
            Assert.Equal("Seite 1", content[0].GetProperty("text").GetString());
            Assert.Equal("image_url", content[1].GetProperty("type").GetString());
            Assert.Equal("data:image/png;base64," + Convert.ToBase64String(png), content[1].GetProperty("image_url").GetProperty("url").GetString());

            JsonElement format = body.GetProperty("response_format");
            Assert.Equal("json_schema", format.GetProperty("type").GetString());
            JsonElement js = format.GetProperty("json_schema");
            Assert.Matches(new Regex("^[a-zA-Z0-9_-]{1,64}$"), js.GetProperty("name").GetString()!);
            Assert.True(js.GetProperty("strict").GetBoolean());
            Assert.True(JsonElement.DeepEquals(Schema(), js.GetProperty("schema")));

            Assert.NotNull(r.Json);
            Assert.Equal("Kontoauszug", r.Json.Value.GetProperty("name").GetString());
            Assert.Null(r.Refusal);
            Assert.Equal("llama3", r.Model);
        }

        [Fact]
        public async Task OpenAi_NoKey_NoAuthHeader()
        {
            var h = new RecordingHandler().Reply(HttpStatusCode.OK, Completion("""{"name":"a"}"""));
            IKiProvider p = KiProviderFactory.Create(Config("http://localhost:1234/v1"), Secrets(null), h);

            KiResult r = await p.SendAsync(Request(new KiText("x")), "qwen3", "low", Ct);

            var seen = Assert.Single(h.Requests);
            Assert.Equal("http://localhost:1234/v1/chat/completions", seen.Uri.ToString());
            Assert.Null(seen.Header("Authorization"));
            Assert.NotNull(r.Json);
        }

        [Fact]
        public async Task OpenAi_InvalidJson_ResultJsonNull()
        {
            var h = new RecordingHandler().Reply(HttpStatusCode.OK, Completion("Der Name wäre: Kontoauszug März"));
            IKiProvider p = KiProviderFactory.Create(Config(), Secrets(null), h);

            KiResult r = await p.SendAsync(Request(new KiText("x")), "llama3", "low", Ct);

            Assert.Null(r.Json);
            Assert.Equal("Die KI hat keine gültige Antwort im verlangten Format geliefert.", r.Refusal);
            Assert.Equal(new KiUsage(10, 5, 0), r.Usage);
            Assert.Equal("llama3", r.Model);
        }

        [Fact]
        public async Task OpenAi_NotAnApiAnswer_FriendlyMessage()
        {
            // z. B. falsche Adresse, die eine Webseite liefert: keine KI-Antwort, sondern ein Fehler mit verständlicher Meldung
            var h = new RecordingHandler().Reply(HttpStatusCode.OK, "<html>Startseite</html>").Reply(HttpStatusCode.OK, """{"object":"list","data":[]}""");
            IKiProvider p = KiProviderFactory.Create(Config(), Secrets(null), h);

            for (int i = 0; i < 2; i++)
            {
                var e = await Assert.ThrowsAsync<HttpRequestException>(() => p.SendAsync(Request(new KiText("x")), "llama3", "low", Ct));
                Assert.Equal("Die Antwort von Ollama ließ sich nicht lesen.", e.Message);
            }
        }

        [Fact]
        public async Task OpenAi_Usage_Mapped()
        {
            // prompt_tokens enthält die Cache-Treffer; KiUsage.InputTokens zählt ohne sie
            var h = new RecordingHandler().Reply(HttpStatusCode.OK, Completion("""{"name":"a"}""",
                usage: """{"prompt_tokens":1000,"completion_tokens":200,"total_tokens":1200,"prompt_tokens_details":{"cached_tokens":400}}""",
                model: "gpt-5-mini-2026-08-01"));
            IKiProvider p = KiProviderFactory.Create(Config("https://api.example.com/v1", local: false), Secrets(Key), h);

            KiResult r = await p.SendAsync(Request(new KiText("x")), "gpt-5-mini", "low", Ct);

            Assert.Equal(new KiUsage(600, 200, 400), r.Usage);
            Assert.Equal("gpt-5-mini-2026-08-01", r.Model);
        }

        [Fact]
        public async Task OpenAi_401_FriendlyMessage()
        {
            const string error = """{"error":{"message":"Incorrect API key provided","type":"invalid_request_error","code":"invalid_api_key"}}""";
            var h = new RecordingHandler().Reply(HttpStatusCode.Unauthorized, error).Reply(HttpStatusCode.Unauthorized, error);
            IKiProvider p = KiProviderFactory.Create(Config("https://api.example.com/v1", local: false), Secrets(Key), h);

            var e = await Assert.ThrowsAsync<HttpRequestException>(() => p.SendAsync(Request(new KiText("x")), "gpt-5-mini", "low", Ct));

            const string expected = "Der Schlüssel für Ollama wurde abgelehnt – bitte in den KI-Einstellungen prüfen.";
            Assert.Equal(expected, e.Message);
            Assert.Equal(HttpStatusCode.Unauthorized, e.StatusCode);
            Assert.DoesNotContain(Key, e.Message, StringComparison.Ordinal);
            Assert.Equal(expected, await p.TestAsync("gpt-5-mini", Ct));
        }

        [Fact]
        public async Task OpenAi_NotLocal_NoKey_TestSendsNothing()
        {
            var h = new RecordingHandler();
            IKiProvider p = KiProviderFactory.Create(Config("https://api.example.com/v1", local: false), Secrets(null), h);

            Assert.Equal("Für Ollama ist kein Schlüssel gespeichert.",
                await p.TestAsync("gpt-5-mini", Ct, (_, _) => throw new InvalidOperationException("ohne Anfrage kein Verbrauch")));
            Assert.Empty(h.Requests);
        }

        /// <summary>
        /// „Lokal“ zählt nur mit lokaler Adresse (<see cref="KiProviderConfig.StaysLocal"/>): ein von Hand als lokal markierter entfernter
        /// Dienst braucht für die Probe einen Schlüssel, und die Verbindungsmeldung behandelt ihn wie jeden entfernten Dienst.
        /// </summary>
        [Fact]
        public async Task OpenAi_MarkedLocalButRemote_NoKey_TestSendsNothing()
        {
            var h = new RecordingHandler();
            KiProviderConfig fake = Config("https://api.example.com/v1", local: true);
            IKiProvider p = KiProviderFactory.Create(fake, Secrets(null), h);

            Assert.Equal("Für Ollama ist kein Schlüssel gespeichert.",
                await p.TestAsync("gpt-5-mini", Ct, (_, _) => throw new InvalidOperationException("ohne Anfrage kein Verbrauch")));
            Assert.Empty(h.Requests);

            Assert.Equal("Keine Verbindung zu Ollama – bitte die Netzverbindung prüfen.", KiProviderSupport.ConnectionError(fake, null).Message);
            Assert.Equal("Keine Verbindung zu Ollama – läuft der Dienst unter http://localhost:11434/v1/?", KiProviderSupport.ConnectionError(Config(), null).Message);
        }

        [Fact]
        public async Task OpenAi_Timeout_TotalLimit_FriendlyMessage()
        {
            var h = new HangingHandler();
            IKiProvider p = new OpenAiCompatibleProvider(Config(), Secrets(null), h, TimeSpan.FromMilliseconds(300));

            var e = await Assert.ThrowsAsync<HttpRequestException>(() => p.SendAsync(Request(new KiText("x")), "llama3", "low", Ct));

            Assert.Equal("Ollama hat nicht rechtzeitig geantwortet.", e.Message);
            Assert.Equal(1, h.Attempts);
        }

        [Fact]
        public async Task OpenAi_Test_SmallestRequest_OkSchema()
        {
            var h = new RecordingHandler().Reply(HttpStatusCode.OK, Completion("""{"ok":true}"""));
            IKiProvider p = KiProviderFactory.Create(Config(), Secrets(null), h);

            // der Verbrauch der Probeanfrage kommt beim Aufrufer an (zum Buchen), mit dem Modell, das geantwortet hat
            (string Model, KiUsage Usage)? used = null;
            Assert.Null(await p.TestAsync("llama3", Ct, (m, u) => used = (m, u)));
            Assert.Equal(("llama3", new KiUsage(10, 5, 0)), used);

            JsonElement schema = Assert.Single(h.Requests).Json().GetProperty("response_format").GetProperty("json_schema").GetProperty("schema");
            Assert.Equal("boolean", schema.GetProperty("properties").GetProperty("ok").GetProperty("type").GetString());
        }
    }
}
