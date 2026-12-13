using System.Linq;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Prüfung der Treffer und Fundstelle (Konzept 5.3): nur Groß/Klein egal (ordinal, F4), Wortteile ab 3 Zeichen, kürzere nur als ganzes
    /// Wort, Phrasen über Zeilenwechsel, alle Begriffe im ganzen Dokument; Ausschnitt mit Seitenzahl und hervorgehobenen Begriffen.
    /// </summary>
    public sealed class TextMatcherTests
    {
        static bool M(string query, params string[] pages) => TextMatcher.Matches(TextQuery.Parse(query, "de"), pages);

        static string[] Marked(Snippet s) => s.Marks.Select(m => s.Text.Substring(m.Start, m.Length)).ToArray();

        [Fact]
        public void Match_CaseInsensitive()
        {
            Assert.True(M("VERTRAG", "Der Vertrag gilt."));
            Assert.True(M("ÄNDERUNG", "Eine Änderung des Vertrags"));
            Assert.True(M("änderung", "EINE ÄNDERUNG"));
            Assert.False(M("Kündigung", "Der Vertrag gilt."));
        }

        [Fact]
        public void Match_AeNotEqualsUmlaut()
        {
            Assert.False(M("Aenderung", "Eine Änderung"));
            Assert.False(M("Änderung", "Eine Aenderung"));
            Assert.False(M("Strasse", "Hauptstraße 1"));
        }

        [Fact]
        public void Match_WordPartFrom3()
        {
            Assert.True(M("kündig", "Die Kündigungsfrist beträgt"));
            Assert.True(M("ndi", "Kündigungsfrist"));
            Assert.True(M("R-1043", "Rechnung NR-1043/A"));
        }

        [Fact]
        public void Match_ShortWordWholeOnly()
        {
            Assert.True(M("ab", "gültig ab 2024"));
            Assert.False(M("ab", "Abrechnung und Laborabgabe"));
            Assert.True(M("ab", "(ab)"));
            Assert.True(M("§5", "nach §5 Abs. 2"));
            Assert.False(M("§5", "nach §55"));
            Assert.True(M("\"ab 2024\"", "gültig ab 2024."));
            Assert.False(M("\"ab 2024\"", "Kab 2024"));                              // kurzes Wort am Anfang einer Phrase: ganzes Wort
            Assert.False(M("\"gültig ab\"", "gültig abends"));                       // … und am Ende
            Assert.True(M("\"ültig ab\"", "gültig ab"));                             // langes Wort am Anfang darf Wortteil sein
        }

        [Fact]
        public void Match_Phrase_WhitespaceRunsEqual()
        {
            Assert.True(M("\"genauer Satz\"", "ein genauer\r\n   Satz hier"));
            Assert.False(M("\"genauer Satz\"", "ein genauerSatz"));
            Assert.False(M("\"genauer Satz\"", "Satz genauer"));
            Assert.False(M("\"genauer Satz\"", "genauer", "Satz"));                  // eine Phrase steht auf einer Seite
        }

        [Fact]
        public void Match_WordsAcrossPages_AllMustOccur()
        {
            Assert.True(M("Rechnung Musterstadt", "Rechnung Nr. 1", "Musterstadt"));
            Assert.False(M("Rechnung Musterstadt Mahnung", "Rechnung Nr. 1", "Musterstadt"));
            Assert.True(M("Mahnung oder Musterstadt", "Rechnung", "Musterstadt"));
            Assert.False(M("Rechnung -Musterstadt", "Rechnung", "Musterstadt"));
            Assert.True(M("Rechnung -Mahnung", "Rechnung", "Musterstadt"));
            Assert.True(M("-Mahnung", "Rechnung"));
            Assert.True(M("", "alles"));
        }

        [Fact]
        public void Snippet_PageNumber_AndMarks()
        {
            string filler = new string('x', 100) + " ";
            string page2 = filler + "Die Kündigungsfrist ab\n\n2024 gilt für den Vertrag. " + filler;
            Snippet s = TextMatcher.FirstSnippet(TextQuery.Parse("vertrag kündigung", "de"), ["Seite eins", page2], paged: true)!;
            Assert.Equal(2, s.Page);
            Assert.StartsWith("…", s.Text);                                     // vorn abgeschnitten
            Assert.EndsWith("…", s.Text);
            Assert.Contains("Die Kündigungsfrist ab 2024 gilt für den Vertrag.", s.Text);   // Leerraum zusammengefasst
            Assert.Equal(new[] { "Kündigung", "Vertrag" }, Marked(s));
            int hit = s.Text.IndexOf("Kündigung");
            Assert.InRange(hit, TextMatcher.Context - 5, TextMatcher.Context + 5);    // ±60 Zeichen um den ersten Treffer

            Snippet p = TextMatcher.FirstSnippet(TextQuery.Parse("\"ab 2024\"", "de"), ["Die Kündigungsfrist ab\n2024 gilt"], paged: true)!;
            Assert.Equal(1, p.Page);
            Assert.Equal("Die Kündigungsfrist ab 2024 gilt", p.Text);
            Assert.Equal(new[] { "ab 2024" }, Marked(p));

            Assert.Null(TextMatcher.FirstSnippet(TextQuery.Parse("-Vertrag", "de"), ["Rechnung"], paged: true));
            Assert.Null(TextMatcher.FirstSnippet(TextQuery.Parse("Mahnung", "de"), ["Rechnung"], paged: true));
        }

        [Fact]
        public void Snippet_Docx_NoPage()
        {
            Snippet s = TextMatcher.FirstSnippet(TextQuery.Parse("Änderung", "de"), ["Vertrag über die Änderung der Miete"], paged: false)!;
            Assert.Null(s.Page);
            Assert.Equal("Vertrag über die Änderung der Miete", s.Text);
            Assert.Equal(new[] { "Änderung" }, Marked(s));
        }
    }
}
