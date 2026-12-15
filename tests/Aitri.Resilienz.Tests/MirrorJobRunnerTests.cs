using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>
    /// Job „Spiegeln“ (U4 Daten verteilen) über den Sicherungskern: Lauf auf ein lokales Ziel, Laufsperre, Zustand und Protokoll im Job-Ordner,
    /// Zielprüfung gegen andere Spiegel-Jobs. Läufe nur unter Windows (rclone); die Ergebnisregeln (<see cref="MirrorJobRunnerResultTests"/>)
    /// auch unter Linux.
    /// </summary>
    [Collection("BackupPaths")]
    public sealed class MirrorJobRunnerTests : IDisposable
    {
        readonly TestDir dir = new TestDir();
        readonly string src, ziel, settings;
        readonly JobStore store;

        public MirrorJobRunnerTests()
        {
            L.Init("de");
            src = Path.Combine(dir.Path, "quelle", "Docs");
            ziel = Path.Combine(dir.Path, "ziel");
            settings = Path.Combine(dir.Path, "einstellungen");
            Directory.CreateDirectory(src);
            Directory.CreateDirectory(ziel);
            Directory.CreateDirectory(settings);
            BackupPaths.DataDirOverride = Path.Combine(dir.Path, "daten");
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
            store = new JobStore(settings);
            MirrorJobRunner.Register(store);
        }

        public void Dispose()
        {
            BackupJobStore.OtherJobs = null;
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            dir.Dispose();
        }

        MirrorJob Job(string name, string target)
        {
            var j = new MirrorJob { Name = name, Sources = [new MirrorSource { Path = src, Name = "Docs" }] };
            j.Targets.Add(new MirrorTarget { Name = "Ziel", Path = target });
            store.Save(j, null);
            return j;
        }

        RunResult Run(MirrorJob j, CancellationToken ct = default) =>
            new MirrorJobRunner(store).RunAsync(j, RunReason.Manual, ct).GetAwaiter().GetResult();

        [Fact]
        public void RequestFull_NextRunFull_MarkGoneAfterwards()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = Job("Spiegel", ziel);
            Assert.Equal(RunOutcome.Done, Run(j).Outcome);
            Assert.False(MirrorJobRunner.FullPending(j));
            // am Ziel von Hand gelöscht: der reguläre Lauf vertraut dem lokalen Stand, erst der Abgleich stellt es wieder her
            File.Delete(Path.Combine(ziel, "Docs", "a.txt"));
            MirrorJobRunner.RequestFull(j);
            Assert.True(MirrorJobRunner.FullPending(j));
            var reports = new List<MirrorTargetReport>();
            RunResult r = new MirrorJobRunner(store).Run(j, RunReason.Manual, new MirrorRunRequest(), reports, default);
            Assert.Equal(RunOutcome.Done, r.Outcome);
            Assert.True(Assert.Single(reports).Report.Full);
            Assert.Equal("eins", File.ReadAllText(Path.Combine(ziel, "Docs", "a.txt")));
            Assert.False(MirrorJobRunner.FullPending(j));
        }

        [Fact]
        public void DryRun_ChangesNothing_NoStatus()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = Job("Spiegel", ziel);
            var reports = new List<MirrorTargetReport>();
            RunResult r = new MirrorJobRunner(store).Run(j, RunReason.CommandLine, new MirrorRunRequest { DryRun = true, Target = "ziel" }, reports, default);
            Assert.Equal(RunOutcome.Done, r.Outcome);
            Assert.Single(reports);
            Assert.False(File.Exists(Path.Combine(ziel, "Docs", "a.txt")));
            Assert.Null(JobStatus.Load(store.DirOf("Spiegel")).LastRunUtc);
        }

        [Fact]
        public void Run_UnknownTarget_InvalidJob()
        {
            MirrorJob j = Job("Spiegel", ziel);
            RunResult r = new MirrorJobRunner(store).Run(j, RunReason.CommandLine, new MirrorRunRequest { Target = "fehlt" }, [], default);
            Assert.Equal(RunOutcome.InvalidJob, r.Outcome);
            Assert.Contains("fehlt", r.Summary);
        }

        [Fact]
        public void Run_MirrorsAndDeletes_StatusAndLog()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            dir.Make("quelle/Docs/Unter/b.txt", "zwei");
            MirrorJob j = Job("Spiegel", ziel);

            RunResult r = Run(j);
            Assert.Equal(RunOutcome.Done, r.Outcome);
            Assert.False(r.InputUnreachable);
            Assert.Equal("eins", File.ReadAllText(Path.Combine(ziel, "Docs", "a.txt")));
            Assert.Equal("zwei", File.ReadAllText(Path.Combine(ziel, "Docs", "Unter", "b.txt")));
            Assert.True(File.Exists(Path.Combine(ziel, TargetLayout.MirrorMarker)));
            Assert.NotNull(r.LogPath);
            Assert.True(File.Exists(r.LogPath));
            Assert.StartsWith(store.DirOf("Spiegel"), r.LogPath);
            JobStatus s = JobStatus.Load(store.DirOf("Spiegel"));
            Assert.NotNull(s.LastRunUtc);
            Assert.Equal("Done", s.LastOutcome);
            Assert.Equal("", s.Notice);

            // in der Quelle gelöscht → am Ziel gelöscht
            File.Delete(Path.Combine(src, "a.txt"));
            r = Run(j);
            Assert.Equal(RunOutcome.Done, r.Outcome);
            Assert.False(File.Exists(Path.Combine(ziel, "Docs", "a.txt")));
            Assert.True(File.Exists(Path.Combine(ziel, "Docs", "Unter", "b.txt")));
            Assert.Contains("1 gelöscht", r.Summary);
        }

        [Fact]
        public void Run_Busy_WhenJobLocked()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = Job("Spiegel", ziel);
            using (RunLock.TryAcquire(store.DirOf("Spiegel")))
                Assert.Equal(RunOutcome.Busy, Run(j).Outcome);
            Assert.False(File.Exists(Path.Combine(ziel, "Docs", "a.txt")));
        }

        [Fact]
        public void Run_Invalid_WithoutTarget()
        {
            var j = new MirrorJob { Name = "Leer", Sources = [new MirrorSource { Path = src }] };
            RunResult r = Run(j);
            Assert.Equal(RunOutcome.InvalidJob, r.Outcome);
            Assert.Equal("Der Job braucht mindestens ein Ziel.", r.Summary);
            Assert.Equal(RunOutcome.InvalidJob, new MirrorJobRunner(store).RunAsync(new InboxJob { Name = "x" }, RunReason.Manual, default).Result.Outcome);
        }

        [Fact]
        public void Run_TargetInsideOtherJobsTarget_Fails()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            Job("Erster", ziel);
            MirrorJob second = Job("Zweiter", Path.Combine(ziel, "Unter"));
            RunResult r = Run(second);
            Assert.Equal(RunOutcome.Failed, r.Outcome);
            Assert.False(Directory.Exists(Path.Combine(ziel, "Unter", "Docs")));
            Assert.NotEqual("", JobStatus.Load(store.DirOf("Zweiter")).Notice);
        }

        [Fact]
        public void Run_Cancelled_Throws()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = Job("Spiegel", ziel);
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => Run(j, cts.Token));
        }

        [Fact]
        public void ToBackupJob_SameIdsAllMirror()
        {
            var j = new MirrorJob
            {
                Name = "S",
                Sources = [new MirrorSource { Path = src }],
                Targets = [new MirrorTarget { Id = "abcd1234", Kind = MirrorTargetKind.OneDrive, Remote = "od", Path = "Spiegel" }],
                Excludes = ["*.tmp"],
                Hash = false,
            };
            BackupJob b = MirrorJobRunner.ToBackupJob(j);
            Assert.Equal(j.Id.ToString("N"), b.Id);
            Assert.Equal("Docs", Assert.Single(b.Sources).Name);   // leerer Name: aus dem Ordnernamen
            BackupTarget t = Assert.Single(b.Targets);
            Assert.Equal(("abcd1234", TargetKind.OneDrive, "od", StoreMode.Mirror), (t.Id, t.Kind, t.Remote, t.Mode));
            Assert.Equal(["*.tmp"], b.Excludes);
            Assert.False(b.Hash);
        }
    }

    /// <summary>Ergebnis eines Spiegel-Laufs über alle Ziele und die Meldung danach (ohne rclone).</summary>
    public sealed class MirrorJobRunnerResultTests
    {
        public MirrorJobRunnerResultTests() => L.Init("de");

        static (BackupTarget, RunReport) R(string name, BackupResult res, params string[] errors)
        {
            var r = new RunReport { Result = res, New = 2, Changed = 1, Deleted = 0 };
            r.Errors.AddRange(errors);
            return (new BackupTarget { Name = name }, r);
        }

        static RunResult Of(params (BackupTarget, RunReport)[] x) => MirrorJobRunner.Result(x.ToList(), "log.csv");

        [Fact]
        public void AllOk_Done()
        {
            RunResult r = Of(R("A", BackupResult.Ok), R("B", BackupResult.Ok));
            Assert.Equal(RunOutcome.Done, r.Outcome);
            Assert.Equal(0, r.Errors);
            Assert.Equal("log.csv", r.LogPath);
            Assert.Contains("A: ", r.Summary);
            Assert.Contains("2 neu, 1 geändert, 0 gelöscht", r.Summary);
            Assert.Equal("", MirrorJobRunner.Notice([R("A", BackupResult.Ok)]));
        }

        [Fact]
        public void Warnings_Or_Partial_DoneWithErrors()
        {
            Assert.Equal(RunOutcome.DoneWithErrors, Of(R("A", BackupResult.Warnings)).Outcome);
            RunResult r = Of(R("A", BackupResult.Ok), R("B", BackupResult.Failed, "kaputt"));
            Assert.Equal(RunOutcome.DoneWithErrors, r.Outcome);
            Assert.Equal(1, r.Errors);
            Assert.Contains("kaputt", r.Summary);
            string notice = MirrorJobRunner.Notice([R("A", BackupResult.Ok), R("B", BackupResult.Failed, "kaputt")]);
            Assert.StartsWith("B: ", notice);
            Assert.DoesNotContain("A: ", notice);
            Assert.DoesNotContain("neu", notice);   // ohne Zahlen: dieselbe Lage nicht bei jedem Lauf neu melden
        }

        [Fact]
        public void NoneOk()
        {
            Assert.Equal(RunOutcome.Busy, Of(R("A", BackupResult.AlreadyRunning), R("B", BackupResult.AlreadyRunning)).Outcome);

            RunResult r = Of(R("A", BackupResult.TargetUnreachable), R("B", BackupResult.AuthExpired));
            Assert.Equal(RunOutcome.Failed, r.Outcome);
            Assert.True(r.InputUnreachable);
            Assert.Equal(2, r.Errors);   // ohne eigene Fehlermeldung zählt das Ziel als ein Fehler

            r = Of(R("A", BackupResult.TargetUnreachable), R("B", BackupResult.Failed, "x", "y"));
            Assert.Equal(RunOutcome.Failed, r.Outcome);
            Assert.False(r.InputUnreachable);
            Assert.Equal(3, r.Errors);
        }
    }

    /// <summary>Zielwahl und Abgleich-Anforderung (ohne rclone, auch unter Linux).</summary>
    [Collection("BackupPaths")]
    public sealed class MirrorJobRunnerRequestTests : IDisposable
    {
        readonly TestDir dir = new TestDir();

        public MirrorJobRunnerRequestTests() => BackupPaths.DataDirOverride = Path.Combine(dir.Path, "daten");

        public void Dispose()
        {
            BackupPaths.DataDirOverride = TestData.Default;
            dir.Dispose();
        }

        static MirrorJob Job() => new()
        {
            Name = "J",
            Targets = [new MirrorTarget { Id = "aaaa1111", Name = "Platte" }, new MirrorTarget { Id = "bbbb2222", Name = "NAS" }],
        };

        [Fact]
        public void Pick_ByIdOrName_AllWhenEmpty()
        {
            MirrorJob j = Job();
            Assert.Equal(2, MirrorJobRunner.Pick(j, null).Count);
            Assert.Equal(2, MirrorJobRunner.Pick(j, " ").Count);
            Assert.Equal("NAS", Assert.Single(MirrorJobRunner.Pick(j, "nas")).Name);
            Assert.Equal("Platte", Assert.Single(MirrorJobRunner.Pick(j, "AAAA1111")).Name);
            Assert.Empty(MirrorJobRunner.Pick(j, "fehlt"));
        }

        [Fact]
        public void RequestFull_MarksEveryTarget()
        {
            MirrorJob j = Job();
            Assert.False(MirrorJobRunner.FullPending(j));
            MirrorJobRunner.RequestFull(j);
            Assert.True(MirrorJobRunner.FullPending(j));
            foreach (MirrorTarget t in j.Targets)
                Assert.True(File.Exists(Path.Combine(BackupPaths.DataDir, "stand", j.Id.ToString("N"), t.Id, "abgleich.txt")));
            MirrorJobRunner.RequestFull(j);   // zweimal schadet nicht
        }
    }
}
