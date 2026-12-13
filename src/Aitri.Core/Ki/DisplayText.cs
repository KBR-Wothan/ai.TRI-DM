using System.Globalization;
using System.Text;

namespace Aitri
{
    /// <summary>
    /// Text aus einer KI-Antwort oder einem Dateinamen, sicher zum Anzeigen: Format- und Richtungszeichen (Unicode-Kategorie Format, z. B. U+202E,
    /// U+2066–2069, U+200B–200F, U+FEFF, U+061C) fallen weg – mit „Rechnung[U+202E]fdp.exe“ erschiene sonst „Rechnung exe.pdf“, und
    /// unsichtbare Zeichen könnten Text verstecken. Der Verbinder U+200D bleibt nur zwischen zwei Emoji. Einzelne Ersatzzeichen (ohne Partner)
    /// und Steuerzeichen werden zu Leerzeichen.
    /// </summary>
    public static class DisplayText
    {
        const char Joiner = '‍';

        /// <summary>Was mit dem Zeichen an <paramref name="i"/> geschieht: <c>Keep</c>, <c>Pair</c> (gültiges Ersatzpaar, zwei Zeichen),
        /// <c>Drop</c> (Format) oder <c>Space</c> (Steuerzeichen, einzelnes Ersatzzeichen).</summary>
        internal enum Kind { Keep, Pair, Drop, Space }

        internal static Kind Classify(string s, int i)
        {
            char c = s[i];
            if (char.IsHighSurrogate(c)) return i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? Kind.Pair : Kind.Space;
            if (char.IsLowSurrogate(c)) return Kind.Space;
            if (char.IsControl(c)) return Kind.Space;
            if (char.GetUnicodeCategory(c) != UnicodeCategory.Format) return Kind.Keep;
            return c == Joiner && IsEmojiBefore(s, i) && IsEmojiAfter(s, i) ? Kind.Keep : Kind.Drop;
        }

        static bool IsEmojiBefore(string s, int i)
        {
            if (i == 0) return false;
            char p = s[i - 1];
            return p == '️' || (char.IsLowSurrogate(p) && i >= 2 && char.IsHighSurrogate(s[i - 2]))
                || char.GetUnicodeCategory(p) == UnicodeCategory.OtherSymbol;
        }

        static bool IsEmojiAfter(string s, int i)
        {
            if (i + 1 >= s.Length) return false;
            char n = s[i + 1];
            return (char.IsHighSurrogate(n) && i + 2 < s.Length && char.IsLowSurrogate(s[i + 2]))
                || char.GetUnicodeCategory(n) == UnicodeCategory.OtherSymbol;
        }

        /// <summary>Der Text ohne Format- und Richtungszeichen, Steuer- und einzelne Ersatzzeichen als Leerzeichen, außen ohne Leerraum; null → "".</summary>
        public static string Visible(string? s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                switch (Classify(s, i))
                {
                    case Kind.Pair: sb.Append(s[i]).Append(s[++i]); break;
                    case Kind.Drop: break;
                    case Kind.Space: sb.Append(' '); break;
                    default: sb.Append(s[i]); break;
                }
            }
            return sb.ToString().Trim();
        }
    }
}
