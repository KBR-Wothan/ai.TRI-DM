using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Inbox;

namespace Aitri
{
    /// <summary>
    /// Oberfläche, Teil Jobs (Belegeingang, Task 14): das Job-Fenster (<see cref="JobWindow"/>, Überlagerung im Hauptfenster) und was es braucht
    /// (<see cref="IJobWindowHost"/>: Jobs, Plattform, KI, Verschieben über die Warteschlange, Autostart), dazu die Vorautorisierung nur fürs
    /// Senden beim ersten „Jetzt abarbeiten“ (<see cref="AuthorizeSendAsync"/>).
    /// </summary>
    public sealed partial class UiHost : IJobWindowHost
    {
        /// <summary>Job-Fenster über dem Hauptfenster; liefert den zuletzt gespeicherten Stand des Jobs (null = nichts gespeichert).</summary>
        public async Task<InboxJob?> EditJobAsync(InboxJob? job)
        {
            if (_rt.Services.Jobs == null)
            {
                Notify(L.T("Jobs lassen sich hier nicht einrichten."), error: true);
                return null;
            }
            var window = new JobWindow(job, this);
            await _window.ShowOverlayAsync(window);
            return window.Saved;
        }

        /// <summary>
        /// Vorautorisierung beim ersten „Jetzt abarbeiten“ ohne Zustimmung (Konzept 5.8; Task 15): derselbe Dialog wie im Job-Fenster
        /// (<see cref="PreauthDialog"/>, ohne Zeitplan und Automatik nur das Senden). Bestätigt und gespeichert (Zustimmung im Tor, dann die
        /// Vorautorisierung in der Job-Datei über <see cref="JobStore.Update"/>): true. Abgebrochen oder nicht speicherbar: false (Meldung).
        /// </summary>
        internal async Task<bool> AuthorizeSendAsync(InboxJob job)
        {
            ArgumentNullException.ThrowIfNull(job);
            if (_rt.Services.Ki is not { } ki || _rt.Services.Jobs is not { } jobs) return false;
            JobPreauth? p = await PreauthDialog.AskAsync(_window, job, ki, m => Notify(m, error: true));
            if (p == null) return false;
            try
            {
                bool saved = await Task.Run(() => jobs.Update(job.Id, j =>
                {
                    j.Preauth = p;
                    return true;
                }));
                if (!saved)
                {
                    Notify(L.F("Den Job „{0}“ gibt es nicht mehr – die Erlaubnis wurde nicht gespeichert.", job.Name), error: true);
                    return false;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Notify(L.F("Die Erlaubnis ließ sich nicht speichern: {0}", e.Message), error: true);
                return false;
            }
            job.Preauth = p;
            return true;
        }

        JobStore IJobWindowHost.Jobs => _rt.Services.Jobs!;

        IPlatform IJobWindowHost.Platform => _rt.Platform;

        KiSettings IJobWindowHost.KiSettings => _rt.Services.Ki?.Settings ?? new KiSettings();

        KiService? IJobWindowHost.Ki => _rt.Services.Ki;

        /// <summary>„Verschieben“ aus dem Job-Fenster: ein Auftrag in der Warteschlange (mit den Vorgaben beim Kopieren, rückgängig machbar).</summary>
        void IJobWindowHost.EnqueueMove(IReadOnlyList<string> files, string targetDir)
        {
            if (files.Count == 0) return;
            if (_rt.Services.Queue is not { } queue)
            {
                Notify(L.F("Die Dateien lassen sich hier nicht verschieben – sie liegen noch in {0}.", FsPath.Parent(files[0]) ?? ""), error: true);
                return;
            }
            var request = new CopyRequest(files.ToList(), targetDir, _rt.Services.Settings.Copy.Clone(), Move: true, StartNow: false);
            queue.Enqueue(new MoveJob(_rt.Platform, request, _rt.Services.Undo));
        }

        Task IJobWindowHost.ApplyAutostartAsync() => ApplyAutostartAsync();
    }
}
