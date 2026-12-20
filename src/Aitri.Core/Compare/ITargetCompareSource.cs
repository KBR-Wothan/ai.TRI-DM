using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Zielvergleich (Spec 4.10, U16): Quelle(n) eines Jobs mit Zielen ↔ eines seiner Ziele (Spiegel oder Zeitreise), für die Vergleichsansicht
    /// nur zum Lesen, dazu „Kopie holen“ vom Ziel in einen lokalen Ordner. Die Fassung des Sicherungskerns liest Job und Ziel vor jedem Laden,
    /// Prüfen und Holen neu aus den gespeicherten Jobs und lehnt ein inzwischen entferntes Ziel ab. Verschlüsselte Ziele haben keine solche
    /// Quelle (zurück nur über „Wiederherstellen …“).
    /// <para>Alle Aufrufe außer den Titeln lesen Dateien, Ziele oder Cloud-Konten: nie auf dem UI-Thread (die asynchronen laufen von selbst im
    /// Hintergrund; <see cref="FetchProblem"/> im Hintergrund aufrufen).</para>
    /// </summary>
    public interface ITargetCompareSource
    {
        /// <summary>Linke Seite: die Quellen des Jobs (zum Anzeigen).</summary>
        string LeftTitle { get; }

        /// <summary>Rechte Seite: das Ziel (zum Anzeigen; Cloud ohne Namen des Kontos).</summary>
        string RightTitle { get; }

        /// <summary>
        /// Liest Quellen und Ziel und vergleicht sie: die Zeilen der obersten Ebene (je Quelle ein Ordner, Inhalt als Kindzeilen). Pfade der Zeilen
        /// relativ zur Ansicht („Quellname/…“, '/'). <paramref name="progress"/>: was gerade geschieht (beliebiger Thread). Abbruch:
        /// <see cref="System.OperationCanceledException"/>.
        /// </summary>
        Task<IReadOnlyList<CompareRow>> LoadAsync(IProgress<string>? progress, CancellationToken ct);

        /// <summary>Hinweise des letzten gelungenen <see cref="LoadAsync"/> (z. B. ein Name am Ziel mehrfach, nur in einer Schreibweise gezeigt);
        /// leer = keine. Die Ansicht zeigt sie nach dem Laden (Review T12 M1).</summary>
        IReadOnlyList<string> Warnings => [];

        /// <summary>Warum „Kopie holen“ nicht in <paramref name="localDir"/> schreiben darf (in oder über einer Quelle, im Ziel, kein vollständiger Pfad, Ziel entfernt); null = geht.</summary>
        string? FetchProblem(string localDir);

        /// <summary>
        /// „Kopie holen“: die Einträge <paramref name="rels"/> (Namen bzw. Pfade relativ zum Ordner <paramref name="baseRel"/> der Ansicht, "" =
        /// oberste Ebene; Ordner samt Inhalt) vom Ziel nach <paramref name="localDir"/>, Struktur ab <paramref name="baseRel"/>. Vorhandenes wird nie
        /// überschrieben („a (2).txt“). Rückgabe: Zahl der abgelegten Dateien. Abbruch: <see cref="System.OperationCanceledException"/> (dann ist nichts
        /// abgelegt).
        /// </summary>
        Task<int> FetchAsync(string baseRel, IReadOnlyList<string> rels, string localDir, IProgress<JobRunProgress>? progress, CancellationToken ct);
    }
}
