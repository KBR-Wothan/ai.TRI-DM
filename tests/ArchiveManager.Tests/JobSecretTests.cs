using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace ToxArchiv.Tests
{
    [Collection("BackupPaths")]
    public class JobSecretTests : IDisposable
    {
        readonly TestDir dir = new TestDir();
        public JobSecretTests() { BackupPaths.DataDirOverride = dir.Path; }
        public void Dispose() { BackupPaths.DataDirOverride = TestData.Default; dir.Dispose(); }

        string PassFile(string id) { return Path.Combine(dir.Path, "kennwort", id + ".pass"); }

        [Fact]
        public void JobSecret_WriteRead_RoundTrip()
        {
            const string pw = "Ä \"x\" %PATH% $1 a";   // ein vorhandenes Kennwort darf beliebige Zeichen enthalten (Verbinden)
            JobSecret.Write("j1", pw);
            Assert.Equal(pw, JobSecret.Read("j1"));
            Assert.False(JobSecret.Lost("j1"));
            JobSecret.Write("j1", "ganz-anderes-Kennwort");   // ersetzt
            Assert.Equal("ganz-anderes-Kennwort", JobSecret.Read("j1"));
            Assert.Null(JobSecret.Read("j2"));
            // kein Zwischenstand bleibt liegen
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(PassFile("j1"))));
        }

        [Fact]
        public void Read_MissingFile_Null()
        {
            Assert.Null(JobSecret.Read("gibtsnicht"));
            Assert.False(JobSecret.Lost("gibtsnicht"));
        }

        [Fact]
        public void Read_Garbage_Null_AndLost()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PassFile("j1")));
            File.WriteAllText(PassFile("j1"), "das ist kein geschuetzter Inhalt");
            Assert.Null(JobSecret.Read("j1"));
            Assert.True(JobSecret.Lost("j1"));
            File.WriteAllText(PassFile("j1"), Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5 }));
            Assert.Null(JobSecret.Read("j1"));
            Assert.True(JobSecret.Lost("j1"));
        }

        [Fact]
        public void File_DoesNotContainPasswordInClear()
        {
            const string pw = "KlartextKennwort-4711";
            JobSecret.Write("j1", pw);
            byte[] raw = File.ReadAllBytes(PassFile("j1"));
            Assert.DoesNotContain(pw, Encoding.UTF8.GetString(raw));
            Assert.DoesNotContain(pw, Encoding.Unicode.GetString(raw));
            Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes(pw)), Encoding.UTF8.GetString(raw));
        }

        [Fact]
        public void FreshDataDir_NoKennwortFolder_ReadLostDeleteAreHarmless()
        {
            Assert.False(Directory.Exists(Path.Combine(dir.Path, "kennwort")));
            Assert.Null(JobSecret.Read("j1"));
            Assert.False(JobSecret.Lost("j1"));
            JobSecret.Delete("j1");
            JobSecret.ApplyPending(new BackupJob { Id = "j1" });
        }

        [Fact]
        public void Write_Failure_LeavesNoTempFile()
        {
            Assert.Throws<ArgumentException>(() => JobSecret.Write("j1", ""));
            JobSecret.Write("j1", "abcdefghijkl");
            // Zielname ist ein Ordner: das Ersetzen scheitert, die Zwischendatei darf nicht liegen bleiben
            File.Delete(PassFile("j1"));
            Directory.CreateDirectory(PassFile("j1"));
            Assert.ThrowsAny<Exception>(() => JobSecret.Write("j1", "abcdefghijkl"));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(PassFile("j1")), "*.tmp"));
        }

        [Fact]
        public void Delete_RemovesFile_AndIsHarmlessWhenMissing()
        {
            JobSecret.Write("j1", "abcdefghijkl");
            JobSecret.Delete("j1");
            Assert.False(File.Exists(PassFile("j1")));
            JobSecret.Delete("j1");
            JobSecret.Delete("nie-da");
        }

        [Fact]
        public void Generate_Format()
        {
            string a = JobSecret.Generate(), b = JobSecret.Generate();
            Assert.Matches(new Regex(@"^([A-HJ-NP-Z2-9]{5}-){5}[A-HJ-NP-Z2-9]{5}$"), a);
            Assert.Matches(new Regex(@"^([A-HJ-NP-Z2-9]{5}-){5}[A-HJ-NP-Z2-9]{5}$"), b);
            Assert.NotEqual(a, b);
            Assert.Null(JobSecret.EntryError(a));
        }

        [Fact]
        public void EntryError_Cases()
        {
            Assert.NotNull(JobSecret.EntryError("kurz"));
            Assert.NotNull(JobSecret.EntryError(null));
            Assert.NotNull(JobSecret.EntryError(" abcdefghijkl"));
            Assert.NotNull(JobSecret.EntryError("abcdefghijkl "));
            Assert.NotNull(JobSecret.EntryError("abcdefghijkl\t"));
            Assert.NotNull(JobSecret.EntryError("abcdef\nghijkl"));
            Assert.NotNull(JobSecret.EntryError("abcdef\u0000ghijkl"));
            Assert.Null(JobSecret.EntryError("abcdefghijkl"));
            Assert.Null(JobSecret.EntryError("a \"x\" %PATH% $1 & ^b"));   // Leerzeichen innen und Sonderzeichen sind erlaubt
            Assert.Null(JobSecret.EntryError("abc def ghi jkl"));
            Assert.Null(JobSecret.EntryError("!\"#$%&'()*+,-./:;<=>?@[\\]^_`{|}~"));   // alle druckbaren ASCII-Zeichen
            // Umlaute und andere Nicht-ASCII-Zeichen: nicht sicher an der Konsole von restic einzutippen
            Assert.NotNull(JobSecret.EntryError("abcdefghijkÄ"));
            Assert.NotNull(JobSecret.EntryError("Ä \"x\" %PATH% $1 a"));
            Assert.NotNull(JobSecret.EntryError("abcdefghijkß"));
            Assert.NotNull(JobSecret.EntryError("abcdefghijk€"));
        }

        [Fact]
        public void ApplyPending_WritesPassword_ClearsField()
        {
            var job = new BackupJob { Id = "j1", PendingPassword = "ein-Kennwort-123" };
            job.Targets.Add(new BackupTarget { Mode = StoreMode.Encrypted });
            JobSecret.ApplyPending(job);
            Assert.Null(job.PendingPassword);
            Assert.Equal("ein-Kennwort-123", JobSecret.Read("j1"));
            JobSecret.ApplyPending(job);   // nichts gesetzt: nichts ändert sich
            Assert.Equal("ein-Kennwort-123", JobSecret.Read("j1"));
        }

        [Fact]
        public void ApplyPending_NoEncryptedTarget_WritesNothing()
        {
            // ein verschlüsseltes Ziel hinzugefügt und vor dem Speichern wieder entfernt: keine Kennwortdatei
            var job = new BackupJob { Id = "j1", PendingPassword = "ein-Kennwort-123" };
            job.Targets.Add(new BackupTarget { Mode = StoreMode.TimeTravel });
            JobSecret.ApplyPending(job);
            Assert.Null(job.PendingPassword);
            Assert.Null(JobSecret.Read("j1"));
            Assert.False(File.Exists(PassFile("j1")));
        }
    }
}
