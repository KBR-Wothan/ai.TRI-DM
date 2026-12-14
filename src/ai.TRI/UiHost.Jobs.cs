using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Aitri.Inbox;
using Aitri.Reports;
using Aitri.Tasks;
using Avalonia.Controls;

namespace Aitri
{
    /// <summary>
    /// Oberfläche, Teil Jobs (Belegeingang): das Job-Fenster (<see cref="JobWindow"/>, Überlagerung im Hauptfenster, vom Belegeingang aus als
    /// eigenes Dialogfenster darüber) und was es braucht (<see cref="IJobWindowHost"/>: Jobs, Plattform, KI, Verschieben über die Warteschlange,
    /// Autostart); das Belegeingang-Fenster (<see cref="InboxWindow"/>, eines je Hauptfenster) und was es braucht (<see cref="IInboxWindowHost"/>);
    /// die Jobwahl der Befehle und die Vorautorisierung nur fürs Senden beim ersten „Jetzt abarbeiten“ (<see cref="AuthorizeSendAsync(InboxJob)"/>).
    /// </summary>
    public sealed partial class UiHost : IJobWindowHost, IInboxWindowHost, ITasksWindowHost
    {
        /// <summary>Höhe des Job-Fensters, wenn es als eigenes Dialogfenster über dem Belegeingang erscheint (es scrollt darin).</summary>
        const double JobDialogHeight = 720;

        InboxWindow? _inbox;
        TasksWindow? _tasks;
        OverviewWindow? _overviews;
        BestandWindow? _bestand;
        PaymentsWindow? _payments;
        InboxRunner? _proposer;

        /// <summary>Das offene Belegeingang-Fenster, sonst null (für Tests und das Hauptfenster).</summary>
        internal InboxWindow? Inbox => _inbox is { IsVisible: true } w ? w : null;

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
        /// Absenderliste eines Jobs direkt bearbeiten (Befehl „Belegeingang: Absenderliste …“): laden, Dialog über dem Hauptfenster, speichern –
        /// Lesen und Schreiben im Hintergrund, Ergebnis als Meldung.
        /// </summary>
        public async Task EditSendersAsync(InboxJob job)
        {
            ArgumentNullException.ThrowIfNull(job);
            if (_rt.Services.Jobs is not { } jobs)
            {
                Notify(L.T("Jobs lassen sich hier nicht einrichten."), error: true);
                return;
            }
            string dir = jobs.DirOf(job.Name);
            JobSenders senders = JobSenders.For(job, dir);
            SenderList baseline;
            try
            {
                baseline = await Task.Run(senders.Load);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Notify(L.F("Die Absenderliste ließ sich nicht lesen: {0}", e.Message), error: true);
                return;
            }
            var dialog = new SenderListDialog(baseline,
                () => Task.Run<IReadOnlyList<SenderGroup>?>(() => ArchiveIndex.Load(dir) is { } index ? SenderSeeding.Groups(index) : null));
            _window.BringToFront();
            if (await OverlayWindow.ShowAsync(_window, dialog) is not SenderList edited) return;
            try
            {
                await Task.Run(() => senders.Save(edited, baseline));
                Notify(L.T("Absenderliste gespeichert."), error: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Notify(L.F("Die Absenderliste ließ sich nicht speichern: {0}", e.Message), error: true);
            }
        }

        /// <summary>Benennung für alle Jobs (Befehl „Benennung und Abkürzungen …“, Einstellungen → Benennung): eigenes Fenster über dem Hauptfenster.</summary>
        public async Task EditNamingAsync()
        {
            _window.BringToFront();
            await NamingSettingsDialog.EditAsync(_window, new NamingStore(_rt.Store), (m, e) => Notify(m, e));
        }

        /// <summary>
        /// Belegeingang öffnen (Befehl, <c>--inbox</c>, Klick auf eine Meldung): holt das Hauptfenster nach vorn und zeigt das Belegeingang-Fenster
        /// davor – ist es schon offen, wird es nach vorn geholt und wechselt zum Job (null: bleibt beim gewählten).
        /// </summary>
        public Task OpenInboxAsync(string? jobName)
        {
            if (_rt.Services.Jobs == null)
            {
                Notify(L.T("Jobs lassen sich hier nicht einrichten."), error: true);
                return Task.CompletedTask;
            }
            _window.BringToFront();
            if (Inbox is { } open)
            {
                if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
                open.Activate();
                if (jobName != null) open.SelectJob(jobName);
                return Task.CompletedTask;
            }
            var w = new InboxWindow(this, jobName);
            w.Closed += (_, _) =>
            {
                if (ReferenceEquals(_inbox, w)) _inbox = null;
            };
            _inbox = w;
            w.Show();   // ein eigenes Fenster neben dem Hauptfenster (nicht darüber gebunden: dessen Dialoge bleiben sichtbar); es schließt mit ihm
            return Task.CompletedTask;
        }

        /// <summary>
        /// Aufgabenfenster öffnen (Befehl, <c>--tasks</c>, Infobereich) – ist es schon offen, nach vorn holen. Ein eigenes Fenster neben dem
        /// Hauptfenster wie der Belegeingang.
        /// </summary>
        public Task OpenTasksAsync()
        {
            if (_rt.Services.Jobs == null)
            {
                Notify(L.T("Jobs lassen sich hier nicht einrichten."), error: true);
                return Task.CompletedTask;
            }
            _window.BringToFront();
            if (_tasks is { IsVisible: true } open)
            {
                if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
                open.Activate();
                return Task.CompletedTask;
            }
            var w = new TasksWindow(this);
            w.Closed += (_, _) =>
            {
                if (ReferenceEquals(_tasks, w)) _tasks = null;
            };
            _tasks = w;
            w.Show();
            return Task.CompletedTask;
        }

        /// <summary>Übersichten öffnen (Befehl) – ist das Fenster schon offen, nach vorn holen.</summary>
        public Task OpenOverviewsAsync()
        {
            if (_rt.Services.Jobs == null)
            {
                Notify(L.T("Jobs lassen sich hier nicht einrichten."), error: true);
                return Task.CompletedTask;
            }
            _window.BringToFront();
            if (_overviews is { IsVisible: true } open)
            {
                if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
                open.Activate();
                return Task.CompletedTask;
            }
            var w = new OverviewWindow(this);
            w.Closed += (_, _) =>
            {
                if (ReferenceEquals(_overviews, w)) _overviews = null;
            };
            _overviews = w;
            w.Show();
            return Task.CompletedTask;
        }

        /// <summary>Bestandsauswertung öffnen (Befehl): wie die Übersichten ein eigenes Fenster; ist es offen, wird es nach vorn geholt.</summary>
        public Task OpenBestandAsync()
        {
            if (_rt.Services.Jobs == null)
            {
                Notify(L.T("Jobs lassen sich hier nicht einrichten."), error: true);
                return Task.CompletedTask;
            }
            _window.BringToFront();
            if (_bestand is { IsVisible: true } open)
            {
                if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
                open.Activate();
                return Task.CompletedTask;
            }
            var w = new BestandWindow(this);
            w.Closed += (_, _) =>
            {
                if (ReferenceEquals(_bestand, w)) _bestand = null;
            };
            _bestand = w;
            w.Show();
            return Task.CompletedTask;
        }

        /// <summary>Kontoumsätze abgleichen öffnen (Befehl): eigenes Fenster; ist es offen, wird es nach vorn geholt.</summary>
        public Task OpenPaymentsAsync()
        {
            if (_rt.Services.Jobs == null)
            {
                Notify(L.T("Jobs lassen sich hier nicht einrichten."), error: true);
                return Task.CompletedTask;
            }
            _window.BringToFront();
            if (_payments is { IsVisible: true } open)
            {
                if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
                open.Activate();
                return Task.CompletedTask;
            }
            var w = new PaymentsWindow(this);
            w.Closed += (_, _) =>
            {
                if (ReferenceEquals(_payments, w)) _payments = null;
            };
            _payments = w;
            w.Show();
            return Task.CompletedTask;
        }

        /// <summary>Das offene Fenster des Zahlungsabgleichs, sonst null (für Tests).</summary>
        internal PaymentsWindow? PaymentsWindow => _payments is { IsVisible: true } w ? w : null;

        /// <summary>Das offene Fenster der Bestandsauswertung, sonst null (für Tests).</summary>
        internal BestandWindow? BestandWindow => _bestand is { IsVisible: true } w ? w : null;

        /// <summary>Das offene Übersichtsfenster, sonst null (für Tests).</summary>
        internal OverviewWindow? OverviewWindow => _overviews is { IsVisible: true } w ? w : null;

        /// <summary>Das offene Aufgabenfenster, sonst null (für Tests).</summary>
        internal TasksWindow? TasksWindow => _tasks is { IsVisible: true } w ? w : null;

        DocStore? ITasksWindowHost.Docs => _rt.Services.Jobs is { } jobs ? DocStore.For(jobs) : null;
        AppServices ITasksWindowHost.Services => _rt.Services;
        IPlatform ITasksWindowHost.Platform => _rt.Platform;

        OverviewStore? _overviewStore;

        /// <summary>Die eigenen Übersichten: ein Speicher je Oberfläche, erst beim ersten Zugriff angelegt (ohne Dateizugriff).</summary>
        OverviewStore? ITasksWindowHost.Overviews
            => _rt.Services.Jobs is { CanSave: true } jobs ? _overviewStore ??= new OverviewStore(jobs.SettingsDir, _rt.Platform.Shell) : null;

        /// <summary>Jobwahl der Befehle des Belegeingangs (<see cref="JobPickDialog"/>, Überlagerung im Hauptfenster).</summary>
        public async Task<string?> PickJobAsync(IReadOnlyList<string> jobNames)
            => await _window.ShowOverlayAsync(new JobPickDialog(jobNames)) as string;

        /// <summary>Vorautorisierung nur fürs Senden über dem Hauptfenster (Befehl „Belegeingang: jetzt abarbeiten“); siehe <see cref="IUiHost.AuthorizeSendAsync"/>.</summary>
        public Task<bool> AuthorizeSendAsync(InboxJob job) => AuthorizeSendAsync(_window, job, m => Notify(m, error: true));

        /// <summary>
        /// Vorautorisierung beim ersten „Jetzt abarbeiten“ ohne Zustimmung (Konzept 5.8): derselbe Dialog wie im Job-Fenster
        /// (<see cref="PreauthDialog"/>, ohne Zeitplan und Automatik nur das Senden), über <paramref name="owner"/>. Bestätigt und gespeichert
        /// (Zustimmung im Tor, dann die Vorautorisierung in der Job-Datei über <see cref="JobStore.Update"/>): true. Abgebrochen oder nicht
        /// speicherbar: false (<paramref name="failed"/> bekommt die Meldung).
        /// </summary>
        public async Task<bool> AuthorizeSendAsync(Window owner, InboxJob job, Action<string> failed)
        {
            ArgumentNullException.ThrowIfNull(job);
            if (_rt.Services.Ki is not { } ki || _rt.Services.Jobs is not { } jobs) return false;
            JobPreauth? p = await PreauthDialog.AskAsync(owner, job, ki, failed);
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
                    failed(L.F("Den Job „{0}“ gibt es nicht mehr – die Erlaubnis wurde nicht gespeichert.", job.Name));
                    return false;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed(L.F("Die Erlaubnis ließ sich nicht speichern: {0}", e.Message));
                return false;
            }
            job.Preauth = p;
            return true;
        }

        // ---- Belegeingang-Fenster ----

        AppServices IInboxWindowHost.Services => _rt.Services;

        IPlatform IInboxWindowHost.Platform => _rt.Platform;

        /// <summary>
        /// „Neu vorschlagen“: der Lauf des Belegeingangs dieses Fensters (dieselben Bausteine wie im <see cref="JobHost"/>); null ohne
        /// PDF-Werkzeuge, Dokumentleser oder Rückgängig-Verlauf.
        /// </summary>
        InboxRunner? IInboxWindowHost.Proposer
        {
            get
            {
                AppServices s = _rt.Services;
                if (_proposer != null || s is not { Pdf: { } pdf, Documents: { } docs, Undo: { } undo, Jobs: { } jobs }) return _proposer;
                return _proposer = new InboxRunner(_rt.Platform, pdf, docs, s.Ki, s.Ki?.Settings ?? new KiSettings(), undo, jobs, SystemClock.Instance);
            }
        }

        /// <summary>Job-Fenster als eigenes Dialogfenster über dem Belegeingang (dort verdrängt es nichts); liefert den zuletzt gespeicherten Stand.</summary>
        async Task<InboxJob?> IInboxWindowHost.EditJobAsync(Window owner, InboxJob? job)
        {
            if (_rt.Services.Jobs == null) return null;
            var window = new JobWindow(job, this) { MaxHeight = JobDialogHeight };
            await OverlayWindow.ShowAsync(owner, window);
            return window.Saved;
        }

        // ---- Job-Fenster ----

        JobStore IJobWindowHost.Jobs => _rt.Services.Jobs!;

        IPlatform IJobWindowHost.Platform => _rt.Platform;

        KiSettings IJobWindowHost.KiSettings => _rt.Services.Ki?.Settings ?? new KiSettings();

        KiService? IJobWindowHost.Ki => _rt.Services.Ki;

        /// <summary>
        /// „Verschieben“ aus dem Job-Fenster: ein Auftrag in der Warteschlange (mit den Vorgaben beim Kopieren, rückgängig machbar); danach
        /// bekommt <paramref name="moved"/> auf einem Thread des Pools, was verschoben wurde (Originale vermerken, I1).
        /// </summary>
        void IJobWindowHost.EnqueueMove(IReadOnlyList<string> files, string targetDir, Action<IReadOnlyList<(string From, string To)>>? moved)
        {
            if (files.Count == 0) return;
            if (_rt.Services.Queue is not { } queue)
            {
                Notify(L.F("Die Dateien lassen sich hier nicht verschieben – sie liegen noch in {0}.", FsPath.Parent(files[0]) ?? ""), error: true);
                return;
            }
            var request = new CopyRequest(files.ToList(), targetDir, _rt.Services.Settings.Copy.Clone(), Move: true, StartNow: false);
            var job = new MoveJob(_rt.Platform, request, _rt.Services.Undo);
            queue.Enqueue(job);
            if (moved != null)
                _ = job.Completion.ContinueWith(_ => moved(job.MovedFiles), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        Task IJobWindowHost.ApplyAutostartAsync() => ApplyAutostartAsync();
    }
}
