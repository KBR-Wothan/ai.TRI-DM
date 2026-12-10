using System;
using System.Collections.Generic;

namespace Aitri
{
    public enum KiProviderKind { Anthropic, OpenAiCompatible }

    /// <summary>
    /// Ein eingerichteter Anbieter. Der Schlüssel steht nie hier, sondern nur im <see cref="ISecretStore"/> unter
    /// <see cref="KiService.KeyName"/>; lokale Anbieter brauchen keinen.
    /// </summary>
    public sealed class KiProviderConfig
    {
        public string Id = "";
        public string Name = "";
        public KiProviderKind Kind;
        public string BaseUrl = "";
        public bool IsLocal;
        public string DefaultModel = "";
    }

    /// <summary>Welcher Anbieter eine Funktion bedient. Leeres Modell bzw. leerer Aufwand: Vorgaben des <see cref="KiService"/>.</summary>
    public sealed class KiRoute
    {
        public string ProviderId = "";
        public string Model = "";
        public string Effort = "";
        /// <summary>Vor jeder Anfrage im Fenster fragen, auch wenn schon zugestimmt wurde.</summary>
        public bool AskEveryTime;
    }

    /// <summary>KI-Einstellungen, gespeichert als <see cref="FileName"/> über den <see cref="SettingsStore"/> – ohne Schlüssel.</summary>
    public sealed class KiSettings
    {
        public const string FileName = @"ki.json";

        public List<KiProviderConfig> Providers = [];
        public Dictionary<KiFeature, KiRoute> Routes = [];
        /// <summary>Geschätzte Kosten (USD) im laufenden Monat, ab denen gefragt bzw. ohne Fenster nicht mehr gesendet wird; null = kein Limit.</summary>
        public decimal? MonthlyLimitUsd;
        /// <summary>Preise je Modell-Id (USD je 1 Mio. Tokens); änderbar in ki.json.</summary>
        public Dictionary<string, KiPrice> Prices = KiPrices.Defaults();

        /// <summary>Der Anbieter dieser Funktion samt Route – oder null, wenn keine Route oder kein Anbieter mit dieser Id existiert.</summary>
        internal (KiProviderConfig Provider, KiRoute Route)? Resolve(KiFeature f)
        {
            if (Routes == null || !Routes.TryGetValue(f, out KiRoute? route) || route == null || string.IsNullOrEmpty(route.ProviderId)) return null;
            KiProviderConfig? p = Providers?.Find(x => x != null && string.Equals(x.Id, route.ProviderId, StringComparison.Ordinal));
            return p == null ? null : (p, route);
        }
    }

    /// <summary>
    /// Eine Zustimmung für eine Funktion bei einem Anbieter und diese Datenarten; mit <see cref="JobId"/> gilt sie für Läufe dieses Auftrags ohne
    /// Fenster, ohne für Anfragen im Fenster. Gespeichert in <see cref="KiGate.ConsentFile"/>.
    /// </summary>
    public sealed record KiConsent(KiFeature Feature, string ProviderId, KiData Sends, DateTime ConfirmedUtc, string? JobId);
}
