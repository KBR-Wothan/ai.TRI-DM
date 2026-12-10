using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Namens- und Zähltexte der Dialoge (B3): was betroffen ist, steht im Dialog.</summary>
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
