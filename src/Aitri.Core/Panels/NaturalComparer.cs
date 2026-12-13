using System;
using System.Collections.Generic;

namespace Aitri
{
    /// <summary>Natürliche Sortierung ohne Groß-/Kleinschreibung: "Datei 2" kommt vor "Datei 10".</summary>
    public sealed class NaturalComparer : IComparer<string>
    {
        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;
            int i = 0, j = 0;
            while (i < x.Length && j < y.Length)
            {
                char a = x[i], b = y[j];
                if (IsDigit(a) && IsDigit(b))
                {
                    int si = i, sj = j;
                    while (si < x.Length && x[si] == '0') si++;
                    while (sj < y.Length && y[sj] == '0') sj++;
                    int ei = si, ej = sj;
                    while (ei < x.Length && IsDigit(x[ei])) ei++;
                    while (ej < y.Length && IsDigit(y[ej])) ej++;
                    int li = ei - si, lj = ej - sj;
                    if (li != lj) return li < lj ? -1 : 1;
                    for (; si < ei; si++, sj++)
                        if (x[si] != y[sj]) return x[si] < y[sj] ? -1 : 1;
                    i = ei; j = ej;
                    continue;
                }
                if (a != b)
                {
                    char ua = char.ToUpperInvariant(a), ub = char.ToUpperInvariant(b);
                    if (ua != ub) return ua < ub ? -1 : 1;
                }
                i++; j++;
            }
            int restX = x.Length - i, restY = y.Length - j;
            return restX == restY ? 0 : restX < restY ? -1 : 1;
        }

        /// <summary>
        /// Ein Schlüssel, dessen ordinaler Vergleich (<see cref="string.CompareOrdinal(string, string)"/>) dasselbe Vorzeichen hat wie
        /// <see cref="Compare"/> der beiden Texte – einmal berechnet, macht er das Sortieren vieler Einträge billig (flache Ansicht, Konzept 5.8).
        /// Jedes Zeichen in Großschreibung (<see cref="char.ToUpperInvariant"/>); eine Ziffernfolge wird zu „0“ (gegenüber jedem anderen Zeichen
        /// steht sie so wie jede Ziffer), ihrer Länge ohne führende Nullen als ein Zeichen und den Ziffern ohne führende Nullen – erst entscheidet
        /// die Länge, dann die Ziffern, und „007“ gleicht „7“.
        /// </summary>
        public static string SortKey(string s)
        {
            ArgumentNullException.ThrowIfNull(s);
            var sb = new System.Text.StringBuilder(s.Length + 4);
            int i = 0;
            while (i < s.Length)
            {
                char c = s[i];
                if (IsDigit(c))
                {
                    int si = i;
                    while (si < s.Length && s[si] == '0') si++;
                    int ei = si;
                    while (ei < s.Length && IsDigit(s[ei])) ei++;
                    sb.Append('0').Append((char)(ei - si)).Append(s, si, ei - si);
                    i = ei;
                    continue;
                }
                sb.Append(char.ToUpperInvariant(c));
                i++;
            }
            return sb.ToString();
        }

        static bool IsDigit(char c) => c >= '0' && c <= '9';
    }
}
