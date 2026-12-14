using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Testing;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Der Lauf des Belegeingangs (<see cref="InboxRunner"/>, Konzept 5.1, 5.7–5.9): Schritt 2–3 (<see cref="InboxIntake"/>), Benennung durch
    /// die KI unter der Vorautorisierung des Jobs, automatisches Ablegen sicherer Vorschläge, Protokoll und Zustand – am echten Dateisystem
    /// (Temp-Ordner), PDF-Werkzeuge, KI-Anbieter, Dokumentleser und Uhr als Fälschungen; nie eine echte KI-Anfrage. In der Sprach-Sammlung,
    /// weil Gründe wörtlich verglichen werden.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class InboxRunnerTests : IDisposable
    {
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        const string SafeName = "Stadtwerke Musterstadt - Abrechnung Strom - 261204.pdf";
        const string ArchiveExample = "Stadtwerke Musterstadt - Abrechnung Strom - 251204";

        readonly Env _e = new();

        public void Dispose() => _e.Dispose();

        /// <summary>Dokumentleser für Tests: liefert „Gelesen: &lt;Name&gt;“ oder wirft, was für einen Namen vorgegeben ist; zeichnet jeden Aufruf auf.</summary>
        sealed class FakeReader : IDocumentReader
        {
            readonly List<(string Path, int MaxPages, int MaxChars, bool Images)> _calls = new();

            public Dictionary<string, Exception> Throws { get; } = new(StringComparer.OrdinalIgnoreCase);

            public IReadOnlyList<(string Path, int MaxPages, int MaxChars, bool Images)> Calls { get { lock (_calls) return _calls.ToArray(); } }

            public Task<DocumentContent> ReadAsync(string path, int maxPages, int maxChars, bool imagesIfNoText, CancellationToken ct)
            {
                lock (_calls) _calls.Add((path, maxPages, maxChars, imagesIfNoText));
                if (Throws.TryGetValue(Path.GetFileName(path), out Exception? e)) throw e;
                return Task.FromResult(new DocumentContent("Gelesen: " + Path.GetFileName(path), [], 1, false));
            }
        }

        /// <summary>
        /// Eingang, Archiv (Haus\Strom und Versicherung mit je einem Beleg), Einstellungsort mit Job, Absenderliste, KI (Claude mit Schlüssel,
        /// Route des Belegeingangs, Vorautorisierung und Zustimmung des Jobs), Journal, Ersatz-Papierkorb; Uhr 10.12.2026 12:00 UTC.
        /// </summary>
        sealed class Env : IDisposable
        {
            public readonly TempTree T = new("aitri-runner-");
            public readonly FakeClock Clock = new(new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc));
            public readonly FakePdfTools Pdf = new();
            public readonly FakeKiProvider Ki = new();
            public readonly FakeReader Docs = new();
            public readonly MemorySecretStore Secrets = new();
            public readonly FaultyFileSystem Fs;
            public readonly IPlatform P;
            public readonly UndoPlannerTests.FakeBin Bin;
            public readonly KiSettings KiSettings;
            public readonly KiUsageLedger Ledger;
            public readonly KiGate Gate;
            public readonly KiService Service;
            public readonly JobStore Store;

            /// <summary>Hinweise der Benennung für alle Jobs speichern (naming.json), wie es das Fenster tut.</summary>
            public void SaveHints(string hints)
            {
                var naming = new NamingStore(new SettingsStore(new SettingsPlace(SettingsDir, false, true, null)));
                var (profile, senders) = naming.Load();
                profile.Hints = hints;
                naming.Save(profile, senders);
            }
            public readonly UndoJournal Undo;
            public readonly InboxJob Job;
            public readonly string SettingsDir;

            public Env()
            {
                L.Init("de");
                var win = TestPlatform.Windows();
                Fs = new FaultyFileSystem(win.Fs);
                Bin = new UndoPlannerTests.FakeBin(T.P("korb"));
                var shell = new StubShell(win.Shell) { RecycleFunc = Bin.Recycle, RestoreFunc = Bin.Restore, CanRestoreFunc = Bin.CanRestore };
                P = new TestPlatform(Fs, shell);
                SettingsDir = T.Dir("Einstellungen");

                KiSettings = new KiSettings { Providers = { new KiProviderConfig { Id = "claude", Name = "Claude (Anthropic)", Kind = KiProviderKind.Anthropic } } };
                KiSettings.Routes[KiFeature.Inbox] = new KiRoute { ProviderId = "claude" };
                Secrets.Set(KiService.KeyName("claude"), "sk-test");
                Ledger = new KiUsageLedger(SettingsDir, () => Clock.UtcNow);
                Gate = new KiGate(KiSettings, new SettingsStore(new SettingsPlace(SettingsDir, false, true, null)), Ledger);
                Service = new KiService(KiSettings, Gate, Ledger, _ => Ki, Secrets);
                Store = new JobStore(new SettingsPlace(SettingsDir, false, true, null));
                Undo = new UndoJournal(SettingsDir);

                T.File("Archiv/Haus/Strom/" + ArchiveExample + ".pdf", "alt");
                T.File("Archiv/Versicherung/Musterversicherung - Beitrag - 251201.pdf", "alt");
                Job = new InboxJob { Name = "Belege Test", InputDir = T.Dir("Eingang"), ArchiveRoot = T.P("Archiv") };
                Store.Save(Job, null);
                JobSenders.For(new InboxJob(), JobDir).Add("Stadtwerke Musterstadt GmbH", "Stadtwerke Musterstadt");
                JobSenders.For(new InboxJob(), JobDir).Add("Musterversicherung a.G.", "Musterversicherung");
                Authorize();
            }

            public string JobDir => Store.DirOf(Job.Name);
            public string Transfer => Job.TransferPath();
            public string Input => Job.InputDir;
            public IReadOnlyList<TransferEntry> Entries => new TransferStore(JobDir).Read();
            public TransferEntry Entry(string name) => Entries.Single(e => e.OriginalName == name || Path.GetFileName(e.File) == name);
            public string Version => Job.SettingsVersion(Service.Settings);

            /// <summary>Vorautorisierung, wie das Job-Fenster sie setzt (was der Job jetzt braucht), und die Zustimmung des Jobs im Tor.</summary>
            public void Authorize()
            {
                JobPreauth n = Job.Needs(Service.Settings);
                n.ConfirmedUtc = Clock.UtcNow;
                Job.Preauth = n;
                Gate.Confirm(new KiConsent(KiFeature.Inbox, n.ProviderId, n.Sends, Clock.UtcNow, Job.Id.ToString("N")));
                Save();
            }

            public void Save() => Store.Save(Job, Job.Name);

            public InboxRunner Runner(KiService? ki = null, bool noKi = false, JobStore? store = null)
                => new(P, Pdf, Docs, noKi ? null : ki ?? Service, KiSettings, Undo, store ?? Store, Clock);

            public Task<RunResult> Run(InboxJob? job = null, RunReason reason = RunReason.Manual, InboxRunner? runner = null)
                => (runner ?? Runner()).RunAsync(job ?? Job, reason, Ct);

            /// <summary>Ein Scan im Eingang (eine Minute alt: gilt sofort als fertig geschrieben).</summary>
            public string Scan(string name) => T.File("Eingang/" + name, Content(name), Clock.UtcNow - TimeSpan.FromMinutes(1));

            /// <summary>Ein Beleg im Transfer wie nach einem früheren Lauf: Datei, Eintrag „Proposed“ mit dem Vorschlag.</summary>
            public TransferEntry Proposed(string scan, string name, string folder, string version, bool safe, Marks marks = Marks.None)
            {
                byte[] data = Content(scan);
                string file = T.File("Eingang/Transfer/" + scan, data);
                var e = new TransferEntry
                {
                    File = file, Sha = Sha(data), OriginalName = scan, State = TransferState.Proposed, AddedUtc = Clock.UtcNow, Marks = marks,
                    SettingsVersion = version,
                    Proposal = new Proposal { Name = name, Folder = folder, KiName = name, KiFolder = folder, Reason = "Briefkopf", Safe = safe },
                };
                new TransferStore(JobDir).Update(l => l.Add(e));
                return e;
            }

            /// <summary>Alle Protokolle dieses Jobs hintereinander.</summary>
            public string LogText
            {
                get
                {
                    string dir = Path.Combine(JobDir, RunLog.FolderName);
                    return Directory.Exists(dir) ? string.Join("\n", Directory.GetFiles(dir).OrderBy(f => f, StringComparer.Ordinal).Select(f => File.ReadAllText(f))) : "";
                }
            }

            public void Dispose() => T.Dispose();
        }

        static byte[] Content(string name) => Encoding.UTF8.GetBytes("%PDF-1.7\n% " + name + "\n%%EOF\n");

        static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

        static string Sent(KiRequest r) => r.System + "\n" + string.Join("\n", r.Parts.OfType<KiText>().Select(t => t.Text));

        static string[] Pdfs(string dir)
            => Directory.Exists(dir) ? Directory.GetFiles(dir, "*.pdf").Select(f => Path.GetFileName(f)!).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray() : [];

        /// <summary>Eine Antwort der KI nach Schema; Vorgabe: sicher erkannte Stromabrechnung der Stadtwerke, Ordner Haus\Strom.</summary>
        static string Answer(string sender = "Stadtwerke Musterstadt", string newLong = "", string subject = "Abrechnung Strom", string date = "2026-12-04",
            string precision = "full", string folder = @"Haus\Strom", string certainty = "high")
        {
            var sure = new Dictionary<string, string>
            {
                ["absender"] = certainty, ["betreff"] = certainty, ["datum"] = certainty, ["person"] = "low", ["objekt"] = "low", ["nummer"] = "low",
                ["ordner"] = certainty,
            };
            var a = new Dictionary<string, object>
            {
                ["absender"] = sender, ["neuerAbsenderLang"] = newLong, ["betreff"] = subject, ["datum"] = date, ["datumGenauigkeit"] = precision,
                ["person"] = "", ["objekt"] = "", ["nummer"] = "", ["ordner"] = folder, ["sicherheit"] = sure, ["begruendung"] = "Briefkopf der Stadtwerke",
            };
            return JsonSerializer.Serialize(a);
        }

        static JsonElement Json(string s)
        {
            using var d = JsonDocument.Parse(s);
            return d.RootElement.Clone();
        }

        // ---------- der ganze Lauf ----------

        /// <summary>
        /// Zwei Scans: Schritt 2–3 bringt sie in den Transfer, Schritt 4 fragt die KI je Dokument einmal (ohne Fenster, Text aus
        /// Text\&lt;sha&gt;.txt, Beispiele aus dem Archiv, kein vollständiger Pfad) und legt die geprüften Vorschläge mit der Fassung der
        /// Einstellungen ab; abgelegt wird nichts (Vorschlagsliste). Protokoll mit Vorschlägen und Laufzeile, Zustand mit Zählern.
        /// </summary>
        [Fact]
        public async Task Run_Full_ProposalsLogged_StatusWritten()
        {
            DateTime start = _e.Clock.UtcNow;
            _e.Scan("Scan0001.pdf");
            _e.Scan("Scan0002.pdf");
            _e.Ki.Reply(Answer()).Reply(Answer(subject: "Abrechnung Wasser", folder: @"Haus\Wasser"));

            RunResult r = await _e.Run();

            Assert.Equal(RunOutcome.Done, r.Outcome);
            Assert.Equal((2, 2, 0, 0, 0), (r.ToTransfer, r.Proposed, r.AutoFiled, r.Errors, r.Waiting));
            Assert.Equal((200L, 40L), (r.InputTokens, r.OutputTokens));
            Assert.NotNull(r.CostUsd);
            Assert.True(r.CostUsd > 0m);
            Assert.True(File.Exists(r.LogPath));

            TransferEntry a = _e.Entry("Scan0001.pdf"), b = _e.Entry("Scan0002.pdf");
            Assert.Equal(TransferState.Proposed, a.State);
            Assert.Equal(SafeName, a.Proposal!.Name);
            Assert.Equal(Path.Combine("Haus", "Strom"), a.Proposal.Folder);
            Assert.True(a.Proposal.Safe);
            Assert.Equal(_e.Version, a.SettingsVersion);
            Assert.Null(a.Note);
            Assert.Equal(TransferState.Proposed, b.State);
            Assert.True(b.Proposal!.NewFolder);
            Assert.True(b.Marks.HasFlag(Marks.NewFolder));
            Assert.False(b.Proposal.Safe);
            Assert.Equal(_e.Version, b.SettingsVersion);
            // Vorschlagsliste: nichts abgelegt, kein Ordner angelegt
            Assert.True(File.Exists(a.File));
            Assert.False(Directory.Exists(_e.T.P("Archiv/Haus/Wasser")));
            Assert.Empty(_e.Undo.Recent());

            // eine Anfrage je Dokument, Funktion Belegeingang, ohne Seitenbilder, kein vollständiger Pfad
            Assert.Equal(2, _e.Ki.Calls.Count);
            foreach (FakeKiProvider.Call call in _e.Ki.Calls)
            {
                Assert.Equal(KiFeature.Inbox, call.Request.Feature);
                Assert.Equal(KiData.Content | KiData.Hints | KiData.Names | KiData.FileList, call.Request.Sends);
                Assert.Empty(call.Request.Parts.OfType<KiImage>());
                Assert.DoesNotContain(_e.T.Root, Sent(call.Request), StringComparison.OrdinalIgnoreCase);
                Assert.Equal(("claude-opus-5-5", "medium"), (call.Model, call.Effort));
            }
            Assert.Contains("Text von Scan0001.pdf", Sent(_e.Ki.Calls[0].Request));
            Assert.Contains("Text von Scan0002.pdf", Sent(_e.Ki.Calls[1].Request));
            Assert.Contains(ArchiveExample, Sent(_e.Ki.Calls[0].Request));   // Beispiel aus dem Archivbestand
            Assert.Empty(_e.Docs.Calls);   // Text aus Text\<sha>.txt, nicht neu gelesen
            Assert.True(File.Exists(Path.Combine(_e.JobDir, ArchiveIndex.FileName)));

            string log = _e.LogText;
            Assert.Contains(SafeName, log);
            Assert.Contains("Stadtwerke Musterstadt - Abrechnung Wasser - 261204.pdf", log);
            string last = File.ReadAllLines(r.LogPath!).Last();
            Assert.Contains(";" + L.T("Lauf") + ";", last);
            Assert.Contains("200", last);
            Assert.Contains("40", last);

            JobStatus s = JobStatus.Load(_e.JobDir);
            Assert.Equal(start, s.LastRunUtc);
            Assert.Equal(nameof(RunOutcome.Done), s.LastOutcome);
            Assert.Equal(r.Summary, s.LastSummary);
            Assert.Equal((2, 0, false), (s.Pending, s.Errors, s.Notified));
            Assert.Contains("2", r.Summary);
        }

        // ---------- Schritt 4 entfällt ----------

        /// <summary>Ohne Vorautorisierung (oder ohne Zustimmung des Jobs im Tor) wird nichts gesendet: KiSkipped „Zustimmung fehlt“, die Dateien warten.</summary>
        [Fact]
        public async Task Run_NoPreauth_StopsBeforeStep4_FilesWait()
        {
            _e.Job.Preauth = null;
            _e.Save();
            _e.Scan("Scan0001.pdf");

            RunResult r = await _e.Run();

            Assert.Equal(RunOutcome.KiSkipped, r.Outcome);
            Assert.Equal((1, 0, 0, 1), (r.ToTransfer, r.Proposed, r.Errors, r.Waiting));
            Assert.Empty(_e.Ki.Calls);
            TransferEntry e = Assert.Single(_e.Entries);
            Assert.Equal(TransferState.New, e.State);
            Assert.True(File.Exists(e.File));
            Assert.Contains(L.T("Zustimmung fehlt"), r.Summary);
            Assert.Contains(L.T("Zustimmung fehlt"), _e.LogText);
            JobStatus s = JobStatus.Load(_e.JobDir);
            Assert.Equal((nameof(RunOutcome.KiSkipped), 1, false), (s.LastOutcome, s.Pending, s.Notified));

            // Vorautorisierung gespeichert, aber die Zustimmung des Jobs im Tor zurückgenommen: ebenso
            _e.Authorize();
            _e.Gate.Revoke(KiFeature.Inbox, _e.Job.Id.ToString("N"));
            r = await _e.Run();
            Assert.Equal(RunOutcome.KiSkipped, r.Outcome);
            Assert.Contains(L.T("Zustimmung fehlt"), r.Summary);
            Assert.Empty(_e.Ki.Calls);
            Assert.Equal(TransferState.New, Assert.Single(_e.Entries).State);
        }

        /// <summary>Ohne KI-Anbieter (kein Dienst, kein Schlüssel) laufen Prüfung und Texterkennung trotzdem; die Dateien warten im Transfer.</summary>
        [Fact]
        public async Task Run_NoProvider_Steps2And3Run()
        {
            string scan = _e.Scan("Scan0001.pdf");

            RunResult r = await _e.Run(runner: _e.Runner(noKi: true));

            Assert.Equal(RunOutcome.KiSkipped, r.Outcome);
            Assert.Equal((1, 0, 1), (r.ToTransfer, r.Proposed, r.Waiting));
            Assert.False(File.Exists(scan));
            Assert.Equal(["Scan0001.pdf"], Pdfs(_e.Transfer));
            Assert.Equal(TransferState.New, Assert.Single(_e.Entries).State);
            Assert.Contains(L.T("kein KI-Anbieter"), r.Summary);
            Assert.Contains(L.T("kein KI-Anbieter"), _e.LogText);

            // Dienst da, aber ohne Schlüssel: ebenso
            _e.Secrets.Set(KiService.KeyName("claude"), null);
            _e.Scan("Scan0002.pdf");
            r = await _e.Run();
            Assert.Equal(RunOutcome.KiSkipped, r.Outcome);
            Assert.Equal(1, r.ToTransfer);
            Assert.Equal(2, r.Waiting);
            Assert.Contains(L.T("kein KI-Anbieter"), r.Summary);
            Assert.Empty(_e.Ki.Calls);
        }

        /// <summary>Monatslimit erreicht: der Lauf stoppt vor Schritt 4, die Dateien bleiben texterkannt im Transfer.</summary>
        [Fact]
        public async Task Run_LimitReached_StopsBeforeStep4()
        {
            _e.KiSettings.MonthlyLimitUsd = 1m;
            _e.Ledger.Add("claude", "claude-opus-5-5", new KiUsage(1, 1, 0), 5m);
            _e.Scan("Scan0001.pdf");

            RunResult r = await _e.Run();

            Assert.Equal(RunOutcome.KiSkipped, r.Outcome);
            Assert.Equal((1, 0), (r.ToTransfer, r.Proposed));
            Assert.Empty(_e.Ki.Calls);
            Assert.Equal(TransferState.New, Assert.Single(_e.Entries).State);
            Assert.Equal(["Scan0001.pdf"], Pdfs(_e.Transfer));
            Assert.Contains(L.T("Monatslimit erreicht"), r.Summary);
            Assert.DoesNotContain(KiGate.LedgerDamagedMessage, r.Summary);
            Assert.Contains(L.T("Monatslimit erreicht"), JobStatus.Load(_e.JobDir).LastSummary);
            Assert.Equal(L.T("Monatslimit erreicht – Belege warten im Transferordner"), JobStatus.Load(_e.JobDir).Notice);
        }

        /// <summary>
        /// Meldung nach dem Lauf (Konzept 5.1): ihr Text steht im Zustand (ohne Jobnamen, Infobereich und Hauptfenster setzen ihn davor). „Noch
        /// nicht gemeldet“ wird nur gesetzt, wenn die Meldung anders ist als die gespeicherte oder der Lauf etwas Neues brachte – dieselbe Meldung
        /// ohne Neues kommt nicht bei jedem Lauf (Zeitplan) wieder.
        /// </summary>
        [Fact]
        public async Task Run_Notice_TextPerCase_RepeatedOnlyWithNews()
        {
            // Zustimmung fehlt (Text wie im Konzept)
            _e.Job.Preauth = null;
            _e.Save();
            _e.Scan("Scan0001.pdf");
            await _e.Run();
            JobStatus s = JobStatus.Load(_e.JobDir);
            Assert.Equal(L.T("Zustimmung fehlt – Belege warten im Transferordner"), s.Notice);
            Assert.False(s.Notified);

            // gezeigt; der nächste Lauf bringt nichts Neues: bleibt gemeldet
            JobStatus.MarkNotified(_e.JobDir, s.Notice);
            Assert.True(JobStatus.Load(_e.JobDir).Notified);
            await _e.Run();
            s = JobStatus.Load(_e.JobDir);
            Assert.Equal(L.T("Zustimmung fehlt – Belege warten im Transferordner"), s.Notice);
            Assert.True(s.Notified);

            // ein neuer Scan: wieder zu melden
            _e.Scan("Scan0002.pdf");
            await _e.Run();
            Assert.False(JobStatus.Load(_e.JobDir).Notified);

            // mit Zustimmung: zwei Vorschläge warten auf Freigabe
            _e.Authorize();
            _e.Ki.Reply(Answer()).Reply(Answer(subject: "Abrechnung Wasser", folder: @"Haus\Wasser"));
            JobStatus.MarkNotified(_e.JobDir, JobStatus.Load(_e.JobDir).Notice);
            await _e.Run();
            s = JobStatus.Load(_e.JobDir);
            Assert.Equal(L.F("{0} Belege warten auf Freigabe", 2), s.Notice);
            Assert.False(s.Notified);

            // gemeldet wird nur die Meldung, die noch gespeichert ist (eine neuere bleibt ungemeldet)
            JobStatus.MarkNotified(_e.JobDir, "eine ältere Meldung");
            Assert.False(JobStatus.Load(_e.JobDir).Notified);

            // nichts mehr offen (die Belege sind aus dem Transferordner verschwunden): nichts zu melden
            foreach (string f in Directory.GetFiles(_e.Transfer, "*.pdf")) File.Delete(f);
            await _e.Run();
            s = JobStatus.Load(_e.JobDir);
            Assert.Equal("", s.Notice);
            Assert.True(s.Notified);
        }

        /// <summary>Wird das Limit während des Laufs erreicht, bleibt der Rest unbenannt im Transfer (nichts mehr gesendet).</summary>
        [Fact]
        public async Task Run_LimitReachedMidRun_RestSkipped()
        {
            _e.KiSettings.MonthlyLimitUsd = 1m;
            _e.Scan("Scan0001.pdf");
            _e.Scan("Scan0002.pdf");
            _e.Scan("Scan0003.pdf");
            _e.Ki.Reply(Answer(), new KiUsage(1_000_000, 0, 0));   // 4 USD: danach ist das Limit erreicht

            RunResult r = await _e.Run();

            Assert.Equal(RunOutcome.KiSkipped, r.Outcome);
            Assert.Equal((3, 1, 2), (r.ToTransfer, r.Proposed, r.Waiting));
            Assert.Single(_e.Ki.Calls);
            Assert.Equal(TransferState.Proposed, _e.Entry("Scan0001.pdf").State);
            Assert.Equal(TransferState.New, _e.Entry("Scan0002.pdf").State);
            Assert.Equal(TransferState.New, _e.Entry("Scan0003.pdf").State);
            Assert.Contains(L.T("Monatslimit erreicht"), r.Summary);
            Assert.Contains(L.T("übersprungen"), _e.LogText);
        }

        /// <summary>Beschädigte Verbrauchsdatei mit Monatslimit: KiSkipped mit genau diesem Grund (nicht „Monatslimit erreicht“), die Dateien warten.</summary>
        [Fact]
        public async Task Run_LedgerDamaged_KiSkipped_FilesWait()
        {
            _e.KiSettings.MonthlyLimitUsd = 100m;
            File.WriteAllText(Path.Combine(_e.SettingsDir, KiUsageLedger.FileName(_e.Clock.UtcNow)), "{ kaputt");
            _e.Scan("Scan0001.pdf");

            RunResult r = await _e.Run();

            Assert.Equal(RunOutcome.KiSkipped, r.Outcome);
            Assert.Empty(_e.Ki.Calls);
            Assert.Equal(TransferState.New, Assert.Single(_e.Entries).State);
            Assert.Contains(KiGate.LedgerDamagedMessage, r.Summary);
            Assert.DoesNotContain(L.T("Monatslimit erreicht"), r.Summary);
            Assert.Contains(KiGate.LedgerDamagedMessage, _e.LogText);
            Assert.Equal("{ kaputt", File.ReadAllText(Path.Combine(_e.SettingsDir, KiUsageLedger.FileName(_e.Clock.UtcNow))));
        }

        /// <summary>Ist das Archiv nicht erreichbar, wird nichts gesendet (die Vorschläge ließen sich nicht prüfen): KiSkipped, die Dateien warten.</summary>
        [Fact]
        public async Task Run_ArchiveUnreachable_NothingSent_FilesWait()
        {
            Directory.Delete(_e.Job.ArchiveRoot, recursive: true);
            _e.Scan("Scan0001.pdf");

            RunResult r = await _e.Run();

            Assert.Equal(RunOutcome.KiSkipped, r.Outcome);
            Assert.Equal((1, 0, 1), (r.ToTransfer, r.Proposed, r.Waiting));
            Assert.Empty(_e.Ki.Calls);
            Assert.Equal(TransferState.New, Assert.Single(_e.Entries).State);
            Assert.Contains("1 Beleg wartet im Transferordner", r.Summary);
            Assert.Contains(L.F("Archiv nicht lesbar: {0}", "").TrimEnd(), r.Summary);
            Assert.Contains(L.T("übersprungen"), _e.LogText);
            Assert.False(File.Exists(Path.Combine(_e.JobDir, ArchiveIndex.FileName)));
        }

        /// <summary>
        /// Abbruch während einer Anfrage: OperationCanceledException, das Protokoll sagt es, der Eintrag bleibt „New“, der Zustand bleibt der des
        /// letzten ganzen Laufs, die Laufsperre ist wieder frei.
        /// </summary>
        [Fact]
        public async Task Run_Cancelled_Logged_StatusUntouched_LockFreed()
        {
            _e.Scan("Scan0001.pdf");
            _e.Ki.WaitBefore = new TaskCompletionSource().Task;   // die Anfrage hängt, bis abgebrochen wird
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);

            Task<RunResult> run = _e.Runner().RunAsync(_e.Job, RunReason.Manual, cts.Token);
            for (int i = 0; i < 500 && _e.Ki.Calls.Count == 0; i++) await Task.Delay(10, Ct);
            Assert.Single(_e.Ki.Calls);
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
            Assert.Contains(L.T("abgebrochen"), _e.LogText);
            Assert.Equal(TransferState.New, Assert.Single(_e.Entries).State);
            Assert.False(File.Exists(Path.Combine(_e.JobDir, JobStatus.FileName)));
            using (IDisposable? again = RunLock.TryAcquire(_e.JobDir)) Assert.NotNull(again);
        }

        // ---------- Antworten ----------

        /// <summary>Ablehnung und unbrauchbare Antwort: der Eintrag bleibt „New“ mit Notiz, der Lauf geht weiter; gebucht wird trotzdem.</summary>
        [Fact]
        public async Task Run_Refusal_EntryStaysNew_Continues()
        {
            _e.Scan("Scan0001.pdf");
            _e.Scan("Scan0002.pdf");
            _e.Scan("Scan0003.pdf");
            _e.Ki.Refuse("Die KI hat abgelehnt (Test)").Reply("{}").Reply(Answer());

            RunResult r = await _e.Run();

            Assert.Equal(RunOutcome.DoneWithErrors, r.Outcome);
            Assert.Equal((3, 1, 2, 2), (r.ToTransfer, r.Proposed, r.Errors, r.Waiting));
            Assert.Equal(3, _e.Ki.Calls.Count);
            TransferEntry a = _e.Entry("Scan0001.pdf"), b = _e.Entry("Scan0002.pdf"), c = _e.Entry("Scan0003.pdf");
            Assert.Equal((TransferState.New, L.T("Die KI hat die Anfrage abgelehnt.")), (a.State, a.Note));   // fester Text (Minor 15)
            Assert.Equal(TransferState.New, b.State);
            Assert.False(string.IsNullOrEmpty(b.Note));
            Assert.Null(a.Proposal);
            Assert.Equal(TransferState.Proposed, c.State);
            Assert.Equal(3, Assert.Single(_e.Ledger.Month(_e.Clock.UtcNow)).Requests);
            Assert.Contains(L.T("Die KI hat die Anfrage abgelehnt."), _e.LogText);
            Assert.DoesNotContain("Die KI hat abgelehnt (Test)", _e.LogText);
            Assert.Equal(3, JobStatus.Load(_e.JobDir).Pending);
            // bezahlt ohne brauchbaren Vorschlag: je ein Versuch (R30); der Vorschlag beginnt bei null
            Assert.Equal((1, 1, 0), (a.KiAttempts, b.KiAttempts, c.KiAttempts));
        }

        /// <summary>
        /// Minor 15: Der Text einer Ablehnung der KI kann Inhalt des Dokuments wiedergeben – er geht nie wörtlich in Protokoll oder Notiz. Dort
        /// steht ein fester Text, höchstens mit der Kategorie des Anbieters (nur, wenn sie ein schlichtes Kennwort ist); eine unbrauchbare Antwort
        /// bekommt ebenso einen festen Text.
        /// </summary>
        [Fact]
        public async Task Run_RefusalText_NeverVerbatim_FixedTextAndCategory()
        {
            const string Echo = "Ich kann die Rechnung von Max Mustermann, IBAN DE02 1203 0000 0000 2020 51, nicht benennen.";
            _e.Scan("Scan0001.pdf");
            _e.Scan("Scan0002.pdf");
            _e.Scan("Scan0003.pdf");
            _e.Ki.Refuse(Echo, category: "cyber")
                .Refuse(Echo, category: "Max Mustermann DE02")
                .Enqueue((_, model) => new KiResult(null, _e.Ki.DefaultUsage, model, Echo));   // unbrauchbar, Text vom Anbieter

            await _e.Run();

            Assert.Equal(L.F("Die KI hat die Anfrage abgelehnt (Kategorie: {0}).", "cyber"), _e.Entry("Scan0001.pdf").Note);
            Assert.Equal(L.T("Die KI hat die Anfrage abgelehnt."), _e.Entry("Scan0002.pdf").Note);
            Assert.Equal(L.T("Die KI hat keine gültige Antwort im verlangten Format geliefert."), _e.Entry("Scan0003.pdf").Note);
            Assert.DoesNotContain("Mustermann", _e.LogText);
            Assert.DoesNotContain("DE02", _e.LogText);
            Assert.All(_e.Entries, e => Assert.DoesNotContain("Mustermann", e.Note ?? ""));
        }

        /// <summary>
        /// I3: Mit „Jedes Mal fragen“ sendet der Belegeingang nie an die KI – auch nicht aus dem Fenster. Lauf und „Neu vorschlagen“ sagen genau
        /// das, nicht „Zustimmung fehlt“ bzw. „keine Zustimmung gespeichert“ (eine Zustimmung, die sich gar nicht erteilen ließe).
        /// </summary>
        [Fact]
        public async Task AskEveryTime_OwnReason_NotMissingConsent()
        {
            _e.KiSettings.Routes[KiFeature.Inbox] = new KiRoute { ProviderId = "claude", AskEveryTime = true };
            string scan = _e.Scan("Scan0001.pdf");

            RunResult r = await _e.Run();

            Assert.Equal(RunOutcome.KiSkipped, r.Outcome);
            Assert.Empty(_e.Ki.Calls);
            Assert.Contains(L.F("{0} – 1 Beleg wartet im Transferordner", L.T("„Jedes Mal fragen“: keine Anfrage an die KI")), r.Summary);
            Assert.DoesNotContain(L.T("Zustimmung fehlt"), r.Summary);
            JobStatus s = JobStatus.Load(_e.JobDir);
            Assert.Equal(L.T("„Jedes Mal fragen“: der Belegeingang sendet nicht an die KI – Belege warten im Transferordner auf Benennung von Hand"), s.Notice);

            TransferEntry e = Assert.Single(_e.Entries);
            KiBlockedException x = await Assert.ThrowsAsync<KiBlockedException>(() => _e.Runner().ProposeAsync(_e.Job, [e.File], null, Ct));
            Assert.Equal(InboxRunner.AskEveryTimeText, x.Message);
            Assert.Equal("Mit ‚Jedes Mal fragen‘ sendet der Belegeingang nie an die KI – auch nicht aus dem Fenster. Belege lassen sich von Hand benennen.",
                InboxRunner.AskEveryTimeText);
            Assert.Empty(_e.Ki.Calls);
        }

        /// <summary>
        /// R30: Lieferte die KI dreimal keinen brauchbaren Vorschlag, fragt ein Lauf für diesen Beleg nicht mehr von selbst (Hinweis am Eintrag,
        /// in der Zusammenfassung); „Neu vorschlagen“ geht weiter und setzt die Zahl mit einem Vorschlag zurück.
        /// </summary>
        [Fact]
        public async Task Run_ThreeUnusableAnswers_NotRetriedAutomatically_ProposeResets()
        {
            string exhausted = L.T("Die KI lieferte dreimal keinen brauchbaren Vorschlag – bitte von Hand benennen oder ‚Neu vorschlagen‘.");
            _e.Scan("Scan0001.pdf");
            _e.Ki.Refuse("Abgelehnt (Test)");
            await _e.Run();
            _e.Ki.Reply("{}");
            await _e.Run();
            TransferEntry e = Assert.Single(_e.Entries);
            Assert.Equal(2, e.KiAttempts);
            Assert.NotEqual(exhausted, e.Note);

            _e.Ki.Refuse("Abgelehnt (Test)");
            RunResult third = await _e.Run();
            e = Assert.Single(_e.Entries);
            Assert.Equal((TransferState.New, 3), (e.State, e.KiAttempts));
            Assert.Equal(exhausted, e.Note);
            Assert.Equal(RunOutcome.DoneWithErrors, third.Outcome);
            Assert.Contains(exhausted, _e.LogText);
            Assert.Equal(3, _e.Ki.Calls.Count);

            // der vierte Lauf fragt nicht mehr (keine Antwort vorgegeben: ein Aufruf würde scheitern) – kein Fehler, aber gesagt
            RunResult fourth = await _e.Run();
            Assert.Equal(3, _e.Ki.Calls.Count);
            Assert.Equal(RunOutcome.Done, fourth.Outcome);
            Assert.Equal((0, 0, 1), (fourth.Proposed, fourth.Errors, fourth.Waiting));
            Assert.Contains("drei Versuchen", fourth.Summary);
            Assert.Equal(3, Assert.Single(_e.Entries).KiAttempts);

            // von Hand „Neu vorschlagen“: geht, setzt zurück
            _e.Ki.Reply(Answer());
            TransferEntry x = Assert.Single(await _e.Runner().ProposeAsync(_e.Job, [e.File], null, Ct));
            Assert.Equal((TransferState.Proposed, 0), (x.State, x.KiAttempts));
            Assert.Null(x.Note);
            Assert.Equal(4, _e.Ki.Calls.Count);
        }

        /// <summary>Lässt sich das Ziel bei der Prüfung nicht lesen (FsException aus Stat), bleibt der Eintrag „New“ mit Notiz; der Lauf geht weiter.</summary>
        [Fact]
        public async Task Run_ProposalCheckFsException_EntryStaysNew_Continues()
        {
            _e.Scan("Scan0001.pdf");
            _e.Scan("Scan0002.pdf");
            _e.Ki.Reply(Answer()).Reply(Answer(subject: "Abrechnung Gas"));
            _e.Fs.BeforeCall = (method, path) =>
            {
                if (method == "Stat" && path.EndsWith(SafeName, StringComparison.OrdinalIgnoreCase))
                    throw new FsException(FsError.Other, path, "Netzlaufwerk antwortet nicht (Test)");
            };

            RunResult r = await _e.Run();

            Assert.Equal(RunOutcome.DoneWithErrors, r.Outcome);
            Assert.Equal((1, 1), (r.Proposed, r.Errors));
            TransferEntry a = _e.Entry("Scan0001.pdf"), b = _e.Entry("Scan0002.pdf");
            Assert.Equal((TransferState.New, "Netzlaufwerk antwortet nicht (Test)"), (a.State, a.Note));
            Assert.Equal(0, a.KiAttempts);   // die Antwort war brauchbar – kein Versuch der KI verbraucht
            Assert.Equal(TransferState.Proposed, b.State);
            Assert.Equal("Stadtwerke Musterstadt - Abrechnung Gas - 261204.pdf", b.Proposal!.Name);
            Assert.Contains("Netzlaufwerk antwortet nicht (Test)", _e.LogText);
        }

        /// <summary>
        /// Ändern sich die KI-Einstellungen (ki.json) während des Laufs, wird mit ihnen nicht weiter gesendet: der Lauf ändert sich nicht, der
        /// Rest wartet („Einstellungen geändert“).
        /// </summary>
        [Fact]
        public async Task Run_KiSettingsChangedMidRun_RestNotSent()
        {
            _e.Scan("Scan0001.pdf");
            _e.Scan("Scan0002.pdf");
            _e.Ki.Enqueue((_, model) =>
            {
                KiSettings next = _e.Service.Settings.Clone();
                next.Routes[KiFeature.Inbox].Model = "claude-sonnet-5-5";   // Modell der Route in ki.json, während die erste Anfrage läuft
                _e.Service.UpdateSettings(next);
                return new KiResult(Json(Answer()), new KiUsage(100, 20, 0), model, null);
            });

            RunResult r = await _e.Run();

            FakeKiProvider.Call call = Assert.Single(_e.Ki.Calls);
            Assert.Equal("claude-opus-5-5", call.Model);
            Assert.Equal(RunOutcome.KiSkipped, r.Outcome);
            Assert.Equal((1, 0, 1), (r.Proposed, r.Errors, r.Waiting));
            Assert.Equal(TransferState.Proposed, _e.Entry("Scan0001.pdf").State);
            TransferEntry rest = _e.Entry("Scan0002.pdf");
            Assert.Equal((TransferState.New, 0), (rest.State, rest.KiAttempts));
            Assert.Null(rest.Note);
            Assert.Contains(L.T("Einstellungen geändert"), r.Summary);
            Assert.Contains(L.T("Einstellungen geändert"), _e.LogText);
        }

        /// <summary>
        /// Was das Fenster während des Laufs erledigt (zurückgestellt, aus der Liste genommen), wird nicht mehr gesendet – keine bezahlte Anfrage,
        /// kein Fehler.
        /// </summary>
        [Fact]
        public async Task Run_EntryHandledMeanwhile_NotSent_NoError()
        {
            _e.Scan("Scan0001.pdf");
            _e.Scan("Scan0002.pdf");
            _e.Scan("Scan0003.pdf");
            _e.Ki.Enqueue((_, model) =>
            {
                // „das Fenster“: Scan0002 im Transfer lassen, Scan0003 aus der Liste genommen
                new TransferStore(_e.JobDir).Update(l =>
                {
                    l.Single(x => x.OriginalName == "Scan0002.pdf").State = TransferState.Deferred;
                    l.RemoveAll(x => x.OriginalName == "Scan0003.pdf");
                });
                return new KiResult(Json(Answer()), new KiUsage(100, 20, 0), model, null);
            });

            RunResult r = await _e.Run();

            Assert.Single(_e.Ki.Calls);
            Assert.Equal(RunOutcome.Done, r.Outcome);
            Assert.Equal((1, 0), (r.Proposed, r.Errors));
            TransferEntry deferred = _e.Entry("Scan0002.pdf");
            Assert.Equal(TransferState.Deferred, deferred.State);
            Assert.Null(deferred.Proposal);
            Assert.Null(deferred.Note);
            Assert.DoesNotContain(_e.Entries, x => x.OriginalName == "Scan0003.pdf");
            Assert.Contains(L.T("Inzwischen in der Vorschlagsliste bearbeitet – nichts gesendet."), _e.LogText);
        }

        /// <summary>
        /// Lässt sich ein Dokument nicht lesen (kein erkannter Text, der isolierte Leser scheitert), bleibt es „New“ mit der Meldung; die anderen
        /// laufen weiter. Gelesen wird wie in der App: Seiten nach der Vorgabe, Vorgabe für Zeichen, ohne Bilder.
        /// </summary>
        [Fact]
        public async Task Run_DocumentReaderFails_EntryStaysNew_Noted()
        {
            string hand1 = _e.T.File("Eingang/Transfer/Hand1.pdf", Content("Hand1.pdf"));
            string hand2 = _e.T.File("Eingang/Transfer/Hand2.pdf", Content("Hand2.pdf"));
            _e.Docs.Throws["Hand1.pdf"] = new FsException(FsError.Other, hand1, "Datei beschädigt (Test)");
            _e.Ki.Reply(Answer());

            RunResult r = await _e.Run();

            Assert.Equal(RunOutcome.DoneWithErrors, r.Outcome);
            Assert.Equal((0, 1, 1), (r.ToTransfer, r.Proposed, r.Errors));
            TransferEntry a = _e.Entry("Hand1.pdf"), b = _e.Entry("Hand2.pdf");
            Assert.Equal((TransferState.New, "Datei beschädigt (Test)"), (a.State, a.Note));
            Assert.Equal(TransferState.Proposed, b.State);
            Assert.Equal([(hand1, 5, IDocumentReader.DefaultMaxChars, false), (hand2, 5, IDocumentReader.DefaultMaxChars, false)],
                _e.Docs.Calls.OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToArray());
            Assert.Contains("Gelesen: Hand2.pdf", Sent(Assert.Single(_e.Ki.Calls).Request));
            Assert.Contains("Datei beschädigt (Test)", _e.LogText);
        }

        /// <summary>
        /// Fehlertexte eines Anbieters gehen nur über <see cref="KiSafeMessage.For"/> in Notiz und Protokoll (unbekannte Art: nur ihr Name); ein
        /// Fehler nur dieser Anfrage hält den Lauf nicht auf.
        /// </summary>
        [Fact]
        public async Task Run_ProviderErrorText_LoggedSafely()
        {
            _e.Scan("Scan0001.pdf");
            _e.Scan("Scan0002.pdf");
            _e.Ki.Fail(new InvalidOperationException("geheim sk-test X:\\Muster\\Belege")).Reply(Answer());

            RunResult r = await _e.Run();

            Assert.Equal(RunOutcome.DoneWithErrors, r.Outcome);
            Assert.Equal((1, 1), (r.Proposed, r.Errors));
            TransferEntry a = _e.Entry("Scan0001.pdf");
            Assert.Equal((TransferState.New, nameof(InvalidOperationException)), (a.State, a.Note));
            Assert.Equal(0, a.KiAttempts);   // keine Antwort, nichts bezahlt: kein Versuch (R30)
            Assert.Equal(TransferState.Proposed, _e.Entry("Scan0002.pdf").State);
            Assert.DoesNotContain("geheim", _e.LogText);
            Assert.DoesNotContain("sk-test", _e.LogText);
            Assert.Contains(nameof(InvalidOperationException), _e.LogText);
            Assert.DoesNotContain("geheim", r.Summary);
            Assert.Equal(2, _e.Ki.Calls.Count);
        }

        /// <summary>Ein Fehler, der jede weitere Anfrage genauso träfe (Netz), hält Schritt 4 an: der Rest bleibt unbenannt im Transfer.</summary>
        [Fact]
        public async Task Run_NetworkError_RestSkipped()
        {
            _e.Scan("Scan0001.pdf");
            _e.Scan("Scan0002.pdf");
            _e.Scan("Scan0003.pdf");
            _e.Ki.Fail(new HttpRequestException("Keine Verbindung zum Anbieter (Test)"));

            RunResult r = await _e.Run();

            Assert.Equal(RunOutcome.KiSkipped, r.Outcome);
            Assert.Single(_e.Ki.Calls);
            Assert.Equal((0, 1, 3), (r.Proposed, r.Errors, r.Waiting));
            Assert.Equal("Keine Verbindung zum Anbieter (Test)", _e.Entry("Scan0001.pdf").Note);
            Assert.All(_e.Entries, e => Assert.Equal(TransferState.New, e.State));
            Assert.Contains("Keine Verbindung zum Anbieter (Test)", r.Summary);
        }

        // ---------- automatisches Ablegen ----------

        /// <summary>
        /// Automatisch (mit Vorautorisierung „ohne Rückfrage ändern“) werden nur sichere Vorschläge abgelegt – nie in einen neuen Ordner, nie
        /// ein unsicherer –, alles zusammen als eine Rückgängig-Aktion; der Rest bleibt in der Vorschlagsliste.
        /// </summary>
        [Fact]
        public async Task Run_Auto_OnlySafe_NeverNewFolder_OneUndoAction()
        {
            _e.Job.Filing = FilingMode.AutoSafe;
            _e.Authorize();
            Assert.True(_e.Job.Preauth!.AutoChanges);
            _e.Scan("Scan0001.pdf");
            _e.Scan("Scan0002.pdf");
            _e.Scan("Scan0003.pdf");
            _e.Ki.Reply(Answer())
                .Reply(Answer(subject: "Abrechnung Wasser", folder: @"Haus\Wasser"))
                .Reply(Answer(sender: "Musterversicherung", subject: "Beitrag", folder: "Versicherung", certainty: "medium"));

            RunResult r = await _e.Run();

            Assert.Equal(RunOutcome.Done, r.Outcome);
            Assert.Equal((3, 3, 1), (r.ToTransfer, r.Proposed, r.AutoFiled));
            string filed = _e.T.P("Archiv/Haus/Strom/" + SafeName);
            Assert.True(File.Exists(filed));
            Assert.Equal(TransferState.Filed, _e.Entry("Scan0001.pdf").State);
            Assert.Equal(TransferState.Proposed, _e.Entry("Scan0002.pdf").State);
            Assert.Equal(TransferState.Proposed, _e.Entry("Scan0003.pdf").State);
            Assert.Equal(["Scan0002.pdf", "Scan0003.pdf"], Pdfs(_e.Transfer));
            Assert.False(Directory.Exists(_e.T.P("Archiv/Haus/Wasser")));
            var (act, undone) = Assert.Single(_e.Undo.Recent());
            Assert.False(undone);
            Assert.Equal("Belege Test: 1 Beleg abgelegt", act.Title);
            Assert.Equal("Belege Test", act.Origin);
            Assert.Contains(L.T("automatisch abgelegt"), r.Summary);
            Assert.Contains(filed, _e.LogText);
            JobStatus s = JobStatus.Load(_e.JobDir);
            Assert.Equal((2, false), (s.Pending, s.Notified));
            Assert.Equal(L.T("1 Beleg automatisch abgelegt") + ", " + L.F("{0} Belege warten auf Freigabe", 2), s.Notice);
            Assert.Empty(new LearnedStore(_e.JobDir).All());   // automatisch wird nichts gelernt
        }

        /// <summary>Automatisch eingestellt, aber die Vorautorisierung erlaubt keine Änderungen ohne Rückfrage: nur Vorschläge, nichts abgelegt.</summary>
        [Fact]
        public async Task Run_AutoWithoutAutoPreauth_ProposalsOnly()
        {
            _e.Authorize();   // für die Vorschlagsliste bestätigt
            _e.Job.Filing = FilingMode.AutoSafe;   // danach umgestellt, ohne neu zu bestätigen
            _e.Save();
            Assert.False(_e.Job.Preauth!.AutoChanges);
            _e.Scan("Scan0001.pdf");
            _e.Ki.Reply(Answer());

            RunResult r = await _e.Run();

            Assert.Equal((1, 0), (r.Proposed, r.AutoFiled));
            TransferEntry e = Assert.Single(_e.Entries);
            Assert.Equal(TransferState.Proposed, e.State);
            Assert.True(e.Proposal!.Safe);
            Assert.True(File.Exists(e.File));
            Assert.False(File.Exists(_e.T.P("Archiv/Haus/Strom/" + SafeName)));
            Assert.Empty(_e.Undo.Recent());
        }

        /// <summary>
        /// Vorschläge mit anderer Fassung der Einstellungen bekommen „OldSettings“: nie mehr sicher, nie automatisch abgelegt; einer mit der
        /// jetzigen Fassung wird abgelegt.
        /// </summary>
        [Fact]
        public async Task Run_OldProposals_MarkedOldSettings()
        {
            _e.Job.Filing = FilingMode.AutoSafe;
            _e.Authorize();
            TransferEntry old = _e.Proposed("Alt.pdf", "Stadtwerke Musterstadt - Abrechnung Strom - 261101.pdf", Path.Combine("Haus", "Strom"), "0000000000000000", safe: true);
            TransferEntry now = _e.Proposed("Neu.pdf", "Stadtwerke Musterstadt - Abrechnung Strom - 261001.pdf", Path.Combine("Haus", "Strom"), _e.Version, safe: true);

            RunResult r = await _e.Run();

            Assert.Equal(1, r.AutoFiled);
            TransferEntry o = _e.Entries.Single(e => e.Sha == old.Sha);
            Assert.Equal(TransferState.Proposed, o.State);
            Assert.True(o.Marks.HasFlag(Marks.OldSettings));
            Assert.False(o.Proposal!.Safe);
            Assert.Equal("0000000000000000", o.SettingsVersion);
            Assert.True(File.Exists(old.File));
            Assert.Equal(TransferState.Filed, _e.Entries.Single(e => e.Sha == now.Sha).State);
            Assert.True(File.Exists(_e.T.P("Archiv/Haus/Strom/Stadtwerke Musterstadt - Abrechnung Strom - 261001.pdf")));
            Assert.Empty(_e.Ki.Calls);
        }

        /// <summary>
        /// Die wirksame Route gehört zur Fassung: ändert sich in ki.json Anbieter, Ziel oder Modell der Route „Belegeingang“, gelten ältere
        /// Vorschläge als vor der Änderung erstellt (nie mehr sicher).
        /// </summary>
        [Fact]
        public async Task Run_InboxRouteChangedInKiJson_OlderProposalsOldSettings()
        {
            _e.Scan("Scan0001.pdf");
            _e.Ki.Reply(Answer());
            await _e.Run();
            Assert.True(Assert.Single(_e.Entries).Proposal!.Safe);

            KiSettings next = _e.Service.Settings.Clone();
            next.Routes[KiFeature.Inbox].Model = "claude-sonnet-5-5";
            _e.Service.UpdateSettings(next);
            await _e.Run();

            TransferEntry e = Assert.Single(_e.Entries);
            Assert.True(e.Marks.HasFlag(Marks.OldSettings));
            Assert.False(e.Proposal!.Safe);
            Assert.Single(_e.Ki.Calls);
        }

        /// <summary>
        /// Ein nach Rückgängig zurückgekehrter Beleg ohne Vorschlag wird neu vorgeschlagen, aber nie „sicher“ (Marke bleibt) – also nie
        /// automatisch abgelegt (R29).
        /// </summary>
        [Fact]
        public async Task Run_ReturnedEntry_NeverSafe_NeverAutoFiled()
        {
            _e.Job.Filing = FilingMode.AutoSafe;
            _e.Authorize();
            byte[] data = Content("Zurueck.pdf");
            string file = _e.T.File("Eingang/Transfer/Zurueck.pdf", data);
            new TransferStore(_e.JobDir).Update(l => l.Add(new TransferEntry
            {
                File = file, Sha = Sha(data), OriginalName = "Zurueck.pdf", State = TransferState.New, AddedUtc = _e.Clock.UtcNow,
                Marks = Marks.Returned, Note = L.T("zurückgeholt – bitte prüfen"),
            }));
            _e.Ki.Reply(Answer());

            RunResult r = await _e.Run();

            Assert.Equal((1, 0), (r.Proposed, r.AutoFiled));
            TransferEntry e = Assert.Single(_e.Entries);
            Assert.Equal(TransferState.Proposed, e.State);
            Assert.False(e.Proposal!.Safe);
            Assert.True(e.Marks.HasFlag(Marks.Returned));
            Assert.True(File.Exists(file));
            Assert.Empty(_e.Undo.Recent());
        }

        // ---------- Einstellungen, Sperre, Selbsttest ----------

        /// <summary>
        /// Der Lauf arbeitet mit den Einstellungen vom Beginn: was das Fenster während des Laufs ändert (am übergebenen Objekt oder gespeichert),
        /// gilt erst ab dem nächsten Lauf.
        /// </summary>
        [Fact]
        public async Task Run_SettingsChangedDuringRun_RunUnchanged()
        {
            string version = _e.Version;
            _e.Scan("Scan0001.pdf");
            _e.Scan("Scan0002.pdf");
            _e.Ki.Enqueue((_, model) =>
            {
                // „das Fenster“ ändert während der ersten Anfrage
                _e.Job.Naming.Template = "{Datum:yyMMdd} {Betreff}";
                _e.Job.Naming.Hints = "Neuer Hinweis vom Fenster";
                _e.Job.Filing = FilingMode.AutoSafe;
                _e.SaveHints("Neuer Hinweis vom Fenster");   // die Benennung gilt für alle Jobs (naming.json)
                return new KiResult(Json(Answer()), new KiUsage(100, 20, 0), model, null);
            }).Reply(Answer());

            RunResult r = await _e.Run();

            Assert.Equal((2, 0), (r.Proposed, r.AutoFiled));
            Assert.All(_e.Entries, e =>
            {
                Assert.Equal(SafeName, e.Proposal!.Name);
                Assert.Equal(version, e.SettingsVersion);
                Assert.Equal(TransferState.Proposed, e.State);
            });
            Assert.DoesNotContain("Neuer Hinweis vom Fenster", Sent(_e.Ki.Calls[1].Request));
            Assert.Equal("Neuer Hinweis vom Fenster", ((InboxJob)_e.Store.Get(_e.Job.Name)!).Naming.Hints);   // die Änderung des Fensters bleibt
        }

        /// <summary>Läuft der Job schon (Laufsperre belegt), wird nichts getan: Busy, kein Protokoll, kein Zustand.</summary>
        [Fact]
        public async Task Run_LockHeld_Busy()
        {
            string scan = _e.Scan("Scan0001.pdf");
            RunResult r;
            using (IDisposable? held = RunLock.TryAcquire(_e.JobDir))
            {
                Assert.NotNull(held);
                r = await _e.Run();
            }

            Assert.Equal(RunOutcome.Busy, r.Outcome);
            Assert.Null(r.LogPath);
            Assert.True(File.Exists(scan));
            Assert.Empty(_e.Pdf.Inspected);
            Assert.False(Directory.Exists(Path.Combine(_e.JobDir, RunLog.FolderName)));
            Assert.False(File.Exists(Path.Combine(_e.JobDir, JobStatus.FileName)));
            Assert.Empty(_e.Ki.Calls);
            Assert.False(string.IsNullOrWhiteSpace(r.Summary));
        }

        /// <summary>Selbsttest (Einstellungen nur lesen): kein Lauf, nichts geschrieben, nichts gesendet.</summary>
        [Fact]
        public async Task Run_SelfTest_NoRun_NothingWritten()
        {
            string scan = _e.Scan("Scan0001.pdf");
            string[] before = TempTree.Snapshot(_e.T.Root);
            var readOnly = new JobStore(new SettingsPlace(_e.SettingsDir, false, false, null));

            RunResult r = await _e.Run(runner: _e.Runner(store: readOnly));

            Assert.Equal(RunOutcome.Failed, r.Outcome);
            Assert.Null(r.LogPath);
            Assert.False(string.IsNullOrWhiteSpace(r.Summary));
            Assert.Equal(before, TempTree.Snapshot(_e.T.Root));
            Assert.True(File.Exists(scan));
            Assert.Empty(_e.Pdf.Inspected);
            Assert.Empty(_e.Ki.Calls);
        }

        /// <summary>
        /// Leert Schritt 2–3 einen bisherigen Ordner (Legacy), wird nur das gespeichert – auf dem jetzigen Stand der Job-Datei: was das Fenster
        /// inzwischen geändert hat, bleibt. Das übergebene Objekt bleibt unverändert (der Lauf arbeitet auf einer Kopie).
        /// </summary>
        [Fact]
        public async Task Run_LegacyCleared_SavedWithoutOverwritingWindowEdits()
        {
            string oldError = _e.T.Dir("AlterFehler");
            _e.Job.Legacy.Error = oldError;
            _e.Save();
            var stale = (InboxJob)_e.Store.Get(_e.Job.Name)!;
            var window = (InboxJob)_e.Store.Get(_e.Job.Name)!;
            window.Excluded.Add("_Bilder");
            _e.Store.Save(window, window.Name);
            _e.SaveHints("vom Fenster");                  // die Benennung gilt für alle Jobs (naming.json)

            RunResult r = await _e.Run(stale);

            Assert.Equal(RunOutcome.Done, r.Outcome);
            var back = (InboxJob)_e.Store.Get(_e.Job.Name)!;
            Assert.Null(back.Legacy.Error);
            Assert.Equal("vom Fenster", back.Naming.Hints);
            Assert.Contains("_Bilder", back.Excluded);
            Assert.Equal(oldError, stale.Legacy.Error);
        }

        /// <summary>Widersprechen sich die Ordner, bricht Schritt 2–3 ab: das steht in Zusammenfassung, Protokoll und Zustand (Failed) – nie still.</summary>
        [Fact]
        public async Task Run_FolderConflict_Aborted_InSummary()
        {
            _e.Job.TransferDir = _e.Job.InputDir;
            _e.Save();
            string scan = _e.Scan("Scan0001.pdf");

            RunResult r = await _e.Run();

            Assert.Equal(RunOutcome.Failed, r.Outcome);
            Assert.True(File.Exists(scan));
            Assert.Contains("widersprechen sich", r.Summary);
            Assert.Contains("widersprechen sich", _e.LogText);
            JobStatus s = JobStatus.Load(_e.JobDir);
            Assert.Equal((nameof(RunOutcome.Failed), false), (s.LastOutcome, s.Notified));
            Assert.Contains("widersprechen sich", s.LastSummary);
            Assert.StartsWith(L.F("Lauf abgebrochen: {0}", ""), s.Notice);   // die Meldung sagt es auch
            Assert.Contains("widersprechen sich", s.Notice);
            Assert.Empty(_e.Ki.Calls);
        }

        /// <summary>Fehlen die Werkzeuge der Texterkennung, warten die Scans im Eingang – DoneWithErrors mit dem Grund, nie still.</summary>
        [Fact]
        public async Task Run_OcrUnavailable_InSummary()
        {
            _e.Pdf.UnavailableMessage = "Tesseract fehlt (Test)";
            string scan = _e.Scan("Scan0001.pdf");

            RunResult r = await _e.Run();

            Assert.Equal(RunOutcome.DoneWithErrors, r.Outcome);
            Assert.Equal((0, 1), (r.ToTransfer, r.Waiting));
            Assert.True(File.Exists(scan));
            Assert.Contains("Tesseract fehlt (Test)", r.Summary);
            Assert.Contains("Tesseract fehlt (Test)", _e.LogText);
            Assert.False(JobStatus.Load(_e.JobDir).Notified);
            Assert.Contains("Tesseract fehlt (Test)", JobStatus.Load(_e.JobDir).Notice);
        }

        /// <summary>Ein Job, dem Pflichtangaben fehlen (oder der keiner des Belegeingangs ist), läuft nicht: InvalidJob, nichts geschrieben.</summary>
        [Fact]
        public async Task Run_InvalidJob_NothingWritten()
        {
            string scan = _e.Scan("Scan0001.pdf");
            string[] before = TempTree.Snapshot(_e.T.Root);
            InboxRunner runner = _e.Runner();

            Assert.Equal("belegeingang", runner.Kind);
            Assert.Equal(RunOutcome.InvalidJob, (await runner.RunAsync(new InboxJob { Name = "Ohne Eingang", ArchiveRoot = _e.Job.ArchiveRoot }, RunReason.Manual, Ct)).Outcome);
            Assert.Equal(RunOutcome.InvalidJob, (await runner.RunAsync(new InboxJob { Name = "Ohne Archiv", InputDir = _e.Job.InputDir }, RunReason.Manual, Ct)).Outcome);
            Assert.Equal(RunOutcome.InvalidJob, (await runner.RunAsync(new InboxJob { Name = "a\\b", InputDir = _e.Job.InputDir, ArchiveRoot = _e.Job.ArchiveRoot }, RunReason.Manual, Ct)).Outcome);
            RunResult other = await runner.RunAsync(new OtherJob { Name = "Sichern" }, RunReason.Manual, Ct);
            Assert.Equal(RunOutcome.InvalidJob, other.Outcome);
            Assert.Null(other.LogPath);
            Assert.False(string.IsNullOrWhiteSpace(other.Summary));

            Assert.Equal(before, TempTree.Snapshot(_e.T.Root));
            Assert.True(File.Exists(scan));
        }

        sealed class OtherJob : JobDefinition
        {
            public override JobPreauth Needs(KiSettings ki) => new();
        }

        // ---------- Verbrauch, Archiv, Seitenbilder ----------

        /// <summary>Verbrauch steht im Ergebnis, in der Laufzeile des Protokolls und im Verbrauchszähler der KI-Grundlage.</summary>
        [Fact]
        public async Task Run_UsageInLogAndLedger()
        {
            _e.Ki.DefaultUsage = new KiUsage(1234, 567, 0);
            _e.Scan("Scan0001.pdf");
            _e.Ki.Reply(Answer());

            RunResult r = await _e.Run();

            Assert.Equal((1234L, 567L), (r.InputTokens, r.OutputTokens));
            Assert.Equal(KiPrices.Cost(_e.KiSettings.Prices, "claude-opus-5-5", new KiUsage(1234, 567, 0)), r.CostUsd);
            var m = Assert.Single(_e.Ledger.Month(_e.Clock.UtcNow));
            Assert.Equal(("claude", "claude-opus-5-5", 1L, 1234L, 567L), (m.Provider, m.Model, m.Requests, m.In, m.Out));
            string last = File.ReadAllLines(r.LogPath!).Last();
            Assert.Contains(";" + L.T("Lauf") + ";", last);
            Assert.Contains("1234", last);
            Assert.Contains("567", last);
            Assert.Contains("USD", last);
        }

        /// <summary>Gibt es noch keinen Archivbestand, wird er vor der Benennung genau einmal eingelesen (und gespeichert) und gleich benutzt.</summary>
        [Fact]
        public async Task Run_FirstWithoutIndex_BuildsOnce()
        {
            string root = _e.Job.ArchiveRoot;
            int reads = 0;
            _e.Fs.BeforeCall = (method, path) =>
            {
                if (method == "Enumerate" && string.Equals(Path.TrimEndingDirectorySeparator(path), root, StringComparison.OrdinalIgnoreCase))
                    Interlocked.Increment(ref reads);
            };
            Assert.False(File.Exists(Path.Combine(_e.JobDir, ArchiveIndex.FileName)));
            _e.Scan("Scan0001.pdf");
            _e.Ki.Reply(Answer());

            RunResult r = await _e.Run();

            Assert.Equal(1, Volatile.Read(ref reads));
            ArchiveIndex? index = ArchiveIndex.Load(_e.JobDir);
            Assert.NotNull(index);
            Assert.Contains(index!.Files, f => f.Name == ArchiveExample);
            Assert.Contains(ArchiveExample, Sent(Assert.Single(_e.Ki.Calls).Request));
            Assert.True(Assert.Single(_e.Entries).Proposal!.Safe);   // Beispiel mit gleichem Absender im selben Ordner
            Assert.Equal(1, r.Proposed);
        }

        /// <summary>Zählt, wie oft die Archivwurzel aufgelistet wird – jedes Einlesen des Archivbestands beginnt dort.</summary>
        Func<int> CountArchiveWalks()
        {
            string root = _e.Job.ArchiveRoot;
            int reads = 0;
            _e.Fs.BeforeCall = (method, path) =>
            {
                if (method == "Enumerate" && string.Equals(Path.TrimEndingDirectorySeparator(path), root, StringComparison.OrdinalIgnoreCase))
                    Interlocked.Increment(ref reads);
            };
            return () => Volatile.Read(ref reads);
        }

        /// <summary>Den Archivbestand einmal einlesen und speichern, wie nach dem Einrichten des Jobs.</summary>
        async Task SaveIndexAsync()
        {
            ArchiveIndex index = await ArchiveIndex.BuildAsync(_e.P.Fs, _e.Job.ArchiveRoot, _e.Job.Excluded, _e.Job.Naming.Template, null, null, Ct);
            index.Save(_e.JobDir);
        }

        /// <summary>Wann der gespeicherte Archivbestand eingelesen wurde (null: keiner) – ein neuer Zeitpunkt heißt: der Lauf hat neu eingelesen.</summary>
        DateTime? IndexBuilt() => ArchiveIndex.Load(_e.JobDir)?.BuiltUtc;

        /// <summary>
        /// I4 (Konzept 5.3): Ein Lauf ohne etwas zu benennen oder abzulegen (leerer Eingang, keine neuen Einträge) liest das Archiv nicht ein –
        /// sein Ergebnis, Zustand und Meldung warten auf keinen Durchlauf (alle 15 Minuten der ganze Baum eines NAS wäre sonst die Regel).
        /// </summary>
        [Fact]
        public async Task Run_NothingToNameOrFile_NoArchiveWalk()
        {
            Func<int> walks = CountArchiveWalks();

            RunResult r = await _e.Run();
            RunResult again = await _e.Run();

            Assert.Equal(RunOutcome.Done, r.Outcome);
            Assert.Equal(RunOutcome.Done, again.Outcome);
            Assert.Equal(0, walks());
            Assert.False(File.Exists(Path.Combine(_e.JobDir, ArchiveIndex.FileName)));
            Assert.NotNull(JobStatus.Load(_e.JobDir).LastRunUtc);
        }

        /// <summary>
        /// I4: Ein Lauf, der ablegt, liest den Archivbestand danach neu ein – der gespeicherte Stand enthält den eben abgelegten Beleg; auch mit
        /// der Archivwurzel auf einem Netzlaufwerk, wo sonst höchstens stündlich neu eingelesen wird.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Run_Files_WalksArchive_IndexHasFiledFile(bool network)
        {
            _e.Fs.IsNetworkFunc = _ => network;
            await SaveIndexAsync();
            _e.Job.Filing = FilingMode.AutoSafe;
            _e.Authorize();
            _e.Proposed("Scan0001.pdf", SafeName, Path.Combine("Haus", "Strom"), _e.Version, safe: true);
            DateTime? before = IndexBuilt();
            Assert.NotNull(before);

            RunResult r = await _e.Run();

            Assert.Equal(1, r.AutoFiled);
            Assert.NotEqual(before, IndexBuilt());
            ArchiveIndex index = ArchiveIndex.Load(_e.JobDir)!;
            Assert.Contains(index.Files, f => f.Name + ".pdf" == SafeName);
        }

        /// <summary>
        /// N2: Bricht der Lauf ab, während er nach dem Ablegen den Archivbestand neu einliest (Infobereich beenden, Abmelden, Strg+C bei
        /// <c>--job</c>), endet er trotzdem wie sonst: Zustand mit dem Lauf und dem abgelegten Beleg, Meldung, Laufsperre frei. Der neue Bestand
        /// wird nicht gespeichert – der bisherige bleibt unverändert und lesbar; das Protokoll sagt es. (Ein Abbruch vorher: siehe
        /// <see cref="Run_Cancelled_Logged_StatusUntouched_LockFreed"/>.)
        /// </summary>
        [Fact]
        public async Task Run_CancelledDuringArchiveRefresh_StatusAndNoticeKept()
        {
            _e.Fs.IsNetworkFunc = _ => true;   // Netzlaufwerk: nach dem Ablegen wird der ganze Baum eingelesen
            await SaveIndexAsync();
            string indexFile = Path.Combine(_e.JobDir, ArchiveIndex.FileName);
            byte[] indexBefore = File.ReadAllBytes(indexFile);
            _e.Job.Filing = FilingMode.AutoSafe;
            _e.Authorize();
            _e.Proposed("Scan0001.pdf", SafeName, Path.Combine("Haus", "Strom"), _e.Version, safe: true);
            string filed = Path.Combine(_e.Job.ArchiveRoot, "Haus", "Strom", SafeName);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            // abbrechen, sobald der Lauf nach dem Ablegen die Archivwurzel einliest
            _e.Fs.BeforeCall = (method, path) =>
            {
                if (method == "Enumerate" && File.Exists(filed)
                    && string.Equals(Path.TrimEndingDirectorySeparator(path), _e.Job.ArchiveRoot, StringComparison.OrdinalIgnoreCase))
                    cts.Cancel();
            };

            RunResult r = await _e.Runner().RunAsync(_e.Job, RunReason.Schedule, cts.Token);

            Assert.True(cts.IsCancellationRequested);
            Assert.Equal(1, r.AutoFiled);
            Assert.True(File.Exists(filed));
            JobStatus s = JobStatus.Load(_e.JobDir);
            Assert.Equal(_e.Clock.UtcNow, s.LastRunUtc);
            Assert.Equal(r.Summary, s.LastSummary);
            Assert.Contains(L.F("{0} automatisch abgelegt", 1), s.LastSummary);
            Assert.Equal(L.T("1 Beleg automatisch abgelegt"), s.Notice);
            Assert.False(s.Notified);
            using (IDisposable? again = RunLock.TryAcquire(_e.JobDir)) Assert.NotNull(again);
            Assert.Equal(indexBefore, File.ReadAllBytes(indexFile));
            Assert.NotNull(ArchiveIndex.Load(_e.JobDir));
            Assert.Contains(L.T("nicht eingelesen"), _e.LogText);
        }

        /// <summary>
        /// I4: Mit der Archivwurzel auf einem Netzlaufwerk liest ein Lauf, der nur benennt (nichts ablegt), das Archiv höchstens stündlich neu
        /// ein: ist der Bestand jünger als eine Stunde, benutzt er ihn, ohne den Baum zu durchlaufen. Lokal wird nach dem Benennen
        /// aufgefrischt (dort nur geänderte Ordner).
        /// </summary>
        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task Run_NamingOnly_NetworkRootRecentIndex_NoWalk(bool network, bool walked)
        {
            _e.Fs.IsNetworkFunc = _ => network;
            await SaveIndexAsync();
            DateTime? before = IndexBuilt();
            _e.Scan("Scan0001.pdf");
            _e.Ki.Reply(Answer());
            Func<int> rootReads = CountArchiveWalks();

            RunResult r = await _e.Run();

            Assert.Equal(1, r.Proposed);
            Assert.Equal(walked, before != IndexBuilt());
            if (!walked) Assert.Equal(0, rootReads());
        }

        /// <summary>
        /// Minor 8: Ist der Eingang nicht erreichbar (NAS beim Anmelden noch nicht verbunden), zählt der Lauf nicht als Termin: das Ergebnis sagt
        /// es (der Zeitplaner versucht es bald erneut), der Zeitpunkt des letzten Laufs im Zustand bleibt, die Meldung nennt den Grund.
        /// </summary>
        [Fact]
        public async Task Run_InputUnreachable_NotCountedAsAppointment()
        {
            DateTime earlier = _e.Clock.UtcNow.AddDays(-1);
            JobStatus.Update(_e.JobDir, s => s.LastRunUtc = earlier);
            Directory.Delete(_e.Job.InputDir, recursive: true);

            RunResult r = await _e.Run(reason: RunReason.Schedule);

            Assert.True(r.InputUnreachable);
            Assert.Equal(RunOutcome.DoneWithErrors, r.Outcome);
            JobStatus s = JobStatus.Load(_e.JobDir);
            Assert.Equal(earlier, s.LastRunUtc);
            Assert.StartsWith(L.F("Eingang nicht verarbeitet: {0}", ""), s.Notice);

            Directory.CreateDirectory(_e.Job.InputDir);
            RunResult ok = await _e.Run(reason: RunReason.Schedule);
            Assert.False(ok.InputUnreachable);
            Assert.Equal(_e.Clock.UtcNow, JobStatus.Load(_e.JobDir).LastRunUtc);
        }

        /// <summary>
        /// Minor 13 (Konzept 5.7 „keine Namenskollision“): Liegt am Ziel inzwischen eine andere Datei mit dem vorgeschlagenen Namen, legt der
        /// automatische Lauf nicht mit „ (2)“ ab – der Beleg kommt zurück in die Vorschlagsliste: nicht mehr sicher, mit Marke und Hinweis. Kein
        /// Fehler; die Datei am Ziel bleibt unberührt.
        /// </summary>
        [Fact]
        public async Task Run_Auto_NameTakenMeanwhile_BackToList_NoSuffix()
        {
            _e.Job.Filing = FilingMode.AutoSafe;
            _e.Authorize();
            TransferEntry e = _e.Proposed("Scan0001.pdf", SafeName, Path.Combine("Haus", "Strom"), _e.Version, safe: true);
            string taken = _e.T.File("Archiv/Haus/Strom/" + SafeName, "eine andere Rechnung");

            RunResult r = await _e.Run();

            Assert.Equal((0, 0), (r.AutoFiled, r.Errors));
            Assert.Equal(RunOutcome.Done, r.Outcome);
            Assert.Equal("eine andere Rechnung", File.ReadAllText(taken));
            Assert.False(File.Exists(_e.T.P("Archiv/Haus/Strom/" + Path.GetFileNameWithoutExtension(SafeName) + " (2).pdf")));
            Assert.True(File.Exists(e.File));
            TransferEntry back = Assert.Single(_e.Entries);
            Assert.Equal(TransferState.Proposed, back.State);
            Assert.False(back.Proposal!.Safe);
            Assert.True(back.Marks.HasFlag(Marks.Collision));
            Assert.Equal(L.T("Am Ziel liegt inzwischen eine andere Datei mit diesem Namen – bitte prüfen."), back.Note);
            Assert.Empty(_e.Undo.Recent());

            // ein zweiter Lauf legt ihn auch nicht ab (nicht mehr sicher)
            RunResult again = await _e.Run();
            Assert.Equal(0, again.AutoFiled);
            Assert.True(File.Exists(e.File));
        }

        /// <summary>
        /// Minor 20 (Konzept 5.4: der erkannte Text bleibt nur, bis die Datei abgelegt ist): Am Ende eines Laufs fallen Text\&lt;sha&gt;.txt weg,
        /// zu denen es keinen Eintrag mehr gibt (Datei von Hand entfernt, Eintrag beim Abgleich entfernt). Texte mit Eintrag und andere Dateien
        /// bleiben.
        /// </summary>
        [Fact]
        public async Task Run_OrphanTextFiles_Removed()
        {
            _e.Scan("Scan0001.pdf");
            _e.Ki.Reply(Answer());
            await _e.Run();
            string textDir = Path.Combine(_e.JobDir, InboxIntake.TextFolder);
            string kept = Path.Combine(textDir, _e.Entry("Scan0001.pdf").Sha + ".txt");
            Assert.True(File.Exists(kept));
            string orphan = Path.Combine(textDir, new string('a', 64) + ".txt");
            File.WriteAllText(orphan, "Inhalt eines Belegs, der nicht mehr im Transfer liegt");
            string other = Path.Combine(textDir, "liesmich.txt");
            File.WriteAllText(other, "keine SHA");

            await _e.Run();

            Assert.False(File.Exists(orphan));
            Assert.True(File.Exists(kept));
            Assert.True(File.Exists(other));
        }

        /// <summary>Mit „Seitenbilder senden“ gehen die ersten Seiten als Bild mit (150 dpi, längste Seite 1.600 Bildpunkte), sonst nie.</summary>
        [Fact]
        public async Task Run_PageImages_OnlyWithSetting()
        {
            _e.Job.SendPageImages = true;
            _e.Authorize();
            _e.Pdf.PageImages = [new byte[] { 1, 2, 3 }, new byte[] { 4, 5, 6 }];
            _e.Scan("Scan0001.pdf");
            _e.Ki.Reply(Answer());

            RunResult r = await _e.Run();

            Assert.Equal(1, r.Proposed);
            KiRequest req = Assert.Single(_e.Ki.Calls).Request;
            Assert.Equal(2, req.Parts.OfType<KiImage>().Count());
            Assert.True(req.Sends.HasFlag(KiData.Images));
            var (path, pages, dpi, side) = Assert.Single(_e.Pdf.Rendered);
            Assert.Equal((Path.Combine(_e.Transfer, "Scan0001.pdf"), 5, 150, 1600), (path, pages, dpi, side));
        }

        // ---------- Neu vorschlagen ----------

        /// <summary>
        /// „Neu vorschlagen“ fragt die KI für die gewählten Dateien erneut, mit dem Hinweis des Nutzers in der Anfrage; der neue Vorschlag hat die
        /// jetzige Fassung (eine alte Marke entfällt) und steht in Transfer.json.
        /// </summary>
        [Fact]
        public async Task Propose_WithUserHint()
        {
            _e.Scan("Scan0001.pdf");
            _e.Ki.Reply(Answer());
            await _e.Run();
            TransferEntry e = Assert.Single(_e.Entries);
            new TransferStore(_e.JobDir).Update(l =>
            {
                l[0].SettingsVersion = "0000000000000000";
                l[0].Marks |= Marks.OldSettings;
                l[0].Proposal!.Safe = false;
            });
            _e.Ki.Reply(Answer(subject: "Mahnung Strom"));

            IReadOnlyList<TransferEntry> back = await _e.Runner().ProposeAsync(_e.Job, [e.File, _e.T.P("Eingang/Transfer/Gibtsnicht.pdf")],
                "ist eine Mahnung, kein Bescheid", Ct);

            TransferEntry x = Assert.Single(back);
            Assert.Equal("Stadtwerke Musterstadt - Mahnung Strom - 261204.pdf", x.Proposal!.Name);
            Assert.Equal(TransferState.Proposed, x.State);
            Assert.Equal(_e.Version, x.SettingsVersion);
            Assert.False(x.Marks.HasFlag(Marks.OldSettings));
            Assert.True(x.Proposal.Safe);
            Assert.Contains("ist eine Mahnung, kein Bescheid", Sent(_e.Ki.Calls[1].Request));
            Assert.DoesNotContain("ist eine Mahnung, kein Bescheid", Sent(_e.Ki.Calls[0].Request));
            TransferEntry stored = Assert.Single(_e.Entries);
            Assert.Equal(x.Proposal.Name, stored.Proposal!.Name);
            Assert.Equal(2, _e.Ki.Calls.Count);

            // ohne Zustimmung wird nichts gesendet: KiBlockedException mit dem Grund
            _e.Gate.Revoke(KiFeature.Inbox, _e.Job.Id.ToString("N"));
            var blocked = await Assert.ThrowsAsync<KiBlockedException>(() => _e.Runner().ProposeAsync(_e.Job, [e.File], null, Ct));
            Assert.Equal(KiGateResult.Denied, blocked.Result);
            Assert.Equal(2, _e.Ki.Calls.Count);
        }

        /// <summary>Während eines Laufs (Laufsperre belegt) schlägt „Neu vorschlagen“ nichts vor: IOException mit Grund, nichts gesendet.</summary>
        [Fact]
        public async Task Propose_WhileRunning_Refused()
        {
            _e.Job.Preauth = null;
            _e.Save();
            _e.Scan("Scan0001.pdf");
            await _e.Run();
            TransferEntry e = Assert.Single(_e.Entries);
            _e.Authorize();

            using (RunLock.TryAcquire(_e.JobDir))
                await Assert.ThrowsAsync<IOException>(() => _e.Runner().ProposeAsync(_e.Job, [e.File], null, Ct));

            Assert.Empty(_e.Ki.Calls);
            Assert.Equal(TransferState.New, Assert.Single(_e.Entries).State);
        }
    }
}
