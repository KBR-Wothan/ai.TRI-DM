using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Aitri
{
    public enum KiGateResult { Allowed, NeedsConsent, LimitReached, NotConfigured, Denied }

    /// <summary>Eine Anfrage wurde nicht gesendet: <see cref="Result"/> sagt warum, die Meldung ist übersetzt.</summary>
    public sealed class KiBlockedException(KiGateResult result) : Exception(MessageFor(result))
    {
        public KiGateResult Result { get; } = result;

        static string MessageFor(KiGateResult r) => r switch
        {
            KiGateResult.NotConfigured => L.T("Für diese Funktion ist kein KI-Anbieter eingerichtet."),
            KiGateResult.NeedsConsent => L.T("Ohne Zustimmung wird nichts an die KI gesendet."),
            KiGateResult.LimitReached => L.T("Das Monatslimit für KI-Anfragen ist erreicht."),
            KiGateResult.Denied => L.T("Für diesen Auftrag ist keine Zustimmung gespeichert – es wurde nichts gesendet."),
            _ => r.ToString(),
        };
    }

    /// <summary>
    /// Entscheidet vor jeder Anfrage, ob gesendet werden darf (Grundregeln 3, 5, 7, 8). Eine Zustimmung gilt je Funktion und Anbieter für die
    /// genannten Datenarten; fragt eine Anfrage mehr Datenarten an oder wechselt der Anbieter, ist neu zuzustimmen. Zustimmungen stehen in
    /// <see cref="ConsentFile"/> (über den <see cref="SettingsStore"/>); jede Prüfung sieht nach, ob sich die Datei geändert hat – ein anderer
    /// Prozess kann zugestimmt oder widerrufen haben. Kann nicht gespeichert werden, gelten die dieser Sitzung. Liest Dateien: nicht auf dem UI-Thread.
    /// </summary>
    public sealed class KiGate
    {
        public const string ConsentFile = @"ki-consent.json";

        readonly KiSettings _settings;
        readonly SettingsStore _store;
        readonly KiUsageLedger _ledger;
        readonly object _sync = new();
        List<KiConsent> _consents;
        /// <summary>Inhalt der Datei beim letzten Laden (null: fehlte oder nicht lesbar).</summary>
        string? _loadedText;

        public KiGate(KiSettings settings, SettingsStore store, KiUsageLedger ledger)
        {
            _settings = settings;
            _store = store;
            _ledger = ledger;
            _consents = store.Place.CanSave ? [] : Load();   // speicherbar: geladen wird bei der ersten Prüfung (Current)
        }

        /// <summary>
        /// Darf eine Anfrage dieser Funktion mit diesen Datenarten gesendet werden?
        /// <list type="bullet">
        /// <item>NotConfigured: keine Route oder ihr Anbieter fehlt.</item>
        /// <item>interactive = false (Lauf ohne Fenster): nur mit einer gespeicherten Zustimmung genau dieses Auftrags (<paramref name="jobId"/>),
        /// sonst Denied; „jedes Mal fragen“ gilt hier nicht – der Auftrag ist ausdrücklich vorab erlaubt.</item>
        /// <item>Monatslimit (nicht für lokale Anbieter): Kosten des laufenden Monats ≥ Limit → LimitReached – im Fenster vor NeedsConsent, damit die
        /// Rückfrage beides zeigt.</item>
        /// <item>interactive = true: „jedes Mal fragen“ oder keine passende Zustimmung (ohne Auftrag oder dieses Auftrags) → NeedsConsent.</item>
        /// </list>
        /// </summary>
        public KiGateResult Check(KiFeature f, KiData sends, bool interactive, string? jobId)
        {
            if (_settings.Resolve(f) is not { } resolved) return KiGateResult.NotConfigured;
            var (provider, route) = resolved;
            jobId = Norm(jobId);
            bool consented;
            lock (_sync)
            {
                List<KiConsent> list = Current();
                consented = interactive
                    ? !route.AskEveryTime && list.Any(c => Covers(c, f, provider.Id, sends) && (c.JobId == null || c.JobId == jobId))
                    : jobId != null && list.Any(c => Covers(c, f, provider.Id, sends) && c.JobId == jobId);
            }
            if (!interactive && !consented) return KiGateResult.Denied;
            if (!provider.IsLocal && _settings.MonthlyLimitUsd is decimal limit && _ledger.MonthCostUsd(_ledger.CurrentUtc) >= limit)
                return KiGateResult.LimitReached;
            return consented ? KiGateResult.Allowed : KiGateResult.NeedsConsent;
        }

        /// <summary>
        /// Speichert eine Zustimmung. Eine frühere für dieselbe Funktion, denselben Anbieter und denselben Auftrag wird um die neuen Datenarten
        /// erweitert (zugestimmt ist beides).
        /// </summary>
        public void Confirm(KiConsent c)
        {
            ArgumentNullException.ThrowIfNull(c);
            ArgumentException.ThrowIfNullOrEmpty(c.ProviderId);
            string? job = Norm(c.JobId);
            lock (_sync)
            {
                List<KiConsent> list = Current();
                KiData sends = c.Sends;
                foreach (KiConsent old in list.Where(x => Same(x, c.Feature, c.ProviderId, job))) sends |= old.Sends;
                Save(list.Where(x => !Same(x, c.Feature, c.ProviderId, job)).Append(c with { Sends = sends, JobId = job }).ToList());
            }
        }

        /// <summary>Nimmt die Zustimmungen dieser Funktion zurück (bei allen Anbietern): ohne Auftrag die für das Fenster, sonst die dieses Auftrags.</summary>
        public void Revoke(KiFeature f, string? jobId)
        {
            jobId = Norm(jobId);
            lock (_sync)
            {
                List<KiConsent> list = Current();
                List<KiConsent> rest = list.Where(x => !(x.Feature == f && x.JobId == jobId)).ToList();
                if (rest.Count != list.Count) Save(rest);
            }
        }

        static string? Norm(string? jobId) => string.IsNullOrEmpty(jobId) ? null : jobId;

        static bool Same(KiConsent c, KiFeature f, string providerId, string? jobId)
            => c.Feature == f && string.Equals(c.ProviderId, providerId, StringComparison.Ordinal) && c.JobId == jobId;

        static bool Covers(KiConsent c, KiFeature f, string providerId, KiData sends)
            => c.Feature == f && string.Equals(c.ProviderId, providerId, StringComparison.Ordinal) && (c.Sends & sends) == sends;

        /// <summary>
        /// Unter _sync: die geltenden Zustimmungen – aus der Datei, wenn gespeichert werden kann, sonst die dieser Sitzung. Neu geladen wird nur,
        /// wenn sich der Inhalt geändert hat: eine kaputte Datei wird so einmal gesichert, nicht bei jeder Prüfung wieder.
        /// </summary>
        List<KiConsent> Current()
        {
            if (!_store.Place.CanSave) return _consents;
            string? text;
            try
            {
                string path = Path.Combine(_store.Place.Dir, ConsentFile);
                text = File.Exists(path) ? File.ReadAllText(path) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { text = null; }
            if (text == null || !string.Equals(text, _loadedText, StringComparison.Ordinal))
            {
                _consents = Load();
                _loadedText = text;
            }
            return _consents;
        }

        List<KiConsent> Load()
            => (_store.Load<List<KiConsent>>(ConsentFile) ?? [])
                .Where(c => c != null && !string.IsNullOrEmpty(c.ProviderId))
                .Select(c => c with { JobId = Norm(c.JobId) })
                .ToList();

        /// <summary>Unter _sync. Ohne Speicherort (CanSave = false) bleibt es bei dieser Sitzung.</summary>
        void Save(List<KiConsent> list)
        {
            _consents = list;
            _store.Save(ConsentFile, list);
        }
    }
}
