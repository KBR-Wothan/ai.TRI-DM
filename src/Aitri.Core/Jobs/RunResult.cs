namespace Aitri
{
    /// <summary>
    /// Was ein Lauf erreicht hat. <see cref="ToTransfer"/>: Scans, die in den Transferordner kamen; <see cref="Proposed"/>: neue Vorschläge der
    /// KI; <see cref="AutoFiled"/>: automatisch abgelegte Belege; <see cref="Errors"/>: was in diesem Lauf scheiterte (Fehlerordner, Fehlversuch
    /// der Texterkennung, Vorschlag oder Ablage nicht gelungen); <see cref="Waiting"/>: Dateien, die auf einen späteren Lauf warten (im Eingang
    /// liegen geblieben oder im Transferordner noch ohne Vorschlag). Verbrauch der KI in Tokens und geschätzten Kosten (USD; null, wenn für ein
    /// Modell kein Preis bekannt ist). <see cref="Summary"/>: übersetzte Zusammenfassung für Meldung und Kommandozeile; <see cref="LogPath"/>:
    /// das Protokoll des Laufs (null, wenn der Lauf gar nicht begonnen hat). <see cref="InputUnreachable"/>: der Eingang war nicht erreichbar
    /// (Netzlaufwerk noch nicht verbunden, Ordner fehlt) – der Lauf zählt nicht als Termin; der Zeitplaner versucht es bald erneut.
    /// </summary>
    public sealed record RunResult(RunOutcome Outcome, int ToTransfer, int Proposed, int AutoFiled, int Errors, int Waiting,
        long InputTokens, long OutputTokens, decimal? CostUsd, string Summary, string? LogPath, bool InputUnreachable = false);
}
