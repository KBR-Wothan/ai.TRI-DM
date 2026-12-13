using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Anfrage und Antwort zwischen ai.TRI (<see cref="IsolatedDocumentReader"/>, <see cref="DocReaderSession"/>) und dem Leseprozess
    /// (<see cref="DocumentReaderHost"/>), binär (Zeichenketten UTF-8 mit Längenangabe), Version 3. Anfrage: Kennung, Version, Art
    /// (<see cref="RequestKind"/>), Dateiname (ohne Ordner, für den Typ), maxPages, maxChars, Bilder ja/nein, Sprache, Länge und Bytes der
    /// Datei, Schlusskennung – der Leseprozess öffnet keine Datei, ai.TRI hat sie gelesen. Ein Prozess kann mehrere Anfragen nacheinander
    /// bekommen; jede Antwort steht in einem Rahmen (Int32-Länge davor), damit mehrere über eine Ausgabe gehen. Antwort: Kennung, Version,
    /// dann entweder der Inhalt für die KI (Text, Seitenzahl, fehlende Textebene, Seitenbilder), ein Fehler (<see cref="FsError"/> und
    /// übersetzte Meldung) oder der Text für den Index (Zustand, Grund, Seiten ja/nein, gekürzt ja/nein, Seitenzahl, je Seite ein Text), zum
    /// Schluss noch einmal die Kennung – eine abgeschnittene Antwort (Absturz mitten im Schreiben) ist so erkennbar.
    /// </summary>
    static class DocReaderProtocol
    {
        const int Magic = 0x52444941;   // "AIDR"
        const byte Version = 3;
        const byte Ok = 0, Failed = 1, Index = 2;

        /// <summary>Höchstlänge des Dateinamens und der Sprache in einer Anfrage.</summary>
        const int MaxNameChars = 1024, MaxLanguageChars = 32;

        /// <summary>Längere Gründe (Meldungen) in einer Antwort für den Index werden gekürzt (passen so in die Verwaltung der Antwort).</summary>
        internal const int MaxReasonChars = 256;

        /// <summary>
        /// Eine Anfrage: <paramref name="Content"/> = die Bytes der Datei (bei Text nur der Anfang, siehe
        /// <see cref="IsolatedDocumentReader.Load"/>), <paramref name="Name"/> = ihr Name ohne Ordner (Typ aus der Endung).
        /// </summary>
        public sealed record Request(byte[] Content, string Name, int MaxPages, int MaxChars, bool Images, string Language,
            RequestKind Kind = RequestKind.Content);

        /// <summary>Was der Leseprozess liefern soll: den Inhalt für die KI oder den Text je Seite für den Index.</summary>
        public enum RequestKind : byte { Content = 0, IndexText = 1 }

        /// <summary>
        /// So lang ist eine gültige Antwort mit Text für den Index höchstens: Text (UTF-8 höchstens 3 Byte je Zeichen), je Seite die
        /// Längenangabe und Verwaltung (darin der Grund).
        /// </summary>
        public const long MaxIndexAnswerBytes = 1024 + 3L * IndexLimits.MaxChars + 4L * IndexLimits.MaxPages;

        /// <summary>Die Anfrage als Folge von Teilen (Kopf, Datei, Schluss) – so geht die Datei ohne weitere Kopie in die Eingabe.</summary>
        public static IReadOnlyList<ReadOnlyMemory<byte>> WriteRequest(Request r)
        {
            if (r.Content.Length > DocumentReader.MaxFileBytes) throw new ArgumentOutOfRangeException(nameof(r));
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                w.Write(Magic);
                w.Write(Version);
                w.Write((byte)r.Kind);
                w.Write(r.Name);
                w.Write(r.MaxPages);
                w.Write(r.MaxChars);
                w.Write(r.Images);
                w.Write(r.Language);
                w.Write(r.Content.Length);
            }
            var tail = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(tail, Magic);   // wie BinaryWriter
            return [ms.ToArray(), r.Content, tail];
        }

        /// <summary>Liest eine Anfrage wie <see cref="TryReadRequest"/>; endet die Eingabe vorher: <see cref="EndOfStreamException"/>.</summary>
        public static Request ReadRequest(Stream input) => TryReadRequest(input) ?? throw new EndOfStreamException();

        /// <summary>
        /// Liest die nächste Anfrage, genau bis zu ihrem Ende (die nächste bleibt in der Eingabe). Null, wenn die Eingabe vor ihrem ersten Byte
        /// endet (sauberes Ende). Keine gültige (auch: Name mit Ordner, unpassende Zahlen, Datei größer als
        /// <see cref="DocumentReader.MaxFileBytes"/>, unbekannte Art) → <see cref="InvalidDataException"/>; mittendrin zu Ende →
        /// <see cref="EndOfStreamException"/>.
        /// </summary>
        public static Request? TryReadRequest(Stream input)
        {
            int first = input.ReadByte();
            if (first < 0) return null;
            using var r = new BinaryReader(input, Encoding.UTF8, leaveOpen: true);
            int magic = first | r.ReadByte() << 8 | r.ReadByte() << 16 | r.ReadByte() << 24;   // little-endian wie BinaryWriter
            if (magic != Magic || r.ReadByte() != Version) throw new InvalidDataException();
            byte kind = r.ReadByte();
            string name = r.ReadString();
            int maxPages = r.ReadInt32(), maxChars = r.ReadInt32();
            bool images = r.ReadBoolean();
            string language = r.ReadString();
            int length = r.ReadInt32();
            if (kind > (byte)RequestKind.IndexText || name.Length == 0 || name.Length > MaxNameChars || name.IndexOfAny(['/', '\\', '\0']) >= 0
                || maxPages < 1 || maxChars < 0 || language.Length > MaxLanguageChars || length < 0 || length > DocumentReader.MaxFileBytes)
                throw new InvalidDataException();
            byte[] content = r.ReadBytes(length);
            if (content.Length != length || r.ReadInt32() != Magic) throw new InvalidDataException();
            return new Request(content, name, maxPages, maxChars, images, language, (RequestKind)kind);
        }

        public static byte[] Success(DocumentContent c)
            => Answer(Ok, w =>
            {
                w.Write(c.Text);
                w.Write(c.PagesTotal);
                w.Write(c.TextLayerMissing);
                w.Write(c.PageImages.Count);
                foreach (byte[] image in c.PageImages)
                {
                    w.Write(image.Length);
                    w.Write(image);
                }
            });

        public static byte[] Failure(FsError error, string message)
            => Answer(Failed, w =>
            {
                w.Write((int)error);
                w.Write(message);
            });

        /// <summary>Die Antwort mit dem Text für den Index; ein Grund über <see cref="MaxReasonChars"/> Zeichen wird gekürzt.</summary>
        public static byte[] IndexAnswer(IndexText t)
            => Answer(Index, w =>
            {
                w.Write((int)t.State);
                w.Write(DocumentReader.Truncate(t.Reason ?? "", MaxReasonChars));
                w.Write(t.Paged);
                w.Write(t.Truncated);
                w.Write(t.Pages.Count);
                foreach (string page in t.Pages) w.Write(page);
            });

        static byte[] Answer(byte status, Action<BinaryWriter> body)
        {
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                w.Write(Magic);
                w.Write(Version);
                w.Write(status);
                body(w);
                w.Write(Magic);
            }
            return ms.ToArray();
        }

        /// <summary>Schreibt eine Antwort als Rahmen (Int32-Länge, little-endian wie BinaryWriter, dann die Antwort) und leert den Puffer.</summary>
        public static async Task WriteFrameAsync(Stream output, byte[] answer)
        {
            var length = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(length, answer.Length);
            await output.WriteAsync(length).ConfigureAwait(false);
            await output.WriteAsync(answer).ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Liest genau einen Rahmen und liefert die Antwort darin; danach Folgendes bleibt im Strom. Länge 0, negativ oder über
        /// <paramref name="max"/>, Ende des Stroms (oder abgerissene Leitung) vor dem Ende des Rahmens → <see cref="InvalidDataException"/>.
        /// </summary>
        public static async Task<byte[]> ReadFrameAsync(Stream input, long max)
        {
            try
            {
                var head = new byte[4];
                await input.ReadExactlyAsync(head).ConfigureAwait(false);
                int length = BinaryPrimitives.ReadInt32LittleEndian(head);
                if (length <= 0 || length > max) throw new InvalidDataException();
                var answer = new byte[length];
                await input.ReadExactlyAsync(answer).ConfigureAwait(false);
                return answer;
            }
            catch (IOException)
            {
                throw new InvalidDataException();   // abgeschnitten: Absturz oder beendet
            }
        }

        /// <summary>
        /// Höchstens so lang ist eine gültige Antwort für die KI: Text (UTF-8 höchstens 3 Byte je Zeichen), Seitenbilder und Verwaltung. Dient
        /// nur der Prüfung der Antwort.
        /// </summary>
        public static long MaxAnswerBytes(int maxChars) => 1024 + 3L * maxChars + DocumentReader.MaxPageImages * (4L + IDocumentReader.MaxImageBytes);

        /// <summary>
        /// Wertet eine Antwort für die KI aus: der Inhalt, oder die <see cref="FsException"/> des Leseprozesses wird geworfen. Unvollständig, zu
        /// lang oder unpassend (mehr Text als <paramref name="maxChars"/>, zu viele oder zu große Bilder, keine Antwort für die KI) →
        /// <see cref="InvalidDataException"/>.
        /// </summary>
        public static DocumentContent ReadAnswer(byte[] data, string path, int maxChars)
        {
            using var r = new BinaryReader(new MemoryStream(data, false), Encoding.UTF8);
            try
            {
                if (r.ReadInt32() != Magic || r.ReadByte() != Version) throw new InvalidDataException();
                byte status = r.ReadByte();
                if (status == Failed)
                {
                    var error = (FsError)r.ReadInt32();
                    string message = r.ReadString();
                    End(r);
                    if (!Enum.IsDefined(error) || message.Length == 0) throw new InvalidDataException();
                    throw new FsException(error, path, message);
                }
                if (status != Ok) throw new InvalidDataException();
                string text = r.ReadString();
                int pages = r.ReadInt32();
                bool missing = r.ReadBoolean();
                int count = r.ReadInt32();
                if (text.Length > maxChars || pages < 0 || count < 0 || count > DocumentReader.MaxPageImages) throw new InvalidDataException();
                var images = new List<byte[]>(count);
                for (int i = 0; i < count; i++)
                {
                    int length = r.ReadInt32();
                    if (length <= 0 || length > IDocumentReader.MaxImageBytes || length > data.Length) throw new InvalidDataException();
                    byte[] image = r.ReadBytes(length);
                    if (image.Length != length) throw new InvalidDataException();
                    images.Add(image);
                }
                End(r);
                return new DocumentContent(text, images, pages, missing);
            }
            catch (Exception e) when (e is FormatException or DecoderFallbackException or (IOException and not FsException))
            {
                throw new InvalidDataException();   // abgeschnitten oder ungültige Längenangabe
            }
        }

        /// <summary>
        /// Wertet eine Antwort mit dem Text für den Index aus. Unvollständig, unpassend (Zustand, den der Leseprozess nie liefert, Grund zu
        /// lang, mehr als <see cref="IndexLimits.MaxPages"/> Seiten oder zusammen mehr als <see cref="IndexLimits.MaxChars"/> Zeichen, keine
        /// Antwort für den Index) → <see cref="InvalidDataException"/>.
        /// </summary>
        public static IndexText ReadIndexAnswer(byte[] data)
        {
            using var r = new BinaryReader(new MemoryStream(data, false), Encoding.UTF8);
            try
            {
                if (r.ReadInt32() != Magic || r.ReadByte() != Version || r.ReadByte() != Index) throw new InvalidDataException();
                var state = (TextState)r.ReadInt32();
                string reason = r.ReadString();
                bool paged = r.ReadBoolean(), truncated = r.ReadBoolean();
                int count = r.ReadInt32();
                if (state is < TextState.Indexed or > TextState.Unsupported || reason.Length > MaxReasonChars || count < 0 || count > IndexLimits.MaxPages)
                    throw new InvalidDataException();
                var pages = new List<string>(count);
                long chars = 0;
                for (int i = 0; i < count; i++)
                {
                    string page = r.ReadString();
                    chars += page.Length;
                    if (chars > IndexLimits.MaxChars) throw new InvalidDataException();
                    pages.Add(page);
                }
                End(r);
                return new IndexText(pages, paged, truncated, state, reason.Length > 0 ? reason : null);
            }
            catch (Exception e) when (e is FormatException or DecoderFallbackException or IOException)
            {
                throw new InvalidDataException();   // abgeschnitten oder ungültige Längenangabe
            }
        }

        static void End(BinaryReader r)
        {
            if (r.ReadInt32() != Magic || r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException();
        }
    }
}
