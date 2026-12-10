using System;
using System.Collections.Generic;

namespace Aitri
{
    public enum UndoStepKind { Renamed, Moved, Copied, Created, Recycled }

    /// <summary>
    /// Ein Schritt einer Aktion. Renamed/Moved: From→To (Rücknahme To→From); Copied/Created: To = angelegter Eintrag
    /// (Rücknahme: in den Papierkorb); Recycled: From = Originalpfad (Rücknahme: aus dem Papierkorb an From).
    /// </summary>
    public sealed record UndoStep(UndoStepKind Kind, string From, string To, FileStamp? Stamp, DateTime? RecycledUtc = null);

    /// <summary>Eine zusammengesetzte, als Ganzes rückgängig zu machende Aktion. Origin z. B. „Benutzer“ oder ein Jobname.</summary>
    public sealed record UndoAction(Guid Id, DateTime TimeUtc, string Title, string Origin, IReadOnlyList<UndoStep> Steps);
}
