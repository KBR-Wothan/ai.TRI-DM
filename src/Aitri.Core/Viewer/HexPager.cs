using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Aitri
{
    /// <summary>Hex-Ansicht: 16 Byte je Zeile (Offset, Hex, ASCII), liest nur den angeforderten Bereich.</summary>
    public sealed class HexPager
    {
        public const int BytesPerRow = 16;
        readonly Func<Stream> _open;

        /// <exception cref="FsException">Datei gesperrt (aus <paramref name="open"/>).</exception>
        public HexPager(Func<Stream> open)
        {
            _open = open;
            using var s = open();
            Length = s.Length;
        }

        public long Length { get; }

        public IReadOnlyList<string> ReadRows(long firstRow, int count)
        {
            if (firstRow < 0) throw new ArgumentOutOfRangeException(nameof(firstRow));
            var rows = new List<string>();
            var offset = firstRow * BytesPerRow;
            if (count <= 0 || offset >= Length) return rows;
            var bytes = (int)Math.Min((long)count * BytesPerRow, Length - offset);
            var buf = new byte[bytes];
            using (var s = _open())
            {
                s.Seek(offset, SeekOrigin.Begin);
                var got = 0;
                while (got < bytes)
                {
                    var n = s.Read(buf, got, bytes - got);
                    if (n <= 0) break;
                    got += n;
                }
                bytes = got;
            }
            for (var p = 0; p < bytes; p += BytesPerRow)
                rows.Add(Format(offset + p, buf.AsSpan(p, Math.Min(BytesPerRow, bytes - p))));
            return rows;
        }

        static string Format(long offset, ReadOnlySpan<byte> row)
        {
            var sb = new StringBuilder(80);
            sb.Append(offset.ToString("X8")).Append("  ");
            for (var i = 0; i < BytesPerRow; i++)
            {
                if (i == 8) sb.Append(' ');
                if (i < row.Length) sb.Append(row[i].ToString("X2")); else sb.Append("  ");
                if (i < BytesPerRow - 1) sb.Append(' ');
            }
            sb.Append("  ");
            foreach (var b in row) sb.Append(b >= 0x20 && b < 0x7F ? (char)b : '.');
            return sb.ToString();
        }
    }
}
