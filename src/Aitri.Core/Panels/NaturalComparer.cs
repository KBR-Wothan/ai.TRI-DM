using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Aitri
{
    /// <summary>Natürliche Sortierung ohne Groß-/Kleinschreibung: "Datei 2" kommt vor "Datei 10".</summary>
    public sealed class NaturalComparer : IComparer<string>
    {
        // Heiße Vergleichsmethode: sofort voll optimiert übersetzen (ReadyToRun-Code wäre beim ersten Sortieren langsamer).
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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

        static bool IsDigit(char c) => c >= '0' && c <= '9';
    }
}
