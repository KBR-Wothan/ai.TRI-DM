using System;
using System.Collections.Generic;

namespace Aitri
{
    /// <summary>
    /// Wie ähnlich sich zwei Dateien nach Name und Ort sind (0 … 1), für die Paarung der Verschobenen (Konzept 5.5):
    /// <c>0,7 × (1 − Levenshtein(Name ohne Endung, klein) / max(Länge)) + 0,3 × (gemeinsame Ordnersegmente / max(Segmentzahl))</c>.
    /// Ordnersegmente: die Ordner des relativen Pfads (ohne den Dateinamen), ohne Groß-/Kleinschreibung, jedes höchstens einmal gezählt; liegen
    /// beide direkt im Hauptordner, gilt der Ort als gleich (1).
    /// </summary>
    public static class NameSimilarity
    {
        public static double Score(string leftRel, string rightRel)
        {
            ArgumentNullException.ThrowIfNull(leftRel);
            ArgumentNullException.ThrowIfNull(rightRel);
            string[] l = leftRel.Split(FsPath.Separator), r = rightRel.Split(FsPath.Separator);
            string a = Stem(l[^1]), b = Stem(r[^1]);
            int longest = Math.Max(a.Length, b.Length);
            double name = longest == 0 ? 1 : 1 - (double)Levenshtein(a, b) / longest;

            int folders = Math.Max(l.Length, r.Length) - 1;
            double place;
            if (folders == 0) place = 1;
            else
            {
                var right = new List<string>(r.Length - 1);
                for (int i = 0; i < r.Length - 1; i++) right.Add(r[i]);
                int common = 0;
                for (int i = 0; i < l.Length - 1; i++)
                {
                    string seg = l[i];
                    int at = right.FindIndex(s => string.Equals(s, seg, StringComparison.OrdinalIgnoreCase));
                    if (at < 0) continue;
                    right.RemoveAt(at);   // jedes Segment höchstens einmal
                    common++;
                }
                place = (double)common / folders;
            }
            return 0.7 * name + 0.3 * place;
        }

        /// <summary>Name ohne Endung, klein (invariant).</summary>
        static string Stem(string name)
        {
            int dot = name.LastIndexOf('.');
            return (dot > 0 ? name.Substring(0, dot) : name).ToLowerInvariant();
        }

        /// <summary>Einfügen, Löschen, Ersetzen je 1 (zwei Zeilen Speicher).</summary>
        internal static int Levenshtein(string a, string b)
        {
            if (a.Length == 0) return b.Length;
            if (b.Length == 0) return a.Length;
            var prev = new int[b.Length + 1];
            var cur = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) prev[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                cur[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
                }
                (prev, cur) = (cur, prev);
            }
            return prev[b.Length];
        }
    }
}
