using System;
using System.IO;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Der Hilfsprozess (aitri-pdftool, gestartet von <see cref="IsolatedPdfTools"/>): liest einen Auftrag von der Eingabe, arbeitet ihn ab
    /// und schreibt die Antwort auf die Ausgabe (<see cref="PdfToolProtocol"/>). Er öffnet keine Datei des Nutzers: Prüfung und Seitenbilder
    /// bekommen die PDF als Bytes im Auftrag, die Texterkennung liest und schreibt nur im Arbeitsordner, den ai.TRI angelegt hat – das ist
    /// sein Arbeitsverzeichnis, die Dateien darin haben feste Namen (Ruling R19). Er läuft abgeschottet (darf nur dort schreiben). Er kennt
    /// keine Sprache – Texte für den Nutzer baut ai.TRI aus der Antwort. Ein Absturz, eine Speicher- oder Zeitgrenze beendet nur diesen Prozess.
    /// </summary>
    public static class PdfToolHost
    {
        /// <summary>Exit-Code: die Eingabe war kein gültiger Auftrag.</summary>
        public const int ExitBadRequest = 2;

        /// <summary>Der Arbeitsordner der Texterkennung: das Arbeitsverzeichnis (Dateinamen relativ dazu).</summary>
        const string Here = @".";

        public static async Task<int> RunAsync(Stream input, Stream output)
        {
            PdfToolProtocol.Request request;
            try { request = PdfToolProtocol.ReadRequest(input); }
            catch (Exception e) when (e is IOException or InvalidDataException or FormatException) { return ExitBadRequest; }
            byte[] answer;
            try
            {
                answer = request.Command switch
                {
                    PdfToolProtocol.Inspect => PdfToolProtocol.InspectAnswer(PdfInspector.Inspect(request.Pdf, request.MaxPages)),
                    PdfToolProtocol.Prepare => PdfToolProtocol.PrepareAnswer(PageRenderer.Prepare(Here, request.Dpi, request.Images)),
                    PdfToolProtocol.Render => PdfToolProtocol.RenderAnswer(PageRenderer.Render(Here, request.Turns)),
                    PdfToolProtocol.Graft => PdfToolProtocol.GraftAnswer(TextLayerWriter.Graft(Here, request.Pages)),
                    PdfToolProtocol.Images => PdfToolProtocol.ImagesAnswer(PageRenderer.Images(request.Pdf, request.MaxPages, request.Dpi, request.MaxSide)),
                    _ => throw new InvalidDataException(),
                };
            }
            catch (PdfToolUnavailableException e)
            {
                answer = PdfToolProtocol.UnavailableAnswer(request.Command, e.Message);
            }
            catch (Exception e) when (request.Command != PdfToolProtocol.Inspect)
            {
                // nur die Art des Fehlers (keine Meldung aus der Datei); die Prüfung fängt ihre Fehler selbst
                answer = PdfToolProtocol.FailedAnswer(request.Command, e.GetType().Name);
            }
            await output.WriteAsync(answer).ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
            return 0;
        }
    }
}
