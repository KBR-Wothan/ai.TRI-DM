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

        public KiServiceTests()
        {
            L.Init("de");   // Sprache selbst setzen: die Reihenfolge der Klassen in der Sammlung ist nicht fest
            Directory.CreateDirectory(_dir);
        }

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


        /// <summary>Der Schlüssel steht nie in der Meldung eines Anbieters; Fehlercode bleibt, die innere Ausnahme fällt weg. Gespeichert mit Leerraum (die Anbieter senden ihn getrimmt), auch bei lokalen Anbietern (Bearer).</summary>
        [Theory]
        [InlineData("claude", "sk-geheim-0123", "sk-geheim-0123")]
        [InlineData("claude", "  sk-geheim-0123\n", "sk-geheim-0123")]
        [InlineData("ollama", "lokal-geheim-4567", "lokal-geheim-4567")]
        [InlineData("ollama", "\tlokal-geheim-4567 ", "lokal-geheim-4567")]
        public async Task Service_ProviderErrorWithKey_KeyScrubbed_StatusKept_InnerDropped(string provider, string stored, string sent)
        {
            _secrets.Set(KiService.KeyName(provider), stored);
            var s = Settings();
            var gate = new KiGate(s, Store(), Ledger());
            KiFeature f = provider == "claude" ? KiFeature.Pattern : KiFeature.Palette;
            KiData d = provider == "claude" ? KiData.Names | KiData.Sentence : KiData.Sentence;
            gate.Confirm(Consent(f, d, provider));
            var ki = Service(s, gate);

            _fake.Fail(new HttpRequestException(HttpRequestError.Unknown, "Ungültiger Header: Bearer " + sent + " (abgelehnt)",
                new InvalidOperationException("innen " + sent), System.Net.HttpStatusCode.Unauthorized));
            var e = await Assert.ThrowsAsync<HttpRequestException>(() => ki.SendAsync(Request(f, d), true, null, TestContext.Current.CancellationToken));
            Assert.DoesNotContain(sent, e.Message);
            Assert.Contains("abgelehnt", e.Message);
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, e.StatusCode);
            Assert.Equal(HttpRequestError.Unknown, e.HttpRequestError);
            Assert.Null(e.InnerException);
        }
        [Fact]
        public void DescribeSend_Local_SaysStaysOnComputer()
        {
            var ki = Service(Settings());
            string local = ki.DescribeSend(KiFeature.Palette, KiData.Sentence | KiData.Names);
            Assert.Contains("Ollama", local);
            Assert.Contains(L.T("bleibt im eigenen Rechner bzw. Netz"), local);
            Assert.Contains(L.T("Dateinamen"), local);
            Assert.Contains(L.T("eingegebener Satz"), local);

            string remote = ki.DescribeSend(KiFeature.NameFromContent, KiData.Content | KiData.Images | KiData.Hints);
            Assert.Contains("Claude (Anthropic)", remote);
            Assert.DoesNotContain(L.T("bleibt im eigenen Rechner bzw. Netz"), remote);
            Assert.Contains(L.T("Dateiinhalt (Text)"), remote);
            Assert.Contains(L.T("Seitenbilder"), remote);
            Assert.Contains(L.T("Hinweise und Absenderliste"), remote);               // die Absenderliste geht mit (Namen aus dem Inhalt)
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
            // dazu nur die (leere) Sperrdatei der Zustimmungen, die Prozesse gemeinsam benutzen
            string consentLock = KiGate.ConsentFile + ".lock";
            Assert.Equal(new[] { KiSettings.FileName, KiGate.ConsentFile, consentLock }.OrderBy(n => n), Directory.GetFiles(_dir).Select(Path.GetFileName).OrderBy(n => n));
            Assert.Equal(0, new FileInfo(Path.Combine(_dir, consentLock)).Length);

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

        /// <summary>
        /// Die Oberfläche bearbeitet eine Kopie und übergibt sie nach dem Speichern als Ganzes: die nächste Anfrage (und die Prüfung des Tors) folgt
        /// den neuen Einstellungen, eine laufende Anfrage behält ihre Momentaufnahme.
        /// </summary>
        [Fact]
        public async Task Service_UpdateSettings_NextRequestUsesNew_RunningKeepsSnapshot()
        {
            _secrets.Set(KiService.KeyName("claude"), "sk-test");
            var s = Settings();
            var gate = new KiGate(s, Store(), Ledger());
            gate.Confirm(Consent(KiFeature.Pattern, KiData.Names | KiData.Sentence));
            gate.Confirm(Consent(KiFeature.Pattern, KiData.Names | KiData.Sentence, provider: "ollama"));
            var ki = Service(s, gate);
            var ct = TestContext.Current.CancellationToken;
            Assert.Same(s, ki.Settings);

            var release = new TaskCompletionSource();
            _fake.WaitBefore = release.Task;
            _fake.Reply("{}").Reply("{}");
            Task<KiResult> running = ki.SendAsync(Request(), true, null, ct);
            while (_fake.Calls.Count == 0) await Task.Delay(5, ct);

            // neue Einstellungen: Muster geht jetzt an den lokalen Anbieter, Limit 0 (gilt nicht für lokale)
            KiSettings next = s.Clone();
            next.Routes[KiFeature.Pattern] = new KiRoute { ProviderId = "ollama" };
            next.MonthlyLimitUsd = 0m;
            ki.UpdateSettings(next);
            Assert.Same(next, ki.Settings);
            Assert.Equal(KiGateResult.Allowed, gate.Check(KiFeature.Pattern, KiData.Names, true, null));
            Assert.Equal(KiGateResult.NotConfigured, gate.Check(KiFeature.RenameByExample, KiData.Names, true, null));

            release.SetResult();
            await running;
            _fake.WaitBefore = null;
            await ki.SendAsync(Request(), true, null, ct);

            Assert.Equal(new[] { "claude-opus-5-5", "llama3" }, _fake.Calls.Select(c => c.Model));
            Assert.Equal(new[] { "claude", "ollama" }, Ledger().Month(DateTime.UtcNow).Select(e => e.Provider));
            // die Kopie war tief: das alte Objekt ist unverändert
            Assert.Equal("claude", s.Routes[KiFeature.Pattern].ProviderId);
            Assert.Null(s.MonthlyLimitUsd);
            Assert.NotSame(s.Providers[0], next.Providers[0]);
            Assert.NotSame(s.Prices, next.Prices);
            Assert.Throws<ArgumentNullException>(() => ki.UpdateSettings(null!));
        }

        /// <summary>
        /// Senden nach der Rückfrage gilt nur für den Anbieter, für den gefragt wurde: wechselt die Route dazwischen, wird nichts gesendet.
        /// </summary>
        [Fact]
        public async Task Service_SendConfirmed_OnlyToTheProviderAskedFor()
        {
            _secrets.Set(KiService.KeyName("claude"), "sk-test");
            _secrets.Set(KiService.KeyName("other"), "sk-other");
            var s = Settings();
            s.Providers.Add(new KiProviderConfig { Id = "other", Name = "Anderer Dienst", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = "https://example.invalid/v1", DefaultModel = "fremd" });
            var ki = Service(s);
            var ct = TestContext.Current.CancellationToken;

            _fake.Reply("{}");
            await ki.SendConfirmedAsync(Request(), "claude", ct);
            Assert.Equal("claude-opus-5-5", Assert.Single(_fake.Calls).Model);
            Assert.False(File.Exists(Path.Combine(_dir, KiGate.ConsentFile)));   // nichts gespeichert

            KiSettings next = s.Clone();
            next.Routes[KiFeature.Pattern].ProviderId = "other";
            ki.UpdateSettings(next);
            var e = await Assert.ThrowsAsync<KiBlockedException>(() => ki.SendConfirmedAsync(Request(), "claude", ct));
            Assert.Equal(KiGateResult.NeedsConsent, e.Result);
            Assert.Single(_fake.Calls);
        }

        /// <summary>
        /// Was die Rückfrage im Fenster braucht, aus einer Momentaufnahme: Ergebnis, Anbieter, „jedes Mal fragen“, der Satz für die Rückfrage und
        /// beim erreichten Limit Kosten und Limit – auch dann mit dem Satz (das Limit kann eine fehlende Zustimmung verdecken).
        /// </summary>
        [Fact]
        public void Service_CheckInteractive_ProviderDescriptionLimit()
        {
            _secrets.Set(KiService.KeyName("claude"), "sk-test");
            var s = Settings();
            var ki = Service(s);

            KiSendCheck c = ki.CheckInteractive(KiFeature.Pattern, KiData.Names | KiData.Sentence);
            Assert.Equal((KiGateResult.NeedsConsent, "claude", false, (KiLimit?)null), (c.Result, c.ProviderId, c.AskEveryTime, c.Limit));
            Assert.Equal(ki.DescribeSend(KiFeature.Pattern, KiData.Names | KiData.Sentence), c.Description);

            Ledger().Add("claude", "claude-opus-5-5", new KiUsage(0, 0, 0), 12m);
            KiSettings next = s.Clone();
            next.MonthlyLimitUsd = 10m;
            next.Routes[KiFeature.Pattern].AskEveryTime = true;
            ki.UpdateSettings(next);
            c = ki.CheckInteractive(KiFeature.Pattern, KiData.Names);
            Assert.Equal((KiGateResult.LimitReached, "claude", true), (c.Result, c.ProviderId, c.AskEveryTime));
            Assert.Equal(new KiLimit(12m, 10m), c.Limit);
            Assert.Contains("Claude (Anthropic)", c.Description);

            c = ki.CheckInteractive(KiFeature.RenameByExample, KiData.Names);
            Assert.Equal((KiGateResult.NotConfigured, (string?)null, (KiLimit?)null), (c.Result, c.ProviderId, c.Limit));
        }

        /// <summary>
        /// Einschränkungen gelten sofort, auch wenn das Speichern scheitert: aus dem bearbeiteten Stand kommen nur Änderungen, die nie mehr
        /// senden lassen als bisher – entfernte Anbieter, ein Anbieter mit anderem Ziel (bis zum Speichern weg), Funktion aus oder umgestellt
        /// (bis zum Speichern aus), „jedes Mal fragen“, „lokal“ aus, ein neues oder niedrigeres Limit. Lockerungen warten aufs Speichern.
        /// </summary>
        [Fact]
        public void Settings_RestrictedBy_OnlyRestrictions()
        {
            var s = Settings();
            s.Providers.Add(new KiProviderConfig { Id = "lan", Name = "Im Netz", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = "http://192.168.1.20:1234/v1", IsLocal = true, DefaultModel = "m" });
            s.Providers.Add(new KiProviderConfig { Id = "other", Name = "Anderer", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = "https://example.invalid/v1", DefaultModel = "x" });
            s.Routes[KiFeature.RenameByExample] = new KiRoute { ProviderId = "lan" };
            s.Routes[KiFeature.Palette].AskEveryTime = true;
            s.MonthlyLimitUsd = 20m;

            // nur Lockerungen (anderes Modell, kein Limit, „jedes Mal fragen“ aus, neue Funktion an): nichts sofort
            KiSettings loose = s.Clone();
            loose.Routes[KiFeature.Pattern].Model = "claude-sonnet-5-5";
            loose.MonthlyLimitUsd = null;
            loose.Routes[KiFeature.Palette].AskEveryTime = false;
            loose.Routes[KiFeature.NameFromContent] = new KiRoute { ProviderId = "claude", Model = "claude-haiku-5-5" };
            Assert.Null(s.RestrictedBy(loose));
            Assert.Null(s.RestrictedBy(s.Clone()));

            KiSettings edited = s.Clone();
            edited.Providers.RemoveAll(p => p.Id == "ollama");                                         // entfernt
            edited.Providers.Single(p => p.Id == "other").BaseUrl = "https://elsewhere.invalid/v1";   // anderes Ziel
            edited.Providers.Single(p => p.Id == "lan").IsLocal = false;                               // nicht mehr lokal
            edited.Routes[KiFeature.Pattern].AskEveryTime = true;                                      // jedes Mal fragen
            edited.Routes[KiFeature.Pattern].Model = "claude-sonnet-5-5";                              // Lockerung: wartet
            edited.Routes.Remove(KiFeature.NameFromContent);                                           // Funktion aus
            edited.Routes[KiFeature.RenameByExample].ProviderId = "claude";                            // umgestellt: bis zum Speichern aus
            edited.MonthlyLimitUsd = 5m;                                                               // niedriger

            KiSettings r = s.RestrictedBy(edited)!;
            Assert.Equal(new[] { "claude", "lan" }, r.Providers.Select(p => p.Id));
            Assert.False(r.Providers.Single(p => p.Id == "lan").IsLocal);
            Assert.Equal(("claude", true, ""), (r.Routes[KiFeature.Pattern].ProviderId, r.Routes[KiFeature.Pattern].AskEveryTime, r.Routes[KiFeature.Pattern].Model));
            Assert.Equal("", r.Routes[KiFeature.NameFromContent].ProviderId);
            Assert.Equal("", r.Routes[KiFeature.RenameByExample].ProviderId);
            Assert.Null(r.Resolve(KiFeature.Palette));                                                // ihr Anbieter ist weg
            Assert.Equal(5m, r.MonthlyLimitUsd);
            // das Original bleibt, wie es war
            Assert.Equal(4, s.Providers.Count);
            Assert.Equal(20m, s.MonthlyLimitUsd);
            Assert.False(s.Routes[KiFeature.Pattern].AskEveryTime);

            // ohne Limit vorher: ein neues Limit schränkt ein
            s.MonthlyLimitUsd = null;
            KiSettings limited = s.Clone();
            limited.MonthlyLimitUsd = 50m;
            Assert.Equal(50m, s.RestrictedBy(limited)!.MonthlyLimitUsd);
        }

        /// <summary>„Lokal“ gilt nur mit einer Adresse in diesem Rechner oder im eigenen Netz.</summary>
        [Theory]
        [InlineData("http://localhost:11434/v1", true)]
        [InlineData("http://127.0.0.1:1234/v1", true)]
        [InlineData("http://127.3.4.5/v1", true)]
        [InlineData("http://[::1]:8080/v1", true)]
        [InlineData("http://10.1.2.3/v1", true)]
        [InlineData("http://172.16.0.1/v1", true)]
        [InlineData("http://172.31.255.254/v1", true)]
        [InlineData("http://192.168.178.20:11434/v1", true)]
        [InlineData("http://[fd12:3456::1]/v1", true)]
        [InlineData("http://[fc00::5]/v1", true)]
        [InlineData("http://kiste.local:11434/v1", true)]
        [InlineData("https://api.openai.com/v1", false)]
        [InlineData("http://172.32.0.1/v1", false)]
        [InlineData("http://172.15.0.1/v1", false)]
        [InlineData("http://192.169.0.1/v1", false)]
        [InlineData("http://8.8.8.8/v1", false)]
        [InlineData("http://[2001:db8::1]/v1", false)]
        [InlineData("http://localhost.example.com/v1", false)]
        [InlineData("http://local/v1", false)]
        [InlineData("ftp://localhost/v1", false)]
        [InlineData("", false)]
        [InlineData("localhost:11434", false)]
        public void Provider_LocalAddress(string url, bool local)
        {
            Assert.Equal(local, KiProviderConfig.IsLocalAddress(url));
            Assert.Equal(local, new KiProviderConfig { Kind = KiProviderKind.OpenAiCompatible, BaseUrl = url, IsLocal = true }.StaysLocal());
            Assert.False(new KiProviderConfig { Kind = KiProviderKind.OpenAiCompatible, BaseUrl = url }.StaysLocal());   // nicht als lokal markiert
            Assert.False(new KiProviderConfig { Kind = KiProviderKind.Anthropic, BaseUrl = url, IsLocal = true }.StaysLocal());
        }

        /// <summary>
        /// Ein entfernter Anbieter, der (von Hand in ki.json) als „lokal“ markiert ist, gilt nicht als lokal: die Rückfrage sagt nicht „verlässt
        /// den Rechner nicht“, und das Monatslimit greift.
        /// </summary>
        [Fact]
        public void Service_RemoteMarkedLocal_NotTreatedAsLocal()
        {
            _secrets.Set(KiService.KeyName("fern"), "sk-x");
            var s = Settings();
            s.Providers.Add(new KiProviderConfig { Id = "fern", Name = "Fern", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = "https://example.invalid/v1", IsLocal = true, DefaultModel = "m" });
            s.Routes[KiFeature.RenameByExample] = new KiRoute { ProviderId = "fern" };
            s.MonthlyLimitUsd = 1m;
            Ledger().Add("claude", "claude-opus-5-5", new KiUsage(0, 0, 0), 2m);
            var ki = Service(s);
            Assert.DoesNotContain(L.T("bleibt im eigenen Rechner bzw. Netz"), ki.DescribeSend(KiFeature.RenameByExample, KiData.Names));
            Assert.Equal(KiGateResult.LimitReached, ki.Check(KiFeature.RenameByExample, KiData.Names, true, null));
            Assert.Equal(KiGateResult.NeedsConsent, ki.Check(KiFeature.Palette, KiData.Sentence, true, null));   // wirklich lokal: kein Limit
        }

        /// <summary>Der Verbindungstest kostet auch: gebucht mit den Preisen der geltenden Einstellungen.</summary>
        [Fact]
        public void Service_BookTest_Booked()
        {
            var ki = Service(Settings());
            ki.BookTest("claude", "claude-opus-5-5", new KiUsage(1_000_000, 0, 0));
            ki.BookTest("ollama", "llama3", new KiUsage(10, 2, 0));
            var m = Ledger().Month(DateTime.UtcNow);
            Assert.Equal(("claude", "claude-opus-5-5", 1L, (decimal?)4m), (m[0].Provider, m[0].Model, m[0].Requests, m[0].Cost));
            Assert.Equal(("ollama", "llama3", 1L, 10L, (decimal?)null), (m[1].Provider, m[1].Model, m[1].Requests, m[1].In, m[1].Cost));
        }

        /// <summary>„Nicht mehr fragen“ geht nur, wenn die Zustimmung gespeichert werden kann.</summary>
        [Fact]
        public void Gate_CanSave_OnlyWithWritablePlace()
        {
            var s = Settings();
            Assert.True(new KiGate(s, Store(), Ledger()).CanSave);
            Assert.False(new KiGate(s, new SettingsStore(new SettingsPlace(_dir, false, false, null)), Ledger()).CanSave);
        }

        // ---------- Belegeingang (Stand 3): Route je Job, Zustimmung an das Ziel gebunden, beschädigte Verbrauchsdatei ----------

        const KiData InboxSends = KiData.Content | KiData.Hints | KiData.Names | KiData.FileList;

        static KiRequest InboxRequest() => new(KiFeature.Inbox, "System", [new KiText("Dokument")], Schema(), InboxSends);

        static KiProviderConfig Other(string url = "https://api.example.com/v1")
            => new() { Id = "other", Name = "Anderer Dienst", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = url, DefaultModel = "fremd" };

        string LedgerFile(DateTime utc) => Path.Combine(_dir, KiUsageLedger.FileName(utc));

        string[] SetAside(DateTime utc) => Directory.GetFiles(_dir, KiUsageLedger.FileName(utc) + ".defekt-*");

        /// <summary>
        /// Ein Job mit eigener Route sendet an deren Anbieter und Modell (Aufwand medium), geprüft gegen die Zustimmung genau dieses Jobs bei
        /// diesem Anbieter; ohne eigene Route gilt die Route der Funktion in ki.json. Auch IsAvailable, Check und DescribeSend folgen der Route.
        /// </summary>
        [Fact]
        public async Task KiService_RouteOverride_UsedAndConsentPerJobId()
        {
            _secrets.Set(KiService.KeyName("other"), "sk-other");   // Claude (Route in ki.json) hat keinen Schlüssel
            var s = Settings();
            s.Providers.Add(Other());
            s.Routes[KiFeature.Inbox] = new KiRoute { ProviderId = "claude" };
            var gate = new KiGate(s, Store(), Ledger());
            var used = new System.Collections.Generic.List<string>();
            var ki = new KiService(s, gate, Ledger(), p => { lock (used) used.Add(p.Id); return _fake; }, _secrets);
            var route = new KiRoute { ProviderId = "other", Model = "modell-x" };
            var ct = TestContext.Current.CancellationToken;

            Assert.False(ki.IsAvailable(KiFeature.Inbox));
            Assert.False(ki.IsAvailable(KiFeature.Inbox, null));
            Assert.True(ki.IsAvailable(KiFeature.Inbox, route));
            Assert.False(ki.IsAvailable(KiFeature.Inbox, new KiRoute { ProviderId = "weg" }));
            Assert.False(ki.IsAvailable(KiFeature.Inbox, new KiRoute()));   // eigene Route ohne Anbieter: kein Rückfall auf ki.json
            Assert.Contains("Anderer Dienst", ki.DescribeSend(KiFeature.Inbox, InboxSends, route));
            Assert.Contains(L.T("Dateiliste"), ki.DescribeSend(KiFeature.Inbox, InboxSends, route));
            Assert.Contains("Claude (Anthropic)", ki.DescribeSend(KiFeature.Inbox, InboxSends, null));

            gate.Confirm(new KiConsent(KiFeature.Inbox, "other", InboxSends, DateTime.UtcNow, "job-a"));
            Assert.Equal(KiGateResult.Allowed, ki.Check(KiFeature.Inbox, InboxSends, false, "job-a", route));
            Assert.Equal(KiGateResult.Denied, ki.Check(KiFeature.Inbox, InboxSends, false, "job-b", route));   // anderer Job
            Assert.Equal(KiGateResult.NotConfigured, ki.Check(KiFeature.Inbox, InboxSends, false, "job-a", null));   // Claude ohne Schlüssel
            Assert.Equal(KiGateResult.NotConfigured, ki.Check(KiFeature.Inbox, InboxSends, false, "job-a", new KiRoute()));
            _secrets.Set(KiService.KeyName("claude"), "sk-test");
            Assert.Equal(KiGateResult.Denied, ki.Check(KiFeature.Inbox, InboxSends, false, "job-a", null));   // zugestimmt nur für „other“

            _fake.Reply("{}");
            await ki.SendJobAsync(InboxRequest(), "job-a", route, ct);
            var call = Assert.Single(_fake.Calls);
            Assert.Equal(("modell-x", "medium", KiFeature.Inbox), (call.Model, call.Effort, call.Request.Feature));
            Assert.Equal(new[] { "other" }, used);
            Assert.Equal(("other", "modell-x"), (Assert.Single(Ledger().Month(DateTime.UtcNow)).Provider, Ledger().Month(DateTime.UtcNow)[0].Model));

            var e = await Assert.ThrowsAsync<KiBlockedException>(() => ki.SendJobAsync(InboxRequest(), "job-b", route, ct));
            Assert.Equal(KiGateResult.Denied, e.Result);
            e = await Assert.ThrowsAsync<KiBlockedException>(() => ki.SendJobAsync(InboxRequest(), "job-a", null, ct));
            Assert.Equal(KiGateResult.Denied, e.Result);
            e = await Assert.ThrowsAsync<KiBlockedException>(() => ki.SendJobAsync(InboxRequest(), "job-a", new KiRoute { ProviderId = "weg" }, ct));
            Assert.Equal(KiGateResult.NotConfigured, e.Result);
            await Assert.ThrowsAsync<ArgumentException>(() => ki.SendJobAsync(InboxRequest(), "", route, ct));
            Assert.Single(_fake.Calls);

            // die eigene Route wird nicht verändert (Momentaufnahme)
            Assert.Equal(("other", "modell-x"), (route.ProviderId, route.Model));
        }

        [Fact]
        public async Task KiService_InboxEffortMedium()
        {
            _secrets.Set(KiService.KeyName("claude"), "sk-test");
            var s = Settings();
            s.Routes[KiFeature.Inbox] = new KiRoute { ProviderId = "claude" };
            var gate = new KiGate(s, Store(), Ledger());
            gate.Confirm(new KiConsent(KiFeature.Inbox, "claude", InboxSends, DateTime.UtcNow, "job-a"));
            var ki = Service(s, gate);
            var ct = TestContext.Current.CancellationToken;

            _fake.Reply("{}").Reply("{}").Reply("{}");
            await ki.SendJobAsync(InboxRequest(), "job-a", null, ct);
            Assert.Equal(("claude-opus-5-5", "medium"), (_fake.Calls[0].Model, _fake.Calls[0].Effort));
            await ki.SendJobAsync(InboxRequest(), "job-a", new KiRoute { ProviderId = "claude", Model = "claude-sonnet-5-5" }, ct);
            Assert.Equal(("claude-sonnet-5-5", "medium"), (_fake.Calls[1].Model, _fake.Calls[1].Effort));
            // ein eigener Aufwand der Route geht vor
            await ki.SendJobAsync(InboxRequest(), "job-a", new KiRoute { ProviderId = "claude", Effort = "high" }, ct);
            Assert.Equal(("claude-opus-5-5", "high"), (_fake.Calls[2].Model, _fake.Calls[2].Effort));
        }

        /// <summary>„Jedes Mal fragen“ in der wirksamen Route: ohne Fenster nie gesendet, trotz Zustimmung des Jobs (R23).</summary>
        [Fact]
        public async Task SendJob_AskEveryTimeRoute_Denied()
        {
            _secrets.Set(KiService.KeyName("claude"), "sk-test");
            var s = Settings();
            s.Routes[KiFeature.Inbox] = new KiRoute { ProviderId = "claude", AskEveryTime = true };
            var gate = new KiGate(s, Store(), Ledger());
            gate.Confirm(new KiConsent(KiFeature.Inbox, "claude", InboxSends, DateTime.UtcNow, "job-a"));
            gate.Confirm(new KiConsent(KiFeature.Inbox, "claude", InboxSends, DateTime.UtcNow, null));
            var ki = Service(s, gate);
            var ct = TestContext.Current.CancellationToken;

            Assert.Equal(KiGateResult.Denied, ki.Check(KiFeature.Inbox, InboxSends, false, "job-a", null));
            var e = await Assert.ThrowsAsync<KiBlockedException>(() => ki.SendJobAsync(InboxRequest(), "job-a", null, ct));
            Assert.Equal(KiGateResult.Denied, e.Result);
            var ask = new KiRoute { ProviderId = "claude", AskEveryTime = true };
            Assert.Equal(KiGateResult.Denied, ki.Check(KiFeature.Inbox, InboxSends, false, "job-a", ask));
            e = await Assert.ThrowsAsync<KiBlockedException>(() => ki.SendJobAsync(InboxRequest(), "job-a", ask, ct));
            Assert.Equal(KiGateResult.Denied, e.Result);
            Assert.Empty(_fake.Calls);

            // die eigene Route des Jobs ersetzt die aus ki.json ganz
            _fake.Reply("{}");
            await ki.SendJobAsync(InboxRequest(), "job-a", new KiRoute { ProviderId = "claude" }, ct);
            Assert.Single(_fake.Calls);
        }

        /// <summary>Eine Zustimmung im Fenster (ohne Job) oder für eine andere Funktion deckt keinen Lauf ohne Fenster.</summary>
        [Fact]
        public async Task SendJob_WindowConsentOnly_Denied()
        {
            _secrets.Set(KiService.KeyName("claude"), "sk-test");
            var s = Settings();
            s.Routes[KiFeature.Inbox] = new KiRoute { ProviderId = "claude" };
            var gate = new KiGate(s, Store(), Ledger());
            gate.Confirm(new KiConsent(KiFeature.Inbox, "claude", InboxSends, DateTime.UtcNow, null));
            gate.Confirm(new KiConsent(KiFeature.NameFromContent, "claude", InboxSends, DateTime.UtcNow, "job-a"));
            var ki = Service(s, gate);

            Assert.Equal(KiGateResult.Allowed, ki.Check(KiFeature.Inbox, InboxSends, true, null, null));
            Assert.Equal(KiGateResult.Denied, ki.Check(KiFeature.Inbox, InboxSends, false, "job-a", null));
            var e = await Assert.ThrowsAsync<KiBlockedException>(() => ki.SendJobAsync(InboxRequest(), "job-a", null, TestContext.Current.CancellationToken));
            Assert.Equal(KiGateResult.Denied, e.Result);
            Assert.Empty(_fake.Calls);
        }

        /// <summary>
        /// Eine Zustimmung gilt nur für das Ziel (Art und Adresse), für das sie gegeben wurde: ändert sich das Ziel eines Anbieters ohne
        /// Zurücknehmen (ki.json von Hand, zweiter Prozess), wird im Fenster wieder gefragt und ohne Fenster nichts gesendet.
        /// </summary>
        [Fact]
        public async Task Consent_ProviderAddressChangedInFile_NotValid()
        {
            _secrets.Set(KiService.KeyName("other"), "sk-other");
            var s = Settings();
            s.Providers.Add(Other());
            s.Routes[KiFeature.Pattern] = new KiRoute { ProviderId = "other" };
            s.Routes[KiFeature.Inbox] = new KiRoute { ProviderId = "other" };
            var gate = new KiGate(s, Store(), Ledger());
            var ki = Service(s, gate);
            var ct = TestContext.Current.CancellationToken;
            gate.Confirm(Consent(KiFeature.Pattern, KiData.Names | KiData.Sentence, provider: "other"));
            // ein mitgegebenes Ziel zählt nicht: das Tor nimmt das Ziel aus den geltenden Einstellungen (R1)
            gate.Confirm(new KiConsent(KiFeature.Inbox, "other", InboxSends, DateTime.UtcNow, "job-a", "OpenAiCompatible|https://proxy.example.com:443/v1|remote"));
            Assert.Equal(KiGateResult.Allowed, ki.Check(KiFeature.Pattern, KiData.Names, true, null));
            Assert.Equal(KiGateResult.Allowed, ki.Check(KiFeature.Inbox, InboxSends, false, "job-a", null));
            Assert.All(Store().Load<System.Collections.Generic.List<KiConsent>>(KiGate.ConsentFile), c => Assert.Equal(Other().TargetKey(), c.Target));

            // Adresse geändert, ohne dass die Oberfläche zurücknimmt
            s.Providers.Single(p => p.Id == "other").BaseUrl = "https://proxy.example.com/v1";
            Assert.Equal(KiGateResult.NeedsConsent, ki.Check(KiFeature.Pattern, KiData.Names, true, null));
            Assert.Equal(KiGateResult.Denied, ki.Check(KiFeature.Inbox, InboxSends, false, "job-a", null));
            Assert.Equal(KiGateResult.Denied, new KiGate(s, Store(), Ledger()).Check(KiFeature.Inbox, InboxSends, false, "job-a"));   // anderer Prozess
            var e = await Assert.ThrowsAsync<KiBlockedException>(() => ki.SendJobAsync(InboxRequest(), "job-a", null, ct));
            Assert.Equal(KiGateResult.Denied, e.Result);
            Assert.Empty(_fake.Calls);

            // nur anders geschrieben: dasselbe Ziel
            s.Providers.Single(p => p.Id == "other").BaseUrl = "HTTPS://api.example.com/v1/";
            Assert.Equal(KiGateResult.Allowed, ki.Check(KiFeature.Pattern, KiData.Names, true, null));
            Assert.Equal(KiGateResult.Allowed, ki.Check(KiFeature.Inbox, InboxSends, false, "job-a", null));
            // andere Art bei gleicher Adresse – auch über neue Einstellungen (ki.json neu geladen)
            KiSettings next = s.Clone();
            next.Providers.Single(p => p.Id == "other").Kind = KiProviderKind.Anthropic;
            ki.UpdateSettings(next);
            Assert.Equal(KiGateResult.NeedsConsent, ki.Check(KiFeature.Pattern, KiData.Names, true, null));
            Assert.Equal(KiGateResult.Denied, ki.Check(KiFeature.Inbox, InboxSends, false, "job-a", null));

            // neue Zustimmung für das neue Ziel ersetzt die alte, ohne deren Datenarten zu übernehmen
            gate.Confirm(Consent(KiFeature.Pattern, KiData.Names, provider: "other"));
            Assert.Equal(KiGateResult.Allowed, ki.Check(KiFeature.Pattern, KiData.Names, true, null));
            Assert.Equal(KiGateResult.NeedsConsent, ki.Check(KiFeature.Pattern, KiData.Names | KiData.Sentence, true, null));
        }

        /// <summary>Zeilen aus Stand 2 ohne Ziel werden gelesen (keine Sicherung als kaputt), gelten aber für kein Ziel: einmal neu fragen.</summary>
        [Fact]
        public void Consent_OldLineWithoutTarget_AskedAgain()
        {
            _secrets.Set(KiService.KeyName("claude"), "sk-test");
            var s = Settings();
            File.WriteAllText(Path.Combine(_dir, KiGate.ConsentFile), """
                [
                  { "Feature": "Pattern", "ProviderId": "claude", "Sends": "Names, Sentence", "ConfirmedUtc": "2026-11-01T10:00:00Z", "JobId": null },
                  { "Feature": "NameFromContent", "ProviderId": "claude", "Sends": "Names, Content, Hints", "ConfirmedUtc": "2026-11-01T10:00:00Z", "JobId": "job-a" }
                ]
                """);
            var gate = new KiGate(s, Store(), Ledger());
            var ki = Service(s, gate);

            Assert.Equal(KiGateResult.NeedsConsent, ki.Check(KiFeature.Pattern, KiData.Names, true, null));
            Assert.Equal(KiGateResult.Denied, ki.Check(KiFeature.NameFromContent, KiData.Content, false, "job-a"));
            Assert.Empty(Directory.GetFiles(_dir, "ki-consent.defekt*"));
            var lines = Store().Load<System.Collections.Generic.List<KiConsent>>(KiGate.ConsentFile);
            Assert.Equal(2, lines.Count);
            Assert.All(lines, c => Assert.True(string.IsNullOrEmpty(c.Target)));

            // einmal neu gefragt: gilt wieder; die andere alte Zeile bleibt, wie sie war
            gate.Confirm(Consent(KiFeature.Pattern, KiData.Names | KiData.Sentence));
            Assert.Equal(KiGateResult.Allowed, ki.Check(KiFeature.Pattern, KiData.Names | KiData.Sentence, true, null));
            Assert.Equal(KiGateResult.Denied, ki.Check(KiFeature.NameFromContent, KiData.Content, false, "job-a"));
            Assert.Equal(2, Store().Load<System.Collections.Generic.List<KiConsent>>(KiGate.ConsentFile).Count);
        }

        /// <summary>Ein von Hand als lokal markierter entfernter Dienst ist nicht lokal: ohne Schlüssel nicht eingerichtet (<see cref="KiProviderConfig.StaysLocal"/>).</summary>
        [Fact]
        public void Usable_MarkedLocalButRemoteAddress_NeedsKey()
        {
            var s = Settings();
            s.Providers.Add(new KiProviderConfig { Id = "fern", Name = "Fern", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = "https://example.invalid/v1", IsLocal = true, DefaultModel = "m" });
            s.Routes[KiFeature.RenameByExample] = new KiRoute { ProviderId = "fern" };
            var ki = Service(s);

            Assert.False(ki.IsAvailable(KiFeature.RenameByExample));
            Assert.False(ki.IsAvailable(KiFeature.Inbox, new KiRoute { ProviderId = "fern" }));
            Assert.Equal(KiGateResult.NotConfigured, ki.Check(KiFeature.RenameByExample, KiData.Names, true, null));
            Assert.True(ki.IsAvailable(KiFeature.Palette));   // wirklich lokal: ohne Schlüssel

            _secrets.Set(KiService.KeyName("fern"), "sk-x");
            Assert.True(ki.IsAvailable(KiFeature.RenameByExample));
            Assert.True(ki.IsAvailable(KiFeature.Inbox, new KiRoute { ProviderId = "fern" }));
        }

        /// <summary>
        /// Beschädigte Verbrauchsdatei und ein Monatslimit: Läufe ohne Fenster senden nichts (LimitReached mit eigenem Grund), im Fenster wie
        /// bisher, die Rückfrage nennt den Grund. Die Datei bleibt dabei unberührt; für lokale Anbieter gilt das Limit nicht.
        /// </summary>
        [Fact]
        public async Task Ledger_Damaged_NonInteractive_LimitReached_FileKept()
        {
            _secrets.Set(KiService.KeyName("claude"), "sk-test");
            DateTime now = DateTime.UtcNow;
            File.WriteAllText(LedgerFile(now), "{ kaputt");
            var s = Settings();
            s.MonthlyLimitUsd = 100m;
            s.Routes[KiFeature.Inbox] = new KiRoute { ProviderId = "claude" };
            var gate = new KiGate(s, Store(), Ledger());
            gate.Confirm(new KiConsent(KiFeature.Inbox, "claude", InboxSends, DateTime.UtcNow, "job-a"));
            gate.Confirm(Consent(KiFeature.Pattern, KiData.Names));
            var ki = Service(s, gate);

            Assert.True(Ledger().IsDamaged(now));
            Assert.Equal(KiGateResult.LimitReached, ki.Check(KiFeature.Inbox, InboxSends, false, "job-a", null));
            Assert.Equal(KiGateResult.LimitReached, gate.Check(KiFeature.Inbox, InboxSends, false, "job-a"));
            var e = await Assert.ThrowsAsync<KiBlockedException>(() => ki.SendJobAsync(InboxRequest(), "job-a", null, TestContext.Current.CancellationToken));
            Assert.Equal(KiGateResult.LimitReached, e.Result);
            Assert.Equal(L.T("Verbrauchsdatei beschädigt – Läufe ohne Fenster senden nichts, bis sie geprüft ist"), e.Message);
            Assert.Equal(e.Message, KiGate.LedgerDamagedMessage);
            Assert.Empty(_fake.Calls);
            // ohne Zustimmung des Jobs zuerst „abgelehnt“
            Assert.Equal(KiGateResult.Denied, ki.Check(KiFeature.Inbox, InboxSends, false, "job-b", null));

            // im Fenster wie bisher (der Monat zählt als 0), die Rückfrage nennt den Grund
            Assert.Equal(KiGateResult.Allowed, ki.Check(KiFeature.Pattern, KiData.Names, true, null));
            KiSendCheck c = ki.CheckInteractive(KiFeature.Pattern, KiData.Names | KiData.Content);
            Assert.Equal(KiGateResult.NeedsConsent, c.Result);
            Assert.Contains(KiGate.LedgerDamagedMessage, c.Description);

            // lokale Anbieter: kein Limit, also auch keine Sperre
            gate.Confirm(new KiConsent(KiFeature.Inbox, "ollama", InboxSends, DateTime.UtcNow, "job-a"));
            Assert.Equal(KiGateResult.Allowed, ki.Check(KiFeature.Inbox, InboxSends, false, "job-a", new KiRoute { ProviderId = "ollama" }));
            Assert.DoesNotContain(KiGate.LedgerDamagedMessage, ki.CheckInteractive(KiFeature.Palette, KiData.Sentence).Description);

            // die Datei bleibt, wie sie war: Prüfen ändert nichts
            Assert.Equal("{ kaputt", File.ReadAllText(LedgerFile(now)));
            Assert.Empty(SetAside(now));
        }

        [Fact]
        public void Ledger_Damaged_Add_SetsAsideNeverOverwrites()
        {
            var now = new DateTime(2026, 12, 11, 9, 30, 15, DateTimeKind.Utc);
            var ledger = new KiUsageLedger(_dir, () => now);
            string file = LedgerFile(now);
            Assert.False(ledger.IsDamaged(now));   // keine Datei: nicht beschädigt
            File.WriteAllText(file, "{ kaputt");
            Assert.True(ledger.IsDamaged(now));
            Assert.False(ledger.IsDamaged(now.AddMonths(-1)));

            ledger.Add("claude", "claude-opus-5-5", new KiUsage(1, 1, 0), 0.5m);
            string kept = Path.Combine(_dir, KiUsageLedger.FileName(now) + ".defekt-20261211-093015");
            Assert.Equal(new[] { kept }, SetAside(now));
            Assert.Equal("{ kaputt", File.ReadAllText(kept));
            Assert.Equal(1L, Assert.Single(ledger.Month(now)).Requests);   // gezählt wird in einer neuen Datei weiter
            Assert.True(ledger.IsDamaged(now));                             // solange die beiseitegelegte Datei daliegt

            ledger.Add("claude", "claude-opus-5-5", new KiUsage(1, 1, 0), 0.5m);
            Assert.Single(SetAside(now));
            Assert.Equal(2L, Assert.Single(ledger.Month(now)).Requests);

            // geprüft und gelöscht: nicht mehr beschädigt
            File.Delete(kept);
            Assert.False(ledger.IsDamaged(now));

            // nicht lesbar (von einem anderen Programm gesperrt): beschädigt; Buchen scheitert, nichts überschrieben
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.True(ledger.IsDamaged(now));
                Assert.ThrowsAny<IOException>(() => ledger.Add("claude", "claude-opus-5-5", new KiUsage(1, 1, 0), 0.5m));
            }
            Assert.Equal(2L, Assert.Single(ledger.Month(now)).Requests);
            Assert.Empty(SetAside(now));

            // eine beiseitegelegte Datei eines anderen Monats zählt nur für diesen
            File.WriteAllText(Path.Combine(_dir, KiUsageLedger.FileName(now.AddMonths(-1)) + ".defekt-20261101-000000"), "x");
            Assert.False(ledger.IsDamaged(now));
            Assert.True(ledger.IsDamaged(now.AddMonths(-1)));
        }

        [Fact]
        public async Task Ledger_Damaged_NoLimit_Allowed()
        {
            _secrets.Set(KiService.KeyName("claude"), "sk-test");
            DateTime now = DateTime.UtcNow;
            File.WriteAllText(LedgerFile(now), "{ kaputt");
            var s = Settings();
            s.Routes[KiFeature.Inbox] = new KiRoute { ProviderId = "claude" };
            var gate = new KiGate(s, Store(), Ledger());
            gate.Confirm(new KiConsent(KiFeature.Inbox, "claude", InboxSends, DateTime.UtcNow, "job-a"));
            var ki = Service(s, gate);

            Assert.True(Ledger().IsDamaged(now));
            Assert.Equal(KiGateResult.Allowed, ki.Check(KiFeature.Inbox, InboxSends, false, "job-a", null));
            Assert.DoesNotContain(KiGate.LedgerDamagedMessage, ki.CheckInteractive(KiFeature.Pattern, KiData.Names).Description);
            _fake.Reply("{}");
            await ki.SendJobAsync(InboxRequest(), "job-a", null, TestContext.Current.CancellationToken);
            Assert.Single(_fake.Calls);

            // gebucht: die kaputte Datei liegt beiseite, nie überschrieben
            Assert.Equal("{ kaputt", File.ReadAllText(Assert.Single(SetAside(now))));
            Assert.Equal(1L, Assert.Single(Ledger().Month(now)).Requests);
        }

        // ---- Stand 4.1: Zusammenfassen, Ordner aufräumen, Fehler erklären ----

        [Fact]
        public void DescribeSend_Error_NamesErrorData()
        {
            var s = Settings();
            s.Routes[KiFeature.ExplainError] = new KiRoute { ProviderId = "claude" };
            var ki = Service(s);
            string text = ki.DescribeSend(KiFeature.ExplainError, KiData.Error);
            Assert.Contains("Claude (Anthropic)", text);
            Assert.Contains(L.T("Fehlermeldung und Pfad (ohne Benutzerordner)"), text);
            Assert.DoesNotContain(L.T("Dateiinhalt (Text)"), text);
            Assert.DoesNotContain(L.T("Dateinamen"), text);
        }

        [Fact]
        public async Task Organize_DefaultEffortMedium()
        {
            _secrets.Set(KiService.KeyName("claude"), "sk-test");
            const KiData sends = KiData.Names | KiData.FileList | KiData.Sentence;
            var s = Settings();
            s.Routes[KiFeature.Organize] = new KiRoute { ProviderId = "claude" };
            var gate = new KiGate(s, Store(), Ledger());
            gate.Confirm(Consent(KiFeature.Organize, sends));
            var ki = Service(s, gate);
            var ct = TestContext.Current.CancellationToken;

            _fake.Reply("{}").Reply("{}");
            await ki.SendAsync(Request(KiFeature.Organize, sends), true, null, ct);
            Assert.Equal(("claude-opus-5-5", "medium"), (_fake.Calls[0].Model, _fake.Calls[0].Effort));
            // ein eigener Aufwand der Route geht vor
            s.Routes[KiFeature.Organize].Effort = "high";
            await ki.SendAsync(Request(KiFeature.Organize, sends), true, null, ct);
            Assert.Equal("high", _fake.Calls[1].Effort);
        }

        [Fact]
        public async Task Summarize_DefaultEffortLow()
        {
            _secrets.Set(KiService.KeyName("claude"), "sk-test");
            var s = Settings();
            s.Routes[KiFeature.Summarize] = new KiRoute { ProviderId = "claude" };
            s.Routes[KiFeature.ExplainError] = new KiRoute { ProviderId = "claude" };
            var gate = new KiGate(s, Store(), Ledger());
            gate.Confirm(Consent(KiFeature.Summarize, KiData.Content | KiData.Names));
            gate.Confirm(Consent(KiFeature.ExplainError, KiData.Error));
            var ki = Service(s, gate);
            var ct = TestContext.Current.CancellationToken;

            _fake.Reply("{}").Reply("{}");
            await ki.SendAsync(Request(KiFeature.Summarize, KiData.Content | KiData.Names), true, null, ct);
            await ki.SendAsync(Request(KiFeature.ExplainError, KiData.Error), true, null, ct);
            Assert.Equal(new[] { "low", "low" }, _fake.Calls.Select(c => c.Effort));
            Assert.Equal(new[] { KiFeature.Summarize, KiFeature.ExplainError }, _fake.Calls.Select(c => c.Request.Feature));
        }
    }
}
