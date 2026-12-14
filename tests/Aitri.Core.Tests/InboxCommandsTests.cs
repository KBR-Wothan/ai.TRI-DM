using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Testing;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Befehle des Belegeingangs (<see cref="InboxCommands"/>, Konzept 5.1, 5.8): Wahl bei mehreren Jobs, Grund ohne Job, „Jetzt abarbeiten“
    /// (Vorautorisierung nur fürs Senden, Übergabe an den Infobereich oder Lauf in der Warteschlange), Suchwörter der Palette – dazu die Regeln der
    /// Vorschlagsliste (<see cref="InboxList"/>) und der Bereich „Fehler“ (<see cref="InboxErrors"/>). Echtes Dateisystem im Temp-Ordner, Läufe
    /// über <see cref="FakeJobRunner"/>, nie eine KI-Anfrage. In der Sprach-Sammlung, weil Texte verglichen werden.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public sealed class InboxCommandsTests : IDisposable
    {
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        const string NoJob = "Noch kein Belegeingang eingerichtet – mit „Belegeingang: neuer Job …“ anlegen.";

        readonly TempTree _t = new("aitri-inboxcmd-");
        readonly List<Workspace> _workspaces = new();

        public InboxCommandsTests() => L.Init("de");

        public void Dispose()
        {
            foreach (Workspace ws in _workspaces)
                foreach (PanelTab tab in ws.Left.Tabs.Concat(ws.Right.Tabs)) tab.Dispose();
            L.Init("de");
            _t.Dispose();
        }

        // ---------- Hilfen ----------

        JobStore Store() => new(new SettingsPlace(_t.Dir("Einstellungen"), false, true, null));

        InboxJob Job(string name, Action<InboxJob>? change = null)
        {
            var j = new InboxJob { Name = name, InputDir = _t.Dir(name + "/Eingang"), ArchiveRoot = _t.Dir(name + "/Archiv") };
            change?.Invoke(j);
            Store().Save(j, null);
            return j;
        }

        (CommandRegistry R, CommandContext C, FakeUiHost Ui) Commands(Action<AppServices>? services = null, bool jobs = true)
        {
            IPlatform p = TestPlatform.Windows();
            var ws = new Workspace(p, _t.Dir("Panel"));
            _workspaces.Add(ws);
            var ui = new FakeUiHost();
            var s = new AppServices
            {
                Visits = new VisitStore(),
                Favorites = new Favorites(),
                Keys = KeyMap.FromTemplate("commander"),
                Queue = new JobQueue(new ScriptedPrompt(), TimeSpan.FromMilliseconds(100)),
                Jobs = jobs ? Store() : null,
            };
            services?.Invoke(s);
            var r = new CommandRegistry();
            InboxCommands.Register(r);
            return (r, new CommandContext { Ws = ws, Platform = p, Ui = ui, Services = s }, ui);
        }

        /// <summary>KI mit „Claude“ für den Belegeingang (Schlüssel im Speicher), Zustimmungen im Einstellungsort; sendet nie.</summary>
        KiService Ki(Action<KiSettings>? change = null)
        {
            var s = new KiSettings { Providers = { new KiProviderConfig { Id = "claude", Name = "Claude", Kind = KiProviderKind.Anthropic } } };
            s.Routes[KiFeature.Inbox] = new KiRoute { ProviderId = "claude" };
            change?.Invoke(s);
            var secrets = new MemorySecretStore();
            secrets.Set(KiService.KeyName("claude"), "sk-test");
            string dir = _t.Dir("Einstellungen");
            var ledger = new KiUsageLedger(dir);
            var gate = new KiGate(s, new SettingsStore(new SettingsPlace(dir, false, true, null)), ledger);
            return new KiService(s, gate, ledger, _ => throw new InvalidOperationException("Befehle senden nie"), secrets);
        }

        static string TestPipe() => "ai.TRI-test-" + Guid.NewGuid().ToString("N");

        // ---------- ohne Job, Wahl ----------

        /// <summary>Ohne eingerichteten Job sagen „öffnen“, „jetzt abarbeiten“ und „bearbeiten“, wie man einen anlegt; ohne Jobs gibt es die Befehle nicht.</summary>
        [Fact]
        public async Task RunNow_NoJob_ShowsReason()
        {
            var (r, c, ui) = Commands();
            foreach (string id in new[] { "inbox.runNow", "inbox.open", "inbox.editJob" })
            {
                Assert.Null(r.WhyNot(id, c));
                Assert.True(await r.ExecuteAsync(id, c));
            }
            Assert.Equal([NoJob, NoJob, NoJob], ui.Notes.Select(n => n.Message));
            Assert.All(ui.Notes, n => Assert.False(n.Error));
            Assert.Empty(ui.OpenedInboxes);
            Assert.Empty(ui.EditedJobs);
            Assert.Empty(c.Services.Queue!.Jobs);

            // „neuer Job“ geht immer: das Job-Fenster ohne Job
            Assert.True(await r.ExecuteAsync("inbox.newJob", c));
            Assert.Null(Assert.Single(ui.EditedJobs));

            // englisch nennt es den englischen Befehl
            L.Init("en");
            ui.Notes.Clear();
            Assert.True(await r.ExecuteAsync("inbox.open", c));
            Assert.Equal(L.F("Noch kein Belegeingang eingerichtet – mit „{0}“ anlegen.", L.T("Belegeingang: neuer Job …")), Assert.Single(ui.Notes).Message);
            Assert.Contains("Receipt inbox: new job", Assert.Single(ui.Notes).Message);

            // ohne Jobs (Befehlstests, Selbsttest ohne Ablage): nicht verfügbar, mit Grund
            L.Init("de");
            var (r2, c2, _) = Commands(jobs: false);
            foreach (string id in new[] { "inbox.open", "inbox.runNow", "inbox.newJob", "inbox.editJob", "tasks.open" })
                Assert.Equal("Jobs lassen sich hier nicht einrichten.", r2.WhyNot(id, c2));

            // Aufgaben (Stufe B): öffnet das Aufgabenfenster, auch ohne Job
            Assert.Null(r.WhyNot("tasks.open", c));
            Assert.True(await r.ExecuteAsync("tasks.open", c));
            Assert.Contains(nameof(FakeUiHost.OpenTasksAsync), ui.Calls);
            Assert.True(await r.ExecuteAsync("overview.open", c));
            Assert.Contains(nameof(FakeUiHost.OpenOverviewsAsync), ui.Calls);
            Assert.Equal("Jobs lassen sich hier nicht einrichten.", r2.WhyNot("overview.open", c2));
            Assert.True(await r.ExecuteAsync("bestand.open", c));
            Assert.Contains(nameof(FakeUiHost.OpenBestandAsync), ui.Calls);
            Assert.Equal("Jobs lassen sich hier nicht einrichten.", r2.WhyNot("bestand.open", c2));
            Assert.True(await r.ExecuteAsync("payments.open", c));
            Assert.Contains(nameof(FakeUiHost.OpenPaymentsAsync), ui.Calls);
            Assert.Equal("Jobs lassen sich hier nicht einrichten.", r2.WhyNot("payments.open", c2));
        }

        /// <summary>
        /// I2: Gibt es keinen Job, weil sich eine Job-Datei nicht laden lässt (von Hand bearbeitet, Synchronisationskonflikt, neuere Fassung), sagen
        /// die Befehle nicht „Noch kein Belegeingang eingerichtet“, sondern nennen die Datei und den Grund – als Fehler.
        /// </summary>
        [Fact]
        public async Task NoJob_DamagedJobFile_MessageNamesFile()
        {
            var (r, c, ui) = Commands();
            _t.File("Einstellungen/Jobs/Belege privat.json", "{ von Hand kaputt bearbeitet");

            foreach (string id in new[] { "inbox.open", "inbox.runNow", "inbox.editJob" }) Assert.True(await r.ExecuteAsync(id, c));

            Assert.Equal(3, ui.Notes.Count);
            Assert.All(ui.Notes, n =>
            {
                Assert.True(n.Error);
                Assert.StartsWith(L.F("Kein Job des Belegeingangs geladen: {0}", ""), n.Message);
                Assert.Contains("Belege privat.json", n.Message);
                Assert.DoesNotContain(NoJob, n.Message);
            });
            Assert.Empty(ui.OpenedInboxes);
        }

        /// <summary>Mehrere Jobs: erst wählen, dann der gewählte; einer: ohne Wahl; Wahl abgebrochen: nichts.</summary>
        [Fact]
        public async Task Palette_InboxCommands_PickJobWhenSeveral()
        {
            Job("Belege privat");
            InboxJob buero = Job("Belege Büro");
            var (r, c, ui) = Commands();
            ui.PickJobAnswer = names => names.Single(n => n == "Belege Büro");

            Assert.True(await r.ExecuteAsync("inbox.editJob", c));
            Assert.Equal(["Belege Büro", "Belege privat"], Assert.Single(ui.JobPicks));
            Assert.Equal(buero.Id, Assert.Single(ui.EditedJobs)!.Id);

            Assert.True(await r.ExecuteAsync("inbox.senders", c));   // Absenderliste direkt, ohne Job-Fenster
            Assert.Equal(buero.Id, Assert.Single(ui.EditedSenders).Id);
            Assert.Equal(2, ui.JobPicks.Count);
            ui.JobPicks.RemoveAt(1);

            Assert.True(await r.ExecuteAsync("inbox.open", c));
            Assert.Equal(2, ui.JobPicks.Count);
            Assert.Equal("Belege Büro", Assert.Single(ui.OpenedInboxes));

            // abgebrochen: weder Fenster noch Lauf
            ui.PickJobAnswer = _ => null;
            Assert.True(await r.ExecuteAsync("inbox.open", c));
            Assert.True(await r.ExecuteAsync("inbox.runNow", c));
            Assert.Equal(4, ui.JobPicks.Count);
            Assert.Single(ui.OpenedInboxes);
            Assert.Empty(c.Services.Queue!.Jobs);

            // nur einer: keine Wahl
            Store().Save(new InboxJob { Name = "Belege Büro", Id = buero.Id, InputDir = buero.InputDir, ArchiveRoot = buero.ArchiveRoot }, "Belege Büro");
            File.Delete(Path.Combine(_t.P("Einstellungen"), JobStore.FolderName, "Belege privat.json"));
            Assert.True(await r.ExecuteAsync("inbox.open", c));
            Assert.Equal(4, ui.JobPicks.Count);
            Assert.Equal(["Belege Büro", "Belege Büro"], ui.OpenedInboxes);
        }

        // ---------- Jetzt abarbeiten ----------

        /// <summary>
        /// „Jetzt abarbeiten“: läuft ein Infobereich-Prozess, bekommt er den Lauf (keiner in der eigenen Warteschlange); sonst ein Lauf in der
        /// Warteschlange dieses Fensters. Ohne KI-Anbieter wird nichts gefragt.
        /// </summary>
        [Fact]
        public async Task RunNow_HandsToTrayOrQueues()
        {
            Job("Belege");
            var local = new FakeJobRunner();
            string pipe = TestPipe();
            var (r, c, ui) = Commands(s =>
            {
                s.Host = new JobHost(s.Jobs!, [local]);
                s.JobPipe = pipe;
            });

            // ohne Infobereich: als Lauf in der Warteschlange
            Assert.True(await r.ExecuteAsync("inbox.runNow", c));
            JobRunJob queued = Assert.IsType<JobRunJob>(Assert.Single(c.Services.Queue!.Jobs));
            await queued.Completion.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            Assert.Equal([("Belege", RunReason.Manual)], local.Calls);
            Assert.Equal(("Belege: Lauf gestartet.", false), Assert.Single(ui.Notes));
            Assert.Empty(ui.Authorizations);

            // mit Infobereich: dort, nicht hier
            var tray = new FakeJobRunner();
            using (var server = new JobChannelServer(pipe, new JobHost(Store(), [tray])))
            {
                server.Start();
                Assert.True(await r.ExecuteAsync("inbox.runNow", c));
                await tray.WaitForCallsAsync(1);
                Assert.Equal([("Belege", RunReason.Manual)], tray.Calls);
                Assert.Single(c.Services.Queue.Jobs);
                Assert.Single(local.Calls);
                Assert.Equal("Belege: an ai.TRI im Infobereich übergeben.", ui.Notes[^1].Message);
            }
        }

        /// <summary>
        /// Erstes „Jetzt abarbeiten“ ohne Zustimmung: derselbe Dialog wie im Job-Fenster, nur Senden – abgelehnt läuft der Lauf trotzdem (ohne
        /// Schritt 4). Mit Vorautorisierung und Zustimmung im Tor wird nicht gefragt, mit „Jedes Mal fragen“ nie.
        /// </summary>
        [Fact]
        public async Task RunNow_FirstWithoutConsent_AsksSendOnly_RunsAnyway()
        {
            InboxJob job = Job("Belege");
            KiService ki = Ki();
            var local = new FakeJobRunner();
            var (r, c, ui) = Commands(s =>
            {
                s.Host = new JobHost(s.Jobs!, [local]);
                s.Ki = ki;
            });

            Assert.True(await r.ExecuteAsync("inbox.runNow", c));
            Assert.Equal(job.Id, Assert.Single(ui.Authorizations).Id);
            await Assert.Single(c.Services.Queue!.Jobs).Completion.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            Assert.Single(local.Calls);

            // erteilt (Job-Datei und Tor): nicht mehr gefragt
            JobPreauth p = job.Needs(ki.Settings);
            p.ConfirmedUtc = DateTime.UtcNow;
            job.Preauth = p;
            ki.Gate.Confirm(new KiConsent(KiFeature.Inbox, p.ProviderId, p.Sends, p.ConfirmedUtc, job.Id.ToString("N")));
            Store().Save(job, job.Name);
            Assert.True(await r.ExecuteAsync("inbox.runNow", c));
            Assert.Single(ui.Authorizations);

            // nur die Zustimmung im Tor fehlt (z. B. nach einer Zieländerung): wieder gefragt
            ki.Gate.Revoke(KiFeature.Inbox, job.Id.ToString("N"));
            Assert.True(await r.ExecuteAsync("inbox.runNow", c));
            Assert.Equal(2, ui.Authorizations.Count);

            // „Jedes Mal fragen“: ohne Fenster sendet der Lauf nie – kein Dialog
            KiService askEveryTime = Ki(s => s.Routes[KiFeature.Inbox] = new KiRoute { ProviderId = "claude", AskEveryTime = true });
            c.Services.Ki = askEveryTime;
            Assert.True(await r.ExecuteAsync("inbox.runNow", c));
            Assert.Equal(2, ui.Authorizations.Count);
            await FakeJobRunner.Until(() => local.Calls.Count == 4);
        }

        /// <summary>
        /// „Läuft gerade“ ist kein Fehler (M7): läuft der Job hier schon, kommt kein zweiter Lauf in die Warteschlange, nur ein Hinweis; endet ein
        /// Lauf mit <see cref="RunOutcome.Busy"/> (eine andere Sperre hielt ihn auf), scheitert der Auftrag nicht.
        /// </summary>
        [Fact]
        public async Task RunNow_Busy_NoSecondRun_NotAnError()
        {
            Job("Belege");
            var local = new FakeJobRunner { Hold = true };
            var (r, c, ui) = Commands(s => s.Host = new JobHost(s.Jobs!, [local]));

            Assert.True(await r.ExecuteAsync("inbox.runNow", c));
            await local.WaitForCallsAsync(1);
            Assert.True(await r.ExecuteAsync("inbox.runNow", c));
            Assert.Single(c.Services.Queue!.Jobs);
            var (message, error) = ui.Notes[^1];
            Assert.Equal("Belege: läuft gerade – die Liste zeigt das Ergebnis, sobald der Lauf fertig ist.", message);
            Assert.False(error);
            local.Release();
            await c.Services.Queue.Jobs[0].Completion.WaitAsync(TimeSpan.FromSeconds(30), Ct);

            local.Hold = false;
            local.Result = (_, _) => new RunResult(RunOutcome.Busy, 0, 0, 0, 0, 0, 0, 0, null, "Der Job läuft gerade in einem anderen Prozess.", null);
            Assert.True(await r.ExecuteAsync("inbox.runNow", c));
            JobRunJob busy = Assert.IsType<JobRunJob>(c.Services.Queue.Jobs[^1]);
            await busy.Completion.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            Assert.Equal(RunOutcome.Busy, busy.Result!.Outcome);
            Assert.NotEqual(JobState.Failed, busy.State);
            Assert.False(ui.Notes[^1].Error);
        }

        // ---------- Palette ----------

        static List<string> Ranked(string query)
        {
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            FileCommands.Register(r);
            ViewCommands.Register(r);
            UndoCommands.Register(r);
            InboxCommands.Register(r);
            return PaletteRanking.Filter(r.All.Where(d => d.InPalette).ToList(), query, Array.Empty<string>(), d => d.Id, d => L.T(d.Name),
                d => L.T(d.Keywords), d => d.Dangerous, StringComparer.CurrentCultureIgnoreCase).Select(d => d.Id).ToList();
        }

        /// <summary>„Scans“ (und weitere Suchwörter) finden den Belegeingang in der Palette – deutsch wie englisch.</summary>
        [Fact]
        public void Palette_FindsInboxByKeyword()
        {
            foreach (string lang in new[] { "de", "en" })
            {
                L.Init(lang);
                foreach (string q in new[] { "Scans", "scans", "ocr" })
                {
                    List<string> ids = Ranked(q);
                    Assert.True(ids.Count >= 4, lang + " " + q);
                    Assert.All(ids.Take(4), id => Assert.StartsWith("inbox.", id));
                }
            }
            L.Init("de");
            Assert.Contains("inbox.open", Ranked("posteingang").Take(4));
            Assert.Equal("inbox.open", Ranked("Belegeingang öffnen").First());
        }

        // ---------- Vorschlagsliste ----------

        static TransferEntry Entry(string file, TransferState state, Proposal? p, Marks marks = Marks.None, string? version = "v1")
            => new() { File = file, Sha = new string('a', 64), State = state, Proposal = p, Marks = marks, SettingsVersion = version };

        /// <summary>Vorbelegt sind sichere Vorschläge der jetzigen Fassung – nie alte, ungültige, zurückgestellte oder ohne Vorschlag.</summary>
        [Fact]
        public void List_Preselected_SafeCurrentOnly()
        {
            var safe = new Proposal { Name = "a.pdf", Folder = "Haus", Safe = true };
            Assert.True(InboxList.Preselected(Entry("a", TransferState.Proposed, safe), "v1"));
            Assert.False(InboxList.Preselected(Entry("a", TransferState.Proposed, safe, Marks.OldSettings), "v1"));
            Assert.False(InboxList.Preselected(Entry("a", TransferState.Proposed, safe), "v2"));               // der Lauf markiert erst später
            Assert.True(InboxList.IsOld(Entry("a", TransferState.Proposed, safe), "v2"));
            Assert.False(InboxList.Preselected(Entry("a", TransferState.Deferred, safe), "v1"));
            Assert.False(InboxList.Preselected(Entry("a", TransferState.Proposed, safe, Marks.Invalid), "v1"));
            Assert.False(InboxList.Preselected(Entry("a", TransferState.Proposed, new Proposal { Name = "a.pdf", Folder = "Haus" }), "v1"));
            Assert.False(InboxList.Preselected(Entry("a", TransferState.New, null), "v1"));
            // von Hand Geprüftes hat keine Fassung: nie „alt“
            Assert.False(InboxList.IsOld(Entry("a", TransferState.Proposed, new Proposal { Name = "a.pdf", Folder = "Haus" }, version: null), "v2"));

            // Zeile zum Ablegen: nur mit Name und Ziel, nicht ungültig; ein neuer Absender kommt mit
            Assert.Null(InboxList.RowFor(Entry("a", TransferState.New, null), out string? why));
            Assert.NotNull(why);
            Assert.Null(InboxList.RowFor(Entry("a", TransferState.Proposed, new Proposal { Name = "a.pdf", Folder = "x", Problem = "kaputt" }, Marks.Invalid), out why));
            Assert.Equal("kaputt", why);
            FileRow? row = InboxList.RowFor(Entry("a", TransferState.Proposed,
                new Proposal { Name = "Notar Beispiel - Urkunde - 261201.pdf", Folder = "Haus", NewFolder = true, NewSenderLong = "Notar Dr. Beispiel", NewSenderShort = "Notar Beispiel" },
                Marks.NewSender | Marks.NewFolder), out why);
            Assert.Null(why);
            Assert.Equal(("Notar Beispiel - Urkunde - 261201.pdf", "Haus", true), (row!.Name, row.Folder, row.CreateFolder));
            Assert.Equal(("Notar Dr. Beispiel", "Notar Beispiel"), row.NewSender);
        }

        /// <summary>
        /// Eine von Hand geprüfte Zeile wird „Proposed“ ohne Fassung und nie sicher; die Marken der Eingangsprüfung bleiben, die Notiz geht.
        /// „Im Transfer lassen“ stellt offene Einträge zurück.
        /// </summary>
        [Fact]
        public void List_ApplyManualAndDefer_OnFreshState()
        {
            string jobDir = _t.Dir("Job");
            var store = new TransferStore(jobDir);
            TransferEntry a = Entry(_t.P("Transfer/a.pdf"), TransferState.New, null, Marks.Signed, version: null);
            a.Note = "Die KI lieferte nichts";
            a.KiAttempts = 3;
            TransferEntry b = Entry(_t.P("Transfer/b.pdf"), TransferState.Proposed, new Proposal { Name = "b.pdf", Folder = "Haus", Safe = true });
            store.Update(l => l.AddRange([a, b]));

            var check = new CheckedProposal(new Proposal { Name = "Max Mustermann - Brief - 261201.pdf", Folder = "Haus", Safe = true },
                Marks.NewSender, _t.P("Archiv/Haus/Max Mustermann - Brief - 261201.pdf"));
            TransferEntry? stored = InboxList.ApplyManual(jobDir, a, check, StringComparer.OrdinalIgnoreCase);
            Assert.NotNull(stored);
            TransferEntry now = store.Read().Single(e => e.File == a.File);
            Assert.Equal(TransferState.Proposed, now.State);
            Assert.Equal(Marks.Signed | Marks.NewSender, now.Marks);
            Assert.False(now.Proposal!.Safe);
            Assert.Null(now.SettingsVersion);
            Assert.Null(now.Note);
            Assert.Equal(0, now.KiAttempts);
            Assert.Equal("Max Mustermann - Brief - 261201.pdf", now.Proposal.Name);
            // als von Hand geprüft vermerkt; die Prüfung des Aufrufers bleibt unverändert (M12)
            Assert.True(now.Proposal.Manual);
            Assert.True(check.Proposal.Safe);
            Assert.False(check.Proposal.Manual);
            Assert.True(InboxList.CheckedByHand(now));
            // Strg+A nimmt von Hand Geprüftes nur ohne „zurückgeholt“ und ohne „alte Einstellungen“ (M1)
            now.Marks |= Marks.Returned;
            Assert.False(InboxList.CheckedByHand(now));
            now.Marks = Marks.OldSettings;
            Assert.False(InboxList.CheckedByHand(now));
            Assert.False(InboxList.CheckedByHand(b));                                   // ein Vorschlag der KI ist nicht „von Hand“

            Assert.Equal(2, InboxList.Defer(jobDir, [a, b], StringComparer.OrdinalIgnoreCase));
            Assert.All(store.Read(), e => Assert.Equal(TransferState.Deferred, e.State));
            Assert.False(InboxList.Preselected(store.Read().Single(e => e.File == b.File), "v1"));

            // ein anderer Beleg unter demselben Namen (andere SHA): nichts geändert
            TransferEntry other = Entry(a.File, TransferState.New, null);
            other.Sha = new string('b', 64);
            Assert.Null(InboxList.ApplyManual(jobDir, other, check, StringComparer.OrdinalIgnoreCase));
        }

        // ---------- Fehler ----------

        static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

        /// <summary>
        /// Bereich „Fehler“: Dateien mit dem Grund aus ihrer Begründung (die Begründungen selbst nicht); „Erneut versuchen“ legt eine Datei unter
        /// einem freien Namen in den Eingang zurück und löscht ihre Begründung – bei „bereits verarbeitet“ erst nach Entfernen des Vermerks.
        /// </summary>
        [Fact]
        public async Task Errors_ListAndRetry_BackToInput()
        {
            InboxJob job = Job("Belege");
            IFileSystem fs = TestPlatform.Windows().Fs;
            string jobDir = Store().DirOf(job.Name);
            byte[] doppelt = Encoding.UTF8.GetBytes("%PDF-1.7 Musterstadt doppelt");
            _t.File("Belege/Eingang/Fehler/kaputt.pdf", "kein pdf");
            _t.File("Belege/Eingang/Fehler/kaputt.pdf.txt", "\uFEFFGrund: beschädigt: kein Ende\r\nZeitpunkt: 10.12.2026\r\nJob: Belege\r\n");
            _t.File("Belege/Eingang/Fehler/doppelt.pdf", doppelt);
            _t.File("Belege/Eingang/Fehler/doppelt.pdf.txt", "Grund: bereits verarbeitet am 01.12.2026 als Scan1.pdf\n");
            _t.File("Belege/Eingang/Fehler/ohne.pdf", "ohne Begründung");
            _t.File("Belege/Eingang/Fehler/weg.pdf.txt", "Grund: kein PDF\n");               // verwaiste Begründung (M12): nie eine Fehlerdatei
            _t.File("Belege/Eingang/Fehler/notiz.txt", "eine abgewiesene Textdatei");
            _t.File("Belege/Eingang/Fehler/notiz.txt.txt", "Grund: kein PDF\n");
            _t.File("Belege/Eingang/kaputt.pdf", "neuer Scan gleichen Namens");
            new ProcessedList(jobDir).Upsert(new ProcessedRecord(Sha(doppelt), DateTime.UtcNow, "doppelt.pdf", "doppelt.pdf", null, true));

            IReadOnlyList<ErrorFile> list = InboxErrors.List(fs, job);
            Assert.Equal(["doppelt.pdf", "kaputt.pdf", "notiz.txt", "ohne.pdf"], list.Select(e => Path.GetFileName(e.Path)));
            Assert.Equal(["bereits verarbeitet am 01.12.2026 als Scan1.pdf", "beschädigt: kein Ende", "kein PDF", ""], list.Select(e => e.Reason));

            // nicht verarbeitet: zurück in den Eingang (freier Name), Begründung weg
            string kaputt = list[1].Path;
            Assert.Null(await InboxErrors.ProcessedShaAsync(fs, jobDir, kaputt, Ct));
            string back = await InboxErrors.RetryAsync(fs, job, jobDir, kaputt, null, Ct);
            Assert.Equal(Path.Combine(job.InputDir, "kaputt (2).pdf"), back);
            Assert.Equal("kein pdf", File.ReadAllText(back));
            Assert.False(File.Exists(kaputt));
            Assert.False(File.Exists(kaputt + ".txt"));
            Assert.Equal("neuer Scan gleichen Namens", File.ReadAllText(Path.Combine(job.InputDir, "kaputt.pdf")));

            // bereits verarbeitet: erst den Vermerk entfernen (der Aufrufer fragt vorher)
            string sha = (await InboxErrors.ProcessedShaAsync(fs, jobDir, list[0].Path, Ct))!;
            Assert.Equal(Sha(doppelt), sha);
            back = await InboxErrors.RetryAsync(fs, job, jobDir, list[0].Path, sha, Ct);
            Assert.Null(new ProcessedList(jobDir).Find(sha));
            Assert.Equal(doppelt, File.ReadAllBytes(back));
            Assert.Equal(["notiz.txt", "ohne.pdf"], InboxErrors.List(fs, job).Select(e => Path.GetFileName(e.Path)));
            Assert.False(File.Exists(Path.Combine(job.InputDir, "weg.pdf.txt")));
        }

        /// <summary>
        /// „Erneut versuchen“ bei „bereits verarbeitet“: der Vermerk geht vor dem Zurücklegen – scheitert das Zurücklegen (Eingang weg) oder wird
        /// abgebrochen, kommt er wieder (M2); die Datei bleibt im Fehlerordner.
        /// </summary>
        [Fact]
        public async Task Errors_Retry_MoveFails_ProcessedRecordRestored()
        {
            InboxJob job = Job("Belege");
            IFileSystem fs = TestPlatform.Windows().Fs;
            string jobDir = Store().DirOf(job.Name);
            byte[] doppelt = Encoding.UTF8.GetBytes("%PDF-1.7 Musterstadt doppelt");
            string file = _t.File("Belege/Eingang/Fehler/doppelt.pdf", doppelt);
            var record = new ProcessedRecord(Sha(doppelt), new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc), "Scan1.pdf", "Scan1.pdf", null, true);
            new ProcessedList(jobDir).Upsert(record);
            InboxJob gone = job.Clone();
            gone.InputDir = _t.P("Belege/kein Eingang");                               // den Eingang gibt es nicht: das Verschieben scheitert

            await Assert.ThrowsAnyAsync<IOException>(() => InboxErrors.RetryAsync(fs, gone, jobDir, file, record.Sha, Ct));
            Assert.Equal(record, new ProcessedList(jobDir).Find(record.Sha));
            Assert.True(File.Exists(file));

            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => InboxErrors.RetryAsync(fs, job, jobDir, file, record.Sha, canceled.Token));
            Assert.Equal(record, new ProcessedList(jobDir).Find(record.Sha));
            Assert.True(File.Exists(file));
        }
    }
}
