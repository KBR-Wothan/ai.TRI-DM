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

    /// <summary>
    /// Eine Anfrage wurde nicht gesendet: <see cref="Result"/> sagt warum, die Meldung ist übersetzt – mit <c>reason</c> diese (z. B.
    /// <see cref="KiGate.LedgerDamagedMessage"/> bei LimitReached), sonst die Meldung zum Ergebnis.
    /// </summary>
    public sealed class KiBlockedException(KiGateResult result, string? reason = null) : Exception(reason ?? MessageFor(result))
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
    /// genannten Datenarten und nur für das Ziel des Anbieters beim Zustimmen (<see cref="KiConsent.Target"/>, Art und Adresse); fragt eine
    /// Anfrage mehr Datenarten an, wechselt der Anbieter oder hat er inzwischen ein anderes Ziel, ist neu zuzustimmen. Zustimmungen stehen nur in
    /// <see cref="ConsentFile"/> (über den <see cref="SettingsStore"/>), gemeinsam für alle Prozesse eines Einstellungsorts (Infobereich und
    /// Fenster):
    /// <list type="bullet">
    /// <item>Jede Prüfung liest die Datei neu ein – immer, nicht nur bei geänderter Änderungszeit oder Größe: ein anderer Prozess kann zugestimmt
    /// oder widerrufen haben, auch hin und zurück in derselben Sekunde (A-B-A). Neu ausgewertet wird, wenn sich der Inhalt geändert hat.</item>
    /// <item>Zustimmen und Widerrufen lesen den Stand, ändern ihn und ersetzen die Datei atomar – alles unter der Sperre
    /// &lt;Datei&gt;.lock (<see cref="FileLock"/>, bis 2 s); so geht keine Änderung eines anderen Prozesses verloren. Auch die Prüfung liest unter
    /// der Sperre (ein offener Leser verhinderte sonst das Ersetzen). Ohne <see cref="SettingsPlace.CanSave"/> wird nie gesperrt: dort schreibt
    /// niemand.</item>
    /// </list>
    /// Ist die Datei nicht lesbar oder die Sperre nicht zu bekommen, gilt bei der Prüfung keine Zustimmung (nichts wird gesendet); Zustimmen und
    /// Widerrufen werfen dann eine IOException, ebenso wenn nicht gespeichert werden kann – nie gilt etwas nur scheinbar. Liest und schreibt
    /// Dateien: nicht auf dem UI-Thread.
    /// </summary>
    public sealed class KiGate
    {
        public const string ConsentFile = @"ki-consent.json";

        static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(2);

        /// <summary>
        /// Grund, aus dem ein Lauf ohne Fenster nichts sendet, solange die Verbrauchsdatei des Monats beschädigt ist und ein Monatslimit gilt
        /// (<see cref="KiUsageLedger.IsDamaged"/>); die Rückfrage im Fenster nennt ihn ebenfalls. Übersetzt.
        /// </summary>
        public static string LedgerDamagedMessage => L.T("Verbrauchsdatei beschädigt – Läufe ohne Fenster senden nichts, bis sie geprüft ist");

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
        /// <item>Eine Zustimmung passt nur mit derselben Funktion, demselben Anbieter, mindestens diesen Datenarten und dem jetzigen Ziel des
        /// Anbieters (<see cref="KiProviderConfig.TargetKey"/>); Zeilen ohne Ziel passen nie.</item>
        /// <item>interactive = false (Lauf ohne Fenster): nur mit einer gespeicherten Zustimmung genau dieses Auftrags (<paramref name="jobId"/>)
        /// und ohne „jedes Mal fragen“ (R23), sonst Denied.</item>
        /// <item>Monatslimit (nicht für lokale Anbieter, <see cref="KiProviderConfig.StaysLocal"/>): Kosten des laufenden Monats ≥ Limit → LimitReached – im Fenster vor NeedsConsent, damit die
        /// Rückfrage beides zeigt. Ohne Fenster außerdem, solange die Verbrauchsdatei beschädigt ist (<see cref="KiUsageLedger.IsDamaged"/>,
        /// Grund <see cref="LedgerDamagedMessage"/>); im Fenster zählt der Monat dann wie bisher.</item>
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
            string target = provider.TargetKey();
            bool consented;
            lock (_sync)
            {
                List<KiConsent> list = Current();
                consented = !route.AskEveryTime && (interactive
                    ? list.Any(c => Covers(c, f, provider.Id, target, sends) && (c.JobId == null || c.JobId == jobId))
                    : jobId != null && list.Any(c => Covers(c, f, provider.Id, target, sends) && c.JobId == jobId));
            }
            if (!interactive && !consented) return KiGateResult.Denied;
            if (!provider.StaysLocal() && s.MonthlyLimitUsd is decimal limit)
            {
                DateTime now = _ledger.CurrentUtc;
                // ohne Fenster sperrt eine beschädigte Verbrauchsdatei (der Monat ließe sich sonst nur als 0 zählen); im Fenster wie bisher
                if ((!interactive && _ledger.IsDamaged(now)) || _ledger.MonthCostUsd(now) >= limit) return KiGateResult.LimitReached;
            }
            return consented ? KiGateResult.Allowed : KiGateResult.NeedsConsent;
        }

        /// <summary>
        /// Gilt für diesen Anbieter ein Monatslimit, und ist die Verbrauchsdatei des laufenden Monats beschädigt? Dann senden Läufe ohne Fenster
        /// nichts (<see cref="LedgerDamagedMessage"/>). Liest Dateien.
        /// </summary>
        internal bool LedgerBlocks(KiSettings s, KiProviderConfig provider)
            => !provider.StaysLocal() && s.MonthlyLimitUsd != null && _ledger.IsDamaged(_ledger.CurrentUtc);

        /// <summary>
        /// Speichert eine Zustimmung. Ihr Ziel (<see cref="KiConsent.Target"/>) setzt das Tor selbst aus den geltenden Einstellungen
        /// (<see cref="KiProviderConfig.TargetKey"/> des Anbieters mit dieser Id; gibt es ihn nicht, ein leeres Ziel – die Zustimmung gilt dann
        /// nie); ein mitgegebenes Ziel zählt nicht. Eine frühere Zustimmung für dieselbe Funktion, denselben Anbieter und denselben Auftrag wird
        /// ersetzt – bei gleichem Ziel um die neuen Datenarten erweitert (zugestimmt ist beides), bei anderem nicht (sie galt einem anderen
        /// Ziel). Gelesen, geändert und geschrieben wird unter der Sperre der Datei – Zustimmungen anderer Prozesse bleiben erhalten. Datei nicht
        /// lesbar, Sperre nicht erhalten oder Speichern nicht möglich → IOException, nichts geändert.
        /// </summary>
        public void Confirm(KiConsent c)
        {
            ArgumentNullException.ThrowIfNull(c);
            ArgumentException.ThrowIfNullOrEmpty(c.ProviderId);
            string? job = Norm(c.JobId);
            string id = c.ProviderId;
            KiSettings s = Volatile.Read(ref _settings);
            string target = s.Providers?.Find(x => x != null && string.Equals(x.Id, id, StringComparison.Ordinal))?.TargetKey() ?? "";
            lock (_sync)
            {
                using (WriteLock())
                {
                    List<KiConsent> list = LoadForChange();
                    KiData sends = c.Sends;
                    foreach (KiConsent old in list.Where(x => Same(x, c.Feature, id, job) && target.Length > 0 && string.Equals(x.Target, target, StringComparison.Ordinal)))
                        sends |= old.Sends;
                    Save(list.Where(x => !Same(x, c.Feature, id, job)).Append(c with { Sends = sends, JobId = job, Target = target }).ToList());
                }
            }
        }

        /// <summary>
        /// Nimmt die Zustimmungen dieser Funktion zurück (bei allen Anbietern): ohne Auftrag die für das Fenster, sonst die dieses Auftrags.
        /// Unter der Sperre der Datei wie <see cref="Confirm"/>. Datei nicht lesbar, Sperre nicht erhalten oder Speichern nicht möglich →
        /// IOException, nichts geändert.
        /// </summary>
        public void Revoke(KiFeature f, string? jobId)
        {
            jobId = Norm(jobId);
            lock (_sync)
            {
                using (WriteLock())
                {
                    List<KiConsent> list = LoadForChange();
                    List<KiConsent> rest = list.Where(x => !(x.Feature == f && x.JobId == jobId)).ToList();
                    if (rest.Count != list.Count) Save(rest);
                }
            }
        }

        /// <summary>
        /// Nimmt die Zustimmungen aller Aufträge (Jobs) dieser Funktion zurück – mit <paramref name="providerId"/> nur die für diesen Anbieter;
        /// die für das Fenster bleiben. Für den Fall, dass ein Anbieter ein anderes Ziel bekommt (Art, Adresse, „lokal“): seit dem Ziel in der
        /// Zustimmung (<see cref="KiConsent.Target"/>) gelten sie ohnehin nicht mehr, das Zurücknehmen räumt auf. Die Oberfläche gibt dabei den
        /// geänderten Anbieter an: Jobs anderer Anbieter behalten Zustimmung und Vorautorisierung zusammen (sonst stünde bei ihnen eine
        /// Vorautorisierung ohne Zustimmung, und sie sendeten still nichts mehr). Unter der Sperre der Datei wie <see cref="Confirm"/>.
        /// Datei nicht lesbar, Sperre nicht erhalten oder Speichern nicht möglich → IOException, nichts geändert.
        /// </summary>
        public void RevokeAllJobs(KiFeature f, string? providerId = null)
        {
            lock (_sync)
            {
                using (WriteLock())
                {
                    List<KiConsent> list = LoadForChange();
                    List<KiConsent> rest = list.Where(x => !(x.Feature == f && x.JobId != null
                        && (providerId == null || string.Equals(x.ProviderId, providerId, StringComparison.Ordinal)))).ToList();
                    if (rest.Count != list.Count) Save(rest);
                }
            }
        }

        /// <summary>
        /// Unter _sync, vor dem Ändern: die Sperre der Datei (wartet bis 2 s). Ohne <see cref="SettingsPlace.CanSave"/>, ohne Ordner oder ohne
        /// Sperre → IOException (nichts geändert).
        /// </summary>
        IDisposable WriteLock()
        {
            if (!_store.Place.CanSave) throw NotSaved(null);
            try
            {
                Directory.CreateDirectory(_store.Place.Dir);
                return FileLock.Acquire(FilePath, LockTimeout);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw NotSaved(e); }
        }

        /// <summary>
        /// Unter _sync, zum Prüfen: die Sperre der Datei, wenn es sie gibt und gespeichert werden darf (sonst schreibt niemand: null). Nicht
        /// erhalten → IOException.
        /// </summary>
        IDisposable? ReadLock() => _store.Place.CanSave && File.Exists(FilePath) ? FileLock.Acquire(FilePath, LockTimeout) : null;

        static string? Norm(string? jobId) => string.IsNullOrEmpty(jobId) ? null : jobId;

        static bool Same(KiConsent c, KiFeature f, string providerId, string? jobId)
            => c.Feature == f && string.Equals(c.ProviderId, providerId, StringComparison.Ordinal) && c.JobId == jobId;

        /// <summary>Deckt die Zustimmung diese Anfrage? Gleiche Funktion, gleicher Anbieter, gleiches (nicht leeres) Ziel, mindestens diese Datenarten.</summary>
        static bool Covers(KiConsent c, KiFeature f, string providerId, string target, KiData sends)
            => c.Feature == f && string.Equals(c.ProviderId, providerId, StringComparison.Ordinal)
                && c.Target.Length > 0 && string.Equals(c.Target, target, StringComparison.Ordinal) && (c.Sends & sends) == sends;

        /// <summary>
        /// Unter _sync, zum Prüfen: die Zustimmungen aus der Datei, bei jeder Prüfung neu gelesen (unter der Sperre der Datei); nicht lesbar oder
        /// Sperre nicht erhalten → keine. Neu ausgewertet wird nur, wenn sich der Inhalt geändert hat – verglichen wird der ganze Text, nicht
        /// Änderungszeit oder Größe (A-B-A); eine kaputte Datei wird so einmal gesichert, nicht bei jeder Prüfung wieder.
        /// </summary>
        List<KiConsent> Current()
        {
            IDisposable? held;
            try { held = ReadLock(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }   // ein anderer Prozess schreibt zu lange: nichts senden
            using (held)
            {
                string? text;
                try { text = ReadText(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { text = null; }
                return FromText(text);
            }
        }

        /// <summary>
        /// Unter _sync und der Sperre der Datei, vor dem Ändern: der aktuelle Stand aus der Datei, frisch gelesen. Kann nicht gespeichert werden,
        /// ist die Datei vorhanden, aber nicht lesbar (gesperrt, kein Zugriff – nicht so tun, als wäre sie leer), oder würde der SettingsStore sie
        /// nicht überschreiben (kaputt und nicht zu sichern) → IOException.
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
                .Select(c => c with { JobId = Norm(c.JobId), Target = c.Target ?? "" })   // Zeilen aus Stand 2 ohne Ziel: gelten für keines
                .ToList();

        /// <summary>
        /// Unter _sync und der Sperre der Datei, nach <see cref="LoadForChange"/>: ersetzt die Datei atomar (<see cref="SettingsStore.Save{T}"/>:
        /// „.tmp“ schreiben, dann darüber verschieben); erst danach gilt der neue Stand.
        /// </summary>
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
