using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using static Aitri.Ki.Tests.KiTestData;

namespace Aitri.Ki.Tests
{
    public class AnthropicProviderTests
    {
        internal const string Key = "sk-ant-test-0123456789";

        static CancellationToken Ct => TestContext.Current.CancellationToken;

        internal static KiProviderConfig Config(string baseUrl = "")
            => new() { Id = "claude", Name = "Claude (Anthropic)", Kind = KiProviderKind.Anthropic, BaseUrl = baseUrl };

        internal static MemorySecretStore Secrets(string? key = Key)
        {
            var s = new MemorySecretStore();
            if (key != null) s.Set(KiService.KeyName("claude"), key);
            return s;
        }

        /// <summary>Antwort der Messages-API: Inhaltsblöcke, Stoppgrund, Verbrauch und weitere Felder roh als JSON.</summary>
        internal static string Message(string content, string stopReason = "end_turn", string usage = """{"input_tokens":12,"output_tokens":5}""",
            string model = "claude-opus-5-5", string extra = "")
            => """{"id":"msg_01","type":"message","role":"assistant","model":""" + JsonSerializer.Serialize(model) + ""","content":""" + content
                + ""","stop_reason":""" + JsonSerializer.Serialize(stopReason) + ""","stop_sequence":null,"usage":""" + usage + extra + "}";

        internal static string TextBlocks(string text) => "[" + TextBlock(text) + "]";

        static string TextBlock(string text) => JsonSerializer.Serialize(new { type = "text", text });

        [Fact]
        public async Task Anthropic_Request_HasSchema_Fallbacks_Model_NoThinking()
        {
            var h = new RecordingHandler().Reply(HttpStatusCode.OK, Message(TextBlocks("""{"name":"Rechnung Strom 2025"}""")));
            IKiProvider p = KiProviderFactory.Create(Config(), Secrets(), h);

            KiResult r = await p.SendAsync(Request(new KiText("Stromrechnung vom 3. März 2025")), "claude-opus-5-5", "low", Ct);

            var seen = Assert.Single(h.Requests);
            Assert.Equal(HttpMethod.Post, seen.Method);
            Assert.Equal("https://api.anthropic.com/v1/messages", seen.Uri.GetLeftPart(UriPartial.Path));
            Assert.Contains("server-side-fallback-2026-07-01", seen.Header("anthropic-beta") ?? "", StringComparison.Ordinal);
            Assert.Contains(seen.Headers.Values, v => v.Contains(Key, StringComparison.Ordinal));

            JsonElement body = seen.Json();
            Assert.Equal("claude-opus-5-5", body.GetProperty("model").GetString());
            Assert.Equal(16000, body.GetProperty("max_tokens").GetInt32());
            Assert.Equal("default", body.GetProperty("fallbacks").GetString());
            Assert.False(body.TryGetProperty("thinking", out _));
            Assert.False(body.TryGetProperty("stream", out JsonElement stream) && stream.GetBoolean());

            JsonElement oc = body.GetProperty("output_config");
            Assert.Equal("low", oc.GetProperty("effort").GetString());
            Assert.Equal("json_schema", oc.GetProperty("format").GetProperty("type").GetString());
            Assert.True(JsonElement.DeepEquals(Schema(), oc.GetProperty("format").GetProperty("schema")));

            Assert.Equal("Schlage einen Dateinamen vor.", Text(body.GetProperty("system")));
            // genau eine Nachricht des Benutzers – kein Assistant-Prefill
            JsonElement msg = Assert.Single(body.GetProperty("messages").EnumerateArray());
            Assert.Equal("user", msg.GetProperty("role").GetString());
            Assert.Equal("Stromrechnung vom 3. März 2025", Text(msg.GetProperty("content")));

            Assert.NotNull(r.Json);
            Assert.Equal("Rechnung Strom 2025", r.Json.Value.GetProperty("name").GetString());
            Assert.Null(r.Refusal);
            Assert.Equal("claude-opus-5-5", r.Model);
        }

        [Fact]
        public async Task Anthropic_Image_SentAsBase64Png()
        {
            byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 250];
            var h = new RecordingHandler().Reply(HttpStatusCode.OK, Message(TextBlocks("""{"name":"Scan"}""")));
            IKiProvider p = KiProviderFactory.Create(Config(), Secrets(), h);

            await p.SendAsync(Request(new KiText("Seite 1"), new KiImage(png)), "claude-opus-5-5", "medium", Ct);

            JsonElement content = Assert.Single(h.Requests).Json().GetProperty("messages")[0].GetProperty("content");
            Assert.Equal(2, content.GetArrayLength());
            Assert.Equal("text", content[0].GetProperty("type").GetString());
            Assert.Equal("Seite 1", content[0].GetProperty("text").GetString());
            JsonElement image = content[1];
            Assert.Equal("image", image.GetProperty("type").GetString());
            JsonElement source = image.GetProperty("source");
            Assert.Equal("base64", source.GetProperty("type").GetString());
            Assert.Equal("image/png", source.GetProperty("media_type").GetString());
            Assert.Equal(Convert.ToBase64String(png), source.GetProperty("data").GetString());
            Assert.Equal("medium", Assert.Single(h.Requests).Json().GetProperty("output_config").GetProperty("effort").GetString());
        }

        [Fact]
        public async Task Anthropic_Usage_Mapped()
        {
            var h = new RecordingHandler().Reply(HttpStatusCode.OK, Message(TextBlocks("""{"name":"a"}"""),
                usage: """{"input_tokens":1200,"output_tokens":80,"cache_read_input_tokens":300,"cache_creation_input_tokens":100}"""));
            IKiProvider p = KiProviderFactory.Create(Config(), Secrets(), h);

            KiResult r = await p.SendAsync(Request(new KiText("x")), "claude-opus-5-5", "low", Ct);

            // Cache-Schreibtokens kennt KiUsage nicht: sie zählen als Eingabe, damit ihre Kosten nicht fehlen
            Assert.Equal(new KiUsage(1300, 80, 300), r.Usage);
        }

        [Fact]
        public async Task Anthropic_Usage_WithoutCacheField_Zero()
        {
            var h = new RecordingHandler().Reply(HttpStatusCode.OK, Message(TextBlocks("""{"name":"a"}"""),
                usage: """{"input_tokens":7,"output_tokens":3}"""));
            IKiProvider p = KiProviderFactory.Create(Config(), Secrets(), h);

            KiResult r = await p.SendAsync(Request(new KiText("x")), "claude-opus-5-5", "low", Ct);

            Assert.Equal(new KiUsage(7, 3, 0), r.Usage);
        }

        [Fact]
        public async Task Anthropic_Fallback_AnswerOfFallbackModel()
        {
            // Das angefragte Modell lehnt ab, der Server leitet um: Text vor dem Umleitungsblock gehört zur Ablehnung, das Modell der Antwort ist
            // das der fallback_message-Iteration.
            string content = "[" + TextBlock("""{"name":""") + ","
                + """{"type":"fallback","from":{"model":"claude-opus-5-5"},"to":{"model":"claude-sonnet-5-5"},"trigger":{"type":"refusal","category":"cyber"}}"""
                + "," + TextBlock("""{"name":"Bericht"}""") + "]";
            string usage = """
                {"input_tokens":500,"output_tokens":40,"iterations":[
                  {"type":"message","input_tokens":250,"output_tokens":5},
                  {"type":"fallback_message","model":"claude-sonnet-5-5","input_tokens":250,"output_tokens":35}]}
                """;
            var h = new RecordingHandler().Reply(HttpStatusCode.OK, Message(content, usage: usage));
            IKiProvider p = KiProviderFactory.Create(Config(), Secrets(), h);

            KiResult r = await p.SendAsync(Request(new KiText("x")), "claude-opus-5-5", "low", Ct);

            Assert.NotNull(r.Json);
            Assert.Equal("Bericht", r.Json.Value.GetProperty("name").GetString());
            Assert.Equal("claude-sonnet-5-5", r.Model);
            Assert.Equal(new KiUsage(500, 40, 0), r.Usage);
        }

        [Fact]
        public async Task Anthropic_Refusal_Mapped()
        {
            var h = new RecordingHandler().Reply(HttpStatusCode.OK, Message("[]", stopReason: "refusal",
                usage: """{"input_tokens":50,"output_tokens":0}""",
                extra: ""","stop_details":{"type":"refusal","category":"cyber","explanation":"policy"}"""));
            IKiProvider p = KiProviderFactory.Create(Config(), Secrets(), h);

            KiResult r = await p.SendAsync(Request(new KiText("x")), "claude-opus-5-5", "low", Ct);

            Assert.Null(r.Json);
            Assert.Equal("Die KI hat die Anfrage abgelehnt (Kategorie: cyber).", r.Refusal);
            Assert.Equal(new KiUsage(50, 0, 0), r.Usage);
            Assert.Equal("claude-opus-5-5", r.Model);
        }

        [Fact]
        public async Task Anthropic_Refusal_WithoutCategory()
        {
            var h = new RecordingHandler().Reply(HttpStatusCode.OK, Message("[]", stopReason: "refusal",
                extra: ""","stop_details":{"type":"refusal","category":null,"explanation":null}"""));
            IKiProvider p = KiProviderFactory.Create(Config(), Secrets(), h);

            KiResult r = await p.SendAsync(Request(new KiText("x")), "claude-opus-5-5", "low", Ct);

            Assert.Null(r.Json);
            Assert.Equal("Die KI hat die Anfrage abgelehnt.", r.Refusal);
        }

        [Fact]
        public async Task Anthropic_InvalidJson_ResultJsonNull()
        {
            var h = new RecordingHandler().Reply(HttpStatusCode.OK, Message(TextBlocks("""{"name":"abgeschnitt"""), stopReason: "max_tokens"));
            IKiProvider p = KiProviderFactory.Create(Config(), Secrets(), h);

            KiResult r = await p.SendAsync(Request(new KiText("x")), "claude-opus-5-5", "low", Ct);

            Assert.Null(r.Json);
            Assert.Equal("Die KI hat keine gültige Antwort im verlangten Format geliefert.", r.Refusal);
            Assert.Equal(new KiUsage(12, 5, 0), r.Usage);
        }

        [Fact]
        public async Task Anthropic_UnreadableAnswer_FriendlyMessage()
        {
            // keine API-Antwort (Proxy-Seite) bzw. Pflichtfeld fehlt: verständliche Meldung statt SDK-/JSON-Fehlertext
            var h = new RecordingHandler().Reply(HttpStatusCode.OK, "<html>Gateway</html>")
                .Reply(HttpStatusCode.OK, """{"id":"m","type":"message","role":"assistant","model":"claude-opus-5-5","content":[],"stop_reason":"end_turn"}""");
            IKiProvider p = KiProviderFactory.Create(Config(), Secrets(), h);

            for (int i = 0; i < 2; i++)
            {
                var e = await Assert.ThrowsAsync<HttpRequestException>(() => p.SendAsync(Request(new KiText("x")), "claude-opus-5-5", "low", Ct));
                Assert.Equal("Die Antwort von Claude (Anthropic) ließ sich nicht lesen.", e.Message);
            }
        }

        [Fact]
        public async Task Anthropic_NoKey_NotConfigured()
        {
            var h = new RecordingHandler();
            IKiProvider p = KiProviderFactory.Create(Config(), Secrets(null), h);

            var e = await Assert.ThrowsAsync<KiBlockedException>(() => p.SendAsync(Request(new KiText("x")), "claude-opus-5-5", "low", Ct));

            Assert.Equal(KiGateResult.NotConfigured, e.Result);
            Assert.Equal("Für Claude (Anthropic) ist kein Schlüssel gespeichert.", await p.TestAsync("claude-opus-5-5", Ct));
            Assert.Empty(h.Requests);
        }

        [Fact]
        public async Task Anthropic_BaseUrlFromConfig_Used()
        {
            var h = new RecordingHandler().Reply(HttpStatusCode.OK, Message(TextBlocks("""{"name":"a"}""")));
            IKiProvider p = KiProviderFactory.Create(Config("https://gateway.example.test/"), Secrets(), h);

            await p.SendAsync(Request(new KiText("x")), "claude-opus-5-5", "low", Ct);

            Assert.Equal("https://gateway.example.test/v1/messages", Assert.Single(h.Requests).Uri.GetLeftPart(UriPartial.Path));
        }

        [Fact]
        public async Task Anthropic_InvalidBaseUrl_FriendlyMessage_NothingSent()
        {
            var h = new RecordingHandler();
            IKiProvider p = KiProviderFactory.Create(Config("ftp://gateway.example.test"), Secrets(), h);

            var e = await Assert.ThrowsAsync<HttpRequestException>(() => p.SendAsync(Request(new KiText("x")), "claude-opus-5-5", "low", Ct));

            Assert.Equal("Die Adresse von Claude (Anthropic) ist ungültig: „ftp://gateway.example.test“ – bitte in den KI-Einstellungen prüfen.", e.Message);
            Assert.Empty(h.Requests);
        }

        [Fact]
        public async Task Anthropic_Test_OnlyObjectWithBooleanOk_Passes()
        {
            const string invalid = "Die KI hat keine gültige Antwort im verlangten Format geliefert.";
            var h = new RecordingHandler()
                .Reply(HttpStatusCode.OK, Message(TextBlocks("""{"name":"x"}""")))
                .Reply(HttpStatusCode.OK, Message(TextBlocks("""{"ok":"ja"}""")))
                .Reply(HttpStatusCode.OK, Message(TextBlocks("""[true]""")))
                .Reply(HttpStatusCode.OK, Message(TextBlocks("""{"ok":false}""")));
            IKiProvider p = KiProviderFactory.Create(Config(), Secrets(), h);

            Assert.Equal(invalid, await p.TestAsync("claude-opus-5-5", Ct));
            Assert.Equal(invalid, await p.TestAsync("claude-opus-5-5", Ct));
            Assert.Equal(invalid, await p.TestAsync("claude-opus-5-5", Ct));
            Assert.Null(await p.TestAsync("claude-opus-5-5", Ct));   // nach Schema geantwortet – die Verbindung steht
        }

        [Fact]
        public async Task Anthropic_Timeout_TotalLimit_FriendlyMessage()
        {
            // die Gesamtwartezeit gilt über alle Wiederholungen des SDK hinweg (hier verkürzt)
            var h = new HangingHandler();
            IKiProvider p = new AnthropicProvider(Config(), Secrets(), h, TimeSpan.FromMilliseconds(300));
            var sw = System.Diagnostics.Stopwatch.StartNew();

            var e = await Assert.ThrowsAsync<HttpRequestException>(() => p.SendAsync(Request(new KiText("x")), "claude-opus-5-5", "low", Ct));

            Assert.Equal("Claude (Anthropic) hat nicht rechtzeitig geantwortet.", e.Message);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), sw.Elapsed.ToString());
            Assert.True(h.Attempts >= 1);
        }

        [Fact]
        public async Task Anthropic_401_FriendlyMessage()
        {
            const string error = """{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}""";
            var h = new RecordingHandler().Reply(HttpStatusCode.Unauthorized, error).Reply(HttpStatusCode.Unauthorized, error);
            IKiProvider p = KiProviderFactory.Create(Config(), Secrets(), h);

            var e = await Assert.ThrowsAsync<HttpRequestException>(() => p.SendAsync(Request(new KiText("x")), "claude-opus-5-5", "low", Ct));

            const string expected = "Der Schlüssel für Claude (Anthropic) wurde abgelehnt – bitte in den KI-Einstellungen prüfen.";
            Assert.Equal(expected, e.Message);
            Assert.Equal(HttpStatusCode.Unauthorized, e.StatusCode);
            Assert.DoesNotContain(Key, e.Message, StringComparison.Ordinal);
            Assert.Single(h.Requests);   // ein abgelehnter Schlüssel wird nicht wiederholt
            Assert.Equal(expected, await p.TestAsync("claude-opus-5-5", Ct));
        }

        [Fact]
        public async Task Anthropic_Test_SmallestRequest_OkSchema()
        {
            var h = new RecordingHandler().Reply(HttpStatusCode.OK, Message(TextBlocks("""{"ok":true}""")));
            IKiProvider p = KiProviderFactory.Create(Config(), Secrets(), h);

            Assert.Null(await p.TestAsync("claude-haiku-5-5", Ct));

            JsonElement body = Assert.Single(h.Requests).Json();
            Assert.Equal("claude-haiku-5-5", body.GetProperty("model").GetString());
            JsonElement schema = body.GetProperty("output_config").GetProperty("format").GetProperty("schema");
            Assert.Equal("boolean", schema.GetProperty("properties").GetProperty("ok").GetProperty("type").GetString());
            Assert.Equal(new[] { "ok" }, schema.GetProperty("properties").EnumerateObject().Select(x => x.Name));
        }
    }
}
