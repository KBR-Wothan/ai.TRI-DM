using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri
{
    public sealed record JumpHit(string Path, double Score, bool IsFavorite);

    /// <summary>Reihenfolge der Treffer beim Schnellsprung (Strg+G): Besuchsstatistik, Favoriten, Suchtext.</summary>
    public static class QuickJump
    {
        const double FavoriteBonus = 1000;
        const double LastSegmentFactor = 3;
        const double HalfLifeDays = 14;

        /// <summary>Basis = Anzahl × 0,5 hoch (Alter in Tagen / 14).</summary>
        internal static double Base(Visit v, DateTime nowUtc)
        {
            double days = Math.Max(0, (nowUtc - v.LastUtc).TotalDays);
            return v.Count * Math.Pow(0.5, days / HalfLifeDays);
        }

        public static IReadOnlyList<JumpHit> Rank(string query, VisitStore v, Favorites f, DateTime nowUtc, int max = 20)
        {
            string[] tokens = (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

            // je Pfad ein Eintrag: Besuch und Favorit zum selben Pfad ergeben einen Treffer
            var cmp = StringComparer.OrdinalIgnoreCase;
            var byPath = new Dictionary<string, (string Path, double Basis, bool Fav)>(cmp);
            foreach (var visit in v.All)
            {
                string key = FsPath.Normalize(visit.Path);
                double b = Base(visit, nowUtc);
                byPath[key] = byPath.TryGetValue(key, out var e) ? (e.Path, e.Basis + b, e.Fav) : (key, b, false);
            }
            foreach (var fav in f.Items)
            {
                if (string.IsNullOrWhiteSpace(fav.Path)) continue;
                string key = FsPath.Normalize(fav.Path);
                byPath[key] = byPath.TryGetValue(key, out var e) ? (e.Path, e.Basis, true) : (key, 0, true);
            }

            var hits = new List<JumpHit>();
            foreach (var (path, basis, fav) in byPath.Values)
            {
                if (!tokens.All(t => path.Contains(t, StringComparison.OrdinalIgnoreCase))) continue;
                double score = basis + (fav ? FavoriteBonus : 0);
                if (tokens.Length > 0 && FsPath.Name(path).Contains(tokens[^1], StringComparison.OrdinalIgnoreCase))
                    score *= LastSegmentFactor;
                hits.Add(new JumpHit(path, score, fav));
            }

            return hits
                .OrderByDescending(h => h.Score)
                .ThenBy(h => h.Path.Length)
                .ThenBy(h => h.Path, StringComparer.OrdinalIgnoreCase)
                .Take(Math.Max(0, max))
                .ToList();
        }
    }
}
