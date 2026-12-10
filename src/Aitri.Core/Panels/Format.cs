using System;
using System.Globalization;

namespace Aitri
{
    /// <summary>Anzeigeformate der Liste.</summary>
    public static class Format
    {
        static readonly string[] Units = { "KB", "MB", "GB", "TB", "PB", "EB" };

        /// <summary>"0 B", "999 B", "1,2 KB" – Basis 1024, eine Nachkommastelle ab KB.</summary>
        public static string Size(long bytes, CultureInfo c)
        {
            if (bytes < 1024) return (bytes < 0 ? 0 : bytes).ToString(c) + " B";
            double v = bytes;
            int u = -1;
            do { v /= 1024; u++; } while (Math.Round(v, 1) >= 1024 && u < Units.Length - 1);
            return v.ToString("0.0", c) + " " + Units[u];
        }

        /// <summary>Nur der Tag eines lokalen Datums: "09.12.2026" (de) bzw. "2026-12-09" (sonst).</summary>
        public static string Day(DateTime local, CultureInfo c)
            => local.ToString(c.TwoLetterISOLanguageName == @"de" ? @"dd.MM.yyyy" : @"yyyy-MM-dd", CultureInfo.InvariantCulture);

        /// <summary>Lokale Zeit: "09.12.2026 14:02" (de) bzw. "2026-12-09 14:02" (sonst).</summary>
        public static string Date(DateTime utc, CultureInfo c)
        {
            var local = utc.Kind == DateTimeKind.Local ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();
            return local.ToString(c.TwoLetterISOLanguageName == "de" ? "dd.MM.yyyy HH:mm" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }
    }
}
