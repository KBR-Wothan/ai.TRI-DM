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

        /// <summary>Alles abbrechen (Infobereich endet): laufender und wartende Läufe enden, ihre Wartenden bekommen den Abbruch; danach geht es weiter.</summary>
        [Fact]
        public async Task Host_CancelAll_StopsRunningAndWaiting()
        {
            var runner = new FakeJobRunner { Hold = true };
            var host = new JobHost(WithJobs("A", "B"), [runner]);
            Task<RunResult> a = host.RunAsync("A", RunReason.Schedule, CancellationToken.None);
            Task<RunResult> b = host.RunAsync("B", RunReason.Schedule, CancellationToken.None);
            await runner.WaitForCallsAsync(1);

            host.CancelAll();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a.WaitAsync(TimeSpan.FromSeconds(10), Ct));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => b.WaitAsync(TimeSpan.FromSeconds(10), Ct));
            Assert.False(host.IsBusy("A") || host.IsBusy("B"));
            Assert.Single(runner.Calls);   // B hat nie begonnen
            runner.Hold = false;
            Assert.Equal(RunOutcome.Done, (await host.RunAsync("B", RunReason.Manual, Ct)).Outcome);
        }

        /// <summary>
        /// KI-Einstellungen je Lauf (Konzept 5.1: Änderungen gelten ab dem nächsten Lauf): vor jedem Lauf wird ki.json neu gelesen; eine Änderung
        /// während eines Laufs ändert ihn nicht. Eine kaputte ki.json wird nur einmal gesichert, nicht bei jedem Lauf.
        /// </summary>
        [Fact]
        public async Task Host_KiSettingsFreshPerRun_NotDuringRun()
        {
            JobStore jobs = WithJobs("Belege");
            var store = new SettingsStore(new SettingsPlace(SettingsDir, false, true, null));
            static KiSettings Ki(string model) => new()
            {
                Providers = { new KiProviderConfig { Id = "claude", Name = "Claude", Kind = KiProviderKind.Anthropic } },
                Routes = { [KiFeature.Inbox] = new KiRoute { ProviderId = "claude", Model = model } },
            };
            store.Save(KiSettings.FileName, Ki("modell-1"));
            KiSettings first = store.Load<KiSettings>(KiSettings.FileName).Clone();
            var ledger = new KiUsageLedger(SettingsDir);
            var ki = new KiService(first, new KiGate(first, store, ledger), ledger, _ => new FakeKiProvider(), new MemorySecretStore());
            var fake = new FakeJobRunner();
            var seen = new List<(string When, string Model)>();
            string Model() => ki.Settings.Routes[KiFeature.Inbox].Model;
            fake.OnStart = _ => { lock (seen) seen.Add(("Beginn", Model())); };
            fake.OnRun = _ => { lock (seen) seen.Add(("Ende", Model())); };
            var host = new JobHost(jobs, [new FreshKiSettingsRunner(fake, ki, store)]);

            await host.RunAsync("Belege", RunReason.Schedule, Ct);
            store.Save(KiSettings.FileName, Ki("modell-2"));   // im Fenster geändert
            await host.RunAsync("Belege", RunReason.Schedule, Ct);

            // Änderung während des Laufs: gilt erst beim nächsten
            fake.Hold = true;
            Task<RunResult> during = host.RunAsync("Belege", RunReason.Schedule, Ct);
            await fake.WaitForCallsAsync(3);
            store.Save(KiSettings.FileName, Ki("modell-3"));
            fake.Release();
            await during;
            fake.Hold = false;
            await host.RunAsync("Belege", RunReason.Schedule, Ct);

            lock (seen)
                Assert.Equal(new[]
                {
                    ("Beginn", "modell-1"), ("Ende", "modell-1"), ("Beginn", "modell-2"), ("Ende", "modell-2"),
                    ("Beginn", "modell-2"), ("Ende", "modell-2"), ("Beginn", "modell-3"), ("Ende", "modell-3"),
                }, seen);

            // kaputt: wie beim Start Vorgaben (keine KI), gesichert genau einmal
            File.WriteAllText(Path.Combine(SettingsDir, KiSettings.FileName), "{ kaputt");
            for (int i = 0; i < 3; i++) await host.RunAsync("Belege", RunReason.Schedule, Ct);
            Assert.Empty(ki.Settings.Providers);
            Assert.Single(Directory.GetFiles(SettingsDir, "ki.defekt*.json"));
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

        [Fact]
        public void Options_Problem_TargetId_DryRunWithFullAllowed()
        {
            // Probelauf des Abgleichlaufs: erlaubt (die Bestätigung vor einem Abgleichlauf zeigt, was er löschen würde)
            Assert.Null(new JobRunOptions(DryRun: true, Full: true).Problem());
            Assert.Null(new JobRunOptions(DryRun: true, Full: true, TargetId: "t1").Problem());
            Assert.Null(new JobRunOptions(DryRun: true).Problem());
            Assert.Null(new JobRunOptions(Full: true, TargetId: "abc12345").Problem());
            Assert.Null(JobRunOptions.Default.Problem());
            // Ziel-Id: höchstens 200 Zeichen, keine Steuerzeichen
            Assert.Null(new JobRunOptions(TargetId: new string('a', 200)).Problem());
            Assert.NotNull(new JobRunOptions(TargetId: new string('a', 201)).Problem());
            Assert.NotNull(new JobRunOptions(TargetId: "ab\u0001c").Problem());
            Assert.NotNull(new JobRunOptions(TargetId: "ab\nc").Problem());
        }

        [Fact]
        public void Options_IsDefault()
        {
            Assert.True(JobRunOptions.Default.IsDefault);
            Assert.True(new JobRunOptions().IsDefault);
            Assert.True(new JobRunOptions(TargetId: "").IsDefault);
            Assert.True(new JobRunOptions(TargetId: " ").IsDefault);
            Assert.False(new JobRunOptions(DryRun: true).IsDefault);
            Assert.False(new JobRunOptions(Full: true).IsDefault);
            Assert.False(new JobRunOptions(TargetId: "t1").IsDefault);
            Assert.Equal(JobRunOptions.Default, new JobRunOptions());
        }

        /// <summary>Eine Ausführung ohne die Form mit Optionen (Vorgabe von <see cref="IJobRunner"/>) lehnt jede Option ab, ohne zu laufen.</summary>
        [Fact]
        public async Task Host_DefaultRunner_RejectsOptions_Invalid()
        {
            var runner = new FakeJobRunner();
            var host = new JobHost(WithJobs("Belege"), [runner]);

            foreach (JobRunOptions o in new[] { new JobRunOptions(DryRun: true), new JobRunOptions(Full: true), new JobRunOptions(TargetId: "t1") })
            {
                RunResult r = await host.RunAsync("Belege", RunReason.Manual, o, null, Ct);
                Assert.Equal(RunOutcome.InvalidJob, r.Outcome);
                Assert.Contains("Belege", r.Summary);
            }
            Assert.Empty(runner.Calls);

            // ungültige Optionen: ohne Lauf, auch bei einer Ausführung mit Optionen
            var options = new FakeOptionsJobRunner();
            var other = new JobHost(Store(), [options]);
            RunResult bad = await other.RunAsync("Belege", RunReason.Manual, new JobRunOptions(TargetId: new string('a', 201)), null, Ct);
            Assert.Equal(RunOutcome.InvalidJob, bad.Outcome);
            Assert.Empty(options.Calls);
            Assert.False(other.IsBusy("Belege"));

            // die Vorgabe läuft wie bisher
            Assert.Equal(RunOutcome.Done, (await host.RunAsync("Belege", RunReason.Manual, JobRunOptions.Default, null, Ct)).Outcome);
            Assert.Single(runner.Calls);
        }

        [Fact]
        public async Task Host_SameJobSameOptions_OneRun()
        {
            var runner = new FakeOptionsJobRunner { Hold = true };
            var host = new JobHost(WithJobs("Belege"), [runner]);
            var dry = new JobRunOptions(DryRun: true, TargetId: "t1");

            Task<RunResult> a = host.RunAsync("Belege", RunReason.Manual, dry, null, Ct);
            await runner.WaitForCallsAsync(1);
            Task<RunResult> b = host.RunAsync("BELEGE", RunReason.Schedule, new JobRunOptions(DryRun: true, TargetId: "t1"), null, Ct);
            Assert.True(host.IsBusy("belege"));
            runner.Release();

            Assert.Same(await a, await b);
            Assert.Equal(("Belege", RunReason.Manual, dry), runner.Calls.Single());
        }

        /// <summary>Andere Optionen: ein eigener Lauf, hinten angestellt – ein Probelauf bekommt nie das Ergebnis des echten Laufs.</summary>
        [Fact]
        public async Task Host_SameJobOtherOptions_TwoRunsInOrder()
        {
            var runner = new FakeOptionsJobRunner { Hold = true };
            runner.Result = (j, _, o) => new RunResult(RunOutcome.Done, 0, 0, 0, 0, 0, 0, 0, null, o.DryRun ? "Probe" : "Echt", null, Targets: []);
            var host = new JobHost(WithJobs("Belege"), [runner]);
            var dry = new JobRunOptions(DryRun: true);

            Task<RunResult> real = host.RunAsync("Belege", RunReason.Manual, JobRunOptions.Default, null, Ct);
            await runner.WaitForCallsAsync(1);
            Task<RunResult> probe = host.RunAsync("Belege", RunReason.Manual, dry, null, Ct);
            Task<RunResult> realAgain = host.RunAsync("belege", RunReason.Schedule, Ct);   // alte Form = Vorgabe: derselbe Lauf
            Assert.Single(runner.Calls);
            runner.Release(2);

            RunResult r1 = await real, r2 = await realAgain, p = await probe;
            Assert.Same(r1, r2);
            Assert.Equal("Echt", r1.Summary);
            Assert.Equal("Probe", p.Summary);
            Assert.Equal(new[] { JobRunOptions.Default, dry }, runner.Calls.Select(c => c.Options));
            Assert.False(host.IsBusy("Belege"));
        }

        /// <summary>Abbrechen über den Namen: der laufende und die wartenden Läufe dieses Jobs (alle Optionen) enden; andere Jobs laufen weiter.</summary>
        [Fact]
        public async Task Host_Cancel_ByName_CancelsRunningAndWaiting()
        {
            var runner = new FakeOptionsJobRunner { Hold = true };
            var host = new JobHost(WithJobs("A", "B"), [runner]);
            var started = new List<string>();
            var finished = new List<(string, RunOutcome)>();
            host.Started += n => { lock (started) started.Add(n); };
            host.Finished += (n, r) => { lock (finished) finished.Add((n, r.Outcome)); };

            Task<RunResult> a = host.RunAsync("A", RunReason.Manual, JobRunOptions.Default, null, CancellationToken.None);
            await runner.WaitForCallsAsync(1);
            Task<RunResult> aDry = host.RunAsync("a", RunReason.Manual, new JobRunOptions(DryRun: true), null, CancellationToken.None);
            Task<RunResult> b = host.RunAsync("B", RunReason.Manual, CancellationToken.None);

            Assert.True(host.Cancel("A"));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a.WaitAsync(TimeSpan.FromSeconds(10), Ct));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => aDry.WaitAsync(TimeSpan.FromSeconds(10), Ct));
            Assert.False(host.IsBusy("A"));
            Assert.False(host.Cancel("A"));
            Assert.False(host.Cancel("Gibt es nicht"));

            runner.Release();
            Assert.Equal(RunOutcome.Done, (await b.WaitAsync(TimeSpan.FromSeconds(10), Ct)).Outcome);
            Assert.Equal(new[] { "A", "B" }, runner.Calls.Select(c => c.Job));   // der wartende Probelauf von A hat nie begonnen
            await FakeJobRunner.Until(() => { lock (finished) return finished.Count == 2; });
            lock (finished) Assert.Equal(new[] { ("A", RunOutcome.Failed), ("B", RunOutcome.Done) }, finished);
        }

        /// <summary>Den Fortschritt bekommt die Anfrage, die den Lauf angestellt hat; wer sich anhängt, bekommt nur das Ergebnis.</summary>
        [Fact]
        public async Task Host_ProgressReachesFirstRequester()
        {
            var runner = new FakeOptionsJobRunner { Hold = true };
            IProgress<JobRunProgress>? running = null;
            runner.OnRun = (_, _, p) => running = p;
            var host = new JobHost(WithJobs("Belege"), [runner]);
            var first = new ListProgress();
            var second = new ListProgress();

            Task<RunResult> a = host.RunAsync("Belege", RunReason.Manual, JobRunOptions.Default, first, Ct);
            await runner.WaitForCallsAsync(1);
            Task<RunResult> b = host.RunAsync("Belege", RunReason.Manual, JobRunOptions.Default, second, Ct);
            Assert.False(b.IsCompleted);   // die zweite Anfrage hängt sich an den laufenden Lauf
            Assert.NotNull(running);

            // Fortschritt erst, nachdem sich die zweite Anfrage angehängt hat: er geht trotzdem nur an die erste
            running!.Report(new JobRunProgress("NAS", 1, 2, "kopiert", 5, 10, null, false));
            runner.Release();
            Assert.Same(await a, await b);

            Assert.Equal(new JobRunProgress("NAS", 1, 2, "kopiert", 5, 10, null, false), Assert.Single(first.Items));
            Assert.Empty(second.Items);
            Assert.Single(runner.Calls);
        }

        /// <summary>Fortschritt ohne Umweg über einen Synchronisationskontext (sofort, auf dem Thread des Laufs).</summary>
        sealed class ListProgress : IProgress<JobRunProgress>
        {
            readonly List<JobRunProgress> _items = new();

            public IReadOnlyList<JobRunProgress> Items { get { lock (_items) return _items.ToArray(); } }

            public void Report(JobRunProgress value) { lock (_items) _items.Add(value); }
        }

        sealed class NoReader : IDocumentReader
        {
            public Task<DocumentContent> ReadAsync(string path, int maxPages, int maxChars, bool imagesIfNoText, CancellationToken ct)
                => Task.FromResult(new DocumentContent("", [], 1, false));
        }
    }
}
