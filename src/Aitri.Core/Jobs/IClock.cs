using System;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Uhr für Zeitplan und Läufe: jetzt (UTC), die Zeitzone, in der „täglich um …“ gilt, und Warten. Tests stellen eine eigene Uhr, die
    /// nie wirklich wartet; im Programm gilt <see cref="SystemClock"/>.
    /// </summary>
    public interface IClock
    {
        DateTime UtcNow { get; }
        TimeZoneInfo Zone { get; }
        Task Delay(TimeSpan t, CancellationToken ct);
    }

    /// <summary>Die Uhr des Rechners in seiner Zeitzone.</summary>
    public sealed class SystemClock : IClock
    {
        public static SystemClock Instance { get; } = new();

        public DateTime UtcNow => DateTime.UtcNow;

        public TimeZoneInfo Zone => TimeZoneInfo.Local;

        public Task Delay(TimeSpan t, CancellationToken ct) => Task.Delay(t, ct);
    }
}
