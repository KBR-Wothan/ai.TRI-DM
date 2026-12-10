using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Core.Tests
{
    /// <summary>Uhr für Tests: steht, bis sie weitergestellt wird; <see cref="Delay"/> wartet nicht, sondern stellt die Uhr vor.</summary>
    public sealed class FakeClock : IClock
    {
        readonly object _sync = new();
        DateTime _utcNow;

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

        /// <summary>Alle Wartezeiten, die über <see cref="Delay"/> angefragt wurden.</summary>
        public List<TimeSpan> Delays { get; } = [];

        public void Advance(TimeSpan t)
        {
            lock (_sync) _utcNow += t;
        }

        public Task Delay(TimeSpan t, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (_sync)
            {
                Delays.Add(t);
                _utcNow += t;
            }
            return Task.CompletedTask;
        }
    }
}
