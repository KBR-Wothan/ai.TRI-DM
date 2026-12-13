using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Aitri
{
    /// <summary>Filter der Aufgabenliste: offen (nicht erledigt), fällig (überfällig oder bald fällig), überfällig, erledigt, alle.</summary>
    public enum TaskFilter { Open, Due, Overdue, Done, All }

    /// <summary>Was das Aufgabenfenster zeigt: Filter, Mandanten, Zeilen- und Detailtext, Datumseingabe. Rein, ohne Oberfläche (testbar).</summary>
    public static class TaskList
    {
        /// <summary>Die Filter in der Reihenfolge der Auswahl, mit Namen.</summary>
        public static IReadOnlyList<(TaskFilter Filter, string Name)> Filters =>
        [
            (TaskFilter.Open, L.T("Offen")),
            (TaskFilter.Due, L.T("Fällig und überfällig")),
            (TaskFilter.Overdue, L.T("Überfällig")),
            (TaskFilter.Done, L.T("Erledigt")),
            (TaskFilter.All, L.T("Alle")),
        ];

        /// <summary>Die Aufgaben, die zu Filter und Mandant passen (<paramref name="client"/> null = alle Mandanten); Reihenfolge bleibt.</summary>
        public static IReadOnlyList<TaskItem> Apply(IEnumerable<TaskItem> tasks, TaskFilter filter, string? client, DateOnly today)
            => tasks.Where(t => client == null || string.Equals(t.Client, client, StringComparison.OrdinalIgnoreCase))
                .Where(t => filter switch
                {
                    TaskFilter.Open => t.State != TaskState.Done,
                    TaskFilter.Due => t.Overdue(today) || t.DueSoon(today),
                    TaskFilter.Overdue => t.Overdue(today),
                    TaskFilter.Done => t.State == TaskState.Done,
                    _ => true,
                }).ToList();

        /// <summary>Die Mandanten der Aufgaben, sortiert, ohne Doppel.</summary>
        public static IReadOnlyList<string> Clients(IEnumerable<TaskItem> tasks)
            => tasks.Select(t => t.Client).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase).ToList();

        /// <summary>Eine Zeile der Liste: Zeichen für den Stand, Fälligkeit, Titel, Mandant, „unsicher“.</summary>
        public static string Line(TaskItem t, DateOnly today)
        {
            string mark = t.State == TaskState.Done ? "✔" : t.Overdue(today) ? "‼" : t.DueSoon(today) ? "!" : t.State == TaskState.Waiting ? "…" : "·";
            string due = t.Due is { } d ? d.ToString(@"d", CultureInfo.CurrentCulture) : L.T("ohne Datum");
            return mark + "  " + due + "  " + t.Title + "  [" + t.Client + "]" + (t.Uncertain ? "  " + L.T("(unsicher)") : "")
                + (t.State == TaskState.Waiting ? "  " + L.T("(wartet)") : "");
        }

        /// <summary>Die Einzelheiten: Zustand, Fälligkeit, Erinnerung, Herkunft und Regel, Grundlage, Beleg und Verlauf (neueste zuletzt).</summary>
        public static string Details(TaskItem t)
        {
            var lines = new List<string>
            {
                t.Title,
                L.F("Mandant: {0}", t.Client) + " · " + L.F("Zustand: {0}", DocStore.StateName(t.State)),
                L.F("Fällig: {0}", t.Due is { } d ? d.ToString(@"d", CultureInfo.CurrentCulture) : L.T("ohne Datum"))
                    + (t.Remind is { } r ? " · " + L.F("Erinnerung ab {0}", r.ToString(@"d", CultureInfo.CurrentCulture)) : ""),
                t.Origin == @"regel" ? L.F("Herkunft: Regel „{0}“", t.Rule) : L.T("Herkunft: von Hand"),
            };
            if (t.Uncertain) lines.Add(L.T("Unsicher: Frist oder Feld prüfen, bevor du dich darauf verlässt."));
            if (t.Basis.Length > 0) lines.Add(L.F("Grundlage: {0}", t.Basis));
            if (t.DocPath != null) lines.Add(L.F("Beleg: {0}", t.DocPath));
            else if (t.DocSha != null) lines.Add(L.T("Beleg: nicht mehr in den Belegdaten."));
            lines.Add("");
            lines.Add(L.T("Verlauf:"));
            foreach (TaskNote n in t.History)
                lines.Add(n.Utc.ToLocalTime().ToString(@"g", CultureInfo.CurrentCulture) + "  " + n.Text);
            return string.Join("\n", lines);
        }

        /// <summary>
        /// Datum aus der Eingabe: leer = ohne Datum (true, null); sonst „TT.MM.JJJJ“, „TT.MM.JJ“, „TT.MM.“ (dieses Jahr), „JJJJ-MM-TT“ oder das
        /// kurze Datum der Kultur. Unlesbar: false.
        /// </summary>
        public static bool TryParseDate(string? text, DateOnly today, out DateOnly? date)
        {
            date = null;
            string s = (text ?? "").Trim();
            if (s.Length == 0) return true;
            string[] formats = [@"d.M.yyyy", @"d.M.yy", @"yyyy-MM-dd"];
            if (DateOnly.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly d)
                || DateOnly.TryParse(s, CultureInfo.CurrentCulture, DateTimeStyles.None, out d))
            {
                date = d;
                return true;
            }
            if (DateOnly.TryParseExact(s.TrimEnd('.') + "." + today.Year.ToString(CultureInfo.InvariantCulture), @"d.M.yyyy", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out d))
            {
                date = d;
                return true;
            }
            return false;
        }

        /// <summary>Vorschlag für den Dateinamen des iCal-Exports.</summary>
        public const string IcsFileName = @"ai.TRI-Aufgaben.ics";
    }
}
