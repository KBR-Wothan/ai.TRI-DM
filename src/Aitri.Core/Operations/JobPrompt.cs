using System.Collections.Generic;
using System.Threading.Tasks;

namespace Aitri
{
    public enum ConflictChoice { Overwrite, Skip, Rename, OverwriteIfNewer }

    /// <summary>
    /// Ziel existiert schon. <c>SameFile</c>: Ziel und Quelle sind derselbe Pfad (Kopie in den eigenen Ordner) – dann bietet
    /// die Oberfläche nur Überspringen und Umbenennen an; der Auftrag wertet Überschreiben dort als Umbenennen.
    /// </summary>
    public sealed record ConflictInfo(string SourcePath, string TargetPath, FileEntry Source, FileEntry Target, bool SameFile);

    /// <summary>
    /// Antwort auf einen Konflikt. <c>ForAll</c> gilt für den Rest dieses Auftrags. <c>NewName</c> nur bei Rename:
    /// null = freien Namen „Name (2).ext“ vorschlagen (<see cref="OpChecks.FreeName"/>); bei ForAll wird für jede weitere Datei vorgeschlagen.
    /// </summary>
    public sealed record ConflictAnswer(ConflictChoice Choice, bool ForAll, string? NewName = null);

    /// <summary>
    /// Fehler bei einer Datei. <c>LockedBy</c>: Programme, die die Datei sperren (nur bei InUse, sonst leer). Message ist übersetzt.
    /// <c>Detail</c>: Zusatzangabe, etwa der gescheiterte Schritt beim Kopieren (<see cref="FsException.Detail"/>); null = keine.
    /// </summary>
    public sealed record ErrorInfo(string Path, FsError Error, string Message, IReadOnlyList<string> LockedBy, string? Detail = null);

    /// <summary>SkipAll überspringt auch alle weiteren Fehler dieses Auftrags; Abort beendet den Auftrag als Failed.</summary>
    public enum ErrorAnswer { Retry, Skip, SkipAll, Abort }

    /// <summary>
    /// Rückfragen eines Auftrags an den Nutzer. Implementiert von der Oberfläche (die selbst auf ihren Thread wechselt),
    /// in Tests von einem Ersatz. Eine Rückfrage hält nur ihren Auftrag an.
    /// </summary>
    public interface IJobPrompt
    {
        Task<ConflictAnswer> AskConflictAsync(Job j, ConflictInfo c);
        Task<ErrorAnswer> AskErrorAsync(Job j, ErrorInfo e);

        /// <summary>Am Ziel fehlen <paramref name="missingBytes"/> Byte. True = trotzdem beginnen.</summary>
        Task<bool> AskLowSpaceAsync(Job j, long missingBytes);

        /// <summary>
        /// Eine Ja/Nein-Frage vor dem Start (z. B. „zip-Bombe“ beim Entpacken); Standard ist Nein. True = <see cref="JobQuestion.Yes"/>.
        /// Wer sie nicht stellen kann, antwortet Nein.
        /// </summary>
        Task<bool> AskYesNoAsync(Job j, JobQuestion q) => Task.FromResult(false);
    }

    /// <summary>Eine Ja/Nein-Frage eines Auftrags (<see cref="IJobPrompt.AskYesNoAsync"/>); alle Texte übersetzt, "_" vor der Zugriffstaste der Knöpfe.</summary>
    public sealed record JobQuestion(string Heading, string Message, string Yes, string No);
}
