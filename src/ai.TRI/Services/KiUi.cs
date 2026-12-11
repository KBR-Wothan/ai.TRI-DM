using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Die KI für die Oberfläche – für die KI-Funktionen (Palette, Muster, Umbenennen nach Beispiel, Namen aus dem Inhalt) die einzige Stelle, die
    /// sendet:
    /// <list type="bullet">
    /// <item><see cref="IsAvailable"/>: ob eine Funktion eingerichtet ist, aus einem Zwischenspeicher (UI-Thread, ohne Dateizugriff). Ermittelt
    /// wird im Hintergrund (<see cref="RefreshAvailabilityAsync"/>: beim Start und nach jeder Änderung der KI-Einstellungen oder Schlüssel);
    /// danach meldet sich <see cref="AvailabilityChanged"/>. Ohne eingerichteten Anbieter zeigt keine Funktion einen KI-Eintrag (Grundregel 1).</item>
    /// <item><see cref="SendAsync"/>: prüft im Hintergrund, fragt bei Bedarf nach (<see cref="IUiHost.ConfirmKiSendAsync"/>), merkt sich auf
    /// Wunsch die Zustimmung und sendet über den <see cref="KiService"/>; Wartehinweis, abbrechbar, Fehler als Meldung. Nichts geht still
    /// hinaus (Grundregel 7).</item>
    /// </list>
    /// </summary>
    public sealed class KiUi
    {
        readonly KiService? _ki;
        readonly IUiHost _ui;
        readonly Action<string?> _busy;
        Dictionary<KiFeature, bool> _available = new();
        int _refresh;     // Nummer der neuesten Ermittlung (ältere Ergebnisse zählen nicht mehr)
        int _busyCount;   // laufende Anfragen mit Wartehinweis

        /// <param name="ki">Der Dienst; null = keine KI (alles nicht verfügbar).</param>
        /// <param name="ui">Rückfrage und Meldungen.</param>
        /// <param name="busy">Wartehinweis zeigen (Text) bzw. wegnehmen (null); UI-Thread.</param>
        public KiUi(KiService? ki, IUiHost ui, Action<string?>? busy = null)
        {
            _ki = ki;
            _ui = ui;
            _busy = busy ?? (_ => { });
        }

        /// <summary>Die Verfügbarkeit wurde (neu) ermittelt – Paletten und Dialoge zeigen oder verstecken danach ihre KI-Einträge. UI-Thread.</summary>
        public event Action? AvailabilityChanged;

        /// <summary>Die Verfügbarkeit ist mindestens einmal ermittelt.</summary>
        public bool AvailabilityKnown { get; private set; }

        /// <summary>Ist die Funktion eingerichtet (Route, Anbieter, Modell, Schlüssel oder lokal)? Aus dem Zwischenspeicher; vor der ersten Ermittlung false.</summary>
        public bool IsAvailable(KiFeature f) => _available.TryGetValue(f, out bool a) && a;

        /// <summary>Ist irgendeine KI-Funktion eingerichtet?</summary>
        public bool AnyAvailable => _available.Values.Any(a => a);

        /// <summary>Name einer Funktion für Einstellungen und Rückfragen.</summary>
        public static string FeatureName(KiFeature f) => f switch
        {
            KiFeature.Palette => L.T("Befehlspalette in Alltagssprache"),
            KiFeature.Pattern => L.T("Muster aus Sprache"),
            KiFeature.RenameByExample => L.T("Umbenennen nach Beispiel"),
            KiFeature.NameFromContent => L.T("Namen aus dem Inhalt"),
            KiFeature.Inbox => L.T("Belegeingang"),
            _ => f.ToString(),
        };

        /// <summary>
        /// Ermittelt die Verfügbarkeit aller Funktionen im Hintergrund (liest Schlüssel) und übernimmt sie auf dem UI-Thread; eine spätere
        /// Ermittlung ersetzt eine noch laufende. Vom UI-Thread aufrufen.
        /// </summary>
        public async Task RefreshAvailabilityAsync()
        {
            int run = ++_refresh;
            KiService? ki = _ki;
            Dictionary<KiFeature, bool> result = ki == null
                ? new Dictionary<KiFeature, bool>()
                : await Task.Run(() => Enum.GetValues<KiFeature>().ToDictionary(f => f, f => Available(ki, f)));
            if (run != _refresh) return;
            _available = result;
            AvailabilityKnown = true;
            AvailabilityChanged?.Invoke();
        }

        static bool Available(KiService ki, KiFeature f)
        {
            try { return ki.IsAvailable(f); }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: im Zweifel gilt die Funktion als nicht eingerichtet (es erscheint kein KI-Eintrag)
                Trace.TraceError(@"KiUi: Verfügbarkeit von " + f + @": " + ex.GetType().Name);
                return false;
            }
        }

        /// <summary>
        /// Sendet eine Anfrage der Oberfläche: prüft im Hintergrund; ist zugestimmt, wird gesendet. Fehlt die Zustimmung, steht die Funktion auf
        /// „jedes Mal fragen“ oder ist das Monatslimit erreicht, kommt die Rückfrage – Abbrechen sendet nichts, „Senden“ genau diese Anfrage,
        /// mit „nicht mehr fragen“ wird die Zustimmung (Datenarten der Anfrage, Anbieter, ohne Auftrag) vorher gespeichert (scheitert das: Meldung,
        /// gesendet wird trotzdem). Nicht eingerichtet: Meldung, nichts gesendet. Liefert die Antwort mit JSON – sonst null, und der Nutzer hat
        /// die Meldung schon gesehen (Netz, Anmeldung, Ablehnung, unbrauchbare Antwort) bzw. selbst abgebrochen (<paramref name="ct"/>; dann
        /// ohne Meldung). <paramref name="failed"/> bekommt dieselbe Meldung (z. B. damit die Palette sie bei sich zeigt). Während gewartet
        /// wird, steht der Wartehinweis. Gehört die Anfrage zu einem Durchgang über mehrere Dateien (<paramref name="run"/>, Ruling R34), nennt
        /// die Rückfrage die Zahl der Dateien, und ein „Senden“ gilt für die weiteren Anfragen des Durchgangs, solange sie nichts Neues brauchen
        /// (<see cref="KiSendRun"/>). Vom UI-Thread aufrufen.
        /// </summary>
        public async Task<KiResult?> SendAsync(KiRequest r, CancellationToken ct, Action<string>? failed = null, KiSendRun? run = null)
        {
            ArgumentNullException.ThrowIfNull(r);
            void Fail(string message)
            {
                _ui.Notify(message, error: true);
                failed?.Invoke(message);
            }
            // gilt der Fehler für jede weitere Anfrage des Durchgangs (nicht eingerichtet, Netz, Anmeldung …), hält der Durchgang an
            void FailRun(string message)
            {
                Fail(message);
                run?.Halt(message);
            }
            if (_ki is not { } ki)
            {
                FailRun(new KiBlockedException(KiGateResult.NotConfigured).Message);
                return null;
            }
            bool busy = false;
            void Busy(bool on)
            {
                if (on == busy) return;
                busy = on;
                _busyCount += on ? 1 : -1;
                _busy(_busyCount > 0 ? L.T("Warte auf die KI …") : null);
            }
            try
            {
                Busy(true);
                KiSendCheck check = await Task.Run(() => ki.CheckInteractive(r.Feature, r.Sends), ct);
                KiResult res;
                switch (check.Result)
                {
                    case KiGateResult.Allowed:
                        res = await ki.SendAsync(r, true, null, false, ct);
                        break;
                    case KiGateResult.NeedsConsent or KiGateResult.LimitReached when check.ProviderId is { } provider:
                        // im selben Durchgang schon bestätigt (gleicher Anbieter, keine weiteren Datenarten, das Limit mitbestätigt): nicht neu fragen
                        if (run?.Covers(check, r.Sends) != true)
                        {
                            Busy(false);
                            // „nicht mehr fragen“ nur, wo die Zustimmung auch gespeichert werden kann (sonst gälte sie nur scheinbar)
                            bool canRemember = !check.AskEveryTime && ki.Gate.CanSave;
                            string description = run is { Files: > 1 }
                                ? check.Description + "\n" + L.F("Gilt für diesen Durchgang: {0} Dateien, je Datei eine Anfrage.", run.Files)
                                : check.Description;
                            KiConsentChoice choice = await _ui.ConfirmKiSendAsync(r.Feature, r.Sends, description, check.Limit, canRemember);
                            if (choice == KiConsentChoice.Cancel) return null;
                            ct.ThrowIfCancellationRequested();
                            Busy(true);
                            if (choice == KiConsentChoice.SendAndRemember) await RememberAsync(ki, r, provider);
                            run?.Confirm(provider, r.Sends, check.Result == KiGateResult.LimitReached);
                        }
                        res = await ki.SendConfirmedAsync(r, provider, ct);
                        break;
                    default:
                        FailRun(new KiBlockedException(check.Result).Message);
                        return null;
                }
                if (res.Json == null)
                {
                    Fail(res.Refusal ?? L.T("Die KI hat keine gültige Antwort im verlangten Format geliefert."));
                    return null;
                }
                return res;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return null;   // selbst abgebrochen: keine Meldung
            }
            catch (Exception ex) when (ex is KiBlockedException or HttpRequestException)
            {
                // übersetzte Meldung (nicht eingerichtet, Anmeldung, Netz …)
                if (StopsRun(ex)) FailRun(ex.Message);
                else Fail(ex.Message);
                return null;
            }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: eine KI-Anfrage darf die Oberfläche nie beenden; übersetzte Datei- und Ablagemeldungen kommen durch,
                // von allem anderen nur die Art des Fehlers
                Trace.TraceError(@"KiUi: " + ex.GetType().Name);
                Fail(L.F("Die KI-Anfrage ist gescheitert: {0}", SafeMessage(ex, null)));
                return null;
            }
            finally
            {
                Busy(false);
            }
        }

        /// <summary>
        /// Trifft der Fehler jede weitere Anfrage eines Durchgangs genauso? Ja bei nicht eingerichtet/gesperrt (<see cref="KiBlockedException"/>),
        /// Netz und Zeitüberschreitung (ohne Status), Umleitung, abgelehntem Schlüssel oder fehlender Berechtigung, unbekanntem Modell bzw.
        /// falscher Adresse, Ratenlimit und Störung; nein bei einer Abweisung nur dieser Anfrage (z. B. 400, 413 – etwa ein zu großes Bild).
        /// </summary>
        internal static bool StopsRun(Exception ex) => ex is KiBlockedException
            || ex is HttpRequestException h && (h.StatusCode is not { } s || (int)s is < 400 or 401 or 403 or 404 or 407 or 429 or >= 500);

        /// <summary>
        /// Text einer Ausnahme für eine Meldung: bei bekannten Arten (Datei, Sperre, Ablage, Schutz, Netz, KI) ihre übersetzte Meldung, sonst nur
        /// die Art des Fehlers (ein unbekannter Text könnte Geheimes enthalten); ein bekannter Schlüssel <paramref name="secret"/> wird nie
        /// wiedergegeben.
        /// </summary>
        internal static string SafeMessage(Exception ex, string? secret)
        {
            string text = ex is FsException or IOException or UnauthorizedAccessException or CryptographicException or HttpRequestException
                or KiBlockedException
                ? ex.Message
                : ex.GetType().Name;
            return Scrub(text, secret);
        }

        /// <summary>Entfernt einen bekannten Schlüssel aus einem Text.</summary>
        internal static string Scrub(string text, string? secret)
            => string.IsNullOrEmpty(secret) ? text : text.Replace(secret, @"…", StringComparison.Ordinal);

        /// <summary>„Für diese Funktion nicht mehr fragen“: Zustimmung im Hintergrund speichern; scheitert das, Meldung (gesendet wird trotzdem).</summary>
        async Task RememberAsync(KiService ki, KiRequest r, string providerId)
        {
            try
            {
                await Task.Run(() => ki.Gate.Confirm(new KiConsent(r.Feature, providerId, r.Sends, DateTime.UtcNow, null)));
            }
            catch (IOException ex)
            {
                _ui.Notify(ex.Message, error: true);
            }
        }
    }

    /// <summary>
    /// Ein Durchgang über mehrere Dateien mit je einer Anfrage derselben Funktion (z. B. „Vorschläge holen“ bei Namen aus dem Inhalt; Ruling
    /// R34). Die Rückfrage vor dem Senden nennt die Zahl der Dateien; ein „Senden“ gilt danach für die weiteren Anfragen dieses Durchgangs –
    /// solange sie an denselben Anbieter gehen, keine weiteren Datenarten schicken (dieselben oder weniger) und ein erreichtes Monatslimit
    /// mitbestätigt war. Ändert sich etwas davon, fragt <see cref="KiUi.SendAsync"/> neu. Nur im Fenster (interaktiv), nur für diesen
    /// Durchgang – gespeichert wird nichts (dafür gibt es „nicht mehr fragen“). UI-Thread.
    /// </summary>
    public sealed class KiSendRun
    {
        string? _provider;
        KiData _sends;
        bool _limit;

        /// <param name="files">So viele Dateien umfasst der Durchgang (für die Rückfrage).</param>
        public KiSendRun(int files) => Files = files;

        /// <summary>So viele Dateien umfasst der Durchgang.</summary>
        public int Files { get; }

        /// <summary>
        /// Gesetzt, sobald eine Anfrage an einem Fehler scheiterte, der jede weitere genauso träfe (<see cref="KiUi.StopsRun"/>: nicht eingerichtet,
        /// Netz, Anmeldung …): die übersetzte Meldung. Der Durchgang hält dann an, statt denselben Fehler für jede Datei zu melden.
        /// </summary>
        public string? Halted { get; private set; }

        internal void Halt(string message) => Halted ??= message;

        /// <summary>Ist diese Anfrage durch ein „Senden“ in diesem Durchgang schon bestätigt?</summary>
        internal bool Covers(KiSendCheck check, KiData sends)
            => _provider != null && string.Equals(check.ProviderId, _provider, StringComparison.Ordinal) && (sends & ~_sends) == KiData.None
               && (check.Result != KiGateResult.LimitReached || _limit);

        /// <summary>Der Nutzer hat „Senden“ gewählt: für diesen Anbieter, diese Datenarten und – falls erreicht – über das Limit hinaus.</summary>
        internal void Confirm(string provider, KiData sends, bool limitReached)
        {
            if (!string.Equals(provider, _provider, StringComparison.Ordinal))
            {
                _provider = provider;
                _sends = KiData.None;
                _limit = false;
            }
            _sends |= sends;
            _limit |= limitReached;
        }
    }
}
