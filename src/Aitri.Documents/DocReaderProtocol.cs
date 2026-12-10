using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Aitri
{
    /// <summary>
    /// Anfrage und Antwort zwischen <see cref="IsolatedDocumentReader"/> und dem Leseprozess (<see cref="DocumentReaderHost"/>), binär
    /// (Zeichenketten UTF-8 mit Längenangabe). Anfrage: Kennung, Pfad, maxPages, maxChars, Bilder ja/nein, Sprache. Antwort: Kennung, dann
    /// entweder der Inhalt (Text, Seitenzahl, fehlende Textebene, Seitenbilder) oder ein Fehler (<see cref="FsError"/> und übersetzte
    /// Meldung), zum Schluss noch einmal die Kennung – eine abgeschnittene Antwort (Absturz mitten im Schreiben) ist so erkennbar.
    /// </summary>
    static class DocReaderProtocol
    {
        const int Magic = 0x52444941;   // "AIDR"
        const byte Version = 1;
        const byte Ok = 0, Failed = 1;

        public sealed record Request(string Path, int MaxPages, int MaxChars, bool Images, string Language);

        public static byte[] WriteRequest(Request r)
        {
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                w.Write(Magic);
                w.Write(Version);
                w.Write(r.Path);
                w.Write(r.MaxPages);
                w.Write(r.MaxChars);
                w.Write(r.Images);
                w.Write(r.Language);
            }
            return ms.ToArray();
        }

        /// <summary>Liest eine Anfrage; keine gültige → <see cref="InvalidDataException"/> bzw. <see cref="EndOfStreamException"/>.</summary>
        public static Request ReadRequest(Stream input)
        {
            using var r = new BinaryReader(input, Encoding.UTF8, leaveOpen: true);
            if (r.ReadInt32() != Magic || r.ReadByte() != Version) throw new InvalidDataException();
            return new Request(r.ReadString(), r.ReadInt32(), r.ReadInt32(), r.ReadBoolean(), r.ReadString());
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

        /// <summary>
        /// Höchstens so lang ist eine gültige Antwort: Text (UTF-8 höchstens 3 Byte je Zeichen), Seitenbilder und Verwaltung. Dient nur der
        /// Prüfung der Antwort.
        /// </summary>
        public static long MaxAnswerBytes(int maxChars) => 1024 + 3L * maxChars + DocumentReader.MaxPageImages * (4L + IDocumentReader.MaxImageBytes);

        /// <summary>
        /// Wertet eine Antwort aus: der Inhalt, oder die <see cref="FsException"/> des Leseprozesses wird geworfen. Unvollständig, zu lang oder
        /// unpassend (mehr Text als <paramref name="maxChars"/>, zu viele oder zu große Bilder) → <see cref="InvalidDataException"/>.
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

        static void End(BinaryReader r)
        {
            if (r.ReadInt32() != Magic || r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException();
        }
    }
}
