using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Resilienz;

namespace Aitri
{
    /// <summary>
    /// Sichern beim Anstecken (Spec 4.11, U18, U19): nur der Infobereich hört auf erscheinende Laufwerke (<see cref="IPlatform.Volumes"/>).
    /// <list type="bullet">
    /// <item>Je Anstecken (dasselbe Laufwerk höchstens einmal in <see cref="ArrivalRetry.Debounce"/>) liest er die Sicherungs-Jobs neu und
    /// prüft im Hintergrund die Kennzeichen am Laufwerk (<see cref="DriveArrival.Check"/>). Je fälligem Ziel ein Lauf
    /// <see cref="RunReason.DriveArrived"/> nur dieses Ziels – ohne Fenster, also nie mit Übernahme eines Zielordners ohne Job-Kennung (F1).</item>
    /// <item>Ein verschlüsseltes Ziel, dessen Notfallblatt nicht bestätigt ist, startet gar nicht: Meldung mit dem Weg dorthin. Fehlt das
    /// Kennwort, endet der Lauf selbst ohne restic (<see cref="TargetOutcome.PasswordMissing"/>), seine Meldung kommt wie nach jedem Lauf.</item>
    /// <item>Ein Kennzeichen unter einem anderen Buchstaben: nicht gesichert, Meldung „Ziel … jetzt unter …“.</item>
    /// <item>Hält ein anderer Lauf die Sperre je Benutzer (<see cref="RunOutcome.Busy"/>): jede Minute wieder, solange das Laufwerk da ist (vor
    /// jedem Versuch Job und Kennzeichen neu gelesen – umbenannt, geändert, entfernt, anderes Laufwerk), nach <see cref="ArrivalRetry.GiveUp"/>
    /// eine Meldung; ein abgezogenes Laufwerk beendet das still.</item>
    /// </list>
    /// Dateien nie auf dem UI-Thread; Meldungen über <see cref="Show"/> auf dem UI-Thread.
    /// </summary>
    public sealed partial class TrayHost
    {
        /// <summary>„Jetzt abarbeiten“ im Infobereich: von Hand, aber ohne Übernahme eines nicht eingerichteten Zielordners (Ruling T3).</summary>
        internal static readonly JobRunOptions ManualOptions = new(NoClaim: true);

        /// <summary>Größte gelesene Kennzeichendatei; eine größere ist kein Kennzeichen.</summary>
        const long MaxMarkerBytes = 64 * 1024;

        readonly IVolumeWatcher _volumes;
        readonly Func<Guid, string, bool> _hasBinding;
        readonly ArrivalRetry _retry;
        int _arrivalsStopped;

        /// <summary>Für Tests: so viele Prüfungen nach dem Anstecken, Wiederholungen und Läufe beim Anstecken sind gerade offen.</summary>
        internal int ArrivalChecks => Volatile.Read(ref _arrivalChecks);
        int _arrivalChecks;

        /// <summary>
        /// Laufwerksmeldungen an, Takt der Wiederholungen (beim Start). Der Beobachter startet im Hintergrund: Start und Stop warten auf seinen
        /// Thread (bis 5 s) und gehören nicht auf den UI-Thread (Review T13); Stop folgt immer erst nach dem Start.
        /// </summary>
        void StartArrivals(CancellationToken ct)
        {
            _volumes.Arrived += OnVolumeArrived;
            _volumesStarted = Task.Run(() =>
            {
                try
                {
                    _volumes.Start();
                }
                catch (Exception e)
                {
                    // bewusst jede Ausnahme: ohne Laufwerksmeldungen laufen Zeitplan und Kanal weiter
                    Trace.TraceError(@"TrayHost: volumes " + e.GetType().Name);
                }
            }, CancellationToken.None);
            Observe(Task.Run(() => RetryLoopAsync(ct), ct));
        }

        /// <summary>Laufwerksmeldungen aus (einmal; beim Beenden zuerst): sofort abgemeldet, der Beobachter hält im Hintergrund an.</summary>
        void StopArrivals()
        {
            if (Interlocked.Exchange(ref _arrivalsStopped, 1) != 0) return;
            _volumes.Arrived -= OnVolumeArrived;
            VolumesStopped = _volumesStarted.ContinueWith(_ =>
            {
                try { _volumes.Stop(); }
                catch (Exception e) { Trace.TraceError(@"TrayHost: volumes stop " + e.GetType().Name); }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        Task _volumesStarted = Task.CompletedTask;

        /// <summary>Für Tests: endet, sobald der Beobachter der Laufwerke angehalten ist.</summary>
        internal Task VolumesStopped { get; private set; } = Task.CompletedTask;

        /// <summary>Ein Laufwerk erschien (Thread des Beobachters): entprellen, dann im Hintergrund prüfen.</summary>
        void OnVolumeArrived(string root)
        {
            if (_exiting || _disposed || string.IsNullOrEmpty(root)) return;
            if (!_retry.Accept(root)) return;
            CancellationToken ct = _cts.Token;
            Interlocked.Increment(ref _arrivalChecks);
            Observe(Task.Run(() =>
            {
                try { CheckArrival(root, ct); }
                finally { Interlocked.Decrement(ref _arrivalChecks); }
            }, CancellationToken.None));
        }

        /// <summary>Nach dem Anstecken (Thread des Pools): fällige Ziele starten, verschobene melden.</summary>
        void CheckArrival(string root, CancellationToken ct)
        {
            if (ct.IsCancellationRequested || BackupJobs() is not { } jobs) return;
            (IReadOnlyList<ArrivalHit> due, IReadOnlyList<ArrivalMoved> moved) = DriveArrival.Check(jobs, root, ReadMarker, Exists, _hasBinding);
            if (moved.Count > 0) Notify(moved.Select(JobNotices.ArrivalMoved).ToList());
            foreach (ArrivalHit hit in due)
                if (jobs.Find(j => j.Id == hit.JobId) is { } job) StartArrivalRun(job, hit, ct);
        }

        /// <summary>
        /// Ein Lauf nur dieses Ziels beim Anstecken. Verschlüsselt und nicht bestätigt: kein Lauf, Meldung. Hielt ein anderer Lauf die Sperre:
        /// zur Wiederholung vormerken.
        /// </summary>
        void StartArrivalRun(BackupJobDefinition job, ArrivalHit hit, CancellationToken ct)
        {
            if (_exiting || ct.IsCancellationRequested) return;
            if (job.Targets.Find(t => t.Id == hit.TargetId) is not { } target) return;
            if (job.NeedsConfirmation(target) && !job.IsConfirmed(target))
            {
                Notify([new JobNotice(job.Name, TargetJobRunner.NotConfirmedText(job, target), false)]);
                return;
            }
            Interlocked.Increment(ref _arrivalChecks);
            Observe(RunArrivalAsync(hit, ct));
        }

        async Task RunArrivalAsync(ArrivalHit hit, CancellationToken ct)
        {
            try
            {
                RunResult r = await _host.RunAsync(hit.JobName, RunReason.DriveArrived, new JobRunOptions(TargetId: hit.TargetId), null, ct)
                    .ConfigureAwait(false);
                if (r.Outcome == RunOutcome.Busy && !_exiting) _retry.Busy(hit);
            }
            finally
            {
                Interlocked.Decrement(ref _arrivalChecks);
            }
        }

        /// <summary>Jede <see cref="ArrivalRetry.Every"/>: wartende Ziele wieder versuchen, abgelaufene melden.</summary>
        async Task RetryLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try { await _clock.Delay(ArrivalRetry.Every, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                if (_exiting) return;
                Interlocked.Increment(ref _arrivalChecks);
                try { RetryOnce(ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception e)
                {
                    // jede unerwartete Ausnahme nur für diesen Takt: die Schleife (und mit ihr alle vorgemerkten Läufe der Sitzung) läuft weiter
                    // (Schlussprüfung B-M4) – auch ein Abbruch, der nicht vom eigenen Token kommt (z. B. eine Zeitgrenze im Inneren; Nachprüfung)
                    Trace.TraceWarning(@"TrayHost: retry " + e.GetType().Name + @": " + e.Message);
                }
                finally { Interlocked.Decrement(ref _arrivalChecks); }
            }
        }

        /// <summary>
        /// Ein Takt der Wiederholung (Thread des Pools). Vor jedem Versuch Job und Kennzeichen neu: der Job ist entfernt oder „beim Anstecken“
        /// ist aus → vorbei; das Kennzeichen liegt nicht mehr dort (anderes Laufwerk mit demselben Buchstaben) → vorbei; der Job heißt inzwischen
        /// anders → mit dem neuen Namen. Sind die Jobs gerade nicht lesbar, bleibt das Ziel vorgemerkt.
        /// </summary>
        void RetryOnce(CancellationToken ct)
        {
            IReadOnlyList<ArrivalHit> due = _retry.Due(Directory.Exists);
            IReadOnlyList<ArrivalHit> expired = _retry.Expired();
            if (due.Count == 0 && expired.Count == 0) return;
            List<BackupJobDefinition>? jobs = BackupJobs();
            if (jobs == null)
            {
                foreach (ArrivalHit hit in due) _retry.Busy(hit);
                return;
            }
            foreach (ArrivalHit hit in due)
            {
                if (jobs.Find(j => j.Id == hit.JobId) is not { RunOnDriveArrival: true } job) continue;
                ArrivalHit? again = DriveArrival.Check([job], hit.Root, ReadMarker, Exists, _hasBinding).Due.FirstOrDefault(h => h.TargetId == hit.TargetId);
                if (again != null) StartArrivalRun(job, again, ct);
            }
            if (expired.Count == 0) return;
            var notices = new List<JobNotice>();
            foreach (ArrivalHit hit in expired)
            {
                BackupJobDefinition? job = jobs.Find(j => j.Id == hit.JobId);
                JobTarget? target = job?.Targets.Find(t => t.Id == hit.TargetId);
                notices.Add(JobNotices.ArrivalGaveUp(job?.Name ?? hit.JobName, target != null ? TargetJob.DisplayName(target) : hit.TargetId));
            }
            Notify(notices);
        }

        /// <summary>Die Sicherungs-Jobs, frisch gelesen (Thread des Pools); null, wenn die Jobs nicht lesbar sind.</summary>
        List<BackupJobDefinition>? BackupJobs()
        {
            try
            {
                return _jobs.All().OfType<BackupJobDefinition>().ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning(@"TrayHost: arrival jobs " + e.GetType().Name);
                return null;
            }
        }

        /// <summary>Meldungen nicht gespeicherter Art (das Ziel lief nicht) auf dem UI-Thread zeigen.</summary>
        void Notify(IReadOnlyList<JobNotice> notices)
        {
            if (notices.Count == 0 || _exiting) return;
            _ui.Post(() => Show(notices));
        }

        /// <summary>Inhalt einer Kennzeichendatei; null, wenn sie fehlt, zu groß oder nicht lesbar ist.</summary>
        static byte[]? ReadMarker(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length > MaxMarkerBytes) return null;
                return File.ReadAllBytes(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Trace.TraceWarning(@"TrayHost: marker " + e.GetType().Name);
                return null;
            }
        }

        static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
    }
}
