using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Zerlegt Namen aus dem Archiv nach dem Schema der Vorlage („Absender - Betreff - Datum“, Belegeingang-Konzept 5.5, 5.7). Der Trenner
    /// steht in der Vorlage zwischen dem ersten und zweiten Baustein (Vorgabe „ - “).
    /// </summary>
    public static class SchemaNameParser
    {
        const string DefaultSeparator = " - ";

        /// <summary>
        /// Absender = Teil vor dem ersten Trenner, Datum = letzter Teil, wenn er <c>yyMMdd</c>, <c>yyyyMMdd</c> oder <c>yyyy</c> ist (und ein
        /// wirkliches Datum bzw. ein Jahr von 1900 bis 2100), Betreff = der Rest dazwischen samt inneren Trennern. <c>YearOnly</c>: nur das Jahr
        /// stand da (Datum = 1. Januar). Ohne Trenner im Namen wird nichts erkannt; fehlende Teile sind null. Zweistellige Jahre: 00–69 = 20xx,
        /// sonst 19xx.
        /// </summary>
        public static (string? Sender, string? Subject, DateOnly? Date, bool YearOnly) Parse(string nameWithoutExt, string template)
        {
            string sep = SeparatorOf(template);
            string[] parts = (nameWithoutExt ?? "").Split(sep, StringSplitOptions.None);
            if (parts.Length < 2) return (null, null, null, false);
            DateOnly? date = null;
            bool yearOnly = false;
            int end = parts.Length;
            if (parts.Length >= 2 && TryDate(parts[^1].Trim(), out DateOnly d, out yearOnly))
            {
                date = d;
                end--;
            }
            string? sender = Clean(parts[0]);
            string? subject = end > 1 ? Clean(string.Join(sep, parts[1..end])) : null;
            return (sender, subject, date, date != null && yearOnly);
        }

        /// <summary>
        /// Name ohne Endung: nur eine echte Endung fällt weg (bis fünf Zeichen, Buchstaben und Ziffern, nicht nur Ziffern, ohne Leerzeichen) –
        /// „Bescheid 1.1.2022“ behält seine Punkte.
        /// </summary>
        public static string StripExtension(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return "";
            string ext = Path.GetExtension(fileName);
            if (ext.Length < 2 || ext.Length > 6) return fileName;
            string e = ext.Substring(1);
            if (!e.All(char.IsLetterOrDigit) || e.All(char.IsDigit)) return fileName;
            return fileName.Substring(0, fileName.Length - ext.Length);
        }

        static string? Clean(string s)
        {
            string t = s.Trim();
            return t.Length == 0 ? null : t;
        }

        /// <summary>Der Text zwischen dem ersten und zweiten Baustein der Vorlage; fehlt er oder ist er leer: „ - “.</summary>
        static string SeparatorOf(string template)
        {
            if (string.IsNullOrEmpty(template)) return DefaultSeparator;
            int close = template.IndexOf('}');
            if (close < 0) return DefaultSeparator;
            int open = template.IndexOf('{', close + 1);
            if (open < 0 || open == close + 1) return DefaultSeparator;
            string sep = template.Substring(close + 1, open - close - 1);
            return sep.Contains('{') || sep.Contains('}') ? DefaultSeparator : sep;
        }

        static bool TryDate(string s, out DateOnly date, out bool yearOnly)
        {
            date = default;
            yearOnly = false;
            if (s.Length is not (4 or 6 or 8) || !s.All(c => c is >= '0' and <= '9')) return false;
            if (s.Length == 4)
            {
                int y = int.Parse(s, CultureInfo.InvariantCulture);
                if (y < 1900 || y > 2100) return false;
                date = new DateOnly(y, 1, 1);
                yearOnly = true;
                return true;
            }
            int year, month, day;
            if (s.Length == 6)
            {
                int yy = int.Parse(s.AsSpan(0, 2), CultureInfo.InvariantCulture);
                year = yy <= 69 ? 2000 + yy : 1900 + yy;
                month = int.Parse(s.AsSpan(2, 2), CultureInfo.InvariantCulture);
                day = int.Parse(s.AsSpan(4, 2), CultureInfo.InvariantCulture);
            }
            else
            {
                year = int.Parse(s.AsSpan(0, 4), CultureInfo.InvariantCulture);
                month = int.Parse(s.AsSpan(4, 2), CultureInfo.InvariantCulture);
                day = int.Parse(s.AsSpan(6, 2), CultureInfo.InvariantCulture);
                if (year < 1900 || year > 2100) return false;
            }
            if (month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)) return false;
            date = new DateOnly(year, month, day);
            return true;
        }
    }
}
