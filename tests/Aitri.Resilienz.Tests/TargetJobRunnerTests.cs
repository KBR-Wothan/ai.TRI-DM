using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>
    /// Job „Spiegeln“ (U4 Daten verteilen) über den Sicherungskern: Lauf auf ein lokales Ziel, Laufsperre, Zustand und Protokoll im Job-Ordner,
    /// Zielprüfung gegen andere Spiegel-Jobs. Läufe nur unter Windows (rclone); die Ergebnisregeln (<see cref="TargetJobRunnerResultTests"/>)
    /// auch unter Linux.
    /// </summary>
    [Collection("BackupPaths")]
    public sealed class TargetJobRunnerTests : IDisposable
    {
        readonly TestDir dir = new TestDir();
        readonly string src, ziel, settings;
        readonly JobStore store;

        public TargetJobRunnerTests()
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
            TargetJobRunner.Register(store);
        }

        public void Dispose()
        {
            BackupRunner.TestAfterCall = null;
            BackupRunner.FreeBytes = BackupRunner.DefaultFreeBytes;
            TargetJobRunner.BeforeTarget = null;
            TargetJobRunner.WaitPoll = TimeSpan.FromSeconds(2);
            TargetJobRunner.AcquireUserLock = BackupRunLock.TryAcquire;
            BackupJobStore.OtherJobs = null;
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            dir.Dispose();
        }

        /// <summary>Ein Job mit einem lokalen Ziel „Ziel“; bestätigt, außer mit <paramref name="confirmed"/> = false.</summary>
        MirrorJob Job(string name, string target, bool confirmed = true)
        {
            var j = new MirrorJob { Name = name, Sources = [new JobSource { Path = src, Name = "Docs" }] };
            j.Targets.Add(new JobTarget { Name = "Ziel", Path = target });
            if (confirmed) ConfirmAll(j);
            store.Save(j, null);
            return j;
        }

        /// <summary>Bestätigt alle Ziele mit ihrem jetzigen Fingerabdruck (wie nach einem bestätigten Probelauf).</summary>
        static MirrorJob ConfirmAll(MirrorJob j)
        {
            foreach (JobTarget t in j.Targets) Assert.True(j.Confirm(t.Id, j.Fingerprint(t)));
            return j;
        }

        RunResult Run(MirrorJob j, CancellationToken ct = default) =>
            new TargetJobRunner(store, TargetJobRunner.MirrorKind).RunAsync(j, RunReason.Manual, ct).GetAwaiter().GetResult();

        RunResult Run(MirrorJob j, JobRunOptions o, RunReason reason = RunReason.Manual, IProgress<JobRunProgress> p = null, CancellationToken ct = default) =>
            new TargetJobRunner(store, TargetJobRunner.MirrorKind).RunAsync(j, reason, o, p, ct).GetAwaiter().GetResult();

        /// <summary>Fortschritt sofort auf dem Thread des Laufs (ohne Synchronisationskontext).</summary>
        sealed class ListProgress : IProgress<JobRunProgress>
        {
            readonly List<JobRunProgress> _items = new();
            public IReadOnlyList<JobRunProgress> Items { get { lock (_items) return _items.ToArray(); } }
            public void Report(JobRunProgress value) { lock (_items) _items.Add(value); }
        }

        [Fact]
        public void Full_RestoresDeletedAtTarget_NoMarkLeft()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = Job("Spiegel", ziel);
            Assert.Equal(RunOutcome.Done, Run(j).Outcome);
            Assert.False(TargetJobRunner.FullPending(j));
            // am Ziel von Hand gelöscht: der reguläre Lauf vertraut dem lokalen Stand, erst der Abgleichlauf (Option) stellt es wieder her
            File.Delete(Path.Combine(ziel, "Docs", "a.txt"));
            Assert.Equal(RunOutcome.Done, Run(j).Outcome);
            Assert.False(File.Exists(Path.Combine(ziel, "Docs", "a.txt")));
            RunResult r = Run(j, new JobRunOptions(Full: true));
            Assert.Equal(RunOutcome.Done, r.Outcome);
            Assert.Equal(TargetOutcome.Ok, Assert.Single(r.Targets).Outcome);
            Assert.Equal("eins", File.ReadAllText(Path.Combine(ziel, "Docs", "a.txt")));
            Assert.False(TargetJobRunner.FullPending(j));
            Assert.Contains(L.T("Abgleichlauf"), File.ReadAllText(r.LogPath));
        }

        // Verlaufsart laut Kern: gleicht er ohne Option ab (erster Lauf, liegende Marke – auch eine alte Anforderung aus 0.7.0/0.7.1), steht
        // der Lauf als Abgleichlauf im Verlauf
        [Fact]
        public void History_KindFromCore_FirstRunAndOldMarkAreFull()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = Job("Spiegel", ziel);
            string id = j.Targets[0].Id;
            Assert.Equal(RunOutcome.Done, Run(j).Outcome);   // erster Lauf: der Kern gleicht ab
            Assert.Equal(RunOutcome.Done, Run(j).Outcome);   // danach regulär
            string mark = Path.Combine(BackupPaths.DataDir, "stand", BackupId(j), id, "abgleich.txt");
            File.WriteAllText(mark, "angefordert");            // Anforderung, wie sie 0.7.0/0.7.1 schrieb
            Assert.True(TargetJobRunner.FullPending(j));
            Assert.Equal(RunOutcome.Done, Run(j).Outcome);
            Assert.Equal([RunKind.Full, RunKind.Regular, RunKind.Full], RunHistory.Read(BackupId(j), id).Select(e => e.Kind));
            Assert.False(TargetJobRunner.FullPending(j));
        }

        [Fact]
        public void DryRun_ChangesNothing_NoStatus()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = Job("Spiegel", ziel);
            RunResult r = Run(j, new JobRunOptions(DryRun: true, TargetId: "ziel"), RunReason.CommandLine);
            Assert.Equal(RunOutcome.Done, r.Outcome);
            TargetResult t = Assert.Single(r.Targets);
            Assert.Equal(j.Fingerprint(j.Targets[0]), t.Fingerprint);
            Assert.Contains(t.Plan, l => l.Contains("a.txt"));
            Assert.False(File.Exists(Path.Combine(ziel, "Docs", "a.txt")));
            Assert.Null(JobStatus.Load(store.DirOf("Spiegel")).LastRunUtc);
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
            // Review Focus 4: derselbe Job läuft in einem anderen Prozess (Laufsperre im Job-Ordner) → Busy, kein rclone-Aufruf, keine Ziele
            int calls = 0;
            BackupRunner.TestAfterCall = res => { Interlocked.Increment(ref calls); return res; };
            using (RunLock.TryAcquire(store.DirOf("Spiegel")))
            {
                RunResult r = Run(j);
                Assert.Equal(RunOutcome.Busy, r.Outcome);
                Assert.NotNull(r.Targets);
                Assert.Empty(r.Targets);
                r = Run(j, new JobRunOptions(DryRun: true));
                Assert.Equal(RunOutcome.Busy, r.Outcome);
            }
            Assert.Equal(0, calls);
            Assert.False(File.Exists(Path.Combine(ziel, "Docs", "a.txt")));
            Assert.Equal(0, TargetJobRunner.RunningHere);
        }

        [Fact]
        public void Run_DryRun_ChangesNothing_HistoryDryRun_StatusUnchanged()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            dir.Make("quelle/Docs/b.txt", "zwei");
            MirrorJob j = Job("Spiegel", ziel);
            Assert.Equal(RunOutcome.Done, Run(j).Outcome);
            string status = File.ReadAllText(Path.Combine(store.DirOf("Spiegel"), JobStatus.FileName));
            string[] before = Tree(ziel);

            File.Delete(Path.Combine(src, "a.txt"));
            dir.Make("quelle/Docs/c.txt", "drei");
            RunResult r = Run(j, new JobRunOptions(DryRun: true));
            Assert.Equal(RunOutcome.Done, r.Outcome);
            TargetResult t = Assert.Single(r.Targets);
            Assert.Equal(TargetOutcome.Ok, t.Outcome);
            Assert.Equal(["Docs/a.txt"], t.PlannedDeletes);
            Assert.Equal((1, 1), (t.New, t.Deleted));
            Assert.Equal(before, Tree(ziel));                       // nichts kopiert, nichts gelöscht
            Assert.True(File.Exists(Path.Combine(ziel, "Docs", "a.txt")));
            Assert.Equal(status, File.ReadAllText(Path.Combine(store.DirOf("Spiegel"), JobStatus.FileName)));   // E17
            Assert.True(File.Exists(r.LogPath));                    // CSV-Protokoll ja
            RunEntry last = RunHistory.Read(BackupId(j), j.Targets[0].Id).Last();
            Assert.Equal(RunKind.DryRun, last.Kind);
        }

        [Fact]
        public void Run_Full_HistoryFull()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = Job("Spiegel", ziel);
            Assert.Equal(RunOutcome.Done, Run(j).Outcome);
            RunResult r = Run(j, new JobRunOptions(Full: true));
            Assert.Equal(RunOutcome.Done, r.Outcome);
            Assert.Equal(TargetOutcome.Ok, Assert.Single(r.Targets).Outcome);
            var all = RunHistory.Read(BackupId(j), j.Targets[0].Id);
            Assert.Equal(RunKind.Full, all.Last().Kind);
            Assert.Equal("eins", File.ReadAllText(Path.Combine(ziel, "Docs", "a.txt")));
        }

        [Fact]
        public void Run_SingleTarget_ByIdAndByName_OthersUntouched()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = TwoTargets();
            string first = j.Targets[0].Path, second = j.Targets[1].Path;

            RunResult r = Run(j, new JobRunOptions(TargetId: j.Targets[1].Id.ToUpperInvariant()));
            Assert.Equal(RunOutcome.Done, r.Outcome);
            Assert.Equal([j.Targets[1].Id], r.Targets.Select(x => x.TargetId));
            Assert.True(File.Exists(Path.Combine(second, "Docs", "a.txt")));
            Assert.Empty(Tree(first));
            Assert.Empty(RunHistory.Read(BackupId(j), j.Targets[0].Id));

            r = Run(j, new JobRunOptions(TargetId: "erSTes"));
            Assert.Equal(RunOutcome.Done, r.Outcome);
            Assert.Equal(["Erstes"], r.Targets.Select(x => x.TargetName));
            Assert.True(File.Exists(Path.Combine(first, "Docs", "a.txt")));
            Assert.Single(RunHistory.Read(BackupId(j), j.Targets[1].Id));
        }

        [Fact]
        public void Run_UnknownTarget_Invalid()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = TwoTargets();
            RunResult r = Run(j, new JobRunOptions(TargetId: "Drittes"));
            Assert.Equal(RunOutcome.InvalidJob, r.Outcome);
            Assert.Equal("Ziel nicht gefunden: Drittes", r.Summary);
            Assert.NotNull(r.Targets);
            Assert.Empty(r.Targets);
            Assert.Empty(Tree(j.Targets[0].Path));
            Assert.False(Directory.Exists(Path.Combine(store.DirOf("Spiegel"), RunLog.FolderName)));

            // ungültige Optionen: ohne Lauf
            r = Run(j, new JobRunOptions(TargetId: "ab\u0001c"));
            Assert.Equal(RunOutcome.InvalidJob, r.Outcome);
            Assert.Empty(r.Targets);
        }

        // Probelauf des Abgleichlaufs (0.7.1): er zählt alles, was der Abgleich löschen würde – auch eine am Ziel von Hand hinzugefügte Datei,
        // die ein regulärer Probelauf nicht sieht – und ändert nichts
        [Fact]
        public void Run_DryFull_ShowsHandAddedTargetFileAsDeletion_ChangesNothing()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = Job("Spiegel", ziel);
            Assert.Equal(RunOutcome.Done, Run(j).Outcome);
            File.WriteAllText(Path.Combine(ziel, "Docs", "von-hand.txt"), "dazu");
            string status = File.ReadAllText(Path.Combine(store.DirOf("Spiegel"), JobStatus.FileName));
            string[] before = Tree(ziel);

            TargetResult regular = Assert.Single(Run(j, new JobRunOptions(DryRun: true)).Targets);
            Assert.DoesNotContain("Docs/von-hand.txt", regular.PlannedDeletes);

            RunResult r = Run(j, new JobRunOptions(DryRun: true, Full: true));
            Assert.Equal(RunOutcome.Done, r.Outcome);
            TargetResult t = Assert.Single(r.Targets);
            Assert.Contains("Docs/von-hand.txt", t.PlannedDeletes);
            Assert.Equal(1, t.Deleted);
            Assert.Equal(before, Tree(ziel));
            Assert.Equal("dazu", File.ReadAllText(Path.Combine(ziel, "Docs", "von-hand.txt")));
            Assert.Equal(status, File.ReadAllText(Path.Combine(store.DirOf("Spiegel"), JobStatus.FileName)));   // E17
            Assert.Equal(RunKind.DryRun, RunHistory.Read(BackupId(j), j.Targets[0].Id).Last().Kind);
            Assert.False(TargetJobRunner.FullPending(j));   // ein Probelauf hinterlässt keine Abgleich-Marke
            Assert.Contains(L.T("Abgleichlauf"), File.ReadAllText(r.LogPath));
        }

        [Fact]
        public void Run_ResultPerTarget_CountsAndLog()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            dir.Make("quelle/Docs/b.txt", "zwei");
            MirrorJob j = TwoTargets();
            RunResult r = Run(j);
            Assert.Equal(RunOutcome.Done, r.Outcome);
            Assert.Equal(2, r.Targets.Count);
            for (int i = 0; i < 2; i++)
            {
                TargetResult t = r.Targets[i];
                Assert.Equal((j.Targets[i].Id, j.Targets[i].Name, TargetOutcome.Ok), (t.TargetId, t.TargetName, t.Outcome));
                Assert.Equal((2, 0, 0), (t.New, t.Changed, t.Deleted));
                Assert.True(t.Bytes > 0);
                Assert.Contains("2 neu", t.Detail);
                Assert.NotNull(t.LogPath);
                Assert.True(File.Exists(t.LogPath));
                Assert.Null(t.PlannedDeletes);
            }
            Assert.NotEqual(r.Targets[0].LogPath, r.Targets[1].LogPath);

            File.Delete(Path.Combine(src, "a.txt"));
            File.WriteAllText(Path.Combine(src, "b.txt"), "zwei, geändert");
            r = Run(j);
            Assert.All(r.Targets!, t => Assert.Equal((0, 1, 1), (t.New, t.Changed, t.Deleted)));
        }

        // Review Focus 1: ein Ziel fällt mitten im Lauf weg – nur dieses Ziel „nicht erreichbar“, das andere läuft, Verlauf je Ziel
        [Fact]
        public void Run_TargetDropsMidRun_OtherTargetsRun_ResultPerTarget()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = TwoTargets();
            string first = j.Targets[0].Path;
            int hits = 0;
            BackupRunner.TestAfterCall = res =>
            {
                if (res.Args.Count < 3 || (res.Args[0] != "copy" && res.Args[0] != "sync") || !string.Join(" ", res.Args).Contains(first)) return res;
                Interlocked.Increment(ref hits);
                const string msg = "Failed to copy: dial tcp 192.0.2.1:445: connection refused";
                var f = new RcloneResult { ExitCode = 1, Args = res.Args };
                f.Errors.Add(msg);
                f.ErrorEntries.Add(new KeyValuePair<string, string>("", msg));
                return f;
            };
            RunResult r = Run(j);
            Assert.True(hits > 0);
            Assert.Equal(RunOutcome.DoneWithErrors, r.Outcome);
            Assert.Equal([TargetOutcome.Unreachable, TargetOutcome.Ok], r.Targets.Select(t => t.Outcome));
            Assert.True(File.Exists(Path.Combine(j.Targets[1].Path, "Docs", "a.txt")));
            Assert.Equal(BackupResult.TargetUnreachable, Assert.Single(RunHistory.Read(BackupId(j), j.Targets[0].Id)).Result);
            Assert.Equal(BackupResult.Ok, Assert.Single(RunHistory.Read(BackupId(j), j.Targets[1].Id)).Result);
        }

        [Fact]
        public void Run_Cancel_CurrentTargetCancelled_RestNotRun()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = TwoTargets();
            using var cts = new CancellationTokenSource();
            // nach dem ersten rclone-Aufruf (Prüfung des ersten Ziels) abbrechen
            BackupRunner.TestAfterCall = res => { cts.Cancel(); return res; };
            Assert.ThrowsAny<OperationCanceledException>(() => Run(j, JobRunOptions.Default, ct: cts.Token));
            RunEntry e = Assert.Single(RunHistory.Read(BackupId(j), j.Targets[0].Id));
            Assert.True(e.Cancelled);
            Assert.Empty(RunHistory.Read(BackupId(j), j.Targets[1].Id));
            Assert.Empty(Tree(j.Targets[1].Path));
            Assert.Equal(0, TargetJobRunner.RunningHere);
        }

        [Fact]
        public void Run_ReportsProgress_TargetIndexAndBytes()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = TwoTargets();
            var p = new ListProgress();
            RunResult r = Run(j, JobRunOptions.Default, p: p);
            Assert.Equal(RunOutcome.Done, r.Outcome);
            var items = p.Items;
            Assert.All(items, x => Assert.Equal(2, x.TargetCount));
            Assert.All(items, x => Assert.False(x.WaitingForOther));
            Assert.Equal([1, 2], items.Select(x => x.TargetIndex).Distinct());   // in Reihenfolge, nie zurück
            Assert.Equal(["Erstes", "Zweites"], items.Select(x => x.TargetName).Distinct());
            for (int i = 1; i <= 2; i++)
            {
                JobRunProgress last = items.Last(x => x.TargetIndex == i);
                Assert.Equal(r.Targets[i - 1].Bytes, last.BytesDone);
                Assert.Equal(last.BytesDone, last.BytesTotal);
                Assert.True(last.BytesDone > 0);
            }
        }

        // Review Focus 4: ein anderer Prozess hält die rclone-Sperre je Benutzer – nach Zeitplan Busy, von Hand warten (abbrechbar)
        [Fact]
        public void Run_OtherLockHeld_ManualWaits_ScheduledBusy()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = Job("Spiegel", ziel);
            TargetJobRunner.WaitPoll = TimeSpan.FromMilliseconds(50);
            var runner = new TargetJobRunner(store, TargetJobRunner.MirrorKind);
            IDisposable held = BackupRunLock.TryAcquire();
            Assert.NotNull(held);
            string statusFile = Path.Combine(store.DirOf("Spiegel"), JobStatus.FileName);
            JobStatus.Update(store.DirOf("Spiegel"), s => { s.LastRunUtc = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc); s.LastOutcome = "Done"; });
            string status = File.ReadAllText(statusFile);
            try
            {
                // I1: nach Zeitplan → Busy ohne Lauf: kein Verlauf, kein Protokoll, Zustand (letzter Lauf) unverändert – der Zeitplaner
                // versucht es bald erneut
                foreach (RunReason reason in new[] { RunReason.Schedule, RunReason.AppStart, RunReason.CommandLine })
                {
                    RunResult busy = Run(j, JobRunOptions.Default, reason);
                    Assert.Equal(RunOutcome.Busy, busy.Outcome);
                    Assert.NotNull(busy.Targets);
                    Assert.Empty(busy.Targets);
                }
                Assert.Empty(Tree(ziel));
                Assert.Equal(status, File.ReadAllText(statusFile));
                Assert.Empty(RunHistory.Read(BackupId(j), j.Targets[0].Id));
                Assert.False(Directory.Exists(Path.Combine(store.DirOf("Spiegel"), RunLog.FolderName)));

                // von Hand: wartet, Abbruch während des Wartens → abgebrochen ohne Änderung
                var p = new ListProgress();
                using (var cts = new CancellationTokenSource())
                {
                    var t = runner.RunAsync(j, RunReason.Manual, JobRunOptions.Default, p, cts.Token);
                    Assert.True(SpinWait.SpinUntil(() => p.Items.Any(x => x.WaitingForOther), 10000));
                    Assert.False(t.IsCompleted);
                    Assert.True(TargetJobRunner.RunningHere > 0);
                    Assert.True(BackupStatus.BackupRunning());
                    cts.Cancel();
                    Assert.ThrowsAny<OperationCanceledException>(() => t.GetAwaiter().GetResult());
                }
                Assert.Empty(Tree(ziel));
                Assert.Equal(status, File.ReadAllText(statusFile));
                Assert.Empty(RunHistory.Read(BackupId(j), j.Targets[0].Id));

                // von Hand: wartet und läuft nach der Freigabe
                p = new ListProgress();
                var run = runner.RunAsync(j, RunReason.Manual, JobRunOptions.Default, p, default);
                Assert.True(SpinWait.SpinUntil(() => p.Items.Any(x => x.WaitingForOther), 10000));
                Assert.False(run.IsCompleted);
                held.Dispose();
                held = null;
                RunResult r = run.GetAwaiter().GetResult();
                Assert.Equal(RunOutcome.Done, r.Outcome);
                Assert.Equal("eins", File.ReadAllText(Path.Combine(ziel, "Docs", "a.txt")));
                Assert.Contains(p.Items, x => !x.WaitingForOther && x.TargetIndex == 1);
            }
            finally { held?.Dispose(); }
            Assert.Equal(0, TargetJobRunner.RunningHere);
        }

        // Review Focus 5: von Hand bearbeitete Job-Datei – das Ziel liegt in der Quelle → Failed mit Grund, nichts kopiert oder gelöscht
        [Fact]
        public void Run_TargetInsideSource_HandEdited_FailedNothingDeleted()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            dir.Make("quelle/Docs/Spiegel/alt.txt", "liegt schon da");
            Job("Spiegel", ziel);
            string file = store.DirOf("Spiegel") + ".json";
            Assert.True(File.Exists(file), file);
            string inner = Path.Combine(src, "Spiegel");
            string text = File.ReadAllText(file);
            string from = System.Text.Json.JsonSerializer.Serialize(ziel), to = System.Text.Json.JsonSerializer.Serialize(inner);
            Assert.Contains(from, text);
            File.WriteAllText(file, text.Replace(from, to));
            var j = (MirrorJob)store.Get("Spiegel");
            Assert.Equal(inner, j.Targets[0].Path);
            Assert.False(j.IsConfirmed(j.Targets[0]));   // anderer Ort: wieder unbestätigt (0.7.1) – bestätigt, damit die Zielprüfung greift
            ConfirmAll(j);
            string[] before = Tree(src);

            RunResult r = Run(j);
            Assert.Equal(RunOutcome.Failed, r.Outcome);
            TargetResult t = Assert.Single(r.Targets);
            Assert.Equal(TargetOutcome.Failed, t.Outcome);
            BackupJob b = TargetJobRunner.ToBackupJob(j);
            string reason = JobCheck.RunConflict(b, b.Targets[0], null);
            Assert.NotNull(reason);
            Assert.Contains(reason, t.Detail);
            Assert.Equal(before, Tree(src));
        }

        // I2: die Sperrdatei lässt sich nicht öffnen (Zugriff verweigert, Datenordner nicht anlegbar) – das ist kein anderer Lauf: nicht warten,
        // sondern mit dem Fehler enden, nichts kopiert
        [Fact]
        public void Run_UserLockError_FailsWithoutWaiting()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = Job("Spiegel", ziel);
            TargetJobRunner.WaitPoll = TimeSpan.FromMilliseconds(50);
            TargetJobRunner.AcquireUserLock = () => throw new UnauthorizedAccessException("kein Zugriff im Test");
            foreach (RunReason reason in new[] { RunReason.Manual, RunReason.Schedule })
            {
                var p = new ListProgress();
                Task<RunResult> t = new TargetJobRunner(store, TargetJobRunner.MirrorKind).RunAsync(j, reason, JobRunOptions.Default, p, default);
                Assert.True(t.Wait(10000), "Lauf wartet statt zu enden");
                RunResult r = t.Result;
                Assert.Equal(RunOutcome.Failed, r.Outcome);
                Assert.Contains("kein Zugriff im Test", r.Summary);
                Assert.Empty(r.Targets);
                Assert.DoesNotContain(p.Items, x => x.WaitingForOther);
            }
            Assert.Empty(Tree(ziel));
            Assert.Empty(RunHistory.Read(BackupId(j), j.Targets[0].Id));
            Assert.Equal(0, TargetJobRunner.RunningHere);
        }

        // I3: ein einzelnes Ziel ist kein Termin des Jobs – der letzte Lauf bleibt, die Meldung der anderen Ziele bleibt stehen, nur der
        // Anteil des gelaufenen Ziels wird ersetzt
        [Fact]
        public void Run_SingleTarget_KeepsLastRunAndOtherTargetsNotice()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = TwoTargets();
            string jobDir = store.DirOf("Spiegel");
            var last = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
            string first = "Erstes: " + BackupLog.ResultText(BackupResult.TargetUnreachable);
            string second = "Zweites: " + BackupLog.ResultText(BackupResult.Warnings);
            JobStatus.Update(jobDir, s =>
            {
                s.LastRunUtc = last;
                s.LastOutcome = "DoneWithErrors";
                s.Notice = first + Environment.NewLine + second;
                s.Notified = true;
            });

            RunResult r = Run(j, new JobRunOptions(TargetId: "Erstes"));
            Assert.Equal(RunOutcome.Done, r.Outcome);
            JobStatus after = JobStatus.Load(jobDir);
            Assert.Equal(last, after.LastRunUtc);
            Assert.Equal(second, after.Notice);           // Erstes ist jetzt in Ordnung, die Warnung von Zweites bleibt
            Assert.True(after.Notified);                  // nichts Neues zu melden

            // ein neues Problem des gelaufenen Ziels kommt dazu und wird gemeldet, die Warnung von Zweites bleibt
            BackupRunner.TestAfterCall = res =>
            {
                if (res.Args.Count < 3 || (res.Args[0] != "copy" && res.Args[0] != "sync")) return res;
                const string msg = "Failed to copy: dial tcp 192.0.2.1:445: connection refused";
                var f = new RcloneResult { ExitCode = 1, Args = res.Args };
                f.Errors.Add(msg);
                f.ErrorEntries.Add(new KeyValuePair<string, string>("", msg));
                return f;
            };
            File.WriteAllText(Path.Combine(src, "a.txt"), "eins, geändert");
            r = Run(j, new JobRunOptions(TargetId: j.Targets[0].Id));
            Assert.Equal(TargetOutcome.Unreachable, Assert.Single(r.Targets).Outcome);
            after = JobStatus.Load(jobDir);
            Assert.Equal(last, after.LastRunUtc);
            Assert.Contains(second, after.Notice);
            Assert.Contains(first, after.Notice);
            Assert.False(after.Notified);
        }

        // Spec 4.9: „Sicherung läuft?“ = die rclone-Sperre je Benutzer ist gehalten oder in diesem Prozess läuft bzw. wartet ein Spiegel-Lauf
        [Fact]
        public void BackupRunning_LockOrRunHere()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = Job("Spiegel", ziel);
            TargetJobRunner.WaitPoll = TimeSpan.FromMilliseconds(50);
            Assert.Equal(0, TargetJobRunner.RunningHere);
            Assert.False(BackupStatus.BackupRunning());

            IDisposable held = BackupRunLock.TryAcquire();
            Assert.NotNull(held);
            Assert.True(BackupStatus.BackupRunning());

            // ein wartender Lauf hält in seiner ersten Fortschrittsmeldung an; dann wird die Sperre frei – er zählt trotzdem
            using var waiting = new ManualResetEventSlim();
            using var go = new ManualResetEventSlim();
            using var cts = new CancellationTokenSource();
            var p = new BlockingProgress(waiting, go);
            var t = new TargetJobRunner(store, TargetJobRunner.MirrorKind).RunAsync(j, RunReason.Manual, JobRunOptions.Default, p, cts.Token);
            try
            {
                Assert.True(waiting.Wait(10000));
                held.Dispose();
                held = null;
                Assert.False(BackupRunLock.IsHeld());
                Assert.Equal(1, TargetJobRunner.RunningHere);
                Assert.True(BackupStatus.BackupRunning());
                Assert.Throws<BackupRunningException>(() => BackupStatus.RequireNoBackup());
                cts.Cancel();
            }
            finally
            {
                go.Set();
                held?.Dispose();
            }
            Assert.ThrowsAny<OperationCanceledException>(() => t.GetAwaiter().GetResult());
            Assert.Equal(0, TargetJobRunner.RunningHere);
            Assert.False(BackupStatus.BackupRunning());
            Assert.Empty(Tree(ziel));
        }

        /// <summary>Hält den Lauf bei der ersten Meldung „wartet auf anderen Lauf“ an, bis <c>go</c> gesetzt ist.</summary>
        sealed class BlockingProgress(ManualResetEventSlim waiting, ManualResetEventSlim go) : IProgress<JobRunProgress>
        {
            public void Report(JobRunProgress value)
            {
                if (!value.WaitingForOther || waiting.IsSet) return;
                waiting.Set();
                go.Wait(30000);
            }
        }

        [Fact]
        public void ToOutcome_AllResults()
        {
            Assert.Equal(TargetOutcome.Ok, TargetJobRunner.ToOutcome(BackupResult.Ok, false));
            Assert.Equal(TargetOutcome.Warnings, TargetJobRunner.ToOutcome(BackupResult.Warnings, false));
            Assert.Equal(TargetOutcome.Failed, TargetJobRunner.ToOutcome(BackupResult.Failed, false));
            Assert.Equal(TargetOutcome.Unreachable, TargetJobRunner.ToOutcome(BackupResult.TargetUnreachable, false));
            Assert.Equal(TargetOutcome.AuthExpired, TargetJobRunner.ToOutcome(BackupResult.AuthExpired, false));
            Assert.Equal(TargetOutcome.AuthMissing, TargetJobRunner.ToOutcome(BackupResult.AuthMissing, false));
            Assert.Equal(TargetOutcome.QuotaFull, TargetJobRunner.ToOutcome(BackupResult.QuotaFull, false));
            Assert.Equal(TargetOutcome.Blocked, TargetJobRunner.ToOutcome(BackupResult.Blocked, false));
            Assert.Equal(TargetOutcome.AlreadyRunning, TargetJobRunner.ToOutcome(BackupResult.AlreadyRunning, false));
            Assert.Equal(TargetOutcome.Cancelled, TargetJobRunner.ToOutcome(BackupResult.Failed, true));
        }

        [Fact]
        public void Run_Invalid_WithoutTarget()
        {
            var j = new MirrorJob { Name = "Leer", Sources = [new JobSource { Path = src }] };
            RunResult r = Run(j);
            Assert.Equal(RunOutcome.InvalidJob, r.Outcome);
            Assert.Equal("Der Job braucht mindestens ein Ziel.", r.Summary);
            Assert.Equal(RunOutcome.InvalidJob, new TargetJobRunner(store, TargetJobRunner.MirrorKind).RunAsync(new InboxJob { Name = "x" }, RunReason.Manual, default).Result.Outcome);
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
        MirrorJob TwoTargets(string name = "Spiegel")
        {
            var j = new MirrorJob { Name = name, Sources = [new JobSource { Path = src, Name = "Docs" }] };
            j.Targets.Add(new JobTarget { Name = "Erstes", Path = Path.Combine(dir.Path, "erstes") });
            j.Targets.Add(new JobTarget { Name = "Zweites", Path = Path.Combine(dir.Path, "zweites") });
            foreach (JobTarget t in j.Targets) Directory.CreateDirectory(t.Path);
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
                    RunResult r = new TargetJobRunner(store, TargetJobRunner.MirrorKind).RunAsync(j, reason, default).GetAwaiter().GetResult();
                    Assert.Equal(RunOutcome.InvalidJob, r.Outcome);
                    Assert.Contains(why, r.Summary);
                    Assert.True(File.Exists(r.LogPath));
                    Assert.Contains(why, File.ReadAllText(r.LogPath));   // Zeile im CSV-Protokoll
                }
                foreach (JobRunOptions options in new[] { new JobRunOptions(Full: true), new JobRunOptions(TargetId: "ziel") })
                foreach (RunReason reason in new[] { RunReason.CommandLine, RunReason.Manual })
                {
                    RunResult r = Run(j, options, reason);
                    Assert.Equal(RunOutcome.InvalidJob, r.Outcome);
                    TargetResult t = Assert.Single(r.Targets);
                    Assert.Equal(TargetOutcome.NotConfirmed, t.Outcome);
                    Assert.Equal(j.Targets[0].Id, t.TargetId);
                    Assert.Null(t.LogPath);
                    Assert.Equal(why, t.Detail);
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
                RunResult r = Run(j, new JobRunOptions(DryRun: true), reason);
                Assert.Equal(RunOutcome.Done, r.Outcome);
                TargetResult t = Assert.Single(r.Targets);
                Assert.Equal(TargetOutcome.Ok, t.Outcome);
                Assert.Equal(1, t.New);
                Assert.Equal(j.Fingerprint(j.Targets[0]), t.Fingerprint);   // was der Probelauf las – bestätigt wird erst im Fenster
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
            RunResult r = Run(j, JobRunOptions.Default, RunReason.Schedule);
            Assert.Equal(RunOutcome.DoneWithErrors, r.Outcome);
            Assert.Equal([TargetOutcome.Ok, TargetOutcome.NotConfirmed], r.Targets.Select(x => x.Outcome));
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
            RunResult r = new TargetJobRunner(store, TargetJobRunner.MirrorKind).RunAsync(j, RunReason.Schedule, default).GetAwaiter().GetResult();
            Assert.Equal(RunOutcome.InvalidJob, r.Outcome);
            JobStatus s = JobStatus.Load(jobDir);
            Assert.Equal("Ziel: " + string.Format(NotConfirmedText, "Ziel"), s.Notice);
            Assert.False(s.Notified);
            Assert.NotNull(s.LastRunUtc);   // zählt als Termin: der Zeitplaner versucht es nicht gleich wieder

            JobStatus.MarkNotified(jobDir, s.Notice);
            r = new TargetJobRunner(store, TargetJobRunner.MirrorKind).RunAsync(j, RunReason.Schedule, default).GetAwaiter().GetResult();
            Assert.Equal(RunOutcome.InvalidJob, r.Outcome);
            JobStatus again = JobStatus.Load(jobDir);
            Assert.Equal(s.Notice, again.Notice);
            Assert.True(again.Notified);    // dieselbe Lage wird nicht erneut gemeldet
            Assert.Empty(Tree(ziel));
        }

        // ein einzelnes unbestätigtes Ziel: abgelehnt, kein Termin – nur seine Zeile kommt in die Meldung, die des anderen Ziels bleibt
        [Fact]
        public void Run_SingleTarget_Unconfirmed_OwnNoticeLineOnly()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = TwoTargets();
            j.Targets[1].Confirmed = "";
            store.Save(j, "Spiegel");
            string jobDir = store.DirOf("Spiegel");
            var last = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
            string first = "Erstes: " + BackupLog.ResultText(BackupResult.Warnings);
            JobStatus.Update(jobDir, s => { s.LastRunUtc = last; s.LastOutcome = "DoneWithErrors"; s.Notice = first; s.Notified = true; });

            RunResult r = Run(j, new JobRunOptions(TargetId: "zweites"));
            Assert.Equal(RunOutcome.InvalidJob, r.Outcome);
            Assert.Equal(TargetOutcome.NotConfirmed, Assert.Single(r.Targets).Outcome);
            Assert.Empty(Tree(j.Targets[1].Path));
            JobStatus s = JobStatus.Load(jobDir);
            Assert.Equal(last, s.LastRunUtc);
            Assert.Equal("DoneWithErrors", s.LastOutcome);
            Assert.Equal(first + Environment.NewLine + "Zweites: " + string.Format(NotConfirmedText, "Zweites"), s.Notice);
            Assert.False(s.Notified);
        }

        // läuft kein Ziel (alle unbestätigt), braucht der Lauf die Sperre je Benutzer nicht: auch nach Zeitplan kein Busy, kein Warten
        [Fact]
        public void Run_AllUnconfirmed_OtherLockHeld_RefusedWithoutWaiting()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = Job("Spiegel", ziel, confirmed: false);
            using IDisposable held = BackupRunLock.TryAcquire();
            Assert.NotNull(held);
            foreach (RunReason reason in new[] { RunReason.Schedule, RunReason.Manual })
            {
                Task<RunResult> t = new TargetJobRunner(store, TargetJobRunner.MirrorKind).RunAsync(j, reason, JobRunOptions.Default, null, default);
                Assert.True(t.Wait(10000), "Lauf wartet, obwohl kein Ziel läuft");
                Assert.Equal(RunOutcome.InvalidJob, t.Result.Outcome);
            }
            Assert.Equal("Ziel: " + string.Format(NotConfirmedText, "Ziel"), JobStatus.Load(store.DirOf("Spiegel")).Notice);
        }

        [Fact]
        public void Run_SourceChangedAfterConfirm_RefusedAgain()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            dir.Make("quelle/Mehr/b.txt", "zwei");
            MirrorJob j = Job("Spiegel", ziel);
            Assert.Equal(RunOutcome.Done, Run(j).Outcome);
            string[] before = Tree(ziel);

            j.Sources.Add(new JobSource { Path = Path.Combine(dir.Path, "quelle", "Mehr"), Name = "Mehr" });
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
                Sources = [new JobSource { Path = src }],
                Targets = [new JobTarget { Id = "abcd1234", Kind = JobTargetKind.OneDrive, Remote = "od", Path = "Spiegel" }],
                Excludes = ["*.tmp"],
                Hash = false,
            };
            BackupJob b = TargetJobRunner.ToBackupJob(j);
            Assert.Equal(j.Id.ToString("N"), b.Id);
            Assert.Equal("Docs", Assert.Single(b.Sources).Name);   // leerer Name: aus dem Ordnernamen
            BackupTarget t = Assert.Single(b.Targets);
            Assert.Equal(("abcd1234", TargetKind.OneDrive, "od", StoreMode.Mirror), (t.Id, t.Kind, t.Remote, t.Mode));
            Assert.Equal(["*.tmp"], b.Excludes);
            Assert.False(b.Hash);
        }

        // ---------- Job „sichern“: Zeitreise (Task 3) ----------

        const string NotSetUpText = "Das Ziel „{0}“ ist noch nicht eingerichtet oder nicht wiedererkannt (z. B. ein anderes Laufwerk mit demselben Buchstaben). Einmal von Hand im Fenster „Daten sichern“ mit „Jetzt ausführen“ starten.";
        const string FullText = "Am Ziel ist kein Platz mehr frei. Ältere Fassungen liegen in „versionen“ und lassen sich dort von Hand löschen.";

        /// <summary>Ein Job „sichern“ mit einem Zeitreise-Ziel „Ziel“ in <paramref name="target"/>, gespeichert.</summary>
        BackupJobDefinition Backup(string name, string target)
        {
            var j = new BackupJobDefinition { Name = name, Sources = [new JobSource { Path = src, Name = "Docs" }] };
            j.Targets.Add(new JobTarget { Name = "Ziel", Path = target });
            store.Save(j, null);
            return j;
        }

        RunResult RunBackup(TargetJob j, RunReason reason = RunReason.Manual, JobRunOptions o = null, CancellationToken ct = default) =>
            new TargetJobRunner(store, TargetJobRunner.BackupKind).RunAsync(j, reason, o ?? JobRunOptions.Default, null, ct).GetAwaiter().GetResult();

        static string Show(RunResult r) => r.Outcome + ": " + r.Summary;

        /// <summary>Alle Dateien unter <paramref name="root"/> mit Größe (relativ, sortiert) – „byte-gleich“ für Vorher/Nachher.</summary>
        static string[] Sized(string root) => Directory.Exists(root)
            ? [.. Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(root, p) + ":" + new FileInfo(p).Length + ":" + Convert.ToBase64String(File.ReadAllBytes(p)))
                .Order(StringComparer.Ordinal)]
            : [];

        // F1: ein Lauf ohne Fenster beansprucht nie einen Zielordner ohne job.txt dieses Jobs – erst ein Lauf von Hand richtet ihn ein; danach
        // läuft er auch ohne Fenster, und die alte Fassung geänderter und gelöschter Dateien liegt unter „versionen“
        [Fact]
        public void Backup_TimeTravel_NewTarget_UnattendedRefused_ManualClaims()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            dir.Make("quelle/Docs/b.txt", "zwei");
            BackupJobDefinition j = Backup("Sicherung", ziel);
            Assert.True(j.IsConfirmed(j.Targets[0]));   // im Modell immer bestätigt (U10)
            string why = string.Format(NotSetUpText, "Ziel");
            foreach (RunReason reason in Enum.GetValues<RunReason>().Where(r => r != RunReason.Manual))
            {
                RunResult r = RunBackup(j, reason);
                Assert.True(r.Outcome == RunOutcome.InvalidJob, reason + " → " + Show(r));
                TargetResult t = Assert.Single(r.Targets);
                Assert.Equal(TargetOutcome.NotConfirmed, t.Outcome);
                Assert.Equal(why, t.Detail);
                Assert.Contains(why, r.Summary);
                Assert.Empty(Tree(ziel));
            }
            Assert.Empty(RunHistory.Read(j.Id.ToString("N"), j.Targets[0].Id));
            Assert.Equal("Ziel: " + why, JobStatus.Load(store.DirOf("Sicherung")).Notice);

            // auch ein Probelauf ohne Fenster schreibt nichts (und darf laufen)
            Assert.Equal(RunOutcome.Done, RunBackup(j, RunReason.Schedule, new JobRunOptions(DryRun: true)).Outcome);
            Assert.Empty(Tree(ziel));

            RunResult manual = RunBackup(j);
            Assert.True(manual.Outcome == RunOutcome.Done, Show(manual));
            Assert.Equal("eins", File.ReadAllText(Path.Combine(ziel, "aktuell", "Docs", "a.txt")));
            Assert.True(File.Exists(Path.Combine(ziel, "_archivemanager", "job.txt")));

            dir.Make("quelle/Docs/a.txt", "eins, geändert");
            File.SetLastWriteTime(Path.Combine(src, "a.txt"), DateTime.Now.AddMinutes(1));
            File.Delete(Path.Combine(src, "b.txt"));
            RunResult scheduled = RunBackup(j, RunReason.Schedule);
            Assert.True(scheduled.Outcome == RunOutcome.Done, Show(scheduled));
            Assert.Equal("eins, geändert", File.ReadAllText(Path.Combine(ziel, "aktuell", "Docs", "a.txt")));
            Assert.False(File.Exists(Path.Combine(ziel, "aktuell", "Docs", "b.txt")));
            string[] versions = Directory.GetFiles(Path.Combine(ziel, "versionen"), "*", SearchOption.AllDirectories);
            Assert.Contains(versions, p => p.EndsWith(Path.Combine("Docs", "a.txt")) && File.ReadAllText(p) == "eins");
            Assert.Contains(versions, p => p.EndsWith(Path.Combine("Docs", "b.txt")) && File.ReadAllText(p) == "zwei");
            Assert.Equal("", JobStatus.Load(store.DirOf("Sicherung")).Notice);
        }

        // F1: die Wurzel eines fremden Laufwerks mit demselben Buchstaben (hier: ein Ordner mit fremden Dateien, ohne job.txt) – ohne Fenster
        // abgelehnt und unberührt
        [Fact]
        public void Backup_TimeTravel_ForeignDriveRoot_UnattendedRefused()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            dir.Make("ziel/Urlaub/bild.jpg", "fremd");
            dir.Make("ziel/notizen.txt", "fremd");
            BackupJobDefinition j = Backup("Sicherung", ziel);
            string[] before = Sized(ziel);
            foreach (RunReason reason in new[] { RunReason.Schedule, RunReason.DriveArrived, RunReason.CommandLine, RunReason.AppStart })
            {
                RunResult r = RunBackup(j, reason);
                Assert.Equal(TargetOutcome.NotConfirmed, Assert.Single(r.Targets).Outcome);
                Assert.Equal(before, Sized(ziel));
            }
            // ein Ziel, dessen job.txt zu einem anderen Job gehört: auch von Hand abgelehnt
            BackupJobDefinition other = Backup("Andere", Path.Combine(dir.Path, "anderes"));
            Directory.CreateDirectory(other.Targets[0].Path);
            Assert.Equal(RunOutcome.Done, RunBackup(other).Outcome);
            string marker = Path.Combine(other.Targets[0].Path, "_archivemanager", "job.txt");
            Directory.CreateDirectory(Path.Combine(ziel, "_archivemanager"));
            File.Copy(marker, Path.Combine(ziel, "_archivemanager", "job.txt"));
            before = Sized(ziel);
            foreach (RunReason reason in new[] { RunReason.Manual, RunReason.Schedule })
            {
                TargetResult t = Assert.Single(RunBackup(j, reason).Targets);
                Assert.Equal(TargetOutcome.Failed, t.Outcome);
                Assert.Contains("Andere", t.Detail);
                Assert.Equal(before, Sized(ziel));
            }
        }

        // Ein Ordner, der wie ein restic-Repository aussieht (config und keys), wird nie beansprucht – auch nicht von Hand
        [Fact]
        public void Backup_TimeTravel_ResticRepoFolder_Refused()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            dir.Make("ziel/config", "restic");
            dir.Make("ziel/keys/0123", "schlüssel");
            dir.Make("ziel/data/00/0011", "daten");
            BackupJobDefinition j = Backup("Sicherung", ziel);
            string[] before = Sized(ziel);
            foreach (RunReason reason in new[] { RunReason.Manual, RunReason.Schedule })
            {
                TargetResult t = Assert.Single(RunBackup(j, reason).Targets);
                Assert.Equal(TargetOutcome.Failed, t.Outcome);
                Assert.Contains("restic", t.Detail);
                Assert.Equal(before, Sized(ziel));
            }
        }

        [Fact]
        public void Backup_TimeTravel_WritesTargetLog()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            BackupJobDefinition j = Backup("Sicherung", ziel);
            RunResult r = RunBackup(j);
            Assert.True(r.Outcome == RunOutcome.Done, Show(r));
            string logs = Path.Combine(ziel, "_archivemanager", "protokolle");
            string log = Assert.Single(Directory.GetFiles(logs, "*.txt"));
            Assert.Contains("Sicherung", File.ReadAllText(log));
            // das ausführliche Protokoll liegt außerdem lokal (für Verlauf und Anzeige)
            Assert.True(File.Exists(Assert.Single(r.Targets).LogPath));
            Assert.StartsWith(BackupPaths.DataDir, Assert.Single(r.Targets).LogPath);
        }

        [Fact]
        public void Mirror_WritesNoTargetLog()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob j = Job("Spiegel", ziel);
            Assert.Equal(RunOutcome.Done, Run(j).Outcome);
            Assert.False(Directory.Exists(Path.Combine(ziel, "_archivemanager")));
            Assert.DoesNotContain(Tree(ziel), p => p.Contains("protokolle", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void Runner_WrongKind_InvalidJob()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            MirrorJob m = Job("Spiegel", ziel);
            BackupJobDefinition b = Backup("Sicherung", Path.Combine(dir.Path, "sicherung"));
            RunResult r = RunBackup(m);
            Assert.Equal(RunOutcome.InvalidJob, r.Outcome);
            Assert.Equal("„Spiegel“ ist kein Job zum Sichern.", r.Summary);
            r = new TargetJobRunner(store, TargetJobRunner.MirrorKind).RunAsync(b, RunReason.Manual, default).GetAwaiter().GetResult();
            Assert.Equal(RunOutcome.InvalidJob, r.Outcome);
            Assert.Equal("„Sicherung“ ist kein Job zum Spiegeln.", r.Summary);
            Assert.Empty(Tree(ziel));
            Assert.Equal("spiegeln", new TargetJobRunner(store, TargetJobRunner.MirrorKind).Kind);
            Assert.Equal("sichern", new TargetJobRunner(store, TargetJobRunner.BackupKind).Kind);
            Assert.Throws<ArgumentException>(() => new TargetJobRunner(store, "belege"));
            // Kennwörter (Task 5): nur die Fassung „sichern“ bekommt sie; die Uhr bleibt benannt übergebbar
            var secrets = new NoSecrets();
            Assert.Same(secrets, new TargetJobRunner(store, TargetJobRunner.BackupKind, secrets).Secrets);
            Assert.Null(new TargetJobRunner(store, TargetJobRunner.MirrorKind, utcNow: () => DateTime.UtcNow).Secrets);
        }

        sealed class NoSecrets : IJobSecrets
        {
            public JobSecret Read(Guid jobId) => new(SecretState.Missing, null);
            public void Write(Guid jobId, string password) => throw new NotSupportedException();
            public void Delete(Guid jobId) { }
        }

        // Register: die Ziele aller Jobs mit Zielen (beider Arten) zählen für die Zielprüfung
        [Fact]
        public void Register_SeesTargetsOfBothKinds()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            Job("Spiegel", ziel);
            BackupJobDefinition b = Backup("Sicherung", Path.Combine(ziel, "Unter"));
            Directory.CreateDirectory(b.Targets[0].Path);
            TargetResult t = Assert.Single(RunBackup(b).Targets);
            Assert.Equal(TargetOutcome.Failed, t.Outcome);
            Assert.Contains("Spiegel", t.Detail);
            Assert.Empty(Tree(b.Targets[0].Path));

            // umgekehrt: ein Spiegel im Ziel einer Sicherung
            BackupJobDefinition outer = Backup("Außen", Path.Combine(dir.Path, "aussen"));
            MirrorJob inner = Job("Innen", Path.Combine(outer.Targets[0].Path, "Spiegel"));
            Directory.CreateDirectory(inner.Targets[0].Path);
            Assert.Equal(TargetOutcome.Failed, Assert.Single(Run(inner).Targets).Outcome);
            Assert.Empty(Tree(inner.Targets[0].Path));
        }

        // F8: bis die verschlüsselte Ablage kommt, lehnt der Lauf ein (bestätigtes) verschlüsseltes Ziel ab – nie als Zeitreise, nichts Lesbares am Ziel
        [Fact]
        public void Backup_Encrypted_RefusedUntilSupported_NothingWritten()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            var j = new BackupJobDefinition { Name = "Geheim", Sources = [new JobSource { Path = src, Name = "Docs" }], SecretStamp = BackupJobDefinition.NewSecretStamp() };
            j.Targets.Add(new JobTarget { Name = "Ziel", Path = ziel, Store = TargetStore.Encrypted });
            Assert.True(j.Confirm(j.Targets[0].Id, j.Fingerprint(j.Targets[0])));
            store.Save(j, null);
            int calls = 0;
            BackupRunner.TestAfterCall = res => { Interlocked.Increment(ref calls); return res; };
            try
            {
                foreach (RunReason reason in new[] { RunReason.Manual, RunReason.Schedule })
                foreach (JobRunOptions o in new[] { JobRunOptions.Default, new JobRunOptions(DryRun: true) })
                {
                    TargetResult t = Assert.Single(RunBackup(j, reason, o).Targets);
                    Assert.Equal(TargetOutcome.Failed, t.Outcome);
                    Assert.Null(t.LogPath);
                }
            }
            finally { BackupRunner.TestAfterCall = null; }
            Assert.Equal(0, calls);
            Assert.Empty(Tree(ziel));
            Assert.Empty(RunHistory.Read(j.Id.ToString("N"), j.Targets[0].Id));
        }

        /// <summary>Ein Job „sichern“, einmal von Hand gelaufen (Ziel gebunden); dann eine große neue Datei in der Quelle.</summary>
        BackupJobDefinition BoundWithNewFile()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            BackupJobDefinition j = Backup("Sicherung", ziel);
            RunResult first = RunBackup(j);
            Assert.True(first.Outcome == RunOutcome.Done, Show(first));
            dir.Make("quelle/Docs/a.txt", "eins, geändert");
            File.SetLastWriteTime(Path.Combine(src, "a.txt"), DateTime.Now.AddMinutes(1));
            dir.Make("quelle/Docs/neu/gross.bin", new string('x', 5000));
            return j;
        }

        // Review 5 / F3: rclone meldet beim Kopieren „kein Platz“ (echter Weg: Fehlertext von rclone, nicht eine künstliche Ausnahme) –
        // „Ziel voll“ mit Hinweis auf versionen, die halbe Datei ist weg; der nächste Lauf setzt fort
        [Theory]
        [InlineData("There is not enough space on the disk.", false)]
        [InlineData("Auf dem Datenträger ist nicht genügend Speicherplatz vorhanden.", false)]
        [InlineData("write error 112", true)]   // unbekannter Text: sprachunabhängig über den freien Platz
        public void TimeTravel_DiskFull_QuotaFull_NextRunContinues(string message, bool viaFreeSpace)
        {
            BackupJobDefinition j = BoundWithNewFile();
            string partial = Path.Combine(ziel, "aktuell", "Docs", "neu", "gross.bin.5eab9d55.csam-partial");
            bool failed = false;
            BackupRunner.TestAfterCall = res =>
            {
                if (failed || res.Args.Count < 3 || res.Args[0] != "copy" || !res.Args[2].EndsWith(@"aktuell\Docs", StringComparison.OrdinalIgnoreCase)) return res;
                failed = true;
                // wie rclone mitten im Kopieren: die halbe Datei bleibt, die ganze fehlt
                File.Delete(Path.Combine(ziel, "aktuell", "Docs", "neu", "gross.bin"));
                File.WriteAllText(partial, "halb");
                var bad = new RcloneResult { ExitCode = 1, Args = res.Args };
                string msg = "Failed to copy: write \\\\?\\" + partial + ": " + message;
                bad.Errors.Add("neu/gross.bin: " + msg);
                bad.ErrorEntries.Add(new KeyValuePair<string, string>("neu/gross.bin", msg));
                bad.FailedRel.Add("neu/gross.bin");
                return bad;
            };
            if (viaFreeSpace) BackupRunner.FreeBytes = path => failed ? 0 : null;
            RunResult r;
            try { r = RunBackup(j, RunReason.Schedule); }
            finally
            {
                BackupRunner.TestAfterCall = null;
                BackupRunner.FreeBytes = BackupRunner.DefaultFreeBytes;
            }
            Assert.True(failed);
            TargetResult t = Assert.Single(r.Targets);
            Assert.True(t.Outcome == TargetOutcome.QuotaFull, Show(r));
            Assert.StartsWith(FullText, t.Detail.Split(" – ", 2)[1]);
            Assert.Contains("versionen", r.Summary);
            // der erste Satz steht nur einmal im Protokoll (nicht noch einmal vor der Meldung von rclone)
            string log = File.ReadAllText(t.LogPath);
            Assert.Equal(1, log.Split("Am Ziel ist kein Platz mehr frei.").Length - 1);
            Assert.Contains("rclone meldet", log);
            Assert.False(File.Exists(partial));
            Assert.Empty(Directory.GetFiles(ziel, "*.csam-partial", SearchOption.AllDirectories));

            RunResult next = RunBackup(j, RunReason.Schedule);
            Assert.True(next.Outcome == RunOutcome.Done, Show(next));
            Assert.Empty(Directory.GetFiles(ziel, "*.csam-partial", SearchOption.AllDirectories));
            Assert.Equal(Sized(src), Sized(Path.Combine(ziel, "aktuell", "Docs")));
        }

        // Testhaken FailAfter = "diskfull": die Windows-Ausnahme 0x80070070 beim Kopieren ergibt ebenso „Ziel voll“
        [Fact]
        public void TimeTravel_DiskFullException_QuotaFull()
        {
            BackupJobDefinition j = BoundWithNewFile();
            var job = TargetJobRunner.ToBackupJob(j);
            RunReport rep = BackupRunner.Run(job, job.Targets[0], new RunOptions { FailAfter = "diskfull" }, new Progress());
            Assert.Equal(BackupResult.QuotaFull, rep.Result);
            Assert.Equal(FullText, rep.Errors[0]);
            RunResult next = RunBackup(j);
            Assert.True(next.Outcome == RunOutcome.Done, Show(next));
            Assert.Equal(Sized(src), Sized(Path.Combine(ziel, "aktuell", "Docs")));
        }

        // Review 5: ist der freie Platz schon vorher zu klein, ändert der Lauf am Ziel nichts (F18: Ziel schon gebunden)
        [Fact]
        public void TimeTravel_FreeSpaceTooSmall_NothingChanged()
        {
            BackupJobDefinition j = BoundWithNewFile();
            string[] before = Sized(ziel);
            var asked = new List<string>();
            BackupRunner.FreeBytes = path => { lock (asked) asked.Add(path); return 1; };
            RunResult r;
            try { r = RunBackup(j); }
            finally { BackupRunner.FreeBytes = BackupRunner.DefaultFreeBytes; }
            TargetResult t = Assert.Single(r.Targets);
            Assert.True(t.Outcome == TargetOutcome.QuotaFull, Show(r));
            Assert.Contains("versionen", t.Detail);
            Assert.Equal(before, Sized(ziel));
            Assert.Contains(ziel, asked);

            // ein Abgleichlauf prüft ebenso vorher
            BackupRunner.FreeBytes = path => 1;
            try { r = RunBackup(j, RunReason.Manual, new JobRunOptions(Full: true)); }
            finally { BackupRunner.FreeBytes = BackupRunner.DefaultFreeBytes; }
            Assert.Equal(TargetOutcome.QuotaFull, Assert.Single(r.Targets).Outcome);
            Assert.Equal(before, Sized(ziel));

            // unbekannter freier Platz (null) hält nichts auf
            BackupRunner.FreeBytes = path => null;
            try { r = RunBackup(j); }
            finally { BackupRunner.FreeBytes = BackupRunner.DefaultFreeBytes; }
            Assert.True(r.Outcome == RunOutcome.Done, Show(r));
        }

        // Review 4 (Regressionstest, F17): das Ziel wird umbenannt, während der Lauf auf sein erstes Ziel wartet – der Lauf arbeitet auf seinem
        // Stand; der Verlauf steht unter der Id des Ziels, die Job-Datei behält den neuen Namen
        [Fact]
        public void Run_TargetRenamedDuringRun_HistoryById()
        {
            dir.Make("quelle/Docs/a.txt", "eins");
            BackupJobDefinition j = Backup("Sicherung", ziel);
            string id = j.Targets[0].Id;
            int hooked = 0;
            TargetJobRunner.BeforeTarget = (job, targetId) =>
            {
                if (Interlocked.Increment(ref hooked) != 1) return;
                var copy = (BackupJobDefinition)store.Get("Sicherung")!;
                copy.Targets[0].Name = "Neuer Name";
                store.Save(copy, "Sicherung");
            };
            RunResult r;
            try { r = RunBackup(j); }
            finally { TargetJobRunner.BeforeTarget = null; }
            Assert.Equal(1, hooked);
            Assert.True(r.Outcome == RunOutcome.Done, Show(r));
            Assert.Equal(id, Assert.Single(r.Targets).TargetId);
            Assert.Single(RunHistory.Read(j.Id.ToString("N"), id));
            var saved = (BackupJobDefinition)store.Get("Sicherung")!;
            Assert.Equal(("Neuer Name", id), (saved.Targets[0].Name, saved.Targets[0].Id));
        }

        [Fact]
        public void ToBackupJob_TimeTravel()
        {
            var j = new BackupJobDefinition { Name = "S", Sources = [new JobSource { Path = src, Name = "Docs" }] };
            j.Targets.Add(new JobTarget { Id = "abcd1234", Path = ziel });
            BackupTarget t = Assert.Single(TargetJobRunner.ToBackupJob(j).Targets);
            Assert.Equal(("abcd1234", StoreMode.TimeTravel), (t.Id, t.Mode));
        }

        [Fact]
        public void NotConfirmedText_PerKind()
        {
            MirrorJob m = Job("Spiegel", ziel, confirmed: false);
            Assert.Equal(string.Format(NotConfirmedText, "Ziel"), TargetJobRunner.NotConfirmedText(m, m.Targets[0]));
            var b = new BackupJobDefinition { Name = "S" };
            b.Targets.Add(new JobTarget { Name = "", Path = ziel });
            Assert.Equal(string.Format(NotSetUpText, ziel), TargetJobRunner.NotConfirmedText(b, b.Targets[0]));
            b.Targets[0].Store = TargetStore.Encrypted;
            Assert.Equal(string.Format("Das Notfallblatt für das Ziel „{0}“ ist noch nicht bestätigt. Im Fenster „Daten sichern“ das Notfallblatt erzeugen und bestätigen.", ziel),
                TargetJobRunner.NotConfirmedText(b, b.Targets[0]));
        }
    }

    /// <summary>Ergebnis eines Spiegel-Laufs über alle Ziele und die Meldung danach (ohne rclone).</summary>
    public sealed class TargetJobRunnerResultTests
    {
        public TargetJobRunnerResultTests() => L.Init("de");

        static (BackupTarget, RunReport) R(string name, BackupResult res, params string[] errors)
        {
            var r = new RunReport { Result = res, New = 2, Changed = 1, Deleted = 0 };
            r.Errors.AddRange(errors);
            return (new BackupTarget { Name = name }, r);
        }

        static RunResult Of(params (BackupTarget, RunReport)[] x) => TargetJobRunner.Result(x.ToList(), "log.csv");

        [Fact]
        public void AllOk_Done()
        {
            RunResult r = Of(R("A", BackupResult.Ok), R("B", BackupResult.Ok));
            Assert.Equal(RunOutcome.Done, r.Outcome);
            Assert.Equal(0, r.Errors);
            Assert.Equal("log.csv", r.LogPath);
            Assert.Contains("A: ", r.Summary);
            Assert.Contains("2 neu, 1 geändert, 0 gelöscht", r.Summary);
            Assert.Equal("", TargetJobRunner.Notice([R("A", BackupResult.Ok)]));
        }

        [Fact]
        public void Warnings_Or_Partial_DoneWithErrors()
        {
            Assert.Equal(RunOutcome.DoneWithErrors, Of(R("A", BackupResult.Warnings)).Outcome);
            RunResult r = Of(R("A", BackupResult.Ok), R("B", BackupResult.Failed, "kaputt"));
            Assert.Equal(RunOutcome.DoneWithErrors, r.Outcome);
            Assert.Equal(1, r.Errors);
            Assert.Contains("kaputt", r.Summary);
            string notice = TargetJobRunner.Notice([R("A", BackupResult.Ok), R("B", BackupResult.Failed, "kaputt")]);
            Assert.StartsWith("B: ", notice);
            Assert.DoesNotContain("A: ", notice);
            Assert.DoesNotContain("neu", notice);   // ohne Zahlen: dieselbe Lage nicht bei jedem Lauf neu melden
        }

        // E16: alle betrachteten Ziele unbestätigt → InvalidJob; ein Teil → mindestens DoneWithErrors
        [Fact]
        public void NotConfirmed_AllInvalid_PartAtLeastDoneWithErrors()
        {
            static (BackupTarget, string) N(string name) => (new BackupTarget { Name = name }, "nicht bestätigt: " + name);

            RunResult r = TargetJobRunner.Result([], "log.csv", [N("A"), N("B")]);
            Assert.Equal(RunOutcome.InvalidJob, r.Outcome);
            Assert.Equal(2, r.Errors);
            Assert.Contains("A: nicht bestätigt: A", r.Summary);
            Assert.Contains("B: nicht bestätigt: B", r.Summary);

            r = TargetJobRunner.Result([R("A", BackupResult.Ok)], "log.csv", [N("B")]);
            Assert.Equal(RunOutcome.DoneWithErrors, r.Outcome);
            Assert.Equal(1, r.Errors);
            Assert.Contains("B: nicht bestätigt: B", r.Summary);

            r = TargetJobRunner.Result([R("A", BackupResult.Failed, "kaputt")], "log.csv", [N("B")]);
            Assert.Equal(RunOutcome.Failed, r.Outcome);
            Assert.False(r.InputUnreachable);
            Assert.Equal(2, r.Errors);

            Assert.Equal("B: nicht bestätigt: B", TargetJobRunner.Notice([R("A", BackupResult.Ok)], [N("B")]));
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
    public sealed class TargetJobRunnerRequestTests : IDisposable
    {
        readonly TestDir dir = new TestDir();

        public TargetJobRunnerRequestTests() => BackupPaths.DataDirOverride = Path.Combine(dir.Path, "daten");

        public void Dispose()
        {
            BackupPaths.DataDirOverride = TestData.Default;
            dir.Dispose();
        }

        static MirrorJob Job() => new()
        {
            Name = "J",
            Targets = [new JobTarget { Id = "aaaa1111", Name = "Platte" }, new JobTarget { Id = "bbbb2222", Name = "NAS" }],
        };

        [Fact]
        public void FindTarget_ByIdThenName()
        {
            MirrorJob j = Job();
            Assert.Null(TargetJobRunner.FindTarget(j, null));
            Assert.Null(TargetJobRunner.FindTarget(j, " "));
            Assert.Equal("NAS", TargetJobRunner.FindTarget(j, " nas ")!.Name);
            Assert.Equal("Platte", TargetJobRunner.FindTarget(j, "AAAA1111")!.Name);
            Assert.Null(TargetJobRunner.FindTarget(j, "fehlt"));
            // die Kennung geht vor: heißt ein Ziel wie die Kennung eines anderen, gilt die Kennung
            j.Targets[1].Name = "aaaa1111";
            Assert.Equal("Platte", TargetJobRunner.FindTarget(j, "aaaa1111")!.Name);
        }

        // ein abgebrochener Abgleichlauf hinterlässt die Marke des Kerns: der nächste Lauf gleicht ab, das Fenster zeigt es
        [Fact]
        public void FullPending_MarkOfAbortedFull()
        {
            MirrorJob j = Job();
            Assert.False(TargetJobRunner.FullPending(j));
            string state = Path.Combine(BackupPaths.DataDir, "stand", j.Id.ToString("N"), j.Targets[1].Id);
            Directory.CreateDirectory(state);
            File.WriteAllText(Path.Combine(state, "abgleich.txt"), "x");
            Assert.True(TargetJobRunner.FullPending(j));
        }

        [Fact]
        public void OutcomeText_And_BackupResult()
        {
            L.Init("de");
            Assert.Equal(L.T("nicht bestätigt"), TargetJobRunner.OutcomeText(TargetOutcome.NotConfirmed));
            Assert.Equal(BackupLog.ResultText(BackupResult.QuotaFull), TargetJobRunner.OutcomeText(TargetOutcome.QuotaFull));
            foreach (BackupResult b in Enum.GetValues<BackupResult>())
                Assert.Equal(b, TargetJobRunner.ToBackupResult(TargetJobRunner.ToOutcome(b, false)));
            Assert.Equal(BackupResult.Failed, TargetJobRunner.ToBackupResult(TargetOutcome.Cancelled));
        }
    }
}
