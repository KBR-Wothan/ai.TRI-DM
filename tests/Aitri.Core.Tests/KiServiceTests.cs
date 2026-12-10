using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Aitri.Testing;
using Xunit;

namespace Aitri.Core.Tests
{
    [Collection(LanguageCollection.Name)]
    public class KiServiceTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "aitri-test-" + Guid.NewGuid().ToString("N"));
        readonly MemorySecretStore _secrets = new();
        readonly FakeKiProvider _fake = new();

        public KiServiceTests() => Directory.CreateDirectory(_dir);

        public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

        static KiSettings Settings() => new()
        {
            Providers =
            {
                new KiProviderConfig { Id = "claude", Name = "Claude (Anthropic)", Kind = KiProviderKind.Anthropic },
                new KiProviderConfig { Id = "ollama", Name = "Ollama", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = "http://localhost:11434/v1", IsLocal = true, DefaultModel = "llama3" },
            },
            Routes =
            {
                [KiFeature.Pattern] = new KiRoute { ProviderId = "claude" },
                [KiFeature.NameFromContent] = new KiRoute { ProviderId = "claude" },
                [KiFeature.Palette] = new KiRoute { ProviderId = "ollama" },
            },
        };

        SettingsStore Store() => new(new SettingsPlace(_dir, false, true, null));

        KiUsageLedger Ledger() => new(_dir);

        KiService Service(KiSettings s, KiGate? gate = null)
            => new(s, gate ?? new KiGate(s, Store(), Ledger()), Ledger(), _ => _fake, _secrets);

        static JsonElement Schema()
        {
            using var doc = JsonDocument.Parse("""{"type":"object","properties":{"pattern":{"type":"string"}}}""");
            return doc.RootElement.Clone();
        }

        static KiRequest Request(KiFeature f = KiFeature.Pattern, KiData sends = KiData.Names | KiData.Sentence)
            => new(f, "System", [new KiText("alle Rechnungen von 2025")], Schema(), sends);

        static KiConsent Consent(KiFeature f, KiData sends, string provider = "claude", string? job = null)
            => new(f, provider, sends, DateTime.UtcNow, job);

        [Fact]
        public async Task Service_NotConfigured_NotAvailable()
        {
            var s = Settings();
            var ki = Service(s);
            // ohne Route
            Assert.False(ki.IsAvailable(KiFeature.RenameByExample));
            // Anthropic ohne Schlüssel
            Assert.False(ki.IsAvailable(KiFeature.Pattern));
            Assert.Equal(KiGateResult.NotConfigured, ki.Check(KiFeature.Pattern, KiData.Names, true, null));
            var e = await Assert.ThrowsAsync<KiBlockedException>(() => ki.SendAsync(Request(), true, null, true, TestContext.Current.CancellationToken));
            Assert.Equal(KiGateResult.NotConfigured, e.Result);
            Assert.Empty(_fake.Calls);
            Assert.Empty(Ledger().Month(DateTime.UtcNow));

            // mit Schlüssel unter ki.<Anbieter> verfügbar; lokal auch ohne
            _secrets.Set(KiService.KeyName("claude"), "sk-test");
            Assert.Equal("ki.claude", KiService.KeyName("claude"));
            Assert.True(ki.IsAvailable(KiFeature.Pattern));
            Assert.True(ki.IsAvailable(KiFeature.Palette));
            Assert.Equal(KiGateResult.NeedsConsent, ki.Check(KiFeature.Pattern, KiData.Names, true, null));

            // Route auf einen gelöschten Anbieter
            s.Providers.RemoveAll(p => p.Id == "ollama");
            Assert.False(ki.IsAvailable(KiFeature.Palette));
            Assert.Equal(KiGateResult.NotConfigured, ki.Check(KiFeature.Palette, KiData.Sentence, true, null));

            // kein Modell: weder in der Route noch beim Anbieter, und nicht Anthropic (keine Vorgabe) → nicht eingerichtet, nichts gesendet
            s.Providers.Add(new KiProviderConfig { Id = "lmstudio", Name = "LM Studio", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = "http://localhost:1234/v1", IsLocal = true });
            s.Routes[KiFeature.Palette] = new KiRoute { ProviderId = "lmstudio" };
            new KiGate(s, Store(), Ledger()).Confirm(Consent(KiFeature.Palette, KiData.Sentence, provider: "lmstudio"));
            Assert.False(ki.IsAvailable(KiFeature.Palette));
            Assert.Equal(KiGateResult.NotConfigured, ki.Check(KiFeature.Palette, KiData.Sentence, true, null));
            e = await Assert.ThrowsAsync<KiBlockedException>(() => ki.SendAsync(Request(KiFeature.Palette, KiData.Sentence), true, null, true, TestContext.Current.CancellationToken));
            Assert.Equal(KiGateResult.NotConfigured, e.Result);
            Assert.Empty(_fake.Calls);
            s.Routes[KiFeature.Palette].Model = "qwen3";
            Assert.True(ki.IsAvailable(KiFeature.Palette));
            Assert.Equal(KiGateResult.Allowed, ki.Check(KiFeature.Palette, KiData.Sentence, true, null));
        }

        /// <summary>
        /// Ändert sich die Route, während eine Anfrage geprüft wird, geht die Anfrage trotzdem an genau den Anbieter, der geprüft wurde – Prüfung und
        /// Senden benutzen dasselbe einmal aufgelöste Paar aus Route und Anbieter (auch mit „eben bestätigt“).
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Service_OneProviderPerRequest_RouteChangedDuringCheck(bool confirmedNow)
        {
            _secrets.Set(KiService.KeyName("claude"), "sk-test");
            _secrets.Set(KiService.KeyName("other"), "sk-other");
            var s = Settings();
            s.Providers.Add(new KiProviderConfig { Id = "other", Name = "Anderer Dienst", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = "https://example.invalid/v1", DefaultModel = "fremd" });
            s.MonthlyLimitUsd = 100m;
            // die Uhr des Zählers wird bei der Limitprüfung gefragt – genau dann stellt „die Oberfläche“ die Route um
            bool switched = false;
            var ledger = new KiUsageLedger(_dir, () =>
            {
                if (!switched) { switched = true; s.Routes[KiFeature.Pattern].ProviderId = "other"; }
                return DateTime.UtcNow;
            });
            var gate = new KiGate(s, Store(), ledger);
            if (!confirmedNow) gate.Confirm(Consent(KiFeature.Pattern, KiData.Names | KiData.Sentence));
            var used = new System.Collections.Generic.List<string>();
            var ki = new KiService(s, gate, ledger, p => { lock (used) used.Add(p.Id); return _fake; }, _secrets);

            _fake.Reply("{}");
            await ki.SendAsync(Request(), true, null, confirmedNow, TestContext.Current.CancellationToken);

            Assert.True(switched);
            Assert.Equal(new[] { "claude" }, used);
            Assert.Equal("claude-opus-5-5", Assert.Single(_fake.Calls).Model);
            Assert.Equal("claude", Assert.Single(Ledger().Month(DateTime.UtcNow)).Provider);
        }

        [Fact]
        public async Task Service_Send_BooksUsage()
        {
            _secrets.Set(KiService.KeyName("claude"), "sk-test");
            var s = Settings();
            var gate = new KiGate(s, Store(), Ledger());
            gate.Confirm(Consent(KiFeature.Pattern, KiData.Names | KiData.Sentence));
            gate.Confirm(Consent(KiFeature.NameFromContent, KiData.Content));
            var ki = Service(s, gate);
            var ct = TestContext.Current.CancellationToken;

            _fake.Reply("""{"pattern":"*2025*.pdf"}""", new KiUsage(1_000_000, 1_000_000, 0));
            var r = await ki.SendAsync(Request(), true, null, ct);
            Assert.Equal("*2025*.pdf", r.Json!.Value.GetProperty("pattern").GetString());
            Assert.Null(r.Refusal);
            // Vorgaben: Modell claude-opus-5-5 (Anthropic ohne eigenes Modell), Aufwand low für Muster
            var call = Assert.Single(_fake.Calls);
            Assert.Equal(("claude-opus-5-5", "low"), (call.Model, call.Effort));
            Assert.Equal((KiFeature.Pattern, KiData.Names | KiData.Sentence), (call.Request.Feature, call.Request.Sends));
            Assert.Equal("alle Rechnungen von 2025", ((KiText)Assert.Single(call.Request.Parts)).Text);

            var opus = Assert.Single(Ledger().Month(DateTime.UtcNow));
            Assert.Equal(("claude", "claude-opus-5-5", 1L, 1_000_000L, 1_000_000L, (decimal?)24m), opus);

            // Namen aus dem Inhalt: Aufwand medium; eigenes Modell und eigener Aufwand der Route gehen vor
            _fake.Reply("{}");
            await ki.SendAsync(Request(KiFeature.NameFromContent, KiData.Content), true, null, ct);
            Assert.Equal(("claude-opus-5-5", "medium"), (_fake.Calls[1].Model, _fake.Calls[1].Effort));
            s.Routes[KiFeature.NameFromContent].Model = "claude-sonnet-5-5";
            s.Routes[KiFeature.NameFromContent].Effort = "high";
            _fake.Reply("{}", new KiUsage(1_000_000, 0, 0));
            await ki.SendAsync(Request(KiFeature.NameFromContent, KiData.Content), true, null, ct);
            Assert.Equal(("claude-sonnet-5-5", "high"), (_fake.Calls[2].Model, _fake.Calls[2].Effort));

            // gebucht wird das Modell, das geantwortet hat (z. B. nach einer serverseitigen Umleitung)
            _fake.AnswerModel = "claude-fable-5-2";
            _fake.Reply("{}", new KiUsage(1_000_000, 0, 0));
            await ki.SendAsync(Request(KiFeature.NameFromContent, KiData.Content), true, null, ct);

            var m = Ledger().Month(DateTime.UtcNow);
            Assert.Equal((decimal?)2m, m.Single(e => e.Model == "claude-sonnet-5-5").Cost);
            Assert.Equal((decimal?)8m, m.Single(e => e.Model == "claude-fable-5-2").Cost);
            Assert.Equal(2L, m.Single(e => e.Model == "claude-opus-5-5").Requests);
            Assert.Equal(24m + 0.0008m + 2m + 8m, Ledger().MonthCostUsd(DateTime.UtcNow));   // Standardverbrauch 100/20 mit Opus-Preisen: 0,0004 + 0,0004

            // lokales Modell: Standardmodell des Anbieters, Kosten unbekannt
            gate.Confirm(Consent(KiFeature.Palette, KiData.Sentence, provider: "ollama"));
            _fake.AnswerModel = null;
            _fake.Reply("{}");
            await ki.SendAsync(Request(KiFeature.Palette, KiData.Sentence), true, null, ct);
            Assert.Equal(("llama3", "low"), (_fake.Calls[4].Model, _fake.Calls[4].Effort));
            var llama = Ledger().Month(DateTime.UtcNow).Single(e => e.Provider == "ollama");
            Assert.Equal(("llama3", 1L, 100L, 20L, (decimal?)null), (llama.Model, llama.Requests, llama.In, llama.Out, llama.Cost));
        }

        [Fact]
        public async Task Service_Refusal_PassedThrough_NoJson()
        {
            _secrets.Set(KiService.KeyName("claude"), "sk-test");
            var s = Settings();
            var gate = new KiGate(s, Store(), Ledger());
            gate.Confirm(Consent(KiFeature.Pattern, KiData.Names | KiData.Sentence));
            var ki = Service(s, gate);

            _fake.Refuse("Abgelehnt (Kategorie: cyber)", new KiUsage(1_000_000, 0, 0));
            var r = await ki.SendAsync(Request(), true, null, TestContext.Current.CancellationToken);
            Assert.Null(r.Json);
            Assert.Equal("Abgelehnt (Kategorie: cyber)", r.Refusal);
            // auch eine Ablehnung hat Tokens verbraucht: gebucht
            var e = Assert.Single(Ledger().Month(DateTime.UtcNow));
            Assert.Equal((1L, 1_000_000L, (decimal?)4m), (e.Requests, e.In, e.Cost));
        }

        [Fact]
        public async Task Service_Blocked_SendsNothing_ConfirmedNowOnlyInteractive()
        {
            _secrets.Set(KiService.KeyName("claude"), "sk-test");
            var s = Settings();
            s.MonthlyLimitUsd = 10m;
            var gate = new KiGate(s, Store(), Ledger());
            var ki = Service(s, gate);
            var ct = TestContext.Current.CancellationToken;

            // ohne Zustimmung: nichts gesendet, nichts gebucht
            var e = await Assert.ThrowsAsync<KiBlockedException>(() => ki.SendAsync(Request(), true, null, ct));
            Assert.Equal(KiGateResult.NeedsConsent, e.Result);
            Assert.False(string.IsNullOrWhiteSpace(e.Message));
            // ohne Fenster übergeht „eben bestätigt“ nichts
            e = await Assert.ThrowsAsync<KiBlockedException>(() => ki.SendAsync(Request(), false, "job-a", true, ct));
            Assert.Equal(KiGateResult.Denied, e.Result);
            Assert.Empty(_fake.Calls);
            Assert.Empty(Ledger().Month(DateTime.UtcNow));

            // im Fenster ausdrücklich bestätigt: genau diese eine Anfrage geht, ohne dass eine Zustimmung gespeichert wird
            _fake.Reply("{}", new KiUsage(2_500_000, 0, 0));   // 10 USD = Limit
            await ki.SendAsync(Request(), true, null, true, ct);
            Assert.Single(_fake.Calls);
            Assert.False(File.Exists(Path.Combine(_dir, KiGate.ConsentFile)));
            Assert.Equal(KiGateResult.LimitReached, ki.Check(KiFeature.Pattern, KiData.Names, true, null));

            // Limit erreicht: ohne Bestätigung gesperrt, mit Bestätigung im Fenster gesendet, ohne Fenster nie
            gate.Confirm(Consent(KiFeature.Pattern, KiData.Names | KiData.Sentence));
            gate.Confirm(Consent(KiFeature.Pattern, KiData.Names | KiData.Sentence, job: "job-a"));
            e = await Assert.ThrowsAsync<KiBlockedException>(() => ki.SendAsync(Request(), true, null, ct));
            Assert.Equal(KiGateResult.LimitReached, e.Result);
            e = await Assert.ThrowsAsync<KiBlockedException>(() => ki.SendAsync(Request(), false, "job-a", true, ct));
            Assert.Equal(KiGateResult.LimitReached, e.Result);
            _fake.Reply("{}");
            await ki.SendAsync(Request(), true, null, true, ct);
            Assert.Equal(2, _fake.Calls.Count);

            // ohne Limit läuft der Auftrag mit seiner gespeicherten Zustimmung ohne Fenster
            s.MonthlyLimitUsd = null;
            _fake.Reply("{}");
            await ki.SendAsync(Request(), false, "job-a", false, ct);
            Assert.Equal(3, _fake.Calls.Count);
        }

        [Fact]
        public async Task Service_ProviderFails_NothingBooked()
        {
            _secrets.Set(KiService.KeyName("claude"), "sk-test");
            var s = Settings();
            var gate = new KiGate(s, Store(), Ledger());
            gate.Confirm(Consent(KiFeature.Pattern, KiData.Names | KiData.Sentence));
            var ki = Service(s, gate);

            _fake.Fail(new HttpRequestException("Netz weg"));
            await Assert.ThrowsAsync<HttpRequestException>(() => ki.SendAsync(Request(), true, null, TestContext.Current.CancellationToken));
            Assert.Single(_fake.Calls);
            Assert.Empty(Ledger().Month(DateTime.UtcNow));
        }

        [Fact]
        public void DescribeSend_Local_SaysStaysOnComputer()
        {
            var ki = Service(Settings());
            string local = ki.DescribeSend(KiFeature.Palette, KiData.Sentence | KiData.Names);
            Assert.Contains("Ollama", local);
            Assert.Contains(L.T("verlässt den Rechner nicht"), local);
            Assert.Contains(L.T("Dateinamen"), local);
            Assert.Contains(L.T("eingegebener Satz"), local);

            string remote = ki.DescribeSend(KiFeature.NameFromContent, KiData.Content | KiData.Images | KiData.Hints);
            Assert.Contains("Claude (Anthropic)", remote);
            Assert.DoesNotContain(L.T("verlässt den Rechner nicht"), remote);
            Assert.Contains(L.T("Dateiinhalt (Text)"), remote);
            Assert.Contains(L.T("Seitenbilder"), remote);
            Assert.Contains(L.T("Hinweise zur Benennung"), remote);
            Assert.DoesNotContain(L.T("Dateinamen"), remote);

            Assert.Equal(L.T("Für diese Funktion ist kein KI-Anbieter eingerichtet."), ki.DescribeSend(KiFeature.RenameByExample, KiData.Names));
        }

        [Fact]
        public void Settings_RoundTrip_KeysNeverInFile()
        {
            const string Key = "sk-ant-geheim-0123456789";
            var s = Settings();
            s.MonthlyLimitUsd = 12.5m;
            s.Routes[KiFeature.Pattern].Model = "claude-sonnet-5-5";
            s.Routes[KiFeature.Pattern].Effort = "high";
            s.Routes[KiFeature.Pattern].AskEveryTime = true;
            s.Prices["llama3"] = new KiPrice(0m, 0m);
            _secrets.Set(KiService.KeyName("claude"), Key);
            var store = Store();
            store.Save(KiSettings.FileName, s);
            var gate = new KiGate(s, store, Ledger());
            gate.Confirm(Consent(KiFeature.Pattern, KiData.Names | KiData.Sentence, job: "job-a"));

            string json = File.ReadAllText(Path.Combine(_dir, KiSettings.FileName));
            Assert.DoesNotContain(Key, json);
            Assert.DoesNotContain("sk-", json);
            Assert.DoesNotContain("key", json, StringComparison.OrdinalIgnoreCase);   // auch kein Feld dafür
            Assert.DoesNotContain(Key, File.ReadAllText(Path.Combine(_dir, KiGate.ConsentFile)));
            Assert.Equal(new[] { KiSettings.FileName, KiGate.ConsentFile }.OrderBy(n => n), Directory.GetFiles(_dir).Select(Path.GetFileName).OrderBy(n => n));

            var back = Store().Load<KiSettings>(KiSettings.FileName);
            Assert.Equal(s.Providers.Select(p => (p.Id, p.Name, p.Kind, p.BaseUrl, p.IsLocal, p.DefaultModel)),
                back.Providers.Select(p => (p.Id, p.Name, p.Kind, p.BaseUrl, p.IsLocal, p.DefaultModel)));
            Assert.Equal(s.Routes.OrderBy(r => r.Key).Select(r => (r.Key, r.Value.ProviderId, r.Value.Model, r.Value.Effort, r.Value.AskEveryTime)),
                back.Routes.OrderBy(r => r.Key).Select(r => (r.Key, r.Value.ProviderId, r.Value.Model, r.Value.Effort, r.Value.AskEveryTime)));
            Assert.Equal(12.5m, back.MonthlyLimitUsd);
            Assert.Equal(s.Prices.OrderBy(p => p.Key, StringComparer.Ordinal), back.Prices.OrderBy(p => p.Key, StringComparer.Ordinal));
            Assert.Equal(5, back.Prices.Count);

            // gespeicherte Zustimmung mit mehreren Datenarten und Auftrag kommt unverändert zurück
            var c = Assert.Single(Store().Load<System.Collections.Generic.List<KiConsent>>(KiGate.ConsentFile));
            Assert.Equal((KiFeature.Pattern, "claude", KiData.Names | KiData.Sentence, "job-a"), (c.Feature, c.ProviderId, c.Sends, c.JobId));

            // fehlt ki.json: Vorgaben mit Preisliste, ohne Anbieter
            var empty = new SettingsStore(new SettingsPlace(Path.Combine(_dir, "leer"), false, true, null)).Load<KiSettings>(KiSettings.FileName);
            Assert.Empty(empty.Providers);
            Assert.Empty(empty.Routes);
            Assert.Null(empty.MonthlyLimitUsd);
            Assert.Equal(KiPrices.Defaults().Count, empty.Prices.Count);
        }
    }
}
