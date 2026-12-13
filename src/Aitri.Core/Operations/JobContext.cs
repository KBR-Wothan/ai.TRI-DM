using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Was ein laufender Auftrag von der Warteschlange bekommt: Abbruch, Anhalten, Rückfragen und Fortschritt.
    /// Rückfragen über <see cref="Prompt"/> setzen den Auftrag auf <see cref="JobState.WaitingForAnswer"/>; wird er dabei
    /// abgebrochen, endet die Frage sofort (Fehler: Abort, Platz: false, Konflikt: <see cref="OperationCanceledException"/>).
    /// </summary>
    public sealed class JobContext
    {
        static readonly long RateSample = Stopwatch.Frequency / 2;   // Geschwindigkeit höchstens alle 0,5 s neu messen

        readonly Job _job;
        readonly JobQueue _queue;
        long _sampleAt, _sampleBytes;
        double _rate;

        internal JobContext(Job job, JobQueue queue, IJobPrompt prompt)
        {
            _job = job;
            _queue = queue;
            Token = job.Cts.Token;
            Prompt = new PromptGate(this, prompt);
            ResetRate();
        }

        public CancellationToken Token { get; }

        public IJobPrompt Prompt { get; }

        /// <summary>Wartet, solange der Auftrag angehalten ist (sofort fertig, wenn nicht); wirft bei Abbruch.</summary>
        public Task WaitIfPausedAsync()
        {
            Token.ThrowIfCancellationRequested();
            return _job.PauseRequested ? PausedAsync() : Task.CompletedTask;
        }

        async Task PausedAsync()
        {
            Task? resume = _queue.EnterPause(_job);
            if (resume == null) return;
            try
            {
                await resume.WaitAsync(Token).ConfigureAwait(false);
            }
            finally
            {
                await ToThreadPool();
            }
            ResetRate();
        }

        /// <summary>
        /// Wechselt auf den Thread-Pool. Nach einer Wartestelle, die ein fremder Thread beendet (die Oberfläche beim Fortsetzen,
        /// Antworten oder Abbrechen), liefe der Auftrag sonst in diesem Thread weiter – samt Kopieren oder Aufräumen bis zur nächsten
        /// echten Wartestelle. ForceYielding auf einer fertigen Aufgabe plant ohne Synchronisationskontext auf dem Pool ein.
        /// </summary>
        static ConfiguredTaskAwaitable ToThreadPool() => Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

        /// <summary>Ändert den Fortschritt; Geschwindigkeit und Restzeit rechnet der Kontext selbst. Benachrichtigt gedrosselt.</summary>
        public void Report(Action<JobProgress> update)
        {
            lock (_job.Sync)
            {
                JobProgress p = _job.LiveProgress;
                update(p);
                UpdateRate(p);
            }
            _queue.OnProgress(_job);
        }

        /// <summary>Beendet den eigenen Auftrag als abgebrochen (z. B. Nutzer lehnt den Start bei zu wenig Platz ab).</summary>
        internal void CancelSelf()
        {
            _job.Cts.Cancel();
            Token.ThrowIfCancellationRequested();
        }

        void UpdateRate(JobProgress p)
        {
            long now = Stopwatch.GetTimestamp();
            long dt = now - _sampleAt;
            if (dt < RateSample) return;
            double current = Math.Max(0, p.BytesDone - _sampleBytes) * Stopwatch.Frequency / (double)dt;
            _rate = _rate <= 0 ? current : 0.7 * _rate + 0.3 * current;
            _sampleAt = now;
            _sampleBytes = p.BytesDone;
            p.BytesPerSecond = _rate;
            long left = p.BytesTotal - p.BytesDone;
            p.Remaining = _rate > 0 && left >= 0 ? TimeSpan.FromSeconds(Math.Min(left / _rate, TimeSpan.MaxValue.TotalSeconds / 2)) : null;
        }

        /// <summary>Nach Pause oder Rückfrage: die Wartezeit zählt nicht in die Geschwindigkeit.</summary>
        void ResetRate()
        {
            lock (_job.Sync)
            {
                _sampleAt = Stopwatch.GetTimestamp();
                _sampleBytes = _job.LiveProgress.BytesDone;
            }
        }

        /// <summary>Reicht Rückfragen weiter, meldet WaitingForAnswer und beendet die Frage bei Abbruch des Auftrags.</summary>
        sealed class PromptGate(JobContext ctx, IJobPrompt inner) : IJobPrompt
        {
            public Task<ConflictAnswer> AskConflictAsync(Job j, ConflictInfo c)
                => AskAsync(() => inner.AskConflictAsync(ctx._job, c), () => throw new OperationCanceledException(ctx.Token));

            public Task<ErrorAnswer> AskErrorAsync(Job j, ErrorInfo e)
                => AskAsync(() => inner.AskErrorAsync(ctx._job, e), () => ErrorAnswer.Abort);

            public Task<bool> AskLowSpaceAsync(Job j, long missingBytes)
                => AskAsync(() => inner.AskLowSpaceAsync(ctx._job, missingBytes), () => false);

            public Task<bool> AskYesNoAsync(Job j, JobQuestion q)
                => AskAsync(() => inner.AskYesNoAsync(ctx._job, q), () => false);

            async Task<T> AskAsync<T>(Func<Task<T>> ask, Func<T> onCancel)
            {
                if (ctx.Token.IsCancellationRequested) return onCancel();
                ctx._queue.EnterWaitingForAnswer(ctx._job);
                try
                {
                    return await ask().WaitAsync(ctx.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ctx.Token.IsCancellationRequested)
                {
                    return onCancel();
                }
                finally
                {
                    // die Oberfläche beantwortet auf ihrem Thread: Auftrag (auch das Melden des Zustands) auf dem Pool fortsetzen
                    await ToThreadPool();
                    ctx._queue.LeaveWaitingForAnswer(ctx._job);
                    ctx.ResetRate();
                }
            }
        }
    }
}
