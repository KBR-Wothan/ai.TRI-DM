using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Grenzen eines Hilfsprozesses. <paramref name="MaxMemoryBytes"/>: Speicher (Commit) in Byte, den er höchstens belegen darf.
    /// <paramref name="MaxRunTime"/>: so lange darf er laufen (Wanduhr ab dem Start), danach beendet ihn der Launcher
    /// (<see cref="ILimitedProcess.TimeLimitHit"/>); null = ohne Zeitgrenze. <paramref name="Sandboxed"/>: abgeschottet – er darf nichts
    /// außerhalb seines Arbeitsordners schreiben, keine Programme starten, nicht an Zwischenablage, Fenster anderer Programme oder
    /// Systemeinstellungen; lässt sich das nicht einrichten, startet er gar nicht (nie ohne Abschottung). <paramref name="WorkDir"/>: sein
    /// Arbeitsverzeichnis, ein Ordner aus <see cref="IProcessLauncher.CreateWorkDir"/> (dort darf er schreiben, dorthin zeigen auch TEMP/TMP);
    /// null = Ordner des Programms, TEMP/TMP unverändert. <paramref name="LowPriority"/>: er läuft mit niedrigerer Priorität als ai.TRI und
    /// kann sie nicht selbst anheben (Windows: „niedriger als normal“ über das Job Object) – unabhängig von der Abschottung; ohne läuft er
    /// mit normaler Priorität.
    /// </summary>
    public sealed record ProcessLimits(long MaxMemoryBytes, TimeSpan? MaxRunTime = null, bool Sandboxed = true, string? WorkDir = null,
        bool LowPriority = false);

    /// <summary>
    /// Startet Hilfsprogramme mit Grenzen, z. B. das Lesen von Dokumenten in einem eigenen Prozess (Windows: Job Object mit Speichergrenze,
    /// das den Prozess beim Schließen beendet, und abgeschottet mit niedriger Integritätsstufe; macOS/Linux später: setrlimit, nice u. a.).
    /// </summary>
    public interface IProcessLauncher
    {
        /// <summary>
        /// Startet <paramref name="program"/> ohne Fenster, mit umgeleiteter Ein- und Ausgabe (die Fehlerausgabe wird verworfen). Die Grenzen
        /// (<see cref="ProcessLimits"/>) gelten, bevor das Programm läuft; seine Arbeit bekommt es danach über
        /// <see cref="ILimitedProcess.Input"/>. Lässt sich das Programm nicht starten oder nicht begrenzen bzw. abschotten:
        /// <see cref="FsException"/> mit dem Grund, dann läuft nichts – auch kein Start ohne Abschottung.
        /// </summary>
        ILimitedProcess Start(string program, IReadOnlyList<string> arguments, ProcessLimits limits);

        /// <summary>
        /// Legt einen neuen, leeren Ordner im Temp-Ordner an (<c>aitri-&lt;guid&gt;</c>), in den ein abgeschotteter Prozess schreiben darf
        /// (<see cref="ProcessLimits.WorkDir"/>); der Aufrufer löscht ihn (<see cref="WorkDirs.Delete"/>). Räumt dabei liegengebliebene
        /// Arbeitsordner auf, die älter als einen Tag sind (<see cref="WorkDirs.RemoveStale"/>). Scheitert das Anlegen:
        /// <see cref="FsException"/>.
        /// </summary>
        string CreateWorkDir();
    }

    /// <summary>
    /// Ein laufender Hilfsprozess mit Grenzen. Überschreitet er die Speichergrenze, wird er sofort beendet (<see cref="MemoryLimitHit"/>),
    /// ebenso nach Ablauf der Zeitgrenze (<see cref="TimeLimitHit"/>). <see cref="IDisposable.Dispose"/> beendet ihn, falls er noch läuft,
    /// und gibt alles frei.
    /// </summary>
    public interface ILimitedProcess : IDisposable
    {
        /// <summary>Nummer des Prozesses beim Betriebssystem.</summary>
        int Id { get; }

        /// <summary>Standardeingabe des Prozesses (schließen = Ende der Eingabe).</summary>
        Stream Input { get; }

        /// <summary>Standardausgabe des Prozesses; endet, wenn er sie schließt oder beendet wird.</summary>
        Stream Output { get; }

        /// <summary>Hat der Prozess die Speichergrenze erreicht? Er wurde dann sofort beendet.</summary>
        bool MemoryLimitHit { get; }

        /// <summary>Ist die Zeitgrenze (<see cref="ProcessLimits.MaxRunTime"/>) abgelaufen, bevor er fertig war? Er wurde dann beendet.</summary>
        bool TimeLimitHit { get; }

        /// <summary>Wartet, bis der Prozess beendet ist, und liefert seinen Exit-Code.</summary>
        Task<int> WaitForExitAsync(CancellationToken ct);

        /// <summary>Beendet den Prozess (und alles, was er gestartet hat) sofort, ohne zu warten; darf von jedem Thread aus aufgerufen werden.</summary>
        void Kill();
    }
}
