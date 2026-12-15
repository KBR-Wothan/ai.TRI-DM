using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Testing
{
    /// <summary>
    /// Ausführung eines Jobs für Tests (Art „belegeingang“, arbeitet nichts ab): zeichnet jeden Lauf auf, zählt gleichzeitige Läufe und liefert
    /// <see cref="Result"/>. Mit <see cref="Hold"/> wartet jeder Lauf, bis <see cref="Release"/> ihn freigibt (oder er abgebrochen wird).
    /// Gemeinsam für die Kerntests und die Tests der Oberfläche.
    /// </summary>
    public sealed class FakeJobRunner : IJobRunner
    {
        readonly object _sync = new();
        readonly List<(string Job, RunReason Reason)> _calls = new();
        readonly SemaphoreSlim _release = new(0);
        int _running, _maxParallel;

        public string Kind => @"belegeingang";

        /// <summary>Jeder Lauf wartet auf <see cref="Release"/>.</summary>
        public bool Hold { get; set; }

        /// <summary>Wird zu Beginn des Laufs aufgerufen (vor dem Warten auf <see cref="Release"/>).</summary>
        public Action<JobDefinition>? OnStart { get; set; }

        /// <summary>Wird im Lauf aufgerufen, nach dem Warten (z. B. Zustand schreiben wie der echte Lauf).</summary>
        public Action<JobDefinition>? OnRun { get; set; }

        /// <summary>Das Ergebnis eines Laufs; ohne: Done mit kleinen Zahlen und „Testlauf: &lt;Job&gt;“.</summary>
        public Func<JobDefinition, RunReason, RunResult>? Result { get; set; }

        /// <summary>Alle Läufe in ihrer Reihenfolge: Name des Jobs, Auslöser.</summary>
        public IReadOnlyList<(string Job, RunReason Reason)> Calls { get { lock (_sync) return _calls.ToArray(); } }

        /// <summary>Höchstzahl gleichzeitiger Läufe bisher.</summary>
        public int MaxParallel { get { lock (_sync) return _maxParallel; } }

        public async Task<RunResult> RunAsync(JobDefinition job, RunReason reason, CancellationToken ct)
        {
            lock (_sync)
            {
                _calls.Add((job.Name, reason));
                _running++;
                _maxParallel = Math.Max(_maxParallel, _running);
            }
            try
            {
                OnStart?.Invoke(job);
                if (Hold) await _release.WaitAsync(ct).ConfigureAwait(false);
                else await Task.Yield();
                OnRun?.Invoke(job);
                return Result?.Invoke(job, reason)
                    ?? new RunResult(RunOutcome.Done, 1, 2, 0, 0, 0, 10, 20, 0.01m, "Testlauf: " + job.Name, null);
            }
            finally
            {
                lock (_sync) _running--;
            }
        }

        /// <summary>Gibt <paramref name="n"/> wartende (oder künftige) Läufe frei.</summary>
        public void Release(int n = 1) => _release.Release(n);

        /// <summary>Wartet (höchstens 10 s), bis insgesamt <paramref name="count"/> Läufe begonnen haben.</summary>
        public async Task WaitForCallsAsync(int count)
        {
            var sw = Stopwatch.StartNew();
            while (Calls.Count < count)
            {
                if (sw.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("Läufe begonnen: " + Calls.Count + " statt " + count);
                await Task.Delay(5).ConfigureAwait(false);
            }
        }

        /// <summary>Wartet (höchstens 10 s), bis die Bedingung gilt.</summary>
        public static async Task Until(Func<bool> done)
        {
            var sw = Stopwatch.StartNew();
            while (!done())
            {
                if (sw.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("Bedingung nicht erreicht");
                await Task.Delay(5).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Ausführung eines Jobs für Tests, die Laufoptionen, Fortschritt und Ergebnisse je Ziel brauchen (Art wählbar, Vorgabe „belegeingang“):
    /// zeichnet jeden Lauf mit seinen Optionen auf und liefert <see cref="Result"/>; <see cref="OnRun"/> kann Fortschritt melden. Mit
    /// <see cref="Hold"/> wartet jeder Lauf, bis <see cref="Release"/> ihn freigibt (oder er abgebrochen wird). <see cref="FakeJobRunner"/> bleibt
    /// ohne die Form mit Optionen (dafür gilt die Vorgabe von <see cref="IJobRunner"/>).
    /// </summary>
    public sealed class FakeOptionsJobRunner(string kind = "belegeingang") : IJobRunner
    {
        readonly object _sync = new();
        readonly List<(string Job, RunReason Reason, JobRunOptions Options)> _calls = new();
        readonly SemaphoreSlim _release = new(0);

        public string Kind => kind;

        /// <summary>Jeder Lauf wartet auf <see cref="Release"/>.</summary>
        public bool Hold { get; set; }

        /// <summary>Wird zu Beginn des Laufs aufgerufen (vor dem Vermerk in <see cref="Calls"/> und vor dem Warten auf <see cref="Release"/>),
        /// z. B. um Fortschritt zu melden.</summary>
        public Action<JobDefinition, JobRunOptions, IProgress<JobRunProgress>?>? OnRun { get; set; }

        /// <summary>Das Ergebnis eines Laufs; ohne: Done mit einem Ziel „Ziel“ (Ok) und „Testlauf: &lt;Job&gt;“.</summary>
        public Func<JobDefinition, RunReason, JobRunOptions, RunResult>? Result { get; set; }

        /// <summary>Alle Läufe in ihrer Reihenfolge: Name des Jobs, Auslöser, Optionen.</summary>
        public IReadOnlyList<(string Job, RunReason Reason, JobRunOptions Options)> Calls { get { lock (_sync) return _calls.ToArray(); } }

        public Task<RunResult> RunAsync(JobDefinition job, RunReason reason, CancellationToken ct)
            => RunAsync(job, reason, JobRunOptions.Default, null, ct);

        public async Task<RunResult> RunAsync(JobDefinition job, RunReason reason, JobRunOptions options, IProgress<JobRunProgress>? progress,
            CancellationToken ct)
        {
            // erst OnRun, dann vermerken: wer auf den Lauf wartet (WaitForCallsAsync), sieht schon, was OnRun gemeldet oder festgehalten hat
            OnRun?.Invoke(job, options, progress);
            lock (_sync) _calls.Add((job.Name, reason, options));
            if (Hold) await _release.WaitAsync(ct).ConfigureAwait(false);
            else await Task.Yield();
            return Result?.Invoke(job, reason, options)
                ?? new RunResult(RunOutcome.Done, 0, 0, 0, 0, 0, 0, 0, null, "Testlauf: " + job.Name, null,
                    Targets: [new TargetResult("t1", "Ziel", TargetOutcome.Ok, 1, 0, 0, 0, 10, "", null)]);
        }

        /// <summary>Gibt <paramref name="n"/> wartende (oder künftige) Läufe frei.</summary>
        public void Release(int n = 1) => _release.Release(n);

        /// <summary>Wartet (höchstens 10 s), bis insgesamt <paramref name="count"/> Läufe begonnen haben.</summary>
        public Task WaitForCallsAsync(int count) => FakeJobRunner.Until(() => Calls.Count >= count);
    }
}
