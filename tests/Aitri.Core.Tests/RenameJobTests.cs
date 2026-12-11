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
    /// Mehrfach-Umbenennen als Auftrag am echten Dateisystem (Temp-Ordner): Tausch und Ringe über Zwischennamen, Zurücksetzen bei einem
    /// Fehler, eine Rückgängig-Aktion für den ganzen Lauf (Review Focus 2). In der Sprach-Sammlung, weil Meldungen verglichen werden.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class RenameJobTests
    {
        public RenameJobTests() => L.Init("de");   // Sprache selbst setzen: die Reihenfolge der Klassen in der Sammlung ist nicht fest

        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
        static readonly IFileSystem WinFs = TestPlatform.Windows().Fs;
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        /// <summary>Temp-Ordner mit Arbeitsordner (w), Journal (einst) und Plattform; optional mit eigenem Dateisystem.</summary>
        sealed class Env : IDisposable
        {
            public Env(IFileSystem? fs = null)
            {
                var win = TestPlatform.Windows();
                W = T.Dir("w");
                J = new UndoJournal(T.P("einst"));
                P = new TestPlatform(fs ?? win.Fs, win.Shell);
            }

            public TempTree T { get; } = new("aitri-test-");
            public string W { get; }
            public UndoJournal J { get; }
            public IPlatform P { get; }

            /// <summary>Legt Dateien im Arbeitsordner an; Inhalt = Name (so sieht man nach dem Umbenennen, wer wo liegt).</summary>
            public void Files(params string[] names)
            {
                foreach (string n in names) T.File("w/" + n, n);
            }

            /// <summary>Name → Inhalt (Ordner: „/“) im Arbeitsordner, mit der Schreibweise auf dem Datenträger.</summary>
            public string[] State()
                => Directory.EnumerateFileSystemEntries(W).Select(p => Path.GetFileName(p) + "=" + (Directory.Exists(p) ? "/" : File.ReadAllText(p)))
                    .OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray();

            /// <summary>Vorschau mit von Hand gesetzten Namen; die Ordnerliste kommt wie im Panel aus dem Ordner.</summary>
            public IReadOnlyList<RenameRow> Plan(params (string Old, string New)[] renames)
            {
                var items = renames.Select(r => Path.Combine(W, r.Old)).Select(p => new RenameItem(p, P.Fs.Stat(p)!)).ToList();
                var names = new HashSet<string>(Directory.EnumerateFileSystemEntries(W).Select(p => Path.GetFileName(p)!), StringComparer.OrdinalIgnoreCase);
                var manual = renames.ToDictionary(r => Path.Combine(W, r.Old), r => r.New, StringComparer.OrdinalIgnoreCase);
                IReadOnlyList<RenameRow> rows = RenamePreview.Build(items, new RenameOptions(), P.Fs, p => names.Contains(FsPath.Name(p)), manual);
                Assert.All(rows, x => Assert.True(x.State is RenameState.Ok or RenameState.Unchanged, x.Item.Path + ": " + x.State + " " + x.Message));
                return rows;
            }

            public void Dispose() => T.Dispose();
        }

        static async Task<Job> Run(Job job, IJobPrompt? prompt = null)
        {
            var queue = new JobQueue(prompt ?? new ScriptedPrompt(), TimeSpan.FromMilliseconds(100));
            queue.Enqueue(job);
            await job.Completion.WaitAsync(Timeout, Ct);
            return job;
        }

        static string[] Leftovers(string dir) => Directory.EnumerateFileSystemEntries(dir, "*" + ".aitri-ren").ToArray();

        [Fact]
        public async Task Swap_AB_BA_Works()
        {
            using var e = new Env();
            e.Files("a.txt", "b.txt", "klein.txt", "bleibt.txt");
            e.T.File("w/Alt/inhalt.txt", "x");
            e.T.Dir("w/Neu");
            IReadOnlyList<RenameRow> rows = e.Plan(("a.txt", "b.txt"), ("b.txt", "a.txt"), ("klein.txt", "KLEIN.txt"), ("Alt", "Neu"), ("Neu", "Alt"),
                ("bleibt.txt", "bleibt.txt"));

            var job = new RenameJob(e.P, rows, e.J);
            Assert.Equal(L.F("Mehrfach-Umbenennen ({0})", 5), job.Title);
            await Run(job);

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(new[] { "a.txt=b.txt", "Alt=/", "b.txt=a.txt", "bleibt.txt=bleibt.txt", "KLEIN.txt=klein.txt", "Neu=/" }, e.State());
            Assert.True(File.Exists(e.T.P("w/Neu/inhalt.txt")));                                          // die Ordner sind getauscht
            Assert.Empty(Directory.EnumerateFileSystemEntries(e.T.P("w/Alt")));
            Assert.Empty(Leftovers(e.W));
            Assert.Equal((5, 5), (job.Progress.FilesDone, job.Progress.FilesTotal));
        }

        [Fact]
        public async Task Cycle_ABC_Works()
        {
            using var e = new Env();
            e.Files("a.txt", "b.txt", "c.txt", "d.txt");
            // Ring a→b→c→a und eine Kette d→e (e ist frei)
            IReadOnlyList<RenameRow> rows = e.Plan(("a.txt", "b.txt"), ("b.txt", "c.txt"), ("c.txt", "a.txt"), ("d.txt", "e.txt"));

            Job job = await Run(new RenameJob(e.P, rows, null));

            Assert.Equal(JobState.Done, job.State);
            Assert.Empty(job.Issues);
            Assert.Equal(new[] { "a.txt=c.txt", "b.txt=a.txt", "c.txt=b.txt", "e.txt=d.txt" }, e.State());
            Assert.Empty(Leftovers(e.W));
        }

        /// <summary>
        /// Ein Schritt scheitert mitten im Lauf (zwei Einträge stehen schon am Ziel, einer unter dem Zwischennamen): alles wird auf die
        /// ursprünglichen Namen zurückgesetzt, dann die übliche Rückfrage. Abbrechen: nichts geändert, nichts aufgezeichnet; Wiederholen:
        /// der Lauf beginnt neu. Scheitert auch das Zurücksetzen, bleibt der Eintrag unter dem Zwischennamen – mit Issue, nichts geht verloren.
        /// </summary>
        [Fact]
        public async Task FailureMidway_RestoresOriginalNames()
        {
            var faulty = new FaultyFileSystem(WinFs);
            using var e = new Env(faulty);
            e.Files("a.txt", "b.txt", "c.txt", "d.txt");
            string[] before = e.State();
            (string, string)[] plan = [("a.txt", "b.txt"), ("b.txt", "c.txt"), ("c.txt", "a.txt"), ("d.txt", "e.txt")];

            // Umbenennungen: 3 auf Zwischennamen, dann a→b, b→c, c→a (Nr. 6 scheitert), d→e
            int start = faulty.Calls(nameof(IFileSystem.Rename));
            faulty.FailAt(nameof(IFileSystem.Rename), start + 6, FsError.InUse);
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Abort);
            Job job = await Run(new RenameJob(e.P, e.Plan(plan), e.J), prompt);

            Assert.Equal(JobState.Failed, job.State);
            ErrorInfo asked = Assert.Single(prompt.Errors);
            Assert.Equal((Path.Combine(e.W, "c.txt"), FsError.InUse), (asked.Path, asked.Error));        // der Eintrag unter seinem Namen
            Assert.Equal(before, e.State());
            Assert.Empty(Leftovers(e.W));
            Assert.Empty(e.J.Recent());
            // vorwärts 5 erledigt, 1 gescheitert; zurück 5
            Assert.Equal(11, faulty.Calls(nameof(IFileSystem.Rename)) - start);

            // Wiederholen: zurückgesetzt, neu begonnen, fertig
            start = faulty.Calls(nameof(IFileSystem.Rename));
            faulty.FailAt(nameof(IFileSystem.Rename), start + 2, FsError.AccessDenied);
            prompt = new ScriptedPrompt().Error(ErrorAnswer.Retry);
            job = await Run(new RenameJob(e.P, e.Plan(plan), e.J), prompt);

            Assert.Equal(JobState.Done, job.State);
            Assert.Single(prompt.Errors);
            Assert.Equal(new[] { "a.txt=c.txt", "b.txt=a.txt", "c.txt=b.txt", "e.txt=d.txt" }, e.State());
            Assert.Empty(Leftovers(e.W));
            Assert.Single(e.J.Recent());

            // Zurücksetzen scheitert auch: der Eintrag bleibt unter dem Zwischennamen, mit Issue; keine Rückfrage
            using var e2 = new Env(faulty);
            e2.Files("a.txt", "b.txt");
            start = faulty.Calls(nameof(IFileSystem.Rename));
            // 1–2 Zwischennamen, 3 a→b, 4 b→a scheitert; zurück: 5 b→Zwischenname von a scheitert (a bleibt als b.txt stehen),
            // 6 Zwischenname von b → b scheitert, weil b.txt belegt ist
            faulty.FailAt(nameof(IFileSystem.Rename), start + 4, FsError.InUse);
            faulty.FailAt(nameof(IFileSystem.Rename), start + 5, FsError.InUse);
            prompt = new ScriptedPrompt();
            job = await Run(new RenameJob(e2.P, e2.Plan(("a.txt", "b.txt"), ("b.txt", "a.txt")), e2.J), prompt);

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Empty(prompt.Errors);
            string stranded = Assert.Single(Leftovers(e2.W));
            Assert.Equal("b.txt", File.ReadAllText(stranded));                                            // b.txt unter dem Zwischennamen
            Assert.StartsWith(".b.txt.", Path.GetFileName(stranded));
            Assert.Equal(new[] { "b.txt=a.txt" }, e2.State().Where(s => !s.StartsWith('.')));            // a.txt steht schon als b.txt da
            Assert.Contains(job.Issues, i => i.Path == stranded && i.Message == L.F("Konnte nicht zurückbenannt werden – ursprünglicher Name: {0}", "b.txt"));
            Assert.Contains(job.Issues, i => i.Path == Path.Combine(e2.W, "b.txt")                       // a.txt kam nicht zurück
                && i.Message == L.F("Konnte nicht zurückbenannt werden – ursprünglicher Name: {0}", "a.txt"));
            Assert.Contains(job.Issues, i => i.Path == Path.Combine(e2.W, "b.txt") && i.Message.Contains("InUse"));   // der Fehler selbst
            Assert.Equal(3, job.Issues.Count);
            // aufgezeichnet wird nur, was am Ziel steht (alt → neu, ohne Zwischennamen)
            UndoStep step = Assert.Single(Assert.Single(e2.J.Recent()).Action.Steps);
            Assert.Equal((UndoStepKind.Renamed, Path.Combine(e2.W, "a.txt"), Path.Combine(e2.W, "b.txt")), (step.Kind, step.From, step.To));
        }

        /// <summary>Review Focus 2: Tausch, Ring, einfache Umbenennung und reine Groß-/Kleinschreibung in einem Lauf – eine Aktion, die alles zurückholt.</summary>
        [Fact]
        public async Task OneUndoAction_UndoRestoresAll()
        {
            using var e = new Env();
            e.Files("a.txt", "b.txt", "r1.txt", "r2.txt", "r3.txt", "f.txt", "h.txt");
            string[] before = e.State();
            IReadOnlyList<RenameRow> rows = e.Plan(("a.txt", "b.txt"), ("b.txt", "a.txt"),
                ("r1.txt", "r2.txt"), ("r2.txt", "r3.txt"), ("r3.txt", "r1.txt"), ("f.txt", "g.txt"), ("h.txt", "H.txt"));
            Job job = await Run(new RenameJob(e.P, rows, e.J));
            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(new[] { "a.txt=b.txt", "b.txt=a.txt", "g.txt=f.txt", "H.txt=h.txt", "r1.txt=r3.txt", "r2.txt=r1.txt", "r3.txt=r2.txt" }, e.State());

            // eine Aktion, nur alt → neu (keine Zwischennamen), vom Nutzer
            var (act, undone) = Assert.Single(e.J.Recent());
            Assert.False(undone);
            Assert.Equal((L.F("Mehrfach-Umbenennen ({0})", 7), UndoRecorder.UserOrigin), (act.Title, act.Origin));
            Assert.Equal(7, act.Steps.Count);
            Assert.All(act.Steps, s => Assert.Equal(UndoStepKind.Renamed, s.Kind));
            Assert.All(act.Steps, s => Assert.NotNull(s.Stamp));
            Assert.Equal(rows.Select(r => (r.Item.Path, Path.Combine(e.W, r.NewName))).OrderBy(x => x.Item1, StringComparer.Ordinal),
                act.Steps.Select(s => (s.From, s.To)).OrderBy(x => x.Item1, StringComparer.Ordinal));

            // Vorprüfung: Tausch und Ring sind kein „Ursprungsort ist belegt“
            UndoCheck check = UndoPlanner.Check(e.P, act);
            Assert.True(check.CanUndo, string.Join(" | ", check.Problems));

            Job undo = await Run(new UndoJob(e.P, e.J, act));

            Assert.Equal(JobState.Done, undo.State);
            Assert.Empty(undo.Issues);
            Assert.Equal(before, e.State());                                                              // auch „h.txt“ wieder klein
            Assert.Empty(Leftovers(e.W));
            Assert.True(Assert.Single(e.J.Recent()).Undone);

            // ein Fremder belegt einen Ursprungsort, der nicht im selben Lauf frei wird: weiterhin ein Problem
            Job again = await Run(new RenameJob(e.P, e.Plan(("a.txt", "b.txt"), ("b.txt", "c.txt")), e.J));
            Assert.Equal(JobState.Done, again.State);
            e.Files("a.txt");
            string problem = Assert.Single(UndoPlanner.Check(e.P, e.J.LatestOpen()!).Problems);
            Assert.Contains(L.T("Ursprungsort ist belegt"), problem);
            Assert.Contains(Path.Combine(e.W, "a.txt"), problem);
        }

        /// <summary>Review Focus 2: Abbruch mitten im Lauf (zwei Einträge stehen schon am Ziel) – alles zurück, nichts aufgezeichnet.</summary>
        [Fact]
        public async Task Cancel_MidRun_RestoresOriginalNames()
        {
            var faulty = new FaultyFileSystem(WinFs);
            using var e = new Env(faulty);
            e.Files("a.txt", "b.txt", "c.txt", "d.txt");
            string[] before = e.State();
            var job = new RenameJob(e.P, e.Plan(("a.txt", "b.txt"), ("b.txt", "c.txt"), ("c.txt", "a.txt"), ("d.txt", "e.txt")), e.J);
            var queue = new JobQueue(new ScriptedPrompt(), TimeSpan.FromMilliseconds(100));
            int renames = 0;
            // 3 Zwischennamen, a→b, beim 5. Umbenennen (b→c) wird abgebrochen
            faulty.BeforeCall = (method, _) =>
            {
                if (method == nameof(IFileSystem.Rename) && ++renames == 5) queue.Cancel(job);
            };
            queue.Enqueue(job);
            await job.Completion.WaitAsync(Timeout, Ct);

            Assert.Equal(JobState.Cancelled, job.State);
            Assert.Equal(before, e.State());
            Assert.Empty(Leftovers(e.W));
            Assert.Empty(job.Issues);
            Assert.Empty(e.J.Recent());
            Assert.Equal(5 + 5, renames);                                                                  // 5 vorwärts, 5 zurück
        }

        /// <summary>
        /// Eine unerwartete Ausnahme beim Zurücksetzen: die übrigen Schritte werden trotzdem zurückgenommen, liegengebliebene Einträge stehen in
        /// den Issues, die Ausnahme beendet den Auftrag danach (Failed). Verloren geht nichts.
        /// </summary>
        [Fact]
        public async Task Rollback_UnexpectedError_RestoresRest_NamesStranded()
        {
            var faulty = new FaultyFileSystem(WinFs);
            using var e = new Env(faulty);
            e.Files("x.txt", "a.txt", "b.txt");
            IReadOnlyList<RenameRow> rows = e.Plan(("x.txt", "y.txt"), ("a.txt", "b.txt"), ("b.txt", "a.txt"));
            // 1–2 Zwischennamen für a und b, 3 x→y, 4 a→b, 5 b→a scheitert; zurück: 6 b→Zwischenname wirft unerwartet, 7 y→x klappt,
            // 8 Zwischenname von b → b scheitert (b.txt ist belegt)
            int start = faulty.Calls(nameof(IFileSystem.Rename)), renames = 0;
            faulty.FailAt(nameof(IFileSystem.Rename), start + 5, FsError.InUse);
            faulty.BeforeCall = (method, _) =>
            {
                if (method == nameof(IFileSystem.Rename) && ++renames == 6) throw new InvalidOperationException("Testfehler beim Zurücksetzen");
            };
            var prompt = new ScriptedPrompt();
            Job job = await Run(new RenameJob(e.P, rows, e.J), prompt);

            Assert.Equal(JobState.Failed, job.State);
            Assert.Empty(prompt.Errors);
            Assert.Equal(8, renames);
            Assert.Equal("x.txt", File.ReadAllText(Path.Combine(e.W, "x.txt")));                          // der Rest ist zurückgenommen
            Assert.False(File.Exists(Path.Combine(e.W, "y.txt")));
            string stranded = Assert.Single(Leftovers(e.W));
            Assert.Equal("b.txt", File.ReadAllText(stranded));
            Assert.Equal("a.txt", File.ReadAllText(Path.Combine(e.W, "b.txt")));
            Assert.Contains(job.Issues, i => i.Path == stranded && i.Message == L.F("Konnte nicht zurückbenannt werden – ursprünglicher Name: {0}", "b.txt"));
            Assert.Contains(job.Issues, i => i.Path == Path.Combine(e.W, "b.txt")
                && i.Message == L.F("Konnte nicht zurückbenannt werden – ursprünglicher Name: {0}", "a.txt"));
        }

        /// <summary>
        /// Review Focus 2 beim Rückgängigmachen: scheitert der gemeinsame Lauf, kommt alles auf den Stand davor zurück, die Aktion bleibt offen;
        /// scheitert auch das Zurücksetzen, bleibt ein Eintrag unter dem Zwischennamen – mit Issue, nichts verloren, die Aktion bleibt offen.
        /// </summary>
        [Fact]
        public async Task Undo_BatchFails_NothingLost_ActionStaysOpen()
        {
            var faulty = new FaultyFileSystem(WinFs);
            using var e = new Env(faulty);
            e.Files("a.txt", "b.txt", "r1.txt", "r2.txt", "r3.txt");
            string[] contents = e.State().Select(s => s.Split('=')[1]).Order(StringComparer.Ordinal).ToArray();
            await Run(new RenameJob(e.P, e.Plan(("a.txt", "b.txt"), ("b.txt", "a.txt"), ("r1.txt", "r2.txt"), ("r2.txt", "r3.txt"), ("r3.txt", "r1.txt")), e.J));
            string[] renamed = e.State();
            UndoAction act = e.J.LatestOpen()!;

            // Rücknahme: 5 Zwischennamen, b→a, a→b scheitert (7.) → alle zurück auf den Stand nach dem Umbenennen, Rückfrage: Überspringen
            int start = faulty.Calls(nameof(IFileSystem.Rename));
            faulty.FailAt(nameof(IFileSystem.Rename), start + 7, FsError.InUse);
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Skip);
            Job undo = await Run(new UndoJob(e.P, e.J, act), prompt);

            Assert.Equal(JobState.DoneWithIssues, undo.State);
            Assert.Single(prompt.Errors);
            Assert.Equal(renamed, e.State());
            Assert.Empty(Leftovers(e.W));
            var (open, undone) = Assert.Single(e.J.Recent());
            Assert.Equal((act.Id, false), (open.Id, undone));
            Assert.Empty(open.UndoneSteps);

            // auch das Zurücksetzen scheitert (8.): keine Rückfrage, ein Eintrag unter dem Zwischennamen, alle Inhalte noch da
            start = faulty.Calls(nameof(IFileSystem.Rename));
            faulty.FailAt(nameof(IFileSystem.Rename), start + 7, FsError.InUse);
            faulty.FailAt(nameof(IFileSystem.Rename), start + 8, FsError.InUse);
            prompt = new ScriptedPrompt();
            undo = await Run(new UndoJob(e.P, e.J, e.J.LatestOpen()!), prompt);

            Assert.Equal(JobState.DoneWithIssues, undo.State);
            Assert.Empty(prompt.Errors);
            string stranded = Assert.Single(Leftovers(e.W));
            Assert.Equal(contents, e.State().Select(s => s.Split('=')[1]).Order(StringComparer.Ordinal));
            Assert.Contains(undo.Issues, i => i.Path == stranded && i.Message.StartsWith(L.F("Konnte nicht zurückbenannt werden – ursprünglicher Name: {0}", "")));
            Assert.Equal(act.Id, e.J.LatestOpen()?.Id);                                                    // bleibt offen
        }

        [Fact]
        public void ConflictRows_JobRefuses()
        {
            using var e = new Env();
            e.Files("a.txt", "b.txt", "c.txt");
            var items = new[] { "a.txt", "b.txt" }.Select(n => Path.Combine(e.W, n)).Select(p => new RenameItem(p, e.P.Fs.Stat(p)!)).ToList();
            Func<string, bool> inFolder = p => File.Exists(p);
            string[] before = e.State();

            IReadOnlyList<RenameRow> duplicate = RenamePreview.Build(items, new RenameOptions { NameTemplate = "x" }, e.P.Fs, inFolder);
            IReadOnlyList<RenameRow> exists = RenamePreview.Build([items[0]], new RenameOptions { NameTemplate = "c" }, e.P.Fs, inFolder);
            IReadOnlyList<RenameRow> invalid = RenamePreview.Build(items, new RenameOptions { NameTemplate = "[N]:" }, e.P.Fs, inFolder);
            Assert.Equal(RenameState.Duplicate, duplicate[0].State);
            Assert.Equal(RenameState.Exists, exists[0].State);
            Assert.Equal(RenameState.Invalid, invalid[0].State);

            foreach (IReadOnlyList<RenameRow> rows in new[] { duplicate, exists, invalid })
                Assert.Throws<ArgumentException>(() => new RenameJob(e.P, rows, e.J));
            // auch eine als Ok ausgegebene Zeile mit einem Pfad statt eines Namens
            Assert.Throws<ArgumentException>(() => new RenameJob(e.P, [new RenameRow(items[0], @"..\a.txt", RenameState.Ok, null)], e.J));

            Assert.Equal(before, e.State());
            Assert.Empty(e.J.Recent());
        }
    }
}
