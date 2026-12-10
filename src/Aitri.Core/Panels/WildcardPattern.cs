using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Aitri
{
    /// <summary>
    /// Dateimuster wie "*.pdf;*.docx": <c>*</c> beliebig viele, <c>?</c> genau ein Zeichen, Groß-/Kleinschreibung egal. Ein Muster
    /// <c>*.*</c> heißt wie im Commander „alles“ – auch Namen ohne Endung (R23); andere Muster mit Punkt verlangen einen Punkt.
    /// </summary>
    public static class WildcardPattern
    {
        const string AllFiles = "*.*";

        public static bool IsMatch(string name, string patterns)
        {
            foreach (var raw in patterns.Split(';'))
            {
                var p = raw.Trim();
                if (p == AllFiles) return true;
                if (p.Length > 0 && Match(name, p)) return true;
            }
            return false;
        }

        /// <summary>
        /// Dieselben Muster als regulärer Ausdruck über den ganzen Namen (für das Suchfeld des Mehrfach-Umbenennens): trifft genau die Namen,
        /// die <see cref="IsMatch"/> trifft, wenn er ohne Beachtung der Groß-/Kleinschreibung benutzt wird. Ohne Muster trifft er nichts.
        /// </summary>
        public static string ToRegex(string patterns)
        {
            var parts = new List<string>();
            foreach (var raw in patterns.Split(';'))
            {
                var p = raw.Trim();
                if (p == AllFiles) return @"(?s)^.*\z";
                if (p.Length == 0) continue;
                var sb = new StringBuilder();
                foreach (char c in p) sb.Append(c switch { '*' => @".*", '?' => @".", _ => Regex.Escape(c.ToString()) });
                parts.Add(sb.ToString());
            }
            return parts.Count == 0 ? @"(?!)" : @"(?s)^(?:" + string.Join(@"|", parts) + @")\z";
        }

        static bool Match(string s, string p)
        {
            int si = 0, pi = 0, star = -1, mark = 0;
            while (si < s.Length)
            {
                if (pi < p.Length && p[pi] != '*' && (p[pi] == '?' || Eq(p[pi], s[si]))) { si++; pi++; }
                else if (pi < p.Length && p[pi] == '*') { star = pi++; mark = si; }
                else if (star >= 0) { pi = star + 1; si = ++mark; }
                else return false;
            }
            while (pi < p.Length && p[pi] == '*') pi++;
            return pi == p.Length;
        }

        static bool Eq(char a, char b) => a == b || char.ToUpperInvariant(a) == char.ToUpperInvariant(b);
    }
}
