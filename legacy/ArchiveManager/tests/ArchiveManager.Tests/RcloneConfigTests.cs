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
            BackupPaths.DataDirOverride = null;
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
        public void Password_Undecryptable_ReturnsNull_PasswordLost()
        {
            Assert.NotNull(RcloneConfig.Password());
            string file = Path.Combine(data, "rclone.pass");
            File.WriteAllText(file, "das ist kein DPAPI-Inhalt");
            Assert.Null(RcloneConfig.Password());
            Assert.True(RcloneConfig.PasswordLost());
            Assert.Equal("das ist kein DPAPI-Inhalt", File.ReadAllText(file));   // unlesbare Datei bleibt unangetastet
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
            Assert.True(step.Done, step.Error);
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
        public void EnsureEncrypted_PasswordLost_Throws_AndKeepsConfig()
        {
            RcloneConfig.Begin("t", "alias", new Dictionary<string, string> { { "remote", dir.Path } }, new Progress());
            Assert.NotNull(RcloneConfig.Password());
            File.WriteAllText(Path.Combine(data, "rclone.pass"), "kaputt");
            Assert.Throws<InvalidOperationException>(() => RcloneConfig.EnsureEncrypted());
            Assert.False(RcloneConfig.IsEncrypted());
            Assert.Contains("alias", File.ReadAllText(RcloneConfig.FilePath));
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

        [Fact]
        public void Rclone_Actions_CollectObjectAndMessage()
        {
            dir.Make(@"src\a.txt", "eins");
            var rc = new Rclone(BackupPaths.Rclone, Path.Combine(dir.Path, "x.conf"));
            var r = rc.Run(new List<string> { "copy", Path.Combine(dir.Path, "src"), Path.Combine(dir.Path, "dst") }, new Progress());
            Assert.Equal(0, r.ExitCode);
            Assert.Contains(new KeyValuePair<string, string>("a.txt", "Copied (new)"), r.Actions);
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
