using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Aitri
{
    /// <summary>
    /// iCal-Export (RFC 5545) der Aufgaben mit Fälligkeit, die nicht erledigt sind: je Aufgabe ein ganztägiger Termin am Fälligkeitstag mit
    /// Erinnerung am Erinnerungstag (VALARM), Beschreibung = Grundlage (mit „ohne Gewähr“). Kalender sind Zusatz, nicht der Speicher
    /// (Konzept) – die Datei ist eine Momentaufnahme; ein erneuter Export ersetzt die Termine (gleiche UID).
    /// </summary>
    public static class TaskCalendar
    {
        /// <summary>Der Kalender als Text (CRLF, Zeilen gefaltet nach 75 Bytes).</summary>
        public static string Ics(IEnumerable<TaskItem> tasks, DateTime utcNow)
        {
            ArgumentNullException.ThrowIfNull(tasks);
            var sb = new StringBuilder();
            void Line(string s) => Fold(sb, s);
            string stamp = utcNow.ToUniversalTime().ToString(@"yyyyMMdd\THHmmss\Z", CultureInfo.InvariantCulture);
            Line(@"BEGIN:VCALENDAR");
            Line(@"VERSION:2.0");
            Line(@"PRODID:-//ai.TRI//Aufgaben//DE");
            Line(@"CALSCALE:GREGORIAN");
            foreach (TaskItem t in tasks.Where(x => x.State != TaskState.Done && x.Due != null))
            {
                DateOnly due = t.Due!.Value;
                Line(@"BEGIN:VEVENT");
                Line(@"UID:aitri-aufgabe-" + t.Id.ToString(CultureInfo.InvariantCulture) + @"@ai.tri");
                Line(@"DTSTAMP:" + stamp);
                Line(@"DTSTART;VALUE=DATE:" + Day(due));
                Line(@"DTEND;VALUE=DATE:" + Day(due.AddDays(1)));
                Line(@"SUMMARY:" + Escape(t.Title + (t.Uncertain ? " " + L.T("(unsicher)") : "")));
                string text = t.Basis.Length > 0 ? t.Basis : L.T("Von Hand angelegt.");
                Line(@"DESCRIPTION:" + Escape(L.F("Mandant: {0}", t.Client) + "\n" + text + (t.DocPath is { } p ? "\n" + L.F("Beleg: {0}", p) : "")));
                Line(@"CATEGORIES:" + Escape(t.Client));
                if (t.Remind is { } r && r < due)
                {
                    Line(@"BEGIN:VALARM");
                    Line(@"ACTION:DISPLAY");
                    Line(@"DESCRIPTION:" + Escape(t.Title));
                    Line(@"TRIGGER:-P" + (due.DayNumber - r.DayNumber).ToString(CultureInfo.InvariantCulture) + @"D");
                    Line(@"END:VALARM");
                }
                Line(@"END:VEVENT");
            }
            Line(@"END:VCALENDAR");
            return sb.ToString();
        }

        static string Day(DateOnly d) => d.ToString(@"yyyyMMdd", CultureInfo.InvariantCulture);

        /// <summary>Text nach RFC 5545 3.3.11: Backslash, Semikolon, Komma und Zeilenumbruch maskieren.</summary>
        static string Escape(string s) => s.Replace(@"\", @"\\").Replace(@";", @"\;").Replace(@",", @"\,").Replace("\r\n", @"\n").Replace("\n", @"\n");

        /// <summary>Faltet nach 75 Bytes (UTF-8, ohne ein Zeichen zu teilen) mit CRLF + Leerzeichen.</summary>
        static void Fold(StringBuilder sb, string line)
        {
            int bytes = 0;
            int limit = 75;
            foreach (Rune r in line.EnumerateRunes())
            {
                int n = r.Utf8SequenceLength;
                if (bytes + n > limit)
                {
                    sb.Append("\r\n ");
                    bytes = 1;
                    limit = 75;
                }
                sb.Append(r.ToString());
                bytes += n;
            }
            sb.Append("\r\n");
        }
    }
}
