using System;

namespace Aitri
{
    /// <summary>Zeitplan eines Jobs: aus, alle N Minuten, täglich um eine Uhrzeit (Ortszeit) oder beim Anmelden.</summary>
    public enum ScheduleKind { Off, EveryMinutes, DailyAt, AtLogon }

    /// <summary>
    /// Wann ein Job von selbst läuft (Konzept 5.1). <see cref="Minutes"/> gilt für <see cref="ScheduleKind.EveryMinutes"/> (mindestens 1),
    /// <see cref="At"/> für <see cref="ScheduleKind.DailyAt"/> (Ortszeit der übergebenen Zeitzone). <see cref="ScheduleKind.AtLogon"/> startet
    /// der Infobereich beim Anmelden, nie die Uhr.
    /// </summary>
    public sealed record Schedule(ScheduleKind Kind, int Minutes = 60, TimeOnly At = default)
    {
        /// <summary>
        /// Ist ein Lauf fällig? Nachholen: verpasste Termine (Rechner aus, Ruhezustand) ergeben genau einen Lauf, nicht einen je Termin – fällig
        /// ist, wenn seit dem letzten Lauf mindestens ein Termin verstrichen ist. Noch nie gelaufen: fällig. Liegt der letzte Lauf in der
        /// Zukunft (Uhr zurückgestellt), ist einmal fällig, danach gilt der Plan wieder. „Täglich um“ an Tagen der Zeitumstellung: fehlt die
        /// Uhrzeit (Sommerzeit beginnt), gilt der Termin um die Lücke verschoben (02:30 → 03:30); gibt es sie zweimal, gilt die erste.
        /// <see cref="ScheduleKind.Off"/> und <see cref="ScheduleKind.AtLogon"/> sind über die Uhr nie fällig.
        /// </summary>
        public bool IsDue(DateTime? lastRunUtc, DateTime nowUtc, TimeZoneInfo zone)
        {
            ArgumentNullException.ThrowIfNull(zone);
            if (Kind != ScheduleKind.EveryMinutes && Kind != ScheduleKind.DailyAt) return false;
            if (lastRunUtc is not DateTime lastRaw) return true;
            DateTime now = AsUtc(nowUtc), last = AsUtc(lastRaw);
            if (last > now) return true;
            if (Kind == ScheduleKind.EveryMinutes) return now - last >= TimeSpan.FromMinutes(Math.Max(1, Minutes));
            return last < LatestOccurrenceUtc(now, zone);
        }

        static DateTime AsUtc(DateTime t) => t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : DateTime.SpecifyKind(t, DateTimeKind.Utc);

        /// <summary>Der letzte Termin „täglich um <see cref="At"/>“ bis einschließlich <paramref name="nowUtc"/>.</summary>
        DateTime LatestOccurrenceUtc(DateTime nowUtc, TimeZoneInfo zone)
        {
            DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone));
            DateTime t = OccurrenceUtc(today, zone);
            return t <= nowUtc ? t : OccurrenceUtc(today.AddDays(-1), zone);
        }

        /// <summary>Der Termin an diesem Tag (Ortszeit) in UTC.</summary>
        DateTime OccurrenceUtc(DateOnly day, TimeZoneInfo zone)
        {
            DateTime local = day.ToDateTime(At, DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(local))
            {
                // die Uhrzeit fehlt (Uhr springt vor): mit dem Versatz vor der Lücke rechnen, also um die Lücke später
                DateTime before = local;
                for (int i = 0; i < 48 * 60 && zone.IsInvalidTime(before); i++) before = before.AddMinutes(-1);
                return DateTime.SpecifyKind(local - zone.GetUtcOffset(before), DateTimeKind.Utc);
            }
            if (zone.IsAmbiguousTime(local))
            {
                // die Uhrzeit gibt es zweimal (Uhr springt zurück): die erste, also mit dem größeren Versatz
                TimeSpan max = TimeSpan.MinValue;
                foreach (TimeSpan o in zone.GetAmbiguousTimeOffsets(local)) if (o > max) max = o;
                return DateTime.SpecifyKind(local - max, DateTimeKind.Utc);
            }
            return TimeZoneInfo.ConvertTimeToUtc(local, zone);
        }
    }
}
