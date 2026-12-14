using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Aitri
{
    /// <summary>
    /// Gemeinsames für das Lesen der Daten eines zip (<see cref="ZipTemp"/>, <see cref="ZipExtractJob"/>): das Archiv mit Codepage 437 für Namen
    /// ohne UTF-8-Kennzeichen öffnen und einen Eintrag nur so weit lesen, wie er sich ausgibt (<see cref="OpenEntry"/>).
    /// </summary>
    internal static class ZipIo
    {
        /// <summary>Codepage 437: so heißen Einträge ohne UTF-8-Kennzeichen (wie im Zentralverzeichnis, <see cref="ZipCatalog"/>).</summary>
        internal static readonly Encoding Cp437 = CodePagesEncodingProvider.Instance.GetEncoding(437) ?? Encoding.Latin1;

        /// <summary>
        /// Öffnet das Archiv in <paramref name="s"/> zum Lesen (das Archiv gehört dann dem Strom; scheitert das Öffnen, wird der Strom geschlossen);
        /// die Einträge stehen in der Reihenfolge des Zentralverzeichnisses.
        /// </summary>
        internal static ZipArchive OpenRead(Stream s)
        {
            try { return new ZipArchive(s, ZipArchiveMode.Read, leaveOpen: false, entryNameEncoding: Cp437); }
            catch
            {
                s.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Die Daten von <paramref name="entry"/>, geprüft: liefert er mehr als <paramref name="declaredSize"/> (ein präpariertes Archiv), endet
        /// das Lesen mit <see cref="FsException"/> „{Name} enthält mehr Daten als angegeben – nicht entpackt.“, bevor mehr geschrieben ist; am Ende
        /// müssen Länge und Prüfsumme (CRC-32) stimmen, sonst dieselbe Meldung. Beschädigte Daten: „{Name} lässt sich nicht entpacken: …“.
        /// <paramref name="name"/> und <paramref name="shown"/>: wie der Eintrag in Meldungen heißt.
        /// </summary>
        internal static Stream OpenEntry(ZipArchiveEntry entry, long declaredSize, string name, string shown)
        {
            ArgumentNullException.ThrowIfNull(entry);
            try { return new CheckedStream(entry.Open(), declaredSize, entry.Crc32, name, shown); }
            catch (InvalidDataException e) { throw Unreadable(name, shown, e); }
        }

        /// <summary>„{Name} enthält mehr Daten als angegeben – nicht entpackt.“ (mehr Daten oder falsche Prüfsumme).</summary>
        internal static FsException MoreThanDeclared(string name, string shown)
            => new(FsError.Other, shown, L.F("{0} enthält mehr Daten als angegeben – nicht entpackt.", name));

        static FsException Unreadable(string name, string shown, Exception e)
            => new(FsError.Other, shown, L.F("{0} lässt sich nicht entpacken: {1}", name, e.Message));

        /// <summary>Liest einen Eintrag höchstens bis zu seiner angegebenen Größe und prüft am Ende Länge und CRC-32.</summary>
        sealed class CheckedStream(Stream inner, long declared, uint crc, string name, string shown) : Stream
        {
            long _read;
            uint _crc = Crc32.Start;
            bool _checked;

            public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

            public override int Read(Span<byte> buffer)
            {
                int n;
                try { n = inner.Read(buffer); }
                catch (InvalidDataException e) { throw Unreadable(name, shown, e); }
                if (n == 0)
                {
                    // System.IO.Compression hört bei der angegebenen Größe auf: ist der Inhalt größer (oder sonst verfälscht), stimmt die
                    // Prüfsumme nicht – dann gilt der Eintrag als nicht entpackbar, statt still eine abgeschnittene Datei zu liefern
                    if (!_checked && (_read != declared || Crc32.End(_crc) != crc)) throw MoreThanDeclared(name, shown);
                    _checked = true;
                    return 0;
                }
                _read += n;
                // nie mehr als angegeben: ein Eintrag, der sich kleiner ausgibt, als er entpackt ist, füllt nicht den Datenträger
                if (_read > declared) throw MoreThanDeclared(name, shown);
                _crc = Crc32.Append(_crc, buffer[..n]);
                return n;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) inner.Dispose();
                base.Dispose(disposing);
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => _read; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        /// <summary>CRC-32 (wie im zip), ohne zusätzliches Paket.</summary>
        static class Crc32
        {
            public const uint Start = 0xFFFFFFFF;

            static readonly uint[] Table = Make();

            static uint[] Make()
            {
                var t = new uint[256];
                for (uint i = 0; i < 256; i++)
                {
                    uint c = i;
                    for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                    t[i] = c;
                }
                return t;
            }

            public static uint Append(uint crc, ReadOnlySpan<byte> data)
            {
                foreach (byte b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
                return crc;
            }

            public static uint End(uint crc) => crc ^ 0xFFFFFFFF;
        }

        /// <summary>Summe zweier nicht negativer Größen, die bei <see cref="long.MaxValue"/> stehen bleibt (ein präpariertes Verzeichnis läuft nie über).</summary>
        internal static long AddSaturated(long a, long b)
        {
            if (a < 0 || b < 0) return long.MaxValue;   // kann aus dem Katalog nicht kommen – sicherheitshalber „riesig“
            return a > long.MaxValue - b ? long.MaxValue : a + b;
        }
    }
}
