using System.Linq;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Die Suchsprache für „Enthält Text“ (Konzept 5.3): alle Wörter, Phrase, Verneinung, „oder“ (bei Englisch auch „or“), Sonderfälle der
    /// Grammatik. Zeichen ohne Sonderbedeutung bleiben wörtlich (Review Focus 4).
    /// </summary>
    public sealed class TextQueryTests
    {
        /// <summary>Kurzform der Gruppen: Gruppen mit „ UND “, Begriffe einer Gruppe mit „|“; Phrase in „"“, verneint mit „-“.</summary>
        static string Show(TextQuery q) => string.Join(" UND ", q.Groups.Select(g => string.Join("|",
            g.Select(t => (t.Negated ? "-" : "") + (t.Phrase ? "\"" + t.Text + "\"" : t.Text)))));

        static string Parse(string input, string language = "de") => Show(TextQuery.Parse(input, language));

        [Fact]
        public void Parse_AllWords_And()
        {
            Assert.Equal("Rechnung UND Musterstadt UND 2024", Parse("Rechnung  Musterstadt\t2024"));
            Assert.True(TextQuery.Parse("", "de").IsEmpty);
            Assert.True(TextQuery.Parse("   ", "de").IsEmpty);
            Assert.False(TextQuery.Parse("a", "de").IsEmpty);
        }

        [Fact]
        public void Parse_Phrase()
        {
            Assert.Equal("\"genauer Satz\" UND Rest", Parse("\"genauer Satz\" Rest"));
            Assert.Equal("\"genauer   Satz\"", Parse("\" genauer   Satz \""));
            Assert.Equal("a UND b", Parse("a \"\" b"));                              // leere Phrase entfällt
            TextTerm t = TextQuery.Parse("\"genauer \n Satz\"", "de").Groups[0][0];
            Assert.True(t.Phrase);
            Assert.Equal(new[] { "genauer", "Satz" }, t.Words);
        }

        [Fact]
        public void Parse_Negation()
        {
            Assert.Equal("Vertrag UND -Entwurf", Parse("Vertrag -Entwurf"));
            Assert.Equal("-\"alter Stand\" UND neu", Parse("-\"alter Stand\" neu"));
            Assert.Equal("R-1043", Parse("R-1043"));                                 // „-“ nur am Wortanfang
            TextTerm dash = TextQuery.Parse("--x", "de").Groups[0][0];                // verneint: das Wort „-x“
            Assert.True(dash.Negated);
            Assert.Equal("-x", dash.Text);
            Assert.Equal("-a UND b", Parse("-a oder b"));                             // verneint in einer ODER-Kette: eigene Gruppe
            Assert.Equal("a UND -b", Parse("a oder -b"));
        }

        [Fact]
        public void Parse_Oder_EitherSuffices()
        {
            Assert.Equal("Vertrag|Angebot UND 2024", Parse("Vertrag oder Angebot 2024"));
            Assert.Equal("a|b|c", Parse("a ODER b Oder c"));
            Assert.Equal("a|\"b c\"", Parse("a oder \"b c\""));
            Assert.Equal("a UND \"oder\" UND b", Parse("a \"oder\" b"));              // als Phrase ein Wort
        }

        [Fact]
        public void Parse_Or_OnlyInEnglish()
        {
            Assert.Equal("a UND or UND b", Parse("a or b", "de"));
            Assert.Equal("a|b", Parse("a or b", "en"));
            Assert.Equal("a|b", Parse("a oder b", "en"));
        }

        [Fact]
        public void Parse_OderAtStartOrEnd_IsWord()
        {
            Assert.Equal("oder UND a", Parse("oder a"));
            Assert.Equal("a UND oder", Parse("a oder"));
            Assert.Equal("a UND oder UND oder UND b", Parse("a oder oder b"));
            Assert.Equal("oder", Parse("oder"));
        }

        [Fact]
        public void Parse_UnclosedQuote_RestIsPhrase()
        {
            Assert.Equal("a UND \"b c\"", Parse("a \"b c"));
            Assert.Equal("a", Parse("a \""));
            Assert.Equal("\"a\" UND b", Parse("\"a\"b"));                            // nach der Phrase geht es mit einem Wort weiter
            Assert.Equal("a UND \"b\"", Parse("a\"b\""));                             // ein Wort endet vor „"“
        }

        [Fact]
        public void Parse_DashAlone_IsWord()
        {
            Assert.Equal("a UND - UND b", Parse("a - b"));
            Assert.Equal("-", Parse("-"));
            Assert.Equal("a UND -", Parse("a -"));
        }

        /// <summary>Review Focus 4 (Sprache): Zeichen der FTS5-Syntax sind gewöhnliche Zeichen.</summary>
        [Fact]
        public void Parse_FtsSyntaxCharacters_Literal()
        {
            Assert.Equal("AND", Parse("AND"));
            Assert.Equal("NEAR(a UND b)", Parse("NEAR(a b)"));
            Assert.Equal("col:wert", Parse("col:wert"));
            Assert.Equal("*", Parse("*"));
            Assert.Equal("a* UND ^b UND {c}", Parse("a* ^b {c}"));
        }

        /// <summary>F4: die Anfrage wird wie der Text im Index behandelt – Normalform C, ohne weiche Trennstriche.</summary>
        [Fact]
        public void Parse_NfcAndSoftHyphen_LikeIndexText()
        {
            TextQuery q = TextQuery.Parse("Kün\u00ADdigung", "de");
            Assert.Equal("Kündigung", q.Groups[0][0].Text);
        }

        /// <summary>F25: Suchtext für den Betrachter = der erste Begriff, der vorkommen soll (Phrase ohne Anführungszeichen).</summary>
        [Fact]
        public void Parse_FirstPositive()
        {
            Assert.Equal("genauer Satz", TextQuery.Parse("-alt \"genauer Satz\" b", "de").FirstPositive);
            Assert.Null(TextQuery.Parse("-alt", "de").FirstPositive);
            Assert.Null(TextQuery.Parse("", "de").FirstPositive);
        }
    }
}
