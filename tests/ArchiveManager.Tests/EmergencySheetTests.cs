using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace ToxArchiv.Tests
{
    /// <summary>
    /// Notfallblatt: Inhalt, Maskierung, Sprache, Speichern – und vor allem die Befehle des Blatts, die hier wörtlich über
    /// cmd /c gegen das echte restic laufen (nur "restic" ist durch den Pfad der mitgelieferten Datei ersetzt, das Kennwort
    /// kommt wie beim Benutzer über die Umgebung statt der Eingabe), nach einem echten verschlüsselten Lauf.
    /// </summary>
    [Collection("BackupPaths")]
    public class EmergencySheetTests : IDisposable
    {
        const string Pw = "ABCDE-FGHJK-LMNPQ-RSTUV-WXYZ2-34567";
        const string RemoteName = "geheimremote";
        static readonly DateTime Now = new DateTime(2026, 12, 13, 9, 30, 0);

        readonly TestDir dir = new TestDir();
        readonly string lang = L.Current;

        public EmergencySheetTests()
        {
            BackupPaths.DataDirOverride = Path.Combine(dir.Path, "daten");
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
            BackupPaths.ResticOverride = Path.Combine(TestEnv.RepoRoot, "tools", "restic.exe");
            BackupPaths.ResticCacheOverride = Path.Combine(dir.Path, "cache");
            L.Init("de");
        }

        public void Dispose()
        {
            L.Init(lang);
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            BackupPaths.ResticOverride = null;
            BackupPaths.ResticCacheOverride = null;
            ClearReadOnly(dir.Path);   // restic stellt schreibgeschützte Ordner (C:\Users) wieder her
            dir.Dispose();
        }

        static void ClearReadOnly(string path)
        {
            try
            {
                foreach (string d in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories).Reverse())
                    File.SetAttributes(d, FileAttributes.Directory);
            }
            catch (Exception) { }
        }

        // ---------- Inhalt ----------

        static BackupJob SheetJob(string name = "Büro-Sicherung")
        {
            var j = new BackupJob { Id = "0a1b2c3d", Name = name };
            j.Targets.Add(new BackupTarget { Name = "Tresor", Kind = TargetKind.Local, Path = @"E:\Sicherung Büro", Mode = StoreMode.Encrypted });
            j.Targets.Add(new BackupTarget { Name = "Wolke", Kind = TargetKind.Dropbox, Remote = RemoteName, Path = "Backups/Büro", Mode = StoreMode.Encrypted });
            return j;
        }

        static List<Account> Accounts()
        {
            return new List<Account> { new Account { Remote = RemoteName, Name = "Firmenkonto Müller", Kind = TargetKind.Dropbox } };
        }

        [Fact]
        public void Html_ContainsPasswordJobNameTargetsVersion()
        {
            string html = EmergencySheet.Html(SheetJob(), Pw, Accounts(), Now);
            string version = EmergencySheet.ResticVersion();
            Assert.Matches(@"^\d+\.\d+\.\d+", version);
            Assert.Contains(Pw, html);
            Assert.Contains("Büro-Sicherung", html);
            Assert.Contains("2026-12-13", html);
            Assert.Contains(TargetSetup.KindText(TargetKind.Local), html);
            Assert.Contains("Dropbox", html);
            Assert.Contains("Firmenkonto Müller", html);
            Assert.Contains(@"E:\Sicherung Büro", html);
            Assert.Contains("/Backups/Büro", html);
            Assert.Contains("restic " + version, html);
            Assert.Contains("https://restic.net", html);
            Assert.Contains("https://rclone.org", html);
            Assert.Contains("allein in diese verschlüsselte Sicherung geht", html);
            Assert.Contains("charset=\"utf-8\"", html);
            Assert.Contains("size: A4", html);
            Assert.Contains("rclone:NAME:Backups/Büro", html);
            string plain = html.Replace("&quot;", "\"");
            Assert.Contains(@"restic -r ""E:\Sicherung Büro"" snapshots --tag csam-0a1b2c3d", plain);
            Assert.Contains(@"restic -r ""E:\Sicherung Büro"" restore latest --tag csam-0a1b2c3d --target ""C:\Wiederherstellung""", plain);
            Assert.Contains(@"restic -r ""rclone:NAME:Backups/Büro"" restore latest --tag csam-0a1b2c3d --target", plain);
            Assert.Contains("$env:PATH += ", html);
            Assert.Contains("anderen Ordner gewählt", html);
            // eigenständig: keine fremden Dateien, kein Skript
            Assert.DoesNotContain("http-equiv", html);
            Assert.DoesNotContain("<script", html);
            Assert.DoesNotContain("<link", html);
            Assert.DoesNotContain("<img", html);
        }

        [Fact]
        public void Html_NoVersionLine_WhenResticMissing()
        {
            BackupPaths.ResticOverride = Path.Combine(dir.Path, "gibt-es-nicht.exe");
            Assert.Equal("", EmergencySheet.ResticVersion());
            string html = EmergencySheet.Html(SheetJob(), Pw, Accounts(), Now);
            Assert.DoesNotContain("angelegt. Verwenden Sie diese", html);
            Assert.Contains(Pw, html);
        }

        [Fact]
        public void Html_EscapesMarkup()
        {
            string html = EmergencySheet.Html(SheetJob("<b>&\""), "a<i>&\"'x1", Accounts(), Now);
            Assert.DoesNotContain("<b>&\"", html);
            Assert.Contains("&lt;b&gt;&amp;&quot;", html);
            Assert.DoesNotContain("a<i>", html);
            Assert.Contains("a&lt;i&gt;&amp;&quot;&#39;x1", html);
            var j = SheetJob();
            j.Targets[0].Path = @"E:\<x>&y";
            j.Targets[1].Path = "a<b>/c&d";
            var acc = new List<Account> { new Account { Remote = RemoteName, Name = "<u>Konto</u>" } };
            html = EmergencySheet.Html(j, Pw, acc, Now);
            Assert.DoesNotContain("<x>", html);
            Assert.DoesNotContain("<b>/", html);
            Assert.DoesNotContain("<u>", html);
            Assert.Contains("&lt;u&gt;Konto&lt;/u&gt;", html);
        }

        [Fact]
        public void Html_NeverContainsRemoteName()
        {
            string html = EmergencySheet.Html(SheetJob(), Pw, Accounts(), Now);
            Assert.DoesNotContain(RemoteName, html, StringComparison.OrdinalIgnoreCase);
            foreach (string c in EmergencySheet.RestoreCommands(SheetJob().Targets[1], "csam-0a1b2c3d", @"C:\Zurück"))
                Assert.DoesNotContain(RemoteName, c, StringComparison.OrdinalIgnoreCase);
            // auch ohne Konto: kein Name, keine Anmeldedaten
            html = EmergencySheet.Html(SheetJob(), Pw, null, Now);
            Assert.DoesNotContain(RemoteName, html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("token", html, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Html_ListsOnlyEncryptedTargets()
        {
            var j = SheetJob();
            j.Targets.Add(new BackupTarget { Name = "Zeitreise", Kind = TargetKind.Local, Path = @"F:\NurZeitreise", Mode = StoreMode.TimeTravel });
            j.Targets.Add(new BackupTarget { Name = "Spiegel", Kind = TargetKind.Network, Path = @"\\server\nurspiegel", Mode = StoreMode.Mirror });
            string html = EmergencySheet.Html(j, Pw, Accounts(), Now);
            Assert.Contains(@"E:\Sicherung Büro", html);
            Assert.DoesNotContain("NurZeitreise", html);
            Assert.DoesNotContain("nurspiegel", html);
            Assert.DoesNotContain(TargetSetup.KindText(TargetKind.Network), html);
        }

        [Fact]
        public void Html_English_WhenLanguageEnglish()
        {
            L.Init("en");
            string html = EmergencySheet.Html(SheetJob(), Pw, Accounts(), Now);
            Assert.Contains("lang=\"en\"", html);
            Assert.Contains("Emergency sheet", html);
            Assert.Contains("Password", html);
            Assert.Contains(Pw, html);
            Assert.DoesNotContain("Notfallblatt", html);
            Assert.DoesNotContain("Kennwort", html);
            Assert.DoesNotContain("Eingabeaufforderung", html);
            Assert.DoesNotContain("Wiederherstellung", html);
            Assert.Contains("Local drive or folder", html);
        }

        [Fact]
        public void Html_NoEncryptedTarget_Throws()
        {
            var j = new BackupJob { Name = "x" };
            j.Targets.Add(new BackupTarget { Kind = TargetKind.Local, Path = @"E:\z", Mode = StoreMode.TimeTravel });
            Assert.Throws<ArgumentException>(() => EmergencySheet.Html(j, Pw, Accounts(), Now));
        }

        [Fact]
        public void Html_TagFromPendingThenBindingThenDefault()
        {
            var j = SheetJob();
            var t = j.Targets[0];
            string plain() { return EmergencySheet.Html(j, Pw, Accounts(), Now).Replace("&quot;", "\""); }
            Assert.Contains("snapshots --tag csam-0a1b2c3d", plain());
            // gemerkte Verbindung (übernommene Marke)
            ResticRepo.WriteBinding(j.Id, t.Id, new RepoBinding { RepoId = new string('a', 64), Tag = "csam-uebernommen" });
            Assert.Contains(@"""E:\Sicherung Büro"" snapshots --tag csam-uebernommen", plain());
            // beim Verbinden vorbereitet, noch nicht gespeichert: geht vor
            t.PendingTag = "csam-vorbereitet";
            Assert.Contains(@"""E:\Sicherung Büro"" snapshots --tag csam-vorbereitet", plain());
            t.PendingTag = null;
            // beschädigte Verbindung: Standardmarke, kein Absturz
            File.WriteAllText(Directory.EnumerateFiles(BackupPaths.DataDir, "*", SearchOption.AllDirectories)
                .First(f => File.ReadAllText(f).Contains("csam-uebernommen")), "kaputt");
            Assert.Contains("snapshots --tag csam-0a1b2c3d", plain());
        }

        [Fact]
        public void RestoreCommands_ContainTag()
        {
            var j = SheetJob();
            string tag = ResticRepo.DefaultTag(j);
            Assert.Matches(@"^csam-[0-9a-f]+$", tag);   // keine Anführungszeichen nötig
            var c = EmergencySheet.RestoreCommands(j.Targets[0], tag, @"C:\Zurück");
            Assert.EndsWith(" snapshots --tag " + tag, c[0]);
            Assert.EndsWith(" restore latest --tag " + tag + @" --target ""C:\Zurück""", c[1]);
            // eine übernommene Marke mit ungewöhnlichen Zeichen wird in Anführungszeichen gesetzt
            Assert.EndsWith(@" snapshots --tag ""csam x""", EmergencySheet.RestoreCommands(j.Targets[0], "csam x", @"C:\z")[0]);
        }

        [Fact]
        public void RestoreCommands_Shape()
        {
            var local = new BackupTarget { Kind = TargetKind.Local, Path = @"E:\Ziel Ä\", Mode = StoreMode.Encrypted };
            Assert.Equal(new[]
            {
                @"restic -r ""E:\Ziel Ä"" snapshots",
                @"restic -r ""E:\Ziel Ä"" restore latest --target ""C:\Zurück"""
            }.Select(s => s.Replace(" snapshots", " snapshots --tag csam-1").Replace(" restore latest", " restore latest --tag csam-1")).ToArray(),
                EmergencySheet.RestoreCommands(local, "csam-1", @"C:\Zurück\").ToArray());
            // Wurzel eines Laufwerks: ein Trenner vor dem Anführungszeichen entwertete es
            var root = new BackupTarget { Kind = TargetKind.Local, Path = @"E:\", Mode = StoreMode.Encrypted };
            Assert.Equal(@"restic -r ""E:/"" snapshots --tag csam-1", EmergencySheet.RestoreCommands(root, "csam-1", @"C:\x")[0]);
            var cloud = new BackupTarget { Kind = TargetKind.OneDrive, Remote = RemoteName, Path = "a/b c/", Mode = StoreMode.Encrypted };
            Assert.Equal(@"restic -r ""rclone:NAME:a/b c"" snapshots --tag csam-1", EmergencySheet.RestoreCommands(cloud, "csam-1", @"C:\x")[0]);
        }

        // ---------- Die Befehle wörtlich ausgeführt ----------

        /// <summary>Führt einen Befehl des Blatts wörtlich über "cmd /c" aus. Nur "restic" am Anfang wird durch die
        /// mitgelieferte restic.exe ersetzt; das Kennwort steht wie beim Benutzer nicht im Befehl, sondern kommt über
        /// RESTIC_PASSWORD (statt der Eingabe auf der Konsole).</summary>
        (int Code, string Out, string Err) RunLiterally(string line, string password)
        {
            Assert.StartsWith("restic ", line);
            string cmdline = "\"" + BackupPaths.Restic + "\"" + line.Substring("restic".Length);
            var psi = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                // /c nimmt die ganze Zeile in einem weiteren Paar Anführungszeichen (sonst werden die äußeren entfernt)
                Arguments = "/d /s /c \"" + cmdline + "\"",
            };
            foreach (string k in psi.Environment.Keys.Cast<string>().Where(k => k.StartsWith("RESTIC_", StringComparison.OrdinalIgnoreCase)
                                                                              || k.StartsWith("RCLONE_", StringComparison.OrdinalIgnoreCase)).ToList())
                psi.Environment.Remove(k);
            psi.Environment["RESTIC_PASSWORD"] = password;
            psi.Environment["RESTIC_CACHE_DIR"] = Path.Combine(dir.Path, "cache");
            using (var p = Process.Start(psi))
            {
                p.StandardInput.Close();
                var err = p.StandardError.ReadToEndAsync();
                var o = p.StandardOutput.ReadToEndAsync();
                Assert.True(p.WaitForExit(120000), "Befehl hängt: " + line);
                return (p.ExitCode, o.Result, err.Result);
            }
        }

        /// <summary>Sicherung von Dateien in einen verschlüsselten lokalen Ordner (echter Lauf), dann die Befehle des Blatts:
        /// zurückgeholter Baum gleicht der Quelle Datei für Datei.</summary>
        void RoundTrip(string sourceName, string repoName, string restoreName, string password, Action<BackupTarget> beforeRestore = null)
        {
            string src = Path.Combine(dir.Path, sourceName);
            string zielDir = Path.Combine(dir.Path, repoName);
            Directory.CreateDirectory(zielDir);
            var files = new Dictionary<string, string>
            {
                { "a.txt", "eins" },
                { @"unter ordner\Übung äöü.txt", "zwei" },
                { @"unter ordner\tiefer\[x] c.txt", "drei: " + new string('x', 5000) },
            };
            foreach (var kv in files)
            {
                string f = Path.Combine(src, kv.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(f));
                File.WriteAllText(f, kv.Value, new UTF8Encoding(false));
            }
            var target = new BackupTarget { Name = "Tresor", Kind = TargetKind.Local, Path = zielDir, Mode = StoreMode.Encrypted, SheetConfirmed = true };
            var job = new BackupJob { Name = "Blatt", Hash = true };
            job.AddSource(src);
            job.Targets.Add(target);
            JobSecret.Write(job.Id, password);
            JobStore.Save(new List<BackupJob> { job });
            var rep = BackupRunner.Run(job, target, new RunOptions(), new Progress());
            Assert.True(rep.Result == RunResult.Ok, "Lauf: " + rep.Result + " " + string.Join(" | ", rep.Errors) + " " + string.Join(" | ", rep.Warnings));

            if (beforeRestore != null) beforeRestore(target);
            string restoreDir = Path.Combine(dir.Path, restoreName);
            var cmds = EmergencySheet.RestoreCommands(target, ResticRepo.DefaultTag(job), restoreDir);

            var snaps = RunLiterally(cmds[0], password);
            Assert.True(snaps.Code == 0, "snapshots: " + snaps.Code + " " + snaps.Err);
            Assert.Contains("1 snapshots", snaps.Out);

            var rest = RunLiterally(cmds[1], password);
            if (rest.Code != 0)
            {
                // Nur die eine bekannte Meldung ist erlaubt: Liegt die Quelle unter C:\Users, ist dieser Ordner schreibgeschützt,
                // restic kann sein Änderungsdatum nicht setzen und endet mit 1 (steht auf dem Blatt). Genau diese zwei Zeilen,
                // sonst nichts.
                var lines = (rest.Out + "\n" + rest.Err).Split('\n').Select(l => l.Trim())
                    .Where(l => l.Length > 0 && !l.StartsWith("restoring snapshot") && !l.StartsWith("Summary:")).ToList();
                string why = "restore: " + rest.Code + " " + rest.Out + " " + rest.Err;
                Assert.True(rest.Code == 1, why);
                Assert.True(lines.Count == 2, why);
                string drive = src.Substring(0, 1);
                Assert.Single(lines, l => l.StartsWith(@"ignoring error for \" + drive + @"\Users: failed to restore timestamp of ", StringComparison.OrdinalIgnoreCase));
                Assert.Single(lines, l => l == "Fatal: There were 1 errors");
                Assert.StartsWith(@"C:\Users\", src, StringComparison.OrdinalIgnoreCase);   // nur dann ist das die erwartete Ursache
            }

            // Pfad der Quelle unter dem Zielordner: C:\x\y → <Ziel>\C\x\y
            string restoredRoot = Path.Combine(restoreDir, src.Substring(0, 1), src.Substring(3));
            Assert.True(Directory.Exists(restoredRoot), "zurückgeholter Ordner fehlt: " + restoredRoot);
            var want = files.Keys.OrderBy(x => x, StringComparer.Ordinal).ToList();
            var got = Directory.EnumerateFiles(restoredRoot, "*", SearchOption.AllDirectories)
                .Select(f => f.Substring(restoredRoot.Length + 1)).OrderBy(x => x, StringComparer.Ordinal).ToList();
            Assert.Equal(want, got);
            // und nichts anderes im Zielordner (kein Stand einer anderen Marke)
            Assert.Equal(files.Count, Directory.EnumerateFiles(restoreDir, "*", SearchOption.AllDirectories).Count());
            foreach (var kv in files)
                Assert.Equal(kv.Value, File.ReadAllText(Path.Combine(restoredRoot, kv.Key), Encoding.UTF8));
        }

        [Fact]
        public void RestoreCommands_Local_ExecutedLiterally_RestoreEqualsSource()
        {
            RoundTrip("quelle", "ziel", "zurueck", "ABCDE-FGHJK-LMNPQ-RSTUV-WXYZ2-34567");
        }

        [Fact]
        public void RestoreCommands_TwoTagsInRepo_RestoresOwn()
        {
            // Im selben Repository liegt danach ein neuerer Stand einer anderen Marke (Sicherung eines anderen Auftrags): „latest“
            // ohne Marke wäre dieser; die Befehle des Blatts holen den eigenen.
            RoundTrip("quelle zwei", "ziel zwei", "zurueck zwei", "ABCDE-FGHJK-LMNPQ-RSTUV-WXYZ2-34567", target =>
            {
                string fremd = Path.Combine(dir.Path, "fremd", "fremd.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(fremd));
                File.WriteAllText(fremd, "fremder Auftrag");
                var r = Restic.For(target, "ABCDE-FGHJK-LMNPQ-RSTUV-WXYZ2-34567").Run(new[] { "backup", "--tag", "csam-fremd0000", fremd }, new Progress());
                Assert.True(r.ExitCode == 0, "fremder Stand: " + r.ExitCode + " " + string.Join(" | ", r.Errors));
            });
        }

        [Fact]
        public void RestoreCommands_PathWithSpacesAndUmlauts_Works()
        {
            RoundTrip("Quelle mit Ä ü ß", "Ziel Äpfel mit Leerzeichen", "Zurück hier hin", "ABCDE-FGHJK-LMNPQ-RSTUV-WXYZ2-34567");
        }

        [Fact]
        public void RestoreCommands_PasswordWithSpecialChars_Works()
        {
            RoundTrip("quelle sp", "ziel sp", "zurueck sp", "Ä \"x\" %PATH% $1 a");
        }

        // ---------- Speichern ----------

        [Fact]
        public void Save_WritesOnlyTheChosenFile()
        {
            string folder = Path.Combine(dir.Path, "ablage");
            string file = Path.Combine(folder, "Notfallblatt-test-" + Guid.NewGuid().ToString("N") + ".html");
            string temp = Path.GetTempPath();
            string html = EmergencySheet.Html(SheetJob(), Pw, Accounts(), Now);
            EmergencySheet.Save(file, html);
            Assert.Equal(new[] { file }, Directory.GetFileSystemEntries(folder));
            byte[] bytes = File.ReadAllBytes(file);
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
            Assert.Equal(html, new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3));
            // überschreiben: wieder nur diese Datei
            EmergencySheet.Save(file, html + "<!-- neu -->");
            Assert.Equal(new[] { file }, Directory.GetFileSystemEntries(folder));
            Assert.EndsWith("<!-- neu -->", File.ReadAllText(file, Encoding.UTF8));
            // nichts Zurückgebliebenes im Temp-Ordner
            Assert.Empty(Directory.GetFiles(temp, "Notfallblatt-test-*"));
        }
    }
}
