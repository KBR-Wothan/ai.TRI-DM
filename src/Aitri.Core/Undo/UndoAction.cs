using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Aitri
{
    public enum UndoStepKind { Renamed, Moved, Copied, Created, Recycled }

    /// <summary>
    /// Ein Schritt einer Aktion. Renamed/Moved: From→To (Rücknahme To→From); Copied/Created: To = angelegter Eintrag
    /// (Rücknahme: in den Papierkorb); Recycled: From = Originalpfad (Rücknahme: aus dem Papierkorb an From).
    /// <paramref name="Tree"/>: bei einem Ordner (Copied, Created, Moved) die Zusammenfassung seines Inhalts beim Abschluss der Aktion
    /// (<see cref="UndoRecorder.Commit()"/>); fehlt bei Dateien und in älteren Zeilen (wird dann auch nicht geschrieben).
    /// </summary>
    public sealed record UndoStep(UndoStepKind Kind, string From, string To, FileStamp? Stamp, DateTime? RecycledUtc = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TreeStamp? Tree = null);

    /// <summary>Eine zusammengesetzte, als Ganzes rückgängig zu machende Aktion. Origin z. B. „Benutzer“ oder ein Jobname.</summary>
    public sealed record UndoAction(Guid Id, DateTime TimeUtc, string Title, string Origin, IReadOnlyList<UndoStep> Steps)
    {
        /// <summary>
        /// Nummern (aufsteigend) der Schritte, die eine frühere, nicht ganz gelungene Rücknahme schon zurückgenommen hat. Setzt das Journal beim
        /// Lesen (<see cref="UndoJournal.MarkStepsUndone"/>); gehört nicht in die gespeicherte Aktion selbst.
        /// </summary>
        [JsonIgnore]
        public IReadOnlyList<int> UndoneSteps { get; init; } = Array.Empty<int>();
    }
}
