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
        public UndoRecordingTests() => L.Init("de");   // Sprache selbst setzen: die Reihenfolge der Klassen in der Sammlung ist nicht fest

        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
        static readonly IFileSystem Fs = TestPlatform.Windows().Fs;
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        /// <summary>Herkunft im Journal: fester Schlüssel, nicht übersetzt.</summary>
        const string User = "user";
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
        static IPlatform OtherVolume() => Faulty(sameVolume: false).P;

        /// <summary>Echtes Dateisystem mit Haken (<see cref="FaultyFileSystem"/>); <paramref name="sameVolume"/> ersetzt den Laufwerksvergleich.</summary>
        static (FaultyFileSystem Fs, IPlatform P) Faulty(bool? sameVolume = null, IShell? shell = null)
        {
            var win = TestPlatform.Windows();
            var fs = new FaultyFileSystem(win.Fs) { SameVolumeResult = sameVolume };
            return (fs, new TestPlatform(fs, shell ?? win.Shell));
        }

        /// <summary>
        /// Ersatz-Papierkorb: legt nichts in den echten Papierkorb, sondern löscht, was „hineinkommt“; <paramref name="fails"/> liefert je Pfad
        /// einen Fehlschlag (der Pfad bleibt), <paramref name="silentlyLeft"/> lässt einen Pfad ohne Fehlschlag liegen – wie die Plattform mit
        /// Pfaden, die sie nicht sieht. Jeder Aufruf wird mit Zeitpunkt in <paramref name="calls"/> vermerkt.
        /// </summary>
        static StubShell Bin(List<DateTime> calls, Func<string, RecycleFailure?>? fails = null, Func<string, bool>? silentlyLeft = null)
            => new(TestPlatform.Windows().Shell)
            {
                RecycleFunc = ps =>
                {
                    lock (calls) calls.Add(DateTime.UtcNow);
                    var failed = new List<RecycleFailure>();
                    foreach (string p in ps)
                    {
                        if (fails?.Invoke(p) is { } f) failed.Add(f);
                        else if (silentlyLeft?.Invoke(p) == true) continue;
                        else if (File.Exists(p)) File.Delete(p);
                        else if (Directory.Exists(p)) Directory.Delete(p, recursive: true);
                    }
                    return failed;
                },
            };

        static UndoAction Single(UndoJournal j) => Assert.Single(j.Recent()).Action;

        static FileStamp Stamp(string path) => FileStamp.From(Fs.Stat(path)!);

        /// <summary>Schritte als „Art Von &gt; Nach“ mit Pfaden relativ zur Temp-Wurzel, sortiert.</summary>
        static string[] Steps(UndoAction a, TempTree t)
            => a.Steps.Select(s => $"{s.Kind} {Rel(t, s.From)} > {Rel(t, s.To)}").OrderBy(x => x, StringComparer.Ordinal).ToArray();

        static string Rel(TempTree t, string p) => p.Length == 0 ? "" : Path.GetRelativePath(t.Root, p).Replace('\\', '/');

        /// <summary>Jeder Schritt trägt den Stempel des Eintrags am Zielort nach der Operation.</summary>
        static void StampsAreTargets(UndoAction a)
            => Assert.All(a.Steps, s => Assert.Equal(Stamp(s.To), s.Stamp));

        // ---------- Herkunft ----------

        /// <summary>Im Journal steht der feste Schlüssel; übersetzt wird erst zum Anzeigen, andere Herkünfte (Jobnamen) bleiben unverändert.</summary>
        [Fact]
        public void Origin_StoredAsKey_DisplayTranslated()
        {
            Assert.Equal("user", UndoRecorder.UserOrigin);
            Assert.Equal(L.T("Benutzer"), UndoRecorder.DisplayOrigin("user"));
            Assert.Equal("Belegeingang", UndoRecorder.DisplayOrigin("Belegeingang"));
            try
            {
                L.Init("en");
                Assert.Equal("User", UndoRecorder.DisplayOrigin("user"));
            }
            finally
            {
                L.Init("de");
            }
        }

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
            Assert.Equal(new[] { "Copied quelle/a.txt > kopie/neu/tief/a.txt", "Created  > kopie" }, Steps(r[1].Action, t));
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

        /// <summary>
        /// Neuer Ordner am Ziel, aber der Quellordner bleibt (eine Datei übersprungen): kein Schritt für den Ordner – seine Rücknahme scheiterte
        /// am belegten Ursprungsort –, sondern je verschobene Datei bzw. vollständig verschobener Unterordner.
        /// </summary>
        [Fact]
        public async Task MoveJob_CrossVolume_NewFolderNotEmptied_RecordsMovedEntries()
        {
            using var t = new TempTree("aitri-test-");
            var j = new UndoJournal(t.P("einst"));
            t.File("quelle/Baum/a.txt", "a");
            string b = t.File("quelle/Baum/b.txt", "b");
            t.File("quelle/Baum/sub/c.txt", "c");
            var (fs, p) = Faulty(sameVolume: false);
            fs.BeforeCall = (m, path) =>
            {
                if (m == nameof(IFileSystem.OpenRead) && string.Equals(path, b, StringComparison.OrdinalIgnoreCase))
                    throw new FsException(FsError.InUse, path, "gesperrt");
            };

            var job = await Run(new MoveJob(p, Req([t.P("quelle/Baum")], t.P("ziel"), move: true), j), new ScriptedPrompt().Error(ErrorAnswer.Skip));

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Equal(new[] { "b.txt:1" }, TempTree.Snapshot(t.P("quelle/Baum")));
            UndoAction act = Single(j);
            Assert.Equal(new[]
            {
                "Moved quelle/Baum/a.txt > ziel/Baum/a.txt",
                "Moved quelle/Baum/sub > ziel/Baum/sub",
            }, Steps(act, t));
            StampsAreTargets(act);
        }

        /// <summary>Abbruch beim Verschieben (über Laufwerke und auf demselben Laufwerk): nur das bis dahin Verschobene steht in der Aktion.</summary>
        [Fact]
        public async Task MoveJob_Cancelled_RecordsDoneStepsOnly()
        {
            using var t = new TempTree("aitri-test-");
            var prompt = new ScriptedPrompt();

            // über Laufwerke: mitten in der zweiten Datei eines neuen Ordners – der Quellordner bleibt, also je verschobene Datei
            var ja = new UndoJournal(t.P("einst-a"));
            foreach (int i in new[] { 1, 2, 3 }) t.File($"quelle/Baum/{i}.bin", TempTree.Random(1000, i));
            var (fs, p) = Faulty(sameVolume: false);
            var queue = new JobQueue(prompt, TimeSpan.FromMilliseconds(100));
            var across = new MoveJob(p, Req([t.P("quelle/Baum")], t.P("ziel"), move: true), ja);
            fs.OnWrite = n => { if (n == 2) queue.Cancel(across); };

            await Run(across, prompt, queue);

            Assert.Equal(JobState.Cancelled, across.State);
            Assert.Equal(new[] { "2.bin:1000", "3.bin:1000" }, TempTree.Snapshot(t.P("quelle/Baum")));
            Assert.Equal(new[] { "Moved quelle/Baum/1.bin > ziel/Baum/1.bin" }, Steps(Single(ja), t));

            // selbes Laufwerk: abgebrochen, bevor der dritte Eintrag verschoben wird
            var jw = new UndoJournal(t.P("einst-w"));
            string[] files = [t.File("q2/a.txt", "a"), t.File("q2/b.txt", "b"), t.File("q2/c.txt", "c")];
            var (fs2, p2) = Faulty();
            var queue2 = new JobQueue(prompt, TimeSpan.FromMilliseconds(100));
            var within = new MoveJob(p2, Req(files, t.P("z2"), move: true), jw);
            fs2.BeforeCall = (m, path) =>
            {
                if (m == nameof(IFileSystem.Stat) && string.Equals(path, files[2], StringComparison.OrdinalIgnoreCase)) queue2.Cancel(within);
            };

            await Run(within, prompt, queue2);

            Assert.Equal(JobState.Cancelled, within.State);
            Assert.Equal(new[] { "c.txt:1" }, TempTree.Snapshot(t.P("q2")));
            Assert.Equal(new[] { "Moved q2/a.txt > z2/a.txt", "Moved q2/b.txt > z2/b.txt" }, Steps(Single(jw), t));
        }

        /// <summary>Konflikt mit „Umbenennen“ (Vorschlag „x (2).txt“): Kopieren und Verschieben zeichnen den neuen Zielnamen auf.</summary>
        [Fact]
        public async Task UseName_CopyAndMove_RecordNewTargetName()
        {
            using var t = new TempTree("aitri-test-");
            var j = new UndoJournal(t.P("einst"));
            string x = t.File("quelle/x.txt", "neu");
            string y = t.File("quelle/y.txt", "neu");
            string z = t.File("quelle/z.txt", "neu");
            foreach (string n in new[] { "x.txt", "y.txt", "z.txt" }) t.File("ziel/" + n, "alt");
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Rename);

            var copy = await Run(new CopyJob(TestPlatform.Windows(), Req([x], t.P("ziel")), j), prompt);
            var within = await Run(new MoveJob(TestPlatform.Windows(), Req([y], t.P("ziel"), move: true), j), prompt);
            var across = await Run(new MoveJob(OtherVolume(), Req([z], t.P("ziel"), move: true), j), prompt);

            Assert.All(new[] { copy, within, across }, job => Assert.Equal(JobState.Done, job.State));
            Assert.Equal(3, prompt.Conflicts.Count);
            var r = j.Recent();
            Assert.Equal(3, r.Count);
            Assert.Equal(new[] { "Moved quelle/z.txt > ziel/z (2).txt" }, Steps(r[0].Action, t));
            Assert.Equal(new[] { "Moved quelle/y.txt > ziel/y (2).txt" }, Steps(r[1].Action, t));
            Assert.Equal(new[] { "Copied quelle/x.txt > ziel/x (2).txt" }, Steps(r[2].Action, t));
            // kein Ziel ersetzt: kein Hinweis im Titel
            Assert.Equal(new[] { across.Title, within.Title, copy.Title }, r.Select(a => a.Action.Title));
            Assert.All(r, a => StampsAreTargets(a.Action));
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
            // einmal-gesperrt.txt scheitert nur beim ersten Versuch, immer-gesperrt.txt immer
            var shell = Bin(calls, fails: p =>
                (p == once && onceCalls++ == 0) || p == never ? new RecycleFailure(p, FsError.InUse, "gesperrt") : null);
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
            Assert.True(File.Exists(never));
        }

        /// <summary>
        /// Nur was die Plattform wirklich in den Papierkorb gelegt hat, bekommt einen Schritt. Keinen bekommen: ein Pfad, der sich nicht lesen
        /// lässt (Zugriff verweigert – die Plattform sieht ihn nicht und meldet ihn still als erledigt), einer, der vor dem Aufruf nicht als
        /// vorhanden erkannt wurde (auch wenn er danach weg ist), und einer, der ohne Fehlschlag liegen blieb.
        /// </summary>
        [Fact]
        public async Task DeleteJob_Recycle_UnseenOrLeftInPlace_NotRecorded()
        {
            using var t = new TempTree("aitri-test-");
            var j = new UndoJournal(t.P("einst"));
            string ok = t.File("weg.txt", "w");
            string denied = t.File("verweigert.txt", "v");
            string unseen = t.File("vorher-nicht-lesbar.txt", "u");
            string left = t.File("liegen-geblieben.txt", "l");
            var calls = new List<DateTime>();
            var (fs, p) = Faulty(shell: Bin(calls, silentlyLeft: x => x == denied || x == left));
            int unseenStats = 0;
            fs.BeforeCall = (m, path) =>
            {
                if (m != nameof(IFileSystem.Stat)) return;
                if (path == denied || (path == unseen && unseenStats++ == 0))
                    throw new FsException(FsError.AccessDenied, path, "Zugriff verweigert");
            };

            var job = await Run(new DeleteJob(p, [ok, denied, unseen, left], permanent: false, j));

            Assert.Equal(JobState.Done, job.State);
            Assert.Single(calls);
            Assert.False(File.Exists(ok));
            Assert.False(File.Exists(unseen));
            Assert.True(File.Exists(denied));
            Assert.True(File.Exists(left));
            var s = Assert.Single(Single(j).Steps);
            Assert.Equal((UndoStepKind.Recycled, ok), (s.Kind, s.From));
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
