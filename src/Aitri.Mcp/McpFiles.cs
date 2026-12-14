using System;

namespace Aitri
{
    /// <summary>
    /// Was die lesenden Datei-Werkzeuge (<see cref="FileTools"/>) brauchen: die Plattform (Dateisystem), den Suchindex – je Aufruf geholt, null
    /// = ohne Index (der Infobereich öffnet ihn nur lesend und erst beim ersten Bedarf) –, die Leseprozesse für Dokumenttext, die Sucheinstellungen
    /// (je Lauf frisch), Everything (null = keins) und die Uhr der Suche. <paramref name="Docs"/>: die Belegdaten – nur für
    /// <c>hasDocumentData</c> in <c>file_info</c>; null bzw. eine Funktion, die null liefert = keine Belegdaten.
    /// </summary>
    public sealed record McpFiles(IPlatform Platform, Func<ISearchIndex?> Index, ReaderPool Readers, Func<SearchSettings> Search, IEverything? Everything,
        IClock Clock, Func<DocStore?>? Docs = null);
}
