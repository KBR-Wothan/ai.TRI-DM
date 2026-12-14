using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>Was <see cref="McpLineReader.ReadAsync"/> las: eine Zeile, eine zu lange (verworfen), eine ohne gültiges UTF-8 oder das Ende.</summary>
    public enum McpLineKind { Line, TooLong, BadUtf8, End }

    /// <summary>Ergebnis eines Lesens; <see cref="Text"/> nur bei <see cref="McpLineKind.Line"/>.</summary>
    public readonly record struct McpLineRead(McpLineKind Kind, string? Text);

    /// <summary>
    /// Liest Zeilen (bis „\n“, ein „\r“ davor fällt weg) als strenges UTF-8 aus einem Strom – gepuffert, damit mehrere Nachrichten in einem Stück
    /// ankommen dürfen. Eine Zeile über <c>maxBytes</c> wird bis zu ihrem Ende überlesen und als <see cref="McpLineKind.TooLong"/> gemeldet; die
    /// Verbindung bleibt brauchbar. Endet der Strom mitten in einer Zeile, gilt der Rest als letzte Zeile. Nicht für mehrere Leser zugleich.
    /// </summary>
    public sealed class McpLineReader(Stream stream, int maxBytes)
    {
        static readonly UTF8Encoding Strict = new(false, true);

        readonly byte[] _buffer = new byte[64 * 1024];
        readonly MemoryStream _line = new();
        int _start, _end;
        bool _eof;

        public async Task<McpLineRead> ReadAsync(CancellationToken ct)
        {
            _line.SetLength(0);
            bool tooLong = false;
            while (true)
            {
                if (_start == _end)
                {
                    if (_eof) return Finish(tooLong, atEnd: true);
                    int read = await stream.ReadAsync(_buffer.AsMemory(), ct).ConfigureAwait(false);
                    _start = 0;
                    _end = read;
                    if (read == 0)
                    {
                        _eof = true;
                        continue;
                    }
                }
                int newline = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
                int stop = newline >= 0 ? newline : _end;
                if (!tooLong)
                {
                    if (_line.Length + (stop - _start) > (long)maxBytes + 1) tooLong = true;   // + 1: ein „\r“ vor dem Zeilenende
                    else _line.Write(_buffer, _start, stop - _start);
                }
                _start = newline >= 0 ? newline + 1 : _end;
                if (newline >= 0) return Finish(tooLong, atEnd: false);
            }
        }

        McpLineRead Finish(bool tooLong, bool atEnd)
        {
            if (tooLong) return new(McpLineKind.TooLong, null);
            if (atEnd && _line.Length == 0) return new(McpLineKind.End, null);
            byte[] bytes = _line.GetBuffer();
            int length = (int)_line.Length;
            if (length > 0 && bytes[length - 1] == (byte)'\r') length--;
            if (length > maxBytes) return new(McpLineKind.TooLong, null);
            try
            {
                return new(McpLineKind.Line, Strict.GetString(bytes, 0, length));
            }
            catch (DecoderFallbackException)
            {
                return new(McpLineKind.BadUtf8, null);
            }
        }
    }
}
