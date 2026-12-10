using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Inhalt eines Dokuments für die KI: Text (höchstens maxChars Zeichen), Seitenbilder als PNG (längste Seite höchstens 1.600 Bildpunkte,
    /// jedes höchstens <see cref="IDocumentReader.MaxImageBytes"/> groß; leer, wenn es keine gibt), Zahl aller Seiten (PDF: Seiten, pptx:
    /// Folien, xlsx: Tabellenblätter, sonst 1) und ob Text fehlt: PDF mit weniger als 50 Zeichen Text auf den gelesenen Seiten (keine
    /// Textebene, z. B. Scan) oder Bilddatei.
    /// </summary>
    public sealed record DocumentContent(string Text, IReadOnlyList<byte[]> PageImages, int PagesTotal, bool TextLayerMissing);

    /// <summary>
    /// Liest Text und Seitenbilder aus PDF, Office-Dateien (docx, xlsx, pptx), Textdateien (txt, md, csv) und Bildern (png, jpg). Liest nur,
    /// ändert nie. Fehler kommen als <see cref="FsException"/> mit übersetzter Meldung: beim Öffnen wie im Dateisystem (z. B. gesperrt →
    /// <see cref="FsError.InUse"/>), bei unbekanntem Dateityp, zu großer, beschädigter oder kennwortgeschützter Datei und bei Dateien, die
    /// beim Lesen zu viel Speicher bräuchten (präparierte Dateien, Kompressionsbomben), mit <see cref="FsError.Other"/>. Ein Abbruch über ct
    /// wirkt sofort (<see cref="System.OperationCanceledException"/>).
    /// </summary>
    public interface IDocumentReader
    {
        /// <summary>Vorgabe für maxChars.</summary>
        const int DefaultMaxChars = 20_000;

        /// <summary>
        /// So groß wird ein Seitenbild höchstens (3,5 MiB; ein größeres wird stufenweise verkleinert, Ruling R33): die Anbieter begrenzen Bilder
        /// – Anthropic auf 5 MB, gemessen am Base64-Text, der ein Drittel größer ist als die Datei.
        /// </summary>
        const int MaxImageBytes = 3_670_016;

        /// <param name="path">vollständiger Pfad; der Dateityp ergibt sich aus der Endung</param>
        /// <param name="maxPages">so viele Seiten (Folien, Tabellenblätter) werden höchstens gelesen, mindestens 1</param>
        /// <param name="maxChars">so viele Zeichen Text werden höchstens geliefert (Vorgabe <see cref="DefaultMaxChars"/>)</param>
        /// <param name="imagesIfNoText">
        /// fehlt Text, Bilder liefern: bei einer PDF ohne Textebene die ersten Seiten (höchstens 2 und höchstens maxPages), bei einer
        /// Bilddatei das Bild; ohne diesen Wunsch kommen nie Bilder
        /// </param>
        Task<DocumentContent> ReadAsync(string path, int maxPages, int maxChars, bool imagesIfNoText, CancellationToken ct);
    }
}
