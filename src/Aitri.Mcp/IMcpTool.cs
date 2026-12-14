using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Ein Aufruf eines Werkzeugs: das Programm (Name aus der Anmeldung), die eben gelesenen Einstellungen und der Abbruch (Ende der Verbindung,
    /// <c>notifications/cancelled</c>, Zeitgrenze).
    /// </summary>
    public sealed record McpCall(string Client, McpSettings Settings, CancellationToken Ct);

    /// <summary>
    /// Was ein Werkzeug liefert: das Ergebnis (ein JSON-Objekt; bei einem Werkzeugfehler auch nur ein Text), ob es ein Werkzeugfehler ist, und den
    /// Eintrag für den Verlauf (ohne Inhalte; Zeit, Programm, Werkzeug und Dauer setzt die Sitzung).
    /// </summary>
    public sealed record ToolOutcome(JsonNode Result, bool IsError, McpLogEntry Log);

    /// <summary>
    /// Ein Werkzeug des MCP-Servers. Name, Beschreibung und Schema auf Englisch (Konvention bei MCP); jede Beschreibung enthält
    /// <see cref="McpProtocol.DataNotInstructions"/>. <see cref="NeedsDocs"/>: erscheint nur mit freigegebenen Belegdaten (mindestens ein
    /// Mandant). <see cref="Changes"/>: schlägt nur Pläne vor (nie eine Änderung selbst) – ohne die Zeitgrenze lesender Werkzeuge.
    /// <see cref="CallAsync"/> läuft auf einem Thread des Pools; Ausnahmen werden zum Werkzeugfehler.
    /// </summary>
    public interface IMcpTool
    {
        string Name { get; }
        string Description { get; }
        JsonObject InputSchema { get; }
        bool NeedsDocs { get; }
        bool Changes { get; }
        Task<ToolOutcome> CallAsync(JsonElement args, McpCall call);
    }

    /// <summary>
    /// Gastgeber der Sitzungen (im Infobereich-Prozess): liest die Einstellungen (vor jeder Anfrage; darf über den Zeitstempel zwischenspeichern),
    /// liefert alle Werkzeuge (die Sitzung blendet nach den Einstellungen aus) und den Verlauf.
    /// </summary>
    public interface IMcpHost
    {
        McpSettings LoadSettings();
        IReadOnlyList<IMcpTool> Tools(McpSettings s);
        McpHistory History { get; }
    }
}
