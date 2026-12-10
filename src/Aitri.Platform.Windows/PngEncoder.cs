using System;
using System.IO;
using System.IO.Compression;

namespace Aitri.Platform.Windows
{
    /// <summary>Schreibt ein RGBA-Bild (8 Bit je Kanal, nicht vormultipliziert) als PNG.</summary>
    static class PngEncoder
    {
        static readonly uint[] CrcTable = BuildTable();

        static uint[] BuildTable()
        {
            var t = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                t[n] = c;
            }
            return t;
        }

        static uint Crc(byte[] type, byte[] data)
        {
            uint c = 0xFFFFFFFFu;
            foreach (byte b in type) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
            foreach (byte b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
            return c ^ 0xFFFFFFFFu;
        }

        static void Chunk(Stream s, string type, byte[] data)
        {
            byte[] t = System.Text.Encoding.ASCII.GetBytes(type);
            WriteBe(s, (uint)data.Length);
            s.Write(t);
            s.Write(data);
            WriteBe(s, Crc(t, data));
        }

        static void WriteBe(Stream s, uint v)
        {
            s.WriteByte((byte)(v >> 24)); s.WriteByte((byte)(v >> 16)); s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v);
        }

        public static byte[] Encode(int width, int height, byte[] rgba)
        {
            if (rgba.Length != width * height * 4) throw new ArgumentException("Bilddaten passen nicht zur Größe");
            using var png = new MemoryStream();
            png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

            var ihdr = new MemoryStream();
            WriteBe(ihdr, (uint)width); WriteBe(ihdr, (uint)height);
            ihdr.Write(new byte[] { 8, 6, 0, 0, 0 });   // 8 Bit, RGBA, Standardverfahren, kein Filter-Sonderfall, nicht verwoben
            Chunk(png, "IHDR", ihdr.ToArray());

            var raw = new MemoryStream();
            using (var z = new ZLibStream(raw, CompressionLevel.Fastest, true))
            {
                int stride = width * 4;
                for (int y = 0; y < height; y++)
                {
                    z.WriteByte(0);   // Filter "keiner"
                    z.Write(rgba, y * stride, stride);
                }
            }
            Chunk(png, "IDAT", raw.ToArray());
            Chunk(png, "IEND", Array.Empty<byte>());
            return png.ToArray();
        }
    }
}
