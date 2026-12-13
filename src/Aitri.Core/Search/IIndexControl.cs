using System;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Stand des Index für die Statuszeile: <paramref name="Running"/> = Ordner werden gelesen oder Dokumenttext wird gelesen;
    /// <paramref name="Done"/> von <paramref name="Total"/> Dokumenten dieses Durchgangs haben ihren Text; <paramref name="Root"/>: der Suchort, an
    /// dem gerade gearbeitet wird. <paramref name="Problem"/> (übersetzt): warum gerade kein Text gelesen wird (z. B. der Leseprozess lässt sich
    /// nicht starten) – die Dokumente bleiben zu lesen, der nächste Abgleich versucht es wieder.
    /// </summary>
    public sealed record IndexProgress(bool Running, bool Paused, int Done, int Total, string? Root, string? Problem = null)
    {
        public static readonly IndexProgress Idle = new(false, false, 0, 0, null);
    }

    /// <summary>
    /// Der Suchindex dieses Fensters (Konzept 5.2): nur ein Prozess schreibt (Erstaufbau, Überwachung, Abgleich), weitere Fenster lesen und
    /// übernehmen das Schreiben, sobald das erste endet. <see cref="Index"/> kann wechseln (Übernahme, Beschädigung, Löschen): Benutzer holen ihn je
    /// Lauf neu (F1). Ereignisse kommen aus Hintergrundthreads.
    /// </summary>
    public interface IIndexControl
    {
        /// <summary>Wo der Index liegt; null, solange der Ort beim Start noch bestimmt wird (im Hintergrund, F10). Gibt es auch ohne Index.</summary>
        IndexPlace? Place { get; }

        /// <summary>Der Index zum Lesen; null = (noch) keiner – dann wird ohne Index gesucht.</summary>
        ISearchIndex? Index { get; }

        /// <summary>Der erste Versuch, den Index zu öffnen, ist abgeschlossen (bis dahin ist <see cref="IsWriter"/> noch offen).</summary>
        bool Ready { get; }

        /// <summary>Dieses Fenster pflegt den Index (hält die Schreibsperre); sonst liest es nur.</summary>
        bool IsWriter { get; }

        /// <summary>
        /// Warum dieses Fenster keinen Index hat (übersetzt), wenn er sich nicht anlegen, öffnen oder lesen ließ – nicht, weil ein anderes Fenster
        /// schreibt; null, wenn nichts gescheitert ist.
        /// </summary>
        string? Failure { get; }

        IndexProgress Progress { get; }

        /// <summary><see cref="Index"/>, <see cref="IsWriter"/> oder <see cref="Progress"/> haben sich geändert (aus beliebigem Thread).</summary>
        event Action? Changed;

        /// <summary>Gleicht alle Suchorte jetzt ab (wie alle 15 Minuten); fertig, wenn Ordner und Dokumenttexte durch sind.</summary>
        Task UpdateNowAsync();

        /// <summary>Hält das Lesen von Dokumenttext an (laufende Dateien werden fertig gelesen) bzw. setzt es fort.</summary>
        void Pause();

        void Resume();

        /// <summary>
        /// Nimmt einen Suchort in den Index auf (bzw. übernimmt geänderte Ausschlüsse) und beginnt den Erstaufbau im Hintergrund; fertig, sobald er
        /// angelegt ist. Der Suchort muss <b>vorher</b> in den Einstellungen stehen – sie sind maßgeblich (F21), es gelten Pfad und Ausschlüsse von
        /// dort; sonst <see cref="System.InvalidOperationException"/> mit Grund, und nichts ändert sich.
        /// </summary>
        Task AddLocationAsync(SearchLocation l);

        /// <summary>Entfernt einen Suchort samt seiner Einträge und der erkannten Texte, die nur er benutzt.</summary>
        Task RemoveLocationAsync(string path);

        /// <summary>
        /// Löscht den Index eines Suchorts (<paramref name="location"/>) bzw. den ganzen (null) samt erkannter Texte; Suchorte, die in den
        /// Einstellungen stehen, werden danach neu aufgebaut.
        /// </summary>
        Task DeleteIndexAsync(string? location);
    }
}
