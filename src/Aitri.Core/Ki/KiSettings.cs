using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace Aitri
{
    public enum KiProviderKind { Anthropic, OpenAiCompatible }

    /// <summary>
    /// Ein eingerichteter Anbieter. Der Schlüssel steht nie hier, sondern nur im <see cref="ISecretStore"/> unter
    /// <see cref="KiService.KeyName"/>; lokale Anbieter brauchen keinen.
    /// </summary>
    public sealed class KiProviderConfig
    {
        const string LocalSuffix = @".local";

        public string Id = "";
        public string Name = "";
        public KiProviderKind Kind;
        public string BaseUrl = "";
        /// <summary>Als „lokal“ eingerichtet; gilt nur zusammen mit einer lokalen Adresse (<see cref="StaysLocal"/>).</summary>
        public bool IsLocal;
        public string DefaultModel = "";

        public KiProviderConfig Copy() => (KiProviderConfig)MemberwiseClone();

        /// <summary>
        /// Verlassen die Daten den Rechner bzw. das eigene Netz nicht? Nur, wenn der Anbieter als lokal eingerichtet, OpenAI-kompatibel und seine
        /// Adresse lokal ist (<see cref="IsLocalAddress"/>) – ein von Hand als lokal markierter entfernter Dienst zählt nicht (Rückfrage ohne
        /// „bleibt im eigenen Rechner bzw. Netz“, Monatslimit gilt). Eine Methode, damit sie nicht in ki.json landet.
        /// </summary>
        public bool StaysLocal() => IsLocal && Kind == KiProviderKind.OpenAiCompatible && IsLocalAddress(BaseUrl);

        /// <summary>
        /// Das Ziel dieses Anbieters als Schlüssel: Art, Adresse (Schema, Host, Port, Pfad – ohne Groß-/Kleinschreibung und ohne „/“ am Ende;
        /// eine nicht lesbare Adresse als bereinigter Text) und ob die Daten im eigenen Netz bleiben (<see cref="StaysLocal"/>). Eine Zustimmung
        /// oder Vorautorisierung gilt nur, solange der Anbieter mit ihrer Id dasselbe Ziel hat (<see cref="JobPreauth.Target"/>). Eine Methode,
        /// damit sie nicht in ki.json landet.
        /// </summary>
        public string TargetKey()
        {
            string raw = (BaseUrl ?? "").Trim();
            string address = Uri.TryCreate(raw, UriKind.Absolute, out Uri? u) && u.Host.Length > 0
                ? u.Scheme + "://" + u.Host + ":" + u.Port.ToString(System.Globalization.CultureInfo.InvariantCulture) + u.AbsolutePath
                : raw;
            return Kind.ToString() + "|" + address.TrimEnd('/').ToLowerInvariant() + "|" + (StaysLocal() ? @"local" : @"remote");
        }

        /// <summary>
        /// Zeigt die http(s)-Adresse auf diesen Rechner oder das eigene Netz? Loopback (localhost, 127.0.0.0/8, ::1), private Adressen
        /// (10/8, 172.16/12, 192.168/16, fc00::/7) und Namen auf „.local“. Ein anderer Name zählt nicht (er kann überallhin zeigen).
        /// </summary>
        public static bool IsLocalAddress(string? url)
        {
            if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out Uri? u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
                return false;
            if (u.IsLoopback) return true;
            if (u.HostNameType == UriHostNameType.Dns)
                return u.Host.Length > LocalSuffix.Length && u.Host.EndsWith(LocalSuffix, StringComparison.OrdinalIgnoreCase);
            if (!IPAddress.TryParse(u.Host.Trim('[', ']'), out IPAddress? ip)) return false;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            byte[] b = ip.GetAddressBytes();
            return ip.AddressFamily == AddressFamily.InterNetwork
                ? b[0] == 10 || b[0] == 127 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)
                : ip.AddressFamily == AddressFamily.InterNetworkV6 && (IPAddress.IsLoopback(ip) || (b[0] & 0xFE) == 0xFC);
        }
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
        /// Diese (geltenden) Einstellungen mit allen Einschränkungen aus <paramref name="edited"/> – mit allem, was nie mehr senden lässt als
        /// bisher: entfernte Anbieter; ein Anbieter mit anderem Ziel (Art, Adresse) ist bis zum Speichern weg; „lokal“ aus; eine Funktion aus
        /// oder auf einen anderen Anbieter umgestellt (bis zum Speichern aus); „jedes Mal fragen“; ein neues oder niedrigeres Monatslimit.
        /// Lockerungen (anderes Modell, Funktion an, kein Limit …) bleiben draußen. Null, wenn <paramref name="edited"/> nichts einschränkt.
        /// Für Änderungen der Oberfläche, die sofort gelten müssen, auch wenn das Speichern scheitert.
        /// </summary>
        public KiSettings? RestrictedBy(KiSettings edited)
        {
            ArgumentNullException.ThrowIfNull(edited);
            KiSettings r = Clone();
            KiSettings e = edited.Clone();
            bool changed = false;
            foreach (KiProviderConfig p in r.Providers.ToList())
            {
                KiProviderConfig? q = e.Providers.Find(x => string.Equals(x.Id, p.Id, StringComparison.Ordinal));
                if (q == null || q.Kind != p.Kind || !string.Equals(q.BaseUrl.Trim(), p.BaseUrl.Trim(), StringComparison.Ordinal))
                {
                    r.Providers.Remove(p);
                    changed = true;
                }
                else if (p.IsLocal && !q.IsLocal)
                {
                    p.IsLocal = false;
                    changed = true;
                }
            }
            foreach (var (f, route) in r.Routes)
            {
                KiRoute? q = e.Routes.GetValueOrDefault(f);
                if (route.ProviderId.Length > 0 && !string.Equals(q?.ProviderId, route.ProviderId, StringComparison.Ordinal))
                {
                    route.ProviderId = "";
                    changed = true;
                }
                if (!route.AskEveryTime && q is { AskEveryTime: true })
                {
                    route.AskEveryTime = true;
                    changed = true;
                }
            }
            if (e.MonthlyLimitUsd is decimal limit && (r.MonthlyLimitUsd is not decimal old || limit < old))
            {
                r.MonthlyLimitUsd = limit;
                changed = true;
            }
            return changed ? r : null;
        }

        /// <summary>
        /// Der Anbieter dieser Funktion samt Route als Momentaufnahme (Kopien) – oder null, wenn keine Route oder kein Anbieter mit dieser Id
        /// existiert. Eine Anfrage wird mit genau diesem Paar geprüft und gesendet; spätere Änderungen an den Einstellungen wirken erst bei der nächsten.
        /// </summary>
        internal (KiProviderConfig Provider, KiRoute Route)? Resolve(KiFeature f) => Resolve(f, null);

        /// <summary>
        /// Wie <see cref="Resolve(KiFeature)"/>, aber mit einer eigenen Route (die eines Jobs, <see cref="InboxJob.Route"/>) statt der Route der
        /// Funktion: <paramref name="overrideRoute"/> null = die Route der Funktion; sonst gilt nur sie – ohne Anbieter-Id oder mit einem Anbieter,
        /// den es nicht gibt, ist nichts eingerichtet (kein Rückfall auf die Route der Funktion). Die übergebene Route wird kopiert, nie verändert.
        /// </summary>
        internal (KiProviderConfig Provider, KiRoute Route)? Resolve(KiFeature f, KiRoute? overrideRoute)
        {
            KiRoute? route = overrideRoute;
            if (route == null && (Routes == null || !Routes.TryGetValue(f, out route))) return null;
            if (route == null) return null;
            string? id = route.ProviderId;
            if (string.IsNullOrEmpty(id)) return null;
            KiProviderConfig? p = Providers?.Find(x => x != null && string.Equals(x.Id, id, StringComparison.Ordinal));
            if (p == null) return null;
            KiRoute r = route.Copy();
            r.ProviderId = id;   // die Id, nach der der Anbieter gesucht wurde
            r.Model ??= "";
            r.Effort ??= "";
            return (p.Copy(), r);
        }
    }

    /// <summary>
    /// Eine Zustimmung für eine Funktion bei einem Anbieter und diese Datenarten; mit <see cref="JobId"/> gilt sie für Läufe dieses Auftrags ohne
    /// Fenster, ohne für Anfragen im Fenster. Gespeichert in <see cref="KiGate.ConsentFile"/>.
    /// <see cref="Target"/>: das Ziel des Anbieters beim Zustimmen (<see cref="KiProviderConfig.TargetKey"/>) – setzt <see cref="KiGate.Confirm"/>
    /// selbst; die Zustimmung gilt nur, solange der Anbieter dieses Ziel hat. Zeilen ohne Ziel (aus Stand 2) gelten für keines: einmal neu fragen.
    /// </summary>
    public sealed record KiConsent(KiFeature Feature, string ProviderId, KiData Sends, DateTime ConfirmedUtc, string? JobId, string Target = "");
}
