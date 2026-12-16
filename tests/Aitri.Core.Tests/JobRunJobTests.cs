using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Testing;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Ein Lauf eines Jobs als Auftrag der Warteschlange (<see cref="JobRunJob"/>) mit Laufoptionen: Titel je Option, Fortschritt des Laufs im
    /// Auftrag. In der Sprach-Sammlung, weil Texte verglichen werden.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public sealed class JobRunJobTests : IDisposable
    {
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        readonly TempTree _t = new("aitri-runjob-");

        public JobRunJobTests() => L.Init("de");

        public void Dispose()
        {
            L.Init("de");
            _t.Dispose();
        }

        JobStore WithJob(string name)
        {
            var store = new JobStore(new SettingsPlace(_t.Dir("Einstellungen"), false, true, null));
            store.Save(new InboxJob { Name = name, InputDir = _t.Dir(name + "/Eingang"), ArchiveRoot = _t.Dir(name + "/Archiv") }, null);
            return store;
        }

        [Fact]
        public void RunJob_Title_PerOptions()
        {
            var host = new JobHost(WithJob("Belege"), [new FakeOptionsJobRunner()]);
            string Title(JobRunOptions? o) => new JobRunJob(host, "Belege", RunReason.Manual, o).Title;

            Assert.Equal("Belege: Lauf", new JobRunJob(host, "Belege", RunReason.Manual).Title);
            Assert.Equal("Belege: Lauf", Title(null));
            Assert.Equal("Belege: Lauf", Title(JobRunOptions.Default));
            Assert.Equal("Belege: Probelauf", Title(new JobRunOptions(DryRun: true)));
            Assert.Equal("Belege: Abgleichlauf", Title(new JobRunOptions(Full: true)));
            Assert.Equal("Belege: Lauf (t1)", Title(new JobRunOptions(TargetId: "t1")));
            Assert.Equal("Belege: Probelauf (t1)", Title(new JobRunOptions(DryRun: true, TargetId: "t1")));
            Assert.Equal("Belege: Abgleichlauf (t1)", Title(new JobRunOptions(Full: true, TargetId: "t1")));
        }

        /// <summary>Der Fortschritt des Laufs kommt im Auftrag an: Ziel x/y mit Name und Text, Bytes; wartet der Lauf auf einen anderen, steht das da.</summary>
        [Fact]
        public async Task RunJob_ProgressToQueue()
        {
            var runner = new FakeOptionsJobRunner { Hold = true };
            IProgress<JobRunProgress>? progress = null;
            runner.OnRun = (_, _, p) => progress = p;
            var host = new JobHost(WithJob("Belege"), [runner]);
            var queue = new JobQueue(new ScriptedPrompt(), TimeSpan.FromMilliseconds(100));
            var dry = new JobRunOptions(DryRun: true);
            var job = new JobRunJob(host, "Belege", RunReason.Manual, dry);

            queue.Enqueue(job);
            await runner.WaitForCallsAsync(1);
            Assert.NotNull(progress);

            progress!.Report(new JobRunProgress("", 0, 0, "", 0, 0, null, WaitingForOther: true));
            Assert.Equal("wartet auf anderen Lauf", job.Progress.CurrentFile);

            progress.Report(new JobRunProgress("NAS", 2, 3, "kopiert a.txt", 50, 200, null, false));
            JobProgress p = job.Progress;
            Assert.Equal("Ziel 2/3: NAS – kopiert a.txt", p.CurrentFile);
            Assert.Contains("Ziel 2/3", p.CurrentFile);
            Assert.Equal(50, p.BytesDone);
            Assert.Equal(200, p.BytesTotal);

            runner.Release();
            await job.Completion.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(dry, runner.Calls.Single().Options);
            Assert.Equal(TargetOutcome.Ok, job.Result!.Targets!.Single().Outcome);
        }
    }
}
