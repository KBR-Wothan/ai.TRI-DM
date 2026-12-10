using System;
using System.Collections.Generic;

namespace Aitri
{
    /// <summary>
    /// Unscharfe Suche für die Befehlspalette. Jedes Wort des Suchtexts muss in einem Wort des Texts vorkommen: als Wortanfang,
    /// als Teilstück oder – ab 4 Zeichen – mit höchstens einer Abweichung (ein vertauschtes Zeichenpaar, ein falsches, fehlendes
    /// oder überzähliges Zeichen) am Wortanfang. Wertung: Wortanfang &gt; Teilstück &gt; ungefähr; die Summe über alle Suchwörter.
    /// Gleich gewertete ordnet die Palette nach <see cref="CommandRegistry.Recent"/>.
    /// </summary>
    public static class FuzzyMatch
    {
        const int Prefix = 100;
        const int FirstWordBonus = 20;      // Treffer am Anfang des ganzen Texts
        const int WholeWordBonus = 10;      // Suchwort ist das ganze Wort
        const int Substring = 60;
        const int Approximate = 30;
        const int MinApproxLength = 4;
        // Treffer in den Suchwörtern (nicht im Namen): etwas weniger wert, ein Präfixtreffer gilt aber noch als guter Treffer
        const int KeywordPrefix = 90;
        const int KeywordWhole = 115;       // ganzes Suchwort: über einem Namenspräfix im 2. Wort (110), unter dem im 1. (120)
        const int KeywordSubstring = 50;
        const int KeywordApproximate = 25;

        /// <summary>Wertung (größer = besser) oder null, wenn der Text nicht passt. Ein leerer Suchtext passt mit 0.</summary>
        public static int? Score(string query, string text) => Score(query, text, null);

        /// <summary>
        /// Wie <see cref="Score(string, string)"/>, aber jedes Suchwort darf auch in den <paramref name="keywords"/> (durch Leerzeichen
        /// getrennte Wörter) treffen; solche Treffer zählen etwas weniger als im Text, ein Präfixtreffer gilt trotzdem als guter Treffer.
        /// </summary>
        public static int? Score(string query, string text, string? keywords)
        {
            var q = Words(query);
            if (q.Count == 0) return 0;
            var t = Words(text);
            var k = Words(keywords);
            int total = 0;
            foreach (string qw in q)
            {
                int best = 0;
                for (int i = 0; i < t.Count; i++) best = Math.Max(best, WordScore(qw, t[i], i == 0));
                foreach (string kw in k) best = Math.Max(best, KeywordScore(qw, kw));
                if (best == 0) return null;
                total += best;
            }
            return total;
        }

        /// <summary>
        /// Ist die Wertung mindestens so gut wie ein Präfixtreffer je Suchwort? Sonst gilt der Treffer als schwach (die Palette bietet dann
        /// zusätzlich die KI an).
        /// </summary>
        public static bool IsStrong(int score, string query) => score >= Prefix * Math.Max(1, Words(query).Count);

        /// <summary>
        /// Ist jedes Suchwort stark getroffen: im Namen mindestens als Präfix, oder als Präfix eines Suchworts? Prüft je Wort, nicht die
        /// Summe; ein Teilstück im Namen bleibt schwach (die Palette bietet dann zusätzlich die KI an).
        /// </summary>
        public static bool IsStrongMatch(string query, string text, string? keywords)
        {
            var q = Words(query);
            if (q.Count == 0) return false;
            var t = Words(text);
            var k = Words(keywords);
            foreach (string qw in q)
            {
                bool strong = false;
                for (int i = 0; i < t.Count && !strong; i++) strong = WordScore(qw, t[i], i == 0) >= Prefix;
                foreach (string kw in k) strong |= KeywordScore(qw, kw) >= KeywordPrefix;
                if (!strong) return false;
            }
            return true;
        }

        static int KeywordScore(string q, string w)
        {
            if (w == q) return KeywordWhole;
            if (w.StartsWith(q, StringComparison.Ordinal)) return KeywordPrefix;
            if (w.Contains(q, StringComparison.Ordinal)) return KeywordSubstring;
            if (q.Length >= MinApproxLength && NearPrefix(q, w)) return KeywordApproximate;
            return 0;
        }

        static int WordScore(string q, string w, bool first)
        {
            if (w.StartsWith(q, StringComparison.Ordinal))
                return Prefix + (first ? FirstWordBonus : 0) + (w.Length == q.Length ? WholeWordBonus : 0);
            if (w.Contains(q, StringComparison.Ordinal)) return Substring;
            if (q.Length >= MinApproxLength && NearPrefix(q, w)) return Approximate;
            return 0;
        }

        /// <summary>Weicht q um höchstens eins vom Anfang von w (gleich lang, ein Zeichen kürzer oder länger) ab?</summary>
        static bool NearPrefix(string q, string w)
        {
            for (int len = q.Length - 1; len <= q.Length + 1; len++)
                if (len <= w.Length && Distance(q, w.AsSpan(0, len)) <= 1) return true;
            return false;
        }

        /// <summary>Editierabstand mit Vertauschung benachbarter Zeichen (optimal string alignment).</summary>
        static int Distance(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
        {
            var d = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) d[0, j] = j;
            for (int i = 1; i <= a.Length; i++)
                for (int j = 1; j <= b.Length; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    int v = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                    if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) v = Math.Min(v, d[i - 2, j - 2] + 1);
                    d[i, j] = v;
                }
            return d[a.Length, b.Length];
        }

        /// <summary>Wörter in Kleinbuchstaben; alles außer Buchstaben und Ziffern trennt.</summary>
        static List<string> Words(string? s)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(s)) return list;
            int start = -1;
            for (int i = 0; i <= s.Length; i++)
            {
                bool part = i < s.Length && char.IsLetterOrDigit(s[i]);
                if (part && start < 0) start = i;
                else if (!part && start >= 0)
                {
                    list.Add(s.Substring(start, i - start).ToLowerInvariant());
                    start = -1;
                }
            }
            return list;
        }
    }
}
