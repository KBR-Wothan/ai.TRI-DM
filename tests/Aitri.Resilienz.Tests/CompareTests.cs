using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>
    /// Vergleichsansicht (Spec 5.7): Einteilung der Zustände (Build), der richtige Teil am Ziel je Ablageart, eine Auflistung
    /// je Quelle, Sperre, und „Kopie holen“ (nie in Quelle oder Ziel, nie überschreiben, Quelle und Ziel bleiben unverändert).
    /// Die Läufe vorher sind echte Läufe (Task 5/6) auf ein lokales Ziel bzw. ein alias-Remote "test:ziel".
    /// </summary>
    [Collection("BackupPaths")]
    public class CompareTests : IDisposable
    {
        readonly TestDir dir = new TestDir();
        readonly string src, src2, zielDir, data, holen, lang;

        public CompareTests()
        {
            src = Path.Combine(dir.Path, "quelle", "Docs");
            src2 = Path.Combine(dir.Path, "quelle2", "Fotos");
            zielDir = Path.Combine(dir.Path, "ziel");
            data = Path.Combine(dir.Path, "daten");
            holen = Path.Combine(dir.Path, "holen");
            Directory.CreateDirectory(src);
            Directory.CreateDirectory(src2);
            Directory.CreateDirectory(zielDir);
            BackupPaths.DataDirOverride = data;
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
            lang = Aitri.L.Current;
        }

        public void Dispose()
        {
            Aitri.L.Init(lang);
            BackupRunner.TestAfterCall = null;
            BackupRunner.TestLister = null;
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            dir.Dispose();
        }

        // ---------- Helfer ----------

        static readonly DateTime M1 = new DateTime(2025, 1, 1, 12, 0, 0), M2 = new DateTime(2025, 2, 1, 12, 0, 0);
        static DateTime T(int n) { return new DateTime(2026, 7, 1, 10, 0, 0).AddSeconds(n); }

        BackupTarget Target(bool remote, StoreMode mode)
        {
            var t = remote ? TestRemote.Create(dir.Path, "ziel") : new BackupTarget { Name = "Lokal", Path = zielDir };
            t.Mode = mode;
            return t;
        }

        BackupJob Job(BackupTarget t, params string[] sources)
        {
            var j = new BackupJob { Name = "Test", Hash = true };
            foreach (var s in sources.Length == 0 ? new[] { src } : sources) j.AddSource(s);
            j.Targets.Add(t);
            return j;
        }

        static void Make(string root, string rel, string content, DateTime mtime)
        {
            string full = Path.Combine(root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, content);
            File.SetLastWriteTime(full, mtime);
        }

        static void Backup(BackupJob job, BackupTarget t, int now)
        {
            var r = BackupRunner.Run(job, t, new RunOptions { Now = T(now) }, new Progress());
            Assert.True(r.Result == BackupResult.Ok, "Lauf: " + r.Result + ": " + string.Join(" | ", r.Errors.Concat(r.Warnings)));
        }

        // Alle Dateien und Ordner unterhalb eines Ordners, Dateien byteweise mit Änderungszeit (Pfad relativ, '/')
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

        static IndexEntry S(string rel, long size, DateTime t, bool online = false)
        {
            return new IndexEntry { Rel = rel, Size = size, WriteTime = t.ToFileTimeUtc(), Hash = "", Online = online };
        }

        static Dictionary<string, TargetEntry> D(params (string Rel, long Size, DateTime Time)[] items)
        {
            var d = new Dictionary<string, TargetEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var i in items) d[i.Rel] = new TargetEntry { Rel = i.Rel, Size = i.Size, WriteTime = i.Time.ToFileTimeUtc() };
            return d;
        }

        static CompareResult Build(List<IndexEntry> s, Dictionary<string, TargetEntry> d, ExcludeRules rules = null,
            List<string> online = null, List<string> unreadable = null)
        {
            return TargetCompare.Build(s, online ?? new List<string>(), unreadable ?? new List<string>(), d, rules ?? new ExcludeRules(null, false, null));
        }

        static CompareEntry E(CompareResult r, string dirRel, string name)
        {
            var hits = r.Dir(dirRel).Where(e => e.Name == name).ToList();
            Assert.True(hits.Count == 1, "Eintrag " + dirRel + "/" + name + ": " + hits.Count + " Treffer; im Ordner: " + string.Join(", ", r.Dir(dirRel).Select(e => e.Name)));
            return hits[0];
        }

        static string[] Names(CompareResult r, string dirRel)
        {
            return r.Dir(dirRel).Select(e => e.Name).ToArray();
        }

        // ---------- Einteilung (Build) ----------

        [Fact]
        public void Build_ClassifiesSameOnlySourceOnlyTargetDifferent()
        {
            var s = new List<IndexEntry>
            {
                S("Docs/gleich.txt", 10, M1), S("Docs/groesse.txt", 10, M1), S("Docs/zeit1.txt", 10, M1),
                S("Docs/zeit3.txt", 10, M1), S("Docs/neu.txt", 5, M1),
            };
            var d = D(("Docs/gleich.txt", 10, M1), ("Docs/groesse.txt", 11, M1), ("Docs/zeit1.txt", 10, M1.AddSeconds(1)),
                ("Docs/zeit3.txt", 10, M1.AddSeconds(3)), ("Docs/alt.txt", 7, M1));
            var r = Build(s, d);

            Assert.Equal(TargetCompareState.Same, E(r, "Docs", "gleich.txt").State);
            Assert.Equal(TargetCompareState.Same, E(r, "Docs", "zeit1.txt").State);          // Zeit +1 s: innerhalb der Toleranz
            Assert.Equal(TargetCompareState.Different, E(r, "Docs", "groesse.txt").State);   // Größe ungleich
            Assert.Equal(TargetCompareState.Different, E(r, "Docs", "zeit3.txt").State);     // Zeit +3 s: verschieden
            var neu = E(r, "Docs", "neu.txt");
            Assert.Equal(TargetCompareState.OnlySource, neu.State);
            Assert.True(neu.InSource && !neu.InTarget);
            Assert.Equal(5, neu.SrcSize);
            var alt = E(r, "Docs", "alt.txt");
            Assert.Equal(TargetCompareState.OnlyTarget, alt.State);
            Assert.True(!alt.InSource && alt.InTarget);
            Assert.Equal(7, alt.DstSize);
            var g = E(r, "Docs", "groesse.txt");
            Assert.Equal(10, g.SrcSize);
            Assert.Equal(11, g.DstSize);
            Assert.Equal(M1.ToFileTimeUtc(), g.SrcTime);

            Assert.Equal(2, r.Same);
            Assert.Equal(2, r.Different);
            Assert.Equal(1, r.OnlySource);
            Assert.Equal(1, r.OnlyTarget);
            // Wurzel: die Quelle als Ordner mit der Zahl der Unterschiede darunter
            var root = r.Dir("").Single();
            Assert.Equal("Docs", root.Name);
            Assert.True(root.IsDir);
            Assert.Equal(4, root.Diffs);
        }

        [Fact]
        public void Build_FolderCountsDiffsBelow()
        {
            var s = new List<IndexEntry> { S("Docs/a/b/c.txt", 10, M1), S("Docs/a/x.txt", 3, M1), S("Docs/d.txt", 1, M1) };
            var d = D(("Docs/a/b/c.txt", 12, M1), ("Docs/a/x.txt", 3, M1), ("Docs/d.txt", 1, M1));
            var r = Build(s, d);

            var a = E(r, "Docs", "a");
            Assert.True(a.IsDir);
            Assert.Equal(1, a.Diffs);
            Assert.True(a.InSource && a.InTarget);
            Assert.Equal(1, E(r, "Docs/a", "b").Diffs);
            Assert.Equal(TargetCompareState.Different, E(r, "Docs/a/b", "c.txt").State);
            Assert.Equal(0, E(r, "Docs", "d.txt").Diffs);
            Assert.Equal(1, r.Dir("").Single().Diffs);
            Assert.Equal(1, r.Different);
            Assert.Equal(2, r.Same);
            // Ordner zuerst, ohne Groß-/Kleinschreibung erreichbar
            Assert.Equal(new[] { "b", "x.txt" }, Names(r, "Docs/a"));
            Assert.Equal(new[] { "c.txt" }, Names(r, "docs/A/B"));
            Assert.Empty(r.Dir("Docs/gibtsnicht"));
        }

        [Fact]
        public void Build_TargetOnlyExcludedFile_IsExcluded_NotCounted()
        {
            var rules = new ExcludeRules(new[] { "*.tmp", "cache/" }, true, null);
            var s = new List<IndexEntry> { S("Docs/a.txt", 1, M1) };
            var d = D(("Docs/a.txt", 1, M1), ("Docs/temp.tmp", 5, M1), ("Docs/sub/Thumbs.db", 9, M1),
                ("Docs/cache/x.bin", 4, M1), ("Docs/sub/echt.txt", 2, M1));
            var r = Build(s, d, rules);

            Assert.Equal(TargetCompareState.Excluded, E(r, "Docs", "temp.tmp").State);
            Assert.Equal(TargetCompareState.Excluded, E(r, "Docs/sub", "Thumbs.db").State);     // Systemmüll
            Assert.Equal(TargetCompareState.Excluded, E(r, "Docs", "cache").State);             // Ordnermuster
            Assert.Equal(TargetCompareState.Excluded, E(r, "Docs/cache", "x.bin").State);       // alles darunter
            Assert.Equal(TargetCompareState.OnlyTarget, E(r, "Docs/sub", "echt.txt").State);
            Assert.Equal(1, r.OnlyTarget);
            Assert.Equal(0, r.Different);
            Assert.Equal(0, r.OnlySource);
            Assert.Equal(1, r.Same);
            Assert.Equal(1, r.Dir("").Single().Diffs);
            Assert.Equal(1, E(r, "Docs", "sub").Diffs);
            Assert.Equal(0, E(r, "Docs", "cache").Diffs);
        }

        [Fact]
        public void Build_OnlinePlaceholder_IsOnlineOnly_NotCounted()
        {
            var s = new List<IndexEntry> { S("Docs/a.txt", 1, M1), S("Docs/wolke.docx", 100, M2, online: true) };
            var d = D(("Docs/a.txt", 1, M1), ("Docs/wolke.docx", 90, M1));
            var r = Build(s, d, online: new List<string> { "Docs/wolke.docx", "Docs/wolke2.docx" });

            var w = E(r, "Docs", "wolke.docx");
            Assert.Equal(TargetCompareState.OnlineOnly, w.State);
            Assert.True(w.InSource && w.InTarget);
            Assert.Equal(TargetCompareState.OnlineOnly, E(r, "Docs", "wolke2.docx").State);   // nur als Platzhalter gemeldet
            Assert.Equal(0, r.Different);
            Assert.Equal(0, r.OnlySource);
            Assert.Equal(0, r.OnlyTarget);
            Assert.Equal(1, r.Same);
            Assert.Equal(0, r.Dir("").Single().Diffs);
        }

        [Fact]
        public void Build_UnreadableSourceFolder_TargetEntriesNotOnlyTarget()
        {
            var s = new List<IndexEntry> { S("Docs/a.txt", 1, M1) };
            var d = D(("Docs/a.txt", 1, M1), ("Docs/geheim/x.txt", 3, M1), ("Docs/geheim/sub/y.txt", 4, M1),
                ("Docs/frei.txt", 2, M1), ("Fotos/b.jpg", 5, M1));
            // ein Ordner der Quelle Docs und die ganze Quelle Fotos sind nicht lesbar
            var r = Build(s, d, unreadable: new List<string> { "Docs/geheim/", "Fotos/" });

            Assert.NotEqual(TargetCompareState.OnlyTarget, E(r, "Docs/geheim", "x.txt").State);
            Assert.NotEqual(TargetCompareState.OnlyTarget, E(r, "Docs/geheim/sub", "y.txt").State);
            Assert.NotEqual(TargetCompareState.OnlyTarget, E(r, "Docs", "geheim").State);
            Assert.NotEqual(TargetCompareState.OnlyTarget, E(r, "Fotos", "b.jpg").State);
            Assert.Equal(0, E(r, "Docs", "geheim").Diffs);
            Assert.Equal(TargetCompareState.OnlyTarget, E(r, "Docs", "frei.txt").State);
            Assert.Equal(1, r.OnlyTarget);
            Assert.Equal(0, E(r, "", "Fotos").Diffs);
            Assert.True(E(r, "Docs/geheim", "x.txt").InTarget);   // bleibt sichtbar (und lässt sich holen)
        }

        [Fact]
        public void Texts_StateOnItsSide_FilterHidesOnlySame()
        {
            var s = new List<IndexEntry> { S("Docs/gleich.txt", 1, M1), S("Docs/neu.txt", 1, M1), S("Docs/a/x.txt", 1, M1), S("Docs/b/y.txt", 1, M1) };
            var d = D(("Docs/gleich.txt", 1, M1), ("Docs/alt.tmp", 1, M1), ("Docs/a/x.txt", 2, M1), ("Docs/b/y.txt", 1, M1));
            var r = Build(s, d, new ExcludeRules(new[] { "*.tmp" }, false, null));

            // „nur Quelle“ links, „ausgeschlossen“ rechts, Unterschiede eines Ordners auf seiner Seite
            Assert.NotEqual("", TargetCompare.StateText(E(r, "Docs", "neu.txt"), false));
            Assert.Equal("", TargetCompare.StateText(E(r, "Docs", "neu.txt"), true));
            Assert.Equal("", TargetCompare.StateText(E(r, "Docs", "alt.tmp"), false));
            Assert.NotEqual("", TargetCompare.StateText(E(r, "Docs", "alt.tmp"), true));
            Assert.Contains("1", TargetCompare.StateText(E(r, "Docs", "a"), false));
            // „Nur Unterschiede“: gleiche Dateien und Ordner ohne Unterschiede fallen weg, Ausgeschlossenes bleibt sichtbar
            var shown = r.Dir("Docs").Where(e => TargetCompare.Shown(e, false)).Select(e => e.Name).ToArray();
            Assert.Equal(new[] { "a", "alt.tmp", "neu.txt" }, shown);
            Assert.Equal(5, r.Dir("Docs").Count(e => TargetCompare.Shown(e, true)));
            Assert.Equal(L.F("{0} gleich", "2") + " · " + L.F("{0} nur Quelle", "1") + " · " + L.F("{0} nur Ziel", "0") + " · "
                + L.F("{0} verschieden", "1") + " · " + L.F("{0} ausgeschlossen", "1"), TargetCompare.Counts(r));
            // „Kopie holen“: nur, was am Ziel liegt
            r.Fetchable("Docs", new[] { "a", "neu.txt", "gleich.txt" }, out int files, out long bytes);
            Assert.Equal(2, files);
            Assert.Equal(3, bytes);
            // neue Namen, nie überschreiben
            Assert.Equal("a (2).txt", TargetCompare.Numbered("a.txt", 2, false));
            Assert.Equal("LIES (3)", TargetCompare.Numbered("LIES", 3, false));
            Assert.Equal(".profil (2)", TargetCompare.Numbered(".profil", 2, false));
            Assert.Equal("v1.2 (2)", TargetCompare.Numbered("v1.2", 2, true));
        }

        // ---------- Einlesen (Run) ----------

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Run_TimeTravel_ComparesAktuell_IgnoresVersionenAndAdmin(bool remote)
        {
            var t = Target(remote, StoreMode.TimeTravel);
            var job = Job(t);
            Make(src, "a.txt", "a v1", M1);
            Make(src, @"sub\b.txt", "b", M1);
            Make(src, "c.txt", "c", M1);
            Backup(job, t, 1);
            Make(src, "a.txt", "a v2 länger", M2);
            Backup(job, t, 2);
            Assert.True(Directory.EnumerateFiles(Path.Combine(zielDir, "versionen"), "*", SearchOption.AllDirectories).Any());
            Assert.True(File.Exists(Path.Combine(zielDir, "LIESMICH.txt")));
            // genau eine Änderung in der Quelle
            Make(src, "c.txt", "c geändert", M2);
            var vorher = Bytes(zielDir);

            var r = TargetCompare.Run(job, t, new Progress());

            Assert.Equal(1, r.Different);
            Assert.Equal(0, r.OnlySource);
            Assert.Equal(0, r.OnlyTarget);
            Assert.Equal(2, r.Same);
            Assert.Equal(TargetCompareState.Different, E(r, "Docs", "c.txt").State);
            Assert.Equal(new[] { "Docs" }, Names(r, ""));
            Assert.Equal(new[] { "sub", "a.txt", "c.txt" }, Names(r, "Docs"));
            Assert.Empty(r.Warnings);
            Assert.True(r.Taken > DateTime.Now.AddMinutes(-5));
            Assert.Equal(vorher, Bytes(zielDir));                  // liest nur
            Assert.False(BackupRunLock.IsHeld());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Run_Mirror_ComparesSourceFolder_IgnoresMarkerFile(bool remote)
        {
            var t = Target(remote, StoreMode.Mirror);
            var job = Job(t);
            Make(src, "a.txt", "a v1", M1);
            Make(src, @"sub\b.txt", "b", M1);
            Backup(job, t, 1);
            Assert.True(File.Exists(Path.Combine(zielDir, "_ArchiveManager-Spiegel.txt")));
            File.WriteAllText(Path.Combine(zielDir, "_ArchiveManager-Spiegel.txt.tmp"), "Rest eines abgebrochenen Schreibens");
            Make(src, "a.txt", "a v2 länger", M2);
            var vorher = Bytes(zielDir);

            var r = TargetCompare.Run(job, t, new Progress());

            Assert.Equal(1, r.Different);
            Assert.Equal(1, r.Same);
            Assert.Equal(0, r.OnlyTarget);
            Assert.Equal(0, r.OnlySource);
            Assert.Equal(new[] { "Docs" }, Names(r, ""));
            Assert.Equal(new[] { "sub", "a.txt" }, Names(r, "Docs"));
            Assert.Equal(vorher, Bytes(zielDir));
        }

        [Fact]
        public void Run_OneListingPerSource()
        {
            var t = Target(false, StoreMode.TimeTravel);
            var job = Job(t, src, src2);
            Make(src, "a.txt", "a", M1);
            Make(src, @"x\y\z.txt", "z", M1);
            Make(src2, "b.jpg", "b", M1);
            Backup(job, t, 1);

            var calls = new List<string>();
            BackupRunner.TestAfterCall = res => { lock (calls) calls.Add(string.Join(" ", res.Args)); return res; };
            var r = TargetCompare.Run(job, t, new Progress());
            Aitri.L.Init(lang);
            BackupRunner.TestAfterCall = null;

            Assert.Equal(3, r.Same);
            Assert.Equal(new[] { "Docs", "Fotos" }, Names(r, ""));   // Quellen in der Reihenfolge des Auftrags
            Assert.Single(r.Dir("Fotos"));
            // je Quelle genau eine rekursive Auflistung, dazu die Prüfung des Ziels
            var lists = calls.Where(c => c.StartsWith("lsjson ") && c.Split(' ').Contains("-R")).ToList();
            Assert.Equal(2, lists.Count);
            Assert.Contains(lists, c => c.Contains(Path.Combine(zielDir, "aktuell", "Docs")));
            Assert.Contains(lists, c => c.Contains(Path.Combine(zielDir, "aktuell", "Fotos")));
            Assert.Equal(1 + job.Sources.Count, calls.Count);
        }

        [Fact]
        public void Run_WhileLockHeld_Throws_ChangesNothing()
        {
            var t = Target(false, StoreMode.TimeTravel);
            var job = Job(t);
            Make(src, "a.txt", "a", M1);
            Backup(job, t, 1);
            Make(src, "a.txt", "a geändert", M2);
            var ziel = Bytes(zielDir);
            var quelle = Bytes(src);
            var lokal = Bytes(Path.Combine(data, "stand"));
            int calls = 0;
            BackupRunner.TestAfterCall = res => { System.Threading.Interlocked.Increment(ref calls); return res; };

            using (var held = BackupRunLock.TryAcquire())
            {
                Assert.NotNull(held);
                var ex = Assert.Throws<TargetException>(() => TargetCompare.Run(job, t, new Progress()));
                Assert.Equal(BackupStatus.BackupRunningText, ex.Message);
                var ex2 = Assert.Throws<TargetException>(() => TargetCompare.Fetch(job, t, "Docs", new[] { "a.txt" }, holen, new Progress()));
                Assert.Equal(BackupStatus.BackupRunningText, ex2.Message);
            }
            Assert.Equal(0, calls);
            Assert.Equal(ziel, Bytes(zielDir));
            Assert.Equal(quelle, Bytes(src));
            Assert.Equal(lokal, Bytes(Path.Combine(data, "stand")));
            Assert.Empty(Bytes(holen));
            Assert.False(BackupRunLock.IsHeld());
        }

        [Fact]
        public void Run_HoldsLockDuringListing()
        {
            var t = Target(false, StoreMode.TimeTravel);
            var job = Job(t);
            Make(src, "a.txt", "a", M1);
            Backup(job, t, 1);

            var held = new List<bool>();
            BackupRunner.TestAfterCall = res => { lock (held) held.Add(BackupRunLock.IsHeld()); return res; };
            TargetCompare.Run(job, t, new Progress());
            Aitri.L.Init(lang);
            BackupRunner.TestAfterCall = null;

            Assert.True(held.Count >= 2);
            Assert.All(held, h => Assert.True(h));
            Assert.False(BackupRunLock.IsHeld());   // danach wieder frei

            // Kopie holen hält sie ebenso
            held.Clear();
            BackupRunner.TestAfterCall = res => { lock (held) held.Add(BackupRunLock.IsHeld()); return res; };
            Assert.Equal(1, TargetCompare.Fetch(job, t, "Docs", new[] { "a.txt" }, holen, new Progress()));
            Aitri.L.Init(lang);
            BackupRunner.TestAfterCall = null;
            Assert.Single(held);
            Assert.True(held[0]);
            Assert.False(BackupRunLock.IsHeld());
        }

        // ---------- Kopie holen ----------

        [Fact]
        public void CheckFetchDir_InsideSource_Rejected()
        {
            var t = Target(false, StoreMode.TimeTravel);
            var job = Job(t);
            Assert.NotNull(TargetCompare.CheckFetchDir(job, t, src));
            Assert.NotNull(TargetCompare.CheckFetchDir(job, t, Path.Combine(src, "unter", "ordner")));
            Assert.NotNull(TargetCompare.CheckFetchDir(job, t, src.ToUpperInvariant() + "\\"));
            // ein Ordner, der die Quelle enthält: „Docs“ dort hinein geholt läge in der Quelle
            Assert.NotNull(TargetCompare.CheckFetchDir(job, t, Path.Combine(dir.Path, "quelle")));
            Assert.NotNull(TargetCompare.CheckFetchDir(job, t, ""));
            Assert.NotNull(TargetCompare.CheckFetchDir(job, t, "relativ"));
        }

        [Theory]
        [InlineData(StoreMode.TimeTravel)]
        [InlineData(StoreMode.Mirror)]
        public void CheckFetchDir_InsideTarget_Rejected(StoreMode mode)
        {
            var t = Target(false, mode);
            var job = Job(t);
            Assert.NotNull(TargetCompare.CheckFetchDir(job, t, zielDir));
            Assert.NotNull(TargetCompare.CheckFetchDir(job, t, Path.Combine(zielDir, "aktuell", "Docs")));
            Assert.NotNull(TargetCompare.CheckFetchDir(job, t, Path.Combine(zielDir, "neu")));
            Assert.NotNull(TargetCompare.CheckFetchDir(job, t, dir.Path));   // enthält Quelle und Ziel
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CheckFetchDir_Other_Ok(bool remote)
        {
            var t = Target(remote, StoreMode.TimeTravel);
            var job = Job(t);
            Assert.Null(TargetCompare.CheckFetchDir(job, t, holen));                          // muss noch nicht da sein
            Assert.Null(TargetCompare.CheckFetchDir(job, t, Path.Combine(dir.Path, "quelle2-nicht", "x")));
            Assert.Null(TargetCompare.CheckFetchDir(job, t, Path.Combine(dir.Path, "Docs")));  // gleicher Name, anderer Ort
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Fetch_ExistingName_GetsSuffix2_NothingOverwritten(bool remote)
        {
            var t = Target(remote, StoreMode.TimeTravel);
            var job = Job(t);
            Make(src, "a.txt", "a vom Ziel", M1);
            Make(src, "b.txt", "b vom Ziel", M1);
            Make(src, "LIES", "ohne Endung", M1);
            Make(src, "neu.txt", "neu", M1);
            Backup(job, t, 1);
            Make(holen, "a.txt", "a lokal", M2);
            Make(holen, "b.txt", "b lokal", M2);
            Make(holen, "b (2).txt", "b2 lokal", M2);
            Make(holen, "LIES", "lokal", M2);

            int n = TargetCompare.Fetch(job, t, "Docs", new[] { "a.txt", "b.txt", "LIES", "neu.txt" }, holen, new Progress());

            Assert.Equal(4, n);
            Assert.Equal("a lokal", File.ReadAllText(Path.Combine(holen, "a.txt")));
            Assert.Equal("a vom Ziel", File.ReadAllText(Path.Combine(holen, "a (2).txt")));
            Assert.Equal("b lokal", File.ReadAllText(Path.Combine(holen, "b.txt")));
            Assert.Equal("b2 lokal", File.ReadAllText(Path.Combine(holen, "b (2).txt")));
            Assert.Equal("b vom Ziel", File.ReadAllText(Path.Combine(holen, "b (3).txt")));
            Assert.Equal("lokal", File.ReadAllText(Path.Combine(holen, "LIES")));
            Assert.Equal("ohne Endung", File.ReadAllText(Path.Combine(holen, "LIES (2)")));
            Assert.Equal("neu", File.ReadAllText(Path.Combine(holen, "neu.txt")));
            Assert.Equal(M1.ToUniversalTime(), File.GetLastWriteTimeUtc(Path.Combine(holen, "a (2).txt")));
            // nichts sonst (kein temporärer Ordner, keine halben Dateien)
            Assert.Equal(8, Directory.GetFileSystemEntries(holen).Length);
        }

        [Theory]
        [InlineData(false, StoreMode.TimeTravel)]
        [InlineData(true, StoreMode.TimeTravel)]
        [InlineData(false, StoreMode.Mirror)]
        public void Fetch_KeepsFolderStructureBelowBase(bool remote, StoreMode mode)
        {
            var t = Target(remote, mode);
            var job = Job(t);
            Make(src, @"x\y\z.txt", "z", M1);
            Make(src, @"x\y\q.txt", "q", M1);
            Make(src, @"x\w.txt", "w", M1);
            Make(src, "top.txt", "top", M1);
            Backup(job, t, 1);

            // aus dem Ordner Docs/x: der Ordner y (mit allem darunter) und die Datei w.txt, Groß-/Kleinschreibung egal
            Assert.Equal(3, TargetCompare.Fetch(job, t, "docs/X", new[] { "Y", "w.txt" }, holen, new Progress()));
            Assert.Equal("z", File.ReadAllText(Path.Combine(holen, "y", "z.txt")));
            Assert.Equal("q", File.ReadAllText(Path.Combine(holen, "y", "q.txt")));
            Assert.Equal("w", File.ReadAllText(Path.Combine(holen, "w.txt")));
            Assert.Equal(new[] { "w.txt", "y" }, Directory.GetFileSystemEntries(holen).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray());

            // aus der Wurzel: die ganze Quelle als Ordner
            string h2 = Path.Combine(dir.Path, "holen2");
            Assert.Equal(4, TargetCompare.Fetch(job, t, "", new[] { "Docs" }, h2, new Progress()));
            Assert.Equal("top", File.ReadAllText(Path.Combine(h2, "Docs", "top.txt")));
            Assert.Equal("z", File.ReadAllText(Path.Combine(h2, "Docs", "x", "y", "z.txt")));
            Assert.Single(Directory.GetFileSystemEntries(h2));

            // dort liegt eine Datei mit dem Namen des Ordners: der Ordner bekommt einen neuen Namen, die Datei bleibt
            string h3 = Path.Combine(dir.Path, "holen3");
            Make(h3, "y", "eine Datei namens y", M2);
            Make(h3, @"w.txt\inhalt.txt", "ein Ordner namens w.txt", M2);
            Assert.Equal(3, TargetCompare.Fetch(job, t, "Docs/x", new[] { "y", "w.txt" }, h3, new Progress()));
            Assert.Equal("eine Datei namens y", File.ReadAllText(Path.Combine(h3, "y")));
            Assert.Equal("z", File.ReadAllText(Path.Combine(h3, "y (2)", "z.txt")));
            Assert.Equal("ein Ordner namens w.txt", File.ReadAllText(Path.Combine(h3, "w.txt", "inhalt.txt")));
            Assert.Equal("w", File.ReadAllText(Path.Combine(h3, "w (2).txt")));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Fetch_SourceAndTargetUnchanged(bool remote)
        {
            var t = Target(remote, StoreMode.TimeTravel);
            var job = Job(t);
            Make(src, "a.txt", "a v1", M1);
            Make(src, @"sub\b.txt", "b", M1);
            Backup(job, t, 1);
            Make(src, "a.txt", "a v2 länger", M2);
            Backup(job, t, 2);
            Make(holen, "a.txt", "lokal", M2);
            var quelle = Bytes(src);
            var ziel = Bytes(zielDir);

            Assert.Equal(2, TargetCompare.Fetch(job, t, "Docs", new[] { "a.txt", "sub" }, holen, new Progress()));
            Assert.Equal("a v2 länger", File.ReadAllText(Path.Combine(holen, "a (2).txt")));
            Assert.Equal(quelle, Bytes(src));
            Assert.Equal(ziel, Bytes(zielDir));

            // in eine Quelle bzw. ins Ziel: abgelehnt, nichts angelegt
            string inSrc = Path.Combine(src, "geholt");
            var ex = Assert.Throws<TargetException>(() => TargetCompare.Fetch(job, t, "Docs", new[] { "a.txt" }, inSrc, new Progress()));
            Assert.Equal(TargetCompare.CheckFetchDir(job, t, inSrc), ex.Message);
            Assert.False(Directory.Exists(inSrc));
            if (!remote)
            {
                string inZiel = Path.Combine(zielDir, "geholt");
                Assert.Throws<TargetException>(() => TargetCompare.Fetch(job, t, "Docs", new[] { "a.txt" }, inZiel, new Progress()));
                Assert.False(Directory.Exists(inZiel));
            }
            Assert.Equal(quelle, Bytes(src));
            Assert.Equal(ziel, Bytes(zielDir));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(-1)]
        public void Fetch_FailedOrCancelled_LeavesNoTempAndNoFiles(int exitCode)
        {
            var t = Target(false, StoreMode.TimeTravel);
            var job = Job(t);
            Make(src, "a.txt", "a", M1);
            Make(src, @"sub\b.txt", "b", M1);
            Backup(job, t, 1);
            Make(holen, "vorher.txt", "lokal", M2);
            var vorher = Bytes(holen);

            // rclone hat schon kopiert (eine Datei noch halb: .partial), dann scheitert der Aufruf bzw. wird abgebrochen
            BackupRunner.TestAfterCall = res =>
            {
                if (res.Args.Count < 3 || res.Args[0] != "copy") return res;
                Assert.True(Directory.EnumerateFiles(res.Args[2], "*", SearchOption.AllDirectories).Any());
                File.WriteAllText(Path.Combine(res.Args[2], "halb.txt.partial"), "halb");
                res.ExitCode = exitCode;
                res.Errors.Add("sub/b.txt: Fehler beim Lesen");
                res.ErrorEntries.Add(new KeyValuePair<string, string>("sub/b.txt", "Fehler beim Lesen"));
                return res;
            };

            if (exitCode == -1) Assert.Throws<OperationCanceledException>(() => TargetCompare.Fetch(job, t, "Docs", new[] { "a.txt", "sub" }, holen, new Progress()));
            else Assert.Throws<TargetException>(() => TargetCompare.Fetch(job, t, "Docs", new[] { "a.txt", "sub" }, holen, new Progress()));
            Aitri.L.Init(lang);
            BackupRunner.TestAfterCall = null;

            Assert.Equal(vorher, Bytes(holen));    // kein temporärer Ordner, keine (halben) Dateien
            Assert.False(BackupRunLock.IsHeld());
        }

        // M1: Scheitert erst das lokale Ablegen, nachdem schon Dateien abgelegt sind, nennt die Ausnahme deren Zahl (die
        // Meldung „es wurde nichts abgelegt“ wäre falsch). Hier: in den Unterordner „sub“ darf nicht geschrieben werden.
        [Fact]
        public void Fetch_PutFailsAfterSomeFiles_ExceptionNamesPlacedCount()
        {
            var t = Target(false, StoreMode.TimeTravel);
            var job = Job(t);
            Make(src, "a.txt", "a", M1);
            Make(src, @"sub\b.txt", "b", M1);
            Backup(job, t, 1);
            string locked = Path.Combine(holen, "sub");
            Directory.CreateDirectory(locked);
            var di = new DirectoryInfo(locked);
            var me = System.Security.Principal.WindowsIdentity.GetCurrent().User;
            var deny = new System.Security.AccessControl.FileSystemAccessRule(me,
                System.Security.AccessControl.FileSystemRights.CreateFiles | System.Security.AccessControl.FileSystemRights.CreateDirectories,
                System.Security.AccessControl.AccessControlType.Deny);
            var acl = di.GetAccessControl();
            acl.AddAccessRule(deny);
            di.SetAccessControl(acl);
            try
            {
                var ex = Assert.Throws<FetchIncompleteException>(() => TargetCompare.Fetch(job, t, "Docs", new[] { "a.txt", "sub" }, holen, new Progress()));
                Assert.Equal(1, ex.Placed);
                Assert.Equal("a", File.ReadAllText(Path.Combine(holen, "a.txt")));
                Assert.IsAssignableFrom<IOException>(ex);
            }
            finally
            {
                acl = di.GetAccessControl();
                acl.RemoveAccessRule(deny);
                di.SetAccessControl(acl);
            }
            Assert.Empty(Directory.GetDirectories(holen, TargetCompare.TempPrefix + "*"));
        }

        // I5: Halbe Dateien eines abgebrochenen Laufs (*.csam-partial) zeigt die Vergleichsansicht nicht als „nur Ziel“
        [Theory]
        [InlineData(StoreMode.TimeTravel)]
        [InlineData(StoreMode.Mirror)]
        public void Run_IgnoresPartialFiles(StoreMode mode)
        {
            var t = Target(false, mode);
            var job = Job(t);
            Make(src, @"sub\a.txt", "a", M1);
            Backup(job, t, 1);
            string inner = mode == StoreMode.Mirror ? Path.Combine(zielDir, "Docs", "sub") : Path.Combine(zielDir, "aktuell", "Docs", "sub");
            File.WriteAllText(Path.Combine(inner, "gross.bin.5eab9d55.csam-partial"), "halb");
            var r = TargetCompare.Run(job, t, new Progress());
            Assert.Equal(0, r.Diffs);
            Assert.Null(r.Find("Docs/sub/gross.bin.5eab9d55.csam-partial"));
        }

        // I3: Die Vergleichsansicht ist nicht modal – vor jedem Einlesen, Holen und Einreihen schlägt sie Auftrag und Ziel per
        // Id neu nach (über einen übergebenen Nachschlag, Task 12: aus dem JobStore, nie aus jobs.json); fehlen sie, lehnt sie ab
        [Fact]
        public void Stored_LooksUpJobAndTargetById_NullWhenGone()
        {
            var t = Target(false, StoreMode.TimeTravel);
            var job = Job(t);
            var t2 = new BackupTarget { Name = "Zwei", Path = Path.Combine(dir.Path, "ziel2") };
            job.Targets.Add(t2);
            var saved = new List<BackupJob> { job.Clone() };
            Func<string, BackupJob> lookup = id => saved.Find(j => string.Equals(j.Id, id, StringComparison.OrdinalIgnoreCase));

            job.AddSource(src2);   // nur in der offenen Kopie: zählt nicht
            BackupTarget found;
            var stored = TargetCompare.Stored(lookup, job.Id, t.Id.ToUpperInvariant(), out found);
            Assert.NotNull(stored);
            Assert.Equal(t.Id, found.Id);
            Assert.Single(stored.Sources);
            Assert.Contains(found, stored.Targets);

            // nach dem Bearbeiten: neue Quelle sichtbar
            saved[0].AddSource(src2);
            Assert.Equal(2, TargetCompare.Stored(lookup, job.Id, t.Id, out found).Sources.Count);

            // Ziel entfernt
            saved[0].Targets.RemoveAll(x => x.Id == t.Id);
            Assert.Null(TargetCompare.Stored(lookup, job.Id, t.Id, out found));
            Assert.Null(found);
            Assert.NotNull(TargetCompare.Stored(lookup, job.Id, t2.Id, out found));

            // Auftrag gelöscht
            saved.Clear();
            Assert.Null(TargetCompare.Stored(lookup, job.Id, t2.Id, out found));
            // jobs.json wird weder gelesen noch geschrieben
            Assert.False(File.Exists(Path.Combine(data, "jobs.json")));
        }

        // ---------- Zielvergleich für die Vergleichsansicht (Task 12, Spec 4.10) ----------

        static CompareEntry Entry(TargetCompareState state, bool inSource, bool inTarget) =>
            new CompareEntry
            {
                Name = "a.txt", Rel = "Docs/a.txt", State = state, InSource = inSource, InTarget = inTarget, SrcSize = 3, DstSize = 4,
                SrcTime = M1.ToFileTimeUtc(), DstTime = M2.ToFileTimeUtc(),
            };

        [Fact]
        public void Map_States_AllSeven()
        {
            Aitri.L.Init("de");
            var cases = new[]
            {
                (TargetCompareState.Same, true, true, CompareState.Equal, (string)null),
                (TargetCompareState.OnlySource, true, false, CompareState.LeftOnly, null),
                (TargetCompareState.OnlyTarget, false, true, CompareState.RightOnly, null),
                (TargetCompareState.Different, true, true, CompareState.Different, null),
                (TargetCompareState.Unread, false, true, CompareState.Unreadable, TargetCompareMap.UnreadNote),
                (TargetCompareState.Excluded, false, true, CompareState.RightOnly, "ausgeschlossen – bleibt am Ziel"),
                (TargetCompareState.OnlineOnly, true, false, CompareState.LeftOnly, "nur online – nicht gelesen"),
            };
            Assert.Equal(Enum.GetValues(typeof(TargetCompareState)).Length, cases.Length);
            foreach (var (state, inSrc, inDst, want, note) in cases)
            {
                var e = Entry(state, inSrc, inDst);
                var row = TargetCompareMap.ToRow(e, inSrc ? e.Rel : null, inDst ? e.Rel : null);
                Assert.True(want == row.State, state + ": " + row.State);
                Assert.Equal(note, row.Note);
                Assert.Equal(inSrc ? "Docs/a.txt" : null, row.Left);
                Assert.Equal(inDst ? "Docs/a.txt" : null, row.Right);
                Assert.Equal(inSrc ? 3L : -1L, row.LeftEntry?.Size ?? -1L);
                Assert.Equal(inDst ? 4L : -1L, row.RightEntry?.Size ?? -1L);
                if (inDst) Assert.Equal(DateTime.FromFileTimeUtc(M2.ToFileTimeUtc()), row.RightEntry.ModifiedUtc);
                Assert.False(row.IsFolder);
                Assert.Empty(row.Children);
            }
        }

        // Ein gespeicherter Job „sichern“ mit einem lokalen Zeitreise-Ziel (und einem zweiten Ziel) im JobStore
        (JobStore Store, BackupJobDefinition Job, JobTarget Target) Saved(bool encrypted = false)
        {
            var store = new JobStore(Path.Combine(dir.Path, "einstellungen"));
            var j = new BackupJobDefinition { Name = "Sichern Test", SecretStamp = encrypted ? BackupJobDefinition.NewSecretStamp() : "" };
            j.Sources.Add(new JobSource { Path = src, Name = "Docs" });
            var jt = new JobTarget { Name = "Platte", Path = zielDir, Store = encrypted ? TargetStore.Encrypted : TargetStore.TimeTravel };
            j.Targets.Add(jt);
            j.Targets.Add(new JobTarget { Name = "Zweite", Path = Path.Combine(dir.Path, "ziel2") });
            store.Save(j, null);
            return (store, j, jt);
        }

        // ein echter Lauf in das Ziel jt (wie die übrigen Tests direkt über den Kern)
        static void BackupSaved(BackupJobDefinition j, JobTarget jt)
        {
            var core = TargetJobRunner.ToBackupJob(j);
            Backup(core, core.Targets.Find(x => x.Id == jt.Id), 1);
        }

        [Fact]
        public void Source_Load_RowsAsTree_NoJobsJson()
        {
            Aitri.L.Init("de");
            Make(src, "a.txt", "a", M1);
            Make(src, "sub/b.txt", "b", M1);
            var (store, j, jt) = Saved();
            BackupSaved(j, jt);
            Make(src, "neu.txt", "neu", M2);

            var source = new TargetCompareSource(store, j.Id, jt.Id);
            Assert.Equal(src, source.LeftTitle);
            Assert.Contains("aktuell", source.RightTitle);
            var rows = source.LoadAsync(null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();

            var docs = Assert.Single(rows);
            Assert.Equal("Docs", docs.Left);
            Assert.True(docs.IsFolder);
            Assert.Equal(CompareState.Equal, Assert.Single(docs.Children, c => c.Left == "Docs/a.txt").State);
            Assert.Equal(CompareState.LeftOnly, Assert.Single(docs.Children, c => c.Left == "Docs/neu.txt").State);
            var sub = Assert.Single(docs.Children, c => c.Left == "Docs/sub");
            Assert.Equal("Docs/sub/b.txt", Assert.Single(sub.Children).Right);
            Assert.False(File.Exists(Path.Combine(data, "jobs.json")));
        }

        // Review 4: Ziel entfernt, während die Ansicht offen ist – „Kopie holen“ (und Prüfen, Neu laden) lehnen ab, nichts geholt
        [Fact]
        public void Source_TargetRemovedMeanwhile_Refused()
        {
            Aitri.L.Init("de");
            Make(src, "a.txt", "a", M1);
            var (store, j, jt) = Saved();
            BackupSaved(j, jt);
            var source = new TargetCompareSource(store, j.Id, jt.Id);
            source.LoadAsync(null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();

            Assert.True(store.Update(j.Id, x =>
            {
                ((TargetJob)x).Targets.RemoveAll(t => t.Id == jt.Id);
                return true;
            }));
            var e = Assert.Throws<InvalidOperationException>(() =>
                source.FetchAsync("Docs", new[] { "a.txt" }, holen, null, System.Threading.CancellationToken.None).GetAwaiter().GetResult());
            Assert.Equal("Das Ziel gibt es nicht mehr.", e.Message);
            Assert.False(Directory.Exists(holen));   // nichts geholt
            Assert.Equal("Das Ziel gibt es nicht mehr.", source.FetchProblem(holen));
            Assert.Throws<InvalidOperationException>(() => source.LoadAsync(null, System.Threading.CancellationToken.None).GetAwaiter().GetResult());

            // der Job wird gelöscht
            store.Delete(store.Get(j.Name));
            Assert.Equal("Den Job gibt es nicht mehr.", source.FetchProblem(holen));
        }

        [Fact]
        public void Source_Encrypted_Refused()
        {
            Aitri.L.Init("de");
            var (store, j, jt) = Saved(encrypted: true);
            var e = Assert.Throws<ArgumentException>(() => new TargetCompareSource(store, j.Id, jt.Id));
            Assert.StartsWith("Verschlüsselte Ziele lassen sich nicht vergleichen", e.Message);
            Assert.Contains("Wiederherstellen", e.Message);
        }

        [Fact]
        public void Source_FetchProblem_IntoSourceOrTarget_RefusedWithReason()
        {
            Aitri.L.Init("de");
            var (store, j, jt) = Saved();
            var source = new TargetCompareSource(store, j.Id, jt.Id);
            Assert.Contains("liegt in der Quelle", source.FetchProblem(Path.Combine(src, "zurueck")));
            Assert.Contains("liegt im Ziel", source.FetchProblem(Path.Combine(zielDir, "zurueck")));
            Assert.Null(source.FetchProblem(holen));
        }

        [Fact]
        public void Fetch_ExistingFile_NotOverwritten()
        {
            Aitri.L.Init("de");
            Make(src, "a.txt", "a vom Ziel", M1);
            var (store, j, jt) = Saved();
            BackupSaved(j, jt);
            Make(holen, "a.txt", "a lokal", M2);
            var source = new TargetCompareSource(store, j.Id, jt.Id);

            int n = source.FetchAsync("Docs", new[] { "a.txt" }, holen, new Collect(), System.Threading.CancellationToken.None).GetAwaiter().GetResult();

            Assert.Equal(1, n);
            Assert.Equal("a lokal", File.ReadAllText(Path.Combine(holen, "a.txt")));
            Assert.Equal("a vom Ziel", File.ReadAllText(Path.Combine(holen, "a (2).txt")));
            Assert.Equal(2, Directory.GetFileSystemEntries(holen).Length);
        }

        [Fact]
        public void Source_Fetch_Cancelled_NothingPlaced()
        {
            Aitri.L.Init("de");
            Make(src, "a.txt", "a", M1);
            var (store, j, jt) = Saved();
            BackupSaved(j, jt);
            var source = new TargetCompareSource(store, j.Id, jt.Id);
            using var cts = new System.Threading.CancellationTokenSource();
            cts.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() =>
                source.FetchAsync("Docs", new[] { "a.txt" }, holen, null, cts.Token).GetAwaiter().GetResult());
            Assert.False(File.Exists(Path.Combine(holen, "a.txt")));
        }

        sealed class Collect : IProgress<JobRunProgress>
        {
            public readonly List<JobRunProgress> Items = new List<JobRunProgress>();
            public void Report(JobRunProgress value) { lock (Items) Items.Add(value); }
        }
    }
}
