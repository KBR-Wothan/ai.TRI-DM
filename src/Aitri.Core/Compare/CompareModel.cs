using System;
using System.Collections.Generic;

namespace Aitri
{
    /// <summary>
    /// Zustand einer Zeile des Ordnervergleichs (Konzept 5.5). <see cref="Moved"/>: dieselbe Datei an anderem Pfad (gleicher Inhalt per SHA-256)
    /// oder nur in der Schreibweise anders; <see cref="FolderMoved"/>: Ordner umbenannt bzw. verschoben; <see cref="Unreadable"/>: eine Seite ließ
    /// sich hier nicht lesen – Seite und Grund stehen in <see cref="CompareRow.Note"/>, darüber wird nichts behauptet.
    /// </summary>
    public enum CompareState { Equal, LeftNewer, RightNewer, Different, LeftOnly, RightOnly, Moved, FolderMoved, TypeMismatch, Unreadable }

    /// <summary>
    /// Die Optionen eines Vergleichs, fest für einen Lauf. Zeittoleranz 2 s (fest, Konzept 5.2); mit <see cref="IgnoreHourOffset"/> gilt auch
    /// genau eine Stunde Abstand (± 2 s) als gleich (Sommerzeit, FAT). <see cref="Excludes"/>: Muster wie „*.tmp“ auf den Namen von Dateien und
    /// Ordnern (<see cref="WildcardPattern"/>); Ausgeschlossenes wird nicht verglichen und nicht gezeigt.
    /// </summary>
    public sealed record CompareOptions(bool Recursive, bool DetectMoved, bool Content, bool IgnoreHourOffset, IReadOnlyList<string> Excludes)
    {
        public static readonly TimeSpan Tolerance = TimeSpan.FromSeconds(2);

        /// <summary>Die Optionen aus den gemerkten Einstellungen (eigene Kopie der Ausschlüsse).</summary>
        public static CompareOptions From(CompareSettings s)
        {
            ArgumentNullException.ThrowIfNull(s);
            return new CompareOptions(s.Recursive, s.DetectMoved, s.Content, s.IgnoreHourOffset,
                s.Excludes == null ? Array.Empty<string>() : s.Excludes.ToArray());
        }
    }

    /// <summary>
    /// Eine Zeile des Vergleichs. <see cref="Left"/>/<see cref="Right"/>: Pfade relativ zur jeweiligen Seite (in deren Schreibweise), null, wo die
    /// Seite nichts hat. <see cref="Note"/>: übersetzter Hinweis („Duplikat von …“, Lesefehler mit Seite und Grund). <see cref="Children"/>: nur bei
    /// <see cref="CompareState.FolderMoved"/> (die Abweichungen im umbenannten Ordner) und bei einseitigen Ordnern (ihr Inhalt), sonst leer.
    /// </summary>
    public sealed record CompareRow(CompareState State, string? Left, string? Right, FileEntry? LeftEntry, FileEntry? RightEntry, bool IsFolder,
        string? Note, IReadOnlyList<CompareRow> Children);
}
