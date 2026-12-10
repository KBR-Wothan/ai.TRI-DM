using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Warteschlange der Dateiaufträge. Mit <see cref="Enqueue"/> eingereihte Aufträge laufen nacheinander, mit <see cref="StartNow"/>
    /// gestartete sofort daneben. Alle laufen auf dem Thread-Pool. <see cref="Changed"/> kommt von Hintergrundthreads (die Oberfläche
    /// wechselt selbst auf ihren Thread): bei jedem Zustandswechsel sofort, für Fortschritt je Auftrag höchstens alle
    /// <c>progressInterval</c>; auch nach <see cref="Dismiss"/> (der Auftrag steht dann nicht mehr in <see cref="Jobs"/>).
    /// </summary>
    public sealed class JobQueue
    {
        readonly object _lock = new();
        readonly List<Job> _jobs = new();
        readonly IJobPrompt _prompt;
        readonly long _interval;
        bool _sequentialBusy;

        public JobQueue(IJobPrompt prompt, TimeSpan progressInterval)
        {
            _prompt = prompt;
            _interval = Math.Max(0, (long)(progressInterval.TotalSeconds * Stopwatch.Frequency));
        }

        public event Action<Job>? Changed;

        public IReadOnlyList<Job> Jobs
        {
            get { lock (_lock) return _jobs.ToArray(); }
        }

        /// <summary>Hinten in die Reihe; startet, sobald alle eingereihten Aufträge davor fertig sind.</summary>
        public void Enqueue(Job j) => Add(j, parallel: false);

        /// <summary>Startet sofort, neben der Reihe.</summary>
        public void StartNow(Job j) => Add(j, parallel: true);

        void Add(Job j, bool parallel)
        {
            lock (_lock)
            {
                if (j.Owner != null) throw new InvalidOperationException("Der Auftrag wurde schon eingereiht.");
                j.Owner = this;
                j.Parallel = parallel;
                _jobs.Add(j);
            }
            Raise(j);
            if (!parallel)
            {
                Pump();
                return;
            }
            bool running;
            lock (_lock)
            {
                if (j.Started) return;           // inzwischen abgebrochen
                running = Claim(j);
            }
            Launch(j, running);
        }

        /// <summary>Hält einen Auftrag an (null = alle). Laufende halten an der nächsten Puffergrenze; wartende starten erst nach Resume.</summary>
        public void Pause(Job? j)
        {
            foreach (Job job in Targets(j))
            {
                bool changed;
                lock (_lock)
                {
                    if (job.IsFinished || job.PauseRequested) continue;
                    job.PauseRequested = true;
                    job.ResumeSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    // eine offene Rückfrage bleibt sichtbar; angehalten wird nach der Antwort
                    changed = job.State is JobState.Running or JobState.Waiting;
                    if (changed) job.SetState(JobState.Paused);
                }
                if (changed) RaiseState(job);
            }
        }

        public void Resume(Job? j)
        {
            foreach (Job job in Targets(j))
            {
                TaskCompletionSource? signal;
                bool changed;
                lock (_lock)
                {
                    if (job.IsFinished || !job.PauseRequested) continue;
                    job.PauseRequested = false;
                    signal = job.ResumeSignal;
                    job.ResumeSignal = null;
                    changed = job.State == JobState.Paused;
                    if (changed) job.SetState(job.Started ? JobState.Running : JobState.Waiting);
                }
                signal?.TrySetResult();
                if (changed) RaiseState(job);
            }
            Pump();
        }

        /// <summary>
        /// Bricht ab (null = alle). Wartende enden sofort, laufende an der nächsten Puffergrenze oder Rückfrage. Kehrt sofort zurück:
        /// das Aufräumen des Auftrags (Dateien schließen, Teildatei löschen) läuft nie im Thread des Aufrufers (Oberfläche).
        /// </summary>
        public void Cancel(Job? j)
        {
            foreach (Job job in Targets(j))
            {
                bool notStarted;
                lock (_lock)
                {
                    if (job.IsFinished) continue;
                    notStarted = !job.Started;
                    if (notStarted)
                    {
                        job.Started = true;                // läuft nie mehr an
                        job.SetState(JobState.Cancelled);
                    }
                }
                // CancelAsync: Abbruch-Rückrufe (und damit wartende Fortsetzungen des Auftrags) laufen auf dem Thread-Pool
                _ = job.Cts.CancelAsync();
                if (notStarted)
                {
                    RaiseState(job);
                    job.Complete();
                }
            }
            Pump();
        }

        /// <summary>Entfernt einen beendeten Auftrag aus der Liste; laufende bleiben.</summary>
        public void Dismiss(Job j)
        {
            lock (_lock)
            {
                if (!j.IsFinished || !_jobs.Remove(j)) return;
            }
            Raise(j);
        }

        List<Job> Targets(Job? j)
        {
            lock (_lock) return j == null ? new List<Job>(_jobs) : _jobs.Contains(j) ? new List<Job> { j } : new List<Job>();
        }

        // ---------- Ablauf ----------

        /// <summary>Startet den nächsten eingereihten Auftrag, wenn keiner der Reihe läuft.</summary>
        void Pump()
        {
            Job? next = null;
            bool running;
            lock (_lock)
            {
                if (_sequentialBusy) return;
                foreach (Job job in _jobs)
                {
                    if (job.Parallel || job.Started) continue;
                    next = job;
                    break;
                }
                if (next == null) return;
                // im selben Sperrbereich wie _sequentialBusy belegen: ein Cancel danach trifft einen gestarteten Auftrag,
                // der über das normale Ende (RunAsync) als Cancelled endet und die Reihe wieder freigibt
                _sequentialBusy = true;
                running = Claim(next);
            }
            BeforeLaunch?.Invoke(next);
            Launch(next, running);
        }

        /// <summary>Nur für Tests: läuft, nachdem Pump den nächsten Auftrag der Reihe gewählt hat und bevor er gestartet wird.</summary>
        internal Action<Job>? BeforeLaunch;

        /// <summary>Nur unter _lock: als gestartet markieren. True = Zustand ist jetzt Running (sonst bleibt er Paused).</summary>
        static bool Claim(Job j)
        {
            j.Started = true;
            if (j.PauseRequested) return false;
            j.SetState(JobState.Running);
            return true;
        }

        /// <summary>Außerhalb der Sperre: Zustandswechsel melden und den belegten Auftrag auf dem Thread-Pool ausführen.</summary>
        void Launch(Job j, bool running)
        {
            if (running) RaiseState(j);
            _ = Task.Run(() => RunAsync(j));
        }

        async Task RunAsync(Job j)
        {
            var ctx = new JobContext(j, this, _prompt);
            JobState end;
            try
            {
                await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                await j.RunAsync(ctx).ConfigureAwait(false);
                end = j.IssueCount > 0 ? JobState.DoneWithIssues : JobState.Done;
            }
            catch (Exception) when (ctx.Token.IsCancellationRequested)
            {
                end = JobState.Cancelled;
            }
            catch (JobAbortedException)
            {
                end = JobState.Failed;
            }
            catch (Exception ex)
            {
                j.AddIssue(new JobIssue("", ex.Message));
                end = JobState.Failed;
            }
            lock (_lock)
            {
                j.SetState(end);
                j.PauseRequested = false;
                j.ResumeSignal = null;
                if (!j.Parallel) _sequentialBusy = false;
            }
            lock (j.ThrottleLock)
            {
                // nach dem Endzustand legt OnProgress keinen neuen Zeitgeber mehr an
                j.FlushTimer?.Dispose();
                j.FlushTimer = null;
            }
            RaiseState(j);
            j.Complete();
            Pump();
        }

        // ---------- von JobContext ----------

        /// <summary>Liefert die Aufgabe, auf die ein angehaltener Auftrag wartet; null, wenn er inzwischen fortgesetzt wurde.</summary>
        internal Task? EnterPause(Job j)
        {
            Task? wait;
            bool changed = false;
            lock (_lock)
            {
                if (!j.PauseRequested || j.ResumeSignal == null) return null;
                wait = j.ResumeSignal.Task;
                if (j.State != JobState.Paused)
                {
                    j.SetState(JobState.Paused);
                    changed = true;
                }
            }
            if (changed) RaiseState(j);
            return wait;
        }

        internal void EnterWaitingForAnswer(Job j)
        {
            lock (_lock) j.SetState(JobState.WaitingForAnswer);
            RaiseState(j);
        }

        internal void LeaveWaitingForAnswer(Job j)
        {
            lock (_lock)
            {
                if (j.State != JobState.WaitingForAnswer) return;
                j.SetState(j.PauseRequested ? JobState.Paused : JobState.Running);
            }
            RaiseState(j);
        }

        /// <summary>Fortschritt geändert: sofort melden, wenn die letzte Meldung lange genug her ist, sonst einmal nachholen.</summary>
        internal void OnProgress(Job j)
        {
            long now = Stopwatch.GetTimestamp();
            lock (j.ThrottleLock)
            {
                if (now - j.LastRaised < _interval)
                {
                    j.Dirty = true;
                    if (!j.TimerArmed && !j.IsFinished)
                    {
                        j.TimerArmed = true;
                        j.FlushTimer ??= new Timer(Flush, j, Timeout.Infinite, Timeout.Infinite);
                        j.FlushTimer.Change(DueMs(j.LastRaised + _interval - now), Timeout.Infinite);
                    }
                    return;
                }
                j.LastRaised = now;
                j.Dirty = false;
            }
            Raise(j);
        }

        void Flush(object? state)
        {
            var j = (Job)state!;
            long now = Stopwatch.GetTimestamp();
            lock (j.ThrottleLock)
            {
                j.TimerArmed = false;
                if (!j.Dirty || j.FlushTimer == null) return;
                if (now - j.LastRaised < _interval)
                {
                    // inzwischen wurde (z. B. durch einen Zustandswechsel) gemeldet: später nachholen
                    j.TimerArmed = true;
                    j.FlushTimer.Change(DueMs(j.LastRaised + _interval - now), Timeout.Infinite);
                    return;
                }
                j.LastRaised = now;
                j.Dirty = false;
            }
            Raise(j);
        }

        static long DueMs(long ticks) => Math.Max(1, (ticks * 1000 + Stopwatch.Frequency - 1) / Stopwatch.Frequency);

        /// <summary>Zustandswechsel: immer sofort; zählt als Meldung des aktuellen Fortschritts.</summary>
        void RaiseState(Job j)
        {
            lock (j.ThrottleLock)
            {
                j.LastRaised = Stopwatch.GetTimestamp();
                j.Dirty = false;
            }
            Raise(j);
        }

        void Raise(Job j)
        {
            Action<Job>? h = Changed;
            if (h == null) return;
            foreach (Action<Job> one in h.GetInvocationList())
            {
                // ein fehlerhafter Beobachter darf weder den Auftrag noch die übrigen Beobachter stören
                try { one(j); }
                catch (Exception ex) { Trace.WriteLine("JobQueue: Changed-Handler warf " + ex); }
            }
        }
    }
}
