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
    /// Rücknahme aufgezeichneter Aktionen: Vorprüfung (<see cref="UndoPlanner"/>, alles oder nichts), Auftrag (<see cref="UndoJob"/>) und die
    /// Befehle undo.last / undo.history – am echten Dateisystem (Temp-Ordner). Der Papierkorb ist ein Ersatz im Temp-Ordner
    /// (<see cref="FakeBin"/>), nichts landet im echten. In der Sprach-Sammlung, weil Meldungen verglichen werden.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class UndoPlannerTests
    {
        public UndoPlannerTests() => L.Init("de");   // Sprache selbst setzen: die Reihenfolge der Klassen in der Sammlung ist nicht fest

        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
        static readonly IFileSystem Fs = TestPlatform.Windows().Fs;
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        static CopyRequest Req(IEnumerable<string> sources, string target, bool move = false)
            => new(sources.ToList(), target, new CopyDefaults(), move, StartNow: false);

        static async Task<Job> Run(Job job, IJobPrompt? prompt = null)
        {
            var queue = new JobQueue(prompt ?? new ScriptedPrompt(), TimeSpan.FromMilliseconds(100));
            queue.Enqueue(job);
            await job.Completion.WaitAsync(Timeout, Ct);
            return job;
        }

        /// <summary>
        /// Ersatz-Papierkorb in einem Ordner: „in den Papierkorb“ verschiebt dorthin und merkt Originalpfad und Zeit; Zurückholen nimmt das
        /// älteste passende Element ab Zeit − 5 s, legt fehlende Elternordner an und überschreibt nie (belegt → AlreadyExists).
        /// </summary>
        internal sealed class FakeBin(string dir)
        {
            readonly object _lock = new();
            readonly List<(string Original, string Stored, DateTime Utc)> _items = new();
            int _n;

            /// <summary>Originalpfade der Elemente, die gerade im Papierkorb liegen.</summary>
            public string[] Items { get { lock (_lock) return _items.Select(i => i.Original).ToArray(); } }

            /// <summary>Alle Pfade, die je in den Papierkorb kamen.</summary>
            public List<string> Recycled { get; } = new();

            public IReadOnlyList<RecycleFailure> Recycle(IReadOnlyList<string> paths)
            {
                Directory.CreateDirectory(dir);
                lock (_lock)
                {
                    foreach (string p in paths)
                    {
                        string stored = Path.Combine(dir, (++_n).ToString(System.Globalization.CultureInfo.InvariantCulture));
                        if (File.Exists(p)) File.Move(p, stored);
                        else if (Directory.Exists(p)) Directory.Move(p, stored);
                        else continue;
                        _items.Add((p, stored, DateTime.UtcNow));
                        Recycled.Add(p);
                    }
                }
                return Array.Empty<RecycleFailure>();
            }

            int Find(string original, DateTime after)
            {
                int found = -1;
                for (int i = 0; i < _items.Count; i++)
                {
                    var it = _items[i];
                    if (!string.Equals(it.Original, original, StringComparison.OrdinalIgnoreCase) || it.Utc < after.AddSeconds(-5)) continue;
                    if (found < 0 || it.Utc < _items[found].Utc) found = i;
                }
                return found;
            }

            public bool CanRestore(string original, DateTime after)
            {
                lock (_lock) return Find(original, after) >= 0;
            }

            public RecycleFailure? Restore(string original, DateTime after)
            {
                lock (_lock)
                {
                    int i = Find(original, after);
                    if (i < 0) return new RecycleFailure(original, FsError.NotFound, "nicht im Papierkorb");
                    if (File.Exists(original) || Directory.Exists(original)) return new RecycleFailure(original, FsError.AlreadyExists, "belegt");
                    Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                    string stored = _items[i].Stored;
                    if (File.Exists(stored)) File.Move(stored, original);
                    else Directory.Move(stored, original);
                    _items.RemoveAt(i);
                    return null;
                }
            }

            /// <summary>Entfernt alle Elemente mit diesem Originalpfad endgültig (wie „Papierkorb leeren“).</summary>
            public void Purge(string original)
            {
                lock (_lock)
                {
                    foreach (var it in _items.Where(x => string.Equals(x.Original, original, StringComparison.OrdinalIgnoreCase)).ToList())
                    {
                        if (File.Exists(it.Stored)) File.Delete(it.Stored);
                        else if (Directory.Exists(it.Stored)) Directory.Delete(it.Stored, recursive: true);
                        _items.Remove(it);
                    }
                }
            }
        }

        /// <summary>Temp-Ordner mit Journal (einst), Ersatz-Papierkorb (korb) und Plattform; optional mit eigenem Dateisystem.</summary>
        sealed class Env : IDisposable
        {
            public Env(IFileSystem? fs = null)
            {
                var win = TestPlatform.Windows();
                J = new UndoJournal(T.P("einst"));
                Bin = new FakeBin(T.P("korb"));
                Shell = new StubShell(win.Shell)
                {
                    RecycleFunc = Bin.Recycle,
                    RestoreFunc = Bin.Restore,
                    CanRestoreFunc = Bin.CanRestore,
                };
                P = new TestPlatform(fs ?? win.Fs, Shell);
            }

            public TempTree T { get; } = new("aitri-test-");
            public UndoJournal J { get; }
            public FakeBin Bin { get; }
            public StubShell Shell { get; }
            public IPlatform P { get; }

            public UndoAction Latest => J.LatestOpen() ?? throw new InvalidOperationException("keine offene Aktion");

            public void Dispose() => T.Dispose();
        }

        // ---------- Vorprüfung ----------

        [Fact]
        public async Task Check_Unchanged_CanUndo()
        {
            using var e = new Env();
            // je Art ein Schritt, so aufgezeichnet wie im Programm
            string a = e.T.File("hier/a.txt", "a");
            Assert.Null(FileOps.Rename(Fs, a, "b.txt", e.J));                                 // Renamed
            Assert.Null(FileOps.Rename(Fs, e.T.P("hier/b.txt"), "B.txt", e.J));               // nur Groß-/Kleinschreibung
            Assert.Null(FileOps.CreateFolder(Fs, e.T.P("hier"), "Neu", e.J));                 // Created
            e.T.File("quelle/k.txt", "k");
            e.T.File("quelle/m.txt", "m");
            e.T.Dir("ziel");
            await Run(new CopyJob(e.P, Req([e.T.P("quelle/k.txt")], e.T.P("ziel")), e.J));                 // Copied
            await Run(new MoveJob(e.P, Req([e.T.P("quelle/m.txt")], e.T.P("ziel"), move: true), e.J));     // Moved
            string weg = e.T.File("weg.txt", "w");
            await Run(new DeleteJob(e.P, [weg], permanent: false, e.J));                                  // Recycled

            var all = e.J.Recent();
            Assert.Equal(6, all.Count);
            Assert.Equal(
                new[] { UndoStepKind.Recycled, UndoStepKind.Moved, UndoStepKind.Copied, UndoStepKind.Created, UndoStepKind.Renamed, UndoStepKind.Renamed },
                all.Select(x => Assert.Single(x.Action.Steps).Kind));
            foreach (var (act, _) in all)
            {
                UndoCheck c = UndoPlanner.Check(e.P, act);
                Assert.True(c.CanUndo, act.Title + ": " + string.Join(" | ", c.Problems));
                Assert.Empty(c.Problems);
            }
        }

        [Fact]
        public async Task Check_FileEditedSince_Problem_NothingTouched()
        {
            using var e = new Env();
            e.T.File("quelle/eins.txt", "1");
            e.T.File("quelle/zwei.txt", "2");
            e.T.Dir("ziel");
            await Run(new MoveJob(e.P, Req([e.T.P("quelle/eins.txt"), e.T.P("quelle/zwei.txt")], e.T.P("ziel"), move: true), e.J));
            UndoAction act = e.Latest;
            Assert.Equal(2, act.Steps.Count);
            string edited = e.T.P("ziel/zwei.txt");
            File.AppendAllText(edited, " bearbeitet");                                       // seither bearbeitet

            UndoCheck c = UndoPlanner.Check(e.P, act);
            Assert.False(c.CanUndo);
            string problem = Assert.Single(c.Problems);
            Assert.Contains(edited, problem);
            Assert.Contains(L.T("Seither verändert"), problem);

            // auch der Auftrag prüft vorher und nimmt nichts zurück – auch nicht den unveränderten Schritt
            string[] quelle = TempTree.Snapshot(e.T.P("quelle")), ziel = TempTree.Snapshot(e.T.P("ziel"));
            Job job = await Run(new UndoJob(e.P, e.J, act));
            Assert.Equal(JobState.Failed, job.State);
            Assert.Contains(job.Issues, i => i.Path == edited && i.Message == L.T("Seither verändert"));
            Assert.Equal(quelle, TempTree.Snapshot(e.T.P("quelle")));
            Assert.Equal(ziel, TempTree.Snapshot(e.T.P("ziel")));
            Assert.Equal("2 bearbeitet", File.ReadAllText(edited));
            Assert.Equal(act.Id, e.Latest.Id);                                               // bleibt offen
            Assert.Empty(e.Bin.Recycled);
        }

        [Fact]
        public void Check_OriginalPathOccupied_Problem()
        {
            using var e = new Env();
            string a = e.T.File("a.txt", "alt");
            Assert.Null(FileOps.Rename(Fs, a, "b.txt", e.J));
            UndoAction act = e.Latest;
            Assert.True(UndoPlanner.Check(e.P, act).CanUndo);
            e.T.File("a.txt", "neu");                                                        // Ursprungsort seither belegt

            UndoCheck c = UndoPlanner.Check(e.P, act);
            Assert.False(c.CanUndo);
            string problem = Assert.Single(c.Problems);
            Assert.Contains(a, problem);
            Assert.Contains(L.T("Ursprungsort ist belegt"), problem);

            // umbenannt und danach gelöscht: nicht mehr vorhanden
            File.Delete(a);
            File.Delete(e.T.P("b.txt"));
            problem = Assert.Single(UndoPlanner.Check(e.P, act).Problems);
            Assert.Contains(e.T.P("b.txt"), problem);
            Assert.Contains(L.T("Nicht mehr vorhanden"), problem);
        }

        [Fact]
        public async Task Check_RecycledItemGone_Problem()
        {
            using var e = new Env();
            string x = e.T.File("x.txt", "x");
            string y = e.T.File("y.txt", "y");
            await Run(new DeleteJob(e.P, [x, y], permanent: false, e.J));
            UndoAction act = e.Latest;
            Assert.Equal(2, act.Steps.Count);
            Assert.True(UndoPlanner.Check(e.P, act).CanUndo);

            e.Bin.Purge(x);                                                                  // Papierkorb inzwischen geleert
            e.T.File("y.txt", "neu");                                                        // am Originalort entstand Neues
            UndoCheck c = UndoPlanner.Check(e.P, act);
            Assert.False(c.CanUndo);
            Assert.Equal(2, c.Problems.Count);
            Assert.Contains(c.Problems, p => p.Contains(x) && p.Contains(L.T("Nicht mehr im Papierkorb")));
            Assert.Contains(c.Problems, p => p.Contains(y) && p.Contains(L.T("Ursprungsort ist belegt")));
        }

        /// <summary>Ohne Stempel (Ziel war beim Aufzeichnen nicht lesbar) ist nichts prüfbar; ohne Papierkorb würde endgültig gelöscht.</summary>
        [Fact]
        public void Check_WithoutStampOrRecycleBin_Problems()
        {
            using var e = new Env();
            string b = e.T.File("b.txt", "b");
            string k = e.T.File("kopie.txt", "k");
            e.Shell.CanRecycleFunc = _ => false;                                             // z. B. Netzlaufwerk
            var act = new UndoAction(Guid.NewGuid(), DateTime.UtcNow, "Probe", UndoRecorder.UserOrigin, new[]
            {
                new UndoStep(UndoStepKind.Renamed, e.T.P("a.txt"), b, null),
                new UndoStep(UndoStepKind.Copied, e.T.P("quelle.txt"), k, FileStamp.From(Fs.Stat(k)!)),
            });

            UndoCheck c = UndoPlanner.Check(e.P, act);
            Assert.False(c.CanUndo);
            Assert.Equal(2, c.Problems.Count);
            Assert.Contains(c.Problems, p => p.Contains(b) && p.Contains(L.T("Nicht prüfbar (beim Aufzeichnen nicht lesbar)")));
            Assert.Contains(c.Problems, p => p.Contains(k) && p.Contains(L.T("Kein Papierkorb – würde endgültig gelöscht")));
        }

        // ---------- Auftrag ----------

        [Fact]
        public async Task UndoJob_Rename_Restores_MarksUndone()
        {
            using var e = new Env();
            string a = e.T.File("a.txt", "inhalt");
            Assert.Null(FileOps.Rename(Fs, a, "b.txt", e.J));
            UndoAction act = e.Latest;

            var undo = new UndoJob(e.P, e.J, act);
            Assert.Equal(L.F("Rückgängig: {0}", act.Title), undo.Title);
            Job job = await Run(undo);

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal("inhalt", File.ReadAllText(a));
            Assert.False(File.Exists(e.T.P("b.txt")));
            var (only, undone) = Assert.Single(e.J.Recent());                               // die Rücknahme selbst ist keine neue Aktion
            Assert.Equal(act.Id, only.Id);
            Assert.True(undone);
            Assert.Null(e.J.LatestOpen());
        }

        [Fact]
        public async Task UndoJob_Copy_RecyclesCopies()
        {
            using var e = new Env();
            e.T.File("quelle/Baum/a.txt", "a");
            e.T.File("quelle/Baum/sub/b.txt", "bb");
            e.T.File("quelle/einzeln.txt", "e");
            e.T.File("ziel/vorher.txt", "v");
            await Run(new CopyJob(e.P, Req([e.T.P("quelle/Baum"), e.T.P("quelle/einzeln.txt")], e.T.P("ziel")), e.J));
            UndoAction act = e.Latest;
            string[] quelle = TempTree.Snapshot(e.T.P("quelle"));

            Job job = await Run(new UndoJob(e.P, e.J, act));

            Assert.Equal(JobState.Done, job.State);
            // die Kopien liegen im Papierkorb (nie endgültig gelöscht); die Quellen und was vorher am Ziel war, bleiben
            Assert.Equal(new[] { e.T.P("ziel/Baum"), e.T.P("ziel/einzeln.txt") }, e.Bin.Items.OrderBy(p => p, StringComparer.Ordinal));
            Assert.Equal(new[] { "vorher.txt:1" }, TempTree.Snapshot(e.T.P("ziel")));
            Assert.Equal(quelle, TempTree.Snapshot(e.T.P("quelle")));
            Assert.True(Assert.Single(e.J.Recent()).Undone);
        }

        [Fact]
        public async Task UndoJob_MoveCrossVolume_MovesBack_NoNewHistoryEntry()
        {
            var faulty = new FaultyFileSystem(Fs) { SameVolumeResult = false };             // jedes Ziel liegt „auf einem anderen Laufwerk“
            using var e = new Env(faulty);
            var time = new DateTime(2020, 1, 2, 3, 4, 6, DateTimeKind.Utc);
            string x = e.T.File("quelle/x.txt", "neu x", time);
            e.T.File("quelle/Ordner/a.txt", "a");
            e.T.File("quelle/Ordner/sub/b.txt", "bb");
            e.T.File("ziel/x.txt", "schon da");
            // Konflikt mit dem vorhandenen x.txt: als „x (2).txt“ verschoben
            Job move = await Run(new MoveJob(e.P, Req([x, e.T.P("quelle/Ordner")], e.T.P("ziel"), move: true), e.J),
                new ScriptedPrompt().Conflict(ConflictChoice.Rename));
            Assert.Equal(JobState.Done, move.State);
            Assert.Equal("neu x", File.ReadAllText(e.T.P("ziel/x (2).txt")));
            UndoAction act = e.Latest;
            Assert.Equal(2, act.Steps.Count);
            Directory.Delete(e.T.P("quelle"));                                               // die (leere) Quelle ist inzwischen ganz weg
            int creates = faulty.Calls(nameof(IFileSystem.Create));

            Job job = await Run(new UndoJob(e.P, e.J, act));                                 // ohne jede Rückfrage

            Assert.Equal(JobState.Done, job.State);
            Assert.True(faulty.Calls(nameof(IFileSystem.Create)) > creates);                 // kopiert, nicht umbenannt
            // genau an den alten Pfad (nicht „x (2).txt“), mit Zeit; der Ordner der Quelle ist wieder angelegt, kein Hilfsordner bleibt
            Assert.Equal("neu x", File.ReadAllText(x));
            Assert.Equal(time, File.GetLastWriteTimeUtc(x));
            Assert.Equal(new[] { @"Ordner/", @"Ordner\a.txt:1", @"Ordner\sub/", @"Ordner\sub\b.txt:2", "x.txt:5" }, TempTree.Snapshot(e.T.P("quelle")));
            Assert.Equal(new[] { "x.txt:8" }, TempTree.Snapshot(e.T.P("ziel")));             // das vorhandene x.txt ist unberührt
            var (only, undone) = Assert.Single(e.J.Recent());                               // keine neue Aktion im Verlauf
            Assert.Equal(act.Id, only.Id);
            Assert.True(undone);
        }

        [Fact]
        public async Task UndoJob_Recycled_Restores()
        {
            using var e = new Env();
            string f = e.T.File("ordner/datei.txt", "d");
            string d = e.T.Dir("ordner/Unter");
            e.T.File("ordner/Unter/u.txt", "u");
            await Run(new DeleteJob(e.P, [f, d], permanent: false, e.J));
            Assert.False(File.Exists(f) || Directory.Exists(d));
            UndoAction act = e.Latest;

            Job job = await Run(new UndoJob(e.P, e.J, act));

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal("d", File.ReadAllText(f));
            Assert.Equal("u", File.ReadAllText(e.T.P("ordner/Unter/u.txt")));
            Assert.Empty(e.Bin.Items);
            Assert.True(Assert.Single(e.J.Recent()).Undone);
        }

        [Fact]
        public async Task UndoJob_PartialFailure_ActionStaysOpen()
        {
            var faulty = new FaultyFileSystem(Fs);
            using var e = new Env(faulty);
            string a = e.T.File("a.txt", "a"), c = e.T.File("c.txt", "c");
            e.T.Dir("ziel");
            await Run(new MoveJob(e.P, Req([a, c], e.T.P("ziel"), move: true), e.J));      // selbes Laufwerk: umbenannt
            UndoAction act = e.Latest;
            Assert.Equal(2, act.Steps.Count);
            // rückwärts: zuerst c – dessen Zurückbenennen scheitert, übersprungen
            faulty.FailAt(nameof(IFileSystem.Rename), faulty.Calls(nameof(IFileSystem.Rename)) + 1, FsError.AccessDenied);
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Skip);

            Job job = await Run(new UndoJob(e.P, e.J, act), prompt);

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Equal(e.T.P("ziel/c.txt"), Assert.Single(prompt.Errors).Path);
            Assert.True(File.Exists(a));                                                     // der andere Schritt ist zurückgenommen
            Assert.True(File.Exists(e.T.P("ziel/c.txt")));
            Assert.False(File.Exists(c));
            Assert.Equal(e.T.P("ziel/c.txt"), Assert.Single(job.Issues).Path);              // der Rest steht in den Issues
            Assert.Equal(act.Id, e.Latest.Id);                                               // die Aktion bleibt offen
            Assert.Single(e.J.Recent());
        }

        /// <summary>
        /// Nach einem Teilfehler vermerkt das Journal die erledigten Schritte: der nächste Versuch prüft und nimmt genau den Rest zurück (die
        /// schon zurückgenommenen Schritte sind kein Problem) und markiert die Aktion dann als zurückgenommen.
        /// </summary>
        [Fact]
        public async Task UndoJob_PartialFailure_SecondTry_UndoesExactlyTheRest()
        {
            var faulty = new FaultyFileSystem(Fs);
            using var e = new Env(faulty);
            string a = e.T.File("a.txt", "a"), c = e.T.File("c.txt", "c");
            e.T.Dir("ziel");
            await Run(new MoveJob(e.P, Req([a, c], e.T.P("ziel"), move: true), e.J));
            UndoAction act = e.Latest;
            faulty.FailAt(nameof(IFileSystem.Rename), faulty.Calls(nameof(IFileSystem.Rename)) + 1, FsError.AccessDenied);
            Job first = await Run(new UndoJob(e.P, e.J, act), new ScriptedPrompt().Error(ErrorAnswer.Skip));
            Assert.Equal(JobState.DoneWithIssues, first.State);

            UndoAction rest = e.Latest;                                                      // weiter offen, mit dem erledigten Schritt
            Assert.Equal(act.Id, rest.Id);
            Assert.Equal(new[] { 0 }, rest.UndoneSteps);                                     // a (Schritt 0) ist zurück, c (Schritt 1) nicht
            UndoCheck check = UndoPlanner.Check(e.P, rest);
            Assert.True(check.CanUndo, string.Join(" | ", check.Problems));
            int renames = faulty.Calls(nameof(IFileSystem.Rename));

            Job second = await Run(new UndoJob(e.P, e.J, rest));

            Assert.Equal(JobState.Done, second.State);
            Assert.Equal(renames + 1, faulty.Calls(nameof(IFileSystem.Rename)));             // genau der Rest
            Assert.Equal("a", File.ReadAllText(a));
            Assert.Equal("c", File.ReadAllText(c));
            Assert.Empty(TempTree.Snapshot(e.T.P("ziel")));
            Assert.True(Assert.Single(e.J.Recent()).Undone);
            Assert.Null(e.J.LatestOpen());
        }

        // ---------- Ordnerinhalt (R39) ----------

        /// <summary>Kopiert quelle/Baum (3 Dateien mit 1, 2 und 3 Byte, die Unterordner sub und sub/tief) nach ziel und liefert die Aktion.</summary>
        static async Task<UndoAction> CopyTree(Env e)
        {
            e.T.File("quelle/Baum/a.txt", "a");
            e.T.File("quelle/Baum/sub/b.txt", "bb");
            e.T.File("quelle/Baum/sub/tief/c.txt", "ccc");
            e.T.Dir("ziel");
            Job copy = await Run(new CopyJob(e.P, Req([e.T.P("quelle/Baum")], e.T.P("ziel")), e.J));
            Assert.Equal(JobState.Done, copy.State);
            return e.Latest;
        }

        /// <summary>Änderungen tief in einem Ordner, die seinen eigenen Stempel (Größe, Änderungszeit des Ordners) nicht ändern.</summary>
        static void ChangeInside(string root, string change)
        {
            string b = Path.Combine(root, "sub", "b.txt"), tief = Path.Combine(root, "sub", "tief");
            switch (change)
            {
                case "bearbeitet": File.AppendAllText(b, " bearbeitet"); break;
                case "hinzugefügt": File.WriteAllText(Path.Combine(tief, "neu.txt"), "neu"); break;
                case "gelöscht": File.Delete(Path.Combine(tief, "c.txt")); break;
                case "neuer Ordner": Directory.CreateDirectory(Path.Combine(tief, "leer")); break;
                case "gleich groß, später":
                    File.WriteAllText(b, "xx");
                    File.SetLastWriteTimeUtc(b, DateTime.UtcNow.AddHours(1));
                    break;
                case "umbenannt": File.Move(Path.Combine(tief, "c.txt"), Path.Combine(tief, "d.txt")); Directory.SetLastWriteTimeUtc(tief, DateTime.UtcNow.AddHours(1)); break;
                default: throw new ArgumentOutOfRangeException(nameof(change), change, null);
            }
        }

        /// <summary>
        /// Kopierter Ordner, darin tief etwas geändert: sein eigener Stempel bemerkt das nicht, die Baum-Zusammenfassung des Schritts schon –
        /// Vorprüfung und Auftrag lehnen ab, nichts kommt in den Papierkorb, die Aktion bleibt offen.
        /// </summary>
        [Theory]
        [InlineData("bearbeitet")]
        [InlineData("hinzugefügt")]
        [InlineData("gelöscht")]
        [InlineData("neuer Ordner")]
        [InlineData("gleich groß, später")]
        [InlineData("umbenannt")]
        public async Task CopiedFolder_ChangedDeepInside_Rejected_NothingRecycled(string change)
        {
            using var e = new Env();
            UndoAction act = await CopyTree(e);
            string folder = e.T.P("ziel/Baum");
            UndoStep step = Assert.Single(act.Steps);
            Assert.Equal(UndoStepKind.Copied, step.Kind);
            ChangeInside(folder, change);
            Assert.True(step.Stamp!.Matches(FileStamp.From(Fs.Stat(folder)!)));             // der Ordner selbst sieht unverändert aus

            UndoCheck c = UndoPlanner.Check(e.P, act);
            Assert.False(c.CanUndo);
            Assert.Equal(L.T("Seither verändert") + ": " + folder, Assert.Single(c.Problems));

            string[] ziel = TempTree.Snapshot(e.T.P("ziel"));
            Job job = await Run(new UndoJob(e.P, e.J, act));
            Assert.Equal(JobState.Failed, job.State);
            Assert.Contains(job.Issues, i => i.Path == folder && i.Message == L.T("Seither verändert"));
            Assert.Empty(e.Bin.Recycled);
            Assert.Equal(ziel, TempTree.Snapshot(e.T.P("ziel")));
            Assert.Equal(act.Id, e.Latest.Id);
        }

        /// <summary>Unverändert: die Zusammenfassung ist aufgezeichnet (3 Dateien, 2 Ordner, 6 Byte), die Rücknahme geht ohne Hinweis.</summary>
        [Fact]
        public async Task CopiedFolder_Unchanged_TreeRecorded_Undone()
        {
            using var e = new Env();
            UndoAction act = await CopyTree(e);
            string folder = e.T.P("ziel/Baum");
            TreeStamp tree = Assert.Single(act.Steps).Tree!;
            Assert.Equal((3L, 2L, 6L), (tree.Files, tree.Dirs, tree.Bytes));
            Assert.True(tree.NewestUtc >= File.GetLastWriteTimeUtc(e.T.P("ziel/Baum/sub/tief/c.txt")));

            UndoCheck c = UndoPlanner.Check(e.P, act);
            Assert.True(c.CanUndo, string.Join(" | ", c.Problems));
            Assert.Empty(c.Notes);
            Job job = await Run(new UndoJob(e.P, e.J, act));
            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(new[] { folder }, e.Bin.Items);
            Assert.True(Assert.Single(e.J.Recent()).Undone);
        }

        /// <summary>
        /// Kopieren in einen noch nicht vorhandenen Zielordner (ein Schritt „Created“ für ihn, dazu „Copied“ je oberstem Eintrag darin): ändert
        /// jemand eine kopierte Datei, wird die Rücknahme abgelehnt – nichts kommt in den Papierkorb.
        /// </summary>
        [Fact]
        public async Task CreatedTargetFolder_CopiedFileChanged_Rejected()
        {
            using var e = new Env();
            string a = e.T.File("quelle/a.txt", "a");
            await Run(new CopyJob(e.P, Req([a], e.T.P("kopie/neu/tief")), e.J));
            UndoAction act = e.Latest;
            UndoStep step = Assert.Single(act.Steps, s => s.Kind == UndoStepKind.Created);
            Assert.Equal((1L, 2L, 1L), (step.Tree!.Files, step.Tree.Dirs, step.Tree.Bytes));
            Assert.Equal(e.T.P("kopie/neu/tief/a.txt"), Assert.Single(act.Steps, s => s.Kind == UndoStepKind.Copied).To);
            Assert.True(UndoPlanner.Check(e.P, act).CanUndo);

            File.WriteAllText(e.T.P("kopie/neu/tief/a.txt"), "bearbeitet, länger als vorher");
            UndoCheck c = UndoPlanner.Check(e.P, act);
            Assert.False(c.CanUndo);
            Assert.Contains(L.T("Seither verändert") + ": " + e.T.P("kopie/neu/tief/a.txt"), c.Problems);
            Job job = await Run(new UndoJob(e.P, e.J, act));
            Assert.Equal(JobState.Failed, job.State);
            Assert.Empty(e.Bin.Recycled);
        }

        /// <summary>
        /// Stand 5: Kopieren in einen neu angelegten Zielordner, darin liegt seither eine fremde Datei. Die Rücknahme entfernt die Kopien (Papierkorb),
        /// lässt den Ordner mit der fremden Datei stehen und nennt ihn; die Fremde Datei wird nie angefasst.
        /// </summary>
        [Fact]
        public async Task Undo_CopyIntoNewFolder_ForeignFileAdded_CopiesRemoved_FolderKept()
        {
            using var e = new Env();
            string a = e.T.File("quelle/a.txt", "a"), b = e.T.File("quelle/b.txt", "bb");
            await Run(new CopyJob(e.P, Req([a, b], e.T.P("kopie/neu/tief")), e.J));
            UndoAction act = e.Latest;
            string foreign = e.T.File("kopie/neu/tief/eigene Arbeit.txt", "nicht verlieren");
            string root = e.T.P("kopie");

            UndoCheck c = UndoPlanner.Check(e.P, act);
            Assert.True(c.CanUndo, string.Join(" | ", c.Problems));
            Assert.Equal(L.F("Ordner {0} bleibt – darin liegt inzwischen anderes", root), Assert.Single(c.Notes));
            Job undo = await Run(new UndoJob(e.P, e.J, act));

            Assert.Equal(JobState.DoneWithIssues, undo.State);
            Assert.Equal("nicht verlieren", File.ReadAllText(foreign));
            Assert.False(File.Exists(e.T.P("kopie/neu/tief/a.txt")));
            Assert.False(File.Exists(e.T.P("kopie/neu/tief/b.txt")));
            Assert.Equal(new[] { e.T.P("kopie/neu/tief/a.txt"), e.T.P("kopie/neu/tief/b.txt") }.Order(StringComparer.Ordinal), e.Bin.Items.Order(StringComparer.Ordinal));
            Assert.DoesNotContain(root, e.Bin.Items);
            Assert.True(File.Exists(a) && File.Exists(b));                                   // die Quellen bleiben
            Assert.True(Assert.Single(e.J.Recent()).Undone);
        }

        /// <summary>
        /// Langsames Kopieren in einen neuen Zielordner (NAS): dessen Änderungszeit liegt 10 s nach dem Anlegen. Stempel und Zusammenfassung
        /// stammen vom Ende des Auftrags – rücknehmbar, der Ordner kommt in den Papierkorb.
        /// </summary>
        [Fact]
        public async Task CopyJob_SlowCopyIntoNewFolder_Undoable()
        {
            var faulty = new FaultyFileSystem(Fs);
            using var e = new Env(faulty);
            string a = e.T.File("quelle/a.txt", "a"), b = e.T.File("quelle/b.txt", "bb");
            string root = e.T.P("kopie");
            faulty.OnWrite = n =>
            {
                // beim zweiten Schreiben: der neue Ordner ist 10 s nach dem Anlegen zuletzt geändert
                if (n == 2) Directory.SetLastWriteTimeUtc(root, Directory.GetLastWriteTimeUtc(root).AddSeconds(10));
            };

            Job copy = await Run(new CopyJob(e.P, Req([a, b], e.T.P("kopie/neu")), e.J));
            faulty.OnWrite = null;

            Assert.Equal(JobState.Done, copy.State);
            UndoAction act = e.Latest;
            UndoStep step = Assert.Single(act.Steps, s => s.Kind == UndoStepKind.Created);
            Assert.Equal(root, step.To);
            Assert.Equal(2, act.Steps.Count(s => s.Kind == UndoStepKind.Copied));
            Assert.True(step.Stamp!.Matches(FileStamp.From(Fs.Stat(root)!)));
            UndoCheck c = UndoPlanner.Check(e.P, act);
            Assert.True(c.CanUndo, string.Join(" | ", c.Problems));
            Job undo = await Run(new UndoJob(e.P, e.J, act));
            Assert.Equal(JobState.Done, undo.State);
            Assert.Equal(3, e.Bin.Items.Length);                 // die zwei Kopien einzeln, zuletzt der Ordner
            Assert.Equal(root, e.Bin.Items[^1]);
        }

        /// <summary>
        /// Verschobener Ordner (selbes Laufwerk), danach darin gearbeitet: die Rücknahme verschöbe die neue Arbeit mit an den alten Ort – wie bei
        /// einer bearbeiteten Datei wird abgelehnt, nichts bewegt.
        /// </summary>
        [Fact]
        public async Task MovedFolder_ChangedInside_Rejected_NothingMoved()
        {
            using var e = new Env();
            e.T.File("quelle/Ordner/a.txt", "a");
            e.T.File("quelle/Ordner/sub/b.txt", "bb");
            e.T.Dir("ziel");
            await Run(new MoveJob(e.P, Req([e.T.P("quelle/Ordner")], e.T.P("ziel"), move: true), e.J));
            UndoAction act = e.Latest;
            UndoStep step = Assert.Single(act.Steps);
            Assert.Equal(UndoStepKind.Moved, step.Kind);
            Assert.Equal((2L, 1L, 3L), (step.Tree!.Files, step.Tree.Dirs, step.Tree.Bytes));
            Assert.True(UndoPlanner.Check(e.P, act).CanUndo);

            string folder = e.T.P("ziel/Ordner");
            File.WriteAllText(e.T.P("ziel/Ordner/sub/neu.txt"), "neu");
            UndoCheck c = UndoPlanner.Check(e.P, act);
            Assert.False(c.CanUndo);
            Assert.Equal(L.T("Seither verändert") + ": " + folder, Assert.Single(c.Problems));
            Job job = await Run(new UndoJob(e.P, e.J, act));
            Assert.Equal(JobState.Failed, job.State);
            Assert.True(File.Exists(e.T.P("ziel/Ordner/sub/neu.txt")));
            Assert.False(Directory.Exists(e.T.P("quelle/Ordner")));
        }

        /// <summary>
        /// Ein Ordner-Schritt ohne Zusammenfassung (geschrieben von 0.2.0): Verhalten wie bisher (sein eigener Stempel zählt), aber die
        /// Rückfrage sagt ehrlich, wie viele Einträge mit ihm in den Papierkorb wandern.
        /// </summary>
        [Fact]
        public async Task OldFolderStep_WithoutTree_CanUndo_NoteNamesEntries()
        {
            using var e = new Env();
            UndoAction act = await CopyTree(e);
            string folder = e.T.P("ziel/Baum");
            UndoAction old = act with { Steps = act.Steps.Select(s => s with { Tree = null }).ToArray() };
            File.AppendAllText(e.T.P("ziel/Baum/sub/b.txt"), " bearbeitet");                // ohne Zusammenfassung nicht erkennbar

            UndoCheck c = UndoPlanner.Check(e.P, old);
            Assert.True(c.CanUndo, string.Join(" | ", c.Problems));
            Assert.Equal(L.F("Ordner „{0}“ mit {1} Einträgen wandert in den Papierkorb.", folder, 5), Assert.Single(c.Notes));

            // ein Eintrag: Einzahl
            Directory.Delete(e.T.P("ziel/Baum/sub"), recursive: true);
            Directory.SetLastWriteTimeUtc(folder, act.Steps[0].Stamp!.ModifiedUtc);
            Assert.Equal(L.F("Ordner „{0}“ mit 1 Eintrag wandert in den Papierkorb.", folder), Assert.Single(UndoPlanner.Check(e.P, old).Notes));
        }

        /// <summary>
        /// Stand 5: ein angelegter Ordner, in den Dateien verschoben wurden (zusammengesetzte Aktion wie beim Aufräumen), enthält seither eine
        /// fremde Datei. Die Vorprüfung lässt die Rücknahme zu und nennt den Ordner; der Auftrag holt die Dateien zurück, der Ordner bleibt mit
        /// der fremden Datei stehen (nichts im Papierkorb), die Aktion gilt als zurückgenommen.
        /// </summary>
        [Fact]
        public async Task Undo_CreatedFolderWithForeignFile_FilesBack_FolderKept()
        {
            using var e = new Env();
            string a = e.T.File("Ablage/a.pdf", "A"), b = e.T.File("Ablage/b.pdf", "B");
            var rec = new UndoRecorder(e.J, "Ordner aufräumen (2)", UndoRecorder.UserOrigin);
            string folder = e.T.P("Ablage/Neu");
            Fs.CreateDirectory(folder);
            rec.AddAt(Fs, UndoStepKind.Created, "", folder);
            foreach (string src in new[] { a, b })
            {
                string dst = Path.Combine(folder, Path.GetFileName(src));
                Fs.Rename(src, dst, replace: false);
                rec.AddAt(Fs, UndoStepKind.Moved, src, dst);
            }
            rec.Commit();
            string foreign = e.T.File("Ablage/Neu/eigene.txt", "meins");
            UndoAction act = e.Latest;

            UndoCheck c = UndoPlanner.Check(e.P, act);
            Assert.True(c.CanUndo, string.Join(" | ", c.Problems));
            Assert.Equal(L.F("Ordner {0} bleibt – darin liegt inzwischen anderes", folder), Assert.Single(c.Notes));

            Job undo = await Run(new UndoJob(e.P, e.J, act));

            Assert.Equal(JobState.DoneWithIssues, undo.State);
            Assert.Equal(L.F("Ordner {0} bleibt – darin liegt inzwischen anderes", folder), Assert.Single(undo.Issues).Message);
            Assert.Equal("A", File.ReadAllText(a));
            Assert.Equal("B", File.ReadAllText(b));
            Assert.Equal("meins", File.ReadAllText(foreign));
            Assert.Empty(e.Bin.Recycled);
            Assert.DoesNotContain(new PathChange(folder, null), undo.PathChanges);
            Assert.Contains(new PathChange(Path.Combine(folder, "a.pdf"), a), undo.PathChanges);
            Assert.True(Assert.Single(e.J.Recent()).Undone);
        }

        /// <summary>Stand 5: für einen kopierten Ordner (Copied) bleibt es bei der Ablehnung – er nähme die fremde Datei mit in den Papierkorb.</summary>
        [Fact]
        public async Task Undo_CopiedFolderChanged_StillRefused()
        {
            using var e = new Env();
            UndoAction act = await CopyTree(e);
            string folder = e.T.P("ziel/Baum");
            File.WriteAllText(Path.Combine(folder, "eigene.txt"), "meins");

            UndoCheck c = UndoPlanner.Check(e.P, act);

            Assert.False(c.CanUndo);
            Assert.Equal(L.T("Seither verändert") + ": " + folder, Assert.Single(c.Problems));
            Assert.Empty(c.Notes);
            Job job = await Run(new UndoJob(e.P, e.J, act));
            Assert.Equal(JobState.Failed, job.State);
            Assert.Empty(e.Bin.Recycled);
        }

        // ---------- Vertrag für Stand 3 ----------

        /// <summary>
        /// Vertrag für den Belegeingang (Stand 3): ein Auftrag in einem eigenen Prozess legt einen Ordner an, benennt einen Scan um und
        /// verschiebt ihn hinein – eine zusammengesetzte Aktion (Created + Renamed + Moved), Schritt für Schritt aufgezeichnet, wie sie geschieht,
        /// und über sein eigenes <see cref="UndoJournal"/> geschrieben. Die Oberfläche (zweite Instanz auf dieselbe Datei, ein zweiter „Prozess“)
        /// schreibt dazwischen eine eigene Aktion, sieht beide, prüft vor und nimmt die zusammengesetzte Aktion vollständig zurück; danach sehen
        /// beide Instanzen sie als zurückgenommen, die der Oberfläche bleibt offen.
        /// </summary>
        [Fact]
        public async Task Contract_CompositeAction_TwoJournals_CheckAndUndoComplete()
        {
            using var e = new Env();
            var jobJournal = new UndoJournal(e.T.P("einst"));                                // „Prozess“ des Auftrags
            UndoJournal uiJournal = e.J;                                                     // „Prozess“ der Oberfläche
            string scan = e.T.File("Eingang/scan0001.pdf", "%PDF Beleg");
            string other = e.T.File("Eingang/notiz.txt", "n");
            e.T.Dir("Archiv");

            var rec = new UndoRecorder(jobJournal, "Belegeingang: scan0001.pdf", "Belegeingang");
            string folder = e.T.P("Archiv/Lieferant");
            Fs.CreateDirectory(folder);
            rec.AddAt(Fs, UndoStepKind.Created, "", folder);
            string named = e.T.P("Eingang/2026-12-01 Lieferant Rechnung.pdf");
            Fs.Rename(scan, named, replace: false);
            rec.AddAt(Fs, UndoStepKind.Renamed, scan, named);
            Assert.Null(FileOps.Rename(Fs, other, "notiz-alt.txt", uiJournal));             // dazwischen: die Oberfläche
            string filed = Path.Combine(folder, Path.GetFileName(named));
            Fs.Rename(named, filed, replace: false);
            rec.AddAt(Fs, UndoStepKind.Moved, named, filed);
            rec.Commit();

            var recent = uiJournal.Recent();
            Assert.Equal(2, recent.Count);
            UndoAction composite = recent[0].Action;
            Assert.Equal("Belegeingang", composite.Origin);
            Assert.Equal(new[] { UndoStepKind.Created, UndoStepKind.Renamed, UndoStepKind.Moved }, composite.Steps.Select(s => s.Kind));
            Assert.Equal(1, composite.Steps[0].Tree!.Files);                                 // der Ordner, wie er am Ende der Aktion ist

            UndoCheck c = UndoPlanner.Check(e.P, composite);
            Assert.True(c.CanUndo, string.Join(" | ", c.Problems));
            Assert.Empty(c.Notes);
            Job undo = await Run(new UndoJob(e.P, uiJournal, composite));

            Assert.Equal(JobState.Done, undo.State);
            Assert.Equal("%PDF Beleg", File.ReadAllText(scan));                              // alter Name, alter Ort
            Assert.False(File.Exists(named) || File.Exists(filed));
            Assert.Equal(new[] { folder }, e.Bin.Items);                                     // der angelegte (leere) Ordner im Papierkorb
            Assert.True(File.Exists(e.T.P("Eingang/notiz-alt.txt")));                       // die Aktion der Oberfläche bleibt unberührt
            foreach (UndoJournal j in new[] { jobJournal, uiJournal })
            {
                var r = j.Recent();
                Assert.True(r.Single(x => x.Action.Id == composite.Id).Undone);
                Assert.False(r.Single(x => x.Action.Id != composite.Id).Undone);
            }
        }

        // ---------- Befehle ----------

        /// <summary>Befehlsumgebung mit Journal (oder ohne), Warteschlange und Ersatz-Oberfläche; links aktiv.</summary>
        static async Task<(Env E, CommandRegistry R, CommandContext C, FakeUiHost Ui, Workspace Ws)> Commands(bool journal)
        {
            var e = new Env();
            string dir = e.T.Dir("L");
            var ws = new Workspace(e.P, dir);
            await ws.Left.Active.NavigateAsync(dir);
            await ws.Right.Active.NavigateAsync(dir);
            var ui = new FakeUiHost();
            var s = new AppServices
            {
                Visits = new VisitStore(),
                Favorites = new Favorites(),
                Keys = KeyMap.FromTemplate("commander"),
                Queue = new JobQueue(new ScriptedPrompt(), TimeSpan.FromMilliseconds(100)),
                Undo = journal ? e.J : null,
            };
            var r = new CommandRegistry();
            UndoCommands.Register(r);
            return (e, r, new CommandContext { Ws = ws, Platform = e.P, Ui = ui, Services = s }, ui, ws);
        }

        static void Close(Workspace ws)
        {
            foreach (var tab in ws.Left.Tabs.Concat(ws.Right.Tabs)) tab.Dispose();
        }

        [Fact]
        public async Task UndoCommands_WithoutJournal_SayNotAvailable()
        {
            var (e, r, c, ui, ws) = await Commands(journal: false);
            using (e)
            {
                Assert.True(await r.ExecuteAsync("undo.last", c));
                Assert.True(await r.ExecuteAsync("undo.history", c));
                Assert.Equal(2, ui.Notes.Count);
                Assert.All(ui.Notes, n => Assert.Equal(L.T("Rückgängig ist nicht verfügbar – der Einstellungsort ist nicht beschreibbar."), n.Message));
                Assert.Empty(ui.UndoConfirms);
                Close(ws);
            }
        }

        /// <summary>Hält ein anderer Prozess die Sperre länger als 2 s, ist der Verlauf nicht lesbar: genau diese Meldung, kein „Nichts …“.</summary>
        [Fact]
        public async Task UndoLast_JournalLocked_SaysUnreadable_Only()
        {
            var (e, r, c, ui, ws) = await Commands(journal: true);
            using (e)
            {
                string a = e.T.File("L/a.txt", "a");
                Assert.Null(FileOps.Rename(Fs, a, "b.txt", e.J));
                using (new FileStream(e.T.P("einst/undo.jsonl.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                    Assert.True(await r.ExecuteAsync("undo.last", c));
                var (message, error) = Assert.Single(ui.Notes);
                Assert.StartsWith(L.F("Rückgängig-Verlauf nicht lesbar: {0}", ""), message);
                Assert.True(error);
                Assert.Empty(ui.UndoConfirms);
                Close(ws);
            }
        }

        sealed class BlockingJob : Job
        {
            public override string Title => nameof(BlockingJob);
            protected internal override Task RunAsync(JobContext ctx) => Task.Delay(System.Threading.Timeout.Infinite, ctx.Token);
        }

        /// <summary>Ein zweites Strg+Z, solange die Rücknahme derselben Aktion noch wartet: Hinweis statt eines zweiten Auftrags.</summary>
        [Fact]
        public async Task UndoLast_SameActionPending_NoSecondJob()
        {
            var (e, r, c, ui, ws) = await Commands(journal: true);
            using (e)
            {
                string a = e.T.File("L/a.txt", "a");
                Assert.Null(FileOps.Rename(Fs, a, "b.txt", e.J));
                JobQueue q = c.Services.Queue!;
                var blocker = new BlockingJob();
                q.Enqueue(blocker);                                                          // die Reihe ist belegt: die Rücknahme wartet

                Assert.True(await r.ExecuteAsync("undo.last", c));
                Assert.True(await r.ExecuteAsync("undo.last", c));
                Assert.Equal(2, q.Jobs.Count);
                Assert.Single(ui.UndoConfirms);
                Assert.Equal(L.T("Diese Aktion wird schon rückgängig gemacht."), Assert.Single(ui.Notes).Message);

                q.Cancel(blocker);
                await q.Jobs[1].Completion.WaitAsync(Timeout, Ct);
                Assert.Equal(JobState.Done, q.Jobs[1].State);
                Assert.True(File.Exists(a));
                Close(ws);
            }
        }

        [Fact]
        public async Task UndoLast_NothingOpen_SaysSo_ElseConfirmsAndEnqueues()
        {
            var (e, r, c, ui, ws) = await Commands(journal: true);
            using (e)
            {
                Assert.True(await r.ExecuteAsync("undo.last", c));
                Assert.Equal(L.T("Nichts rückgängig zu machen"), Assert.Single(ui.Notes).Message);
                Assert.Empty(ui.UndoConfirms);

                string a = e.T.File("L/a.txt", "a");
                Assert.Null(FileOps.Rename(Fs, a, "b.txt", e.J));
                UndoAction act = e.Latest;
                ui.ConfirmUndoResult = false;                                                // abgelehnt: kein Auftrag
                Assert.True(await r.ExecuteAsync("undo.last", c));
                var (asked, check) = Assert.Single(ui.UndoConfirms);
                Assert.Equal(act.Id, asked.Id);
                Assert.True(check.CanUndo);
                Assert.Empty(c.Services.Queue!.Jobs);

                ui.ConfirmUndoResult = true;
                Assert.True(await r.ExecuteAsync("undo.last", c));
                var job = Assert.IsType<UndoJob>(Assert.Single(c.Services.Queue.Jobs));
                await job.Completion.WaitAsync(Timeout, Ct);
                Assert.Equal(JobState.Done, job.State);
                Assert.True(File.Exists(a));
                Assert.Null(e.J.LatestOpen());
                Close(ws);
            }
        }

        /// <summary>
        /// Strg+Z-Sackgasse (Hinweis aus Task 10): eine offene Aktion, die sich nie zurücknehmen lässt (neuer Ordner auf einem Laufwerk ohne
        /// Papierkorb), wird übersprungen – angeboten wird die neueste, die geht, und die Rückfrage nennt die übersprungene. Geht keine mehr, zeigt
        /// die Rückfrage die neueste mit ihren Problemen und sagt, dass auch keine ältere geht.
        /// </summary>
        [Fact]
        public async Task UndoLast_SkipsActionThatCanNeverBeUndone_OffersOlder()
        {
            var (e, r, c, ui, ws) = await Commands(journal: true);
            using (e)
            {
                e.Shell.CanRecycleFunc = p => !Path.GetFileName(p).StartsWith("NAS", StringComparison.Ordinal);   // dort kein Papierkorb
                Assert.Null(FileOps.CreateFolder(Fs, e.T.Dir("L"), "NAS-alt", e.J));
                string a = e.T.File("L/a.txt", "a");
                Assert.Null(FileOps.Rename(Fs, a, "b.txt", e.J));
                UndoAction rename = e.Latest;
                Assert.Null(FileOps.CreateFolder(Fs, e.T.Dir("L"), "NAS-neu", e.J));
                UndoAction stuck = e.Latest;

                Assert.True(await r.ExecuteAsync("undo.last", c));
                var (asked, check) = Assert.Single(ui.UndoConfirms);
                Assert.Equal(rename.Id, asked.Id);
                Assert.True(check.CanUndo);
                string note = Assert.Single(check.Notes);
                Assert.StartsWith(L.F("Übersprungen, lässt sich nicht rückgängig machen: „{0}“ – {1}", stuck.Title, ""), note);
                Assert.Contains(L.T("Kein Papierkorb – würde endgültig gelöscht"), note);
                Assert.Equal(1, check.Skipped);
                var job = Assert.IsType<UndoJob>(Assert.Single(c.Services.Queue!.Jobs));
                await job.Completion.WaitAsync(Timeout, Ct);
                Assert.True(File.Exists(a));

                // keine geht mehr: die neueste mit Problemen, dazu „auch keine ältere“ – nichts in der Warteschlange
                Assert.True(await r.ExecuteAsync("undo.last", c));
                (asked, check) = ui.UndoConfirms[1];
                Assert.Equal(stuck.Id, asked.Id);
                Assert.False(check.CanUndo);
                Assert.Contains(check.Problems, p => p.Contains(L.T("Kein Papierkorb – würde endgültig gelöscht")));
                Assert.Equal(L.T("Auch keine ältere offene Aktion lässt sich rückgängig machen."), check.Problems[^1]);
                Assert.Single(c.Services.Queue.Jobs);
                Assert.True(Directory.Exists(e.T.P("L/NAS-neu")));
                Close(ws);
            }
        }

        /// <summary>
        /// Die Vorprüfung ist abbrechbar bis in den Baumdurchlauf; abgebrochen (wie „Abbrechen“ im Wartehinweis) wird nichts gefragt und nichts
        /// bewegt, die Meldung sagt es.
        /// </summary>
        [Fact]
        public async Task UndoLast_PrecheckCanceled_NothingMoved()
        {
            var (e, r, c, ui, ws) = await Commands(journal: true);
            using (e)
            {
                e.T.File("quelle/tief/x.txt", "x");
                await Run(new CopyJob(e.P, Req([e.T.P("quelle/tief")], e.T.Dir("ziel")), e.J));
                UndoAction copied = e.Latest;
                Assert.NotNull(Assert.Single(copied.Steps.Where(s => s.Stamp is { IsDir: true })).Tree);
                using var canceled = new CancellationTokenSource();
                canceled.Cancel();
                Assert.ThrowsAny<OperationCanceledException>(() => UndoPlanner.Check(e.P, copied, canceled.Token));
                Assert.ThrowsAny<OperationCanceledException>(() => TreeStamp.Of(Fs, e.T.P("ziel/tief"), canceled.Token));

                ui.BusyToken = canceled.Token;
                Assert.True(await r.ExecuteAsync("undo.last", c));
                Assert.Equal(L.T("Rückgängig wird geprüft …"), Assert.Single(ui.BusyTexts));
                Assert.Empty(ui.UndoConfirms);
                Assert.Equal(L.T("Rückgängig abgebrochen – nichts verändert."), Assert.Single(ui.Notes).Message);
                Assert.Empty(c.Services.Queue!.Jobs);
                Assert.True(File.Exists(e.T.P("ziel/tief/x.txt")));

                // danach geht es wieder (die Sperre gegen ein zweites Strg+Z ist frei)
                ui.BusyToken = CancellationToken.None;
                ui.ConfirmUndoResult = false;
                Assert.True(await r.ExecuteAsync("undo.last", c));
                Assert.Equal(copied.Id, Assert.Single(ui.UndoConfirms).Action.Id);
                Close(ws);
            }
        }

        /// <summary>
        /// Eine neuere Aktion, deren Rücknahme schon in der Warteschlange wartet, überspringt Strg+Z mit eigenem Hinweis („wird schon rückgängig
        /// gemacht“, ohne Vorprüfung) und bietet die nächste an; die Rückfrage weiß, dass übersprungen wurde (Standard dann „Abbrechen“).
        /// </summary>
        [Fact]
        public async Task UndoLast_NewerInFlight_OwnNote_OlderOffered()
        {
            var (e, r, c, ui, ws) = await Commands(journal: true);
            using (e)
            {
                string a = e.T.File("L/a.txt", "a");
                Assert.Null(FileOps.Rename(Fs, a, "b.txt", e.J));
                UndoAction older = e.Latest;
                string x = e.T.File("L/x.txt", "x");
                Assert.Null(FileOps.Rename(Fs, x, "y.txt", e.J));
                UndoAction newer = e.Latest;
                JobQueue q = c.Services.Queue!;
                var blocker = new BlockingJob();
                q.Enqueue(blocker);
                q.Enqueue(new UndoJob(e.P, e.J, newer));                                       // wartet hinter dem Blocker

                ui.ConfirmUndoResult = false;
                Assert.True(await r.ExecuteAsync("undo.last", c));
                var (asked, check) = Assert.Single(ui.UndoConfirms);
                Assert.Equal(older.Id, asked.Id);
                Assert.True(check.CanUndo);
                Assert.Equal(1, check.Skipped);
                Assert.Equal(L.F("Übersprungen, wird schon rückgängig gemacht: „{0}“", newer.Title), Assert.Single(check.Notes));
                Assert.Equal(2, q.Jobs.Count);

                // ohne Übersprungenes: Skipped 0
                q.Cancel(blocker);
                await q.Jobs[1].Completion.WaitAsync(Timeout, Ct);
                Assert.True(await r.ExecuteAsync("undo.last", c));
                Assert.Equal(older.Id, ui.UndoConfirms[1].Action.Id);
                Assert.Equal(0, ui.UndoConfirms[1].Check.Skipped);
                Close(ws);
            }
        }
    }
}
