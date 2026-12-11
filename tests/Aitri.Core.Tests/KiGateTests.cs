using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    public class KiGateTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "aitri-test-" + Guid.NewGuid().ToString("N"));

        public KiGateTests() => Directory.CreateDirectory(_dir);

        public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

        static KiSettings Settings(bool askEveryTime = false, decimal? limit = null) => new()
        {
            Providers =
            {
                new KiProviderConfig { Id = "claude", Name = "Claude (Anthropic)", Kind = KiProviderKind.Anthropic },
                new KiProviderConfig { Id = "ollama", Name = "Ollama", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = "http://localhost:11434/v1", IsLocal = true },
            },
            Routes =
            {
                [KiFeature.Pattern] = new KiRoute { ProviderId = "claude", AskEveryTime = askEveryTime },
                [KiFeature.Palette] = new KiRoute { ProviderId = "claude" },
            },
            MonthlyLimitUsd = limit,
        };

        SettingsStore Store() => new(new SettingsPlace(_dir, false, true, null));

        KiUsageLedger Ledger() => new(_dir);

        KiGate Gate(KiSettings s) => new(s, Store(), Ledger());

        static KiConsent Consent(KiData sends, string provider = "claude", string? job = null, KiFeature f = KiFeature.Pattern)
            => new(f, provider, sends, DateTime.UtcNow, job);

        [Fact]
        public void Gate_NoConsent_NeedsConsent()
        {
            var g = Gate(Settings());
            Assert.Equal(KiGateResult.NeedsConsent, g.Check(KiFeature.Pattern, KiData.Names, true, null));
            Assert.Equal(KiGateResult.NeedsConsent, g.Check(KiFeature.Pattern, KiData.None, true, null));
            // keine Route: nicht eingerichtet
            Assert.Equal(KiGateResult.NotConfigured, g.Check(KiFeature.NameFromContent, KiData.Content, true, null));
        }

        [Fact]
        public void Gate_Confirmed_Allowed()
        {
            var s = Settings();
            var g = Gate(s);
            g.Confirm(Consent(KiData.Names | KiData.Sentence));
            Assert.Equal(KiGateResult.Allowed, g.Check(KiFeature.Pattern, KiData.Names | KiData.Sentence, true, null));
            Assert.Equal(KiGateResult.Allowed, g.Check(KiFeature.Pattern, KiData.Sentence, true, null));   // weniger Daten: gedeckt
            // je Funktion: die andere Funktion fragt weiter
            Assert.Equal(KiGateResult.NeedsConsent, g.Check(KiFeature.Palette, KiData.Sentence, true, null));

            // gespeichert in ki-consent.json: ein neuer Wächter (anderer Prozess) kennt die Zustimmung
            Assert.True(File.Exists(Path.Combine(_dir, KiGate.ConsentFile)));
            Assert.Equal(KiGateResult.Allowed, Gate(s).Check(KiFeature.Pattern, KiData.Names, true, null));

            // eine zweite Zustimmung derselben Funktion erweitert die erste, statt sie zu ersetzen
            g.Confirm(Consent(KiData.Content));
            Assert.Equal(KiGateResult.Allowed, Gate(s).Check(KiFeature.Pattern, KiData.Names | KiData.Content, true, null));

            g.Revoke(KiFeature.Pattern, null);
            Assert.Equal(KiGateResult.NeedsConsent, Gate(s).Check(KiFeature.Pattern, KiData.Names, true, null));
        }

        [Fact]
        public void Gate_ExtendedData_NeedsConsentAgain()
        {
            var g = Gate(Settings());
            g.Confirm(Consent(KiData.Names));
            Assert.Equal(KiGateResult.Allowed, g.Check(KiFeature.Pattern, KiData.Names, true, null));
            Assert.Equal(KiGateResult.NeedsConsent, g.Check(KiFeature.Pattern, KiData.Names | KiData.Content, true, null));
            Assert.Equal(KiGateResult.NeedsConsent, g.Check(KiFeature.Pattern, KiData.Images, true, null));
        }

        [Fact]
        public void Gate_OtherProvider_NeedsConsentAgain()
        {
            var s = Settings();
            var g = Gate(s);
            g.Confirm(Consent(KiData.Names));
            s.Routes[KiFeature.Pattern].ProviderId = "ollama";
            Assert.Equal(KiGateResult.NeedsConsent, g.Check(KiFeature.Pattern, KiData.Names, true, null));
            s.Routes[KiFeature.Pattern].ProviderId = "claude";
            Assert.Equal(KiGateResult.Allowed, g.Check(KiFeature.Pattern, KiData.Names, true, null));
            // Route auf einen Anbieter, den es nicht (mehr) gibt
            s.Routes[KiFeature.Pattern].ProviderId = "weg";
            Assert.Equal(KiGateResult.NotConfigured, g.Check(KiFeature.Pattern, KiData.Names, true, null));
        }

        [Fact]
        public void Gate_AskEveryTime()
        {
            var s = Settings(askEveryTime: true);
            var g = Gate(s);
            Assert.Equal(KiGateResult.NeedsConsent, g.Check(KiFeature.Pattern, KiData.Names, true, null));
            g.Confirm(Consent(KiData.Names));
            Assert.Equal(KiGateResult.NeedsConsent, g.Check(KiFeature.Pattern, KiData.Names, true, null));
            Assert.Equal(KiGateResult.NeedsConsent, g.Check(KiFeature.Pattern, KiData.Names, true, null));

            // R23: auch ohne Fenster – trotz gespeicherter Job-Zustimmung wird nichts gesendet
            g.Confirm(Consent(KiData.Names, job: "job-a"));
            Assert.Equal(KiGateResult.Denied, g.Check(KiFeature.Pattern, KiData.Names, false, "job-a"));
            Assert.Equal(KiGateResult.NeedsConsent, g.Check(KiFeature.Pattern, KiData.Names, true, "job-a"));
            s.Routes[KiFeature.Pattern].AskEveryTime = false;
            Assert.Equal(KiGateResult.Allowed, g.Check(KiFeature.Pattern, KiData.Names, false, "job-a"));
        }

        [Fact]
        public void Gate_NonInteractive_WithoutJobConsent_Denied()
        {
            var g = Gate(Settings());
            Assert.Equal(KiGateResult.Denied, g.Check(KiFeature.Pattern, KiData.Names, false, "job-a"));
            Assert.Equal(KiGateResult.Denied, g.Check(KiFeature.Pattern, KiData.Names, false, null));
            // eine Zustimmung im Fenster gilt nicht für Läufe ohne Fenster
            g.Confirm(Consent(KiData.Names));
            Assert.Equal(KiGateResult.Denied, g.Check(KiFeature.Pattern, KiData.Names, false, "job-a"));
            Assert.Equal(KiGateResult.Denied, g.Check(KiFeature.Pattern, KiData.Names, false, null));
            // die Zustimmung eines anderen Auftrags auch nicht
            g.Confirm(Consent(KiData.Names, job: "job-b"));
            Assert.Equal(KiGateResult.Denied, g.Check(KiFeature.Pattern, KiData.Names, false, "job-a"));
        }

        [Fact]
        public void Gate_NonInteractive_WithJobConsent_Allowed()
        {
            var s = Settings();
            var g = Gate(s);
            g.Confirm(Consent(KiData.Content | KiData.Hints, job: "job-a"));
            Assert.Equal(KiGateResult.Allowed, g.Check(KiFeature.Pattern, KiData.Content | KiData.Hints, false, "job-a"));
            // ein späterer Prozess ohne Fenster liest die Zustimmung aus der Datei
            Assert.Equal(KiGateResult.Allowed, Gate(s).Check(KiFeature.Pattern, KiData.Content, false, "job-a"));
            // mehr Datenarten als zugestimmt: nicht senden
            Assert.Equal(KiGateResult.Denied, g.Check(KiFeature.Pattern, KiData.Content | KiData.Images, false, "job-a"));
            // anderer Anbieter: nicht senden
            s.Routes[KiFeature.Pattern].ProviderId = "ollama";
            Assert.Equal(KiGateResult.Denied, g.Check(KiFeature.Pattern, KiData.Content, false, "job-a"));
            s.Routes[KiFeature.Pattern].ProviderId = "claude";
            // die Job-Zustimmung erlaubt nichts im Fenster ohne diesen Auftrag
            Assert.Equal(KiGateResult.NeedsConsent, g.Check(KiFeature.Pattern, KiData.Content, true, null));

            // im Fenster (anderer Prozess) widerrufen: der laufende Auftrag sieht es bei der nächsten Prüfung
            Gate(s).Revoke(KiFeature.Pattern, "job-a");
            Assert.Equal(KiGateResult.Denied, g.Check(KiFeature.Pattern, KiData.Content, false, "job-a"));
            Assert.Equal(KiGateResult.Denied, Gate(s).Check(KiFeature.Pattern, KiData.Content, false, "job-a"));
        }

        /// <summary>
        /// Ein Anbieter hat ein anderes Ziel (Task 14): die Zustimmungen der Jobs dieser Funktion zurücknehmen – auf Wunsch nur die für diesen
        /// Anbieter; die Zustimmungen im Fenster, anderer Funktionen und (mit Anbieter) anderer Anbieter bleiben. Auch ein anderer Prozess sieht es.
        /// </summary>
        [Fact]
        public void Gate_RevokeAllJobs_OnlyJobConsentsOfFeature()
        {
            var s = Settings();
            s.Routes[KiFeature.Inbox] = new KiRoute { ProviderId = "claude" };
            var g = Gate(s);
            g.Confirm(Consent(KiData.Content, job: "job-a", f: KiFeature.Inbox));
            g.Confirm(Consent(KiData.Content, job: "job-b", f: KiFeature.Inbox));
            g.Confirm(Consent(KiData.Content, provider: "ollama", job: "job-c", f: KiFeature.Inbox));
            g.Confirm(Consent(KiData.Content, f: KiFeature.Inbox));                 // im Fenster
            g.Confirm(Consent(KiData.Names, job: "job-a"));                         // andere Funktion
            Assert.Equal(KiGateResult.Allowed, g.Check(KiFeature.Inbox, KiData.Content, false, "job-a"));

            // nur die des Anbieters „claude“
            g.RevokeAllJobs(KiFeature.Inbox, "claude");
            Assert.Equal(KiGateResult.Denied, Gate(s).Check(KiFeature.Inbox, KiData.Content, false, "job-a"));
            Assert.Equal(KiGateResult.Denied, Gate(s).Check(KiFeature.Inbox, KiData.Content, false, "job-b"));
            var rest = Store().Load<System.Collections.Generic.List<KiConsent>>(KiGate.ConsentFile)!;
            Assert.Contains(rest, c => c.JobId == "job-c" && c.ProviderId == "ollama");
            Assert.Contains(rest, c => c.Feature == KiFeature.Inbox && c.JobId == null);
            Assert.Contains(rest, c => c.Feature == KiFeature.Pattern && c.JobId == "job-a");
            Assert.Equal(KiGateResult.Allowed, g.Check(KiFeature.Pattern, KiData.Names, false, "job-a"));

            // ohne Anbieter: alle Aufträge der Funktion
            g.RevokeAllJobs(KiFeature.Inbox);
            rest = Store().Load<System.Collections.Generic.List<KiConsent>>(KiGate.ConsentFile)!;
            Assert.DoesNotContain(rest, c => c.Feature == KiFeature.Inbox && c.JobId != null);
            Assert.Contains(rest, c => c.Feature == KiFeature.Inbox && c.JobId == null);
            Assert.Contains(rest, c => c.Feature == KiFeature.Pattern && c.JobId == "job-a");

            // nicht speicherbar: IOException, nichts geändert
            var readOnly = new KiGate(s, new SettingsStore(new SettingsPlace(_dir, false, false, null)), Ledger());
            Assert.Throws<IOException>(() => readOnly.RevokeAllJobs(KiFeature.Pattern));
            Assert.Equal(KiGateResult.Allowed, g.Check(KiFeature.Pattern, KiData.Names, false, "job-a"));
        }

        [Fact]
        public void Gate_BrokenConsentFile_KeptOnce_AsksAgain()
        {
            File.WriteAllText(Path.Combine(_dir, KiGate.ConsentFile), "[ kaputt");
            var g = Gate(Settings());
            for (int i = 0; i < 5; i++)
            {
                Assert.Equal(KiGateResult.NeedsConsent, g.Check(KiFeature.Pattern, KiData.Names, true, null));
                Assert.Equal(KiGateResult.Denied, g.Check(KiFeature.Pattern, KiData.Names, false, "job-a"));
            }
            // genau eine Sicherung, nicht eine je Prüfung
            Assert.Single(Directory.GetFiles(_dir, "ki-consent.defekt*.json"));

            g.Confirm(Consent(KiData.Names));
            Assert.Equal(KiGateResult.Allowed, Gate(Settings()).Check(KiFeature.Pattern, KiData.Names, true, null));
            Assert.Single(Directory.GetFiles(_dir, "ki-consent.defekt*.json"));
        }

        [Fact]
        public void Gate_LimitReached()
        {
            var s = Settings(limit: 1.00m);
            var g = Gate(s);
            g.Confirm(Consent(KiData.Names));
            g.Confirm(Consent(KiData.Names, job: "job-a"));
            var ledger = Ledger();
            ledger.Add("claude", "claude-opus-5-5", new KiUsage(100_000, 0, 0), 0.40m);
            Assert.Equal(KiGateResult.Allowed, g.Check(KiFeature.Pattern, KiData.Names, true, null));
            Assert.Equal(KiGateResult.Allowed, g.Check(KiFeature.Pattern, KiData.Names, false, "job-a"));

            ledger.Add("claude", "claude-opus-5-5", new KiUsage(150_000, 0, 0), 0.60m);   // zusammen 1,00 = Limit
            Assert.Equal(KiGateResult.LimitReached, g.Check(KiFeature.Pattern, KiData.Names, true, null));
            Assert.Equal(KiGateResult.LimitReached, g.Check(KiFeature.Pattern, KiData.Names, false, "job-a"));
            // erreicht und ohne Zustimmung: im Fenster zuerst das Limit (die Rückfrage zeigt beides), ohne Fenster bleibt es abgelehnt
            Assert.Equal(KiGateResult.LimitReached, g.Check(KiFeature.Palette, KiData.Names, true, null));
            Assert.Equal(KiGateResult.Denied, g.Check(KiFeature.Palette, KiData.Names, false, "job-b"));

            // lokale Modelle kosten nichts: für sie gilt das Limit nicht
            s.Routes[KiFeature.Pattern].ProviderId = "ollama";
            g.Confirm(Consent(KiData.Names, provider: "ollama"));
            Assert.Equal(KiGateResult.Allowed, g.Check(KiFeature.Pattern, KiData.Names, true, null));

            // ohne Limit: nie erreicht
            s.Routes[KiFeature.Pattern].ProviderId = "claude";
            s.MonthlyLimitUsd = null;
            Assert.Equal(KiGateResult.Allowed, g.Check(KiFeature.Pattern, KiData.Names, true, null));
        }

        /// <summary>Kann nicht gespeichert werden: Zustimmen und Widerrufen melden das (IOException), statt nur für diese Sitzung zu gelten.</summary>
        [Fact]
        public void Gate_CannotSave_ConfirmRevokeThrow_NothingChanged()
        {
            // eine früher gespeicherte Zustimmung liegt vor; der Ort ist jetzt nicht mehr beschreibbar
            Gate(Settings()).Confirm(Consent(KiData.Names));
            string file = Path.Combine(_dir, KiGate.ConsentFile);
            string before = File.ReadAllText(file);

            var g = new KiGate(Settings(), new SettingsStore(new SettingsPlace(_dir, false, false, null)), Ledger());
            Assert.Equal(KiGateResult.Allowed, g.Check(KiFeature.Pattern, KiData.Names, true, null));   // lesen geht
            Assert.ThrowsAny<IOException>(() => g.Revoke(KiFeature.Pattern, null));
            Assert.Equal(KiGateResult.Allowed, g.Check(KiFeature.Pattern, KiData.Names, true, null));   // nicht nur scheinbar widerrufen
            Assert.ThrowsAny<IOException>(() => g.Confirm(Consent(KiData.Content)));
            Assert.Equal(KiGateResult.NeedsConsent, g.Check(KiFeature.Pattern, KiData.Content, true, null));
            Assert.Equal(before, File.ReadAllText(file));
        }

        /// <summary>
        /// ki-consent.json ist vorhanden, aber nicht lesbar (gesperrt): Zustimmen und Widerrufen werfen, statt still nichts zu speichern bzw. eine leere
        /// Liste zu speichern; geprüft wird in der Zeit vorsichtig (nichts gesendet). Danach gilt der alte Stand unverändert.
        /// </summary>
        [Fact]
        public void Gate_ConsentFileUnreadable_ConfirmRevokeThrow_NothingLost()
        {
            var s = Settings();
            var g = Gate(s);
            g.Confirm(Consent(KiData.Names));
            g.Confirm(Consent(KiData.Names, job: "job-a"));
            string file = Path.Combine(_dir, KiGate.ConsentFile);
            string before = File.ReadAllText(file);

            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.ThrowsAny<IOException>(() => g.Revoke(KiFeature.Pattern, "job-a"));
                Assert.ThrowsAny<IOException>(() => g.Confirm(Consent(KiData.Content)));
                Assert.ThrowsAny<IOException>(() => Gate(s).Revoke(KiFeature.Pattern, null));
                Assert.Equal(KiGateResult.NeedsConsent, g.Check(KiFeature.Pattern, KiData.Names, true, null));
                Assert.Equal(KiGateResult.Denied, g.Check(KiFeature.Pattern, KiData.Names, false, "job-a"));
            }

            Assert.Equal(before, File.ReadAllText(file));
            Assert.Equal(KiGateResult.Allowed, g.Check(KiFeature.Pattern, KiData.Names, true, null));
            Assert.Equal(KiGateResult.Allowed, g.Check(KiFeature.Pattern, KiData.Names, false, "job-a"));
            Assert.Equal(KiGateResult.NeedsConsent, g.Check(KiFeature.Pattern, KiData.Content, true, null));
            // wieder lesbar: Widerrufen wirkt und ist gespeichert
            g.Revoke(KiFeature.Pattern, "job-a");
            Assert.Equal(KiGateResult.Denied, Gate(s).Check(KiFeature.Pattern, KiData.Names, false, "job-a"));
        }

        // ---- über Prozesse: zwei Wächter auf demselben Einstellungsort stehen für Infobereich- und Fensterprozess ----

        /// <summary>Der Fensterprozess stimmt zu bzw. widerruft: der Infobereich-Prozess sieht es bei der nächsten Prüfung, ohne Neustart.</summary>
        [Fact]
        public void Consent_ConfirmedInOtherProcess_SeenWithoutRestart()
        {
            KiGate window = Gate(Settings()), tray = Gate(Settings());
            Assert.Equal(KiGateResult.Denied, tray.Check(KiFeature.Pattern, KiData.Names, false, "job-a"));
            Assert.Equal(KiGateResult.NeedsConsent, tray.Check(KiFeature.Pattern, KiData.Names, true, null));

            window.Confirm(Consent(KiData.Names, job: "job-a"));
            window.Confirm(Consent(KiData.Names));
            Assert.Equal(KiGateResult.Allowed, tray.Check(KiFeature.Pattern, KiData.Names, false, "job-a"));
            Assert.Equal(KiGateResult.Allowed, tray.Check(KiFeature.Pattern, KiData.Names, true, null));

            window.Revoke(KiFeature.Pattern, "job-a");
            Assert.Equal(KiGateResult.Denied, tray.Check(KiFeature.Pattern, KiData.Names, false, "job-a"));
            Assert.Equal(KiGateResult.Allowed, tray.Check(KiFeature.Pattern, KiData.Names, true, null));

            // und umgekehrt: was der Infobereich-Prozess speichert, gilt im Fenster
            tray.Confirm(Consent(KiData.Content, job: "job-b"));
            Assert.Equal(KiGateResult.Allowed, window.Check(KiFeature.Pattern, KiData.Content, false, "job-b"));
            Assert.Equal(KiGateResult.Allowed, window.Check(KiFeature.Pattern, KiData.Names, true, null));
        }

        /// <summary>
        /// Zwei Prozesse stimmen gleichzeitig zu (je 25 Aufträge): keine Zustimmung geht verloren, keiner bekommt einen Fehler – Lesen, Ändern und
        /// Schreiben geschehen unter der Sperre der Datei, geschrieben wird atomar.
        /// </summary>
        [Fact]
        public async Task Consent_TwoProcessesConfirm_NoneLost()
        {
            const int each = 25;
            KiGate a = Gate(Settings()), b = Gate(Settings());
            using var start = new Barrier(2);
            var errors = new ConcurrentQueue<Exception>();
            void ConfirmAll(KiGate g, string prefix)
            {
                start.SignalAndWait(TimeSpan.FromSeconds(10));
                for (int i = 0; i < each; i++)
                {
                    try { g.Confirm(Consent(KiData.Names, job: prefix + i)); }
                    catch (Exception e) { errors.Enqueue(e); }
                }
            }
            CancellationToken ct = TestContext.Current.CancellationToken;
            await Task.WhenAll(Task.Run(() => ConfirmAll(a, "a-"), ct), Task.Run(() => ConfirmAll(b, "b-"), ct));

            Assert.Empty(errors);
            KiGate fresh = Gate(Settings());
            for (int i = 0; i < each; i++)
            {
                Assert.Equal(KiGateResult.Allowed, fresh.Check(KiFeature.Pattern, KiData.Names, false, "a-" + i));
                Assert.Equal(KiGateResult.Allowed, fresh.Check(KiFeature.Pattern, KiData.Names, false, "b-" + i));
            }
            Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        }

        /// <summary>
        /// A-B-A: Ein anderer Prozess widerruft und stimmt in derselben Sekunde neu zu, die Datei hat danach dieselbe Größe und Änderungszeit
        /// wie vorher. Ein Vergleich über Zeit oder Größe sähe keinen der Wechsel; das Tor liest die Datei vor jeder Prüfung neu.
        /// </summary>
        [Fact]
        public void Consent_RevokedAndReconfirmedWithinSameSecond_Seen()
        {
            KiGate window = Gate(Settings()), tray = Gate(Settings());
            string file = Path.Combine(_dir, KiGate.ConsentFile);
            var when = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
            window.Confirm(new KiConsent(KiFeature.Pattern, "claude", KiData.Names, when, "job-a"));
            File.SetLastWriteTimeUtc(file, when);
            long size = new FileInfo(file).Length;
            Assert.Equal(KiGateResult.Allowed, tray.Check(KiFeature.Pattern, KiData.Names, false, "job-a"));

            // A → B: job-a widerrufen, dafür job-b (gleich lang) – gleiche Größe, gleiche Änderungszeit
            window.Revoke(KiFeature.Pattern, "job-a");
            window.Confirm(new KiConsent(KiFeature.Pattern, "claude", KiData.Names, when, "job-b"));
            File.SetLastWriteTimeUtc(file, when);
            Assert.Equal(size, new FileInfo(file).Length);
            Assert.Equal(KiGateResult.Denied, tray.Check(KiFeature.Pattern, KiData.Names, false, "job-a"));
            Assert.Equal(KiGateResult.Allowed, tray.Check(KiFeature.Pattern, KiData.Names, false, "job-b"));

            // B → A: wieder wie zuerst, in derselben Sekunde
            window.Revoke(KiFeature.Pattern, "job-b");
            window.Confirm(new KiConsent(KiFeature.Pattern, "claude", KiData.Names, when, "job-a"));
            File.SetLastWriteTimeUtc(file, when);
            Assert.Equal(size, new FileInfo(file).Length);
            Assert.Equal(KiGateResult.Allowed, tray.Check(KiFeature.Pattern, KiData.Names, false, "job-a"));
            Assert.Equal(KiGateResult.Denied, tray.Check(KiFeature.Pattern, KiData.Names, false, "job-b"));
        }
    }
}
