using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>Grenzen eines Hilfsprozesses: Speicher (Commit) in Byte, den er höchstens belegen darf.</summary>
    public sealed record ProcessLimits(long MaxMemoryBytes);

    /// <summary>
    /// Startet Hilfsprogramme mit Grenzen, z. B. das Lesen von Dokumenten in einem eigenen Prozess (Windows: Job Object mit Speichergrenze,
    /// das den Prozess beim Schließen beendet; macOS/Linux später: setrlimit).
    /// </summary>
    public interface IProcessLauncher
    {
        /// <summary>
        /// Startet <paramref name="program"/> ohne Fenster, mit umgeleiteter Ein- und Ausgabe (die Fehlerausgabe wird gelesen und verworfen),
        /// Arbeitsordner = Ordner des Programms. Die Grenzen gelten spätestens bei der Rückkehr – das Programm bekommt seine Arbeit deshalb
        /// erst danach (über <see cref="ILimitedProcess.Input"/>). Lässt sich das Programm nicht starten oder nicht begrenzen:
        /// <see cref="IOException"/> bzw. die Ausnahme des Systems (z. B. <see cref="System.ComponentModel.Win32Exception"/>), dann läuft nichts.
        /// </summary>
        ILimitedProcess Start(string program, IReadOnlyList<string> arguments, ProcessLimits limits);
    }

    /// <summary>
    /// Ein laufender Hilfsprozess mit Grenzen. Überschreitet er die Speichergrenze, wird er sofort beendet (<see cref="MemoryLimitHit"/>).
    /// <see cref="IDisposable.Dispose"/> beendet ihn, falls er noch läuft, und gibt alles frei.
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

        /// <summary>Wartet, bis der Prozess beendet ist, und liefert seinen Exit-Code.</summary>
        Task<int> WaitForExitAsync(CancellationToken ct);

        /// <summary>Beendet den Prozess (und alles, was er gestartet hat) sofort, ohne zu warten; darf von jedem Thread aus aufgerufen werden.</summary>
        void Kill();
    }
}
