using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Aitri.Core.Tests
{
    public class ZipTreeTests
    {
        static ZipItem F(int i, string name, long size = 10, long packed = 5, bool encrypted = false, int day = 1)
            => new(i, name, false, size, packed, new DateTime(2025, 1, day, 0, 0, 0, DateTimeKind.Utc), encrypted, false);
        static ZipItem D(int i, string name) => new(i, name, true, 0, 0, new DateTime(2024, 5, 5, 0, 0, 0, DateTimeKind.Utc), false, false);

        [Fact]
        public void Tree_ImplicitFolders_CaseVariantsMerged_BackslashSeparator()
        {
            var items = new[]
            {
                F(0, "Belege/2025/a.pdf"),
                F(1, "belege\\b.pdf"),
                F(2, "Belege/a.pdf"),
                F(3, "Belege/a.pdf"),
            };
            ZipTree t = ZipTree.Build(items, StringComparer.OrdinalIgnoreCase);

            IReadOnlyList<ZipNode> root = t.Children("");
            ZipNode belege = Assert.Single(root);   // genau ein Ordner, obwohl es keinen eigenen Eintrag gibt
            Assert.Equal("Belege", belege.Name);   // die erste Schreibweise gilt
            Assert.True(belege.IsDir);
            Assert.Null(belege.Index);
            Assert.Equal(1, t.TopLevelCount);

            IReadOnlyList<ZipNode> inner = t.Children("Belege");
            Assert.Equal(new[] { "2025", "b.pdf", "a.pdf", "a.pdf" }, inner.Select(n => n.Name));
            Assert.True(inner[0].IsDir);
            Assert.Equal(new int?[] { 2, 3 }, inner.Where(n => n.Name == "a.pdf").Select(n => n.Index));   // kein Eintrag verschwindet
            Assert.Equal("Belege/b.pdf", inner.Single(n => n.Name == "b.pdf").Inner);   // der Ordner trägt die erste Schreibweise
            Assert.Equal(new[] { "a.pdf" }, t.Children("belege/2025").Select(n => n.Name));   // Abfrage in anderer Schreibweise
            Assert.Equal(new[] { "a.pdf" }, t.Children("Belege\\2025").Select(n => n.Name));
            Assert.Empty(t.Children("Unbekannt"));
        }

        [Fact]
        public void Tree_CaseSensitiveComparer_KeepsBothSpellings()
        {
            ZipTree t = ZipTree.Build([F(0, "Belege/a.pdf"), F(1, "belege/b.pdf")], StringComparer.Ordinal);
            Assert.Equal(new[] { "Belege", "belege" }, t.Children("").Select(n => n.Name));
        }

        [Fact]
        public void Tree_ExplicitFolderEntry_HasIndexAndIsNotDuplicated()
        {
            ZipTree t = ZipTree.Build([D(0, "Belege/"), F(1, "Belege/a.pdf"), D(2, "belege/")], StringComparer.OrdinalIgnoreCase);
            ZipNode n = Assert.Single(t.Children(""));
            Assert.Equal(0, n.Index);
            Assert.Single(t.Children("Belege"));
        }

        [Fact]
        public void Tree_FoldersFirst_FilesAtRootListed()
        {
            ZipTree t = ZipTree.Build([F(0, "z.txt"), F(1, "Ordner/a.txt"), F(2, "a.txt")], StringComparer.OrdinalIgnoreCase);
            Assert.Equal(new[] { "Ordner", "z.txt", "a.txt" }, t.Children("").Select(n => n.Name));
            Assert.Equal(3, t.TopLevelCount);
        }

        [Fact]
        public void Tree_SizeOf_Folder()
        {
            var items = new[]
            {
                F(0, "Rechnungen/R-1043.pdf", size: 100, packed: 40, day: 3),
                F(1, "Rechnungen/2025/R-1100.pdf", size: 300, packed: 60, day: 9),
                F(2, "Notiz.txt", size: 7, packed: 7, day: 2),
                D(3, "Leer/"),
            };
            ZipTree t = ZipTree.Build(items, StringComparer.OrdinalIgnoreCase);

            Assert.Equal((400L, 100L, 2), t.SizeOf("Rechnungen"));
            Assert.Equal((300L, 60L, 1), t.SizeOf("rechnungen/2025"));
            Assert.Equal((407L, 107L, 3), t.SizeOf(""));
            Assert.Equal((0L, 0L, 0), t.SizeOf("Leer"));
            Assert.Equal((0L, 0L, 0), t.SizeOf("Gibtsnicht"));

            ZipNode folder = t.Children("").Single(n => n.Name == "Rechnungen");
            Assert.Equal(400, folder.Size);
            Assert.Equal(new DateTime(2025, 1, 9, 0, 0, 0, DateTimeKind.Utc), folder.ModifiedUtc);   // jüngste Datei darunter
        }

        [Fact]
        public void Tree_Files_AllBelow_FlatView()
        {
            var items = new[] { F(0, "A/x.txt"), F(1, "A/B/y.txt"), F(2, "A/B/C/z.txt"), F(3, "D/w.txt"), F(4, "top.txt") };
            ZipTree t = ZipTree.Build(items, StringComparer.OrdinalIgnoreCase);

            Assert.Equal(new[] { "A/x.txt", "A/B/y.txt", "A/B/C/z.txt" }, t.Files("A").Select(n => n.Inner));
            Assert.Equal(5, t.Files("").Count());
            Assert.Empty(t.Files("Nirgends"));
        }

        [Fact]
        public void Tree_OddNames_DoNotThrow()
        {
            ZipTree t = ZipTree.Build([F(0, "/"), F(1, "a//b.txt"), F(2, "")], StringComparer.OrdinalIgnoreCase);
            Assert.Equal(new[] { "a" }, t.Children("").Select(n => n.Name));
            Assert.Equal(new[] { "b.txt" }, t.Children("a").Select(n => n.Name));
        }

        [Fact]
        public void Tree_DeepHostileName_BoundedMemoryAndTime()
        {
            // ein Name von rund 64 KB mit 32.000 Ebenen: der volle Pfad jeder Ebene darf nicht gespeichert werden (sonst ~2 GB)
            string name = string.Concat(Enumerable.Repeat("a/", 32000)) + "f.txt";
            Assert.True(name.Length <= 65535);
            long before = GC.GetAllocatedBytesForCurrentThread();
            var sw = System.Diagnostics.Stopwatch.StartNew();

            ZipTree t = ZipTree.Build([F(0, name), F(1, name.Replace("a/", "A\\"))], StringComparer.OrdinalIgnoreCase);
            ZipNode top = Assert.Single(t.Children(""));
            Assert.Equal("a", top.Name);
            Assert.Equal((0L + 20, 10L, 2), t.SizeOf(""));
            Assert.Equal(2, t.SizeOf("a/a/a").Files);
            ZipNode[] files = t.Files("").ToArray();

            sw.Stop();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(2, files.Length);
            Assert.Equal(name, files[0].Inner);
            Assert.True(allocated < 200L * 1024 * 1024, "zu viel Speicher: " + allocated);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), "zu langsam: " + sw.Elapsed);
        }
    }
}
