using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Rangfolge der Befehlspalette: Treffer im Namen zählen voll, Treffer in den Suchwörtern etwas weniger
    /// (<see cref="FuzzyMatch.Score(string, string, string?)"/>); ein gefährlicher Befehl (<see cref="CommandDef.Dangerous"/>) steht bei
    /// vergleichbarem Wert hinter dem harmlosen. Gleich Gewertete: zuerst harmlose, dann die zuletzt benutzten, dann nach Name.
    /// </summary>
    public static class PaletteRanking
    {
        /// <summary>Abzug für gefährliche Befehle: größer als der Abstand zwischen Namens- und Suchwort-Präfixtreffer.</summary>
        public const int DangerPenalty = 40;

        /// <summary>Gefilterte und geordnete Befehle; leerer Suchtext: zuletzt benutzte zuerst, der Rest in seiner Reihenfolge.</summary>
        public static List<T> Filter<T>(IReadOnlyList<T> all, string query, IReadOnlyList<string> recent,
            Func<T, string> id, Func<T, string> name, Func<T, string> keywords, Func<T, bool> dangerous, IComparer<string> byName)
        {
            int Rank(T item)
            {
                string i = id(item);
                for (int k = 0; k < recent.Count; k++)
                    if (recent[k] == i) return k;
                return int.MaxValue;
            }

            if (string.IsNullOrWhiteSpace(query)) return all.OrderBy(Rank).ToList();   // stabil: der Rest bleibt in Reihenfolge
            return all
                .Select(p => (Item: p, Score: FuzzyMatch.Score(query, name(p), keywords(p))))
                .Where(h => h.Score != null)
                .Select(h => (h.Item, Score: h.Score!.Value - (dangerous(h.Item) ? DangerPenalty : 0)))
                .OrderByDescending(h => h.Score)
                .ThenBy(h => dangerous(h.Item) ? 1 : 0)
                .ThenBy(h => Rank(h.Item))
                .ThenBy(h => name(h.Item), byName)
                .Select(h => h.Item)
                .ToList();
        }
    }
}
