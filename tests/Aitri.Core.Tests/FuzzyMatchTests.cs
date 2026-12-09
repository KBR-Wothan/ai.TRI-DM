using Xunit;

namespace Aitri.Core.Tests
{
    public class FuzzyMatchTests
    {
        [Fact]
        public void Kop_Hits_Kopieren() => Assert.NotNull(FuzzyMatch.Score("kop", "Kopieren"));

        [Fact]
        public void SeitenTau_Hits_SeitenTauschen() => Assert.NotNull(FuzzyMatch.Score("seiten tau", "Seiten tauschen"));

        [Fact]
        public void Typo_SwappedPair_Hits() => Assert.NotNull(FuzzyMatch.Score("kpoieren", "Kopieren"));

        [Fact]
        public void Typo_InPartialWord_Hits() => Assert.NotNull(FuzzyMatch.Score("kpoi", "Kopieren"));

        [Fact]
        public void Typo_OneWrongLetter_Hits() => Assert.NotNull(FuzzyMatch.Score("tauscen", "Seiten tauschen"));

        [Fact]
        public void Xyz_NoHit() => Assert.Null(FuzzyMatch.Score("xyz", "Kopieren"));

        [Fact]
        public void ShortWord_NoTypoTolerance() => Assert.Null(FuzzyMatch.Score("kpo", "Kopieren"));

        [Fact]
        public void TwoTypos_NoHit() => Assert.Null(FuzzyMatch.Score("kpoeiren", "Kopieren"));

        [Fact]
        public void EveryWordMustMatch() => Assert.Null(FuzzyMatch.Score("seiten xyz", "Seiten tauschen"));

        [Fact]
        public void EmptyQuery_HitsEverything() => Assert.Equal(0, FuzzyMatch.Score("  ", "Kopieren"));

        [Fact]
        public void IgnoresCase() => Assert.NotNull(FuzzyMatch.Score("KOP", "kopieren"));

        [Fact]
        public void WordStart_BeatsWordMiddle()
        {
            int? start = FuzzyMatch.Score("ord", "Neuer Ordner");
            int? middle = FuzzyMatch.Score("ord", "Abordnung");
            Assert.NotNull(start);
            Assert.NotNull(middle);
            Assert.True(start > middle, $"{start} > {middle}");
        }

        [Fact]
        public void Prefix_Beats_Substring_Beats_Approximate()
        {
            int? prefix = FuzzyMatch.Score("tausch", "Seiten tauschen");
            int? substring = FuzzyMatch.Score("tausch", "Austausch starten");
            int? approx = FuzzyMatch.Score("tasuch", "Seiten tauschen");
            Assert.True(prefix > substring, $"{prefix} > {substring}");
            Assert.True(substring > approx, $"{substring} > {approx}");
        }
    }
}
