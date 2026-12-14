using System.Collections.Generic;

namespace Aitri
{
    /// <summary>
    /// Was kopiert bzw. verschoben werden soll: vollständige Quellpfade (Dateien und Ordner) in den Zielordner.
    /// <c>StartNow</c>: sofort parallel starten statt hinten in die Reihe. <c>RecordUndo</c>: im Rückgängig-Journal aufzeichnen
    /// (Rücknahme-Läufe setzen false, damit das Zurücknehmen selbst keine neue Aktion wird).
    /// <para>
    /// Aus einem Listen-Tab (Konzept 5.1): <c>FromList</c> – der Dialog zeigt den Schalter „Ordnerstruktur beibehalten“ (Vorgabe aus).
    /// <c>TargetSubdirs</c>: je Quelle (gleiche Länge, gleiche Reihenfolge) ihr Unterordner unter <c>TargetDir</c>, relativ ("" = direkt
    /// darin); null = flach, alles direkt in <c>TargetDir</c>. Der Befehl legt die Ordner der Einträge relativ zum Ausgangsordner der Liste
    /// in den Vorschlag, der Dialog gibt sie nur mit eingeschaltetem Schalter zurück. Jeder Unterordner wird vor dem Start geprüft
    /// (<see cref="OpChecks.Validate(CopyRequest, IFileSystem)"/>: nur Ordnernamen, nie hinaus aus dem Ziel).
    /// </para>
    /// </summary>
    public sealed record CopyRequest(IReadOnlyList<string> Sources, string TargetDir, CopyDefaults Options, bool Move, bool StartNow,
        bool RecordUndo = true, IReadOnlyList<string>? TargetSubdirs = null, bool FromList = false)
    {
        /// <summary>Zielordner der Quelle Nummer <paramref name="sourceIndex"/>: <see cref="TargetDir"/>, mit Unterordnern deren für sie darunter.</summary>
        public string TargetFor(int sourceIndex)
            => TargetSubdirs is { } subdirs && subdirs[sourceIndex] is { Length: > 0 } sub ? FsPath.Combine(TargetDir, sub) : TargetDir;

        /// <summary>
        /// Aus einem Listen-Tab: dessen Ausgangsordner (<see cref="ListSource.BaseDir"/>) – der Dialog nennt ihn als Herkunft und nimmt
        /// relative Ziele von dort aus. Null: kein Listen-Tab, bzw. eine Liste über mehrere Orte (dann nur vollständige Ziele).
        /// </summary>
        public string? ListBaseDir { get; init; }

        /// <summary>Art des Listen-Tabs, aus dem der Auftrag kommt (null: kein Listen-Tab) – der Dialog nennt nur bei der flachen Ansicht „und Unterordnern“.</summary>
        public ListKind? FromListKind { get; init; }

        /// <summary>Derselbe Auftrag ohne die Quellen mit diesen Nummern (samt ihren Unterordnern); alles andere bleibt.</summary>
        public CopyRequest Without(IReadOnlyCollection<int> sourceIndices)
        {
            var skip = new HashSet<int>(sourceIndices);
            var sources = new List<string>();
            List<string>? subdirs = TargetSubdirs == null ? null : new List<string>();
            for (int i = 0; i < Sources.Count; i++)
            {
                if (skip.Contains(i)) continue;
                sources.Add(Sources[i]);
                subdirs?.Add(TargetSubdirs![i]);
            }
            return this with { Sources = sources, TargetSubdirs = subdirs };
        }
    }
}
