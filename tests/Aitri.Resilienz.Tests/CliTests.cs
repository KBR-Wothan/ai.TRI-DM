using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>Protokoll und Kommandozeile der Sicherung.</summary>
    [Collection("BackupPaths")]
    public class CliTests : IDisposable
    {
        readonly TestDir dir = new TestDir();
        readonly string src, data, lang;

        public CliTests()
        {
            src = Path.Combine(dir.Path, "quelle", "Docs");
            data = Path.Combine(dir.Path, "daten");
            Directory.CreateDirectory(src);
            BackupPaths.DataDirOverride = data;
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
            lang = L.Current;
        }

        public void Dispose()
        {
            L.Init(lang);
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            dir.Dispose();
        }

        BackupJob MakeJob(params string[] targets) => MakeJob(true, targets);

        /// <summary>Ein Auftrag in jobs.json; <paramref name="claim"/>: vorhandene Zielordner tragen schon seine Job-Kennung (wie nach einem
        /// Lauf von Hand) – --cli job übernimmt keinen Ordner ohne sie (F1).</summary>
        BackupJob MakeJob(bool claim, params string[] targets)
        {
            var j = new BackupJob { Name = "Test" };
            j.AddSource(src);
            int n = 0;
            foreach (string t in targets) j.Targets.Add(new BackupTarget { Name = "Z" + (++n), Path = t });
            BackupJobStore.Save(new List<BackupJob> { j });
            if (claim) foreach (string t in targets) if (Directory.Exists(t)) Claim(j, t);
            return j;
        }

        static void Claim(BackupJob j, string target)
        {
            Directory.CreateDirectory(Path.Combine(target, "_archivemanager"));
            File.WriteAllText(Path.Combine(target, "_archivemanager", "job.txt"), "#CSAM-JOB 1\r\n" + j.Id + "\r\n" + j.Name + "\r\n");
        }

        // F1: --cli job läuft ohne Fenster – einen Zielordner ohne Job-Kennung übernimmt es nie (nichts geschrieben, Grund auf stdout); ein
        // Probelauf geht, ein schon gebundener Ordner läuft
        [Fact]
        public void Cli_UnboundTarget_Refused_NothingWritten()
        {
            string z1 = Path.Combine(dir.Path, "z1");
            Directory.CreateDirectory(z1);
            dir.Make(Path.Combine("quelle", "Docs", "a.txt"), "hallo");
            var job = MakeJob(false, z1);
            string o;
            Assert.Equal(13, Cli("Test", out o));
            Assert.Empty(Directory.GetFileSystemEntries(z1));
            Assert.Contains(L.T("Der Zielordner ist noch nicht für diesen Job eingerichtet – ein Lauf ohne Fenster übernimmt keinen Ordner."), o);
            Assert.Equal(0, Cli("Test", out o, "dryrun=1"));
            Assert.Empty(Directory.GetFileSystemEntries(z1));
            Claim(job, z1);
            Assert.Equal(0, Cli("Test", out o));
            Assert.True(File.Exists(Path.Combine(z1, "aktuell", "Docs", "a.txt")));
        }

        int Cli(string name, out string output, params string[] kv)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string s in kv) { int i = s.IndexOf('='); d[s.Substring(0, i)] = s.Substring(i + 1); }
            var old = Console.Out;
            var sw = new StringWriter();
            Console.SetOut(sw);
            try { return BackupCli.Run(name, d); }
            finally { Console.SetOut(old); output = sw.ToString(); }
        }

        [Fact]
        public void Cli_UnknownJob_Returns3()
        {
            MakeJob(Path.Combine(dir.Path, "z"));
            string o;
            Assert.Equal(3, Cli("Gibtsnicht", out o));
        }

        [Fact]
        public void Cli_CorruptJobFile_Returns5()
        {
            Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "jobs.json"), "{ kaputt");
            string o;
            Assert.Equal(5, Cli("Test", out o));
        }

        [Fact]
        public void Cli_RunsAllTargets_Returns0_WritesLogs()
        {
            string z1 = Path.Combine(dir.Path, "z1"), z2 = Path.Combine(dir.Path, "z2");
            Directory.CreateDirectory(z1); Directory.CreateDirectory(z2);
            dir.Make(Path.Combine("quelle", "Docs", "a.txt"), "hallo");
            var job = MakeJob(z1, z2);
            string o;
            Assert.Equal(0, Cli("Test", out o));
            Assert.True(File.Exists(Path.Combine(z1, "aktuell", "Docs", "a.txt")));
            Assert.True(File.Exists(Path.Combine(z2, "aktuell", "Docs", "a.txt")));
            // lokale Protokolle: eins je Ziel
            string[] local = Directory.GetFiles(Path.Combine(data, "protokolle", job.Id), "*.txt", SearchOption.AllDirectories);
            Assert.Equal(2, local.Length);
            // Kopie am Ziel
            foreach (string z in new[] { z1, z2 })
                Assert.Single(Directory.GetFiles(Path.Combine(z, "_archivemanager", "protokolle"), "*.txt"));
            // Pfade auf stdout
            foreach (string f in local) Assert.Contains(f, o);
            Assert.Contains("Ergebnis", File.ReadAllText(local[0]));
        }

        [Fact]
        public void Cli_ZielParameter_RunsOnlyThatTarget()
        {
            string z1 = Path.Combine(dir.Path, "z1"), z2 = Path.Combine(dir.Path, "z2");
            Directory.CreateDirectory(z1); Directory.CreateDirectory(z2);
            dir.Make(Path.Combine("quelle", "Docs", "a.txt"), "hallo");
            MakeJob(z1, z2);
            string o;
            Assert.Equal(0, Cli("Test", out o, "ziel=Z2"));
            Assert.False(Directory.Exists(Path.Combine(z1, "aktuell")));
            Assert.True(File.Exists(Path.Combine(z2, "aktuell", "Docs", "a.txt")));
            Assert.Equal(3, Cli("Test", out o, "ziel=Nix"));
        }

        [Fact]
        public void Cli_DryRun_WritesNothingAtTarget()
        {
            string z1 = Path.Combine(dir.Path, "z1");
            Directory.CreateDirectory(z1);
            dir.Make(Path.Combine("quelle", "Docs", "a.txt"), "hallo");
            var job = MakeJob(false, z1);
            string o;
            Assert.Equal(0, Cli("Test", out o, "dryrun=1"));
            Assert.Empty(Directory.GetFileSystemEntries(z1));
            Assert.Contains("Probelauf", File.ReadAllText(Directory.GetFiles(Path.Combine(data, "protokolle", job.Id), "*.txt", SearchOption.AllDirectories).Single()));
        }

        [Fact]
        public void Cli_Job_AppendsHistoryLine()
        {
            string z1 = Path.Combine(dir.Path, "z1"), z2 = Path.Combine(dir.Path, "z2");
            Directory.CreateDirectory(z1); Directory.CreateDirectory(z2);
            dir.Make(Path.Combine("quelle", "Docs", "a.txt"), "hallo");
            var job = MakeJob(z1, z2);
            string o;
            Assert.Equal(0, Cli("Test", out o, "ziel=Z1"));
            var h = RunHistory.Read(job.Id, job.Targets[0].Id);
            Assert.Single(h);
            Assert.Equal(RunKind.Regular, h[0].Kind);
            Assert.Equal(BackupResult.Ok, h[0].Result);
            Assert.Equal(1, h[0].New);
            Assert.True(File.Exists(h[0].LogPath));
            Assert.Contains(h[0].LogPath, o);
            Assert.Empty(RunHistory.Read(job.Id, job.Targets[1].Id));   // Z2 lief nicht

            Assert.Equal(0, Cli("Test", out o, "ziel=Z1", "dryrun=1"));
            Assert.Equal(new[] { RunKind.Regular, RunKind.DryRun }, RunHistory.Read(job.Id, job.Targets[0].Id).Select(e => e.Kind).ToArray());
            Assert.Equal(RunKind.Regular, RunHistory.LastReal(job.Id, job.Targets[0].Id).Kind);
            Assert.Equal(0, Cli("Test", out o, "ziel=Z1", "full=1"));
            Assert.Equal(RunKind.Full, RunHistory.LastReal(job.Id, job.Targets[0].Id).Kind);
        }

        [Fact]
        public void Cli_RcloneMissing_Returns4()
        {
            string z1 = Path.Combine(dir.Path, "z1");
            Directory.CreateDirectory(z1);
            MakeJob(z1);
            BackupPaths.RcloneOverride = Path.Combine(dir.Path, "gibtsnicht", "rclone.exe");
            string o;
            Assert.Equal(4, Cli("Test", out o));
        }

        [Fact]
        public void Cli_UnreachableTarget_Returns14_IndexUnchanged()
        {
            string z1 = Path.Combine(dir.Path, "z1");
            Directory.CreateDirectory(z1);
            dir.Make(Path.Combine("quelle", "Docs", "a.txt"), "hallo");
            var job = MakeJob(z1);
            string o;
            Assert.Equal(0, Cli("Test", out o));
            string state = BackupPaths.TargetState(job.Id, job.Targets[0].Id);
            string last = Path.Combine(state, "letzter.tsv.gz");
            byte[] before = File.ReadAllBytes(last);
            string[] filesBefore = Directory.GetFiles(state).Select(Path.GetFileName).OrderBy(x => x).ToArray();

            // Ziel verschwindet (Pfad unterhalb einer Datei ist nie erreichbar)
            string blocker = dir.Make("blocker.txt", "x");
            job.Targets[0].Path = Path.Combine(blocker, "ziel");
            BackupJobStore.Save(new List<BackupJob> { job });
            File.AppendAllText(Path.Combine(src, "b.txt"), "neu");

            Assert.Equal(14, Cli("Test", out o));
            Assert.Equal(before, File.ReadAllBytes(last));
            Assert.Equal(filesBefore, Directory.GetFiles(state).Select(Path.GetFileName).OrderBy(x => x).ToArray());
            Assert.False(Directory.Exists(Path.Combine(job.Targets[0].Path, "_archivemanager")));
            // lokal steht trotzdem ein verständliches Protokoll
            string log = string.Join("\n", Directory.GetFiles(Path.Combine(data, "protokolle", job.Id), "*.txt", SearchOption.AllDirectories).Select(File.ReadAllText));
            Assert.Contains("nicht erreichbar", log);
        }

        [Fact]
        public void Log_ContainsCounts()
        {
            var r = SampleReport();
            string de = BackupLog.Format(r);
            Assert.Contains("Job: Test", de);
            Assert.Contains("neu: 3", de);
            Assert.Contains("geändert: 2", de);
            Assert.Contains("versioniert: 4", de);
            Assert.Contains("gelöscht: 1", de);
            Assert.Contains("übersprungen: 5", de);
            Assert.Contains("nur online: 6", de);
            Assert.Contains("Warnung A", de);
            Assert.Contains("Mit Warnungen", de);

            L.Init("en");
            string en = BackupLog.Format(r);
            Assert.Contains("Job: Test", en);
            Assert.Contains("new: 3", en);
            Assert.Contains("changed: 2", en);
            Assert.Contains("versioned: 4", en);
            Assert.Contains("deleted: 1", en);
            Assert.Contains("skipped: 5", en);
            Assert.Contains("online only: 6", en);
            Assert.Contains("With warnings", en);
            Assert.DoesNotContain("geändert", en);
        }

        [Fact]
        public void WriteTarget_Unreachable_ReturnsNull_CreatesNothing()
        {
            string z = Path.Combine(dir.Path, "leer");
            Directory.CreateDirectory(z);
            var t = new BackupTarget { Name = "Z", Path = z };
            var r = SampleReport();
            r.Result = BackupResult.TargetUnreachable;
            Assert.Null(BackupLog.WriteTarget(r, t));
            Assert.Empty(Directory.GetFileSystemEntries(z));
            r.Result = BackupResult.Ok; r.DryRun = true;
            Assert.Null(BackupLog.WriteTarget(r, t));
            Assert.Empty(Directory.GetFileSystemEntries(z));
        }

        // Spiegel: am Ziel Korrigiertes steht im Protokoll (beide Sprachen); das Protokoll bleibt lokal
        [Fact]
        public void Log_Corrected_Listed_MirrorWritesNoTargetCopy()
        {
            var r = SampleReport();
            Assert.DoesNotContain("korrigiert", BackupLog.Format(r));
            r.Corrected = 2;
            r.CorrectedRels.AddRange(new[] { "Docs/a.txt", "Docs/x.txt" });
            string de = BackupLog.Format(r);
            Assert.Contains("am Ziel korrigiert: 2\r\n", de);
            Assert.Contains("Am Ziel korrigiert:\r\n  Docs/a.txt\r\n  Docs/x.txt\r\n", de);

            L.Init("en");
            string en = BackupLog.Format(r);
            Assert.Contains("corrected at target: 2\r\n", en);
            Assert.Contains("Corrected at target:\r\n  Docs/a.txt\r\n  Docs/x.txt\r\n", en);

            string z = Path.Combine(dir.Path, "spiegel");
            Directory.CreateDirectory(z);
            var t = new BackupTarget { Name = "S", Path = z, Mode = StoreMode.Mirror };
            r.Result = BackupResult.Ok;
            Assert.Null(BackupLog.WriteTarget(r, t));
            Assert.Empty(Directory.GetFileSystemEntries(z));
        }

        // R4 auch über jobs.json (Aufträge alter Art): ein Spiegelziel kennt dort keine Bestätigung – ein echter Lauf lehnt es ab (19),
        // ohne rclone aufzurufen; ein Probelauf geht, ein Ziel mit Zeitreise läuft wie bisher
        [Fact]
        public void Cli_JobsJsonMirrorTarget_RealRunRefused19_DryRunAllowed()
        {
            string z1 = Path.Combine(dir.Path, "z1"), sp = Path.Combine(dir.Path, "spiegel");
            Directory.CreateDirectory(z1); Directory.CreateDirectory(sp);
            dir.Make(Path.Combine("quelle", "Docs", "a.txt"), "hallo");
            var j = new BackupJob { Name = "Test" };
            j.AddSource(src);
            j.Targets.Add(new BackupTarget { Name = "S", Path = sp, Mode = StoreMode.Mirror });
            BackupJobStore.Save(new List<BackupJob> { j });
            string o;
            Assert.Equal(19, Cli("Test", out o));
            Assert.Contains("Test -> S: " + L.T("nicht bestätigt"), o);
            Assert.Empty(Directory.GetFileSystemEntries(sp));
            Assert.Equal(19, Cli("Test", out o, "full=1"));
            Assert.Empty(Directory.GetFileSystemEntries(sp));
            Assert.Equal(0, Cli("Test", out o, "dryrun=1"));
            Assert.Empty(Directory.GetFileSystemEntries(sp));

            j.Targets.Insert(0, new BackupTarget { Name = "Z", Path = z1 });
            BackupJobStore.Save(new List<BackupJob> { j });
            Claim(j, z1);
            Assert.Equal(19, Cli("Test", out o));   // die Zeitreise läuft, das Spiegelziel nicht
            Assert.Contains("Test -> Z: ", o);
            Assert.Empty(Directory.GetFileSystemEntries(sp));
            Assert.Equal(19, BackupCli.ExitCode(new[] { BackupResult.TargetUnreachable }, notConfirmed: true));
            Assert.Equal(16, BackupCli.ExitCode(new[] { BackupResult.AuthExpired }, notConfirmed: true));
            Assert.Equal(14, BackupCli.ExitCode(new[] { BackupResult.TargetUnreachable }, notConfirmed: false));
        }

        [Fact]
        public void Readme_JobsJsonExample_Deserializes()
        {
            // Beispiel aus der Anleitung des ArchiveManagers (legacy/ArchiveManager/README.md, Abschnitt „Datenordner“); bis die Anleitung
            // mit „Daten verteilen“ (Plan U4) nach ai.TRI umzieht, liegt es als Testdatei hier. tools\test.ps1 kopiert legacy\ nicht mit –
            // wo die alte Anleitung erreichbar ist, muss sie dasselbe Beispiel enthalten.
            string json = File.ReadAllText(Path.Combine(TestEnv.RepoRoot, "tests", "Aitri.Resilienz.Tests", "Data", "jobs-beispiel.json"));
            string legacyReadme = Path.Combine(TestEnv.RepoRoot, "legacy", "ArchiveManager", "README.md");
            if (File.Exists(legacyReadme))
                Assert.Contains(json.Trim().Replace("\r\n", "\n"), File.ReadAllText(legacyReadme).Replace("\r\n", "\n"));
            Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "jobs.json"), json);
            var jobs = BackupJobStore.Load();
            Assert.Single(jobs);
            Assert.Equal(@"D:\Archiv", jobs[0].Sources[0].Path);
            Assert.Equal(@"E:\Sicherung", jobs[0].Targets[0].Path);
        }

        static RunReport SampleReport()
        {
            var r = new RunReport
            {
                JobId = "j1", JobName = "Test", TargetId = "t1", TargetName = "Z1", Stamp = "2026-04-01_100000",
                Start = new DateTime(2026, 4, 1, 10, 0, 0), End = new DateTime(2026, 4, 1, 10, 0, 7),
                New = 3, Changed = 2, Versioned = 4, Deleted = 1, Skipped = 5, Online = 6, Bytes = 2048,
                Result = BackupResult.Warnings,
            };
            r.Warnings.Add("Warnung A");
            return r;
        }

        [Fact]
        public void Cli_RunAlreadyRunning_Returns15()
        {
            string z1 = Path.Combine(dir.Path, "z1");
            Directory.CreateDirectory(z1);
            dir.Make(Path.Combine("quelle", "Docs", "a.txt"), "hallo");
            MakeJob(z1);
            string o;
            Assert.Equal(0, Cli("Test", out o));
            // ein anderer Lauf desselben Benutzers (Oberfläche oder zweites --cli job) hält die Sperre
            using (BackupRunLock.TryAcquire())
                Assert.Equal(15, Cli("Test", out o));
            Assert.Equal(0, Cli("Test", out o));
        }

        [Fact]
        public void Cli_SecondJobSameTarget_Returns13_ChangesNothing()
        {
            string z1 = Path.Combine(dir.Path, "z1");
            Directory.CreateDirectory(z1);
            dir.Make(Path.Combine("quelle", "Docs", "a.txt"), "hallo");
            dir.Make(Path.Combine("quelle2", "Andere", "x.txt"), "fremd");
            var a = MakeJob(z1);
            string o;
            Assert.Equal(0, Cli("Test", out o));

            var b = new BackupJob { Name = "Zweiter" };
            b.AddSource(Path.Combine(dir.Path, "quelle2", "Andere"));
            b.Targets.Add(new BackupTarget { Name = "Z1", Path = z1 });
            BackupJobStore.Save(new List<BackupJob> { a, b });
            var before = Directory.GetFiles(z1, "*", SearchOption.AllDirectories)
                .Select(f => f + ":" + Convert.ToBase64String(File.ReadAllBytes(f))).OrderBy(x => x, StringComparer.Ordinal).ToArray();

            Assert.Equal(13, Cli("Zweiter", out o));
            var after = Directory.GetFiles(z1, "*", SearchOption.AllDirectories)
                .Select(f => f + ":" + Convert.ToBase64String(File.ReadAllBytes(f))).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Assert.Equal(before, after);
            string log = File.ReadAllText(Directory.GetFiles(Path.Combine(data, "protokolle", b.Id), "*.txt", SearchOption.AllDirectories).Single());
            Assert.Contains(L.F("Der Zielordner gehört zum Job „{0}“ ({1}) – bitte einen eigenen Zielordner wählen.", "Test", a.Id), log);

            // Job A läuft weiter fehlerfrei
            Assert.Equal(0, Cli("Test", out o));
        }
    }
}
