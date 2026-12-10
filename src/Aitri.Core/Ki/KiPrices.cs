using System;
using System.Collections.Generic;

namespace Aitri
{
    /// <summary>
    /// Preis eines Modells in USD je 1 Mio. Tokens. Fehlt <see cref="CacheReadPerMTok"/>, kosten Cache-Lesetokens 10 % des Eingabepreises.
    /// Schlüssel in <see cref="KiSettings.Prices"/> ist die Modell-Id.
    /// </summary>
    public sealed record KiPrice(decimal InputPerMTok, decimal OutputPerMTok, decimal? CacheReadPerMTok = null);

    public static class KiPrices
    {
        /// <summary>Preisvorgaben (Stand 2026-11).</summary>
        public static Dictionary<string, KiPrice> Defaults() => new(StringComparer.Ordinal)
        {
            [@"claude-opus-5-5"] = new(4m, 20m, 0.20m),
            [@"claude-sonnet-5-5"] = new(2m, 10m, 0.10m),
            [@"claude-haiku-5-5"] = new(0.10m, 0.50m),
            [@"claude-fable-5-2"] = new(8m, 40m, 0.20m),
        };

        /// <summary>
        /// Preis eines Modells: genau seine Id, sonst die längste Id, von der es eine Fassung ist ("&lt;Id&gt;-…", z. B. ein datierter Stand) – sonst null.
        /// </summary>
        public static KiPrice? Find(IReadOnlyDictionary<string, KiPrice>? prices, string model)
        {
            if (prices == null || string.IsNullOrEmpty(model)) return null;
            if (prices.TryGetValue(model, out KiPrice? exact)) return exact;
            KiPrice? best = null;
            int bestLen = 0;
            foreach (var (id, price) in prices)
            {
                if (price == null || id.Length <= bestLen || model.Length <= id.Length || model[id.Length] != '-'
                    || !model.StartsWith(id, StringComparison.Ordinal)) continue;
                best = price;
                bestLen = id.Length;
            }
            return best;
        }

        /// <summary>Geschätzte Kosten in USD: Eingabe, Ausgabe und Cache-Lesen je zu ihrem Preis; Modell ohne Preis → null (nur Tokens).</summary>
        public static decimal? Cost(IReadOnlyDictionary<string, KiPrice>? prices, string model, KiUsage u)
        {
            if (Find(prices, model) is not { } p) return null;
            decimal cacheRead = p.CacheReadPerMTok ?? p.InputPerMTok * 0.1m;
            return (u.InputTokens * p.InputPerMTok + u.OutputTokens * p.OutputPerMTok + u.CacheReadTokens * cacheRead) / 1_000_000m;
        }
    }
}
