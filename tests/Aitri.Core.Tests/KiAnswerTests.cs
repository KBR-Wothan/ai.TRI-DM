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
        const string Hidden = "‮‪‫‬‭⁦⁧⁨⁩​‌‎‏⁠﻿؜­";

        static bool HasFormat(string s) => s.Any(c => char.GetUnicodeCategory(c) == UnicodeCategory.Format);

        [Fact]
        public void Clean_BidiAndFormatChars_Removed()
        {
            Assert.Equal("Betrag: 120 Euro", KiAnswer.Clean("Betrag:​ 1‮20‬ Euro" + Hidden, 100));
            Assert.Equal("Rechnung fdp.exe", KiAnswer.Clean("Rechnung ‮fdp.exe", 100));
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
            string family = "👨‍👩‍👧";
            Assert.Equal(family, KiAnswer.Clean(family, 100));
            Assert.Equal("ab", KiAnswer.Clean("a‍b", 100));
            Assert.Equal("a📷", KiAnswer.Clean("a‍📷", 100));
        }

        [Fact]
        public void Shown_And_Visible_RemoveFormatChars()
        {
            Assert.Equal("Rechnung fdp.exe", KiAnswer.Shown("Rechnung ‮fdp.exe"));
            Assert.Equal("Rechnung fdp.exe", DisplayText.Visible("Rechnung ‮fdp.exe"));
            Assert.Equal("ab  c", DisplayText.Visible("a​b\t‎ c"));   // Leerraum bleibt, wie er ist (nur Steuerzeichen werden zu Leerzeichen)
            Assert.Equal("", DisplayText.Visible(null));
            Assert.Equal("x y", DisplayText.Visible("x\uD800y"));
        }
    }
}
