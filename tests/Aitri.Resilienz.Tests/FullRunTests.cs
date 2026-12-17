using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>Abgleichlauf (rclone sync mit --backup-dir).</summary>
    [Collection("BackupPaths")]
    public class FullRunTests : IDisposable
    {
        readonly TestDir dir = new TestDir();
        string src, dst, data;
        BackupTarget target;

        public FullRunTests()
        {
            Setup(dir.Path);
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
        }

        // Quelle, Ziel und Datenordner unterhalb von basis (für zwei getrennte Ausgangslagen)
        void Setup(string basis)
        {
            src = Path.Combine(basis, "quelle", "Docs");
            dst = Path.Combine(basis, "ziel");
            data = Path.Combine(basis, "daten");
            Directory.CreateDirectory(src);
            Directory.CreateDirectory(dst);
            BackupPaths.DataDirOverride = data;
            target = new BackupTarget { Name = "Z", Path = dst };
        }

        public void Dispose()
        {
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            BackupRunner.TestLister = null;
            dir.Dispose();
        }

        // ---------- Helfer ----------
        static DateTime T(int n) { return new DateTime(2026, 4, 1, 10, 0, 0).AddSeconds(n); }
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

        StateIndex Letzter(BackupJob job)
        {
            using (var f = File.OpenRead(Path.Combine(StateDir(job), "letzter.tsv.gz")))
                return StateIndex.Read(f);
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

        static SortedDictionary<string, string> Tree(string root)
        {
            var d = new SortedDictionary<string, string>(StringComparer.Ordinal);
            if (!Directory.Exists(root)) return d;
            foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                d[Path.GetRelativePath(root, f).Replace('\\', '/')] = File.ReadAllText(f);
            return d;
        }

        static string[] Keys(StateIndex st) { return st.Files.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray(); }

        static void SetOffline(string path, bool on)
        {
            var a = File.GetAttributes(path);
            File.SetAttributes(path, on ? a | FileAttributes.Offline : a & ~FileAttributes.Offline);
        }

        // ---------- Tests aus dem Plan ----------
        [Fact]
        public void Full_DetectsTargetDrift()
        {
            Src("a.txt", "eins", M1);
            Src(@"sub\b.txt", "zwei", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            File.Delete(Akt(@"Docs\a.txt"));                 // von Hand im Ziel gelöscht

            AssertOk(Run(job, 2));                            // regulärer Lauf merkt es nicht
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
        public void Full_WithoutLocalIndex_Works()
        {
            Src("a.txt", "alt", M1);
            Src("b.txt", "bleibt", M1);
            Src("c.txt", "weg", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "neu und länger", M2);
            File.Delete(Path.Combine(src, "c.txt"));
            Src(@"sub\d.txt", "dazu", M2);
            Directory.Delete(data, true);                     // lokaler Datenordner leer

            var r = Run(job, 2);                              // ohne Full: fehlender Index erzwingt den Abgleich
            AssertOk(r);
            Assert.True(r.Full);
            Assert.Equal(S(2), r.Stamp);
            Assert.Equal(Tree(src), Tree(Path.Combine(dst, "aktuell", "Docs")));
            Assert.Equal("alt", File.ReadAllText(Ver(2, @"Docs\a.txt")));
            Assert.Equal("weg", File.ReadAllText(Ver(2, @"Docs\c.txt")));
            Assert.Equal(2, r.Versioned);

            var st = Stand(2);
            Assert.Equal(new[] { "Docs/a.txt", "Docs/b.txt", "Docs/sub/d.txt" }, Keys(st));
            Assert.Equal(Sha("neu und länger"), st.Files["Docs/a.txt"].Hash);
            Assert.Equal(Sha("bleibt"), st.Files["Docs/b.txt"].Hash);
            Assert.Equal(Sha("dazu"), st.Files["Docs/sub/d.txt"].Hash);
            Assert.Equal(Keys(st), Keys(Letzter(job)));

            var j = Journal(2);
            Assert.Equal(new[] { "Docs/a.txt", "Docs/c.txt" }, j.Select(m => m.Rel).OrderBy(x => x, StringComparer.Ordinal).ToArray());
            Assert.All(j, m => Assert.Equal(S(2), m.Stamp));
            Assert.Equal("versionen/" + S(2) + "/Docs/a.txt", TimeTravel.Locate(Stand(1), "Docs/a.txt", j));
            Assert.Equal("versionen/" + S(2) + "/Docs/c.txt", TimeTravel.Locate(Stand(1), "Docs/c.txt", j));
            Assert.True(File.Exists(Path.Combine(dst, "LIESMICH.txt")));
            Assert.Empty(Directory.GetFiles(dst, "*.tmp", SearchOption.AllDirectories));
        }

        // Ausgangslage: Lauf 1, dann geändert / gelöscht / neu / Groß-Klein unverändert
        void Scenario(bool full, out BackupJob job, out RunReport r)
        {
            Src("a.txt", "alt", M1);
            Src("b.txt", "bleibt", M1);
            Src("c.txt", "weg", M1);
            Src(@"sub\x[1] {y} #.txt", "sonder", M1);
            Src(@"sub\tief\z.txt", "z alt", M1);
            job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "neu und länger", M2);
            File.Delete(Path.Combine(src, "c.txt"));
            Src(@"sub\tief\z.txt", "z neu, länger", M2);
            Src(@"neu\n.txt", "n", M2);
            r = Run(job, 2, full: full);
            AssertOk(r);
        }

        [Fact]
        public void Full_And_Regular_SameResult()
        {
            Setup(Path.Combine(dir.Path, "regulaer"));
            BackupJob jr; RunReport rr;
            Scenario(false, out jr, out rr);
            Assert.False(rr.Full);
            var aktR = Tree(Path.Combine(dst, "aktuell"));
            var verR = Tree(Path.Combine(dst, "versionen"));
            var stR = Stand(2);
            var jR = Journal(2);

            Setup(Path.Combine(dir.Path, "abgleich"));
            BackupJob jf; RunReport rf;
            Scenario(true, out jf, out rf);
            Assert.True(rf.Full);
            var stF = Stand(2);
            var jF = Journal(2);

            Assert.Equal(aktR, Tree(Path.Combine(dst, "aktuell")));
            Assert.Equal(verR, Tree(Path.Combine(dst, "versionen")));
            Assert.Equal(Keys(stR), Keys(stF));
            foreach (var k in Keys(stR))
            {
                Assert.Equal(stR.Files[k].Size, stF.Files[k].Size);
                Assert.Equal(stR.Files[k].WriteTime, stF.Files[k].WriteTime);
                Assert.Equal(stR.Files[k].Hash, stF.Files[k].Hash);
            }
            Func<List<MoveRecord>, string[]> js = l => l.Select(m => m.Stamp + "|" + m.Rel + "|" + m.Size + "|" + m.WriteTime).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Assert.Equal(js(jR), js(jF));
            Assert.Equal(rr.New, rf.New);
            Assert.Equal(rr.Changed, rf.Changed);
            Assert.Equal(rr.Deleted, rf.Deleted);
            Assert.Equal(rr.Versioned, rf.Versioned);
        }

        [Fact]
        public void Full_KeepsOnlinePlaceholdersAtTarget()
        {
            Src("a.txt", "lokal", M1);
            string c = Src("cloud.txt", "gesichert", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Assert.Equal("gesichert", File.ReadAllText(Akt(@"Docs\cloud.txt")));

            // jetzt nur noch Platzhalter, die Cloud-Fassung ist inzwischen eine andere
            Src("cloud.txt", "in der Cloud geändert", M2);
            SetOffline(c, true);
            string n = Src("nurcloud.txt", "nie lokal", M2);
            SetOffline(n, true);

            var r = Run(job, 2, full: true);
            AssertOk(r);
            Assert.Equal(2, r.Online);
            Assert.Equal("gesichert", File.ReadAllText(Akt(@"Docs\cloud.txt")));   // bleibt im Ziel
            Assert.False(File.Exists(Akt(@"Docs\nurcloud.txt")));                  // nicht heruntergeladen
            Assert.False(Directory.Exists(Path.Combine(dst, "versionen")));
            var st = Stand(2);
            Assert.Equal(new[] { "Docs/a.txt", "Docs/cloud.txt" }, Keys(st));
            Assert.Equal(Stand(1).Files["Docs/cloud.txt"].WriteTime, st.Files["Docs/cloud.txt"].WriteTime);
            Assert.False(st.Files["Docs/cloud.txt"].Online);
            Assert.Equal(Sha("gesichert"), st.Files["Docs/cloud.txt"].Hash);
        }

        // ---------- zusätzliche Tests (Controller) ----------
        [Fact]
        public void Full_ExcludesUnreadableFolder_KeepsTargetContent()
        {
            Src("a.txt", "a", M1);
            Src(@"sub\x.txt", "x alt", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            // rclone kann sub lesen und sähe die Änderung; für das Einlesen ist sub nicht lesbar
            Src(@"sub\x.txt", "x neu, länger", M2);
            string sub = Path.Combine(src, "sub");
            BackupRunner.TestLister = d =>
            {
                if (string.Equals(d, sub, StringComparison.OrdinalIgnoreCase)) return null;
                int e;
                return Native.List(d, out e);
            };
            RunReport r;
            try { r = Run(job, 2, full: true); }
            finally { BackupRunner.TestLister = null; }
            Assert.NotEqual(BackupResult.Failed, r.Result);
            Assert.Equal("x alt", File.ReadAllText(Akt(@"Docs\sub\x.txt")));
            Assert.False(Directory.Exists(Path.Combine(dst, "versionen")));
            var st = Stand(2);
            Assert.True(st.Files.ContainsKey("Docs/sub/x.txt"));
            Assert.Equal(Stand(1).Files["Docs/sub/x.txt"].WriteTime, st.Files["Docs/sub/x.txt"].WriteTime);
            Assert.True(st.Files.ContainsKey("Docs/a.txt"));
        }

        [Fact]
        public void Full_EntryMissingInTarget_NotIndexed()
        {
            // nicht lesbarer Ordner: alter Eintrag wird übernommen – aber nur, wenn die Fassung noch in aktuell liegt
            Src("a.txt", "a", M1);
            Src(@"sub\x.txt", "x", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            File.Delete(Akt(@"Docs\sub\x.txt"));
            string sub = Path.Combine(src, "sub");
            BackupRunner.TestLister = d =>
            {
                if (string.Equals(d, sub, StringComparison.OrdinalIgnoreCase)) return null;
                int e;
                return Native.List(d, out e);
            };
            RunReport r;
            try { r = Run(job, 2, full: true); }
            finally { BackupRunner.TestLister = null; }
            Assert.Equal(BackupResult.Warnings, r.Result);
            Assert.Contains(r.Warnings, w => w.Contains("Docs/sub/x.txt"));
            Assert.Equal(new[] { "Docs/a.txt" }, Keys(Stand(2)));
        }

        [Fact]
        public void Full_ReusesHash_OfUnchangedFiles()
        {
            Src("a.txt", "a", M1);
            Src("b.txt", "b", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            // Prüfsumme im lokalen Stand gezielt verfälschen: Wird sie übernommen, ist nicht neu gerechnet worden
            string letzter = Path.Combine(StateDir(job), "letzter.tsv.gz");
            var st = Letzter(job);
            st.Files["Docs/a.txt"].Hash = "sha256:uebernommen";
            using (var f = File.Create(letzter)) st.Write(f);
            Src("b.txt", "b neu", M2);

            AssertOk(Run(job, 2, full: true));
            Assert.Equal("sha256:uebernommen", Stand(2).Files["Docs/a.txt"].Hash);
            Assert.Equal(Sha("b neu"), Stand(2).Files["Docs/b.txt"].Hash);
        }

        [Fact]
        public void Full_UnreadableSource_IsNotSynced()
        {
            Src("a.txt", "a", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Directory.Move(src, src + "-weg");               // Quelle nicht erreichbar
            var r = Run(job, 2, full: true);
            Assert.Equal(BackupResult.Warnings, r.Result);
            Assert.Equal("a", File.ReadAllText(Akt(@"Docs\a.txt")));
            Assert.False(Directory.Exists(Path.Combine(dst, "versionen")));
            Assert.True(Stand(2).Files.ContainsKey("Docs/a.txt"));
        }

        [Fact]
        public void Full_UnreadableSourceRoot_IsNotSynced()
        {
            // Einlesen scheitert an der Quellwurzel, rclone könnte sie lesen: trotzdem kein Abgleich
            Src("a.txt", "a alt", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "a neu, länger", M2);
            Src("b.txt", "b", M2);
            BackupRunner.TestLister = d =>
            {
                if (string.Equals(d, src, StringComparison.OrdinalIgnoreCase)) return null;
                int e;
                return Native.List(d, out e);
            };
            RunReport r;
            try { r = Run(job, 2, full: true); }
            finally { BackupRunner.TestLister = null; }
            Assert.NotEqual(BackupResult.Failed, r.Result);
            Assert.Equal("a alt", File.ReadAllText(Akt(@"Docs\a.txt")));
            Assert.False(File.Exists(Akt(@"Docs\b.txt")));
            Assert.False(Directory.Exists(Path.Combine(dst, "versionen")));
            Assert.Equal(new[] { "Docs/a.txt" }, Keys(Stand(2)));
        }

        [Fact]
        public void Full_CaseOnlyRename_TargetGetsNewCase()
        {
            Src("Rechnung.pdf", "inhalt", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            string p = Path.Combine(src, "Rechnung.pdf");
            File.Move(p, p + ".tmp");
            File.Move(p + ".tmp", Path.Combine(src, "rechnung.pdf"));
            AssertOk(Run(job, 2, full: true));
            Assert.Equal(new[] { "rechnung.pdf" }, Directory.GetFiles(Path.Combine(dst, "aktuell", "Docs")).Select(Path.GetFileName).ToArray());
            Assert.Equal("Docs/rechnung.pdf", Stand(2).Files["Docs/rechnung.pdf"].Rel);
        }

        [Fact]
        public void Full_Resume_AfterAbort()
        {
            Src("a.txt", "a alt", M1);
            Src("b.txt", "b weg", M1);
            Src("c.txt", "c bleibt", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "a neu", M2);
            File.Delete(Path.Combine(src, "b.txt"));
            Src("d.txt", "d neu", M2);

            var r2 = Run(job, 2, full: true, failAfter: "sync");
            Assert.Equal(BackupResult.Failed, r2.Result);
            Assert.True(File.Exists(Path.Combine(StateDir(job), "abgleich.txt")));
            Assert.False(File.Exists(Path.Combine(dst, "_archivemanager", "staende", S(2) + ".tsv.gz")));
            Assert.Equal(S(1), Letzter(job).Stamp);

            var r3 = Run(job, 3);                             // regulär angefordert, setzt den Abgleich fort
            AssertOk(r3);
            Assert.True(r3.Full);
            Assert.Equal(S(2), r3.Stamp);
            Assert.Equal(Tree(src), Tree(Path.Combine(dst, "aktuell", "Docs")));
            Assert.Equal("a alt", File.ReadAllText(Ver(2, @"Docs\a.txt")));
            Assert.Equal("b weg", File.ReadAllText(Ver(2, @"Docs\b.txt")));
            var j = Journal(2);
            Assert.Equal(new[] { "Docs/a.txt", "Docs/b.txt" }, j.Select(m => m.Rel).OrderBy(x => x, StringComparer.Ordinal).ToArray());
            Assert.Equal(2, r3.Versioned);
            Assert.Equal(new[] { "Docs/a.txt", "Docs/c.txt", "Docs/d.txt" }, Keys(Stand(2)));
            Assert.False(File.Exists(Path.Combine(StateDir(job), "abgleich.txt")));
            Assert.False(Directory.Exists(Ver(3, "")));

            AssertOk(Run(job, 4));                            // danach wieder regulär
            Assert.False(Run(job, 5).Full);
        }

        [Fact]
        public void Full_Resume_SourceChangedAgain_KeepsSavedVersion()
        {
            // Nach dem Abbruch liegt in aktuell die (nie in einem Stand geführte) Fassung v2,
            // in versionen/<Stempel> die gesicherte v1. Der fortgesetzte Abgleich darf v1 nicht
            // mit v2 überschreiben.
            Src("a.txt", "v1", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "v2 länger", M2);
            Assert.Equal(BackupResult.Failed, Run(job, 2, full: true, failAfter: "sync").Result);
            Assert.Equal("v2 länger", File.ReadAllText(Akt(@"Docs\a.txt")));
            Src("a.txt", "v3 noch länger", M2.AddDays(1));

            var r = Run(job, 3);
            AssertOk(r);
            Assert.Equal(S(2), r.Stamp);
            Assert.Equal("v1", File.ReadAllText(Ver(2, @"Docs\a.txt")));
            Assert.Equal("v3 noch länger", File.ReadAllText(Akt(@"Docs\a.txt")));
            var j = Journal(2);
            Assert.Single(j);
            Assert.Equal("versionen/" + S(2) + "/Docs/a.txt", TimeTravel.Locate(Stand(1), "Docs/a.txt", j));
            Assert.Equal(Sha("v3 noch länger"), Stand(2).Files["Docs/a.txt"].Hash);
        }

        [Fact]
        public void Regular_Abort_Then_Full_ReusesStamp_KeepsSavedVersion()
        {
            Src("a.txt", "v1", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "v2 länger", M2);
            Assert.Equal(BackupResult.Failed, Run(job, 2, failAfter: "copy").Result);
            Assert.True(File.Exists(Path.Combine(StateDir(job), "offen.tsv")));
            Src("a.txt", "v3 noch länger", M2.AddDays(1));

            var r = Run(job, 3, full: true);
            AssertOk(r);
            Assert.Equal(S(2), r.Stamp);
            Assert.Equal("v1", File.ReadAllText(Ver(2, @"Docs\a.txt")));
            Assert.Equal("v3 noch länger", File.ReadAllText(Akt(@"Docs\a.txt")));
            Assert.Single(Journal(2));
            Assert.Equal("versionen/" + S(2) + "/Docs/a.txt", TimeTravel.Locate(Stand(1), "Docs/a.txt", Journal(2)));
            Assert.False(File.Exists(Path.Combine(StateDir(job), "offen.tsv")));
        }

        [Fact]
        public void Full_SkippedJunk_NotDeletedOrCopied()
        {
            Src("a.txt", "a", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            // im Ziel liegen Datenmüll-Dateien (z. B. aus der Zeit vor dem Ausschluss)
            Directory.CreateDirectory(Akt(@"Docs\.Trashes"));
            File.WriteAllText(Akt(@"Docs\Thumbs.db"), "ziel");
            File.WriteAllText(Akt(@"Docs\.Trashes\t.txt"), "ziel");
            Src("Thumbs.db", "quelle, anders", M2);
            Src(@".Trashes\t.txt", "quelle, anders", M2);
            Src("neu.tmp", "temp", M2);

            var r = Run(job, 2, full: true);
            AssertOk(r);
            Assert.Equal(3, r.Skipped);
            Assert.Equal("ziel", File.ReadAllText(Akt(@"Docs\Thumbs.db")));
            Assert.Equal("ziel", File.ReadAllText(Akt(@"Docs\.Trashes\t.txt")));
            Assert.False(File.Exists(Akt(@"Docs\neu.tmp")));
            Assert.False(Directory.Exists(Path.Combine(dst, "versionen")));
            Assert.Equal(new[] { "Docs/a.txt" }, Keys(Stand(2)));
        }

        // ---------- Fix-Runde 1 ----------
        List<MoveRecord> AllJournals()
        {
            var l = new List<MoveRecord>();
            string d = Path.Combine(dst, "_archivemanager", "verschoben");
            if (Directory.Exists(d))
                foreach (var f in Directory.GetFiles(d, "*.tsv"))
                    using (var s = File.OpenRead(f)) l.AddRange(MoveJournal.Read(s));
            return l;
        }

        [Fact]
        public void Full_IoError_PendingDeletion_StaysInStand_LaterVersioned()
        {
            Src("a.txt", "a", M1);
            Src("d.txt", "d alt", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            File.Delete(Path.Combine(src, "d.txt"));
            string n = Src("neu.txt", "neu", M2);
            RunReport r2;
            using (new FileStream(n, FileMode.Open, FileAccess.Read, FileShare.None))
                r2 = Run(job, 2, full: true);                // rclone löscht nach dem Dateifehler nichts
            Assert.Equal(BackupResult.Warnings, r2.Result);
            Assert.Equal("d alt", File.ReadAllText(Akt(@"Docs\d.txt")));
            Assert.True(Stand(2).Files.ContainsKey("Docs/d.txt"));
            Assert.Contains(r2.Warnings, w => w.Contains("Docs/d.txt"));

            Src("d.txt", "d neu, länger", M2);               // gleicher Pfad, neuer Inhalt
            AssertOk(Run(job, 3));
            Assert.Equal("d neu, länger", File.ReadAllText(Akt(@"Docs\d.txt")));
            string loc = TimeTravel.Locate(Stand(1), "Docs/d.txt", AllJournals());
            Assert.StartsWith("versionen/", loc);
            Assert.Equal("d alt", File.ReadAllText(Path.Combine(dst, loc)));
        }

        [Fact]
        public void Full_RemovedSource_IsVersioned()
        {
            string s2 = Path.Combine(dir.Path, "q2", "Extra");
            dir.Make(@"q2\Extra\e.txt", "extra");
            dir.Make(@"q2\Extra\u\f.txt", "f");
            Src("a.txt", "a", M1);
            var job = Job();
            job.AddSource(s2);
            AssertOk(Run(job, 1));
            Assert.Equal("extra", File.ReadAllText(Akt(@"Extra\e.txt")));

            job.Sources.RemoveAll(x => x.Path == s2);
            var r = Run(job, 2, full: true);
            AssertOk(r);
            Assert.False(File.Exists(Akt(@"Extra\e.txt")));
            Assert.Equal("extra", File.ReadAllText(Ver(2, @"Extra\e.txt")));
            Assert.Equal("f", File.ReadAllText(Ver(2, @"Extra\u\f.txt")));
            Assert.Equal(new[] { "Extra/e.txt", "Extra/u/f.txt" }, Journal(2).Select(m => m.Rel).OrderBy(x => x, StringComparer.Ordinal).ToArray());
            Assert.Equal(new[] { "Docs/a.txt" }, Keys(Stand(2)));
            Assert.Equal("versionen/" + S(2) + "/Extra/e.txt", TimeTravel.Locate(Stand(1), "Extra/e.txt", Journal(2)));
        }

        [Fact]
        public void Regular_NewFile_OverOccupant_VersionsOccupant()
        {
            Src("a.txt", "a", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            File.WriteAllText(Akt(@"Docs\x.txt"), "fremd");    // Pfad in aktuell schon belegt
            Src("x.txt", "neu, länger", M2);
            var r = Run(job, 2);
            AssertOk(r);
            Assert.False(r.Full);
            Assert.Equal("neu, länger", File.ReadAllText(Akt(@"Docs\x.txt")));
            Assert.Equal("fremd", File.ReadAllText(Ver(2, @"Docs\x.txt")));
            Assert.Equal(new[] { "Docs/x.txt" }, Journal(2).Select(m => m.Rel).ToArray());
        }

        [Fact]
        public void Full_WithoutLocalIndex_UsesTargetStand()
        {
            Src("a.txt", "a alt", M1);
            Src("b.txt", "b", M1);
            var job = Job();
            AssertOk(Run(job, 10));
            // Stand im Ziel so, wie ihn ein Ziel mit grober Zeitauflösung zeigt (Zeit 1 s neben der Datei),
            // dazu eine erkennbare Prüfsumme für die unveränderte Datei
            string stPath = Path.Combine(dst, "_archivemanager", "staende", S(10) + ".tsv.gz");
            var st = Stand(10);
            st.Files["Docs/a.txt"].WriteTime += 10000000L;
            st.Files["Docs/b.txt"].Hash = "sha256:aus-dem-ziel";
            using (var f = File.Create(stPath)) st.Write(f);
            Src("a.txt", "a neu, länger", M2);
            Directory.Delete(data, true);

            var r = Run(job, 5);                              // Uhr geht nach
            AssertOk(r);
            Assert.True(r.Full);
            Assert.Equal(S(11), r.Stamp);
            Assert.Equal(1, r.Changed);
            Assert.Equal(0, r.New);
            Assert.Equal("sha256:aus-dem-ziel", Stand(11).Files["Docs/b.txt"].Hash);
            var j = Journal(11);
            Assert.Equal(st.Files["Docs/a.txt"].WriteTime, j.Single().WriteTime);
            Assert.Equal("versionen/" + S(11) + "/Docs/a.txt", TimeTravel.Locate(Stand(10), "Docs/a.txt", j));
        }

        [Fact]
        public void Full_Resume_UnreadableFolder_KeepsItsCopy()
        {
            Src("a.txt", "a", M1);
            Src(@"sub\b.txt", "b alt", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src(@"sub\b.txt", "b neu, länger", M2);
            Assert.Equal(BackupResult.Failed, Run(job, 2, failAfter: "copy").Result);
            string sub = Path.Combine(src, "sub");
            BackupRunner.TestLister = d =>
            {
                if (string.Equals(d, sub, StringComparison.OrdinalIgnoreCase)) return null;
                int e;
                return Native.List(d, out e);
            };
            RunReport r;
            try { r = Run(job, 3, full: true); }
            finally { BackupRunner.TestLister = null; }
            Assert.NotEqual(BackupResult.Failed, r.Result);
            Assert.Equal(S(2), r.Stamp);
            Assert.Equal("b neu, länger", File.ReadAllText(Akt(@"Docs\sub\b.txt")));   // einzige Kopie bleibt
            Assert.Equal("b alt", File.ReadAllText(Ver(2, @"Docs\sub\b.txt")));
        }

        [Fact]
        public void Full_DryRun_ChangesNothing()
        {
            Src("a.txt", "a", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("a.txt", "a geändert", M2);
            Src("b.txt", "b", M2);
            File.Delete(Akt(@"Docs\a.txt"));
            var before = Tree(dst);
            byte[] letzter = File.ReadAllBytes(Path.Combine(StateDir(job), "letzter.tsv.gz"));
            var r = Run(job, 2, full: true, dry: true);
            Assert.NotEqual(BackupResult.Failed, r.Result);
            Assert.True(r.Full);
            Assert.Equal(1, r.New);
            Assert.Equal(1, r.Changed);
            Assert.Equal(before, Tree(dst));
            Assert.Equal(letzter, File.ReadAllBytes(Path.Combine(StateDir(job), "letzter.tsv.gz")));
            Assert.False(File.Exists(Path.Combine(StateDir(job), "abgleich.txt")));
        }

        [Fact]
        public void Full_LockedSourceFile_OmittedAndWarned()
        {
            Src("a.txt", "a", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            string n = Src("neu.txt", "neu", M2);
            Src("frei.txt", "frei", M2);
            RunReport r;
            using (new FileStream(n, FileMode.Open, FileAccess.Read, FileShare.None))
                r = Run(job, 2, full: true);
            Assert.True(r.Result == BackupResult.Warnings, "Ergebnis " + r.Result + ": " + string.Join(" | ", r.Errors));
            Assert.Contains(r.Warnings, w => w.Contains("neu.txt"));
            Assert.Equal("frei", File.ReadAllText(Akt(@"Docs\frei.txt")));
            Assert.Equal(new[] { "Docs/a.txt", "Docs/frei.txt" }, Keys(Stand(2)));

            AssertOk(Run(job, 3, full: true));
            Assert.Equal("neu", File.ReadAllText(Akt(@"Docs\neu.txt")));
            Assert.True(Stand(3).Files.ContainsKey("Docs/neu.txt"));
        }

        // ---------- Abschlussprüfung des Zweigs ----------
        // Datei mit beliebigem Namen anlegen (auch Leerzeichen oder Punkt am Ende: nur mit \\?\)
        string SrcRaw(string rel, string content, DateTime mtime)
        {
            string full = Raw(Path.Combine(src, rel));
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, content);
            File.SetLastWriteTime(full, mtime);
            return full;
        }

        static string Raw(string path) { return @"\\?\" + path; }
        static string ReadRaw(string path) { return File.ReadAllText(Raw(path)); }
        static bool ExistsRaw(string path) { return File.Exists(Raw(path)); }

        [Fact]
        public void Full_SpecialNames_SyncVersionsAndExcludes()
        {
            var names = new[] { "leer.txt ", "punkt.txt.", "voll＊breit？＜.txt", @"sub\Ende " };
            var clouds = new[] { "wolke＊？.txt", "wolke punkt.", "wolke leer " };
            foreach (var n in names) SrcRaw(n, "eins " + n, M1);
            SrcRaw("weg.txt ", "weg", M1);
            var cloudPaths = clouds.Select(n => SrcRaw(n, "gesichert " + n, M1)).ToArray();
            var job = Job();
            var r1 = Run(job, 1);                                  // erster Lauf: Abgleich
            AssertOk(r1);
            Assert.True(r1.Full);
            foreach (var n in names.Concat(clouds)) Assert.True(ExistsRaw(Akt("Docs\\" + n)), n);

            // geändert, gelöscht, und Platzhalter, deren Cloud-Fassung inzwischen eine andere ist
            foreach (var n in names) SrcRaw(n, "zwei, länger " + n, M2);
            File.Delete(Raw(Path.Combine(src, "weg.txt ")));
            for (int i = 0; i < clouds.Length; i++)
            {
                SrcRaw(clouds[i], "in der Cloud geändert " + clouds[i], M2);
                SetOffline(cloudPaths[i], true);
            }

            var r = Run(job, 2, full: true);
            AssertOk(r);
            Assert.Equal(clouds.Length, r.Online);
            foreach (var n in names)
            {
                Assert.Equal("zwei, länger " + n, ReadRaw(Akt("Docs\\" + n)));
                Assert.Equal("eins " + n, ReadRaw(Ver(2, "Docs\\" + n)));
            }
            Assert.False(ExistsRaw(Akt(@"Docs\weg.txt ")));
            Assert.Equal("weg", ReadRaw(Ver(2, @"Docs\weg.txt ")));
            var st = Stand(2);
            foreach (var n in clouds)
            {
                // vom Abgleich ausgenommen: bleibt im Ziel, nicht heruntergeladen, nicht versioniert
                Assert.Equal("gesichert " + n, ReadRaw(Akt("Docs\\" + n)));
                Assert.False(ExistsRaw(Ver(2, "Docs\\" + n)), n);
                Assert.Equal(Stand(1).Files["Docs/" + n].WriteTime, st.Files["Docs/" + n].WriteTime);
            }
            var j = Journal(2);
            Assert.Equal(names.Length + 1, j.Count);
            foreach (var n in names)
            {
                string rel = "Docs/" + n.Replace('\\', '/');
                Assert.Equal("versionen/" + S(2) + "/" + rel, TimeTravel.Locate(Stand(1), rel, j));
            }
        }

        [Fact]
        public void Full_Resume_CopyInAktuellWithinTolerance_KeepsSavedVersion()
        {
            // abgebrochener regulärer Lauf: versionen/<Stempel> hat die gesicherte Fassung, aktuell die
            // neue – aber mit einer Zeit, die nur bis auf die Toleranz stimmt
            Src("a.txt", "a", M1);
            Src("b.txt", "b alt", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("b.txt", "b neu, länger", M2);
            Assert.Equal(BackupResult.Failed, Run(job, 2, failAfter: "copy").Result);
            Assert.Equal("b alt", File.ReadAllText(Ver(2, @"Docs\b.txt")));
            File.SetLastWriteTime(Akt(@"Docs\b.txt"), M2.AddSeconds(1));

            var r = Run(job, 3, full: true);
            Assert.NotEqual(BackupResult.Failed, r.Result);
            Assert.Equal(S(2), r.Stamp);
            Assert.Equal("b alt", File.ReadAllText(Ver(2, @"Docs\b.txt")));        // gesicherte Fassung bleibt
            Assert.Equal("b neu, länger", File.ReadAllText(Akt(@"Docs\b.txt")));
            Assert.Equal("versionen/" + S(2) + "/Docs/b.txt", TimeTravel.Locate(Stand(1), "Docs/b.txt", Journal(2)));
            // die Kopie in aktuell blieb liegen: nicht entfernt und neu übertragen
            Assert.Equal(0, r.Bytes);
        }

        [Fact]
        public void Full_Resume_OtherContentWithinTolerance_KeepsSavedVersion()
        {
            // wie oben, aber in aktuell liegt eine andere Fassung gleicher Größe, deren Zeit nur bis auf die
            // Toleranz stimmt: rclone ersetzt sie und schöbe sie über die gesicherte Fassung in versionen
            Src("a.txt", "a", M1);
            Src("b.txt", "b alt", M1);
            var job = Job();
            AssertOk(Run(job, 1));
            Src("b.txt", "b neu, länger", M2);
            Assert.Equal(BackupResult.Failed, Run(job, 2, failAfter: "copy").Result);
            Src("b.txt", "B NEU, LÄNGER", M2.AddSeconds(1));      // gleiche Größe, eine Sekunde später

            var r = Run(job, 3, full: true);
            Assert.NotEqual(BackupResult.Failed, r.Result);
            Assert.Equal(S(2), r.Stamp);
            Assert.Equal("b alt", File.ReadAllText(Ver(2, @"Docs\b.txt")));        // gesicherte Fassung bleibt
            Assert.Equal("B NEU, LÄNGER", File.ReadAllText(Akt(@"Docs\b.txt")));
            Assert.Equal("versionen/" + S(2) + "/Docs/b.txt", TimeTravel.Locate(Stand(1), "Docs/b.txt", Journal(2)));
        }
    }
}
