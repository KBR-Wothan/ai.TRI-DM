using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>
    /// Fortschrittsanzeige eines Sicherungslaufs (Rückmeldung 1.8.0, Punkt 4): Gesamtmenge vor der Übertragung fest, über
    /// alle rclone-Aufrufe eines Laufs zusammengezählt, beim Abgleich (--check-first) erst „Prüfe das Ziel …“ ohne Zahlen.
    /// Collection "BackupPaths": die Läufe setzen statische Pfade; außerdem schaltet kein anderer Test dabei die Sprache um.
    /// </summary>
    [Collection("BackupPaths")]
    public class ProgressTests : IDisposable
    {
        readonly TestDir dir = new TestDir();
        readonly string data;

        public ProgressTests()
        {
            data = Path.Combine(dir.Path, "daten");
            BackupPaths.DataDirOverride = data;
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
        }

        public void Dispose()
        {
            BackupRunner.TestAfterCall = null;
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            dir.Dispose();
        }

        // ---------- Helfer ----------
        const long MB = 1024 * 1024;

        // Statistikzeile wie von rclone 1.76.0 (gekürzt auf die ausgewerteten Felder)
        static string StatsLine(long bytes, long totalBytes, long transfers)
        {
            return "{\"level\":\"notice\",\"msg\":\"stats\",\"stats\":{\"bytes\":" + bytes + ",\"checks\":0,\"totalBytes\":" + totalBytes
                + ",\"transfers\":" + transfers + "},\"source\":\"accounting/stats.go:554\"}";
        }

        const string ChecksFinishedLine = "{\"level\":\"info\",\"msg\":\"Checks finished, now starting transfers\",\"object\":\"Local file system at //?/C:/x\",\"objectType\":\"*local.Fs\",\"source\":\"sync/sync.go:841\"}";

        // Fortschritt mit fester Uhr (now wird von den Tests vorgestellt)
        sealed class Clocked
        {
            public DateTime Now = new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc);
            public readonly Progress P = new Progress();
            public Clocked() { P.Clock = () => Now; }
        }

        static void Line(Progress p, string line, RcloneResult res = null)
        {
            long total = 0;
            Assert.True(Rclone.HandleLine(line, res ?? new RcloneResult(), p, ref total));
        }

        // ---------- Progress und HandleLine ----------

        [Fact]
        public void HandleLine_WithoutPlan_ShowsRcloneNumbersAsBefore()
        {
            // z. B. „Hole Dateien vom Ziel“: keine geplante Menge – Text mit rclones Zahlen wie bisher, kein Balken
            var p = new Progress();
            var r = new RcloneResult();
            long total = 0;
            Assert.True(Rclone.HandleLine(StatsLine(2 * MB, 5 * MB, 1), r, p, ref total));
            Assert.Equal(2 * MB, r.Bytes);
            Assert.Equal(1, r.Transfers);
            Assert.Equal(5 * MB, total);
            Assert.Equal(L.F("{0} von {1} übertragen", Fmt.Size(2 * MB), Fmt.Size(5 * MB)), p.Text);
            Assert.Equal(-1, p.Percent);
        }

        [Fact]
        public void FixedTotal_RcloneTotalIsIgnored()
        {
            // regulärer Lauf: Die Gesamtmenge steht vor der Übertragung fest; rclones wachsende Summe ändert sie nicht
            var c = new Clocked();
            var p = c.P;
            p.BeginAmounts(20 * MB);
            Assert.True(p.Planned);
            p.BeginCall(20 * MB, false);
            Assert.Equal(Fmt.Transferred(0, 20 * MB, null), p.Text);
            Line(p, StatsLine(4 * MB, 8 * MB, 1));
            Line(p, StatsLine(6 * MB, 12 * MB, 2));
            var a = p.Amounts();
            Assert.True(a.Known);
            Assert.Equal(6 * MB, a.Done);
            Assert.Equal(20 * MB, a.Total);
            Assert.Equal(30, a.Percent);
            Assert.Equal(L.F("{0} von {1} übertragen ({2} %)", Fmt.Size(6 * MB), Fmt.Size(20 * MB), 30), p.Text);
        }

        [Fact]
        public void SeveralCalls_AreSummed_NeverBackToZero()
        {
            // zwei Quellen, je ein Aufruf: der zweite beginnt bei rclone wieder bei 0, die Anzeige nicht
            var c = new Clocked();
            var p = c.P;
            p.BeginAmounts(10 * MB);
            p.BeginCall(4 * MB, false);
            Line(p, StatsLine(1 * MB, 4 * MB, 0));
            Line(p, StatsLine(4 * MB, 4 * MB, 3));
            p.EndCall();
            Assert.Equal(4 * MB, p.Amounts().Done);
            p.BeginCall(6 * MB, false);
            Assert.Equal(4 * MB, p.Amounts().Done);
            Line(p, StatsLine(0, 1 * MB, 0));
            Assert.Equal(4 * MB, p.Amounts().Done);
            Line(p, StatsLine(3 * MB, 6 * MB, 1));
            Assert.Equal(7 * MB, p.Amounts().Done);
            Assert.Equal(10 * MB, p.Amounts().Total);
            Assert.Equal(70, p.Percent);
            // weniger als zuvor gemeldet (z. B. nach einem Wiederholversuch): bleibt stehen
            Line(p, StatsLine(2 * MB, 6 * MB, 1));
            Assert.Equal(7 * MB, p.Amounts().Done);
            p.EndCall();
            Assert.Equal(100, p.Percent);
        }

        [Fact]
        public void FinishedCall_CountsWholeShare()
        {
            // rclone überspringt Dateien, die schon am Ziel liegen, oder eine Datei scheitert: Der Balken bleibt nicht stehen
            var c = new Clocked();
            var p = c.P;
            p.BeginAmounts(10 * MB);
            p.BeginCall(10 * MB, false);
            Line(p, StatsLine(3 * MB, 3 * MB, 1));
            Assert.Equal(30, p.Percent);
            p.EndCall();
            Assert.Equal(100, p.Percent);
            Assert.Equal(Fmt.Transferred(10 * MB, 10 * MB, null), p.Text);
        }

        [Fact]
        public void MoreBytesThanPlanned_StaysAtShare()
        {
            // Datei wurde nach dem Einlesen größer: nie über 100 %
            var c = new Clocked();
            var p = c.P;
            p.BeginAmounts(2 * MB);
            p.BeginCall(2 * MB, false);
            Line(p, StatsLine(3 * MB, 3 * MB, 1));
            var a = p.Amounts();
            Assert.Equal(2 * MB, a.Done);
            Assert.Equal(100, a.Percent);
        }

        [Fact]
        public void CheckFirst_ChecksWithoutNumbers_ThenRcloneTotal()
        {
            var c = new Clocked();
            var p = c.P;
            // Schätzung 8 MB; rclone stellt nach den Prüfungen 6 MB fest
            p.BeginAmounts(8 * MB);
            p.BeginCall(8 * MB, true);
            Assert.Equal(L.T("Prüfe das Ziel …"), p.Text);
            Assert.Equal(-1, p.Percent);                    // Laufanimation
            // Prüfphase: rclones Summe wächst, übertragen wird nichts – keine Zahlen
            Line(p, StatsLine(0, 2 * MB, 0));
            Line(p, StatsLine(0, 5 * MB, 0));
            Assert.Equal(L.T("Prüfe das Ziel …"), p.Text);
            Assert.Equal(-1, p.Percent);
            Line(p, ChecksFinishedLine);
            Assert.Equal(-1, p.Percent);                    // Summe kommt mit der nächsten Statistikzeile
            Line(p, StatsLine(0, 6 * MB, 0));
            var a = p.Amounts();
            Assert.True(a.Known);
            Assert.Equal(6 * MB, a.Total);
            Assert.Equal(0, a.Done);
            Assert.Equal(Fmt.Transferred(0, 6 * MB, null), p.Text);
            Line(p, StatsLine(3 * MB, 6 * MB, 1));
            Assert.Equal(50, p.Percent);
            p.EndCall();
            Assert.Equal(100, p.Percent);
        }

        [Fact]
        public void CheckFirst_WithoutMessage_FirstBytesStartTransfer()
        {
            // ändert eine spätere rclone-Fassung die Meldung, beginnt die Übertragung mit den ersten Bytes
            var c = new Clocked();
            var p = c.P;
            p.BeginAmounts(4 * MB);
            p.BeginCall(4 * MB, true);
            Line(p, StatsLine(0, 3 * MB, 0));
            Assert.Equal(-1, p.Percent);
            Line(p, StatsLine(1 * MB, 3 * MB, 0));
            var a = p.Amounts();
            Assert.Equal(3 * MB, a.Total);
            Assert.Equal(1 * MB, a.Done);
            Assert.Equal(33, a.Percent);
        }

        [Fact]
        public void CheckFirst_SecondSource_KeepsDoneAndAdjustsOnlyItsShare()
        {
            var c = new Clocked();
            var p = c.P;
            p.BeginAmounts(10 * MB);                         // Schätzung: 4 MB + 6 MB
            p.BeginCall(4 * MB, true);
            Line(p, ChecksFinishedLine);
            Line(p, StatsLine(4 * MB, 4 * MB, 2));
            p.EndCall();
            Assert.Equal(40, p.Percent);
            // zweite Quelle: während der Prüfung keine Zahlen, die erledigte Menge bleibt erhalten
            p.BeginCall(6 * MB, true);
            Assert.Equal(-1, p.Percent);
            Assert.Equal(L.T("Prüfe das Ziel …"), p.Text);
            Line(p, ChecksFinishedLine);
            Line(p, StatsLine(1 * MB, 7 * MB, 0));           // am Ziel war mehr abzugleichen als geschätzt
            var a = p.Amounts();
            Assert.Equal(11 * MB, a.Total);
            Assert.Equal(5 * MB, a.Done);
            p.EndCall();
            Assert.Equal(100, p.Percent);
        }

        [Fact]
        public void CheckFirst_NothingToTransfer_TotalShrinks()
        {
            var c = new Clocked();
            var p = c.P;
            p.BeginAmounts(5 * MB);
            p.BeginCall(5 * MB, true);
            Line(p, ChecksFinishedLine);
            Line(p, StatsLine(0, 0, 0));
            Assert.Equal(-1, p.Percent);                    // Gesamtmenge 0: keine Mengenangabe
            p.EndCall();
            Assert.Equal(-1, p.Percent);
        }

        [Fact]
        public void StatsOutsideCall_AreIgnoredInPlannedRun()
        {
            // Löschen, Verschieben, Verwaltungsdateien schreiben: deren Statistik ändert weder Text noch Mengen
            var c = new Clocked();
            var p = c.P;
            p.Planned = true;
            p.Text = "Versioniere";
            Line(p, StatsLine(1 * MB, 1 * MB, 1));
            Assert.Equal("Versioniere", p.Text);
            Assert.Equal(-1, p.Percent);
            p.BeginAmounts(2 * MB);
            p.BeginCall(2 * MB, false);
            Line(p, StatsLine(1 * MB, 2 * MB, 0));
            p.EndCall();
            p.Text = "Schreibe";
            Line(p, StatsLine(7 * MB, 9 * MB, 1));
            Assert.Equal("Schreibe", p.Text);
            Assert.Equal(2 * MB, p.Amounts().Done);
            p.EndAmounts();
            Assert.Equal(-1, p.Percent);
            Assert.False(p.Amounts().Known);
        }

        [Fact]
        public void Remaining_OnlyAfterSomeSeconds_FromMeanRate()
        {
            var c = new Clocked();
            var p = c.P;
            p.BeginAmounts(100 * MB);
            p.BeginCall(100 * MB, false);
            c.Now = c.Now.AddSeconds(4);
            Line(p, StatsLine(2 * MB, 100 * MB, 0));
            Assert.Null(p.Amounts().Remaining);             // zu früh
            Assert.Equal(Fmt.Transferred(2 * MB, 100 * MB, null), p.Text);
            c.Now = c.Now.AddSeconds(16);                    // 20 s: 10 MB → 0,5 MB/s, 90 MB übrig → 180 s
            Line(p, StatsLine(10 * MB, 100 * MB, 1));
            var a = p.Amounts();
            Assert.NotNull(a.Remaining);
            Assert.Equal(180, a.Remaining.Value.TotalSeconds, 3);
            Assert.Equal(Fmt.Transferred(10 * MB, 100 * MB, TimeSpan.FromSeconds(180)), p.Text);
            Assert.EndsWith(" – " + L.F("noch etwa {0}", L.F("{0} min", 3)), p.Text);
        }

        [Fact]
        public void Remaining_ClockStartsWithTransferNotWithChecks()
        {
            var c = new Clocked();
            var p = c.P;
            p.BeginAmounts(100 * MB);
            p.BeginCall(100 * MB, true);
            c.Now = c.Now.AddMinutes(5);                     // lange Prüfphase
            Line(p, ChecksFinishedLine);
            Line(p, StatsLine(0, 100 * MB, 0));
            c.Now = c.Now.AddSeconds(20);
            Line(p, StatsLine(10 * MB, 100 * MB, 1));
            Assert.Equal(180, p.Amounts().Remaining.Value.TotalSeconds, 3);
        }

        [Fact]
        public void Remaining_ClockStopsBetweenCallsAndInLaterCheckPhases()
        {
            // zwei Quellen: Die Prüfphase der zweiten (10 min) zählt nicht zur Übertragungszeit, sonst wäre die Rate viel zu klein
            var c = new Clocked();
            var p = c.P;
            p.BeginAmounts(100 * MB);
            p.BeginCall(50 * MB, true);
            Line(p, ChecksFinishedLine);
            Line(p, StatsLine(0, 50 * MB, 0));
            c.Now = c.Now.AddSeconds(100);
            Line(p, StatsLine(50 * MB, 50 * MB, 1));
            p.EndCall();
            c.Now = c.Now.AddSeconds(30);                    // zwischen den Aufrufen (z. B. Prüfsummen)
            p.BeginCall(50 * MB, true);
            c.Now = c.Now.AddMinutes(10);                    // Prüfphase der zweiten Quelle
            Assert.Equal(L.T("Prüfe das Ziel …"), p.Text);
            Line(p, ChecksFinishedLine);
            Line(p, StatsLine(0, 50 * MB, 0));
            c.Now = c.Now.AddSeconds(20);
            Line(p, StatsLine(10 * MB, 50 * MB, 1));         // 60 MB in 120 s Übertragung → 0,5 MB/s, 40 MB übrig → 80 s
            Assert.Equal(80, p.Amounts().Remaining.Value.TotalSeconds, 3);
        }

        [Fact]
        public void EndAmounts_WithText_ReplacesTransferText()
        {
            // nach der Übertragung nicht weiter „… übertragen (100 %)“, sondern der nächste Schritt
            var p = new Progress();
            p.BeginAmounts(2 * MB);
            p.BeginCall(2 * MB, false);
            Line(p, StatsLine(2 * MB, 2 * MB, 1));
            p.EndCall();
            Assert.Equal(100, p.Percent);
            p.EndAmounts("Lese den Stand am Ziel …");
            Assert.Equal("Lese den Stand am Ziel …", p.Text);
            Assert.Equal(-1, p.Percent);
        }

        [Fact]
        public void Remaining_NoneWithoutBytes()
        {
            var c = new Clocked();
            var p = c.P;
            p.BeginAmounts(100 * MB);
            p.BeginCall(100 * MB, false);
            c.Now = c.Now.AddMinutes(1);
            Line(p, StatsLine(0, 100 * MB, 0));
            Assert.Null(p.Amounts().Remaining);
            Assert.Equal(0, p.Percent);
        }

        [Fact]
        public void Percent_RoundsAndReaches100OnlyWhenDone()
        {
            Assert.Equal(0, Fmt.Percent(0, 100));
            Assert.Equal(0, Fmt.Percent(4, 1000));
            Assert.Equal(17, Fmt.Percent(166, 1000));
            Assert.Equal(18, Fmt.Percent(179, 1000));
            Assert.Equal(99, Fmt.Percent(9999, 10000));
            Assert.Equal(100, Fmt.Percent(10000, 10000));
            Assert.Equal(100, Fmt.Percent(12000, 10000));
            Assert.Equal(0, Fmt.Percent(5, 0));
        }

        [Fact]
        public void Transferred_Format()
        {
            long done = (long)(4.1 * 1024 * MB), total = (long)(24.7 * 1024 * MB);
            string s = Fmt.Transferred(done, total, new TimeSpan(1, 18, 0));
            Assert.Equal(L.F("{0} von {1} übertragen ({2} %)", Fmt.Size(done), Fmt.Size(total), 17) + " – " + L.F("noch etwa {0}", L.F("{0} h {1} min", 1, 20)), s);
            Assert.Equal(L.F("{0} von {1} übertragen ({2} %)", Fmt.Size(done), Fmt.Size(total), 17), Fmt.Transferred(done, total, null));
            // so sieht es auf Deutsch aus (Beispiel aus der Rückmeldung)
            if (L.Current == "de") Assert.Equal("4,1 GB von 24,7 GB übertragen (17 %) – noch etwa 1 h 20 min", s.Replace('.', ','));
        }

        [Theory]
        [InlineData(0, "<1")]
        [InlineData(59, "<1")]
        [InlineData(60, "1 min")]
        [InlineData(61, "2 min")]
        [InlineData(570, "10 min")]
        [InlineData(600, "10 min")]
        [InlineData(1380, "25 min")]       // 23 min → auf 5 min
        [InlineData(1290, "20 min")]       // 21,5 min
        [InlineData(3480, "1 h")]          // 58 min
        [InlineData(4800, "1 h 20 min")]
        [InlineData(4500, "1 h 20 min")]   // 1 h 15 min → auf 10 min (aufgerundet bei der Hälfte)
        [InlineData(7380, "2 h")]          // 2 h 03 min
        [InlineData(35880, "10 h")]        // 9 h 58 min
        [InlineData(44640, "12 h")]        // 12,4 h
        public void Remaining_IsCoarse(int seconds, string expected)
        {
            string want;
            if (expected == "<1") want = L.T("noch weniger als 1 min");
            else
            {
                var parts = expected.Split(' ');
                string d = parts.Length == 4 ? L.F("{0} h {1} min", int.Parse(parts[0]), int.Parse(parts[2]))
                    : parts[1] == "h" ? L.F("{0} h", int.Parse(parts[0])) : L.F("{0} min", int.Parse(parts[0]));
                want = L.F("noch etwa {0}", d);
            }
            Assert.Equal(want, Fmt.Remaining(TimeSpan.FromSeconds(seconds)));
        }

        // ---------- Läufe ----------

        sealed class Run
        {
            public readonly List<string> Calls = new List<string>();
            public readonly List<ProgressAmounts> After = new List<ProgressAmounts>();
        }

        // Zwei Quellen „Docs“ (2 × 3000 Bytes) und „Bilder“ (5000 Bytes), Ziel lokal in der Ablageart mode
        BackupJob TwoSources(StoreMode mode, out BackupTarget target, out string docs, out string pics)
        {
            docs = Path.Combine(dir.Path, "quelle", "Docs");
            pics = Path.Combine(dir.Path, "quelle", "Bilder");
            dir.Make(@"quelle\Docs\a.txt", new string('a', 3000), new DateTime(2025, 1, 1, 12, 0, 0));
            dir.Make(@"quelle\Docs\sub\b.txt", new string('b', 3000), new DateTime(2025, 1, 1, 12, 0, 0));
            dir.Make(@"quelle\Bilder\c.jpg", new string('c', 5000), new DateTime(2025, 1, 1, 12, 0, 0));
            string ziel = Path.Combine(dir.Path, "ziel");
            Directory.CreateDirectory(ziel);
            target = new BackupTarget { Name = "Z", Path = ziel, Mode = mode };
            var job = new BackupJob { Name = "Test" };
            job.AddSource(docs);
            job.AddSource(pics);
            job.Targets.Add(target);
            return job;
        }

        // Lauf mit Fortschritt p; nach jeder Übertragung aus einer Quelle (copy/sync) die Mengen festhalten – die letzte
        // Statistikzeile des Aufrufs ist dann ausgewertet, abgeschlossen (EndCall) ist er noch nicht. (TargetFs.Read liest
        // Verwaltungsdateien ebenfalls mit copy, aber vom Ziel.)
        Run Execute(BackupJob job, BackupTarget target, Progress p, int now, bool full = false)
        {
            var run = new Run();
            string sources = Path.Combine(dir.Path, "quelle") + @"\";
            BackupRunner.TestAfterCall = res =>
            {
                if (res.Args.Count > 1 && (res.Args[0] == "copy" || res.Args[0] == "sync")
                    && res.Args[1].StartsWith(sources, StringComparison.OrdinalIgnoreCase))
                {
                    run.Calls.Add(string.Join(" ", res.Args));
                    run.After.Add(p.Amounts());
                }
                return res;
            };
            var rep = BackupRunner.Run(job, target, new RunOptions { MayClaim = true, Now = new DateTime(2026, 3, 1, 10, 0, now), Full = full }, p);
            BackupRunner.TestAfterCall = null;
            Assert.True(rep.Result == BackupResult.Ok, "Ergebnis " + rep.Result + ": " + string.Join(" | ", rep.Errors.Concat(rep.Warnings)));
            return run;
        }

        [Theory]
        [InlineData(StoreMode.Mirror)]
        [InlineData(StoreMode.TimeTravel)]
        public void FirstRun_SyncWithCheckFirst_TotalFixedAndSummed(StoreMode mode)
        {
            var job = TwoSources(mode, out var target, out _, out _);
            var p = new Progress();
            var run = Execute(job, target, p, 1);
            // erster Lauf = Abgleich: je Quelle ein sync mit --check-first
            Assert.Equal(2, run.Calls.Count);
            Assert.All(run.Calls, c => Assert.StartsWith("sync ", c));
            Assert.All(run.Calls, c => Assert.Contains("--check-first", c));
            // Gesamtmenge von Anfang an 11000 Bytes; nach der ersten Quelle 6000 erledigt, nach der zweiten alles
            Assert.True(run.After[0].Known);
            Assert.Equal(11000, run.After[0].Total);
            Assert.Equal(6000, run.After[0].Done);
            Assert.Equal(11000, run.After[1].Total);
            Assert.Equal(11000, run.After[1].Done);
            Assert.Equal(100, run.After[1].Percent);
            // nach der Übertragung: keine Mengenangabe mehr
            Assert.Equal(-1, p.Percent);
        }

        [Theory]
        [InlineData(StoreMode.Mirror)]
        [InlineData(StoreMode.TimeTravel)]
        public void RegularRun_CopyLists_TotalFixedAndSummed(StoreMode mode)
        {
            var job = TwoSources(mode, out var target, out var docs, out var pics);
            Execute(job, target, new Progress(), 1);
            // je Quelle eine geänderte Datei: 4000 + 7000 Bytes
            File.WriteAllText(Path.Combine(docs, "a.txt"), new string('A', 4000));
            File.SetLastWriteTime(Path.Combine(docs, "a.txt"), new DateTime(2025, 2, 1, 12, 0, 0));
            File.WriteAllText(Path.Combine(pics, "c.jpg"), new string('C', 7000));
            File.SetLastWriteTime(Path.Combine(pics, "c.jpg"), new DateTime(2025, 2, 1, 12, 0, 0));
            var p = new Progress();
            var run = Execute(job, target, p, 2);
            Assert.Equal(2, run.Calls.Count);
            Assert.All(run.Calls, c => Assert.StartsWith("copy ", c));
            Assert.Equal(11000, run.After[0].Total);
            Assert.Equal(4000, run.After[0].Done);
            Assert.Equal(11000, run.After[1].Total);
            Assert.Equal(11000, run.After[1].Done);
            Assert.Equal(-1, p.Percent);
        }

        [Fact]
        public void FullRun_AlreadyThere_TotalFromRclone()
        {
            // Abgleich angefordert, am Ziel liegt schon alles: Schätzung 0, rclone stellt 0 fest – keine Mengenangabe,
            // nichts übertragen
            var job = TwoSources(StoreMode.Mirror, out var target, out _, out _);
            Execute(job, target, new Progress(), 1);
            var p = new Progress();
            var run = Execute(job, target, p, 2, full: true);
            Assert.Equal(2, run.Calls.Count);
            Assert.All(run.After, a => Assert.False(a.Known));
        }
    }
}
