using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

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

        /// <summary>Kurzes Datum für schmale Spalten (nur der Tag, Ortszeit wie <see cref="Date"/>): "09.12.26" (de) bzw. "26-12-09" (sonst).</summary>
        public static string ShortDate(DateTime utc, CultureInfo c)
        {
            var local = utc.Kind == DateTimeKind.Local ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();
            return local.ToString(c.TwoLetterISOLanguageName == "de" ? @"dd.MM.yy" : @"yy-MM-dd", CultureInfo.InvariantCulture);
        }

        /// <summary>Höchstlänge eines Namens in Dialogen und im Kopf des Rechtsklickmenüs (<see cref="Shorten"/>).</summary>
        public const int ShortNameMax = 60;

        /// <summary>
        /// Kürzt einen langen Namen für die Anzeige auf höchstens <paramref name="max"/> Zeichen: Anfang, „…“, Endung (z. B. „Jahresabschl….pdf“).
        /// Die Endung bleibt, solange sie höchstens die halbe Grenze lang ist, sonst nur Anfang und „…“. Kurze Namen bleiben, wie sie
        /// sind; ein Ersatzzeichenpaar (Emoji) wird nicht geteilt.
        /// </summary>
        public static string Shorten(string name, int max = ShortNameMax)
        {
            if (max < 2) max = 2;
            if (name.Length <= max) return name;
            int dot = name.LastIndexOf('.');
            string ext = dot > 0 && name.Length - dot <= max / 2 ? name[dot..] : "";
            int keep = max - 1 - ext.Length;
            if (keep > 0 && char.IsHighSurrogate(name[keep - 1])) keep--;
            return name[..keep] + "…" + ext;
        }

        /// <summary>
        /// Namen für Dialoge: bis zu <paramref name="max"/> Namen (jeder höchstens <see cref="ShortNameMax"/> Zeichen, <see cref="Shorten"/>),
        /// mit Komma getrennt; sind es mehr, folgt „und {n} weitere“ (Einzahl „und 1 weiteres“, Ruling R27). Arbeitet nur mit den übergebenen
        /// Namen, kein Dateizugriff.
        /// </summary>
        public static string Names(IReadOnlyList<string> names, int max = 5)
        {
            if (max < 1) max = 1;
            if (names.Count <= max) return string.Join(", ", names.Select(n => Shorten(n)));
            string head = string.Join(", ", names.Take(max).Select(n => Shorten(n)));
            int rest = names.Count - max;
            return rest == 1 ? L.F("{0} und 1 weiteres", head) : L.F("{0} und {1} weitere", head, rest);
        }

        /// <summary>„1 Ordner, 2 Dateien“: nur Teile ungleich 0, Einzahl und Mehrzahl als eigene Texte (Ruling R27); leer, wenn beides 0 ist.</summary>
        public static string Counts(int files, int folders)
        {
            var parts = new List<string>(2);
            if (folders > 0) parts.Add(folders == 1 ? L.T("1 Ordner") : L.F("{0} Ordner", folders));
            if (files > 0) parts.Add(files == 1 ? L.T("1 Datei") : L.F("{0} Dateien", files));
            return string.Join(", ", parts);
        }
    }
}
