using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Der Leseprozess (aitri-docreader, gestartet von <see cref="IsolatedDocumentReader"/>): liest eine Anfrage von der Eingabe, das
    /// Dokument mit <see cref="DocumentReader"/> über das Dateisystem dieses Prozesses und schreibt die Antwort auf die Ausgabe
    /// (<see cref="DocReaderProtocol"/>). Fehler beim Lesen gehen als Antwort zurück (Exit-Code 0); ein Absturz, eine Speicher- oder
    /// Zeitgrenze beendet nur diesen Prozess.
    /// </summary>
    public static class DocumentReaderHost
    {
        /// <summary>Exit-Code: die Eingabe war keine gültige Anfrage.</summary>
        public const int ExitBadRequest = 2;

        public static async Task<int> RunAsync(Stream input, Stream output, IFileSystem fs)
        {
            DocReaderProtocol.Request request;
            try { request = DocReaderProtocol.ReadRequest(input); }
            catch (Exception e) when (e is IOException or InvalidDataException or FormatException) { return ExitBadRequest; }
            L.Init(request.Language);
            byte[] answer;
            try
            {
                DocumentContent c = await new DocumentReader(fs)
                    .ReadAsync(request.Path, request.MaxPages, request.MaxChars, request.Images, CancellationToken.None).ConfigureAwait(false);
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
