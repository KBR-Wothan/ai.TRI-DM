using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>Ein Eintrag des Zentralverzeichnisses. Index = Stelle im Zentralverzeichnis (für ZipArchive.Entries).</summary>
    public sealed record ZipItem(int Index, string FullName, bool IsDir, long Size, long PackedSize, DateTime ModifiedUtc, bool Encrypted, bool Utf8Name);

    public sealed record ZipCatalogInfo(int EntryCount, bool Zip64, long PackedTotal, long SizeTotal);

    /// <summary>
    /// Liest das Zentralverzeichnis eines zip selbst (Ende-Kennung, zip64-Locator und -Ende, Kopfzeilen) – stückweise, damit die
    /// ersten Einträge schon erscheinen, bevor ein Archiv mit 100.000 Einträgen zu Ende gelesen ist. Die Daten selbst liest später
    /// System.IO.Compression.ZipArchive.
    /// </summary>
    public static class ZipCatalog
    {
        public const int ChunkSize = 2000;

        const uint SigEocd = 0x06054b50, SigLocator64 = 0x07064b50, SigEocd64 = 0x06064b50, SigCentral = 0x02014b50;
        const int MaxComment = 65535;

        /// <summary>Nur „.zip“ – Enter öffnet so eine Datei als Archiv.</summary>
        public static bool IsZipName(string name) => name != null && name.EndsWith(@".zip", StringComparison.OrdinalIgnoreCase);

        static readonly Encoding Cp437 = CodePagesEncodingProvider.Instance.GetEncoding(437) ?? Encoding.Latin1;

        /// <summary>
        /// Liest das Zentralverzeichnis von <paramref name="s"/> (muss suchen können) und liefert die Einträge in Blöcken zu
        /// <see cref="ChunkSize"/> an <paramref name="onChunk"/> (auf einem Thread des Pools). Beschädigt oder kein zip:
        /// <see cref="InvalidDataException"/> mit übersetzter Meldung. Ein Lesefehler des Stroms (z. B. Netzlaufwerk weg) und was
        /// <paramref name="onChunk"/> wirft, kommen unverändert – sie sagen nichts über das Archiv.
        /// </summary>
        public static Task<ZipCatalogInfo> ReadAsync(Stream s, Action<IReadOnlyList<ZipItem>> onChunk, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.Run(() =>
            {
                try { return ReadCore(s, onChunk, ct); }
                catch (ReceiverFailed f) { ExceptionDispatchInfo.Throw(f.InnerException!); throw; }
                catch (EndOfStreamException) { throw Corrupt(); }   // abgeschnitten: das Archiv endet vor seinen eigenen Angaben
                catch (ArgumentException) { throw Corrupt(); }      // Lage oder Länge außerhalb der Datei
            }, ct);
        }

        static InvalidDataException Corrupt() => new(L.T("Das Archiv ist beschädigt oder kein zip-Archiv"));

        /// <summary>Hülle für eine Ausnahme des Empfängers: sie darf nicht als „beschädigt“ gedeutet werden.</summary>
        sealed class ReceiverFailed(Exception inner) : Exception(inner.Message, inner);

        static void Deliver(Action<IReadOnlyList<ZipItem>> onChunk, List<ZipItem> chunk)
        {
            try { onChunk(chunk); }
            catch (Exception e) when (e is not OperationCanceledException) { throw new ReceiverFailed(e); }
        }

        static ZipCatalogInfo ReadCore(Stream s, Action<IReadOnlyList<ZipItem>> onChunk, CancellationToken ct)
        {
            if (!s.CanSeek) throw Corrupt();
            long len = s.Length;
            if (len < 22) throw Corrupt();

            // Ende-Kennung in den letzten 64 KB + 22 Byte suchen
            int tailLen = (int)Math.Min(len, 22 + MaxComment);
            byte[] tail = new byte[tailLen];
            s.Position = len - tailLen;
            s.ReadExactly(tail);
            int at = -1;
            for (int i = tailLen - 22; i >= 0; i--)
            {
                if (U32(tail, i) == SigEocd && i + 22 + U16(tail, i + 20) <= tailLen) { at = i; break; }
            }
            if (at < 0) throw Corrupt();
            long eocdPos = len - tailLen + at;
            long count = U16(tail, at + 10), cdSize = U32(tail, at + 12), cdOffset = U32(tail, at + 16);
            long cdEnd = eocdPos;   // hinter dem Zentralverzeichnis steht die Ende-Kennung (oder das zip64-Ende)
            bool zip64 = false;

            if (eocdPos >= 20)
            {
                byte[] loc = new byte[20];
                s.Position = eocdPos - 20;
                s.ReadExactly(loc);
                if (U32(loc, 0) == SigLocator64)
                {
                    long pos64 = (long)U64(loc, 8);
                    if (pos64 < 0 || pos64 + 56 > len) throw Corrupt();
                    byte[] e64 = new byte[56];
                    s.Position = pos64;
                    s.ReadExactly(e64);
                    if (U32(e64, 0) != SigEocd64) throw Corrupt();
                    count = (long)U64(e64, 32); cdSize = (long)U64(e64, 40); cdOffset = (long)U64(e64, 48);
                    cdEnd = pos64;
                    zip64 = true;
                }
            }
            if (count < 0 || cdSize < 0 || cdOffset < 0 || cdSize > len) throw Corrupt();

            // Daten vor dem Archiv (selbstentpackend): Lage vom Ende her bestimmen
            long start = cdOffset;
            if (start + cdSize != cdEnd) start = cdEnd - cdSize;
            if (start < 0) throw Corrupt();

            s.Position = start;
            var br = new BufferedStream(s, 1 << 16);   // nicht freigeben: das würde auch s schließen
            byte[] fix = new byte[46];
            var chunk = new List<ZipItem>(ChunkSize);
            long consumed = 0, packedTotal = 0, sizeTotal = 0;
            int index = 0;
            while (consumed + 46 <= cdSize)
            {
                ct.ThrowIfCancellationRequested();
                br.ReadExactly(fix);
                if (U32(fix, 0) != SigCentral) throw Corrupt();
                int flags = U16(fix, 8), method = U16(fix, 10);
                int dosTime = U16(fix, 12), dosDate = U16(fix, 14);
                long packed = U32(fix, 20), size = U32(fix, 24);
                int nameLen = U16(fix, 28), extraLen = U16(fix, 30), commentLen = U16(fix, 32);
                long rest = (long)nameLen + extraLen + commentLen;
                if (consumed + 46 + rest > cdSize) throw Corrupt();
                byte[] var = new byte[rest];
                br.ReadExactly(var);
                consumed += 46 + rest;

                DateTime? stamp = null;
                bool needSize = size == 0xFFFFFFFF, needPacked = packed == 0xFFFFFFFF;
                int p = nameLen, end = nameLen + extraLen;
                while (p + 4 <= end)
                {
                    int id = U16(var, p), sz = U16(var, p + 2), d = p + 4;
                    if (d + sz > end) break;
                    if (id == 0x0001)
                    {
                        // zip64: nur die Felder, die im Kopf auf 0xFFFFFFFF stehen, in der Reihenfolge Größe, gepackt, Lage
                        int q = d;
                        if (needSize && q + 8 <= d + sz) { size = (long)U64(var, q); q += 8; zip64 = true; }
                        if (needPacked && q + 8 <= d + sz) { packed = (long)U64(var, q); q += 8; zip64 = true; }
                    }
                    else if (id == 0x5455 && sz >= 5 && (var[d] & 1) != 0)
                    {
                        stamp = DateTime.UnixEpoch.AddSeconds((int)U32(var, d + 1));
                    }
                    p = d + sz;
                }
                if (size < 0 || packed < 0) throw Corrupt();

                bool utf8 = (flags & 0x800) != 0;
                string name = (utf8 ? Encoding.UTF8 : Cp437).GetString(var, 0, nameLen);
                bool isDir = name.EndsWith('/') || name.EndsWith('\\');
                bool encrypted = (flags & 1) != 0 || method == 99;
                chunk.Add(new ZipItem(index, name, isDir, isDir ? 0 : size, isDir ? 0 : packed, stamp ?? FromDos(dosDate, dosTime), encrypted, utf8));
                if (!isDir) { packedTotal += packed; sizeTotal += size; }
                index++;
                if (chunk.Count >= ChunkSize)
                {
                    Deliver(onChunk, chunk);
                    chunk = new List<ZipItem>(ChunkSize);
                }
            }
            if (chunk.Count > 0) Deliver(onChunk, chunk);
            if (index == 0 && count != 0) throw Corrupt();
            return new ZipCatalogInfo(index, zip64, packedTotal, sizeTotal);
        }

        static DateTime FromDos(int date, int time)
        {
            int y = 1980 + (date >> 9), mo = (date >> 5) & 15, d = date & 31;
            int h = time >> 11, mi = (time >> 5) & 63, sec = (time & 31) * 2;
            try { return new DateTime(y, mo, d, h, mi, sec, DateTimeKind.Local).ToUniversalTime(); }
            catch (ArgumentOutOfRangeException) { return new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc); }
        }

        static int U16(byte[] b, int i) => b[i] | b[i + 1] << 8;
        static uint U32(byte[] b, int i) => (uint)(b[i] | b[i + 1] << 8 | b[i + 2] << 16 | b[i + 3] << 24);
        static ulong U64(byte[] b, int i) => U32(b, i) | (ulong)U32(b, i + 4) << 32;
    }
}
