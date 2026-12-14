using Xunit;

namespace Aitri.Core.Tests
{
    [Collection(LanguageCollection.Name)]
    public class ZipSafetyTests
    {
        public ZipSafetyTests() => L.Init("de");

        // der Fake lässt jeden Namen gelten: die Prüfung darf sich nicht darauf verlassen
        static readonly IFileSystem Fs = new FakeFileSystem();

        [Theory]
        [InlineData("../x")]
        [InlineData("a/../../x")]
        [InlineData("a/./b")]
        [InlineData("a\\..\\x")]
        [InlineData("/abs")]
        [InlineData("\\abs")]
        [InlineData("C:x")]
        [InlineData("C:/x")]
        [InlineData("\\\\server\\share\\x")]
        [InlineData("CON")]
        [InlineData("con.txt")]
        [InlineData("a/NUL.txt")]
        [InlineData("Ordner/COM1")]
        [InlineData("lpt9.log")]
        [InlineData("a/AUX /x")]
        [InlineData("a:b")]
        [InlineData("a<b")]
        [InlineData("a>b")]
        [InlineData("a\"b")]
        [InlineData("a|b")]
        [InlineData("a?b")]
        [InlineData("a*b")]
        [InlineData("a\u0001b")]
        [InlineData("a\tb")]
        [InlineData("x.")]
        [InlineData("x ")]
        [InlineData("Ordner./y")]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("/")]
        public void Safety_Rejects(string name)
        {
            string? why = ZipSafety.Reject(name, Fs);
            Assert.False(string.IsNullOrEmpty(why), "abgelehnt: " + name);
        }

        [Theory]
        [InlineData("Ordner/Rechnung R-1043.pdf")]
        [InlineData("Rechnungen/")]
        [InlineData("Rechnungen\\2025\\R-1100.pdf")]
        [InlineData("a//b.txt")]
        [InlineData("COM10.txt")]
        [InlineData("console.txt")]
        [InlineData("..hidden")]
        [InlineData("Größe (neu).txt")]
        public void Safety_Accepts(string name) => Assert.Null(ZipSafety.Reject(name, Fs));

        [Fact]
        public void Safety_ReasonsAreTranslated()
        {
            L.Init("en");
            try { Assert.Equal("The name must not be empty", ZipSafety.Reject("", Fs)); }
            finally { L.Init("de"); }
        }

        [Fact]
        public void Safety_FileSystemRulesAlsoApply()
        {
            Assert.Equal("nein", ZipSafety.Reject("a/Verboten.txt", new NoFs()));
        }

        sealed class NoFs : IFileSystem
        {
            readonly FakeFileSystem _f = new();
            public string? ValidateName(string name) => name == "Verboten.txt" ? "nein" : null;
            public System.StringComparer NameComparer => _f.NameComparer;
            public System.Collections.Generic.IEnumerable<FileEntry> Enumerate(string dir, System.Threading.CancellationToken ct) => _f.Enumerate(dir, ct);
            public FileEntry? Stat(string path) => _f.Stat(path);
            public void CreateDirectory(string path) => _f.CreateDirectory(path);
            public void CreateFile(string path) => _f.CreateFile(path);
            public void Rename(string from, string to, bool replace, bool durable = false) => _f.Rename(from, to, replace, durable);
            public bool IsSameFile(string a, string b) => _f.IsSameFile(a, b);
            public void DeleteFile(string path) => _f.DeleteFile(path);
            public void DeleteEmptyDirectory(string path) => _f.DeleteEmptyDirectory(path);
            public System.IO.Stream OpenRead(string path) => _f.OpenRead(path);
            public System.IO.Stream Create(string path, bool overwrite) => _f.Create(path, overwrite);
            public void SetMetadata(string path, System.DateTime m, System.DateTime c, System.IO.FileAttributes? a) => _f.SetMetadata(path, m, c, a);
            public long FreeSpace(string dir) => _f.FreeSpace(dir);
            public bool IsInUse(string path) => _f.IsInUse(path);
            public bool SameVolume(string a, string b) => _f.SameVolume(a, b);
            public bool IsNetwork(string path) => _f.IsNetwork(path);
            public System.Collections.Generic.IReadOnlyList<DriveEntry> Drives() => _f.Drives();
        }

        [Fact]
        public void Safety_Bomb_RatioAndAbsolute()
        {
            const long GB = 1024L * 1024 * 1024, MB = 1024L * 1024;
            Assert.True(ZipSafety.IsBomb(11 * GB, 100 * MB));
            Assert.False(ZipSafety.IsBomb(11 * GB, 1 * GB));
            Assert.False(ZipSafety.IsBomb(5 * GB, 1 * MB));
            Assert.True(ZipSafety.IsBomb(11 * GB, 0));
            Assert.False(ZipSafety.IsBomb(11 * GB, long.MaxValue));
        }
    }
}
