using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    public class UndoJournalTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "aitri-test-" + Guid.NewGuid().ToString("N"));

        public UndoJournalTests() => Directory.CreateDirectory(_dir);

        public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

        static UndoAction Act(string title, int steps = 1) => new(
            Guid.NewGuid(), DateTime.UtcNow, title, "Benutzer",
            Enumerable.Range(0, steps).Select(i => new UndoStep(UndoStepKind.Renamed, "a" + i, "b" + i,
                new FileStamp(10 + i, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), false))).ToList());

        string File_ => Path.Combine(_dir, "undo.jsonl");

        [Fact]
        public void Append_Recent_NewestFirst_MaxRespected()
        {
            var j = new UndoJournal(_dir);
            for (int i = 0; i < 5; i++) j.Append(Act("t" + i));
            var r = j.Recent(3);
            Assert.Equal(new[] { "t4", "t3", "t2" }, r.Select(x => x.Action.Title));
            Assert.All(r, x => Assert.False(x.Undone));
            var first = r[0].Action;
            Assert.Equal("Benutzer", first.Origin);
            Assert.Equal(UndoStepKind.Renamed, first.Steps[0].Kind);
            Assert.Equal("a0", first.Steps[0].From);
            Assert.Equal(new FileStamp(10, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), false), first.Steps[0].Stamp);
        }

        [Fact]
        public void MarkUndone_ExcludedFromLatestOpen()
        {
            var j = new UndoJournal(_dir);
            var a = Act("a"); var b = Act("b");
            j.Append(a); j.Append(b);
            Assert.Equal(b.Id, j.LatestOpen()!.Id);
            j.MarkUndone(b.Id);
            Assert.Equal(a.Id, j.LatestOpen()!.Id);
            var r = j.Recent();
            Assert.True(r[0].Undone);
            Assert.False(r[1].Undone);
            j.MarkUndone(a.Id);
            Assert.Null(j.LatestOpen());
        }

        /// <summary>
        /// Erledigte Schritte einer Aktion (nach einer Teilrücknahme): die Aktion bleibt offen und trägt sie mit; sind alle erledigt, gilt sie als
        /// zurückgenommen. Unsinnige Nummern werden ignoriert, kaputte Zeilen übersprungen.
        /// </summary>
        [Fact]
        public void MarkStepsUndone_PartialStaysOpen_AllStepsMeanUndone()
        {
            var j = new UndoJournal(_dir);
            var a = Act("a", steps: 3);
            j.Append(a);
            Assert.Empty(j.LatestOpen()!.UndoneSteps);

            j.MarkStepsUndone(a.Id, new[] { 2 });
            File.AppendAllText(File_, string.Join("\n", new[]
            {
                "{\"undoneSteps\":\"kaputt\",\"indexes\":[0]}",
                "{\"undoneSteps\":\"" + a.Id + "\",\"indexes\":\"0\"}",
                "{\"undoneSteps\":\"" + a.Id + "\",\"indexes\":[0,\"x\"]}",
                "{\"undoneSteps\":\"" + a.Id + "\",\"indexes\":[-1]}",
                "{\"undoneSteps\":\"" + a.Id + "\"}",
            }) + "\n");
            j.MarkStepsUndone(a.Id, new[] { 7 });                                         // gibt es nicht: ignoriert
            var (open, undone) = Assert.Single(j.Recent());
            Assert.False(undone);
            Assert.Equal(new[] { 2 }, open.UndoneSteps);
            Assert.Equal(a.Id, j.LatestOpen()!.Id);
            Assert.Equal(new[] { 2 }, j.LatestOpen()!.UndoneSteps);

            j.MarkStepsUndone(a.Id, new[] { 1, 0 });
            Assert.True(Assert.Single(j.Recent()).Undone);                                 // alle Schritte erledigt
            Assert.Equal(new[] { 0, 1, 2 }, j.Recent()[0].Action.UndoneSteps);
            Assert.Null(j.LatestOpen());
            Assert.DoesNotContain("UndoneSteps", File.ReadAllLines(File_)[0]);             // gehört nicht in die Aktion selbst
        }

        /// <summary>
        /// Nach einer Teilrücknahme bekommen offene Ordner-Schritte neue Stempel und Zusammenfassungen (in der Zeile „undoneSteps“, Feld
        /// „stamps“): jede Instanz liest sie, die jüngste Zeile gilt, ein fehlender Teil lässt den bisherigen stehen. Kaputte Stempel zählen
        /// nicht (die erledigten Schritte der Zeile schon). Zeilen ohne „stamps“ (Stand 2) gelten wie bisher.
        /// </summary>
        [Fact]
        public void MarkStepsUndone_Stamps_SeenByOtherInstance_NewestWins_OldLinesAsBefore()
        {
            var t = new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Utc);
            var a = new UndoAction(Guid.NewGuid(), DateTime.UtcNow, "Ablage", "Belege", new[]
            {
                new UndoStep(UndoStepKind.Created, "", "ordner", new FileStamp(0, t, true), null, new TreeStamp(3, 0, 30, t)),
                new UndoStep(UndoStepKind.Moved, "t1", "ordner\\a", new FileStamp(10, t, false)),
                new UndoStep(UndoStepKind.Moved, "t2", "ordner\\b", new FileStamp(10, t, false)),
                new UndoStep(UndoStepKind.Moved, "t3", "ordner\\c", new FileStamp(10, t, false)),
            });
            new UndoJournal(_dir).Append(a);
            var s1 = new FileStamp(0, t.AddMinutes(1), true);
            var t1 = new TreeStamp(2, 0, 20, t);
            new UndoJournal(_dir).MarkStepsUndone(a.Id, new[] { 3 }, new[] { new UndoStepStamp(0, s1, t1) });

            UndoAction open = new UndoJournal(_dir).LatestOpen()!;
            Assert.Equal(new[] { 3 }, open.UndoneSteps);
            Assert.Equal((s1, t1), (open.Steps[0].Stamp, open.Steps[0].Tree));
            Assert.Equal(a.Steps.Skip(1), open.Steps.Skip(1));                                // die anderen Schritte unverändert
            string line = File.ReadAllLines(File_)[1];
            Assert.StartsWith("{\"undoneSteps\":\"" + a.Id + "\",\"indexes\":[3],\"stamps\":[{\"index\":0,", line);

            // jüngere Zeile gilt; ohne Zusammenfassung bleibt die bisherige
            var s2 = new FileStamp(0, t.AddMinutes(2), true);
            new UndoJournal(_dir).MarkStepsUndone(a.Id, new[] { 2 }, new[] { new UndoStepStamp(0, s2, null) });
            // kaputte Stempel: die Zeile zählt für ihre Schritte, die Stempel nicht; eine Zeile wie in Stand 2 (ohne „stamps“) wie bisher
            File.AppendAllText(File_, string.Join("\n", new[]
            {
                "{\"undoneSteps\":\"" + a.Id + "\",\"indexes\":[1],\"stamps\":\"kaputt\"}",
                "{\"undoneSteps\":\"" + a.Id + "\",\"indexes\":[1],\"stamps\":[{\"index\":\"0\"}]}",
                "{\"undoneSteps\":\"" + a.Id + "\",\"indexes\":[1]}",
            }) + "\n");
            open = new UndoJournal(_dir).LatestOpen()!;
            Assert.Equal(new[] { 1, 2, 3 }, open.UndoneSteps);
            Assert.Equal((s2, t1), (open.Steps[0].Stamp, open.Steps[0].Tree));

            new UndoJournal(_dir).MarkStepsUndone(a.Id, new[] { 0 }, null);
            Assert.True(Assert.Single(new UndoJournal(_dir).Recent()).Undone);
            Assert.DoesNotContain("stamps", File.ReadAllLines(File_)[^1]);                      // nichts mehr offen: keine Stempel
        }

        [Fact]
        public void EmptyAction_NotWritten()
        {
            var j = new UndoJournal(_dir);
            j.Append(Act("leer", 0));
            Assert.Empty(j.Recent());
            Assert.Null(j.LatestOpen());
            Assert.False(File.Exists(File_));
        }

        [Fact]
        public void Survives_NewInstance()
        {
            var a = Act("a");
            new UndoJournal(_dir).Append(a);
            var r = new UndoJournal(_dir).Recent();
            Assert.Single(r);
            Assert.Equal(a.Id, r[0].Action.Id);
        }

        [Fact]
        public void RecycledUtc_RoundTrips()
        {
            var t = new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Utc);
            var a = new UndoAction(Guid.NewGuid(), DateTime.UtcNow, "x", "Job", new[] { new UndoStep(UndoStepKind.Recycled, "p", "", null, t) });
            var j = new UndoJournal(_dir);
            j.Append(a);
            var s = j.Recent()[0].Action.Steps[0];
            Assert.Equal(t, s.RecycledUtc);
            Assert.Null(s.Stamp);
        }

        [Fact]
        public void CorruptLine_Skipped_OthersRead()
        {
            var j = new UndoJournal(_dir);
            j.Append(Act("a"));
            File.AppendAllText(File_, "das ist kein json\n{\"x\":1}\n{\"undone\":\"kaputt\"}\n[1,2]\n");
            j.Append(Act("b"));
            Assert.Equal(new[] { "b", "a" }, j.Recent().Select(x => x.Action.Title));
            Assert.Contains("das ist kein json", File.ReadAllText(File_));   // nie gelöscht
        }

        [Fact]
        public void TruncatedLastLine_NextActionReadable()
        {
            var j = new UndoJournal(_dir);
            j.Append(Act("a"));
            File.AppendAllText(File_, "{\"Id\":\"abc");   // Absturz mitten im Schreiben, kein Zeilenumbruch
            j.Append(Act("b"));
            Assert.Equal(new[] { "b", "a" }, j.Recent().Select(x => x.Action.Title));
        }

        [Fact]
        public void InvalidSteps_DiscardedLikeCorruptLines()
        {
            var j = new UndoJournal(_dir);
            j.Append(Act("ok"));
            string Line(string steps) => "{\"Id\":\"" + Guid.NewGuid() + "\",\"TimeUtc\":\"2026-01-01T00:00:00Z\",\"Title\":\"bad\",\"Origin\":\"x\",\"Steps\":" + steps + "}";
            File.AppendAllText(File_, string.Join("\n", new[]
            {
                Line("null"),
                Line("[null]"),
                Line("[{\"Kind\":\"Renamed\",\"From\":\"a\",\"To\":\"\"}]"),
                Line("[{\"Kind\":\"Moved\",\"From\":null,\"To\":\"b\"}]"),
                Line("[{\"Kind\":\"Created\",\"From\":\"\",\"To\":null}]"),
                Line("[{\"Kind\":\"Recycled\",\"From\":\"\",\"To\":\"\"}]"),
            }) + "\n");
            Assert.Equal(new[] { "ok" }, j.Recent().Select(x => x.Action.Title));
            j.Append(new UndoAction(Guid.NewGuid(), DateTime.UtcNow, "c", "x", new[] { new UndoStep(UndoStepKind.Created, "", "n", null), new UndoStep(UndoStepKind.Recycled, "p", "", null) }));
            Assert.Equal(new[] { "c", "ok" }, j.Recent().Select(x => x.Action.Title));
        }

        [Fact]
        public void Compaction_KeepsLast200_Atomic()
        {
            var j = new UndoJournal(_dir);
            for (int i = 0; i < 1000; i++) j.Append(Act("t" + i));
            Assert.Equal(1000, j.Recent(5000).Count);
            j.Append(Act("t1000"));
            var r = j.Recent(5000);
            Assert.Equal(201, r.Count);
            Assert.Equal("t1000", r[0].Action.Title);
            Assert.Equal("t800", r[^1].Action.Title);
            Assert.False(File.Exists(File_ + ".tmp"));
            Assert.Equal(201, File.ReadAllLines(File_).Length);
        }

        [Fact]
        public async Task TwoWriters_Parallel_NoLostOrBrokenLines()
        {
            var j1 = new UndoJournal(_dir);
            var j2 = new UndoJournal(_dir);
            var t1 = Task.Run(() => { for (int i = 0; i < 500; i++) j1.Append(Act("x" + i)); }, TestContext.Current.CancellationToken);
            var t2 = Task.Run(() => { for (int i = 0; i < 500; i++) j2.Append(Act("y" + i)); }, TestContext.Current.CancellationToken);
            await Task.WhenAll(t1, t2);
            var r = new UndoJournal(_dir).Recent(5000);
            Assert.Equal(1000, r.Count);
            Assert.Equal(1000, r.Select(x => x.Action.Id).Distinct().Count());
            Assert.Equal(1000, File.ReadAllLines(File_).Length);
        }

        [Fact]
        public void FileLock_Timeout_Throws()
        {
            string p = Path.Combine(_dir, "daten.json");
            using (FileLock.Acquire(p, TimeSpan.FromSeconds(1)))
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                Assert.Throws<IOException>(() => FileLock.Acquire(p, TimeSpan.FromMilliseconds(150)));
                Assert.True(sw.ElapsedMilliseconds >= 100);
            }
            using (FileLock.Acquire(p, TimeSpan.FromSeconds(1))) { }   // nach Freigabe wieder erhältlich
        }

        /// <summary>
        /// Die Baum-Zusammenfassung eines Ordners (R39) wird mitgeschrieben und gelesen; bei Schritten ohne sie (Dateien) steht sie gar nicht
        /// in der Zeile. Zeilen von 0.2.0 ohne das Feld bleiben lesbar (Tree = null).
        /// </summary>
        [Fact]
        public void Tree_RoundTrips_OmittedWhenNull_OldLineReadable()
        {
            var t = new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Utc);
            var tree = new TreeStamp(3, 2, 6, t);
            var j = new UndoJournal(_dir);
            j.Append(new UndoAction(Guid.NewGuid(), DateTime.UtcNow, "Ordner", "user", new[]
            {
                new UndoStep(UndoStepKind.Copied, "q", "z", new FileStamp(0, t, true), null, tree),
                new UndoStep(UndoStepKind.Copied, "q.txt", "z.txt", new FileStamp(1, t, false)),
            }));
            var steps = j.Recent()[0].Action.Steps;
            Assert.Equal(tree, steps[0].Tree);
            Assert.Null(steps[1].Tree);
            string line = File.ReadAllLines(File_).Single();
            Assert.Equal(1, line.Split("\"Tree\"").Length - 1);                  // nur beim Ordner

            // so schrieb 0.2.0 einen kopierten Ordner (ohne „Tree“)
            var id = Guid.NewGuid();
            File.AppendAllText(File_, "{\"Id\":\"" + id + "\",\"TimeUtc\":\"2026-12-01T10:00:00Z\",\"Title\":\"Kopieren nach z\",\"Origin\":\"user\","
                + "\"Steps\":[{\"Kind\":\"Copied\",\"From\":\"q\",\"To\":\"z\",\"Stamp\":{\"Size\":0,\"ModifiedUtc\":\"2026-12-01T10:00:00Z\",\"IsDir\":true},"
                + "\"RecycledUtc\":null}]}\n");
            UndoAction old = new UndoJournal(_dir).Recent()[0].Action;
            Assert.Equal(id, old.Id);
            Assert.Null(Assert.Single(old.Steps).Tree);
        }

        [Fact]
        public void TreeStamp_Matches_CountsSizeAndTime()
        {
            var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var s = new TreeStamp(3, 2, 6, t);
            Assert.True(s.Matches(new TreeStamp(3, 2, 6, t.AddSeconds(2))));
            Assert.False(s.Matches(new TreeStamp(3, 2, 6, t.AddSeconds(3))));
            Assert.False(s.Matches(new TreeStamp(4, 2, 6, t)));
            Assert.False(s.Matches(new TreeStamp(3, 3, 6, t)));
            Assert.False(s.Matches(new TreeStamp(3, 2, 7, t)));
            Assert.Equal(5, s.Entries);
        }

        [Fact]
        public void FileStamp_Matches_SizeTimeAndKind()
        {
            var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var s = new FileStamp(5, t, false);
            Assert.True(s.Matches(new FileStamp(5, t.AddSeconds(2), false)));
            Assert.True(s.Matches(new FileStamp(5, t.AddSeconds(-2), false)));
            Assert.False(s.Matches(new FileStamp(5, t.AddSeconds(3), false)));
            Assert.False(s.Matches(new FileStamp(6, t, false)));
            Assert.False(s.Matches(new FileStamp(5, t, true)));
            var e = new FileEntry { Name = "a", Kind = EntryKind.Directory, Size = 7, ModifiedUtc = t };
            Assert.Equal(new FileStamp(7, t, true), FileStamp.From(e));
        }
    }
}
