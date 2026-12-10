using System;
using System.Collections.Generic;
using System.Globalization;

namespace Aitri
{
    /// <summary>
    /// Kriterienfilter einer Ordneransicht (<see cref="DirectoryView.SetCriteria"/>), z. B. aus der Befehlspalette in Alltagssprache. Alle
    /// gesetzten Bedingungen gelten zugleich (UND); null heißt „keine Bedingung“.
    /// <list type="bullet">
    /// <item><see cref="Extensions"/>: Endungen ohne Punkt, ohne Groß/Klein; auch mehrteilige („tar.gz“). Ein Name wie „.gitignore“ hat keine.</item>
    /// <item><see cref="MinBytes"/>/<see cref="MaxBytes"/>: Größe in Byte, jeweils einschließlich.</item>
    /// <item><see cref="ModifiedFrom"/>/<see cref="ModifiedTo"/>: lokale Datumswerte (nur der Tag zählt), Bis einschließlich des ganzen Tages.</item>
    /// <item><see cref="NameContains"/>: Teil des Namens, ohne Groß/Klein.</item>
    /// <item><see cref="FoldersOnly"/>: null = die Kriterien meinen nur Dateien, Ordner bleiben sichtbar; true = nur Ordner; false = nur Dateien.
    /// Größe und Endung gelten nur für Dateien, Name und Datum mit „nur Ordner“ auch für Ordner.</item>
    /// </list>
    /// </summary>
    public sealed record FilterCriteria(IReadOnlyList<string>? Extensions, long? MinBytes, long? MaxBytes, DateTime? ModifiedFrom,
        DateTime? ModifiedTo, string? NameContains, bool? FoldersOnly)
    {
        /// <summary>Keine einzige Bedingung gesetzt.</summary>
        public bool IsEmpty => Extensions is not { Count: > 0 } && MinBytes == null && MaxBytes == null && ModifiedFrom == null
            && ModifiedTo == null && string.IsNullOrEmpty(NameContains) && FoldersOnly == null;

        /// <summary>Ist der Eintrag gemeint (zum Markieren)? Ordner nur mit „nur Ordner“.</summary>
        public bool Selects(FileEntry e)
        {
            if (e.IsDir != (FoldersOnly == true)) return false;
            if (!string.IsNullOrEmpty(NameContains) && !e.Name.Contains(NameContains, StringComparison.OrdinalIgnoreCase)) return false;
            if (ModifiedFrom != null || ModifiedTo != null)
            {
                DateTime local = (e.ModifiedUtc.Kind == DateTimeKind.Local ? e.ModifiedUtc : DateTime.SpecifyKind(e.ModifiedUtc, DateTimeKind.Utc)).ToLocalTime();
                if (ModifiedFrom is { } from && local < from.Date) return false;
                if (ModifiedTo is { } to && to.Date < DateTime.MaxValue.Date && local >= to.Date.AddDays(1)) return false;
            }
            if (e.IsDir) return true;
            if (MinBytes is { } min && e.Size < min) return false;
            if (MaxBytes is { } max && e.Size > max) return false;
            return Extensions is not { Count: > 0 } exts || HasExtension(e.Name, exts);
        }

        /// <summary>Bleibt der Eintrag im Filter sichtbar? Ordner immer, außer <see cref="FoldersOnly"/> ist gesetzt.</summary>
        public bool Shows(FileEntry e) => (e.IsDir && FoldersOnly == null) || Selects(e);

        static bool HasExtension(string name, IReadOnlyList<string> exts)
        {
            foreach (string ext in exts)
                if (ext.Length > 0 && name.Length > ext.Length + 1 && name[name.Length - ext.Length - 1] == '.'
                    && name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        /// <summary>Kurz für die Statuszeile und die Vorschau der Palette, z. B. „*.pdf, ≥ 5 MB, ab 02.12.2026“.</summary>
        public string Describe(CultureInfo c)
        {
            var parts = new List<string>();
            if (FoldersOnly is { } folders) parts.Add(folders ? L.T("nur Ordner") : L.T("nur Dateien"));
            if (Extensions is { Count: > 0 } exts) parts.Add(@"*." + string.Join(@";*.", exts));
            if (!string.IsNullOrEmpty(NameContains)) parts.Add(L.F("Name enthält „{0}“", NameContains));
            if (MinBytes is { } min) parts.Add(@"≥ " + SizeText(min, c));
            if (MaxBytes is { } max) parts.Add(@"≤ " + SizeText(max, c));
            if (ModifiedFrom is { } from) parts.Add(L.F("ab {0}", Format.Day(from, c)));
            if (ModifiedTo is { } to) parts.Add(L.F("bis {0}", Format.Day(to, c)));
            return string.Join(@", ", parts);
        }

        /// <summary>Ganze Einheiten ohne Nachkommastelle („5 MB“), sonst wie in der Liste („1,5 KB“).</summary>
        static string SizeText(long bytes, CultureInfo c)
        {
            string[] units = [@"KB", @"MB", @"GB", @"TB"];
            for (int u = units.Length - 1; u >= 0; u--)
            {
                long unit = 1L << (10 * (u + 1));
                if (bytes >= unit && bytes % unit == 0) return (bytes / unit).ToString(c) + " " + units[u];
            }
            return Format.Size(bytes, c);
        }
    }
}
