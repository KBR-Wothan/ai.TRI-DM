using System;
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

        /// <summary>Tick, dann warten, bis kein gestarteter Lauf mehr offen ist.</summary>
        async Task TickAndSettle(JobScheduler s, params string[] jobs)
        {
            s.Tick();
            await FakeJobRunner.Until(() => jobs.All(j => !_host.IsBusy(j)));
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

            await TickAndSettle(s, "Belege");
            Assert.Equal(new[] { ("Belege", RunReason.Schedule) }, _runner.Calls);

            // die nächsten 59½ Minuten, alle 30 s ein Tick: nichts mehr
            for (int i = 0; i < 119; i++)
            {
                clock.Advance(TimeSpan.FromSeconds(30));
                await TickAndSettle(s, "Belege");
            }
            Assert.Single(_runner.Calls);

            // nach einer Stunde: der nächste Lauf
            clock.Advance(TimeSpan.FromSeconds(30));
            await TickAndSettle(s, "Belege");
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
            await TickAndSettle(s, "Belege");
            Assert.Empty(_runner.Calls);

            clock.UtcNow = Utc(2026, 12, 10, 8, 30);   // 09:30 nach dem Aufwachen: einmal nachholen
            await TickAndSettle(s, "Belege");
            Assert.Equal(new[] { ("Belege", RunReason.Schedule) }, _runner.Calls);

            // der Lauf schreibt hier keinen Zustand (z. B. „läuft schon“ in einem anderen Prozess): trotzdem kein zweiter Start heute
            for (int i = 0; i < 10; i++)
            {
                clock.Advance(TimeSpan.FromMinutes(30));
                await TickAndSettle(s, "Belege");
            }
            Assert.Single(_runner.Calls);

            // morgen 07:00 wieder
            clock.UtcNow = Utc(2026, 12, 11, 6, 0);
            await TickAndSettle(s, "Belege");
            Assert.Equal(2, _runner.Calls.Count);
        }

        [Fact]
        public async Task Scheduler_RunningJob_NotStartedAgain()
        {
            var clock = new FakeClock(Utc(2026, 12, 10, 11, 0), Berlin);
            Job("Belege", new Schedule(ScheduleKind.EveryMinutes, 1));   // nie gelaufen: gleich fällig
            _runner.Hold = true;
            var s = new JobScheduler(_store, clock, _host);

            s.Tick();
            await _runner.WaitForCallsAsync(1);
            Assert.True(_host.IsBusy("Belege"));
            // er läuft noch, ist aber längst wieder fällig: nicht noch einmal gestartet, auch nicht in die Warteschlange
            for (int i = 0; i < 10; i++)
            {
                clock.Advance(TimeSpan.FromMinutes(5));
                s.Tick();
            }
            await Task.Delay(50, TestContext.Current.CancellationToken);
            Assert.Single(_runner.Calls);

            _runner.Release();
            await FakeJobRunner.Until(() => !_host.IsBusy("Belege"));
            Assert.Single(_runner.Calls);

            // fertig: beim nächsten Tick wieder fällig
            _runner.Hold = false;
            await TickAndSettle(s, "Belege");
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
            s.Tick();
            await Task.Delay(50, TestContext.Current.CancellationToken);
            Assert.Empty(_runner.Calls);
        }
    }
}
