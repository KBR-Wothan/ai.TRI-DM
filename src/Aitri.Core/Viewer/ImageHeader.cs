using System;
using System.IO;

namespace Aitri
{
    /// <summary>
    /// Bildgröße aus dem Dateikopf, ohne das Bild zu dekodieren (PNG, JPEG, GIF, BMP, WebP) – damit der Betrachter sehr große Bilder gleich
    /// verkleinert dekodieren kann. Liest nur den Anfang; bei JPEG springt sie von Abschnitt zu Abschnitt bis zur Bildgröße.
    /// </summary>
    public static class ImageHeader
    {
        static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

        /// <summary>
        /// Breite und Höhe in Pixeln; false bei unbekanntem Format oder kaputtem Kopf (wirft dann nicht). Liest ab der aktuellen Position
        /// (Dateianfang).
        /// </summary>
        public static bool TryReadSize(Stream s, out int width, out int height)
        {
            width = height = 0;
            var head = new byte[30];
            int n = ReadUpTo(s, head, head.Length);
            ReadOnlySpan<byte> b = head.AsSpan(0, n);
            if (n >= 24 && b[..8].SequenceEqual(PngSignature))
            {
                width = Be32(b, 16);
                height = Be32(b, 20);
            }
            else if (n >= 10 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F')
            {
                width = Le16(b, 6);
                height = Le16(b, 8);
            }
            else if (n >= 26 && b[0] == 'B' && b[1] == 'M')
            {
                if (Le32(b, 14) == 12) { width = Le16(b, 18); height = Le16(b, 20); }         // BITMAPCOREHEADER
                else
                {
                    width = Le32(b, 18);
                    int h = Le32(b, 22);                                                        // negative Höhe: von oben nach unten
                    height = h == int.MinValue ? 0 : Math.Abs(h);                               // int.MinValue: kaputter Kopf, nie Überlauf
                }
            }
            else if (n >= 30 && Ascii(b, 0, "RIFF") && Ascii(b, 8, "WEBP"))
            {
                if (Ascii(b, 12, "VP8X")) { width = 1 + Le24(b, 24); height = 1 + Le24(b, 27); }
                else if (Ascii(b, 12, "VP8L") && b[20] == 0x2F)
                {
                    width = 1 + (b[21] | (b[22] & 0x3F) << 8);
                    height = 1 + (b[22] >> 6 | b[23] << 2 | (b[24] & 0x0F) << 10);
                }
                else if (Ascii(b, 12, "VP8 ") && b[23] == 0x9D && b[24] == 0x01 && b[25] == 0x2A)
                {
                    width = Le16(b, 26) & 0x3FFF;
                    height = Le16(b, 28) & 0x3FFF;
                }
            }
            else if (n >= 4 && b[0] == 0xFF && b[1] == 0xD8 && s.CanSeek)
            {
                s.Seek(2 - n, SeekOrigin.Current);   // zurück hinter die Startmarke
                return Jpeg(s, out width, out height);
            }
            return width > 0 && height > 0;
        }

        /// <summary>Abschnitte bis zu einem SOF-Abschnitt (Höhe, dann Breite) durchgehen; Bilddaten (SOS) oder Dateiende = unbekannt.</summary>
        static bool Jpeg(Stream s, out int width, out int height)
        {
            width = height = 0;
            var buf = new byte[7];
            for (int guard = 0; guard < 10000; guard++)
            {
                int m;
                do { m = s.ReadByte(); } while (m == 0xFF);          // Füllbytes vor der Marke
                if (m < 0) return false;
                if (m == 0xD8 || m == 0x01 || m is >= 0xD0 and <= 0xD7) continue;   // Marken ohne Länge
                if (ReadUpTo(s, buf, 2) < 2) return false;
                int length = buf[0] << 8 | buf[1];
                if (length < 2 || m == 0xDA || m == 0xD9) return false;
                bool sof = m is >= 0xC0 and <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC;
                if (sof)
                {
                    if (ReadUpTo(s, buf, 5) < 5) return false;
                    height = buf[1] << 8 | buf[2];
                    width = buf[3] << 8 | buf[4];
                    return width > 0 && height > 0;
                }
                s.Seek(length - 2, SeekOrigin.Current);
                if (s.Position > s.Length) return false;
            }
            return false;
        }

        static int ReadUpTo(Stream s, byte[] buf, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = s.Read(buf, got, count - got);
                if (n <= 0) break;
                got += n;
            }
            return got;
        }

        static bool Ascii(ReadOnlySpan<byte> b, int at, string text)
        {
            for (int i = 0; i < text.Length; i++)
                if (b[at + i] != text[i]) return false;
            return true;
        }

        static int Be32(ReadOnlySpan<byte> b, int at) => b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3];
        static int Le16(ReadOnlySpan<byte> b, int at) => b[at] | b[at + 1] << 8;
        static int Le24(ReadOnlySpan<byte> b, int at) => b[at] | b[at + 1] << 8 | b[at + 2] << 16;
        static int Le32(ReadOnlySpan<byte> b, int at) => b[at] | b[at + 1] << 8 | b[at + 2] << 16 | b[at + 3] << 24;
    }
}
