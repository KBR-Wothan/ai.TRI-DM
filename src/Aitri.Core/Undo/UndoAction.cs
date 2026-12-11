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

    /// <summary>
    /// Neuer Stempel und neue Zusammenfassung eines Ordner-Schritts (Nummer <see cref="Index"/> in <see cref="UndoAction.Steps"/>) nach einer
    /// nur teilweise gelungenen Rücknahme: so ist der Ordner jetzt, nachdem schon Einträge aus ihm zurückgeholt wurden. Steht in der Zeile
    /// „undoneSteps“ (<see cref="UndoJournal.MarkStepsUndone(Guid, IEnumerable{int}, IReadOnlyList{UndoStepStamp})"/>); ein fehlender Teil
    /// (null) lässt den bisherigen stehen.
    /// </summary>
    public sealed record UndoStepStamp(
        [property: JsonPropertyName(@"index")] int Index,
        [property: JsonPropertyName(@"stamp"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FileStamp? Stamp,
        [property: JsonPropertyName(@"tree"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TreeStamp? Tree);

    /// <summary>Eine zusammengesetzte, als Ganzes rückgängig zu machende Aktion. Origin z. B. „Benutzer“ oder ein Jobname.</summary>
    public sealed record UndoAction(Guid Id, DateTime TimeUtc, string Title, string Origin, IReadOnlyList<UndoStep> Steps)
    {
        /// <summary>
        /// Nummern (aufsteigend) der Schritte, die eine frühere, nicht ganz gelungene Rücknahme schon zurückgenommen hat. Setzt das Journal beim
        /// Lesen (<see cref="UndoJournal.MarkStepsUndone(Guid, IEnumerable{int}, IReadOnlyList{UndoStepStamp})"/>); gehört nicht in die
        /// gespeicherte Aktion selbst.
        /// </summary>
        [JsonIgnore]
        public IReadOnlyList<int> UndoneSteps { get; init; } = Array.Empty<int>();
    }
}
