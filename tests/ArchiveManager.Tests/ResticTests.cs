using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace ToxArchiv.Tests
{
    /// <summary>Restic-Aufruf: Umgebung, Cloud über rclone, Abbruch, Fehlertexte. Ein alias-Remote auf einen lokalen Ordner
    /// vertritt das Cloud-Ziel (wie in RemoteRunTests).</summary>
    [Collection("BackupPaths")]
    public class ResticTests : IDisposable
    {
        const string Pw = "geüheim \"$x\" %PATH%";

        readonly TestDir dir = new TestDir();
        readonly Func<string, string> oldLabel = Rclone.RemoteLabel;

        public ResticTests()
        {
            BackupPaths.DataDirOverride = Path.Combine(dir.Path, "daten");
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
            BackupPaths.ResticOverride = Path.Combine(TestEnv.RepoRoot, "tools", "restic.exe");
            BackupPaths.ResticCacheOverride = Path.Combine(dir.Path, "cache");
        }

        public void Dispose()
        {
            Rclone.RemoteLabel = oldLabel;
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            BackupPaths.ResticOverride = null;
            BackupPaths.ResticCacheOverride = null;
            dir.Dispose();
        }

        BackupTarget Local(string name = "repo")
        {
            return new BackupTarget { Name = "Lokal", Kind = TargetKind.Local, Path = Path.Combine(dir.Path, name) };
        }

        BackupTarget Cloud(string path = "ziel")
        {
            Directory.CreateDirectory(Path.Combine(dir.Path, "anbieter"));
            TestRemote.Add(TestRemote.Name, Path.Combine(dir.Path, "anbieter"));
            return new BackupTarget { Name = "Cloud", Kind = TargetKind.Dropbox, Remote = TestRemote.Name, Path = path };
        }

        static IList<string> A(params string[] a) { return a; }

        string WriteList(params string[] files)
        {
            string path = Path.Combine(dir.Path, "liste-" + Guid.NewGuid().ToString("N") + ".bin");
            File.WriteAllBytes(path, new UTF8Encoding(false).GetBytes(string.Concat(files.Select(f => f + "\0"))));
            return path;
        }

        static void AssertOk(ResticResult r)
        {
            Assert.True(r.ExitCode == 0, "Rückgabewert " + r.ExitCode + ": " + string.Join(" | ", r.Errors) + " " + r.StdOut);
        }

        [Fact]
        public void Run_PasswordOnlyInEnvironment()
        {
            var r = Restic.For(Local(), Pw);
            var init = r.Run(A("init"), new Progress());
            AssertOk(init);
            var cat = r.Run(A("cat", "config"), new Progress());
            AssertOk(cat);
            foreach (var res in new[] { init, cat })
            {
                Assert.DoesNotContain("PATH", string.Join(" ", res.Args));
                Assert.DoesNotContain("heim", res.StdOut);
                Assert.DoesNotContain(res.Errors, e => e.Contains("heim"));
            }
            Assert.Equal(2, r.CallLog.Count);
            Assert.All(r.CallLog, l => Assert.DoesNotContain("heim", l));
            // ein falsches Kennwort scheitert: das Kennwort wirkt also wirklich über die Umgebung
            var wrong = Restic.For(Local(), "anders").Run(A("cat", "config"), new Progress());
            Assert.Equal(12, wrong.ExitCode);
        }

        [Fact]
        public void Run_StdinText_ReachesResticButNeverTheResult()
        {
            var r = Restic.For(Local(), Pw);
            AssertOk(r.Run(A("init"), new Progress()));
            string neu = "nüu-gehäim \"$\" 99";
            var add = r.Run(A("key", "add"), new Progress(), neu + "\n");
            AssertOk(add);
            Assert.All(r.CallLog, l => Assert.DoesNotContain("gehäim", l));
            Assert.DoesNotContain("gehäim", string.Join(" ", add.Args) + add.StdOut + string.Join(" ", add.Errors));
            // das neue Kennwort öffnet das Repository
            AssertOk(Restic.For(Local(), neu).Run(A("cat", "config"), new Progress()));
        }

        [Fact]
        public void Run_DropsForeignResticAndRcloneVariables()
        {
            var names = new[] { "RESTIC_REPOSITORY", "RESTIC_PASSWORD_FILE", "RESTIC_CACHE_DIR", "RCLONE_CONFIG", "RCLONE_CONFIG_PASS", "RCLONE_ASK_PASSWORD" };
            var old = names.ToDictionary(n => n, n => Environment.GetEnvironmentVariable(n));
            try
            {
                foreach (var n in names) Environment.SetEnvironmentVariable(n, "unsinn-" + n);
                // lokal
                var l = Restic.For(Local(), Pw);
                AssertOk(l.Run(A("init"), new Progress()));
                AssertOk(l.Run(A("cat", "config"), new Progress()));
                // Cloud: rclone bekommt seine Konfiguration nur von uns
                var c = Restic.For(Cloud(), Pw);
                AssertOk(c.Run(A("init"), new Progress()));
                AssertOk(c.Run(A("cat", "config"), new Progress()));
            }
            finally { foreach (var kv in old) Environment.SetEnvironmentVariable(kv.Key, kv.Value); }
        }

        [Fact]
        public void Run_ExtraEnv_AppliesLast()
        {
            var r = Restic.For(Local(), Pw);
            r.ExtraEnv["RESTIC_PASSWORD"] = "ueberschrieben";
            var res = r.Run(A("init"), new Progress());
            AssertOk(res);
            AssertOk(Restic.For(Local(), "ueberschrieben").Run(A("cat", "config"), new Progress()));
            Assert.Equal(12, Restic.For(Local(), Pw).Run(A("cat", "config"), new Progress()).ExitCode);
        }

        [Fact]
        public void Run_CloudViaLocalTypeRemote_Works()
        {
            var t = Cloud("sicherung/restic");
            var r = Restic.For(t, Pw);
            AssertOk(r.Run(A("init"), new Progress()));
            var cat = r.Run(A("cat", "config"), new Progress());
            AssertOk(cat);
            Assert.Contains("\"id\"", cat.StdOut);
            Assert.True(File.Exists(Path.Combine(dir.Path, "anbieter", "sicherung", "restic", "config")));
            Assert.Equal("rclone:" + TestRemote.Name + ":sicherung/restic", Restic.RepoAddress(t));
            Assert.Equal(Path.Combine(dir.Path, "repo"), Restic.RepoAddress(Local()));
        }

        [Fact]
        public void Run_RcloneInPathWithSpaces_Works()
        {
            string folder = Path.Combine(dir.Path, "mit leer zeichen");
            Directory.CreateDirectory(folder);
            string copy = Path.Combine(folder, "rclone.exe");
            File.Copy(Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe"), copy);
            BackupPaths.RcloneOverride = copy;
            var r = Restic.For(Cloud(), Pw);
            AssertOk(r.Run(A("init"), new Progress()));
            AssertOk(r.Run(A("cat", "config"), new Progress()));
        }

        [Fact]
        public void Run_Backup_ParsesSummary_AndFailedPathsFromStandardError()
        {
            var r = Restic.For(Local(), Pw);
            AssertOk(r.Run(A("init"), new Progress()));
            string da = dir.Make(@"q\da.txt", "inhalt");
            string weg = Path.Combine(dir.Path, "q", "weg.txt");
            var ok = r.Run(A("backup", "--files-from-raw", WriteList(da)), new Progress());
            AssertOk(ok);
            Assert.Equal(64, ok.SnapshotId.Length);
            Assert.True(ok.DataAdded > 0);
            Assert.Empty(ok.FailedPaths);

            var warn = r.Run(A("backup", "--files-from-raw", WriteList(da, weg)), new Progress());
            Assert.Equal(3, warn.ExitCode);
            Assert.Equal(64, warn.SnapshotId.Length);
            Assert.Contains(weg, warn.FailedPaths);
            Assert.Contains(warn.Errors, e => e.Contains(weg));
            Assert.Equal(ResticProblem.Incomplete, ResticErrors.Classify(warn));
        }

        [Fact]
        public async Task Run_Cancel_KillsResticAndItsRclone()
        {
            var r = Restic.For(Cloud(), Pw);
            AssertOk(r.Run(A("init"), new Progress()));
            string big = Path.Combine(dir.Path, "q", "gross.bin");
            Directory.CreateDirectory(Path.GetDirectoryName(big));
            var buf = new byte[1024 * 1024];
            new Random(5).NextBytes(buf);
            using (var fs = File.Create(big)) for (int i = 0; i < 30; i++) fs.Write(buf, 0, buf.Length);
            var prog = new Progress();
            string locks = Path.Combine(dir.Path, "anbieter", "ziel", "locks");
            var run = Task.Run(() => r.Run(A("backup", "--files-from-raw", WriteList(big), "--limit-upload", "50"), prog));
            Assert.True(ResticProbeTests.Wait(() => Directory.Exists(locks) && Directory.GetFiles(locks).Length > 0, 60000), "restic hat nicht begonnen");

            var inTree = TreeProcesses();
            Assert.Contains(inTree, x => x.ProcessName.Equals("restic", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(inTree, x => x.ProcessName.Equals("rclone", StringComparison.OrdinalIgnoreCase));
            prog.Cancel = true;
            Assert.Same(run, await Task.WhenAny(run, Task.Delay(60000)));
            var result = await run;
            Assert.Equal(-1, result.ExitCode);
            Assert.Equal(ResticProblem.Cancelled, ResticErrors.Classify(result));
            foreach (var x in inTree) Assert.True(x.WaitForExit(15000), x.ProcessName + " läuft nach dem Abbruch weiter");
            foreach (var x in inTree) x.Dispose();
        }

        // restic- und rclone-Prozesse, die zum Kindprozess-Baum des Programms gehören
        static List<Process> TreeProcesses()
        {
            var l = new List<Process>();
            foreach (var name in new[] { "restic", "rclone" })
                foreach (var p in Process.GetProcessesByName(name))
                {
                    if (ChildJob.Tree.Contains(p)) l.Add(p); else p.Dispose();
                }
            return l;
        }

        [Fact]
        public void Run_RemoteNameMaskedInErrors()
        {
            const string remote = "dropbox-1a2b3c4d";
            Directory.CreateDirectory(Path.Combine(dir.Path, "anbieter"));
            TestRemote.Add(remote, Path.Combine(dir.Path, "anbieter"));
            Rclone.RemoteLabel = n => n == remote ? "Mein Konto" : null;
            var t = new BackupTarget { Name = "Cloud", Kind = TargetKind.Dropbox, Remote = remote, Path = "gibt-es-nicht" };
            var res = Restic.For(t, Pw).Run(A("cat", "config"), new Progress());
            Assert.Equal(10, res.ExitCode);
            Assert.NotEmpty(res.Errors);
            Assert.DoesNotContain(res.Errors, e => e.IndexOf(remote, StringComparison.OrdinalIgnoreCase) >= 0);
            Assert.DoesNotContain(remote, ResticErrors.Detail(res), StringComparison.OrdinalIgnoreCase);
            Assert.Contains(res.Errors, e => e.Contains("Mein Konto"));

            // ohne bekannten Konto-Namen: allgemeine Bezeichnung
            Rclone.RemoteLabel = n => null;
            var res2 = Restic.For(t, Pw).Run(A("cat", "config"), new Progress());
            Assert.DoesNotContain(res2.Errors, e => e.IndexOf(remote, StringComparison.OrdinalIgnoreCase) >= 0);
            Assert.Contains(res2.Errors, e => e.Contains("Cloud-Konto"));
        }

        [Fact]
        public void Run_ResticMissing_ReturnsNotStarted_NoException()
        {
            string missing = Path.Combine(dir.Path, "gibt es nicht", "restic.exe");
            BackupPaths.ResticOverride = missing;
            var r = Restic.For(Local(), Pw);
            var res = r.Run(A("init"), new Progress());
            Assert.Equal(-2, res.ExitCode);
            Assert.Equal(ResticProblem.NotStarted, ResticErrors.Classify(res));
            Assert.Single(res.Errors);
            Assert.Contains(missing, res.Errors[0]);
            Assert.DoesNotContain("heim", res.Errors[0]);
            Assert.False(Directory.Exists(Path.Combine(dir.Path, "repo")));
        }

        [Fact]
        public void Run_BindToJobFails_RunDoesNotProceed()
        {
            var r = Restic.For(Local(), Pw);
            int pid = 0;
            r.BindToJob = p => { pid = p.Id; return false; };
            var res = r.Run(A("init"), new Progress());
            Assert.Equal(-2, res.ExitCode);
            Assert.Equal(ResticProblem.NotStarted, ResticErrors.Classify(res));
            Assert.Single(res.Errors);
            Assert.NotEqual(0, pid);
            try { using var alive = Process.GetProcessById(pid); Assert.True(alive.HasExited, "restic lief nach dem gescheiterten Binden weiter"); }
            catch (ArgumentException) { }   // Prozess nicht mehr vorhanden
        }

        [Fact]
        public void For_NullTarget_Throws()
        {
            Assert.Throws<ArgumentNullException>(() => Restic.For(null, Pw));
        }

        [Fact]
        public void Run_AfterRun_CanReplaceResult()
        {
            var r = Restic.For(Local(), Pw);
            r.AfterRun = x => new ResticResult { ExitCode = 12 };
            Assert.Equal(12, r.Run(A("init"), new Progress()).ExitCode);
        }

        [Theory]
        [InlineData(12, ResticProblem.WrongPassword)]
        [InlineData(10, ResticProblem.NoRepository)]
        [InlineData(11, ResticProblem.Locked)]
        [InlineData(3, ResticProblem.Incomplete)]
        [InlineData(-1, ResticProblem.Cancelled)]
        [InlineData(-2, ResticProblem.NotStarted)]
        [InlineData(0, ResticProblem.None)]
        [InlineData(1, ResticProblem.None)]
        public void Classify_ExitCodes(int code, ResticProblem expected)
        {
            Assert.Equal(expected, ResticErrors.Classify(new ResticResult { ExitCode = code }));
            if (expected != ResticProblem.None) Assert.False(string.IsNullOrEmpty(ResticErrors.Text(expected)));
        }

        [Fact]
        public void Transport_PassesErrorTextsToRcloneClassifier()
        {
            var r = new ResticResult { ExitCode = 1 };
            r.Errors.Add("Fatal: unable to open repository: oauth2: token expired and refresh token is not set");
            Assert.Equal(RcloneProblem.AuthExpired, ResticErrors.Transport(r));
            Assert.Equal(RcloneProblem.None, ResticErrors.Transport(new ResticResult { ExitCode = 1 }));
        }
    }
}
