using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    [Collection("BackupPaths")]
    public class RcloneConfigTests : IDisposable
    {
        readonly TestDir dir = new TestDir();
        readonly string data;

        public RcloneConfigTests()
        {
            data = Path.Combine(dir.Path, "daten");
            BackupPaths.DataDirOverride = data;
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
        }

        public void Dispose()
        {
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            dir.Dispose();
        }

        static string Recorded(string name)
        {
            return File.ReadAllText(Path.Combine(TestEnv.RepoRoot, "tests", "Aitri.Resilienz.Tests", "Data", name));
        }

        [Fact]
        public void Password_IsCreatedOnce_AndStoredProtected()
        {
            string a = RcloneConfig.Password();
            string b = RcloneConfig.Password();
            Assert.False(string.IsNullOrEmpty(a));
            Assert.True(a == b, "Kennwort ist nicht stabil");
            string file = Path.Combine(data, "rclone.pass");
            Assert.True(File.Exists(file));
            Assert.False(File.ReadAllText(file).Contains(a), "Kennwort liegt im Klartext in rclone.pass");
            Assert.False(RcloneConfig.PasswordLost());
        }

        [Fact]
        public void Password_EncryptedConfig_Undecryptable_ReturnsNull_PasswordLost()
        {
            MakeEncryptedAliasConfig();
            string file = Path.Combine(data, "rclone.pass");
            File.WriteAllText(file, "das ist kein DPAPI-Inhalt");
            string conf = File.ReadAllText(RcloneConfig.FilePath);
            Assert.Null(RcloneConfig.Password());
            Assert.True(RcloneConfig.PasswordLost());
            Assert.Equal("das ist kein DPAPI-Inhalt", File.ReadAllText(file));   // unlesbare Datei bleibt unangetastet
            Assert.Equal(conf, File.ReadAllText(RcloneConfig.FilePath));
        }

        [Fact]
        public void Password_EncryptedConfig_FileDeleted_ReturnsNull_PasswordLost_WritesNothing()
        {
            MakeEncryptedAliasConfig();
            string file = Path.Combine(data, "rclone.pass");
            File.Delete(file);
            Assert.Null(RcloneConfig.Password());
            Assert.True(RcloneConfig.PasswordLost());
            Assert.False(File.Exists(file));
        }

        [Fact]
        public void Password_PlainConfig_Undecryptable_IsReplaced_NotLost()
        {
            RcloneConfig.Begin("t", "alias", new Dictionary<string, string> { { "remote", dir.Path } }, new Progress());
            File.WriteAllText(Path.Combine(data, "rclone.pass"), "das ist kein DPAPI-Inhalt");
            Assert.False(RcloneConfig.PasswordLost());
            string pw = RcloneConfig.Password();
            Assert.False(string.IsNullOrEmpty(pw));
            Assert.Equal(pw, RcloneConfig.Password());
            RcloneConfig.EnsureEncrypted();   // geht wieder
            Assert.True(RcloneConfig.IsEncrypted());
        }

        void MakeEncryptedAliasConfig()
        {
            var s = RcloneConfig.Begin("t", "alias", new Dictionary<string, string> { { "remote", dir.Path } }, new Progress());
            Assert.True(s.Done && !s.Failed, s.Error);
            RcloneConfig.EnsureEncrypted();
            Assert.True(RcloneConfig.IsEncrypted());
        }

        [Fact]
        public void ForLocal_Works_WhileCloudConfigIsEncrypted_AndPasswordLost()
        {
            MakeEncryptedAliasConfig();
            File.Delete(Path.Combine(data, "rclone.pass"));
            Assert.True(RcloneConfig.PasswordLost());
            dir.Make(@"src\a.txt", "eins");
            var rc = Rclone.ForLocal();
            var r = rc.Run(new List<string> { "lsjson", Path.Combine(dir.Path, "src") }, new Progress());
            Assert.Equal(0, r.ExitCode);
            Assert.Contains("a.txt", r.StdOut);
            Assert.Equal(RcloneConfig.LocalFilePath, Path.Combine(data, "rclone-lokal.conf"));
            // und For(Ziel) wählt die richtige Konfiguration
            Assert.NotEqual(0, Rclone.For(new BackupTarget { Kind = TargetKind.Dropbox }).Run(new List<string> { "listremotes" }, new Progress()).ExitCode);
            Assert.Equal(0, Rclone.For(new BackupTarget { Kind = TargetKind.Network }).Run(new List<string> { "listremotes" }, new Progress()).ExitCode);
        }

        [Fact]
        public void ResetLost_MovesConfig_AndRemovesPassword()
        {
            MakeEncryptedAliasConfig();
            File.Delete(Path.Combine(data, "rclone.pass"));
            RcloneConfig.ResetLost();
            Assert.False(File.Exists(Path.Combine(data, "rclone.pass")));
            Assert.False(File.Exists(RcloneConfig.FilePath));
            Assert.Single(Directory.GetFiles(data, "rclone.conf.verloren-*"));
            Assert.False(RcloneConfig.PasswordLost());
            Assert.NotNull(RcloneConfig.Password());
        }

        // M2: ResetLost löscht nichts – auch das (unlesbare) Kennwort wird nur beiseitegelegt
        [Fact]
        public void ResetLost_MovesUnreadablePasswordAside()
        {
            MakeEncryptedAliasConfig();
            File.WriteAllText(Path.Combine(data, "rclone.pass"), "das ist kein DPAPI-Inhalt");
            Assert.True(RcloneConfig.PasswordLost());
            RcloneConfig.ResetLost();
            Assert.False(File.Exists(Path.Combine(data, "rclone.pass")));
            var kept = Directory.GetFiles(data, "rclone.pass.verloren-*");
            Assert.Single(kept);
            Assert.Equal("das ist kein DPAPI-Inhalt", File.ReadAllText(kept[0]));
            Assert.Single(Directory.GetFiles(data, "rclone.conf.verloren-*"));
        }

        // M2: Ein Lesefehler (rclone.pass gerade gesperrt) ist kein Verlust: PasswordLost meldet ihn als Fehler, „Neu anmelden“
        // setzt nichts zurück – Konfiguration und Kennwort bleiben, wie sie sind
        [Fact]
        public void PasswordFileLocked_IsNotLost_ReloginResetsNothing()
        {
            MakeEncryptedAliasConfig();
            string pass = Path.Combine(data, "rclone.pass");
            string conf = File.ReadAllText(RcloneConfig.FilePath), pw = File.ReadAllText(pass);
            var a = new Account { Remote = "t", Name = "Test", Kind = TargetKind.Dropbox };
            using (new FileStream(pass, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.ThrowsAny<IOException>(() => RcloneConfig.PasswordLost());
                bool isNew;
                Assert.ThrowsAny<IOException>(() => TargetSetup.StartLogin(a, true, null, new Progress(), out isNew));
                var login = new CloudLogin(a, true, null, null);
                login.Start();
                Assert.Equal(LoginPhase.Failed, login.Phase);
                Assert.False(login.IsNew);
            }
            Assert.Equal(conf, File.ReadAllText(RcloneConfig.FilePath));
            Assert.Equal(pw, File.ReadAllText(pass));
            Assert.Empty(Directory.GetFiles(data, "*.verloren-*"));
            Assert.False(RcloneConfig.PasswordLost());
            Assert.Contains("t", RcloneConfig.Remotes());
        }

        [Fact]
        public void Begin_CloudType_EncryptsConfigBeforeFirstWrite()
        {
            var s = RcloneConfig.Begin("dropbox-test", "dropbox", null, new Progress());
            Assert.Equal("config_is_local", s.Name);
            Assert.Contains("RCLONE_ENCRYPT_V0", File.ReadAllText(RcloneConfig.FilePath));
            Assert.DoesNotContain("dropbox", File.ReadAllText(RcloneConfig.FilePath));
            Assert.Contains("dropbox-test", RcloneConfig.Remotes());
        }

        [Fact]
        public void Continue_Answer_IsNotOnCommandLine()
        {
            var s1 = RcloneConfig.Begin("od-test", "onedrive", null, new Progress());
            RcloneConfig.Continue("od-test", s1, "false", new Progress());
            var s = RcloneConfig.Continue("od-test", new ConfigStep { State = "*oauth-authorize,choose_type,," }, "GEHEIMES-TOKEN-4711", new Progress());
            Assert.NotEmpty(RcloneConfig.LastStepCalls);
            Assert.All(RcloneConfig.LastStepCalls, c => Assert.DoesNotContain("GEHEIMES", c));
            Assert.All(RcloneConfig.LastStepCalls, c => Assert.DoesNotContain("--result", c));
        }

        // Task 4 (R7). Ein Konto (sftp), dessen "ssh"-Befehl seine Umgebung in eine Datei schreibt: rclone startet ihn als
        // Kindprozess, so wie es bei der Anmeldung den Browser startet. Die Konfiguration ist verschlüsselt, ohne das Kennwort
        // lässt sie sich nicht lesen.
        string MakeChildDumpConfig(out string dump)
        {
            Directory.CreateDirectory(dir.Path);
            dump = Path.Combine(dir.Path, "kindumgebung.txt");
            string script = Path.Combine(dir.Path, "kind.cmd");
            File.WriteAllText(script, "@echo off\r\nset > \"" + dump + "\"\r\nexit /b 1\r\n");
            var s = RcloneConfig.Begin("kind", "sftp", new Dictionary<string, string> { { "host", "localhost" }, { "ssh", script } }, new Progress());
            Assert.True(s.Done && !s.Failed, s.Error);
            RcloneConfig.EnsureEncrypted();
            return RcloneConfig.Password();
        }

        [Fact]
        public void PasswordCommand_ChildEnvironment()
        {
            // Feststellung: Liest rclone das Kennwort über --password-command, setzt es RCLONE_CONFIG_PASS nicht selbst.
            string dump;
            string pw = MakeChildDumpConfig(out dump);
            string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe") + " /d /c echo %AITRI_TEST_PW%";
            var rc = new Rclone(BackupPaths.Rclone, RcloneConfig.FilePath, null);
            rc.ExtraEnv["AITRI_TEST_PW"] = pw;
            rc.Run(new List<string> { "lsd", "kind:", "--password-command", cmd }, new Progress());
            Assert.True(File.Exists(dump), "rclone hat die Konfiguration nicht gelesen (der Kindprozess lief nicht)");
            string env = File.ReadAllText(dump);
            Assert.DoesNotContain("RCLONE_CONFIG_PASS", env);
        }

        [Fact]
        public void Login_Calls_HaveNoConfigPassInEnvironment()
        {
            string dump;
            string pw = MakeChildDumpConfig(out dump);

            // Gegenprobe: mit ForUser gelangt das Kennwort über die Umgebung auch in den Kindprozess
            Rclone.ForUser().Run(new List<string> { "lsd", "kind:" }, new Progress());
            Assert.True(File.Exists(dump));
            Assert.Contains("RCLONE_CONFIG_PASS=" + pw, File.ReadAllText(dump));
            File.Delete(dump);

            // Anmeldung: das Kennwort kommt über die Pipe, der Kindprozess hat weder die Variable noch das Kennwort;
            // fremde RCLONE_* des Benutzers (auch ein RCLONE_CONFIG_PASS im eigenen Prozess) wirken nicht hinein
            string old = Environment.GetEnvironmentVariable("RCLONE_CONFIG_PASS");
            Environment.SetEnvironmentVariable("RCLONE_CONFIG_PASS", "fremdes-Kennwort");
            try
            {
                var rc = Rclone.ForUserLogin();
                Assert.True(rc.PasswordViaPipe);
                var r = rc.Run(new List<string> { "lsd", "kind:" }, new Progress());
                Assert.True(File.Exists(dump), "rclone konnte die Konfiguration über --password-command nicht lesen: " + string.Join(" ", r.Errors));
                string env = File.ReadAllText(dump);
                Assert.DoesNotContain("RCLONE_CONFIG_PASS", env);
                Assert.DoesNotContain("fremdes-Kennwort", env);
                Assert.DoesNotContain(pw, env);
                Assert.DoesNotContain(pw, string.Join(" ", rc.CallLog));
                Assert.DoesNotContain(pw, string.Join(" ", r.Errors));
            }
            finally { Environment.SetEnvironmentVariable("RCLONE_CONFIG_PASS", old); }
        }

        [Fact]
        public void PasswordViaPipe_WrongPassword_FailsWithinOneMinute()
        {
            string dump;
            MakeChildDumpConfig(out dump);
            // falsches Kennwort über den Pipe-Weg gegen die verschlüsselte Konfiguration
            var rc = new Rclone(BackupPaths.Rclone, RcloneConfig.FilePath, "falsches-Kennwort") { PasswordViaPipe = true };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var r = rc.Run(new List<string> { "lsd", "kind:" }, new Progress());
            sw.Stop();
            Assert.NotEqual(0, r.ExitCode);
            Assert.False(File.Exists(dump));
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60), "dauerte " + sw.Elapsed);
            Assert.DoesNotContain("falsches-Kennwort", string.Join(" ", r.Errors));
        }

        // Prüft die Zugriffsregeln und den Besitzer der wirklich angelegten Pipe (aus dem Kernobjekt gelesen) sowie die
        // Bezeichnung (Mandatory Label), ebenfalls aus dem Kernobjekt. Ob ein Prozess mit niedrigerer
        // Integritätsstufe lesen kann, prüft PasswordPipe_LowIntegrityProcess_CannotRead.
        [Fact]
        public void PasswordPipe_AclOnlyCurrentUser_OwnerCurrentUser_LabelNoReadUp()
        {
            using (var offer = (PasswordPipe)new PipePasswordHandOver().Offer("geheim-4711"))
            {
                var actual = offer.ReadSecurity();
                var rules = actual.GetAccessRules(true, true, typeof(SecurityIdentifier));
                SecurityIdentifier me;
                using (var id = WindowsIdentity.GetCurrent()) me = id.User;
                var rule = (PipeAccessRule)Assert.Single(rules);
                Assert.Equal(me, rule.IdentityReference);
                Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
                Assert.False(rule.IsInherited);
                Assert.Equal(me, actual.GetOwner(typeof(SecurityIdentifier)));
                Assert.Equal("S:(ML;;NWNRNX;;;ME)", offer.ReadLabel());
                Assert.StartsWith("O:" + me.Value, offer.DescriptorSddl);
            }
        }

        // Ein Prozess desselben Benutzers mit niedriger Integritätsstufe (eine Kopie von cmd.exe mit Bezeichnung „niedrig“
        // startet so) bekommt das Kennwort nicht; derselbe Befehl mit der normalen cmd.exe schon.
        [Fact]
        public void PasswordPipe_LowIntegrityProcess_CannotRead()
        {
            string low = Path.Combine(dir.Path, "cmd-niedrig.exe");
            File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), low);
            var lab = TestDir.RunProcess(Path.Combine(Environment.SystemDirectory, "icacls.exe"), "\"" + low + "\" /setintegritylevel low");
            Assert.True(lab.ExitCode == 0, lab.StdOut + lab.StdErr);
            var check = TestDir.RunProcess(low, "/d /c " + Path.Combine(Environment.SystemDirectory, "whoami.exe") + " /groups");
            Assert.Contains("S-1-16-4096", check.StdOut);   // läuft wirklich mit niedriger Integrität

            using (var offer = (PasswordPipe)new PipePasswordHandOver().Offer("geheim-4711"))
            {
                string args = "/d /c type \\\\.\\pipe\\" + offer.Name;
                var denied = TestDir.RunProcess(low, args);
                Assert.DoesNotContain("geheim-4711", denied.StdOut + denied.StdErr);
                // auch die Ersatzinstanzen (die Bezeichnung setzt nur die erste): erst alle ursprünglichen Instanzen verbrauchen
                for (int i = 0; i < 5; i++) Assert.True(Probe(offer.Name, 3000));
                denied = TestDir.RunProcess(low, args);
                Assert.DoesNotContain("geheim-4711", denied.StdOut + denied.StdErr);
                var ok =TestDir.RunProcess(Path.Combine(Environment.SystemDirectory, "cmd.exe"), args);
                Assert.Contains("geheim-4711", ok.StdOut);
            }
        }

        [Fact]
        public void PasswordPipe_RandomName_CommandWithoutPassword()
        {
            using (var a = (PasswordPipe)new PipePasswordHandOver().Offer("geheim-4711"))
            using (var b = (PasswordPipe)new PipePasswordHandOver().Offer("geheim-4711"))
            {
                Assert.Matches("^aitri-[0-9a-f]{32}$", a.Name);
                Assert.NotEqual(a.Name, b.Name);
                Assert.Equal(Path.Combine(Environment.SystemDirectory, "cmd.exe") + @" /d /c type \\.\pipe\" + a.Name, a.Command);
                Assert.DoesNotContain("geheim", a.Command);
            }
        }

        // Verbindungen ohne Lesen (die Prüfung von "type") verbrauchen nichts; die erste vollständige Lesung beendet das Angebot
        [Fact]
        public void PasswordPipe_FirstCompleteReadEndsOffer_ProbesDoNot()
        {
            using (var a = (PasswordPipe)new PipePasswordHandOver().Offer("geheim-4711"))
            {
                for (int i = 0; i < 3; i++) Assert.True(Probe(a.Name, 3000));
                Assert.Equal("geheim-4711", ReadPipe(a.Name, 3000));
                Assert.Null(ReadPipe(a.Name, 1000));
            }
        }

        // Sicherheitsgrenze: höchstens MaxServed Verbindungen, auch wenn keine vollständig liest; nach Dispose ist die Pipe weg
        [Fact]
        public void PasswordPipe_ConnectionsCapped_ClosedAfterDispose()
        {
            using (var a = (PasswordPipe)new PipePasswordHandOver().Offer("geheim-4711"))
            {
                int connected = 0;
                for (int i = 0; i < PasswordPipe.MaxServed + 5 && Probe(a.Name, 2000); i++) connected++;
                Assert.Equal(PasswordPipe.MaxServed, connected);
                Assert.Null(ReadPipe(a.Name, 500));
            }
            using (var b = (PasswordPipe)new PipePasswordHandOver().Offer("geheim-4711"))
            {
                string name = b.Name;
                b.Dispose();
                Assert.Null(ReadPipe(name, 500));
            }
        }

        // verbindet sich und schließt sofort, ohne zu lesen (wie die Prüfung von "cmd /c type")
        static bool Probe(string name, int timeoutMs)
        {
            try
            {
                using (var c = new NamedPipeClientStream(".", name, PipeDirection.In)) c.Connect(timeoutMs);
                return true;
            }
            catch (TimeoutException) { return false; }
            catch (IOException) { return false; }
        }

        static string ReadPipe(string name, int timeoutMs)
        {
            try
            {
                using (var c = new NamedPipeClientStream(".", name, PipeDirection.In))
                {
                    c.Connect(timeoutMs);
                    using (var r = new StreamReader(c)) return r.ReadToEnd();
                }
            }
            catch (TimeoutException) { return null; }
            catch (IOException) { return null; }
        }

        sealed class FakeHandOver : IPasswordHandOver
        {
            public int Offered, Disposed;
            public IPasswordOffer Offer(string password) { Offered++; return new FakeOffer(this); }
            sealed class FakeOffer : IPasswordOffer
            {
                readonly FakeHandOver h;
                public FakeOffer(FakeHandOver h) { this.h = h; }
                public string Command { get { return Path.Combine(Environment.SystemDirectory, "cmd.exe") + " /d /c echo x"; } }
                public void Dispose() { h.Disposed++; }
            }
        }

        // Das Angebot endet auch, wenn rclone nicht startet oder abgebrochen wird; das Kennwort steht in keiner Meldung
        [Fact]
        public void PasswordViaPipe_StartFailsOrCancelled_OfferDisposed()
        {
            var fake = new FakeHandOver();
            var saved = Rclone.HandOver;
            Rclone.HandOver = fake;
            try
            {
                string bad = Path.Combine(dir.Path, "rclone.exe");
                File.WriteAllText(bad, "kein Programm");
                var rc = new Rclone(bad, RcloneConfig.FilePath, "geheim-4711") { PasswordViaPipe = true };
                var ex = Assert.ThrowsAny<Exception>(() => rc.Run(new List<string> { "listremotes" }, new Progress()));
                Assert.DoesNotContain("geheim", ex.ToString());
                Assert.Equal(1, fake.Offered);
                Assert.Equal(1, fake.Disposed);

                var p = new Progress { Cancel = true };
                new Rclone(BackupPaths.Rclone, RcloneConfig.FilePath, "geheim-4711") { PasswordViaPipe = true }
                    .Run(new List<string> { "listremotes" }, p);
                Assert.Equal(2, fake.Offered);
                Assert.Equal(2, fake.Disposed);

                // ohne PasswordViaPipe kein Angebot (Umgebung wie bisher)
                Rclone.ForUser().Run(new List<string> { "listremotes" }, new Progress());
                Assert.Equal(2, fake.Offered);
            }
            finally { Rclone.HandOver = saved; }
        }

        [Fact]
        public void LoginSteps_UseForUserLogin()
        {
            try
            {
                var s = RcloneConfig.Begin("dropbox-test", "dropbox", null, new Progress());
                Assert.False(s.Failed, s.Error);
                Assert.NotEmpty(RcloneConfig.LastStepCalls);
                Assert.All(RcloneConfig.LastStepCalls, c => Assert.Contains("--password-command", c));
                s = RcloneConfig.Reconnect("dropbox-test", new Progress());
                Assert.False(s.Failed, s.Error);
                Assert.All(RcloneConfig.LastStepCalls, c => Assert.Contains("--password-command", c));
                Assert.All(RcloneConfig.LastStepCalls, c => Assert.DoesNotContain(RcloneConfig.Password(), c));
            }
            finally { RcloneConfig.Delete("dropbox-test"); }
        }

        // Reicht an die echte Übergabe weiter und zählt die Angebote
        sealed class CountingHandOver : IPasswordHandOver
        {
            readonly IPasswordHandOver inner;
            public int Offered;
            public CountingHandOver(IPasswordHandOver inner) { this.inner = inner; }
            public IPasswordOffer Offer(string password) { Offered++; return inner.Offer(password); }
        }

        // Die Kontoverwaltung von „Daten verteilen › Spiegeln“ (UiHost.Mirror: IAccountLogin über NewLogin/Relogin) meldet über
        // CloudLogin an. Jeder rclone-Schritt dieses Ablaufs (neu: Start und Antwort, neu anmelden: Start) bekommt das Kennwort
        // der Konfiguration über die Pipe, keiner über die Umgebung.
        [Fact]
        public void CloudLogin_NewAndRelogin_EveryStepUsesPipe()
        {
            var saved = Rclone.HandOver;
            var counting = new CountingHandOver(saved);
            Rclone.HandOver = counting;
            var login = CloudLogin.New(TargetKind.Dropbox, "Dropbox", null, null);
            try
            {
                login.Start();
                Assert.Equal(LoginPhase.Auto, login.Phase);
                Assert.Equal(1, counting.Offered);
                Assert.All(RcloneConfig.LastStepCalls, c => Assert.Contains("--password-command", c));
                login.Send("false");                                    // ohne Browser: rclone fragt nach dem Token
                Assert.Equal(LoginPhase.Ask, login.Phase);
                Assert.Equal(2, counting.Offered);
                Assert.All(RcloneConfig.LastStepCalls, c => Assert.Contains("--password-command", c));
                login.Cancel();

                var again = new CloudLogin(login.Account, true, null, null);
                again.Start();
                Assert.False(again.IsNew);
                Assert.Equal("config_is_local", again.Step.Name);
                Assert.Equal(3, counting.Offered);
                Assert.All(RcloneConfig.LastStepCalls, c => Assert.Contains("--password-command", c));
                Assert.All(RcloneConfig.LastStepCalls, c => Assert.DoesNotContain(RcloneConfig.Password(), c));
                again.Cancel();
            }
            finally
            {
                Rclone.HandOver = saved;
                RcloneConfig.Delete(login.Account.Remote);
            }
        }

        // Härtung 3: Ein Geheimnis als Antwort (client_secret) geht über RCLONE_RESULT nur an den rclone-Prozess genau dieses
        // Schritts. rclone 1.76.0 kennt für --result keinen Weg über einen Befehl oder eine Datei; der Browser startet nur im
        // Schritt, der config_is_local mit "true" beantwortet. Dieser Test hält fest, dass der Schritt mit dem Geheimnis mit
        // einer Frage endet (kein Browser in diesem Prozess) und das Geheimnis nirgends auf der Kommandozeile steht.
        [Fact]
        public void Continue_SecretAnswer_StepEndsWithQuestion_NoBrowserInThatProcess()
        {
            var a = new Account { Remote = "dropbox-eigen", Name = "Dropbox", Kind = TargetKind.Dropbox };
            try
            {
                var p = new Progress();
                var s = TargetSetup.StartLogin(a, false, "meine-client-id", p, out bool isNew);
                Assert.True(isNew);
                Assert.Equal("client_secret", s.Name);
                s = RcloneConfig.Continue(a.Remote, s, "GEHEIM-0815", p);
                Assert.False(s.Done, s.Error);
                Assert.False(s.Failed, s.Error);
                Assert.False(string.IsNullOrEmpty(s.Name));
                Assert.All(RcloneConfig.LastStepCalls, c => Assert.DoesNotContain("GEHEIM", c));
            }
            finally { RcloneConfig.Delete(a.Remote); }
        }

        [Fact]
        public void Delete_Failure_IsReported()
        {
            RcloneConfig.Begin("t", "alias", new Dictionary<string, string> { { "remote", dir.Path } }, new Progress());
            RcloneConfig.EnsureEncrypted();
            File.Delete(Path.Combine(data, "rclone.pass"));   // Konfiguration unlesbar: config delete scheitert
            Assert.Throws<InvalidOperationException>(() => RcloneConfig.Delete("t"));
        }

        [Fact]
        public void PasswordLost_WithoutFile_IsFalse()
        {
            Assert.False(RcloneConfig.PasswordLost());
            Assert.False(File.Exists(Path.Combine(data, "rclone.pass")));
        }

        [Fact]
        public void EnsureEncrypted_ConfigWithAliasRemote_IsEncrypted_AndReadableWithPassword()
        {
            var p = new Progress();
            var step = RcloneConfig.Begin("t", "alias", new Dictionary<string, string> { { "remote", dir.Path } }, p);
            Assert.True(step.Done && !step.Failed, step.Error);
            Assert.False(step.Failed);
            Assert.False(RcloneConfig.IsEncrypted());
            Assert.Contains("alias", File.ReadAllText(RcloneConfig.FilePath));

            RcloneConfig.EnsureEncrypted();

            Assert.True(RcloneConfig.IsEncrypted());
            string text = File.ReadAllText(RcloneConfig.FilePath);
            Assert.Contains("RCLONE_ENCRYPT_V0", text);
            Assert.DoesNotContain("alias", text);
            Assert.Contains("t", RcloneConfig.Remotes());
            RcloneConfig.EnsureEncrypted();   // ein zweiter Aufruf ändert nichts
            Assert.Contains("t", RcloneConfig.Remotes());
        }

        [Fact]
        public void EncryptedConfig_WithoutPassword_FailsInsteadOfAsking()
        {
            RcloneConfig.Begin("t", "alias", new Dictionary<string, string> { { "remote", dir.Path } }, new Progress());
            RcloneConfig.EnsureEncrypted();
            var rc = new Rclone(BackupPaths.Rclone, RcloneConfig.FilePath);   // ohne Kennwort
            var r = rc.Run(new List<string> { "listremotes" }, new Progress());
            Assert.NotEqual(0, r.ExitCode);
            Assert.NotEmpty(r.Errors);
            Assert.Equal(1, rc.Calls);
            Assert.Equal("listremotes", rc.CallLog[0]);
        }

        [Fact]
        public void EnsureEncrypted_AlreadyEncrypted_PasswordLost_ChangesNothing()
        {
            MakeEncryptedAliasConfig();
            File.Delete(Path.Combine(data, "rclone.pass"));
            string conf = File.ReadAllText(RcloneConfig.FilePath);
            RcloneConfig.EnsureEncrypted();
            Assert.Equal(conf, File.ReadAllText(RcloneConfig.FilePath));
            Assert.False(File.Exists(Path.Combine(data, "rclone.pass")));
        }

        [Fact]
        public void ConfigStep_Parses_RecordedOneDriveQuestion()
        {
            var s = ConfigStep.Parse(Recorded("onedrive-config_type.json"));
            Assert.False(s.Done);
            Assert.Equal("config_type", s.Name);
            Assert.Equal("choose_type_done", s.State);
            Assert.True(s.Exclusive);
            Assert.False(s.IsPassword);
            Assert.NotEmpty(s.Examples);
            Assert.Equal("onedrive", s.Examples[0].Key);
            Assert.Equal("onedrive", s.Default);
            Assert.False(string.IsNullOrEmpty(s.Help));
        }

        [Fact]
        public void ConfigStep_Parses_RecordedDropboxQuestion_WithBoolDefault()
        {
            var s = ConfigStep.Parse(Recorded("dropbox-config_is_local.json"));
            Assert.Equal("config_is_local", s.Name);
            Assert.Equal("true", s.Default);
            Assert.Equal(new[] { "true", "false" }, s.Examples.Select(e => e.Key).ToArray());
        }

        [Fact]
        public void ConfigStep_Parses_EmptyOption_AsDone()
        {
            var s = ConfigStep.Parse("{\"State\":\"\",\"Option\":null,\"Error\":\"\",\"Result\":\"\"}");
            Assert.True(s.Done);
            Assert.False(s.Failed);
        }

        [Fact]
        public void ConfigStep_Parses_Garbage_AsFailed()
        {
            var s = ConfigStep.Parse("kein json");
            Assert.True(s.Done);
            Assert.True(s.Failed);
        }

        [Fact]
        public void Begin_Cancelled_LeavesNoRemote()
        {
            var step = RcloneConfig.Begin("dropbox-test", "dropbox", null, new Progress());
            Assert.False(step.Done, step.Error);
            Assert.Equal("config_is_local", step.Name);
            // rclone legt das Remote schon bei der ersten Frage an – deshalb der Abbruch über Delete
            Assert.Contains("dropbox-test", RcloneConfig.Remotes());

            RcloneConfig.Delete("dropbox-test");

            Assert.DoesNotContain("dropbox-test", RcloneConfig.Remotes());
            Assert.DoesNotContain("dropbox", File.ReadAllText(RcloneConfig.FilePath));
        }

        [Fact]
        public void Continue_AdvancesToNextQuestion_WithoutBrowser()
        {
            // "Nein" bei "Browser benutzen?" führt zur Frage nach dem Token (kein Browser, kein Netz)
            var s1 = RcloneConfig.Begin("od-test", "onedrive", null, new Progress());
            Assert.Equal("config_is_local", s1.Name);
            var s2 = RcloneConfig.Continue("od-test", s1, "false", new Progress());
            Assert.False(s2.Done, s2.Error);
            Assert.Equal("config_token", s2.Name);
            Assert.True(s2.Required);
            RcloneConfig.Delete("od-test");
        }

        [Fact]
        public void Reconnect_ExistingRemote_AsksAgainForLogin_AndKeepsRemote()
        {
            RcloneConfig.Begin("od-test", "onedrive", null, new Progress());
            var s = RcloneConfig.Reconnect("od-test", new Progress());
            Assert.False(s.Done, s.Error);
            Assert.Equal("config_is_local", s.Name);
            Assert.Contains("od-test", RcloneConfig.Remotes());
        }

        // M11: Aktionen je Datei nur auf Anforderung (der Abgleich eines Spiegels); sonst bliebe bei großen Läufen je Datei ein
        // Eintrag im Speicher
        [Fact]
        public void Rclone_Actions_CollectObjectAndMessage_OnlyWhenRequested()
        {
            dir.Make(@"src\a.txt", "eins");
            dir.Make(@"src\b.txt", "zwei");
            var rc = new Rclone(BackupPaths.Rclone, Path.Combine(dir.Path, "x.conf"));
            var r = rc.Run(new List<string> { "copy", Path.Combine(dir.Path, "src"), Path.Combine(dir.Path, "dst") }, new Progress(), true);
            Assert.Equal(0, r.ExitCode);
            Assert.Contains(new KeyValuePair<string, string>("a.txt", "Copied (new)"), r.Actions);

            var plain = rc.Run(new List<string> { "copy", Path.Combine(dir.Path, "src"), Path.Combine(dir.Path, "dst2") }, new Progress());
            Assert.Equal(0, plain.ExitCode);
            Assert.Empty(plain.Actions);
            Assert.True(File.Exists(Path.Combine(dir.Path, "dst2", "b.txt")));
        }

        [Fact]
        public void AccountStore_RoundTrip_AndRemoteNamePattern()
        {
            Assert.Empty(AccountStore.Load());
            string d = AccountStore.NewRemoteName(TargetKind.Dropbox);
            string o = AccountStore.NewRemoteName(TargetKind.OneDrive);
            string g = AccountStore.NewRemoteName(TargetKind.GoogleDrive);
            Assert.Matches(new Regex("^dropbox-[0-9a-f]{8}$"), d);
            Assert.Matches(new Regex("^onedrive-[0-9a-f]{8}$"), o);
            Assert.Matches(new Regex("^drive-[0-9a-f]{8}$"), g);
            Assert.NotEqual(d, AccountStore.NewRemoteName(TargetKind.Dropbox));

            AccountStore.Save(new List<Account>
            {
                new Account { Remote = d, Name = "Privat", Kind = TargetKind.Dropbox },
                new Account { Remote = o, Name = "Büro", Kind = TargetKind.OneDrive },
            });
            var back = AccountStore.Load();
            Assert.Equal(2, back.Count);
            Assert.Equal(d, back[0].Remote);
            Assert.Equal("Privat", back[0].Name);
            Assert.Equal(TargetKind.OneDrive, back[1].Kind);
            Assert.Equal("Büro", back[1].Name);
            Assert.True(File.Exists(Path.Combine(data, "konten.json")));
        }
    }
}
