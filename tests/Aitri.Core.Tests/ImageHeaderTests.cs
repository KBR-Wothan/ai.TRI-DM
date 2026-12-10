using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Bildgröße aus dem Dateikopf (<see cref="ImageHeader"/>), mit von Hand gebauten Köpfen.</summary>
    public class ImageHeaderTests
    {
        static (bool, int, int) Read(byte[] data)
        {
            using var s = new MemoryStream(data);
            bool ok = ImageHeader.TryReadSize(s, out int w, out int h);
            return (ok, w, h);
        }

        static byte[] Bytes(params int[] b) => b.Select(x => (byte)x).ToArray();

        static byte[] Pad(byte[] b, int length) => b.Concat(new byte[Math.Max(0, length - b.Length)]).ToArray();

        [Fact]
        public void Sizes_FromHeaders()
        {
            // PNG 1×1 (vollständige Datei) und ein Kopf mit 5000×3000
            byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
            Assert.Equal((true, 1, 1), Read(png));
            byte[] big = (byte[])png.Clone();
            big[16] = 0; big[17] = 0; big[18] = 0x13; big[19] = 0x88;   // 5000
            big[20] = 0; big[21] = 0; big[22] = 0x0B; big[23] = 0xB8;   // 3000
            Assert.Equal((true, 5000, 3000), Read(big));

            // GIF 320×200
            Assert.Equal((true, 320, 200), Read(Pad("GIF89a"u8.ToArray().Concat(Bytes(0x40, 0x01, 0xC8, 0x00)).ToArray(), 13)));

            // BMP 640×480 (BITMAPINFOHEADER, Höhe negativ = von oben nach unten)
            var bmp = new byte[54];
            bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
            BitConverter.GetBytes(40).CopyTo(bmp, 14);
            BitConverter.GetBytes(640).CopyTo(bmp, 18);
            BitConverter.GetBytes(-480).CopyTo(bmp, 22);
            Assert.Equal((true, 640, 480), Read(bmp));

            // JPEG: SOI, APP0 (16 Byte), DQT (4 Byte), SOF0 mit Höhe 1080 und Breite 1920
            byte[] jpeg = Bytes(0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10).Concat(new byte[14])
                .Concat(Bytes(0xFF, 0xDB, 0x00, 0x04, 0x00, 0x00))
                .Concat(Bytes(0xFF, 0xC0, 0x00, 0x11, 0x08, 0x04, 0x38, 0x07, 0x80, 0x03)).Concat(new byte[20]).ToArray();
            Assert.Equal((true, 1920, 1080), Read(jpeg));

            // WebP (VP8X): Breite−1 und Höhe−1 als 24 Bit
            byte[] webp = Pad("RIFF"u8.ToArray().Concat(new byte[4]).Concat("WEBPVP8X"u8.ToArray()).Concat(new byte[8])
                .Concat(Bytes(0x7F, 0x0C, 0x00, 0x37, 0x04, 0x00)).ToArray(), 40);    // 3200 × 1080
            Assert.Equal((true, 3200, 1080), Read(webp));
        }

        [Fact]
        public void Unknown_OrBroken_False()
        {
            Assert.False(Read("Hallo Welt, kein Bild"u8.ToArray()).Item1);
            Assert.False(Read(Array.Empty<byte>()).Item1);
            Assert.False(Read(Bytes(0x89, 0x50, 0x4E, 0x47)).Item1);                                  // abgeschnittenes PNG
            Assert.False(Read(Bytes(0xFF, 0xD8, 0xFF, 0xDA, 0x00, 0x02, 0x00, 0x00)).Item1);          // JPEG ohne SOF vor den Bilddaten
            Assert.False(Read(Bytes(0xFF, 0xD8, 0xFF, 0xE1, 0x7F, 0xFF, 0x00)).Item1);                // Abschnitt länger als die Datei
        }

        [Fact]
        public void Bmp_HeightIntMinValue_InvalidNotOverflow()
        {
            var bmp = new byte[54];
            bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
            BitConverter.GetBytes(40).CopyTo(bmp, 14);
            BitConverter.GetBytes(640).CopyTo(bmp, 18);
            BitConverter.GetBytes(int.MinValue).CopyTo(bmp, 22);
            Assert.False(Read(bmp).Item1);                                                              // kaputter Kopf, keine OverflowException
        }
    }
}
