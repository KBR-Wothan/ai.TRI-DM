using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Was die Oberfläche vor dem Senden im Fenster wissen muss, aus einer Momentaufnahme der Einstellungen: das Ergebnis der Prüfung, der Anbieter
    /// (Id, null ohne Route) samt „jedes Mal fragen“ seiner Route, der Satz für die Rückfrage (<see cref="KiService.DescribeSend(KiFeature, KiData)"/>) und – nur bei
    /// <see cref="KiGateResult.LimitReached"/> – Kosten des Monats und Limit.
    /// </summary>
    public sealed record KiSendCheck(KiGateResult Result, string? ProviderId, bool AskEveryTime, string Description, KiLimit? Limit);

    /// <summary>
    /// Der einzige Weg, die KI aufzurufen: prüft Einrichtung, Zustimmung und Monatslimit (<see cref="KiGate"/>), wählt Anbieter, Modell und Aufwand
    /// der Funktion, ruft den Anbieter und bucht den Verbrauch (<see cref="KiUsageLedger"/>). Blockiert → <see cref="KiBlockedException"/>, nie
    /// still gesendet. Schlüssel liegen nur im <see cref="ISecretStore"/> unter <see cref="KeyName"/>.
    /// Die Einstellungen ersetzt die Oberfläche als Ganzes (<see cref="UpdateSettings"/>); jede Prüfung und jede Anfrage arbeitet mit einer
    /// Momentaufnahme. Die Route-Varianten (Belegeingang: ein Job mit eigener Route, <see cref="InboxJob.Route"/>) lösen über
    /// <c>KiSettings.Resolve(f, route)</c> auf: route null = die Route der Funktion in ki.json. Alle Varianten von IsAvailable, Check,
    /// CheckInteractive und DescribeSend lesen Schlüssel- bzw. Zustimmungs- und Verbrauchsdateien: nie auf dem UI-Thread.
    /// </summary>
    public sealed class KiService
    {
        /// <summary>Modell, wenn weder die Route noch der Anbieter eines nennt (nur Anthropic).</summary>
        const string DefaultAnthropicModel = @"claude-opus-5-5";
        const string EffortLow = @"low", EffortMedium = @"medium";

        KiSettings _settings;   // nur über Volatile: ersetzt wird sie als Ganzes, geändert nie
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

        /// <summary>Die geltenden Einstellungen – nur lesen; ändern über eine Kopie (<see cref="KiSettings.Clone"/>) und <see cref="UpdateSettings"/>.</summary>
        public KiSettings Settings => Volatile.Read(ref _settings);

        /// <summary>Das Tor der Zustimmungen (Zustimmen und Zurücknehmen aus der Oberfläche).</summary>
        public KiGate Gate => _gate;

        /// <summary>Der Verbrauchszähler (Anzeige des Monats).</summary>
        public KiUsageLedger Ledger => _ledger;

        /// <summary>
        /// Neue Einstellungen (von der Oberfläche als Kopie bearbeitet und gespeichert) gelten ab der nächsten Prüfung bzw. Anfrage, auch im Tor;
        /// laufende Anfragen behalten ihre Momentaufnahme. Das übergebene Objekt gehört danach dem Dienst: niemand ändert es mehr.
        /// </summary>
        public void UpdateSettings(KiSettings s)
        {
            ArgumentNullException.ThrowIfNull(s);
            _gate.UpdateSettings(s);
            Volatile.Write(ref _settings, s);
        }

        /// <summary>Name des Schlüssels eines Anbieters im <see cref="ISecretStore"/>: ki.&lt;Id&gt;.</summary>
        public static string KeyName(string providerId) => @"ki." + providerId;

        /// <summary>
        /// Die Funktion hat eine Route zu einem vorhandenen Anbieter, ein Modell ergibt sich (Route, Anbieter oder Vorgabe für Anthropic), und der
        /// Anbieter ist lokal (<see cref="KiProviderConfig.StaysLocal"/>) oder hat einen Schlüssel. Liest den Schlüssel: nicht auf dem UI-Thread.
        /// </summary>
        public bool IsAvailable(KiFeature f) => IsAvailable(f, null);

        /// <summary>
        /// Wie <see cref="IsAvailable(KiFeature)"/> mit einer eigenen Route (null = die Route der Funktion in ki.json; sonst gilt nur sie). Liest
        /// den Schlüssel (<see cref="ISecretStore"/>): nie auf dem UI-Thread.
        /// </summary>
        public bool IsAvailable(KiFeature f, KiRoute? route) => Settings.Resolve(f, route) is { } r && Usable(r.Provider, r.Route);

        /// <summary>Wie <see cref="KiGate.Check(KiFeature, KiData, bool, string?)"/>, zusätzlich NotConfigured, wenn nicht <see cref="IsAvailable(KiFeature)"/>.</summary>
        public KiGateResult Check(KiFeature f, KiData sends, bool interactive, string? jobId) => Check(f, sends, interactive, jobId, null);

        /// <summary>
        /// Vorprüfung mit einer eigenen Route (null = die Route der Funktion in ki.json), z. B. vor einem Lauf des Belegeingangs: Denied
        /// („Zustimmung fehlt“), LimitReached („Monatslimit“ – ohne Fenster auch bei beschädigter Verbrauchsdatei, dann sagt
        /// <see cref="KiUsageLedger.IsDamaged"/> den Grund), NotConfigured, Allowed. Liest Schlüssel, Zustimmungen und Verbrauch: nie auf dem UI-Thread.
        /// </summary>
        public KiGateResult Check(KiFeature f, KiData sends, bool interactive, string? jobId, KiRoute? route)
        {
            KiSettings s = Settings;
            return s.Resolve(f, route) is { } r ? Check(s, f, r.Provider, r.Route, sends, interactive, jobId) : KiGateResult.NotConfigured;
        }

        /// <summary>Prüfung für genau dieses (einmal aufgelöste) Paar aus Anbieter und Route aus der Momentaufnahme <paramref name="s"/>.</summary>
        KiGateResult Check(KiSettings s, KiFeature f, KiProviderConfig provider, KiRoute route, KiData sends, bool interactive, string? jobId)
            => Usable(provider, route) ? _gate.Check(s, f, provider, route, sends, interactive, jobId) : KiGateResult.NotConfigured;

        /// <summary>
        /// Prüfung vor dem Senden im Fenster samt allem, was die Rückfrage zeigt (<see cref="KiSendCheck"/>) – alles aus derselben Momentaufnahme.
        /// Nach der Rückfrage sendet <see cref="SendConfirmedAsync"/> nur an genau diesen Anbieter. Ist die Verbrauchsdatei beschädigt und gilt
        /// für den Anbieter ein Monatslimit, bleibt das Ergebnis wie bisher, aber der Satz der Rückfrage nennt den Grund
        /// (<see cref="KiGate.LedgerDamagedMessage"/>). Liest Dateien: nie auf dem UI-Thread.
        /// </summary>
        public KiSendCheck CheckInteractive(KiFeature f, KiData sends)
        {
            KiSettings s = Settings;
            if (s.Resolve(f) is not { } r)
                return new KiSendCheck(KiGateResult.NotConfigured, null, false, L.T("Für diese Funktion ist kein KI-Anbieter eingerichtet."), null);
            KiGateResult g = Check(s, f, r.Provider, r.Route, sends, true, null);
            KiLimit? limit = g == KiGateResult.LimitReached && s.MonthlyLimitUsd is decimal max
                ? new KiLimit(_ledger.MonthCostUsd(_ledger.CurrentUtc), max)
                : null;
            string description = Describe(r.Provider, sends);
            // im Fenster zählt der Monat wie bisher; die Rückfrage sagt aber, warum Läufe ohne Fenster gerade nichts senden
            if (g != KiGateResult.Allowed && _gate.LedgerBlocks(s, r.Provider)) description += "\n" + KiGate.LedgerDamagedMessage;
            return new KiSendCheck(g, r.Provider.Id, r.Route.AskEveryTime, description, limit);
        }

        /// <summary>Ein Modell ergibt sich, und der Anbieter ist wirklich lokal (<see cref="KiProviderConfig.StaysLocal"/>, nie IsLocal allein) oder hat einen Schlüssel.</summary>
        bool Usable(KiProviderConfig provider, KiRoute route)
            => ModelFor(provider, route).Length > 0 && (provider.StaysLocal() || !string.IsNullOrEmpty(_secrets.Get(KeyName(provider.Id))));

        /// <summary>Modell der Route, sonst des Anbieters, sonst bei Anthropic claude-opus-5-5; sonst leer (nicht eingerichtet).</summary>
        public static string ModelFor(KiProviderConfig provider, KiRoute route)
            => !string.IsNullOrWhiteSpace(route.Model) ? route.Model
                : !string.IsNullOrWhiteSpace(provider.DefaultModel) ? provider.DefaultModel
                : provider.Kind == KiProviderKind.Anthropic ? DefaultAnthropicModel : "";

        /// <summary>
        /// Satz für die Rückfrage: welche Datenarten an welchen Anbieter gehen, z. B. „An Claude (Anthropic) gehen: Dateinamen, eingegebener Satz“;
        /// bei lokalen Anbietern (<see cref="KiProviderConfig.StaysLocal"/>) mit „– bleibt im eigenen Rechner bzw. Netz“.
        /// </summary>
        public string DescribeSend(KiFeature f, KiData sends) => DescribeSend(f, sends, null);

        /// <summary>
        /// Wie <see cref="DescribeSend(KiFeature, KiData)"/> für eine eigene Route (null = die Route der Funktion in ki.json) – der Text für die
        /// Vorautorisierung eines Jobs. Ohne Dateizugriff.
        /// </summary>
        public string DescribeSend(KiFeature f, KiData sends, KiRoute? route)
            => Settings.Resolve(f, route) is { } r ? Describe(r.Provider, sends) : L.T("Für diese Funktion ist kein KI-Anbieter eingerichtet.");

        static string Describe(KiProviderConfig provider, KiData sends)
        {
            string name = string.IsNullOrWhiteSpace(provider.Name) ? provider.Id : provider.Name;
            string text = L.F("An {0} gehen: {1}", name, DataNames(sends));
            return provider.StaysLocal() ? text + " – " + L.T("bleibt im eigenen Rechner bzw. Netz") : text;
        }

        static string DataNames(KiData d)
        {
            var parts = new List<string>();
            if ((d & KiData.Names) != 0) parts.Add(L.T("Dateinamen"));
            if ((d & KiData.FileList) != 0) parts.Add(L.T("Dateiliste"));
            if ((d & KiData.Content) != 0) parts.Add(L.T("Dateiinhalt (Text)"));
            if ((d & KiData.Images) != 0) parts.Add(L.T("Seitenbilder"));
            if ((d & KiData.Sentence) != 0) parts.Add(L.T("eingegebener Satz"));
            if ((d & KiData.Hints) != 0) parts.Add(L.T("Hinweise und Absenderliste"));   // Namen aus dem Inhalt: beides geht mit
            if ((d & KiData.Error) != 0) parts.Add(L.T("Fehlermeldung und Pfad (ohne Benutzerordner)"));
            return parts.Count == 0 ? L.T("keine Daten") : string.Join(", ", parts);
        }

        /// <summary>Wie <see cref="SendAsync(KiRequest, bool, string?, bool, CancellationToken)"/> ohne eben eingeholte Bestätigung.</summary>
        public Task<KiResult> SendAsync(KiRequest r, bool interactive, string? jobId, CancellationToken ct)
            => SendAsync(r, interactive, jobId, false, ct);

        /// <summary>
        /// Prüft (<see cref="Check(KiFeature, KiData, bool, string?)"/>), ruft den Anbieter und bucht den Verbrauch, sobald er eine Antwort liefert – auch bei Ablehnung oder
        /// unbrauchbarem JSON; nicht bei Ausnahmen (Netz, Anmeldung, Abbruch). Läuft vollständig im Hintergrund.
        /// <paramref name="confirmedNow"/>: die Oberfläche hat für genau diese Anfrage ausdrücklich gefragt – übergeht NeedsConsent und LimitReached,
        /// aber nur bei <paramref name="interactive"/> = true. Ohne Fenster zählt allein die gespeicherte Zustimmung des Auftrags.
        /// Blockiert → <see cref="KiBlockedException"/>.
        /// </summary>
        public Task<KiResult> SendAsync(KiRequest r, bool interactive, string? jobId, bool confirmedNow, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(r);
            return Task.Run(() => SendCoreAsync(r, interactive, jobId, confirmedNow, null, null, ct), ct);
        }

        /// <summary>
        /// Senden für einen Job (Belegeingang): immer ohne Fenster (interactive = false) mit der gespeicherten Zustimmung genau dieses Jobs
        /// (<paramref name="jobId"/>, Format <c>job.Id.ToString("N")</c>) bei Anbieter und Ziel der Route; Zustimmungen im Fenster zählen nicht,
        /// „Jedes Mal fragen“ sperrt immer (R23). <paramref name="route"/>: die eigene Route des Jobs, null = die Route der Funktion in ki.json.
        /// Aufwand ohne Angabe der Route: medium. Blockiert → <see cref="KiBlockedException"/> (bei beschädigter Verbrauchsdatei mit
        /// <see cref="KiGate.LedgerDamagedMessage"/>), nichts gesendet. Läuft vollständig im Hintergrund.
        /// </summary>
        public Task<KiResult> SendJobAsync(KiRequest r, string jobId, KiRoute? route, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(r);
            ArgumentException.ThrowIfNullOrEmpty(jobId);
            KiRoute? snapshot = route?.Copy();   // Momentaufnahme: spätere Änderungen an der Route des Jobs wirken erst beim nächsten Senden
            return Task.Run(() => SendCoreAsync(r, false, jobId, false, null, snapshot, ct), ct);
        }

        /// <summary>
        /// Senden nach der Rückfrage im Fenster (<see cref="CheckInteractive"/>): wie SendAsync mit interactive = true, ohne Auftrag und eben
        /// bestätigt – aber nur, solange die Funktion noch zu dem Anbieter <paramref name="confirmedProviderId"/> führt, für den gefragt wurde.
        /// Hat sich die Route seither geändert → <see cref="KiBlockedException"/> (NeedsConsent), nichts gesendet.
        /// </summary>
        public Task<KiResult> SendConfirmedAsync(KiRequest r, string confirmedProviderId, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(r);
            ArgumentException.ThrowIfNullOrEmpty(confirmedProviderId);
            return Task.Run(() => SendCoreAsync(r, true, null, true, confirmedProviderId, null, ct), ct);
        }

        async Task<KiResult> SendCoreAsync(KiRequest r, bool interactive, string? jobId, bool confirmedNow, string? confirmedProviderId,
            KiRoute? overrideRoute, CancellationToken ct)
        {
            // einmal auflösen (Momentaufnahme): geprüft und gesendet wird mit genau diesem Anbieter und dieser Route
            KiSettings s = Settings;
            if (s.Resolve(r.Feature, overrideRoute) is not { } resolved) throw new KiBlockedException(KiGateResult.NotConfigured);
            var (provider, route) = resolved;
            KiGateResult g = Check(s, r.Feature, provider, route, r.Sends, interactive, jobId);
            bool sameProvider = confirmedProviderId == null || string.Equals(provider.Id, confirmedProviderId, StringComparison.Ordinal);
            bool askedNow = interactive && confirmedNow && sameProvider && (g is KiGateResult.NeedsConsent or KiGateResult.LimitReached);
            if (g == KiGateResult.Allowed && !sameProvider) g = KiGateResult.NeedsConsent;   // gefragt wurde für einen anderen Anbieter
            if (g != KiGateResult.Allowed && !askedNow)
            {
                AppLog.Info(@"KI: " + r.Feature + @" an " + provider.Id + @" nicht gesendet: " + g + (jobId != null ? @" (Job)" : ""));
                throw new KiBlockedException(g, g == KiGateResult.LimitReached && !interactive && _gate.LedgerBlocks(s, provider) ? KiGate.LedgerDamagedMessage : null);
            }

            string model = ModelFor(provider, route);
            string effort = !string.IsNullOrWhiteSpace(route.Effort) ? route.Effort
                : r.Feature is KiFeature.NameFromContent or KiFeature.Inbox or KiFeature.Organize or KiFeature.ShortenNames
                    or KiFeature.CleanupHints ? EffortMedium : EffortLow;

            ct.ThrowIfCancellationRequested();
            KiResult res;
            // Programmprotokoll: Funktion, Anbieter, Modell, Art der Daten, Dauer, Tokens, Ergebnis – nie Inhalt, Antwort oder Schlüssel
            string what = @"KI: " + r.Feature + @" an " + provider.Id + @"/" + model + @" (" + r.Sends + (jobId != null ? @", Job" : "") + @")";
            var watch = Stopwatch.StartNew();
            try
            {
                res = await _factory(provider).SendAsync(r, model, effort, ct).ConfigureAwait(false);
            }
            catch (HttpRequestException ex) when (_secrets.Get(KeyName(provider.Id))?.Trim() is { Length: > 0 } key   // die Anbieter senden den getrimmten Schlüssel, auch lokale (Bearer)
                && ex.Message.Contains(key, StringComparison.Ordinal))
            {
                AppLog.Warn(what + @" gescheitert nach " + watch.ElapsedMilliseconds + @" ms: " + ex.GetType().Name + @" " + (int?)ex.StatusCode);
                // nie ein Schlüssel in einer Meldung, auch wenn ein Anbieter ihn mitschickt: Text ohne Schlüssel, ohne innere Ausnahme
                throw new HttpRequestException(ex.HttpRequestError, KiSafeMessage.Scrub(ex.Message, key), null, ex.StatusCode);
            }
            catch (OperationCanceledException)
            {
                AppLog.Info(what + @" abgebrochen nach " + watch.ElapsedMilliseconds + @" ms");
                throw;
            }
            catch (Exception ex)
            {
                // nur Art und Statuscode: eine Meldung des Anbieters könnte Teile der Anfrage enthalten
                AppLog.Warn(what + @" gescheitert nach " + watch.ElapsedMilliseconds + @" ms: " + ex.GetType().Name
                    + (ex is HttpRequestException { StatusCode: { } code } ? @" " + (int)code : ""));
                throw;
            }
            KiUsage usage = res.Usage ?? new KiUsage(0, 0, 0);
            AppLog.Info(what + @" " + (res.Json != null ? @"beantwortet" : res.IsRefusal ? @"abgelehnt" : @"unbrauchbar") + @" in " + watch.ElapsedMilliseconds
                + @" ms, Tokens ein " + usage.InputTokens + @" / aus " + usage.OutputTokens + @" / Cache " + usage.CacheReadTokens
                + (string.IsNullOrEmpty(res.Model) || res.Model == model ? "" : @", Modell " + res.Model));
            Book(s, provider.Id, string.IsNullOrEmpty(res.Model) ? model : res.Model, usage);
            return res;
        }

        /// <summary>
        /// Bucht den Verbrauch eines Verbindungstests (<see cref="IKiProvider.TestAsync"/>, der diesen Dienst absichtlich umgeht – er kostet
        /// aber auch) mit den Preisen der geltenden Einstellungen. Liest und schreibt eine Datei: nicht auf dem UI-Thread.
        /// </summary>
        public void BookTest(string providerId, string model, KiUsage u)
        {
            ArgumentException.ThrowIfNullOrEmpty(providerId);
            Book(Settings, providerId, model, u ?? new KiUsage(0, 0, 0));
        }

        /// <summary>
        /// Bucht unter dem Modell, das geantwortet hat (Preise aus der Momentaufnahme der Anfrage). Schlägt das Buchen fehl (Sperre nicht erhalten,
        /// Datei nicht schreibbar), bleibt die schon bezahlte Antwort gültig; der Fehler geht ins Protokoll.
        /// </summary>
        void Book(KiSettings s, string providerId, string model, KiUsage u)
        {
            try { _ledger.Add(providerId, model, u, KiPrices.Cost(s.Prices, model, u)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning(@"KiService: Verbrauch nicht gebucht: " + e.Message);
            }
        }
    }
}
