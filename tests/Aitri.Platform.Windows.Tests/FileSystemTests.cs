using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using Aitri.Platform.Windows;
using Xunit;

[assembly: SupportedOSPlatform("windows")]

namespace Aitri.Platform.Windows.Tests
{
    /// <summary>Eigener Temp-Ordner je Test; aufgeräumt wird über \\?\, damit auch überlange Pfade und Sondernamen verschwinden.</summary>
    sealed class TempDir : IDisposable
    {
        public string Path { get; }
        public TempDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aitri-fs-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }
        public string P(string name) => System.IO.Path.Combine(Path, name);
        /// <summary>Legt über das \\?\-Präfix an, was Win32 sonst umschreiben würde.</summary>
        public static string Raw(string path) => @"\\?\" + path;
        public void Dispose()
        {
            try { Directory.Delete(Raw(Path), true); } catch (IOException) { }
        }
    }

    public class FileSystemTests
    {
        readonly WinFileSystem fs = new();
        static readonly CancellationToken Ct = CancellationToken.None;

        [Fact]
        public void Enumerate_ReturnsFilesAndDirs_WithSizeAndTime()
        {
            using var t = new TempDir();
            File.WriteAllBytes(t.P("daten.bin"), new byte[1234]);
            Directory.CreateDirectory(t.P("Unter"));
            DateTime before = DateTime.UtcNow.AddMinutes(-1);

            var list = fs.Enumerate(t.Path, Ct).OrderBy(e => e.Name).ToList();

            Assert.Equal(new[] { "daten.bin", "Unter" }, list.Select(e => e.Name).ToArray());
            var file = list[0]; var dir = list[1];
            Assert.Equal(EntryKind.File, file.Kind);
            Assert.False(file.IsDir);
            Assert.Equal(1234, file.Size);
            Assert.Equal(DateTimeKind.Utc, file.ModifiedUtc.Kind);
            Assert.True(file.ModifiedUtc >= before && file.ModifiedUtc <= DateTime.UtcNow.AddMinutes(1));
            Assert.True(file.CreatedUtc >= before);
            Assert.False(file.IsLink);
            Assert.False(file.IsHidden);
            Assert.True(dir.IsDir);
            Assert.Equal(EntryKind.Directory, dir.Kind);
        }

        [Fact]
        public void Enumerate_HiddenAndSystemFlags()
        {
            using var t = new TempDir();
            File.WriteAllText(t.P("h.txt"), "x");
            File.SetAttributes(t.P("h.txt"), FileAttributes.Hidden | FileAttributes.System);
            var e = Assert.Single(fs.Enumerate(t.Path, Ct));
            Assert.True(e.IsHidden);
            Assert.True(e.IsSystem);
            Assert.True(e.Attributes.HasFlag(FileAttributes.Hidden));
        }

        [Fact]
        public void Enumerate_MissingDir_ThrowsNotFound()
        {
            using var t = new TempDir();
            var ex = Assert.Throws<FsException>(() => fs.Enumerate(t.P("gibts-nicht"), Ct).ToList());
            Assert.Equal(FsError.NotFound, ex.Error);
            Assert.Equal(t.P("gibts-nicht"), ex.Path);
            Assert.False(string.IsNullOrEmpty(ex.Message));
        }

        [Fact]
        public void Enumerate_EmptyDir_IsEmpty()
        {
            using var t = new TempDir();
            Assert.Empty(fs.Enumerate(t.Path, Ct));
        }

        [Fact]
        public void IsEmptyListing_Decision()
        {
            Assert.True(WinFileSystem.IsEmptyListing(2, () => true));     // vorhanden, leer (z. B. Wurzel eines leeren Laufwerks)
            Assert.False(WinFileSystem.IsEmptyListing(2, () => false));   // fehlt
            Assert.True(WinFileSystem.IsEmptyListing(18, () => false));   // keine Einträge
            Assert.False(WinFileSystem.IsEmptyListing(3, () => true));    // Pfad nicht gefunden bleibt Fehler
            Assert.False(WinFileSystem.IsEmptyListing(5, () => true));
        }

        [Fact]
        public void Enumerate_Cancelled_Throws()
        {
            using var t = new TempDir();
            File.WriteAllText(t.P("a"), "x");
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.Throws<OperationCanceledException>(() => fs.Enumerate(t.Path, cts.Token).ToList());
        }

        [Fact]
        public void LongPath_Over260_CreateEnumerateRenameDelete()
        {
            using var t = new TempDir();
            string dir = t.Path;
            for (int i = 0; i < 6; i++)
            {
                dir = FsPath.Combine(dir, new string((char)('a' + i), 50));
                fs.CreateDirectory(dir);
            }
            Assert.True(dir.Length > 260);

            string file = FsPath.Combine(dir, "lang.txt");
            using (var s = fs.Create(file, false)) s.Write(Encoding.ASCII.GetBytes("hallo"));
            fs.CreateFile(FsPath.Combine(dir, "leer.txt"));

            var names = fs.Enumerate(dir, Ct).Select(e => e.Name).OrderBy(n => n).ToArray();
            Assert.Equal(new[] { "lang.txt", "leer.txt" }, names);
            Assert.Equal(5, fs.Stat(file)!.Size);
            using (var r = fs.OpenRead(file)) Assert.Equal(5, r.Length);

            string neu = FsPath.Combine(dir, "neu.txt");
            fs.Rename(file, neu, false);
            Assert.Null(fs.Stat(file));
            Assert.NotNull(fs.Stat(neu));

            fs.DeleteFile(neu);
            fs.DeleteFile(FsPath.Combine(dir, "leer.txt"));
            for (int i = 5; i >= 0; i--)
            {
                fs.DeleteEmptyDirectory(dir);
                dir = FsPath.Parent(dir)!;
            }
            Assert.Empty(fs.Enumerate(t.Path, Ct));
        }

        [Fact]
        public void OddNames_TrailingSpaceAndDot_AreListedExactly()
        {
            using var t = new TempDir();
            foreach (string n in new[] { "Ende .txt", "Punkt.", "Leer " })
                File.WriteAllText(TempDir.Raw(t.P(n)), "x");

            var names = fs.Enumerate(t.Path, Ct).Select(e => e.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            Assert.Equal(new[] { "Ende .txt", "Leer ", "Punkt." }, names);
            Assert.NotNull(fs.Stat(t.P("Punkt.")));
            Assert.NotNull(fs.Stat(t.P("Leer ")));

            fs.DeleteFile(t.P("Punkt."));
            fs.DeleteFile(t.P("Leer "));
            Assert.Equal(new[] { "Ende .txt" }, fs.Enumerate(t.Path, Ct).Select(e => e.Name).ToArray());
        }

        [Fact]
        public void ReservedName_CON_ListedAndDeletable()
        {
            using var t = new TempDir();
            File.WriteAllText(TempDir.Raw(t.P("CON")), "x");
            Assert.Equal("CON", Assert.Single(fs.Enumerate(t.Path, Ct)).Name);
            fs.DeleteFile(t.P("CON"));
            Assert.Empty(fs.Enumerate(t.Path, Ct));
        }

        [Fact]
        public void Rename_CaseOnly_Works()
        {
            using var t = new TempDir();
            File.WriteAllText(t.P("a.txt"), "x");
            fs.Rename(t.P("a.txt"), t.P("A.txt"), false);
            Assert.Equal("A.txt", Assert.Single(fs.Enumerate(t.Path, Ct)).Name);
        }

        [Fact]
        public void Rename_ExistingWithoutReplace_ThrowsAlreadyExists_WithReplace_Overwrites()
        {
            using var t = new TempDir();
            File.WriteAllText(t.P("a.txt"), "eins");
            File.WriteAllText(t.P("b.txt"), "zwei");
            var ex = Assert.Throws<FsException>(() => fs.Rename(t.P("a.txt"), t.P("b.txt"), false));
            Assert.Equal(FsError.AlreadyExists, ex.Error);
            fs.Rename(t.P("a.txt"), t.P("b.txt"), true);
            Assert.Equal("eins", File.ReadAllText(t.P("b.txt")));
            Assert.False(File.Exists(t.P("a.txt")));
        }

        [Fact]
        public void Rename_Durable_Works_WithAndWithoutReplace()
        {
            using var t = new TempDir();
            File.WriteAllText(t.P("a.txt"), "eins");
            File.WriteAllText(t.P("b.txt"), "zwei");
            fs.Rename(t.P("a.txt"), t.P("c.txt"), replace: false, durable: true);
            Assert.Equal("eins", File.ReadAllText(t.P("c.txt")));
            var ex = Assert.Throws<FsException>(() => fs.Rename(t.P("c.txt"), t.P("b.txt"), replace: false, durable: true));
            Assert.Equal(FsError.AlreadyExists, ex.Error);
            fs.Rename(t.P("c.txt"), t.P("b.txt"), replace: true, durable: true);
            Assert.Equal("eins", File.ReadAllText(t.P("b.txt")));
            Assert.Equal(new[] { "b.txt" }, fs.Enumerate(t.Path, Ct).Select(e => e.Name));
        }

        /// <summary>
        /// Nach einer Umbenennung mit durable wird der Zielordner bestmöglich auf den Datenträger geschrieben (FlushFileBuffers auf den
        /// Ordner): lokal (NTFS) gelingt das; wo es nicht geht (fehlt, nicht unterstützt, keine Rechte), wirft es nicht.
        /// </summary>
        [Fact]
        public void FlushDirectory_LocalFolderFlushed_FailureIsQuiet()
        {
            using var t = new TempDir();
            Assert.True(WinFileSystem.FlushDirectory(t.Path));
            Assert.False(WinFileSystem.FlushDirectory(t.P("fehlt")));
            File.WriteAllText(t.P("x.txt"), "x");
            Assert.False(WinFileSystem.FlushDirectory(t.P("x.txt")));   // eine Datei ist kein Ordner
        }

        /// <summary>Ordnerverzweigung (Junction) – geht ohne Administratorrechte.</summary>
        static void Junction(string link, string target)
        {
            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = System.Diagnostics.Process.Start(psi)!;
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            Assert.True(p.ExitCode == 0 && Directory.Exists(link), "mklink /J fehlgeschlagen: " + output);
        }

        [Fact]
        public void IsSameFile_AliasAndCase_True_DistinctOrMissing_False()
        {
            using var t = new TempDir();
            Directory.CreateDirectory(t.P("echt"));
            File.WriteAllText(t.P("echt\\x.txt"), "x");
            File.WriteAllText(t.P("echt\\y.txt"), "x");      // gleicher Inhalt, andere Datei
            Junction(t.P("alias"), t.P("echt"));
            try
            {
                Assert.True(fs.IsSameFile(t.P("echt\\x.txt"), t.P("alias\\x.txt")));      // über die Verzweigung
                Assert.True(fs.IsSameFile(t.P("echt"), t.P("alias")));                     // Ordner ebenso
                Assert.True(fs.IsSameFile(t.P("echt\\x.txt"), t.P("ECHT\\X.TXT")));        // andere Schreibweise
                Assert.True(fs.IsSameFile(t.P("echt\\x.txt"), t.P("echt\\x.txt")));
                Assert.False(fs.IsSameFile(t.P("echt\\x.txt"), t.P("echt\\y.txt")));
                Assert.False(fs.IsSameFile(t.P("echt"), t.P("echt\\x.txt")));
                Assert.False(fs.IsSameFile(t.P("echt\\x.txt"), t.P("fehlt.txt")));
                Assert.False(fs.IsSameFile(t.P("fehlt.txt"), t.P("echt\\x.txt")));
                Assert.False(fs.IsSameFile(t.P("fehlt\\tief.txt"), t.P("fehlt\\tief.txt")));
                using (new FileStream(t.P("echt\\x.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    // auch eine gerade gesperrte Datei lässt sich vergleichen (nur Attribute, alles geteilt)
                    Assert.True(fs.IsSameFile(t.P("echt\\x.txt"), t.P("alias\\x.txt")));
                }
            }
            finally
            {
                // die Verzweigung selbst entfernen (das rekursive Aufräumen über \\?\ kann sie nicht)
                fs.DeleteEmptyDirectory(t.P("alias"));
            }
            Assert.True(File.Exists(t.P("echt\\x.txt")));
        }

        [Fact]
        public void Rename_Missing_ThrowsNotFound()
        {
            using var t = new TempDir();
            var ex = Assert.Throws<FsException>(() => fs.Rename(t.P("nix"), t.P("x"), false));
            Assert.Equal(FsError.NotFound, ex.Error);
        }

        [Fact]
        public void Create_ExistingWithoutOverwrite_ThrowsAlreadyExists()
        {
            using var t = new TempDir();
            File.WriteAllText(t.P("a.txt"), "alt");
            var ex = Assert.Throws<FsException>(() => fs.Create(t.P("a.txt"), false));
            Assert.Equal(FsError.AlreadyExists, ex.Error);
            Assert.Equal("alt", File.ReadAllText(t.P("a.txt")));
        }

        [Fact]
        public void Create_Overwrite_Truncates()
        {
            using var t = new TempDir();
            File.WriteAllText(t.P("a.txt"), "alt und lang");
            using (var s = fs.Create(t.P("a.txt"), true)) s.WriteByte((byte)'n');
            Assert.Equal("n", File.ReadAllText(t.P("a.txt")));
        }

        [Fact]
        public void CreateFile_And_CreateDirectory_FailOnExistingName()
        {
            using var t = new TempDir();
            fs.CreateFile(t.P("x"));
            Assert.Equal(0, new FileInfo(t.P("x")).Length);
            Assert.Equal(FsError.AlreadyExists, Assert.Throws<FsException>(() => fs.CreateFile(t.P("x"))).Error);
            fs.CreateDirectory(t.P("d"));
            Assert.True(Directory.Exists(t.P("d")));
            Assert.Equal(FsError.AlreadyExists, Assert.Throws<FsException>(() => fs.CreateDirectory(t.P("d"))).Error);
        }

        [Fact]
        public void IsInUse_ExclusiveHandleElsewhere_True_FreeFalse()
        {
            using var t = new TempDir();
            string f = t.P("scan.pdf");
            File.WriteAllText(f, "x");
            Assert.False(fs.IsInUse(f));
            using (new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.True(fs.IsInUse(f));
            Assert.False(fs.IsInUse(f));
            var ex = Assert.Throws<FsException>(() => fs.IsInUse(t.P("fehlt.pdf")));
            Assert.Equal(FsError.NotFound, ex.Error);
        }

        [Fact]
        public void OpenRead_LockedFile_ThrowsInUse()
        {
            using var t = new TempDir();
            File.WriteAllText(t.P("a.txt"), "x");
            using var lockFile = new FileStream(t.P("a.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var ex = Assert.Throws<FsException>(() => fs.OpenRead(t.P("a.txt")));
            Assert.Equal(FsError.InUse, ex.Error);
        }

        [Fact]
        public void OpenRead_Missing_ThrowsNotFound()
        {
            using var t = new TempDir();
            Assert.Equal(FsError.NotFound, Assert.Throws<FsException>(() => fs.OpenRead(t.P("nix"))).Error);
        }

        [Fact]
        public void OpenRead_ReadsContent()
        {
            using var t = new TempDir();
            File.WriteAllText(t.P("a.txt"), "Grüße");
            using var s = fs.OpenRead(t.P("a.txt"));
            using var r = new StreamReader(s, Encoding.UTF8);
            Assert.Equal("Grüße", r.ReadToEnd());
        }

        [Fact]
        public void Delete_ReadOnlyFile_Works_And_NonEmptyDir_ThrowsNotEmpty()
        {
            using var t = new TempDir();
            File.WriteAllText(t.P("ro.txt"), "x");
            File.SetAttributes(t.P("ro.txt"), FileAttributes.ReadOnly);
            fs.DeleteFile(t.P("ro.txt"));
            Assert.False(File.Exists(t.P("ro.txt")));

            Directory.CreateDirectory(t.P("d"));
            File.WriteAllText(t.P("d\\x"), "x");
            Assert.Equal(FsError.NotEmpty, Assert.Throws<FsException>(() => fs.DeleteEmptyDirectory(t.P("d"))).Error);
            fs.DeleteFile(t.P("d\\x"));
            fs.DeleteEmptyDirectory(t.P("d"));
            Assert.False(Directory.Exists(t.P("d")));
        }

        [Fact]
        public void Stat_FileDirAndMissing()
        {
            using var t = new TempDir();
            File.WriteAllText(t.P("a.txt"), "abc");
            Directory.CreateDirectory(t.P("d"));
            var f = fs.Stat(t.P("a.txt"))!;
            Assert.Equal("a.txt", f.Name);
            Assert.Equal(3, f.Size);
            Assert.False(f.IsDir);
            Assert.True(fs.Stat(t.P("d"))!.IsDir);
            Assert.Null(fs.Stat(t.P("nix")));
            Assert.NotNull(fs.Stat(Path.GetPathRoot(t.Path)!));
        }

        [Fact]
        public void SetMetadata_SetsTimesAndAttributes()
        {
            using var t = new TempDir();
            File.WriteAllText(t.P("a.txt"), "x");
            Directory.CreateDirectory(t.P("d"));
            var mod = new DateTime(2020, 3, 4, 5, 6, 7, DateTimeKind.Utc);
            var cre = new DateTime(2019, 1, 2, 3, 4, 5, DateTimeKind.Utc);

            fs.SetMetadata(t.P("a.txt"), mod, cre, FileAttributes.ReadOnly | FileAttributes.Hidden);
            fs.SetMetadata(t.P("d"), mod, cre, null);

            var f = fs.Stat(t.P("a.txt"))!;
            Assert.Equal(mod, f.ModifiedUtc);
            Assert.Equal(cre, f.CreatedUtc);
            Assert.True(f.Attributes.HasFlag(FileAttributes.ReadOnly));
            Assert.True(f.IsHidden);
            var d = fs.Stat(t.P("d"))!;
            Assert.Equal(mod, d.ModifiedUtc);
            Assert.True(d.IsDir);

            fs.SetMetadata(t.P("a.txt"), mod, cre, FileAttributes.Normal);
            Assert.False(fs.Stat(t.P("a.txt"))!.Attributes.HasFlag(FileAttributes.ReadOnly));
        }

        [Fact]
        public void FreeSpace_Volume_Drives()
        {
            using var t = new TempDir();
            Assert.True(fs.FreeSpace(t.Path) > 0);
            Assert.True(fs.FreeSpace(t.P("gibt\\es\\nicht")) > 0);   // geht zum nächsten vorhandenen Ordner hoch
            Assert.True(fs.SameVolume(t.P("a"), t.P("b\\c")));
            string root = Path.GetPathRoot(t.Path)!;
            Assert.False(fs.IsNetwork(t.Path));
            Assert.True(fs.IsNetwork(@"\\server\share\x"));
            Assert.True(fs.IsNetwork(@"\\?\UNC\server\share\x"));
            Assert.False(fs.IsNetwork(@"\\?\C:\x"));

            var drives = fs.Drives();
            var mine = Assert.Single(drives, d => string.Equals(d.Root, root, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(DriveKind.Fixed, mine.Kind);
            Assert.True(mine.Total > 0 && mine.Free <= mine.Total);
        }

        [Fact]
        public void NameComparer_IgnoresCase()
        {
            Assert.True(fs.NameComparer.Equals("a.TXT", "A.txt"));
        }

        [Theory]
        [InlineData("a:b")]
        [InlineData("a\\b")]
        [InlineData("a/b")]
        [InlineData("a*b")]
        [InlineData("a?b")]
        [InlineData("a\"b")]
        [InlineData("a<b")]
        [InlineData("a>b")]
        [InlineData("a|b")]
        [InlineData("a\tb")]
        [InlineData("a\u0001b")]
        [InlineData("CON.txt")]
        [InlineData("con")]
        [InlineData("Nul.tar.gz")]
        [InlineData("COM1")]
        [InlineData("lpt9.x")]
        [InlineData("x.")]
        [InlineData("x ")]
        [InlineData("..")]
        [InlineData("")]
        [InlineData("   ")]
        public void ValidateName_Rejects(string name)
        {
            string? msg = fs.ValidateName(name);
            Assert.False(string.IsNullOrWhiteSpace(msg));
        }

        [Theory]
        [InlineData("Bericht 2026.pdf")]
        [InlineData("COM10")]
        [InlineData("CONSOLE.txt")]
        [InlineData("ä ö ü ß.txt")]
        [InlineData(".gitignore")]
        [InlineData("a b")]
        public void ValidateName_Accepts(string name) => Assert.Null(fs.ValidateName(name));

        [Fact]
        public void ValidateName_TooLong_Rejected()
        {
            Assert.Null(fs.ValidateName(new string('a', 255)));
            Assert.NotNull(fs.ValidateName(new string('a', 256)));
        }
    }
}
