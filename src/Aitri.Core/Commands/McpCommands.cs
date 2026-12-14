namespace Aitri
{
    /// <summary>
    /// Die Befehle des MCP-Servers (Konzept 5.6.1, 5.6.7) – nur in der Befehlspalette, ohne Taste: „KI-Programme (MCP)“ öffnet die Einstellungen
    /// (Freigaben, Belegdaten je Mandant, Claude Desktop eintragen), „MCP-Verlauf“ das Verlauf-Fenster. Beide auch über die Gruppe
    /// „KI-Programme (MCP)“ im Einstellungsfenster.
    /// </summary>
    public static class McpCommands
    {
        public const string SettingsId = @"mcp.settings", HistoryId = @"mcp.history";

        /// <summary>Die Gruppe im Einstellungsfenster.</summary>
        public const string SettingsGroup = @"mcp";

        const string AppCat = "Programm";
        const string Keywords = "mcp claude desktop claude code ki-programm freigabe verlauf protokoll";

        public static void Register(CommandRegistry r)
        {
            r.Add(new CommandDef(SettingsId, "KI-Programme (MCP)", AppCat, Keywords: Keywords), _ => true, c => c.Ui.ShowMcpSettingsAsync());
            r.Add(new CommandDef(HistoryId, "MCP-Verlauf", AppCat, Keywords: Keywords), _ => true, c => c.Ui.ShowMcpHistoryAsync());
        }
    }
}
