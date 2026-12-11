using System;
using System.IO;
using System.Threading.Tasks;

namespace Aitri.Inbox
{
    /// <summary>
    /// Job-Fenster, Vorautorisierung (Konzept 5.8, Hauptkonzept 5.7a Regel 8): prüfen, ob die Erlaubnis noch reicht, nachfragen
    /// (<see cref="PreauthDialog"/>), „Jedes Mal fragen“ (R23) und „Erlaubnis entziehen“. Zustimmungen im Tor und die Job-Datei nur im Hintergrund.
    /// </summary>
    public partial class JobWindow
    {
        /// <summary>
        /// „Jedes Mal fragen“ auf der wirksamen Route mit einem Anbieter: ohne Fenster läuft nichts (R23). Ohne Anbieter sendet der Job nichts –
        /// dann sperrt die Einstellung auch nichts (I1).
        /// </summary>
        bool Locked(KiSettings ki) => _draft.EffectiveRoute(ki) is { AskEveryTime: true, ProviderId.Length: > 0 };

        /// <summary>Zeitplan, „Beim Öffnen prüfen“ und automatisches Ablegen aus – im Entwurf (<see cref="JobDefinition.SwitchUnattendedOff"/>) und in den Feldern.</summary>
        void SwitchesOff()
        {
            _draft.SwitchUnattendedOff();
            bool updating = _updating;
            _updating = true;
            try
            {
                ScheduleBox.SelectedIndex = 0;
                RunOnStartBox.IsChecked = false;
                FilingBox.SelectedIndex = 0;
            }
            finally { _updating = updating; }
            ShowSchedule();
        }

        /// <summary>Nach einer Änderung, die mehr senden oder ohne Rückfrage ändern lassen kann: der Reihe nach prüfen, ob die Erlaubnis noch reicht.</summary>
        void KiRelevantChange()
        {
            ShowKi();
            Task previous = _preauthChain;
            _preauthChain = CheckAfterAsync(previous);
        }

        async Task CheckAfterAsync(Task previous)
        {
            await previous;
            if (!IsClosed) await EnsurePreauthAsync();
        }

        /// <summary>
        /// Mit „Jedes Mal fragen“: Schalter aus. Sonst, wenn Zeitplan, „Beim Öffnen prüfen“ oder Automatik an sind, ein Anbieter gilt und die
        /// Vorautorisierung das nicht deckt: fragen (<see cref="PreauthDialog"/>); abgebrochen oder nicht gespeichert: Schalter aus. False, wenn
        /// dabei Schalter ausgeschaltet wurden. Ohne Anbieter sendet der Job nichts – dann braucht er keine Erlaubnis.
        /// </summary>
        async Task<bool> EnsurePreauthAsync()
        {
            if (_host == null) return true;
            KiSettings ki = _host.KiSettings;
            JobPreauth needs = _draft.Needs(ki);
            bool switchesOn = needs.Scheduled || needs.AutoChanges;
            if (Locked(ki))
            {
                SwitchesOff();
                ShowKi();
                return !switchesOn;
            }
            if (!switchesOn || needs.ProviderId.Length == 0 || _draft.PreauthCovers(ki)) return true;
            bool ok = await AuthorizeAsync();
            if (!ok) SwitchesOff();
            ShowKi();
            return ok;
        }

        /// <summary>Vorautorisierung erfragen; bestätigt und gespeichert (Zustimmung im Tor) steht sie im Entwurf – gespeichert wird sie mit dem Job.</summary>
        async Task<bool> AuthorizeAsync()
        {
            if (_host?.Ki is not { } ki || Owner() is not { } owner) return false;
            SetBusy(true);
            try
            {
                string? failed = null;
                JobPreauth? p = await PreauthDialog.AskAsync(owner, _draft, ki, m => failed = m);
                if (p == null)
                {
                    if (failed != null) ShowStatus(failed, error: true);
                    return false;
                }
                _draft.Preauth = p;
                if (_oldName == null) _consentForNewJob = true;
                ShowStatus(_oldName == null || Dirty ? L.T("Erlaubnis erteilt – sie gilt mit dem Speichern.") : L.T("Erlaubnis erteilt."), error: false);
                return true;
            }
            finally { SetBusy(false); }
        }

        /// <summary>
        /// „Erlaubnis entziehen“: sofort und ohne Rückfrage (es wird nur weniger erlaubt). Im Entwurf <see cref="JobDefinition.WithdrawPreauth"/>;
        /// im Hintergrund zuerst die Zustimmung des Jobs im Tor zurück – damit sendet der Job ohne Fenster nichts mehr, was auch immer danach
        /// scheitert –, dann dasselbe in der gespeicherten Job-Datei (nur diese Felder, <see cref="JobStore.Update"/>), jedes für sich (M3).
        /// Die Statuszeile sagt, was davon nicht ging und was deshalb noch gilt; danach folgt der Autostart.
        /// </summary>
        async Task RevokeAsync()
        {
            if (_host is not { } host || _readOnly) return;
            await _preauthChain;
            if (_busy > 0 || IsClosed) return;
            SetBusy(true);
            try
            {
                _draft.WithdrawPreauth();
                SwitchesOff();
                ShowKi();
                Guid id = _draft.Id;
                string jobId = id.ToString(@"N");
                bool stored = _oldName != null;
                JobStore store = host.Jobs;
                KiGate? gate = host.Ki?.Gate;
                (string? GateError, bool Updated, string? FileError) r = await Task.Run(() =>
                {
                    string? gateError = null, fileError = null;
                    bool updated = false;
                    try { gate?.Revoke(KiFeature.Inbox, jobId); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { gateError = e.Message; }
                    if (stored)
                    {
                        try { updated = store.Update(id, j => j.WithdrawPreauth()); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { fileError = e.Message; }
                    }
                    return (gateError, updated, fileError);
                });
                if (r.Updated && _baseline != null)
                {
                    // der gespeicherte Stand hat sich geändert: ungespeichert bleibt nur, was sonst noch geändert ist
                    _baseline.WithdrawPreauth();
                    Saved = _baseline.Clone();
                    _clean = Snapshot(_baseline);
                }
                if (r.GateError == null) _consentForNewJob = false;
                ShowStatus(RevokeText(r.GateError, r.FileError), r.GateError != null || r.FileError != null);
                await host.ApplyAutostartAsync();
            }
            finally { SetBusy(false); }
        }

        /// <summary>Was nach „Erlaubnis entziehen“ gilt, wenn Tor oder Job-Datei sich nicht ändern ließen.</summary>
        static string RevokeText(string? gateError, string? fileError)
        {
            if (gateError == null && fileError == null)
                return L.T("Erlaubnis entzogen: Zeitplan, „Beim Öffnen prüfen“ und automatisches Ablegen sind aus.");
            if (gateError == null)
                return L.F("Die Zustimmung ist zurückgenommen, aber die Job-Datei ließ sich nicht ändern ({0}).", fileError!) + " "
                    + L.T("Dort stehen Zeitplan und automatisches Ablegen noch an – ohne Zustimmung sendet der Job ohne Fenster trotzdem nichts. Bitte speichern, sobald die Datei wieder beschreibbar ist.");
            if (fileError == null)
                return L.F("Die Zustimmung ließ sich nicht zurücknehmen ({0}).", gateError) + " "
                    + L.T("In der Job-Datei ist die Erlaubnis trotzdem weg – ohne Fenster sendet der Job nichts.");
            return L.F("Die Erlaubnis ließ sich nicht entziehen: {0}; {1}", gateError, fileError) + " "
                + L.T("Zeitplan und automatisches Ablegen sind nur im Fenster aus – bitte erneut versuchen oder speichern.");
        }

        /// <summary>Ein neuer Job, der nie gespeichert wurde, hinterlässt keine Zustimmung im Tor (im Hintergrund, Fehler nur im Protokoll).</summary>
        void ForgetUnsavedConsent()
        {
            if (!_consentForNewJob || _oldName != null || _host?.Ki is not { } ki) return;
            _consentForNewJob = false;
            string jobId = _draft.Id.ToString(@"N");
            _ = Task.Run(() =>
            {
                try { ki.Gate.Revoke(KiFeature.Inbox, jobId); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning(@"JobWindow: " + e.GetType().Name); }
            });
        }
    }
}
