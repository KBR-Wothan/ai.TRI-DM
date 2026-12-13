using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Xunit;

namespace ToxArchiv.Tests
{
    /// <summary>
    /// Lauf in ein verschlüsseltes Ziel (ResticRunner) gegen das echte tools\restic.exe: Stände, Zähler aus dem lokalen Stand,
    /// Bindung an das Repository, Kennwort, Notfallblatt, Abbruch und was am Ziel (nicht) zu lesen ist. Die Daten sind
    /// absichtlich klein – fast jeder Test startet restic mehrmals.
    /// </summary>
    [Collection("BackupPaths")]
    public class EncryptedRunTests : IDisposable
    {
        const string Pw = "geüheim \"$x\" %PATH% 99";
        const string NewPw = "nüu \"$%PATH%\" anders 7";
        const string JobName = "Geheimauftrag";

        readonly TestDir dir = new TestDir();
        readonly string src, zielDir, data;
        readonly List<Restic> calls = new List<Restic>();

        public EncryptedRunTests()
        {
            src = Path.Combine(dir.Path, "quelle", "Docs");
            zielDir = Path.Combine(dir.Path, "ziel");
            data = Path.Combine(dir.Path, "daten");
            Directory.CreateDirectory(src);
            Directory.CreateDirectory(zielDir);
            BackupPaths.DataDirOverride = data;
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
            BackupPaths.ResticOverride = Path.Combine(TestEnv.RepoRoot, "tools", "restic.exe");
            BackupPaths.ResticCacheOverride = Path.Combine(dir.Path, "cache");
            ResticRepo.Created = r => { lock (calls) calls.Add(r); };
        }

        public void Dispose()
        {
            ResticRepo.Created = null;
            ResticRunner.TestBeforeBackup = null;
            ResticRunner.TestBackupArgs = null;
            BackupRunner.TestLister = null;
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            BackupPaths.ResticOverride = null;
            BackupPaths.ResticCacheOverride = null;
            dir.Dispose();
        }

        // ---------- Helfer ----------

        static readonly DateTime M1 = new DateTime(2025, 1, 1, 12, 0, 0), M2 = new DateTime(2025, 2, 1, 12, 0, 0);

        BackupTarget Target(string path = null)
        {
            return new BackupTarget { Name = "Tresor", Kind = TargetKind.Local, Path = path ?? zielDir, Mode = StoreMode.Encrypted, SheetConfirmed = true };
        }

        /// <summary>Auftrag mit einem bestätigten verschlüsselten Ziel und gespeichertem Kennwort (password null: keines),
        /// gespeichert in jobs.json.</summary>
        BackupJob NewJob(BackupTarget target = null, string password = Pw, params string[] sources)
        {
            var j = new BackupJob { Name = JobName, Hash = true };
            foreach (string s in sources.Length == 0 ? new[] { src } : sources) j.AddSource(s);
            j.Targets.Add(target ?? Target());
            if (password != null) JobSecret.Write(j.Id, password);
            JobStore.Save(new List<BackupJob> { j });
            return j;
        }

        static RunReport Run(BackupJob job, bool full = false, bool dry = false, Progress p = null)
        {
            return BackupRunner.Run(job, job.Targets[0], new RunOptions { Full = full, DryRun = dry }, p ?? new Progress());
        }

        static void AssertOk(RunReport r)
        {
            Assert.True(r.Result == RunResult.Ok, "Ergebnis " + r.Result + ": " + string.Join(" | ", r.Errors) + " / " + string.Join(" | ", r.Warnings));
        }

        string Src(string rel, string content, DateTime? mtime = null, string root = null)
        {
            string full = Path.Combine(root ?? src, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, content);
            File.SetLastWriteTime(full, mtime ?? M1);
            return full;
        }

        // Dateien eines Stands als Windows-Pfade ("Stand lesen" = restic ls … --json)
        static HashSet<string> Snapshot(BackupTarget t, string snapshot = "latest", string password = Pw)
        {
            var r = Restic.For(t, password).Run(new[] { "ls", snapshot }, new Progress());
            Assert.True(r.ExitCode == 0, "ls: " + r.ExitCode + " " + string.Join(" | ", r.Errors));
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in r.StdOut.Split('\n'))
            {
                if (line.Trim().Length == 0) continue;
                using (var doc = JsonDocument.Parse(line))
                {
                    var e = doc.RootElement;
                    if (e.TryGetProperty("type", out var ty) && ty.GetString() == "file")
                        set.Add(WinPath(e.GetProperty("path").GetString()));
                }
            }
            return set;
        }

        // "/C/Users/x/a.txt" → "C:\Users\x\a.txt"
        static string WinPath(string p) { return p[1] + ":" + p.Substring(2).Replace('/', '\\'); }

        static int SnapshotCount(BackupJob job)
        {
            return ResticRepo.Info(job.Targets[0], Pw, ResticRepo.DefaultTag(job), new Progress()).Snapshots;
        }

        bool TargetEmpty() { return !Directory.EnumerateFileSystemEntries(zielDir).Any(); }

        List<string> CallLines()
        {
            lock (calls) return calls.SelectMany(c => c.CallLog).ToList();
        }

        StateIndex Last(BackupJob job)
        {
            return BackupRunner.ReadLast(Path.Combine(BackupPaths.TargetState(job.Id, job.Targets[0].Id), BackupRunner.LastFile));
        }

        // ---------- Stände und Zähler ----------

        [Fact]
        public void FirstRun_CreatesRepo_OneSnapshotWithAllSources()
        {
            string bilder = Path.Combine(dir.Path, "quelle", "Bilder");
            string a = Src("a.txt", "a"), b = Src(@"sub\b.txt", "b"), c = Src("c.jpg", "c", root: bilder);
            var job = NewJob(null, Pw, src, bilder);
            var r = Run(job);
            AssertOk(r);
            Assert.Equal(3, r.New);
            Assert.False(string.IsNullOrEmpty(r.Snapshot));
            Assert.Equal(1, r.Snapshots);
            // eben angelegt: die Anzahl steht ohne Nachfrage fest; die Dateiliste ist wieder weg
            Assert.DoesNotContain(CallLines(), l => l.StartsWith("snapshots"));
            Assert.False(File.Exists(Path.Combine(BackupPaths.TargetStatePath(job.Id, job.Targets[0].Id), "liste.bin")));
            Assert.True(r.Bytes > 0);
            Assert.Equal(new[] { a, b, c }.OrderBy(x => x), Snapshot(job.Targets[0]).OrderBy(x => x));
            var bind = ResticRepo.ReadBinding(job.Id, job.Targets[0].Id);
            Assert.NotNull(bind);
            Assert.Equal(ResticRepo.DefaultTag(job), bind.Tag);
            var info = ResticRunner.LastInfo(job.Id, job.Targets[0].Id);
            Assert.Equal(1, info.Snapshots);
            Assert.NotNull(info.Last);
            Assert.True(File.Exists(Path.Combine(zielDir, "config")));
            Assert.Equal(3, Last(job).Files.Count);
        }

        [Fact]
        public void SecondRun_ChangesAndDeletes_CountsAndSnapshot()
        {
            string a = Src("a.txt", "a"), b = Src("b.txt", "b"), c = Src("c.txt", "c");
            var job = NewJob();
            var r1 = Run(job);
            AssertOk(r1);
            Src("a.txt", "a, jetzt länger", M2);
            File.Delete(c);
            string d = Src("d.txt", "d");
            var r2 = Run(job);
            AssertOk(r2);
            Assert.Equal(1, r2.New);
            Assert.Equal(1, r2.Changed);
            Assert.Equal(1, r2.Deleted);
            Assert.Equal(2, r2.Snapshots);
            Assert.NotEqual(r1.Snapshot, r2.Snapshot);
            var s2 = Snapshot(job.Targets[0], r2.Snapshot);
            Assert.Equal(new[] { a, b, d }.OrderBy(x => x), s2.OrderBy(x => x));
            Assert.Contains(c, Snapshot(job.Targets[0], r1.Snapshot));
            // regulärer Lauf ohne --force: restic findet den vorigen Stand derselben Marke als Grundlage
            Assert.DoesNotContain(CallLines(), l => l.StartsWith("backup") && l.Contains("--force"));
        }

        [Fact]
        public void SameFilesAsTimeTravel()
        {
            Src("a.txt", "a");
            Src("b.tmp", "tmp");
            Src("Thumbs.db", "müll");
            Src(@"cache\x.txt", "x");
            Src(@"sub\c.txt", "c");
            var job = NewJob();
            job.Excludes.AddRange(new[] { "*.tmp", "cache/" });
            job.ExcludeJunk = true;
            string tt = Path.Combine(dir.Path, "zeitreise");
            Directory.CreateDirectory(tt);
            var tTarget = new BackupTarget { Name = "Zeitreise", Path = tt };
            job.Targets.Add(tTarget);
            Assert.NotEqual(RunResult.Failed, BackupRunner.Run(job, tTarget, new RunOptions(), new Progress()).Result);
            AssertOk(Run(job));

            string akt = Path.Combine(tt, "aktuell");
            var inTt = Directory.EnumerateFiles(akt, "*", SearchOption.AllDirectories)
                .Select(f => f.Substring(akt.Length + 1).Replace('\\', '/')).OrderBy(x => x, StringComparer.Ordinal).ToList();
            var inSnap = Snapshot(job.Targets[0]).Select(f => "Docs/" + f.Substring(src.Length + 1).Replace('\\', '/'))
                .OrderBy(x => x, StringComparer.Ordinal).ToList();
            Assert.Equal(new[] { "Docs/a.txt", "Docs/sub/c.txt" }, inTt);
            Assert.Equal(inTt, inSnap);
        }

        [Fact]
        public void OnlineFiles_SkippedLikeOtherModes()
        {
            string a = Src("a.txt", "a");
            Src("cloud.docx", "nur online");
            var job = NewJob();
            BackupRunner.TestLister = d =>
            {
                int e;
                var l = Native.List(d, out e);
                if (l != null) foreach (var f in l) if (f.Name == "cloud.docx") f.Attr |= 0x400000;
                return l;
            };
            // Anders als bei Zeitreise und Spiegel fehlt ein Platzhalter im neuen Stand: Warnung mit Anzahl
            string warn = L.F("{0} Dateien sind nur online vorhanden und fehlen in diesem Stand. Ältere Stände enthalten sie weiter, soweit sie früher gesichert wurden.", 1);
            var r1 = Run(job);
            Assert.Equal(RunResult.Warnings, r1.Result);
            Assert.Equal(new[] { warn }, r1.Warnings.ToArray());
            Assert.Equal(1, r1.New);
            Assert.Equal(1, r1.Online);
            Assert.Equal(new[] { a }, Snapshot(job.Targets[0]).ToArray());
            var r2 = Run(job);
            Assert.Equal(new[] { warn }, r2.Warnings.ToArray());
            Assert.Equal(0, r2.New);
            Assert.Equal(1, r2.Online);
            Assert.Equal(0, r2.Deleted);
            // wieder lokal: neu, ohne Warnung
            BackupRunner.TestLister = null;
            var r3 = Run(job);
            AssertOk(r3);
            Assert.Equal(1, r3.New);
        }

        [Fact]
        public void TwoSourcesSameFolderName_BothInSnapshot()
        {
            string s1 = Path.Combine(dir.Path, "a", "Docs"), s2 = Path.Combine(dir.Path, "b", "Docs");
            string f1 = Src("x.txt", "eins", root: s1), f2 = Src("x.txt", "zwei", root: s2), f3 = Src(@"u\y.txt", "drei", root: s2);
            var job = NewJob(null, Pw, s1, s2);
            Assert.Equal(new[] { "Docs", "Docs (2)" }, job.Sources.Select(s => s.Name).ToArray());
            var r = Run(job);
            AssertOk(r);
            Assert.Equal(3, r.New);
            Assert.Equal(new[] { f1, f2, f3 }.OrderBy(x => x), Snapshot(job.Targets[0]).OrderBy(x => x));
            var r2 = Run(job);
            AssertOk(r2);
            Assert.Equal(0, r2.New + r2.Changed + r2.Deleted);
        }

        [Fact]
        public void OddNames_AllInSnapshot()
        {
            var files = new List<string>
            {
                Src("ä ö.txt", "1"),
                Src("[x] y.txt", "2"),
                Src("ende .txt", "3"),
                Src("＊？.txt", "4"),
            };
            // Pfad über 260 Zeichen
            string deep = src;
            while (deep.Length < 300) deep = Path.Combine(deep, new string('t', 40));
            Directory.CreateDirectory(@"\\?\" + deep);
            string longFile = Path.Combine(deep, "lang.txt");
            File.WriteAllText(@"\\?\" + longFile, "5");
            Assert.True(longFile.Length > 300);
            files.Add(longFile);
            // Name mit Punkt am Ende: restic 0.20.0 kann ihn unter Windows nicht lesen (siehe Abweichungen im Plan) – die
            // Datei wird mit Namen als Warnung gemeldet, alles andere landet im Stand
            string dot = Path.Combine(src, "ende.");
            File.WriteAllText(@"\\?\" + dot, "6");

            var job = NewJob();
            var r = Run(job);
            Assert.True(r.Result == RunResult.Warnings, "Ergebnis " + r.Result + ": " + string.Join(" | ", r.Errors));
            Assert.Equal(6, r.New);
            var snap = Snapshot(job.Targets[0]);
            foreach (var f in files) Assert.Contains(f, snap);
            Assert.Contains(r.Warnings, w => w.Contains("Docs/ende."));
            Assert.False(Last(job).Files.ContainsKey("Docs/ende."));
            Assert.True(Last(job).Files.ContainsKey("Docs/＊？.txt"));
        }

        [Fact]
        public void EmptySource_NoSnapshot_Warning_NoException()
        {
            var job = NewJob();
            var r = Run(job);
            Assert.True(r.Result == RunResult.Warnings, "Ergebnis " + r.Result + ": " + string.Join(" | ", r.Errors));
            Assert.Empty(r.Errors);
            Assert.Contains(r.Warnings, w => w.Contains(L.T("Keine Dateien zu sichern – es wurde kein Stand angelegt.")));
            Assert.Equal(0, SnapshotCount(job));
            Assert.DoesNotContain(CallLines(), l => l.StartsWith("backup"));

            // alles ausgeschlossen: ebenso
            Src("x.tmp", "x");
            job.Excludes.Add("*.tmp");
            var r2 = Run(job);
            Assert.Equal(RunResult.Warnings, r2.Result);
            Assert.Equal(1, r2.Skipped);
            Assert.Equal(0, SnapshotCount(job));
        }

        [Fact]
        public void ListedFileVanishes_Warning_SnapshotCreated()
        {
            string a = Src("a.txt", "a"), b = Src("b.txt", "b");
            var job = NewJob();
            ResticRunner.TestBeforeBackup = () => File.Delete(b);
            var r = Run(job);
            Assert.True(r.Result == RunResult.Warnings, "Ergebnis " + r.Result + ": " + string.Join(" | ", r.Errors));
            Assert.Contains(r.Warnings, w => w.Contains("Docs/b.txt"));
            Assert.False(string.IsNullOrEmpty(r.Snapshot));
            Assert.Equal(new[] { a }, Snapshot(job.Targets[0]).ToArray());
            Assert.Equal(new[] { "Docs/a.txt" }, Last(job).Files.Keys.ToArray());
        }

        [Fact]
        public void WholeSourceMissing_Failed_NoSnapshot_NothingAtTarget()
        {
            Src("a.txt", "a");
            string gone = Path.Combine(dir.Path, "quelle", "Weg");
            var job = NewJob(null, Pw, src, gone);
            var r = Run(job);
            Assert.Equal(RunResult.Failed, r.Result);
            Assert.Contains(r.Errors, e => e.Contains(gone));
            Assert.True(TargetEmpty());
            Assert.Null(Last(job));
            Assert.Empty(CallLines());
        }

        [Fact]
        public void UnreadableSubfolder_Warning_SnapshotCreated()
        {
            string a = Src("a.txt", "a");
            Src(@"sub\x.txt", "x");
            var job = NewJob();
            // Unterordner wirklich nicht lesbar: Auflisten für den eigenen Benutzer verweigert
            var di = new DirectoryInfo(Path.Combine(src, "sub"));
            var me = System.Security.Principal.WindowsIdentity.GetCurrent().User;
            var deny = new System.Security.AccessControl.FileSystemAccessRule(me,
                System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
            var acl = di.GetAccessControl();
            acl.AddAccessRule(deny);
            di.SetAccessControl(acl);
            RunReport r;
            try { r = Run(job); }
            finally
            {
                acl = di.GetAccessControl();
                acl.RemoveAccessRule(deny);
                di.SetAccessControl(acl);
            }
            Assert.True(r.Result == RunResult.Warnings, "Ergebnis " + r.Result + ": " + string.Join(" | ", r.Errors));
            Assert.Contains(r.Warnings, w => w.Contains(di.FullName));
            Assert.False(string.IsNullOrEmpty(r.Snapshot));
            Assert.Equal(new[] { a }, Snapshot(job.Targets[0]).ToArray());
        }

        // ---------- Probelauf ----------

        [Fact]
        public void DryRun_FirstTime_PlansEverything_TargetStaysEmpty()
        {
            Src("a.txt", "a");
            Src(@"sub\b.txt", "b");
            var job = NewJob();
            var r = Run(job, dry: true);
            AssertOk(r);
            Assert.Equal(2, r.New);
            Assert.Equal(new[] { "+ Docs/a.txt", "+ Docs/sub/b.txt" }, r.Planned.OrderBy(x => x, StringComparer.Ordinal).ToArray());
            Assert.True(TargetEmpty());
            Assert.Null(Last(job));
            Assert.Null(ResticRepo.ReadBinding(job.Id, job.Targets[0].Id));
            Assert.DoesNotContain(CallLines(), l => l.StartsWith("init") || l.StartsWith("backup"));
        }

        [Fact]
        public void DryRun_AfterRun_PlansOnlyChanges_NoNewSnapshot()
        {
            Src("a.txt", "a");
            Src("b.txt", "b");
            var job = NewJob();
            AssertOk(Run(job));
            Src("a.txt", "a, jetzt länger", M2);
            var before = Last(job).Files["Docs/a.txt"].WriteTime;
            var r = Run(job, dry: true);
            AssertOk(r);
            Assert.Equal(new[] { "* Docs/a.txt" }, r.Planned.ToArray());
            Assert.Equal(1, SnapshotCount(job));
            Assert.Equal(before, Last(job).Files["Docs/a.txt"].WriteTime);
        }

        // ---------- Notfallblatt, Kennwort, Bindung ----------

        [Fact]
        public void Unconfirmed_SheetMissing_NothingTouched()
        {
            Src("a.txt", "a");
            var t = Target();
            t.SheetConfirmed = false;
            var job = NewJob(t);
            var r = Run(job);
            Assert.Equal(RunResult.SheetMissing, r.Result);
            Assert.Single(r.Errors);
            Assert.True(TargetEmpty());
            Assert.Empty(CallLines());
            Assert.Null(Last(job));
        }

        [Fact]
        public void NoPassword_PasswordMissing()
        {
            Src("a.txt", "a");
            var job = NewJob(null, null);
            var r = Run(job);
            Assert.Equal(RunResult.PasswordMissing, r.Result);
            Assert.True(TargetEmpty());
            Assert.Empty(CallLines());
        }

        [Fact]
        public void WrongPassword_PasswordMissing()
        {
            Src("a.txt", "a");
            var job = NewJob();
            AssertOk(Run(job));
            JobSecret.Write(job.Id, NewPw);
            Src("b.txt", "b");
            var r = Run(job);
            Assert.Equal(RunResult.PasswordMissing, r.Result);
            Assert.Equal(1, SnapshotCount(job));
            Assert.False(Last(job).Files.ContainsKey("Docs/b.txt"));
        }

        [Fact]
        public void RepoGone_RepoMismatch_NotRecreated()
        {
            Src("a.txt", "a");
            var job = NewJob();
            AssertOk(Run(job));
            foreach (var e in Directory.EnumerateDirectories(zielDir)) Directory.Delete(e, true);
            foreach (var e in Directory.EnumerateFiles(zielDir)) File.Delete(e);
            var r = Run(job);
            Assert.Equal(RunResult.RepoMismatch, r.Result);
            Assert.True(TargetEmpty());
        }

        [Fact]
        public void OtherRepoAtPlace_RepoMismatch()
        {
            Src("a.txt", "a");
            var job = NewJob();
            AssertOk(Run(job));
            foreach (var e in Directory.EnumerateDirectories(zielDir)) Directory.Delete(e, true);
            foreach (var e in Directory.EnumerateFiles(zielDir)) File.Delete(e);
            Assert.Equal(0, Restic.For(job.Targets[0], Pw).Run(new[] { "init" }, new Progress()).ExitCode);
            var r = Run(job);
            Assert.Equal(RunResult.RepoMismatch, r.Result);
            Assert.Equal(0, SnapshotCount(job));
        }

        [Fact]
        public void ForeignFolder_Failed()
        {
            Src("a.txt", "a");
            File.WriteAllText(Path.Combine(zielDir, "fremd.txt"), "fremd");
            var job = NewJob();
            var r = Run(job);
            Assert.Equal(RunResult.Failed, r.Result);
            Assert.Contains(r.Errors, e => e.Contains(L.T("Der Zielordner ist nicht leer und enthält keine verschlüsselte Sicherung. Bitte einen leeren Ordner wählen.")));
            Assert.Equal(new[] { "fremd.txt" }, Directory.EnumerateFileSystemEntries(zielDir).Select(Path.GetFileName).ToArray());
            Assert.Null(ResticRepo.ReadBinding(job.Id, job.Targets[0].Id));
        }

        [Fact]
        public void DamagedBinding_RepoMismatch_NothingCreated()
        {
            Src("a.txt", "a");
            var job = NewJob();
            File.WriteAllText(Path.Combine(BackupPaths.TargetState(job.Id, job.Targets[0].Id), "repo.txt"), "kaputt");
            var r = Run(job);
            Assert.Equal(RunResult.RepoMismatch, r.Result);
            Assert.True(TargetEmpty());
        }

        [Fact]
        public void FirstRunAbortedAfterInit_NextRunContinues()
        {
            Src("a.txt", "a");
            var job = NewJob();
            string id = ResticRepo.Init(job.Targets[0], Pw, new Progress());   // Lauf brach nach dem Anlegen ab, keine Bindung
            var r = Run(job);
            AssertOk(r);
            Assert.Equal(id, ResticRepo.ReadBinding(job.Id, job.Targets[0].Id).RepoId);
            Assert.Equal(1, SnapshotCount(job));
        }

        // ---------- Abbruch, Abgleich ----------

        [Fact]
        public void Cancel_ThenRunAgain_Completes()
        {
            string a = Src("a.txt", "a"), b = Src("b.txt", "b");
            var job = NewJob();
            var p = new Progress();
            ResticRunner.TestBeforeBackup = () => p.Cancel = true;
            var r1 = Run(job, p: p);
            Assert.True(r1.Cancelled, "Ergebnis " + r1.Result + ": " + string.Join(" | ", r1.Errors));
            Assert.Null(Last(job));
            Assert.False(File.Exists(Path.Combine(BackupPaths.TargetStatePath(job.Id, job.Targets[0].Id), "liste.bin")));
            ResticRunner.TestBeforeBackup = null;
            var r2 = Run(job);
            AssertOk(r2);
            Assert.Equal(2, r2.New);
            Assert.Equal(new[] { a, b }.OrderBy(x => x), Snapshot(job.Targets[0]).OrderBy(x => x));
        }

        // Abbruch, während restic wirklich sichert (Übertragung gebremst): Der nächste Lauf räumt die Sperre des beendeten
        // Prozesses ab und sichert vollständig
        [Fact]
        public void Cancel_MidBackup_ThenRunAgain_Completes()
        {
            string big = Path.Combine(src, "gross.bin");
            var buf = new byte[1024 * 1024];
            new Random(5).NextBytes(buf);
            using (var f = File.Create(big)) for (int i = 0; i < 2; i++) f.Write(buf, 0, buf.Length);
            string a = Src("a.txt", "a");
            var job = NewJob();
            AssertOk(Run(job));          // Repository anlegen
            File.AppendAllText(a, " und mehr");
            new Random(6).NextBytes(buf);
            using (var f = File.Create(big)) for (int i = 0; i < 2; i++) f.Write(buf, 0, buf.Length);

            string locks = Path.Combine(zielDir, "locks");
            var p = new Progress();
            ResticRunner.TestBackupArgs = new[] { "--limit-upload", "50" };
            ResticRunner.TestBeforeBackup = () => System.Threading.Tasks.Task.Run(() =>
            {
                ResticProbeTests.Wait(() => Directory.Exists(locks) && Directory.GetFiles(locks).Length > 0, 30000);
                p.Cancel = true;
            });
            var r1 = Run(job, p: p);
            Assert.True(r1.Cancelled, "Ergebnis " + r1.Result + ": " + string.Join(" | ", r1.Errors));
            Assert.False(File.Exists(Path.Combine(BackupPaths.TargetStatePath(job.Id, job.Targets[0].Id), "liste.bin")));

            ResticRunner.TestBackupArgs = null;
            ResticRunner.TestBeforeBackup = null;
            var r2 = Run(job);
            AssertOk(r2);
            Assert.Equal(2, r2.Changed);
            Assert.Equal(2, r2.Snapshots);
            Assert.Empty(Directory.GetFiles(locks));
        }

        // Ein anderer restic hält eine exklusive Sperre (check --read-data, gebremst): Fehler mit verständlichem Text
        [Fact]
        public void LiveLock_Exit11_FailedWithInUseText()
        {
            string big = Path.Combine(src, "gross.bin");
            var buf = new byte[1024 * 1024];
            new Random(7).NextBytes(buf);
            using (var f = File.Create(big)) for (int i = 0; i < 2; i++) f.Write(buf, 0, buf.Length);
            var job = NewJob();
            AssertOk(Run(job));
            Src("b.txt", "b");

            string locks = Path.Combine(zielDir, "locks");
            var other = new Progress();
            var check = System.Threading.Tasks.Task.Run(() =>
                Restic.For(job.Targets[0], Pw).Run(new[] { "check", "--read-data", "--limit-download", "50" }, other));
            try
            {
                Assert.True(ResticProbeTests.Wait(() => Directory.Exists(locks) && Directory.GetFiles(locks).Length == 1, 30000), "Sperre wurde nicht angelegt");
                var r = Run(job);
                Assert.Equal(RunResult.Failed, r.Result);
                Assert.True(r.Errors.Contains(L.T("Die Sicherung am Ziel wird gerade von einem anderen Programm oder Rechner benutzt. Bitte später erneut versuchen.")),
                    string.Join(" | ", r.Errors));
                Assert.False(Last(job).Files.ContainsKey("Docs/b.txt"));
            }
            finally
            {
                other.Cancel = true;
                check.Wait(30000);
            }
            Assert.Equal(-1, check.Result.ExitCode);
            // Die Sperre des beendeten check räumt unlock ab, sobald Windows den Prozess ganz entfernt hat (kann einen Moment
            // dauern); danach läuft die Sicherung wieder
            Assert.True(ResticProbeTests.Wait(() =>
            {
                ResticRepo.Unlock(job.Targets[0], Pw, new Progress());
                return Directory.GetFiles(locks).Length == 0;
            }, 20000), "Sperre des beendeten check blieb");
            AssertOk(Run(job));
        }

        // ---------- Anzahl der Stände ----------

        [Fact]
        public void SecondRun_CountsLocally_NoSnapshotsCall()
        {
            Src("a.txt", "a");
            var job = NewJob();
            AssertOk(Run(job));
            lock (calls) calls.Clear();
            Src("b.txt", "b");
            var r = Run(job);
            AssertOk(r);
            Assert.Equal(2, r.Snapshots);
            Assert.DoesNotContain(CallLines(), l => l.StartsWith("snapshots"));
            Assert.Equal(2, ResticRunner.LastInfo(job.Id, job.Targets[0].Id).Snapshots);
        }

        [Fact]
        public void ExistingRepoWithoutLocalCount_AsksOnce()
        {
            Src("a.txt", "a");
            var job = NewJob();
            AssertOk(Run(job));
            File.Delete(Path.Combine(BackupPaths.TargetStatePath(job.Id, job.Targets[0].Id), "staende.txt"));
            lock (calls) calls.Clear();
            Src("b.txt", "b");
            var r2 = Run(job);
            AssertOk(r2);
            Assert.Equal(2, r2.Snapshots);
            Assert.Single(CallLines(), l => l.StartsWith("snapshots"));
            lock (calls) calls.Clear();
            Src("c.txt", "c");
            var r3 = Run(job);
            AssertOk(r3);
            Assert.Equal(3, r3.Snapshots);
            Assert.DoesNotContain(CallLines(), l => l.StartsWith("snapshots"));
        }

        // ---------- Rückgabewert 3 ohne Zuordnung ----------

        [Fact]
        public void Exit3_UnmappedPath_LastStateNotUpdated()
        {
            Src("a.txt", "a");
            var job = NewJob();
            AssertOk(Run(job));
            long before = Last(job).Files["Docs/a.txt"].WriteTime;
            Src("a.txt", "a, jetzt länger", M2);
            ResticRepo.Created = r =>
            {
                lock (calls) calls.Add(r);
                r.AfterRun = res =>
                {
                    if (res.Args.Count > 0 && res.Args[0] == "backup" && res.ExitCode == 0)
                    {
                        res.ExitCode = 3;
                        res.FailedPaths.Add(@"Z:\gibt\es\nicht.txt");
                    }
                    return res;
                };
            };
            var r2 = Run(job);
            Assert.Equal(RunResult.Warnings, r2.Result);
            Assert.Contains(L.T("Einige Dateien konnten nicht gelesen werden; welche, ließ sich nicht zuordnen. Der nächste Lauf versucht es erneut."), r2.Warnings);
            Assert.Equal(before, Last(job).Files["Docs/a.txt"].WriteTime);
            // der nächste Lauf meldet die Änderung erneut
            ResticRepo.Created = r => { lock (calls) calls.Add(r); };
            var r3 = Run(job);
            AssertOk(r3);
            Assert.Equal(1, r3.Changed);
        }

        [Fact]
        public void Full_ForcesReread()
        {
            Src("a.txt", "a");
            var job = NewJob();
            AssertOk(Run(job));
            Assert.DoesNotContain(CallLines(), l => l.Contains("--force"));
            var r = Run(job, full: true);
            AssertOk(r);
            Assert.Contains(CallLines(), l => l.StartsWith("backup") && l.Contains("--force"));
            Assert.Equal(2, SnapshotCount(job));
        }

        // ---------- Nichts Lesbares, kein Kennwort ----------

        [Fact]
        public void NoClearText_AtTarget()
        {
            Src("vertraulich.txt", "Inhalt im Klartext ABCDEFG");
            Src(@"Unterordner\bericht.docx", "noch mehr Klartext");
            var job = NewJob();
            AssertOk(Run(job));
            var needles = new List<string> { JobName, src, src.Replace('\\', '/'), "vertraulich", "bericht.docx", "Unterordner", "ABCDEFG", "Klartext" };
            // auch Windows-Benutzer und Rechnername nicht (restic schreibt sie sonst in die Schlüsseldatei)
            foreach (string s in new[] { Environment.UserName, Environment.MachineName })
                if (s.Length >= 3) needles.Add(s);
            int n = 0;
            foreach (var f in Directory.EnumerateFiles(zielDir, "*", SearchOption.AllDirectories))
            {
                n++;
                string rel = f.Substring(zielDir.Length);
                foreach (var s in needles) Assert.DoesNotContain(s, rel, StringComparison.OrdinalIgnoreCase);
                string content = Encoding.UTF8.GetString(File.ReadAllBytes(f)) + Encoding.Unicode.GetString(File.ReadAllBytes(f));
                foreach (var s in needles) Assert.DoesNotContain(s, content, StringComparison.OrdinalIgnoreCase);
            }
            Assert.True(n > 0);
        }

        [Fact]
        public void NoPassword_Anywhere()
        {
            Src("a.txt", "a");
            var job = NewJob();
            var r = Run(job);
            AssertOk(r);
            string log = BackupLog.WriteLocal(r);
            RunHistory.Append(job.Id, job.Targets[0].Id, RunKind.Regular, r, log);
            Assert.NotEmpty(CallLines());
            foreach (var l in CallLines()) Assert.DoesNotContain("geüheim", l);
            var files = new List<string> { Path.Combine(data, "jobs.json"), log };
            files.AddRange(Directory.EnumerateFiles(BackupPaths.TargetState(job.Id, job.Targets[0].Id), "*", SearchOption.AllDirectories));
            Assert.Contains(files, f => f.EndsWith("verlauf.tsv"));
            foreach (var f in files)
            {
                string text = Encoding.UTF8.GetString(File.ReadAllBytes(f));
                Assert.DoesNotContain("geüheim", text);
                Assert.DoesNotContain(Pw, text);
            }
            Assert.DoesNotContain("geüheim", BackupLog.Format(r));
        }

        // ---------- Cloud und Schlüsselwechsel ----------

        [Fact]
        public void Cloud_ViaLocalTypeRemote_RunWorks()
        {
            string a = Src("a.txt", "a");
            var t = TestRemote.Create(dir.Path, "ziel");
            t.Mode = StoreMode.Encrypted;
            t.SheetConfirmed = true;
            var job = NewJob(t);
            var r = Run(job);
            AssertOk(r);
            Assert.Equal(1, r.Snapshots);
            Assert.True(File.Exists(Path.Combine(zielDir, "config")));
            Assert.Equal(new[] { a }, Snapshot(t).ToArray());
            Src("b.txt", "b");
            var r2 = Run(job);
            AssertOk(r2);
            Assert.Equal(1, r2.New);
            Assert.Equal(2, r2.Snapshots);
        }

        [Fact]
        public void OldKeyId_RemovedOnNextRun_ClearedInStoredJob()
        {
            Src("a.txt", "a");
            var job = NewJob();
            AssertOk(Run(job));
            var t = job.Targets[0];
            string oldKey = ResticRepo.CurrentKey(t, Pw, new Progress());
            ResticRepo.AddKey(t, Pw, NewPw, new Progress());
            JobSecret.Write(job.Id, NewPw);
            t.OldKeyId = oldKey;
            var other = new BackupJob { Name = "Anderer" };
            JobStore.Save(new List<BackupJob> { job, other });
            // gespeichert ändert sich etwas, das der Lauf nicht kennt: Er muss laden, ändern, speichern – nie sein Objekt schreiben
            var stored = JobStore.Load();
            stored[0].Name = "Umbenannt";
            stored[1].Excludes.Add("*.bak");
            JobStore.Save(stored);

            var r = Run(job);
            AssertOk(r);
            var after = JobStore.Load();
            Assert.Equal("", after[0].Targets.Single().OldKeyId);
            Assert.Equal("Umbenannt", after[0].Name);
            Assert.Equal(new[] { "*.bak" }, after[1].Excludes.ToArray());
            Assert.Equal("", t.OldKeyId);
            Assert.Equal(12, Restic.For(t, Pw).Run(new[] { "cat", "config" }, new Progress()).ExitCode);
            Assert.Equal(0, Restic.For(t, NewPw).Run(new[] { "cat", "config" }, new Progress()).ExitCode);
        }

        // Ein abgebrochener Lauf hinterließ eine Sperre; "key remove" braucht eine exklusive Sperre. Der nächste Lauf räumt die
        // Sperre vor dem Entfernen ab: Der alte Schlüssel ist danach weg, ohne Warnung.
        [Fact]
        public void OldKeyId_AfterStaleLock_RemovedInSameRun()
        {
            Src("a.txt", "a");
            var job = NewJob();
            AssertOk(Run(job));
            var t = job.Targets[0];
            PasswordChangeTests.LeaveStaleLock(t, Pw);
            string oldKey = ResticRepo.CurrentKey(t, Pw, new Progress());
            ResticRepo.AddKey(t, Pw, NewPw, new Progress());
            JobSecret.Write(job.Id, NewPw);
            t.OldKeyId = oldKey;
            JobStore.Save(new List<BackupJob> { job });

            Src("b.txt", "b");
            var r = Run(job);
            AssertOk(r);
            Assert.Empty(r.Warnings);
            Assert.Equal("", JobStore.Load().Single().Targets.Single().OldKeyId);
            Assert.Equal(12, Restic.For(t, Pw).Run(new[] { "cat", "config" }, new Progress()).ExitCode);
        }

        // Repository ohne gemerkte Bindung (verloren), Stände unter einer übernommenen Marke: Der Lauf setzt diese Marke fort
        [Fact]
        public void UnboundRepo_OneForeignTag_ContinuesThatTag()
        {
            string a = Src("a.txt", "a");
            var job = NewJob();
            var t = job.Targets[0];
            ResticRepo.Init(t, Pw, new Progress());
            string list = Path.Combine(dir.Path, "liste.bin");
            File.WriteAllBytes(list, new UTF8Encoding(false).GetBytes(a + "\0"));
            Assert.Equal(0, Restic.For(t, Pw).Run(new[] { "backup", "--files-from-raw", list, "--tag", "csam-uebernommen" }, new Progress()).ExitCode);

            var r = Run(job);
            AssertOk(r);
            Assert.Equal("csam-uebernommen", ResticRepo.ReadBinding(job.Id, t.Id).Tag);
            Assert.Equal(2, ResticRepo.Info(t, Pw, "csam-uebernommen", new Progress()).Snapshots);
            Assert.Equal(0, SnapshotCount(job));
        }

        // Mehrere Marken und keine Bindung: nicht raten, sondern RepoMismatch mit Hinweis aufs neue Verbinden; keine Zähler
        [Fact]
        public void UnboundRepo_SeveralTags_RepoMismatch_NoCounters()
        {
            string a = Src("a.txt", "a");
            var job = NewJob();
            var t = job.Targets[0];
            ResticRepo.Init(t, Pw, new Progress());
            string list = Path.Combine(dir.Path, "liste.bin");
            File.WriteAllBytes(list, new UTF8Encoding(false).GetBytes(a + "\0"));
            foreach (string tag in new[] { "csam-eins", "csam-zwei" })
                Assert.Equal(0, Restic.For(t, Pw).Run(new[] { "backup", "--files-from-raw", list, "--tag", tag }, new Progress()).ExitCode);

            var r = Run(job);
            Assert.Equal(RunResult.RepoMismatch, r.Result);
            Assert.Contains(r.Errors, e => e.Contains("neu verbinden"));
            Assert.Equal(0, r.New);
            Assert.Null(ResticRepo.ReadBinding(job.Id, t.Id));
        }

        [Fact]
        public void OldKeyId_AlreadyGone_ClearedWithoutWarning()
        {
            Src("a.txt", "a");
            var job = NewJob();
            AssertOk(Run(job));
            job.Targets[0].OldKeyId = new string('a', 64);     // kein solcher Schlüssel im Repository
            JobStore.Save(new List<BackupJob> { job });
            Src("b.txt", "b");
            var r = Run(job);
            AssertOk(r);
            Assert.Equal("", JobStore.Load().Single().Targets.Single().OldKeyId);
        }

        // ---------- Probelauf: weitere Fälle ----------

        [Fact]
        public void DryRun_WholeSourceMissing_Failed_NothingTouched()
        {
            Src("a.txt", "a");
            string gone = Path.Combine(dir.Path, "quelle", "Weg");
            var job = NewJob(null, Pw, src, gone);
            var r = Run(job, dry: true);
            Assert.Equal(RunResult.Failed, r.Result);
            Assert.Contains(r.Errors, e => e.Contains(gone));
            Assert.True(TargetEmpty());
            Assert.Null(Last(job));
            Assert.Null(ResticRepo.ReadBinding(job.Id, job.Targets[0].Id));
            Assert.Empty(CallLines());
        }

        [Fact]
        public void DryRun_ExistingUnboundRepo_WritesNoBinding()
        {
            Src("a.txt", "a");
            var job = NewJob();
            ResticRepo.Init(job.Targets[0], Pw, new Progress());
            var r = Run(job, dry: true);
            AssertOk(r);
            Assert.Equal(new[] { "+ Docs/a.txt" }, r.Planned.ToArray());
            Assert.Null(ResticRepo.ReadBinding(job.Id, job.Targets[0].Id));
            Assert.Null(Last(job));
            Assert.Null(ResticRunner.LastInfo(job.Id, job.Targets[0].Id));
            Assert.Equal(0, SnapshotCount(job));
        }
    }
}
