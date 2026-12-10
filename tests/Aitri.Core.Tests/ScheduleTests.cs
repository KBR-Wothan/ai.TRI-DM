using System;
using System.Collections.Generic;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Zeitplan mit Nachholen (Konzept 5.1): verpasste Termine ergeben genau einen Lauf. Die Uhr ist eine <see cref="FakeClock"/>, die Zeitzone
    /// fest (Mitteleuropa: 2026 Sommerzeit ab 29.03. 02:00 → 03:00, zurück am 25.10. 03:00 → 02:00) – es wird nie echt gewartet.
    /// </summary>
    public class ScheduleTests
    {
        static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");

        static DateTime Utc(int y, int mo, int d, int h, int mi) => new(y, mo, d, h, mi, 0, DateTimeKind.Utc);

        /// <summary>
        /// Wie ein Zeitplaner: tickt in <paramref name="step"/>-Schritten von der Uhrzeit der <paramref name="clock"/> bis einschließlich
        /// <paramref name="untilUtc"/>; ist der Plan fällig, „läuft“ der Job (Zeit des letzten Laufs = jetzt). Gibt die Laufzeiten zurück.
        /// </summary>
        static List<DateTime> Simulate(Schedule s, FakeClock clock, DateTime? lastRunUtc, DateTime untilUtc, TimeSpan step)
        {
            var runs = new List<DateTime>();
            while (clock.UtcNow <= untilUtc)
            {
                if (s.IsDue(lastRunUtc, clock.UtcNow, clock.Zone))
                {
                    runs.Add(clock.UtcNow);
                    lastRunUtc = clock.UtcNow;
                }
                clock.Advance(step);
            }
            return runs;
        }

        [Fact]
        public void Schedule_EveryMinutes_FiveHoursMissed_DueOnce()
        {
            var s = new Schedule(ScheduleKind.EveryMinutes, 60);
            DateTime last = Utc(2026, 12, 10, 6, 0);
            DateTime wake = Utc(2026, 12, 10, 11, 0);   // fünf Stunden Ruhezustand

            Assert.False(s.IsDue(last, Utc(2026, 12, 10, 6, 59), Berlin));
            Assert.True(s.IsDue(last, wake, Berlin));
            // nach dem Aufwachen genau ein Lauf, der nächste erst eine Stunde danach – nicht fünf auf einmal
            var clock = new FakeClock(wake, Berlin);
            Assert.Equal(new[] { wake, Utc(2026, 12, 10, 12, 0) }, Simulate(s, clock, last, Utc(2026, 12, 10, 12, 30), TimeSpan.FromMinutes(1)));
            // nie gelaufen: gleich fällig
            Assert.True(s.IsDue(null, wake, Berlin));
        }

        [Fact]
        public void Schedule_DailyAt_MissedYesterday_DueOnce_ThenNotUntilTomorrow()
        {
            var s = new Schedule(ScheduleKind.DailyAt, At: new TimeOnly(7, 0));
            DateTime last = Utc(2026, 12, 8, 6, 1);    // 08.12. 07:01 Ortszeit, pünktlich gelaufen
            DateTime start = Utc(2026, 12, 10, 7, 0);  // 10.12. 08:00 Ortszeit: am 09.12. war der Rechner aus

            Assert.True(s.IsDue(last, start, Berlin));
            var clock = new FakeClock(start, Berlin);
            // genau ein Lauf für die verpassten Termine (09.12. und 10.12.), dann erst wieder am 11.12. um 07:00 Ortszeit (06:00 UTC)
            Assert.Equal(new[] { start }, Simulate(s, clock, last, Utc(2026, 12, 11, 5, 59), TimeSpan.FromMinutes(1)));
            Assert.False(s.IsDue(start, Utc(2026, 12, 11, 5, 59), Berlin));
            Assert.True(s.IsDue(start, Utc(2026, 12, 11, 6, 0), Berlin));
            // vor der Uhrzeit des ersten Tages noch nicht fällig
            Assert.False(s.IsDue(Utc(2026, 12, 9, 6, 0), Utc(2026, 12, 10, 5, 59), Berlin));
        }

        [Fact]
        public void Schedule_DailyAt_DstGap_RunsOnce()
        {
            // 02:30 gibt es am 29.03.2026 nicht (02:00 → 03:00); der Lauf kommt trotzdem genau einmal, gleich nach der Lücke
            var s = new Schedule(ScheduleKind.DailyAt, At: new TimeOnly(2, 30));
            DateTime last = Utc(2026, 3, 28, 1, 30);   // 28.03. 02:30 MEZ
            var clock = new FakeClock(Utc(2026, 3, 28, 1, 31), Berlin);
            List<DateTime> runs = Simulate(s, clock, last, Utc(2026, 3, 29, 21, 59), TimeSpan.FromMinutes(1));   // bis 29.03. 23:59 MESZ
            DateTime run = Assert.Single(runs);
            Assert.InRange(run, Utc(2026, 3, 29, 1, 0), Utc(2026, 3, 29, 1, 30));   // 03:00–03:30 MESZ

            // am Tag danach wieder regulär um 02:30 MESZ (00:30 UTC)
            Assert.False(s.IsDue(run, Utc(2026, 3, 30, 0, 29), Berlin));
            Assert.True(s.IsDue(run, Utc(2026, 3, 30, 0, 30), Berlin));
        }

        [Fact]
        public void Schedule_DailyAt_DstRepeatedHour_RunsOnce()
        {
            // 02:30 gibt es am 25.10.2026 zweimal (MESZ und MEZ): nur ein Lauf, beim ersten Mal
            var s = new Schedule(ScheduleKind.DailyAt, At: new TimeOnly(2, 30));
            DateTime last = Utc(2026, 10, 24, 0, 30);   // 24.10. 02:30 MESZ
            var clock = new FakeClock(Utc(2026, 10, 24, 0, 31), Berlin);
            List<DateTime> runs = Simulate(s, clock, last, Utc(2026, 10, 25, 22, 59), TimeSpan.FromMinutes(1));   // bis 25.10. 23:59 MEZ
            Assert.Equal(new[] { Utc(2026, 10, 25, 0, 30) }, runs);
        }

        [Fact]
        public void Schedule_Off_And_AtLogon_NeverDueByClock()
        {
            DateTime now = Utc(2026, 12, 10, 12, 0);
            foreach (var s in new[] { new Schedule(ScheduleKind.Off), new Schedule(ScheduleKind.AtLogon), new Schedule(ScheduleKind.Off, 1, new TimeOnly(7, 0)) })
            {
                Assert.False(s.IsDue(null, now, Berlin));
                Assert.False(s.IsDue(Utc(2020, 1, 1, 0, 0), now, Berlin));
                Assert.False(s.IsDue(now, now, Berlin));
            }
        }

        [Fact]
        public void Schedule_LastRunInFuture_ClockSetBack_DueOnce()
        {
            // Uhr war vorgestellt und wurde zurückgestellt: einmal laufen, danach wieder nach Plan – nicht ein Jahr lang nichts
            var s = new Schedule(ScheduleKind.EveryMinutes, 30);
            DateTime now = Utc(2026, 12, 10, 12, 0);
            var clock = new FakeClock(now, Berlin);
            Assert.Equal(new[] { now, Utc(2026, 12, 10, 12, 30) }, Simulate(s, clock, Utc(2027, 12, 10, 12, 0), Utc(2026, 12, 10, 12, 45), TimeSpan.FromMinutes(1)));
        }
    }
}
