using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace Aitri
{
    /// <summary>Wie das Feld „Name“ gemeint ist: Muster mit <c>*</c>/<c>?</c> (mehrere mit <c>;</c>), Teil des Namens oder regulärer Ausdruck.</summary>
    public enum NameMode { Pattern, Contains, Regex }

    /// <summary>
    /// Wo gesucht wird (Konzept 5.3): im aktuellen Ordner samt Unterordnern, in allen Suchorten der Einstellungen oder in den markierten Ordnern
    /// (je Ordner wie der aktuelle).
    /// </summary>
    public enum SearchWhere { CurrentFolder, AllLocations, MarkedFolders }

    /// <summary>
    /// Eine Suche (Konzept 5.3): <paramref name="Text"/> in der Suchsprache (<see cref="TextQuery"/>; leer = nur nach Namen und Merkmalen),
    /// <paramref name="Name"/> nach <paramref name="NameMode"/> (leer = jeder Name), Größe/Datum/Typ wie der Filter (<paramref name="Criteria"/>,
    /// dieselbe Logik; Typ „Ordner“ = <see cref="FilterCriteria.FoldersOnly"/>), <paramref name="AttributesSet"/>: diese Attribute müssen alle
    /// gesetzt sein. <paramref name="Folders"/>: der aktuelle bzw. die markierten Ordner (bei <see cref="SearchWhere.AllLocations"/> ohne
    /// Bedeutung). <paramref name="UseIndex"/>: „Index verwenden“ (aus = frisch lesen).
    /// </summary>
    public sealed record SearchQuery(string Text, string Name, NameMode NameMode, FilterCriteria? Criteria, FileAttributes AttributesSet,
        SearchWhere Where, IReadOnlyList<string> Folders, bool UseIndex)
    {
        /// <summary>So lange darf ein regulärer Ausdruck je Name rechnen (wie beim Mehrfach-Umbenennen, F39).</summary>
        public static TimeSpan RegexTimeout => PatternFromText.RegexTimeout;

        /// <summary>Warum die Suche so nicht laufen kann (übersetzt), z. B. ein ungültiger regulärer Ausdruck; null = in Ordnung.</summary>
        public string? Validate()
        {
            if (NameMode != NameMode.Regex || string.IsNullOrEmpty(Name)) return null;
            try
            {
                _ = NameRegex();
                return null;
            }
            catch (ArgumentException e)
            {
                return L.F("Ungültiger regulärer Ausdruck: {0}", e.Message);
            }
        }

        /// <summary>Der reguläre Ausdruck für den Namen (ohne Groß/Klein, mit <see cref="RegexTimeout"/>); wirft bei ungültigem Ausdruck.</summary>
        internal Regex NameRegex() => new(Name, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
    }

    /// <summary>
    /// Ein Treffer: voller Pfad, Eintrag, Fundstelle (nur bei Inhaltssuche), <paramref name="Unreachable"/>: aus einem Suchort, der gerade nicht
    /// erreichbar ist (Treffer aus dem Index, Hinweis „Ort nicht erreichbar“). <paramref name="Scope"/>: der Ort der Suche, unter dem er liegt
    /// (für die Spalte „Ordner“ bei mehreren Orten).
    /// </summary>
    public sealed record SearchHit(string Path, FileEntry Entry, Snippet? Hit, bool Unreachable, string? Scope = null);

    /// <summary>Die Suche kann nicht (weiter) laufen; <see cref="Exception.Message"/> ist der übersetzte Grund (z. B. ungültiger Ausdruck).</summary>
    public sealed class SearchAbortedException(string reason) : Exception(reason);
}
