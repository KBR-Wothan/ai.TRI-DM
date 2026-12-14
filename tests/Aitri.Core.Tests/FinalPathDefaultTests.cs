using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Die Standard-Umsetzung von <see cref="IFileSystem.FinalPath"/> (für Plattformen ohne eigene Auflösung): ohne Linkauflösung ist ein Link –
    /// selbst oder als Ordner darüber – vorsichtig „nicht gefunden“, damit er nie aus einer MCP-Freigabe hinausführt.
    /// </summary>
    public sealed class FinalPathDefaultTests
    {
        static IFileSystem Fs()
        {
            var linkDir = new FileEntry { Name = "Verweis", Kind = EntryKind.Directory, IsLink = true };
            var linkFile = new FileEntry { Name = "Kurz.pdf", Kind = EntryKind.File, IsLink = true };
            return new FakeFileSystem()
                .AddDir(@"C:\", FakeFileSystem.Dir("Daten"))
                .AddDir(@"C:\Daten", FakeFileSystem.File("R-1043.pdf"), FakeFileSystem.Dir("2025"), linkDir, linkFile)
                .AddDir(@"C:\Daten\2025", FakeFileSystem.File("R-1044.pdf"))
                .AddDir(@"C:\Daten\Verweis", FakeFileSystem.Dir("Tiefer"))
                .AddDir(@"C:\Daten\Verweis\Tiefer", FakeFileSystem.File("geheim.pdf"));
        }

        [Fact]
        public void PlainItems_ThePathItself()
        {
            IFileSystem fs = Fs();
            Assert.Equal(@"C:\Daten\R-1043.pdf", fs.FinalPath(@"C:\Daten\R-1043.pdf"));
            Assert.Equal(@"C:\Daten\2025\R-1044.pdf", fs.FinalPath(@"C:\Daten\2025\R-1044.pdf"));
            Assert.Equal(@"C:\Daten", fs.FinalPath(@"C:\Daten\"));
            Assert.Null(fs.FinalPath(@"C:\Daten\fehlt.pdf"));
        }

        [Fact]
        public void Links_AndEverythingBelowThem_NotFound()
        {
            IFileSystem fs = Fs();
            Assert.Null(fs.FinalPath(@"C:\Daten\Kurz.pdf"));
            Assert.Null(fs.FinalPath(@"C:\Daten\Verweis"));
            Assert.Null(fs.FinalPath(@"C:\Daten\Verweis\Tiefer"));
            Assert.Null(fs.FinalPath(@"C:\Daten\Verweis\Tiefer\geheim.pdf"));
        }
    }
}
