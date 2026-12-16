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

    /// <summary>
    /// Einstellungen der Suche (Konzept 5.2, Gruppe „Suche“): die Suchorte, ob versteckte und Systemordner übersprungen werden (gilt für Index,
    /// Suche ohne Index und flache Ansicht) und ob der einmalige Hinweis auf die Archivordner der Belegeingang-Jobs schon kam. Der Index selbst
    /// steht nie hier (eigener Ordner <c>Index\</c>).
    /// </summary>
    public sealed class SearchSettings
    {
        public List<SearchLocation> Locations = [];
        /// <summary>Versteckte und Systemordner (auch Papierkörbe) überspringen; Vorgabe an.</summary>
        public bool SkipHidden = true;
        /// <summary>Der Hinweis „Archivordner als Suchort?“ wurde schon gezeigt (er kommt nur einmal).</summary>
        public bool ArchiveHintShown;
        /// <summary>
        /// S4-R28 (2): Namenssuchen ohne Index darf Everything beantworten, wenn es läuft (dann gelten dessen eigene Ausschlüsse); aus: Everything
        /// wird nie gefragt, die Orte werden selbst durchlaufen. Vorgabe an.
        /// </summary>
        public bool UseEverything = true;

        /// <summary>Unabhängige Kopie samt der Suchorte und ihrer Ausschlüsse.</summary>
        public SearchSettings Clone()
        {
            var c = (SearchSettings)MemberwiseClone();
            c.Locations = Locations == null ? [] : Locations.ConvertAll(l => l?.Clone()!);
            return c;
        }
    }

    /// <summary>Ein Suchort: Ordner (voller Pfad), der samt Unterordnern indiziert wird, und darunter ausgeschlossene Ordner (volle Pfade).</summary>
    public sealed class SearchLocation
    {
        public string Path = "";
        public List<string> Excluded = [];

        public SearchLocation Clone()
        {
            var c = (SearchLocation)MemberwiseClone();
            c.Excluded = Excluded == null ? [] : new List<string>(Excluded);
            return c;
        }
    }

    /// <summary>
    /// Vorgaben des Ordnervergleichs (Konzept 5.5), gemerkt, sobald der Nutzer sie im Vergleich ändert: rekursiv, Verschobene erkennen, Inhalt
    /// vergleichen (SHA-256), eine Stunde Zeitversatz ignorieren und die Ausschlüsse (Muster auf Namen von Dateien und Ordnern).
    /// </summary>
    public sealed class CompareSettings
    {
        public bool Recursive = true, DetectMoved = true, Content, IgnoreHourOffset;
        public List<string> Excludes = [@"Thumbs.db", @"desktop.ini", @"~$*"];

        /// <summary>Unabhängige Kopie samt der Ausschlüsse.</summary>
        public CompareSettings Clone()
        {
            var c = (CompareSettings)MemberwiseClone();
            c.Excludes = Excludes == null ? [] : new List<string>(Excludes);
            return c;
        }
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
        /// <summary>
        /// Beim Start höchstens einmal am Tag auf GitHub nach einer neueren Version fragen (nur der Hinweis; installiert wird nur auf Klick).
        /// Fehlt in einer alten settings.json: an.
        /// </summary>
        public bool UpdateCheckDaily = true;
        /// <summary>Suche, Index und flache Ansicht (Stand 4; fehlt in einer alten settings.json: Vorgaben).</summary>
        public SearchSettings Search = new();
        /// <summary>Ordnervergleich (Stand 4; fehlt in einer alten settings.json: Vorgaben).</summary>
        public CompareSettings Compare = new();
        /// <summary>Shell für „In Terminal öffnen“ und die Befehlszeile (fehlt in einer alten settings.json: wie bisher).</summary>
        public TerminalSettings Terminal = new();

        /// <summary>Unabhängige Kopie (z. B. zum Speichern im Hintergrund, während die Oberfläche weiter ändert).</summary>
        public AppSettings Clone()
        {
            var c = (AppSettings)MemberwiseClone();
            c.Columns = new List<string>(Columns);
            c.ListColumns = new List<string>(ListColumns);
            c.Copy = Copy.Clone();
            c.Tools = Tools.Clone();
            c.Search = Search?.Clone() ?? new SearchSettings();
            c.Compare = Compare?.Clone() ?? new CompareSettings();
            c.Terminal = Terminal?.Clone() ?? new TerminalSettings();
            return c;
        }
    }
}