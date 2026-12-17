using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>ResticRepo: Erkennen, Anlegen, Öffnen, Marken, Schlüssel, Sperren und die Bindung eines Ziels an sein Repository,
    /// gegen das echte tools\restic.exe mit einem lokalen Ziel.</summary>
    [Collection("BackupPaths")]
    public class ResticRepoTests : IDisposable
    {
        const string Pw = "geüheim \"$x\" %PATH%";
        const string NewPw = "nüu \"$%PATH%\" y";
        static readonly string Id1 = new string('1', 64), Id2 = new string('2', 64);

        readonly TestDir dir = new TestDir();
        // Läufe im Hintergrund: beim Aufräumen immer abbrechen (kein Test hinterlässt laufendes restic)
        readonly List<Progress> running = new List<Progress>();

        public ResticRepoTests()
        {
            BackupPaths.DataDirOverride = Path.Combine(dir.Path, "daten");
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
            BackupPaths.ResticOverride = Path.Combine(TestEnv.RepoRoot, "tools", "restic.exe");
            BackupPaths.ResticCacheOverride = Path.Combine(dir.Path, "cache");
        }

        public void Dispose()
        {
            foreach (var p in running) p.Cancel = true;
            ResticRepo.Created = null;
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            BackupPaths.ResticOverride = null;
            BackupPaths.ResticCacheOverride = null;
            dir.Dispose();
        }

        string RepoPath { get { return Path.Combine(dir.Path, "repo"); } }

        BackupTarget Local(string name = "repo")
        {
            return new BackupTarget { Name = "Lokal", Kind = TargetKind.Local, Path = Path.Combine(dir.Path, name) };
        }

        RepoPlace Probe(BackupTarget t, out string message)
        {
            return ResticRepo.Probe(t, new Progress(), out message);
        }

        string WriteList(params string[] files)
        {
            string path = Path.Combine(dir.Path, "liste-" + Guid.NewGuid().ToString("N") + ".bin");
            File.WriteAllBytes(path, new UTF8Encoding(false).GetBytes(string.Concat(files.Select(f => f + "\0"))));
            return path;
        }

        // ein Stand mit der Marke, über denselben Weg wie später der Lauf
        void Backup(BackupTarget t, string tag, string file)
        {
            var r = Restic.For(t, Pw).Run(new[] { "backup", "--files-from-raw", WriteList(file), "--tag", tag }, new Progress());
            Assert.True(r.ExitCode == 0, "Rückgabewert " + r.ExitCode + ": " + string.Join(" | ", r.Errors));
        }

        // ---------- Probe ----------

        [Fact]
        public void Probe_EmptyFolder_Empty()
        {
            Directory.CreateDirectory(RepoPath);
            Assert.Equal(RepoPlace.Empty, Probe(Local(), out string msg));
            Assert.Equal("", msg);
        }

        [Fact]
        public void Probe_AfterInit_Repository()
        {
            Directory.CreateDirectory(RepoPath);
            ResticRepo.Init(Local(), Pw, new Progress());
            Assert.Equal(RepoPlace.Repository, Probe(Local(), out string msg));
            Assert.Equal("", msg);
        }

        [Fact]
        public void Probe_TimeTravelFolder_Foreign()
        {
            dir.Make(@"repo\aktuell\Quelle\a.txt", "a");
            Directory.CreateDirectory(Path.Combine(RepoPath, "versionen"));
            dir.Make(@"repo\_archivemanager\job.txt", "x");
            Assert.Equal(RepoPlace.Foreign, Probe(Local(), out string msg));
            Assert.NotEqual("", msg);
        }

        [Fact]
        public void Probe_MirrorMarker_Foreign()
        {
            dir.Make(@"repo\_ArchiveManager-Spiegel.txt", "x");
            Assert.Equal(RepoPlace.Foreign, Probe(Local(), out string msg));
            Assert.NotEqual("", msg);
        }

        [Fact]
        public void Probe_FolderWithOneForeignFile_Foreign()
        {
            dir.Make(@"repo\urlaub.jpg", "x");
            Assert.Equal(RepoPlace.Foreign, Probe(Local(), out string msg));
            Assert.NotEqual("", msg);
        }

        [Fact]
        public void Probe_RepoPlusForeignFile_Repository()
        {
            Directory.CreateDirectory(RepoPath);
            ResticRepo.Init(Local(), Pw, new Progress());
            dir.Make(@"repo\urlaub.jpg", "x");
            Assert.Equal(RepoPlace.Repository, Probe(Local(), out string msg));
            Assert.Equal("", msg);
        }

        [Fact]
        public void Probe_OnlyConfigNoKeys_Foreign()
        {
            dir.Make(@"repo\config", "x");
            Assert.Equal(RepoPlace.Foreign, Probe(Local(), out string msg));
            Assert.NotEqual("", msg);
        }
        // Nur Ordner wie von einem unterbrochenen "restic init" (ohne config): eigener Text statt „nicht leer“
        [Fact]
        public void Probe_InterruptedInit_OwnMessage()
        {
            foreach (string d in new[] { "data", "keys", "locks", "snapshots", "index" }) Directory.CreateDirectory(Path.Combine(RepoPath, d));
            Assert.Equal(RepoPlace.Foreign, Probe(Local(), out string msg));
            Assert.Equal(L.T("Das Anlegen der verschlüsselten Sicherung in diesem Ordner wurde unterbrochen. Bitte den Ordner leeren und erneut starten."), msg);
            // eine fremde Datei daneben: wieder der allgemeine Text
            dir.Make(@"repo\urlaub.jpg", "x");
            Assert.Equal(RepoPlace.Foreign, Probe(Local(), out msg));
            Assert.NotEqual(L.T("Das Anlegen der verschlüsselten Sicherung in diesem Ordner wurde unterbrochen. Bitte den Ordner leeren und erneut starten."), msg);
        }

        // Die gemerkte Kennung ist genau 64 Hexzeichen – ein Zeilenende dahinter macht sie ungültig
        [Fact]
        public void WriteBinding_IdWithTrailingNewline_Rejected()
        {
            Assert.Throws<ArgumentException>(() => ResticRepo.WriteBinding("j", "t", new RepoBinding { RepoId = Id1 + "\n", Tag = "aitri-j" }));
        }

        [Fact]
        public void Probe_MissingFolder_Unreachable()
        {
            Assert.Equal(RepoPlace.Unreachable, Probe(Local("gibt-es-nicht"), out string msg));
            Assert.NotEqual("", msg);
        }

        // ---------- Init und Open ----------

        [Fact]
        public void Init_ReturnsId_OpenReturnsSameId()
        {
            string id = ResticRepo.Init(Local(), Pw, new Progress());
            Assert.Equal(64, id.Length);
            Assert.Equal(id, ResticRepo.Open(Local(), Pw, new Progress()));
        }

        [Fact]
        public void Open_WrongPassword_ThrowsWrongPassword()
        {
            ResticRepo.Init(Local(), Pw, new Progress());
            var ex = Assert.Throws<ResticException>(() => ResticRepo.Open(Local(), "falsch", new Progress()));
            Assert.Equal(ResticProblem.WrongPassword, ex.Problem);
            Assert.Equal(ResticErrors.Text(ResticProblem.WrongPassword), ex.Message);
        }

        [Fact]
        public void Open_NoRepo_ThrowsNoRepository()
        {
            var ex = Assert.Throws<ResticException>(() => ResticRepo.Open(Local("gibt-es-nicht"), Pw, new Progress()));
            Assert.Equal(ResticProblem.NoRepository, ex.Problem);
        }

        // ---------- Marken und Stände ----------

        [Fact]
        public void Tags_TwoJobsInOneRepo_ReturnsBoth()
        {
            var t = Local();
            ResticRepo.Init(t, Pw, new Progress());
            string f = dir.Make(@"q\a.txt", "a");
            Backup(t, "aitri-bbbb2222", f);
            Backup(t, "aitri-aaaa1111", f);
            Backup(t, "aitri-aaaa1111", f);
            Backup(t, "fremd", f);
            Assert.Equal(new[] { "aitri-aaaa1111", "aitri-bbbb2222" }, ResticRepo.Tags(t, Pw, new Progress()));
        }

        [Fact]
        public void Info_CountsOnlyOwnTag()
        {
            var t = Local();
            ResticRepo.Init(t, Pw, new Progress());
            string f = dir.Make(@"q\a.txt", "a");
            Backup(t, "aitri-aaaa1111", f);
            dir.Make(@"q\a.txt", "geändert");
            Backup(t, "aitri-aaaa1111", f);
            Backup(t, "aitri-bbbb2222", f);
            var own = ResticRepo.Info(t, Pw, "aitri-aaaa1111", new Progress());
            Assert.Equal(2, own.Snapshots);
            Assert.NotNull(own.Last);
            Assert.True(Math.Abs((DateTime.Now - own.Last.Value).TotalMinutes) < 5);
            var none = ResticRepo.Info(t, Pw, "aitri-gibtesnicht", new Progress());
            Assert.Equal(0, none.Snapshots);
            Assert.Null(none.Last);
        }

        // ---------- Schlüssel ----------

        [Fact]
        public void AddKey_ThenOpenWithNew_Works_OldStillWorks()
        {
            var t = Local();
            string id = ResticRepo.Init(t, Pw, new Progress());
            string keyId = ResticRepo.AddKey(t, Pw, NewPw, new Progress());
            Assert.False(string.IsNullOrEmpty(keyId));
            Assert.NotEqual(keyId, ResticRepo.CurrentKey(t, Pw, new Progress()));
            Assert.Equal(keyId, ResticRepo.CurrentKey(t, NewPw, new Progress()));
            Assert.Equal(id, ResticRepo.Open(t, NewPw, new Progress()));
            Assert.Equal(id, ResticRepo.Open(t, Pw, new Progress()));
        }

        [Fact]
        public void KeyIds_ListsAllKeys()
        {
            var t = Local();
            ResticRepo.Init(t, Pw, new Progress());
            var before = ResticRepo.KeyIds(t, Pw, new Progress());
            Assert.Single(before);
            string added = ResticRepo.AddKey(t, Pw, NewPw, new Progress());
            var after = ResticRepo.KeyIds(t, Pw, new Progress());
            Assert.Equal(2, after.Count);
            Assert.Contains(added, after);
            Assert.Contains(before[0], after);
        }

        // Die Schlüsseldateien am Ziel sind unverschlüsseltes JSON: Nach Init und AddKey nennen sie nur den neutralen Namen
        static void AssertNeutralKeys(BackupTarget t, int count)
        {
            var files = Directory.GetFiles(Path.Combine(t.Path, "keys"));
            Assert.Equal(count, files.Length);
            foreach (var f in files)
            {
                using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(f)))
                {
                    Assert.Equal(ResticRepo.NeutralName, doc.RootElement.GetProperty("username").GetString());
                    Assert.Equal(ResticRepo.NeutralName, doc.RootElement.GetProperty("hostname").GetString());
                }
                string text = File.ReadAllText(f);
                Assert.DoesNotContain(Environment.UserName, text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(Environment.MachineName, text, StringComparison.OrdinalIgnoreCase);
            }
        }

        [Fact]
        public void Init_LeavesOneNeutralKey_PasswordOpens()
        {
            var t = Local();
            string id = ResticRepo.Init(t, Pw, new Progress(), out string warning);
            Assert.Null(warning);
            AssertNeutralKeys(t, 1);
            Assert.Single(ResticRepo.KeyIds(t, Pw, new Progress()));
            Assert.Equal(id, ResticRepo.Open(t, Pw, new Progress()));
            ResticRepo.AddKey(t, Pw, NewPw, new Progress());
            AssertNeutralKeys(t, 2);
        }

        // Scheitert der Tausch (hier meldet "key add" einen Fehler, nachdem restic den Schlüssel schon angelegt hat), bleibt der
        // init-Schlüssel, das Repository ist mit dem Kennwort nutzbar, und es gibt einen Hinweis
        [Fact]
        public void Init_SwapFails_RepoUsable_Warning()
        {
            ResticRepo.Created = r => r.AfterRun = res =>
            {
                if (res.Args.Count > 1 && res.Args[0] == "key" && res.Args[1] == "add") { res.ExitCode = 1; res.Errors.Add("simuliert"); }
                return res;
            };
            var t = Local();
            string id = ResticRepo.Init(t, Pw, new Progress(), out string warning);
            Assert.NotNull(warning);
            Assert.Contains("simuliert", warning);
            ResticRepo.Created = null;
            Assert.Equal(id, ResticRepo.Open(t, Pw, new Progress()));
            Assert.Equal(2, ResticRepo.KeyIds(t, Pw, new Progress()).Count);
        }

        [Fact]
        public void RemoveKey_OldNoLongerOpens()
        {
            var t = Local();
            ResticRepo.Init(t, Pw, new Progress());
            string oldKey = ResticRepo.CurrentKey(t, Pw, new Progress());
            ResticRepo.AddKey(t, Pw, NewPw, new Progress());
            // der Schlüssel in Benutzung lässt sich nicht entfernen: mit dem neuen Kennwort den alten
            ResticRepo.RemoveKey(t, NewPw, oldKey, new Progress());
            var ex = Assert.Throws<ResticException>(() => ResticRepo.Open(t, Pw, new Progress()));
            Assert.Equal(ResticProblem.WrongPassword, ex.Problem);
            Assert.NotEqual("", ResticRepo.Open(t, NewPw, new Progress()));
        }

        // Die echte Befehlszeile des Kindprozesses: Statt restic läuft ein Skript, das seine Argumente in eine Datei schreibt
        // (Kennwort über die Umgebung, neues Kennwort über die Standardeingabe – beide nie in der Befehlszeile)
        [Fact]
        public void ChildCommandLine_ContainsNoPassword()
        {
            string outFile = Path.Combine(dir.Path, "befehlszeile.txt");
            string script = Path.Combine(dir.Path, "falsches-restic.cmd");
            File.WriteAllText(script, "@echo off\r\necho %*> \"" + outFile + "\"\r\n");
            BackupPaths.ResticOverride = script;
            Restic.For(Local(), "Altgeheim-12345").Run(new[] { "key", "add" }, new Progress(), "Neugeheim-67890\n");
            string line = File.ReadAllText(outFile);
            Assert.Contains("key add", line);
            Assert.Contains("--json", line);
            Assert.DoesNotContain("geheim", line, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void AddKey_NewPasswordNotInCallLog()
        {
            var seen = new List<Restic>();
            var results = new List<ResticResult>();
            ResticRepo.Created = r =>
            {
                seen.Add(r);
                r.AfterRun = res => { lock (results) results.Add(res); return res; };
            };
            var t = Local();
            ResticRepo.Init(t, Pw, new Progress());
            ResticRepo.AddKey(t, Pw, NewPw, new Progress());
            Assert.NotEmpty(seen);
            foreach (var r in seen)
                foreach (string line in r.CallLog)
                {
                    Assert.DoesNotContain("PATH", line);
                    Assert.DoesNotContain("nüu", line);
                }
            foreach (var res in results)
            {
                Assert.DoesNotContain("nüu", string.Join(" ", res.Args));
                Assert.DoesNotContain("nüu", res.StdOut);
                Assert.DoesNotContain(res.Errors, e => e.Contains("nüu"));
            }
        }

        // ---------- Sperren ----------

        // Startet einen langsamen Lauf (Begrenzung) und wartet auf seine Sperre
        string StartBackupHoldingLock(BackupTarget t, out Task<ResticResult> run, out Progress p, int megabytes = 20, string limitKiB = "50")
        {
            string big = Path.Combine(dir.Path, "q", "gross.bin");
            Directory.CreateDirectory(Path.GetDirectoryName(big));
            var buf = new byte[1024 * 1024];
            new Random(11).NextBytes(buf);
            using (var fs = File.Create(big)) for (int i = 0; i < megabytes; i++) fs.Write(buf, 0, buf.Length);
            string locks = Path.Combine(t.Path, "locks");
            var prog = new Progress();
            p = prog;
            running.Add(prog);
            run = Task.Run(() => Restic.For(t, Pw).Run(new[] { "backup", "--files-from-raw", WriteList(big), "--limit-upload", limitKiB }, prog));
            Assert.True(ResticProbeTests.Wait(() => Directory.Exists(locks) && Directory.GetFiles(locks).Length == 1, 30000), "Sperre wurde nicht angelegt");
            return locks;
        }

        // Beendet den Lauf hart (Abbruch: Kill des Prozessbaums); die Sperre bleibt liegen
        static void Kill(Task<ResticResult> run, Progress p, string locks)
        {
            p.Cancel = true;
            Assert.True(run.Wait(30000));
            Assert.Equal(-1, run.Result.ExitCode);
            Assert.Single(Directory.GetFiles(locks));
        }

        static ResticResult Finish(Task<ResticResult> run) { Assert.True(run.Wait(120000)); return run.Result; }

        string KillBackupHoldingLock(BackupTarget t)
        {
            string locks = StartBackupHoldingLock(t, out var run, out var p);
            Kill(run, p, locks);
            return locks;
        }

        [Fact]
        public void Unlock_OwnStaleLockAfterKilledBackup_Removed()
        {
            var t = Local();
            ResticRepo.Init(t, Pw, new Progress());
            string locks = KillBackupHoldingLock(t);

            // restic räumt die Sperre eines beendeten Prozesses unter Windows erst ab, wenn kein Handle mehr auf diesen Prozess
            // offen ist (Process.Kill(true) liest beim Beenden den Prozessbaum; die dabei geöffneten Handles schließt erst die
            // Speicherbereinigung). Im Programm liegt der nächste Lauf weit genug dahinter; hier: aufräumen, dann begrenzt warten.
            Assert.True(ResticProbeTests.Wait(() =>
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                ResticRepo.Unlock(t, Pw, new Progress());
                return Directory.GetFiles(locks).Length == 0;
            }, 30000), "Sperre des beendeten Laufs blieb liegen");

            // und ein folgender Lauf klappt
            string f = dir.Make(@"q\klein.txt", "x");
            Backup(t, "aitri-aaaa1111", f);
        }

        [Fact]
        public void Unlock_NoLocks_NothingHappens()
        {
            var t = Local();
            ResticRepo.Init(t, Pw, new Progress());
            ResticRepo.Unlock(t, Pw, new Progress());
            string f = dir.Make(@"q\klein.txt", "x");
            Backup(t, "aitri-aaaa1111", f);
        }

        [Fact]
        public void Unlock_LiveLock_Kept()
        {
            var t = Local();
            ResticRepo.Init(t, Pw, new Progress());
            // Ein Lauf arbeitet und hält seine Sperre: das gewöhnliche unlock lässt sie liegen, der Lauf endet danach normal
            string locks = StartBackupHoldingLock(t, out var run, out _, 2, "100");
            ResticRepo.Unlock(t, Pw, new Progress());
            Assert.Single(Directory.GetFiles(locks));
            Assert.Equal(0, Finish(run).ExitCode);
            Assert.Empty(Directory.GetFiles(locks));
        }

        // ---------- Bindung ----------

        [Fact]
        public void Binding_WriteRead_RoundTrip()
        {
            ResticRepo.WriteBinding("j1", "z1", new RepoBinding { RepoId = new string('a', 64), Tag = "aitri-j0" });
            var b = ResticRepo.ReadBinding("j1", "z1");
            Assert.NotNull(b);
            Assert.Equal(new string('a', 64), b.RepoId);
            Assert.Equal("aitri-j0", b.Tag);
            // ersetzt, keine Zwischendatei bleibt
            ResticRepo.WriteBinding("j1", "z1", new RepoBinding { RepoId = new string('b', 64), Tag = "aitri-j1" });
            Assert.Equal("aitri-j1", ResticRepo.ReadBinding("j1", "z1").Tag);
            Assert.Empty(Directory.GetFiles(BackupPaths.TargetState("j1", "z1"), "*.tmp"));
            // je Ziel getrennt
            Assert.Null(ResticRepo.ReadBinding("j1", "z2"));
        }

        string BindingPath(string job, string target) { return Path.Combine(BackupPaths.TargetState(job, target), "repo.txt"); }

        [Theory]
        [InlineData("")]
        [InlineData("\n")]
        [InlineData("abc")]
        public void ReadBinding_EmptyOrTruncatedFile_ThrowsDamaged(string content)
        {
            File.WriteAllText(BindingPath("j1", "z1"), content);
            Assert.Throws<BindingDamagedException>(() => ResticRepo.ReadBinding("j1", "z1"));
        }

        [Fact]
        public void ReadBinding_EmptyFile_ThrowsDamaged()
        {
            File.WriteAllText(BindingPath("j1", "z1"), "");
            var ex = Assert.Throws<BindingDamagedException>(() => ResticRepo.ReadBinding("j1", "z1"));
            Assert.Contains("repo.txt", ex.Message);
        }

        [Fact]
        public void ReadBinding_OnlyTagLine_ThrowsDamaged()
        {
            File.WriteAllText(BindingPath("j1", "z1"), "\naitri-j1\n");
            Assert.Throws<BindingDamagedException>(() => ResticRepo.ReadBinding("j1", "z1"));
            File.WriteAllText(BindingPath("j1", "z1"), Id1 + "\n");          // Kennung ohne Marke
            Assert.Throws<BindingDamagedException>(() => ResticRepo.ReadBinding("j1", "z1"));
        }

        [Fact]
        public void ReadBinding_GarbledId_ThrowsDamaged()
        {
            File.WriteAllText(BindingPath("j1", "z1"), "b\naitri-j1\n");
            Assert.Throws<BindingDamagedException>(() => ResticRepo.ReadBinding("j1", "z1"));
            File.WriteAllText(BindingPath("j1", "z1"), new string('g', 64) + "\naitri-j1\n");   // 64 Zeichen, aber kein Hex
            Assert.Throws<BindingDamagedException>(() => ResticRepo.ReadBinding("j1", "z1"));
        }

        [Fact]
        public void WriteBinding_InvalidId_Throws()
        {
            Assert.Throws<ArgumentException>(() => ResticRepo.WriteBinding("j1", "z1", new RepoBinding { RepoId = "b", Tag = "aitri-j1" }));
            Assert.Throws<ArgumentException>(() => ResticRepo.WriteBinding("j1", "z1", new RepoBinding { RepoId = Id1, Tag = "" }));
            Assert.Null(ResticRepo.ReadBinding("j1", "z1"));      // nichts geschrieben
            Assert.Empty(Directory.GetFiles(BackupPaths.TargetState("j1", "z1")));
        }

        [Fact]
        public void ReadBinding_Missing_Null()
        {
            Assert.Null(ResticRepo.ReadBinding("gibt", "es-nicht"));
        }

        [Fact]
        public void DefaultTag_IsAitriPlusJobIdStart()
        {
            Assert.Equal("aitri-0123456789abcdef", ResticRepo.DefaultTag(new BackupJob { Id = "0123456789abcdef0011223344556677" }));
            // kürzere Id (von Hand angelegter Job): ganze Id
            Assert.Equal("aitri-ab12", ResticRepo.DefaultTag(new BackupJob { Id = "ab12" }));
        }

        // Die Bindung liegt im lokalen Stand des Ziels (BackupPaths.TargetState)
        [Fact]
        public void Binding_InTargetStateRepoTxt()
        {
            ResticRepo.WriteBinding("j1", "z1", new RepoBinding { RepoId = Id1, Tag = "aitri-j1" });
            string f = Path.Combine(BackupPaths.DataDir, "stand", "j1", "z1", "repo.txt");
            Assert.True(File.Exists(f));
            Assert.Equal(Id1 + "\n" + "aitri-j1" + "\n", File.ReadAllText(f));
        }

        // Die Stände eines Repositorys aus dem ArchiveManager (Marke "csam-…") lassen sich verbinden: Tags nennt sie mit
        [Fact]
        public void Tags_IncludesArchiveManagerTags()
        {
            var t = Local();
            ResticRepo.Init(t, Pw, new Progress());
            string f = dir.Make(@"q\a.txt", "a");
            Backup(t, "csam-aaaa1111", f);
            Backup(t, "aitri-bbbb2222", f);
            Assert.Equal(new[] { "aitri-bbbb2222", "csam-aaaa1111" }, ResticRepo.Tags(t, Pw, new Progress()));
        }

        // Jeder Aufruf von ResticRepo ist abbrechbar: ein schon abgebrochener Fortschritt beendet den Aufruf sofort
        [Fact]
        public void Open_Cancelled_ThrowsCancelled()
        {
            ResticRepo.Init(Local(), Pw, new Progress());
            var p = new Progress { Cancel = true };
            var ex = Assert.Throws<ResticException>(() => ResticRepo.Open(Local(), Pw, p));
            Assert.Equal(ResticProblem.Cancelled, ex.Problem);
        }
    }
}
