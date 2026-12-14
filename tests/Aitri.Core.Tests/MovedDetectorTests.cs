using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using static Aitri.Core.Tests.CompareKit;

namespace Aitri.Core.Tests
{
    /// <summary>Task 11: verschobene und umbenannte Dateien (gleiche Größe > 0, SHA-256), Paarung nach Namensähnlichkeit, Duplikate.</summary>
    [Collection(LanguageCollection.Name)]   // prüft Hinweise (L.F): nicht parallel zu Tests, die die Sprache umstellen
    public class MovedDetectorTests
    {
        public MovedDetectorTests() => L.Init("de");

        static MemSide Ls() => new(@"L");
        static MemSide Rs() => new(@"R");

        [Fact]
        public async Task Moved_SameContentOtherPath()
        {
            var rows = await Run(Ls().File(P("Alt", "Rechnung.pdf"), "abc"), Rs().File(P("Neu", "Beleg.pdf"), "abc", MemSide.T0.AddDays(1)));
            CompareRow m = Assert.Single(rows);
            Assert.Equal(CompareState.Moved, m.State);
            Assert.Equal(P("Alt", "Rechnung.pdf"), m.Left);
            Assert.Equal(P("Neu", "Beleg.pdf"), m.Right);
            Assert.NotNull(m.LeftEntry);
            Assert.NotNull(m.RightEntry);
        }

        /// <summary>Nur Dateien, deren Größe auf beiden Seiten unter den Einseitigen vorkommt, werden gelesen (gehasht) – sonst keine.</summary>
        [Fact]
        public async Task Moved_OnlySameSizeHashed()
        {
            MemSide left = Ls().File("a1.txt", "abc").File("a2.txt", "abcde").File("gleich.txt", "xyz");
            MemSide right = Rs().File("b1.txt", "abd").File("b2.txt", "abcd").File("gleich.txt", "xyz");
            var rows = await Run(left, right);
            Assert.Equal(new[] { "a1.txt" }, left.Opened.ToArray());
            Assert.Equal(new[] { "b1.txt" }, right.Opened.ToArray());
            Assert.Equal(new[] { "Equal gleich.txt > gleich.txt", "LeftOnly a1.txt > -", "LeftOnly a2.txt > -", "RightOnly - > b1.txt", "RightOnly - > b2.txt" },
                Short(rows));

            // ohne „Verschobene erkennen“ wird nichts gelesen
            left = Ls().File("a1.txt", "abc");
            right = Rs().File("b1.txt", "abc");
            Assert.Equal(new[] { "LeftOnly a1.txt > -", "RightOnly - > b1.txt" }, Short(await Run(left, right, Opts(moved: false))));
            Assert.Empty(left.Opened);
            Assert.Empty(right.Opened);
        }

        /// <summary>
        /// Gleicher Inhalt mehrfach: gepaart wird nach dem Namen (gleicher Name zuerst), der überzählige Zwilling bleibt „nur rechts“ mit dem
        /// Hinweis „Duplikat von …“ (der gepaarte Zwilling derselben Seite).
        /// </summary>
        [Fact]
        public async Task Moved_Duplicates_PairedByName_ExtraStaysWithNote()
        {
            var rows = await Run(Ls().File(P("Alt", "Rechnung.pdf"), "abc"),
                Rs().File(P("Neu", "Kopie.pdf"), "abc").File(P("Neu", "Rechnung.pdf"), "abc"));
            CompareRow m = Assert.Single(All(rows), r => r.State == CompareState.Moved);
            Assert.Equal(P("Alt", "Rechnung.pdf"), m.Left);
            Assert.Equal(P("Neu", "Rechnung.pdf"), m.Right);
            CompareRow extra = Assert.Single(All(rows), r => r.State == CompareState.RightOnly && !r.IsFolder);
            Assert.Equal(P("Neu", "Kopie.pdf"), extra.Right);
            Assert.Equal(L.F("Duplikat von {0}", P("Neu", "Rechnung.pdf")), extra.Note);
        }

        /// <summary>Mehrere Dateien gleichen Inhalts: gierig nach Namensähnlichkeit, jede Datei höchstens einmal.</summary>
        [Fact]
        public async Task Moved_SameContentSeveral_PairedBySimilarity()
        {
            var rows = await Run(Ls().File(P("A", "Angebot.pdf"), "abc").File(P("B", "Bericht.pdf"), "abc"),
                Rs().File(P("X", "Bericht-2.pdf"), "abc").File(P("Y", "Angebot-2.pdf"), "abc"));
            Assert.Equal(new[] { "Moved " + P("A", "Angebot.pdf") + " > " + P("Y", "Angebot-2.pdf"), "Moved " + P("B", "Bericht.pdf") + " > " + P("X", "Bericht-2.pdf") },
                Short(All(rows).Where(r => r.State == CompareState.Moved)));
        }

        [Fact]
        public async Task Moved_ZeroByte_NeverPaired()
        {
            MemSide left = Ls().File(P("Alt", "leer.txt"), "");
            MemSide right = Rs().File(P("Neu", "leer.txt"), "");
            var rows = await Run(left, right);
            Assert.DoesNotContain(All(rows), r => r.State == CompareState.Moved);
            Assert.Contains(All(rows), r => r.State == CompareState.LeftOnly && r.Left == P("Alt", "leer.txt"));
            Assert.Contains(All(rows), r => r.State == CompareState.RightOnly && r.Right == P("Neu", "leer.txt"));
            Assert.Empty(left.Opened);
            Assert.Empty(right.Opened);
        }

        /// <summary>Lässt sich ein Kandidat nicht lesen, steht er als Unreadable mit Seite und Grund da – nie still als „nur links“.</summary>
        [Fact]
        public async Task Moved_HashFails_Unreadable()
        {
            MemSide left = Ls().File("a.txt", "abc");
            left.FailRead("a.txt");
            var rows = await Run(left, Rs().File("b.txt", "abc"));
            CompareRow u = Assert.Single(rows, r => r.State == CompareState.Unreadable);
            Assert.Equal("a.txt", u.Left);
            Assert.Contains("Links", u.Note);
            Assert.Contains("Wird verwendet", u.Note);
            Assert.Contains(rows, r => r.State == CompareState.RightOnly && r.Right == "b.txt");
        }

        /// <summary>
        /// Review Focus 2 beim Lesen der Kandidaten: hängt das Lesen einer Datei 10 s ohne Fortschritt, wird die Seite aufgegeben – die Datei
        /// steht als Unreadable „nicht erreichbar“ da, der Vergleich endet.
        /// </summary>
        [Fact]
        public async Task Moved_HashHangs_After10s_Unreadable()
        {
            var hang = new System.Threading.ManualResetEventSlim(false);
            var entered = new System.Threading.ManualResetEventSlim(false);
            MemSide left = Ls().File("a.txt", "abc");
            left.Opening = _ => { entered.Set(); hang.Wait(); };
            FakeClock clock = HeldClock();
            try
            {
                Task<System.Collections.Generic.IReadOnlyList<CompareRow>> run =
                    FolderCompare.RunAsync(left, Rs().File("b.txt", "abc"), Opts(), null, null, Ct, clock);
                // Ursache des Wacklers: zwei Dateien werden zugleich gelesen (a.txt hängt, b.txt endet sofort). Der Wächter von b.txt hält
                // kurz selbst eine 10-s-Wartezeit, und der Lesethread von a.txt setzt „entered“, bevor sein Wächter die seine angemeldet hat:
                // ein einmaliges Vorstellen der Uhr konnte also zwischen „Wächter berechnet die Restzeit“ und „Wächter meldet die Wartezeit an“
                // fallen, und die Uhr stand danach für immer still. Die Zeit läuft hier deshalb weiter, bis der Vergleich zu Ende ist.
                await Until(() => entered.IsSet, "Lesen hängt");
                await Until(() => { clock.Advance(FolderCompare.SideTimeout); return run.IsCompleted; }, "Vergleich endet nach dem Ablauf der Zeitgrenze");
                var rows = await run.WaitAsync(Wait, Ct);
                CompareRow u = Assert.Single(rows, r => r.State == CompareState.Unreadable);
                Assert.Equal("a.txt", u.Left);
                Assert.Equal(L.F("Links: keine Antwort beim Lesen seit {0} s", 10), u.Note);
                Assert.Contains(rows, r => r.State == CompareState.RightOnly && r.Right == "b.txt");
            }
            finally
            {
                hang.Set();
            }
        }

        /// <summary>
        /// Fix-Runde 1 (I1): sehr viele ungepaarte Dateien gleichen Inhalts (Kopien, Vorlagen) – 50.000 je Seite, einmal mit gleichem Namen, einmal
        /// mit lauter verschiedenen Namen. Keine quadratische Paarliste, kein Überlauf; jede Datei höchstens einmal gepaart, Überzählige mit Verweis.
        /// </summary>
        [Fact]
        public void Moved_50kIdenticalPerSide_NoOverflow_Fast()
        {
            FileEntry E(string name) => new() { Name = name, Kind = EntryKind.File, Size = 100 };
            CompareFile F(string rel, bool left, string hash) => new(rel, E(rel.Split(FsPath.Separator)[^1]), left) { Hash = hash };
            var left = new System.Collections.Generic.List<CompareFile>();
            var right = new System.Collections.Generic.List<CompareFile>();
            for (int i = 0; i < 50_000; i++)
            {
                left.Add(F(P("A" + i.ToString("D5"), "Vorlage.docx"), true, "H1"));
                if (i < 49_000) right.Add(F(P("B" + i.ToString("D5"), "Vorlage.docx"), false, "H1"));
                left.Add(F(P("Links", "L" + i.ToString("D5") + ".pdf"), true, "H2"));
                right.Add(F(P("Rechts", "R" + i.ToString("D5") + ".pdf"), false, "H2"));
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            MovedDetector.Pair(left, right);
            sw.Stop();

            Assert.Equal(99_000, left.Count(f => f.Partner != null));
            Assert.Equal(99_000, right.Count(f => f.Partner != null));
            Assert.All(left.Where(f => f.Partner != null), f => Assert.Same(f, f.Partner!.Partner));
            Assert.All(left.Where(f => f.Partner != null), f => Assert.Equal(f.Hash, f.Partner!.Hash));
            Assert.All(left.Where(f => f.Hash == "H1" && f.Partner != null), f => Assert.Equal("Vorlage.docx", f.Partner!.Entry.Name));
            var extra = left.Where(f => f.Partner == null).ToList();
            Assert.Equal(1_000, extra.Count);
            Assert.All(extra, f => Assert.NotNull(f.DuplicateOf));
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), "Paarung dauerte " + sw.Elapsed);
        }

        [Fact]
        public void NameSimilarity_Score()
        {
            Assert.Equal(1.0, NameSimilarity.Score(P("A", "x.pdf"), P("A", "x.pdf")), 6);
            // gleicher Name, kein gemeinsamer Ordner: 0,7
            Assert.Equal(0.7, NameSimilarity.Score(P("A", "Rechnung.pdf"), P("B", "rechnung.PDF")), 6);
            // beide im Hauptordner: Ordner gleich (0,3), Namen ganz verschieden
            Assert.Equal(0.3, NameSimilarity.Score("a.pdf", "b.pdf"), 6);
            // ein Zeichen von vier anders, ein gemeinsamer Ordner von zwei
            Assert.Equal(0.7 * 0.75 + 0.3 * 0.5, NameSimilarity.Score(P("Archiv", "2024", "abcd.pdf"), P("Archiv", "2025", "abce.pdf")), 6);
            Assert.InRange(NameSimilarity.Score(P("A", "Angebot.pdf"), P("Y", "Angebot-2.pdf")), 0.0, 1.0);
        }
    }
}
