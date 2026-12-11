using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>Ergebnis der Eingangsprüfung einer PDF (Konzept Belegeingang 5.2, Nr. 2–6).</summary>
    public enum PdfVerdict { Ok, NotPdf, Damaged, Password, ActiveContent, TooLarge }

    /// <summary>
    /// Eingangsprüfung einer PDF. <see cref="Detail"/> ist übersetzt und nennt den Grund ohne die Art (z. B. „Seite 3 lässt sich nicht
    /// darstellen“, „JavaScript, eingebettete Datei rechnung.exe“), bei <see cref="PdfVerdict.Ok"/> leer. <see cref="Pages"/> ist 0, solange
    /// die PDF nicht geöffnet werden konnte. <see cref="RightsProtected"/>: verschlüsselt (<c>/Encrypt</c>), aber ohne Kennwort zu öffnen.
    /// <see cref="Signed"/>: enthält ein Signaturwörterbuch (<c>/ByteRange</c> und <c>/Contents</c>). <see cref="TextOnEveryPage"/>: jede
    /// Seite hat mindestens 20 Buchstaben oder Ziffern (nur bei <see cref="PdfVerdict.Ok"/> ermittelt, sonst false).
    /// <see cref="EInvoiceXml"/>: Name der angenommenen Rechnungs-XML (ZUGFeRD/Factur-X), sonst null.
    /// </summary>
    public sealed record PdfCheck(PdfVerdict Verdict, string Detail, int Pages, bool RightsProtected, bool Signed, bool TextOnEveryPage, string? EInvoiceXml);

    /// <summary>
    /// PDF-Arbeit des Belegeingangs. Die PDF selbst liest nie der Prozess von ai.TRI, sondern ein begrenzter Hilfsprozess (siehe
    /// <c>IsolatedPdfTools</c>); ai.TRI liest nur die Bytes der Datei über sein Dateisystem.
    /// </summary>
    public interface IPdfTools
    {
        /// <summary>
        /// Prüft die PDF <paramref name="path"/>: Endung, Größe (über <paramref name="maxBytes"/> → <see cref="PdfVerdict.TooLarge"/>, ohne
        /// zu lesen), Signatur, Öffnen, Seitenzahl (über <paramref name="maxPages"/> → <see cref="PdfVerdict.TooLarge"/>), Darstellbarkeit
        /// jeder Seite und aktive Inhalte. Bricht die Prüfung im Hilfsprozess ab (Absturz, Speicher- oder Zeitgrenze), ist das Ergebnis
        /// <see cref="PdfVerdict.Damaged"/>. Lässt sich die Datei nicht lesen oder der Hilfsprozess gar nicht starten:
        /// <see cref="FsException"/> (die Datei bleibt liegen). Abbruch über <paramref name="ct"/>: <see cref="System.OperationCanceledException"/>.
        /// </summary>
        Task<PdfCheck> InspectAsync(string path, long maxBytes, int maxPages, CancellationToken ct);
    }
}
