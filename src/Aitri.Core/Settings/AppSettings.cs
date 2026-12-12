using System.Collections.Generic;

namespace Aitri
{
    public enum ThemeMode { System, Light, Dark }

    /// <summary>Wie markierte Zeilen der Dateiliste aussehen: Akzentfarbe von Windows mit Häkchen (Vorgabe) oder rote Schrift mit Häkchen.</summary>
    public enum MarkStyle { Accent, Red }

    public sealed class CopyDefaults
    {
        public bool Verify;
        public bool KeepTimes = true;
        public bool KeepAttributes = true;
        public bool OnlyNewer;

        /// <summary>Eigene Kopie (ein Auftrag oder Dialog darf sie ändern, ohne die Einstellungen zu ändern).</summary>
        public CopyDefaults Clone() => (CopyDefaults)MemberwiseClone();
    }

    /// <summary>settings.json.</summary>
    public sealed class AppSettings
    {
        /// <summary>"" = nach System.</summary>
        public string Language = "";
        public ThemeMode Theme;
        public string FontFamily = "";
        public double FontSize = 13;
        public bool Compact;
        /// <summary>Darstellung markierter Zeilen (fehlt in einer alten settings.json: Akzentfarbe).</summary>
        public MarkStyle Mark = MarkStyle.Accent;
        /// <summary>Wird vom Befehl view.hidden mitgeführt (siehe CoreCommands).</summary>
        public bool ShowHidden;
        public bool ConfirmRecycle = true;
        public List<string> Columns = ["name", "ext", "size", "modified"];
        /// <summary>Spalten der Listen-Tabs (Suchergebnis, flache Ansicht); „folder“ und „hit“ gibt es nur hier.</summary>
        public List<string> ListColumns = [@"name", @"folder", @"hit", @"size", @"modified"];
        public CopyDefaults Copy = new();
        /// <summary>Externe Betrachter (F3) und Editoren (F4) je Dateityp.</summary>
        public ExternalTools Tools = new();
        /// <summary>
        /// „Infobereich beim Anmelden starten“: der Nutzer will den Autostart-Eintrag; es gibt ihn nur, solange ein Job einen Zeitplan hat
        /// (<see cref="AutostartPolicy"/>). Vorgabe aus – ohne ausdrückliche Wahl kein Eintrag außerhalb des Einstellungsortes.
        /// </summary>
        public bool TrayAtLogon;

        /// <summary>Unabhängige Kopie (z. B. zum Speichern im Hintergrund, während die Oberfläche weiter ändert).</summary>
        public AppSettings Clone()
        {
            var c = (AppSettings)MemberwiseClone();
            c.Columns = new List<string>(Columns);
            c.ListColumns = new List<string>(ListColumns);
            c.Copy = Copy.Clone();
            c.Tools = Tools.Clone();
            return c;
        }
    }
}