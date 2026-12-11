using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Aitri.Controls;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>Spaltenlayout bei schmalem Fenster (B10): Name hat Vorrang.</summary>
    public class FileColumnsTests
    {
        static readonly string[] AllSix = ["name", "ext", "size", "modified", "created", "attributes"];

        static FileColumns Cols(params string[] ids) => new(ids, new Dictionary<string, double>());

        static string[] Ids(ColumnSlot[] s) => s.Select(x => x.Id).ToArray();

        static ColumnSlot Of(ColumnSlot[] s, string id) => s.Single(x => x.Id == id);

        [Fact]
        public void Layout_Wide_Unchanged()
        {
            ColumnSlot[] s = Cols(AllSix).Layout(1000);
            Assert.Equal(AllSix, Ids(s));
            // avail 986, fest 64+92+124+124+56 = 460 -> Name 526
            Assert.Equal(new ColumnSlot("name", 0, 526), s[0]);
            Assert.Equal(new ColumnSlot("ext", 526, 64), s[1]);
            Assert.Equal(new ColumnSlot("size", 590, 92), s[2]);
            Assert.Equal(new ColumnSlot("modified", 682, 124), s[3]);
            Assert.Equal(new ColumnSlot("created", 806, 124), s[4]);
            Assert.Equal(new ColumnSlot("attributes", 930, 56), s[5]);
            Assert.All(s, x => Assert.False(x.Compact));
        }

        [Fact]
        public void Layout_Narrow_CompactsDateAndSizeFirst()
        {
            // name ext size modified: fest 64+92+124 = 280; Breite 400 -> avail 386, Name 106 < 160 -> schmal: 64+64+76 = 204, Name 182
            ColumnSlot[] s = Cols("name", "ext", "size", "modified").Layout(400);
            Assert.Equal(["name", "ext", "size", "modified"], Ids(s));
            Assert.Equal(182, Of(s, "name").Width);
            Assert.False(Of(s, "name").Compact);
            Assert.Equal(64, Of(s, "ext").Width);
            Assert.False(Of(s, "ext").Compact);
            Assert.Equal(64, Of(s, "size").Width);
            Assert.True(Of(s, "size").Compact);
            Assert.Equal(76, Of(s, "modified").Width);
            Assert.True(Of(s, "modified").Compact);
        }

        [Fact]
        public void Layout_Narrower_HidesInOrder()
        {
            FileColumns c = Cols(AllSix);
            // schmal: 64+64+76+76+56 = 336; Name >= 160 braucht avail >= 496 (Breite 510)
            Assert.Equal(AllSix, Ids(c.Layout(510)));
            // ohne Attribute: 280 -> avail 440 (Breite 454)
            Assert.Equal(["name", "ext", "size", "modified", "created"], Ids(c.Layout(509)));
            Assert.Equal(["name", "ext", "size", "modified", "created"], Ids(c.Layout(454)));
            // ohne Erstellt: 204 -> avail 364 (Breite 378)
            Assert.Equal(["name", "ext", "size", "modified"], Ids(c.Layout(453)));
            Assert.Equal(["name", "ext", "size", "modified"], Ids(c.Layout(378)));
            // ohne Endung: 140 -> avail 300 (Breite 314)
            Assert.Equal(["name", "size", "modified"], Ids(c.Layout(377)));
            Assert.Equal(["name", "size", "modified"], Ids(c.Layout(314)));
            // ohne Groesse: 76 -> avail 236 (Breite 250)
            Assert.Equal(["name", "modified"], Ids(c.Layout(313)));
            Assert.Equal(["name", "modified"], Ids(c.Layout(250)));
            // ohne Geaendert
            Assert.Equal(["name"], Ids(c.Layout(249)));
        }

        [Fact]
        public void Layout_VeryNarrow_OnlyName_AtLeastMin()
        {
            FileColumns c = Cols(AllSix);
            ColumnSlot[] tiny = c.Layout(60);
            Assert.Single(tiny);
            Assert.Equal(new ColumnSlot("name", 0, 80), tiny[0]);
            ColumnSlot[] zero = c.Layout(0);
            Assert.Equal(80, Assert.Single(zero).Width);
            ColumnSlot[] one = c.Layout(120);
            Assert.Equal(["name"], Ids(one));
            Assert.Equal(106, one[0].Width);
        }

        [Fact]
        public void Layout_NeverExceedsAvailable_WhenNameFits()
        {
            FileColumns c = Cols(AllSix);
            for (int w = 200; w <= 1200; w += 10)
            {
                ColumnSlot[] s = c.Layout(w);
                double avail = w - FileColumns.ScrollBarReserve;
                double sum = s.Sum(x => x.Width);
                Assert.True(sum <= avail + 1e-9, $"Breite {w}: Summe {sum} > {avail}");
                Assert.True(Of(s, "name").Width >= FileColumns.MinNameWidth);
                ColumnSlot last = s[^1];
                Assert.True(last.X + last.Width <= avail + 1e-9);
            }
        }

        [Fact]
        public void Layout_DoesNotChangeStoredWidthsOrSelection()
        {
            var widths = new Dictionary<string, double> { ["size"] = 150 };
            var c = new FileColumns(AllSix, widths);
            int version = c.Version;
            _ = c.Layout(300);
            _ = c.Layout(1000);
            Assert.Equal(version, c.Version);
            Assert.Equal(AllSix, c.Visible);
            Assert.Equal(150, c.WidthOf("size"));
            Assert.Equal(124, c.WidthOf("modified"));
            Assert.Equal(new Dictionary<string, double> { ["size"] = 150 }, widths);
        }

        [Fact]
        public void CellText_ExtHidden_NameKeepsExtension()
        {
            var file = new FileItem(new FileEntry { Name = "Bericht.final.pdf", Size = 1300, ModifiedUtc = new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc) });
            var c = new CultureInfo("de-DE");
            Assert.Equal("Bericht.final", FileColumns.CellText(file, FileColumns.Name, c, splitExt: true));
            Assert.Equal("Bericht.final.pdf", FileColumns.CellText(file, FileColumns.Name, c, splitExt: false));
            Assert.True(FileColumns.CellText(file, FileColumns.Modified, c, false).Length > 10);
            Assert.Equal(8, FileColumns.CellText(file, FileColumns.Modified, c, false, compact: true).Length);
            Assert.Equal("1,3 KB", FileColumns.CellText(file, FileColumns.Size, c, false, compact: true));
            // ext fehlt im Layout -> der Zeichner darf nicht mehr trennen
            Assert.DoesNotContain(FileColumns.Ext, Ids(Cols(AllSix).Layout(300)));
        }
    }
}
