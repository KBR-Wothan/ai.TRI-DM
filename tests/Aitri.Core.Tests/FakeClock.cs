using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Uhr für Tests: steht, bis sie weitergestellt wird; <see cref="Delay"/> wartet nicht, sondern stellt die Uhr vor. Mit
    /// <see cref="HoldDelays"/> wartet <see cref="Delay"/> dagegen, bis der Test die Uhr mit <see cref="Advance"/> über das Ende der Wartezeit
    /// stellt (oder ct abbricht) – für Abläufe, die die Uhr treibt (Zeitüberschreitung, Wiederholung); nie wird echt gewartet.
    /// </summary>
    public sealed class FakeClock : IClock
    {
        readonly object _sync = new();
        readonly List<Held> _held = [];
        DateTime _utcNow;

        sealed record Held(DateTime Due, TimeSpan Length, TaskCompletionSource Done);

        public FakeClock(DateTime utcNow, TimeZoneInfo? zone = null)
        {
            _utcNow = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
            Zone = zone ?? TimeZoneInfo.Utc;
        }

        public DateTime UtcNow
        {
            get { lock (_sync) return _utcNow; }
            set { lock (_sync) _utcNow = DateTime.SpecifyKind(value, DateTimeKind.Utc); }
        }

        public TimeZoneInfo Zone { get; set; }

        /// <summary><see cref="Delay"/> wartet, bis <see cref="Advance"/> die Uhr über ihr Ende stellt (statt die Uhr selbst vorzustellen).</summary>
        public bool HoldDelays { get; init; }

        /// <summary>Alle Wartezeiten, die über <see cref="Delay"/> angefragt wurden.</summary>
        public List<TimeSpan> Delays { get; } = [];

        /// <summary>Mit <see cref="HoldDelays"/>: so viele Wartezeiten der Länge <paramref name="t"/> laufen gerade.</summary>
        public int Waiting(TimeSpan t)
        {
            lock (_sync) return _held.Count(h => h.Length == t);
        }

        /// <summary>Stellt die Uhr vor; mit <see cref="HoldDelays"/> enden dabei alle Wartezeiten, deren Ende erreicht ist.</summary>
        public void Advance(TimeSpan t)
        {
            List<Held> due;
            lock (_sync)
            {
                _utcNow += t;
                due = _held.Where(h => h.Due <= _utcNow).ToList();
                _held.RemoveAll(due.Contains);
            }
            foreach (Held h in due) h.Done.TrySetResult();
        }

        /// <summary>Wird bei jedem <see cref="Delay"/> nach dem Vorstellen der Uhr aufgerufen – was während der Wartezeit geschieht.</summary>
        public Action<TimeSpan>? OnDelay { get; set; }

        public Task Delay(TimeSpan t, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (HoldDelays)
            {
                Held h;
                lock (_sync)
                {
                    Delays.Add(t);
                    if (t <= TimeSpan.Zero) return Task.CompletedTask;
                    h = new Held(_utcNow + t, t, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
                    _held.Add(h);
                }
                if (ct.CanBeCanceled)
                    ct.Register(() =>
                    {
                        lock (_sync) _held.Remove(h);
                        h.Done.TrySetCanceled(ct);
                    });
                return h.Done.Task;
            }
            lock (_sync)
            {
                Delays.Add(t);
                _utcNow += t;
            }
            OnDelay?.Invoke(t);
            return Task.CompletedTask;
        }
    }
}
