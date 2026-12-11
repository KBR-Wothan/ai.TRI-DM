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
    /// (<see cref="RunAsync"/>). Ein <see cref="Tick()"/> liest die Jobs neu und startet jeden fälligen genau einmal über den <see cref="JobHost"/>
    /// (Auslöser <see cref="RunReason.Schedule"/>): fällig nach <see cref="Schedule.IsDue"/> mit dem letzten Lauf aus <see cref="JobStatus"/> –
    /// verpasste Termine ergeben einen Lauf, nicht einen je Termin. Ein Job, der in diesem Prozess läuft oder wartet, wird nicht noch einmal
    /// angestellt.
    /// <list type="bullet">
    /// <item>Der Zeitplaner merkt sich, wann er einen Job zuletzt gestartet hat: ein Lauf, der keinen Zustand schreibt (ungültig, gescheitert),
    /// wird so nicht bei jedem Tick wiederholt, sondern erst zum nächsten Termin.</item>
    /// <item>Ausnahme „läuft schon“ (<see cref="RunOutcome.Busy"/>): die Laufsperre hielt etwas anderes – ein Lauf eines anderen Prozesses oder
    /// etwas, das keinen Zustand schreibt (z. B. „Neu vorschlagen“). Dann gilt der Start als nicht geschehen, und der Zeitplaner versucht es nach
    /// <see cref="BusyRetry"/> erneut, bis der Job wirklich lief (ein Lauf schreibt <see cref="JobStatus.LastRunUtc"/>). Ein solcher Versuch kostet
    /// nichts.</item>
    /// <item>Ebenso, wenn der Eingang nicht erreichbar war (<see cref="RunResult.InputUnreachable"/>, z. B. ein NAS beim Anmelden noch nicht
    /// verbunden; Minor 8): der Lauf zählt nicht als Termin, der Zeitplaner versucht es erneut – mit wachsender Pause (1, 2, 4 … Minuten,
    /// höchstens <see cref="MaxUnreachableRetry"/>, bei „alle N Minuten“ höchstens N Minuten, N1), damit ein lange fehlendes NAS nicht jede
    /// Minute ein Protokoll schreibt und ein Job „alle N Minuten“ nach Rückkehr des Eingangs nicht länger als sein Intervall wartet.</item>
    /// </list>
    /// <see cref="ScheduleKind.AtLogon"/> startet der Infobereich beim Anmelden (<see cref="StartAtLogon"/>), nie die Uhr – außer als erneuter
    /// Versuch nach unerreichbarem Eingang. Ohne <see cref="JobStore.CanSave"/> (Selbsttest) startet er nichts. Seine Läufe enden mit dem
    /// <c>ct</c> von <see cref="Tick(CancellationToken)"/> bzw. <see cref="RunAsync"/> (es sei denn, jemand anderes wartet noch auf denselben
    /// Lauf). Dateizugriffe: nicht auf dem UI-Thread.
    /// </summary>
    public sealed class JobScheduler
    {
        /// <summary>Abstand der Ticks.</summary>
        public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

        /// <summary>Nach „läuft schon“ so lange warten, bevor der Job erneut versucht wird.</summary>
        public static readonly TimeSpan BusyRetry = TimeSpan.FromMinutes(1);

        /// <summary>Längste Pause zwischen zwei Versuchen bei unerreichbarem Eingang (bei „alle N Minuten“ höchstens N Minuten).</summary>
        public static readonly TimeSpan MaxUnreachableRetry = TimeSpan.FromHours(1);

        readonly JobStore _store;
        readonly IClock _clock;
        readonly JobHost _host;
        readonly object _sync = new();
        /// <summary>Wann dieser Zeitplaner einen Job (nach Id) zuletzt gestartet hat (UTC; nur unter _sync).</summary>
        readonly Dictionary<Guid, DateTime> _started = new();
        /// <summary>Nach „läuft schon“ bzw. unerreichbarem Eingang: nicht vor dieser Zeit erneut versuchen (UTC; nur unter _sync).</summary>
        readonly Dictionary<Guid, DateTime> _retryAt = new();
        /// <summary>Versuche in Folge mit unerreichbarem Eingang (für die wachsende Pause; nur unter _sync).</summary>
        readonly Dictionary<Guid, int> _unreachable = new();
        /// <summary>Jobs „beim Anmelden“, deren Lauf den Eingang nicht erreichte – Tick versucht es erneut (nur unter _sync).</summary>
        readonly HashSet<Guid> _logonRetry = new();
        int _open;

        public JobScheduler(JobStore store, IClock clock, JobHost host)
        {
            ArgumentNullException.ThrowIfNull(store);
            ArgumentNullException.ThrowIfNull(clock);
            ArgumentNullException.ThrowIfNull(host);
            _store = store;
            _clock = clock;
            _host = host;
        }

        /// <summary>Gestartete Läufe, deren Ergebnis der Zeitplaner noch nicht verarbeitet hat (für Tests).</summary>
        internal int OpenRuns => Volatile.Read(ref _open);

        /// <summary>Wie <see cref="Tick(CancellationToken)"/>; die Läufe enden nicht von selbst.</summary>
        public void Tick() => Tick(CancellationToken.None);

        /// <summary>
        /// Startet die fälligen Jobs (siehe Klasse) und kehrt sofort zurück – die Läufe gehen über den Host und enden mit <paramref name="ct"/>.
        /// Sind die Jobs nicht lesbar, geschieht in diesem Tick nichts; ein Job, dessen Zustand nicht lesbar ist, wartet bis zum nächsten.
        /// </summary>
        public void Tick(CancellationToken ct)
        {
            if (!_store.CanSave || ct.IsCancellationRequested) return;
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
                    // „beim Anmelden“ über die Uhr nur als erneuter Versuch nach unerreichbarem Eingang
                    bool logonRetry = job.Schedule.Kind == ScheduleKind.AtLogon && _logonRetry.Contains(job.Id);
                    if (job.Schedule.Kind is not (ScheduleKind.EveryMinutes or ScheduleKind.DailyAt) && !logonRetry)
                    {
                        _logonRetry.Remove(job.Id);
                        continue;
                    }
                    if (_host.IsBusy(job.Name)) continue;
                    if (_retryAt.TryGetValue(job.Id, out DateTime retry))
                    {
                        // Pause nach „läuft schon“ bzw. unerreichbarem Eingang (eine weit entfernte Zeit hieße: Uhr zurückgestellt oder Zeitplan
                        // inzwischen kürzer, N1 – dann nicht warten)
                        if (now < retry && retry - now <= LongestPause(job.Schedule)) continue;
                        _retryAt.Remove(job.Id);
                    }
                    if (logonRetry)
                    {
                        _logonRetry.Remove(job.Id);
                        Start(job, now, ct, RunReason.Logon);
                        continue;
                    }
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
                    Start(job, now, ct);
                }
            }
        }

        /// <summary>
        /// Startet die Jobs „beim Anmelden“ (<see cref="ScheduleKind.AtLogon"/>) je einmal – der Infobereich beim Anmelden (<c>--autostart</c>).
        /// Ohne <see cref="JobStore.CanSave"/> (Selbsttest) nichts; sind die Jobs nicht lesbar, ebenfalls nichts. Dateizugriffe: nicht auf dem
        /// UI-Thread.
        /// </summary>
        public void StartAtLogon(CancellationToken ct)
        {
            if (!_store.CanSave || ct.IsCancellationRequested) return;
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
                    if (job.Schedule.Kind == ScheduleKind.AtLogon) Start(job, now, ct, RunReason.Logon);
            }
        }

        /// <summary>
        /// Längste Pause vor einem erneuten Versuch für diesen Zeitplan: <see cref="MaxUnreachableRetry"/>, bei „alle N Minuten“ höchstens das
        /// Intervall (N1) – nach Rückkehr des Eingangs läuft der Job dann spätestens zu seinem nächsten Termin.
        /// </summary>
        static TimeSpan LongestPause(Schedule s)
        {
            if (s.Kind != ScheduleKind.EveryMinutes) return MaxUnreachableRetry;
            TimeSpan every = TimeSpan.FromMinutes(Math.Max(1, s.Minutes));
            return every < MaxUnreachableRetry ? every : MaxUnreachableRetry;
        }

        /// <summary>
        /// Pause vor dem <paramref name="n"/>-ten erneuten Versuch bei unerreichbarem Eingang: 1, 2, 4 … Minuten, höchstens
        /// <see cref="LongestPause"/> (eine Stunde, bei „alle N Minuten“ höchstens N Minuten).
        /// </summary>
        static TimeSpan UnreachablePause(int n, Schedule s)
        {
            double minutes = BusyRetry.TotalMinutes * Math.Pow(2, Math.Min(n - 1, 10));
            return TimeSpan.FromMinutes(Math.Min(minutes, LongestPause(s).TotalMinutes));
        }

        /// <summary>Unter _sync: startet den Lauf und verarbeitet sein Ergebnis, sobald es da ist.</summary>
        void Start(JobDefinition job, DateTime now, CancellationToken ct, RunReason reason = RunReason.Schedule)
        {
            Guid id = job.Id;
            Schedule schedule = job.Schedule;
            _started[id] = now;
            Interlocked.Increment(ref _open);
            Task<RunResult> run;
            try
            {
                run = _host.RunAsync(job.Name, reason, ct);
            }
            catch
            {
                Interlocked.Decrement(ref _open);
                throw;
            }
            _ = run.ContinueWith(t => Finished(id, now, reason, schedule, t), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        /// <summary>
        /// Nach einem Lauf: „läuft schon“ → der Start zählt nicht (nur, wenn er noch dieser Start ist), erneuter Versuch nach <see cref="BusyRetry"/>
        /// (nicht für „beim Anmelden“: dann lief der Job eben anderswo). Eingang nicht erreichbar → ebenso, mit wachsender Pause (1, 2, 4 …
        /// Minuten, höchstens <see cref="MaxUnreachableRetry"/>, bei „alle N Minuten“ höchstens N Minuten – <see cref="LongestPause"/>), auch
        /// für „beim Anmelden“. Alles andere (auch Abbruch und Fehler) bleibt als Start stehen.
        /// </summary>
        void Finished(Guid id, DateTime startedAt, RunReason reason, Schedule schedule, Task<RunResult> t)
        {
            try
            {
                bool busy = t.IsCompletedSuccessfully && t.Result.Outcome == RunOutcome.Busy;
                bool unreachable = t.IsCompletedSuccessfully && t.Result.InputUnreachable;
                if (busy || unreachable)
                {
                    lock (_sync)
                    {
                        if (_started.TryGetValue(id, out DateTime s) && s == startedAt) _started.Remove(id);
                        if (busy) _retryAt[id] = _clock.UtcNow + BusyRetry;
                        else
                        {
                            _unreachable.TryGetValue(id, out int n);
                            _unreachable[id] = ++n;
                            _retryAt[id] = _clock.UtcNow + UnreachablePause(n, schedule);
                            if (reason == RunReason.Logon) _logonRetry.Add(id);
                        }
                    }
                }
                else if (t.IsCompletedSuccessfully)
                {
                    lock (_sync) _unreachable.Remove(id);
                }
                else _ = t.Exception;   // beobachtet (der Host liefert sonst nur Ergebnisse oder Abbruch)
            }
            finally
            {
                Interlocked.Decrement(ref _open);
            }
        }

        /// <summary>
        /// Tickt sofort und danach alle <see cref="Interval"/> (Wartezeit über die Uhr), bis <paramref name="ct"/> abbricht
        /// (<see cref="OperationCanceledException"/>); mit <paramref name="ct"/> enden auch die Läufe, die er gestartet hat. Läuft auf einem Thread des
        /// Pools, nie auf dem UI-Thread.
        /// </summary>
        public Task RunAsync(CancellationToken ct) => Task.Run(async () =>
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    Tick(ct);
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
