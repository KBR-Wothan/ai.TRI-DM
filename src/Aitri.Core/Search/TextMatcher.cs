using System;
using System.Collections.Generic;
using System.Text;

namespace Aitri
{
    /// <summary>
    /// Prüft Dokumenttext gegen eine <see cref="TextQuery"/> und bildet den Ausschnitt für die Spalte „Fundstelle“ (Konzept 5.3) – dieselbe
    /// Prüfung mit und ohne Index (der Index liefert nur Kandidaten).
    /// <list type="bullet">
    /// <item>Vergleich ordinal ohne Groß/Klein (<see cref="StringComparison.OrdinalIgnoreCase"/>, F4): „ä“ ≠ „ae“. Der Text ist schon in
    /// Normalform C und ohne weiche Trennstriche (<see cref="IndexText"/>), die Anfrage ebenso (<see cref="TextQuery.Parse"/>).</item>
    /// <item>Wörter ab 3 Zeichen werden auch als Wortteil gefunden; kürzere nur als ganzes Wort (Nachbarzeichen kein Buchstabe und keine Ziffer) –
    /// auch am Anfang und Ende einer Phrase.</item>
    /// <item>Phrase = die Wörter in dieser Folge, getrennt von beliebigem Leerraum (Zeilenwechsel zählt wie ein Leerzeichen).</item>
    /// <item>Jeder Begriff gilt für das ganze Dokument (irgendeine Seite); eine Phrase muss auf einer Seite stehen.</item>
    /// </list>
    /// </summary>
    public static class TextMatcher
    {
        /// <summary>So viele Zeichen vor und nach dem ersten Treffer zeigt der Ausschnitt.</summary>
        public const int Context = 60;

        /// <summary>Erfüllt das Dokument (<paramref name="pages"/>) die Anfrage? Eine leere Anfrage erfüllt jedes.</summary>
        public static bool Matches(TextQuery q, IReadOnlyList<string> pages)
        {
            ArgumentNullException.ThrowIfNull(q);
            ArgumentNullException.ThrowIfNull(pages);
            foreach (IReadOnlyList<TextTerm> group in q.Groups)
            {
                bool any = false;
                foreach (TextTerm t in group)
                    if (Occurs(t, pages))
                    {
                        any = true;
                        break;
                    }
                // eine verneinte Gruppe hat genau einen Begriff: er darf nicht vorkommen
                bool negated = group.Count > 0 && group[0].Negated;
                if (any == negated) return false;
            }
            return true;
        }

        /// <summary>
        /// Ausschnitt um den ersten Treffer (früheste Seite, früheste Stelle eines nicht verneinten Begriffs): ±<see cref="Context"/> Zeichen,
        /// Leerraum zu je einem Leerzeichen zusammengefasst, „…“ wo abgeschnitten; <see cref="Snippet.Marks"/> sind alle Stellen aller nicht
        /// verneinten Begriffe darin. Seite (ab 1) nur bei <paramref name="paged"/> (PDF). Null, wenn kein Begriff vorkommt oder es keinen nicht
        /// verneinten gibt.
        /// </summary>
        public static Snippet? FirstSnippet(TextQuery q, IReadOnlyList<string> pages, bool paged)
        {
            ArgumentNullException.ThrowIfNull(q);
            ArgumentNullException.ThrowIfNull(pages);
            var terms = new List<TextTerm>(q.Positive);
            if (terms.Count == 0) return null;
            for (int p = 0; p < pages.Count; p++)
            {
                string text = pages[p] ?? "";
                int best = -1, bestLength = 0;
                foreach (TextTerm t in terms)
                {
                    int i = Find(text, t, 0, out int length);
                    if (i >= 0 && (best < 0 || i < best))
                    {
                        best = i;
                        bestLength = length;
                    }
                }
                if (best >= 0) return Build(text, best, bestLength, terms, paged ? p + 1 : null);
            }
            return null;
        }

        static bool Occurs(TextTerm t, IReadOnlyList<string> pages)
        {
            foreach (string page in pages)
                if (page != null && Find(page, t, 0, out _) >= 0) return true;
            return false;
        }

        /// <summary>Die erste Stelle von <paramref name="t"/> in <paramref name="text"/> ab <paramref name="from"/>; −1, wenn keine.</summary>
        internal static int Find(string text, TextTerm t, int from, out int length)
        {
            length = 0;
            string[] words = t.Phrase ? TextQuery.SplitWords(t.Text) : [t.Text];
            if (words.Length == 0 || words[0].Length == 0) return -1;
            bool firstShort = TextQuery.Runes(words[0]) < 3, lastShort = TextQuery.Runes(words[^1]) < 3;
            string first = words[0];
            for (int i = from; i <= text.Length - first.Length; i++)
            {
                i = text.IndexOf(first, i, StringComparison.OrdinalIgnoreCase);
                if (i < 0) return -1;
                if (firstShort && !BoundaryBefore(text, i)) continue;
                int pos = i + first.Length;
                bool ok = true;
                for (int w = 1; w < words.Length && ok; w++)
                {
                    int gap = pos;
                    while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++;
                    string word = words[w];
                    ok = pos > gap && pos + word.Length <= text.Length
                        && string.Compare(text, pos, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0;
                    pos += word.Length;
                }
                if (ok && lastShort && !BoundaryAfter(text, pos)) ok = false;
                if (!ok) continue;
                length = pos - i;
                return i;
            }
            return -1;
        }

        /// <summary>Vor <paramref name="i"/> steht kein Buchstabe und keine Ziffer.</summary>
        static bool BoundaryBefore(string text, int i)
            => i == 0 || System.Text.Rune.DecodeLastFromUtf16(text.AsSpan(0, i), out Rune r, out _) != System.Buffers.OperationStatus.Done
                || !Rune.IsLetterOrDigit(r);

        /// <summary>Ab <paramref name="i"/> steht kein Buchstabe und keine Ziffer.</summary>
        static bool BoundaryAfter(string text, int i)
            => i >= text.Length || Rune.DecodeFromUtf16(text.AsSpan(i), out Rune r, out _) != System.Buffers.OperationStatus.Done
                || !Rune.IsLetterOrDigit(r);

        static Snippet Build(string text, int hit, int hitLength, List<TextTerm> terms, int? page)
        {
            int start = Math.Max(0, hit - Context), end = Math.Min(text.Length, hit + hitLength + Context);
            if (start > 0 && char.IsLowSurrogate(text[start])) start--;                // kein halbes Zeichen
            if (end < text.Length && char.IsLowSurrogate(text[end])) end++;

            // alle Stellen aller Begriffe, die ganz im Ausschnitt liegen
            var found = new List<(int Start, int End)>();
            foreach (TextTerm t in terms)
            {
                int from = start;
                while (from < end)
                {
                    int i = Find(text, t, from, out int length);
                    if (i < 0 || i >= end) break;
                    if (i + length <= end) found.Add((i, i + length));
                    from = i + 1;
                }
            }
            found.Sort();

            // Leerraum zusammenfassen; map[k]: Stelle im Ausschnitt, an der das Zeichen start + k landet (bzw. landen würde)
            var sb = new StringBuilder(end - start + 2);
            var map = new int[end - start + 1];
            if (start > 0) sb.Append('…');
            bool space = false;
            for (int k = start; k < end; k++)
            {
                map[k - start] = sb.Length;
                char c = text[k];
                if (char.IsWhiteSpace(c))
                {
                    if (!space) sb.Append(' ');
                    space = true;
                }
                else
                {
                    sb.Append(c);
                    space = false;
                }
            }
            map[end - start] = sb.Length;
            if (end < text.Length) sb.Append('…');

            var marks = new List<(int Start, int Length)>();
            int lastEnd = -1;
            foreach ((int s, int e) in found)
            {
                int ms = map[s - start], me = map[e - start];
                if (marks.Count > 0 && ms <= lastEnd)
                {
                    // überlappend: zusammenfassen
                    if (me > lastEnd)
                    {
                        (int ps, _) = marks[^1];
                        marks[^1] = (ps, me - ps);
                        lastEnd = me;
                    }
                    continue;
                }
                marks.Add((ms, me - ms));
                lastEnd = me;
            }
            return new Snippet(sb.ToString(), marks, page);
        }
    }
}
