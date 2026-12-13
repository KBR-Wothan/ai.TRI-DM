using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace ToxArchiv.Tests
{
    /// <summary>
    /// Zeitreise-Lauf auf ein Ziel in Cloud-Adressform: alias-Remote "test:ziel" auf einen lokalen Ordner (Art Dropbox,
    /// rclone mit der Konfiguration des Benutzers). Einen lokalen Pfad des Ziels kennt der Lauf nicht – jeder Zugriff
    /// aufs Ziel muss über rclone gehen.
    /// </summary>
    [Collection("BackupPaths")]
    public class RemoteRunTests : IDisposable
    {
        readonly TestDir dir = new TestDir();
        readonly string src, zielDir, data;
        readonly BackupTarget target;

        public RemoteRunTests()
        {
            src = Path.Combine(dir.Path, "quelle", "Docs");
            zielDir = Path.Combine(dir.Path, "ziel");
            data = Path.Combine(dir.Path, "daten");
            Directory.CreateDirectory(src);
            Directory.CreateDirectory(zielDir);
            BackupPaths.DataDirOverride = data;
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
            target = TestRemote.Create(dir.Path, "ziel");
        }

        public void Dispose()
        {
            BackupRunner.TestAfterCall = null;
            BackupRunner.TestLister = null;
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            dir.Dispose();
        }

        // ---------- Helfer ----------
        static DateTime T(int n) { return new DateTime(2026, 5, 1, 10, 0, 0).AddSeconds(n); }
        static string S(int n) { return T(n).ToString("yyyy-MM-dd_HHmmss"); }
        static readonly DateTime M1 = new DateTime(2025, 1, 1, 12, 0, 0), M2 = new DateTime(2025, 2, 1, 12, 0, 0);

        BackupJob Job()
        {
            var j = new BackupJob { Name = "Test", Hash = true };
            j.AddSource(src);
            j.Targets.Add(target);
            return j;
        }

        RunReport Run(BackupJob job, int now, bool full = false, bool dry = false, string failAfter = null)
        {
            return BackupRunner.Run(job, target, new RunOptions { Now = T(now), Full = full, DryRun = dry, FailAfter = failAfter }, new Progress());
        }

        string Src(string rel, string content, DateTime mtime)
        {
            string full = Path.Combine(src, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, content);
            File.SetLastWriteTime(full, mtime);
            return full;
        }

        string Akt(string rel) { return Path.Combine(zielDir, "aktuell", rel); }
        string Ver(int stamp, string rel) { return Path.Combine(zielDir, "versionen", S(stamp), rel); }
        string StandPath(int stamp) { return Path.Combine(zielDir, "_archivemanager", "staende", S(stamp) + ".tsv.gz"); }
        string Marker { get { return Path.Combine(zielDir, "_archivemanager", "job.txt"); } }

        StateIndex Stand(int stamp)
        {
            using (var f = File.OpenRead(StandPath(stamp))) return StateIndex.Read(f);
        }

        List<MoveRecord> Journal(int stamp)
        {
            using (var f = File.OpenRead(Path.Combine(zielDir, "_archivemanager", "verschoben", S(stamp) + ".tsv")))
                return MoveJournal.Read(f);
        }

        string StateDir(BackupJob job) { return BackupPaths.TargetState(job.Id, target.Id); }

        // Abgleichlauf gegen ein Ziel, das Namen umkodiert (wie OneDrive: Leerzeichen und Punkt am Ende, verbotene Zeichen):
        // rclones lokales Backend mit der OneDrive-Kodierung als Verbindungsparameter. Beim Anbieter liegen andere Namen als
        // in der Quelle; Abgleich, Versionieren und Löschen müssen trotzdem die richtigen Dateien treffen, und ein weiterer
        // Abgleich darf nichts mehr zu tun finden.
        [Theory]
        [InlineData(StoreMode.TimeTravel)]
        [InlineData(StoreMode.Mirror)]
        public void Full_EncodingRemote_NamesWithTrailingSpaceOrDot(StoreMode mode)
        {
            string store = Path.Combine(dir.Path, "anbieter");
            Directory.CreateDirectory(Path.Combine(store, "Sicherung"));   // der Zielordner muss vorhanden sein
            TestRemote.Add("odenc", ":local,encoding=\"" + TestRemote.OneDriveEncoding + "\":" + store);
            var t = new BackupTarget { Name = "OneDrive", Kind = TargetKind.OneDrive, Remote = "odenc", Path = "Sicherung", Mode = mode };
            var job = new BackupJob { Name = "Kodiert", Hash = true };
            job.AddSource(src);
            job.Targets.Add(t);
            Func<int, bool, RunReport> run = (now, full) => BackupRunner.Run(job, t, new RunOptions { Now = T(now), Full = full }, new Progress());
            Func<string, string> raw = p => @"\\?\" + p;
            Action<string, string, DateTime> make = (rel, content, mtime) =>
            {
                string full = raw(Path.Combine(src, rel));
                Directory.CreateDirectory(Path.GetDirectoryName(full));
                File.WriteAllText(full, content);
                File.SetLastWriteTime(full, mtime);
            };
            string cur = mode == StoreMode.Mirror ? "Docs" : "aktuell/Docs";
            var fs = new TargetFs(t, Rclone.For(t));

            var names = new[] { "leer.txt ", "punkt.txt.", "voll＊breit？.txt", "sub/Ende ", "Ordner ./drin.txt" };
            foreach (var n in names) make(n.Replace('/', '\\'), "eins " + n, M1);
            make("weg.txt ", "weg", M1);

            var r1 = run(1, false);                                  // erster Lauf: Abgleich
            AssertOk(r1);
            Assert.True(r1.Full);
            // beim Anbieter liegen umkodierte Namen: die Umkodierung wirkt wirklich
            string onDisk = Path.Combine(store, "Sicherung", cur.Replace('/', '\\'));
            Assert.True(File.Exists(Path.Combine(onDisk, "leer.txt\u2420")));
            Assert.True(File.Exists(Path.Combine(onDisk, "punkt.txt\uFF0E")));
            Assert.False(File.Exists(raw(Path.Combine(onDisk, "leer.txt "))));
            var all = names.Concat(new[] { "weg.txt " }).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Func<string[]> files = () => fs.List(cur, true).Where(kv => !kv.Value.IsDir).Select(kv => kv.Value.Rel).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Assert.Equal(all, files());

            // geändert und gelöscht, dann Abgleich
            foreach (var n in names) make(n.Replace('/', '\\'), "zwei, länger " + n, M2);
            File.Delete(raw(Path.Combine(src, "weg.txt ")));
            var r2 = run(2, true);
            AssertOk(r2);
            Assert.Equal(names.OrderBy(x => x, StringComparer.Ordinal).ToArray(), files());
            foreach (var n in names) Assert.Equal("zwei, länger " + n, Encoding.UTF8.GetString(fs.Read(cur + "/" + n)));
            Assert.False(fs.Exists(cur + "/weg.txt "));
            if (mode == StoreMode.TimeTravel)
            {
                Assert.Equal("weg", Encoding.UTF8.GetString(fs.Read("versionen/" + S(2) + "/Docs/weg.txt ")));
                foreach (var n in names) Assert.Equal("eins " + n, Encoding.UTF8.GetString(fs.Read("versionen/" + S(2) + "/Docs/" + n)));
            }

            // noch ein Abgleich: nichts zu tun – die umkodierten Namen gelten nicht als fremd oder fehlend
            var r3 = run(3, true);
            AssertOk(r3);
            Assert.Equal(0, r3.New + r3.Changed + r3.Deleted + r3.Corrected);
            Assert.Equal(names.OrderBy(x => x, StringComparer.Ordinal).ToArray(), files());
        }

        static string Sha(string content)
        {
            using (var sha = SHA256.Create())
                return "sha256:" + string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(content)).Select(b => b.ToString("x2")));
        }

        static void AssertOk(RunReport r)
        {
            Assert.True(r.Result == RunResult.Ok, "Ergebnis " + r.Result + ": " + string.Join(" | ", r.Errors.Concat(r.Warnings)));
        }

        static string[] Keys(StateIndex st) { return st.Files.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray(); }

        static string[] Rels(List<MoveRecord> j) { return j.Select(m => m.Rel).OrderBy(x => x, StringComparer.Ordinal).ToArray(); }

        static SortedDictionary<string, string> Tree(string root)
        {
            var d = new SortedDictionary<string, string>(StringComparer.Ordinal);
            if (!Directory.Exists(root)) return d;
            foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                d[Path.GetRelativePath(root, f).Replace('\\', '/')] = File.ReadAllText(f);
            return d;
        }

        // Alle Dateien und Ordner unterhalb eines Ordners, Dateien byteweise (Pfad relativ, '/')
        static List<string> Bytes(string root)
        {
            var l = new List<string>();
            if (!Directory.Exists(root)) return l;
            foreach (var d in Directory.GetDirectories(root, "*", SearchOption.AllDirectories))
                l.Add(Path.GetRelativePath(root, d).Replace('\\', '/') + "/");
            foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                l.Add(Path.GetRelativePath(root, f).Replace('\\', '/') + ":" + Convert.ToBase64String(File.ReadAllBytes(f)));
            l.Sort(StringComparer.Ordinal);
            return l;
        }

        // Lokaler Zustand aller Aufträge (Stände, offene Listen, Sperren je Auftrag und Ziel)
        string LocalState { get { return Path.Combine(data, "stand"); } }

        // --cli job mit den gespeicherten Aufträgen; Rückgabewert
        static int Cli(string name, params string[] kv)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string s in kv) { int i = s.IndexOf('='); d[s.Substring(0, i)] = s.Substring(i + 1); }
            var old = Console.Out;
            Console.SetOut(new StringWriter());
            try { return BackupCli.Run(name, d); }
            finally { Console.SetOut(old); }
        }

        // Stempel des lokalen Stands
        string LastStamp(BackupJob job)
        {
            using (var f = File.OpenRead(Path.Combine(StateDir(job), "letzter.tsv.gz"))) return StateIndex.Read(f).Stamp;
        }

        // ---------- Tests ----------

        [Fact]
        public void FirstRun_TransfersAll_WritesStandAndJobMarker()
        {
            Src("a.txt", "eins", M1);
            Src(@"sub\b.txt", "zwei", M1);
            var job = Job();
            job.Name = "Mein Job";
            var r = Run(job, 1);
            AssertOk(r);
            Assert.True(r.Full);                                    // erster Lauf: Abgleich
            Assert.Equal(S(1), r.Stamp);
            Assert.Equal(2, r.New);
            Assert.Equal(Tree(src), Tree(Path.Combine(zielDir, "aktuell", "Docs")));

            var st = Stand(1);
            Assert.Equal(new[] { "Docs/a.txt", "Docs/sub/b.txt" }, Keys(st));
            Assert.Equal(Sha("eins"), st.Files["Docs/a.txt"].Hash);
            Assert.Equal(new FileInfo(Path.Combine(src, "a.txt")).LastWriteTimeUtc.ToFileTimeUtc(), st.Files["Docs/a.txt"].WriteTime);
            byte[] raw = File.ReadAllBytes(Marker);
            Assert.NotEqual(0xEF, raw[0]);                          // ohne BOM
            Assert.Equal("#CSAM-JOB 1\r\n" + job.Id + "\r\nMein Job\r\n", Encoding.UTF8.GetString(raw));
            Assert.True(File.Exists(Path.Combine(zielDir, "LIESMICH.txt")));
            Assert.Empty(Directory.GetFiles(zielDir, "*.tmp", SearchOption.AllDirectories));
            Assert.True(File.Exists(Path.Combine(StateDir(job), "letzter.tsv.gz")));

            // Protokoll am Ziel über rclone; angezeigt ohne Remote-Namen, ein zweites mit gleichem Stempel überschreibt nichts
            string logDir = Path.Combine(zielDir, "_archivemanager", "protokolle");
            Assert.Equal("/ziel/_archivemanager/protokolle/" + S(1) + ".txt", BackupLog.WriteTarget(r, target));
            Assert.Equal("/ziel/_archivemanager/protokolle/" + S(1) + "_2.txt", BackupLog.WriteTarget(r, target));
            Assert.Equal(new[] { S(1) + ".txt", S(1) + "_2.txt" }, Directory.GetFiles(logDir).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray());
            Assert.Contains(L.F("Job: {0}", "Mein Job"), File.ReadAllText(Path.Combine(logDir, S(1) + ".txt")));

            // zweiter Lauf ohne Änderung: regulär, nichts neu, nichts geändert
            var r2 = Run(job, 2);
            AssertOk(r2);
            Assert.False(r2.Full);
            Assert.Equal(0, r2.New);
            Assert.Equal(0, r2.Changed);
            Assert.Equal(0, r2.Versioned);
            Assert.Equal(Keys(st), Keys(Stand(2)));
        }

        [Fact]
        public void ChangeAndDelete_AreVersioned()
        {
            Src("a.txt", "alt", M1);
            Src("b.txt", "weg", M1);
            Src("c.txt", "bleibt", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "neu und länger", M2);
            File.Delete(Path.Combine(src, "b.txt"));
            Src(@"sub\d.txt", "dazu", M2);

            var r = Run(job, 2);
            AssertOk(r);
            Assert.False(r.Full);
            Assert.Equal(1, r.New);
            Assert.Equal(1, r.Changed);
            Assert.Equal(1, r.Deleted);
            Assert.Equal(2, r.Versioned);
            Assert.Equal(Tree(src), Tree(Path.Combine(zielDir, "aktuell", "Docs")));
            Assert.Equal("alt", File.ReadAllText(Ver(2, @"Docs\a.txt")));
            Assert.Equal("weg", File.ReadAllText(Ver(2, @"Docs\b.txt")));
            var j = Journal(2);
            Assert.Equal(new[] { "Docs/a.txt", "Docs/b.txt" }, Rels(j));
            Assert.Equal("versionen/" + S(2) + "/Docs/a.txt", TimeTravel.Locate(Stand(1), "Docs/a.txt", j));
            Assert.Equal("versionen/" + S(2) + "/Docs/b.txt", TimeTravel.Locate(Stand(1), "Docs/b.txt", j));
            Assert.Equal("aktuell/Docs/a.txt", TimeTravel.Locate(Stand(2), "Docs/a.txt", j));
            Assert.Equal(new[] { "Docs/a.txt", "Docs/c.txt", "Docs/sub/d.txt" }, Keys(Stand(2)));
            Assert.Equal(Sha("bleibt"), Stand(2).Files["Docs/c.txt"].Hash);
            Assert.Equal(Sha("neu und länger"), Stand(2).Files["Docs/a.txt"].Hash);
            Assert.Empty(Directory.GetFiles(zielDir, "*.tmp", SearchOption.AllDirectories));
        }

        [Fact]
        public void ResumeAfterFailAfterMove_NothingLost()
        {
            Src("a.txt", "a alt", M1);
            Src("b.txt", "b weg", M1);
            Src("c.txt", "c bleibt", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "a neu", M2);
            File.Delete(Path.Combine(src, "b.txt"));
            Src("d.txt", "d neu", M2);

            var r2 = Run(job, 2, failAfter: "move");
            Assert.Equal(RunResult.Failed, r2.Result);
            Assert.True(File.Exists(Path.Combine(StateDir(job), "offen.tsv")));
            Assert.False(File.Exists(StandPath(2)));
            Assert.Equal("a alt", File.ReadAllText(Ver(2, @"Docs\a.txt")));
            Assert.False(File.Exists(Akt(@"Docs\a.txt")));

            var r3 = Run(job, 3);
            AssertOk(r3);
            Assert.Equal(S(2), r3.Stamp);                           // Stempel des abgebrochenen Laufs übernommen
            Assert.Equal(Tree(src), Tree(Path.Combine(zielDir, "aktuell", "Docs")));
            Assert.Equal("a alt", File.ReadAllText(Ver(2, @"Docs\a.txt")));
            Assert.Equal("b weg", File.ReadAllText(Ver(2, @"Docs\b.txt")));
            Assert.Equal(new[] { "Docs/a.txt", "Docs/b.txt" }, Rels(Journal(2)));
            Assert.Equal(2, r3.Versioned);
            Assert.False(File.Exists(Path.Combine(StateDir(job), "offen.tsv")));
            Assert.Equal(new[] { "Docs/a.txt", "Docs/c.txt", "Docs/d.txt" }, Keys(Stand(2)));
        }

        [Fact]
        public void FullRun_FindsFileDeletedAtTarget()
        {
            Src("a.txt", "eins", M1);
            Src(@"sub\b.txt", "zwei", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            File.Delete(Akt(@"Docs\a.txt"));                       // beim Anbieter von Hand gelöscht

            AssertOk(Run(job, 2));                                  // regulärer Lauf merkt es nicht
            Assert.False(File.Exists(Akt(@"Docs\a.txt")));

            var r = Run(job, 3, full: true);
            AssertOk(r);
            Assert.True(r.Full);
            Assert.Equal("eins", File.ReadAllText(Akt(@"Docs\a.txt")));
            Assert.Equal(0, r.Versioned);
            Assert.Equal(new[] { "Docs/a.txt", "Docs/sub/b.txt" }, Keys(Stand(3)));
            Assert.Equal(Sha("eins"), Stand(3).Files["Docs/a.txt"].Hash);
            Assert.False(File.Exists(Path.Combine(StateDir(job), "abgleich.txt")));
        }

        [Fact]
        public void SecondJobSameTarget_Fails_ChangesNothing()
        {
            Src("a.txt", "eins", M1);
            var a = Job();
            AssertOk(Run(a, 1));

            string src2 = Path.Combine(dir.Path, "quelle2", "Andere");
            dir.Make(@"quelle2\Andere\x.txt", "fremd");
            var tb = new BackupTarget { Name = "Z", Kind = TargetKind.Dropbox, Remote = TestRemote.Name, Path = "ziel" };
            var b = new BackupJob { Name = "Fremd", Hash = true };
            b.AddSource(src2);
            b.Targets.Add(tb);
            var ziel = Bytes(zielDir);
            var lokal = Bytes(Path.Combine(LocalState, a.Id));

            var r = BackupRunner.Run(b, tb, new RunOptions { Now = T(2) }, new Progress());
            Assert.Equal(RunResult.Failed, r.Result);
            Assert.Equal(new[] { L.F("Der Zielordner gehört zum Job „{0}“ ({1}) – bitte einen eigenen Zielordner wählen.", a.Name, a.Id) }, r.Errors.ToArray());
            Assert.True(string.IsNullOrEmpty(r.Stamp));
            Assert.Null(BackupLog.WriteTarget(r, tb));              // auch kein Protokoll am Ziel
            Assert.Equal(ziel, Bytes(zielDir));
            Assert.Equal(lokal, Bytes(Path.Combine(LocalState, a.Id)));
            Assert.False(File.Exists(Path.Combine(BackupPaths.TargetState(b.Id, tb.Id), "letzter.tsv.gz")));

            // Job A arbeitet danach normal weiter
            var r3 = Run(a, 3);
            AssertOk(r3);
            Assert.False(r3.Full);
            Assert.Equal(new[] { "Docs" }, Directory.GetDirectories(Path.Combine(zielDir, "aktuell")).Select(Path.GetFileName).ToArray());
        }

        [Fact]
        public void DryRun_OnEmptyTarget_WritesNothing()
        {
            Src("a.txt", "eins", M1);
            Src(@"sub\b.txt", "zwei", M1);
            var job = Job();
            var r = Run(job, 1, dry: true);
            Assert.True(r.Result == RunResult.Ok, "Ergebnis " + r.Result + ": " + string.Join(" | ", r.Errors.Concat(r.Warnings)));
            Assert.True(r.DryRun);
            Assert.Equal(2, r.New);
            Assert.Equal(new[] { "+ Docs/a.txt", "+ Docs/sub/b.txt" }, r.Planned.OrderBy(x => x, StringComparer.Ordinal).ToArray());

            Assert.Empty(new TargetFs(target, Rclone.For(target)).List("", true));
            Assert.False(File.Exists(Marker));
            Assert.Empty(Directory.GetFileSystemEntries(zielDir));
            Assert.Null(BackupLog.WriteTarget(r, target));
            Assert.Empty(Directory.GetFileSystemEntries(zielDir));
            Assert.False(File.Exists(Path.Combine(StateDir(job), "letzter.tsv.gz")));
        }

        [Fact]
        public void UserLockHeld_ReturnsAlreadyRunning_ChangesNothing()
        {
            Src("a.txt", "v1", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "v2 länger", M2);
            Src("b.txt", "neu", M2);
            var ziel = Bytes(zielDir);
            var lokal = Bytes(LocalState);

            RunReport r;
            using (var held = RunLock.TryAcquire())
            {
                Assert.NotNull(held);
                Assert.True(RunLock.IsHeld());
                Assert.Null(RunLock.TryAcquire());                  // auch im selben Prozess nur einmal
                r = Run(job, 2);
            }
            Assert.Equal(RunResult.AlreadyRunning, r.Result);
            Assert.Equal(new[] { L.T("Lauf läuft bereits") }, r.Errors.ToArray());
            Assert.Equal(ziel, Bytes(zielDir));
            Assert.Equal(lokal, Bytes(LocalState));
            Assert.Null(BackupLog.WriteTarget(r, target));
            Assert.Equal(ziel, Bytes(zielDir));
            Assert.False(RunLock.IsHeld());

            // Sperre frei: der nächste Lauf arbeitet normal und gibt sie danach wieder frei
            AssertOk(Run(job, 3));
            Assert.False(RunLock.IsHeld());
            Assert.Equal("v2 länger", File.ReadAllText(Akt(@"Docs\a.txt")));
            Assert.Equal("v1", File.ReadAllText(Ver(3, @"Docs\a.txt")));
        }

        [Fact]
        public void AuthErrorAfterMove_ResultAuthExpired_NextRunResumes()
        {
            Src("a.txt", "a alt", M1);
            Src("b.txt", "b weg", M1);
            Src("c.txt", "c bleibt", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "a neu, länger", M2);
            File.Delete(Path.Combine(src, "b.txt"));
            Src("d.txt", "d neu", M2);

            // Die Anmeldung läuft nach dem Versionieren ab: der erste Aufruf, der nach aktuell kopiert, scheitert daran
            bool fired = false;
            BackupRunner.TestAfterCall = res =>
            {
                if (fired || res.Args.Count < 3 || res.Args[0] != "copy" || !res.Args[2].EndsWith("/aktuell/Docs")) return res;
                fired = true;
                const string msg = "couldn't fetch token: invalid_grant: maybe token expired? - try refreshing with \"rclone config reconnect test:\"";
                var f = new RcloneResult { ExitCode = 1 };
                f.Errors.Add(msg);
                f.ErrorEntries.Add(new KeyValuePair<string, string>("", msg));
                return f;
            };
            RunReport r2;
            try { r2 = Run(job, 2); }
            finally { BackupRunner.TestAfterCall = null; }
            Assert.True(fired);
            Assert.Equal(RunResult.AuthExpired, r2.Result);
            Assert.Single(r2.Errors);
            Assert.StartsWith(L.F("Anmeldung bei {0} abgelaufen – bitte neu anmelden.", "Dropbox"), r2.Errors[0]);
            Assert.Contains("invalid_grant", r2.Errors[0]);
            Assert.Equal("a alt", File.ReadAllText(Ver(2, @"Docs\a.txt")));      // schon versioniert: nichts verloren
            Assert.Equal("b weg", File.ReadAllText(Ver(2, @"Docs\b.txt")));
            Assert.True(File.Exists(Path.Combine(StateDir(job), "offen.tsv")));
            Assert.False(File.Exists(StandPath(2)));
            Assert.Null(BackupLog.WriteTarget(r2, target));                      // Ziel nicht nutzbar: kein Protokoll dort

            // nach erneuter Anmeldung (ohne Haken): der nächste Lauf setzt mit demselben Stempel fort
            var r3 = Run(job, 3);
            AssertOk(r3);
            Assert.Equal(S(2), r3.Stamp);
            Assert.Equal(Tree(src), Tree(Path.Combine(zielDir, "aktuell", "Docs")));
            var j = Journal(2);
            Assert.Equal(new[] { "Docs/a.txt", "Docs/b.txt" }, Rels(j));               // jede alte Fassung genau einmal
            Assert.Equal(2, r3.Versioned);
            Assert.Equal("a alt", File.ReadAllText(Ver(2, @"Docs\a.txt")));
            Assert.Equal("b weg", File.ReadAllText(Ver(2, @"Docs\b.txt")));
            Assert.Equal("versionen/" + S(2) + "/Docs/a.txt", TimeTravel.Locate(Stand(1), "Docs/a.txt", j));
            Assert.Equal("versionen/" + S(2) + "/Docs/b.txt", TimeTravel.Locate(Stand(1), "Docs/b.txt", j));
            Assert.Equal(new[] { "Docs/a.txt", "Docs/c.txt", "Docs/d.txt" }, Keys(Stand(2)));
            Assert.Equal(Sha("a neu, länger"), Stand(2).Files["Docs/a.txt"].Hash);
            Assert.False(File.Exists(Path.Combine(StateDir(job), "offen.tsv")));
        }

        // R16: Anmeldung abgelaufen bzw. Speicher voll, von rclone einer Datei zugeordnet (realistische Form: object gesetzt,
        // relativ zur Quelle des copy) – der Lauf endet sofort mit dieser Fehlerart, nichts wird abgeschlossen.
        [Theory]
        [InlineData("couldn't fetch token: invalid_grant: maybe token expired? - try refreshing with \"rclone config reconnect test:\"", RunResult.AuthExpired)]
        [InlineData("upload failed: path/insufficient_space/..", RunResult.QuotaFull)]
        public void AccountErrorOnFile_AfterMove_EndsRun_NextRunResumes(string msg, RunResult expected)
        {
            Src("a.txt", "a alt", M1);
            Src("b.txt", "b weg", M1);
            Src("c.txt", "c bleibt", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "a neu, länger", M2);
            File.Delete(Path.Combine(src, "b.txt"));
            Src("d.txt", "d neu", M2);

            int hits = 0;
            BackupRunner.TestAfterCall = res =>
            {
                if (res.Args.Count < 3 || res.Args[0] != "copy" || !res.Args[2].EndsWith("/aktuell/Docs")) return res;
                hits++;
                var f = new RcloneResult { ExitCode = 1 };
                f.FailedRel.Add("a.txt");
                f.Errors.Add("a.txt: " + msg);
                f.ErrorEntries.Add(new KeyValuePair<string, string>("a.txt", msg));
                return f;
            };
            RunReport r2;
            try { r2 = Run(job, 2); }
            finally { BackupRunner.TestAfterCall = null; }
            Assert.Equal(1, hits);                                                  // endet beim ersten solchen Fehler
            Assert.Equal(expected, r2.Result);
            Assert.Single(r2.Errors);
            var problem = expected == RunResult.AuthExpired ? RcloneProblem.AuthExpired : RcloneProblem.QuotaFull;
            Assert.StartsWith(RcloneErrors.Text(problem, TargetKind.Dropbox), r2.Errors[0]);
            Assert.Contains(msg, r2.Errors[0]);
            // nichts abgeschlossen: kein Stand, lokaler Stand unverändert, Verschiebeliste wartet
            Assert.False(File.Exists(StandPath(2)));
            Assert.Equal(S(1), LastStamp(job));
            Assert.True(File.Exists(Path.Combine(StateDir(job), "offen.tsv")));
            Assert.Equal("a alt", File.ReadAllText(Ver(2, @"Docs\a.txt")));
            Assert.Equal("b weg", File.ReadAllText(Ver(2, @"Docs\b.txt")));
            Assert.Null(BackupLog.WriteTarget(r2, target));

            // nächster Lauf ohne den Fehler: setzt mit demselben Stempel fort, nichts verloren
            var r3 = Run(job, 3);
            AssertOk(r3);
            Assert.Equal(S(2), r3.Stamp);
            Assert.Equal(Tree(src), Tree(Path.Combine(zielDir, "aktuell", "Docs")));
            var j = Journal(2);
            Assert.Equal(new[] { "Docs/a.txt", "Docs/b.txt" }, Rels(j));
            Assert.Equal("versionen/" + S(2) + "/Docs/a.txt", TimeTravel.Locate(Stand(1), "Docs/a.txt", j));
            Assert.Equal("versionen/" + S(2) + "/Docs/b.txt", TimeTravel.Locate(Stand(1), "Docs/b.txt", j));
            Assert.Equal(new[] { "Docs/a.txt", "Docs/c.txt", "Docs/d.txt" }, Keys(Stand(2)));
            Assert.False(File.Exists(Path.Combine(StateDir(job), "offen.tsv")));
        }

        // R22: Eine gesperrte Quelldatei, deren Name wie eine Fehlerart klingt, ist eine Warnung – kein „Anmeldung
        // abgelaufen“/„gesperrt“, und alle anderen Dateien werden gesichert (regulärer Lauf und Abgleich).
        [Fact]
        public void LockedFileNamedLikeAccountError_IsWarning_OthersBackedUp()
        {
            Src("a.txt", "a", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            string t = Src("token expired.docx", "gesperrt 1", M2);
            string c = Src("Admin consent.pdf", "gesperrt 2", M2);
            Src("b.txt", "frei", M2);
            RunReport r2, r3;
            using (new FileStream(t, FileMode.Open, FileAccess.Read, FileShare.None))
            using (new FileStream(c, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                r2 = Run(job, 2);
                r3 = Run(job, 3, full: true);
            }
            foreach (var r in new[] { r2, r3 })
            {
                Assert.True(r.Result == RunResult.Warnings, "Ergebnis " + r.Result + ": " + string.Join(" | ", r.Errors));
                Assert.Empty(r.Errors);
                Assert.Contains(L.F("Datei nicht übertragen: {0}", "Docs/token expired.docx"), r.Warnings);
                Assert.Contains(L.F("Datei nicht übertragen: {0}", "Docs/Admin consent.pdf"), r.Warnings);
            }
            Assert.False(r2.Full);
            Assert.Equal("frei", File.ReadAllText(Akt(@"Docs\b.txt")));
            Assert.Equal(new[] { "Docs/a.txt", "Docs/b.txt" }, Keys(Stand(3)));

            // Sperre weg: der nächste Lauf holt beide nach
            AssertOk(Run(job, 4));
            Assert.Equal("gesperrt 1", File.ReadAllText(Akt(@"Docs\token expired.docx")));
            Assert.Equal("gesperrt 2", File.ReadAllText(Akt(@"Docs\Admin consent.pdf")));
        }

        // R17: Endet der Lauf vor oder während der Prüfung von Ziel und Kennung, schreibt auch das Protokoll nichts ins Ziel.
        [Fact]
        public void RunEndsBeforeOwnerCheck_NoLogIntoTarget()
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "eins, geändert", M2);
            var ziel = Bytes(zielDir);
            string logs = Path.Combine(zielDir, "_archivemanager", "protokolle");

            // abgebrochen während der Prüfung des Ziels
            var r1 = BackupRunner.Run(job, target, new RunOptions { Now = T(2) }, new Progress { Cancel = true });
            Assert.Equal(RunResult.Failed, r1.Result);
            Assert.Equal(new[] { L.T("Abgebrochen.") }, r1.Errors.ToArray());
            Assert.Null(r1.Stamp);
            Assert.Null(BackupLog.WriteTarget(r1, target));

            // Zustand dieses Auftrags gesperrt (lauf.lock, z. B. älteres Programm): endet vor der Prüfung der Kennung
            RunReport r2;
            using (new FileStream(Path.Combine(StateDir(job), "lauf.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                r2 = Run(job, 3);
            Assert.Equal(RunResult.Failed, r2.Result);
            Assert.Equal(new[] { L.T("Lauf läuft bereits") }, r2.Errors.ToArray());
            Assert.Null(r2.Stamp);
            Assert.Null(BackupLog.WriteTarget(r2, target));
            Assert.Equal(ziel, Bytes(zielDir));

            // fremder Auftrag über --cli job: Kennung passt nicht – Ziel unberührt, kein Protokoll dort
            string src2 = Path.Combine(dir.Path, "quelle2", "Andere");
            dir.Make(@"quelle2\Andere\x.txt", "fremd");
            var b = new BackupJob { Name = "Fremd" };
            b.AddSource(src2);
            b.Targets.Add(new BackupTarget { Name = "Z", Kind = TargetKind.Dropbox, Remote = TestRemote.Name, Path = "ziel" });
            JobStore.Save(new List<BackupJob> { job, b });
            Assert.Equal(13, Cli("Fremd"));
            Assert.Equal(ziel, Bytes(zielDir));
            Assert.False(Directory.Exists(logs));
            Assert.Single(Directory.GetFiles(Path.Combine(data, "protokolle", b.Id), "*.txt"));   // lokal schon
        }

        // R19: Das Konto (Remote) fehlt in der Konfiguration, das Kennwort ist in Ordnung → Anmeldung fehlt, nicht „nicht erreichbar“.
        [Fact]
        public void CloudTarget_RemoteMissingInConfig_ResultAuthMissing_Exit16()
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            var gone = new BackupTarget { Name = "Weg", Kind = TargetKind.Dropbox, Remote = "fehlt", Path = "ziel" };
            job.Targets.Add(gone);
            Assert.False(RcloneConfig.PasswordLost());
            var ziel = Bytes(zielDir);
            var lokal = Bytes(LocalState);

            var r = BackupRunner.Run(job, gone, new RunOptions { Now = T(2) }, new Progress());
            Assert.Equal(RunResult.AuthMissing, r.Result);
            Assert.Equal(new[] { L.F("Anmeldung bei {0} fehlt – bitte neu anmelden.", "Dropbox") }, r.Errors.ToArray());
            Assert.Null(BackupLog.WriteTarget(r, gone));
            Assert.Equal(ziel, Bytes(zielDir));
            Assert.Equal(lokal, Bytes(LocalState));

            JobStore.Save(new List<BackupJob> { job });
            Assert.Equal(16, Cli(job.Name, "ziel=Weg"));
            Assert.Equal(ziel, Bytes(zielDir));
            // das vorhandene Konto läuft weiter
            Assert.Equal(0, Cli(job.Name, "ziel=Remote"));
        }

        // Die Konten ließen sich gerade nicht lesen (rclone scheitert an der Konfiguration, das Kennwort ist da): Fehler mit
        // dem Grund, nicht „Anmeldung fehlt“ (das schickte den Benutzer zum Neu-Anmelden, das Konto ist aber da).
        [Fact]
        public void Run_RemotesUnreadable_IsFailed_NotAuthMissing()
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            RcloneConfig.EnsureEncrypted();
            Assert.False(RcloneConfig.PasswordLost());
            // verschlüsselter Teil zerstört, Kopfzeile bleibt
            string conf = RcloneConfig.FilePath;
            var lines = File.ReadAllLines(conf).ToList();
            int at = lines.FindIndex(l => l.StartsWith("RCLONE_ENCRYPT_V0:", StringComparison.Ordinal));
            Assert.True(at >= 0);
            File.WriteAllLines(conf, lines.Take(at + 1).Concat(new[] { "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" }));
            Assert.False(RcloneConfig.PasswordLost());
            var ziel = Bytes(zielDir);

            var r = Run(job, 2);
            Assert.Equal(RunResult.Failed, r.Result);
            Assert.Single(r.Errors);
            Assert.StartsWith(L.F("Die Konten ließen sich gerade nicht lesen: {0}", "").TrimEnd(), r.Errors[0]);
            Assert.Equal(ziel, Bytes(zielDir));
        }

        // Das Konto fehlt wirklich (rclone liest die Konten, das Konto ist nicht dabei): weiter „Anmeldung fehlt“
        [Fact]
        public void Run_RemoteReallyMissing_StillAuthMissing()
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            var gone = new BackupTarget { Name = "Weg", Kind = TargetKind.Dropbox, Remote = "fehlt", Path = "ziel" };
            job.Targets.Add(gone);
            var r = BackupRunner.Run(job, gone, new RunOptions { Now = T(1) }, new Progress());
            Assert.Equal(RunResult.AuthMissing, r.Result);
            Assert.Equal(new[] { L.F("Anmeldung bei {0} fehlt – bitte neu anmelden.", "Dropbox") }, r.Errors.ToArray());
        }

        [Fact]
        public void CloudTarget_PasswordLost_ResultAuthMissing()
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "eins, geändert", M2);

            // Konfiguration verschlüsselt, das Kennwort ist nicht mehr lesbar (anderer Benutzer, Datenordner kopiert …)
            RcloneConfig.EnsureEncrypted();
            File.WriteAllText(Path.Combine(data, "rclone.pass"), "kaputt");
            Assert.True(RcloneConfig.PasswordLost());
            var ziel = Bytes(zielDir);
            var lokal = Bytes(LocalState);

            var r = Run(job, 2);
            Assert.Equal(RunResult.AuthMissing, r.Result);
            Assert.Equal(new[] { L.F("Anmeldung bei {0} fehlt – bitte neu anmelden.", "Dropbox") }, r.Errors.ToArray());
            Assert.Equal(ziel, Bytes(zielDir));
            Assert.Equal(lokal, Bytes(LocalState));
            Assert.Null(BackupLog.WriteTarget(r, target));
            Assert.Equal(ziel, Bytes(zielDir));

            // lokale Ziele laufen weiter (eigene, leere rclone-Konfiguration)
            var lt = new BackupTarget { Name = "Lokal", Path = Path.Combine(dir.Path, "lokal") };
            Directory.CreateDirectory(lt.Path);
            job.Targets.Add(lt);
            AssertOk(BackupRunner.Run(job, lt, new RunOptions { Now = T(3) }, new Progress()));
            Assert.Equal("eins, geändert", File.ReadAllText(Path.Combine(lt.Path, "aktuell", "Docs", "a.txt")));
        }

        [Fact]
        public void DuplicateNameAtTarget_Warns_RunContinues()
        {
            Src("a.txt", "a", M1);
            Src("b.txt", "b", M1);
            var job = Job();
            AssertOk(Run(job, 1));

            // Die Auflistung von aktuell liefert Docs/a.txt zweimal – wie Google Drive bei doppelten Namen
            BackupRunner.TestAfterCall = res =>
            {
                if (res.ExitCode != 0 || res.Args.Count < 3 || res.Args[0] != "lsjson" || !res.Args.Contains("-R")
                    || !res.Args.Any(x => x.EndsWith("/aktuell"))) return res;
                var arr = JsonNode.Parse(res.StdOut).AsArray();
                var e = arr.FirstOrDefault(x => (string)x["Path"] == "Docs/a.txt");
                if (e != null) arr.Add(e.DeepClone());
                res.StdOut = arr.ToJsonString();
                return res;
            };
            RunReport r;
            try { r = Run(job, 2, full: true); }
            finally { BackupRunner.TestAfterCall = null; }
            Assert.True(r.Result == RunResult.Warnings, "Ergebnis " + r.Result + ": " + string.Join(" | ", r.Errors));
            Assert.Equal(new[] { L.F("Am Ziel gibt es diesen Namen mehrfach: {0}", "aktuell/Docs/a.txt") }, r.Warnings.ToArray());
            Assert.Equal(new[] { "Docs/a.txt", "Docs/b.txt" }, Keys(Stand(2)));
        }

        [Fact]
        public void RegularRun_NoFullListing_CallsIndependentOfFileCount()
        {
            for (int i = 0; i < 30; i++) Src("f" + i + ".txt", "v1 " + i, M1);
            var job = Job();
            AssertOk(Run(job, 1));
            var calls = new List<string>();
            BackupRunner.TestAfterCall = res => { calls.Add(string.Join(" ", res.Args)); return res; };
            try
            {
                // wenige Änderungen
                Src("f0.txt", "v2, länger 0", M2);
                Src("neu0.txt", "neu", M2);
                File.Delete(Path.Combine(src, "f1.txt"));
                var r2 = Run(job, 2);
                AssertOk(r2);
                Assert.False(r2.Full);
                var few = calls.ToList();
                calls.Clear();

                // viele Änderungen: gleich viele rclone-Aufrufe (keine Aufrufe je Datei)
                for (int i = 2; i < 22; i++) Src("f" + i + ".txt", "v2, länger " + i, M2);
                for (int i = 1; i < 21; i++) Src("neu" + i + ".txt", "neu " + i, M2);
                for (int i = 22; i < 27; i++) File.Delete(Path.Combine(src, "f" + i + ".txt"));
                var r3 = Run(job, 3);
                AssertOk(r3);
                Assert.False(r3.Full);
                Assert.Equal(20, r3.Changed);
                Assert.Equal(20, r3.New);
                Assert.Equal(5, r3.Deleted);
                Assert.Equal(25, r3.Versioned);
                Assert.Equal(few.Count, calls.Count);

                // der reguläre Lauf listet das Ziel nie vollständig: rekursiv nur einzeln nachgeschlagen oder gefiltert
                foreach (var c in few.Concat(calls))
                    if (c.StartsWith("lsjson ") && c.Contains(" -R"))
                        Assert.True(c.Contains("--no-traverse") || c.Contains("--filter-from"), c);
            }
            finally { BackupRunner.TestAfterCall = null; }
            Assert.Equal(Tree(src), Tree(Path.Combine(zielDir, "aktuell", "Docs")));
        }
    }
}
