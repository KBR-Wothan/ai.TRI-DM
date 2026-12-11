using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Startet Jobs nach ihrem Zeitplan (Konzept 5.1 „Nach Zeitplan“) – im Infobereich-Prozess, beim Start und dann alle 30 s
    /// (<see cref="RunAsync"/>). Ein <see cref="Tick"/> liest die Jobs neu und startet jeden fälligen genau einmal über den <see cref="JobHost"/>
    /// (Auslöser <see cref="RunReason.Schedule"/>): fällig nach <see cref="Schedule.IsDue"/> mit dem letzten Lauf aus <see cref="JobStatus"/> –
    /// verpasste Termine ergeben einen Lauf, nicht einen je Termin. Ein Job, der in diesem Prozess läuft oder wartet, wird nicht noch einmal
    /// angestellt. Der Zeitplaner merkt sich außerdem, wann er einen Job zuletzt gestartet hat: auch ein Lauf, der keinen Zustand schreibt (läuft in
    /// einem anderen Prozess schon, ungültig), wird so nicht bei jedem Tick wiederholt. <see cref="ScheduleKind.AtLogon"/> startet der
    /// Infobereich beim Anmelden, nie die Uhr. Ohne <see cref="JobStore.CanSave"/> (Selbsttest) startet er nichts. Dateizugriffe: nicht auf dem
    /// UI-Thread.
    /// </summary>
    public sealed class JobScheduler
    {
        /// <summary>Abstand der Ticks.</summary>
        public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

        readonly JobStore _store;
        readonly IClock _clock;
        readonly JobHost _host;
        readonly object _sync = new();
        /// <summary>Wann dieser Zeitplaner einen Job (nach Id) zuletzt gestartet hat (UTC).</summary>
        readonly Dictionary<Guid, DateTime> _started = new();

        public JobScheduler(JobStore store, IClock clock, JobHost host)
        {
            ArgumentNullException.ThrowIfNull(store);
            ArgumentNullException.ThrowIfNull(clock);
            ArgumentNullException.ThrowIfNull(host);
            _store = store;
            _clock = clock;
            _host = host;
        }

        /// <summary>
        /// Startet die fälligen Jobs (siehe Klasse) und kehrt sofort zurück – die Läufe gehen über den Host. Sind die Jobs nicht lesbar, geschieht
        /// in diesem Tick nichts; ein Job, dessen Zustand nicht lesbar ist, wartet bis zum nächsten.
        /// </summary>
        public void Tick()
        {
            if (!_store.CanSave) return;
            lock (_sync)
            {
                IReadOnlyList<JobDefinition> jobs;
                try
                {
                    jobs = _store.All();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceError(@"JobScheduler: " + e.GetType().Name);
                    return;
                }
                DateTime now = _clock.UtcNow;
                foreach (JobDefinition job in jobs)
                {
                    if (job.Schedule.Kind is not (ScheduleKind.EveryMinutes or ScheduleKind.DailyAt)) continue;
                    if (_host.IsBusy(job.Name)) continue;
                    DateTime? last;
                    try
                    {
                        last = JobStatus.Load(_store.DirOf(job.Name)).LastRunUtc;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                    {
                        continue;
                    }
                    // selbst gestartet und neuer als der gespeicherte Lauf (oder der liegt nach einem Zurückstellen der Uhr in der Zukunft)
                    if (_started.TryGetValue(job.Id, out DateTime started) && (last is not DateTime l || started > l || l > now)) last = started;
                    if (!job.Schedule.IsDue(last, now, _clock.Zone)) continue;
                    _started[job.Id] = now;
                    Task<RunResult> run = _host.RunAsync(job.Name, RunReason.Schedule, CancellationToken.None);
                    _ = run.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                }
            }
        }

        /// <summary>
        /// Tickt sofort und danach alle <see cref="Interval"/> (Wartezeit über die Uhr), bis <paramref name="ct"/> abbricht
        /// (<see cref="OperationCanceledException"/>). Läuft auf einem Thread des Pools, nie auf dem UI-Thread.
        /// </summary>
        public Task RunAsync(CancellationToken ct) => Task.Run(async () =>
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    Tick();
                }
                catch (Exception e)
                {
                    // ein Fehler eines Ticks beendet den Zeitplan nicht
                    Trace.TraceError(@"JobScheduler: " + e.GetType().Name);
                }
                await _clock.Delay(Interval, ct).ConfigureAwait(false);
            }
        }, ct);
    }
}
