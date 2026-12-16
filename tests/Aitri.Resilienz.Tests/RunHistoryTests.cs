using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>Verlauf je Ziel (verlauf.tsv). Bis Stand 7 standen diese Tests mit denen der Warteschlange in QueueTests.</summary>
    [Collection("BackupPaths")]
    public class RunHistoryTests : IDisposable
    {
        readonly TestDir dir = new TestDir();
        readonly string data;

        public RunHistoryTests()
        {
            data = Path.Combine(dir.Path, "daten");
            BackupPaths.DataDirOverride = data;
        }

        public void Dispose()
        {
            BackupPaths.DataDirOverride = TestData.Default;
            dir.Dispose();
        }

        static RunReport Report(BackupResult res, DateTime start)
        {
            return new RunReport { Result = res, Start = start, End = start.AddSeconds(5) };
        }

        [Fact]
        public void History_AppendRead_LastRealSkipsDryRun()
        {
            Assert.Empty(RunHistory.Read("j1", "t1"));
            Assert.Null(RunHistory.LastReal("j1", "t1"));

            var t0 = new DateTime(2026, 3, 1, 10, 0, 0);
            var real = Report(BackupResult.Warnings, t0);
            real.New = 3; real.Changed = 2; real.Versioned = 1; real.Deleted = 4; real.Skipped = 5; real.Corrected = 6;
            real.Warnings.Add("w1"); real.Warnings.Add("w2"); real.Errors.Add("e1");
            RunHistory.Append("j1", "t1", RunKind.Full, real, @"C:\daten\protokoll mit Leerzeichen.txt");
            RunHistory.Append("j1", "t1", RunKind.DryRun, Report(BackupResult.Ok, t0.AddHours(1)), "p2.txt");
            RunHistory.Append("j1", "t1", RunKind.Regular, Report(BackupResult.AlreadyRunning, t0.AddHours(2)), null);

            string file = Path.Combine(BackupPaths.TargetState("j1", "t1"), "verlauf.tsv");
            Assert.Equal("#CSAM-VERLAUF 1", File.ReadLines(file).First());

            var all = RunHistory.Read("j1", "t1");
            Assert.Equal(3, all.Count);
            var e = all[0];
            Assert.Equal(t0, e.Start);
            Assert.Equal(t0.AddSeconds(5), e.End);
            Assert.Equal(RunKind.Full, e.Kind);
            Assert.Equal(BackupResult.Warnings, e.Result);
            Assert.Equal(new[] { 3, 2, 1, 4, 5, 6, 2, 1 }, new[] { e.New, e.Changed, e.Versioned, e.Deleted, e.Skipped, e.Corrected, e.Warnings, e.Errors });
            Assert.Equal(@"C:\daten\protokoll mit Leerzeichen.txt", e.LogPath);
            Assert.Equal(RunKind.DryRun, all[1].Kind);

            var last = RunHistory.LastReal("j1", "t1");
            Assert.NotNull(last);
            Assert.Equal(t0, last.Start);                      // weder Probelauf noch „läuft bereits“
            Assert.Empty(RunHistory.Read("j1", "anderes"));
        }

        [Fact]
        public void History_MalformedLinesSkipped_MissingFileOk()
        {
            string file = Path.Combine(BackupPaths.TargetState("j2", "t2"), "verlauf.tsv");
            File.WriteAllText(file, "#CSAM-VERLAUF 1\nMüll\n\n1\t2\t3\nkein-datum\t2026-01-01\tFull\tOk\t0\t0\t0\t0\t0\t0\t0\t0\t\n");
            Assert.Empty(RunHistory.Read("j2", "t2"));
            RunHistory.Append("j2", "t2", RunKind.Regular, Report(BackupResult.Ok, new DateTime(2026, 1, 1)), "x.txt");
            Assert.Single(RunHistory.Read("j2", "t2"));
        }

        [Fact]
        public void History_TornLastLine_NextAppendIsOwnEntry()
        {
            var t0 = new DateTime(2026, 3, 1, 10, 0, 0);
            RunHistory.Append("j3", "t3", RunKind.Regular, Report(BackupResult.Ok, t0), "a.txt");
            string file = Path.Combine(BackupPaths.TargetState("j3", "t3"), "verlauf.tsv");
            File.AppendAllText(file, "2026-03-02T10:00:00.0000000\t2026-03-02T10:", new System.Text.UTF8Encoding(false));   // ohne Zeilenende
            RunHistory.Append("j3", "t3", RunKind.Full, Report(BackupResult.Ok, t0.AddDays(5)), "b.txt");
            var all = RunHistory.Read("j3", "t3");
            Assert.Equal(2, all.Count);
            Assert.Equal(RunKind.Full, all[1].Kind);
            Assert.Equal("b.txt", all[1].LogPath);
        }

        [Fact]
        public void History_Read_NeverRunTarget_CreatesNoFolder()
        {
            Assert.Empty(RunHistory.Read("jx", "tx"));
            Assert.Null(RunHistory.LastReal("jx", "tx"));
            Assert.False(Directory.Exists(Path.Combine(data, "stand", "jx")));
        }

        [Fact]
        public void History_ReadWhileOtherHandleOpen_Works()
        {
            RunHistory.Append("j4", "t4", RunKind.Regular, Report(BackupResult.Ok, DateTime.Now), "a.txt");
            string file = Path.Combine(BackupPaths.TargetState("j4", "t4"), "verlauf.tsv");
            using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                Assert.Single(RunHistory.Read("j4", "t4"));
                RunHistory.Append("j4", "t4", RunKind.Regular, Report(BackupResult.Ok, DateTime.Now), "b.txt");
            }
            Assert.Equal(2, RunHistory.Read("j4", "t4").Count);
        }
    }
}
