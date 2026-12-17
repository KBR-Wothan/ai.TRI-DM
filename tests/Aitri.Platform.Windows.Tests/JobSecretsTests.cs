using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Xunit;

namespace Aitri.Platform.Windows.Tests
{
    /// <summary>
    /// Kennwort je Job (<see cref="WinJobSecrets"/>): DPAPI für den Benutzer mit eigener Entropie, „fehlt“ und „nicht lesbar“ getrennt, atomar
    /// geschrieben. Die Kennwörter der Tests sind erfunden; keines erscheint in einer Meldung.
    /// </summary>
    public class JobSecretsTests
    {
        const string Password = "TESTA-TESTB-TESTC-TESTD-TESTE-TESTF";

        /// <summary>Die Datei des angemeldeten Benutzers:         static string PassFile(string dir, Guid id) => Path.Combine(dir, id.ToString("N") + ".pass");lt;JobId        static string PassFile(string dir, Guid id) => Path.Combine(dir, id.ToString("N") + ".pass");gt;.        static string PassFile(string dir, Guid id) => Path.Combine(dir, id.ToString("N") + ".pass");lt;Benutzerschlüssel        static string PassFile(string dir, Guid id) => Path.Combine(dir, id.ToString("N") + ".pass");gt;.pass (Schlussprüfung B-I2).</summary>
        static string PassFile(string dir, Guid id) =>
            Path.Combine(dir, id.ToString("N") + "." + WinJobSecrets.UserKey(WindowsIdentity.GetCurrent().User!.Value) + ".pass");

        [Fact]
        public void Secrets_WriteRead_Ok()
        {
            using var t = new TempDir();
            string dir = t.P("kennwort");   // fehlt noch: Write legt ihn an
            var id = Guid.NewGuid();
            new WinJobSecrets(dir).Write(id, Password);

            JobSecret s = new WinJobSecrets(dir).Read(id);
            Assert.Equal(SecretState.Ok, s.State);
            Assert.Equal(Password, s.Value);
            Assert.True(File.Exists(PassFile(dir, id)));

            // ersetzen
            new WinJobSecrets(dir).Write(id, "anderes-kennwort-1");
            Assert.Equal("anderes-kennwort-1", new WinJobSecrets(dir).Read(id).Value);

            // ein anderer Job liest nichts davon
            Assert.Equal(SecretState.Missing, new WinJobSecrets(dir).Read(Guid.NewGuid()).State);

            new WinJobSecrets(dir).Delete(id);
            Assert.False(File.Exists(PassFile(dir, id)));
            new WinJobSecrets(dir).Delete(id);                    // fehlt: nichts
            new WinJobSecrets(t.P("gibt-es-nicht")).Delete(id);   // Ordner fehlt: nichts
        }

        [Fact]
        public void Secrets_NoFile_Missing()
        {
            using var t = new TempDir();
            JobSecret s = new WinJobSecrets(t.Path).Read(Guid.NewGuid());
            Assert.Equal(SecretState.Missing, s.State);
            Assert.Null(s.Value);
            Assert.Equal(SecretState.Missing, new WinJobSecrets(t.P("gibt-es-nicht")).Read(Guid.NewGuid()).State);
        }

        [Fact]
        public void Secrets_GarbageFile_Unreadable()
        {
            using var t = new TempDir();
            var id = Guid.NewGuid();
            File.WriteAllText(PassFile(t.Path, id), "kein Base64 !!!");
            JobSecret s = new WinJobSecrets(t.Path).Read(id);
            Assert.Equal(SecretState.Unreadable, s.State);
            Assert.Null(s.Value);

            File.WriteAllText(PassFile(t.Path, id), Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5 }));
            Assert.Equal(SecretState.Unreadable, new WinJobSecrets(t.Path).Read(id).State);

            File.WriteAllBytes(PassFile(t.Path, id), Array.Empty<byte>());
            Assert.Equal(SecretState.Unreadable, new WinJobSecrets(t.Path).Read(id).State);
        }

        /// <summary>Review 1: eine Datei, die mit DPAPI, aber der Entropie des ArchiveManagers geschrieben wurde, ist „nicht lesbar“, nie „fehlt“,
        /// und das Lesen ändert sie nicht.</summary>
        [Fact]
        public void Secrets_OtherEntropy_Unreadable()
        {
            using var t = new TempDir();
            var id = Guid.NewGuid();
            byte[] blob = ProtectedData.Protect(Encoding.UTF8.GetBytes(Password), Encoding.UTF8.GetBytes("CSS ArchiveManager restic"),
                DataProtectionScope.CurrentUser);
            string file = PassFile(t.Path, id);
            File.WriteAllText(file, Convert.ToBase64String(blob), new UTF8Encoding(false));
            byte[] before = File.ReadAllBytes(file);
            DateTime written = File.GetLastWriteTimeUtc(file);

            JobSecret s = new WinJobSecrets(t.Path).Read(id);
            Assert.Equal(SecretState.Unreadable, s.State);
            Assert.Null(s.Value);
            Assert.Equal(before, File.ReadAllBytes(file));
            Assert.Equal(written, File.GetLastWriteTimeUtc(file));
            Assert.Single(Directory.GetFiles(t.Path));

            // dieselbe Datei unter der Id eines anderen Jobs (andere Entropie): ebenso nicht lesbar
            var other = Guid.NewGuid();
            new WinJobSecrets(t.Path).Write(other, Password);
            File.Copy(PassFile(t.Path, other), file, true);
            Assert.Equal(SecretState.Unreadable, new WinJobSecrets(t.Path).Read(id).State);
        }

        [Fact]
        public void Secrets_LockedFile_IOException()
        {
            using var t = new TempDir();
            var id = Guid.NewGuid();
            var secrets = new WinJobSecrets(t.Path);
            secrets.Write(id, Password);
            string file = PassFile(t.Path, id);
            byte[] before = File.ReadAllBytes(file);
            using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                IOException ex = Assert.ThrowsAny<IOException>(() => secrets.Read(id));
                Assert.DoesNotContain(Password, ex.ToString());
                ex = Assert.ThrowsAny<IOException>(() => secrets.Write(id, "neues-kennwort-12"));
                Assert.DoesNotContain("neues-kennwort-12", ex.ToString());
                Assert.ThrowsAny<IOException>(() => secrets.Delete(id));
            }
            Assert.Equal(before, File.ReadAllBytes(file));
            Assert.Single(Directory.GetFiles(t.Path));   // keine Zwischendatei liegen geblieben
            Assert.Equal(Password, secrets.Read(id).Value);
        }

        [Fact]
        public void Secrets_Write_AtomicNoTemp_NoPlaintext()
        {
            using var t = new TempDir();
            var id = Guid.NewGuid();
            var secrets = new WinJobSecrets(t.Path);
            secrets.Write(id, Password);
            secrets.Write(id, Password);   // ersetzt: ebenso ohne Reste

            string file = Assert.Single(Directory.GetFiles(t.Path));
            Assert.Equal(PassFile(t.Path, id), file);
            byte[] content = File.ReadAllBytes(file);
            Assert.DoesNotContain(Password, Encoding.UTF8.GetString(content));
            Assert.DoesNotContain(Password, Encoding.Unicode.GetString(content));
            Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes(Password)), Encoding.UTF8.GetString(content));
        }

        /// <summary>Ein Blob, der zu einem leeren Text entschlüsselt (die richtige Entropie, aber kein Kennwort), ist „nicht lesbar“, nie
        /// ein leeres Kennwort.</summary>
        [Fact]
        public void Secrets_EmptyPlaintext_Unreadable()
        {
            using var t = new TempDir();
            var id = Guid.NewGuid();
            byte[] blob = ProtectedData.Protect(Array.Empty<byte>(), Encoding.UTF8.GetBytes("ai.TRI job password:" + id.ToString("N")),
                DataProtectionScope.CurrentUser);
            File.WriteAllText(PassFile(t.Path, id), Convert.ToBase64String(blob), new UTF8Encoding(false));
            JobSecret s = new WinJobSecrets(t.Path).Read(id);
            Assert.Equal(SecretState.Unreadable, s.State);
            Assert.Null(s.Value);
        }

        /// <summary>Delete entfernt auch liegen gebliebene Zwischendateien dieses Jobs (abgebrochenes Schreiben), nicht die eines anderen.</summary>
        [Fact]
        public void Secrets_Delete_RemovesLeftoverTemp()
        {
            using var t = new TempDir();
            var id = Guid.NewGuid();
            var other = Guid.NewGuid();
            var secrets = new WinJobSecrets(t.Path);
            secrets.Write(id, Password);
            secrets.Write(other, Password);
            string leftover = PassFile(t.Path, id) + "." + Guid.NewGuid().ToString("N") + ".tmp";
            string otherLeftover = PassFile(t.Path, other) + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(leftover, "rest");
            File.WriteAllText(otherLeftover, "rest");

            secrets.Delete(id);
            Assert.False(File.Exists(PassFile(t.Path, id)));
            Assert.False(File.Exists(leftover));
            Assert.True(File.Exists(otherLeftover));
            Assert.True(File.Exists(PassFile(t.Path, other)));

            // nur noch eine Zwischendatei, keine Kennwortdatei: auch sie verschwindet
            File.WriteAllText(leftover, "rest");
            secrets.Delete(id);
            Assert.False(File.Exists(leftover));
        }

        [Fact]
        public void Secrets_Write_EmptyPassword_Refused_NothingWritten()
        {
            using var t = new TempDir();
            var secrets = new WinJobSecrets(t.Path);
            Assert.Throws<ArgumentException>(() => secrets.Write(Guid.NewGuid(), ""));
            Assert.Empty(Directory.GetFiles(t.Path));
        }

        /// <summary>Schlussprüfung B-I2: gemeinsamer (portabler) Einstellungsort – je Windows-Benutzer eine eigene Datei. Gibt Benutzer B das
        /// Kennwort ein, bleibt die Datei von A unverändert; B sieht A's Datei nicht („fehlt“, nicht „nicht lesbar“). Löschen des Jobs nimmt
        /// beide Dateien mit, nicht die eines anderen Jobs.</summary>
        [Fact]
        public void Secrets_TwoUserKeys_TwoFiles_NeverOverwritten()
        {
            using var t = new TempDir();
            var id = Guid.NewGuid();
            var a = new WinJobSecrets(t.Path, "S-1-5-21-1000-1000-1000-1001");
            var b = new WinJobSecrets(t.Path, "S-1-5-21-1000-1000-1000-1002");
            Assert.NotEqual(WinJobSecrets.UserKey("S-1-5-21-1000-1000-1000-1001"), WinJobSecrets.UserKey("S-1-5-21-1000-1000-1000-1002"));
            Assert.Equal(WinJobSecrets.UserKey("S-1-5-21-1000-1000-1000-1001"), WinJobSecrets.UserKey("s-1-5-21-1000-1000-1000-1001"));   // stabil
            Assert.Matches("^[0-9a-f]{16}$", WinJobSecrets.UserKey("S-1-5-21-1000-1000-1000-1001"));

            a.Write(id, Password);
            string fileA = Assert.Single(Directory.GetFiles(t.Path));
            byte[] before = File.ReadAllBytes(fileA);
            DateTime written = File.GetLastWriteTimeUtc(fileA);
            Assert.Equal(SecretState.Missing, b.Read(id).State);

            b.Write(id, "kennwort-von-b-12");
            Assert.Equal(2, Directory.GetFiles(t.Path).Length);
            Assert.Equal(before, File.ReadAllBytes(fileA));
            Assert.Equal(written, File.GetLastWriteTimeUtc(fileA));
            Assert.Equal(Password, a.Read(id).Value);
            Assert.Equal("kennwort-von-b-12", b.Read(id).Value);
            Assert.Equal(id.ToString("N") + "." + WinJobSecrets.UserKey("S-1-5-21-1000-1000-1000-1001") + ".pass", Path.GetFileName(fileA));
            Assert.True(File.Exists(Path.Combine(t.Path, id.ToString("N") + "." + WinJobSecrets.UserKey("S-1-5-21-1000-1000-1000-1002") + ".pass")));
            Assert.DoesNotContain("S-1-5-21", string.Join("|", Directory.GetFiles(t.Path)));   // die SID steht nicht im Dateinamen

            // ein anderer Job desselben Ordners bleibt beim Löschen
            var other = Guid.NewGuid();
            a.Write(other, Password);
            b.Delete(id);
            Assert.Equal(SecretState.Missing, a.Read(id).State);
            Assert.Equal(SecretState.Missing, b.Read(id).State);
            Assert.Equal(Password, a.Read(other).Value);
            Assert.Single(Directory.GetFiles(t.Path));
        }
    }
}
