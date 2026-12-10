using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>„Pfad kopieren“: der Text für die Zwischenablage aus dem, was die Ansicht schon kennt.</summary>
    public class PathTextTests
    {
        static readonly string Root = Path.Combine(Path.GetTempPath(), "aitri-fake-pathtext");

        static async Task<PanelTab> Open(string dir, params FileEntry[] entries)
        {
            var fs = new FakeFileSystem().AddDir(dir, entries);
            var tab = new PanelTab(new FakePlatform(fs), dir);
            await tab.NavigateAsync(dir);
            return tab;
        }

        [Fact]
        public async Task ForCopy_Marked_AllPaths_OnePerLine()
        {
            string dir = Path.Combine(Root, "m");
            var tab = await Open(dir, FakeFileSystem.Dir("sub"), FakeFileSystem.File("a.txt"), FakeFileSystem.File("b.txt"), FakeFileSystem.File("c.txt"));
            tab.View.TrySelect("a.txt");
            tab.View.ToggleMark();
            tab.View.TrySelect("sub");
            tab.View.ToggleMark();
            string expected = string.Join(Environment.NewLine, FsPath.Combine(dir, "sub"), FsPath.Combine(dir, "a.txt"));
            Assert.Equal(expected, PathText.ForCopy(tab));
        }

        [Fact]
        public async Task ForCopy_CursorOnly()
        {
            string dir = Path.Combine(Root, "c");
            var tab = await Open(dir, FakeFileSystem.File("a.txt"), FakeFileSystem.File("b.txt"));
            Assert.True(tab.View.TrySelect("b.txt"));
            Assert.Equal(FsPath.Combine(dir, "b.txt"), PathText.ForCopy(tab));   // kein Zeilenumbruch am Ende
        }

        [Fact]
        public async Task ForCopy_OnParent_FolderPath()
        {
            string dir = Path.Combine(Root, "p", "inner");
            var tab = await Open(dir, FakeFileSystem.File("a.txt"));
            tab.View.Cursor = 0;
            Assert.True(tab.View.Current is { IsParent: true });
            Assert.Equal(dir, PathText.ForCopy(tab));
        }

        [Fact]
        public async Task ForCopy_EmptyFolder_FolderPath()
        {
            string dir = Path.Combine(Root, "leer");
            var tab = await Open(dir);
            Assert.Equal(dir, PathText.ForCopy(tab));
        }

        /// <summary>Review Focus 5: 1.000 markierte Einträge mit Pfaden über 260 Zeichen: nichts abgeschnitten, nichts fehlt, keine Dateizugriffe.</summary>
        [Fact]
        public async Task ForCopy_1000Marked_LongPaths_Complete()
        {
            string dir = Path.Combine(Root, new string('x', 120), new string('y', 120));
            var entries = Enumerable.Range(0, 1000).Select(i => FakeFileSystem.File(new string('n', 60) + i.ToString("D4") + ".txt")).ToArray();
            var tab = await Open(dir, entries);
            tab.View.MarkAll();

            string text = PathText.ForCopy(tab);
            string[] lines = text.Split(Environment.NewLine);
            Assert.Equal(1000, lines.Length);
            Assert.All(lines, l => Assert.True(l.Length > 260, l));
            Assert.Equal(entries.Select(e => FsPath.Combine(dir, e.Name)).OrderBy(x => x, StringComparer.OrdinalIgnoreCase),
                lines.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
            Assert.DoesNotContain(Environment.NewLine + Environment.NewLine, text);
        }
    }
}
