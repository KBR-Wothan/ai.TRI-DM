using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    [Collection("BackupPaths")]
    public class RunTests : IDisposable
    {
        readonly TestDir dir = new TestDir();
        readonly string src, dst, data;
        readonly BackupTarget target;

        public RunTests()
        {
            src = Path.Combine(dir.Path, "quelle", "Docs");
            dst = Path.Combine(dir.Path, "ziel");
            data = Path.Combine(dir.Path, "daten");
            Directory.CreateDirectory(src);
            Directory.CreateDirectory(dst);
            BackupPaths.DataDirOverride = data;
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
            target = new BackupTarget { Name = "Z", Path = dst };
        }

        public void Dispose()
        {
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            BackupRunner.TestLister = null;
            BackupRunner.FreeBytes = BackupRunner.DefaultFreeBytes;
            BackupJobStore.OtherJobs = null;
            dir.Dispose();
        }

        // ---------- Helfer ----------
        static DateTime T(int n) { return new DateTime(2026, 3, 1, 10, 0, 0).AddSeconds(n); }
        static string S(int n) { return T(n).ToString("yyyy-MM-dd_HHmmss"); }
        static readonly DateTime M1 = new DateTime(2025, 1, 1, 12, 0, 0), M2 = new DateTime(2025, 2, 1, 12, 0, 0);

        BackupJob Job(params string[] sources)
        {
            var j = new BackupJob { Name = "Test", Hash = true };
            foreach (string s in sources.Length == 0 ? new[] { src } : sources) j.AddSource(s);
            j.Targets.Add(target);
            return j;
        }

        RunReport Run(BackupJob job, int now, bool dry = false, string failAfter = null)
        {
            return BackupRunner.Run(job, target, new RunOptions { MayClaim = true, Now = T(now), DryRun = dry, FailAfter = failAfter }, new Progress());
        }

        string Src(string rel, string content, DateTime mtime)
        {
            string full = Path.Combine(src, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, content);
            File.SetLastWriteTime(full, mtime);
            return full;
        }

        string Akt(string rel) { return Path.Combine(dst, "aktuell", rel); }
        string Ver(int stamp, string rel) { return Path.Combine(dst, "versionen", S(stamp), rel); }

        StateIndex Stand(int stamp)
        {
            using (var f = File.OpenRead(Path.Combine(dst, "_archivemanager", "staende", S(stamp) + ".tsv.gz")))
                return StateIndex.Read(f);
        }

        List<MoveRecord> Journal(int stamp)
        {
            using (var f = File.OpenRead(Path.Combine(dst, "_archivemanager", "verschoben", S(stamp) + ".tsv")))
                return MoveJournal.Read(f);
        }

        string StateDir(BackupJob job) { return BackupPaths.TargetState(job.Id, target.Id); }

        static string Sha(string content)
        {
            using (var sha = SHA256.Create())
                return "sha256:" + string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(content)).Select(b => b.ToString("x2")));
        }

        static void AssertOk(RunReport r)
        {
            Assert.True(r.Result == BackupResult.Ok, "Ergebnis " + r.Result + ": " + string.Join(" | ", r.Errors.Concat(r.Warnings)));
        }

        // Alle Dateien unterhalb eines Ordners mit Inhalt (Pfad relativ, '/').
        static SortedDictionary<string, string> Tree(string root)
        {
            var d = new SortedDictionary<string, string>(StringComparer.Ordinal);
            if (!Directory.Exists(root)) return d;
            foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                d[Path.GetRelativePath(root, f).Replace('\\', '/')] = File.ReadAllText(f);
            return d;
        }

        // ---------- Tests ----------
        [Fact]
        public void FirstRun_CopiesAll_WritesIndexAndReadme()
        {
            Src("a.txt", "eins", M1);
            Src(@"sub\b.txt", "zwei", M1);
            var job = Job();
            var r = Run(job, 1);
            AssertOk(r);
            Assert.Equal(S(1), r.Stamp);
            Assert.Equal(2, r.New);
            Assert.Equal(0, r.Versioned);
            Assert.Equal("eins", File.ReadAllText(Akt(@"Docs\a.txt")));
            Assert.Equal("zwei", File.ReadAllText(Akt(@"Docs\sub\b.txt")));

            var st = Stand(1);
            Assert.Equal(S(1), st.Stamp);
            Assert.Equal(2, st.Files.Count);
            Assert.Equal(Sha("eins"), st.Files["Docs/a.txt"].Hash);
            Assert.Equal(Sha("zwei"), st.Files["Docs/sub/b.txt"].Hash);
            Assert.Equal(4, st.Files["Docs/a.txt"].Size);

            string readme = File.ReadAllText(Path.Combine(dst, "LIESMICH.txt"));
            Assert.Contains("aktuell", readme);
            Assert.Contains("versionen", readme);
            Assert.Contains("_archivemanager", readme);
            Assert.False(Directory.Exists(Path.Combine(dst, "_archivemanager", "verschoben")));
            Assert.False(Directory.Exists(Path.Combine(dst, "versionen")));

            Assert.True(File.Exists(Path.Combine(StateDir(job), "letzter.tsv.gz")));
            Assert.False(File.Exists(Path.Combine(StateDir(job), "offen.tsv")));
            Assert.Empty(Directory.GetFiles(dst, "*.tmp", SearchOption.AllDirectories));
        }

        [Fact]
        public void SecondRun_ChangedFile_IsVersioned()
        {
            Src("a.txt", "alt", M1);
            Src("b.txt", "bleibt", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "neuer Inhalt", M2);
            var r = Run(job, 2);
            AssertOk(r);
            Assert.Equal(1, r.Changed);
            Assert.Equal(1, r.Versioned);
            Assert.Equal("neuer Inhalt", File.ReadAllText(Akt(@"Docs\a.txt")));
            Assert.Equal("alt", File.ReadAllText(Ver(2, @"Docs\a.txt")));
            Assert.Equal("bleibt", File.ReadAllText(Akt(@"Docs\b.txt")));

            var j = Journal(2);
            Assert.Single(j);
            Assert.Equal("Docs/a.txt", j[0].Rel);
            Assert.Equal(S(2), j[0].Stamp);
            Assert.Equal("versionen/" + S(2) + "/Docs/a.txt", TimeTravel.Locate(Stand(1), "Docs/a.txt", j));
            Assert.Equal("aktuell/Docs/a.txt", TimeTravel.Locate(Stand(2), "Docs/a.txt", j));
            // unveränderte Datei behält ihre Prüfsumme
            Assert.Equal(Sha("bleibt"), Stand(2).Files["Docs/b.txt"].Hash);
            Assert.Equal(Sha("neuer Inhalt"), Stand(2).Files["Docs/a.txt"].Hash);
        }

        [Fact]
        public void DeletedFile_MovesToVersions()
        {
            Src("a.txt", "weg", M1);
            Src("b.txt", "bleibt", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            File.Delete(Path.Combine(src, "a.txt"));
            var r = Run(job, 2);
            AssertOk(r);
            Assert.Equal(1, r.Deleted);
            Assert.Equal(1, r.Versioned);
            Assert.False(File.Exists(Akt(@"Docs\a.txt")));
            Assert.Equal("weg", File.ReadAllText(Ver(2, @"Docs\a.txt")));
            Assert.False(Stand(2).Files.ContainsKey("Docs/a.txt"));
            Assert.Single(Journal(2));
            Assert.Equal("versionen/" + S(2) + "/Docs/a.txt", TimeTravel.Locate(Stand(1), "Docs/a.txt", Journal(2)));
        }

        [Fact]
        public void Run_UsesStoredSourceName()
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            job.Sources[0].Name = "Eigen";
            AssertOk(Run(job, 1));
            Assert.Equal("eins", File.ReadAllText(Akt(@"Eigen\a.txt")));
            Assert.False(Directory.Exists(Akt("Docs")));
        }

        // R26: ein Quellname, der kein einzelner Ordnername ist, scheitert vor jedem Zugriff aufs Ziel (aktuell/.. wäre die
        // Zielwurzel, aktuell/a/b ein fremder Unterordner)
        [Theory]
        [InlineData("..")]
        [InlineData(".")]
        [InlineData("a/b")]
        [InlineData("_ArchiveManager-Spiegel.txt")]
        [InlineData("Docs ")]
        [InlineData("Docs.")]
        public void InvalidSourceName_FailsBeforeAnyTargetAccess(string name)
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "eins, geändert", M2);
            job.Sources[0].Name = name;
            var before = Tree(dst);
            var calls = new List<string>();
            BackupRunner.TestAfterCall = res => { calls.Add(string.Join(" ", res.Args)); return res; };
            RunReport r;
            try { r = Run(job, 2); }
            finally { BackupRunner.TestAfterCall = null; }
            Assert.Equal(BackupResult.Failed, r.Result);
            Assert.Equal(new[] { L.F("Der Name der Quelle „{0}“ ist als Ordnername am Ziel nicht zulässig – bitte die Quelle im Auftrag entfernen und neu hinzufügen.", name) }, r.Errors.ToArray());
            Assert.Empty(calls);
            Assert.Null(r.Stamp);
            Assert.Equal(before, Tree(dst));
        }

        // R27: zwei Quellen mit demselben Namen (ohne Groß-/Kleinschreibung) teilten sich aktuell/<Name> – der Lauf scheitert
        // vor jedem Zugriff aufs Ziel
        [Fact]
        public void DuplicateSourceNames_FailBeforeAnyTargetAccess()
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            dir.Make(@"q2\Andere\b.txt", "zwei");
            job.AddSource(Path.Combine(dir.Path, "q2", "Andere")).Name = "docs";
            var before = Tree(dst);
            var calls = new List<string>();
            BackupRunner.TestAfterCall = res => { calls.Add(string.Join(" ", res.Args)); return res; };
            RunReport r;
            try { r = Run(job, 2); }
            finally { BackupRunner.TestAfterCall = null; }
            Assert.Equal(BackupResult.Failed, r.Result);
            Assert.Equal(new[] { L.F("Zwei Quellen haben denselben Namen „{0}“ – bitte eine davon im Auftrag entfernen und neu hinzufügen.", "docs") }, r.Errors.ToArray());
            Assert.Empty(calls);
            Assert.Null(r.Stamp);
            Assert.Equal(before, Tree(dst));
        }

        // I1/M10: Das Ziel liegt in einem Ziel eines anderen gespeicherten Auftrags (dessen Spiegel löschte es beim nächsten
        // Abgleich) – auch über --cli job oder eine von Hand bearbeitete Job-Datei scheitert der Lauf vor jedem Zugriff aufs Ziel
        [Fact]
        public void TargetNestedInTargetOfOtherJob_FailsBeforeAnyTargetAccess()
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            var other = new BackupJob { Name = "Spiegel" };
            other.AddSource(src);
            other.Targets.Add(new BackupTarget { Name = "Oben", Path = dir.Path.ToUpperInvariant(), Mode = StoreMode.Mirror });
            BackupJobStore.OtherJobs = () => new List<BackupJob> { other, job };
            var calls = new List<string>();
            BackupRunner.TestAfterCall = res => { calls.Add(string.Join(" ", res.Args)); return res; };
            RunReport r;
            try { r = Run(job, 1); }
            finally { BackupRunner.TestAfterCall = null; }
            Assert.Equal(BackupResult.Failed, r.Result);
            Assert.Equal(new[] { L.F("Das Ziel „{0}“ und das Ziel „{1}“ des Auftrags „{2}“ liegen ineinander. Jedes Ziel braucht einen eigenen Ordner, der weder in einem anderen Ziel liegt noch eines enthält.", "Z", "Oben", "Spiegel") }, r.Errors.ToArray());
            Assert.Empty(calls);
            Assert.Null(r.Stamp);
            Assert.Empty(Directory.GetFileSystemEntries(dst));
        }

        // M10: Ziel in einer Quelle (Auftrag ohne Prüfung gespeichert): scheitert vor jedem Zugriff aufs Ziel
        [Fact]
        public void TargetInsideSource_FailsBeforeAnyTargetAccess()
        {
            Src("a.txt", "eins", M1);
            var inner = new BackupTarget { Name = "Innen", Path = Path.Combine(src, "Sicherung") };
            var job = new BackupJob { Name = "Test" };
            job.AddSource(src);
            job.Targets.Add(inner);
            var calls = new List<string>();
            BackupRunner.TestAfterCall = res => { calls.Add(string.Join(" ", res.Args)); return res; };
            RunReport r;
            try { r = BackupRunner.Run(job, inner, new RunOptions { MayClaim = true, Now = T(1) }, new Progress()); }
            finally { BackupRunner.TestAfterCall = null; }
            Assert.Equal(BackupResult.Failed, r.Result);
            Assert.Equal(new[] { L.F("Das Ziel „{0}“ liegt in einer Quelle des Auftrags. Dort würde die Sicherung sich selbst mitsichern – bitte einen Ordner außerhalb der Quellen wählen.", "Innen") }, r.Errors.ToArray());
            Assert.Empty(calls);
            Assert.False(Directory.Exists(inner.Path));
        }

        // ---------- I5: halbe Dateien (*.csam-partial) bei lokalen Zielen ----------

        string[] Partials() { return Directory.GetFiles(dst, "*.csam-partial", SearchOption.AllDirectories); }

        // Wie rclone beim Abbruch mitten im Kopieren: eine halbe Datei im Zielordner der Übertragung, Prozess beendet (-1)
        Func<RcloneResult, RcloneResult> CancelCopyLeavingPartial(string partialRel, List<string> copyArgs)
        {
            return res =>
            {
                if (res.Args.Count < 3 || res.Args[0] != "copy" || !res.Args[2].EndsWith(@"aktuell\Docs", StringComparison.OrdinalIgnoreCase)) return res;
                copyArgs.AddRange(res.Args);
                string full = Path.Combine(dst, partialRel);
                Directory.CreateDirectory(Path.GetDirectoryName(full));
                File.WriteAllText(full, "halb");
                return new RcloneResult { ExitCode = -1, Args = res.Args };
            };
        }

        [Fact]
        public void CopyCancelled_PartialFileRemoved_RunsOnCleanly()
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src(@"neu\gross.bin", "groß", M2);
            Src("echt.partial", "eine echte Datei", M2);
            var copyArgs = new List<string>();
            BackupRunner.TestAfterCall = CancelCopyLeavingPartial(@"aktuell\Docs\neu\gross.bin.5eab9d55.csam-partial", copyArgs);
            RunReport r;
            try { r = Run(job, 2); }
            finally { BackupRunner.TestAfterCall = null; }
            Assert.True(r.Cancelled);
            Assert.Contains("--partial-suffix", copyArgs);
            Assert.Equal(".csam-partial", copyArgs[copyArgs.IndexOf("--partial-suffix") + 1]);
            Assert.Empty(Partials());                                                  // sofort aufgeräumt
            Assert.False(File.Exists(Path.Combine(StateDir(job), "teildateien.txt")));

            var r3 = Run(job, 3);
            AssertOk(r3);
            Assert.Equal(Tree(src), Tree(Path.Combine(dst, "aktuell", "Docs")));          // „echt.partial“ ist eine echte Datei
            Assert.Empty(Partials());
            Assert.False(File.Exists(Path.Combine(StateDir(job), "teildateien.txt")));
        }

        // Endet der Prozess hart (hier: das Aufräumen scheitert ebenso), bleibt die Notiz im lokalen Zustand – der nächste Lauf
        // räumt zuerst auf; ein Abgleich verschiebt halbe Dateien nie nach versionen
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void HardKill_NextRunRemovesPartialFile(bool full)
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src(@"neu\gross.bin", "groß", M2);
            var copyArgs = new List<string>();
            const string partial = @"aktuell\Docs\neu\gross.bin.5eab9d55.csam-partial";
            var cancel = CancelCopyLeavingPartial(partial, copyArgs);
            BackupRunner.TestAfterCall = res =>
            {
                if (res.Args.Count > 0 && res.Args[0] == "delete" && string.Join(" ", res.Args).Contains("--filter-from"))
                {
                    File.WriteAllText(Path.Combine(dst, partial), "halb");              // Aufräumen scheitert: Datei bleibt
                    return new RcloneResult { ExitCode = 1, Args = res.Args };
                }
                return cancel(res);
            };
            try { Assert.True(Run(job, 2).Cancelled); }
            finally { BackupRunner.TestAfterCall = null; }
            Assert.Single(Partials());
            Assert.Contains("/aktuell/Docs/neu/*.csam-partial", File.ReadAllText(Path.Combine(StateDir(job), "teildateien.txt")));

            var r3 = BackupRunner.Run(job, target, new RunOptions { MayClaim = true, Now = T(3), Full = full }, new Progress());
            AssertOk(r3);
            Assert.Empty(Partials());
            Assert.False(File.Exists(Path.Combine(StateDir(job), "teildateien.txt")));
            Assert.Equal(Tree(src), Tree(Path.Combine(dst, "aktuell", "Docs")));
            Assert.False(Directory.Exists(Path.Combine(dst, "versionen")) && Directory.GetFiles(Path.Combine(dst, "versionen"), "*", SearchOption.AllDirectories).Length > 0);
        }

        // Eine halbe Datei ohne Notiz (z. B. lokaler Zustand verloren): Der Abgleich übergeht sie – weder nach versionen noch
        // ins Journal, kein Fehler
        [Fact]
        public void FullRun_IgnoresStrayPartialFile()
        {
            Src(@"sub\a.txt", "eins", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            string stray = Akt(@"Docs\sub\a.txt.0badf00d.csam-partial");
            File.WriteAllText(stray, "halb");
            var r = BackupRunner.Run(job, target, new RunOptions { MayClaim = true, Now = T(2), Full = true }, new Progress());
            AssertOk(r);
            Assert.Equal(0, r.Versioned);
            Assert.False(Directory.Exists(Path.Combine(dst, "versionen", S(2))));
            Assert.Equal("eins", File.ReadAllText(Akt(@"Docs\sub\a.txt")));
        }

        // M10: Sind die anderen Aufträge nicht lesbar, läuft der Lauf trotzdem – mit Warnung
        [Fact]
        public void OtherJobsUnreadable_RunsWithWarning()
        {
            Src("a.txt", "eins", M1);
            BackupJobStore.OtherJobs = () => throw new IOException("kaputt");
            var r = Run(Job(), 1);
            Assert.Equal(BackupResult.Warnings, r.Result);
            Assert.Single(r.Warnings);
            Assert.StartsWith(L.F("Die Aufträge sind nicht lesbar – ob ein Ziel eines anderen Auftrags in diesem Ziel liegt, wurde nicht geprüft: {0}", ""), r.Warnings[0]);
            Assert.Equal("eins", File.ReadAllText(Akt(@"Docs\a.txt")));
        }

        [Fact]
        public void TwoSources_GetOwnSubfolders()
        {
            string s1 = Path.Combine(dir.Path, "q1", "Daten");
            string s2 = Path.Combine(dir.Path, "q2", "Daten");
            string s3 = Path.Combine(dir.Path, "q3", "Bilder");
            dir.Make(@"q1\Daten\x.txt", "eins");
            dir.Make(@"q2\Daten\x.txt", "zwei");
            dir.Make(@"q3\Bilder\y.txt", "drei");
            var job = Job(s1, s2, s3);
            AssertOk(Run(job, 1));
            Assert.Equal("eins", File.ReadAllText(Akt(@"Daten\x.txt")));
            Assert.Equal("zwei", File.ReadAllText(Akt(@"Daten (2)\x.txt")));
            Assert.Equal("drei", File.ReadAllText(Akt(@"Bilder\y.txt")));
            var st = Stand(1);
            Assert.True(st.Files.ContainsKey("Daten/x.txt"));
            Assert.True(st.Files.ContainsKey("Daten (2)/x.txt"));
            Assert.True(st.Files.ContainsKey("Bilder/y.txt"));

            File.Delete(Path.Combine(s2, "x.txt"));
            AssertOk(Run(job, 2));
            Assert.Equal("zwei", File.ReadAllText(Ver(2, @"Daten (2)\x.txt")));
            Assert.Equal("eins", File.ReadAllText(Akt(@"Daten\x.txt")));
        }

        [Fact]
        public void LongPath_And_SpecialChars_RoundTrip()
        {
            string deep = string.Join("\\", Enumerable.Range(1, 6).Select(i => "Ordner mit langem Namen Nummer " + i + " xxxxxxxxxxxxxxxxxxxx"));
            string name = "a[1] {b} #ü😀 .pdf";
            string relWin = deep + "\\" + name;
            string full = Src(relWin, "version eins", M1);
            Assert.True(full.Length > 300, "Pfad nur " + full.Length);
            string rel = "Docs/" + relWin.Replace('\\', '/');

            var job = Job();
            AssertOk(Run(job, 1));
            Assert.Equal("version eins", File.ReadAllText(Akt("Docs\\" + relWin)));
            Assert.True(Stand(1).Files.ContainsKey(rel));
            Assert.Equal(rel, Stand(1).Files[rel].Rel);

            Src(relWin, "version zwei, länger", M2);
            var r = Run(job, 2);
            AssertOk(r);
            Assert.Equal(1, r.Versioned);
            Assert.Equal("version zwei, länger", File.ReadAllText(Akt("Docs\\" + relWin)));
            Assert.Equal("version eins", File.ReadAllText(Ver(2, "Docs\\" + relWin)));
            var j = Journal(2);
            Assert.Single(j);
            Assert.Equal(rel, j[0].Rel);
            Assert.Equal(Sha("version zwei, länger"), Stand(2).Files[rel].Hash);
        }

        [Fact]
        public void LockedSourceFile_KeepsOldEntry_Warns()
        {
            Src("a.txt", "alt", M1);
            Src("ok.txt", "ok", M1);
            var job = Job();
            AssertOk(Run(job, 1));

            // a.txt geändert und gesperrt, neu.txt neu und gesperrt, frei.txt neu und frei
            string a = Src("a.txt", "geändert", M2);
            string n = Src("neu.txt", "neu", M2);
            Src("frei.txt", "frei", M2);
            RunReport r;
            using (new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.None))
            using (new FileStream(n, FileMode.Open, FileAccess.Read, FileShare.None))
                r = Run(job, 2);

            Assert.True(r.Result == BackupResult.Warnings, "Ergebnis " + r.Result + ": " + string.Join(" | ", r.Errors));
            Assert.Contains(r.Warnings, w => w.Contains("a.txt"));
            Assert.Contains(r.Warnings, w => w.Contains("neu.txt"));
            Assert.Equal("frei", File.ReadAllText(Akt(@"Docs\frei.txt")));
            var st2 = Stand(2);
            Assert.True(st2.Files.ContainsKey("Docs/frei.txt"));
            Assert.True(st2.Files.ContainsKey("Docs/ok.txt"));
            Assert.False(st2.Files.ContainsKey("Docs/neu.txt"));
            // geänderte gesperrte Datei: weder versioniert noch kopiert – alte Fassung bleibt in aktuell
            // und der alte Eintrag im Stand
            Assert.Contains(L.F("Datei gesperrt, die bisherige Fassung bleibt gesichert: {0}", "Docs/a.txt"), r.Warnings);
            Assert.Equal("alt", File.ReadAllText(Akt(@"Docs\a.txt")));
            Assert.False(File.Exists(Ver(2, @"Docs\a.txt")));
            Assert.False(File.Exists(Path.Combine(dst, "_archivemanager", "verschoben", S(2) + ".tsv")));
            Assert.Equal(Stand(1).Files["Docs/a.txt"].WriteTime, st2.Files["Docs/a.txt"].WriteTime);
            Assert.Equal(Stand(1).Files["Docs/a.txt"].Size, st2.Files["Docs/a.txt"].Size);
            Assert.Equal(Sha("alt"), st2.Files["Docs/a.txt"].Hash);

            // nächster Lauf ohne Sperre versioniert und kopiert
            var r3 = Run(job, 3);
            AssertOk(r3);
            Assert.Equal(1, r3.Changed);
            Assert.Equal("geändert", File.ReadAllText(Akt(@"Docs\a.txt")));
            Assert.Equal("alt", File.ReadAllText(Ver(3, @"Docs\a.txt")));
            Assert.Equal("neu", File.ReadAllText(Akt(@"Docs\neu.txt")));
            var st3 = Stand(3);
            Assert.True(st3.Files.ContainsKey("Docs/a.txt"));
            Assert.True(st3.Files.ContainsKey("Docs/neu.txt"));
            Assert.Equal(Sha("geändert"), st3.Files["Docs/a.txt"].Hash);
            Assert.Equal("versionen/" + S(3) + "/Docs/a.txt", TimeTravel.Locate(st2, "Docs/a.txt", Journal(3)));
        }

        [Fact]
        public void CaseOnlyRename_TargetGetsNewCase()
        {
            Src("Rechnung.pdf", "inhalt", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            string p = Path.Combine(src, "Rechnung.pdf");
            File.Move(p, p + ".tmp");
            File.Move(p + ".tmp", Path.Combine(src, "rechnung.pdf"));
            var r = Run(job, 2);
            AssertOk(r);
            Assert.Equal(new[] { "rechnung.pdf" }, Directory.GetFiles(Path.Combine(dst, "aktuell", "Docs")).Select(Path.GetFileName).ToArray());
            Assert.Equal(new[] { "Rechnung.pdf" }, Directory.GetFiles(Path.Combine(dst, "versionen", S(2), "Docs")).Select(Path.GetFileName).ToArray());
            Assert.Equal("Docs/rechnung.pdf", Stand(2).Files["Docs/rechnung.pdf"].Rel);
            Assert.Equal("Docs/Rechnung.pdf", Journal(2).Single().Rel);
        }

        [Fact]
        public void Abort_AfterMove_NextRunCompletes()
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
            Assert.Equal(BackupResult.Failed, r2.Result);
            Assert.NotEmpty(r2.Errors);
            Assert.True(File.Exists(Path.Combine(StateDir(job), "offen.tsv")));
            Assert.False(File.Exists(Path.Combine(dst, "_archivemanager", "staende", S(2) + ".tsv.gz")));

            var r3 = Run(job, 3);
            AssertOk(r3);
            Assert.Equal(S(2), r3.Stamp);       // Stempel des abgebrochenen Laufs übernommen
            Assert.Equal(Tree(src), Tree(Path.Combine(dst, "aktuell", "Docs")));
            Assert.Equal("a alt", File.ReadAllText(Ver(2, @"Docs\a.txt")));
            Assert.Equal("b weg", File.ReadAllText(Ver(2, @"Docs\b.txt")));
            var j = Journal(2);
            Assert.Equal(2, j.Count);
            Assert.Equal(new[] { "Docs/a.txt", "Docs/b.txt" }, j.Select(m => m.Rel).OrderBy(x => x, StringComparer.Ordinal).ToArray());
            Assert.Equal(2, r3.Versioned);
            Assert.False(File.Exists(Path.Combine(StateDir(job), "offen.tsv")));
            Assert.Equal(new[] { "Docs/a.txt", "Docs/c.txt", "Docs/d.txt" }, Stand(2).Files.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray());
        }

        [Fact]
        public void Abort_AfterCopy_NextRunKeepsOldVersion()
        {
            // Abbruch, nachdem die neue Fassung schon in aktuell liegt: der nächste Lauf darf
            // die alte Fassung in versionen nicht mit der neuen überschreiben.
            Src("a.txt", "a alt", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "a neu, länger", M2);
            Assert.Equal(BackupResult.Failed, Run(job, 2, failAfter: "copy").Result);
            Assert.Equal("a neu, länger", File.ReadAllText(Akt(@"Docs\a.txt")));

            AssertOk(Run(job, 3));
            Assert.Equal("a alt", File.ReadAllText(Ver(2, @"Docs\a.txt")));
            Assert.Equal("a neu, länger", File.ReadAllText(Akt(@"Docs\a.txt")));
            Assert.Single(Journal(2));
            Assert.Equal("versionen/" + S(2) + "/Docs/a.txt", TimeTravel.Locate(Stand(1), "Docs/a.txt", Journal(2)));
        }

        [Fact]
        public void Abort_AfterMove_RevertedFile_IsCopiedAgain()
        {
            // Nach dem Abbruch wird die Datei auf den alten Stand zurückgesetzt: Sie ist dann
            // gegenüber dem letzten Index unverändert, fehlt aber in aktuell.
            Src("a.txt", "a alt", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "a neu, länger", M2);
            Assert.Equal(BackupResult.Failed, Run(job, 2, failAfter: "move").Result);
            Src("a.txt", "a alt", M1);
            AssertOk(Run(job, 3));
            Assert.Equal("a alt", File.ReadAllText(Akt(@"Docs\a.txt")));
            Assert.Equal("a alt", File.ReadAllText(Ver(2, @"Docs\a.txt")));
            Assert.True(Stand(2).Files.ContainsKey("Docs/a.txt"));
        }

        [Fact]
        public void DryRun_ChangesNothing()
        {
            var job = Job();
            Src("a.txt", "eins", M1);
            var r0 = Run(job, 1, dry: true);
            Assert.Equal(1, r0.New);
            Assert.True(r0.DryRun);
            Assert.Empty(Directory.GetFileSystemEntries(dst));

            AssertOk(Run(job, 2));
            string letzter = Path.Combine(StateDir(job), "letzter.tsv.gz");
            byte[] before = File.ReadAllBytes(letzter);
            var treeBefore = Tree(dst);

            Src("a.txt", "geändert", M2);
            Src("b.txt", "neu", M2);
            var r = Run(job, 3, dry: true);
            Assert.NotEqual(BackupResult.Failed, r.Result);
            Assert.Equal(1, r.New);
            Assert.Equal(1, r.Changed);
            Assert.Equal(1, r.Versioned);
            Assert.Equal(treeBefore, Tree(dst));
            Assert.Equal(before, File.ReadAllBytes(letzter));
            Assert.False(File.Exists(Path.Combine(StateDir(job), "offen.tsv")));
        }

        // ---------- Fix-Runde 1 ----------
        [Fact]
        public void OnlineOnly_AtFirstRun_NotIndexed_CopiedAfterDownload()
        {
            Src("a.txt", "lokal", M1);
            string c = Src("cloud.txt", "wolke", M1);
            File.SetAttributes(c, File.GetAttributes(c) | FileAttributes.Offline);   // wie ein Platzhalter
            var job = Job();
            var r1 = Run(job, 1);
            AssertOk(r1);
            Assert.Equal(1, r1.Online);
            Assert.False(File.Exists(Akt(@"Docs\cloud.txt")));
            Assert.False(Stand(1).Files.ContainsKey("Docs/cloud.txt"));

            File.SetAttributes(c, File.GetAttributes(c) & ~FileAttributes.Offline);  // „heruntergeladen“
            var r2 = Run(job, 2);
            AssertOk(r2);
            Assert.Equal(1, r2.New);
            Assert.Equal("wolke", File.ReadAllText(Akt(@"Docs\cloud.txt")));
            Assert.Equal(Sha("wolke"), Stand(2).Files["Docs/cloud.txt"].Hash);
        }

        [Fact]
        public void OnlineEntryInLastIndex_LocalNow_IsCopied()
        {
            // ein älterer Index führt die Datei als Platzhalter ohne Fassung in aktuell
            var job = Job();
            AssertOk(Run(job, 1));                        // leere Quelle, legt letzter.tsv.gz an
            string g = Src("g.txt", "inhalt", M1);
            string letzter = Path.Combine(StateDir(job), "letzter.tsv.gz");
            var st = new StateIndex { Stamp = S(1) };
            var fi = new FileInfo(g);
            st.Files["Docs/g.txt"] = new IndexEntry { Rel = "Docs/g.txt", Size = fi.Length, WriteTime = fi.LastWriteTimeUtc.ToFileTimeUtc(), Hash = "", Online = true };
            using (var f = File.Create(letzter)) st.Write(f);

            var r = Run(job, 2);
            AssertOk(r);
            Assert.Equal(1, r.New);
            Assert.Equal("inhalt", File.ReadAllText(Akt(@"Docs\g.txt")));
            Assert.False(Stand(2).Files["Docs/g.txt"].Online);
        }

        [Fact]
        public void SameSecond_Or_ClockBack_StampsStayDistinct()
        {
            Src("a.txt", "v1", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "v2 x", M2);
            var r2 = Run(job, 1);                         // dieselbe Sekunde
            AssertOk(r2);
            Assert.Equal(S(2), r2.Stamp);
            Src("a.txt", "v3 xx", M2.AddDays(1));
            var r3 = Run(job, -60);                       // Uhr zurückgestellt
            AssertOk(r3);
            Assert.Equal(S(3), r3.Stamp);
            Directory.CreateDirectory(Path.Combine(dst, "versionen", S(4)));   // Stempel im Ziel schon belegt
            Src("a.txt", "v4 xxx", M2.AddDays(2));
            var r4 = Run(job, 4);
            AssertOk(r4);
            Assert.Equal(S(5), r4.Stamp);

            Assert.Equal("v1", File.ReadAllText(Ver(2, @"Docs\a.txt")));
            Assert.Equal("v2 x", File.ReadAllText(Ver(3, @"Docs\a.txt")));
            Assert.Equal("v3 xx", File.ReadAllText(Ver(5, @"Docs\a.txt")));
            Assert.Equal("v4 xxx", File.ReadAllText(Akt(@"Docs\a.txt")));
            Assert.Single(Journal(2));
            Assert.Single(Journal(3));
            Assert.Single(Journal(5));
            var all = Journal(2).Concat(Journal(3)).Concat(Journal(5)).ToList();
            Assert.Equal("versionen/" + S(2) + "/Docs/a.txt", TimeTravel.Locate(Stand(1), "Docs/a.txt", all));
            Assert.Equal("versionen/" + S(3) + "/Docs/a.txt", TimeTravel.Locate(Stand(2), "Docs/a.txt", all));
        }

        [Fact]
        public void Abort_AfterCopy_ThenSourceReverted_AktuellMatchesIndex()
        {
            Src("a.txt", "a alt", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "a neu, länger", M2);
            Assert.Equal(BackupResult.Failed, Run(job, 2, failAfter: "copy").Result);
            Src("a.txt", "a alt", M1);                   // zurückgesetzt: gegenüber Lauf 1 unverändert
            AssertOk(Run(job, 3));
            Assert.Equal("a alt", File.ReadAllText(Akt(@"Docs\a.txt")));
            Assert.Equal("a alt", File.ReadAllText(Ver(2, @"Docs\a.txt")));
            var e = Stand(2).Files["Docs/a.txt"];
            var fi = new FileInfo(Akt(@"Docs\a.txt"));
            Assert.Equal(fi.Length, e.Size);
            Assert.Equal(fi.LastWriteTimeUtc.ToFileTimeUtc(), e.WriteTime);
        }

        [Fact]
        public void Resume_WithUnreadableSource_MovedFileNotIndexed()
        {
            Src("a.txt", "a alt", M1);
            Src("b.txt", "b", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "a neu, länger", M2);
            Assert.Equal(BackupResult.Failed, Run(job, 2, failAfter: "move").Result);
            Directory.Move(src, src + "-weg");             // Quelle nicht erreichbar
            var r3 = Run(job, 3);
            Assert.Equal(BackupResult.Warnings, r3.Result);
            Assert.Equal(S(2), r3.Stamp);
            var st = Stand(2);
            Assert.False(st.Files.ContainsKey("Docs/a.txt"));   // liegt nur noch in versionen
            Assert.True(st.Files.ContainsKey("Docs/b.txt"));
            Assert.Equal("a alt", File.ReadAllText(Ver(2, @"Docs\a.txt")));
            Assert.Single(Journal(2));

            Directory.Move(src + "-weg", src);
            AssertOk(Run(job, 4));
            Assert.Equal("a neu, länger", File.ReadAllText(Akt(@"Docs\a.txt")));
        }

        [Fact]
        public void UnreadableSubfolder_KeepsItsFiles()
        {
            Src("a.txt", "a", M1);
            Src(@"sub\x.txt", "x", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            string sub = Path.Combine(src, "sub");
            BackupRunner.TestLister = d =>
            {
                if (string.Equals(d, sub, StringComparison.OrdinalIgnoreCase)) return null;
                int e;
                return Native.List(d, out e);
            };
            RunReport r;
            try { r = Run(job, 2); }
            finally { BackupRunner.TestLister = null; }
            Assert.NotEqual(BackupResult.Failed, r.Result);
            Assert.Equal(0, r.Deleted);
            Assert.Equal("x", File.ReadAllText(Akt(@"Docs\sub\x.txt")));
            Assert.True(Stand(2).Files.ContainsKey("Docs/sub/x.txt"));
            Assert.False(Directory.Exists(Path.Combine(dst, "versionen")));
        }

        [Fact]
        public void MoveFailed_KeepsOldEntry_NoCopy()
        {
            Src("a.txt", "v1", M1);
            Src("b.txt", "b1", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "v2 länger", M2);
            Src("b.txt", "b2 länger", M2);
            RunReport r2;
            using (new FileStream(Akt(@"Docs\a.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
                r2 = Run(job, 2);
            Assert.True(r2.Result == BackupResult.Warnings, "Ergebnis " + r2.Result + ": " + string.Join(" | ", r2.Errors));
            Assert.Contains(r2.Warnings, w => w.Contains("Docs/a.txt"));
            Assert.Equal("v1", File.ReadAllText(Akt(@"Docs\a.txt")));
            var e = Stand(2).Files["Docs/a.txt"];
            Assert.Equal(Stand(1).Files["Docs/a.txt"].WriteTime, e.WriteTime);
            Assert.Equal(2, e.Size);
            Assert.Equal("b2 länger", File.ReadAllText(Akt(@"Docs\b.txt")));   // alles andere läuft normal
            Assert.Equal(new[] { "Docs/b.txt" }, Journal(2).Select(m => m.Rel).ToArray());

            AssertOk(Run(job, 3));
            Assert.Equal("v1", File.ReadAllText(Ver(3, @"Docs\a.txt")));
            Assert.Equal("v2 länger", File.ReadAllText(Akt(@"Docs\a.txt")));
        }

        [Fact]
        public void Resume_HalfDoneMove_Completes()
        {
            // Fassung liegt in aktuell UND in versionen/<Stempel> (Verschieben halb fertig)
            // (bei einer gelöschten Datei überschreibt kein Kopieren den Rest in aktuell)
            Src("a.txt", "v1", M1);
            Src("b.txt", "b weg", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "v2 länger", M2);
            File.Delete(Path.Combine(src, "b.txt"));
            Assert.Equal(BackupResult.Failed, Run(job, 2, failAfter: "move").Result);
            File.Copy(Ver(2, @"Docs\a.txt"), Akt(@"Docs\a.txt"));     // Zeit bleibt erhalten
            File.Copy(Ver(2, @"Docs\b.txt"), Akt(@"Docs\b.txt"));
            AssertOk(Run(job, 3));
            Assert.Equal("v1", File.ReadAllText(Ver(2, @"Docs\a.txt")));
            Assert.Equal("b weg", File.ReadAllText(Ver(2, @"Docs\b.txt")));
            Assert.Equal("v2 länger", File.ReadAllText(Akt(@"Docs\a.txt")));
            Assert.False(File.Exists(Akt(@"Docs\b.txt")));             // kein Rest in aktuell
            Assert.Equal(Tree(src), Tree(Path.Combine(dst, "aktuell", "Docs")));
            Assert.Equal(2, Journal(2).Count);
        }

        // ---------- Fix-Runde 2 ----------
        [Fact]
        public void SameVersion_AllowsTwoSecondsTimeTolerance()
        {
            const long s = 10000000L;   // eine Sekunde in FILETIME-Einheiten
            long t = new DateTime(2025, 1, 1, 12, 0, 1, DateTimeKind.Utc).ToFileTimeUtc();
            Assert.True(BackupRunner.SameVersion(10, t, 10, t));
            Assert.True(BackupRunner.SameVersion(10, t + 19 * s / 10, 10, t));    // 1,9 s
            Assert.True(BackupRunner.SameVersion(10, t - 19 * s / 10, 10, t));
            Assert.True(BackupRunner.SameVersion(10, t + 2 * s, 10, t));          // genau 2 s (FAT32-Schritt)
            Assert.False(BackupRunner.SameVersion(10, t + 21 * s / 10, 10, t));   // 2,1 s
            Assert.False(BackupRunner.SameVersion(10, t - 21 * s / 10, 10, t));
            Assert.False(BackupRunner.SameVersion(11, t, 10, t));                 // Größe genau
        }

        [Fact]
        public void Resume_ChangedFileBecameOnline_NotIndexed()
        {
            Src("a.txt", "a alt", M1);
            Src("b.txt", "b", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            string a = Src("a.txt", "a neu, länger", M2);
            Assert.Equal(BackupResult.Failed, Run(job, 2, failAfter: "move").Result);
            File.SetAttributes(a, File.GetAttributes(a) | FileAttributes.Offline);   // jetzt Platzhalter
            var r3 = Run(job, 3);
            AssertOk(r3);
            Assert.Equal(S(2), r3.Stamp);
            Assert.Equal(1, r3.Online);
            var st = Stand(2);
            Assert.False(st.Files.ContainsKey("Docs/a.txt"));      // alte Fassung liegt nur noch in versionen
            Assert.Null(TimeTravel.Locate(st, "Docs/a.txt", Journal(2)));
            Assert.Equal("versionen/" + S(2) + "/Docs/a.txt", TimeTravel.Locate(Stand(1), "Docs/a.txt", Journal(2)));
            Assert.Equal("a alt", File.ReadAllText(Ver(2, @"Docs\a.txt")));
            Assert.True(st.Files.ContainsKey("Docs/b.txt"));

            File.SetAttributes(a, File.GetAttributes(a) & ~FileAttributes.Offline);  // heruntergeladen
            var r4 = Run(job, 4);
            AssertOk(r4);
            Assert.Equal(1, r4.New);
            Assert.Equal("a neu, länger", File.ReadAllText(Akt(@"Docs\a.txt")));
            Assert.True(Stand(4).Files.ContainsKey("Docs/a.txt"));
        }

        [Fact]
        public void UnreachableTarget_TouchesNothing()
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            var t = new BackupTarget { Name = "weg", Path = Path.Combine(dir.Path, "gibt-es-nicht", "ziel") };
            var r = BackupRunner.Run(job, t, new RunOptions { MayClaim = true, Now = T(1) }, null);
            Assert.Equal(BackupResult.TargetUnreachable, r.Result);
            Assert.False(Directory.Exists(t.Path));
        }

        // ---------- Abschlussprüfung des Zweigs ----------
        static readonly DateTime M3 = new DateTime(2025, 3, 1, 12, 0, 0);

        // Datei mit beliebigem Namen anlegen (auch Leerzeichen oder Punkt am Ende: nur mit \\?\)
        string SrcRaw(string rel, string content, DateTime mtime)
        {
            string full = @"\\?\" + Path.Combine(src, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, content);
            File.SetLastWriteTime(full, mtime);
            return full;
        }

        static string ReadRaw(string path) { return File.ReadAllText(@"\\?\" + path); }

        [Fact]
        public void TargetEmptied_ForcesFullRun_RestoresAktuell()
        {
            Src("a.txt", "eins", M1);
            Src(@"sub\b.txt", "zwei", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            // Ziel geleert (neu aufgebaut, anderer Datenträger unter demselben Laufwerksbuchstaben …)
            Directory.Delete(dst, true);
            Directory.CreateDirectory(dst);

            var r = Run(job, 2);
            Assert.True(r.Full);
            Assert.True(r.Result == BackupResult.Warnings, "Ergebnis " + r.Result + ": " + string.Join(" | ", r.Errors));
            Assert.Equal(new[] { L.T("Ziel passt nicht zum lokalen Stand – Abgleichlauf") }, r.Warnings.ToArray());
            Assert.Equal(Tree(src), Tree(Path.Combine(dst, "aktuell", "Docs")));
            Assert.Equal(new[] { "Docs/a.txt", "Docs/sub/b.txt" }, Stand(2).Files.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray());
            Assert.Equal(Sha("eins"), Stand(2).Files["Docs/a.txt"].Hash);

            // danach passt alles wieder zusammen: regulärer Lauf ohne Warnung
            var r3 = Run(job, 3);
            AssertOk(r3);
            Assert.False(r3.Full);
        }

        [Fact]
        public void TargetHasNewerStand_ForcesFullRun_UsesTargetStand()
        {
            Src("a.txt", "a1", M1);
            Src("b.txt", "b", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            string lastPath = Path.Combine(StateDir(job), "letzter.tsv.gz");
            byte[] alt = File.ReadAllBytes(lastPath);
            Src("a.txt", "a2 länger", M2);
            AssertOk(Run(job, 2));
            // erkennbare Prüfsumme im Stand des Ziels für die unveränderte Datei
            var st2 = Stand(2);
            st2.Files["Docs/b.txt"].Hash = "sha256:aus-dem-ziel";
            using (var f = File.Create(Path.Combine(dst, "_archivemanager", "staende", S(2) + ".tsv.gz"))) st2.Write(f);
            // lokaler Datenordner aus einer alten Sicherung zurückgespielt
            File.WriteAllBytes(lastPath, alt);
            Src("a.txt", "a3, noch länger", M3);

            var r = Run(job, 3);
            Assert.True(r.Full);
            Assert.True(r.Result == BackupResult.Warnings, "Ergebnis " + r.Result + ": " + string.Join(" | ", r.Errors));
            Assert.Equal(new[] { L.T("Ziel passt nicht zum lokalen Stand – Abgleichlauf") }, r.Warnings.ToArray());
            Assert.Equal(1, r.Changed);
            Assert.Equal("a3, noch länger", File.ReadAllText(Akt(@"Docs\a.txt")));
            Assert.Equal("a2 länger", File.ReadAllText(Ver(3, @"Docs\a.txt")));
            var j = Journal(3).Single();
            Assert.Equal(st2.Files["Docs/a.txt"].Size, j.Size);
            Assert.Equal(st2.Files["Docs/a.txt"].WriteTime, j.WriteTime);
            Assert.Equal("versionen/" + S(3) + "/Docs/a.txt", TimeTravel.Locate(Stand(2), "Docs/a.txt", Journal(3)));
            Assert.Equal("sha256:aus-dem-ziel", Stand(3).Files["Docs/b.txt"].Hash);
        }

        [Fact]
        public void UnexpectedFileInAktuell_JournalsWhatWasMoved()
        {
            Src("a.txt", "v1", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            // in aktuell liegt eine andere Fassung als im Stand (von Hand ersetzt)
            File.WriteAllText(Akt(@"Docs\a.txt"), "fremd, anders");
            File.SetLastWriteTime(Akt(@"Docs\a.txt"), M3);
            long fremdTime = File.GetLastWriteTimeUtc(Akt(@"Docs\a.txt")).ToFileTimeUtc();
            Src("a.txt", "v2 neu", M2);

            var r = Run(job, 2);
            Assert.False(r.Full);
            Assert.True(r.Result == BackupResult.Warnings, "Ergebnis " + r.Result + ": " + string.Join(" | ", r.Errors));
            Assert.Contains(L.F("In „aktuell“ lag eine andere Fassung als erwartet; versioniert wurde diese: {0}", "Docs/a.txt"), r.Warnings);
            Assert.Equal("v2 neu", File.ReadAllText(Akt(@"Docs\a.txt")));
            Assert.Equal("fremd, anders", File.ReadAllText(Ver(2, @"Docs\a.txt")));
            var j = Journal(2).Single();
            Assert.Equal("Docs/a.txt", j.Rel);
            Assert.Equal(Encoding.UTF8.GetByteCount("fremd, anders"), (int)j.Size);
            Assert.Equal(fremdTime, j.WriteTime);
            // Stand 1 zeigt nicht auf die fremde Datei
            Assert.NotEqual("versionen/" + S(2) + "/Docs/a.txt", TimeTravel.Locate(Stand(1), "Docs/a.txt", Journal(2)));
        }

        [Fact]
        public void RunLockHeld_Fails_ChangesNothing()
        {
            Src("a.txt", "v1", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "v2 länger", M2);
            Src("b.txt", "neu", M2);
            string state = StateDir(job);
            byte[] letzter = File.ReadAllBytes(Path.Combine(state, "letzter.tsv.gz"));
            var before = Tree(dst);
            RunReport r;
            using (new FileStream(Path.Combine(state, "lauf.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                r = Run(job, 2);
            Assert.Equal(BackupResult.Failed, r.Result);
            Assert.Equal(new[] { L.T("Lauf läuft bereits") }, r.Errors.ToArray());
            Assert.Equal(before, Tree(dst));
            Assert.Equal(letzter, File.ReadAllBytes(Path.Combine(state, "letzter.tsv.gz")));
            Assert.Equal(new[] { "lauf.lock", "letzter.tsv.gz" }, Directory.GetFiles(state).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray());

            // Sperre frei: der nächste Lauf arbeitet normal (auch die Sperre des eigenen Laufs ist wieder frei)
            AssertOk(Run(job, 3));
            AssertOk(Run(job, 4));
            Assert.Equal("v2 länger", File.ReadAllText(Akt(@"Docs\a.txt")));
        }

        [Fact]
        public void SpecialNames_RegularRun_NewAndChanged()
        {
            Src("a.txt", "a", M1);
            var job = Job();
            AssertOk(Run(job, 1));                     // erster Lauf ist ein Abgleich

            // neu im zweiten (regulären) Lauf: Leerzeichen am Ende, Punkt am Ende, Vollbreite-Zeichen,
            // dazu ein langer Pfad (> 260) mit Sonderzeichen
            string deep = string.Join("\\", Enumerable.Range(1, 6).Select(i => "Ordner mit langem Namen Nummer " + i + " xxxxxxxxxxxxxxxxxxxx"));
            var names = new[] { "leer.txt ", "punkt.txt.", "voll＊breit？＜.txt", @"sub\Ende ", deep + "\\lang＊ [1] {x} #ü😀 ." };
            foreach (var n in names) SrcRaw(n, "eins " + n, M1);
            Assert.True(Path.Combine(src, names[4]).Length > 300);
            var r2 = Run(job, 2);
            AssertOk(r2);
            Assert.False(r2.Full);
            Assert.Equal(names.Length, r2.New);
            var st2 = Stand(2);
            foreach (var n in names)
            {
                Assert.Equal("eins " + n, ReadRaw(Akt("Docs\\" + n)));
                Assert.True(st2.Files.ContainsKey("Docs/" + n.Replace('\\', '/')), n);
            }

            // geändert im dritten Lauf: alte Fassung nach versionen, neue nach aktuell
            foreach (var n in names) SrcRaw(n, "zwei, länger " + n, M2);
            var r3 = Run(job, 3);
            AssertOk(r3);
            Assert.False(r3.Full);
            Assert.Equal(names.Length, r3.Changed);
            Assert.Equal(names.Length, r3.Versioned);
            var j = Journal(3);
            foreach (var n in names)
            {
                Assert.Equal("zwei, länger " + n, ReadRaw(Akt("Docs\\" + n)));
                Assert.Equal("eins " + n, ReadRaw(Ver(3, "Docs\\" + n)));
                string rel = "Docs/" + n.Replace('\\', '/');
                Assert.Equal("versionen/" + S(3) + "/" + rel, TimeTravel.Locate(st2, rel, j));
            }
        }

        // ---------- Zielordner gehört genau einem Job ----------
        string Marker { get { return Path.Combine(dst, "_archivemanager", "job.txt"); } }

        // Alle Dateien unterhalb eines Ordners, byteweise (Pfad relativ, '/')
        static List<string> Bytes(string root)
        {
            var l = new List<string>();
            if (!Directory.Exists(root)) return l;
            foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                l.Add(Path.GetRelativePath(root, f).Replace('\\', '/') + ":" + Convert.ToBase64String(File.ReadAllBytes(f)));
            l.Sort(StringComparer.Ordinal);
            return l;
        }

        // Zweiter Job mit eigener Quelle und eigenem Ziel-Eintrag, aber demselben Zielordner
        BackupJob OtherJob(out BackupTarget t)
        {
            string src2 = Path.Combine(dir.Path, "quelle2", "Andere");
            Directory.CreateDirectory(src2);
            File.WriteAllText(Path.Combine(src2, "x.txt"), "fremd");
            File.SetLastWriteTime(Path.Combine(src2, "x.txt"), M1);
            t = new BackupTarget { Name = "Z", Path = dst };
            var j = new BackupJob { Name = "Fremd", Hash = true };
            j.AddSource(src2);
            j.Targets.Add(t);
            return j;
        }

        string ForeignMsg(BackupJob owner) { return L.F("Der Zielordner gehört zum Job „{0}“ ({1}) – bitte einen eigenen Zielordner wählen.", owner.Name, owner.Id); }

        [Fact]
        public void TwoJobs_SameTarget_SecondFails_ChangesNothing()
        {
            Src("a.txt", "eins", M1);
            Src(@"sub\b.txt", "zwei", M1);
            var a = Job();
            AssertOk(Run(a, 1));
            BackupTarget tb;
            var b = OtherJob(out tb);
            var ziel = Bytes(dst);
            string aState = Path.Combine(data, "stand", a.Id);
            var lokal = Bytes(aState);

            var r = BackupRunner.Run(b, tb, new RunOptions { MayClaim = true, Now = T(2) }, new Progress());
            Assert.Equal(BackupResult.Failed, r.Result);
            Assert.Equal(new[] { ForeignMsg(a) }, r.Errors.ToArray());
            Assert.True(string.IsNullOrEmpty(r.Stamp));
            Assert.Null(BackupLog.WriteTarget(r, tb));            // auch kein Protokoll im Ziel
            Assert.Equal(ziel, Bytes(dst));
            Assert.Equal(lokal, Bytes(aState));
            // B hat keinen Stand angelegt
            Assert.False(File.Exists(Path.Combine(BackupPaths.TargetState(b.Id, tb.Id), "letzter.tsv.gz")));

            // Job A arbeitet danach ganz normal weiter: regulärer Lauf, nichts versioniert
            var r3 = Run(a, 3);
            AssertOk(r3);
            Assert.False(r3.Full);
            Assert.Equal(0, r3.Versioned);
            Assert.False(Directory.Exists(Path.Combine(dst, "versionen")));
            Assert.Equal(Tree(src), Tree(Path.Combine(dst, "aktuell", "Docs")));
            Assert.Equal(new[] { "Docs" }, Directory.GetDirectories(Path.Combine(dst, "aktuell")).Select(Path.GetFileName).ToArray());
        }

        [Fact]
        public void Marker_WrittenOnFirstRun_NotInDryRun()
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            job.Name = "Mein Job";
            var r0 = Run(job, 11, dry: true);
            AssertOk(r0);
            Assert.Empty(Directory.GetFileSystemEntries(dst));    // Probelauf schreibt nichts

            AssertOk(Run(job, 12));
            byte[] raw = File.ReadAllBytes(Marker);
            Assert.NotEqual(0xEF, raw[0]);                         // ohne BOM
            var lines = Encoding.UTF8.GetString(raw).Replace("\r", "").TrimEnd('\n').Split('\n');
            Assert.Equal(new[] { "#CSAM-JOB 1", job.Id, "Mein Job" }, lines);
            Assert.Empty(Directory.GetFiles(dst, "*.tmp", SearchOption.AllDirectories));

            // auch der Probelauf eines fremden Jobs scheitert an der Kennung
            BackupTarget tb;
            var b = OtherJob(out tb);
            var ziel = Bytes(dst);
            var rb = BackupRunner.Run(b, tb, new RunOptions { MayClaim = true, Now = T(13), DryRun = true }, new Progress());
            Assert.Equal(BackupResult.Failed, rb.Result);
            Assert.Equal(new[] { ForeignMsg(job) }, rb.Errors.ToArray());
            Assert.Empty(rb.Planned);
            Assert.Equal(ziel, Bytes(dst));
        }

        [Fact]
        public void ExistingTargetWithoutMarker_AdoptedWhenLocalStandMatches()
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            AssertOk(Run(job, 21));
            File.Delete(Marker);                                   // Ziel aus der Zeit vor der Kennung

            // Probelauf: übernimmt, schreibt aber nichts
            var ziel = Bytes(dst);
            AssertOk(Run(job, 22, dry: true));
            Assert.Equal(ziel, Bytes(dst));

            Src("a.txt", "eins, geändert", M2);
            var r = Run(job, 23);
            AssertOk(r);
            Assert.False(r.Full);
            Assert.Equal(1, r.Versioned);
            Assert.Equal("#CSAM-JOB 1\r\n" + job.Id + "\r\n" + job.Name + "\r\n", File.ReadAllText(Marker));
        }

        [Fact]
        public void ExistingTargetWithoutMarker_ForeignOrUnknown_Fails()
        {
            Src("a.txt", "eins", M1);
            var a = Job();
            AssertOk(Run(a, 31));
            File.Delete(Marker);
            var ziel = Bytes(dst);
            string msg = L.T("Im Zielordner liegt eine Sicherung ohne Job-Kennung – bitte einen eigenen Zielordner wählen.");

            // fremder Job ohne lokalen Stand
            BackupTarget tb;
            var b = OtherJob(out tb);
            var r = BackupRunner.Run(b, tb, new RunOptions { MayClaim = true, Now = T(32) }, new Progress());
            Assert.Equal(BackupResult.Failed, r.Result);
            Assert.Equal(new[] { msg }, r.Errors.ToArray());
            Assert.Null(BackupLog.WriteTarget(r, tb));
            Assert.Equal(ziel, Bytes(dst));

            // eigener Job, aber lokaler Stand fehlt (Datenordner geleert): kein Beweis, also auch nicht
            string state = StateDir(a);
            File.Delete(Path.Combine(state, "letzter.tsv.gz"));
            var r2 = Run(a, 33);
            Assert.Equal(BackupResult.Failed, r2.Result);
            Assert.Equal(new[] { msg }, r2.Errors.ToArray());
            Assert.Equal(ziel, Bytes(dst));
            Assert.False(File.Exists(Path.Combine(state, "letzter.tsv.gz")));
            Assert.False(File.Exists(Path.Combine(state, "abgleich.txt")));
        }

        [Fact]
        public void Marker_Unreadable_Fails_NotOverwritten()
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            AssertOk(Run(job, 41));
            File.WriteAllText(Marker, "irgendwas\r\n" + job.Id + "\r\n");
            var ziel = Bytes(dst);
            Src("a.txt", "eins, geändert", M2);

            var r = Run(job, 42);
            Assert.Equal(BackupResult.Failed, r.Result);
            Assert.Single(r.Errors);
            Assert.Contains("job.txt", r.Errors[0]);
            Assert.Equal(ziel, Bytes(dst));
        }

        // ---------- Stufe 2 ----------
        [Fact]
        public void SourceWithoutName_IsNamedLikeItsFolder_NotMixedIntoTargetRoot()
        {
            Src("a.txt", "eins", M1);
            var job = new BackupJob { Name = "Test", Hash = true };
            job.Sources.Add(new BackupSource { Path = src });     // von Hand angelegt, ohne AddSource: kein Name
            job.Targets.Add(target);
            AssertOk(Run(job, 1));
            Assert.Equal("Docs", job.Sources[0].Name);
            Assert.Equal("eins", File.ReadAllText(Akt(@"Docs\a.txt")));
            Assert.Equal(new[] { "Docs" }, Directory.GetFileSystemEntries(Path.Combine(dst, "aktuell")).Select(Path.GetFileName).ToArray());
            Assert.Equal(new[] { "Docs/a.txt" }, Stand(1).Files.Keys.ToArray());
        }

        // ---------- Stand 8: Beanspruchen nur von Hand (F1), restic-Ordner, Ziel voll (U17) ----------

        // Ohne MayClaim (Lauf ohne Fenster) übernimmt der Kern keinen Ordner ohne job.txt dieses Jobs: nichts geschrieben, kein Stempel
        // (also auch kein Protokoll am Ziel); ein Probelauf darf; ein schon gebundener Ordner läuft
        [Fact]
        public void MayClaimOff_UnboundTarget_Unclaimed_NothingWritten()
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            var r = BackupRunner.Run(job, target, new RunOptions { Now = T(1), MayClaim = false }, new Progress());
            Assert.Equal(BackupResult.Failed, r.Result);
            Assert.True(r.Unclaimed);
            Assert.Null(r.Stamp);
            Assert.Null(BackupLog.WriteTarget(r, target));
            Assert.Empty(Directory.GetFileSystemEntries(dst));
            AssertOk(BackupRunner.Run(job, target, new RunOptions { Now = T(2), MayClaim = false, DryRun = true }, new Progress()));
            Assert.Empty(Directory.GetFileSystemEntries(dst));

            AssertOk(Run(job, 3));
            Src("a.txt", "zwei", M2);
            var r2 = BackupRunner.Run(job, target, new RunOptions { Now = T(4), MayClaim = false }, new Progress());
            AssertOk(r2);
            Assert.False(r2.Unclaimed);
            Assert.Equal("zwei", File.ReadAllText(Akt(@"Docs\a.txt")));
        }

        [Fact]
        public void ResticRepoFolder_Refused_ChangesNothing()
        {
            Src("a.txt", "eins", M1);
            File.WriteAllText(Path.Combine(dst, "config"), "restic");
            Directory.CreateDirectory(Path.Combine(dst, "keys"));
            File.WriteAllText(Path.Combine(dst, "keys", "0123"), "schlüssel");
            var ziel = Bytes(dst);
            var r = Run(Job(), 1);
            Assert.Equal(BackupResult.Failed, r.Result);
            Assert.Equal(new[] { L.T("Im Zielordner liegt eine verschlüsselte Sicherung (restic) – bitte einen eigenen Zielordner wählen.") }, r.Errors.ToArray());
            Assert.Equal(ziel, Bytes(dst));
            // nur „config“ ohne „keys“ ist kein Repository
            Directory.Delete(Path.Combine(dst, "keys"), true);
            AssertOk(Run(Job(), 2));
        }

        // U17: Windows-Fehler 0x70 (Datenträger voll) bzw. 0x27 (Datenträger voll, Handle) → „Ziel voll“ mit Hinweis auf versionen; der nächste
        // Lauf setzt fort. Testhaken FailAfter = "diskfull" im regulären Lauf und im Abgleich
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void DiskFullException_QuotaFull_NextRunCompletes(bool full)
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "eins, geändert", M2);
            Src("b.txt", "neu", M2);
            var r = BackupRunner.Run(job, target, new RunOptions { MayClaim = true, Now = T(2), Full = full, FailAfter = "diskfull" }, new Progress());
            Assert.Equal(BackupResult.QuotaFull, r.Result);
            Assert.Equal(BackupLog.TargetFullText(StoreMode.TimeTravel), r.Errors[0]);
            Assert.Empty(Partials());
            AssertOk(Run(job, 3));
            Assert.Equal("eins, geändert", File.ReadAllText(Akt(@"Docs\a.txt")));
            Assert.Equal("neu", File.ReadAllText(Akt(@"Docs\b.txt")));
        }

        // Korrektur I1: „kaum noch Platz nach einem Fehler“ heißt nur dann „Ziel voll“, wenn der Lauf das Ziel schon ändert – eine Ablehnung der
        // Zielbindung (fremder Job, restic-Ordner) auf einem fast vollen Datenträger bleibt „Fehlgeschlagen“ mit ihrem Grund, ohne „versionen“
        [Fact]
        public void RefusedTarget_NearlyFullDisk_FailedWithReason_NoVersionenHint()
        {
            Src("a.txt", "eins", M1);
            var a = Job();
            AssertOk(Run(a, 1));
            var ziel = Bytes(dst);
            BackupTarget tb;
            var b = OtherJob(out tb);
            BackupRunner.FreeBytes = path => 0;
            var r = BackupRunner.Run(b, tb, new RunOptions { MayClaim = true, Now = T(2) }, new Progress());
            Assert.Equal(BackupResult.Failed, r.Result);
            Assert.Equal(new[] { ForeignMsg(a) }, r.Errors.ToArray());
            var dry = BackupRunner.Run(b, tb, new RunOptions { MayClaim = true, Now = T(3), DryRun = true }, new Progress());
            Assert.Equal(BackupResult.Failed, dry.Result);
            Assert.DoesNotContain(dry.Errors, e => e.Contains("versionen"));
            Assert.Equal(ziel, Bytes(dst));

            string other = Path.Combine(dir.Path, "restic");
            Directory.CreateDirectory(Path.Combine(other, "keys"));
            File.WriteAllText(Path.Combine(other, "config"), "restic");
            var tr = new BackupTarget { Name = "R", Path = other };
            var rr = BackupRunner.Run(Job(), tr, new RunOptions { MayClaim = true, Now = T(4) }, new Progress());
            Assert.Equal(BackupResult.Failed, rr.Result);
            Assert.DoesNotContain(rr.Errors, e => e.Contains("versionen"));
        }

        // Korrektur I2: „Datenträger voll“ aus System.IO betrifft das eigene Laufwerk (Datenordner, Temp-Dateien), nicht das Ziel – eigener Text,
        // „Fehlgeschlagen“, kein Hinweis auf versionen; der nächste Lauf setzt fort
        [Fact]
        public void LocalDiskFull_Failed_OwnText()
        {
            Src("a.txt", "eins", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "eins, geändert", M2);
            var r = Run(job, 2, failAfter: "localfull");
            Assert.Equal(BackupResult.Failed, r.Result);
            string err = Assert.Single(r.Errors);
            Assert.StartsWith(L.F("Auf dem eigenen Laufwerk ist kein Platz für den Zwischenstand der Sicherung (Datenordner oder Temp-Ordner): {0}", ""), err);
            Assert.DoesNotContain("versionen", err);
            AssertOk(Run(job, 3));
            Assert.Equal("eins, geändert", File.ReadAllText(Akt(@"Docs\a.txt")));
        }

        [Fact]
        public void QuotaFullTexts_LocalAndNetwork()
        {
            L.Init("de");
            Assert.Equal("Am Ziel ist kein Platz mehr frei.", RcloneErrors.Text(RcloneProblem.QuotaFull, TargetKind.Local));
            Assert.Equal("Am Ziel ist kein Platz mehr frei.", RcloneErrors.Text(RcloneProblem.QuotaFull, TargetKind.Network));
            Assert.Equal("Der Speicher bei OneDrive ist voll.", RcloneErrors.Text(RcloneProblem.QuotaFull, TargetKind.OneDrive));
            Assert.Equal("Am Ziel ist kein Platz mehr frei. Ältere Fassungen liegen in „versionen“ und lassen sich dort von Hand löschen.",
                BackupLog.TargetFullText(StoreMode.TimeTravel));
            Assert.Equal("Am Ziel ist kein Platz mehr frei.", BackupLog.TargetFullText(StoreMode.Mirror));
            Assert.True(BackupRunner.IsDiskFull(new IOException("voll", unchecked((int)0x80070070))));
            Assert.True(BackupRunner.IsDiskFull(new IOException("voll", unchecked((int)0x80070027))));
            Assert.False(BackupRunner.IsDiskFull(new IOException("gesperrt", unchecked((int)0x80070020))));
            Assert.False(BackupRunner.IsDiskFull(new InvalidOperationException("x")));
        }
    }
}
