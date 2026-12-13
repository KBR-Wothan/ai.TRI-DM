using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace ToxArchiv.Tests
{
    /// <summary>Testbare Logik des Zielassistenten: Verbindungstest, UNC-Umschreibung, Antworten auf rclones Fragen,
    /// Webadresse des Ziels, Anmeldung (neu / neu anmelden), Namensvorschläge.</summary>
    [Collection("BackupPaths")]
    public class TargetSetupTests : IDisposable
    {
        readonly TestDir dir = new TestDir();
        readonly string data;
        readonly Func<string, string> oldResolver = NetPath.DriveToUnc;

        public TargetSetupTests()
        {
            data = Path.Combine(dir.Path, "daten");
            BackupPaths.DataDirOverride = data;
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
            BackupPaths.ResticOverride = Path.Combine(TestEnv.RepoRoot, "tools", "restic.exe");
            BackupPaths.ResticCacheOverride = Path.Combine(dir.Path, "cache");
        }

        public void Dispose()
        {
            TargetSetup.TestAfterCall = null;
            NetPath.DriveToUnc = oldResolver;
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            BackupPaths.ResticOverride = null;
            BackupPaths.ResticCacheOverride = null;
            dir.Dispose();
        }

        static ConfigStep Recorded(string name)
        {
            return ConfigStep.Parse(File.ReadAllText(Path.Combine(TestEnv.RepoRoot, "tests", "ArchiveManager.Tests", "Data", name)));
        }

        // Alles, was unterhalb von root liegt (Dateien und Ordner), relativ und mit '\'
        static List<string> Entries(string root)
        {
            return Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
                .Select(e => e.Substring(root.Length + 1)).ToList();
        }

        // ---------- Verbindungstest ----------

        [Fact]
        public void Test_LocalAndAlias_CreatesFolder_LeavesNoTestFile_NoJobMarker()
        {
            // lokal: Zielordner (samt Elternordner) fehlt noch
            string local = Path.Combine(dir.Path, "lokal", "Sicherung", "neu");
            var r = TargetSetup.Test(new BackupTarget { Name = "Lokal", Kind = TargetKind.Local, Path = local });
            Assert.True(r.Ok, r.Message);
            Assert.True(Directory.Exists(local));
            Assert.Empty(Entries(local));   // keine Testdatei, kein job.txt, kein _archivemanager

            // Cloud-Adressform über ein alias-Remote auf einen Testordner
            string aliasRoot = Path.Combine(dir.Path, "remote");
            Directory.CreateDirectory(aliasRoot);
            var t = TestRemote.Create(aliasRoot, "Archiv/Ä b");
            var r2 = TargetSetup.Test(t);
            Assert.True(r2.Ok, r2.Message);
            string made = Path.Combine(aliasRoot, "Archiv", "Ä b");
            Assert.True(Directory.Exists(made));
            Assert.Empty(Entries(made));

            // ein zweiter Test auf den vorhandenen Ordner geht ebenso und hinterlässt nichts
            Assert.True(TargetSetup.Test(t).Ok);
            Assert.Empty(Entries(made));
        }

        [Fact]
        public void Test_MissingDrive_NotOk_Unreachable()
        {
            var used = new HashSet<char>(DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])));
            char free = "QRSTUVWXYZJKLMNOP".First(c => !used.Contains(c));
            var r = TargetSetup.Test(new BackupTarget { Name = "Weg", Kind = TargetKind.Local, Path = free + @":\Sicherung" });
            Assert.False(r.Ok);
            Assert.Equal(RcloneProblem.Unreachable, r.Problem);
            Assert.False(string.IsNullOrEmpty(r.Message));
        }

        [Fact]
        public void Test_ReadFails_ProbeIsDeletedAnyway()
        {
            string local = Path.Combine(dir.Path, "ziel");
            Directory.CreateDirectory(local);
            bool fired = false;
            TargetSetup.TestAfterCall = res =>
            {
                if (res.Args.Count == 0 || res.Args[0] != "copy") return res;   // Read der Testdatei
                fired = true;
                var f = new RcloneResult { ExitCode = 1 };
                f.Errors.Add("simulierter Lesefehler");
                f.ErrorEntries.Add(new KeyValuePair<string, string>("", "simulierter Lesefehler"));
                return f;
            };
            var r = TargetSetup.Test(new BackupTarget { Name = "Lokal", Kind = TargetKind.Local, Path = local });
            Assert.True(fired);
            Assert.False(r.Ok);
            Assert.Contains("simulierter Lesefehler", r.Message);
            Assert.Empty(Entries(local));
        }

        [Fact]
        public void Test_Cancelled_ProbeIsDeletedAnyway()
        {
            string local = Path.Combine(dir.Path, "ziel");
            Directory.CreateDirectory(local);
            var p = new Progress();
            TargetSetup.TestAfterCall = res =>
            {
                if (res.Args.Count == 0 || res.Args[0] != "copy") return res;
                p.Cancel = true;                                // Abbruch, während die Testdatei gelesen wird
                return new RcloneResult { ExitCode = -1 };
            };
            var r = TargetSetup.Test(new BackupTarget { Name = "Lokal", Kind = TargetKind.Local, Path = local }, p);
            Assert.False(r.Ok);
            Assert.Empty(Entries(local));
        }

        // ---------- Ordner beim Anbieter ----------

        [Fact]
        public void Folders_OnlyFolders_MakeFolderCreates()
        {
            string aliasRoot = Path.Combine(dir.Path, "remote");
            Directory.CreateDirectory(Path.Combine(aliasRoot, "B-Ordner", "Unter"));
            Directory.CreateDirectory(Path.Combine(aliasRoot, "a-Ordner"));
            File.WriteAllText(Path.Combine(aliasRoot, "datei.txt"), "x");
            var root = TestRemote.Create(aliasRoot, "");
            Assert.Equal(new[] { "a-Ordner", "B-Ordner" }, TargetSetup.Folders(root, "", new Progress()).ToArray());
            Assert.Equal(new[] { "Unter" }, TargetSetup.Folders(root, "B-Ordner", new Progress()).ToArray());
            TargetSetup.MakeFolder(root, "B-Ordner/Neu Ä", new Progress());
            Assert.True(Directory.Exists(Path.Combine(aliasRoot, "B-Ordner", "Neu Ä")));
            Assert.Null(TargetSetup.FolderNameError("Neu"));
            Assert.NotNull(TargetSetup.FolderNameError(" "));
            Assert.NotNull(TargetSetup.FolderNameError("a/b"));
            Assert.NotNull(TargetSetup.FolderNameError(".."));
        }

        // Rückmeldungen 1.8.0, Punkt 2: Zeichen, reservierte Namen und Länge nach den Regeln des Audits
        [Theory]
        [InlineData("a:b")]
        [InlineData("Frage?")]
        [InlineData("x|y")]
        [InlineData("Stern*")]
        [InlineData("<Ordner>")]
        [InlineData("\"Zitat\"")]
        [InlineData("Ende.")]
        [InlineData("CON")]
        [InlineData("nul")]
        [InlineData("COM1")]
        [InlineData("~$Ordner")]
        [InlineData("a_vti_b")]
        [InlineData("Tab\tName")]
        public void FolderNameError_ProviderRules_Rejected(string name)
        {
            Assert.NotNull(TargetSetup.FolderNameError(name));
        }

        [Theory]
        [InlineData("Neu Ä")]
        [InlineData("Sicherung 2026")]
        [InlineData("a.b")]
        [InlineData("  Rand  ")]   // außen wird gekürzt
        [InlineData("Console")]
        public void FolderNameError_NormalNames_Accepted(string name)
        {
            Assert.Null(TargetSetup.FolderNameError(name));
        }

        [Fact]
        public void FolderNameError_TooLong_Rejected()
        {
            Assert.Null(TargetSetup.FolderNameError(new string('a', TargetSetup.MaxFolderName)));
            Assert.NotNull(TargetSetup.FolderNameError(new string('a', TargetSetup.MaxFolderName + 1)));
        }

        [Fact]
        public void FindName_IgnoresCaseAndUmlautEncoding()
        {
            var names = new[] { "Archiv", "Fotos Ä", "neu" };
            Assert.Equal("Archiv", TargetSetup.FindName(names, "ARCHIV"));
            Assert.Equal("neu", TargetSetup.FindName(names, " Neu "));
            Assert.Equal("Fotos Ä", TargetSetup.FindName(names, "fotos Ä"));   // zerlegtes Ä
            Assert.Null(TargetSetup.FindName(names, "Archiv2"));
            Assert.Null(TargetSetup.FindName(null, "x"));
        }

        // Rückmeldungen 1.8.0, Punkt 2: Ein vorhandener Name (andere Schreibweise) wird nicht noch einmal „angelegt“;
        // ein neuer Ordner erscheint nach dem Neueinlesen in der Liste.
        [Fact]
        public void NewFolder_ExistingName_NotCreated_NewName_Listed()
        {
            string aliasRoot = Path.Combine(dir.Path, "remote");
            Directory.CreateDirectory(Path.Combine(aliasRoot, "Basis", "Archiv"));
            var root = TestRemote.Create(aliasRoot, "");

            var list = TargetSetup.NewFolder(root, "Basis", "archiv", new Progress(), out string created, out bool existed);
            Assert.True(existed);
            Assert.Equal("Archiv", created);
            Assert.Equal(new[] { "Archiv" }, list.ToArray());
            Assert.Equal(new[] { "Archiv" }, Directory.GetDirectories(Path.Combine(aliasRoot, "Basis")).Select(Path.GetFileName).ToArray());

            list = TargetSetup.NewFolder(root, "Basis", " Neu ", new Progress(), out created, out existed);
            Assert.False(existed);
            Assert.Equal("Neu", created);
            Assert.Equal(new[] { "Archiv", "Neu" }, list.ToArray());
            Assert.True(Directory.Exists(Path.Combine(aliasRoot, "Basis", "Neu")));

            // auf oberster Ebene
            list = TargetSetup.NewFolder(root, "", "Oben", new Progress(), out created, out existed);
            Assert.False(existed);
            Assert.Contains("Oben", list);
            Assert.Contains("Basis", list);
        }

        // Rückmeldungen 1.8.0, Punkt 5: Der Zielassistent arbeitet mit einem Konto auf einer vorübergehenden Kopie der
        // Konfiguration – auch während eine Sicherung läuft (Sperre gehalten); die gemeinsame rclone.conf bleibt unberührt
        // und keine Kopie bleibt liegen.
        [Fact]
        public void WizardCalls_WhileBackupRuns_UseConfigCopy_LeaveConfigUntouched()
        {
            string aliasRoot = Path.Combine(dir.Path, "remote");
            Directory.CreateDirectory(Path.Combine(aliasRoot, "Archiv"));
            var root = TestRemote.Create(aliasRoot, "");
            string conf = RcloneConfig.FilePath;
            byte[] before = File.ReadAllBytes(conf);
            DateTime stamp = File.GetLastWriteTimeUtc(conf);

            using (var held = RunLock.TryAcquire())
            {
                Assert.NotNull(held);
                Assert.True(BackupStatus.BackupRunning(null));
                Assert.Equal(new[] { "Archiv" }, TargetSetup.Folders(root, "", new Progress()).ToArray());
                TargetSetup.NewFolder(root, "Archiv", "Neu", new Progress(), out _, out _);
                Assert.True(Directory.Exists(Path.Combine(aliasRoot, "Archiv", "Neu")));
                var t = new BackupTarget { Name = "Remote", Kind = TargetKind.Dropbox, Remote = TestRemote.Name, Path = "Archiv/Test" };
                var r = TargetSetup.Test(t);
                Assert.True(r.Ok, r.Message);
            }

            Assert.Equal(before, File.ReadAllBytes(conf));
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(conf));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(conf), "rclone-kopie-*"));
        }

        [Fact]
        public void TempCopy_CopiesConfig_DisposeDeletesCopyAndLeftovers()
        {
            TestRemote.Create(Path.Combine(dir.Path, "remote"), "");
            string copyFile;
            using (var c = RcloneConfig.TempCopy())
            {
                copyFile = c.File;
                Assert.NotEqual(RcloneConfig.FilePath, copyFile);
                Assert.Equal(File.ReadAllBytes(RcloneConfig.FilePath), File.ReadAllBytes(copyFile));
                var r = c.Rclone.Run(new List<string> { "listremotes" }, new Progress());
                Assert.Equal(0, r.ExitCode);
                Assert.Contains(TestRemote.Name + ":", r.StdOut);
                File.WriteAllText(copyFile + ".old", "x");          // Zwischenstand, wie rclone ihn beim Speichern anlegt
                File.WriteAllText(copyFile + "123456", "x");
            }
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(copyFile), Path.GetFileName(copyFile) + "*"));
        }

        [Fact]
        public void ConfigStep_TextAroundJson_ObjectIsUsed()
        {
            string json = File.ReadAllText(Path.Combine(TestEnv.RepoRoot, "tests", "ArchiveManager.Tests", "Data", "dropbox-config_is_local.json"));
            var s = ConfigStep.Parse("Hinweis vorab\n" + json + "\nnoch eine Zeile");
            Assert.False(s.Failed, s.Error);
            Assert.Equal("config_is_local", s.Name);
            Assert.True(ConfigStep.Parse("kein JSON").Failed);
        }

        // ---------- UNC ----------

        [Fact]
        public void ToUnc_LocalPath_Unchanged()
        {
            string sys = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            Assert.Equal(sys, NetPath.ToUnc(sys));
            Assert.Equal(@"C:\", NetPath.ToUnc(@"C:\"));
            Assert.Equal("", NetPath.ToUnc(""));
            Assert.Null(NetPath.ToUnc(null));
        }

        [Fact]
        public void ToUnc_UncPath_Unchanged()
        {
            Assert.Equal(@"\\server\freigabe\Sicherung", NetPath.ToUnc(@"\\server\freigabe\Sicherung"));
        }

        [Fact]
        public void ToUnc_NetworkDrive_RewrittenToShare()
        {
            NetPath.DriveToUnc = d => string.Equals(d, "Q:", StringComparison.OrdinalIgnoreCase) ? @"\\server\freigabe" : null;
            Assert.Equal(@"\\server\freigabe\Sicherung\Archiv", NetPath.ToUnc(@"Q:\Sicherung\Archiv"));
            Assert.Equal(@"\\server\freigabe\Sicherung", NetPath.ToUnc(@"q:\Sicherung"));
            Assert.Equal(@"\\server\freigabe", NetPath.ToUnc(@"Q:\"));
            Assert.Equal(@"R:\Sicherung", NetPath.ToUnc(@"R:\Sicherung"));
        }

        // ---------- Antworten auf rclones Fragen ----------

        [Fact]
        public void AutoAnswer_ConfigIsLocal_True()
        {
            var s = Recorded("dropbox-config_is_local.json");
            Assert.Equal("config_is_local", s.Name);
            Assert.Equal("true", TargetSetup.AutoAnswer(TargetKind.Dropbox, s));
            Assert.True(TargetSetup.OpensBrowser(s, "true"));
            Assert.False(TargetSetup.OpensBrowser(s, "false"));
        }

        [Fact]
        public void AutoAnswer_OneDriveConfigType_Onedrive()
        {
            var s = Recorded("onedrive-config_type.json");
            Assert.Equal("config_type", s.Name);
            Assert.Equal("onedrive", TargetSetup.AutoAnswer(TargetKind.OneDrive, s));
            Assert.Null(TargetSetup.AutoAnswer(TargetKind.Dropbox, s));   // nur bei OneDrive
        }

        [Fact]
        public void AutoAnswer_UnknownQuestion_Null()
        {
            // Google: „gemeinsame Client-ID wird eingestellt – trotzdem weiter?“ beantwortet nur der Nutzer (R6)
            var s = Recorded("drive-client_id_warning.json");
            Assert.Equal("config_shared_client_id", s.Name);
            Assert.Null(TargetSetup.AutoAnswer(TargetKind.GoogleDrive, s));
            Assert.Null(TargetSetup.Answer(TargetKind.GoogleDrive, s, null, null));
            Assert.Null(TargetSetup.AutoAnswer(TargetKind.Dropbox, new ConfigStep { State = "x", Name = "irgendwas" }));
        }

        [Fact]
        public void AutoAnswer_DriveTeamDrive_False_Scope_Drive()
        {
            var s = Recorded("drive-config_change_team_drive.json");
            Assert.Equal("config_change_team_drive", s.Name);
            Assert.Equal("false", TargetSetup.AutoAnswer(TargetKind.GoogleDrive, s));
            var scope = new ConfigStep { State = "*all-set,6,false", Name = "scope", Default = "" };
            Assert.Equal("drive", TargetSetup.AutoAnswer(TargetKind.GoogleDrive, scope));
        }

        [Fact]
        public void Answer_OwnClient_SecretOnlyFromCaller_OtherOptionsDefault()
        {
            var secret = new ConfigStep { State = "*all-set,1,false", Name = "client_secret", Default = "" };
            Assert.Null(TargetSetup.AutoAnswer(TargetKind.Dropbox, secret));
            Assert.Equal("geheim", TargetSetup.Answer(TargetKind.Dropbox, secret, "id", "geheim"));
            Assert.True(TargetSetup.IsSecret(secret));
            var id = new ConfigStep { State = "client_id_set", Name = "client_id", Default = "" };
            Assert.Null(TargetSetup.AutoAnswer(TargetKind.GoogleDrive, id));
            Assert.Equal("id", TargetSetup.Answer(TargetKind.GoogleDrive, id, "id", "geheim"));
            Assert.False(TargetSetup.IsSecret(id));
            // weitere Optionen, die rclone nur wegen der eigenen Client-ID (--all) fragt: Vorgabe
            var region = new ConfigStep { State = "*all-set,6,false", Name = "region", Default = "global" };
            Assert.Equal("global", TargetSetup.AutoAnswer(TargetKind.OneDrive, region));
            var adv = new ConfigStep { State = "*all-advanced", Name = "config_fs_advanced", Default = "false" };
            Assert.Equal("false", TargetSetup.AutoAnswer(TargetKind.OneDrive, adv));
        }

        // ---------- Webadresse ----------

        [Fact]
        public void WebUrl_Dropbox_EncodesSegments()
        {
            var t = new BackupTarget { Kind = TargetKind.Dropbox, Remote = "dropbox-1", Path = "Archiv/Ä b" };
            Assert.Equal("https://www.dropbox.com/home/Archiv/%C3%84%20b", TargetSetup.WebUrl(t));
        }

        [Fact]
        public void WebUrl_LocalNull_OthersStartPage()
        {
            Assert.Null(TargetSetup.WebUrl(new BackupTarget { Kind = TargetKind.Local, Path = @"C:\x" }));
            Assert.Null(TargetSetup.WebUrl(new BackupTarget { Kind = TargetKind.Network, Path = @"\\s\f" }));
            Assert.Equal("https://onedrive.live.com/", TargetSetup.WebUrl(new BackupTarget { Kind = TargetKind.OneDrive, Path = "a/b" }));
            Assert.Equal("https://drive.google.com/drive/my-drive", TargetSetup.WebUrl(new BackupTarget { Kind = TargetKind.GoogleDrive, Path = "a" }));
            Assert.Equal("https://www.dropbox.com/home", TargetSetup.WebUrl(new BackupTarget { Kind = TargetKind.Dropbox, Path = "" }));
        }

        // ---------- Anmeldung ----------

        [Fact]
        public void StartLogin_OwnClientId_SecretAskedByRclone_OnlyViaContinue()
        {
            var a = new Account { Remote = "dropbox-eigen", Name = "Dropbox", Kind = TargetKind.Dropbox };
            var p = new Progress();
            var s = TargetSetup.StartLogin(a, false, "meine-client-id", p, out bool isNew);
            Assert.True(isNew);
            Assert.False(s.Failed, s.Error);
            Assert.Equal("client_secret", s.Name);
            Assert.Equal("GEHEIM-0815", TargetSetup.Answer(a.Kind, s, "meine-client-id", "GEHEIM-0815"));
            var calls = new List<string>(RcloneConfig.LastStepCalls);
            s = RcloneConfig.Continue(a.Remote, s, "GEHEIM-0815", p);
            calls.AddRange(RcloneConfig.LastStepCalls);
            for (int i = 0; i < 5 && !s.Done && !TargetSetup.OpensBrowser(s, "true"); i++)
            {
                string ans = TargetSetup.Answer(a.Kind, s, "meine-client-id", "GEHEIM-0815");
                Assert.True(ans != null, "unbeantwortete Frage " + s.Name);
                s = RcloneConfig.Continue(a.Remote, s, ans, p);
                calls.AddRange(RcloneConfig.LastStepCalls);
            }
            Assert.Equal("config_is_local", s.Name);      // weiter ginge es mit der Browser-Anmeldung (hier nicht)
            Assert.All(calls, c => Assert.DoesNotContain("GEHEIM", c));
            var show = Rclone.ForUser().Run(new List<string> { "config", "show", a.Remote }, new Progress());
            Assert.Contains("client_secret = GEHEIM-0815", show.StdOut);
            Assert.Contains("client_id = meine-client-id", show.StdOut);
            RcloneConfig.Delete(a.Remote);
        }

        [Fact]
        public void StartLogin_Relogin_ExistingRemote_Reconnects_NotNew()
        {
            RcloneConfig.Begin("dropbox-da", "dropbox", null, new Progress());
            var a = new Account { Remote = "dropbox-da", Name = "Dropbox", Kind = TargetKind.Dropbox };
            var s = TargetSetup.StartLogin(a, true, null, new Progress(), out bool isNew);
            Assert.False(isNew);
            Assert.False(s.Failed, s.Error);
            Assert.Contains(RcloneConfig.LastStepCalls, c => c.Contains("config_refresh_token=true"));
            Assert.Contains("dropbox-da", RcloneConfig.Remotes());
            Assert.Empty(Directory.GetFiles(data, "rclone.conf.verloren-*"));
        }

        [Fact]
        public void StartLogin_Relogin_PasswordLost_ResetsOnce_BeginsSameRemote()
        {
            RcloneConfig.Begin("dropbox-alt", "dropbox", null, new Progress());
            RcloneConfig.Begin("drive-alt", "drive", null, new Progress());
            File.Delete(Path.Combine(data, "rclone.pass"));
            Assert.True(RcloneConfig.PasswordLost());

            var a = new Account { Remote = "dropbox-alt", Name = "Dropbox", Kind = TargetKind.Dropbox };
            var s = TargetSetup.StartLogin(a, true, null, new Progress(), out bool isNew);
            Assert.True(isNew);                                  // Abbruch → Delete
            Assert.False(s.Failed, s.Error);
            Assert.Equal("config_is_local", s.Name);
            Assert.Single(Directory.GetFiles(data, "rclone.conf.verloren-*"));
            Assert.False(RcloneConfig.PasswordLost());
            Assert.Equal(new[] { "dropbox-alt" }, RcloneConfig.Remotes().ToArray());

            // zweites Konto: kein zweites Beiseitelegen, dasselbe Remote neu
            var b = new Account { Remote = "drive-alt", Name = "Google Drive", Kind = TargetKind.GoogleDrive };
            var s2 = TargetSetup.StartLogin(b, true, null, new Progress(), out bool isNew2);
            Assert.True(isNew2);
            Assert.Equal("config_shared_client_id", s2.Name);
            Assert.Single(Directory.GetFiles(data, "rclone.conf.verloren-*"));
            Assert.Contains("drive-alt", RcloneConfig.Remotes());
        }

        // ---------- Namen ----------

        [Fact]
        public void AccountName_Numbered_PerProvider()
        {
            var list = new List<Account>();
            Assert.Equal("Dropbox", TargetSetup.AccountName(TargetKind.Dropbox, list));
            list.Add(new Account { Name = "Dropbox", Kind = TargetKind.Dropbox });
            Assert.Equal("Dropbox 2", TargetSetup.AccountName(TargetKind.Dropbox, list));
            list.Add(new Account { Name = "dropbox 2", Kind = TargetKind.Dropbox });
            Assert.Equal("Dropbox 3", TargetSetup.AccountName(TargetKind.Dropbox, list));
            Assert.Equal("OneDrive", TargetSetup.AccountName(TargetKind.OneDrive, list));
            Assert.Equal("Google Drive", TargetSetup.AccountName(TargetKind.GoogleDrive, list));
        }

        [Fact]
        public void SuggestName_FromPathOrAccount_UniqueInJob()
        {
            var taken = new List<string> { "Archiv" };
            Assert.Equal("Archiv 2", TargetSetup.SuggestName(new BackupTarget { Kind = TargetKind.Local, Path = @"D:\Sicherung\Archiv" }, null, taken));
            Assert.Equal("E:", TargetSetup.SuggestName(new BackupTarget { Kind = TargetKind.Local, Path = @"E:\" }, null, taken));
            Assert.Equal("backup", TargetSetup.SuggestName(new BackupTarget { Kind = TargetKind.Network, Path = @"\\nas\backup" }, null, taken));
            Assert.Equal("Dropbox 2", TargetSetup.SuggestName(new BackupTarget { Kind = TargetKind.Dropbox, Path = "Archiv" }, "Dropbox 2", taken));
        }

        [Fact]
        public void SameTarget_CaseInsensitive_LocalViaUnc_CloudByRemoteAndPath()
        {
            NetPath.DriveToUnc = d => string.Equals(d, "Q:", StringComparison.OrdinalIgnoreCase) ? @"\\server\freigabe" : null;
            var a = new BackupTarget { Kind = TargetKind.Network, Path = @"\\Server\Freigabe\Sich" };
            Assert.True(TargetSetup.SameTarget(a, new BackupTarget { Kind = TargetKind.Network, Path = @"q:\sich\" }));
            Assert.False(TargetSetup.SameTarget(a, new BackupTarget { Kind = TargetKind.Network, Path = @"\\Server\Freigabe\Sich2" }));
            var c = new BackupTarget { Kind = TargetKind.Dropbox, Remote = "dropbox-1", Path = "archiv/x" };
            Assert.True(TargetSetup.SameTarget(c, new BackupTarget { Kind = TargetKind.Dropbox, Remote = "DROPBOX-1", Path = "/Archiv/X/" }));
            Assert.False(TargetSetup.SameTarget(c, new BackupTarget { Kind = TargetKind.Dropbox, Remote = "dropbox-2", Path = "archiv/x" }));
            Assert.False(TargetSetup.SameTarget(c, new BackupTarget { Kind = TargetKind.Local, Path = "archiv/x" }));
        }

        [Fact]
        public void LocalPlace_FullPathOnly_NetworkDriveAsUnc()
        {
            NetPath.DriveToUnc = d => string.Equals(d, "Q:", StringComparison.OrdinalIgnoreCase) ? @"\\server\freigabe" : null;
            Assert.Null(TargetSetup.LocalPlace("", out _));
            Assert.Null(TargetSetup.LocalPlace(@"Sicherung\Archiv", out _));
            Assert.Null(TargetSetup.LocalPlace(@"C:Sicherung", out _));
            Assert.Equal(@"\\server\freigabe\Sich", TargetSetup.LocalPlace(@" q:\Sich\ ", out var k1));
            Assert.Equal(TargetKind.Network, k1);
            Assert.Equal(@"\\nas\backup", TargetSetup.LocalPlace(@"\\nas\backup\", out var k2));
            Assert.Equal(TargetKind.Network, k2);
            string sys = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            Assert.Equal(sys, TargetSetup.LocalPlace(sys + @"\", out var k3));
            Assert.Equal(TargetKind.Local, k3);
            Assert.Equal(@"C:\", TargetSetup.LocalPlace(@"C:\", out _));
        }

        [Fact]
        public void TargetNameError_EmptyOrTakenInJob()
        {
            var job = new BackupJob { Name = "A" };
            job.Targets.Add(new BackupTarget { Name = "NAS", Kind = TargetKind.Network, Path = @"\\nas\b" });
            Assert.NotNull(TargetSetup.TargetNameError("  ", job));
            Assert.NotNull(TargetSetup.TargetNameError("nas", job));
            Assert.Null(TargetSetup.TargetNameError("Dropbox", job));
            Assert.True(TargetSetup.InJob(job, new BackupTarget { Kind = TargetKind.Network, Path = @"\\NAS\b\" }));
            Assert.False(TargetSetup.InJob(job, new BackupTarget { Kind = TargetKind.Network, Path = @"\\nas\c" }));
        }

        [Fact]
        public void Where_LocalPath_CloudProviderAndAccount()
        {
            Assert.Equal(@"E:\Sich", TargetSetup.Where(new BackupTarget { Kind = TargetKind.Local, Path = @"E:\Sich" }, null));
            Assert.Equal("Dropbox: /Archiv/2026", TargetSetup.Where(new BackupTarget { Kind = TargetKind.Dropbox, Path = "Archiv/2026" }, "Dropbox"));
            Assert.Equal("Dropbox (Team): /Archiv", TargetSetup.Where(new BackupTarget { Kind = TargetKind.Dropbox, Path = "Archiv" }, "Team"));
        }

        [Fact]
        public void SignOut_OnlyWithoutTargets_DeletesRemoteAndAccount()
        {
            RcloneConfig.Begin("dropbox-frei", "dropbox", null, new Progress());
            RcloneConfig.Begin("dropbox-belegt", "dropbox", null, new Progress());
            var frei = new Account { Remote = "dropbox-frei", Name = "Dropbox", Kind = TargetKind.Dropbox };
            var belegt = new Account { Remote = "dropbox-belegt", Name = "Dropbox 2", Kind = TargetKind.Dropbox };
            AccountStore.Save(new List<Account> { frei, belegt });
            var job = new BackupJob { Name = "Archiv" };
            job.Targets.Add(new BackupTarget { Name = "D", Kind = TargetKind.Dropbox, Remote = "dropbox-belegt", Path = "x" });

            Assert.Throws<InvalidOperationException>(() => TargetSetup.SignOut(belegt, new[] { job }));
            Assert.Contains("dropbox-belegt", RcloneConfig.Remotes());

            TargetSetup.SignOut(frei, new[] { job });
            Assert.DoesNotContain("dropbox-frei", RcloneConfig.Remotes());
            Assert.Equal(new[] { "dropbox-belegt" }, AccountStore.Load().Select(a => a.Remote).ToArray());
        }

        [Fact]
        public void SignOut_PasswordLost_RemovesAccountOnly()
        {
            RcloneConfig.Begin("dropbox-weg", "dropbox", null, new Progress());
            var a = new Account { Remote = "dropbox-weg", Name = "Dropbox", Kind = TargetKind.Dropbox };
            AccountStore.Save(new List<Account> { a });
            File.Delete(Path.Combine(data, "rclone.pass"));
            string conf = File.ReadAllText(RcloneConfig.FilePath);
            TargetSetup.SignOut(a, new BackupJob[0]);
            Assert.Empty(AccountStore.Load());
            Assert.Equal(conf, File.ReadAllText(RcloneConfig.FilePath));   // unlesbare Konfiguration bleibt unangetastet
        }

        // ---------- Anmeldeablauf (CloudLogin) ----------

        [Fact]
        public void CloudLogin_New_CancelBeforeBrowser_RemoteDeleted_NoAccount()
        {
            var login = CloudLogin.New(TargetKind.Dropbox, "Dropbox", null, null);
            login.Start();
            Assert.True(login.IsNew);
            Assert.Equal(LoginPhase.Auto, login.Phase);
            Assert.True(login.OpensBrowser);                       // nächster Schritt wäre die Browser-Anmeldung (hier nicht)
            Assert.Contains(login.Account.Remote, RcloneConfig.Remotes());
            login.Cancel();
            Assert.Equal(LoginPhase.Cancelled, login.Phase);
            login.CleanUp();
            Assert.DoesNotContain(login.Account.Remote, RcloneConfig.Remotes());
            Assert.Empty(AccountStore.Load());
        }

        [Fact]
        public void CloudLogin_TokenWithoutBrowser_Done_AccountSaved_TokenNotOnCommandLine()
        {
            var login = CloudLogin.New(TargetKind.Dropbox, "Meine Dropbox", null, null);
            login.Start();
            login.Send("false");                                    // ohne Browser: rclone fragt nach dem Token
            Assert.Equal(LoginPhase.Ask, login.Phase);
            Assert.Equal("config_token", login.Step.Name);
            Assert.True(TargetSetup.IsSecret(login.Step));
            login.Send("{\"access_token\":\"GEHEIM-TOKEN\",\"token_type\":\"bearer\",\"expiry\":\"2099-01-01T00:00:00Z\"}");
            Assert.Equal(LoginPhase.Done, login.Phase);
            Assert.All(RcloneConfig.LastStepCalls, c => Assert.DoesNotContain("GEHEIM", c));
            var saved = AccountStore.Load();
            Assert.Single(saved);
            Assert.Equal(login.Account.Remote, saved[0].Remote);
            Assert.Equal("Meine Dropbox", saved[0].Name);
            login.CleanUp();                                        // nach Erfolg: nichts löschen
            Assert.Contains(login.Account.Remote, RcloneConfig.Remotes());
        }

        [Fact]
        public void CloudLogin_New_Failure_CleanUpDeletesRemote()
        {
            var login = CloudLogin.New(TargetKind.Dropbox, "Dropbox", null, null);
            login.Start();
            login.Send("false");
            login.Send("kein gültiges Token");
            Assert.Equal(LoginPhase.Failed, login.Phase);
            Assert.False(string.IsNullOrEmpty(login.Error));
            login.CleanUp();
            Assert.DoesNotContain(login.Account.Remote, RcloneConfig.Remotes());
            Assert.Empty(AccountStore.Load());
        }

        [Fact]
        public void CloudLogin_Relogin_Existing_CancelNeverDeletes()
        {
            RcloneConfig.Begin("dropbox-da", "dropbox", null, new Progress());
            var a = new Account { Remote = "dropbox-da", Name = "Dropbox", Kind = TargetKind.Dropbox };
            AccountStore.Save(new List<Account> { a });
            var login = new CloudLogin(a, true, null, null);
            login.Start();
            Assert.False(login.IsNew);
            Assert.Equal("config_is_local", login.Step.Name);
            login.Cancel();
            login.CleanUp();
            Assert.Contains("dropbox-da", RcloneConfig.Remotes());
            Assert.Single(AccountStore.Load());
        }

        // I4: Weist rclone eine Antwort zurück und stellt dieselbe Frage mit Fehlermeldung erneut, antwortet das Programm nicht
        // noch einmal automatisch (sonst Endlosschleife, bei config_is_local mit immer neuem Browserfenster) – der Nutzer sieht
        // die Frage samt Meldung
        [Fact]
        public void CloudLogin_QuestionWithError_GoesToUser_NoAutoAnswer()
        {
            var login = CloudLogin.New(TargetKind.Dropbox, "Dropbox", null, null);
            login.Evaluate(Recorded("dropbox-config_is_local.json"));
            Assert.Equal(LoginPhase.Auto, login.Phase);
            Assert.Equal("true", login.AutoAnswer);

            var again = Recorded("dropbox-config_is_local-error.json");
            Assert.Equal("config_is_local", again.Name);
            Assert.False(string.IsNullOrEmpty(again.Error));
            login.Evaluate(again);
            Assert.Equal(LoginPhase.Ask, login.Phase);
            Assert.Null(login.AutoAnswer);
            Assert.False(login.OpensBrowser);
            Assert.Same(again, login.Step);

            // ebenso die Antworten aus der eigenen Client-ID
            var own = CloudLogin.New(TargetKind.GoogleDrive, "Google", "meine-id", "geheim");
            own.Evaluate(new ConfigStep { State = "*all-set,0,false", Name = "client_id" });
            Assert.Equal(LoginPhase.Auto, own.Phase);
            own.Evaluate(new ConfigStep { State = "*all-set,0,false", Name = "client_id", Error = "invalid client_id" });
            Assert.Equal(LoginPhase.Ask, own.Phase);
            Assert.Null(own.AutoAnswer);
        }

        // I4 (T8): Wirft der Beginn unerwartet (hier: rclone lässt sich nicht starten), steht IsNew trotzdem – ein schon
        // angelegtes Remote würde beim Abbruch gelöscht
        [Fact]
        public void CloudLogin_Start_UnexpectedException_StillSetsIsNew()
        {
            var login = CloudLogin.New(TargetKind.Dropbox, "Dropbox", null, null);
            BackupPaths.RcloneOverride = Path.Combine(dir.Path, "gibt-es-nicht", "rclone.exe");
            Assert.ThrowsAny<Exception>(() => login.Start());
            Assert.True(login.IsNew);
        }

        [Fact]
        public void CloudLogin_QuestionTexts()
        {
            var s = Recorded("drive-client_id_warning.json");
            var c = CloudLogin.Choices(s);
            Assert.Equal(new[] { "true", "false" }, c.Select(x => x.Key).ToArray());
            Assert.Equal(new[] { L.T("Ja"), L.T("Nein") }, c.Select(x => x.Value).ToArray());
            Assert.False(string.IsNullOrEmpty(CloudLogin.Hint(s)));
            var t = CloudLogin.Choices(Recorded("onedrive-config_type.json"));
            Assert.Equal("OneDrive Personal or Business (onedrive)", t[0].Value);
            Assert.Equal("Sharepoint site name or URL (url)", t[2].Value);
        }

        // ---------- Verschlüsselt: Kennwort, Verbinden, Ablageart ----------

        const string RepoPw = "geüheim \"$x\" %PATH% ß";   // beim Verbinden gilt jedes Kennwort, auch eines, das EntryError ablehnte

        BackupTarget RepoTarget()
        {
            return new BackupTarget { Name = "Tresor", Kind = TargetKind.Local, Path = Path.Combine(dir.Path, "tresor"), Mode = StoreMode.Encrypted };
        }

        // ein Repository mit dem Kennwort RepoPw und je einem Stand für jede Marke
        BackupTarget MakeRepo(params string[] tags)
        {
            var t = RepoTarget();
            Directory.CreateDirectory(t.Path);
            ResticRepo.Init(t, RepoPw, new Progress());
            string file = Path.Combine(dir.Path, "quelle.txt");
            File.WriteAllText(file, "Inhalt");
            string list = Path.Combine(dir.Path, "liste.bin");
            File.WriteAllBytes(list, new System.Text.UTF8Encoding(false).GetBytes(file + "\0"));
            foreach (string tag in tags)
            {
                var r = Restic.For(t, RepoPw).Run(new[] { "backup", "--files-from-raw", list, "--tag", tag }, new Progress());
                Assert.True(r.ExitCode == 0, "Rückgabewert " + r.ExitCode + ": " + string.Join(" | ", r.Errors));
            }
            return t;
        }

        // Der Assistent legt nichts im Datenordner ab: kein Kennwort, keine Bindung
        void AssertNothingStored()
        {
            Assert.False(Directory.Exists(Path.Combine(data, "kennwort")), "Kennwortordner angelegt");
            Assert.False(Directory.Exists(Path.Combine(data, "stand")), "Zustandsordner angelegt");
        }

        [Fact]
        public void SecretNeeded_Cases()
        {
            var none = new BackupJob { Name = "Ohne" };
            Assert.Equal(SecretStep.Create, TargetSetup.SecretNeeded(none, RepoPlace.Empty));
            Assert.Equal(SecretStep.Connect, TargetSetup.SecretNeeded(none, RepoPlace.Repository));
            Assert.Equal(SecretStep.None, TargetSetup.SecretNeeded(none, RepoPlace.Foreign));
            Assert.Equal(SecretStep.None, TargetSetup.SecretNeeded(none, RepoPlace.Unreachable));

            var pending = new BackupJob { Name = "Vorbereitet", PendingPassword = "ABCDE-FGHJK-LMNPQ" };
            Assert.Equal(SecretStep.None, TargetSetup.SecretNeeded(pending, RepoPlace.Empty));
            Assert.Equal(SecretStep.Connect, TargetSetup.SecretNeeded(pending, RepoPlace.Repository));

            var stored = new BackupJob { Name = "Gespeichert" };
            JobSecret.Write(stored.Id, "gespeichertes Kennwort");
            Assert.Equal(SecretStep.None, TargetSetup.SecretNeeded(stored, RepoPlace.Empty));
            Assert.Equal(SecretStep.Connect, TargetSetup.SecretNeeded(stored, RepoPlace.Repository));
        }

        [Fact]
        public void ConnectCheck_RightPassword_SetsPendingRepoIdAndPassword()
        {
            var t = MakeRepo("csam-aaaa1111");
            var job = new BackupJob { Name = "Neu" };
            var mine = RepoTarget();
            string err = TargetSetup.ConnectCheck(job, mine, RepoPw, new Progress(), out var tags);
            Assert.Null(err);
            Assert.Equal(ResticRepo.Open(t, RepoPw, new Progress()), mine.PendingRepoId);
            Assert.Matches("^[0-9a-f]{64}$", mine.PendingRepoId);
            Assert.Equal(RepoPw, job.PendingPassword);
            Assert.Null(mine.PendingTag);   // die Marke wählt der Assistent (ConnectTag)
            AssertNothingStored();
        }

        [Fact]
        public void ConnectCheck_WrongPassword_Text_NothingSet()
        {
            MakeRepo("csam-aaaa1111");
            var job = new BackupJob { Name = "Neu" };
            var mine = RepoTarget();
            string err = TargetSetup.ConnectCheck(job, mine, "ganz anderes Kennwort", new Progress(), out var tags);
            Assert.Equal(L.T("Das Kennwort passt nicht zu dieser Sicherung."), err);
            Assert.Null(mine.PendingRepoId);
            Assert.Null(mine.PendingTag);
            Assert.Null(job.PendingPassword);
            Assert.Empty(tags);
            Assert.NotNull(TargetSetup.ConnectCheck(job, mine, "", new Progress(), out tags));   // leer: gar nicht erst versucht
            Assert.Null(job.PendingPassword);
            AssertNothingStored();
        }

        [Fact]
        public void ConnectCheck_JobHasOtherPassword_Refused()
        {
            MakeRepo("csam-aaaa1111");
            var job = new BackupJob { Name = "Mit Kennwort", PendingPassword = "ABCDE-FGHJK-LMNPQ-RSTUV" };
            var mine = RepoTarget();
            // auch mit dem richtigen Kennwort der Sicherung: der Auftrag hat schon ein anderes
            string err = TargetSetup.ConnectCheck(job, mine, RepoPw, new Progress(), out var tags);
            Assert.Equal(L.T("Diese Sicherung hat ein anderes Kennwort als der Auftrag. Bitte einen eigenen Auftrag für sie anlegen."), err);
            Assert.Null(mine.PendingRepoId);
            Assert.Equal("ABCDE-FGHJK-LMNPQ-RSTUV", job.PendingPassword);

            // gespeichertes Kennwort des Auftrags ebenso
            var stored = new BackupJob { Name = "Gespeichert" };
            JobSecret.Write(stored.Id, "ABCDE-FGHJK-LMNPQ-RSTUV");
            Assert.Equal(err, TargetSetup.ConnectCheck(stored, mine, RepoPw, new Progress(), out tags));
            Assert.Null(stored.PendingPassword);
            Assert.Null(mine.PendingRepoId);

            // passt das Kennwort des Auftrags, geht es – das getippte spielt dann keine Rolle, nichts Neues vorgemerkt
            var same = new BackupJob { Name = "Gleich", PendingPassword = RepoPw };
            Assert.Null(TargetSetup.ConnectCheck(same, mine, "", new Progress(), out tags));
            Assert.Equal(64, mine.PendingRepoId.Length);
            Assert.Equal(RepoPw, same.PendingPassword);
        }

        [Fact]
        public void ConnectCheck_ReturnsTagsOfRepo()
        {
            MakeRepo("csam-bbbb2222", "csam-aaaa1111", "csam-bbbb2222");
            var job = new BackupJob { Name = "Neu" };
            Assert.Null(TargetSetup.ConnectCheck(job, RepoTarget(), RepoPw, new Progress(), out var tags));
            Assert.Equal(new[] { "csam-aaaa1111", "csam-bbbb2222" }, tags.ToArray());

            // Auswahl der Marke: mehrere → fragen (null), genau eine → diese, keine → die des Auftrags
            Assert.Null(TargetSetup.ConnectTag(job, tags));
            Assert.Equal("csam-bbbb2222", TargetSetup.ConnectTag(job, new List<string> { "csam-bbbb2222" }));
            Assert.Equal(ResticRepo.DefaultTag(job), TargetSetup.ConnectTag(job, new List<string>()));

            // ein Repository ohne Stände: keine Marken
            Directory.Delete(RepoTarget().Path, true);
            MakeRepo();
            Assert.Null(TargetSetup.ConnectCheck(new BackupJob(), RepoTarget(), RepoPw, new Progress(), out tags));
            Assert.Empty(tags);
        }

        [Fact]
        public void ModeBlocker_ForeignFolder_Text()
        {
            string probe = L.T("Der Zielordner ist nicht leer und enthält keine verschlüsselte Sicherung. Bitte einen leeren Ordner wählen.");
            Assert.Equal(probe, TargetSetup.ModeBlocker(RepoPlace.Foreign, StoreMode.Encrypted, probe));
            Assert.Contains(L.T("Bitte einen leeren Ordner wählen."), TargetSetup.ModeBlocker(RepoPlace.Foreign, StoreMode.Encrypted, ""));
            Assert.Equal("nicht erreichbar", TargetSetup.ModeBlocker(RepoPlace.Unreachable, StoreMode.Encrypted, "nicht erreichbar"));
            Assert.Null(TargetSetup.ModeBlocker(RepoPlace.Empty, StoreMode.Encrypted, ""));
            Assert.Null(TargetSetup.ModeBlocker(RepoPlace.Repository, StoreMode.Encrypted, ""));
            // eine vorhandene Sicherung ohne Verschlüsselung bleibt für Zeitreise und Spiegel wählbar (wie bisher)
            Assert.Null(TargetSetup.ModeBlocker(RepoPlace.Foreign, StoreMode.TimeTravel, probe));
            Assert.Null(TargetSetup.ModeBlocker(RepoPlace.Foreign, StoreMode.Mirror, probe));
            Assert.Null(TargetSetup.ModeBlocker(RepoPlace.Empty, StoreMode.Mirror, ""));
        }

        [Fact]
        public void ModeBlocker_TimeTravelIntoRepo_Text()
        {
            string tt = TargetSetup.ModeBlocker(RepoPlace.Repository, StoreMode.TimeTravel, "");
            string mi = TargetSetup.ModeBlocker(RepoPlace.Repository, StoreMode.Mirror, "");
            Assert.False(string.IsNullOrEmpty(tt));
            Assert.Equal(tt, mi);
            Assert.Contains("verschlüsselte Sicherung", tt);

            // echt erkannt: ein Repository am Ziel
            var t = MakeRepo();
            var place = ResticRepo.Probe(t, new Progress(), out string msg);
            Assert.Equal(RepoPlace.Repository, place);
            Assert.Equal(tt, TargetSetup.ModeBlocker(place, StoreMode.TimeTravel, msg));
        }

        [Fact]
        public void Probe_OnConfigCopy_SameAsResticRepo()
        {
            var t = RepoTarget();
            Directory.CreateDirectory(t.Path);
            Assert.Equal(RepoPlace.Empty, TargetSetup.Probe(t, new Progress(), out string msg));
            Assert.Equal("", msg);
            ResticRepo.Init(t, RepoPw, new Progress());
            Assert.Equal(RepoPlace.Repository, TargetSetup.Probe(t, new Progress(), out msg));

            // Cloud-Adressform über ein alias-Remote: ein fremder Ordner
            string aliasRoot = Path.Combine(dir.Path, "remote");
            Directory.CreateDirectory(Path.Combine(aliasRoot, "Archiv", "aktuell"));
            var c = TestRemote.Create(aliasRoot, "Archiv");
            Assert.Equal(RepoPlace.Foreign, TargetSetup.Probe(c, new Progress(), out msg));
            Assert.Contains("Bitte einen leeren Ordner wählen", msg);
        }

        [Fact]
        public void SheetJob_AddsTarget_ReadsNoBinding_WritesNothing()
        {
            var job = new BackupJob { Name = "Archiv" };
            job.Targets.Add(new BackupTarget { Name = "Alt", Kind = TargetKind.Local, Path = @"E:\alt", Mode = StoreMode.Encrypted });
            job.Targets.Add(new BackupTarget { Name = "Zeitreise", Kind = TargetKind.Local, Path = @"E:\zr" });
            var added = RepoTarget();
            added.PendingRepoId = new string('a', 64);
            added.PendingTag = "csam-uebernommen";
            var sj = TargetSetup.SheetJob(job, added);
            Assert.Equal(3, sj.Targets.Count);
            Assert.Equal(2, job.Targets.Count);                          // der Auftrag selbst bleibt unverändert
            Assert.Null(job.Targets[0].PendingTag);
            Assert.Equal("csam-uebernommen", sj.Targets[2].PendingTag);
            Assert.Equal(ResticRepo.DefaultTag(job), sj.Targets[0].PendingTag);

            string html = EmergencySheet.Html(sj, "ABCDE-FGHJK", new List<Account>(), new DateTime(2026, 12, 13));
            Assert.Contains("csam-uebernommen", html);
            Assert.Contains(ResticRepo.DefaultTag(job), html);
            AssertNothingStored();

            // ein Ziel mit gemerkter Bindung behält deren Marke
            ResticRepo.WriteBinding(job.Id, job.Targets[0].Id, new RepoBinding { RepoId = new string('b', 64), Tag = "csam-gemerkt" });
            sj = TargetSetup.SheetJob(job, added);
            Assert.Null(sj.Targets[0].PendingTag);
            Assert.Contains("csam-gemerkt", EmergencySheet.Html(sj, "ABCDE-FGHJK", null, DateTime.Now));
        }

        // ---------- Auftragsfenster: Kennwortschritt gesperrt, Kennwort eingeben, Ort ändern, Speichern ----------

        // Ein Auftrag mit einem verschlüsselten Ziel am Ort von RepoTarget, gebunden an die Kennung des Repositorys repo
        BackupJob BoundJob(BackupTarget repo)
        {
            var job = new BackupJob { Name = "Tresor-Auftrag" };
            var t = RepoTarget();
            t.SheetConfirmed = true;
            job.Targets.Add(t);
            ResticRepo.WriteBinding(job.Id, t.Id, new RepoBinding { RepoId = ResticRepo.Open(repo, RepoPw, new Progress()), Tag = ResticRepo.DefaultTag(job) });
            return job;
        }

        // Kennwortdatei da, aber nicht entschlüsselbar (anderer Benutzer oder Rechner)
        void LoseSecret(BackupJob job)
        {
            Directory.CreateDirectory(Path.Combine(data, "kennwort"));
            File.WriteAllText(Path.Combine(data, "kennwort", job.Id + ".pass"), Convert.ToBase64String(new byte[] { 1, 2, 3, 4 }));
            Assert.True(JobSecret.Lost(job.Id));
        }

        [Fact]
        public void SecretNeeded_LostPasswordWithExistingEncryptedTarget_Blocked()
        {
            var job = new BackupJob { Name = "Verloren" };
            job.Targets.Add(new BackupTarget { Name = "Alt", Kind = TargetKind.Local, Path = @"E:\alt", Mode = StoreMode.Encrypted });
            LoseSecret(job);
            // weder ein neues Kennwort (überschriebe das der vorhandenen Ziele) noch ein Verbinden mit einem anderen
            Assert.Equal(SecretStep.Blocked, TargetSetup.SecretNeeded(job, RepoPlace.Empty));
            Assert.Equal(SecretStep.Blocked, TargetSetup.SecretNeeded(job, RepoPlace.Repository));
            Assert.Equal(SecretStep.None, TargetSetup.SecretNeeded(job, RepoPlace.Foreign));
            // ein vorgemerktes Kennwort gilt
            job.PendingPassword = "ABCDE-FGHJK-LMNPQ";
            Assert.Equal(SecretStep.None, TargetSetup.SecretNeeded(job, RepoPlace.Empty));
        }

        [Fact]
        public void SecretNeeded_LostPasswordFileButNoEncryptedTarget_Create()
        {
            var job = new BackupJob { Name = "Ohne Tresor" };
            job.Targets.Add(new BackupTarget { Name = "Zeitreise", Kind = TargetKind.Local, Path = @"E:\zr" });
            LoseSecret(job);
            Assert.Equal(SecretStep.Create, TargetSetup.SecretNeeded(job, RepoPlace.Empty));
            Assert.Equal(SecretStep.Connect, TargetSetup.SecretNeeded(job, RepoPlace.Repository));
        }

        [Fact]
        public void SecretNeeded_MissingPasswordWithBoundTarget_Blocked()
        {
            // Kennwortdatei fehlt ganz, ein verschlüsseltes Ziel hat schon eine Sicherung: kein neues Kennwort
            var job = new BackupJob { Name = "Ohne Datei" };
            var t = new BackupTarget { Name = "Alt", Kind = TargetKind.Local, Path = @"E:\alt", Mode = StoreMode.Encrypted };
            job.Targets.Add(t);
            ResticRepo.WriteBinding(job.Id, t.Id, new RepoBinding { RepoId = new string('a', 64), Tag = ResticRepo.DefaultTag(job) });
            Assert.Null(JobSecret.Read(job.Id));
            Assert.False(JobSecret.Lost(job.Id));
            Assert.Equal(SecretStep.Blocked, TargetSetup.SecretNeeded(job, RepoPlace.Empty));
            Assert.Equal(SecretStep.Blocked, TargetSetup.SecretNeeded(job, RepoPlace.Repository));
        }

        [Fact]
        public void SecretNeeded_MissingPasswordUnboundTarget_Create()
        {
            // das verschlüsselte Ziel lief noch nie (keine Bindung): ein neues Kennwort sperrt niemanden aus
            var job = new BackupJob { Name = "Noch nie gelaufen" };
            job.Targets.Add(new BackupTarget { Name = "Neu", Kind = TargetKind.Local, Path = @"E:\neu", Mode = StoreMode.Encrypted });
            Assert.Equal(SecretStep.Create, TargetSetup.SecretNeeded(job, RepoPlace.Empty));
            Assert.Equal(SecretStep.Connect, TargetSetup.SecretNeeded(job, RepoPlace.Repository));
            AssertNothingStored();
        }

        [Fact]
        public void ApplyPending_BoundTargetWithoutMatchingPassword_Refused()
        {
            var job = new BackupJob { Name = "Gebunden" };
            var t = new BackupTarget { Name = "Alt", Kind = TargetKind.Local, Path = @"E:\alt", Mode = StoreMode.Encrypted };
            job.Targets.Add(t);
            ResticRepo.WriteBinding(job.Id, t.Id, new RepoBinding { RepoId = new string('a', 64), Tag = ResticRepo.DefaultTag(job) });
            // kein Kennwort abgelegt: ein vorgemerktes ersetzt nie das der vorhandenen Sicherung
            job.PendingPassword = "ABCDE-FGHJK-LMNPQ-RSTUV";
            Assert.Throws<InvalidOperationException>(() => JobSecret.ApplyPending(job));
            Assert.Null(JobSecret.Read(job.Id));
            // ein anderes lesbares ebenso nicht
            JobSecret.Write(job.Id, "bisheriges Kennwort");
            Assert.Throws<InvalidOperationException>(() => JobSecret.ApplyPending(job));
            Assert.Equal("bisheriges Kennwort", JobSecret.Read(job.Id));
            // dasselbe: nichts zu tun
            job.PendingPassword = "bisheriges Kennwort";
            JobSecret.ApplyPending(job);
            Assert.Null(job.PendingPassword);
            Assert.Equal("bisheriges Kennwort", JobSecret.Read(job.Id));
        }

        [Fact]
        public void EnterPassword_ReadableButWrongStored_Replaced()
        {
            var job = BoundJob(MakeRepo("csam-aaaa1111"));
            JobSecret.Write(job.Id, "lesbar, aber falsch");
            Assert.NotNull(TargetSetup.EnterPassword(job, "auch falsch", new Progress()));
            Assert.Equal("lesbar, aber falsch", JobSecret.Read(job.Id));
            Assert.Null(TargetSetup.EnterPassword(job, RepoPw, new Progress()));
            Assert.Equal(RepoPw, JobSecret.Read(job.Id));
        }

        [Fact]
        public void MoveCheck_SamePlace_NoChange()
        {
            var job = BoundJob(MakeRepo());
            JobSecret.Write(job.Id, RepoPw);
            var t = job.Targets[0];
            Assert.Null(TargetSetup.MoveCheck(job, t, new BackupTarget { Kind = TargetKind.Local, Path = t.Path + @"\" }, new Progress()));
            Assert.True(t.SheetConfirmed);   // derselbe Ort: keine Änderung, das Notfallblatt gilt weiter
            Assert.Equal(RepoTarget().Path, t.Path);
        }

        [Fact]
        public void EnterPassword_Right_Stored()
        {
            var job = BoundJob(MakeRepo("csam-aaaa1111"));
            LoseSecret(job);
            // jedes Kennwort, auch eines, das EntryError ablehnt: es ist das vorhandene vom Notfallblatt
            Assert.NotNull(JobSecret.EntryError(RepoPw));
            Assert.Null(TargetSetup.EnterPassword(job, RepoPw, new Progress()));
            Assert.Equal(RepoPw, JobSecret.Read(job.Id));
            Assert.False(JobSecret.Lost(job.Id));
        }

        [Fact]
        public void EnterPassword_Wrong_Text_NotStored()
        {
            var job = BoundJob(MakeRepo());
            LoseSecret(job);
            Assert.Equal(L.F("Das Kennwort passt nicht zur Sicherung am Ziel „{0}“.", "Tresor"),
                TargetSetup.EnterPassword(job, "ganz anderes Kennwort", new Progress()));
            Assert.True(JobSecret.Lost(job.Id));
            Assert.Equal(L.T("Bitte das Kennwort eingeben."), TargetSetup.EnterPassword(job, "", new Progress()));
            Assert.True(JobSecret.Lost(job.Id));
        }

        [Fact]
        public void EnterPassword_NoReachableBoundTarget_Refused()
        {
            // gebunden, aber die Sicherung ist nicht da (Laufwerk getrennt): nichts, gegen das sich prüfen ließe
            var job = BoundJob(MakeRepo());
            LoseSecret(job);
            Directory.Move(job.Targets[0].Path, Path.Combine(dir.Path, "weg"));
            string text = L.T("Das Kennwort ließ sich nicht prüfen: Keine Sicherung dieses Auftrags ist gerade erreichbar. Gespeichert wurde nichts.");
            Assert.Equal(text, TargetSetup.EnterPassword(job, RepoPw, new Progress()));
            Assert.True(JobSecret.Lost(job.Id));
            // ohne gemerkte Sicherung ebenso
            var unbound = new BackupJob { Name = "Ungebunden" };
            unbound.Targets.Add(RepoTarget());
            Assert.Equal(text, TargetSetup.EnterPassword(unbound, RepoPw, new Progress()));
            Assert.Null(JobSecret.Read(unbound.Id));
        }

        [Fact]
        public void MoveCheck_SameRepoMoved_Accepts_Unconfirms()
        {
            var job = BoundJob(MakeRepo("csam-aaaa1111"));
            JobSecret.Write(job.Id, RepoPw);
            var t = job.Targets[0];
            string moved = Path.Combine(dir.Path, "umgezogen", "tresor");
            Directory.CreateDirectory(Path.GetDirectoryName(moved));
            Directory.Move(t.Path, moved);
            Assert.Null(TargetSetup.MoveCheck(job, t, new BackupTarget { Kind = TargetKind.Local, Path = moved }, new Progress()));
            Assert.Equal(moved, t.Path);
            Assert.Equal(TargetKind.Local, t.Kind);
            Assert.Equal("", t.Remote);
            Assert.Equal(StoreMode.Encrypted, t.Mode);
            Assert.False(t.SheetConfirmed);   // das Notfallblatt nennt noch den alten Ort
        }

        [Fact]
        public void MoveCheck_OtherRepo_Refused()
        {
            var job = BoundJob(MakeRepo());
            JobSecret.Write(job.Id, RepoPw);
            var t = job.Targets[0];
            string old = t.Path;
            string other = Path.Combine(dir.Path, "anderer");
            Directory.CreateDirectory(other);
            ResticRepo.Init(new BackupTarget { Kind = TargetKind.Local, Path = other }, RepoPw, new Progress());   // gleiches Kennwort, andere Sicherung
            Assert.Equal(L.T("Dort liegt nicht diese Sicherung. Für einen anderen Ort bitte ein neues Ziel anlegen."),
                TargetSetup.MoveCheck(job, t, new BackupTarget { Kind = TargetKind.Local, Path = other }, new Progress()));
            Assert.Equal(old, t.Path);
            Assert.True(t.SheetConfirmed);
        }

        [Fact]
        public void MoveCheck_EmptyFolder_Refused()
        {
            var job = BoundJob(MakeRepo());
            JobSecret.Write(job.Id, RepoPw);
            var t = job.Targets[0];
            string empty = Path.Combine(dir.Path, "leer");
            Directory.CreateDirectory(empty);
            Assert.Equal(L.T("Dort liegt nicht diese Sicherung. Für einen anderen Ort bitte ein neues Ziel anlegen."),
                TargetSetup.MoveCheck(job, t, new BackupTarget { Kind = TargetKind.Local, Path = empty }, new Progress()));
            Assert.Equal(RepoTarget().Path, t.Path);
            Assert.Empty(Directory.GetFileSystemEntries(empty));   // nichts angelegt
        }

        [Fact]
        public void Save_AppliesPending_PasswordReadableAfterSave()
        {
            string src = Path.Combine(dir.Path, "quelle");
            Directory.CreateDirectory(src);
            var job = new BackupJob { Name = "Neu", PendingPassword = "ABCDE-FGHJK-LMNPQ-RSTUV" };
            job.AddSource(src);
            var t = RepoTarget();
            t.PendingRepoId = new string('c', 64);
            t.PendingTag = "csam-fremd";
            job.Targets.Add(t);
            Assert.Null(BackupStatus.SaveJob(job, out bool saved));
            Assert.True(saved);
            Assert.Equal("ABCDE-FGHJK-LMNPQ-RSTUV", JobSecret.Read(job.Id));
            Assert.Equal("csam-fremd", ResticRepo.ReadBinding(job.Id, t.Id).Tag);
            Assert.Null(job.PendingPassword);
            Assert.Null(t.PendingRepoId);
            Assert.Single(JobStore.Load());

            // ungültig: nichts gespeichert, nichts abgelegt
            var bad = new BackupJob { Name = "", PendingPassword = "ABCDE-FGHJK-LMNPQ-WXYZ2" };
            bad.AddSource(src);
            bad.Targets.Add(new BackupTarget { Name = "T2", Kind = TargetKind.Local, Path = Path.Combine(dir.Path, "t2"), Mode = StoreMode.Encrypted });
            Assert.NotNull(BackupStatus.SaveJob(bad, out saved));
            Assert.False(saved);
            Assert.Null(JobSecret.Read(bad.Id));
            Assert.Single(JobStore.Load());

            // das Vorgemerkte ließ sich nicht ablegen: Der Auftrag ist nicht gespeichert (sonst stünde ein verschlüsseltes Ziel
            // ohne Kennwort in jobs.json), die vorgemerkten Werte bleiben für einen neuen Versuch
            var half = new BackupJob { Name = "Halb", PendingPassword = "ABCDE-FGHJK-LMNPQ-WXYZ3" };
            half.AddSource(src);
            half.Targets.Add(new BackupTarget { Name = "T3", Kind = TargetKind.Local, Path = Path.Combine(dir.Path, "t3"), Mode = StoreMode.Encrypted, PendingRepoId = "kurz" });
            string err = BackupStatus.SaveJob(half, out saved);
            Assert.False(saved);
            Assert.StartsWith(L.T("Das Kennwort oder die Verbindung zur Sicherung ließ sich nicht ablegen – der Auftrag ist nicht gespeichert:"), err);
            Assert.Single(JobStore.Load());
            Assert.Equal("ABCDE-FGHJK-LMNPQ-WXYZ3", half.PendingPassword);
            Assert.Equal("kurz", half.Targets[0].PendingRepoId);
        }

        // Ein Lauf hält die Sperre: Cloud-Ziele werden nicht über die gemeinsame rclone-Konfiguration geöffnet (Verbinden,
        // Kennwort eingeben, Ort ändern); lokale Ziele schon
        [Fact]
        public void CloudTarget_RunLockHeld_ConnectEnterMoveRefused()
        {
            var cloud = new BackupTarget { Name = "Wolke", Kind = TargetKind.Dropbox, Remote = "dropbox-1", Path = "Tresor", Mode = StoreMode.Encrypted };
            var job = new BackupJob { Name = "J" };
            job.Targets.Add(cloud);
            ResticRepo.WriteBinding(job.Id, cloud.Id, new RepoBinding { RepoId = new string('d', 64), Tag = ResticRepo.DefaultTag(job) });
            JobSecret.Write(job.Id, RepoPw);
            string busy = TargetSetup.CloudBusy(cloud);
            Assert.Null(busy);
            using (RunLock.TryAcquire())
            {
                busy = TargetSetup.CloudBusy(cloud);
                Assert.NotNull(busy);
                Assert.Null(TargetSetup.CloudBusy(RepoTarget()));
                Assert.Equal(busy, TargetSetup.ConnectCheck(new BackupJob { Name = "K" }, cloud, RepoPw, new Progress(), out _));
                Assert.Equal(busy, TargetSetup.EnterPassword(job, "anderes Kennwort", new Progress()));
                Assert.Equal(RepoPw, JobSecret.Read(job.Id));
                var local = RepoTarget();
                ResticRepo.WriteBinding(job.Id, local.Id, new RepoBinding { RepoId = new string('d', 64), Tag = ResticRepo.DefaultTag(job) });
                Assert.Equal(busy, TargetSetup.MoveCheck(job, local, new BackupTarget { Kind = TargetKind.Dropbox, Remote = "dropbox-1", Path = "Neu" }, new Progress()));
            }
        }

        // jobs.json lässt sich nicht schreiben: Kennwort und Bindung sind schon abgelegt (harmlos ohne Auftrag), die vorgemerkten
        // Werte bleiben am Auftrag; der zweite Versuch speichert alles
        [Fact]
        public void Save_JobsFileLocked_PendingKept_RetrySaves()
        {
            string src = Path.Combine(dir.Path, "quelle");
            Directory.CreateDirectory(src);
            JobStore.Save(new List<BackupJob>());
            string jobsFile = Path.Combine(BackupPaths.DataDir, "jobs.json");
            var job = new BackupJob { Name = "Neu", PendingPassword = "ABCDE-FGHJK-LMNPQ-RSTUV" };
            job.AddSource(src);
            var t = RepoTarget();
            t.SheetConfirmed = true;
            t.PendingRepoId = new string('c', 64);
            job.Targets.Add(t);
            File.SetAttributes(jobsFile, FileAttributes.ReadOnly);
            try
            {
                string err = BackupStatus.SaveJob(job, out bool saved);
                Assert.False(saved);
                Assert.StartsWith(L.T("Der Auftrag konnte nicht gespeichert werden:"), err);
                Assert.Equal("ABCDE-FGHJK-LMNPQ-RSTUV", job.PendingPassword);
                Assert.Equal(new string('c', 64), t.PendingRepoId);
                Assert.Empty(JobStore.Load());
            }
            finally { File.SetAttributes(jobsFile, FileAttributes.Normal); }
            Assert.Null(BackupStatus.SaveJob(job, out bool saved2));
            Assert.True(saved2);
            Assert.Equal("ABCDE-FGHJK-LMNPQ-RSTUV", JobSecret.Read(job.Id));
            Assert.Equal(new string('c', 64), ResticRepo.ReadBinding(job.Id, t.Id).RepoId);
            Assert.Single(JobStore.Load());
        }

        // Kein verschlüsseltes Ziel mehr: Das Kennwort wird beim Speichern entfernt (ein Auftrag ohne je eins bleibt unberührt)
        [Fact]
        public void Save_LastEncryptedRemoved_PasswordDeleted()
        {
            string src = Path.Combine(dir.Path, "quelle");
            Directory.CreateDirectory(src);
            var job = new BackupJob { Name = "Mit", PendingPassword = "ABCDE-FGHJK-LMNPQ-RSTUV" };
            job.AddSource(src);
            job.Targets.Add(RepoTarget());
            Assert.Null(BackupStatus.SaveJob(job, out _));
            Assert.NotNull(JobSecret.Read(job.Id));

            job.Targets.Clear();
            job.Targets.Add(new BackupTarget { Name = "Zeitreise", Kind = TargetKind.Local, Path = Path.Combine(dir.Path, "zr"), Mode = StoreMode.TimeTravel });
            Assert.Null(BackupStatus.SaveJob(job, out bool saved));
            Assert.True(saved);
            Assert.Null(JobSecret.Read(job.Id));
            Assert.False(JobSecret.Lost(job.Id));

            var plain = new BackupJob { Name = "Ohne" };
            plain.AddSource(src);
            plain.Targets.Add(new BackupTarget { Name = "Zeitreise2", Kind = TargetKind.Local, Path = Path.Combine(dir.Path, "zr2"), Mode = StoreMode.TimeTravel });
            Assert.Null(BackupStatus.SaveJob(plain, out saved));
            Assert.True(saved);
        }

        // In einer Sitzung das letzte verschlüsselte Ziel entfernt und ein neues angelegt (neues Kennwort vorgemerkt): Das
        // vorgemerkte Kennwort wird abgelegt und nicht danach gelöscht
        [Fact]
        public void Save_EncryptedReplacedInOneSession_NewPasswordKept()
        {
            string src = Path.Combine(dir.Path, "quelle");
            Directory.CreateDirectory(src);
            var job = new BackupJob { Name = "Tausch", PendingPassword = "ABCDE-FGHJK-LMNPQ-RSTUV" };
            job.AddSource(src);
            job.Targets.Add(RepoTarget());
            Assert.Null(BackupStatus.SaveJob(job, out _));

            job.Targets.Clear();
            job.PendingPassword = "VWXYZ-ABCDE-FGHJK-LMNPQ";
            job.Targets.Add(new BackupTarget { Name = "Neu", Kind = TargetKind.Local, Path = Path.Combine(dir.Path, "neu"), Mode = StoreMode.Encrypted });
            Assert.Null(BackupStatus.SaveJob(job, out bool saved));
            Assert.True(saved);
            Assert.Equal("VWXYZ-ABCDE-FGHJK-LMNPQ", JobSecret.Read(job.Id));
        }

        [Fact]
        public void DiscardedForm_LeavesNoSecretNoBindingNothingAtTarget()
        {
            // Kernweg des Assistenten ohne Fenster auf der Kopie im Auftragsfenster – danach nicht gespeichert
            var job = new BackupJob { Name = "Verworfen" };
            var work = job.Clone();
            // 1. leerer Ordner: neues Kennwort, Notfallblatt
            var t = RepoTarget();
            Assert.True(TargetSetup.Test(t).Ok);
            Assert.Equal(RepoPlace.Empty, TargetSetup.Probe(t, new Progress(), out _));
            Assert.Equal(SecretStep.Create, TargetSetup.SecretNeeded(work, RepoPlace.Empty));
            work.PendingPassword = JobSecret.Generate();
            t.Name = "Tresor";
            t.SheetConfirmed = true;
            Assert.Contains(ResticRepo.DefaultTag(work), EmergencySheet.Html(TargetSetup.SheetJob(work, t), work.PendingPassword, null, DateTime.Now));
            work.Targets.Add(t);
            // 2. vorhandene Sicherung verbinden (wie der Assistent auf einer Kopie)
            string there = Path.Combine(dir.Path, "vorhanden");
            Directory.CreateDirectory(there);
            ResticRepo.Init(new BackupTarget { Kind = TargetKind.Local, Path = there }, RepoPw, new Progress());
            var c = new BackupTarget { Name = "Vorhanden", Kind = TargetKind.Local, Path = there, Mode = StoreMode.Encrypted };
            Assert.Null(TargetSetup.ConnectCheck(job.Clone(), c, RepoPw, new Progress(), out _));
            Assert.NotNull(c.PendingRepoId);
            work.Targets.Add(c);
            // Fenster verworfen: nichts abgelegt (erst prüfen, dass es keinen Zustandsordner gibt – ReadBinding legt ihn an)
            AssertNothingStored();
            Assert.Null(JobSecret.Read(job.Id));
            Assert.Null(TargetSetup.StoredBinding(job.Id, t.Id));
            Assert.Null(ResticRepo.ReadBinding(job.Id, t.Id));
            Assert.Null(ResticRepo.ReadBinding(job.Id, c.Id));
            Assert.Empty(Directory.GetFileSystemEntries(t.Path));
        }

        [Fact]
        public void SheetFileName_Cases()
        {
            Assert.Equal("Notfallblatt Archiv 2026.html", TargetSetup.SheetFileName("Archiv 2026"));
            Assert.Equal("Notfallblatt a_b_c.html", TargetSetup.SheetFileName("a/b:c"));
            Assert.Equal("Notfallblatt.html", TargetSetup.SheetFileName("  "));
            Assert.Equal("Notfallblatt.html", TargetSetup.SheetFileName(null));
        }

        [Fact]
        public void CoreFiles_DoNotUseWindowsForms()
        {
            // späterer Umzug in das gemeinsame Programm: Kernklassen ohne Oberflächenbezug
            // ausdrückliche Liste: Fenster wie BackupView.cs (Name beginnt auch mit „Backup“) gehören nicht dazu
            string src = Path.Combine(TestEnv.RepoRoot, "src");
            var files = new List<string>();
            foreach (var name in new[]
            {
                "BackupExclude.cs", "BackupIndex.cs", "BackupJob.cs", "BackupLog.cs", "BackupQueue.cs", "BackupRun.cs",
                "BackupScan.cs", "BackupStatus.cs", "Rclone.cs", "RcloneConfig.cs", "RcloneErrors.cs", "TargetFs.cs",
                "RunLock.cs", "RunHistory.cs", "MirrorRun.cs", "TargetSetup.cs", "NetPath.cs", "CloudLogin.cs", "JobCheck.cs",
                "TargetCompare.cs",
            })
                files.Add(Path.Combine(src, name));
            foreach (var f in files)
            {
                Assert.True(File.Exists(f), "Kerndatei fehlt: " + Path.GetFileName(f));
                string text = File.ReadAllText(f);
                Assert.True(!text.Contains("System.Windows.Forms") && !text.Contains("System.Drawing"), Path.GetFileName(f) + " nutzt die Oberfläche");
            }
        }

        [Fact]
        public void UsedBy_ListsTargetsOfAllJobs()
        {
            var a = new Account { Remote = "dropbox-1", Name = "Dropbox", Kind = TargetKind.Dropbox };
            var j1 = new BackupJob { Name = "Archiv" };
            j1.Targets.Add(new BackupTarget { Name = "Dropbox", Kind = TargetKind.Dropbox, Remote = "dropbox-1", Path = "Archiv" });
            j1.Targets.Add(new BackupTarget { Name = "NAS", Kind = TargetKind.Network, Path = @"\\nas\b" });
            var j2 = new BackupJob { Name = "Fotos" };
            j2.Targets.Add(new BackupTarget { Name = "Lesekopie", Kind = TargetKind.Dropbox, Remote = "DROPBOX-1", Path = "Lese" });
            j2.Targets.Add(new BackupTarget { Name = "Anderes", Kind = TargetKind.Dropbox, Remote = "dropbox-2", Path = "x" });
            Assert.Equal(new[] { "Archiv → Dropbox", "Fotos → Lesekopie" }, TargetSetup.UsedBy(a, new[] { j1, j2 }).ToArray());
            Assert.Empty(TargetSetup.UsedBy(new Account { Remote = "dropbox-9", Kind = TargetKind.Dropbox }, new[] { j1, j2 }));
        }
    }
}
