using System.Globalization;
using System.Text;

namespace Aitri
{
    /// <summary>
    /// Text aus einer KI-Antwort oder einem Dateinamen, sicher zum Anzeigen: Format- und Richtungszeichen (Unicode-Kategorie Format, z. B. U+202E,
    /// U+2066–2069, U+200B–200F, U+FEFF, U+061C, auch außerhalb der Grundebene wie die Tag-Zeichen U+E0001 und U+E0020–E007F) fallen weg – mit
    /// „Rechnung[U+202E]fdp.exe“ erschiene sonst „Rechnung exe.pdf“, und unsichtbare Zeichen könnten Text verstecken. Der Verbinder U+200D bleibt
    /// nur zwischen zwei Emoji. Einzelne Ersatzzeichen (ohne Partner), Steuerzeichen und die Zeilen- und Absatztrenner U+2028/U+2029 werden zu
    /// Leerzeichen. Die eine Stelle für diese Regel: <see cref="KiAnswer.Clean"/>, <see cref="KiAnswer.Shown"/>, <see cref="Visible"/>, die
    /// Namensprüfung von <see cref="FolderOrganizer"/> (<see cref="HasInvisible"/>) und die Textvorschau der PDF-Prüfung benutzen sie.
    /// </summary>
    public static class DisplayText
    {
        const char Joiner = '\u200D';

        /// <summary>Was mit dem Zeichen an <paramref name="i"/> geschieht: <c>Keep</c>, <c>Pair</c> (gültiges Ersatzpaar, zwei Zeichen),
        /// <c>Drop</c> (Format, ein Zeichen), <c>DropPair</c> (Format außerhalb der Grundebene, zwei Zeichen) oder <c>Space</c> (Steuerzeichen,
        /// Zeilen-/Absatztrenner, einzelnes Ersatzzeichen).</summary>
        public enum Kind { Keep, Pair, Drop, DropPair, Space }

        /// <summary>Breite der Art in Zeichen (UTF-16): 2 bei <c>Pair</c> und <c>DropPair</c>, sonst 1.</summary>
        public static int Width(Kind k) => k is Kind.Pair or Kind.DropPair ? 2 : 1;

        public static Kind Classify(string s, int i)
        {
            char c = s[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1])) return Kind.Space;
                return CharUnicodeInfo.GetUnicodeCategory(char.ConvertToUtf32(c, s[i + 1])) == UnicodeCategory.Format ? Kind.DropPair : Kind.Pair;
            }
            if (char.IsLowSurrogate(c)) return Kind.Space;
            if (char.IsControl(c) || c is '\u2028' or '\u2029') return Kind.Space;
            if (char.GetUnicodeCategory(c) != UnicodeCategory.Format) return Kind.Keep;
            return c == Joiner && IsEmojiBefore(s, i) && IsEmojiAfter(s, i) ? Kind.Keep : Kind.Drop;
        }

        /// <summary>
        /// Enthält der Text etwas, das man nicht sieht oder das die Anzeige verdreht: ein Format- oder Richtungszeichen (jede Ebene, auch U+200D),
        /// ein Steuerzeichen, U+2028/U+2029 oder ein einzelnes Ersatzzeichen? Für Namen, die nicht bereinigt, sondern abgelehnt werden.
        /// </summary>
        public static bool HasInvisible(string? s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                Kind k = Classify(s, i);
                if (k == Kind.Pair) { i++; continue; }
                if (k != Kind.Keep || s[i] == Joiner) return true;
            }
            return false;
        }

        /// <summary>Ersetzt einzelne Ersatzzeichen (ohne Partner) durch U+FFFD – solche Namen gibt es unter Windows, als JSON lassen sie sich nicht schreiben.</summary>
        public static string ReplaceLoneSurrogates(string? s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder? sb = null;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    sb?.Append(c).Append(s[i + 1]);
                    i++;
                    continue;
                }
                if (char.IsSurrogate(c)) (sb ??= new StringBuilder(s, 0, i, s.Length)).Append('\uFFFD');
                else sb?.Append(c);
            }
            return sb?.ToString() ?? s;
        }

        static bool IsEmojiBefore(string s, int i)
        {
            if (i == 0) return false;
            char p = s[i - 1];
            return p == '\uFE0F' || (char.IsLowSurrogate(p) && i >= 2 && char.IsHighSurrogate(s[i - 2]))
                || char.GetUnicodeCategory(p) == UnicodeCategory.OtherSymbol;
        }

        static bool IsEmojiAfter(string s, int i)
        {
            if (i + 1 >= s.Length) return false;
            char n = s[i + 1];
            return (char.IsHighSurrogate(n) && i + 2 < s.Length && char.IsLowSurrogate(s[i + 2]))
                || char.GetUnicodeCategory(n) == UnicodeCategory.OtherSymbol;
        }

        /// <summary>Der Text ohne Format- und Richtungszeichen, Steuer-, Trenn- und einzelne Ersatzzeichen als Leerzeichen, außen ohne Leerraum; null → "".</summary>
        public static string Visible(string? s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                switch (Classify(s, i))
                {
                    case Kind.Pair: sb.Append(s[i]).Append(s[++i]); break;
                    case Kind.DropPair: i++; break;
                    case Kind.Drop: break;
                    case Kind.Space: sb.Append(' '); break;
                    default: sb.Append(s[i]); break;
                }
            }
            return sb.ToString().Trim();
        }
    }
}
