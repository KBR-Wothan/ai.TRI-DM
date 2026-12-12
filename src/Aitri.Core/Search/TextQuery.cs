using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Ein Begriff der Suchsprache (Konzept 5.3): ein Wort oder eine Phrase (<paramref name="Phrase"/>: Wortfolge aus <c>"…"</c>, ohne die
    /// Anführungszeichen), verneint mit <c>-</c> (<paramref name="Negated"/>: darf nicht vorkommen). Der Text ist wörtlich gemeint – kein Zeichen
    /// hat eine Sonderbedeutung (Review Focus 4).
    /// </summary>
    public sealed record TextTerm(string Text, bool Phrase, bool Negated)
    {
        /// <summary>Die Wörter des Begriffs: die Phrase an Leerraum geteilt, ein Wort für sich.</summary>
        public IReadOnlyList<string> Words => Phrase ? TextQuery.SplitWords(Text) : [Text];
    }

    /// <summary>
    /// Eine Anfrage für „Enthält Text“ (Konzept 5.3): <see cref="Groups"/> gelten zugleich (UND), die Begriffe einer Gruppe wahlweise (ODER).
    /// Ein verneinter Begriff steht immer allein in seiner Gruppe. Leer: keine Inhaltssuche.
    /// <para>Grammatik von <see cref="Parse"/> – Zeichen ohne Sonderbedeutung bleiben wörtlich:</para>
    /// <code>
    /// query  := group (WS group)*
    /// group  := term (WS OR WS term)*          OR = "oder" (ohne Groß/Klein); bei Sprache "en" zusätzlich "or"
    /// term   := ["-"] (phrase | word)          "-" nur am Wortanfang und vor mindestens einem Zeichen; "-" allein ist ein Wort
    /// phrase := '"' chars '"'                  ohne schließendes '"' gilt der Rest als Phrase; leere Phrase entfällt
    /// word   := Zeichen bis WS bzw. '"'
    /// </code>
    /// „oder“ am Anfang, am Ende oder doppelt gilt als Wort. Ein verneinter Begriff in einer ODER-Kette wird eigene verneinte Gruppe
    /// (<c>-a oder b</c> = NICHT a UND b).
    /// </summary>
    public sealed record TextQuery(IReadOnlyList<IReadOnlyList<TextTerm>> Groups)
    {
        public static readonly TextQuery Empty = new(Array.Empty<IReadOnlyList<TextTerm>>());

        /// <summary>Kein Begriff: keine Inhaltssuche.</summary>
        public bool IsEmpty => Groups.Count == 0;

        /// <summary>Alle Begriffe, die vorkommen sollen (nicht verneint), in der Reihenfolge der Eingabe.</summary>
        public IEnumerable<TextTerm> Positive => Groups.SelectMany(g => g).Where(t => !t.Negated);

        /// <summary>Der erste Begriff, der vorkommen soll (Phrase ohne Anführungszeichen) – Suchtext für den Betrachter (F3); null, wenn keiner.</summary>
        public string? FirstPositive => Positive.FirstOrDefault()?.Text;

        /// <summary>
        /// Liest die Eingabe nach der Grammatik oben. Die Eingabe wird wie der Text im Index behandelt (<see cref="IndexText.Clean"/>:
        /// Unicode-Normalform C, ohne weiche Trennstriche), damit ein zerlegter Umlaut dasselbe findet wie ein zusammengesetzter (F4).
        /// <paramref name="language"/>: Sprache der Oberfläche („de“, „en“); bei Englisch gilt auch „or“.
        /// </summary>
        public static TextQuery Parse(string input, string language)
        {
            if (string.IsNullOrWhiteSpace(input)) return Empty;
            string s = IndexText.Clean(input);
            bool english = language != null && language.StartsWith(@"en", StringComparison.OrdinalIgnoreCase);
            var tokens = new List<(TextTerm Term, bool Or)>();
            int i = 0, n = s.Length;
            while (i < n)
            {
                if (char.IsWhiteSpace(s[i]))
                {
                    i++;
                    continue;
                }
                bool negated = false;
                if (s[i] == '-' && i + 1 < n && !char.IsWhiteSpace(s[i + 1]))
                {
                    negated = true;
                    i++;
                }
                if (s[i] == '"')
                {
                    int close = s.IndexOf('"', i + 1);
                    string text = (close < 0 ? s[(i + 1)..] : s[(i + 1)..close]).Trim();
                    i = close < 0 ? n : close + 1;
                    if (text.Length > 0) tokens.Add((new TextTerm(text, true, negated), false));
                    continue;
                }
                int start = i;
                while (i < n && !char.IsWhiteSpace(s[i]) && s[i] != '"') i++;
                string word = s[start..i];
                bool or = !negated && (word.Equals(@"oder", StringComparison.OrdinalIgnoreCase) || (english && word.Equals(@"or", StringComparison.OrdinalIgnoreCase)));
                tokens.Add((new TextTerm(word, false, negated), or));
            }

            var groups = new List<IReadOnlyList<TextTerm>>();
            List<TextTerm>? open = null;   // die letzte Gruppe aus nicht verneinten Begriffen, an die ein ODER anschließt
            bool pendingOr = false;
            for (int k = 0; k < tokens.Count; k++)
            {
                (TextTerm term, bool or) = tokens[k];
                // „oder“ verbindet nur zwischen zwei Begriffen; am Anfang, am Ende oder doppelt ist es ein Wort
                if (or && k > 0 && k < tokens.Count - 1 && !tokens[k - 1].Or && !tokens[k + 1].Or)
                {
                    pendingOr = true;
                    continue;
                }
                if (term.Negated)
                {
                    groups.Add([term]);
                    open = null;
                }
                else if (pendingOr && open != null) open.Add(term);
                else
                {
                    open = [term];
                    groups.Add(open);
                }
                pendingOr = false;
            }
            return groups.Count == 0 ? Empty : new TextQuery(groups);
        }

        /// <summary>Teilt an Leerraum (jede Folge von Leerzeichen, Tabulatoren, Zeilenwechseln gilt gleich).</summary>
        internal static string[] SplitWords(string text)
            => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        /// <summary>Länge in Unicode-Zeichen (nicht UTF-16-Einheiten) – so zählt auch der Index (FTS5-Trigramme).</summary>
        internal static int Runes(string text) => text.EnumerateRunes().Count();
    }
}
