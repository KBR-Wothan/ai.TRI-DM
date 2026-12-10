using Aitri;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Tests, die die eingestellte Sprache (<see cref="L"/>, global) ändern oder von ihr abhängen, laufen nacheinander.</summary>
    [CollectionDefinition(Name)]
    public sealed class LanguageCollection
    {
        public const string Name = "Sprache";
    }

    [Collection(LanguageCollection.Name)]
    public class LangTests
    {
        [Fact]
        public void Init_En_TranslatesKnownText()
        {
            L.Init("en");
            Assert.Equal("Copy", L.T("Kopieren"));
        }

        [Fact]
        public void Init_UnknownCode_FallsBackToDetect()
        {
            L.Init("xx");
            Assert.Equal(L.Detect(), L.Current);
        }

        [Fact]
        public void T_MissingTranslation_ReturnsGerman()
        {
            L.Init("en");
            Assert.Equal("Dieser Text ist nirgends übersetzt", L.T("Dieser Text ist nirgends übersetzt"));
        }

        [Fact]
        public void F_FormatsPlaceholders()
        {
            L.Init("de");
            Assert.Equal("2 von 14", L.F("{0} von {1}", 2, 14));
        }
    }
}
