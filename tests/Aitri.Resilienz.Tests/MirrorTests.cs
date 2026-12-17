using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>Ablageart „Spiegel“ auf ein lokales Ziel.</summary>
    [Collection("BackupPaths")]
    public class MirrorTests : MirrorTestsBase
    {
        public MirrorTests() : base(false) { }
    }

    /// <summary>Ablageart „Spiegel“ auf ein Ziel in Cloud-Adressform: alias-Remote "test:ziel" auf einen lokalen Ordner
    /// (Art Dropbox) – jeder Zugriff aufs Ziel geht über rclone.</summary>
    [Collection("BackupPaths")]
    public class MirrorRemoteTests : MirrorTestsBase
    {
        public MirrorRemoteTests() : base(true) { }
    }

    /// <summary>
    /// Spiegel (Spec 5.2a): jede Quelle als Ordner direkt im Zielordner, genau eine Verwaltungsdatei
    /// _ArchiveManager-Spiegel.txt, keine Versionen, keine Stände und keine Protokolle am Ziel. Dieselben Tests laufen für
    /// ein lokales Ziel und für ein alias-Remote; beide liegen im selben lokalen Ordner zielDir.
    /// </summary>
    public abstract class MirrorTestsBase : IDisposable
    {
        const string MarkerName = "_ArchiveManager-Spiegel.txt";

        readonly TestDir dir = new TestDir();
        readonly string src, zielDir, data;
        readonly bool remote;
        readonly BackupTarget target;

        protected MirrorTestsBase(bool remote)
        {
            this.remote = remote;
            src = Path.Combine(dir.Path, "quelle", "Docs");
            zielDir = Path.Combine(dir.Path, "ziel");
            data = Path.Combine(dir.Path, "daten");
            Directory.CreateDirectory(src);
            Directory.CreateDirectory(zielDir);
            BackupPaths.DataDirOverride = data;
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
            target = remote ? TestRemote.Create(dir.Path, "ziel") : new BackupTarget { Name = "Lokal", Path = zielDir };
            target.Mode = StoreMode.Mirror;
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
        static DateTime T(int n) { return new DateTime(2026, 6, 1, 10, 0, 0).AddSeconds(n); }
        static string S(int n) { return T(n).ToString("yyyy-MM-dd_HHmmss"); }
        static readonly DateTime M1 = new DateTime(2025, 1, 1, 12, 0, 0), M2 = new DateTime(2025, 2, 1, 12, 0, 0);

        BackupJob Job()
        {
            var j = new BackupJob { Name = "Test", Hash = true };
            j.AddSource(src);
            j.Targets.Add(target);
            return j;
        }

        // Ein weiteres Ziel auf denselben Zielordner (gleiche Zugriffsart, andere Id)
        BackupTarget SameFolder()
        {
            return remote
                ? new BackupTarget { Name = "Z2", Kind = TargetKind.Dropbox, Remote = TestRemote.Name, Path = "ziel", Mode = StoreMode.Mirror }
                : new BackupTarget { Name = "Z2", Path = zielDir, Mode = StoreMode.Mirror };
        }

        RunReport Run(BackupJob job, int now, bool full = false, bool dry = false, string failAfter = null)
        {
            return BackupRunner.Run(job, target, new RunOptions { MayClaim = true, Now = T(now), Full = full, DryRun = dry, FailAfter = failAfter }, new Progress());
        }

        string Src(string rel, string content, DateTime mtime)
        {
            string full = Path.Combine(src, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, content);
            File.SetLastWriteTime(full, mtime);
            return full;
        }

        string Ziel(string rel) { return Path.Combine(zielDir, rel); }
        string Marker { get { return Ziel(MarkerName); } }
        string StateDir(BackupJob job) { return BackupPaths.TargetState(job.Id, target.Id); }

        StateIndex Letzter(BackupJob job)
        {
            using (var f = File.OpenRead(Path.Combine(StateDir(job), "letzter.tsv.gz"))) return StateIndex.Read(f);
        }

        static string Sha(string content)
        {
            using (var sha = SHA256.Create())
                return "sha256:" + string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(content)).Select(b => b.ToString("x2")));
        }

        static void AssertOk(RunReport r)
        {
            Assert.True(r.Result == BackupResult.Ok, "Ergebnis " + r.Result + ": " + string.Join(" | ", r.Errors.Concat(r.Warnings)));
        }

        static string[] Keys(StateIndex st) { return st.Files.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray(); }

        static string[] Sorted(IEnumerable<string> l) { return l.OrderBy(x => x, StringComparer.Ordinal).ToArray(); }

        // Alle Dateien unterhalb eines Ordners mit Inhalt (Pfad relativ, '/')
        static SortedDictionary<string, string> Tree(string root)
        {
            var d = new SortedDictionary<string, string>(StringComparer.Ordinal);
            if (!Directory.Exists(root)) return d;
            foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                d[Path.GetRelativePath(root, f).Replace('\\', '/')] = File.ReadAllText(f);
            return d;
        }

        // Alle Dateien und Ordner unterhalb eines Ordners, Dateien byteweise mit Zeit (Pfad relativ, '/')
        static List<string> Bytes(string root)
        {
            var l = new List<string>();
            if (!Directory.Exists(root)) return l;
            foreach (var d in Directory.GetDirectories(root, "*", SearchOption.AllDirectories))
                l.Add(Path.GetRelativePath(root, d).Replace('\\', '/') + "/");
            foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                l.Add(Path.GetRelativePath(root, f).Replace('\\', '/') + ":" + File.GetLastWriteTimeUtc(f).Ticks + ":" + Convert.ToBase64String(File.ReadAllBytes(f)));
            l.Sort(StringComparer.Ordinal);
            return l;
        }

        // Namen direkt im Zielordner, Ordner mit '/'
        string[] RootEntries()
        {
            return Sorted(Directory.GetFileSystemEntries(zielDir).Select(e => Path.GetFileName(e) + (Directory.Exists(e) ? "/" : "")));
        }

        // Argumente aller rclone-Aufrufe des Laufs (auch der über TargetFs)
        static List<string> Calls(Func<RunReport> run, out RunReport r)
        {
            var l = new List<string>();
            BackupRunner.TestAfterCall = res => { lock (l) l.Add(string.Join(" ", res.Args)); return res; };
            try { r = run(); }
            finally { BackupRunner.TestAfterCall = null; }
            return l;
        }

        // Verwaltungsdatei: Format des Plans, dazu (R24) "quellen=" mit den beanspruchten Quellordnern direkt nach "stand="
        string MarkerText(BackupJob job, int stamp)
        {
            return "#CSAM-MIRROR 1\r\n" + job.Id + "\r\n" + job.Name + "\r\nstand=" + S(stamp) + "\r\n"
                + "quellen=" + string.Join("|", job.Sources.Select(s => s.Name)) + "\r\n\r\n"
                + "Automatisch erstellte Kopie (ai.TRI, Auftrag „" + job.Name + "“), Stand " + T(stamp).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)
                + ". Nur lesen – Änderungen in diesem Ordner werden beim nächsten Abgleich überschrieben.\r\n\r\n"
                + "Automatically created copy (ai.TRI, job \"" + job.Name + "\"), as of " + T(stamp).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                + ". Read only – changes in this folder are overwritten by the next full run.\r\n";
        }

        static void SetOffline(string path, bool on)
        {
            var a = File.GetAttributes(path);
            File.SetAttributes(path, on ? a | FileAttributes.Offline : a & ~FileAttributes.Offline);
        }

        // ---------- Tests aus dem Plan ----------

        [Fact]
        public void FirstRun_CopiesSourcesAsFolders_WritesMarker_NoVersions()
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
            Assert.Equal(0, r.Versioned);
            Assert.Equal(0, r.Corrected);
            Assert.Empty(r.CorrectedRels);

            // <Ziel>\<Quellname>\…, genau eine Verwaltungsdatei – kein aktuell, versionen, _archivemanager, LIESMICH
            Assert.Equal(Tree(src), Tree(Ziel("Docs")));
            Assert.Equal(new[] { "Docs/", MarkerName }, RootEntries());
            Assert.Empty(Directory.GetFiles(zielDir, "*.tmp", SearchOption.AllDirectories));

            // Verwaltungsdatei: UTF-8 mit BOM (Leser im Editor), CRLF, Bindung, Stempel, Lesetext Deutsch und Englisch
            byte[] raw = File.ReadAllBytes(Marker);
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, raw.Take(3).ToArray());
            Assert.Equal(MarkerText(job, 1), Encoding.UTF8.GetString(raw, 3, raw.Length - 3));

            // lokaler Stand wie bei der Zeitreise (mit Prüfsummen)
            var st = Letzter(job);
            Assert.Equal(S(1), st.Stamp);
            Assert.Equal(new[] { "Docs/a.txt", "Docs/sub/b.txt" }, Keys(st));
            Assert.Equal(Sha("eins"), st.Files["Docs/a.txt"].Hash);
            Assert.Equal(new FileInfo(Path.Combine(src, "a.txt")).LastWriteTimeUtc.ToFileTimeUtc(), st.Files["Docs/a.txt"].WriteTime);

            // Protokoll nur lokal: nichts am Ziel
            Assert.Null(BackupLog.WriteTarget(r, target));
            Assert.Equal(new[] { "Docs/", MarkerName }, RootEntries());

            // zweiter Lauf ohne Änderung: regulär, nichts übertragen, neuer Stempel in der Verwaltungsdatei
            var r2 = Run(job, 2);
            AssertOk(r2);
            Assert.False(r2.Full);
            Assert.Equal(0, r2.New);
            Assert.Equal(0, r2.Changed);
            Assert.Equal(0, r2.Deleted);
            Assert.Equal(MarkerText(job, 2), File.ReadAllText(Marker));
            Assert.Equal(S(2), Letzter(job).Stamp);
            Assert.Equal(new[] { "Docs/", MarkerName }, RootEntries());
        }

        [Fact]
        public void Regular_NewChangedDeleted_DeletedIsRemovedAtTarget()
        {
            Src("a.txt", "alt", M1);
            Src("b.txt", "weg", M1);
            Src("c.txt", "bleibt", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            File.WriteAllText(Ziel("fremd.txt"), "fremd");         // fremde Datei in der Zielwurzel
            Src("a.txt", "neu und länger", M2);
            File.Delete(Path.Combine(src, "b.txt"));
            Src(@"sub\d.txt", "dazu", M2);

            var r = Run(job, 2);
            AssertOk(r);
            Assert.False(r.Full);
            Assert.Equal(1, r.New);
            Assert.Equal(1, r.Changed);
            Assert.Equal(1, r.Deleted);
            Assert.Equal(0, r.Versioned);
            Assert.Equal(Tree(src), Tree(Ziel("Docs")));            // b.txt am Ziel gelöscht, nicht versioniert
            Assert.Equal(new[] { "Docs/", MarkerName, "fremd.txt" }, RootEntries());
            Assert.Equal("fremd", File.ReadAllText(Ziel("fremd.txt")));

            var st = Letzter(job);
            Assert.Equal(new[] { "Docs/a.txt", "Docs/c.txt", "Docs/sub/d.txt" }, Keys(st));
            Assert.Equal(Sha("neu und länger"), st.Files["Docs/a.txt"].Hash);
            Assert.Equal(Sha("bleibt"), st.Files["Docs/c.txt"].Hash);
            Assert.Contains("stand=" + S(2) + "\r\n", File.ReadAllText(Marker));
        }

        [Fact]
        public void Regular_DoesNotListWholeTarget()
        {
            for (int i = 0; i < 30; i++) Src("f" + i + ".txt", "v1 " + i, M1);
            var job = Job();
            AssertOk(Run(job, 1));

            // wenige Änderungen
            Src("f0.txt", "v2, länger 0", M2);
            Src("neu0.txt", "neu", M2);
            File.Delete(Path.Combine(src, "f1.txt"));
            RunReport r2, r3;
            var few = Calls(() => Run(job, 2), out r2);
            AssertOk(r2);
            Assert.False(r2.Full);

            // viele Änderungen: gleich viele rclone-Aufrufe (keine Aufrufe je Datei)
            for (int i = 2; i < 22; i++) Src("f" + i + ".txt", "v2, länger " + i, M2);
            for (int i = 1; i < 21; i++) Src("neu" + i + ".txt", "neu " + i, M2);
            for (int i = 22; i < 27; i++) File.Delete(Path.Combine(src, "f" + i + ".txt"));
            var many = Calls(() => Run(job, 3), out r3);
            AssertOk(r3);
            Assert.False(r3.Full);
            Assert.Equal(20, r3.Changed);
            Assert.Equal(20, r3.New);
            Assert.Equal(5, r3.Deleted);
            Assert.Equal(few.Count, many.Count);

            // nie das ganze Ziel: rekursiv nur einzeln nachgeschlagen oder gefiltert, kein Abgleich
            foreach (var c in few.Concat(many))
            {
                if (c.StartsWith("lsjson ") && c.Contains(" -R"))
                    Assert.True(c.Contains("--no-traverse") || c.Contains("--filter-from"), c);
                Assert.False(c.StartsWith("sync "), c);
            }
            Assert.Equal(Tree(src), Tree(Ziel("Docs")));
        }

        [Fact]
        public void Full_CorrectsChangedDeletedAndAddedFilesAtTarget_ReportsCorrected()
        {
            Src("a.txt", "a", M1);
            Src("b.txt", "b", M1);
            Src("c.txt", "c", M1);
            Src(@"sub\d.txt", "d alt", M1);
            Src("e.txt", "e", M1);
            var job = Job();
            AssertOk(Run(job, 1));

            // am Ziel von Hand: geändert, gelöscht, hinzugefügt (auch in einem neuen Ordner), nur die Zeit geändert
            File.WriteAllText(Ziel(@"Docs\a.txt"), "von Hand geändert, länger");
            File.Delete(Ziel(@"Docs\b.txt"));
            File.WriteAllText(Ziel(@"Docs\x.txt"), "von Hand dazu");
            Directory.CreateDirectory(Ziel(@"Docs\neu"));
            File.WriteAllText(Ziel(@"Docs\neu\y.txt"), "von Hand dazu");
            File.SetLastWriteTime(Ziel(@"Docs\c.txt"), M2);
            // in der Quelle: erwartete Änderungen, keine Korrekturen
            Src(@"sub\d.txt", "d neu, länger", M2);
            Src("n.txt", "neu", M2);
            File.Delete(Path.Combine(src, "e.txt"));

            var r = Run(job, 2, full: true);
            AssertOk(r);
            Assert.True(r.Full);
            Assert.Equal(1, r.New);
            Assert.Equal(1, r.Changed);
            Assert.Equal(1, r.Deleted);
            Assert.Equal(Tree(src), Tree(Ziel("Docs")));
            Assert.False(Directory.Exists(Ziel(@"Docs\neu")));
            Assert.Equal(new[] { "Docs/a.txt", "Docs/b.txt", "Docs/c.txt", "Docs/neu/y.txt", "Docs/x.txt" }, Sorted(r.CorrectedRels));
            Assert.Equal(5, r.Corrected);
            Assert.Equal(M1.ToUniversalTime(), File.GetLastWriteTimeUtc(Ziel(@"Docs\c.txt")));

            // im Protokoll als „am Ziel korrigiert“
            string log = BackupLog.Format(r);
            Assert.Contains(L.F("am Ziel korrigiert: {0}", 5), log);
            Assert.Contains(L.T("Am Ziel korrigiert:") + "\r\n  Docs/a.txt\r\n", log);
            Assert.Contains("\r\n  Docs/x.txt\r\n", log);

            var st = Letzter(job);
            Assert.Equal(new[] { "Docs/a.txt", "Docs/b.txt", "Docs/c.txt", "Docs/n.txt", "Docs/sub/d.txt" }, Keys(st));
            Assert.Equal(Sha("d neu, länger"), st.Files["Docs/sub/d.txt"].Hash);
            Assert.Equal(Sha("a"), st.Files["Docs/a.txt"].Hash);
            Assert.False(File.Exists(Path.Combine(StateDir(job), "abgleich.txt")));

            // nichts mehr abweichend: der nächste Abgleich korrigiert nichts
            var r3 = Run(job, 3, full: true);
            AssertOk(r3);
            Assert.Equal(0, r3.Corrected);
            Assert.DoesNotContain(L.F("am Ziel korrigiert: {0}", 0), BackupLog.Format(r3));
        }

        [Fact]
        public void Marker_OtherJob_Fails_ChangesNothing()
        {
            Src("a.txt", "eins", M1);
            var a = Job();
            a.Name = "Erster";
            AssertOk(Run(a, 1));

            string src2 = Path.Combine(dir.Path, "quelle2", "Andere");
            dir.Make(@"quelle2\Andere\x.txt", "fremd");
            var tb = SameFolder();
            var b = new BackupJob { Name = "Fremd", Hash = true };
            b.AddSource(src2);
            b.Targets.Add(tb);
            var ziel = Bytes(zielDir);
            var lokal = Bytes(Path.Combine(data, "stand", a.Id));

            foreach (bool full in new[] { false, true })
            {
                var r = BackupRunner.Run(b, tb, new RunOptions { MayClaim = true, Now = T(2), Full = full }, new Progress());
                Assert.Equal(BackupResult.Failed, r.Result);
                Assert.Equal(new[] { L.F("Der Zielordner gehört zum Job „{0}“ ({1}) – bitte einen eigenen Zielordner wählen.", "Erster", a.Id) }, r.Errors.ToArray());
                Assert.True(string.IsNullOrEmpty(r.Stamp));
                Assert.Null(BackupLog.WriteTarget(r, tb));
                Assert.Equal(ziel, Bytes(zielDir));
                Assert.Equal(lokal, Bytes(Path.Combine(data, "stand", a.Id)));
                Assert.False(File.Exists(Path.Combine(BackupPaths.TargetState(b.Id, tb.Id), "letzter.tsv.gz")));
            }

            // der eigene Auftrag arbeitet danach normal weiter
            Src("a.txt", "eins, geändert", M2);
            var r3 = Run(a, 3);
            AssertOk(r3);
            Assert.False(r3.Full);
            Assert.Equal(new[] { "Docs/", MarkerName }, RootEntries());
            Assert.Equal("eins, geändert", File.ReadAllText(Ziel(@"Docs\a.txt")));
        }

        [Fact]
        public void Marker_Unreadable_Fails_IsNeverOverwritten()
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "eins, geändert", M2);
            File.WriteAllText(Marker, "irgendwas\r\nanderes\r\n");
            var ziel = Bytes(zielDir);

            var r = Run(job, 2, full: true);
            Assert.Equal(BackupResult.Failed, r.Result);
            string shown = remote ? "/ziel/" + MarkerName : Marker;
            Assert.Equal(new[] { L.F("Die Verwaltungsdatei im Zielordner ist nicht lesbar: {0} ({1})", shown, L.T("unbekanntes Format")) }, r.Errors.ToArray());
            Assert.True(string.IsNullOrEmpty(r.Stamp));
            Assert.Equal(ziel, Bytes(zielDir));
            Assert.Equal(S(1), Letzter(job).Stamp);
        }

        [Fact]
        public void Marker_StampMismatch_FallsBackToFullRun()
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            string last = Path.Combine(StateDir(job), "letzter.tsv.gz");
            byte[] old = File.ReadAllBytes(last);
            Src("b.txt", "zwei", M2);
            AssertOk(Run(job, 2));

            // lokaler Stand von Lauf 1 (Datenordner aus einer alten Sicherung), am Ziel steht Lauf 2
            File.WriteAllBytes(last, old);
            File.WriteAllText(Ziel(@"Docs\x.txt"), "von Hand dazu");
            var r = Run(job, 3);
            Assert.True(r.Result == BackupResult.Warnings, "Ergebnis " + r.Result + ": " + string.Join(" | ", r.Errors));
            Assert.True(r.Full);
            Assert.Equal(new[] { L.T("Ziel passt nicht zum lokalen Stand – Abgleichlauf") }, r.Warnings.ToArray());
            Assert.Equal(Tree(src), Tree(Ziel("Docs")));            // Abgleich: x.txt entfernt
            Assert.Equal(S(3), Letzter(job).Stamp);
            Assert.Contains("stand=" + S(3) + "\r\n", File.ReadAllText(Marker));

            // Stempel in der Verwaltungsdatei leer (z. B. abgebrochener erster Lauf): ebenso Abgleich
            File.WriteAllText(Marker, File.ReadAllText(Marker).Replace("stand=" + S(3), "stand="), new UTF8Encoding(true));
            var r4 = Run(job, 4);
            Assert.True(r4.Full);
            Assert.Equal(new[] { L.T("Ziel passt nicht zum lokalen Stand – Abgleichlauf") }, r4.Warnings.ToArray());
            Assert.Contains("stand=" + S(4) + "\r\n", File.ReadAllText(Marker));

            // passt wieder: regulär
            var r5 = Run(job, 5);
            AssertOk(r5);
            Assert.False(r5.Full);
        }

        [Fact]
        public void DryRun_WritesNothing()
        {
            Src("a.txt", "eins", M1);
            Src(@"sub\b.txt", "zwei", M1);
            var job = Job();

            // leeres Ziel: keine Verwaltungsdatei, keine Ordner, kein lokaler Stand
            var r = Run(job, 1, dry: true);
            AssertOk(r);
            Assert.True(r.DryRun);
            Assert.True(r.Full);
            Assert.Equal(2, r.New);
            Assert.Equal(new[] { "+ Docs/a.txt", "+ Docs/sub/b.txt" }, Sorted(r.Planned));
            Assert.Empty(Directory.GetFileSystemEntries(zielDir));
            Assert.Null(BackupLog.WriteTarget(r, target));
            Assert.Empty(Directory.GetFileSystemEntries(zielDir));
            Assert.False(File.Exists(Path.Combine(StateDir(job), "letzter.tsv.gz")));

            // gebundenes Ziel: regulärer und Abgleich-Probelauf ändern nichts, auch nicht von Hand Abweichendes
            AssertOk(Run(job, 2));
            Src("a.txt", "eins, geändert", M2);
            File.Delete(Path.Combine(src, @"sub\b.txt"));
            Src("c.txt", "neu", M2);
            File.WriteAllText(Ziel(@"Docs\x.txt"), "von Hand dazu");
            var ziel = Bytes(zielDir);
            var lokal = Bytes(Path.Combine(data, "stand"));
            foreach (bool full in new[] { false, true })
            {
                var rd = Run(job, 3, full: full, dry: true);
                AssertOk(rd);
                Assert.Equal(full, rd.Full);
                // der Abgleich löscht auch, was am Ziel von Hand dazukam – der Probelauf sagt es (Erstlauf-Bestätigung)
                Assert.Equal(full ? new[] { "* Docs/a.txt", "+ Docs/c.txt", "- Docs/sub/b.txt", "- Docs/x.txt" }
                    : new[] { "* Docs/a.txt", "+ Docs/c.txt", "- Docs/sub/b.txt" }, Sorted(rd.Planned));
                Assert.Equal(full ? 2 : 1, rd.Deleted);
                Assert.Equal(ziel, Bytes(zielDir));
                Assert.Equal(lokal, Bytes(Path.Combine(data, "stand")));
            }
        }

        [Fact]
        public void SecondSourceAddedLater_NoRearrangement()
        {
            Src("a.txt", "eins", M1);
            Src(@"sub\b.txt", "zwei", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            var docs = Bytes(Ziel("Docs"));

            string s2 = Path.Combine(dir.Path, "q2", "Extra");
            dir.Make(@"q2\Extra\e.txt", "extra");
            dir.Make(@"q2\Extra\u\f.txt", "f");
            job.AddSource(s2);
            RunReport r;
            var calls = Calls(() => Run(job, 2), out r);
            AssertOk(r);
            Assert.False(r.Full);
            Assert.Equal(2, r.New);
            Assert.Equal(new[] { "Docs/", "Extra/", MarkerName }, RootEntries());
            Assert.Equal(docs, Bytes(Ziel("Docs")));                // am Ziel nichts umgeräumt
            Assert.Equal(Tree(s2), Tree(Ziel("Extra")));
            // Docs wurde nicht erneut übertragen
            Assert.DoesNotContain(calls, c => (c.StartsWith("copy ") || c.StartsWith("sync ")) && c.Contains(src));
            Assert.Equal(new[] { "Docs/a.txt", "Docs/sub/b.txt", "Extra/e.txt", "Extra/u/f.txt" }, Keys(Letzter(job)));
            Assert.Contains("\r\nquellen=Docs|Extra\r\n", File.ReadAllText(Marker));    // R24: beansprucht

            // Abgleich danach: nichts zu korrigieren
            var r3 = Run(job, 3, full: true);
            AssertOk(r3);
            Assert.Equal(0, r3.Corrected);
            Assert.Equal(docs, Bytes(Ziel("Docs")));
        }

        [Fact]
        public void RemovedSource_FolderIsRemovedFromMirror()
        {
            Src("a.txt", "a", M1);
            string s2 = Path.Combine(dir.Path, "q2", "Extra");
            dir.Make(@"q2\Extra\e.txt", "extra");
            dir.Make(@"q2\Extra\u\v\f.txt", "f");
            string s3 = Path.Combine(dir.Path, "q3", "Drei");
            dir.Make(@"q3\Drei\g.txt", "g");
            dir.Make(@"q3\Drei\w\h.txt", "h");
            var job = Job();
            job.AddSource(s2);
            job.AddSource(s3);
            AssertOk(Run(job, 1));
            Assert.Contains("\r\nquellen=Docs|Extra|Drei\r\n", File.ReadAllText(Marker));
            // fremde Dateien: in der Zielwurzel, in einem fremden Ordner und im Ordner einer Quelle
            File.WriteAllText(Ziel("fremd.txt"), "fremd");
            Directory.CreateDirectory(Ziel("Andere"));
            File.WriteAllText(Ziel(@"Andere\y.txt"), "fremd");
            File.WriteAllText(Ziel(@"Drei\w\fremd-drin.txt"), "fremd");

            // regulärer Lauf: Ordner der entfernten Quelle verschwindet ganz
            job.Sources.RemoveAll(x => x.Path == s2);
            var r = Run(job, 2);
            AssertOk(r);
            Assert.False(r.Full);
            Assert.Equal(2, r.Deleted);
            Assert.False(Directory.Exists(Ziel("Extra")));
            Assert.Equal(new[] { "Andere/", "Docs/", "Drei/", MarkerName, "fremd.txt" }, RootEntries());
            Assert.Equal(new[] { "Docs/a.txt", "Drei/g.txt", "Drei/w/h.txt" }, Keys(Letzter(job)));
            Assert.Contains("\r\nquellen=Docs|Drei\r\n", File.ReadAllText(Marker));     // entfernte Quelle nicht mehr beansprucht

            // Abgleich: nur die Dateien aus dem letzten Stand – die fremde Datei im Ordner bleibt
            job.Sources.RemoveAll(x => x.Path == s3);
            var r3 = Run(job, 3, full: true);
            AssertOk(r3);
            Assert.Equal(2, r3.Deleted);
            Assert.Equal(0, r3.Corrected);
            Assert.Equal(new Dictionary<string, string> { { "w/fremd-drin.txt", "fremd" } }, Tree(Ziel("Drei")));
            Assert.Equal(new[] { "Andere/", "Docs/", "Drei/", MarkerName, "fremd.txt" }, RootEntries());
            Assert.Equal("fremd", File.ReadAllText(Ziel("fremd.txt")));
            Assert.Equal("fremd", File.ReadAllText(Ziel(@"Andere\y.txt")));
            Assert.Equal(new[] { "Docs/a.txt" }, Keys(Letzter(job)));
            Assert.Contains("\r\nquellen=Docs\r\n", File.ReadAllText(Marker));
        }

        [Fact]
        public void ExcludedAndOnlineFiles_NotDeletedAtTarget()
        {
            Src("a.txt", "a", M1);
            Src("b.log", "protokoll", M1);
            string c = Src("cloud.txt", "gesichert", M1);
            Src("Thumbs.db", "quelle", M1);                         // Datenmüll: nie übertragen
            var job = Job();
            AssertOk(Run(job, 1));
            Assert.False(File.Exists(Ziel(@"Docs\Thumbs.db")));
            File.WriteAllText(Ziel(@"Docs\Thumbs.db"), "ziel");     // liegt am Ziel (z. B. von früher)

            // b.log jetzt ausgeschlossen, cloud.txt nur noch Platzhalter (die Cloud-Fassung ist inzwischen eine andere)
            job.Excludes.Add("*.log");
            Src("cloud.txt", "in der Cloud geändert", M2);
            SetOffline(c, true);

            var r = Run(job, 2);
            AssertOk(r);
            Assert.Equal(0, r.Deleted);
            Assert.Equal(1, r.Online);
            var r3 = Run(job, 3, full: true);
            AssertOk(r3);
            Assert.Equal(0, r3.Deleted);
            Assert.Equal(0, r3.Corrected);

            Assert.Equal("protokoll", File.ReadAllText(Ziel(@"Docs\b.log")));
            Assert.Equal("gesichert", File.ReadAllText(Ziel(@"Docs\cloud.txt")));
            Assert.Equal("ziel", File.ReadAllText(Ziel(@"Docs\Thumbs.db")));
            var st = Letzter(job);
            Assert.Equal(new[] { "Docs/a.txt", "Docs/b.log", "Docs/cloud.txt" }, Keys(st));
            Assert.False(st.Files["Docs/cloud.txt"].Online);
            Assert.Equal(Sha("gesichert"), st.Files["Docs/cloud.txt"].Hash);

            // in der Quelle gelöscht, aber weiter ausgeschlossen: bleibt auch dann (wie beim Abgleich über die Filterdatei)
            File.Delete(Path.Combine(src, "b.log"));
            AssertOk(Run(job, 4));
            Assert.Equal("protokoll", File.ReadAllText(Ziel(@"Docs\b.log")));
        }

        // ---------- zusätzliche Tests (Rulings R13, R23 und Randfälle) ----------

        // R23: erster Lauf (keine Verwaltungsdatei), am Ziel liegt schon ein nicht leerer Ordner mit dem Namen einer Quelle
        [Fact]
        public void FirstRun_SourceNamedFolderNotEmpty_Fails_ChangesNothing()
        {
            Src("a.txt", "eins", M1);
            Directory.CreateDirectory(Ziel(@"Docs\leer"));
            File.WriteAllText(Ziel(@"Docs\leer\fremd.txt"), "fremd");
            File.WriteAllText(Ziel("anderes.txt"), "anderes");
            var job = Job();
            var ziel = Bytes(zielDir);

            foreach (bool dry in new[] { false, true })
            {
                var r = Run(job, 1, dry: dry);
                Assert.Equal(BackupResult.Failed, r.Result);
                Assert.Equal(new[] { L.F("Im Zielordner gibt es schon einen Ordner mit dem Namen einer Quelle, und er ist nicht leer: {0} – bitte ihn leeren oder einen anderen Zielordner wählen.", "Docs") }, r.Errors.ToArray());
                Assert.True(string.IsNullOrEmpty(r.Stamp));
                Assert.Equal(ziel, Bytes(zielDir));
                Assert.False(File.Exists(Path.Combine(StateDir(job), "letzter.tsv.gz")));
            }

            // auch ein leerer Unterordner zählt als Inhalt; erst der leere Ordner ist frei
            File.Delete(Ziel(@"Docs\leer\fremd.txt"));
            Assert.Equal(BackupResult.Failed, Run(job, 2).Result);
            Directory.Delete(Ziel(@"Docs\leer"));
            Assert.Equal(new[] { "Docs/", "anderes.txt" }, RootEntries());

            // andere Namen in der Zielwurzel bleiben unberührt
            var r2 = Run(job, 3);
            AssertOk(r2);
            Assert.Equal("eins", File.ReadAllText(Ziel(@"Docs\a.txt")));
            Assert.Equal("anderes", File.ReadAllText(Ziel("anderes.txt")));
            Assert.True(File.Exists(Marker));
        }

        // R13: Abbruch beim Ersetzen der Verwaltungsdatei (gelöscht, .tmp noch nicht umbenannt) – die Bindung gilt weiter
        [Fact]
        public void Marker_OnlyTmpAfterCrash_BindingRecognised_RunProceeds()
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            File.Move(Marker, Marker + ".tmp");
            Src("a.txt", "eins, geändert", M2);

            var r = Run(job, 2);
            AssertOk(r);
            Assert.False(r.Full);                                   // Stempel aus der .tmp passt zum lokalen Stand
            Assert.Equal("eins, geändert", File.ReadAllText(Ziel(@"Docs\a.txt")));
            Assert.Equal(MarkerText(job, 2), File.ReadAllText(Marker));
            Assert.False(File.Exists(Marker + ".tmp"));
            Assert.Equal(new[] { "Docs/", MarkerName }, RootEntries());
        }

        [Fact]
        public void Regular_CaseOnlyRename_TargetGetsNewName()
        {
            Src("a.txt", "eins", M1);
            Src(@"sub\b.txt", "zwei", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            File.Move(Path.Combine(src, "a.txt"), Path.Combine(src, "zw.txt"));
            File.Move(Path.Combine(src, "zw.txt"), Path.Combine(src, "A.txt"));

            var r = Run(job, 2);
            AssertOk(r);
            Assert.False(r.Full);
            Assert.Equal(1, r.Changed);
            Assert.Equal(new[] { "A.txt", "sub" }, Sorted(Directory.GetFileSystemEntries(Ziel("Docs")).Select(Path.GetFileName)));
            Assert.Equal("eins", File.ReadAllText(Ziel(@"Docs\A.txt")));
            Assert.Equal(new[] { "Docs/A.txt", "Docs/sub/b.txt" }, Keys(Letzter(job)));
            Assert.Equal("Docs/A.txt", Letzter(job).Files["docs/a.txt"].Rel);
        }

        // Der Probelauf nennt jede Löschung des echten Laufs, auch die alte Schreibweise einer umbenannten Datei; Dateien, die nur
        // als Platzhalter bekannt waren, lagen nie am Ziel und zählen nicht. Danach löscht der echte Abgleich genau das Geplante.
        [Fact]
        public void DryRun_PlansEveryDeletion_OldSpelling_AndFullRunExtras()
        {
            Src("a.txt", "eins", M1);
            Src(@"sub\b.txt", "zwei", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            File.Move(Path.Combine(src, "a.txt"), Path.Combine(src, "zw.txt"));
            File.Move(Path.Combine(src, "zw.txt"), Path.Combine(src, "A.txt"));
            File.Delete(Path.Combine(src, @"sub\b.txt"));

            var rd = Run(job, 2, dry: true);
            AssertOk(rd);
            Assert.False(rd.Full);
            Assert.Equal(new[] { "* Docs/A.txt", "- Docs/a.txt", "- Docs/sub/b.txt" }, Sorted(rd.Planned));
            Assert.Equal(2, rd.Deleted);

            // Abgleich: auch von Hand am Ziel Hinzugefügtes; die neue Schreibweise ist dort keine Löschung (rclone passt sie an)
            AssertOk(Run(job, 3));
            File.WriteAllText(Ziel(@"Docs\x.txt"), "von Hand dazu");
            Directory.CreateDirectory(Ziel(@"Docs\leer\tiefer"));
            File.WriteAllText(Ziel(@"Docs\leer\tiefer\y.txt"), "auch von Hand");
            var rf = Run(job, 4, full: true, dry: true);
            AssertOk(rf);
            Assert.Equal(new[] { "- Docs/leer/tiefer/y.txt", "- Docs/x.txt" }, Sorted(rf.Planned));
            Assert.Equal(2, rf.Deleted);
            AssertOk(Run(job, 5, full: true));
            Assert.False(File.Exists(Ziel(@"Docs\x.txt")));
            Assert.False(File.Exists(Ziel(@"Docs\leer\tiefer\y.txt")));
            Assert.Equal("eins", File.ReadAllText(Ziel(@"Docs\A.txt")));
        }

        // Unterscheidet das Ziel die Schreibweise (wie Google Drive), gleicht rclone sync Namen genau ab: eine Datei, die es in der
        // Quelle nur in anderer Schreibweise gibt, löscht der Abgleich – der Probelauf muss sie zählen (Erstlauf-Bestätigung).
        // Nachgebildet mit einem alias-Remote auf das lokale Backend mit case_sensitive=true (meldet sich wie Drive als
        // case-sensitiv); der echte Abgleich läuft hier nicht (NTFS selbst unterscheidet die Schreibweise nicht).
        [Fact]
        public void FullDryRun_CaseSensitiveTarget_CountsOtherSpellingAsDeletion()
        {
            if (remote) return;   // eigenes Remote, ein Durchlauf genügt
            Src("Bericht.PDF", "eins", M1);
            var cs = new BackupTarget { Name = "Drive", Kind = TargetKind.GoogleDrive, Remote = "testcs", Path = "ziel", Mode = StoreMode.Mirror };
            TestRemote.Add("testcs", ":local,case_sensitive=true:" + dir.Path);
            var job = new BackupJob { Name = "Test", Hash = true };
            job.AddSource(src);
            job.Targets.Add(cs);
            Assert.False(new TargetFs(cs, Rclone.For(cs)).CaseInsensitive());
            Assert.True(new TargetFs(target, Rclone.For(target)).CaseInsensitive());
            AssertOk(BackupRunner.Run(job, cs, new RunOptions { MayClaim = true, Now = T(1) }, new Progress()));
            Assert.True(File.Exists(Ziel(@"Docs\Bericht.PDF")));
            File.Move(Path.Combine(src, "Bericht.PDF"), Path.Combine(src, "zw.pdf"));
            File.Move(Path.Combine(src, "zw.pdf"), Path.Combine(src, "bericht.pdf"));

            var rf = BackupRunner.Run(job, cs, new RunOptions { MayClaim = true, Now = T(2), Full = true, DryRun = true }, new Progress());
            AssertOk(rf);
            Assert.Contains("- Docs/Bericht.PDF", rf.Planned);
            Assert.Equal(1, rf.Deleted);
        }

        // Geänderte Datei in der Quelle gesperrt: Warnung, am Ziel bleibt die bisherige Fassung, der nächste Lauf holt es nach
        [Fact]
        public void Regular_LockedChangedFile_KeepsOldVersion_NextRunCopies()
        {
            Src("a.txt", "alt", M1);
            Src("b.txt", "weg", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            var alt = Letzter(job).Files["Docs/a.txt"];
            string a = Src("a.txt", "neu und länger", M2);
            File.Delete(Path.Combine(src, "b.txt"));
            Src("c.txt", "neu", M2);

            RunReport r;
            using (new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.None)) r = Run(job, 2);
            Assert.True(r.Result == BackupResult.Warnings, "Ergebnis " + r.Result + ": " + string.Join(" | ", r.Errors));
            Assert.Equal(new[] { L.F("Datei nicht übertragen: {0}", "Docs/a.txt") }, r.Warnings.ToArray());
            Assert.Equal("alt", File.ReadAllText(Ziel(@"Docs\a.txt")));
            Assert.False(File.Exists(Ziel(@"Docs\b.txt")));
            Assert.Equal("neu", File.ReadAllText(Ziel(@"Docs\c.txt")));
            var st = Letzter(job);
            Assert.Equal(new[] { "Docs/a.txt", "Docs/c.txt" }, Keys(st));
            Assert.Equal(alt.Size, st.Files["Docs/a.txt"].Size);    // bisherige Fassung bleibt im Stand
            Assert.Equal(alt.WriteTime, st.Files["Docs/a.txt"].WriteTime);
            Assert.Equal(alt.Hash, st.Files["Docs/a.txt"].Hash);

            var r3 = Run(job, 3);
            AssertOk(r3);
            Assert.Equal(1, r3.Changed);
            Assert.Equal(Tree(src), Tree(Ziel("Docs")));
            Assert.Equal(Sha("neu und länger"), Letzter(job).Files["Docs/a.txt"].Hash);
        }

        // R16: Anmeldung abgelaufen, von rclone einer Datei zugeordnet (über den gemeinsamen Call) – der Lauf endet sofort mit
        // dieser Fehlerart, nichts wird abgeschlossen; der nächste Lauf holt alles nach
        [Fact]
        public void Regular_AccountErrorOnFile_EndsRun_NextRunCompletes()
        {
            Src("a.txt", "a alt", M1);
            Src("b.txt", "b weg", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "a neu, länger", M2);
            File.Delete(Path.Combine(src, "b.txt"));

            const string msg = "couldn't fetch token: invalid_grant: maybe token expired? - try refreshing with \"rclone config reconnect test:\"";
            int hits = 0;
            BackupRunner.TestAfterCall = res =>
            {
                if (res.Args.Count < 3 || res.Args[0] != "copy" || !res.Args[2].EndsWith("Docs")) return res;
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
            Assert.Equal(1, hits);
            Assert.Equal(BackupResult.AuthExpired, r2.Result);
            Assert.Single(r2.Errors);
            Assert.StartsWith(RcloneErrors.Text(RcloneProblem.AuthExpired, target.Kind), r2.Errors[0]);
            Assert.Contains("invalid_grant", r2.Errors[0]);
            Assert.Contains("stand=" + S(1) + "\r\n", File.ReadAllText(Marker));   // nichts abgeschlossen
            Assert.Equal(S(1), Letzter(job).Stamp);

            var r3 = Run(job, 3);
            AssertOk(r3);
            Assert.False(r3.Full);
            Assert.Equal(Tree(src), Tree(Ziel("Docs")));
            Assert.Equal(new[] { "Docs/a.txt" }, Keys(Letzter(job)));
        }

        // Abgebrochener Abgleich: der nächste Lauf ist wieder ein Abgleich, die Verwaltungsdatei behält den alten Stempel
        [Fact]
        public void Full_Aborted_NextRunIsFullAgain()
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "eins, geändert", M2);
            File.WriteAllText(Ziel(@"Docs\x.txt"), "von Hand dazu");

            var r2 = Run(job, 2, full: true, failAfter: "sync");
            Assert.Equal(BackupResult.Failed, r2.Result);
            Assert.True(File.Exists(Path.Combine(StateDir(job), "abgleich.txt")));
            Assert.Equal(S(1), Letzter(job).Stamp);
            Assert.Contains("stand=" + S(1) + "\r\n", File.ReadAllText(Marker));

            var r3 = Run(job, 3);
            AssertOk(r3);
            Assert.True(r3.Full);
            Assert.Equal(Tree(src), Tree(Ziel("Docs")));
            Assert.False(File.Exists(Path.Combine(StateDir(job), "abgleich.txt")));
            Assert.Equal(S(3), Letzter(job).Stamp);
        }

        // ---------- Fix-Runde 1 (R24, R25, R26, Korrekturen bei Abbruch) ----------

        const string ClaimedMsg = "Im Zielordner gibt es schon einen Ordner mit dem Namen einer Quelle, und er ist nicht leer: {0} – bitte ihn leeren oder einen anderen Zielordner wählen.";

        // R24: später hinzugefügte Quelle, am Ziel liegt schon ein fremder, nicht leerer Ordner gleichen Namens (auch nur in
        // anderer Schreibweise) – der Lauf scheitert ohne Änderung; leer geräumt wird er beansprucht und gefüllt
        [Theory]
        [InlineData("Daten")]
        [InlineData("daten")]
        public void SourceAddedLater_ForeignFolderSameName_Fails_ChangesNothing(string foreign)
        {
            Src("a.txt", "a", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Directory.CreateDirectory(Ziel(foreign));
            File.WriteAllText(Path.Combine(Ziel(foreign), "fremd.txt"), "fremd");
            string s2 = Path.Combine(dir.Path, "q2", "Daten");
            dir.Make(@"q2\Daten\fremd.txt", "aus der Quelle");     // gleichnamige Datei: würde überschrieben
            job.AddSource(s2);
            Src("a.txt", "a geändert", M2);
            var ziel = Bytes(zielDir);
            var lokal = Bytes(Path.Combine(data, "stand"));

            foreach (bool full in new[] { false, true })
            {
                var r = Run(job, 2, full: full);
                Assert.Equal(BackupResult.Failed, r.Result);
                Assert.Equal(new[] { L.F(ClaimedMsg, "Daten") }, r.Errors.ToArray());
                Assert.Equal(ziel, Bytes(zielDir));
                Assert.Equal(lokal, Bytes(Path.Combine(data, "stand")));
            }

            Directory.Delete(Ziel(foreign), true);
            var r3 = Run(job, 3);
            AssertOk(r3);
            Assert.Equal("aus der Quelle", File.ReadAllText(Ziel(@"Daten\fremd.txt")));
            Assert.Equal("a geändert", File.ReadAllText(Ziel(@"Docs\a.txt")));
            Assert.Contains("\r\nquellen=Docs|Daten\r\n", File.ReadAllText(Marker));
        }

        // ---------- I5: halbe Dateien (*.csam-partial) bei lokalen Zielen ----------

        // Abbruch mitten in der Übertragung (copy im regulären Lauf, sync im Abgleich): rclone hinterlässt eine halbe Datei; der
        // Lauf räumt sie sofort weg, Spiegel-Leser sehen keinen Müll. Endet der Prozess hart (Aufräumen scheitert ebenso),
        // räumt der nächste Lauf zuerst auf. Cloud-Adressform: kein --partial-suffix (rclone lädt dort atomar hoch).
        [Theory]
        [InlineData("copy", false)]
        [InlineData("copy", true)]
        [InlineData("sync", false)]
        [InlineData("sync", true)]
        public void TransferCancelled_PartialFileRemoved(string verb, bool hardKill)
        {
            Src("a.txt", "a", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src(@"neu\tief\gross.bin", "groß", M2);
            var seen = new List<string>();
            string partial = Ziel(@"Docs\neu\tief\gross.bin.5eab9d55.csam-partial");
            BackupRunner.TestAfterCall = res =>
            {
                if (hardKill && res.Args.Count > 0 && res.Args[0] == "delete" && string.Join(" ", res.Args).Contains("--filter-from"))
                {
                    File.WriteAllText(partial, "halb");                                 // Aufräumen scheitert: Datei bleibt
                    return new RcloneResult { ExitCode = 1, Args = res.Args };
                }
                if (res.Args.Count < 3 || res.Args[0] != verb || !res.Args[2].EndsWith("Docs")) return res;
                seen.AddRange(res.Args);
                if (!remote)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(partial));
                    File.WriteAllText(partial, "halb");
                }
                return new RcloneResult { ExitCode = -1, Args = res.Args };
            };
            RunReport r2;
            try { r2 = Run(job, 2, full: verb == "sync"); }
            finally { BackupRunner.TestAfterCall = null; }
            Assert.True(r2.Cancelled);
            Assert.NotEmpty(seen);
            Assert.Equal(!remote, seen.Contains("--partial-suffix"));
            Assert.Equal(hardKill && !remote, File.Exists(partial));
            if (hardKill && !remote) Assert.True(File.Exists(Path.Combine(StateDir(job), "teildateien.txt")));

            var r3 = Run(job, 3);
            AssertOk(r3);
            Assert.Empty(Directory.GetFiles(zielDir, "*.csam-partial", SearchOption.AllDirectories));
            Assert.False(File.Exists(Path.Combine(StateDir(job), "teildateien.txt")));
            Assert.Equal(Tree(src), Tree(Ziel("Docs")));
            Assert.Equal(0, r3.Corrected);
        }

        // I2: Google Drive erlaubt zwei Ordner, deren Namen sich nur in der Schreibweise unterscheiden. Lieferte die Auflistung
        // der Zielwurzel zuerst ein leeres „docs“ und dann das fremde, nicht leere „Docs“, galt der Name als frei – rclone
        // glich danach in das fremde „Docs“ ab und löschte dessen Inhalt. Mehrfach vorhanden gilt der Name als belegt: Der
        // Lauf scheitert ohne Änderung. (Auflistung der Zielwurzel als aufgezeichnetes Muster wie lsjson-drive-doppelt.json.)
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Claim_SourceNameTwiceAtTarget_Fails_ChangesNothing(bool laterSource)
        {
            Src("a.txt", "a", M1);
            var job = Job();
            string q = "Docs";
            if (laterSource)
            {
                AssertOk(Run(job, 1));
                string s2 = Path.Combine(dir.Path, "q2", "Daten");
                dir.Make(@"q2\Daten\d.txt", "d");
                job.AddSource(s2);
                q = "Daten";
            }
            string json = File.ReadAllText(Path.Combine(TestEnv.RepoRoot, "tests", "Aitri.Resilienz.Tests", "Data", "lsjson-drive-doppelter-ordner.json"))
                .Replace("docs", q.ToLowerInvariant()).Replace("Docs", q);
            int hits = 0;
            BackupRunner.TestAfterCall = res =>
            {
                // die Auflistung der Zielwurzel ohne Unterordner (Claim)
                if (res.Args.Count != 3 || res.Args[0] != "lsjson" || res.Args[1] != "--no-mimetype" || !res.Args[2].EndsWith("ziel")) return res;
                hits++;
                return new RcloneResult { ExitCode = 0, StdOut = json, Args = res.Args };
            };
            var ziel = Bytes(zielDir);
            var lokal = Bytes(Path.Combine(data, "stand"));
            RunReport r;
            try { r = Run(job, 2); }
            finally { BackupRunner.TestAfterCall = null; }
            Assert.Equal(1, hits);
            Assert.True(r.Result == BackupResult.Failed, r.Result + ": " + string.Join(" | ", r.Errors.Concat(r.Warnings)));
            Assert.Equal(new[] { L.F("Im Zielordner gibt es mehrere Ordner mit dem Namen einer Quelle, nur in der Schreibweise verschieden: {0} – bitte sie zusammenführen oder einen anderen Zielordner wählen.", q) }, r.Errors.ToArray());
            Assert.True(string.IsNullOrEmpty(r.Stamp));
            Assert.Equal(ziel, Bytes(zielDir));
            if (laterSource) Assert.Equal(lokal, Bytes(Path.Combine(data, "stand")));
            else Assert.False(File.Exists(Path.Combine(StateDir(job), "letzter.tsv.gz")));
        }

        // R24: Abbruch nach dem Beanspruchen (vor bzw. nach dem Kopieren) – der eigene, halb gefüllte Ordner führt nie zu einer
        // falschen Ablehnung
        [Fact]
        public void SourceAddedLater_CrashAfterClaim_NextRunsProceed()
        {
            Src("a.txt", "a", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            string s2 = Path.Combine(dir.Path, "q2", "Extra");
            dir.Make(@"q2\Extra\e.txt", "extra");
            dir.Make(@"q2\Extra\u\f.txt", "f");
            job.AddSource(s2);

            var r2 = Run(job, 2, failAfter: "claim");
            Assert.Equal(BackupResult.Failed, r2.Result);
            string m = File.ReadAllText(Marker);
            Assert.Contains("\r\nstand=" + S(1) + "\r\nquellen=Docs|Extra\r\n", m);  // beansprucht, Lauf nicht abgeschlossen
            Assert.False(Directory.Exists(Ziel("Extra")));

            var r3 = Run(job, 3, failAfter: "copy");
            Assert.Equal(new[] { "FailAfter=copy" }, r3.Errors.ToArray());
            Assert.Equal(Tree(s2), Tree(Ziel("Extra")));             // eigener Ordner, Lauf nicht abgeschlossen

            var r4 = Run(job, 4);
            AssertOk(r4);
            Assert.False(r4.Full);
            Assert.Equal(Tree(s2), Tree(Ziel("Extra")));
            Assert.Equal(new[] { "Docs/a.txt", "Extra/e.txt", "Extra/u/f.txt" }, Keys(Letzter(job)));
            Assert.Equal(MarkerText(job, 4), File.ReadAllText(Marker));
        }

        // R24: ältere Verwaltungsdatei ohne "quellen=": vorhandene Ordner gelten als beansprucht
        [Fact]
        public void OlderMarkerWithoutSources_ExistingFoldersCountAsClaimed()
        {
            Src("a.txt", "a", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            string old = string.Join("\r\n", File.ReadAllText(Marker).Split("\r\n").Where(l => !l.StartsWith("quellen=")));
            File.WriteAllText(Marker, old, new UTF8Encoding(true));
            Directory.CreateDirectory(Ziel("Extra"));
            File.WriteAllText(Ziel(@"Extra\alt.txt"), "schon da");
            string s2 = Path.Combine(dir.Path, "q2", "Extra");
            dir.Make(@"q2\Extra\e.txt", "extra");
            job.AddSource(s2);
            Src("a.txt", "a geändert", M2);

            var r = Run(job, 2);
            AssertOk(r);
            Assert.False(r.Full);
            Assert.Equal("extra", File.ReadAllText(Ziel(@"Extra\e.txt")));
            Assert.Equal("a geändert", File.ReadAllText(Ziel(@"Docs\a.txt")));
            Assert.Equal(MarkerText(job, 2), File.ReadAllText(Marker));
        }

        // R25: ein Zielordner mit der Bindung einer Sicherung mit Zeitreise ist für einen Spiegel tabu (auch nur die .tmp)
        [Fact]
        public void TimeTravelBinding_MirrorFails_ChangesNothing()
        {
            Src("a.txt", "eins", M1);
            dir.Make(@"quelle2\Andere\x.txt", "andere");
            var tt = SameFolder();
            tt.Mode = StoreMode.TimeTravel;
            var b = new BackupJob { Name = "Zeitreise" };
            b.AddSource(Path.Combine(dir.Path, "quelle2", "Andere"));
            b.Targets.Add(tt);
            AssertOk(BackupRunner.Run(b, tt, new RunOptions { MayClaim = true, Now = T(1) }, new Progress()));

            var job = Job();
            string jobTxt = Ziel(@"_archivemanager\job.txt");
            string shown = remote ? "/ziel/_archivemanager/job.txt" : jobTxt;
            foreach (bool tmp in new[] { false, true })
            {
                if (tmp) File.Move(jobTxt, jobTxt + ".tmp");
                var ziel = Bytes(zielDir);
                var r = Run(job, 2);
                Assert.Equal(BackupResult.Failed, r.Result);
                Assert.Equal(new[] { L.F("Im Zielordner liegt eine Sicherung mit Zeitreise ({0}) – bitte einen eigenen Zielordner wählen.", shown) }, r.Errors.ToArray());
                Assert.True(string.IsNullOrEmpty(r.Stamp));
                Assert.Equal(ziel, Bytes(zielDir));
                Assert.False(File.Exists(Marker));
            }
        }

        // Zeitreise-Ordner ohne job.txt (ein Lauf der Stufe 1, der vor dem Schreiben der Bindung endete, oder eine von Hand
        // entfernte job.txt): Ein Spiegel darf ihn nicht beanspruchen – erkannt an _archivemanager bzw. aktuell + versionen.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TimeTravelFolderWithoutJobTxt_MirrorFails_ChangesNothing(bool meta)
        {
            Src("a.txt", "eins", M1);
            Directory.CreateDirectory(Ziel(@"aktuell\Andere"));
            File.WriteAllText(Ziel(@"aktuell\Andere\x.txt"), "andere");
            Directory.CreateDirectory(Ziel(meta ? @"_archivemanager\staende" : "versionen"));
            string name = meta ? "_archivemanager" : "aktuell";
            string shown = remote ? "/ziel/" + name : Ziel(name);
            var ziel = Bytes(zielDir);

            var r = Run(Job(), 1);
            Assert.Equal(BackupResult.Failed, r.Result);
            Assert.Equal(new[] { L.F("Im Zielordner liegt eine Sicherung mit Zeitreise ({0}) – bitte einen eigenen Zielordner wählen.", shown) }, r.Errors.ToArray());
            Assert.True(string.IsNullOrEmpty(r.Stamp));
            Assert.Equal(ziel, Bytes(zielDir));
            Assert.False(File.Exists(Marker));
        }

        // Ein Ordner „aktuell“ allein ist keine Sicherung mit Zeitreise: Der Spiegel läuft (den fremden Ordner fasst er nie an)
        [Fact]
        public void FolderNamedAktuellAlone_MirrorRuns()
        {
            Src("a.txt", "eins", M1);
            Directory.CreateDirectory(Ziel("aktuell"));
            File.WriteAllText(Ziel(@"aktuell\fremd.txt"), "fremd");
            AssertOk(Run(Job(), 1));
            Assert.True(File.Exists(Marker));
            Assert.Equal("fremd", File.ReadAllText(Ziel(@"aktuell\fremd.txt")));
            Assert.Equal("eins", File.ReadAllText(Ziel(@"Docs\a.txt")));
        }

        // R25: ein Spiegel-Ordner ist für eine Sicherung mit Zeitreise tabu (auch nur die .tmp der Verwaltungsdatei)
        [Fact]
        public void MirrorBinding_TimeTravelFails_ChangesNothing()
        {
            Src("a.txt", "eins", M1);
            AssertOk(Run(Job(), 1));
            dir.Make(@"quelle2\Andere\x.txt", "andere");
            var tt = SameFolder();
            tt.Mode = StoreMode.TimeTravel;
            var b = new BackupJob { Name = "Zeitreise" };
            b.AddSource(Path.Combine(dir.Path, "quelle2", "Andere"));
            b.Targets.Add(tt);
            string shown = remote ? "/ziel/" + MarkerName : Marker;
            foreach (bool tmp in new[] { false, true })
            {
                if (tmp) File.Move(Marker, Marker + ".tmp");
                var ziel = Bytes(zielDir);
                var r = BackupRunner.Run(b, tt, new RunOptions { MayClaim = true, Now = T(2) }, new Progress());
                Assert.Equal(BackupResult.Failed, r.Result);
                Assert.Equal(new[] { L.F("Der Zielordner ist ein Spiegel ({0}) – bitte einen eigenen Zielordner wählen.", shown) }, r.Errors.ToArray());
                Assert.Null(BackupLog.WriteTarget(r, tt));
                Assert.Equal(ziel, Bytes(zielDir));
            }
        }

        // R26: ein Quellname, der kein einzelner Ordnername ist, scheitert vor jedem Zugriff aufs Ziel (sonst ginge der
        // Abgleich in die Zielwurzel oder darüber)
        [Theory]
        [InlineData("..")]
        [InlineData(".")]
        [InlineData("a/b")]
        [InlineData(@"a\b")]
        [InlineData(" ")]
        [InlineData("_ArchiveManager-Spiegel.txt")]
        [InlineData("_archivemanager-spiegel.txt.TMP")]
        public void InvalidSourceName_FailsBeforeAnyTargetAccess(string name)
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "eins, geändert", M2);
            job.Sources[0].Name = name;
            var ziel = Bytes(zielDir);
            var quelle = Bytes(Path.Combine(dir.Path, "quelle"));
            var oben = Sorted(Directory.GetFileSystemEntries(dir.Path).Select(Path.GetFileName));
            RunReport r;
            var calls = Calls(() => Run(job, 2), out r);
            Assert.Equal(BackupResult.Failed, r.Result);
            Assert.Equal(new[] { L.F("Der Name der Quelle „{0}“ ist als Ordnername am Ziel nicht zulässig – bitte die Quelle im Auftrag entfernen und neu hinzufügen.", name) }, r.Errors.ToArray());
            Assert.Empty(calls);
            Assert.True(string.IsNullOrEmpty(r.Stamp));
            Assert.Equal(ziel, Bytes(zielDir));
            // auch nichts neben dem Zielordner (dessen Elternordner enthält hier die Quelle)
            Assert.Equal(quelle, Bytes(Path.Combine(dir.Path, "quelle")));
            Assert.Equal(oben, Sorted(Directory.GetFileSystemEntries(dir.Path).Select(Path.GetFileName)));
        }

        // R27: zwei Quellen mit demselben Namen (ohne Groß-/Kleinschreibung) teilten sich einen Ordner am Ziel – jeder Abgleich
        // löschte die Dateien der anderen. Der Lauf scheitert vor jedem Zugriff aufs Ziel.
        [Fact]
        public void DuplicateSourceNames_FailBeforeAnyTargetAccess()
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            dir.Make(@"q2\Andere\b.txt", "zwei");
            job.AddSource(Path.Combine(dir.Path, "q2", "Andere")).Name = "docs";
            var ziel = Bytes(zielDir);
            var lokal = Bytes(Path.Combine(data, "stand"));
            RunReport r;
            var calls = Calls(() => Run(job, 2, full: true), out r);
            Assert.Equal(BackupResult.Failed, r.Result);
            Assert.Equal(new[] { L.F("Zwei Quellen haben denselben Namen „{0}“ – bitte eine davon im Auftrag entfernen und neu hinzufügen.", "docs") }, r.Errors.ToArray());
            Assert.Empty(calls);
            Assert.True(string.IsNullOrEmpty(r.Stamp));
            Assert.Equal(ziel, Bytes(zielDir));
            Assert.Equal(lokal, Bytes(Path.Combine(data, "stand")));
        }

        // Korrekturen gehen bei einem Abbruch nicht verloren: Der Abgleich der zweiten Quelle scheitert – die Korrekturen der
        // ersten und die, die rclone bei der zweiten bis zum Fehler schon gemacht hat, stehen im Bericht dieses Laufs
        [Fact]
        public void Full_SecondSourceSyncFails_CorrectionsAreReported()
        {
            Src("a.txt", "a", M1);
            string s2 = Path.Combine(dir.Path, "q2", "Extra");
            dir.Make(@"q2\Extra\e.txt", "extra");
            var job = Job();
            job.AddSource(s2);
            AssertOk(Run(job, 1));
            File.WriteAllText(Ziel(@"Docs\a.txt"), "von Hand geändert, länger");
            File.WriteAllText(Ziel(@"Extra\x.txt"), "von Hand dazu");

            BackupRunner.TestAfterCall = res =>
            {
                if (res.Args.Count < 3 || res.Args[0] != "sync" || !res.Args[2].EndsWith("Extra")) return res;
                var f = new RcloneResult { ExitCode = 1 };
                f.Errors.Add("Verbindung unterbrochen");
                f.ErrorEntries.Add(new KeyValuePair<string, string>("", "Verbindung unterbrochen"));
                f.Actions.AddRange(res.Actions);                     // was rclone bis zum Fehler getan hat
                return f;
            };
            RunReport r;
            try { r = Run(job, 2, full: true); }
            finally { BackupRunner.TestAfterCall = null; }
            Assert.Equal(BackupResult.Failed, r.Result);
            Assert.Equal(new[] { "Docs/a.txt", "Extra/x.txt" }, Sorted(r.CorrectedRels));
            Assert.Equal(2, r.Corrected);
            string log = BackupLog.Format(r);
            Assert.Contains(L.F("am Ziel korrigiert: {0}", 2), log);
            Assert.Contains("\r\n  Docs/a.txt\r\n", log);
            Assert.Contains("\r\n  Extra/x.txt\r\n", log);
            Assert.Contains("stand=" + S(1) + "\r\n", File.ReadAllText(Marker));

            // der nächste Lauf gleicht ab und findet nichts mehr
            var r3 = Run(job, 3);
            AssertOk(r3);
            Assert.True(r3.Full);
            Assert.Equal(0, r3.Corrected);
        }
    }
}
