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

        public KiProviderConfig Copy() => (KiProviderConfig)MemberwiseClone();
    }

    /// <summary>Welcher Anbieter eine Funktion bedient. Leeres Modell bzw. leerer Aufwand: Vorgaben des <see cref="KiService"/>.</summary>
    public sealed class KiRoute
    {
        public string ProviderId = "";
        public string Model = "";
        public string Effort = "";
        /// <summary>Vor jeder Anfrage fragen, auch wenn schon zugestimmt wurde; ohne Fenster wird dann nichts gesendet.</summary>
        public bool AskEveryTime;

        public KiRoute Copy() => (KiRoute)MemberwiseClone();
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

        /// <summary>
        /// Tiefe Kopie (Anbieter, Routen, Preise): die Oberfläche bearbeitet eine Kopie und übergibt nach dem Speichern eine weitere an
        /// <see cref="KiService.UpdateSettings"/> – ein übergebenes Objekt ändert danach niemand mehr. Fehlende Listen werden leer, fehlende
        /// Preise zu den Vorgaben; leere Einträge (von Hand bearbeitete Datei) entfallen, fehlende Texte werden leer.
        /// </summary>
        public KiSettings Clone()
        {
            var c = new KiSettings { MonthlyLimitUsd = MonthlyLimitUsd };
            foreach (KiProviderConfig? p in Providers ?? [])
            {
                if (p == null) continue;
                KiProviderConfig q = p.Copy();
                q.Id ??= "";
                q.Name ??= "";
                q.BaseUrl ??= "";
                q.DefaultModel ??= "";
                c.Providers.Add(q);
            }
            foreach (var (f, r) in Routes ?? [])
            {
                if (r == null) continue;
                KiRoute q = r.Copy();
                q.ProviderId ??= "";
                q.Model ??= "";
                q.Effort ??= "";
                c.Routes[f] = q;
            }
            if (Prices != null)
            {
                c.Prices = new Dictionary<string, KiPrice>(StringComparer.Ordinal);
                foreach (var (id, price) in Prices)
                    if (id != null && price != null) c.Prices[id] = price;
            }
            return c;
        }

        /// <summary>
        /// Der Anbieter dieser Funktion samt Route als Momentaufnahme (Kopien) – oder null, wenn keine Route oder kein Anbieter mit dieser Id
        /// existiert. Eine Anfrage wird mit genau diesem Paar geprüft und gesendet; spätere Änderungen an den Einstellungen wirken erst bei der nächsten.
        /// </summary>
        internal (KiProviderConfig Provider, KiRoute Route)? Resolve(KiFeature f)
        {
            if (Routes == null || !Routes.TryGetValue(f, out KiRoute? route) || route == null || string.IsNullOrEmpty(route.ProviderId)) return null;
            string id = route.ProviderId;
            KiProviderConfig? p = Providers?.Find(x => x != null && string.Equals(x.Id, id, StringComparison.Ordinal));
            if (p == null) return null;
            KiRoute r = route.Copy();
            r.ProviderId = id;   // die Id, nach der der Anbieter gesucht wurde
            return (p.Copy(), r);
        }
    }

    /// <summary>
    /// Eine Zustimmung für eine Funktion bei einem Anbieter und diese Datenarten; mit <see cref="JobId"/> gilt sie für Läufe dieses Auftrags ohne
    /// Fenster, ohne für Anfragen im Fenster. Gespeichert in <see cref="KiGate.ConsentFile"/>.
    /// </summary>
    public sealed record KiConsent(KiFeature Feature, string ProviderId, KiData Sends, DateTime ConfirmedUtc, string? JobId);
}
