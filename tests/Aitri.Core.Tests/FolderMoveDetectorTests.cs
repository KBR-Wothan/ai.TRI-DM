using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using static Aitri.Core.Tests.CompareKit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Task 11: umbenannte bzw. verschobene Ordner (≥ 90 % übereinstimmender Dateien, mindestens 2; F30: 0,9 × max(nL, nR)) und einseitige
    /// Ordner als eine Zeile.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class FolderMoveDetectorTests
    {
        public FolderMoveDetectorTests() => L.Init("de");

        static MemSide Ls() => new(@"L");
        static MemSide Rs() => new(@"R");

        static string F(int i) => "Datei" + i.ToString("D2") + ".pdf";
        static string C(int i) => "Inhalt " + i;

        /// <summary>10 Dateien, 9 unverändert im umbenannten Ordner, eine zusätzlich geändert: eine Zeile, ein Kind „Different“.</summary>
        [Fact]
        public async Task FolderMoved_90Percent_OneRow_ChildChangedShown()
        {
            MemSide left = Ls(), right = Rs();
            for (int i = 0; i < 10; i++)
            {
                left.File(P("Projekt", F(i)), C(i));
                right.File(P("Projekt-2024", F(i)), i == 9 ? C(i) + " geändert" : C(i));
            }
            var rows = await Run(left, right);
            CompareRow row = Assert.Single(rows);
            Assert.Equal(CompareState.FolderMoved, row.State);
            Assert.True(row.IsFolder);
            Assert.Equal("Projekt", row.Left);
            Assert.Equal("Projekt-2024", row.Right);
            Assert.NotNull(row.LeftEntry);
            Assert.NotNull(row.RightEntry);
            CompareRow child = Assert.Single(row.Children);
            Assert.Equal(CompareState.Different, child.State);
            Assert.Equal(P("Projekt", F(9)), child.Left);
            Assert.Equal(P("Projekt-2024", F(9)), child.Right);
        }

        /// <summary>8 von 10: unter der Schwelle – die Dateien stehen einzeln als verschoben da, kein Ordner.</summary>
        [Fact]
        public async Task FolderMoved_BelowThreshold_FilesSeparately()
        {
            MemSide left = Ls(), right = Rs();
            for (int i = 0; i < 10; i++)
            {
                left.File(P("Projekt", F(i)), C(i));
                right.File(P("Projekt-2024", F(i)), i >= 8 ? C(i) + " geändert" : C(i));
            }
            var rows = await Run(left, right);
            Assert.DoesNotContain(All(rows), r => r.State == CompareState.FolderMoved);
            Assert.Equal(8, All(rows).Count(r => r.State == CompareState.Moved));
            Assert.Equal(2, All(rows).Count(r => r.State == CompareState.LeftOnly && !r.IsFolder));
            Assert.Equal(2, All(rows).Count(r => r.State == CompareState.RightOnly && !r.IsFolder));
        }

        /// <summary>
        /// Fix-Runde 1: besteht A rechts weiter (hier mit einer Datei), ist A nicht „umbenannt in B“ – keine Ordnerzeile, die Dateien stehen
        /// einzeln als verschoben da.
        /// </summary>
        [Fact]
        public async Task FolderMoved_SourceStillOnRight_NoFolderRow()
        {
            MemSide left = Ls(), right = Rs();
            for (int i = 0; i < 10; i++)
            {
                left.File(P("Projekt", F(i)), C(i));
                right.File(P(i < 9 ? "Projekt-2024" : "Projekt", F(i)), C(i));
            }
            var rows = await Run(left, right);
            Assert.DoesNotContain(All(rows), r => r.State == CompareState.FolderMoved);
            Assert.Equal(9, All(rows).Count(r => r.State == CompareState.Moved));
            Assert.Contains(rows, r => r.State == CompareState.Equal && r.Left == P("Projekt", F(9)));
        }

        [Fact]
        public async Task FolderMoved_OneFile_NotFolder()
        {
            var rows = await Run(Ls().File(P("A", "x.pdf"), "abc"), Rs().File(P("B", "x.pdf"), "abc"));
            Assert.Equal(new[] { "Moved " + P("A", "x.pdf") + " > " + P("B", "x.pdf") }, Short(rows));
        }

        /// <summary>
        /// F30: rechts kamen im umbenannten Ordner neue Dateien hinzu – bis 10 % bleibt es eine Zeile (die neue Datei als Kind „nur rechts“),
        /// darüber stehen die Dateien einzeln da.
        /// </summary>
        [Fact]
        public async Task FolderMoved_RightHasNewFiles_UpTo10Percent_OneRow()
        {
            MemSide left = Ls(), right = Rs();
            for (int i = 0; i < 9; i++)
            {
                left.File(P("Projekt", F(i)), C(i));
                right.File(P("Projekt-neu", F(i)), C(i));
            }
            right.File(P("Projekt-neu", "neu.txt"), "neu");
            var rows = await Run(left, right);
            CompareRow row = Assert.Single(rows);
            Assert.Equal(CompareState.FolderMoved, row.State);
            Assert.Equal(new[] { "RightOnly - > " + P("Projekt-neu", "neu.txt") }, Short(row.Children));

            right.File(P("Projekt-neu", "neu2.txt"), "neu2");   // 9 von 11: unter 90 %
            rows = await Run(left, right);
            Assert.DoesNotContain(All(rows), r => r.State == CompareState.FolderMoved);
            Assert.Equal(9, All(rows).Count(r => r.State == CompareState.Moved));
        }

        /// <summary>
        /// Verschachtelt, von oben nach unten: A → X wird erkannt, darin danach A/B/C → X/B/D (mit den umgeschriebenen Pfaden) – zwei Ebenen,
        /// die innere als Kind der äußeren.
        /// </summary>
        [Fact]
        public async Task FolderMoved_Nested_TopDown()
        {
            MemSide left = Ls(), right = Rs();
            for (int i = 0; i < 20; i++)
            {
                left.File(P("A", F(i)), C(i));
                right.File(P("X", F(i)), C(i));
            }
            for (int i = 20; i < 22; i++)
            {
                left.File(P("A", "B", "C", F(i)), C(i));
                right.File(P("X", "B", "D", F(i)), C(i));
            }
            var rows = await Run(left, right);
            CompareRow outer = Assert.Single(rows);
            Assert.Equal(CompareState.FolderMoved, outer.State);
            Assert.Equal("A", outer.Left);
            Assert.Equal("X", outer.Right);
            CompareRow inner = Assert.Single(outer.Children);
            Assert.Equal(CompareState.FolderMoved, inner.State);
            Assert.Equal(P("A", "B", "C"), inner.Left);
            Assert.Equal(P("X", "B", "D"), inner.Right);
            Assert.Empty(inner.Children);
        }

        /// <summary>Viele voneinander unabhängige Umbenennungen: jede eine Zeile, ohne je umbenanntem Ordner alles neu zu zählen.</summary>
        [Fact]
        public async Task FolderMoved_ManySeparate_EachOneRow()
        {
            MemSide left = Ls(), right = Rs();
            for (int d = 0; d < 500; d++)
                for (int i = 0; i < 4; i++)
                {
                    left.File(P("Alt" + d.ToString("D4"), F(i)), "Ordner " + d + " Datei " + i);
                    right.File(P("Neu" + d.ToString("D4"), F(i)), "Ordner " + d + " Datei " + i);
                }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var rows = await Run(left, right);
            Assert.Equal(500, rows.Count);
            Assert.All(rows, r => Assert.Equal(CompareState.FolderMoved, r.State));
            Assert.All(rows, r => Assert.Empty(r.Children));
            Assert.Equal("Neu0042", rows.Single(r => r.Left == "Alt0042").Right);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), "Erkennung dauerte " + sw.Elapsed);
        }

        /// <summary>
        /// Ein Ordner nur links wird nach der Erkennung zu einer Zeile mit seinem Inhalt (auch Unterordner und leere Ordner); eine Datei daraus,
        /// die rechts anderswo liegt, steht als verschoben da – nicht in der Ordnerzeile versteckt.
        /// </summary>
        [Fact]
        public async Task OneSidedFolder_OneRow_AfterDetection()
        {
            MemSide left = Ls().File(P("Alt", "a.txt"), "a").File(P("Alt", "b.txt"), "bb").File(P("Alt", "c.pdf"), "ccc")
                .File(P("Alt", "Sub", "d.txt"), "dddd").Dir(P("Alt", "Leer"));
            MemSide right = Rs().File(P("Neu", "c.pdf"), "ccc");
            var rows = await Run(left, right);

            Assert.Equal(new[] { "LeftOnly Alt > -", "Moved " + P("Alt", "c.pdf") + " > " + P("Neu", "c.pdf") }, Short(rows));
            CompareRow folder = rows.Single(r => r.State == CompareState.LeftOnly);
            Assert.True(folder.IsFolder);
            Assert.NotNull(folder.LeftEntry);
            Assert.Equal(new[] { "LeftOnly " + P("Alt", "Leer") + " > -", "LeftOnly " + P("Alt", "Sub") + " > -", "LeftOnly " + P("Alt", "a.txt") + " > -",
                "LeftOnly " + P("Alt", "b.txt") + " > -" }, Short(folder.Children));
            CompareRow sub = folder.Children.Single(r => r.Left == P("Alt", "Sub"));
            Assert.True(sub.IsFolder);
            Assert.Equal(new[] { "LeftOnly " + P("Alt", "Sub", "d.txt") + " > -" }, Short(sub.Children));
            Assert.Empty(folder.Children.Single(r => r.Left == P("Alt", "Leer")).Children);
        }
    }
}
