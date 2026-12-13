using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Aitri
{
    /// <summary>Auswahl „Geändert“ im Suchdialog: setzt Von/Bis auf einen Zeitraum bis heute.</summary>
    public enum SearchPeriod { None, Today, Last7Days, Last30Days, ThisYear }

    /// <summary>Auswahl „Typ“ im Suchdialog: alle, Dokumente (PDF/Word), nur Ordner oder eigene Endungen.</summary>
    public enum SearchType { All, Documents, Folders, Extensions }

    /// <summary>
    /// Was der Suchdialog und das Suchergebnis aus Text machen bzw. als Text zeigen (Konzept 5.3), oberflächenfrei und ohne Dateisystem: Größe,
    /// Datum, Zeitraum und Typ werden zu <see cref="FilterCriteria"/> (dieselbe Logik wie der Filter), die Gründe der Lücken, die Kopfzeile,
    /// „kein Index für diesen Ordner“ (aus den Suchorten der Einstellungen im Speicher, F16) und warum „Index anlegen“ hier nicht geht (F20).
    /// </summary>
    public static class SearchForm
    {
        /// <summary>Typ „Dokumente (PDF/Word)“.</summary>
        static readonly string[] DocumentExtensions = [@"pdf", @"docx", @"doc"];

        static readonly Regex SizePattern = new(@"^(?<n>[0-9]+(?:[.,][0-9]+)?)\s*(?<u>[kmgt]?)(?:i?b)?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// Eine Größe wie „500“, „5 MB“, „1,5kb“ (Einheiten B, KB, MB, GB, TB zu je 1024, Komma oder Punkt). Leer: true und null. Nicht lesbar
        /// oder negativ: false.
        /// </summary>
        public static bool TryParseSize(string? text, CultureInfo c, out long? bytes)
        {
            bytes = null;
            string t = (text ?? "").Trim();
            if (t.Length == 0) return true;
            Match m = SizePattern.Match(t);
            if (!m.Success) return false;
            if (!double.TryParse(m.Groups[@"n"].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double n))
                return false;
            int shift = char.ToLowerInvariant(m.Groups[@"u"].Value.FirstOrDefault()) switch
            {
                'k' => 10,
                'm' => 20,
                'g' => 30,
                't' => 40,
                _ => 0,
            };
            double value = Math.Round(n * Math.Pow(2, shift));
            if (value > long.MaxValue / 2) return false;
            bytes = (long)value;
            return true;
        }

        /// <summary>Eine Größe als Text für das Feld, den <see cref="TryParseSize"/> verlustfrei zurückliest: ganze Einheiten („5 MB“), sonst Byte.</summary>
        public static string SizeText(long bytes, CultureInfo c)
        {
            string[] units = [@"KB", @"MB", @"GB", @"TB"];
            for (int u = units.Length - 1; u >= 0; u--)
            {
                long unit = 1L << (10 * (u + 1));
                if (bytes >= unit && bytes % unit == 0) return (bytes / unit).ToString(c) + @" " + units[u];
            }
            return bytes.ToString(c);
        }

        /// <summary>Ein Tag als Text für das Feld (kurzes Datum der Kultur, z. B. „02.01.2026“).</summary>
        public static string DayText(DateTime day, CultureInfo c) => day.ToString(@"d", c);

        /// <summary>Ein Tag in der Schreibweise der Kultur (z. B. „02.01.2026“). Leer: true und null. Nicht lesbar: false.</summary>
        public static bool TryParseDay(string? text, CultureInfo c, out DateTime? day)
        {
            day = null;
            string t = (text ?? "").Trim();
            if (t.Length == 0) return true;
            if (!DateTime.TryParse(t, c, DateTimeStyles.AllowWhiteSpaces, out DateTime d)) return false;
            day = d.Date;
            return true;
        }

        /// <summary>Von/Bis eines Zeitraums bis heute (<paramref name="now"/>, lokal): heute, letzte 7 Tage, letzte 30 Tage, dieses Jahr.</summary>
        public static (DateTime From, DateTime To) Range(SearchPeriod p, DateTime now)
        {
            DateTime today = now.Date;
            return p switch
            {
                SearchPeriod.Today => (today, today),
                SearchPeriod.Last7Days => (today.AddDays(-6), today),
                SearchPeriod.Last30Days => (today.AddDays(-29), today),
                SearchPeriod.ThisYear => (new DateTime(today.Year, 1, 1), today),
                _ => throw new ArgumentOutOfRangeException(nameof(p)),
            };
        }

        /// <summary>Endungen aus Text wie „*.txt; .md, csv“ (ohne Stern und Punkt, jede einmal).</summary>
        public static IReadOnlyList<string> ParseExtensions(string? text)
        {
            var list = new List<string>();
            foreach (string raw in (text ?? "").Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries))
            {
                string e = raw.Trim().TrimStart('*').TrimStart('.');
                if (e.Length > 0 && !list.Contains(e, StringComparer.OrdinalIgnoreCase)) list.Add(e);
            }
            return list;
        }

        /// <summary>
        /// Größe, Datum und Typ als Kriterien (dieselbe Logik wie der Filter); keine Bedingung: null. Typ „Ordner“ =
        /// <see cref="FilterCriteria.FoldersOnly"/>.
        /// </summary>
        public static FilterCriteria? Criteria(long? minBytes, long? maxBytes, DateTime? from, DateTime? to, SearchType type, string? extensions)
        {
            IReadOnlyList<string>? exts = type switch
            {
                SearchType.Documents => DocumentExtensions,
                SearchType.Extensions => ParseExtensions(extensions) is { Count: > 0 } own ? own : null,
                _ => null,
            };
            var c = new FilterCriteria(exts, minBytes, maxBytes, from, to, null, type == SearchType.Folders ? true : null);
            return c.IsEmpty ? null : c;
        }

        /// <summary>Der Typ, den die Kriterien meinen (zum Füllen des Dialogs aus einer gespeicherten Suche).</summary>
        public static SearchType TypeOf(FilterCriteria? c)
        {
            if (c == null) return SearchType.All;
            if (c.FoldersOnly == true) return SearchType.Folders;
            if (c.Extensions is not { Count: > 0 } exts) return SearchType.All;
            return exts.SequenceEqual(DocumentExtensions, StringComparer.OrdinalIgnoreCase) ? SearchType.Documents : SearchType.Extensions;
        }

        /// <summary>Die eigenen Endungen als Text („txt; md“).</summary>
        public static string ExtensionsText(FilterCriteria? c) => c?.Extensions is { Count: > 0 } exts ? string.Join(@"; ", exts) : "";

        /// <summary>
        /// Hat <paramref name="folder"/> einen Index? F16: entschieden aus den Suchorten der Einstellungen im Speicher (kein Zugriff auf die
        /// Datenbank) – der Ordner liegt in einem Suchort und nicht in einem seiner Ausschlüsse.
        /// </summary>
        public static bool HasIndex(SearchSettings? s, string folder, StringComparer cmp)
        {
            if (s?.Locations == null || string.IsNullOrWhiteSpace(folder)) return false;
            foreach (SearchLocation l in s.Locations)
            {
                if (l == null || string.IsNullOrWhiteSpace(l.Path) || !FsPath.IsSameOrInside(l.Path, folder, cmp)) continue;
                if (l.Excluded?.Any(x => !string.IsNullOrWhiteSpace(x) && FsPath.IsSameOrInside(x, folder, cmp)) == true) continue;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Warum dieses Fenster den Index nicht ändern kann (übersetzt); null, wenn es ihn pflegt. M5: ist er hier gescheitert, steht dieser Grund
        /// da, nicht „ein anderes Fenster“ (F20).
        /// </summary>
        public static string? IndexWhyNot(IIndexControl? c) => c switch
        {
            null => L.T("In diesem Fenster gibt es keinen Suchindex."),
            { Failure: { } why } => why,
            { Ready: false } => L.T("Der Suchindex wird gerade geöffnet."),
            { IsWriter: false } => L.T("Der Index wird von einem anderen ai.TRI-Fenster gepflegt."),
            _ => null,
        };

        /// <summary>Der Suchort, in dessen Ausschlüssen <paramref name="folder"/> liegt (aus den Einstellungen im Speicher); null, wenn keiner.</summary>
        public static string? ExcludingLocation(SearchSettings? s, string folder, StringComparer cmp)
        {
            if (s?.Locations == null || string.IsNullOrWhiteSpace(folder)) return null;
            foreach (SearchLocation l in s.Locations)
            {
                if (l == null || string.IsNullOrWhiteSpace(l.Path) || !FsPath.IsSameOrInside(l.Path, folder, cmp)) continue;
                if (l.Excluded?.Any(x => !string.IsNullOrWhiteSpace(x) && FsPath.IsSameOrInside(x, folder, cmp)) == true) return l.Path;
            }
            return null;
        }

        /// <summary>
        /// Einmaliger Hinweis beim Start: die Archivwurzeln der Belegeingang-Jobs (<see cref="InboxJob.ArchiveRoot"/>), die noch nicht durchsuchbar
        /// sind – in keinem Suchort und in keinem Ausschluss eines Suchorts (dort entsteht kein eigener Suchort, die Ausnahme bleibt). Je Ordner
        /// einmal (in der Reihenfolge der Jobs), leere und unvollständige Pfade nicht. Nur Speicher.
        /// </summary>
        public static IReadOnlyList<string> UnsearchedArchives(SearchSettings? s, IEnumerable<JobDefinition> jobs, StringComparer cmp)
        {
            ArgumentNullException.ThrowIfNull(jobs);
            var list = new List<string>();
            foreach (InboxJob job in jobs.OfType<InboxJob>())
            {
                string root = (job.ArchiveRoot ?? "").Trim();
                if (root.Length == 0 || !FsPath.IsFullyQualified(root)) continue;
                root = FsPath.Normalize(root);
                if (HasIndex(s, root, cmp) || ExcludingLocation(s, root, cmp) != null || list.Contains(root, cmp)) continue;
                list.Add(root);
            }
            return list;
        }

        /// <summary>
        /// Warum „Für diesen Ordner einen Index anlegen“ für <paramref name="folder"/> nicht geht; null = geht. Erst der Grund des Fensters
        /// (<see cref="IndexWhyNot"/>), dann: der Ordner liegt in einem Ausschluss eines Suchorts – kein zweiter, verschachtelter Suchort, die
        /// Ausnahme bleibt.
        /// </summary>
        public static string? CreateIndexWhyNot(IIndexControl? c, SearchSettings? s, string folder, StringComparer cmp)
            => IndexWhyNot(c) ?? (ExcludingLocation(s, folder, cmp) is { } location
                ? L.F("Dieser Ordner ist im Suchort „{0}“ ausgeschlossen – die Ausnahme bleibt bestehen, hier entsteht kein eigener Index.", location)
                : null);

        /// <summary>Der Grund einer Lücke als Überschrift der Lückenliste.</summary>
        public static string ReasonText(GapReason r) => r switch
        {
            GapReason.NoTextLayer => L.T("Scan ohne Textebene"),
            GapReason.NoTextFound => L.T("Scan, Text erkannt – keiner gefunden"),
            GapReason.Protected => L.T("verschlüsselt/geschützt"),
            GapReason.TooLarge => L.T("zu groß"),
            GapReason.Unsupported => L.T("Format nicht unterstützt"),
            GapReason.Unreadable => L.T("nicht lesbar"),
            GapReason.Unreachable => L.T("Ort nicht erreichbar"),
            GapReason.IndexIncomplete => L.T("Index noch unvollständig"),
            _ => r.ToString(),
        };

        /// <summary>Text der Lückenzeile unter dem Suchergebnis.</summary>
        public static string GapLine(int count) => count == 1 ? L.T("1 Datei nicht durchsucht") : L.F("{0} Dateien nicht durchsucht", count);

        /// <summary>S4-R28: Orte, an denen Everything anderes kannte als der Ordner selbst und die deshalb selbst durchlaufen wurden.</summary>
        public static string MismatchLine(IReadOnlyList<string> dirs)
            => L.F("Everything kannte {0} anders – dort selbst durchsucht", Format.Names(dirs.Select(FsPath.Name).ToList(), 3));

        /// <summary>Der Ort einer Suche für die Kopfzeile: der Ordner, „alle Suchorte“ bzw. die Namen der markierten Ordner.</summary>
        public static string WhereText(SearchQuery q) => q.Where switch
        {
            SearchWhere.AllLocations => L.T("alle Suchorte"),
            SearchWhere.MarkedFolders => Format.Names(q.Folders.Select(FsPath.Name).ToList(), 3),
            _ => q.Folders.Count > 0 ? q.Folders[0] : "",
        };

        /// <summary>Dauer für die Kopfzeile: „0,4 s“, „12 s“, „1:05 min“.</summary>
        public static string Duration(TimeSpan t, CultureInfo c)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            if (t.TotalSeconds < 10) return t.TotalSeconds.ToString(@"0.0", c) + @" s";
            if (t.TotalSeconds < 60) return ((int)t.TotalSeconds).ToString(c) + @" s";
            return ((int)t.TotalMinutes).ToString(c) + @":" + t.Seconds.ToString(@"00", c) + @" min";
        }

        /// <summary>„1 Treffer“ / „{0} Treffer“.</summary>
        public static string HitsText(int hits, CultureInfo c) => hits == 1 ? L.T("1 Treffer") : L.F("{0} Treffer", hits.ToString(@"N0", c));

        /// <summary>
        /// Kopfzeile des Suchergebnisses: „{Begriff} · {Ort} · {mit Index|ohne Index} · {Dauer} · {n} Treffer“, im Lauf „sucht …“ statt der Dauer.
        /// Fertig, aber nicht vollständig (Hinweise zum Lauf, abgebrochen): „unvollständig“ – nie als vollständig ausgegeben. Kamen Namen über
        /// Everything (S4-R28), steht das dahinter.
        /// </summary>
        public static string Header(string term, SearchQuery q, bool usedIndex, TimeSpan elapsed, int hits, bool running, bool incomplete,
            bool everything, CultureInfo c)
        {
            var parts = new List<string>(7) { term, WhereText(q), usedIndex ? L.T("mit Index") : L.T("ohne Index") };
            parts.Add(running ? L.T("sucht …") : Duration(elapsed, c));
            parts.Add(HitsText(hits, c));
            if (incomplete && !running) parts.Add(L.T("unvollständig"));
            if (everything) parts.Add(L.T("Namen über Everything – dessen Ausschlüsse gelten"));
            return string.Join(@" · ", parts.Where(p => p.Length > 0));
        }

        /// <summary>Eine Suche in einer Zeile (Liste der zuletzt benutzten Suchen): Text, Name, Merkmale, Ort.</summary>
        public static string Describe(SearchQuery q, CultureInfo c)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(q.Text)) parts.Add(q.Text.Trim());
            if (!string.IsNullOrWhiteSpace(q.Name)) parts.Add(L.F("Name: {0}", q.Name.Trim()));
            if (q.Criteria is { IsEmpty: false } crit) parts.Add(crit.Describe(c));
            parts.Add(WhereText(q));
            if (!q.UseIndex) parts.Add(L.T("ohne Index"));
            return string.Join(@" · ", parts.Where(p => p.Length > 0));
        }
    }
}
