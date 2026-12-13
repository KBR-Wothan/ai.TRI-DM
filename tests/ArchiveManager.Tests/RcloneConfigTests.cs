using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace ToxArchiv.Tests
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
            return File.ReadAllText(Path.Combine(TestEnv.RepoRoot, "tests", "ArchiveManager.Tests", "Data", name));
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

        // rclone lässt sich nicht starten (Datei ist kein Programm): ein Fehler, nicht „keine Konten“
        [Fact]
        public void Remotes_RcloneFails_Throws()
        {
            string fake = Path.Combine(dir.Path, "rclone.exe");
            File.WriteAllText(fake, "kein Programm");
            BackupPaths.RcloneOverride = fake;
            var ex = Assert.Throws<RcloneConfigException>(() => RcloneConfig.Remotes());
            Assert.False(string.IsNullOrWhiteSpace(ex.Message));
            Assert.Null(RcloneConfig.TryRemotes());
        }

        // ... und eine Konfiguration ohne Konten ist weiterhin eine leere Liste
        [Fact]
        public void Remotes_NoAccounts_IsEmptyList()
        {
            Assert.Empty(RcloneConfig.Remotes());
            Assert.Empty(RcloneConfig.TryRemotes());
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

        // Task 11. Ein Konto (sftp), dessen "ssh"-Befehl eine Umgebung ausgibt: rclone startet ihn als Kindprozess, so wie
        // es bei der Anmeldung den Browser startet. Die Konfiguration ist verschlüsselt, ohne das Kennwort lässt sie sich nicht lesen.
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
            // Feststellung (Step 1): Liest rclone das Kennwort über --password-command, setzt es RCLONE_CONFIG_PASS nicht selbst.
            string dump;
            string pw = MakeChildDumpConfig(out dump);
            string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe") + " /d /c echo %CSSAM_TEST_PW%";
            var rc = new Rclone(BackupPaths.Rclone, RcloneConfig.FilePath, null);
            rc.ExtraEnv["CSSAM_TEST_PW"] = pw;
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

            // Anmeldung: das Kennwort kommt über die Pipe, der Kindprozess hat weder die Variable noch das Kennwort
            var rc = Rclone.ForUserLogin();
            var r = rc.Run(new List<string> { "lsd", "kind:" }, new Progress());
            Assert.True(File.Exists(dump), "rclone konnte die Konfiguration über --password-command nicht lesen: " + string.Join(" ", r.Errors));
            string env = File.ReadAllText(dump);
            Assert.DoesNotContain("RCLONE_CONFIG_PASS", env);
            Assert.DoesNotContain(pw, env);
            Assert.DoesNotContain(pw, string.Join(" ", rc.CallLog));
        }

        [Fact]
        public void Login_WrongPassword_DoesNotHang_AndFails()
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
