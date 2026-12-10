using System;
using System.Net.Http;

namespace Aitri
{
    /// <summary>Baut den Anbieter zu einer Einrichtung. <paramref name="handler"/> ersetzt den HTTP-Weg (nur für Tests; ohne: echtes Netz).</summary>
    public static class KiProviderFactory
    {
        public static IKiProvider Create(KiProviderConfig c, ISecretStore secrets, HttpMessageHandler? handler = null)
        {
            ArgumentNullException.ThrowIfNull(c);
            ArgumentNullException.ThrowIfNull(secrets);
            return c.Kind switch
            {
                KiProviderKind.Anthropic => new AnthropicProvider(c, secrets, handler),
                KiProviderKind.OpenAiCompatible => new OpenAiCompatibleProvider(c, secrets, handler),
                _ => throw new ArgumentOutOfRangeException(nameof(c), c.Kind, null),
            };
        }
    }
}
