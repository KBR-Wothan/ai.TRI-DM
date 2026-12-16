using System;
using System.Collections.Generic;

namespace Aitri
{
    /// <summary>
    /// Anbindung ans Betriebssystem, die weder Dateien noch Hilfsprogramme betrifft: Autostart, Netzpfade, Konsole und der Start eines Programms
    /// als eigener Prozess (ai.TRI selbst, z. B. aus dem Infobereich).
    /// </summary>
    public interface ISystemIntegration
    {
        /// <summary>Pfad auf einem verbundenen Netzlaufwerk als UNC-Pfad (\\server\freigabe\…); jeder andere Pfad unverändert.</summary>
        string ToUncPath(string path);

        /// <summary>Gibt es für den Namen einen Autostart-Eintrag des angemeldeten Benutzers? Nicht lesbar: <see cref="FsException"/>.</summary>
        bool GetAutostart(string entryName);

        /// <summary>Legt den Autostart-Eintrag an bzw. ersetzt ihn; null entfernt ihn (ein fehlender Eintrag ist kein Fehler).</summary>
        void SetAutostart(string entryName, string? commandLine);

        /// <summary>
        /// Für --job: Ausgabe in die aufrufende Konsole leiten; vom Aufrufer mitgegebene Ausgaben (z. B. eine Datei) bleiben. Ohne aufrufende
        /// Konsole geschieht nichts (kein neues Fenster).
        /// </summary>
        void AttachParentConsole();

        /// <summary>
        /// Startet <paramref name="program"/> (vollständiger Pfad) mit diesen Argumenten als eigenen Prozess, ohne Shell und ohne zu warten – etwa
        /// ai.TRI selbst mit <c>--inbox "&lt;Job&gt;"</c> aus dem Infobereich. Jedes Argument kommt einzeln beim Programm an (Leerzeichen,
        /// Anführungszeichen). Das neue Programm erbt nichts aus diesem Prozess, insbesondere nicht die Leitungen eines gerade startenden
        /// Hilfsprozesses (Windows: unter derselben Sperre wie <see cref="IProcessLauncher.Start"/>). Lässt es sich nicht starten:
        /// <see cref="FsException"/>. Nicht auf dem UI-Thread.
        /// </summary>
        void StartProgram(string program, IReadOnlyList<string> arguments);

        /// <summary>
        /// Doppelklickzeit des Systems (Mauseinstellung des Nutzers; Windows: GetDoubleClickTime, macOS: NSEvent.doubleClickInterval). Ein Klick
        /// auf den Namen des schon gewählten Eintrags beginnt erst nach dieser Zeit das Umbenennen – ein Doppelklick darin öffnet ihn stattdessen.
        /// Vorgabe 500 ms (die von Windows). Darf auf dem UI-Thread gefragt werden.
        /// </summary>
        TimeSpan DoubleClickTime => TimeSpan.FromMilliseconds(500);
    }
}
