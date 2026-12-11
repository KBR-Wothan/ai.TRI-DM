using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Ordner/Datei anlegen und Umbenennen am echten Dateisystem. In der Sprach-Sammlung, weil Meldungen verglichen werden.</summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class FileOpsTests
    {
        public FileOpsTests() => L.Init("de");   // Sprache selbst setzen: die Reihenfolge der Klassen in der Sammlung ist nicht fest

        static readonly IFileSystem Fs = TestPlatform.Windows().Fs;

        static string[] Names(string dir)
            => Directory.EnumerateFileSystemEntries(dir).Select(p => Path.GetFileName(p)!).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        static string Exists(string name) => L.F("„{0}“ gibt es hier schon.", name);

        /// <summary>Review Focus 4: nur Groß-/Kleinschreibung ändern ist kein Konflikt.</summary>
        [Fact]
        public void Rename_CaseOnly_NoConflict()
        {
            using var t = new TempTree("aitri-ops-");
            string p = t.File("bericht.pdf", "inhalt");

            Assert.Null(FileOps.Rename(Fs, p, "Bericht.pdf"));

            Assert.Equal(new[] { "Bericht.pdf" }, Names(t.Root));
            Assert.Equal("inhalt", File.ReadAllText(t.P("Bericht.pdf")));
        }

        [Fact]
        public void Rename_ToExistingName_ReturnsMessage()
        {
            using var t = new TempTree("aitri-ops-");
            string a = t.File("a.txt", "a");
            t.File("b.txt", "b");
            t.Dir("Ordner");

            Assert.Equal(Exists("b.txt"), FileOps.Rename(Fs, a, "b.txt"));
            Assert.Equal(Exists("B.TXT"), FileOps.Rename(Fs, a, "B.TXT"));
            Assert.Equal(Exists("ordner"), FileOps.Rename(Fs, a, "ordner"));

            Assert.Equal(new[] { "Ordner", "a.txt", "b.txt" }, Names(t.Root));
            Assert.Equal("a", File.ReadAllText(a));
            Assert.Equal("b", File.ReadAllText(t.P("b.txt")));
        }

        [Fact]
        public void Rename_InvalidName_ReturnsValidateMessage()
        {
            using var t = new TempTree("aitri-ops-");
            string a = t.File("a.txt", "a");

            foreach (string name in new[] { "a:b", "", "x/y", "ende.", "CON.txt" })
            {
                string? expected = Fs.ValidateName(name);
                Assert.NotNull(expected);
                Assert.Equal(expected, FileOps.Rename(Fs, a, name));
            }
            Assert.Equal(new[] { "a.txt" }, Names(t.Root));
        }

        [Fact]
        public void Rename_NewName_And_SameName()
        {
            using var t = new TempTree("aitri-ops-");
            string a = t.File("a.txt", "a");
            string d = t.Dir("Ordner");

            Assert.Null(FileOps.Rename(Fs, a, "c.txt"));
            Assert.Null(FileOps.Rename(Fs, d, "Neuer Name"));
            Assert.Null(FileOps.Rename(Fs, t.P("c.txt"), "c.txt"));         // unverändert: nichts zu tun

            Assert.Equal(new[] { "Neuer Name", "c.txt" }, Names(t.Root));
            Assert.Equal(L.T("Nicht (mehr) vorhanden"), FileOps.Rename(Fs, t.P("fehlt.txt"), "x.txt"));
        }

        [Fact]
        public void CreateFolder_Existing_ReturnsMessage()
        {
            using var t = new TempTree("aitri-ops-");
            t.Dir("Ordner");
            t.File("datei.txt", "x");

            Assert.Equal(Exists("Ordner"), FileOps.CreateFolder(Fs, t.Root, "Ordner"));
            Assert.Equal(Exists("DATEI.TXT"), FileOps.CreateFolder(Fs, t.Root, "DATEI.TXT"));
            Assert.Equal(Exists("ordner"), FileOps.CreateFile(Fs, t.Root, "ordner"));
            Assert.Equal(Exists("datei.txt"), FileOps.CreateFile(Fs, t.Root, "datei.txt"));

            Assert.Equal(new[] { "Ordner", "datei.txt" }, Names(t.Root));
            Assert.Equal("x", File.ReadAllText(t.P("datei.txt")));
        }

        [Fact]
        public void CreateFolder_And_CreateFile_New()
        {
            using var t = new TempTree("aitri-ops-");

            Assert.Null(FileOps.CreateFolder(Fs, t.Root, "Neu"));
            Assert.Null(FileOps.CreateFile(Fs, t.P("Neu"), "leer.txt"));

            Assert.True(Directory.Exists(t.P("Neu")));
            Assert.Equal(0, new FileInfo(t.P("Neu/leer.txt")).Length);
            Assert.Equal(L.T("Nicht (mehr) vorhanden"), FileOps.CreateFile(Fs, t.P("fehlt"), "x.txt"));
        }

        [Fact]
        public void Create_InvalidName_ReturnsMessage_NothingCreated()
        {
            using var t = new TempTree("aitri-ops-");

            Assert.Equal(Fs.ValidateName("a?b"), FileOps.CreateFolder(Fs, t.Root, "a?b"));
            Assert.Equal(Fs.ValidateName("a?b"), FileOps.CreateFile(Fs, t.Root, "a?b"));
            Assert.Empty(Names(t.Root));

            // Pfade statt Namen werden auch abgelehnt, wenn das Dateisystem den Namen selbst nicht prüft (FakeFileSystem legt nichts an)
            var fake = new FakeFileSystem();
            string sep = Path.DirectorySeparatorChar.ToString();
            foreach (string name in new[] { "a" + sep + "b", "..", ".", sep + "x" })
            {
                Assert.NotNull(FileOps.CreateFolder(fake, t.Root, name));
                Assert.NotNull(FileOps.CreateFile(fake, t.Root, name));
                Assert.NotNull(FileOps.Rename(fake, t.P("a.txt"), name));
            }
        }
    }
}
