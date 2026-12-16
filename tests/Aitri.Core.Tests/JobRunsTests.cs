using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Testing;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Läufe mit Laufoptionen in diesem Prozess (<see cref="JobRuns"/>, E18): als Auftrag der Warteschlange über den Host, mit Ergebnis je Ziel,
    /// Fortschritt und Abbruch. In der Sprach-Sammlung, weil Texte verglichen werden.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public sealed class JobRunsTests : IDisposable
    {
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        readonly TempTree _t = new("aitri-jobruns-");

        public JobRunsTests() => L.Init("de");

        public void Dispose()
        {
            L.Init("de");
            _t.Dispose();
        }

        (AppServices S, FakeOptionsJobRunner Runner) Services()
        {
            var store = new JobStore(new SettingsPlace(_t.Dir("Einstellungen"), false, true, null));
            store.Save(new InboxJob { Name = "Belege", InputDir = _t.Dir("Eingang"), ArchiveRoot = _t.Dir("Archiv") }, null);
            var runner = new FakeOptionsJobRunner();
            var s = new AppServices
            {
                Visits = new VisitStore(),
                Favorites = new Favorites(),
                Keys = KeyMap.FromTemplate("commander"),
                Queue = new JobQueue(new ScriptedPrompt(), TimeSpan.Zero),
                Jobs = store,
                Host = new JobHost(store, [runner]),
            };
            return (s, runner);
        }

        [Fact]
        public async Task RunHere_OptionsTargetsAndProgress()
        {
            var (s, runner) = Services();
            runner.Hold = true;
            IProgress<JobRunProgress>? progress = null;
            runner.OnRun = (_, _, p) => progress = p;
            var texts = new List<string>();
            var dry = new JobRunOptions(DryRun: true, TargetId: "t1");

            Task<RunResult> run = JobRuns.RunHereAsync(s, "Belege", RunReason.Manual, dry, t => { lock (texts) texts.Add(t); }, Ct);
            await runner.WaitForCallsAsync(1);
            JobRunJob job = Assert.IsType<JobRunJob>(Assert.Single(s.Queue!.Jobs));
            Assert.Equal("Belege: Probelauf (t1)", job.Title);
            progress!.Report(new JobRunProgress("NAS", 1, 1, "prüft", 5, 10, null, false));
            await FakeJobRunner.Until(() => { lock (texts) return texts.Contains("Ziel 1/1: NAS – prüft"); });
            runner.Release();

            RunResult r = await run.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Equal(TargetOutcome.Ok, Assert.Single(r.Targets!).Outcome);
            Assert.Equal((RunReason.Manual, dry), (runner.Calls.Single().Reason, runner.Calls.Single().Options));
        }

        // Abbruch über das Token: der Auftrag und mit ihm der Lauf enden, der Aufrufer bekommt OperationCanceledException
        [Fact]
        public async Task RunHere_Cancel_CancelsJobAndRun()
        {
            var (s, runner) = Services();
            runner.Hold = true;
            using var cts = new CancellationTokenSource();
            Task<RunResult> run = JobRuns.RunHereAsync(s, "Belege", RunReason.Manual, new JobRunOptions(DryRun: true), null, cts.Token);
            await runner.WaitForCallsAsync(1);
            Assert.True(s.Host!.IsBusy("Belege"));
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(10), Ct));
            await FakeJobRunner.Until(() => !s.Host.IsBusy("Belege"));
            Assert.Equal(JobState.Cancelled, Assert.Single(s.Queue!.Jobs).State);
        }

        // „Abbrechen“ im Fenster bricht den Lauf am Host ab (JobHost.Cancel): der Auftrag endet als abgebrochen, nicht als gescheitert
        // mit einer Meldung von .NET
        [Fact]
        public async Task StartHere_HostCancel_JobCancelledNotFailed()
        {
            var (s, runner) = Services();
            runner.Hold = true;
            JobRuns.StartHere(s, "Belege", JobRunOptions.Default, (_, _) => { });
            await runner.WaitForCallsAsync(1);
            JobRunJob job = Assert.IsType<JobRunJob>(Assert.Single(s.Queue!.Jobs));

            Assert.True(s.Host!.Cancel("Belege"));
            await job.Completion.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Equal(JobState.Cancelled, job.State);
            Assert.Empty(job.Issues);
            Assert.Null(job.Result);
            await FakeJobRunner.Until(() => !s.Host.IsBusy("Belege"));
        }

        [Fact]
        public async Task RunHere_WithoutHost_Throws()
        {
            var s = new AppServices { Visits = new VisitStore(), Favorites = new Favorites(), Keys = KeyMap.FromTemplate("commander") };
            await Assert.ThrowsAsync<InvalidOperationException>(() => JobRuns.RunHereAsync(s, "x", RunReason.Manual, JobRunOptions.Default, null, Ct));
        }

        // von Hand: ein Auftrag mit den Optionen in der Warteschlange; läuft der Job schon, kein zweiter
        [Fact]
        public async Task StartHere_QueuedWithOptions_NoSecondWhileBusy()
        {
            var (s, runner) = Services();
            runner.Hold = true;
            var notes = new List<(string Text, bool Error)>();
            var full = new JobRunOptions(Full: true);

            JobRuns.StartHere(s, "Belege", full, (t, e) => notes.Add((t, e)));
            await runner.WaitForCallsAsync(1);
            Assert.Equal(full, runner.Calls.Single().Options);
            JobRunJob job = Assert.IsType<JobRunJob>(Assert.Single(s.Queue!.Jobs));
            Assert.Equal("Belege: Abgleichlauf", job.Title);
            Assert.Equal(("„Belege: Abgleichlauf“ gestartet.", false), notes.Single());

            JobRuns.StartHere(s, "belege", new JobRunOptions(DryRun: true), (t, e) => notes.Add((t, e)));
            Assert.Single(s.Queue.Jobs);
            Assert.Contains("läuft gerade", notes[1].Text);

            runner.Release();
            await job.Completion.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Single(runner.Calls);
        }
    }
}
