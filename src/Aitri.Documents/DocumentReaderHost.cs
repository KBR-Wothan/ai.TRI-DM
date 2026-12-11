using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Der Leseprozess (aitri-docreader, gestartet von <see cref="IsolatedDocumentReader"/> oder <see cref="DocReaderSession"/>, abgeschottet):
    /// liest Anfragen von der Eingabe – darin die Bytes der Datei, die ai.TRI gelesen hat –, eine nach der anderen, bis die Eingabe endet; je
    /// Anfrage liest er den Inhalt für die KI oder den Text für den Index mit <see cref="DocumentReader"/> und schreibt die Antwort als Rahmen
    /// auf die Ausgabe (<see cref="DocReaderProtocol"/>). Er öffnet keine Datei und braucht keine Plattform. Fehler beim Lesen gehen als
    /// Antwort zurück; endet die Eingabe vor einer neuen Anfrage, endet er mit Exit-Code 0. Ein Absturz, eine Speicher- oder Zeitgrenze beendet
    /// nur diesen Prozess.
    /// </summary>
    public static class DocumentReaderHost
    {
        /// <summary>Exit-Code: die Eingabe war keine gültige Anfrage.</summary>
        public const int ExitBadRequest = 2;

        public static async Task<int> RunAsync(Stream input, Stream output)
        {
            var reader = new DocumentReader();
            string? language = null;
            while (true)
            {
                DocReaderProtocol.Request? request;
                try { request = DocReaderProtocol.TryReadRequest(input); }
                catch (Exception e) when (e is IOException or InvalidDataException or FormatException) { return ExitBadRequest; }
                if (request == null) return 0;   // sauberes Ende der Eingabe
                if (request.Language != language)
                {
                    L.Init(request.Language);
                    language = request.Language;
                }
                byte[] answer = request.Kind == DocReaderProtocol.RequestKind.IndexText
                    ? await IndexTextAsync(reader, request).ConfigureAwait(false)
                    : await ContentAsync(reader, request).ConfigureAwait(false);
                await DocReaderProtocol.WriteFrameAsync(output, answer).ConfigureAwait(false);
            }
        }

        /// <summary>Der Puffer der Anfrage ohne weitere Kopie (sichtbar, damit DocumentReader ihn direkt nimmt).</summary>
        static MemoryStream ContentOf(DocReaderProtocol.Request r) => new(r.Content, 0, r.Content.Length, writable: false, publiclyVisible: true);

        static async Task<byte[]> ContentAsync(DocumentReader reader, DocReaderProtocol.Request request)
        {
            try
            {
                DocumentContent c = await reader.ReadAsync(ContentOf(request), request.Name, request.MaxPages, request.MaxChars, request.Images,
                    CancellationToken.None).ConfigureAwait(false);
                return DocReaderProtocol.Success(c);
            }
            catch (FsException e)
            {
                return DocReaderProtocol.Failure(e.Error, e.Message);
            }
            catch (Exception e)
            {
                // unerwartet (z. B. ungültige Werte in der Anfrage): die Meldung nennt nur die Art
                return DocReaderProtocol.Failure(FsError.Other, L.F("Die Datei konnte nicht gelesen werden: {0}", e.GetType().Name));
            }
        }

        /// <summary>Text für den Index, höchstens so viele Seiten und Zeichen wie verlangt und wie <see cref="IndexLimits"/> erlaubt.</summary>
        static async Task<byte[]> IndexTextAsync(DocumentReader reader, DocReaderProtocol.Request request)
        {
            IndexText t;
            try
            {
                t = await reader.ReadIndexTextAsync(ContentOf(request), request.Name, Math.Min(request.MaxPages, IndexLimits.MaxPages),
                    Math.Min(request.MaxChars, IndexLimits.MaxChars), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                t = new IndexText([], false, false, TextState.Unreadable, L.F("Die Datei konnte nicht gelesen werden: {0}", e.GetType().Name));
            }
            return DocReaderProtocol.IndexAnswer(t);
        }
    }
}
