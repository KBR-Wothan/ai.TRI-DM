using System;
using System.IO;
using System.Text;
using Xunit;

namespace Aitri.Platform.Windows.Tests
{
    public class SecretStoreTests
    {
        const string Value = "sk-test-Äöü-0123456789abcdefghij";

        [Fact]
        public void Secrets_SetGet_RoundTrip_FileNotPlaintext()
        {
            using var t = new TempDir();
            var store = new WinSecretStore(t.Path);
            store.Set("ki.anthropic", Value);

            Assert.Equal(Value, store.Get("ki.anthropic"));
            Assert.Equal(Value, new WinSecretStore(t.Path).Get("ki.anthropic"));   // frisch aus der Datei
            byte[] file = File.ReadAllBytes(t.P(WinSecretStore.FileName));
            Assert.DoesNotContain(Value, Encoding.UTF8.GetString(file));
            Assert.DoesNotContain(Value, Encoding.Unicode.GetString(file));
            Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes(Value)), Encoding.UTF8.GetString(file));
            Assert.Empty(Directory.GetFiles(t.Path, "*.tmp"));   // keine Reste
        }

        [Fact]
        public void Secrets_BrokenFile_KeptAsBackupBeforeRewrite()
        {
            using var t = new TempDir();
            string file = t.P(WinSecretStore.FileName);
            byte[] broken = { 0xFF, 0x00, 0x13, 0x37 };
            File.WriteAllBytes(file, broken);
            var store = new WinSecretStore(t.Path);
            Assert.Null(store.Get("ki.a"));
            Assert.Empty(Directory.GetFiles(t.Path, WinSecretStore.FileName + ".defekt-*"));   // Lesen sichert nichts

            store.Set("ki.a", "eins");
            Assert.Equal("eins", store.Get("ki.a"));
            string backup = Assert.Single(Directory.GetFiles(t.Path, WinSecretStore.FileName + ".defekt-*"));
            Assert.Equal(broken, File.ReadAllBytes(backup));

            // noch einmal kaputt (in derselben Sekunde): eine zweite Sicherung, die erste bleibt
            File.WriteAllText(file, "[\"kein Objekt\"]");
            store.Set("ki.b", "zwei");
            Assert.Equal(2, Directory.GetFiles(t.Path, WinSecretStore.FileName + ".defekt-*").Length);
            Assert.Equal(broken, File.ReadAllBytes(backup));
            Assert.Equal("zwei", store.Get("ki.b"));
        }

        [Fact]
        public void Secrets_LockHeldElsewhere_SetFailsAfterWaiting_FileUnchanged()
        {
            using var t = new TempDir();
            var store = new WinSecretStore(t.Path);
            store.Set("ki.a", "eins");
            string file = t.P(WinSecretStore.FileName);
            byte[] before = File.ReadAllBytes(file);
            using (new FileStream(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                var ex = Assert.Throws<FsException>(() => store.Set("ki.b", "zwei"));
                Assert.False(string.IsNullOrEmpty(ex.Message));
                Assert.Equal("eins", store.Get("ki.a"));   // Lesen braucht die Sperre nicht
            }
            Assert.Equal(before, File.ReadAllBytes(file));
        }

        [Fact]
        public async System.Threading.Tasks.Task Secrets_TwoStoresWritingAtOnce_NoValueLost()
        {
            using var t = new TempDir();
            var a = new WinSecretStore(t.Path);
            var b = new WinSecretStore(t.Path);   // wie ein zweiter Prozess: eigene Sperre im Speicher
            var tasks = new System.Collections.Generic.List<System.Threading.Tasks.Task>();
            for (int i = 0; i < 15; i++)
            {
                int n = i;
                tasks.Add(System.Threading.Tasks.Task.Run(() => a.Set("a." + n, "A" + n), TestContext.Current.CancellationToken));
                tasks.Add(System.Threading.Tasks.Task.Run(() => b.Set("b." + n, "B" + n), TestContext.Current.CancellationToken));
            }
            await System.Threading.Tasks.Task.WhenAll(tasks);
            var check = new WinSecretStore(t.Path);
            for (int i = 0; i < 15; i++)
            {
                Assert.Equal("A" + i, check.Get("a." + i));
                Assert.Equal("B" + i, check.Get("b." + i));
            }
            Assert.Empty(Directory.GetFiles(t.Path, "*.tmp"));
        }

        [Fact]
        public void Secrets_SetNull_Removes()
        {
            using var t = new TempDir();
            var store = new WinSecretStore(t.Path);
            store.Set("ki.a", "eins");
            store.Set("ki.b", "zwei");
            store.Set("ki.a", null);

            Assert.Null(store.Get("ki.a"));
            Assert.Equal("zwei", store.Get("ki.b"));
            Assert.Null(new WinSecretStore(t.Path).Get("ki.a"));
            Assert.Equal("zwei", new WinSecretStore(t.Path).Get("ki.b"));
            store.Set("ki.gibt-es-nicht", null);   // Löschen von etwas Fehlendem ist kein Fehler
        }

        [Fact]
        public void Secrets_Overwrite_KeepsOnlyNewValue()
        {
            using var t = new TempDir();
            var store = new WinSecretStore(t.Path);
            store.Set("ki.a", "alt");
            store.Set("ki.a", "neu");
            Assert.Equal("neu", store.Get("ki.a"));
        }

        [Fact]
        public void Secrets_OtherUserScopeUnreadable_ReturnsNull()
        {
            using var t = new TempDir();
            string file = t.P(WinSecretStore.FileName);

            // kaputte Datei: kein Wert, keine Ausnahme
            File.WriteAllBytes(file, new byte[] { 0xFF, 0x00, 0x13, 0x37 });
            Assert.Null(new WinSecretStore(t.Path).Get("ki.a"));

            // lesbares Format, aber Werte eines anderen Benutzers (für diesen nicht zu entschlüsseln) oder unsinnig
            byte[] foreign = new byte[200];
            new Random(1).NextBytes(foreign);
            File.WriteAllText(file, "{\"ki.a\":\"" + Convert.ToBase64String(foreign) + "\",\"ki.b\":\"kein base64!\",\"ki.c\":42}");
            var store = new WinSecretStore(t.Path);
            Assert.Null(store.Get("ki.a"));
            Assert.Null(store.Get("ki.b"));
            Assert.Null(store.Get("ki.c"));

            // Speichern geht trotzdem; fremde Einträge bleiben unangetastet
            store.Set("ki.d", "vier");
            Assert.Equal("vier", store.Get("ki.d"));
            Assert.Contains(Convert.ToBase64String(foreign), File.ReadAllText(file));
        }

        [Fact]
        public void Secrets_ValueBoundToName_SwappedEntryUnreadable()
        {
            using var t = new TempDir();
            var store = new WinSecretStore(t.Path);
            store.Set("ki.a", Value);
            string file = t.P(WinSecretStore.FileName);
            File.WriteAllText(file, File.ReadAllText(file).Replace("\"ki.a\"", "\"ki.b\""));
            Assert.Null(store.Get("ki.b"));
        }

        [Fact]
        public void Secrets_MissingFolder_GetNull_SetCreatesIt()
        {
            using var t = new TempDir();
            string dir = t.P("Einstellungen");
            var store = new WinSecretStore(dir);
            Assert.Null(store.Get("ki.a"));
            store.Set("ki.a", null);
            Assert.False(Directory.Exists(dir));   // Löschen legt nichts an
            store.Set("ki.a", "x");
            Assert.Equal("x", new WinSecretStore(dir).Get("ki.a"));
        }

        [Fact]
        public void Secrets_FileLocked_GetNull_SetThrowsAndKeepsFile()
        {
            using var t = new TempDir();
            var store = new WinSecretStore(t.Path);
            store.Set("ki.a", "eins");
            string file = t.P(WinSecretStore.FileName);
            byte[] before = File.ReadAllBytes(file);
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.Null(store.Get("ki.a"));
                Assert.Throws<FsException>(() => store.Set("ki.b", "zwei"));
            }
            Assert.Equal(before, File.ReadAllBytes(file));
            Assert.Equal("eins", store.Get("ki.a"));
        }
    }
}
