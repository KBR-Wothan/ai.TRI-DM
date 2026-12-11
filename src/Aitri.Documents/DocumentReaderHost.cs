using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Der Leseprozess (aitri-docreader, gestartet von <see cref="IsolatedDocumentReader"/>, abgeschottet): liest eine Anfrage von der Eingabe –
    /// darin die Bytes der Datei, die ai.TRI gelesen hat –, liest den Inhalt mit <see cref="DocumentReader"/> und schreibt die Antwort auf die
    /// Ausgabe (<see cref="DocReaderProtocol"/>). Er öffnet keine Datei und braucht keine Plattform. Fehler beim Lesen gehen als Antwort zurück
    /// (Exit-Code 0); ein Absturz, eine Speicher- oder Zeitgrenze beendet nur diesen Prozess.
    /// </summary>
    public static class DocumentReaderHost
    {
        /// <summary>Exit-Code: die Eingabe war keine gültige Anfrage.</summary>
        public const int ExitBadRequest = 2;

        public static async Task<int> RunAsync(Stream input, Stream output)
        {
            DocReaderProtocol.Request request;
            try { request = DocReaderProtocol.ReadRequest(input); }
            catch (Exception e) when (e is IOException or InvalidDataException or FormatException) { return ExitBadRequest; }
            L.Init(request.Language);
            byte[] answer;
            try
            {
                // der Puffer der Anfrage ohne weitere Kopie (sichtbar, damit DocumentReader ihn direkt nimmt)
                var content = new MemoryStream(request.Content, 0, request.Content.Length, writable: false, publiclyVisible: true);
                DocumentContent c = await new DocumentReader()
                    .ReadAsync(content, request.Name, request.MaxPages, request.MaxChars, request.Images, CancellationToken.None).ConfigureAwait(false);
                answer = DocReaderProtocol.Success(c);
            }
            catch (FsException e)
            {
                answer = DocReaderProtocol.Failure(e.Error, e.Message);
            }
            catch (Exception e)
            {
                // unerwartet (z. B. ungültige Werte in der Anfrage): die Meldung nennt nur die Art
                answer = DocReaderProtocol.Failure(FsError.Other, L.F("Die Datei konnte nicht gelesen werden: {0}", e.GetType().Name));
            }
            await output.WriteAsync(answer).ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
            return 0;
        }
    }
}
