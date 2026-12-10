namespace Aitri
{
    /// <summary>
    /// Groß-/Kleinschreibung beim Mehrfach-Umbenennen. FirstUpper: im Namen das erste Zeichen groß, der Rest klein; die Endung klein
    /// („rechnung.PDF“ → „Rechnung.pdf“).
    /// </summary>
    public enum CaseMode { Keep, Upper, Lower, FirstUpper }

    /// <summary>
    /// Einstellungen des Mehrfach-Umbenennens (auch als gespeicherte Vorlage, <see cref="RenameTemplateStore"/>). Bausteine der Vorlagen
    /// siehe <see cref="RenamePreview"/>. Zähler: <c>[C]</c> = Start + Position·Schritt, mindestens <see cref="CounterDigits"/> Stellen.
    /// Suchen/Ersetzen wirkt auf den ganzen neuen Namen samt Endung: Teilstring oder .NET-Regex (Ersetzung mit <c>$1</c> …).
    /// Datum/Zeit: .NET-Formate für <c>[D]</c>/<c>[T]</c>.
    /// </summary>
    public sealed class RenameOptions
    {
        public string NameTemplate = "[N]";
        public string ExtTemplate = "[E]";
        public int CounterStart = 1, CounterStep = 1, CounterDigits = 1;
        public string Search = "", Replace = "";
        public bool UseRegex, MatchCase;
        public CaseMode Case;
        public string DateFormat = "yyyy-MM-dd", TimeFormat = "HH-mm-ss";
    }
}
