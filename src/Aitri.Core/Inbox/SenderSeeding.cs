using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Aitri
{
    /// <summary>
    /// Eine Gruppe ähnlicher Schreibweisen eines Absenders im Archiv: jede Schreibweise mit der Zahl der Dateien (häufigste zuerst) und der
    /// Vorschlag für die Kurzform (die häufigste Schreibweise).
    /// </summary>
    public sealed record SenderGroup(IReadOnlyList<(string Spelling, int Count)> Spellings, string Suggested);

    /// <summary>
    /// Erstbefüllung der Absenderliste aus dem Archiv (Konzept 5.6): die Absender aus den Namen mit Häufigkeit, ähnliche Schreibweisen zu
    /// Gruppen zusammengefasst. Im Archiv wird dabei nichts umbenannt.
    /// <para>Zwei Schreibweisen gehören zusammen, wenn sie ohne Groß-/Kleinschreibung, Akzente, Leerraum und Satzzeichen gleich sind oder sich
    /// um höchstens einen Schritt unterscheiden (Einfügen, Löschen, Ersetzen, Vertauschen zweier Nachbarn: Damerau-Levenshtein, in der Form
    /// „optimal string alignment“) – ab 10 Zeichen (der kürzeren, so verglichenen Schreibweise) um höchstens zwei. Verglichen wird mit der
    /// häufigsten Schreibweise der Gruppe, nicht Glied um Glied: Ketten ähnlicher Namen ziehen keine fremden Absender hinein.</para>
    /// </summary>
    public static class SenderSeeding
    {
        const int LongFrom = 10;

        public static IReadOnlyList<SenderGroup> Groups(ArchiveIndex index)
        {
            ArgumentNullException.ThrowIfNull(index);
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (ArchiveFile f in index.Files)
            {
                if (string.IsNullOrWhiteSpace(f.Sender)) continue;
                string s = f.Sender.Trim();
                counts[s] = counts.GetValueOrDefault(s) + 1;
            }

            // häufigste zuerst, bei Gleichstand alphabetisch (damit das Ergebnis nicht von der Reihenfolge der Dateien abhängt)
            var spellings = counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => (Spelling: kv.Key, Count: kv.Value, Key: SenderKey(kv.Key))).ToList();
            var groups = new List<(string Key, List<(string Spelling, int Count)> Members)>();
            foreach (var s in spellings)
            {
                if (s.Key.Length == 0) continue;
                int at = groups.FindIndex(g => Similar(g.Key, s.Key));
                if (at < 0) groups.Add((s.Key, new List<(string, int)> { (s.Spelling, s.Count) }));
                else groups[at].Members.Add((s.Spelling, s.Count));
            }
            return groups
                .Select(g => new SenderGroup(g.Members, g.Members[0].Spelling))
                .OrderByDescending(g => g.Spellings.Sum(x => x.Count))
                .ThenBy(g => g.Suggested, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>Vergleichsschlüssel: klein, ohne Akzente, nur Buchstaben und Ziffern.</summary>
        internal static string SenderKey(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string d = s.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(d.Length);
            foreach (char c in d)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        static bool Similar(string a, string b)
        {
            if (a == b) return true;
            int max = Math.Min(a.Length, b.Length) >= LongFrom ? 2 : 1;
            return Distance(a, b, max) <= max;
        }

        /// <summary>Damerau-Levenshtein (OSA); bricht ab (Ergebnis &gt; <paramref name="max"/>), sobald der Abstand sicher zu groß ist.</summary>
        internal static int Distance(string a, string b, int max)
        {
            if (Math.Abs(a.Length - b.Length) > max) return max + 1;
            int n = a.Length, m = b.Length;
            int[] prev2 = new int[m + 1], prev = new int[m + 1], cur = new int[m + 1];
            for (int j = 0; j <= m; j++) prev[j] = j;
            int prevMin = 0;   // kleinster Wert der Zeile davor (eine Vertauschung greift zwei Zeilen zurück)
            for (int i = 1; i <= n; i++)
            {
                cur[0] = i;
                int rowMin = cur[0];
                for (int j = 1; j <= m; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    int v = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + cost);
                    if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) v = Math.Min(v, prev2[j - 2] + 1);
                    cur[j] = v;
                    if (v < rowMin) rowMin = v;
                }
                if (rowMin > max && prevMin > max) return max + 1;
                prevMin = rowMin;
                (prev2, prev, cur) = (prev, cur, prev2);
            }
            return prev[m];
        }
    }
}
