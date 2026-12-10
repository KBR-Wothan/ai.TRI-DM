using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Aufzeichnung der Rückgängig-Schritte durch Umbenennen, Anlegen, Kopieren, Verschieben und Papierkorb am echten Dateisystem
    /// (Temp-Ordner); der Papierkorb ist durch <see cref="StubShell"/> ersetzt. In der Sprach-Sammlung, weil Titel verglichen werden.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class UndoRecordingTests
    {
        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
        static readonly IFileSystem Fs = TestPlatform.Windows().Fs;
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        static string User => L.T("Benutzer");
        static string OverwriteNote => " – " + L.T("Überschreiben lässt sich nicht rückgängig machen");

        static CopyRequest Req(IEnumerable<string> sources, string target, bool move = false, bool recordUndo = true)
            => new(sources.ToList(), target, new CopyDefaults(), move, StartNow: false, recordUndo);

        static async Task<Job> Run(Job job, IJobPrompt? prompt = null, JobQueue? queue = null)
        {
            queue ??= new JobQueue(prompt ?? new ScriptedPrompt(), TimeSpan.FromMilliseconds(100));
            queue.Enqueue(job);
            await job.Completion.WaitAsync(Timeout, Ct);
            return job;
        }

        /// <summary>Plattform, deren Laufwerksvergleich immer „anderes Laufwerk“ meldet.</summary>
        static IPlatform OtherVolume()
        {
            var win = TestPlatform.Windows();
            return new TestPlatform(new FaultyFileSystem(win.Fs) { SameVolumeResult = false }, win.Shell);
        }

        static UndoAction Single(UndoJournal j) => Assert.Single(j.Recent()).Action;

        static FileStamp Stamp(string path) => FileStamp.From(Fs.Stat(path)!);

        /// <summary>Schritte als „Art Von &gt; Nach“ mit Pfaden relativ zur Temp-Wurzel, sortiert.</summary>
        static string[] Steps(UndoAction a, TempTree t)
            => a.Steps.Select(s => $"{s.Kind} {Rel(t, s.From)} > {Rel(t, s.To)}").OrderBy(x => x, StringComparer.Ordinal).ToArray();

        static string Rel(TempTree t, string p) => p.Length == 0 ? "" : Path.GetRelativePath(t.Root, p).Replace('\\', '/');

        /// <summary>Jeder Schritt trägt den Stempel des Eintrags am Zielort nach der Operation.</summary>
        static void StampsAreTargets(UndoAction a)
            => Assert.All(a.Steps, s => Assert.Equal(Stamp(s.To), s.Stamp));

        // ---------- Umbenennen, Anlegen ----------

        [Fact]
        public void Rename_RecordsRenamed()
        {
            using var t = new TempTree("aitri-test-");
            var j = new UndoJournal(t.P("einst"));
            string a = t.File("a.txt", "inhalt");
            t.File("belegt.txt", "x");

            Assert.Null(FileOps.Rename(Fs, a, "b.txt", j));
            // gescheitert oder unverändert: nichts aufgezeichnet
            Assert.NotNull(FileOps.Rename(Fs, t.P("b.txt"), "belegt.txt", j));
            Assert.Null(FileOps.Rename(Fs, t.P("b.txt"), "b.txt", j));

            UndoAction act = Single(j);
            Assert.Equal(User, act.Origin);
            var s = Assert.Single(act.Steps);
            Assert.Equal((UndoStepKind.Renamed, a, t.P("b.txt")), (s.Kind, s.From, s.To));
            Assert.Equal(Stamp(t.P("b.txt")), s.Stamp);

            // nur Groß-/Kleinschreibung ist auch eine Umbenennung
            Assert.Null(FileOps.Rename(Fs, t.P("b.txt"), "B.txt", j));
            var latest = Assert.Single(j.LatestOpen()!.Steps);
            Assert.Equal((UndoStepKind.Renamed, t.P("b.txt"), t.P("B.txt")), (latest.Kind, latest.From, latest.To));
            Assert.Equal(2, j.Recent().Count);
        }

        [Fact]
        public void CreateFolder_RecordsCreated()
        {
            using var t = new TempTree("aitri-test-");
            var j = new UndoJournal(t.P("einst"));
            string dir = t.Dir("hier");

            Assert.Null(FileOps.CreateFolder(Fs, dir, "Neu", j));
            Assert.Null(FileOps.CreateFile(Fs, dir, "notiz.txt", j));
            Assert.NotNull(FileOps.CreateFolder(Fs, dir, "Neu", j));     // gibt es schon: nichts aufgezeichnet

            var r = j.Recent();
            Assert.Equal(2, r.Count);
            var file = Assert.Single(r[0].Action.Steps);
            var folder = Assert.Single(r[1].Action.Steps);
            Assert.Equal((UndoStepKind.Created, t.P("hier/Neu")), (folder.Kind, folder.To));
            Assert.True(folder.Stamp!.IsDir);
            Assert.Equal(Stamp(t.P("hier/Neu")), folder.Stamp);
            Assert.Equal((UndoStepKind.Created, t.P("hier/notiz.txt")), (file.Kind, file.To));
            Assert.Equal(Stamp(t.P("hier/notiz.txt")), file.Stamp);
            Assert.All(r, x => Assert.Equal(User, x.Action.Origin));
        }

        // ---------- Kopieren ----------

        [Fact]
        public async Task CopyJob_RecordsEachTarget_OneAction()
        {
            using var t = new TempTree("aitri-test-");
            var j = new UndoJournal(t.P("einst"));
            t.File("quelle/Baum/a.txt", "a");
            t.File("quelle/Baum/sub/b.txt", "bb");
            t.File("quelle/einzeln.txt", "e");
            t.File("quelle/Alt/neu.txt", "neu");
            t.File("quelle/Alt/Frisch/x.txt", "x");
            t.File("quelle/Alt/Da/y.txt", "y");
            t.File("ziel/Alt/vorher.txt", "v");
            t.Dir("ziel/Alt/Da");

            var job = await Run(new CopyJob(TestPlatform.Windows(),
                Req([t.P("quelle/Baum"), t.P("quelle/einzeln.txt"), t.P("quelle/Alt")], t.P("ziel")), j));

            Assert.Equal(JobState.Done, job.State);
            UndoAction act = Single(j);
            Assert.Equal(job.Title, act.Title);
            Assert.Equal(User, act.Origin);
            // neu angelegter Ordner: ein Schritt für ihn; in vorhandene Ordner hinein: je oberster neuer Eintrag
            Assert.Equal(new[]
            {
                "Copied quelle/Alt/Da/y.txt > ziel/Alt/Da/y.txt",
                "Copied quelle/Alt/Frisch > ziel/Alt/Frisch",
                "Copied quelle/Alt/neu.txt > ziel/Alt/neu.txt",
                "Copied quelle/Baum > ziel/Baum",
                "Copied quelle/einzeln.txt > ziel/einzeln.txt",
            }, Steps(act, t));
            StampsAreTargets(act);
        }

        [Fact]
        public async Task CopyJob_Overwritten_NotRecorded_TitleNote()
        {
            using var t = new TempTree("aitri-test-");
            var j = new UndoJournal(t.P("einst"));
            string a = t.File("quelle/a.txt", "neu a");
            string b = t.File("quelle/b.txt", "neu b");
            t.File("ziel/a.txt", "alt");
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Overwrite);

            var job = await Run(new CopyJob(TestPlatform.Windows(), Req([a, b], t.P("ziel")), j), prompt);

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal("neu a", File.ReadAllText(t.P("ziel/a.txt")));
            UndoAction act = Single(j);
            Assert.Equal(new[] { "Copied quelle/b.txt > ziel/b.txt" }, Steps(act, t));
            Assert.Equal(job.Title + OverwriteNote, act.Title);
        }

        /// <summary>
        /// Zielordner gab es noch nicht: beim Kopieren ist er der oberste neue Eintrag (ein Schritt „Created“). Beim Verschieben werden die
        /// verschobenen Einträge aufgezeichnet, der angelegte Zielordner nicht – sonst landete bei einer gescheiterten Rücknahme das, was noch
        /// darin liegt, mit ihm im Papierkorb.
        /// </summary>
        [Fact]
        public async Task NewTargetFolder_CopyRecordsFolder_MoveRecordsEntries()
        {
            using var t = new TempTree("aitri-test-");
            var j = new UndoJournal(t.P("einst"));
            string a = t.File("quelle/a.txt", "a");
            string b = t.File("quelle/b.txt", "b");

            var copy = await Run(new CopyJob(TestPlatform.Windows(), Req([a], t.P("kopie/neu/tief")), j));
            var move = await Run(new MoveJob(TestPlatform.Windows(), Req([b], t.P("verschoben/neu"), move: true), j));

            Assert.Equal(JobState.Done, copy.State);
            Assert.Equal(JobState.Done, move.State);
            var r = j.Recent();
            Assert.Equal(2, r.Count);
            Assert.Equal(new[] { "Moved quelle/b.txt > verschoben/neu/b.txt" }, Steps(r[0].Action, t));
            Assert.Equal(new[] { "Created  > kopie" }, Steps(r[1].Action, t));
            StampsAreTargets(r[0].Action);
            StampsAreTargets(r[1].Action);
        }

        // ---------- Verschieben ----------

        [Fact]
        public async Task MoveJob_SameVolume_RecordsMoved()
        {
            using var t = new TempTree("aitri-test-");
            var j = new UndoJournal(t.P("einst"));
            t.File("quelle/Ordner/a.txt", "a");
            t.File("quelle/einzeln.txt", "e");
            t.File("quelle/D/neu.txt", "neu");
            t.File("quelle/D/Frisch/x.txt", "x");
            t.File("quelle/D/konflikt.txt", "neu");
            t.File("ziel/D/konflikt.txt", "alt");
            t.File("ziel/D/vorher.txt", "v");
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Overwrite);

            var job = await Run(new MoveJob(TestPlatform.Windows(),
                Req([t.P("quelle/Ordner"), t.P("quelle/einzeln.txt"), t.P("quelle/D")], t.P("ziel"), move: true), j), prompt);

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal("neu", File.ReadAllText(t.P("ziel/D/konflikt.txt")));
            UndoAction act = Single(j);
            // zusammengeführter Ordner D: je verschobener Eintrag darin; das überschriebene Ziel nicht
            Assert.Equal(new[]
            {
                "Moved quelle/D/Frisch > ziel/D/Frisch",
                "Moved quelle/D/neu.txt > ziel/D/neu.txt",
                "Moved quelle/Ordner > ziel/Ordner",
                "Moved quelle/einzeln.txt > ziel/einzeln.txt",
            }, Steps(act, t));
            Assert.Equal(job.Title + OverwriteNote, act.Title);
            Assert.Equal(User, act.Origin);
            StampsAreTargets(act);
        }

        [Fact]
        public async Task MoveJob_CrossVolume_RecordsTopmostNewEntries()
        {
            using var t = new TempTree("aitri-test-");
            var j = new UndoJournal(t.P("einst"));
            t.File("quelle/Baum/a.txt", "a");
            t.File("quelle/Baum/sub/b.txt", "bb");
            t.File("quelle/einzeln.txt", "e");
            t.File("quelle/D/neu.txt", "neu");
            t.File("quelle/D/Frisch/tief/z.txt", "z");
            t.File("quelle/D/konflikt.txt", "neu");
            t.File("ziel/D/konflikt.txt", "alt");
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Overwrite);

            var job = await Run(new MoveJob(OtherVolume(),
                Req([t.P("quelle/Baum"), t.P("quelle/einzeln.txt"), t.P("quelle/D")], t.P("ziel"), move: true), j), prompt);

            Assert.Equal(JobState.Done, job.State);
            Assert.Empty(TempTree.Snapshot(t.P("quelle")));
            UndoAction act = Single(j);
            // Ordner neu am Ziel: ein Schritt; in den vorhandenen Ordner D hinein: je oberster neuer Eintrag; überschrieben: keiner
            Assert.Equal(new[]
            {
                "Moved quelle/Baum > ziel/Baum",
                "Moved quelle/D/Frisch > ziel/D/Frisch",
                "Moved quelle/D/neu.txt > ziel/D/neu.txt",
                "Moved quelle/einzeln.txt > ziel/einzeln.txt",
            }, Steps(act, t));
            Assert.Equal(job.Title + OverwriteNote, act.Title);
            StampsAreTargets(act);
        }

        // ---------- Löschen ----------

        [Fact]
        public async Task DeleteJob_Recycle_RecordsRecycledWithTime()
        {
            using var t = new TempTree("aitri-test-");
            var j = new UndoJournal(t.P("einst"));
            string a = t.File("a.txt", "a");
            string d = t.Dir("Ordner");
            string once = t.File("einmal-gesperrt.txt", "g");
            string never = t.File("immer-gesperrt.txt", "g");
            string gone = t.P("fehlt.txt");          // gibt es nicht: landet nicht im Papierkorb
            var calls = new List<DateTime>();
            int onceCalls = 0;
            var shell = new StubShell(TestPlatform.Windows().Shell)
            {
                // nichts landet wirklich im Papierkorb; einmal-gesperrt.txt scheitert nur beim ersten Versuch
                RecycleFunc = ps =>
                {
                    lock (calls) calls.Add(DateTime.UtcNow);
                    var failed = new List<RecycleFailure>();
                    if (ps.Contains(once) && onceCalls++ == 0) failed.Add(new RecycleFailure(once, FsError.InUse, "gesperrt"));
                    if (ps.Contains(never)) failed.Add(new RecycleFailure(never, FsError.InUse, "gesperrt"));
                    return failed;
                },
            };
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Retry, ErrorAnswer.Skip);
            DateTime before = DateTime.UtcNow;

            var job = await Run(new DeleteJob(new TestPlatform(Fs, shell), [a, d, once, never, gone], permanent: false, j), prompt);

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Equal(2, calls.Count);            // der Block, dann Wiederholen nur für einmal-gesperrt.txt
            UndoAction act = Single(j);
            Assert.Equal(job.Title, act.Title);
            Assert.Equal(User, act.Origin);
            Assert.Equal(new[] { a, d, once }, act.Steps.Select(s => s.From));
            Assert.All(act.Steps, s =>
            {
                Assert.Equal(UndoStepKind.Recycled, s.Kind);
                Assert.Null(s.Stamp);
            });
            // Zeitpunkt unmittelbar vor dem jeweiligen Aufruf
            Assert.InRange(act.Steps[0].RecycledUtc!.Value, before, calls[0]);
            Assert.InRange(act.Steps[1].RecycledUtc!.Value, before, calls[0]);
            Assert.InRange(act.Steps[2].RecycledUtc!.Value, calls[0], calls[1]);
        }

        [Fact]
        public async Task DeleteJob_Permanent_RecordsNothing()
        {
            using var t = new TempTree("aitri-test-");
            var j = new UndoJournal(t.P("einst"));
            t.File("weg/a.txt", "a");
            string b = t.File("b.txt", "b");

            var job = await Run(new DeleteJob(TestPlatform.Windows(), [t.P("weg"), b], permanent: true, j));

            Assert.Equal(JobState.Done, job.State);
            Assert.False(Directory.Exists(t.P("weg")));
            Assert.False(File.Exists(b));
            Assert.Empty(j.Recent());
        }

        // ---------- Abbruch, abgeschaltet, Journal kaputt ----------

        [Fact]
        public async Task CancelledJob_RecordsDoneStepsOnly()
        {
            using var t = new TempTree("aitri-test-");
            var j = new UndoJournal(t.P("einst"));
            string a = t.File("quelle/a.bin", TempTree.Random(1000, 1));
            string b = t.File("quelle/b.bin", TempTree.Random(1000, 2));
            string c = t.File("quelle/c.bin", TempTree.Random(1000, 3));
            string ziel = t.Dir("ziel");
            var win = TestPlatform.Windows();
            var fs = new FaultyFileSystem(win.Fs);
            var prompt = new ScriptedPrompt();
            var queue = new JobQueue(prompt, TimeSpan.FromMilliseconds(100));
            var job = new CopyJob(new TestPlatform(fs, win.Shell), Req([a, b, c], ziel), j);
            fs.OnWrite = n => { if (n == 2) queue.Cancel(job); };      // mitten in der zweiten Datei

            await Run(job, prompt, queue);

            Assert.Equal(JobState.Cancelled, job.State);
            Assert.Equal(new[] { "a.bin:1000" }, TempTree.Snapshot(ziel));
            UndoAction act = Single(j);
            Assert.Equal(job.Title, act.Title);
            Assert.Equal(new[] { "Copied quelle/a.bin > ziel/a.bin" }, Steps(act, t));
        }

        [Fact]
        public async Task RecordUndoFalse_RecordsNothing()
        {
            using var t = new TempTree("aitri-test-");
            var j = new UndoJournal(t.P("einst"));
            string a = t.File("quelle/a.txt", "a");
            string b = t.File("quelle/b.txt", "b");
            string c = t.File("quelle/c.txt", "c");

            var copy = await Run(new CopyJob(TestPlatform.Windows(), Req([a], t.P("ziel"), recordUndo: false), j));
            var move = await Run(new MoveJob(TestPlatform.Windows(), Req([b], t.P("ziel"), move: true, recordUndo: false), j));
            var across = await Run(new MoveJob(OtherVolume(), Req([c], t.P("ziel"), move: true, recordUndo: false), j));

            Assert.All(new[] { copy, move, across }, x => Assert.Equal(JobState.Done, x.State));
            Assert.Equal(new[] { "a.txt:1", "b.txt:1", "c.txt:1" }, TempTree.Snapshot(t.P("ziel")));
            Assert.Empty(j.Recent());
            Assert.False(Directory.Exists(t.P("einst")));
        }

        /// <summary>Das Journal lässt sich nicht schreiben: die Dateioperation gelingt trotzdem, der Hinweis kommt als Issue bzw. Meldung.</summary>
        [Fact]
        public async Task JournalFails_OperationDone_Reported()
        {
            using var t = new TempTree("aitri-test-");
            var j = new UndoJournal(t.File("keinordner", "eine Datei, kein Ordner"));
            string a = t.File("quelle/a.txt", "a");
            string expected = L.F("Rückgängig konnte nicht aufgezeichnet werden: {0}", "");

            var job = await Run(new CopyJob(TestPlatform.Windows(), Req([a], t.P("ziel")), j));

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.True(File.Exists(t.P("ziel/a.txt")));
            Assert.StartsWith(expected, Assert.Single(job.Issues).Message);

            var notes = new List<string>();
            Assert.Null(FileOps.Rename(Fs, a, "b.txt", j, notes.Add));
            Assert.True(File.Exists(t.P("quelle/b.txt")));
            Assert.StartsWith(expected, Assert.Single(notes));
        }
    }
}
