using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Aitri
{
    public enum KiGateResult { Allowed, NeedsConsent, LimitReached, NotConfigured, Denied }

    /// <summary>Antwort auf die Rückfrage vor dem Senden: nichts senden, diese eine Anfrage senden, oder senden und für die Funktion nicht mehr fragen.</summary>
    public enum KiConsentChoice { Cancel, Send, SendAndRemember }

    /// <summary>Das Monatslimit ist erreicht: geschätzte Kosten des laufenden Monats und das Limit, beide in USD.</summary>
    public sealed record KiLimit(decimal SpentUsd, decimal LimitUsd);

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
    /// genannten Datenarten; fragt eine Anfrage mehr Datenarten an oder wechselt der Anbieter, ist neu zuzustimmen. Zustimmungen stehen nur in
    /// <see cref="ConsentFile"/> (über den <see cref="SettingsStore"/>); jede Prüfung sieht nach, ob sich die Datei geändert hat – ein anderer
    /// Prozess kann zugestimmt oder widerrufen haben. Ist sie nicht lesbar, gilt bei der Prüfung keine Zustimmung (nichts wird gesendet);
    /// Zustimmen und Widerrufen werfen dann eine IOException, ebenso wenn nicht gespeichert werden kann – nie gilt etwas nur scheinbar.
    /// Liest und schreibt Dateien: nicht auf dem UI-Thread.
    /// </summary>
    public sealed class KiGate
    {
        public const string ConsentFile = @"ki-consent.json";

        KiSettings _settings;   // nur über Volatile: ersetzt wird sie als Ganzes (UpdateSettings), geändert nie
        readonly SettingsStore _store;
        readonly KiUsageLedger _ledger;
        readonly object _sync = new();
        List<KiConsent> _consents = [];
        /// <summary>Inhalt der Datei beim letzten Laden (null: fehlte, nicht lesbar oder seither selbst geschrieben).</summary>
        string? _loadedText;

        public KiGate(KiSettings settings, SettingsStore store, KiUsageLedger ledger)
        {
            _settings = settings;
            _store = store;
            _ledger = ledger;
        }

        string FilePath => Path.Combine(_store.Place.Dir, ConsentFile);

        /// <summary>
        /// Lässt sich eine Zustimmung speichern (Einstellungsort beschreibbar, <see cref="ConsentFile"/> nicht unlesbar)? Sonst würfe
        /// <see cref="Confirm"/> – die Oberfläche bietet „nicht mehr fragen“ dann gar nicht an. Ohne Dateizugriff.
        /// </summary>
        public bool CanSave => _store.Place.CanSave && !_store.Unreadable.Contains(ConsentFile);

        /// <summary>Neue Einstellungen gelten ab der nächsten Prüfung (über <see cref="KiService.UpdateSettings"/>).</summary>
        internal void UpdateSettings(KiSettings s) => Volatile.Write(ref _settings, s);

        /// <summary>
        /// Darf eine Anfrage dieser Funktion mit diesen Datenarten gesendet werden?
        /// <list type="bullet">
        /// <item>NotConfigured: keine Route oder ihr Anbieter fehlt.</item>
        /// <item>interactive = false (Lauf ohne Fenster): nur mit einer gespeicherten Zustimmung genau dieses Auftrags (<paramref name="jobId"/>)
        /// und ohne „jedes Mal fragen“ (R23), sonst Denied.</item>
        /// <item>Monatslimit (nicht für lokale Anbieter, <see cref="KiProviderConfig.StaysLocal"/>): Kosten des laufenden Monats ≥ Limit → LimitReached – im Fenster vor NeedsConsent, damit die
        /// Rückfrage beides zeigt.</item>
        /// <item>interactive = true: „jedes Mal fragen“ oder keine passende Zustimmung (ohne Auftrag oder dieses Auftrags) → NeedsConsent.</item>
        /// </list>
        /// </summary>
        public KiGateResult Check(KiFeature f, KiData sends, bool interactive, string? jobId)
        {
            KiSettings s = Volatile.Read(ref _settings);
            return s.Resolve(f) is { } r ? Check(s, f, r.Provider, r.Route, sends, interactive, jobId) : KiGateResult.NotConfigured;
        }

        /// <summary>
        /// Wie <see cref="Check(KiFeature, KiData, bool, string?)"/> für ein schon aufgelöstes Paar aus Anbieter und Route; das Monatslimit kommt
        /// aus derselben Momentaufnahme <paramref name="s"/> der Einstellungen wie das Paar.
        /// </summary>
        internal KiGateResult Check(KiSettings s, KiFeature f, KiProviderConfig provider, KiRoute route, KiData sends, bool interactive, string? jobId)
        {
            jobId = Norm(jobId);
            bool consented;
            lock (_sync)
            {
                List<KiConsent> list = Current();
                consented = !route.AskEveryTime && (interactive
                    ? list.Any(c => Covers(c, f, provider.Id, sends) && (c.JobId == null || c.JobId == jobId))
                    : jobId != null && list.Any(c => Covers(c, f, provider.Id, sends) && c.JobId == jobId));
            }
            if (!interactive && !consented) return KiGateResult.Denied;
            if (!provider.StaysLocal() && s.MonthlyLimitUsd is decimal limit && _ledger.MonthCostUsd(_ledger.CurrentUtc) >= limit)
                return KiGateResult.LimitReached;
            return consented ? KiGateResult.Allowed : KiGateResult.NeedsConsent;
        }

        /// <summary>
        /// Speichert eine Zustimmung. Eine frühere für dieselbe Funktion, denselben Anbieter und denselben Auftrag wird um die neuen Datenarten
        /// erweitert (zugestimmt ist beides). Datei nicht lesbar oder Speichern nicht möglich → IOException, nichts geändert.
        /// </summary>
        public void Confirm(KiConsent c)
        {
            ArgumentNullException.ThrowIfNull(c);
            ArgumentException.ThrowIfNullOrEmpty(c.ProviderId);
            string? job = Norm(c.JobId);
            lock (_sync)
            {
                List<KiConsent> list = LoadForChange();
                KiData sends = c.Sends;
                foreach (KiConsent old in list.Where(x => Same(x, c.Feature, c.ProviderId, job))) sends |= old.Sends;
                Save(list.Where(x => !Same(x, c.Feature, c.ProviderId, job)).Append(c with { Sends = sends, JobId = job }).ToList());
            }
        }

        /// <summary>
        /// Nimmt die Zustimmungen dieser Funktion zurück (bei allen Anbietern): ohne Auftrag die für das Fenster, sonst die dieses Auftrags.
        /// Datei nicht lesbar oder Speichern nicht möglich → IOException, nichts geändert.
        /// </summary>
        public void Revoke(KiFeature f, string? jobId)
        {
            jobId = Norm(jobId);
            lock (_sync)
            {
                List<KiConsent> list = LoadForChange();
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
        /// Unter _sync, zum Prüfen: die Zustimmungen aus der Datei (nicht lesbar → keine). Neu geladen wird nur, wenn sich der Inhalt geändert hat:
        /// eine kaputte Datei wird so einmal gesichert, nicht bei jeder Prüfung wieder.
        /// </summary>
        List<KiConsent> Current()
        {
            string? text;
            try { text = ReadText(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { text = null; }
            return FromText(text);
        }

        /// <summary>
        /// Unter _sync, vor dem Ändern: der aktuelle Stand aus der Datei. Kann nicht gespeichert werden, ist die Datei vorhanden, aber nicht lesbar
        /// (gesperrt, kein Zugriff – nicht so tun, als wäre sie leer), oder würde der SettingsStore sie nicht überschreiben (kaputt und nicht zu
        /// sichern) → IOException.
        /// </summary>
        List<KiConsent> LoadForChange()
        {
            if (!_store.Place.CanSave) throw NotSaved(null);
            string? text;
            try { text = ReadText(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw NotSaved(e); }
            List<KiConsent> list = FromText(text);
            if (_store.Unreadable.Contains(ConsentFile)) throw NotSaved(null);
            return list;
        }

        string? ReadText() => File.Exists(FilePath) ? File.ReadAllText(FilePath) : null;

        /// <summary>Unter _sync: lädt über den SettingsStore neu, wenn die Datei fehlt, nicht lesbar war oder sich ihr Inhalt geändert hat.</summary>
        List<KiConsent> FromText(string? text)
        {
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

        /// <summary>Unter _sync, nach <see cref="LoadForChange"/>: schreibt; erst danach gilt der neue Stand.</summary>
        void Save(List<KiConsent> list)
        {
            if (_store.Unreadable.Contains(ConsentFile)) throw NotSaved(null);   // SettingsStore.Save übersähe die Datei still
            try { _store.Save(ConsentFile, list); }
            catch (UnauthorizedAccessException e) { throw NotSaved(e); }
            _consents = list;
            _loadedText = null;   // nächste Prüfung liest die geschriebene Datei
        }

        IOException NotSaved(Exception? inner) => new(L.T("Die Zustimmung ließ sich nicht speichern: ") + FilePath, inner);
    }
}
