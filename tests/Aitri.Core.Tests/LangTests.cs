using Aitri;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Tests, die die eingestellte Sprache (<see cref="L"/>, global) ändern oder von ihr abhängen, laufen nacheinander. Die Reihenfolge der
    /// Klassen ist nicht fest: jede Klasse setzt die Sprache, die sie erwartet, selbst (Konstruktor), und wer auf eine andere umstellt, stellt
    /// sie in <c>finally</c> bzw. <c>Dispose</c> wieder her.
    /// </summary>
    [CollectionDefinition(Name)]
    public sealed class LanguageCollection
    {
        public const string Name = "Sprache";
    }

    [Collection(LanguageCollection.Name)]
    public sealed class LangTests : System.IDisposable
    {
        public LangTests() => L.Init("de");

        public void Dispose() => L.Init("de");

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

        [Fact]
        public void Canon_EnglishText_ReturnsGermanKey()
        {
            Assert.Equal("Kopieren", L.Canon("Copy"));
            Assert.Equal("Kopieren", L.Canon("Kopieren"));
        }

        [Fact]
        public void Canon_UnknownText_ReturnsUnchanged()
        {
            Assert.Equal("gibt es nicht", L.Canon("gibt es nicht"));
            Assert.Equal("", L.Canon(""));
        }
    }
}
