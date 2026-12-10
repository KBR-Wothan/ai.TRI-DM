namespace Aitri
{
    /// <summary>Anbindung ans Betriebssystem, die weder Dateien noch Hilfsprogramme betrifft (Autostart, Netzpfade, Konsole).</summary>
    public interface ISystemIntegration
    {
        /// <summary>Pfad auf einem verbundenen Netzlaufwerk als UNC-Pfad (\\server\freigabe\…); jeder andere Pfad unverändert.</summary>
        string ToUncPath(string path);

        /// <summary>Gibt es für den Namen einen Autostart-Eintrag des angemeldeten Benutzers?</summary>
        bool GetAutostart(string entryName);

        /// <summary>Legt den Autostart-Eintrag an bzw. ersetzt ihn; null entfernt ihn (ein fehlender Eintrag ist kein Fehler).</summary>
        void SetAutostart(string entryName, string? commandLine);

        /// <summary>Für --job: Ausgabe in die aufrufende Konsole leiten. Ohne aufrufende Konsole geschieht nichts (kein neues Fenster).</summary>
        void AttachParentConsole();
    }
}
