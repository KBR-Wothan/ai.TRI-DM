using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace ToxArchiv.Tests
{
    /// <summary>Reine Funktionen hinter dem Bereich „Sichern“ (BackupStatus): Zustand je Ziel aus Verlauf und Warteschlange,
    /// Rangfolge für die Auftragszeile, Auftrag löschen.</summary>
    [Collection("BackupPaths")]
    public class BackupViewTests : IDisposable
    {
        readonly TestDir dir = new TestDir();
        readonly string data;

        public BackupViewTests()
        {
            data = Path.Combine(dir.Path, "daten");
            BackupPaths.DataDirOverride = data;
        }

        public void Dispose()
        {
            BackupPaths.DataDirOverride = null;
            dir.Dispose();
        }

        static RunReport Report(RunResult res, DateTime start, int warnings = 0)
        {
            var r = new RunReport { Start = start, End = start.AddMinutes(3), Result = res, New = 5 };
            for (int i = 0; i < warnings; i++) r.Warnings.Add("w" + i);
            if (res != RunResult.Ok && res != RunResult.Warnings) r.Errors.Add("e");
            return r;
        }

        [Fact]
        public void Status_NoRun_Never()
        {
            Assert.Null(RunHistory.LastReal("j1", "t1"));
            Assert.Equal(TargetStatus.Never, BackupStatus.Of(RunHistory.LastReal("j1", "t1"), false, false));
            Assert.Equal("–", BackupStatus.Symbol(TargetStatus.Never));
        }

        [Fact]
        public void Status_LastRealWarnings_Warnings_DryRunIgnored()
        {
            var t0 = new DateTime(2026, 12, 9, 14, 0, 0);
            RunHistory.Append("j1", "t1", RunKind.Regular, Report(RunResult.Warnings, t0, 2), null);
            // danach ein Probelauf (fehlerfrei) und ein „läuft bereits“: beide sagen nichts über den Stand am Ziel
            RunHistory.Append("j1", "t1", RunKind.DryRun, Report(RunResult.Ok, t0.AddHours(1)), null);
            RunHistory.Append("j1", "t1", RunKind.Regular, Report(RunResult.AlreadyRunning, t0.AddHours(2)), null);
            var last = RunHistory.LastReal("j1", "t1");
            Assert.Equal(TargetStatus.Warnings, BackupStatus.Of(last, false, false));
            Assert.Equal("⚠", BackupStatus.Symbol(TargetStatus.Warnings));
            Assert.Contains("2", BackupStatus.TargetText(TargetStatus.Warnings, last));
        }

        [Fact]
        public void Status_QuotaFull_IsOwnStatus()
        {
            var t0 = new DateTime(2026, 12, 9, 14, 0, 0);
            RunHistory.Append("j1", "t1", RunKind.Regular, Report(RunResult.QuotaFull, t0), null);
            var s = BackupStatus.Of(RunHistory.LastReal("j1", "t1"), false, false);
            Assert.Equal(TargetStatus.QuotaFull, s);
            Assert.NotEqual(BackupStatus.Text(TargetStatus.Failed), BackupStatus.Text(s));
            Assert.Equal("✖", BackupStatus.Symbol(s));
            // jeder Zustand hat seinen eigenen Text
            var texts = Enum.GetValues(typeof(TargetStatus)).Cast<TargetStatus>().Select(BackupStatus.Text).ToList();
            Assert.Equal(texts.Count, texts.Distinct().Count());
            // die übrigen eigenen Fehlerarten ebenso
            Assert.Equal(TargetStatus.AuthExpired, BackupStatus.Of(new RunEntry { Result = RunResult.AuthExpired }, false, false));
            Assert.Equal(TargetStatus.AuthMissing, BackupStatus.Of(new RunEntry { Result = RunResult.AuthMissing }, false, false));
            Assert.Equal(TargetStatus.Blocked, BackupStatus.Of(new RunEntry { Result = RunResult.Blocked }, false, false));
            Assert.Equal(TargetStatus.Unreachable, BackupStatus.Of(new RunEntry { Result = RunResult.TargetUnreachable }, false, false));
            Assert.True(BackupStatus.NeedsLogin(TargetStatus.AuthExpired) && BackupStatus.NeedsLogin(TargetStatus.AuthMissing));
            Assert.False(BackupStatus.NeedsLogin(TargetStatus.QuotaFull));
        }

        [Fact]
        public void Status_Running_Overrides()
        {
            var failed = new RunEntry { Result = RunResult.Failed };
            Assert.Equal(TargetStatus.Running, BackupStatus.Of(failed, true, true));
            Assert.Equal(TargetStatus.Running, BackupStatus.Of(null, true, false));
            Assert.Equal(TargetStatus.Waiting, BackupStatus.Of(failed, false, true));
            Assert.Equal(TargetStatus.Failed, BackupStatus.Of(failed, false, false));

            // aus der Warteschlange: der laufende Eintrag und ein wartender (auch „wartet auf anderen Lauf“)
            var items = new[]
            {
                new QueueItem { JobId = "j1", TargetId = "t1", State = QueueState.Running },
                new QueueItem { JobId = "j1", TargetId = "t2", State = QueueState.WaitingForOther },
                new QueueItem { JobId = "j2", TargetId = "t1", State = QueueState.Waiting },
            };
            bool running, waiting;
            BackupStatus.QueueFlags(items, "j1", "t1", out running, out waiting);
            Assert.True(running); Assert.False(waiting);
            BackupStatus.QueueFlags(items, "j1", "t2", out running, out waiting);
            Assert.False(running); Assert.True(waiting);
            BackupStatus.QueueFlags(items, "j2", "t2", out running, out waiting);
            Assert.False(running); Assert.False(waiting);
        }

        [Fact]
        public void Worst_FailedBeatsUnreachableBeatsWarnings()
        {
            Assert.Equal(TargetStatus.Failed, BackupStatus.Worst(new[] { TargetStatus.Warnings, TargetStatus.Unreachable, TargetStatus.Failed, TargetStatus.Ok }));
            Assert.Equal(TargetStatus.Unreachable, BackupStatus.Worst(new[] { TargetStatus.Warnings, TargetStatus.Unreachable, TargetStatus.Ok }));
            Assert.Equal(TargetStatus.Warnings, BackupStatus.Worst(new[] { TargetStatus.Ok, TargetStatus.Warnings, TargetStatus.Never }));
            Assert.Equal(TargetStatus.Never, BackupStatus.Worst(new[] { TargetStatus.Ok, TargetStatus.Never }));
            Assert.Equal(TargetStatus.Ok, BackupStatus.Worst(new[] { TargetStatus.Ok, TargetStatus.Ok }));
            Assert.Equal(TargetStatus.Waiting, BackupStatus.Worst(new[] { TargetStatus.AuthExpired, TargetStatus.Waiting }));
            Assert.Equal(TargetStatus.Running, BackupStatus.Worst(new[] { TargetStatus.Waiting, TargetStatus.Running, TargetStatus.QuotaFull }));
            // Anmeldung, Speicher, gesperrt und gescheitert stehen gleichauf vor „nicht erreichbar“
            foreach (var e in new[] { TargetStatus.AuthExpired, TargetStatus.AuthMissing, TargetStatus.QuotaFull, TargetStatus.Blocked })
            {
                Assert.Equal(BackupStatus.Rank(TargetStatus.Failed), BackupStatus.Rank(e));
                Assert.Equal(e, BackupStatus.Worst(new[] { TargetStatus.Unreachable, e, TargetStatus.Warnings }));
                Assert.Equal(BackupStatus.Text(TargetStatus.Failed), BackupStatus.JobText(e));
            }
            // Auftrag ohne Ziel
            Assert.Equal(TargetStatus.Never, BackupStatus.Worst(new TargetStatus[0]));
        }

        [Fact]
        public void Status_CancelledRun_IsWarningNotFailure()
        {
            var t0 = new DateTime(2026, 12, 9, 14, 0, 0);
            var r = Report(RunResult.Failed, t0);
            r.Cancelled = true;
            RunHistory.Append("j1", "t1", RunKind.Regular, r, @"C:\p\log.txt");
            var last = RunHistory.LastReal("j1", "t1");
            Assert.True(last.Cancelled);
            Assert.Equal(@"C:\p\log.txt", last.LogPath);
            Assert.Equal(TargetStatus.Warnings, BackupStatus.Of(last, false, false));
            Assert.Equal(BackupStatus.CancelledText, BackupStatus.TargetText(TargetStatus.Warnings, last));
            // ein gewöhnlich gescheiterter Lauf bleibt ein Fehler
            RunHistory.Append("j1", "t1", RunKind.Regular, Report(RunResult.Failed, t0.AddHours(1)), null);
            Assert.False(RunHistory.LastReal("j1", "t1").Cancelled);
            Assert.Equal(TargetStatus.Failed, BackupStatus.Of(RunHistory.LastReal("j1", "t1"), false, false));
        }

        [Fact]
        public void DeleteJob_RemovesDefinitionAndLocalStateOnly()
        {
            string target = Path.Combine(dir.Path, "ziel");
            string kept = dir.Make(@"ziel\aktuell\Docs\a.txt", "a");
            dir.Make(@"ziel\_archivemanager\job.txt", "#CSAM-JOB 1");
            var a = new BackupJob { Name = "A" };
            a.AddSource(Path.Combine(dir.Path, "quelle"));
            a.Targets.Add(new BackupTarget { Name = "Ziel", Path = target });
            var b = new BackupJob { Name = "B" };
            b.Targets.Add(new BackupTarget { Name = "Andere", Path = Path.Combine(dir.Path, "anders") });
            JobStore.Save(new List<BackupJob> { a, b });
            RunHistory.Append(a.Id, a.Targets[0].Id, RunKind.Regular, Report(RunResult.Ok, DateTime.Now), null);
            RunHistory.Append(b.Id, b.Targets[0].Id, RunKind.Regular, Report(RunResult.Ok, DateTime.Now), null);
            string logDir = Path.Combine(data, "protokolle", a.Id);
            Directory.CreateDirectory(logDir);

            Assert.Null(BackupStatus.DeleteJob(a.Id));

            var left = JobStore.Load();
            Assert.Single(left);
            Assert.Equal(b.Id, left[0].Id);
            Assert.False(Directory.Exists(Path.Combine(data, "stand", a.Id)));
            Assert.True(Directory.Exists(Path.Combine(data, "stand", b.Id)));
            // nichts am Ziel, Protokolle bleiben
            Assert.True(File.Exists(kept));
            Assert.True(File.Exists(Path.Combine(target, "_archivemanager", "job.txt")));
            Assert.True(Directory.Exists(logDir));
        }

        [Fact]
        public void DeleteJob_UnsafeOrUnknownId_ChangesNothing()
        {
            var a = new BackupJob { Name = "A" };
            JobStore.Save(new List<BackupJob> { a });
            string outside = Path.Combine(data, "stand-x");
            Directory.CreateDirectory(outside);
            foreach (var bad in new[] { "", ".", "..", @"..\stand-x", "a/b", null })
                Assert.NotNull(BackupStatus.DeleteJob(bad));
            Assert.NotNull(BackupStatus.DeleteJob("unbekannt"));
            Assert.Single(JobStore.Load());
            Assert.True(Directory.Exists(outside));
        }
    }
}
