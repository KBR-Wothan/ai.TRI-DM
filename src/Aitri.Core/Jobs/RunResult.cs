using System.Collections.Generic;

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
    /// <see cref="Targets"/>: Ergebnis je Ziel (Läufe mit Zielen, z. B. Spiegeln); null bei Ausführungen ohne Ziele und bei Antworten eines
    /// älteren Infobereichs, leer, wenn der Lauf vor dem ersten Ziel endete.
    /// </summary>
    public sealed record RunResult(RunOutcome Outcome, int ToTransfer, int Proposed, int AutoFiled, int Errors, int Waiting,
        long InputTokens, long OutputTokens, decimal? CostUsd, string Summary, string? LogPath, bool InputUnreachable = false,
        IReadOnlyList<TargetResult>? Targets = null);

    /// <summary>
    /// Ergebnis eines Ziels (Spec 4.1): <see cref="Ok"/>, <see cref="Warnings"/> (gelaufen, mit Hinweisen), <see cref="Failed"/> (gescheitert,
    /// auch: Ziel in einer Quelle oder ineinander mit einem anderen Ziel), <see cref="Unreachable"/>, <see cref="AuthExpired"/>,
    /// <see cref="AuthMissing"/>, <see cref="QuotaFull"/>, <see cref="Blocked"/>, <see cref="AlreadyRunning"/>, <see cref="NotConfirmed"/>
    /// (ohne Bestätigung nicht gelaufen), <see cref="Cancelled"/>; nur verschlüsselte Ziele: <see cref="PasswordMissing"/> (Kennwort fehlt, ist
    /// auf diesem Rechner nicht lesbar oder passt nicht – restic wurde dann nicht gestartet bzw. öffnete die Sicherung nicht),
    /// <see cref="RepoMismatch"/> (am Ziel fehlt die gebundene Sicherung oder dort liegt eine andere; nie still neu angelegt). Neue Werte nur
    /// am Ende (der Kanal überträgt die Namen).
    /// </summary>
    public enum TargetOutcome { Ok, Warnings, Failed, Unreachable, AuthExpired, AuthMissing, QuotaFull, Blocked, AlreadyRunning, NotConfirmed, Cancelled,
        PasswordMissing, RepoMismatch }

    /// <summary>
    /// Ergebnis eines Laufs für ein Ziel: Id und Name des Ziels, Ergebnis, Zahl der neuen, geänderten, gelöschten und korrigierten Dateien,
    /// übertragene Bytes, Einzelheiten (übersetzt), Protokoll des Ziels (null = keins).
    /// <see cref="PlannedDeletes"/>: nur im Probelauf, was gelöscht würde (höchstens 20 Einträge; <see cref="Deleted"/> zählt dann alle).
    /// <see cref="Fingerprint"/>: der Stand von Job und Ziel, den der Lauf las (für die Bestätigung nach einem Probelauf). <see cref="Plan"/>: nur
    /// im Probelauf, die Zeilen für seine Anzeige (Fehler und Warnungen, dann die geplanten Änderungen). Diese drei gehen nie über den Kanal.
    /// </summary>
    public sealed record TargetResult(string TargetId, string TargetName, TargetOutcome Outcome, int New, int Changed, int Deleted,
        int Corrected, long Bytes, string Detail, string? LogPath, IReadOnlyList<string>? PlannedDeletes = null, string? Fingerprint = null,
        IReadOnlyList<string>? Plan = null);
}
