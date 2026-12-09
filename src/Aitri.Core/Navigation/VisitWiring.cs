using System;

namespace Aitri
{
    /// <summary>Verbindet den Arbeitsbereich mit der Besuchsstatistik: jeder neu angezeigte Ordner zählt als Besuch.</summary>
    public static class VisitWiring
    {
        /// <summary>Einmal beim Start aufrufen. <paramref name="clockUtc"/> liefert die aktuelle Zeit (UTC).</summary>
        public static void Attach(Workspace ws, VisitStore visits, Func<DateTime> clockUtc)
            => ws.Visited += path => visits.Record(path, clockUtc());
    }
}
