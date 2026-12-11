using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Namens- und Zähltexte der Dialoge (B3): was betroffen ist, steht im Dialog.</summary>
    [Xunit.Collection(LanguageCollection.Name)]
    public class FormatListTests : System.IDisposable
    {
        public FormatListTests() => L.Init("de");
        public void Dispose() => L.Init("de");

        [Fact]
        public void Names_UpTo5_ThenMore()
        {
            Assert.Equal("", Format.Names(new string[0]));
            Assert.Equal("a.txt", Format.Names(new[] { "a.txt" }));
            Assert.Equal("a.txt, b.txt, c.txt", Format.Names(new[] { "a.txt", "b.txt", "c.txt" }));
            Assert.Equal("a, b, c, d, e", Format.Names(new[] { "a", "b", "c", "d", "e" }));
            Assert.Equal("a, b, c, d, e und 1 weiteres", Format.Names(new[] { "a", "b", "c", "d", "e", "f" }));
            string[] many = new string[17];
            for (int i = 0; i < many.Length; i++) many[i] = "n" + i;
            Assert.Equal("n0, n1, n2, n3, n4 und 12 weitere", Format.Names(many));
            Assert.Equal("n0, n1 und 15 weitere", Format.Names(many, max: 2));

            L.Init("en");
            Assert.Equal("a, b, c, d, e and 1 more", Format.Names(new[] { "a", "b", "c", "d", "e", "f" }));
            Assert.Equal("n0, n1, n2, n3, n4 and 12 more", Format.Names(many));
        }

        /// <summary>M3: lange Namen werden auf die Grenze gekürzt – Anfang, „…“, Endung; kurze bleiben, wie sie sind.</summary>
        [Fact]
        public void Shorten_KeepsStartAndExtension()
        {
            Assert.Equal("a.txt", Format.Shorten("a.txt"));
            string exact = new string('x', 56) + ".txt";
            Assert.Equal(exact, Format.Shorten(exact));                              // genau 60: bleibt

            string longName = new string('n', 251) + ".pdf";                        // 255 Zeichen, die Grenze unter Windows
            string s = Format.Shorten(longName);
            Assert.Equal(Format.ShortNameMax, s.Length);
            Assert.StartsWith("nnnn", s);
            Assert.EndsWith("….pdf", s);

            Assert.Equal("abcde….pdf", Format.Shorten("abcdefghijklmnop.pdf", 10));
            Assert.Equal(new string('o', 59) + "…", Format.Shorten(new string('o', 255)));   // ohne Endung
            string longExt = "a." + new string('e', 100);                             // „Endung“ zu lang: wie ohne Endung
            Assert.Equal(60, Format.Shorten(longExt).Length);
            Assert.StartsWith("a.eee", Format.Shorten(longExt));
            Assert.Equal("😀😀…", Format.Shorten("😀😀😀😀😀😀", 6));                    // kein halbes Ersatzzeichenpaar
        }

        [Fact]
        public void Names_ShortensLongNames()
        {
            string longName = new string('n', 251) + ".pdf";
            string s = Format.Names(new[] { "a.txt", longName });
            Assert.Equal("a.txt, " + Format.Shorten(longName), s);
            Assert.True(s.Length <= 7 + Format.ShortNameMax);
        }

        [Fact]
        public void Counts_OmitsZero_Singular()
        {
            Assert.Equal("3 Dateien", Format.Counts(3, 0));
            Assert.Equal("1 Datei", Format.Counts(1, 0));
            Assert.Equal("1 Ordner", Format.Counts(0, 1));
            Assert.Equal("2 Ordner", Format.Counts(0, 2));
            Assert.Equal("1 Ordner, 2 Dateien", Format.Counts(2, 1));
            Assert.Equal("2 Ordner, 1 Datei", Format.Counts(1, 2));
            Assert.Equal("", Format.Counts(0, 0));

            L.Init("en");
            Assert.Equal("1 folder, 2 files", Format.Counts(2, 1));
            Assert.Equal("1 file", Format.Counts(1, 0));
            Assert.Equal("2 folders", Format.Counts(0, 2));
        }
    }
}
