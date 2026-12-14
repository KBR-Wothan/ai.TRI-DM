using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Belegeingang Schritt 5 (Konzept 5.3, 5.7, 5.8): Ablegen aus dem Transferordner ins Archiv (<see cref="Filer"/>, <see cref="FilingJob"/>),
    /// Lernen bei der Freigabe, Rückgängig über <see cref="UndoJob"/> und die Rückkehr in die Vorschlagsliste (<see cref="InboxIntake"/>) – am
    /// echten Dateisystem (Temp-Ordner), Papierkorb als Ersatz (<see cref="UndoPlannerTests.FakeBin"/>, nichts landet im echten). In der
    /// Sprach-Sammlung, weil Meldungen verglichen werden.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class FilerTests : IDisposable
    {
        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        readonly Env _e = new();

        public void Dispose() => _e.Dispose();

        /// <summary>Eingang mit Transfer, Archiv (Ordner Haus\Strom und Versicherung), Job-Ordner, Journal, Ersatz-Papierkorb.</summary>
        internal sealed class Env : IDisposable
        {
            public readonly TempTree T = new("aitri-filer-");
            public readonly FaultyFileSystem Fs;
            public readonly StubShell Shell;
            public readonly UndoPlannerTests.FakeBin Bin;
            public readonly IPlatform P;
            public readonly InboxJob Job;
            public readonly UndoJournal J;
            public readonly FakeClock Clock = new(new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc));

            public Env()
            {
                L.Init("de");
                var win = TestPlatform.Windows();
                Fs = new FaultyFileSystem(win.Fs);
                Bin = new UndoPlannerTests.FakeBin(T.P("korb"));
                Shell = new StubShell(win.Shell) { RecycleFunc = Bin.Recycle, RestoreFunc = Bin.Restore, CanRestoreFunc = Bin.CanRestore };
                P = new TestPlatform(Fs, Shell);
                Job = new InboxJob { Name = "Belege Test", InputDir = T.Dir("Eingang"), ArchiveRoot = T.Dir("Archiv") };
                T.Dir("Eingang/Transfer");
                T.Dir("Archiv/Haus/Strom");
                T.Dir("Archiv/Versicherung");
                J = new UndoJournal(T.P("einst"));
            }

            public string JobDir => T.P("Einstellungen/Jobs/Belege Test");
            public string Transfer => Job.TransferPath();
            public string Archive => Job.ArchiveRoot;
            public TransferStore Store => new(JobDir);
            public ProcessedList Processed => new(JobDir);
            public LearnedStore Learned => new(JobDir);
            public string TextOf(TransferEntry e) => Path.Combine(JobDir, InboxIntake.TextFolder, e.Sha + ".txt");

            /// <summary>
            /// Ein Beleg im Transfer wie nach Schritt 4: Datei, Eintrag „Proposed“ mit dem Vorschlag der KI, Vermerk in Verarbeitet.json
            /// (unter der SHA des Scans) und erkannter Text.
            /// </summary>
            public TransferEntry Receipt(string scan, string kiName, string kiFolder, string? content = null)
            {
                byte[] data = Encoding.UTF8.GetBytes(content ?? "%PDF-1.7\n% " + scan + "\n%%EOF\n");
                string file = T.File("Eingang/Transfer/" + scan, data);
                string sourceSha = Sha(Encoding.UTF8.GetBytes("Scan " + scan));
                Processed.Upsert(new ProcessedRecord(sourceSha, Clock.UtcNow, scan, scan, null, true));
                var e = new TransferEntry
                {
                    File = file, Sha = Sha(data), SourceSha = sourceSha, OriginalName = scan, State = TransferState.Proposed, AddedUtc = Clock.UtcNow,
                    Proposal = new Proposal { Name = kiName, Folder = kiFolder, KiName = kiName, KiFolder = kiFolder, Reason = "Briefkopf", Safe = true },
                };
                Directory.CreateDirectory(Path.GetDirectoryName(TextOf(e))!);
                File.WriteAllText(TextOf(e), "erkannter Text " + scan);
                Store.Update(l => l.Add(e));
                return e;
            }

            /// <summary>Freigabe (mit Lernen) bzw. automatischer Lauf (ohne).</summary>
            public Filer Filer(bool approval = true, UndoJournal? journal = null) => new(P, Job, JobDir, journal ?? J, approval ? Learned : null);

            public TransferEntry Stored(TransferEntry e) => Store.Read().Single(x => x.Sha == e.Sha);

            public async Task<IntakeResult> Intake()
            {
                using var log = new RunLog(JobDir, Clock.UtcNow);
                return await new InboxIntake(P, new FakePdfTools(), Clock, JobDir, log).RunAsync(Job, Ct);
            }

            public void Dispose() => T.Dispose();
        }

        static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

        static FileRow Row(TransferEntry e, string? name = null, string? folder = null, bool createFolder = false, (string, string)? newSender = null)
            => new(e, name ?? e.Proposal!.Name, folder ?? e.Proposal!.Folder, createFolder, newSender);

        static async Task<Job> Run(Job job, IJobPrompt? prompt = null)
        {
            var queue = new JobQueue(prompt ?? new ScriptedPrompt(), TimeSpan.FromMilliseconds(100));
            queue.Enqueue(job);
            await job.Completion.WaitAsync(Timeout, Ct);
            return job;
        }

        static string[] Files(string dir)
            => Directory.Exists(dir) ? Directory.GetFiles(dir).Select(f => Path.GetFileName(f)!).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray() : [];

        // ---------- Ablegen ----------

        /// <summary>
        /// Freigabe als Auftrag: umbenennen und verschieben ist je Beleg ein Vorgang, alles zusammen eine Rückgängig-Aktion „{Job}: {n} Belege
        /// abgelegt“ mit dem Jobnamen als Herkunft. Einträge „Filed“ mit Ziel, Vermerk in Verarbeitet.json, erkannter Text gelöscht.
        /// </summary>
        [Fact]
        public async Task File_RenamedAndMoved_OneUndoAction()
        {
            TransferEntry a = _e.Receipt("Scan0001.pdf", "Stadtwerke - Abrechnung Strom - 261204.pdf", @"Haus\Strom");
            TransferEntry b = _e.Receipt("Scan0002.pdf", "Musterversicherung - Beitrag - 261201.pdf", "Versicherung");
            var job = new FilingJob(_e.Filer(), [Row(a), Row(b)], _e.Job.Name);
            Assert.Equal("Belege Test: 2 Belege ablegen", job.Title);

            await Run(job);

            Assert.Equal(JobState.Done, job.State);
            string fa = _e.T.P("Archiv/Haus/Strom/Stadtwerke - Abrechnung Strom - 261204.pdf");
            string fb = _e.T.P("Archiv/Versicherung/Musterversicherung - Beitrag - 261201.pdf");
            Assert.Equal(new[] { fa, fb }, job.Outcomes.Select(o => o.FinalPath));
            Assert.All(job.Outcomes, o => Assert.Null(o.Problem));
            Assert.Empty(Files(_e.Transfer));
            Assert.Contains("Scan0001.pdf", File.ReadAllText(fa));
            Assert.Contains("Scan0002.pdf", File.ReadAllText(fb));

            UndoAction act = Assert.Single(_e.J.Recent()).Action;
            Assert.Equal("Belege Test: 2 Belege abgelegt", act.Title);
            Assert.Equal("Belege Test", act.Origin);
            foreach (var (e, final) in new[] { (a, fa), (b, fb) })
            {
                TransferEntry s = _e.Stored(e);
                Assert.Equal(TransferState.Filed, s.State);
                Assert.Equal(final, s.FiledPath);
                Assert.Equal(final, _e.Processed.Find(e.SourceSha)!.FinalPath);
                Assert.False(File.Exists(_e.TextOf(e)));
            }
        }

        /// <summary>
        /// Belegdaten (Stufe A): mit der Ablage in der Datenbank des Einstellungsorts gespeichert – unter der Prüfsumme der Datei, mit dem
        /// Zielpfad, dem Absender aus dem Namen und dem Jobnamen; ohne Belegdaten oder ohne Datenbank nichts. In die Datei selbst wird nichts
        /// geschrieben.
        /// </summary>
        [Fact]
        public async Task File_DataSavedToStore_FileUnchanged()
        {
            _e.Job.Naming = new NamingProfile { Template = "{Absender} - {Betreff} - {Datum}" };
            TransferEntry a = _e.Receipt("Scan0001.pdf", "Stadtwerke - Abrechnung Strom - 261204.pdf", @"Haus\Strom");
            TransferEntry b = _e.Receipt("Scan0002.pdf", "Musterversicherung - Beitrag - 261201.pdf", "Versicherung");
            var data = new DocData { Type = "versorgerabrechnung", Fields = [new DocField { Name = "brutto", Value = "119.00", Certainty = Certainty.High }] };
            _e.Store.Update(l => l.Single(x => x.Sha == a.Sha).Proposal!.Data = data);
            a = _e.Stored(a);
            var docs = new DocStore(_e.T.P("Einstellungen"));
            byte[] before = File.ReadAllBytes(a.File);

            var job = new FilingJob(new Filer(_e.P, _e.Job, _e.JobDir, _e.J, _e.Learned, docs), [Row(a), Row(b)], _e.Job.Name);
            await Run(job);

            Assert.Equal(JobState.Done, job.State);
            Assert.All(job.Outcomes, o => Assert.Null(o.Problem));
            DocRecord r = Assert.Single(docs.All());
            Assert.Equal(a.Sha, r.Sha);
            Assert.Equal(job.Outcomes[0].FinalPath, r.Path);
            Assert.Equal(("versorgerabrechnung", "Stadtwerke", "Belege Test", DocTypes.DefaultClient), (r.Type, r.Sender, r.Job, r.Client));
            Assert.Equal("119.00", r.Fields.Single().Value);
            Assert.Equal(before, File.ReadAllBytes(job.Outcomes[0].FinalPath!));   // nichts in die Datei geschrieben
            Assert.Null(docs.Get(b.Sha));
        }

        /// <summary>Je Beleg genau ein Schritt „Moved“ vom Transfernamen zum endgültigen Namen – keine Ketten (Umbenennen, dann Verschieben).</summary>
        [Fact]
        public async Task File_OneMovedStepPerReceipt_NoChain()
        {
            TransferEntry a = _e.Receipt("Scan0001.pdf", "A - Rechnung - 261204.pdf", @"Haus\Strom");
            TransferEntry b = _e.Receipt("Scan0002.pdf", "B - Rechnung - 261204.pdf", @"Haus\Strom");

            IReadOnlyList<FileOutcome> r = await _e.Filer().FileAsync([Row(a), Row(b)], _e.Job.Name, null, Ct);

            UndoAction act = Assert.Single(_e.J.Recent()).Action;
            Assert.Equal(new[] { UndoStepKind.Moved, UndoStepKind.Moved }, act.Steps.Select(s => s.Kind));
            Assert.Equal(new[] { a.File, b.File }, act.Steps.Select(s => s.From));
            Assert.Equal(r.Select(o => o.FinalPath), act.Steps.Select(s => s.To));
            Assert.All(act.Steps, s => Assert.False(s.Stamp!.IsDir));
        }

        /// <summary>Review Focus 3: am Ziel entstand inzwischen eine andere Datei gleichen Namens – „ (2)“, nie überschrieben.</summary>
        [Fact]
        public async Task File_TargetAppearedMeanwhile_Suffix_NeverOverwrite()
        {
            TransferEntry a = _e.Receipt("Scan0001.pdf", "Stadtwerke - Abrechnung - 261204.pdf", @"Haus\Strom");
            string taken = _e.T.File("Archiv/Haus/Strom/Stadtwerke - Abrechnung - 261204.pdf", "eine andere Datei");

            FileOutcome o = Assert.Single(await _e.Filer().FileAsync([Row(a)], _e.Job.Name, null, Ct));

            string suffixed = _e.T.P("Archiv/Haus/Strom/Stadtwerke - Abrechnung - 261204 (2).pdf");
            Assert.Equal(suffixed, o.FinalPath);
            Assert.Null(o.Problem);
            Assert.Equal("eine andere Datei", File.ReadAllText(taken));
            Assert.Contains("Scan0001.pdf", File.ReadAllText(suffixed));
            Assert.All(_e.Fs.Renames, x => Assert.False(x.Replace));
            Assert.Equal(suffixed, _e.Stored(a).FiledPath);
            // gelernt wird der freigegebene Name, nicht der Zusatz der Kollision (die Beispiele lehrten die KI sonst „ (2)“) – R29
            LearnedEntry learned = Assert.Single(_e.Learned.All());
            Assert.Equal("Stadtwerke - Abrechnung - 261204.pdf", learned.FinalName);
            Assert.False(learned.Corrected);
        }

        /// <summary>Review Focus 3: am Ziel liegt inzwischen eine inhaltsgleiche Datei – „bereits im Archiv“, nichts verschoben, keine Aktion.</summary>
        [Fact]
        public async Task File_IdenticalAppearedMeanwhile_AlreadyInArchive_NothingMoved()
        {
            TransferEntry a = _e.Receipt("Scan0001.pdf", "Stadtwerke - Abrechnung - 261204.pdf", @"Haus\Strom");
            string same = _e.T.P("Archiv/Haus/Strom/Stadtwerke - Abrechnung - 261204.pdf");
            File.Copy(a.File, same);

            FileOutcome o = Assert.Single(await _e.Filer().FileAsync([Row(a)], _e.Job.Name, null, Ct));

            Assert.True(o.AlreadyInArchive);
            Assert.Equal(same, o.FinalPath);
            Assert.True(File.Exists(a.File));
            Assert.Equal(["Stadtwerke - Abrechnung - 261204.pdf"], Files(_e.T.P("Archiv/Haus/Strom")));
            TransferEntry s = _e.Stored(a);
            Assert.Equal(TransferState.AlreadyInArchive, s.State);
            Assert.True(s.Marks.HasFlag(Marks.AlreadyInArchive));
            Assert.Null(s.FiledPath);
            Assert.Empty(_e.J.Recent());
            Assert.Null(_e.Processed.Find(a.SourceSha)!.FinalPath);
        }

        /// <summary>Review Focus 3: der Zielordner ist inzwischen verschwunden – Problem, nichts angelegt, Eintrag wie vorher.</summary>
        [Fact]
        public async Task File_FolderGoneMeanwhile_Problem_NotCreated()
        {
            TransferEntry a = _e.Receipt("Scan0001.pdf", "Stadtwerke - Abrechnung - 261204.pdf", @"Haus\Strom");
            Directory.Delete(_e.T.P("Archiv/Haus/Strom"));

            FileOutcome o = Assert.Single(await _e.Filer().FileAsync([Row(a)], _e.Job.Name, null, Ct));

            Assert.Null(o.FinalPath);
            Assert.Equal(L.F("Zielordner fehlt: {0}", _e.T.P("Archiv/Haus/Strom")), o.Problem);
            Assert.False(Directory.Exists(_e.T.P("Archiv/Haus/Strom")));
            Assert.True(File.Exists(a.File));
            Assert.Equal(TransferState.Proposed, _e.Stored(a).State);
            Assert.Empty(_e.J.Recent());
        }

        /// <summary>Ein neuer Ordner (genau eine Ebene) entsteht nur bei der Freigabe; ein automatischer Lauf legt nie einen an.</summary>
        [Fact]
        public async Task File_NewFolder_OnlyOnApproval_AutoRefuses()
        {
            TransferEntry a = _e.Receipt("Scan0001.pdf", "Neue Versicherung - Police - 261201.pdf", @"Versicherung\Neue Versicherung");
            string folder = _e.T.P("Archiv/Versicherung/Neue Versicherung");

            FileOutcome auto = Assert.Single(await _e.Filer(approval: false).FileAsync([Row(a, createFolder: true)], _e.Job.Name, null, Ct));

            Assert.Null(auto.FinalPath);
            Assert.Equal(L.T("Neue Ordner legt nur die Freigabe an, nie ein automatischer Lauf."), auto.Problem);
            Assert.False(Directory.Exists(folder));
            Assert.True(File.Exists(a.File));
            Assert.Equal(TransferState.Proposed, _e.Stored(a).State);
            Assert.Empty(_e.J.Recent());

            FileOutcome approved = Assert.Single(await _e.Filer().FileAsync([Row(a, createFolder: true)], _e.Job.Name, null, Ct));

            Assert.Null(approved.Problem);
            Assert.Equal(Path.Combine(folder, "Neue Versicherung - Police - 261201.pdf"), approved.FinalPath);
            UndoAction act = Assert.Single(_e.J.Recent()).Action;
            Assert.Equal(new[] { UndoStepKind.Created, UndoStepKind.Moved }, act.Steps.Select(s => s.Kind));
            Assert.Equal(folder, act.Steps[0].To);
            Assert.Equal(1, act.Steps[0].Tree!.Files);                                                     // so, wie der Ordner am Ende ist

            // mehr als eine neue Ebene: nie
            TransferEntry b = _e.Receipt("Scan0002.pdf", "X - Y - 261201.pdf", @"Neu\Tiefer");
            FileOutcome deep = Assert.Single(await _e.Filer().FileAsync([Row(b, createFolder: true)], _e.Job.Name, null, Ct));
            Assert.Equal(L.F("Zielordner fehlt: {0}", _e.T.P("Archiv/Neu/Tiefer")), deep.Problem);
            Assert.False(Directory.Exists(_e.T.P("Archiv/Neu")));
        }

        /// <summary>Ein neuer Absender kommt mit der Ablage in die Absenderliste des Jobs (R27) – nicht, wenn die Zeile scheitert.</summary>
        [Fact]
        public async Task File_NewSender_AddedToJobList()
        {
            TransferEntry a = _e.Receipt("Scan0001.pdf", "Neue Versicherung - Police - 261201.pdf", "Versicherung");
            TransferEntry b = _e.Receipt("Scan0002.pdf", "Andere AG - Brief - 261201.pdf", @"Gibt es nicht");

            IReadOnlyList<FileOutcome> r = await _e.Filer().FileAsync(
                [Row(a, newSender: ("Neue Versicherung AG", "Neue Versicherung")), Row(b, newSender: ("Andere Aktiengesellschaft", "Andere AG"))],
                _e.Job.Name, null, Ct);

            Assert.Null(r[0].Problem);
            Assert.NotNull(r[1].Problem);
            SenderList list = JobSenders.For(new InboxJob(), _e.JobDir).Load();
            Assert.Equal("Neue Versicherung", list.ShortFor("Neue Versicherung AG"));
            Assert.Null(list.ShortFor("Andere Aktiengesellschaft"));
        }

        /// <summary>Jede Freigabe wird gelernt; „Korrektur“, wenn Name oder Ordner vom Vorschlag der KI abweichen.</summary>
        [Fact]
        public async Task File_Approval_Learned_CorrectedFlag()
        {
            TransferEntry a = _e.Receipt("Scan0001.pdf", "Stadtwerke - Abrechnung - 261204.pdf", @"Haus\Strom");
            TransferEntry b = _e.Receipt("Scan0002.pdf", "Schornsteinfeger - Rechnung - 261130.pdf", @"Haus\Strom");
            _e.T.Dir("Archiv/Haus/Schornsteinfeger");

            await _e.Filer().FileAsync([Row(a), Row(b, folder: @"Haus\Schornsteinfeger")], _e.Job.Name, null, Ct);

            IReadOnlyList<LearnedEntry> learned = _e.Learned.All();
            Assert.Equal(2, learned.Count);
            LearnedEntry la = learned.Single(l => l.Sha == a.Sha), lb = learned.Single(l => l.Sha == b.Sha);
            Assert.False(la.Corrected);
            Assert.True(lb.Corrected);
            Assert.Equal(_e.Archive, lb.Root);
            Assert.Equal(("Schornsteinfeger - Rechnung - 261130.pdf", @"Haus\Strom"), (lb.KiName, lb.KiFolder));
            Assert.Equal(("Schornsteinfeger - Rechnung - 261130.pdf", @"Haus\Schornsteinfeger"), (lb.FinalName, lb.FinalFolder));
            Assert.Equal("Schornsteinfeger", lb.Sender);
            Assert.Equal("Stadtwerke", la.Sender);

            // nur ein anderer Name zählt ebenso
            TransferEntry c = _e.Receipt("Scan0003.pdf", "Stadtwerke - Abschlag - 261204.pdf", @"Haus\Strom");
            await _e.Filer().FileAsync([Row(c, name: "Stadtwerke - Abschlag Strom - 261204.pdf")], _e.Job.Name, null, Ct);
            Assert.True(_e.Learned.All().Single(l => l.Sha == c.Sha).Corrected);
        }

        /// <summary>Ein automatischer Lauf lernt nichts (es gab keine Freigabe).</summary>
        [Fact]
        public async Task File_Auto_NothingLearned()
        {
            TransferEntry a = _e.Receipt("Scan0001.pdf", "Stadtwerke - Abrechnung - 261204.pdf", @"Haus\Strom");

            FileOutcome o = Assert.Single(await _e.Filer(approval: false).FileAsync([Row(a)], _e.Job.Name, null, Ct));

            Assert.Null(o.Problem);
            Assert.NotNull(o.FinalPath);
            Assert.Empty(_e.Learned.All());
            Assert.False(File.Exists(Path.Combine(_e.JobDir, LearnedStore.FileName)));
        }

        /// <summary>Scheitert eine Zeile, kommt ihr Eintrag auf den vorigen Zustand zurück; die anderen laufen weiter.</summary>
        [Fact]
        public async Task RowFailure_OthersContinue_EntryRestored()
        {
            TransferEntry a = _e.Receipt("Scan0001.pdf", "A - Rechnung - 261204.pdf", @"Haus\Strom");
            TransferEntry b = _e.Receipt("Scan0002.pdf", "B - Rechnung - 261204.pdf", @"Haus\Strom");
            TransferEntry c = _e.Receipt("Scan0003.pdf", "C - Rechnung - 261204.pdf", @"Haus\Strom");
            _e.Store.Update(l => l.Single(x => x.Sha == b.Sha).State = TransferState.Deferred);
            _e.Fs.BeforeCall = (m, p) =>
            {
                if (m == nameof(IFileSystem.Rename) && string.Equals(p, b.File, StringComparison.OrdinalIgnoreCase))
                    throw new FsException(FsError.AccessDenied, p, "Zugriff verweigert");
            };

            IReadOnlyList<FileOutcome> r = await _e.Filer().FileAsync([Row(a), Row(b), Row(c)], _e.Job.Name, null, Ct);

            Assert.NotNull(r[0].FinalPath);
            Assert.Null(r[1].FinalPath);
            Assert.Contains("Zugriff verweigert", r[1].Problem);
            Assert.NotNull(r[2].FinalPath);
            Assert.True(File.Exists(b.File));
            TransferEntry sb = _e.Stored(b);
            Assert.Equal(TransferState.Deferred, sb.State);                                              // der vorige Zustand
            Assert.Null(sb.FiledPath);
            Assert.Equal(TransferState.Filed, _e.Stored(c).State);
            Assert.Equal(2, Assert.Single(_e.J.Recent()).Action.Steps.Count);
            Assert.Null(_e.Learned.All().SingleOrDefault(l => l.Sha == b.Sha));
        }

        /// <summary>
        /// Absturz mitten im Ablegen: ein Eintrag blieb „Filing“. Der nächste Aufruf (er hat die Ablage des Jobs für sich) räumt auf: Datei
        /// noch im Transfer → zurück auf den Vorschlag; schon am vorgesehenen Ziel (gleiche SHA) → abgelegt.
        /// </summary>
        [Fact]
        public async Task StaleFiling_AfterCrash_RecoveredAtNextCall()
        {
            TransferEntry a = _e.Receipt("Scan0001.pdf", "A - Rechnung - 261204.pdf", @"Haus\Strom");
            TransferEntry b = _e.Receipt("Scan0002.pdf", "B - Rechnung - 261204.pdf", @"Haus\Strom");
            string target = _e.T.P("Archiv/Haus/Strom/B - Rechnung - 261204.pdf");
            File.Move(b.File, target);
            _e.Store.Update(l =>
            {
                l.Single(x => x.Sha == a.Sha).State = TransferState.Filing;
                TransferEntry x = l.Single(x => x.Sha == b.Sha);
                x.State = TransferState.Filing;
                x.FiledPath = target;
            });

            Assert.Empty(await _e.Filer().FileAsync([], _e.Job.Name, null, Ct));

            Assert.Equal(TransferState.Proposed, _e.Stored(a).State);
            TransferEntry sb = _e.Stored(b);
            Assert.Equal(TransferState.Filed, sb.State);
            Assert.Equal(target, sb.FiledPath);
            Assert.Equal(target, _e.Processed.Find(b.SourceSha)!.FinalPath);
        }

        // ---------- Rückgängig ----------

        /// <summary>Strg+Z: die Belege kommen unter ihrem Scan-Namen in den Transfer zurück, der neu angelegte Ordner in den Papierkorb.</summary>
        [Fact]
        public async Task Undo_RestoresScanNames_RecyclesNewFolder()
        {
            TransferEntry a = _e.Receipt("Scan0001.pdf", "Neue Versicherung - Police - 261201.pdf", @"Versicherung\Neue Versicherung");
            TransferEntry b = _e.Receipt("Scan0002.pdf", "Neue Versicherung - Beitrag - 261201.pdf", @"Versicherung\Neue Versicherung");
            string folder = _e.T.P("Archiv/Versicherung/Neue Versicherung");
            await _e.Filer().FileAsync([Row(a, createFolder: true), Row(b, createFolder: true)], _e.Job.Name, null, Ct);
            UndoAction act = _e.J.LatestOpen()!;
            Assert.Equal(new[] { UndoStepKind.Created, UndoStepKind.Moved, UndoStepKind.Moved }, act.Steps.Select(s => s.Kind));

            UndoCheck check = UndoPlanner.Check(_e.P, act);
            Assert.True(check.CanUndo, string.Join(" | ", check.Problems));
            Job undo = await Run(new UndoJob(_e.P, _e.J, act));

            Assert.Equal(JobState.Done, undo.State);
            Assert.Equal(["Scan0001.pdf", "Scan0002.pdf"], Files(_e.Transfer));
            Assert.False(Directory.Exists(folder));
            Assert.Equal(new[] { folder }, _e.Bin.Items);
            Assert.True(Assert.Single(_e.J.Recent()).Undone);
        }

        /// <summary>Über Laufwerke abgelegt (kopiert, geprüft, Quelle gelöscht): Rückgängig bringt den Beleg unter dem Scan-Namen zurück.</summary>
        [Fact]
        public async Task Undo_CrossVolume_BackUnderScanName()
        {
            _e.Fs.SameVolumeResult = false;
            TransferEntry a = _e.Receipt("Scan0001.pdf", "Stadtwerke - Abrechnung - 261204.pdf", @"Haus\Strom");
            byte[] data = File.ReadAllBytes(a.File);

            FileOutcome o = Assert.Single(await _e.Filer().FileAsync([Row(a)], _e.Job.Name, null, Ct));
            Assert.Null(o.Problem);
            Assert.False(File.Exists(a.File));
            Assert.Empty(TempTree.PartFiles(_e.T.Root));

            Job undo = await Run(new UndoJob(_e.P, _e.J, _e.J.LatestOpen()!));

            Assert.Equal(JobState.Done, undo.State);
            Assert.Equal(data, File.ReadAllBytes(a.File));
            Assert.False(File.Exists(o.FinalPath));
            Assert.Empty(TempTree.PartFiles(_e.T.Root));
            Assert.Empty(Directory.GetDirectories(_e.Transfer));                                           // kein Hilfsordner bleibt
        }

        /// <summary>
        /// Neuer Ordner auf einem Laufwerk ohne Papierkorb (NAS): sein „Created“ kommt in eine eigene Aktion vor der Ablage – die Ablage bleibt
        /// rücknehmbar, der leere Ordner bleibt stehen.
        /// </summary>
        [Fact]
        public async Task NewFolderWithoutRecycleBin_OwnUndoAction_FilingStillUndoable()
        {
            _e.Shell.CanRecycleFunc = p => !FsPath.IsSameOrInside(_e.Archive, p, StringComparer.OrdinalIgnoreCase);
            TransferEntry a = _e.Receipt("Scan0001.pdf", "Neue Versicherung - Police - 261201.pdf", @"Versicherung\Neue Versicherung");
            string folder = _e.T.P("Archiv/Versicherung/Neue Versicherung");

            await _e.Filer().FileAsync([Row(a, createFolder: true)], _e.Job.Name, null, Ct);

            var recent = _e.J.Recent();
            Assert.Equal(2, recent.Count);
            UndoAction filing = recent[0].Action, folders = recent[1].Action;                            // die Ordner-Aktion zuerst aufgezeichnet
            Assert.Equal("Belege Test: 1 Beleg abgelegt", filing.Title);
            Assert.Equal(UndoStepKind.Moved, Assert.Single(filing.Steps).Kind);
            Assert.Equal("Belege Test: 1 Ordner angelegt", folders.Title);
            Assert.Equal(folder, Assert.Single(folders.Steps).To);
            Assert.Equal(UndoStepKind.Created, folders.Steps[0].Kind);
            Assert.Equal(L.T("Kein Papierkorb – würde endgültig gelöscht") + ": " + folder, Assert.Single(UndoPlanner.Check(_e.P, folders).Problems));

            UndoCheck check = UndoPlanner.Check(_e.P, filing);
            Assert.True(check.CanUndo, string.Join(" | ", check.Problems));
            Job undo = await Run(new UndoJob(_e.P, _e.J, filing));
            Assert.Equal(JobState.Done, undo.State);
            Assert.True(File.Exists(a.File));
            Assert.True(Directory.Exists(folder));                                                         // der leere Ordner bleibt stehen
            Assert.Empty(Directory.GetFileSystemEntries(folder));
            Assert.False(UndoPlanner.Check(_e.P, folders).CanUndo);
        }

        /// <summary>
        /// Langsame Ablage (NAS, Prüfsummen): die Änderungszeit des neuen Ordners liegt nach dem letzten Verschieben 10 s nach dem Anlegen. Der
        /// Stempel des Ordners stammt vom Ende des Vorgangs (<see cref="UndoRecorder.Commit()"/>), nicht vom Anlegen – rücknehmbar.
        /// </summary>
        [Fact]
        public async Task Undo_SlowFiling_FolderStampAtCommit_Undoable()
        {
            TransferEntry a = _e.Receipt("Scan0001.pdf", "Neu - Brief - 261201.pdf", @"Versicherung\Neu");
            TransferEntry b = _e.Receipt("Scan0002.pdf", "Neu - Police - 261201.pdf", @"Versicherung\Neu");
            string folder = _e.T.P("Archiv/Versicherung/Neu");
            string last = Path.Combine(folder, "Neu - Police - 261201.pdf");
            bool slowed = false;
            _e.Fs.BeforeCall = (m, p) =>
            {
                // nach dem letzten Verschieben: der Ordner ist 10 s nach dem Anlegen zuletzt geändert
                if (!slowed && m == nameof(IFileSystem.Stat) && string.Equals(p, last, StringComparison.OrdinalIgnoreCase) && File.Exists(p))
                {
                    slowed = true;
                    Directory.SetLastWriteTimeUtc(folder, Directory.GetLastWriteTimeUtc(folder).AddSeconds(10));
                }
            };

            await _e.Filer().FileAsync([Row(a, createFolder: true), Row(b, createFolder: true)], _e.Job.Name, null, Ct);
            _e.Fs.BeforeCall = null;

            Assert.True(slowed);
            UndoAction act = _e.J.LatestOpen()!;
            Assert.Equal(UndoStepKind.Created, act.Steps[0].Kind);
            Assert.True(act.Steps[0].Stamp!.Matches(FileStamp.From(_e.Fs.Stat(folder)!)));
            UndoCheck check = UndoPlanner.Check(_e.P, act);
            Assert.True(check.CanUndo, string.Join(" | ", check.Problems));
            Job undo = await Run(new UndoJob(_e.P, _e.J, act));
            Assert.Equal(JobState.Done, undo.State);
            Assert.Equal(new[] { folder }, _e.Bin.Items);
        }

        /// <summary>Legt zwei Belege in einen neuen Ordner ab; liefert Ordner und Ziel des zweiten (der beim Zurücknehmen zuerst drankommt).</summary>
        async Task<(string Folder, string Second, TransferEntry A, TransferEntry B)> FileTwoIntoNewFolder(UndoJournal journal)
        {
            TransferEntry a = _e.Receipt("Scan0001.pdf", "Neu - Brief - 261201.pdf", @"Versicherung\Neu");
            TransferEntry b = _e.Receipt("Scan0002.pdf", "Neu - Police - 261201.pdf", @"Versicherung\Neu");
            IReadOnlyList<FileOutcome> r = await _e.Filer(journal: journal).FileAsync([Row(a, createFolder: true), Row(b, createFolder: true)], _e.Job.Name, null, Ct);
            Assert.All(r, o => Assert.Null(o.Problem));
            return (_e.T.P("Archiv/Versicherung/Neu"), r[1].FinalPath!, a, b);
        }

        /// <summary>
        /// Die erste Rücknahme scheitert an einer gesperrten Datei: der andere Beleg ist zurück, der Ordner bleibt (darin liegt noch etwas) –
        /// nichts wandert mit in den Papierkorb. Nach der Freigabe der Datei nimmt die zweite den Rest zurück, der Ordner kommt zuletzt in den
        /// Papierkorb.
        /// </summary>
        [Fact]
        public async Task Undo_PartialFailure_ThenRest_FolderRecycledAtEnd()
        {
            var (folder, second, a, b) = await FileTwoIntoNewFolder(_e.J);
            UndoAction act = _e.J.LatestOpen()!;
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Skip);

            Job first;
            using (new FileStream(second, FileMode.Open, FileAccess.Read, FileShare.Read))                  // gesperrt
                first = await Run(new UndoJob(_e.P, _e.J, act), prompt);

            Assert.Equal(JobState.DoneWithIssues, first.State);
            Assert.Equal(second, Assert.Single(prompt.Errors).Path);
            Assert.True(File.Exists(a.File));
            Assert.True(File.Exists(second));
            Assert.True(Directory.Exists(folder));
            Assert.Empty(_e.Bin.Recycled);
            Assert.Contains(first.Issues, i => i.Path == folder);
            UndoAction rest = _e.J.LatestOpen()!;
            Assert.Equal(act.Id, rest.Id);
            Assert.Equal(new[] { 1 }, rest.UndoneSteps);
            UndoCheck check = UndoPlanner.Check(_e.P, rest);
            Assert.True(check.CanUndo, string.Join(" | ", check.Problems));

            Job again = await Run(new UndoJob(_e.P, _e.J, rest));

            Assert.Equal(JobState.Done, again.State);
            Assert.True(File.Exists(b.File));
            Assert.Equal(["Scan0001.pdf", "Scan0002.pdf"], Files(_e.Transfer));
            Assert.Equal(new[] { folder }, _e.Bin.Items);
            Assert.True(Assert.Single(_e.J.Recent()).Undone);
        }

        /// <summary>
        /// Nach der Teilrücknahme stehen neue Stempel und Zusammenfassungen der offenen Ordner-Schritte im Journal (eigene Zeile): die
        /// Instanz des Ablegens (anderer „Prozess“) sieht sie, prüft gegen sie und nimmt den Rest zurück.
        /// </summary>
        [Fact]
        public async Task Undo_PartialFailure_RestampVisibleInSecondJournal()
        {
            var jobJournal = new UndoJournal(_e.T.P("einst"));                                             // „Prozess“ des Ablegens
            var (folder, second, _, b) = await FileTwoIntoNewFolder(jobJournal);
            UndoAction act = _e.J.LatestOpen()!;                                                         // die Oberfläche
            TreeStamp before = act.Steps[0].Tree!;
            Assert.Equal(2, before.Files);

            using (new FileStream(second, FileMode.Open, FileAccess.Read, FileShare.Read))
                await Run(new UndoJob(_e.P, _e.J, act), new ScriptedPrompt().Error(ErrorAnswer.Skip));

            string line = Assert.Single(File.ReadAllLines(_e.T.P("einst/undo.jsonl")), l => l.Contains("undoneSteps"));
            Assert.Contains("\"stamps\"", line);
            UndoAction seen = jobJournal.LatestOpen()!;
            Assert.Equal(act.Id, seen.Id);
            Assert.Equal(new[] { 1 }, seen.UndoneSteps);
            Assert.Equal(1, seen.Steps[0].Tree!.Files);                                                   // so, wie der Ordner jetzt ist
            Assert.True(seen.Steps[0].Stamp!.Matches(FileStamp.From(_e.Fs.Stat(folder)!)));
            Assert.Equal(act.Steps[2], seen.Steps[2]);                                                    // ein Datei-Schritt bleibt, wie er war
            UndoCheck check = UndoPlanner.Check(_e.P, seen);
            Assert.True(check.CanUndo, string.Join(" | ", check.Problems));

            // ohne die neuen Stempel ließe sich der Rest nie zurücknehmen
            UndoAction stale = seen with { Steps = act.Steps };
            Assert.False(UndoPlanner.Check(_e.P, stale).CanUndo);

            Job again = await Run(new UndoJob(_e.P, jobJournal, seen));
            Assert.Equal(JobState.Done, again.State);
            Assert.True(File.Exists(b.File));
            foreach (UndoJournal j in new[] { jobJournal, _e.J }) Assert.True(Assert.Single(j.Recent()).Undone);
        }

        /// <summary>
        /// Nach Rückgängig kommt der Beleg in die Vorschlagsliste zurück: der nächste Abgleich findet die Datei mit der SHA eines abgelegten
        /// Eintrags – „Proposed“ mit dem alten Vorschlag, Gelerntes entfernt, Ziel in Verarbeitet.json geleert; der übernommene Absender bleibt.
        /// </summary>
        [Fact]
        public async Task AfterUndo_ProposedAgain_LearnedRemoved()
        {
            TransferEntry a = _e.Receipt("Scan0001.pdf", "Neue Versicherung - Police - 261201.pdf", "Versicherung");
            await _e.Filer().FileAsync([Row(a, newSender: ("Neue Versicherung AG", "Neue Versicherung"))], _e.Job.Name, null, Ct);
            Assert.Single(_e.Learned.All());
            Job undo = await Run(new UndoJob(_e.P, _e.J, _e.J.LatestOpen()!));
            Assert.Equal(JobState.Done, undo.State);

            await _e.Intake();

            TransferEntry s = Assert.Single(_e.Store.Read());
            Assert.Equal(TransferState.Proposed, s.State);
            Assert.Equal(a.File, s.File);
            Assert.Null(s.FiledPath);
            Assert.Equal("Neue Versicherung - Police - 261201.pdf", s.Proposal!.Name);
            Assert.Equal("Versicherung", s.Proposal.Folder);
            Assert.Equal(a.SourceSha, s.SourceSha);
            Assert.Empty(_e.Learned.All());
            Assert.Null(_e.Processed.Find(a.SourceSha)!.FinalPath);
            Assert.Equal("Neue Versicherung", JobSenders.For(new InboxJob(), _e.JobDir).Load().ShortFor("Neue Versicherung AG"));
            // vom Nutzer zurückgeholt: nie mehr „sicher“ (kein automatisches Ablegen, nicht vorbelegt), mit Hinweis – R29
            Assert.True(a.Proposal!.Safe);
            Assert.False(s.Proposal.Safe);
            Assert.Equal(L.T("zurückgeholt – bitte prüfen"), s.Note);
            // die Marke bleibt auch über einen neuen Vorschlag (Task 11: ein Lauf schlägt neu vor, aber nie „sicher“)
            Assert.True(s.Marks.HasFlag(Marks.Returned), s.Marks.ToString());
        }

        /// <summary>
        /// R29: was „Filing“ liegen blieb, wird nach Prüfsumme entschieden, nie nach dem Pfad allein. Absturz nach dem Verschieben, vor dem
        /// Vermerk; danach kam ein neuer Scan unter demselben Transfernamen: der Eintrag ist abgelegt (Datei am vorgesehenen Ziel), nicht wieder
        /// ein Vorschlag auf dem fremden Beleg. Ein Eintrag, dessen Datei weder im Transfer noch am Ziel liegt, verschwindet – der neue Beleg
        /// bleibt unberührt.
        /// </summary>
        [Fact]
        public async Task Recover_TransferNameNowHoldsOtherReceipt_NotRevived()
        {
            TransferEntry a = _e.Receipt("Scan0001.pdf", "A - Rechnung - 261204.pdf", @"Haus\Strom");
            TransferEntry b = _e.Receipt("Scan0002.pdf", "B - Rechnung - 261204.pdf", @"Haus\Strom");
            string target = _e.T.P("Archiv/Haus/Strom/A - Rechnung - 261204.pdf");
            File.Move(a.File, target);
            File.Move(b.File, Path.Combine(_e.T.Dir("Woanders"), "Scan0002.pdf"));
            _e.Store.Update(l =>
            {
                TransferEntry x = l.Single(x => x.Sha == a.Sha);
                x.State = TransferState.Filing;
                x.FiledPath = target;
                l.Single(x => x.Sha == b.Sha).State = TransferState.Filing;
            });
            File.WriteAllText(a.File, "%PDF neuer Scan eins");
            File.WriteAllText(b.File, "%PDF neuer Scan zwei");

            Assert.Empty(await _e.Filer().FileAsync([], _e.Job.Name, null, Ct));

            TransferEntry s = Assert.Single(_e.Store.Read());
            Assert.Equal(a.Sha, s.Sha);
            Assert.Equal(TransferState.Filed, s.State);
            Assert.Equal(target, s.FiledPath);
            Assert.Equal(target, _e.Processed.Find(a.SourceSha)!.FinalPath);
            Assert.Equal("%PDF neuer Scan eins", File.ReadAllText(a.File));
            Assert.Equal("%PDF neuer Scan zwei", File.ReadAllText(b.File));
            Assert.Contains("Scan0001.pdf", File.ReadAllText(target));
        }

        /// <summary>
        /// R29: beide Exemplare blieben (Kopie geprüft am Ziel, Löschen der Quelle und Nachsehen scheiterten). Der Eintrag bleibt „Filing“ mit
        /// dem vorgesehenen Ziel, das Problem steht im Ergebnis; der nächste Aufruf entscheidet nach Prüfsumme: Quelle noch da → Vorschlag,
        /// Quelle doch weg und Ziel gleich → abgelegt.
        /// </summary>
        [Fact]
        public async Task BothCopiesKept_EntryStaysFiling_NextCallDecidesBySha()
        {
            _e.Fs.SameVolumeResult = false;
            TransferEntry a = _e.Receipt("Scan0001.pdf", "A - Rechnung - 261204.pdf", @"Haus\Strom");
            TransferEntry b = _e.Receipt("Scan0002.pdf", "B - Rechnung - 261204.pdf", @"Haus\Strom");
            string ta = _e.T.P("Archiv/Haus/Strom/A - Rechnung - 261204.pdf"), tb = _e.T.P("Archiv/Haus/Strom/B - Rechnung - 261204.pdf");
            var statFails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _e.Fs.BeforeCall = (m, p) =>
            {
                if (m == nameof(IFileSystem.Stat) && statFails.Remove(p)) throw new FsException(FsError.NetworkUnreachable, p, "Netzwerkpfad nicht erreichbar");
                if (m != nameof(IFileSystem.DeleteFile) || !(string.Equals(p, a.File, StringComparison.OrdinalIgnoreCase) || string.Equals(p, b.File, StringComparison.OrdinalIgnoreCase))) return;
                statFails.Add(p);
                throw new FsException(FsError.NetworkUnreachable, p, "Netzwerkpfad nicht erreichbar");
            };

            IReadOnlyList<FileOutcome> r = await _e.Filer().FileAsync([Row(a), Row(b)], _e.Job.Name, null, Ct);
            _e.Fs.BeforeCall = null;

            foreach (var (o, e, t) in new[] { (r[0], a, ta), (r[1], b, tb) })
            {
                Assert.Null(o.FinalPath);
                Assert.Contains(t, o.Problem);
                Assert.True(File.Exists(e.File));
                Assert.True(File.Exists(t));
                TransferEntry s = _e.Stored(e);
                Assert.Equal((TransferState.Filing, t), (s.State, s.FiledPath));
            }
            Assert.Empty(_e.J.Recent());

            File.Delete(b.File);                                                                       // b: die Quelle war doch weg (SMB)
            Assert.Empty(await _e.Filer().FileAsync([], _e.Job.Name, null, Ct));

            TransferEntry sa = _e.Stored(a), sb = _e.Stored(b);
            Assert.Equal((TransferState.Proposed, (string?)null), (sa.State, sa.FiledPath));
            Assert.Equal((TransferState.Filed, tb), (sb.State, sb.FiledPath));
            Assert.Equal(tb, _e.Processed.Find(b.SourceSha)!.FinalPath);
            Assert.True(File.Exists(ta));                                                              // die zweite Kopie von a bleibt (nie still gelöscht)
        }

        /// <summary>
        /// Die eine Ordnerprüfung (<see cref="ArchiveFolder"/>) für Vorschlag und Ablage: ein ausgeschlossener Teilbaum wird beide Male verglichen
        /// wie das Dateisystem. Ohne Groß-/Kleinschreibung (Windows) lehnen beide „Privat“ bei „privat“ ab; mit (z. B. ein NAS-Dateisystem)
        /// nehmen beide an – vorher lehnte das Ablegen ab, was der Vorschlag annahm.
        /// </summary>
        [Fact]
        public async Task FolderCheck_SameForProposalAndFiling_ExclusionComparedLikeFileSystem()
        {
            _e.T.Dir("Archiv/Privat");
            _e.Job.Excluded.Add("privat");
            TransferEntry a = _e.Receipt("Scan0001.pdf", "A - Rechnung - 261204.pdf", "Privat");
            ArchiveIndex index = await ArchiveIndex.BuildAsync(_e.Fs, _e.Archive, _e.Job.Excluded, _e.Job.Naming.Template, null, null, Ct);
            CheckedProposal Recheck() => ProposalCheck.Recheck(a.Proposal!, _e.Job, new SenderList(), index, _e.Fs, a.File);
            string excluded = L.T("Ordner ist vom Archiv ausgeschlossen");

            Assert.Equal(excluded, Recheck().Proposal.Problem);
            Assert.Equal(excluded, Assert.Single(await _e.Filer().FileAsync([Row(a)], _e.Job.Name, null, Ct)).Problem);

            _e.Fs.Comparer = StringComparer.Ordinal;
            CheckedProposal c = Recheck();
            Assert.False(c.Marks.HasFlag(Marks.Invalid), c.Proposal.Problem);
            FileOutcome o = Assert.Single(await _e.Filer().FileAsync([Row(a)], _e.Job.Name, null, Ct));
            Assert.Null(o.Problem);
            Assert.Equal(_e.T.P("Archiv/Privat/A - Rechnung - 261204.pdf"), o.FinalPath);
        }

        // ---------- Verwerfen ----------

        /// <summary>In den Papierkorb: Eintrag weg, Vermerk in Verarbeitet.json bleibt (Duplikatschutz), rücknehmbar.</summary>
        [Fact]
        public async Task Discard_Recycled_EntryRemoved_ProcessedKept_Undoable()
        {
            TransferEntry a = _e.Receipt("Scan0001.pdf", "A - Rechnung - 261204.pdf", @"Haus\Strom");

            Assert.Empty(await _e.Filer().DiscardAsync([a], permanentAllowed: false, Ct));

            Assert.False(File.Exists(a.File));
            Assert.Equal(new[] { a.File }, _e.Bin.Items);
            Assert.Empty(_e.Store.Read());
            Assert.NotNull(_e.Processed.Find(a.SourceSha));
            UndoAction act = Assert.Single(_e.J.Recent()).Action;
            Assert.Equal(UndoStepKind.Recycled, Assert.Single(act.Steps).Kind);
            Assert.Equal("Belege Test", act.Origin);
            Assert.Equal("Belege Test: 1 Beleg in den Papierkorb", act.Title);   // Einzahl (Minor 17)
            Job undo = await Run(new UndoJob(_e.P, _e.J, act));
            Assert.Equal(JobState.Done, undo.State);
            Assert.True(File.Exists(a.File));
        }

        /// <summary>
        /// Minor 17 (wie R47): Titel in Warteschlange und Rückgängig-Verlauf in Einzahl und Mehrzahl – nie „1 Belege“ –, auch auf Englisch.
        /// </summary>
        [Fact]
        public void Titles_SingularAndPlural_DeAndEn()
        {
            TransferEntry a = _e.Receipt("Scan0001.pdf", "A - Rechnung - 261204.pdf", @"Haus\Strom");
            TransferEntry b = _e.Receipt("Scan0002.pdf", "B - Rechnung - 261204.pdf", @"Haus\Strom");
            Assert.Equal("Belege Test: 1 Beleg ablegen", new FilingJob(_e.Filer(), [Row(a)], _e.Job.Name).Title);
            Assert.Equal("Belege Test: 2 Belege ablegen", new FilingJob(_e.Filer(), [Row(a), Row(b)], _e.Job.Name).Title);
            L.Init("en");
            try
            {
                Assert.Equal("Belege Test: file 1 receipt", new FilingJob(_e.Filer(), [Row(a)], _e.Job.Name).Title);
                Assert.Equal("Belege Test: file 2 receipts", new FilingJob(_e.Filer(), [Row(a), Row(b)], _e.Job.Name).Title);
                Assert.Equal("Belege Test: 1 receipt filed", L.F("{0}: 1 Beleg abgelegt", "Belege Test"));
                Assert.Equal("Belege Test: 1 receipt to the recycle bin", L.F("{0}: 1 Beleg in den Papierkorb", "Belege Test"));
            }
            finally { L.Init("de"); }
        }

        /// <summary>
        /// R29: verworfen wird nur die Datei des Eintrags. Liegt unter dem Transfernamen inzwischen ein anderer Beleg (andere SHA-256), bleibt
        /// er – weder Papierkorb noch, mit Erlaubnis, endgültig.
        /// </summary>
        [Fact]
        public async Task Discard_FileReplacedByOtherReceipt_Refused()
        {
            TransferEntry a = _e.Receipt("Scan0001.pdf", "A - Rechnung - 261204.pdf", @"Haus\Strom");
            File.WriteAllText(a.File, "%PDF ein anderer Beleg");
            string refused = a.File + ": " + L.T("Unter diesem Namen liegt inzwischen eine andere Datei – nichts verworfen.");

            Assert.Equal(refused, Assert.Single(await _e.Filer().DiscardAsync([a], permanentAllowed: true, Ct)));
            _e.Shell.CanRecycleFunc = _ => false;
            Assert.Equal(refused, Assert.Single(await _e.Filer().DiscardAsync([a], permanentAllowed: true, Ct)));

            Assert.Equal("%PDF ein anderer Beleg", File.ReadAllText(a.File));
            Assert.Empty(_e.Shell.RecycleCalls);
            Assert.Single(_e.Store.Read());
            Assert.Empty(_e.J.Recent());
        }

        /// <summary>Ohne Papierkorb nur mit ausdrücklicher Erlaubnis endgültig (die Oberfläche fragt vorher); sonst bleibt alles.</summary>
        [Fact]
        public async Task Discard_NoRecycleBin_NeedsPermission()
        {
            _e.Shell.CanRecycleFunc = _ => false;
            TransferEntry a = _e.Receipt("Scan0001.pdf", "A - Rechnung - 261204.pdf", @"Haus\Strom");

            string problem = Assert.Single(await _e.Filer().DiscardAsync([a], permanentAllowed: false, Ct));

            Assert.Equal(L.F("Kein Papierkorb – „{0}“ lässt sich nur endgültig löschen.", a.File), problem);
            Assert.True(File.Exists(a.File));
            Assert.Single(_e.Store.Read());
            Assert.Empty(_e.Shell.RecycleCalls);

            Assert.Empty(await _e.Filer().DiscardAsync([a], permanentAllowed: true, Ct));

            Assert.False(File.Exists(a.File));
            Assert.Empty(_e.Bin.Recycled);
            Assert.Empty(_e.Store.Read());
            Assert.NotNull(_e.Processed.Find(a.SourceSha));
            Assert.Empty(_e.J.Recent());                                                                   // endgültig: nichts zurückzunehmen
        }
    }
}
