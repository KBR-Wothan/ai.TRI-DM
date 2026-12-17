using System;
using System.Collections.Generic;

namespace Aitri
{
    /// <summary>
    /// Ein Stand eines verschlüsselten Ziels (restic-Snapshot) für „Wiederherstellen“ (Spec 4.9): volle Kennung, Zeit (UTC), Rechner, auf dem er
    /// entstand, und die gesicherten Pfade, wie restic sie nennt. Hier im Kern, damit Dialog und Schnittstelle ohne den Sicherungskern auskommen.
    /// </summary>
    public sealed record SnapshotInfo(string Id, DateTime TimeUtc, string Host, IReadOnlyList<string> Paths)
    {
        /// <summary>Die ersten 8 Zeichen der Kennung (wie restic sie kurz zeigt).</summary>
        public string ShortId => Id.Length > 8 ? Id[..8] : Id;
    }
}
