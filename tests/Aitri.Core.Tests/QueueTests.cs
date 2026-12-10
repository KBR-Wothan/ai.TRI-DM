using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Platform.Windows;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Auftrag für Warteschlangentests: führt eine beliebige Funktion aus.</summary>
    public sealed class TestJob(string title, Func<JobContext, Task> body) : Job
    {
        public override string Title => title;
        protected internal override Task RunAsync(JobContext ctx) => body(ctx);
    }

    public class QueueTests
    {
        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        static JobQueue NewQueue(IJobPrompt? prompt = null) => new(prompt ?? new ScriptedPrompt(), TimeSpan.FromMilliseconds(100));

        static async Task WaitFor(Func<bool> cond, string what)
        {
            var sw = Stopwatch.StartNew();
            while (!cond())
            {
                if (sw.Elapsed > Timeout) throw new TimeoutException("Gewartet auf: " + what);
                await Task.Delay(5, Ct);
            }
        }

        static ConflictInfo SomeConflict()
        {
            var e = new FileEntry { Name = "a.txt", Kind = EntryKind.File, Size = 1 };
            return new ConflictInfo("Q", "Z", e, e, false);
        }

        [Fact]
        public async Task Queue_RunsSequentially()
        {
            var q = NewQueue();
            int running = 0, maxRunning = 0;
            var order = new List<int>();
            var jobs = Enumerable.Range(1, 3).Select(n => new TestJob("J" + n, async ctx =>
            {
                int now = Interlocked.Increment(ref running);
                lock (order) { order.Add(n); maxRunning = Math.Max(maxRunning, now); }
                await Task.Delay(40, ctx.Token);
                Interlocked.Decrement(ref running);
            })).ToList();

            foreach (var j in jobs) q.Enqueue(j);
            Assert.Equal(jobs, q.Jobs);
            await Task.WhenAll(jobs.Select(j => j.Completion)).WaitAsync(Timeout, Ct);

            Assert.Equal(1, maxRunning);
            Assert.Equal(new[] { 1, 2, 3 }, order);
            Assert.All(jobs, j => Assert.Equal(JobState.Done, j.State));
            Assert.All(jobs, j => Assert.False(j.Parallel));
        }

        [Fact]
        public async Task StartNow_RunsInParallel()
        {
            var q = NewQueue();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var a = new TestJob("A", ctx => gate.Task.WaitAsync(ctx.Token));
            var waiting = new TestJob("C", _ => Task.CompletedTask);
            var b = new TestJob("B", _ => Task.CompletedTask);

            q.Enqueue(a);
            q.Enqueue(waiting);
            await WaitFor(() => a.State == JobState.Running, "A läuft");
            q.StartNow(b);
            await b.Completion.WaitAsync(Timeout, Ct);

            Assert.True(b.Parallel);
            Assert.Equal(JobState.Done, b.State);
            Assert.Equal(JobState.Running, a.State);
            Assert.Equal(JobState.Waiting, waiting.State);
            gate.SetResult();
            await waiting.Completion.WaitAsync(Timeout, Ct);
            Assert.Equal(JobState.Done, a.State);
        }

        [Fact]
        public async Task Prompt_BlocksOnlyItsJob_ParallelContinues()
        {
            var answer = new TaskCompletionSource<ConflictAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
            var prompt = new ScriptedPrompt { OnConflict = _ => answer.Task };
            var q = NewQueue(prompt);
            ConflictAnswer? got = null;
            var a = new TestJob("A", async ctx => got = await ctx.Prompt.AskConflictAsync(null!, SomeConflict()));
            var c = new TestJob("C", _ => Task.CompletedTask);
            var b = new TestJob("B", _ => Task.CompletedTask);

            q.Enqueue(a);
            q.Enqueue(c);
            await WaitFor(() => a.State == JobState.WaitingForAnswer, "A fragt");
            q.StartNow(b);
            await b.Completion.WaitAsync(Timeout, Ct);

            Assert.Equal(JobState.Done, b.State);
            Assert.Equal(JobState.WaitingForAnswer, a.State);
            Assert.Equal(JobState.Waiting, c.State);

            answer.SetResult(new ConflictAnswer(ConflictChoice.Skip, false));
            await c.Completion.WaitAsync(Timeout, Ct);
            Assert.Equal(JobState.Done, a.State);
            Assert.Equal(ConflictChoice.Skip, got!.Choice);
        }

        [Fact]
        public async Task Cancel_WhileWaitingForAnswer_EndsCancelled()
        {
            var prompt = new ScriptedPrompt { OnError = _ => new TaskCompletionSource<ErrorAnswer>().Task };   // antwortet nie
            var q = NewQueue(prompt);
            ErrorAnswer? got = null;
            var a = new TestJob("A", async ctx =>
            {
                got = await ctx.Prompt.AskErrorAsync(null!, new ErrorInfo("x", FsError.InUse, "m", []));
                ctx.Token.ThrowIfCancellationRequested();
            });

            q.Enqueue(a);
            await WaitFor(() => a.State == JobState.WaitingForAnswer, "A fragt");
            q.Cancel(a);
            await a.Completion.WaitAsync(Timeout, Ct);

            Assert.Equal(ErrorAnswer.Abort, got);
            Assert.Equal(JobState.Cancelled, a.State);
        }

        [Fact]
        public async Task Cancel_WaitingJob_NeverRuns_Dismiss_RemovesFinished()
        {
            var q = NewQueue();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool ran = false;
            var a = new TestJob("A", ctx => gate.Task.WaitAsync(ctx.Token));
            var b = new TestJob("B", _ => { ran = true; return Task.CompletedTask; });
            q.Enqueue(a);
            q.Enqueue(b);

            q.Cancel(b);
            Assert.Equal(JobState.Cancelled, b.State);
            q.Dismiss(a);                                  // läuft noch: bleibt
            Assert.Contains(a, q.Jobs);
            gate.SetResult();
            await a.Completion.WaitAsync(Timeout, Ct);
            await Task.Delay(50, Ct);

            Assert.False(ran);
            q.Dismiss(a);
            q.Dismiss(b);
            Assert.Empty(q.Jobs);
        }

        [Fact]
        public async Task Failure_And_Issues_DetermineEndState()
        {
            var q = NewQueue();
            var ok = new TestJob("ok", _ => Task.CompletedTask);
            var issueJob = new IssueJob();
            var fails = new TestJob("fails", _ => throw new InvalidOperationException("kaputt"));
            q.Enqueue(ok);
            q.Enqueue(issueJob);
            q.Enqueue(fails);
            await fails.Completion.WaitAsync(Timeout, Ct);

            Assert.Equal(JobState.Done, ok.State);
            Assert.Equal(JobState.DoneWithIssues, issueJob.State);
            Assert.Equal(JobState.Failed, fails.State);
            Assert.Contains(fails.Issues, i => i.Message == "kaputt");
        }

        sealed class IssueJob : Job
        {
            public override string Title => "issue";
            protected internal override Task RunAsync(JobContext ctx)
            {
                AddIssue(new JobIssue("p", "m"));
                return Task.CompletedTask;
            }
        }

        [Fact]
        public async Task PauseResume_All()
        {
            var q = NewQueue();
            bool stop = false;
            int ca = 0, cb = 0;
            Func<JobContext, Task> Loop(Func<int> inc) => async ctx =>
            {
                while (!Volatile.Read(ref stop))
                {
                    await ctx.WaitIfPausedAsync();
                    inc();
                    ctx.Report(p => p.FilesDone++);
                    await Task.Delay(2, ctx.Token);
                }
            };
            var a = new TestJob("A", Loop(() => Interlocked.Increment(ref ca)));
            var c = new TestJob("C", _ => Task.CompletedTask);
            var b = new TestJob("B", Loop(() => Interlocked.Increment(ref cb)));
            q.Enqueue(a);
            q.Enqueue(c);
            q.StartNow(b);
            await WaitFor(() => Volatile.Read(ref ca) > 3 && Volatile.Read(ref cb) > 3, "beide laufen");

            q.Pause(null);
            Assert.Equal(JobState.Paused, a.State);
            Assert.Equal(JobState.Paused, b.State);
            Assert.Equal(JobState.Paused, c.State);
            await Task.Delay(50, Ct);
            int pa = Volatile.Read(ref ca), pb = Volatile.Read(ref cb);
            await Task.Delay(250, Ct);
            Assert.Equal(pa, Volatile.Read(ref ca));
            Assert.Equal(pb, Volatile.Read(ref cb));

            q.Resume(null);
            Assert.Equal(JobState.Running, a.State);
            Assert.Equal(JobState.Running, b.State);
            Assert.Equal(JobState.Waiting, c.State);
            await WaitFor(() => Volatile.Read(ref ca) > pa + 3 && Volatile.Read(ref cb) > pb + 3, "beide laufen weiter");
            Volatile.Write(ref stop, true);
            await Task.WhenAll(a.Completion, b.Completion, c.Completion).WaitAsync(Timeout, Ct);
            Assert.All(new Job[] { a, b, c }, j => Assert.Equal(JobState.Done, j.State));
        }

        [Fact]
        public async Task Cancel_WhilePaused_EndsCancelled()
        {
            var q = NewQueue();
            var a = new TestJob("A", async ctx =>
            {
                while (true)
                {
                    await ctx.WaitIfPausedAsync();
                    await Task.Delay(2, ctx.Token);
                }
            });
            q.Enqueue(a);
            await WaitFor(() => a.State == JobState.Running, "A läuft");
            q.Pause(a);
            q.Cancel(null);
            await a.Completion.WaitAsync(Timeout, Ct);
            Assert.Equal(JobState.Cancelled, a.State);
        }

        [Fact]
        public async Task Cancel_JobJustChosenByPump_QueueKeepsRunning()
        {
            // Abbrechen genau zwischen „als Nächster gewählt“ und „gestartet“ (z. B. „alle abbrechen“, während ein Auftrag endet)
            var q = NewQueue();
            var b = new TestJob("B", _ => Task.CompletedTask);
            var c = new TestJob("C", _ => Task.CompletedTask);
            q.BeforeLaunch = j => { if (j == b) q.Cancel(null); };

            q.Enqueue(b);
            await b.Completion.WaitAsync(Timeout, Ct);
            q.Enqueue(c);
            await c.Completion.WaitAsync(Timeout, Ct);

            Assert.Equal(JobState.Cancelled, b.State);
            Assert.Equal(JobState.Done, c.State);
        }

        [Fact]
        public async Task Cancel_PausedJob_ReturnsAtOnce_CleanupOffCallerThread()
        {
            var q = NewQueue();
            int cleanupThread = 0;
            var a = new TestJob("A", async ctx =>
            {
                try
                {
                    while (true)
                    {
                        await ctx.WaitIfPausedAsync();
                        await Task.Delay(2, ctx.Token);
                    }
                }
                finally
                {
                    cleanupThread = Environment.CurrentManagedThreadId;
                    Thread.Sleep(300);              // langsames Aufräumen, z. B. Netzlaufwerk
                }
            });
            q.Enqueue(a);
            await WaitFor(() => a.State == JobState.Running, "A läuft");
            q.Pause(a);
            await Task.Delay(100, Ct);               // A wartet jetzt im Anhalten

            // Abbrechen von einem eigenen Thread wie dem der Oberfläche, der bis zum Ende des Auftrags lebt: ein Pool-Thread würde nach
            // dem Aufruf frei und könnte das Aufräumen danach regulär übernehmen – dann wäre der Vergleich der Thread-Nummern Zufall
            int me = 0;
            long ms = 0;
            using var cancelled = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var caller = new Thread(() =>
            {
                me = Environment.CurrentManagedThreadId;
                var sw = Stopwatch.StartNew();
                q.Cancel(a);
                ms = sw.ElapsedMilliseconds;
                cancelled.Set();
                release.Wait();
            });
            caller.IsBackground = true;          // hängt nie den Testlauf auf, falls eine Prüfung vorher scheitert
            caller.Start();
            cancelled.Wait(Ct);
            await a.Completion.WaitAsync(Timeout, Ct);
            release.Set();
            caller.Join();

            Assert.True(ms < 100, "Cancel dauerte " + ms + " ms");
            Assert.NotEqual(me, cleanupThread);
            Assert.Equal(JobState.Cancelled, a.State);
        }

        [Fact]
        public async Task Cancel_PromptingJob_ReturnsAtOnce()
        {
            var prompt = new ScriptedPrompt { OnError = _ => new TaskCompletionSource<ErrorAnswer>().Task };   // antwortet nie
            var q = NewQueue(prompt);
            var a = new TestJob("A", async ctx =>
            {
                try
                {
                    await ctx.Prompt.AskErrorAsync(null!, new ErrorInfo("x", FsError.InUse, "m", []));
                    ctx.Token.ThrowIfCancellationRequested();
                }
                finally { Thread.Sleep(300); }
            });
            q.Enqueue(a);
            await WaitFor(() => a.State == JobState.WaitingForAnswer, "A fragt");

            var sw = Stopwatch.StartNew();
            q.Cancel(a);
            long ms = sw.ElapsedMilliseconds;
            await a.Completion.WaitAsync(Timeout, Ct);

            Assert.True(ms < 100, "Cancel dauerte " + ms + " ms");
            Assert.Equal(JobState.Cancelled, a.State);
        }

        [Fact]
        public async Task Answer_JobContinuesOffTheAnsweringThread()
        {
            // eine Oberfläche beantwortet auf ihrem Thread, oft über eine TaskCompletionSource ohne RunContinuationsAsynchronously
            var answer = new TaskCompletionSource<ConflictAnswer>();
            var prompt = new ScriptedPrompt { OnConflict = _ => answer.Task };
            var q = NewQueue(prompt);
            var a = new TestJob("A", async ctx =>
            {
                await ctx.Prompt.AskConflictAsync(null!, SomeConflict());
                Thread.Sleep(300);                  // weiterarbeiten
            });
            q.Enqueue(a);
            await WaitFor(() => a.State == JobState.WaitingForAnswer, "A fragt");

            var sw = Stopwatch.StartNew();
            answer.SetResult(new ConflictAnswer(ConflictChoice.Skip, false));
            long ms = sw.ElapsedMilliseconds;
            await a.Completion.WaitAsync(Timeout, Ct);

            Assert.True(ms < 100, "Antworten dauerte " + ms + " ms");
            Assert.Equal(JobState.Done, a.State);
        }

        [Fact]
        public async Task Changed_StateChangesImmediately_ProgressThrottled()
        {
            var q = new JobQueue(new ScriptedPrompt(), TimeSpan.FromMilliseconds(200));
            var events = new List<(TimeSpan At, JobState State, int Files)>();
            var clock = Stopwatch.StartNew();
            q.Changed += j => { lock (events) events.Add((clock.Elapsed, j.State, j.Progress.FilesDone)); };
            var a = new TestJob("A", async ctx =>
            {
                for (int i = 0; i < 50; i++)
                {
                    ctx.Report(p => p.FilesDone++);
                    await Task.Delay(10, ctx.Token);
                }
            });
            q.Enqueue(a);
            await a.Completion.WaitAsync(Timeout, Ct);

            List<(TimeSpan At, JobState State, int Files)> ev;
            lock (events) ev = events.ToList();
            Assert.Equal(JobState.Waiting, ev[0].State);
            Assert.Equal(JobState.Running, ev[1].State);
            Assert.Equal(JobState.Done, ev[^1].State);
            Assert.Equal(50, ev[^1].Files);
            var progress = ev.Skip(2).Take(ev.Count - 3).ToList();
            Assert.InRange(progress.Count, 1, 8);           // 50 × ≥10 ms Arbeit, höchstens alle 200 ms gemeldet
            for (int i = 1; i < progress.Count; i++)
                Assert.True(progress[i].At - progress[i - 1].At >= TimeSpan.FromMilliseconds(190), "Abstand " + (progress[i].At - progress[i - 1].At));
        }
    }

    /// <summary>Allein laufende Tests (viele Dateien, zeitkritisch): nicht parallel zu anderen Testklassen.</summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class AloneCollection
    {
        public const string Name = "Allein";
    }

    [Collection(AloneCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class QueueLoadTests
    {
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        [Fact]
        public async Task Progress_100kSmallFiles_AtMost10EventsPerSecond()
        {
            // Anlegen dauert auf Rechnern mit Virenscanner rund 30 s (ein Ordner, Sperre je Ordner – mehr Threads helfen kaum)
            using var t = new TempTree("aitri-100k-");
            string src = t.Dir("quelle");
            byte[] one = [42];
            Parallel.For(0, 100_000, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount), CancellationToken = Ct },
                i => File.WriteAllBytes(Path.Combine(src, "f" + i.ToString("D6") + ".txt"), one));
            string ziel = t.P("ziel");

            var q = new JobQueue(new ScriptedPrompt(), TimeSpan.FromMilliseconds(100));
            var clock = Stopwatch.StartNew();
            var events = new List<(TimeSpan At, JobState State)>();
            q.Changed += j => { lock (events) events.Add((clock.Elapsed, j.State)); };
            var job = new CopyJob(new WindowsPlatform(), new CopyRequest([src], ziel, new CopyDefaults(), false, false));
            q.Enqueue(job);

            var wait = Stopwatch.StartNew();
            while (job.Progress.FilesDone == 0 && !job.IsFinished && wait.Elapsed < TimeSpan.FromSeconds(60)) await Task.Delay(5, Ct);
            Assert.Equal(100_000, job.Progress.FilesTotal);
            TimeSpan start = clock.Elapsed;
            await Task.Delay(1000, Ct);
            TimeSpan cancelAt = clock.Elapsed;
            q.Cancel(job);
            await job.Completion.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            TimeSpan endedAt = clock.Elapsed;

            Assert.Equal(JobState.Cancelled, job.State);
            Assert.True(endedAt - cancelAt < TimeSpan.FromMilliseconds(500), "Ende nach Abbruch: " + (endedAt - cancelAt).TotalMilliseconds + " ms");
            List<(TimeSpan At, JobState State)> ev;
            lock (events) ev = events.ToList();
            var inSecond = ev.Where(e => e.At >= start && e.At < cancelAt).ToList();
            Assert.All(inSecond, e => Assert.Equal(JobState.Running, e.State));
            Assert.InRange(inSecond.Count, 3, 11);           // höchstens 10 je Sekunde (+1 für die Fensterkanten)
            Assert.InRange(job.Progress.FilesDone, 1, 99_999);
            Assert.Empty(TempTree.PartFiles(ziel));
        }
    }
}
