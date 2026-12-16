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

        /// <summary>Ein Job mit einem lokalen Ziel „Ziel“; bestätigt, außer mit <paramref name="confirmed"/> = false.</summary>
        MirrorJob Job(string name, string target, bool confirmed = true)
        {
            var j = new MirrorJob { Name = name, Sources = [new MirrorSource { Path = src, Name = "Docs" }] };
            j.Targets.Add(new MirrorTarget { Name = "Ziel", Path = target });
            if (confirmed) ConfirmAll(j);
            store.Save(j, null);
            return j;
        }

        /// <summary>Bestätigt alle Ziele mit ihrem jetzigen Fingerabdruck (wie nach einem bestätigten Probelauf).</summary>
        static MirrorJob ConfirmAll(MirrorJob j)
        {
            foreach (MirrorTarget t in j.Targets) Assert.True(j.Confirm(t.Id, j.Fingerprint(t)));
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

        const string NotConfirmedText = "Das Ziel „{0}“ ist noch nicht bestätigt. Einmal im Fenster „Spiegeln (Daten verteilen)“ mit „Jetzt ausführen“ starten und den Probelauf bestätigen.";

        /// <summary>Zwei lokale Ziele „Erstes“ und „Zweites“, beide bestätigt.</summary>
        MirrorJob TwoTargets()
        {
            var j = new MirrorJob { Name = "Spiegel", Sources = [new MirrorSource { Path = src, Name = "Docs" }] };
            j.Targets.Add(new MirrorTarget { Name = "Erstes", Path = Path.Combine(dir.Path, "erstes") });
            j.Targets.Add(new MirrorTarget { Name = "Zweites", Path = Path.Combine(dir.Path, "zweites") });
            foreach (MirrorTarget t in j.Targets) Directory.CreateDirectory(t.Path);
            ConfirmAll(j);
            store.Save(j, null);
            return j;
        }

        /// <summary>Alle Dateien und Ordner unter <paramref name="root"/> (relativ, sortiert).</summary>
        static string[] Tree(string root) => Directory.Exists(root)
            ? [.. Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(root, p)).Order(StringComparer.Ordinal)]
            : [];

        static string BackupId(MirrorJob j) => j.Id.ToString("N");

        // R4: ein Spiegel löscht am Ziel – ein unbestätigtes Ziel wird in einem echten Lauf nie berührt, gleich wer ihn auslöst
        // (Zeitplan, Start von ai.TRI, Anmeldung, Infobereich und Fenster als Manual, --job, --cli job), auch nicht als einzelnes Ziel
        // oder im Abgleichlauf
        [Fact]
        public void Run_Unconfirmed_RealRunRefused_TargetUntouched()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = Job("Spiegel", ziel);
            Assert.Equal(RunOutcome.Done, Run(j).Outcome);
            File.WriteAllText(Path.Combine(ziel, "Docs", "nur-am-ziel.txt"), "bleibt");   // ein Spiegel würde sie löschen
            j.Targets[0].Confirmed = "";
            store.Save(j, "Spiegel");
            string[] before = Tree(ziel);
            int calls = 0;
            BackupRunner.TestAfterCall = res => { Interlocked.Increment(ref calls); return res; };
            try
            {
                string why = string.Format(NotConfirmedText, "Ziel");
                foreach (RunReason reason in Enum.GetValues<RunReason>())
                {
                    RunResult r = new MirrorJobRunner(store).RunAsync(j, reason, default).GetAwaiter().GetResult();
                    Assert.Equal(RunOutcome.InvalidJob, r.Outcome);
                    Assert.Contains(why, r.Summary);
                    Assert.True(File.Exists(r.LogPath));
                    Assert.Contains(why, File.ReadAllText(r.LogPath));   // Zeile im CSV-Protokoll
                }
                foreach (MirrorRunRequest request in new[] { new MirrorRunRequest { Full = true }, new MirrorRunRequest { Target = "ziel" } })
                {
                    var reports = new List<MirrorTargetReport>();
                    RunResult r = new MirrorJobRunner(store).Run(j, RunReason.CommandLine, request, reports, default);
                    Assert.Equal(RunOutcome.InvalidJob, r.Outcome);
                    MirrorTargetReport rep = Assert.Single(reports);
                    Assert.True(rep.NotConfirmed);
                    Assert.Equal(j.Targets[0].Id, rep.Target.Id);
                    Assert.Null(rep.LogPath);
                    Assert.Equal([why], rep.Report.Errors);
                }
                Assert.Equal(0, calls);
            }
            finally { BackupRunner.TestAfterCall = null; }
            Assert.Equal(before, Tree(ziel));
            Assert.Single(RunHistory.Read(BackupId(j), j.Targets[0].Id));   // nur der erste, bestätigte Lauf
            JobStatus s = JobStatus.Load(store.DirOf("Spiegel"));
            Assert.Equal("InvalidJob", s.LastOutcome);
            Assert.Equal("Ziel: " + string.Format(NotConfirmedText, "Ziel"), s.Notice);
        }

        // E15: ein Probelauf braucht keine Bestätigung und bestätigt nichts
        [Fact]
        public void Run_Unconfirmed_DryRunAllowed_ConfirmsNothing()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = Job("Spiegel", ziel, confirmed: false);
            foreach (RunReason reason in new[] { RunReason.Schedule, RunReason.CommandLine })
            {
                var reports = new List<MirrorTargetReport>();
                RunResult r = new MirrorJobRunner(store).Run(j, reason, new MirrorRunRequest { DryRun = true }, reports, default);
                Assert.Equal(RunOutcome.Done, r.Outcome);
                MirrorTargetReport rep = Assert.Single(reports);
                Assert.False(rep.NotConfirmed);
                Assert.Equal(1, rep.Report.New);
            }
            Assert.Empty(Tree(ziel));
            MirrorJob back = (MirrorJob)store.Get("Spiegel")!;
            Assert.Equal("", back.Targets[0].Confirmed);
            Assert.False(back.IsConfirmed(back.Targets[0]));
        }

        [Fact]
        public void Run_MixedConfirmed_DoneWithErrors_OnlyConfirmedRuns()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = TwoTargets();
            j.Targets[1].Confirmed = "";
            store.Save(j, "Spiegel");
            var reports = new List<MirrorTargetReport>();
            RunResult r = new MirrorJobRunner(store).Run(j, RunReason.Schedule, new MirrorRunRequest(), reports, default);
            Assert.Equal(RunOutcome.DoneWithErrors, r.Outcome);
            Assert.Equal([false, true], reports.Select(x => x.NotConfirmed));
            Assert.True(File.Exists(Path.Combine(j.Targets[0].Path, "Docs", "a.txt")));
            Assert.Empty(Tree(j.Targets[1].Path));
            Assert.Empty(RunHistory.Read(BackupId(j), j.Targets[1].Id));
            JobStatus s = JobStatus.Load(store.DirOf("Spiegel"));
            Assert.NotNull(s.LastRunUtc);
            Assert.Equal("Zweites: " + string.Format(NotConfirmedText, "Zweites"), s.Notice);
            Assert.False(s.Notified);
        }

        [Fact]
        public void Run_ScheduledUnconfirmed_NoticeOnceInStatus()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = Job("Spiegel", ziel, confirmed: false);
            string jobDir = store.DirOf("Spiegel");
            RunResult r = new MirrorJobRunner(store).RunAsync(j, RunReason.Schedule, default).GetAwaiter().GetResult();
            Assert.Equal(RunOutcome.InvalidJob, r.Outcome);
            JobStatus s = JobStatus.Load(jobDir);
            Assert.Equal("Ziel: " + string.Format(NotConfirmedText, "Ziel"), s.Notice);
            Assert.False(s.Notified);
            Assert.NotNull(s.LastRunUtc);   // zählt als Termin: der Zeitplaner versucht es nicht gleich wieder

            JobStatus.MarkNotified(jobDir, s.Notice);
            r = new MirrorJobRunner(store).RunAsync(j, RunReason.Schedule, default).GetAwaiter().GetResult();
            Assert.Equal(RunOutcome.InvalidJob, r.Outcome);
            JobStatus again = JobStatus.Load(jobDir);
            Assert.Equal(s.Notice, again.Notice);
            Assert.True(again.Notified);    // dieselbe Lage wird nicht erneut gemeldet
            Assert.Empty(Tree(ziel));
        }

        [Fact]
        public void Run_SourceChangedAfterConfirm_RefusedAgain()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            dir.Make("quelle/Mehr/b.txt", "zwei");
            MirrorJob j = Job("Spiegel", ziel);
            Assert.Equal(RunOutcome.Done, Run(j).Outcome);
            string[] before = Tree(ziel);

            j.Sources.Add(new MirrorSource { Path = Path.Combine(dir.Path, "quelle", "Mehr"), Name = "Mehr" });
            store.Save(j, "Spiegel");
            Assert.Equal(RunOutcome.InvalidJob, Run(j).Outcome);
            Assert.Equal(before, Tree(ziel));

            // umbenannte Quelle am Ziel ebenso
            ConfirmAll(j);
            store.Save(j, "Spiegel");
            Assert.Equal(RunOutcome.Done, Run(j).Outcome);
            j.Sources[1].Name = "Weitere";
            store.Save(j, "Spiegel");
            Assert.Equal(RunOutcome.InvalidJob, Run(j).Outcome);
            Assert.True(File.Exists(Path.Combine(ziel, "Mehr", "b.txt")));
            Assert.False(Directory.Exists(Path.Combine(ziel, "Weitere")));
        }

        // Von Hand bearbeitete Job-Datei: ein anderer Ort hebt die Bestätigung auf
        [Fact]
        public void Run_HandEditedPlace_RefusedAgain()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = Job("Spiegel", ziel);
            string other = Path.Combine(dir.Path, "anders");
            Directory.CreateDirectory(other);
            string file = Directory.GetFiles(Path.Combine(settings, "Jobs"), "Spiegel.json").Single();
            File.WriteAllText(file, File.ReadAllText(file).Replace(System.Text.Json.JsonSerializer.Serialize(ziel), System.Text.Json.JsonSerializer.Serialize(other)));
            var back = (MirrorJob)store.Get("Spiegel")!;
            Assert.Equal(other, back.Targets[0].Path);
            Assert.NotEqual("", back.Targets[0].Confirmed);
            Assert.False(back.IsConfirmed(back.Targets[0]));
            Assert.Equal(RunOutcome.InvalidJob, Run(back).Outcome);
            Assert.Empty(Tree(other));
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

        // E16: alle betrachteten Ziele unbestätigt → InvalidJob; ein Teil → mindestens DoneWithErrors
        [Fact]
        public void NotConfirmed_AllInvalid_PartAtLeastDoneWithErrors()
        {
            static (BackupTarget, string) N(string name) => (new BackupTarget { Name = name }, "nicht bestätigt: " + name);

            RunResult r = MirrorJobRunner.Result([], "log.csv", [N("A"), N("B")]);
            Assert.Equal(RunOutcome.InvalidJob, r.Outcome);
            Assert.Equal(2, r.Errors);
            Assert.Contains("A: nicht bestätigt: A", r.Summary);
            Assert.Contains("B: nicht bestätigt: B", r.Summary);

            r = MirrorJobRunner.Result([R("A", BackupResult.Ok)], "log.csv", [N("B")]);
            Assert.Equal(RunOutcome.DoneWithErrors, r.Outcome);
            Assert.Equal(1, r.Errors);
            Assert.Contains("B: nicht bestätigt: B", r.Summary);

            r = MirrorJobRunner.Result([R("A", BackupResult.Failed, "kaputt")], "log.csv", [N("B")]);
            Assert.Equal(RunOutcome.Failed, r.Outcome);
            Assert.False(r.InputUnreachable);
            Assert.Equal(2, r.Errors);

            Assert.Equal("B: nicht bestätigt: B", MirrorJobRunner.Notice([R("A", BackupResult.Ok)], [N("B")]));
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
