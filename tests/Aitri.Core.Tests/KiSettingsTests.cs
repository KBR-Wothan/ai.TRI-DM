using Xunit;

namespace Aitri.Core.Tests
{
    public class KiSettingsTests
    {
        static KiProviderConfig P(KiProviderKind kind, string url, bool isLocal = false)
            => new() { Id = "p", Name = "Anbieter", Kind = kind, BaseUrl = url, IsLocal = isLocal };

        [Fact]
        public void TargetKey_IgnoresCaseAndTrailingSlash_DiffersByKindAddressOrLocal()
        {
            const KiProviderKind Oai = KiProviderKind.OpenAiCompatible;
            string key = P(Oai, "http://localhost:11434/v1", true).TargetKey();

            // gleiches Ziel: Groß-/Kleinschreibung, „/“ am Ende, Leerzeichen, ausgeschriebener Standard-Port
            Assert.Equal(key, P(Oai, "HTTP://LocalHost:11434/V1/", true).TargetKey());
            Assert.Equal(key, P(Oai, "  http://localhost:11434/v1//  ", true).TargetKey());
            Assert.Equal(P(KiProviderKind.Anthropic, "https://api.anthropic.com").TargetKey(),
                P(KiProviderKind.Anthropic, "https://API.anthropic.com:443/").TargetKey());
            // Name und Modell gehören nicht zum Ziel
            KiProviderConfig renamed = P(Oai, "http://localhost:11434/v1", true);
            renamed.Name = "Anders";
            renamed.DefaultModel = "llama3";
            renamed.Id = "q";
            Assert.Equal(key, renamed.TargetKey());

            // anderes Ziel: Art, Schema, Host, Port, Pfad, lokal
            Assert.NotEqual(key, P(KiProviderKind.Anthropic, "http://localhost:11434/v1", true).TargetKey());
            Assert.NotEqual(key, P(Oai, "https://localhost:11434/v1", true).TargetKey());
            Assert.NotEqual(key, P(Oai, "http://127.0.0.1:11434/v1", true).TargetKey());
            Assert.NotEqual(key, P(Oai, "http://localhost:11435/v1", true).TargetKey());
            Assert.NotEqual(key, P(Oai, "http://localhost:11434/v2", true).TargetKey());
            Assert.NotEqual(key, P(Oai, "http://localhost:11434/v1", false).TargetKey());   // bleibt nicht mehr im eigenen Netz
            // „lokal“ zählt nur über StaysLocal(): bei entfernter Adresse ändert der Haken nichts
            Assert.Equal(P(Oai, "https://example.com/v1", true).TargetKey(), P(Oai, "https://example.com/v1", false).TargetKey());
            // keine gültige Adresse: der Text selbst, ohne Groß-/Kleinschreibung und „/“ am Ende
            Assert.Equal(P(KiProviderKind.Anthropic, "").TargetKey(), P(KiProviderKind.Anthropic, "  ").TargetKey());
            Assert.Equal(P(Oai, "Kein Ziel/").TargetKey(), P(Oai, "kein ziel").TargetKey());
            Assert.NotEqual(P(Oai, "").TargetKey(), P(Oai, "kein ziel").TargetKey());
        }
    }
}
