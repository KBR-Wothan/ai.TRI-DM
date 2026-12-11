using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Testing;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Läufe in einem Prozess (<see cref="JobHost"/>): nacheinander, derselbe Job nur einmal (wer ihn anfragt, während er läuft oder wartet,
    /// bekommt dasselbe Ergebnis), und über Prozesse geschützt durch die Laufsperre – ein zweiter Prozess bekommt „läuft schon“.
    /// </summary>
    public class JobHostTests : IDisposable
    {
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        readonly TempTree _t = new("aitri-host-");

        public void Dispose() => _t.Dispose();

        string SettingsDir => _t.Dir("Einstellungen");

        JobStore Store() => new(new SettingsPlace(SettingsDir, false, true, null));

        /// <summary>Speichert Jobs des Belegeingangs (Eingang und Archiv im Temp-Ordner) und liefert den Ort.</summary>
        JobStore WithJobs(params string[] names)
        {
            JobStore store = Store();
            foreach (string n in names)
                store.Save(new InboxJob { Name = n, InputDir = _t.Dir(n + "/Eingang"), ArchiveRoot = _t.Dir(n + "/Archiv") }, null);
            return store;
        }

        [Fact]
        public async Task Host_SameJobTwice_OneRun_BothResults()
        {
            var runner = new FakeJobRunner { Hold = true };
            var host = new JobHost(WithJobs("Belege", "Andere"), [runner]);

            // läuft schon: die zweite Anfrage (andere Schreibweise) bekommt dasselbe Ergebnis, kein zweiter Lauf
            Task<RunResult> first = host.RunAsync("Belege", RunReason.Manual, Ct);
            await runner.WaitForCallsAsync(1);
            Assert.True(host.IsBusy("Belege"));
            Assert.True(host.IsBusy("BELEGE"));
            Task<RunResult> second = host.RunAsync("belege", RunReason.Schedule, Ct);

            // wartet noch: zwei Anfragen, ein Lauf
            Task<RunResult> third = host.RunAsync("Andere", RunReason.Manual, Ct);
            Task<RunResult> fourth = host.RunAsync("Andere", RunReason.CommandLine, Ct);
            Assert.True(host.IsBusy("Andere"));
            Assert.Single(runner.Calls);

            runner.Release(2);
            RunResult a = await first, b = await second, c = await third, d = await fourth;
            Assert.Same(a, b);
            Assert.Same(c, d);
            Assert.Equal(new[] { ("Belege", RunReason.Manual), ("Andere", RunReason.Manual) }, runner.Calls);
            Assert.False(host.IsBusy("Belege"));
            Assert.False(host.IsBusy("Andere"));

            // danach ist ein neuer Lauf wieder ein eigener
            runner.Release();
            RunResult again = await host.RunAsync("Belege", RunReason.Manual, Ct);
            Assert.NotSame(a, again);
            Assert.Equal(3, runner.Calls.Count);
        }

        [Fact]
        public async Task Host_JobsSequential()
        {
            var runner = new FakeJobRunner { Hold = true };
            var host = new JobHost(WithJobs("A", "B", "C"), [runner]);
            var events = new List<string>();
            host.Started += n => { lock (events) events.Add("start " + n); };
            host.Finished += (n, r) => { lock (events) events.Add("ende " + n + " " + r.Outcome); };

            Task<RunResult> a = host.RunAsync("A", RunReason.Manual, Ct);
            Task<RunResult> b = host.RunAsync("B", RunReason.Manual, Ct);
            Task<RunResult> c = host.RunAsync("C", RunReason.Schedule, Ct);
            await runner.WaitForCallsAsync(1);
            await Task.Delay(50, Ct);
            Assert.Single(runner.Calls);   // B und C warten
            Assert.True(host.IsBusy("B") && host.IsBusy("C"));

            runner.Release();
            await a;
            await runner.WaitForCallsAsync(2);
            runner.Release(2);
            await Task.WhenAll(b, c);

            Assert.Equal(1, runner.MaxParallel);
            Assert.Equal(new[] { "A", "B", "C" }, runner.Calls.Select(x => x.Job));
            Assert.Equal(RunReason.Schedule, runner.Calls[2].Reason);
            await FakeJobRunner.Until(() => { lock (events) return events.Count == 6; });
            lock (events)
                Assert.Equal(new[] { "start A", "ende A Done", "start B", "ende B Done", "start C", "ende C Done" }, events);
        }

        /// <summary>Was der Host selbst beantwortet: Job fehlt (ungültig), keine Ausführung für die Art, Ausführung wirft (Failed, Host läuft weiter).</summary>
        [Fact]
        public async Task Host_MissingJobOrRunnerThrows_ResultNoCrash()
        {
            var runner = new FakeJobRunner();
            var host = new JobHost(WithJobs("Belege"), [runner]);

            RunResult missing = await host.RunAsync("Gibt es nicht", RunReason.CommandLine, Ct);
            Assert.Equal(RunOutcome.InvalidJob, missing.Outcome);
            Assert.Contains("Gibt es nicht", missing.Summary);
            Assert.Null(missing.LogPath);

            RunResult none = await new JobHost(Store(), []).RunAsync("Belege", RunReason.Manual, Ct);
            Assert.Equal(RunOutcome.InvalidJob, none.Outcome);

            runner.Result = (_, _) => throw new InvalidOperationException("kaputt");
            RunResult failed = await host.RunAsync("Belege", RunReason.Manual, Ct);
            Assert.Equal(RunOutcome.Failed, failed.Outcome);
            runner.Result = null;
            Assert.Equal(RunOutcome.Done, (await host.RunAsync("Belege", RunReason.Manual, Ct)).Outcome);
            Assert.DoesNotContain(runner.Calls, c => c.Job == "Gibt es nicht");
        }

        /// <summary>Wer nicht mehr wartet, bricht nur sein Warten ab; der Lauf endet erst, wenn niemand mehr auf ihn wartet.</summary>
        [Fact]
        public async Task Host_CancelOneWaiter_RunContinuesForOther()
        {
            var runner = new FakeJobRunner { Hold = true };
            var host = new JobHost(WithJobs("Belege"), [runner]);
            using var cts = new CancellationTokenSource();
            Task<RunResult> leaving = host.RunAsync("Belege", RunReason.Manual, cts.Token);
            Task<RunResult> staying = host.RunAsync("Belege", RunReason.Manual, Ct);
            await runner.WaitForCallsAsync(1);
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leaving);
            runner.Release();
            Assert.Equal(RunOutcome.Done, (await staying).Outcome);

            // der letzte Wartende geht: der Lauf wird abgebrochen, der Host bleibt benutzbar
            using var only = new CancellationTokenSource();
            Task<RunResult> alone = host.RunAsync("Belege", RunReason.Manual, only.Token);
            await runner.WaitForCallsAsync(2);
            only.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => alone);
            await FakeJobRunner.Until(() => !host.IsBusy("Belege"));
            runner.Hold = false;
            Assert.Equal(RunOutcome.Done, (await host.RunAsync("Belege", RunReason.Manual, Ct)).Outcome);
        }

        /// <summary>In der Warteschlange: „{Job}: Lauf“, Ergebnis am Auftrag; was nicht ganz gelang, steht in den Problemen.</summary>
        [Fact]
        public async Task RunJob_InQueue_TitleResultIssues()
        {
            var runner = new FakeJobRunner();
            var host = new JobHost(WithJobs("Belege"), [runner]);
            var queue = new JobQueue(new ScriptedPrompt(), TimeSpan.FromMilliseconds(100));

            var ok = new JobRunJob(host, "Belege", RunReason.Manual);
            Assert.Contains("Belege", ok.Title);
            queue.Enqueue(ok);
            await ok.Completion.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Equal(JobState.Done, ok.State);
            Assert.Equal(RunOutcome.Done, ok.Result!.Outcome);

            runner.Result = (j, _) => new RunResult(RunOutcome.KiSkipped, 1, 0, 0, 0, 1, 0, 0, null, "Zustimmung fehlt", null);
            var skipped = new JobRunJob(host, "Belege", RunReason.Manual);
            queue.Enqueue(skipped);
            await skipped.Completion.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Equal(JobState.DoneWithIssues, skipped.State);
            Assert.Contains(skipped.Issues, i => i.Message.Contains("Zustimmung fehlt"));

            var missing = new JobRunJob(host, "Gibt es nicht", RunReason.Manual);
            queue.Enqueue(missing);
            await missing.Completion.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Equal(JobState.Failed, missing.State);
            Assert.Equal(RunOutcome.InvalidJob, missing.Result!.Outcome);
            Assert.NotEmpty(missing.Issues);
        }

        /// <summary>
        /// Zwei Prozesse (je ein Host mit eigenem Lauf des Belegeingangs) auf demselben Einstellungsort: läuft der Job im einen, bekommt der andere
        /// „läuft schon“ (Laufsperre run.lock), ohne Protokoll; danach darf er wieder. Der erste Lauf wird festgehalten, während er auf einen eben
        /// geschriebenen Scan wartet (die Uhr hält ihn an).
        /// </summary>
        [Fact]
        [SupportedOSPlatform("windows")]
        public async Task TwoHosts_SameJob_OneRunsOtherBusy()
        {
            WithJobs("Belege");
            var clock = new FakeClock(DateTime.UtcNow);
            _t.File("Belege/Eingang/scan.pdf", "%PDF-1.4 Test", clock.UtcNow);   // eben geschrieben: der Lauf wartet, bis er 10 s alt ist
            using var hold = new ManualResetEventSlim(false);
            var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            clock.OnDelay = _ =>
            {
                waiting.TrySetResult();
                hold.Wait(TimeSpan.FromSeconds(30));
            };
            JobHost Process()
            {
                JobStore store = Store();
                var runner = new InboxRunner(TestPlatform.Windows(), new FakePdfTools(), new NoReader(), null, new KiSettings(),
                    new UndoJournal(SettingsDir), store, clock);
                return new JobHost(store, [runner]);
            }
            JobHost tray = Process(), window = Process();

            Task<RunResult> running = tray.RunAsync("Belege", RunReason.Schedule, Ct);
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            RunResult other = await window.RunAsync("Belege", RunReason.Manual, Ct);
            Assert.Equal(RunOutcome.Busy, other.Outcome);
            Assert.Null(other.LogPath);
            Assert.True(tray.IsBusy("Belege"));
            Assert.False(window.IsBusy("Belege"));

            hold.Set();
            RunResult first = await running;
            Assert.NotEqual(RunOutcome.Busy, first.Outcome);
            Assert.True(File.Exists(first.LogPath));
            Assert.Single(Directory.GetFiles(Path.Combine(SettingsDir, "Jobs", "Belege", "Protokolle")));   // der abgewiesene schrieb keins

            RunResult again = await window.RunAsync("Belege", RunReason.Manual, Ct);
            Assert.NotEqual(RunOutcome.Busy, again.Outcome);
        }

        sealed class NoReader : IDocumentReader
        {
            public Task<DocumentContent> ReadAsync(string path, int maxPages, int maxChars, bool imagesIfNoText, CancellationToken ct)
                => Task.FromResult(new DocumentContent("", [], 1, false));
        }
    }
}
