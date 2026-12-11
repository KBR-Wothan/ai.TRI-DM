using System;
using System.IO;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Der Hilfsprozess (aitri-pdftool, gestartet von <see cref="IsolatedPdfTools"/>): liest einen Auftrag von der Eingabe, arbeitet ihn ab
    /// und schreibt die Antwort auf die Ausgabe (<see cref="PdfToolProtocol"/>). Er öffnet keine Datei: die PDF kommt als Bytes im Auftrag.
    /// Er kennt keine Sprache – Texte für den Nutzer baut ai.TRI aus der Antwort. Ein Absturz, eine Speicher- oder Zeitgrenze beendet nur
    /// diesen Prozess.
    /// </summary>
    public static class PdfToolHost
    {
        /// <summary>Exit-Code: die Eingabe war kein gültiger Auftrag.</summary>
        public const int ExitBadRequest = 2;

        public static async Task<int> RunAsync(Stream input, Stream output)
        {
            PdfToolProtocol.Request request;
            try { request = PdfToolProtocol.ReadRequest(input); }
            catch (Exception e) when (e is IOException or InvalidDataException or FormatException) { return ExitBadRequest; }
            byte[] answer;
            try
            {
                answer = PdfToolProtocol.InspectAnswer(PdfInspector.Inspect(request.Pdf, request.MaxPages));
            }
            catch (PdfToolUnavailableException e)
            {
                answer = PdfToolProtocol.UnavailableAnswer(request.Command, e.Message);
            }
            await output.WriteAsync(answer).ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
            return 0;
        }
    }
}
