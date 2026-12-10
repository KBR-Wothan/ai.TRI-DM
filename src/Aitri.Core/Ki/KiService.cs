using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Der einzige Weg, die KI aufzurufen: prüft Einrichtung, Zustimmung und Monatslimit (<see cref="KiGate"/>), wählt Anbieter, Modell und Aufwand
    /// der Funktion, ruft den Anbieter und bucht den Verbrauch (<see cref="KiUsageLedger"/>). Blockiert → <see cref="KiBlockedException"/>, nie
    /// still gesendet. Schlüssel liegen nur im <see cref="ISecretStore"/> unter <see cref="KeyName"/>.
    /// <see cref="IsAvailable"/> und <see cref="Check"/> lesen Schlüssel- und Einstellungsdateien: nicht auf dem UI-Thread.
    /// </summary>
    public sealed class KiService
    {
        /// <summary>Modell, wenn weder die Route noch der Anbieter eines nennt (nur Anthropic).</summary>
        const string DefaultAnthropicModel = @"claude-opus-5-5";
        const string EffortLow = @"low", EffortMedium = @"medium";

        readonly KiSettings _settings;
        readonly KiGate _gate;
        readonly KiUsageLedger _ledger;
        readonly Func<KiProviderConfig, IKiProvider> _factory;
        readonly ISecretStore _secrets;

        public KiService(KiSettings s, KiGate gate, KiUsageLedger ledger, Func<KiProviderConfig, IKiProvider> factory, ISecretStore secrets)
        {
            _settings = s;
            _gate = gate;
            _ledger = ledger;
            _factory = factory;
            _secrets = secrets;
        }

        /// <summary>Name des Schlüssels eines Anbieters im <see cref="ISecretStore"/>: ki.&lt;Id&gt;.</summary>
        public static string KeyName(string providerId) => @"ki." + providerId;

        /// <summary>
        /// Die Funktion hat eine Route zu einem vorhandenen Anbieter, ein Modell ergibt sich (Route, Anbieter oder Vorgabe für Anthropic), und der
        /// Anbieter ist lokal oder hat einen Schlüssel.
        /// </summary>
        public bool IsAvailable(KiFeature f) => _settings.Resolve(f) is { } r && Usable(r.Provider, r.Route);

        /// <summary>Wie <see cref="KiGate.Check(KiFeature, KiData, bool, string?)"/>, zusätzlich NotConfigured, wenn nicht <see cref="IsAvailable"/>.</summary>
        public KiGateResult Check(KiFeature f, KiData sends, bool interactive, string? jobId)
            => _settings.Resolve(f) is { } r ? Check(f, r.Provider, r.Route, sends, interactive, jobId) : KiGateResult.NotConfigured;

        /// <summary>Prüfung für genau dieses (einmal aufgelöste) Paar aus Anbieter und Route.</summary>
        KiGateResult Check(KiFeature f, KiProviderConfig provider, KiRoute route, KiData sends, bool interactive, string? jobId)
            => Usable(provider, route) ? _gate.Check(f, provider, route, sends, interactive, jobId) : KiGateResult.NotConfigured;

        bool Usable(KiProviderConfig provider, KiRoute route)
            => ModelFor(provider, route).Length > 0 && (provider.IsLocal || !string.IsNullOrEmpty(_secrets.Get(KeyName(provider.Id))));

        /// <summary>Modell der Route, sonst des Anbieters, sonst bei Anthropic claude-opus-5-5; sonst leer (nicht eingerichtet).</summary>
        static string ModelFor(KiProviderConfig provider, KiRoute route)
            => !string.IsNullOrWhiteSpace(route.Model) ? route.Model
                : !string.IsNullOrWhiteSpace(provider.DefaultModel) ? provider.DefaultModel
                : provider.Kind == KiProviderKind.Anthropic ? DefaultAnthropicModel : "";

        /// <summary>
        /// Satz für die Rückfrage: welche Datenarten an welchen Anbieter gehen, z. B. „An Claude (Anthropic) gehen: Dateinamen, eingegebener Satz“;
        /// bei lokalen Anbietern mit „– verlässt den Rechner nicht“.
        /// </summary>
        public string DescribeSend(KiFeature f, KiData sends)
        {
            if (_settings.Resolve(f) is not { } r) return L.T("Für diese Funktion ist kein KI-Anbieter eingerichtet.");
            string name = string.IsNullOrWhiteSpace(r.Provider.Name) ? r.Provider.Id : r.Provider.Name;
            string text = L.F("An {0} gehen: {1}", name, DataNames(sends));
            return r.Provider.IsLocal ? text + " – " + L.T("verlässt den Rechner nicht") : text;
        }

        static string DataNames(KiData d)
        {
            var parts = new List<string>();
            if ((d & KiData.Names) != 0) parts.Add(L.T("Dateinamen"));
            if ((d & KiData.FileList) != 0) parts.Add(L.T("Dateiliste"));
            if ((d & KiData.Content) != 0) parts.Add(L.T("Dateiinhalt (Text)"));
            if ((d & KiData.Images) != 0) parts.Add(L.T("Seitenbilder"));
            if ((d & KiData.Sentence) != 0) parts.Add(L.T("eingegebener Satz"));
            if ((d & KiData.Hints) != 0) parts.Add(L.T("Hinweise zur Benennung"));
            return parts.Count == 0 ? L.T("keine Daten") : string.Join(", ", parts);
        }

        /// <summary>Wie <see cref="SendAsync(KiRequest, bool, string?, bool, CancellationToken)"/> ohne eben eingeholte Bestätigung.</summary>
        public Task<KiResult> SendAsync(KiRequest r, bool interactive, string? jobId, CancellationToken ct)
            => SendAsync(r, interactive, jobId, false, ct);

        /// <summary>
        /// Prüft (<see cref="Check"/>), ruft den Anbieter und bucht den Verbrauch, sobald er eine Antwort liefert – auch bei Ablehnung oder
        /// unbrauchbarem JSON; nicht bei Ausnahmen (Netz, Anmeldung, Abbruch). Läuft vollständig im Hintergrund.
        /// <paramref name="confirmedNow"/>: die Oberfläche hat für genau diese Anfrage ausdrücklich gefragt – übergeht NeedsConsent und LimitReached,
        /// aber nur bei <paramref name="interactive"/> = true. Ohne Fenster zählt allein die gespeicherte Zustimmung des Auftrags.
        /// Blockiert → <see cref="KiBlockedException"/>.
        /// </summary>
        public Task<KiResult> SendAsync(KiRequest r, bool interactive, string? jobId, bool confirmedNow, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(r);
            return Task.Run(() => SendCoreAsync(r, interactive, jobId, confirmedNow, ct), ct);
        }

        async Task<KiResult> SendCoreAsync(KiRequest r, bool interactive, string? jobId, bool confirmedNow, CancellationToken ct)
        {
            // einmal auflösen (Momentaufnahme): geprüft und gesendet wird mit genau diesem Anbieter und dieser Route
            if (_settings.Resolve(r.Feature) is not { } resolved) throw new KiBlockedException(KiGateResult.NotConfigured);
            var (provider, route) = resolved;
            KiGateResult g = Check(r.Feature, provider, route, r.Sends, interactive, jobId);
            bool askedNow = interactive && confirmedNow && (g is KiGateResult.NeedsConsent or KiGateResult.LimitReached);
            if (g != KiGateResult.Allowed && !askedNow) throw new KiBlockedException(g);

            string model = ModelFor(provider, route);
            string effort = !string.IsNullOrWhiteSpace(route.Effort) ? route.Effort
                : r.Feature == KiFeature.NameFromContent ? EffortMedium : EffortLow;

            ct.ThrowIfCancellationRequested();
            KiResult res = await _factory(provider).SendAsync(r, model, effort, ct).ConfigureAwait(false);
            Book(provider.Id, string.IsNullOrEmpty(res.Model) ? model : res.Model, res.Usage ?? new KiUsage(0, 0, 0));
            return res;
        }

        /// <summary>
        /// Bucht unter dem Modell, das geantwortet hat. Schlägt das Buchen fehl (Sperre nicht erhalten, Datei nicht schreibbar), bleibt die schon
        /// bezahlte Antwort gültig; der Fehler geht ins Protokoll.
        /// </summary>
        void Book(string providerId, string model, KiUsage u)
        {
            try { _ledger.Add(providerId, model, u, KiPrices.Cost(_settings.Prices, model, u)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning(@"KiService: Verbrauch nicht gebucht: " + e.Message);
            }
        }
    }
}
