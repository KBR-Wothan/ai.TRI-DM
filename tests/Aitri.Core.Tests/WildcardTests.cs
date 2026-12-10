using Xunit;

namespace Aitri.Core.Tests
{
    public class WildcardTests
    {
        [Fact] public void MultiplePatterns_CaseInsensitive() => Assert.True(WildcardPattern.IsMatch("a.docx", "*.pdf;*.DOCX"));
        [Fact] public void QuestionMark_MatchesOneChar() => Assert.True(WildcardPattern.IsMatch("a.txt", "?.txt"));
        [Fact] public void QuestionMark_NotTwoChars() => Assert.False(WildcardPattern.IsMatch("ab.txt", "?.txt"));
        [Fact] public void NoMatch() => Assert.False(WildcardPattern.IsMatch("a.txt", "*.pdf;*.docx"));
        [Fact] public void Star_MatchesEverythingIncludingEmpty() { Assert.True(WildcardPattern.IsMatch("x", "*")); Assert.True(WildcardPattern.IsMatch("", "*")); }
        [Fact] public void StarInMiddle() => Assert.True(WildcardPattern.IsMatch("report_2026_final.pdf", "report*final.pdf"));
        [Fact] public void Whitespace_AroundPatterns_Ignored() => Assert.True(WildcardPattern.IsMatch("a.pdf", "*.txt ; *.pdf "));
        [Fact] public void EmptyPatterns_MatchNothing() => Assert.False(WildcardPattern.IsMatch("a", " ; "));
        [Fact] public void Literal_NoWildcard() { Assert.True(WildcardPattern.IsMatch("A.TXT", "a.txt")); Assert.False(WildcardPattern.IsMatch("a.txt2", "a.txt")); }

        // R23: "*.*" heißt wie im Commander "alles", auch Namen ohne Endung; andere Muster mit Punkt verlangen weiter einen
        [Fact]
        public void StarDotStar_MatchesEverything_IncludingNoExtension()
        {
            Assert.True(WildcardPattern.IsMatch("README", "*.*"));
            Assert.True(WildcardPattern.IsMatch("a.txt", "*.*"));
            Assert.True(WildcardPattern.IsMatch(".gitignore", "*.*"));
            Assert.True(WildcardPattern.IsMatch("README", "*.pdf; *.* "));
            Assert.False(WildcardPattern.IsMatch("README", "*.txt"));
            Assert.False(WildcardPattern.IsMatch("README", "?*.*?"));
        }

        // für das Suchfeld des Mehrfach-Umbenennens: dieselben Treffer als regulärer Ausdruck (ganzer Name)
        [Fact]
        public void ToRegex_MatchesTheSameNames()
        {
            string[] names = { "a.pdf", "A.PDF", "b.docx", "README", ".gitignore", "x.pdf.bak", "ab.txt", "a.txt", "(1)+.pdf", "a.pdf\n" };
            foreach (string p in new[] { "*.pdf;*.DOCX", "?.txt", "*.*", "readme", "(1)+*", "*.pdf.*", " ; " })
            {
                var re = new System.Text.RegularExpressions.Regex(WildcardPattern.ToRegex(p),
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                foreach (string n in names) Assert.True(WildcardPattern.IsMatch(n, p) == re.IsMatch(n), p + " / " + n);
            }
        }
    }
}
