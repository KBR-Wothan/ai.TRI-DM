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
    /// Zeitplaner (<see cref="JobScheduler"/>): startet fällige Jobs (<see cref="Schedule.IsDue"/> mit dem letzten Lauf aus
    /// <see cref="JobStatus"/>) genau einmal, holt Verpasstes einmal nach und startet einen laufenden Job nicht noch einmal. Die Uhr ist eine
    /// <see cref="FakeClock"/> in mitteleuropäischer Zeit; es wird nie echt gewartet.
    /// </summary>
    public class JobSchedulerTests : IDisposable
    {
        static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");

        readonly TempTree _t = new("aitri-scheduler-");
        readonly JobStore _store;
        readonly FakeJobRunner _runner = new();
        readonly JobHost _host;

        public JobSchedulerTests()
        {
            _store = new JobStore(new SettingsPlace(_t.Dir("Einstellungen"), false, true, null));
            _host = new JobHost(_store, [_runner]);
        }

        public void Dispose() => _t.Dispose();

        static DateTime Utc(int y, int mo, int d, int h, int mi) => new(y, mo, d, h, mi, 0, DateTimeKind.Utc);

        void Job(string name, Schedule s, DateTime? lastRunUtc = null)
        {
            _store.Save(new InboxJob { Name = name, Schedule = s, InputDir = _t.Dir(name + "/Eingang"), ArchiveRoot = _t.Dir(name + "/Archiv") }, null);
            if (lastRunUtc != null) JobStatus.Update(_store.DirOf(name), x => x.LastRunUtc = lastRunUtc);
        }

        /// <summary>Tick, dann warten, bis jeder gestartete Lauf zu Ende ist und der Zeitplaner sein Ergebnis verarbeitet hat.</summary>
        static async Task TickAndSettle(JobScheduler s)
        {
            s.Tick();
            await FakeJobRunner.Until(() => s.OpenRuns == 0);
        }

        [Fact]
        public async Task Scheduler_Missed_RunsOnce()
        {
            var clock = new FakeClock(Utc(2026, 12, 10, 11, 0), Berlin);
            Job("Belege", new Schedule(ScheduleKind.EveryMinutes, 60), lastRunUtc: Utc(2026, 12, 10, 6, 0));   // fünf Stunden verpasst
            Job("Ohne Plan", new Schedule(ScheduleKind.Off));
            Job("Anmelden", new Schedule(ScheduleKind.AtLogon));
            // wie der echte Lauf: Zeit des Laufs in den Zustand
            _runner.OnRun = j => JobStatus.Update(_store.DirOf(j.Name), x => x.LastRunUtc = clock.UtcNow);
            var s = new JobScheduler(_store, clock, _host);

            await TickAndSettle(s);
            Assert.Equal(new[] { ("Belege", RunReason.Schedule) }, _runner.Calls);

            // die nächsten 59½ Minuten, alle 30 s ein Tick: nichts mehr
            for (int i = 0; i < 119; i++)
            {
                clock.Advance(TimeSpan.FromSeconds(30));
                await TickAndSettle(s);
            }
            Assert.Single(_runner.Calls);

            // nach einer Stunde: der nächste Lauf
            clock.Advance(TimeSpan.FromSeconds(30));
            await TickAndSettle(s);
            Assert.Equal(2, _runner.Calls.Count);
            Assert.All(_runner.Calls, c => Assert.Equal("Belege", c.Job));
        }

        [Fact]
        public async Task Scheduler_DailyAfterSleep_Due()
        {
            // täglich um 07:00; zuletzt gestern 07:00 (06:00 UTC); der Rechner schlief heute bis 09:30
            Job("Belege", new Schedule(ScheduleKind.DailyAt, At: new TimeOnly(7, 0)), lastRunUtc: Utc(2026, 12, 9, 6, 0));
            var clock = new FakeClock(Utc(2026, 12, 10, 5, 59), Berlin);   // 06:59: noch nicht
            var s = new JobScheduler(_store, clock, _host);
            await TickAndSettle(s);
            Assert.Empty(_runner.Calls);

            clock.UtcNow = Utc(2026, 12, 10, 8, 30);   // 09:30 nach dem Aufwachen: einmal nachholen
            await TickAndSettle(s);
            Assert.Equal(new[] { ("Belege", RunReason.Schedule) }, _runner.Calls);

            // der Lauf schreibt hier keinen Zustand (z. B. ungültig, gescheitert): trotzdem kein zweiter Start heute („läuft schon“: siehe unten)
            for (int i = 0; i < 10; i++)
            {
                clock.Advance(TimeSpan.FromMinutes(30));
                await TickAndSettle(s);
            }
            Assert.Single(_runner.Calls);

            // morgen 07:00 wieder
            clock.UtcNow = Utc(2026, 12, 11, 6, 0);
            await TickAndSettle(s);
            Assert.Equal(2, _runner.Calls.Count);
        }

        [Fact]
        public async Task Scheduler_RunningJob_NotStartedAgain()
        {
            var clock = new FakeClock(Utc(2026, 12, 10, 11, 0), Berlin);
            Job("Belege", new Schedule(ScheduleKind.EveryMinutes, 1));   // nie gelaufen: gleich fällig
            _runner.Hold = true;
            var s = new JobScheduler(_store, clock, _host);

            s.Tick(TestContext.Current.CancellationToken);
            await _runner.WaitForCallsAsync(1);
            Assert.True(_host.IsBusy("Belege"));
            // er läuft noch, ist aber längst wieder fällig: nicht noch einmal gestartet, auch nicht in die Warteschlange
            for (int i = 0; i < 10; i++)
            {
                clock.Advance(TimeSpan.FromMinutes(5));
                s.Tick(TestContext.Current.CancellationToken);
            }
            await Task.Delay(50, TestContext.Current.CancellationToken);
            Assert.Single(_runner.Calls);

            _runner.Release();
            await FakeJobRunner.Until(() => !_host.IsBusy("Belege"));
            Assert.Single(_runner.Calls);

            // fertig: beim nächsten Tick wieder fällig
            _runner.Hold = false;
            await TickAndSettle(s);
            Assert.Equal(2, _runner.Calls.Count);
        }

        /// <summary>Ohne Schreibrecht (Selbsttest) startet der Zeitplaner nichts.</summary>
        [Fact]
        public async Task Scheduler_ReadOnlyPlace_StartsNothing()
        {
            Job("Belege", new Schedule(ScheduleKind.EveryMinutes, 1));
            var readOnly = new JobStore(new SettingsPlace(_t.P("Einstellungen"), false, false, null));
            var host = new JobHost(readOnly, [_runner]);
            var s = new JobScheduler(readOnly, new FakeClock(Utc(2026, 12, 10, 11, 0), Berlin), host);
            s.Tick(TestContext.Current.CancellationToken);
            await Task.Delay(50, TestContext.Current.CancellationToken);
            Assert.Empty(_runner.Calls);
        }

        /// <summary>
        /// „Läuft schon“ ohne Lauf: die Laufsperre hält etwas, das keinen Zustand schreibt (z. B. „Neu vorschlagen“). Der Zeitplaner versucht es
        /// nach kurzer Pause (1 min) wieder, bis die Sperre frei ist – nicht erst zum nächsten Termin; danach gilt der Plan wie sonst.
        /// </summary>
        [Fact]
        public async Task Scheduler_Busy_RetriesWhenLockFree()
        {
            // täglich um 07:00, zuletzt gestern; jetzt 09:30 – fällig
            Job("Belege", new Schedule(ScheduleKind.DailyAt, At: new TimeOnly(7, 0)), lastRunUtc: Utc(2026, 12, 9, 6, 0));
            var clock = new FakeClock(Utc(2026, 12, 10, 8, 30), Berlin);
            // wie der echte Lauf: belegte Laufsperre → Busy ohne Zustand, sonst Zeit des Laufs in den Zustand
            _runner.Result = (j, _) =>
            {
                using IDisposable? run = RunLock.TryAcquire(_store.DirOf(j.Name));
                if (run == null) return new RunResult(RunOutcome.Busy, 0, 0, 0, 0, 0, 0, 0, 0m, "läuft schon", null);
                JobStatus.Update(_store.DirOf(j.Name), x => x.LastRunUtc = clock.UtcNow);
                return new RunResult(RunOutcome.Done, 0, 0, 0, 0, 0, 0, 0, 0m, "fertig", null);
            };
            var s = new JobScheduler(_store, clock, _host);
            IDisposable? held = RunLock.TryAcquire(_store.DirOf("Belege"));
            Assert.NotNull(held);

            await TickAndSettle(s);
            Assert.Single(_runner.Calls);   // Busy
            await TickAndSettle(s);
            clock.Advance(TimeSpan.FromSeconds(30));
            await TickAndSettle(s);
            Assert.Single(_runner.Calls);   // kurze Pause, nicht bei jedem Tick
            clock.Advance(TimeSpan.FromSeconds(30));
            await TickAndSettle(s);
            Assert.Equal(2, _runner.Calls.Count);   // nach 1 min wieder versucht, noch belegt

            held!.Dispose();
            clock.Advance(TimeSpan.FromMinutes(1));
            await TickAndSettle(s);
            Assert.Equal(3, _runner.Calls.Count);   // Sperre frei: der Lauf
            Assert.Equal(clock.UtcNow, JobStatus.Load(_store.DirOf("Belege")).LastRunUtc);

            // heute nichts mehr, morgen wieder
            for (int i = 0; i < 10; i++)
            {
                clock.Advance(TimeSpan.FromMinutes(30));
                await TickAndSettle(s);
            }
            Assert.Equal(3, _runner.Calls.Count);
            clock.UtcNow = Utc(2026, 12, 11, 6, 0);
            await TickAndSettle(s);
            Assert.Equal(4, _runner.Calls.Count);
        }

        /// <summary>Wie der echte Lauf: Eingang nicht erreichbar → Ergebnis mit <see cref="RunResult.InputUnreachable"/>, ohne den Zeitpunkt im Zustand.</summary>
        void InputReachableAfter(int unreachableRuns, FakeClock clock)
        {
            int n = 0;
            _runner.Result = (j, _) =>
            {
                if (Interlocked.Increment(ref n) <= unreachableRuns)
                    return new RunResult(RunOutcome.DoneWithErrors, 0, 0, 0, 1, 0, 0, 0, 0m, "Eingang nicht verarbeitet", "lauf.csv", InputUnreachable: true);
                JobStatus.Update(_store.DirOf(j.Name), x => x.LastRunUtc = clock.UtcNow);
                return new RunResult(RunOutcome.Done, 0, 0, 0, 0, 0, 0, 0, 0m, "fertig", "lauf.csv");
            };
        }

        /// <summary>
        /// Minor 8: Ein fälliger (auch nachgeholter) Lauf, dessen Eingang nicht erreichbar war (NAS beim Anmelden noch nicht verbunden), zählt nicht
        /// als Termin – der Zeitplaner versucht es wie bei „läuft schon“ bald erneut, mit wachsender Pause (1, 2, 4 … Minuten, höchstens eine
        /// Stunde), bis der Lauf den Eingang erreicht; danach gilt der Plan wieder.
        /// </summary>
        [Fact]
        public async Task Scheduler_InputUnreachable_RetriedNotConsumed()
        {
            Job("Belege", new Schedule(ScheduleKind.DailyAt, At: new TimeOnly(7, 0)), lastRunUtc: Utc(2026, 12, 9, 6, 0));
            var clock = new FakeClock(Utc(2026, 12, 10, 8, 30), Berlin);
            InputReachableAfter(2, clock);
            var s = new JobScheduler(_store, clock, _host);

            await TickAndSettle(s);
            Assert.Single(_runner.Calls);                 // nicht erreichbar
            await TickAndSettle(s);
            Assert.Single(_runner.Calls);                 // Pause, nicht bei jedem Tick
            clock.Advance(TimeSpan.FromMinutes(1));
            await TickAndSettle(s);
            Assert.Equal(2, _runner.Calls.Count);         // nach 1 min wieder versucht, noch nicht erreichbar
            clock.Advance(TimeSpan.FromMinutes(1));
            await TickAndSettle(s);
            Assert.Equal(2, _runner.Calls.Count);         // jetzt 2 min Pause
            clock.Advance(TimeSpan.FromMinutes(1));
            await TickAndSettle(s);
            Assert.Equal(3, _runner.Calls.Count);         // erreichbar: der Lauf des Tages
            Assert.Equal(clock.UtcNow, JobStatus.Load(_store.DirOf("Belege")).LastRunUtc);

            for (int i = 0; i < 10; i++)
            {
                clock.Advance(TimeSpan.FromMinutes(30));
                await TickAndSettle(s);
            }
            Assert.Equal(3, _runner.Calls.Count);         // heute nichts mehr
            Assert.All(_runner.Calls, c => Assert.Equal(RunReason.Schedule, c.Reason));
        }

        /// <summary>
        /// Wie der echte Lauf, der Eingang erreichbar erst, wenn <paramref name="reachable"/> es sagt; jeder Versuch steht mit seiner Zeit in
        /// <paramref name="tries"/> (unter dessen Sperre).
        /// </summary>
        void InputReachableWhen(Func<bool> reachable, List<DateTime> tries, FakeClock clock)
        {
            _runner.Result = (j, _) =>
            {
                lock (tries) tries.Add(clock.UtcNow);
                if (!reachable())
                    return new RunResult(RunOutcome.DoneWithErrors, 0, 0, 0, 1, 0, 0, 0, 0m, "Eingang nicht verarbeitet", "lauf.csv", InputUnreachable: true);
                JobStatus.Update(_store.DirOf(j.Name), x => x.LastRunUtc = clock.UtcNow);
                return new RunResult(RunOutcome.Done, 0, 0, 0, 0, 0, 0, 0, 0m, "fertig", "lauf.csv");
            };
        }

        /// <summary>Tickt alle <see cref="JobScheduler.Interval"/>, solange die Uhr nicht nach <paramref name="until"/> steht.</summary>
        static async Task TickUntil(JobScheduler s, FakeClock clock, DateTime until)
        {
            while (clock.UtcNow <= until)
            {
                await TickAndSettle(s);
                clock.Advance(JobScheduler.Interval);
            }
        }

        /// <summary>
        /// N1: Bei „alle N Minuten“ ist die Pause nach unerreichbarem Eingang höchstens das Intervall des Jobs (bei „alle 15 Minuten“: 1, 2, 4, 8,
        /// dann 15 Minuten) – kommt der Eingang zurück, läuft der Job spätestens nach einem Intervall. „Täglich um“ wartet wie bisher bis zu
        /// einer Stunde (1, 2, 4 … 32, 60 Minuten), „alle 120 Minuten“ ebenso höchstens eine Stunde.
        /// </summary>
        [Theory]
        [InlineData(ScheduleKind.EveryMinutes, 15, new[] { 1, 2, 4, 8, 15, 15, 15 })]
        [InlineData(ScheduleKind.EveryMinutes, 120, new[] { 1, 2, 4, 8, 16, 32, 60, 60 })]
        [InlineData(ScheduleKind.DailyAt, 0, new[] { 1, 2, 4, 8, 16, 32, 60, 60 })]
        public async Task Scheduler_InputUnreachable_PauseAtMostInterval(ScheduleKind kind, int minutes, int[] pauses)
        {
            Schedule plan = kind == ScheduleKind.DailyAt ? new Schedule(kind, At: new TimeOnly(7, 0)) : new Schedule(kind, minutes);
            Job("Belege", plan, lastRunUtc: Utc(2026, 12, 9, 6, 0));   // fällig
            var clock = new FakeClock(Utc(2026, 12, 10, 8, 30), Berlin);
            var tries = new List<DateTime>();
            bool reachable = false;
            InputReachableWhen(() => Volatile.Read(ref reachable), tries, clock);
            var s = new JobScheduler(_store, clock, _host);

            // Eingang lange nicht erreichbar: die Pausen zwischen den Versuchen
            DateTime start = clock.UtcNow;
            await TickUntil(s, clock, start + TimeSpan.FromMinutes(pauses.Sum()));
            DateTime[] seen;
            lock (tries) seen = tries.ToArray();
            Assert.Equal(pauses, seen.Zip(seen.Skip(1), (a, b) => (int)(b - a).TotalMinutes).ToArray());

            // der Eingang ist zurück: der Lauf kommt spätestens nach der längsten Pause (bei „alle 15 Minuten“: nach 15 Minuten)
            DateTime back = clock.UtcNow;
            Volatile.Write(ref reachable, true);
            TimeSpan most = TimeSpan.FromMinutes(pauses.Max());
            await TickUntil(s, clock, back + most);
            DateTime ran;
            lock (tries) ran = tries.First(t => t >= back);
            Assert.InRange(ran - back, TimeSpan.Zero, most);
            Assert.Equal(ran, JobStatus.Load(_store.DirOf("Belege")).LastRunUtc);
        }

        /// <summary>
        /// N1: Wird ein Job während einer langen Pause nach unerreichbarem Eingang auf „alle 15 Minuten“ umgestellt (Jobs bleiben änderbar), gilt
        /// die Grenze sofort: der nächste Versuch kommt spätestens nach 15 Minuten, nicht erst nach der alten Pause.
        /// </summary>
        [Fact]
        public async Task Scheduler_InputUnreachable_ChangedToEveryMinutes_PauseCapped()
        {
            Job("Belege", new Schedule(ScheduleKind.DailyAt, At: new TimeOnly(7, 0)), lastRunUtc: Utc(2026, 12, 9, 6, 0));
            var clock = new FakeClock(Utc(2026, 12, 10, 8, 30), Berlin);
            var tries = new List<DateTime>();
            InputReachableWhen(() => false, tries, clock);
            var s = new JobScheduler(_store, clock, _host);

            // Versuche nach 1, 2, 4, 8, 16 Minuten – danach 32 Minuten Pause
            await TickUntil(s, clock, clock.UtcNow + TimeSpan.FromMinutes(31));
            lock (tries) Assert.Equal(6, tries.Count);

            var job = (InboxJob)_store.Get("Belege")!;
            job.Schedule = new Schedule(ScheduleKind.EveryMinutes, 15);
            _store.Save(job, job.Name);
            DateTime changed = clock.UtcNow;
            await TickUntil(s, clock, changed + TimeSpan.FromMinutes(15));
            lock (tries)
            {
                Assert.True(tries.Count > 6);
                Assert.InRange(tries[6] - changed, TimeSpan.Zero, TimeSpan.FromMinutes(15));
            }
        }

        /// <summary>
        /// Minor 8: Jobs „beim Anmelden“ startet der Infobereich über den Zeitplaner; war der Eingang dabei nicht erreichbar, versucht er es wie
        /// oben erneut (Auslöser weiter „bei der Anmeldung“) – über die Uhr nie sonst.
        /// </summary>
        [Fact]
        public async Task Scheduler_AtLogon_InputUnreachable_Retried()
        {
            Job("Belege", new Schedule(ScheduleKind.AtLogon));
            var clock = new FakeClock(Utc(2026, 12, 10, 8, 30), Berlin);
            InputReachableAfter(1, clock);
            var s = new JobScheduler(_store, clock, _host);

            s.StartAtLogon(CancellationToken.None);
            await FakeJobRunner.Until(() => s.OpenRuns == 0);
            Assert.Single(_runner.Calls);
            clock.Advance(TimeSpan.FromMinutes(1));
            await TickAndSettle(s);
            Assert.Equal(2, _runner.Calls.Count);
            Assert.All(_runner.Calls, c => Assert.Equal(RunReason.Logon, c.Reason));

            // erreicht: danach nie wieder über die Uhr
            for (int i = 0; i < 10; i++)
            {
                clock.Advance(TimeSpan.FromHours(1));
                await TickAndSettle(s);
            }
            Assert.Equal(2, _runner.Calls.Count);
        }

        /// <summary>
        /// Läufe, die der Zeitplaner startet, enden mit seinem Abbruch (Infobereich beendet): über <see cref="JobScheduler.Tick(CancellationToken)"/>
        /// und über <see cref="JobScheduler.RunAsync"/>.
        /// </summary>
        [Fact]
        public async Task Scheduler_Cancelled_StopsItsRuns()
        {
            Job("Belege", new Schedule(ScheduleKind.EveryMinutes, 1));
            var clock = new FakeClock(Utc(2026, 12, 10, 11, 0), Berlin);
            var finished = new System.Collections.Concurrent.ConcurrentQueue<RunResult>();
            _host.Finished += (_, r) => finished.Enqueue(r);
            _runner.Hold = true;
            var s = new JobScheduler(_store, clock, _host);

            using (var cts = new CancellationTokenSource())
            {
                s.Tick(cts.Token);
                await _runner.WaitForCallsAsync(1);
                Assert.True(_host.IsBusy("Belege"));
                cts.Cancel();
                await FakeJobRunner.Until(() => !_host.IsBusy("Belege") && s.OpenRuns == 0 && finished.Count == 1);   // „abgebrochen“ meldet der Host nach dem Ende des Laufs
            }
            Assert.Equal(RunOutcome.Failed, Assert.Single(finished).Outcome);   // „Lauf abgebrochen“

            // der Zeitplan selbst: tickt (die Uhr wartet hier kurz echt), sein Abbruch beendet ihn und seinen Lauf
            clock.OnDelay = _ => Thread.Sleep(5);
            clock.Advance(TimeSpan.FromMinutes(5));
            using (var cts = new CancellationTokenSource())
            {
                Task loop = s.RunAsync(cts.Token);
                await _runner.WaitForCallsAsync(2);
                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loop);
                await FakeJobRunner.Until(() => !_host.IsBusy("Belege") && s.OpenRuns == 0 && finished.Count == 2);
            }
            Assert.Equal(2, finished.Count);
            Assert.Equal(2, _runner.Calls.Count);
        }
    }
}
