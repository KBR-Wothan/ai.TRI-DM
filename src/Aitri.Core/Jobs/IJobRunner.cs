using System;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Wodurch ein Lauf ausgelöst wurde (Konzept 5.1 „Auslöser“): Knopf/Befehl, Zeitplan, Programmstart, Anmeldung, Kommandozeile, Anstecken
    /// eines Laufwerks. Neue Werte nur am Ende.
    /// </summary>
    public enum RunReason { Manual, Schedule, AppStart, Logon, CommandLine, DriveArrived }

    /// <summary>Texte zu <see cref="RunReason"/>.</summary>
    public static class RunReasons
    {
        /// <summary>Der Auslöser für Protokolle (übersetzt): „nach Zeitplan“, „von Hand“ …</summary>
        public static string Text(this RunReason r) => r switch
        {
            RunReason.Schedule => L.T("nach Zeitplan"),
            RunReason.AppStart => L.T("beim Programmstart"),
            RunReason.Logon => L.T("bei der Anmeldung"),
            RunReason.CommandLine => L.T("über die Kommandozeile"),
            RunReason.DriveArrived => L.T("beim Anstecken"),
            _ => L.T("von Hand"),
        };
    }

    /// <summary>
    /// Ergebnis eines Laufs. Rückgabewerte von <c>--job</c>: <see cref="Done"/> 0, <see cref="DoneWithErrors"/> 1, <see cref="KiSkipped"/> 4,
    /// <see cref="Busy"/> 3, <see cref="Failed"/> 1, <see cref="InvalidJob"/> 2.
    /// <list type="bullet">
    /// <item><see cref="Done"/>: alles erledigt (auch: nichts zu tun).</item>
    /// <item><see cref="DoneWithErrors"/>: gelaufen, aber etwas ging nicht (Fehlerordner, Texterkennung, Vorschlag, Ablage, Werkzeuge fehlen).</item>
    /// <item><see cref="KiSkipped"/>: die Benennung (Schritt 4) entfiel ganz oder teilweise – kein Anbieter, Zustimmung fehlt, Monatslimit,
    /// Verbrauchsdatei beschädigt, Archiv nicht erreichbar; die Dateien warten im Transferordner.</item>
    /// <item><see cref="Busy"/>: der Job läuft schon (Laufsperre); nichts getan.</item>
    /// <item><see cref="Failed"/>: der Lauf konnte nicht arbeiten (Selbsttest, Ordner widersprechen sich, unerwarteter Fehler).</item>
    /// <item><see cref="InvalidJob"/>: der Job ist so nicht lauffähig (falsche Art, Pflichtangaben fehlen); nichts getan.</item>
    /// </list>
    /// </summary>
    public enum RunOutcome { Done, DoneWithErrors, KiSkipped, Busy, Failed, InvalidJob }

    /// <summary>
    /// Führt einen Job einer Art einmal aus (Konzept 5.1). <see cref="Kind"/>: die Art, wie sie in der Job-Datei unter „art“ steht. Ein Lauf
    /// arbeitet mit einer Kopie der Einstellungen vom Beginn; Änderungen gelten ab dem nächsten Lauf. Läuft nie auf dem UI-Thread.
    /// </summary>
    public interface IJobRunner
    {
        string Kind { get; }

        Task<RunResult> RunAsync(JobDefinition job, RunReason reason, CancellationToken ct);

        /// <summary>
        /// Ein Lauf mit Optionen (Probelauf, Abgleichlauf, ein Ziel) und Fortschritt. Vorgabe für Ausführungen ohne diese Form: die Vorgabe
        /// (<see cref="JobRunOptions.IsDefault"/>) läuft wie <see cref="RunAsync(JobDefinition, RunReason, CancellationToken)"/> (ohne
        /// Fortschritt), jede andere Option ist <see cref="RunOutcome.InvalidJob"/> ohne Lauf.
        /// </summary>
        Task<RunResult> RunAsync(JobDefinition job, RunReason reason, JobRunOptions options, IProgress<JobRunProgress>? progress, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(job);
            ArgumentNullException.ThrowIfNull(options);
            if (options.IsDefault) return RunAsync(job, reason, ct);
            return Task.FromResult(new RunResult(RunOutcome.InvalidJob, 0, 0, 0, 0, 0, 0, 0, 0m,
                L.F("Für „{0}“ gibt es keinen Probelauf, Abgleichlauf oder Lauf eines einzelnen Ziels.", job.Name), null, Targets: []));
        }
    }
}
