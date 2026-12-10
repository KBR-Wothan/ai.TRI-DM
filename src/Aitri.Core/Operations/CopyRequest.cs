using System.Collections.Generic;

namespace Aitri
{
    /// <summary>
    /// Was kopiert bzw. verschoben werden soll: vollständige Quellpfade (Dateien und Ordner) in den Zielordner.
    /// <c>StartNow</c>: sofort parallel starten statt hinten in die Reihe.
    /// </summary>
    public sealed record CopyRequest(IReadOnlyList<string> Sources, string TargetDir, CopyDefaults Options, bool Move, bool StartNow);
}
