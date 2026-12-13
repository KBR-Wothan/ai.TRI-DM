using System.Globalization;
using System.Linq;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Bereinigen von Text aus einer KI-Antwort bzw. von Namen vor dem Anzeigen (<see cref="KiAnswer.Clean"/>, <see cref="KiAnswer.Shown"/>,
    /// <see cref="DisplayText.Visible"/>): Format- und Richtungszeichen (U+202E, U+2066–2069, U+200B–200F, U+FEFF, U+061C) fallen weg, damit nichts
    /// verdreht oder versteckt erscheint; einzelne Ersatzzeichen werden zu Leerzeichen; der Verbinder U+200D bleibt nur zwischen Emoji.
    /// </summary>
    public class KiAnswerTests
    {
        const string Hidden = "\u202E\u202A\u202B\u202C\u202D\u2066\u2067\u2068\u2069\u200B\u200C\u200E\u200F\u2060\uFEFF\u061C\u00AD";

        static bool HasFormat(string s) => s.Any(c => char.GetUnicodeCategory(c) == UnicodeCategory.Format);

        [Fact]
        public void Clean_BidiAndFormatChars_Removed()
        {
            Assert.Equal("Betrag: 120 Euro", KiAnswer.Clean("Betrag:\u200B 1\u202E20\u202C Euro" + Hidden, 100));
            Assert.Equal("Rechnung fdp.exe", KiAnswer.Clean("Rechnung \u202Efdp.exe", 100));
            Assert.False(HasFormat(KiAnswer.Clean("a" + Hidden + "b", 100)));
            Assert.Equal("ab", KiAnswer.Clean("a" + Hidden + "b", 100));
            Assert.Equal("", KiAnswer.Clean(Hidden, 100));
        }

        [Fact]
        public void Clean_LoneSurrogates_Space_PairsKept()
        {
            Assert.Equal("a b", KiAnswer.Clean("a\uD800b", 100));
            Assert.Equal("a b", KiAnswer.Clean("a\uDC00b", 100));
            Assert.Equal("Foto 📷", KiAnswer.Clean("Foto 📷", 100));
            // ein Paar wird beim Kürzen nie getrennt
            Assert.Equal("ab…", KiAnswer.Clean("ab📷📷", 3));
            Assert.Equal("ab📷…", KiAnswer.Clean("ab📷📷", 4));
        }

        [Fact]
        public void Clean_JoinerOnlyBetweenEmoji()
        {
            string family = "👨\u200D👩\u200D👧";
            Assert.Equal(family, KiAnswer.Clean(family, 100));
            Assert.Equal("ab", KiAnswer.Clean("a\u200Db", 100));
            Assert.Equal("a📷", KiAnswer.Clean("a\u200D📷", 100));
        }

        [Fact]
        public void Shown_And_Visible_RemoveFormatChars()
        {
            Assert.Equal("Rechnung fdp.exe", KiAnswer.Shown("Rechnung \u202Efdp.exe"));
            Assert.Equal("Rechnung fdp.exe", DisplayText.Visible("Rechnung \u202Efdp.exe"));
            Assert.Equal("ab  c", DisplayText.Visible("a\u200Bb\t\u200E c"));   // Leerraum bleibt, wie er ist (nur Steuerzeichen werden zu Leerzeichen)
            Assert.Equal("", DisplayText.Visible(null));
            Assert.Equal("x y", DisplayText.Visible("x\uD800y"));
        }

        /// <summary>Review I1: Formatzeichen außerhalb der Grundebene (Tag-Zeichen U+E0001, U+E0020–E007F) fallen überall weg.</summary>
        [Fact]
        public void TagChars_OutsideBmp_Removed_Everywhere()
        {
            string tags = char.ConvertFromUtf32(0xE0001) + char.ConvertFromUtf32(0xE0041) + char.ConvertFromUtf32(0xE007F);
            string s = "a" + tags + "b";
            Assert.Equal("ab", KiAnswer.Clean(s, 100));
            Assert.Equal("ab", KiAnswer.Shown(s));
            Assert.Equal("ab", DisplayText.Visible(s));
            Assert.Equal("", KiAnswer.Clean(tags, 100));
            Assert.Equal("abc…", KiAnswer.Clean("ab" + tags + "cd", 3));                 // Weggefallenes zählt nicht
            Assert.True(DisplayText.HasInvisible(s));
            Assert.Equal("Foto 📷", DisplayText.Visible("Foto 📷"));                     // gewöhnliche Paare bleiben
            Assert.False(DisplayText.HasInvisible("Foto 📷 Musterstraße"));
            Assert.True(DisplayText.HasInvisible("a\u200Bb"));
            Assert.True(DisplayText.HasInvisible("a\uD800b"));
        }

        /// <summary>Review M5: Zeilen- und Absatztrenner U+2028/U+2029 werden überall zu Leerzeichen (Shown bleibt einzeilig).</summary>
        [Fact]
        public void LineAndParagraphSeparators_BecomeSpaces()
        {
            string s = "a\u2028b\u2029c";
            Assert.Equal("a b c", KiAnswer.Shown(s));
            Assert.Equal("a b c", DisplayText.Visible(s));
            Assert.Equal("a b c", KiAnswer.Clean(s, 100));
            Assert.True(DisplayText.HasInvisible(s));
        }

        [Fact]
        public void ReplaceLoneSurrogates_OnlyLoneOnes()
        {
            Assert.Equal("a\uFFFDb\uFFFD", DisplayText.ReplaceLoneSurrogates("a\uD800b\uDC00"));
            Assert.Equal("Foto 📷", DisplayText.ReplaceLoneSurrogates("Foto 📷"));
            Assert.Equal("", DisplayText.ReplaceLoneSurrogates(null));
        }
    }
}
