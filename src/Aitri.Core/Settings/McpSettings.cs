using System.Collections.Generic;
using System.Linq;

namespace Aitri
{
    /// <summary>Was ein KI-Programm in einem freigegebenen Ordner darf: nur lesen (Vorgabe) oder lesen und Pläne vorschlagen.</summary>
    public enum McpAccess { Read, Propose }

    /// <summary>Ein freigegebener Ordner für KI-Programme (Konzept 5.6.1): Pfad, Anzeigename und Rechte.</summary>
    public sealed class McpShare
    {
        public string Path = "";
        public string Name = "";
        public McpAccess Access = McpAccess.Read;
    }

    /// <summary>
    /// Einstellungen des MCP-Servers (Konzept 5.6.1) in &lt;Einstellungsort&gt;\mcp.json – gespeichert wie alle Einstellungen über
    /// <see cref="SettingsStore"/> (atomar, Aufzählungen als Text, fehlende Felder → Vorgabe). Vorgaben: Server aus, keine Freigaben, keine
    /// Belegdaten, kein Mandant; eigene Übersichten über MCP an (wirkt nur mit freigegebenen Belegdaten). Der MCP-Server liest sie nur, er
    /// ändert sie nie.
    /// </summary>
    public sealed class McpSettings
    {
        public const string FileName = @"mcp.json";

        /// <summary>„MCP-Server erlauben“.</summary>
        public bool Enabled;

        /// <summary>Der Satz beim ersten Einschalten wurde gezeigt.</summary>
        public bool Explained;

        /// <summary>Freigegebene Ordner.</summary>
        public List<McpShare> Shares = [];

        /// <summary>„Belegdaten freigeben“; wirkt erst mit mindestens einem Mandanten in <see cref="Clients"/>.</summary>
        public bool DocsShared;

        /// <summary>Die freigegebenen Mandanten (Vorgabe: keiner).</summary>
        public List<string> Clients = [];

        /// <summary>„Eigene Übersichten über MCP anlegen und ändern lassen“.</summary>
        public bool OverviewsByMcp = true;

        /// <summary>
        /// Die Frage beim Start „Der Eintrag in Claude Desktop zeigt auf eine andere ai.TRI.exe – korrigieren?“ wurde für diese exe mit Nein
        /// beantwortet: für sie wird nicht wieder gefragt (null = noch nie abgelehnt). Nur das Hauptfenster schreibt es, nie der MCP-Server.
        /// </summary>
        public string? ClaudeStaleDeclined;

        /// <summary>Sieht ein KI-Programm Belegdaten: Freigabe an und mindestens ein Mandant.</summary>
        public bool DocsVisible => DocsShared && Clients.Count > 0;

        /// <summary>
        /// Liest mcp.json aus <paramref name="settingsDir"/> ohne etwas zu schreiben (auch keine Sicherung einer kaputten Datei – das tut das
        /// Einstellungsfenster). Fehlt sie, ist sie kaputt oder nicht lesbar: die Vorgaben, also Server aus. Von Hand geleerte Werte (null) werden
        /// wieder Vorgaben.
        /// </summary>
        public static McpSettings Load(string settingsDir)
            => Repair(new SettingsStore(new SettingsPlace(settingsDir, false, false, null)).Load<McpSettings>(FileName));

        /// <summary>Werte, die in einer von Hand bearbeiteten Datei null sein können, wieder auf die Vorgaben setzen.</summary>
        public static McpSettings Repair(McpSettings s)
        {
            s.Shares = (s.Shares ?? []).Where(x => x != null).ToList();
            foreach (McpShare share in s.Shares)
            {
                share.Path ??= "";
                share.Name ??= "";
                if (!System.Enum.IsDefined(share.Access)) share.Access = McpAccess.Read;   // Zahl statt Text: nie mehr Rechte als „nur lesen“
            }
            s.Clients = (s.Clients ?? []).Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
            return s;
        }
    }
}
