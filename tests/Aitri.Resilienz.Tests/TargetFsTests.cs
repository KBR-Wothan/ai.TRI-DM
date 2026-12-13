using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>Zielzugriff über rclone: jeder Test (wo sinnvoll) für ein lokales Ziel und für dasselbe Verzeichnis
    /// über ein alias-Remote in Cloud-Adressform ("test:ziel/…").</summary>
    [Collection("BackupPaths")]
    public class TargetFsTests : IDisposable
    {
        static readonly int NoTraverseMaxDefault = TargetFs.NoTraverseMax;

        readonly TestDir dir = new TestDir();
        readonly string ziel;

        // Mit Bruchteilen von Sekunden (100 ns), in Winter- und Sommerzeit: die Umrechnung aus rclones Zeitangabe muss genau sein
        static readonly DateTime Winter = new DateTime(2025, 1, 15, 10, 20, 30, DateTimeKind.Utc).AddTicks(1234567);
        static readonly DateTime Summer = new DateTime(2025, 7, 15, 10, 20, 30, DateTimeKind.Utc).AddTicks(7654321);

        public TargetFsTests()
        {
            ziel = Path.Combine(dir.Path, "ziel");
            Directory.CreateDirectory(ziel);
            BackupPaths.DataDirOverride = Path.Combine(dir.Path, "daten");
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
        }

        public void Dispose()
        {
            TargetFs.NoTraverseMax = NoTraverseMaxDefault;
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            dir.Dispose();
        }

        // ---------- Helfer ----------

        // Ziel auf den Ordner sub im Testordner: lokal direkt, sonst über das alias-Remote (Cloud-Adressform)
        TargetFs Fs(bool remote, out Rclone rc, string sub = "ziel")
        {
            var t = remote ? TestRemote.Create(dir.Path, sub)
                : new BackupTarget { Name = "Lokal", Kind = TargetKind.Local, Path = Path.Combine(dir.Path, sub) };
            rc = Rclone.For(t);
            return new TargetFs(t, rc);
        }

        TargetFs Fs(bool remote) { return Fs(remote, out _); }

        // Datei unterhalb von ziel (mit \\?\: auch lange Pfade und Namen mit Leerzeichen/Punkt am Ende)
        string Make(string rel, string content, DateTime? utc = null)
        {
            return MakeIn(ziel, rel, content, utc);
        }

        static string MakeIn(string root, string rel, string content, DateTime? utc = null)
        {
            string full = Raw(Path.Combine(root, rel.Replace('/', '\\')));
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, content);
            if (utc.HasValue) File.SetLastWriteTimeUtc(full, utc.Value);
            return full;
        }

        static string Raw(string p) { return p.StartsWith(@"\\?\") ? p : @"\\?\" + p; }

        static long WriteTime(string path)
        {
            uint a; long s, wt; int e;
            Assert.True(Native.GetInfo(path, out a, out s, out wt, out e), path);
            return wt;
        }

        static string[] Sorted(IEnumerable<string> keys) { return keys.OrderBy(k => k, StringComparer.Ordinal).ToArray(); }

        static string Recorded(string name)
        {
            return File.ReadAllText(Path.Combine(TestEnv.RepoRoot, "tests", "Aitri.Resilienz.Tests", "Data", name));
        }

        // ---------- Schreiben, Lesen, Löschen ----------

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void WriteAtomic_Read_Exists_Delete_RoundTrip(bool remote)
        {
            var fs = Fs(remote, out var rc);
            const string rel = "neu/unter/stand.tsv.gz";               // Unterordner fehlen noch
            string phys = Path.Combine(ziel, "neu", "unter", "stand.tsv.gz");
            Assert.False(fs.Exists(rel));
            Assert.Null(fs.Read(rel));

            // alle Bytewerte: weder Schreiben noch Lesen darf etwas umkodieren
            var a = Enumerable.Range(0, 256).Select(i => (byte)i).Concat(Encoding.UTF8.GetBytes("Ä€\r\n")).ToArray();
            fs.WriteAtomic(rel, a);
            Assert.Equal(a, File.ReadAllBytes(phys));
            Assert.False(File.Exists(phys + ".tmp"));                   // kein temporärer Rest
            Assert.True(fs.Exists(rel));
            Assert.True(fs.Exists("neu/unter"));                       // Ordner
            Assert.Equal(a, fs.Read(rel));

            // Überschreiben mit gleicher Größe: rclone übergeht sonst Dateien mit gleicher Größe und Zeit
            var b = a.Select(x => (byte)(255 - x)).ToArray();
            fs.WriteAtomic(rel, b);
            Assert.Equal(b, fs.Read(rel));
            Assert.Contains(rc.CallLog, c => c.StartsWith("moveto "));  // temporärer Name, dann umbenennen
            foreach (var c in rc.CallLog.Where(c => c.StartsWith("copyto ") || c.StartsWith("moveto ")))
                Assert.Contains("--ignore-times", c);

            fs.Delete(rel);
            Assert.False(File.Exists(phys));
            Assert.False(fs.Exists(rel));
            Assert.Null(fs.Read(rel));
            fs.Delete(rel);                                             // fehlt schon: kein Fehler

            fs.Mkdir("leer/tief");
            Assert.True(Directory.Exists(Path.Combine(ziel, "leer", "tief")));
            Assert.True(fs.Exists("leer/tief"));
        }

        // ---------- Auflisten ----------

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void List_Recursive_ReturnsFilesWithSizeAndTime(bool remote)
        {
            string fa = Make("a.txt", "drei", Winter);
            Make("sub/b.txt", "fünf!", Summer);
            string fc = Make("sub/tief/c.txt", "", Winter);
            var fs = Fs(remote);

            var l = fs.List("", true);
            Assert.Equal(new[] { "a.txt", "sub", "sub/b.txt", "sub/tief", "sub/tief/c.txt" }, Sorted(l.Keys));
            Assert.True(l["sub"].IsDir);
            Assert.True(l["sub/tief"].IsDir);
            Assert.False(l["a.txt"].IsDir);
            Assert.Equal(4, l["a.txt"].Size);
            Assert.Equal(6, l["sub/b.txt"].Size);
            Assert.Equal(0, l["sub/tief/c.txt"].Size);
            // Zeit genau wie Native.GetInfo (FILETIME UTC), auch die Bruchteile
            Assert.Equal(Winter.ToFileTimeUtc(), l["a.txt"].WriteTime);
            Assert.Equal(WriteTime(fa), l["a.txt"].WriteTime);
            Assert.Equal(Summer.ToFileTimeUtc(), l["sub/b.txt"].WriteTime);
            Assert.Equal(WriteTime(fc), l["sub/tief/c.txt"].WriteTime);
            Assert.Equal("sub/b.txt", l["SUB/B.TXT"].Rel);              // ohne Groß-/Kleinschreibung

            var s = fs.List("sub", false);                              // Schlüssel relativ zum Ordner
            Assert.Equal(new[] { "b.txt", "tief" }, Sorted(s.Keys));
            Assert.Equal(Summer.ToFileTimeUtc(), s["b.txt"].WriteTime);
            Assert.Equal("b.txt", s["b.txt"].Rel);

            Assert.Empty(fs.List("fehlt", true));                       // fehlender Ordner: leer
            Assert.Empty(fs.List("sub/fehlt", false));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void LongPathOver260_And_OddNames_AreListedExactly(bool remote)
        {
            string deep = string.Join("/", Enumerable.Range(1, 6).Select(i => "Ordner mit langem Namen Nummer " + i + " xxxxxxxxxxxxxxxxxxxx"));
            var names = new[] { "odd/Ende .txt", "odd/Punkt.", "odd/＊Vollbreite.txt", "odd/Leer ", "odd/Ordner ./drin.txt",
                deep + "/lang＊ [1] {x} #ü😀 ." };
            var full = names.Select(n => Make(n, "Inhalt " + n, Summer)).ToArray();
            Assert.True(full[5].Length - 4 > 300);                      // ohne \\?\
            var fs = Fs(remote);

            var l = fs.List("", true);
            foreach (var n in names)
            {
                Assert.True(l.TryGetValue(n, out var e), n);
                Assert.Equal(n, e.Rel);                                 // genau dieser Name, nichts gekürzt oder umkodiert
                Assert.Equal(Encoding.UTF8.GetByteCount("Inhalt " + n), e.Size);
                Assert.Equal(Summer.ToFileTimeUtc(), e.WriteTime);
            }
            Assert.True(l["odd/Ordner ."].IsDir);

            // einzeln nachschlagen, prüfen und löschen geht auch mit solchen Namen
            var s = fs.Stat("odd", names.Take(5).Select(n => n.Substring(4)));
            Assert.Equal(Sorted(names.Take(5).Select(n => n.Substring(4))), Sorted(s.Keys));
            Assert.Single(fs.Stat("", new[] { names[5] }));
            Assert.True(fs.Exists("odd/Punkt."));
            Assert.True(fs.Exists("odd/Leer "));
            fs.Delete("odd/Leer ");
            Assert.False(File.Exists(full[3]));
            Assert.True(File.Exists(full[0]));                          // nur genau diese Datei
            Assert.False(fs.Exists("odd/Leer "));
        }

        [Fact]
        public void List_FolderWithOddName_Local_ListsItsContent()
        {
            // rclone kürzt solche Namen, wenn sie als Wurzel übergeben werden – TargetFs darf das nicht
            Make("a/Ordner ./x.txt", "x", Winter);
            Make("a/Ordner ./Leer /y.txt", "yy", Summer);
            Make("a/Ordner/z.txt", "nicht diese");                      // gleicher Name ohne Leerzeichen und Punkt
            Make("b/[1] {a}./w.txt", "w");
            var fs = Fs(false);

            var l = fs.List("a/Ordner .", true);
            Assert.Equal(new[] { "Leer ", "Leer /y.txt", "x.txt" }, Sorted(l.Keys));
            Assert.Equal(Summer.ToFileTimeUtc(), l["Leer /y.txt"].WriteTime);
            Assert.Equal(2, l["Leer /y.txt"].Size);
            Assert.Equal(new[] { "Leer ", "x.txt" }, Sorted(fs.List("a/Ordner .", false).Keys));
            Assert.Equal(new[] { "w.txt" }, Sorted(fs.List("b/[1] {a}.", true).Keys));   // Zeichen mit Bedeutung in Mustern
            Assert.True(fs.Exists("a/Ordner ."));
            Assert.True(fs.Exists("a/Ordner ./Leer "));
            Assert.Empty(fs.List("a/fehlt .", true));
        }

        // ---------- Einzelne Dateien nachschlagen ----------

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Stat_ThreeRequested_OneMissing_ReturnsTwo_InOneCall(bool remote)
        {
            Make("sub/x.txt", "xx", Winter);
            Make("sub/tief/y.txt", "yyy", Summer);
            Make("sub/nicht-gefragt.txt", "n");
            var fs = Fs(remote, out var rc);

            int before = rc.Calls;
            var s = fs.Stat("sub", new[] { "x.txt", "tief/y.txt", "fehlt.txt" });
            Assert.Equal(before + 1, rc.Calls);
            Assert.Contains("--no-traverse", rc.CallLog.Last());       // einzeln nachgeschlagen, nichts aufgelistet
            Assert.Equal(new[] { "tief/y.txt", "x.txt" }, Sorted(s.Keys));
            Assert.Equal(2, s["x.txt"].Size);
            Assert.Equal(Winter.ToFileTimeUtc(), s["x.txt"].WriteTime);
            Assert.Equal(3, s["tief/y.txt"].Size);
            Assert.Equal(Summer.ToFileTimeUtc(), s["tief/y.txt"].WriteTime);
            Assert.Equal("tief/y.txt", s["tief/y.txt"].Rel);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Stat_RequestedFolder_IsNoFile_NoError(bool remote)
        {
            Make("sub/tief/y.txt", "y");
            Make("sub/x.txt", "x");
            var fs = Fs(remote);
            Assert.Equal(new[] { "x.txt" }, Sorted(fs.Stat("sub", new[] { "tief", "x.txt" }).Keys));
        }

        // R20: Ein Fehler, den rclone einer gesuchten Datei zuordnet, heißt nur dann „fehlt“, wenn die Meldung „fehlt“ oder
        // „ist ein Ordner“ bedeutet; jeder andere (Berechtigung, Drosselung …) ist ein Fehler des Aufrufs – sonst würde
        // eine Fassung am Ziel überschrieben statt versioniert. Fehlerzeile synthetisch über den Testhaken von Rclone.
        [Theory]
        [InlineData("sub", "--files-from failed to read file: is a directory not a file", false)]
        [InlineData("fehlt.txt", "object not found", false)]
        [InlineData("x.txt", "permission denied", true)]
        [InlineData("x.txt", "too_many_requests/..: Too many requests or write operations.", true)]
        [InlineData("andere.txt", "object not found", true)]                    // Datei wurde nicht gesucht
        [InlineData("", "failed to read directory entry", true)]               // ohne Dateibezug
        public void Stat_ErrorAttributedToFile_OnlyNoFileCountsAsMissing(string obj, string msg, bool fails)
        {
            Make("x.txt", "x");
            Make("sub/y.txt", "y");
            var fs = Fs(true, out var rc);
            rc.AfterRun = res =>
            {
                if (res.Args.Count == 0 || res.Args[0] != "lsjson") return res;
                var f = new RcloneResult { ExitCode = 1, StdOut = res.StdOut };
                f.Errors.Add(obj.Length > 0 ? obj + ": " + msg : msg);
                f.ErrorEntries.Add(new KeyValuePair<string, string>(obj, msg));
                if (obj.Length > 0) f.FailedRel.Add(obj);
                return f;
            };
            var asked = new[] { "x.txt", "sub", "fehlt.txt" };
            if (fails)
            {
                var ex = Assert.Throws<TargetException>(() => fs.Stat("", asked));
                Assert.Equal(RcloneProblem.None, ex.Problem);
                Assert.Contains(msg, ex.Message);
            }
            else Assert.Equal(new[] { "x.txt" }, Sorted(fs.Stat("", asked).Keys));
        }

        [Fact]
        public void Stat_ManyFiles_Cloud_ListsOnlyTheirFolders_SameResult()
        {
            Make("sub/x.txt", "xx", Winter);
            Make("sub/tief/y.txt", "yyy", Summer);
            Make("sub/tief/y2.txt", "nicht gefragt");
            Make("andere/z.txt", "z");
            TargetFs.NoTraverseMax = 1;                                 // ab 2 Dateien: Ordner auflisten statt einzeln nachschlagen
            var fs = Fs(true, out var rc);

            int before = rc.Calls;
            var s = fs.Stat("sub", new[] { "x.txt", "tief/y.txt", "fehlt.txt", "tief" });
            Assert.Equal(before + 1, rc.Calls);
            Assert.DoesNotContain("--no-traverse", rc.CallLog.Last());
            Assert.Equal(new[] { "tief/y.txt", "x.txt" }, Sorted(s.Keys));
            Assert.Equal(Winter.ToFileTimeUtc(), s["x.txt"].WriteTime);
            Assert.Equal(3, s["tief/y.txt"].Size);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Stat_CaseVariant_IsFound(bool remote)
        {
            // Schreibweise im Index weicht von der am Ziel ab; dazu Leerzeichen am Ende und Zeichen mit Bedeutung in Mustern
            Make("sub/x.txt", "xx", Winter);
            Make("sub/tief/y.txt", "yyy", Summer);
            Make("sub/ende ", "e", Summer);
            Make("sub/[1] {a}.txt", "kl", Winter);
            Make("sub/[1] {a}.txt2", "nicht gefragt");
            TargetFs.NoTraverseMax = 1;                                 // Cloud: Ordner auflisten (Filter), lokal ohnehin einzeln
            var fs = Fs(remote, out var rc);

            int before = rc.Calls;
            var s = fs.Stat("SUB", new[] { "X.TXT", "TIEF/Y.txt", "ENDE ", "[1] {A}.TXT", "fehlt.txt" });
            Assert.Equal(before + 1, rc.Calls);
            if (remote) Assert.DoesNotContain("--no-traverse", rc.CallLog.Last());
            Assert.Equal(4, s.Count);
            Assert.Equal(2, s["X.TXT"].Size);
            Assert.Equal(Winter.ToFileTimeUtc(), s["X.TXT"].WriteTime);
            Assert.Equal(3, s["TIEF/Y.txt"].Size);
            Assert.Equal(1, s["ENDE "].Size);
            Assert.Equal(2, s["[1] {A}.TXT"].Size);
            Assert.False(s.ContainsKey("ENDE"));
        }

        // ---------- Inhaltsvergleich ----------

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SameContent_EqualContentOtherTime_True_DifferentContentSameSize_False(bool remote)
        {
            string quelle = Path.Combine(dir.Path, "quelle");
            MakeIn(quelle, "Ende ", "Inhalt-1", Winter);                // Quelldatei mit Leerzeichen am Ende
            string q = Path.Combine(quelle, "Ende ");
            Make("gleich.txt", "Inhalt-1", Summer);                     // gleicher Inhalt, andere Zeit
            Make("odd/Punkt.", "Inhalt-1", Summer);
            Make("anders.txt", "Inhalt-2", Winter);                     // gleiche Größe, anderer Inhalt
            Make("laenger.txt", "Inhalt-12", Winter);
            var fs = Fs(remote);

            Assert.True(fs.SameContent("gleich.txt", q));
            Assert.True(fs.SameContent("odd/Punkt.", q));
            Assert.False(fs.SameContent("anders.txt", q));
            Assert.False(fs.SameContent("laenger.txt", q));
            Assert.False(fs.SameContent("fehlt.txt", q));
            Assert.False(fs.SameContent("gleich.txt", Path.Combine(quelle, "fehlt.txt")));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SameContent_Batch_ThreePairs_BoundedCalls(bool remote)
        {
            // zwei Quellordner; je Ordner höchstens ein hashsum, am Ziel ein lsjson für alle
            string q1 = Path.Combine(dir.Path, "quelle1"), q2 = Path.Combine(dir.Path, "quelle2");
            MakeIn(q1, "a.txt", "Inhalt-1", Winter);
            MakeIn(q1, "b.txt", "Inhalt-2", Winter);
            MakeIn(q2, "Ende ", "Inhalt-4", Winter);
            Make("aktuell/gleich.txt", "Inhalt-1", Summer);             // gleicher Inhalt, andere Zeit
            Make("aktuell/anders.txt", "Inhalt-3", Winter);             // gleiche Größe, anderer Inhalt
            Make("aktuell/odd/Punkt.", "Inhalt-4", Summer);
            var fs = Fs(remote, out var rc);

            int before = rc.Calls;
            var r = fs.SameContent(new[]
            {
                new KeyValuePair<string, string>("aktuell/gleich.txt", Path.Combine(q1, "a.txt")),
                new KeyValuePair<string, string>("aktuell/anders.txt", Path.Combine(q1, "b.txt")),
                new KeyValuePair<string, string>("aktuell/fehlt.txt", Path.Combine(q1, "a.txt")),
                new KeyValuePair<string, string>("aktuell/odd/Punkt.", Path.Combine(q2, "Ende ")),
            });
            Assert.True(rc.Calls - before <= 1 + 2, string.Join("\n", rc.CallLog.Skip(before)));
            Assert.Equal(4, r.Count);
            Assert.True(r["aktuell/gleich.txt"]);
            Assert.False(r["aktuell/anders.txt"]);
            Assert.False(r["aktuell/fehlt.txt"]);
            Assert.True(r["aktuell/odd/Punkt."]);
        }

        // ---------- Zielprüfung ----------

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Check_MissingRoot_NotOk_Unreachable(bool remote)
        {
            var c = Fs(remote, out _, "fehlt").Check();
            Assert.False(c.Ok);
            Assert.Equal(RcloneProblem.Unreachable, c.Problem);
            Assert.False(string.IsNullOrEmpty(c.Message));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Check_DoesNotCreateRoot(bool remote)
        {
            Fs(remote, out _, "fehlt").Check();
            Assert.False(Directory.Exists(Path.Combine(dir.Path, "fehlt")));

            var c = Fs(remote).Check();
            Assert.True(c.Ok, c.Message);
            Assert.Equal(RcloneProblem.None, c.Problem);
            Assert.Empty(Directory.GetFileSystemEntries(ziel));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Check_WritesNothing(bool remote)
        {
            Make("a.txt", "a", Winter);
            Make("sub/b.txt", "b", Summer);
            var stamp = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);
            Directory.SetLastWriteTimeUtc(ziel, stamp);
            Func<string> snapshot = () => string.Join("\n", Directory.GetFileSystemEntries(ziel, "*", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => f + "|" + (File.Exists(f) ? new FileInfo(f).Length : -1) + "|" + File.GetLastWriteTimeUtc(f).Ticks));
            string vorher = snapshot();
            var fs = Fs(remote, out var rc);

            int before = rc.Calls;
            var c = fs.Check();
            Assert.True(c.Ok, c.Message);
            Assert.Equal(before + 1, rc.Calls);                         // nur nachsehen, nichts schreiben
            Assert.StartsWith("lsjson --stat ", rc.CallLog.Last());
            Assert.Equal(vorher, snapshot());
            Assert.Equal(stamp, Directory.GetLastWriteTimeUtc(ziel));   // auch keine Datei angelegt und wieder gelöscht
        }

        // ---------- Abbruch zwischen Löschen und Umbenennen (WriteAtomic) ----------

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ReadExists_OnlyTmpLeftByCrash_FallBackToTmp_RelWins(bool remote)
        {
            // Zustand nach einem Abbruch in moveto: alte Datei schon gelöscht, die vollständige .tmp noch da
            Make("_archivemanager/job.txt.tmp", "neu");
            var fs = Fs(remote, out var rc);

            int before = rc.Calls;
            Assert.Equal(Encoding.UTF8.GetBytes("neu"), fs.Read("_archivemanager/job.txt"));
            Assert.Equal(before + 1, rc.Calls);
            Assert.True(fs.Exists("_archivemanager/job.txt"));
            Assert.Equal(before + 2, rc.Calls);
            Assert.True(fs.Exists("_archivemanager"));
            Assert.False(fs.Exists("_archivemanager/fehlt.txt"));
            Assert.False(fs.Exists("_archivemanager/job"));

            // beide da: rel gilt
            Make("_archivemanager/job.txt", "alt!");
            Assert.Equal(Encoding.UTF8.GetBytes("alt!"), fs.Read("_archivemanager/job.txt"));
            Assert.True(fs.Exists("_archivemanager/job.txt"));

            // der nächste WriteAtomic räumt auf
            fs.WriteAtomic("_archivemanager/job.txt", Encoding.UTF8.GetBytes("ganz neu"));
            Assert.Equal("ganz neu", File.ReadAllText(Path.Combine(ziel, "_archivemanager", "job.txt")));
            Assert.False(File.Exists(Path.Combine(ziel, "_archivemanager", "job.txt.tmp")));
        }

        // ---------- Ungültige Zieladresse ----------

        [Fact]
        public void InvalidRoot_EveryOperationThrows_WithoutCallingRclone()
        {
            var targets = new[]
            {
                new BackupTarget { Kind = TargetKind.Local, Path = "" },
                new BackupTarget { Kind = TargetKind.Local, Path = "   " },
                new BackupTarget { Kind = TargetKind.Local, Path = "ziel" },          // relativ: hinge vom Arbeitsordner ab
                new BackupTarget { Kind = TargetKind.Network, Path = @"C:ziel" },
                new BackupTarget { Kind = TargetKind.Dropbox, Remote = "", Path = "x" },
                new BackupTarget { Kind = TargetKind.OneDrive, Remote = ":local", Path = "x" },
            };
            foreach (var t in targets)
            {
                var rc = Rclone.For(t);
                var fs = new TargetFs(t, rc);
                var ops = new Action[]
                {
                    () => fs.Address("a.txt"),
                    () => fs.List("", true),
                    () => fs.Stat("", new[] { "a.txt" }),
                    () => fs.Stat("", new string[0]),
                    () => fs.Exists("a.txt"),
                    () => fs.Exists(""),
                    () => fs.Read("a.txt"),
                    () => fs.WriteAtomic("a.txt", new byte[1]),
                    () => fs.Delete("a.txt"),
                    () => fs.Delete(new[] { "a.txt" }),
                    () => fs.Mkdir("a"),
                    () => fs.SameContent("a.txt", Path.Combine(dir.Path, "x.txt")),
                    () => fs.SameContent(new[] { new KeyValuePair<string, string>("a.txt", Path.Combine(dir.Path, "x.txt")) }),
                };
                foreach (var op in ops)
                {
                    var ex = Assert.Throws<TargetException>(op);
                    Assert.Equal(RcloneProblem.Unreachable, ex.Problem);
                }
                var c = fs.Check();
                Assert.False(c.Ok);
                Assert.Equal(RcloneProblem.Unreachable, c.Problem);
                Assert.Equal(0, rc.Calls);
            }
        }

        [Fact]
        public void UnknownRemote_ThrowsTargetException_CheckNotOk()
        {
            var t = new BackupTarget { Kind = TargetKind.Dropbox, Remote = "gibtsnicht", Path = "x" };
            var fs = new TargetFs(t, Rclone.For(t));
            Assert.Throws<TargetException>(() => fs.List("", true));
            Assert.Throws<TargetException>(() => fs.Stat("", new[] { "a.txt" }));
            Assert.False(fs.Check().Ok);
        }

        // ---------- Adressen ----------

        [Fact]
        public void Address_LocalWithBackslash_CloudAsRemotePath()
        {
            var l = new TargetFs(new BackupTarget { Kind = TargetKind.Local, Path = @"C:\Sicherung\" }, null);
            Assert.True(l.IsLocal);
            Assert.Equal(@"C:\Sicherung", l.Root);
            Assert.Equal(@"C:\Sicherung", l.Address(""));
            Assert.Equal(@"C:\Sicherung\aktuell\Q\a.txt", l.Address("aktuell/Q/a.txt"));

            var u = new TargetFs(new BackupTarget { Kind = TargetKind.Network, Path = @"\\server\freigabe\Sicherung" }, null);
            Assert.True(u.IsLocal);
            Assert.Equal(@"\\server\freigabe\Sicherung\a\b.txt", u.Address("a/b.txt"));

            var c = new TargetFs(new BackupTarget { Kind = TargetKind.Dropbox, Remote = "dropbox-1a2b3c4d", Path = "Sicherung/Büro" }, null);
            Assert.False(c.IsLocal);
            Assert.Equal("dropbox-1a2b3c4d:Sicherung/Büro", c.Root);
            Assert.Equal("dropbox-1a2b3c4d:Sicherung/Büro/aktuell/a.txt", c.Address("aktuell/a.txt"));

            var w = new TargetFs(new BackupTarget { Kind = TargetKind.GoogleDrive, Remote = "drive-1a2b3c4d", Path = "" }, null);
            Assert.Equal("drive-1a2b3c4d:", w.Root);
            Assert.Equal("drive-1a2b3c4d:a.txt", w.Address("a.txt"));
        }

        // ---------- Auswertung von lsjson ----------

        [Fact]
        public void ParseLsjson_DuplicateName_ReportedOnce()
        {
            // Google Drive erlaubt doppelte Namen: Docs/a.pdf dreimal
            var dup = new List<string>();
            var l = TargetFs.ParseLsjson(Recorded("lsjson-drive-doppelt.json"), dup);
            Assert.Equal(new[] { "Docs/a.pdf" }, dup);
            Assert.Equal(new[] { "Docs", "Docs/a.pdf", "Docs/b.txt" }, l.Select(e => e.Rel));
            Assert.True(l[0].IsDir);
            Assert.Equal(48213, l[1].Size);                             // der erste Eintrag gilt
            Assert.Equal(new DateTime(2026, 11, 30, 9, 13, 2, 117, DateTimeKind.Utc).ToFileTimeUtc(), l[1].WriteTime);
            Assert.Equal("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824", l[1].Hashes["sha256"]);
            Assert.Null(l[0].Hashes);
        }

        [Theory]
        [InlineData("2026-12-09T13:25:55.2153703+01:00")]
        [InlineData("2025-07-15T12:20:30.7654321+02:00")]
        [InlineData("2026-12-02T08:00:00Z")]
        [InlineData("2026-11-30T09:13:02.117Z")]
        [InlineData("2025-01-01T00:00:00.5-05:30")]
        public void ParseTime_Rfc3339_ExactFiletime(string s)
        {
            Assert.Equal(DateTimeOffset.Parse(s, CultureInfo.InvariantCulture).UtcDateTime.ToFileTimeUtc(), TargetFs.ParseTime(s));
        }

        [Fact]
        public void ParseTime_Nanoseconds_TruncatedTo100ns()
        {
            Assert.Equal(new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(1234567).ToFileTimeUtc(),
                TargetFs.ParseTime("2025-01-01T00:00:00.123456789Z"));
        }

        // ---------- Review Focus 1: Namen, die der Anbieter nicht erlaubt ----------

        [Fact]
        public void UploadToEncodingTarget_NameWithTrailingSpace_SecondListMatches()
        {
            // Ziel mit Umkodierung wie OneDrive: rclones lokales Backend mit der OneDrive-Kodierung. Der
            // Verbindungsparameter hat Vorrang vor --local-encoding None (mit rclone 1.76.0 geprüft).
            string store = Path.Combine(dir.Path, "anbieter");
            Directory.CreateDirectory(store);
            TestRemote.Add("odenc", ":local,encoding=\"" + TestRemote.OneDriveEncoding + "\":" + store);
            var t = new BackupTarget { Name = "OneDrive", Kind = TargetKind.OneDrive, Remote = "odenc", Path = "Sicherung" };
            var rc = Rclone.For(t);
            var fs = new TargetFs(t, rc);

            // Quelle mit Namen, die OneDrive nicht erlaubt
            string src = Path.Combine(dir.Path, "quelle");
            var names = new[] { "Ende ", "Punkt.", "＊Vollbreite.txt", " Anfang.txt", "Ordner /drin.txt" };
            foreach (var n in names) MakeIn(src, n, "Inhalt " + n, Summer);

            // übertragen wie der Lauf: Dateiliste, Ziel über Address
            string list = Path.Combine(dir.Path, "liste.txt");
            File.WriteAllText(list, string.Join("\n", names) + "\n", new UTF8Encoding(false));
            var r = rc.Run(new List<string> { "copy", src, fs.Address("aktuell/Q"), "--files-from-raw", list, "--no-traverse" }, new Progress());
            Assert.True(r.ExitCode == 0, string.Join(" | ", r.Errors));

            // beim Anbieter liegen umkodierte Namen: die Umkodierung wirkt wirklich
            string akt = Path.Combine(store, "Sicherung", "aktuell", "Q");
            Assert.True(File.Exists(Path.Combine(akt, "Ende\u2420")));
            Assert.True(File.Exists(Path.Combine(akt, "Punkt\uFF0E")));
            Assert.True(File.Exists(Path.Combine(akt, "Ordner\u2420", "drin.txt")));
            Assert.False(File.Exists(Raw(Path.Combine(akt, "Ende "))));

            // die Auflistung liefert die Originalnamen, ein zweites Mal genauso: ein zweiter Lauf fände nichts Neues
            var first = fs.List("aktuell/Q", true);
            var second = fs.List("aktuell/Q", true);
            Assert.Equal(Sorted(first.Keys), Sorted(second.Keys));
            foreach (var n in names)
            {
                Assert.True(first.TryGetValue(n, out var e), n);
                Assert.Equal(n, e.Rel);
                string f = Raw(Path.Combine(src, n.Replace('/', '\\')));
                Assert.True(BackupRunner.SameVersion(new FileInfo(f).Length, WriteTime(f), e.Size, e.WriteTime), n);
                Assert.Equal(n, second[n].Rel);
                Assert.Equal(e.Size, second[n].Size);
                Assert.Equal(e.WriteTime, second[n].WriteTime);
                Assert.True(fs.SameContent("aktuell/Q/" + n, Path.Combine(src, n.Replace('/', '\\'))), n);
            }
            // einzeln nachschlagen mit den Originalnamen (so prüft der reguläre Lauf den Erfolg)
            Assert.Equal(Sorted(names), Sorted(fs.Stat("aktuell/Q", names).Keys));

            // Verwaltungsdateien über die Umkodierung schreiben und lesen
            var data = Encoding.UTF8.GetBytes("#CSAM-JOB 1\r\nabc\r\n");
            fs.WriteAtomic("_archivemanager/job.txt", data);
            Assert.Equal(data, fs.Read("_archivemanager/job.txt"));
        }
    }
}
