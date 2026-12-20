using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>
    /// Notfallblatt (Task 8): Inhalt, Maskierung, Sprache, Speichern – und vor allem die Befehle des Blatts, die hier wörtlich über cmd /c
    /// gegen das echte tools\restic.exe laufen (nur „restic“ ist durch den Pfad der mitgelieferten Datei ersetzt, das Kennwort kommt wie beim
    /// Benutzer nicht über den Befehl, sondern über die Umgebung des Testprozesses), nach einem echten verschlüsselten Lauf über
    /// <see cref="TargetJobRunner"/>. Übernommen aus ArchiveManager v1.9.0 (EmergencySheetTests).
    /// </summary>
    [Collection("BackupPaths")]
    public sealed class EmergencySheetTests : IDisposable
    {
        const string Pw = "ABCDE-FGHJK-LMNPQ-RSTUV-WXYZ2-34567";
        const string RemoteName = "geheimremote";
        static readonly DateTime Now = new DateTime(2026, 12, 13, 9, 30, 0);

        readonly TestDir dir = new TestDir();
        readonly string lang = L.Current;
        readonly string settings;
        readonly JobStore store;

        public EmergencySheetTests()
        {
            BackupPaths.DataDirOverride = Path.Combine(dir.Path, "daten");
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
            BackupPaths.ResticOverride = Path.Combine(TestEnv.RepoRoot, "tools", "restic.exe");
            BackupPaths.ResticCacheOverride = Path.Combine(dir.Path, "cache");
            settings = Path.Combine(dir.Path, "einstellungen");
            Directory.CreateDirectory(settings);
            store = new JobStore(settings);
            TargetJobRunner.Register(store);
            L.Init("de");
        }

        public void Dispose()
        {
            L.Init(lang);
            BackupJobStore.OtherJobs = null;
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

        /// <summary>Kennwörter im Speicher.</summary>
        sealed class MemorySecrets : IJobSecrets
        {
            readonly Dictionary<Guid, JobSecret> items = new Dictionary<Guid, JobSecret>();
            public JobSecret Read(Guid jobId) { lock (items) return items.TryGetValue(jobId, out JobSecret s) ? s : new JobSecret(SecretState.Missing, null); }
            public void Write(Guid jobId, string password) { lock (items) items[jobId] = new JobSecret(SecretState.Ok, password); }
            public void Delete(Guid jobId) { lock (items) items.Remove(jobId); }
        }

        // ---------- Inhalt ----------

        static readonly Guid SheetId = new Guid("0a1b2c3d-4e5f-6071-8293-a4b5c6d7e8f9");
        const string SheetTag = "aitri-0a1b2c3d4e5f6071";

        static BackupJobDefinition SheetJob(string name = "Büro-Sicherung")
        {
            var j = new BackupJobDefinition { Id = SheetId, Name = name, SecretStamp = "0123456789abcdef" };
            j.Sources.Add(new JobSource { Path = @"C:\Daten" });
            j.Targets.Add(new JobTarget { Name = "Tresor", Kind = JobTargetKind.Local, Path = @"E:\Sicherung Büro", Store = TargetStore.Encrypted });
            j.Targets.Add(new JobTarget { Name = "Wolke", Kind = JobTargetKind.Dropbox, Remote = RemoteName, Path = "Backups/Büro", Store = TargetStore.Encrypted });
            return j;
        }

        static List<Account> Accounts() =>
            new List<Account> { new Account { Remote = RemoteName, Name = "Firmenkonto Beispiel", Kind = TargetKind.Dropbox } };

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
            Assert.Contains("Firmenkonto Beispiel", html);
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
            Assert.Contains(@"restic -r ""E:\Sicherung Büro"" snapshots --tag " + SheetTag, plain);
            Assert.Contains(@"restic -r ""E:\Sicherung Büro"" restore latest --tag " + SheetTag + @" --target ""C:\Wiederherstellung""", plain);
            Assert.Contains(@"restic -r ""rclone:NAME:Backups/Büro"" restore latest --tag " + SheetTag + " --target", plain);
            Assert.Contains("$env:PATH += ", html);
            Assert.Contains("anderen Ordner gewählt", html);
            // eigenständig: keine fremden Dateien, kein Skript
            Assert.DoesNotContain("http-equiv", html);
            Assert.DoesNotContain("<script", html);
            Assert.DoesNotContain("<link", html);
            Assert.DoesNotContain("<img", html);
        }

        // Brief Task 8: das Kennwort steht genau einmal (im Kennwortblock), kein Befehl enthält es; ein Cloud-Ziel zeigt rclone:NAME: statt des
        // Namens des rclone-Kontos; „<“ im Job-Namen ist kodiert
        [Fact]
        public void Sheet_NoPasswordInCommands_PlaceholderName_HtmlEncoded()
        {
            BackupJobDefinition j = SheetJob("Büro <neu> & alt");
            string html = EmergencySheet.Html(j, Pw, Accounts(), Now);

            Assert.Single(Regex.Matches(html, Regex.Escape(Pw)));
            int block = html.IndexOf("<div class=\"pw\">" + Pw + "</div>", StringComparison.Ordinal);
            Assert.True(block >= 0, "Kennwortblock fehlt");
            foreach (JobTarget t in j.Targets)
                foreach (string c in EmergencySheet.RestoreCommands(t, SheetTag, @"C:\Zurück"))
                {
                    Assert.DoesNotContain(Pw, c);
                    Assert.DoesNotContain(RemoteName, c, StringComparison.OrdinalIgnoreCase);
                }
            Assert.StartsWith(@"restic -r ""rclone:NAME:Backups/Büro"" ", EmergencySheet.RestoreCommands(j.Targets[1], SheetTag, @"C:\x")[0]);
            Assert.DoesNotContain(RemoteName, html, StringComparison.OrdinalIgnoreCase);
            // nirgends steht das Kennwort in einem <pre> (Befehle)
            foreach (Match m in Regex.Matches(html, "<pre>(.*?)</pre>", RegexOptions.Singleline)) Assert.DoesNotContain(Pw, m.Value);

            Assert.DoesNotContain("<neu>", html);
            Assert.Contains("Büro &lt;neu&gt; &amp; alt", html);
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
            BackupJobDefinition j = SheetJob();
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
            foreach (string c in EmergencySheet.RestoreCommands(SheetJob().Targets[1], SheetTag, @"C:\Zurück"))
                Assert.DoesNotContain(RemoteName, c, StringComparison.OrdinalIgnoreCase);
            // auch ohne Konto: kein Name, keine Anmeldedaten
            html = EmergencySheet.Html(SheetJob(), Pw, null, Now);
            Assert.DoesNotContain(RemoteName, html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("token", html, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Html_ListsOnlyEncryptedTargets()
        {
            BackupJobDefinition j = SheetJob();
            j.Targets.Add(new JobTarget { Name = "Zeitreise", Kind = JobTargetKind.Local, Path = @"F:\NurZeitreise", Store = TargetStore.TimeTravel });
            j.Targets.Add(new JobTarget { Name = "Netz", Kind = JobTargetKind.Network, Path = @"\\server\nurzeitreise2", Store = TargetStore.TimeTravel });
            string html = EmergencySheet.Html(j, Pw, Accounts(), Now);
            Assert.Contains(@"E:\Sicherung Büro", html);
            Assert.DoesNotContain("NurZeitreise", html);
            Assert.DoesNotContain("nurzeitreise2", html);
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
            Assert.DoesNotContain("destination", html, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Local drive or folder", html);
        }

        [Fact]
        public void Html_NoEncryptedTarget_Throws()
        {
            var j = new BackupJobDefinition { Name = "x" };
            j.Targets.Add(new JobTarget { Kind = JobTargetKind.Local, Path = @"E:\z", Store = TargetStore.TimeTravel });
            Assert.Throws<ArgumentException>(() => EmergencySheet.Html(j, Pw, Accounts(), Now));
            // ohne Kennwort (z. B. JobSecret.Value bei „fehlt“) kein Blatt
            Assert.Throws<ArgumentException>(() => EmergencySheet.Html(SheetJob(), null, Accounts(), Now));
            Assert.Throws<ArgumentException>(() => EmergencySheet.Html(SheetJob(), "", Accounts(), Now));
        }

        [Fact]
        public void Html_TagFromBindingThenDefault()
        {
            BackupJobDefinition j = SheetJob();
            JobTarget t = j.Targets[0];
            string plain() => EmergencySheet.Html(j, Pw, Accounts(), Now).Replace("&quot;", "\"");
            Assert.Contains("snapshots --tag " + SheetTag, plain());
            const string unsure = "Die gemerkte Verbindung zu dieser Sicherung ist beschädigt";
            Assert.DoesNotContain(unsure, plain());
            // gemerkte Verbindung (übernommene Marke)
            ResticRepo.WriteBinding(j.Id.ToString("N"), t.Id, new RepoBinding { RepoId = new string('a', 64), Tag = "csam-uebernommen" });
            Assert.Contains(@"""E:\Sicherung Büro"" snapshots --tag csam-uebernommen", plain());
            Assert.DoesNotContain(unsure, plain());
            // beschädigte Verbindung: Standardmarke, kein Absturz – und der Hinweis, dass die Marke abweichen kann (Review T8 M5)
            File.WriteAllText(Path.Combine(BackupPaths.TargetStatePath(j.Id.ToString("N"), t.Id), "repo.txt"), "kaputt");
            string html = plain();
            Assert.Contains(@"""E:\Sicherung Büro"" snapshots --tag " + SheetTag, html);
            Assert.Contains(unsure, html);
            Assert.Contains("ohne „--tag " + SheetTag + "“ eingeben", html);
        }

        [Fact]
        public void RestoreCommands_ContainTag()
        {
            BackupJobDefinition j = SheetJob();
            string tag = ResticRepo.DefaultTag(TargetJobRunner.ToBackupJob(j));
            Assert.Equal(SheetTag, tag);   // keine Anführungszeichen nötig
            IReadOnlyList<string> c = EmergencySheet.RestoreCommands(j.Targets[0], tag, @"C:\Zurück");
            Assert.EndsWith(" snapshots --tag " + tag, c[0]);
            Assert.EndsWith(" restore latest --tag " + tag + @" --target ""C:\Zurück""", c[1]);
            // eine übernommene Marke mit ungewöhnlichen Zeichen wird in Anführungszeichen gesetzt
            Assert.EndsWith(@" snapshots --tag ""csam x""", EmergencySheet.RestoreCommands(j.Targets[0], "csam x", @"C:\z")[0]);
        }

        [Fact]
        public void RestoreCommands_Shape()
        {
            var local = new JobTarget { Kind = JobTargetKind.Local, Path = @"E:\Ziel Ä\", Store = TargetStore.Encrypted };
            Assert.Equal(new[]
            {
                @"restic -r ""E:\Ziel Ä"" snapshots --tag aitri-1",
                @"restic -r ""E:\Ziel Ä"" restore latest --tag aitri-1 --target ""C:\Zurück"""
            }, EmergencySheet.RestoreCommands(local, "aitri-1", @"C:\Zurück\").ToArray());
            // Wurzel eines Laufwerks: ein Trenner vor dem Anführungszeichen entwertete es
            var root = new JobTarget { Kind = JobTargetKind.Local, Path = @"E:\", Store = TargetStore.Encrypted };
            Assert.Equal(@"restic -r ""E:/"" snapshots --tag aitri-1", EmergencySheet.RestoreCommands(root, "aitri-1", @"C:\x")[0]);
            var cloud = new JobTarget { Kind = JobTargetKind.OneDrive, Remote = RemoteName, Path = "a/b c/", Store = TargetStore.Encrypted };
            Assert.Equal(@"restic -r ""rclone:NAME:a/b c"" snapshots --tag aitri-1", EmergencySheet.RestoreCommands(cloud, "aitri-1", @"C:\x")[0]);
            var net = new JobTarget { Kind = JobTargetKind.Network, Path = @"\\server\freigabe\tresor\", Store = TargetStore.Encrypted };
            Assert.Equal(@"restic -r ""\\server\freigabe\tresor"" snapshots --tag aitri-1", EmergencySheet.RestoreCommands(net, "aitri-1", @"C:\x")[0]);
        }

        // Schlussprüfung A-I1: restic 0.20.0 holt einen Stand mit einer Netzfreigabe als oberstem Eintrag nicht als Ganzes – mit einer Quelle
        // auf einer Freigabe steht je Laufwerk bzw. Freigabe ein eigener „restore“ in den Unterordner gleichen Namens (wie ResticRestore)
        [Fact]
        public void RestoreCommands_MixedLocalAndShareSources_OneRestorePerVolume()
        {
            var local = new JobTarget { Kind = JobTargetKind.Local, Path = @"E:\Ziel", Store = TargetStore.Encrypted };
            string[] sources = { @"C:\Daten", @"\\server\freigabe\Ordner", @"D:\x\", @"c:\Andere", @"\\SERVER\Freigabe\zwei", @"\\server\andere" };
            Assert.Equal(new[]
            {
                @"restic -r ""E:\Ziel"" snapshots --tag aitri-1",
                @"restic -r ""E:\Ziel"" restore ""latest:/C"" --tag aitri-1 --target ""C:\Zurück\C""",
                @"restic -r ""E:\Ziel"" restore ""latest:/\\server\freigabe"" --tag aitri-1 --target ""C:\Zurück\server\freigabe""",
                @"restic -r ""E:\Ziel"" restore ""latest:/D"" --tag aitri-1 --target ""C:\Zurück\D""",
                @"restic -r ""E:\Ziel"" restore ""latest:/\\server\andere"" --tag aitri-1 --target ""C:\Zurück\server\andere""",
            }, EmergencySheet.RestoreCommands(local, "aitri-1", @"C:\Zurück\", sources).ToArray());
            // nur Laufwerksbuchstaben: weiter der eine Befehl für den ganzen Stand
            Assert.Equal(new[]
            {
                @"restic -r ""E:\Ziel"" snapshots --tag aitri-1",
                @"restic -r ""E:\Ziel"" restore latest --tag aitri-1 --target ""C:\Zurück""",
            }, EmergencySheet.RestoreCommands(local, "aitri-1", @"C:\Zurück", new[] { @"C:\Daten", @"D:\x" }).ToArray());

            // auf dem Blatt: die Befehle je Laufwerk und der Hinweis dazu, bei jedem verschlüsselten Ziel
            BackupJobDefinition j = SheetJob();
            j.Sources.Add(new JobSource { Path = @"\\server\freigabe\Ordner" });
            string shown = EmergencySheet.Html(j, Pw, Accounts(), Now).Replace("&quot;", "\"");
            Assert.Contains(@"restic -r ""E:\Sicherung Büro"" restore ""latest:/C"" --tag " + SheetTag + @" --target ""C:\Wiederherstellung\C""", shown);
            Assert.Contains(@"restic -r ""E:\Sicherung Büro"" restore ""latest:/\\server\freigabe"" --tag " + SheetTag + @" --target ""C:\Wiederherstellung\server\freigabe""", shown);
            Assert.Contains(@"restic -r ""rclone:NAME:Backups/Büro"" restore ""latest:/\\server\freigabe"" --tag " + SheetTag, shown);
            Assert.DoesNotContain(" restore latest ", shown);
            Assert.Equal(2, Regex.Matches(shown, "Eine Quelle liegt auf einer Netzfreigabe").Count);
            Assert.Contains(@"C:\Wiederherstellung\server\share\a.jpg", shown);
            // ohne Freigabe kein Hinweis
            Assert.DoesNotContain("Eine Quelle liegt auf einer Netzfreigabe", EmergencySheet.Html(SheetJob(), Pw, Accounts(), Now));
        }

        // Schlussprüfung A-I1: die Befehle des Blatts für eine Quelle auf dem eigenen Laufwerk und eine auf einer Netzfreigabe (die
        // Verwaltungsfreigabe \\localhost\C$ auf den Testordner) wörtlich ausgeführt – beide Quellen kommen vollständig zurück
        [Fact]
        public void Sheet_CommandsLiterally_LocalAndShareSource_RestoreEqualsSource()
        {
            string full = Path.GetFullPath(dir.Path);
            // xunit 2 kennt kein Überspringen zur Laufzeit: ohne Laufwerksbuchstaben bzw. ohne erreichbare Verwaltungsfreigabe (keine Rechte) endet
            // der Test ohne Prüfung – die Form der Befehle prüft RestoreCommands_MixedLocalAndShareSources_OneRestorePerVolume immer
            if (full.Length < 3 || full[1] != ':') return;
            string drive = full.Substring(0, 1);
            string srcLocal = Path.Combine(full, "quelle lokal");
            string srcShareLocal = Path.Combine(full, "quelle netz");
            string srcShare = @"\\localhost\" + drive + "$" + srcShareLocal.Substring(2);
            Directory.CreateDirectory(srcLocal);
            Directory.CreateDirectory(srcShareLocal);
            if (!Directory.Exists(srcShare)) return;
            File.WriteAllText(Path.Combine(srcLocal, "lokal.txt"), "lokal", new UTF8Encoding(false));
            Directory.CreateDirectory(Path.Combine(srcShareLocal, "unter"));
            File.WriteAllText(Path.Combine(srcShareLocal, "unter", "netz äö.txt"), "netz", new UTF8Encoding(false));

            string zielDir = Path.Combine(full, "ziel unc");
            Directory.CreateDirectory(zielDir);
            var j = new BackupJobDefinition { Name = "Blatt UNC", SecretStamp = BackupJobDefinition.NewSecretStamp() };
            j.Sources.Add(new JobSource { Path = srcLocal });
            j.Sources.Add(new JobSource { Path = srcShare });
            j.Targets.Add(new JobTarget { Name = "Tresor", Path = zielDir, Store = TargetStore.Encrypted });
            Assert.True(j.Confirm(j.Targets[0].Id, j.Fingerprint(j.Targets[0])));
            var secrets = new MemorySecrets();
            secrets.Write(j.Id, Pw);
            store.Save(j, null);
            RunResult r = new TargetJobRunner(store, TargetJobRunner.BackupKind, secrets).RunAsync(j, RunReason.Manual, JobRunOptions.Default, null, default)
                .GetAwaiter().GetResult();
            TargetResult tr = r.Targets.Single();
            Assert.True(tr.Outcome == TargetOutcome.Ok, "Lauf: " + tr.Outcome + " " + tr.Detail);

            string restoreDir = Path.Combine(full, "zurueck unc");
            IReadOnlyList<string> cmds = EmergencySheet.RestoreCommands(j.Targets[0], ResticRepo.ReadBinding(j.Id.ToString("N"), j.Targets[0].Id).Tag,
                restoreDir, j.Sources.Select(s => s.Path));
            Assert.Equal(3, cmds.Count);
            string shown = EmergencySheet.Html(j, Pw, null, Now).Replace("&quot;", "\"").Replace("&#39;", "'").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&amp;", "&");
            foreach (string c in cmds) Assert.Contains(c.Substring(0, c.IndexOf(" --target", StringComparison.Ordinal) is int i && i > 0 ? i : c.Length), shown);

            var snaps = RunLiterally(cmds[0], Pw);
            Assert.True(snaps.Code == 0, "snapshots: " + snaps.Code + " " + snaps.Err);
            foreach (string c in cmds.Skip(1))
            {
                var rest = RunLiterally(c, Pw);
                if (rest.Code == 0) continue;
                // erlaubt ist nur die bekannte Meldung zu schreibgeschützten Ordnern über den Quellen (C:\Users), sonst nichts
                var lines = (rest.Out + "\n" + rest.Err).Split('\n').Select(l => l.Trim())
                    .Where(l => l.Length > 0 && !l.StartsWith("restoring snapshot") && !l.StartsWith("Summary:")).ToList();
                string why = "restore: " + c + " → " + rest.Code + " " + rest.Out + " " + rest.Err;
                Assert.True(rest.Code == 1, why);
                Assert.All(lines, l => Assert.True(l.StartsWith("ignoring error for ", StringComparison.Ordinal) && l.Contains("failed to restore timestamp", StringComparison.Ordinal)
                                                   || l.StartsWith("Fatal: There were ", StringComparison.Ordinal), why));
            }

            Assert.Equal("lokal", File.ReadAllText(Path.Combine(restoreDir, drive, srcLocal.Substring(3), "lokal.txt"), Encoding.UTF8));
            Assert.Equal("netz", File.ReadAllText(Path.Combine(restoreDir, "localhost", drive + "$", srcShareLocal.Substring(3), "unter", "netz äö.txt"), Encoding.UTF8));
            Assert.Equal(2, Directory.EnumerateFiles(restoreDir, "*", SearchOption.AllDirectories).Count());
        }

        // ---------- Die Befehle wörtlich ausgeführt ----------

        /// <summary>Führt einen Befehl des Blatts wörtlich über "cmd /c" aus. Nur "restic" am Anfang wird durch die mitgelieferte restic.exe
        /// ersetzt; das Kennwort steht wie beim Benutzer nicht im Befehl, sondern kommt über RESTIC_PASSWORD (statt der Eingabe auf der Konsole).
        /// Begrenzt auf zwei Minuten.</summary>
        (int Code, string Out, string Err) RunLiterally(string line, string password)
        {
            Assert.StartsWith("restic ", line);
            Assert.DoesNotContain(password, line);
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
                if (!p.WaitForExit(120000))
                {
                    try { p.Kill(true); } catch (Exception) { }
                    Assert.Fail("Befehl hängt: " + line);
                }
                return (p.ExitCode, o.Result, err.Result);
            }
        }

        /// <summary>Sichert Dateien in einen verschlüsselten lokalen Ordner (echter Lauf über TargetJobRunner), dann die Befehle des Blatts:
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
            var j = new BackupJobDefinition { Name = "Blatt " + Guid.NewGuid().ToString("N").Substring(0, 6), SecretStamp = BackupJobDefinition.NewSecretStamp() };
            j.Sources.Add(new JobSource { Path = src });
            j.Targets.Add(new JobTarget { Name = "Tresor", Path = zielDir, Store = TargetStore.Encrypted });
            Assert.True(j.Confirm(j.Targets[0].Id, j.Fingerprint(j.Targets[0])));
            var secrets = new MemorySecrets();
            secrets.Write(j.Id, password);
            store.Save(j, null);
            RunResult r = new TargetJobRunner(store, TargetJobRunner.BackupKind, secrets).RunAsync(j, RunReason.Manual, JobRunOptions.Default, null, default)
                .GetAwaiter().GetResult();
            TargetResult tr = r.Targets.Single();
            Assert.True(tr.Outcome == TargetOutcome.Ok, "Lauf: " + tr.Outcome + " " + tr.Detail);

            BackupTarget bt = TargetJobRunner.ToBackupJob(j).Targets.Single();
            beforeRestore?.Invoke(bt);
            string restoreDir = Path.Combine(dir.Path, restoreName);
            // die Marke wie auf dem Blatt (aus der gemerkten Bindung)
            string html = EmergencySheet.Html(j, password, null, Now);
            IReadOnlyList<string> cmds = EmergencySheet.RestoreCommands(j.Targets[0], ResticRepo.ReadBinding(j.Id.ToString("N"), j.Targets[0].Id).Tag, restoreDir);
            string shown = html.Replace("&quot;", "\"").Replace("&#39;", "'").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&amp;", "&");
            Assert.Contains(cmds[0], shown);
            Assert.Contains(cmds[1].Substring(0, cmds[1].IndexOf(" --target", StringComparison.Ordinal)), shown);

            var snaps = RunLiterally(cmds[0], password);
            Assert.True(snaps.Code == 0, "snapshots: " + snaps.Code + " " + snaps.Err);
            Assert.Contains("1 snapshots", snaps.Out);

            var rest = RunLiterally(cmds[1], password);
            if (rest.Code != 0)
            {
                // Nur die eine bekannte Meldung ist erlaubt: Liegt die Quelle unter C:\Users, ist dieser Ordner schreibgeschützt, restic kann sein
                // Änderungsdatum nicht setzen und endet mit 1 (steht auf dem Blatt). Genau diese zwei Zeilen, sonst nichts.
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
            Assert.True(Directory.Exists(restoredRoot), "zurückgeholter Ordner fehlt");
            var want = files.Keys.OrderBy(x => x, StringComparer.Ordinal).ToList();
            var got = Directory.EnumerateFiles(restoredRoot, "*", SearchOption.AllDirectories)
                .Select(f => f.Substring(restoredRoot.Length + 1)).OrderBy(x => x, StringComparer.Ordinal).ToList();
            Assert.Equal(want, got);
            // und nichts anderes im Zielordner (kein Stand einer anderen Marke)
            Assert.Equal(files.Count, Directory.EnumerateFiles(restoreDir, "*", SearchOption.AllDirectories).Count());
            foreach (var kv in files)
                Assert.Equal(kv.Value, File.ReadAllText(Path.Combine(restoredRoot, kv.Key), Encoding.UTF8));
        }

        // Brief Task 8: Befehle aus RestoreCommands wörtlich ausgeführt (Kennwort nur über die Umgebung), Ergebnis gleich der Quelle
        [Fact]
        public void Sheet_CommandsLiterally_RestoreEqualsSource()
        {
            RoundTrip("quelle", "ziel", "zurueck", Pw);
        }

        [Fact]
        public void RestoreCommands_TwoTagsInRepo_RestoresOwn()
        {
            // Im selben Repository liegt danach ein neuerer Stand einer anderen Marke (Sicherung eines anderen Jobs): „latest“ ohne Marke wäre
            // dieser; die Befehle des Blatts holen den eigenen.
            RoundTrip("quelle zwei", "ziel zwei", "zurueck zwei", Pw, target =>
            {
                string fremd = Path.Combine(dir.Path, "fremd", "fremd.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(fremd));
                File.WriteAllText(fremd, "fremder Job");
                var r = Restic.For(target, Pw).Run(new[] { "backup", "--tag", "aitri-fremd000000000000", fremd }, new Progress());
                Assert.True(r.ExitCode == 0, "fremder Stand: " + r.ExitCode + " " + string.Join(" | ", r.Errors));
            });
        }

        [Fact]
        public void RestoreCommands_PathWithSpacesAndUmlauts_PasswordWithSpecialChars_Works()
        {
            RoundTrip("Quelle mit Ä ü ß", "Ziel Äpfel mit Leerzeichen", "Zurück hier hin", "Ä \"x\" %PATH% $1 a^b&c");
        }

        // ---------- Speichern ----------

        [Fact]
        public void Save_WritesOnlyTheChosenFile_Utf8Bom()
        {
            string folder = Path.Combine(dir.Path, "ablage");
            string file = Path.Combine(folder, "Notfallblatt-test.html");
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
        }

        [Fact]
        public void Save_Fails_OldFileKept_NoTemp()
        {
            string folder = Path.Combine(dir.Path, "ablage2");
            string file = Path.Combine(folder, "blatt.html");
            EmergencySheet.Save(file, "alt");
            File.SetAttributes(file, FileAttributes.ReadOnly);
            try
            {
                Assert.ThrowsAny<Exception>(() => EmergencySheet.Save(file, "neu"));
                Assert.Equal(new[] { file }, Directory.GetFileSystemEntries(folder));
                Assert.Equal("alt", File.ReadAllText(file, Encoding.UTF8));
            }
            finally { File.SetAttributes(file, FileAttributes.Normal); }
        }
    }
}
