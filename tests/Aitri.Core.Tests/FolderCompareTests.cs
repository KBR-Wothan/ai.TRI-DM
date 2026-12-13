using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using static Aitri.Core.Tests.CompareKit;

namespace Aitri.Core.Tests
{
    /// <summary>Task 11: der Vergleichskern – Zustände, Toleranz, Ausschlüsse, laufende Zeilen, hängende Seite (Review Focus 2).</summary>
    [Collection(LanguageCollection.Name)]   // prüft Hinweise (L.T/L.F): nicht parallel zu Tests, die die Sprache umstellen
    public class FolderCompareTests
    {
        public FolderCompareTests() => Aitri.L.Init("de");

        static MemSide L(bool caseSensitive = false) => new(@"L", caseSensitive);
        static MemSide R(bool caseSensitive = false) => new(@"R", caseSensitive);
        static readonly DateTime T0 = MemSide.T0;

        [Fact]
        public async Task State_Equal()
        {
            var rows = await Run(L().File(P("A", "x.pdf"), "abc"), R().File(P("A", "x.pdf"), "abc"));
            CompareRow row = Assert.Single(rows);
            Assert.Equal(CompareState.Equal, row.State);
            Assert.Equal(P("A", "x.pdf"), row.Left);
            Assert.Equal(P("A", "x.pdf"), row.Right);
            Assert.NotNull(row.LeftEntry);
            Assert.NotNull(row.RightEntry);
            Assert.False(row.IsFolder);
        }

        [Fact]
        public async Task State_LeftNewer_RightNewer()
        {
            var rows = await Run(
                L().File("a.txt", "1", T0.AddMinutes(5)).File("b.txt", "1", T0),
                R().File("a.txt", "1", T0).File("b.txt", "22", T0.AddHours(3)));
            Assert.Equal(new[] { "LeftNewer a.txt > a.txt", "RightNewer b.txt > b.txt" }, Short(rows));
        }

        [Fact]
        public async Task State_Different_SameDateOtherSize()
        {
            var rows = await Run(L().File("a.txt", "1"), R().File("a.txt", "22"));
            Assert.Equal(new[] { "Different a.txt > a.txt" }, Short(rows));
        }

        [Fact]
        public async Task State_LeftOnly_RightOnly()
        {
            var rows = await Run(L().File("a.txt", "1").File("same.txt", "x"), R().File("b.txt", "22").File("same.txt", "x"));
            Assert.Equal(new[] { "Equal same.txt > same.txt", "LeftOnly a.txt > -", "RightOnly - > b.txt" }, Short(rows));
        }

        [Fact]
        public async Task State_TypeMismatch()
        {
            var rows = await Run(L().File("Akte", "1"), R().File(P("Akte", "x.txt"), "1"));
            CompareRow tm = Assert.Single(rows, r => r.State == CompareState.TypeMismatch);
            Assert.Equal("Akte", tm.Left);
            Assert.Equal("Akte", tm.Right);
            Assert.False(tm.LeftEntry!.IsDir);
            Assert.True(tm.RightEntry!.IsDir);
        }

        /// <summary>
        /// Ein Ordner der rechten Seite lässt sich nicht lesen: eine Zeile Unreadable mit Seite und Grund; was links darin liegt, wird nicht als
        /// „nur links“ behauptet (darüber weiß der Vergleich nichts). Der Rest wird verglichen.
        /// </summary>
        [Fact]
        public async Task State_Unreadable_SideAndReason()
        {
            MemSide right = R().File(P("Briefe", "b.txt"), "1").File("a.txt", "1");
            right.FailDir("Briefe");
            var rows = await Run(L().File(P("Briefe", "b.txt"), "1").File(P("Briefe", "c.txt"), "2").File("a.txt", "1"), right);

            CompareRow u = Assert.Single(rows, r => r.State == CompareState.Unreadable);
            Assert.Equal("Briefe", u.Right);
            Assert.True(u.IsFolder);
            Assert.Contains("Rechts", u.Note);
            Assert.Contains("Zugriff verweigert", u.Note);
            Assert.Contains(rows, r => r.State == CompareState.Equal && r.Left == "a.txt");
            Assert.DoesNotContain(All(rows), r => r.State is CompareState.LeftOnly or CompareState.RightOnly or CompareState.Moved);
        }

        /// <summary>Die linke Seite selbst lässt sich nicht lesen: gemeldet, rechts wird nichts als „nur rechts“ behauptet.</summary>
        [Fact]
        public async Task State_Unreadable_Root_NothingClaimed()
        {
            MemSide left = L().File("a.txt", "1");
            left.FailDir("");
            var rows = await Run(left, R().File("a.txt", "1").File(P("B", "b.txt"), "2"));
            CompareRow u = Assert.Single(rows);
            Assert.Equal(CompareState.Unreadable, u.State);
            Assert.Equal("", u.Left);
            Assert.Contains("Links", u.Note);
        }

        [Fact]
        public async Task Tolerance_2s_Equal_3sNewer()
        {
            var o = Opts();
            FileEntry F(DateTime t, long size = 5) => new() { Name = "x", Kind = EntryKind.File, Size = size, ModifiedUtc = t };
            Assert.Equal(CompareState.Equal, FolderCompare.Classify(F(T0), F(T0.AddSeconds(2)), o));
            Assert.Equal(CompareState.Equal, FolderCompare.Classify(F(T0.AddSeconds(2)), F(T0), o));
            Assert.Equal(CompareState.RightNewer, FolderCompare.Classify(F(T0), F(T0.AddSeconds(3)), o));
            Assert.Equal(CompareState.LeftNewer, FolderCompare.Classify(F(T0.AddSeconds(3)), F(T0), o));
            Assert.Equal(CompareState.Different, FolderCompare.Classify(F(T0), F(T0.AddSeconds(1), 6), o));
            Assert.Equal(CompareState.TypeMismatch, FolderCompare.Classify(F(T0), new FileEntry { Name = "x", Kind = EntryKind.Directory }, o));

            var rows = await Run(L().File("a.txt", "1", T0).File("b.txt", "1", T0), R().File("a.txt", "1", T0.AddSeconds(2)).File("b.txt", "1", T0.AddSeconds(3)));
            Assert.Equal(new[] { "Equal a.txt > a.txt", "RightNewer b.txt > b.txt" }, Short(rows));
        }

        [Fact]
        public async Task HourOffset_IgnoredOnlyWhenOn()
        {
            MemSide Left() => L().File("a.txt", "1", T0.AddHours(1).AddSeconds(1)).File("b.txt", "1", T0.AddHours(1).AddSeconds(5));
            MemSide Right() => R().File("a.txt", "1", T0).File("b.txt", "1", T0);
            Assert.Equal(new[] { "LeftNewer a.txt > a.txt", "LeftNewer b.txt > b.txt" }, Short(await Run(Left(), Right(), Opts(hour: false))));
            Assert.Equal(new[] { "Equal a.txt > a.txt", "LeftNewer b.txt > b.txt" }, Short(await Run(Left(), Right(), Opts(hour: true))));
        }

        [Fact]
        public async Task Content_SameSizeDate_DifferentBytes_Different()
        {
            MemSide Left() => L().File("a.txt", "abc").File("b.txt", "abc");
            MemSide Right() => R().File("a.txt", "abd").File("b.txt", "abc");
            Assert.Equal(new[] { "Equal a.txt > a.txt", "Equal b.txt > b.txt" }, Short(await Run(Left(), Right(), Opts(content: false))));
            Assert.Equal(new[] { "Different a.txt > a.txt", "Equal b.txt > b.txt" }, Short(await Run(Left(), Right(), Opts(content: true))));
        }

        /// <summary>Inhalt vergleichen, eine Datei lässt sich nicht lesen: Unreadable mit Seite und Grund – nie „gleich“.</summary>
        [Fact]
        public async Task Content_ReadFails_Unreadable()
        {
            MemSide right = R().File("a.txt", "abc");
            right.FailRead("a.txt");
            var rows = await Run(L().File("a.txt", "abc"), right, Opts(content: true));
            CompareRow u = Assert.Single(rows);
            Assert.Equal(CompareState.Unreadable, u.State);
            Assert.Equal("a.txt", u.Left);
            Assert.Equal("a.txt", u.Right);
            Assert.Contains("Rechts", u.Note);
            Assert.Contains("Wird verwendet", u.Note);
        }

        [Fact]
        public async Task CaseOnly_IsMoved_BothPaths()
        {
            var rows = await Run(L().File("Rechnung.pdf", "abc"), R(caseSensitive: true).File("rechnung.PDF", "abc"));
            CompareRow m = Assert.Single(rows);
            Assert.Equal(CompareState.Moved, m.State);
            Assert.Equal("Rechnung.pdf", m.Left);
            Assert.Equal("rechnung.PDF", m.Right);

            // ein Ordner nur in anderer Schreibweise: eine Zeile für den Ordner, sein Inhalt wird normal verglichen
            rows = await Run(L().File(P("Akten", "a.txt"), "1"), R().File(P("AKTEN", "a.txt"), "1"));
            Assert.Equal(new[] { "Equal " + P("Akten", "a.txt") + " > " + P("AKTEN", "a.txt"), "Moved Akten > AKTEN" }, Short(rows));
            Assert.True(rows.Single(r => r.State == CompareState.Moved).IsFolder);
        }

        [Fact]
        public async Task Excludes_ThumbsDesktopIniTilde()
        {
            var o = CompareOptions.From(new CompareSettings());
            var rows = await Run(
                L().File("Thumbs.db", "1").File(P("A", "desktop.ini"), "1").File(P("A", "~$Brief.docx"), "1").File("x.txt", "1"),
                R().File("x.txt", "1").File(P("A", "THUMBS.DB"), "22"), o);
            Assert.Equal(new[] { "Equal x.txt > x.txt" }, Short(rows));

            // auch Ordner: ein ausgeschlossener Ordner wird nicht betreten und nicht gezeigt
            rows = await Run(L().File(P("tmp", "a.txt"), "1").File("x.txt", "1"), R().File("x.txt", "1"), Opts(excludes: "tmp"));
            Assert.Equal(new[] { "Equal x.txt > x.txt" }, Short(rows));
        }

        [Fact]
        public async Task NonRecursive_OnlyTopLevel()
        {
            var left = L().File("a.txt", "1").File(P("A", "x.txt"), "1").File(P("Nur", "y.txt"), "1");
            var right = R().File("a.txt", "1").File(P("A", "x.txt"), "22");
            var listed = new ConcurrentBag<string>();
            left.Listing = d => listed.Add(d);
            var rows = await Run(left, right, Opts(recursive: false));
            Assert.Equal(new[] { "Equal a.txt > a.txt", "LeftOnly Nur > -" }, Short(rows));
            Assert.Equal(new[] { "" }, listed.ToArray());
            Assert.True(rows.Single(r => r.Left == "Nur").IsFolder);
        }

        /// <summary>Endgültige Zeilen kommen laufend: die Zeilen des Hauptordners sind da, während ein Unterordner noch gelesen wird.</summary>
        [Fact]
        public async Task Rows_Streamed_BeforeEnd()
        {
            var gate = new ManualResetEventSlim(false);
            var right = R().File("a.txt", "1").File(P("Z", "z.txt"), "1");
            right.Listing = d => { if (d == "Z") gate.Wait(); };
            var seen = new ConcurrentQueue<CompareRow>();
            try
            {
                Task<IReadOnlyList<CompareRow>> run = FolderCompare.RunAsync(L().File("a.txt", "1").File(P("Z", "z.txt"), "1"), right, Opts(),
                    rows => { foreach (CompareRow r in rows) seen.Enqueue(r); }, null, Ct, HeldClock());
                await Until(() => seen.Any(r => r.Left == "a.txt"), "Zeile a.txt kommt vor dem Ende");
                Assert.False(run.IsCompleted);
                gate.Set();
                var all = await run.WaitAsync(Wait, Ct);
                Assert.Equal(new[] { "Equal " + P("Z", "z.txt") + " > " + P("Z", "z.txt"), "Equal a.txt > a.txt" }, Short(all));
                Assert.Equal(Short(all), Short(seen));
            }
            finally
            {
                gate.Set();
            }
        }

        /// <summary>
        /// Review Focus 2: eine Seite hängt (Netzlaufwerk, nicht abbrechbar). Abbrechen wirkt sofort, die schon gelieferten Zeilen bleiben beim
        /// Aufrufer; der Vergleich wartet nicht auf den hängenden Thread.
        /// </summary>
        [Fact]
        public async Task Compare_HangingSide_CancelKeepsRows()
        {
            var hang = new ManualResetEventSlim(false);
            var entered = new ManualResetEventSlim(false);
            var right = R().File("a.txt", "1").File("b.txt", "2").File(P("Netz", "c.txt"), "3");
            right.Listing = d =>
            {
                if (d != "Netz") return;
                entered.Set();
                hang.Wait();   // nicht abbrechbar
            };
            var seen = new ConcurrentQueue<CompareRow>();
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                Task run = FolderCompare.RunAsync(L().File("a.txt", "1").File("b.txt", "22").File(P("Netz", "c.txt"), "3"), right, Opts(),
                    rows => { foreach (CompareRow r in rows) seen.Enqueue(r); }, null, cts.Token, HeldClock());
                await Until(() => entered.IsSet && seen.Count == 2, "Zeilen da, Ordner hängt");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Wait, Ct));
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), "Abbruch dauerte " + sw.Elapsed);
                Assert.Equal(new[] { "Different b.txt > b.txt", "Equal a.txt > a.txt" }, Short(seen));
            }
            finally
            {
                hang.Set();
            }
        }

        /// <summary>
        /// Review Focus 2: antwortet eine Seite 10 s lang nicht, gilt sie als nicht erreichbar – eine Zeile Unreadable mit Seite, der Vergleich
        /// endet unvollständig, Gefundenes bleibt, und über den ungelesenen Teil wird nichts behauptet (kein „nur links“).
        /// </summary>
        [Fact]
        public async Task Compare_HangingSide_After10s_UnreadableNothingClaimed()
        {
            var hang = new ManualResetEventSlim(false);
            var entered = new ManualResetEventSlim(false);
            var right = R().File("a.txt", "1").File(P("Netz", "c.txt"), "3");
            right.Listing = d =>
            {
                if (d != "Netz") return;
                entered.Set();
                hang.Wait();
            };
            FakeClock clock = HeldClock();
            try
            {
                Task<IReadOnlyList<CompareRow>> run = FolderCompare.RunAsync(
                    L().File("a.txt", "1").File(P("Netz", "c.txt"), "3").File(P("Netz", "d.txt"), "4"), right, Opts(), null, null, Ct, clock);
                await Until(() => entered.IsSet && clock.Waiting(FolderCompare.SideTimeout) >= 1, "rechte Seite hängt, Wächter wartet");
                clock.Advance(FolderCompare.SideTimeout);
                var rows = await run.WaitAsync(Wait, Ct);

                Assert.Contains(rows, r => r.State == CompareState.Equal && r.Left == "a.txt");
                CompareRow u = Assert.Single(rows, r => r.State == CompareState.Unreadable);
                Assert.Equal("Netz", u.Right);
                Assert.Contains("Rechts", u.Note);
                Assert.DoesNotContain(All(rows), r => r.State is CompareState.LeftOnly or CompareState.RightOnly or CompareState.Moved);
            }
            finally
            {
                hang.Set();
            }
        }

        /// <summary>
        /// Fix-Runde 1: eine einzelne Datei, deren Lesen 10 s nicht weiterkommt (Cloud-Platzhalter, der erst lädt), wird nur selbst Unreadable
        /// (mit Grund) – die Seite gilt deshalb nicht als nicht erreichbar, die nächste Datei wird normal verglichen.
        /// </summary>
        [Fact]
        public async Task Hash_OneSlowFile_OnlyThatFileUnreadable()
        {
            var hang = new ManualResetEventSlim(false);
            var entered = new ManualResetEventSlim(false);
            MemSide left = L().File("a.txt", "abc").File("b.txt", "xyz");
            left.Opening = rel => { if (rel == "a.txt") { entered.Set(); hang.Wait(); } };
            FakeClock clock = HeldClock();
            try
            {
                Task<IReadOnlyList<CompareRow>> run = FolderCompare.RunAsync(left, R().File("a.txt", "abc").File("b.txt", "xyz"), Opts(content: true),
                    null, null, Ct, clock);
                await Until(() => entered.IsSet && clock.Waiting(FolderCompare.SideTimeout) >= 1, "Lesen von a.txt hängt");
                clock.Advance(FolderCompare.SideTimeout);
                var rows = await run.WaitAsync(Wait, Ct);
                CompareRow a = Assert.Single(rows, r => r.Left == "a.txt");
                Assert.Equal(CompareState.Unreadable, a.State);
                Assert.Equal(Aitri.L.F("Links: keine Antwort beim Lesen seit {0} s", 10), a.Note);
                Assert.Equal(CompareState.Equal, Assert.Single(rows, r => r.Left == "b.txt").State);
            }
            finally
            {
                hang.Set();
            }
        }

        /// <summary>
        /// Fix-Runde 1: ist die andere Seite nicht ganz gelesen (ein Ordner dort nicht lesbar), tragen „nur links“-Zeilen einen Hinweis – die Datei
        /// kann im ungelesenen Teil an anderer Stelle liegen.
        /// </summary>
        [Fact]
        public async Task OnlyRows_OtherSideIncomplete_Noted()
        {
            MemSide right = R().File("a.txt", "1").File(P("Briefe", "b.txt"), "1");
            right.FailDir("Briefe");
            var rows = await Run(L().File("a.txt", "1").File("nur.txt", "22").File(P("Briefe", "b.txt"), "1"), right);
            CompareRow only = Assert.Single(rows, r => r.State == CompareState.LeftOnly);
            Assert.Equal("nur.txt", only.Left);
            Assert.Equal(Aitri.L.T("Die rechte Seite wurde nicht ganz gelesen – die Datei kann dort an anderer Stelle liegen"), only.Note);

            // beide Seiten ganz gelesen: kein Hinweis
            rows = await Run(L().File("nur.txt", "22"), R().File("a.txt", "1"));
            Assert.Null(Assert.Single(rows, r => r.State == CompareState.LeftOnly).Note);
        }

        /// <summary>Verknüpfungen (Links, Junctions) werden nicht betreten – nie still: der Ordner wird als nicht verglichen gemeldet.</summary>
        [Fact]
        public async Task Link_NotEntered_Reported()
        {
            var listed = new ConcurrentBag<string>();
            var left = L().File(P("Link", "a.txt"), "1").Dir("Link", link: true);
            left.Listing = d => listed.Add(d);
            var rows = await Run(left, R().File(P("Link", "a.txt"), "1"));
            Assert.DoesNotContain("Link", listed);
            CompareRow u = Assert.Single(rows);
            Assert.Equal(CompareState.Unreadable, u.State);
            Assert.Equal("Link", u.Left);
            Assert.DoesNotContain(All(rows), r => r.State is CompareState.RightOnly);
        }

        /// <summary>FsCompareSide liest über das Dateisystem: Pfade relativ zum Ordner der Seite.</summary>
        [Fact]
        public async Task FsCompareSide_ComparesFolders()
        {
            string root = P("C:", "Daten");
            var fs = new FakeFileSystem()
                .AddDir(root, FakeFileSystem.File("a.txt", 3), FakeFileSystem.Dir("Sub"))
                .AddDir(P("C:", "Daten", "Sub"), FakeFileSystem.File("b.txt", 4));
            var fs2 = new FakeFileSystem()
                .AddDir(P("D:", "Kopie"), FakeFileSystem.File("a.txt", 3), FakeFileSystem.Dir("Sub"))
                .AddDir(P("D:", "Kopie", "Sub"), FakeFileSystem.File("b.txt", 5));
            var side = new FsCompareSide(fs, root);
            Assert.Equal(root, side.Root);
            Assert.Same(fs.NameComparer, side.Names);
            var rows = await Run(side, new FsCompareSide(fs2, P("D:", "Kopie")));
            Assert.Equal(new[] { "Different " + P("Sub", "b.txt") + " > " + P("Sub", "b.txt"), "Equal a.txt > a.txt" }, Short(rows));
        }

        /// <summary>Leistung (Konzept 5.8): 100.000 Dateien je Seite ohne Inhalt deutlich unter 10 s (der Selbsttest misst echt, Task 15).</summary>
        [Fact]
        public async Task Compare_100kPerSide_Fast()
        {
            MemSide left = L(), right = R();
            for (int d = 0; d < 1000; d++)
                for (int f = 0; f < 100; f++)
                {
                    string rel = P("Ordner" + d, "Datei" + f + ".pdf");
                    left.File(rel, "x");
                    right.File(rel, f == 0 ? "yy" : "x");
                }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var rows = await FolderCompare.RunAsync(left, right, Opts(), null, null, Ct, HeldClock()).WaitAsync(TimeSpan.FromSeconds(60), Ct);
            sw.Stop();
            Assert.Equal(100_000, rows.Count);
            Assert.Equal(1000, rows.Count(r => r.State == CompareState.Different));
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), "Vergleich dauerte " + sw.Elapsed);
        }
    }
}
