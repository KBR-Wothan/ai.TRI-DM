using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Xunit;

namespace ToxArchiv.Tests
{
    /// <summary>Verlauf je Ziel (verlauf.tsv) und Warteschlange der Sicherung.</summary>
    [Collection("BackupPaths")]
    public class QueueTests : IDisposable
    {
        const int Wait = 120000;   // großzügig; Tests warten auf Ereignisse, nicht auf Zeit
        readonly TestDir dir = new TestDir();
        readonly string data;

        public QueueTests()
        {
            data = Path.Combine(dir.Path, "daten");
            BackupPaths.DataDirOverride = data;
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
            BackupQueue.PollMs = 50;
        }

        public void Dispose()
        {
            BackupPaths.DataDirOverride = null;
            BackupPaths.RcloneOverride = null;
            BackupRunner.TestAfterCall = null;
            BackupQueue.PollMs = 1500;
            dir.Dispose();
        }

        BackupJob MakeJob(string name, int targets = 1)
        {
            string src = Path.Combine(dir.Path, "quelle-" + name, "Docs");
            dir.Make(Path.Combine("quelle-" + name, "Docs", "a.txt"), "hallo " + name);
            var j = new BackupJob { Name = name };
            j.AddSource(src);
            for (int i = 1; i <= targets; i++)
            {
                string z = Path.Combine(dir.Path, "ziel-" + name + i);
                Directory.CreateDirectory(z);
                j.Targets.Add(new BackupTarget { Name = "Z" + i, Path = z });
            }
            return j;
        }

        static RunReport Report(RunResult res, DateTime start)
        {
            return new RunReport { Result = res, Start = start, End = start.AddSeconds(5) };
        }

        // ---------- Verlauf ----------

        [Fact]
        public void History_AppendRead_LastRealSkipsDryRun()
        {
            Assert.Empty(RunHistory.Read("j1", "t1"));
            Assert.Null(RunHistory.LastReal("j1", "t1"));

            var t0 = new DateTime(2026, 3, 1, 10, 0, 0);
            var real = Report(RunResult.Warnings, t0);
            real.New = 3; real.Changed = 2; real.Versioned = 1; real.Deleted = 4; real.Skipped = 5; real.Corrected = 6;
            real.Warnings.Add("w1"); real.Warnings.Add("w2"); real.Errors.Add("e1");
            RunHistory.Append("j1", "t1", RunKind.Full, real, @"C:\daten\protokoll mit Leerzeichen.txt");
            RunHistory.Append("j1", "t1", RunKind.DryRun, Report(RunResult.Ok, t0.AddHours(1)), "p2.txt");
            RunHistory.Append("j1", "t1", RunKind.Regular, Report(RunResult.AlreadyRunning, t0.AddHours(2)), null);

            string file = Path.Combine(BackupPaths.TargetState("j1", "t1"), "verlauf.tsv");
            Assert.Equal("#CSAM-VERLAUF 1", File.ReadLines(file).First());

            var all = RunHistory.Read("j1", "t1");
            Assert.Equal(3, all.Count);
            var e = all[0];
            Assert.Equal(t0, e.Start);
            Assert.Equal(t0.AddSeconds(5), e.End);
            Assert.Equal(RunKind.Full, e.Kind);
            Assert.Equal(RunResult.Warnings, e.Result);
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
            RunHistory.Append("j2", "t2", RunKind.Regular, Report(RunResult.Ok, new DateTime(2026, 1, 1)), "x.txt");
            Assert.Single(RunHistory.Read("j2", "t2"));
        }

        // ---------- Warteschlange ----------

        /// <summary>Sammelt Ereignisse und wartet auf eine Anzahl abgeschlossener Einträge.</summary>
        sealed class Watch
        {
            public readonly List<KeyValuePair<QueueItem, RunReport>> Done = new List<KeyValuePair<QueueItem, RunReport>>();
            public readonly ManualResetEvent Waiting = new ManualResetEvent(false);
            readonly ManualResetEvent changed = new ManualResetEvent(false);
            readonly object gate = new object();
            readonly int expect;
            public int MaxRunning;
            readonly BackupQueue q;

            public Watch(BackupQueue q, int expect)
            {
                this.q = q; this.expect = expect;
                q.Changed += () =>
                {
                    var items = q.Items;
                    int running = items.Count(i => i.State == QueueState.Running);
                    lock (gate) MaxRunning = Math.Max(MaxRunning, running);
                    var c = q.Current;
                    if (c != null && c.State == QueueState.WaitingForOther) Waiting.Set();
                };
                q.Finished += (it, rep) =>
                {
                    lock (gate) { Done.Add(new KeyValuePair<QueueItem, RunReport>(it, rep)); if (Done.Count >= expect) changed.Set(); }
                };
            }

            public void WaitAll() { Assert.True(changed.WaitOne(Wait), "Warteschlange nicht fertig"); }
        }

        [Fact]
        public void Queue_TwoJobs_RunOneAfterAnother_NeverOverlap()
        {
            var a = MakeJob("A"); var b = MakeJob("B", 2);
            var q = new BackupQueue();
            var w = new Watch(q, 3);
            q.Enqueue(a, null, RunKind.Regular);
            q.Enqueue(b, null, RunKind.Regular);   // zwei Ziele -> zwei Einträge
            w.WaitAll();

            Assert.Equal(3, w.Done.Count);
            Assert.All(w.Done, d => Assert.Equal(RunResult.Ok, d.Value.Result));
            // Reihenfolge wie eingereiht: A/Z1, B/Z1, B/Z2
            Assert.Equal(new[] { "A", "B", "B" }, w.Done.Select(d => d.Value.JobName).ToArray());
            Assert.Equal(new[] { "Z1", "Z1", "Z2" }, w.Done.Select(d => d.Value.TargetName).ToArray());
            for (int i = 1; i < w.Done.Count; i++)
                Assert.True(w.Done[i].Value.Start >= w.Done[i - 1].Value.End, "Läufe überlappen");
            Assert.Equal(1, w.MaxRunning);
            Assert.False(RunLock.IsHeld());                // Sperre am Ende frei
            Assert.False(q.Busy);
            Assert.Empty(q.Items);
            Assert.Single(RunHistory.Read(a.Id, a.Targets[0].Id));
            Assert.Equal(RunKind.Regular, RunHistory.Read(a.Id, a.Targets[0].Id)[0].Kind);
            Assert.NotNull(w.Done[0].Value.JobId);
            Assert.True(File.Exists(RunHistory.Read(a.Id, a.Targets[0].Id)[0].LogPath));
        }

        [Fact]
        public void Queue_DuplicateEnqueue_Ignored()
        {
            var a = MakeJob("A");
            using (var held = RunLock.TryAcquire())       // hält alles an, damit Einträge stehen bleiben
            {
                var q = new BackupQueue();
                q.Enqueue(a, a.Targets[0], RunKind.Regular);
                q.Enqueue(a, a.Targets[0], RunKind.Regular);   // doppelt (läuft schon/wartet) -> ignoriert
                q.Enqueue(a, a.Targets[0], RunKind.DryRun);    // andere Art -> neu
                Assert.Equal(2, q.Items.Count);
                Assert.True(q.Busy);
                q.CancelCurrent();
                Assert.True(SpinWait.SpinUntil(() => q.Items.Count == 1, Wait));
                q.CancelCurrent();
                Assert.True(SpinWait.SpinUntil(() => !q.Busy, Wait));
            }
        }

        [Fact]
        public void Queue_RemoveWaiting_RemovesOnlyWaiting()
        {
            var a = MakeJob("A"); var b = MakeJob("B");
            using (var held = RunLock.TryAcquire())
            {
                var q = new BackupQueue();
                var w = new Watch(q, 1);
                q.Enqueue(a, null, RunKind.Regular);
                q.Enqueue(b, null, RunKind.Regular);
                Assert.True(w.Waiting.WaitOne(Wait));
                var cur = q.Current;
                var waiting = q.Items.Single(i => i.JobId == b.Id);
                Assert.False(q.Remove(cur));               // der laufende bzw. wartende-auf-Sperre Eintrag bleibt
                Assert.Equal(2, q.Items.Count);
                Assert.True(q.Remove(waiting));
                Assert.False(q.Remove(waiting));           // schon weg
                Assert.Single(q.Items);
                q.CancelCurrent();
                w.WaitAll();
                Assert.Equal(a.Id, w.Done.Single().Key.JobId);
                Assert.Equal(RunResult.Failed, w.Done[0].Value.Result);   // abgebrochen, nichts gelaufen
            }
            Assert.Empty(RunHistory.Read(b.Id, b.Targets[0].Id));
        }

        [Fact]
        public void Queue_CancelCurrent_ReportsCancelled_NextItemRuns()
        {
            var a = MakeJob("A"); var b = MakeJob("B");
            var q = new BackupQueue();
            var w = new Watch(q, 2);
            int calls = 0;
            BackupRunner.TestAfterCall = r =>
            {
                if (Interlocked.Increment(ref calls) == 1) q.CancelCurrent();   // mitten im ersten Lauf
                return r;
            };
            q.Enqueue(a, null, RunKind.Regular);
            q.Enqueue(b, null, RunKind.Regular);
            w.WaitAll();
            Assert.Equal(RunResult.Failed, w.Done[0].Value.Result);
            Assert.Contains(L.T("Abgebrochen."), w.Done[0].Value.Errors);
            Assert.Equal(RunResult.Ok, w.Done[1].Value.Result);
            Assert.Equal(b.Id, w.Done[1].Key.JobId);
            Assert.False(RunLock.IsHeld());
        }

        [Fact]
        public void Queue_WaitsWhileOtherProcessHoldsLock()
        {
            var a = MakeJob("A");
            var q = new BackupQueue();
            var w = new Watch(q, 1);
            var held = RunLock.TryAcquire();
            Assert.NotNull(held);
            try
            {
                q.Enqueue(a, a.Targets[0], RunKind.Regular);
                Assert.True(w.Waiting.WaitOne(Wait), "Zustand WaitingForOther nicht erreicht");
                Assert.Equal(QueueState.WaitingForOther, q.Current.State);
                Assert.True(q.Busy);
                Assert.Empty(w.Done);
            }
            finally { held.Dispose(); }
            w.WaitAll();
            Assert.Equal(RunResult.Ok, w.Done[0].Value.Result);
            Assert.True(File.Exists(Path.Combine(dir.Path, "ziel-A1", "aktuell", "Docs", "a.txt")));
        }

        [Fact]
        public void Queue_ExceptionInRun_ItemFailed_NextContinues()
        {
            var a = MakeJob("A"); var b = MakeJob("B");
            var q = new BackupQueue();
            var w = new Watch(q, 2);
            int calls = 0;
            BackupRunner.TestAfterCall = r =>
            {
                if (Interlocked.Increment(ref calls) == 1) throw new InvalidOperationException("kaputt-im-Test");
                return r;
            };
            q.Enqueue(a, null, RunKind.Regular);
            q.Enqueue(b, null, RunKind.Regular);
            w.WaitAll();
            Assert.Equal(RunResult.Failed, w.Done[0].Value.Result);
            Assert.Contains(w.Done[0].Value.Errors, e => e.Contains("kaputt-im-Test"));
            Assert.Equal(RunResult.Ok, w.Done[1].Value.Result);
            Assert.False(RunLock.IsHeld());
        }
    }
}
