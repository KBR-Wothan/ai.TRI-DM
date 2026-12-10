using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Seitenweises Lesen großer Textdateien. Ein Hintergrundlauf (<see cref="IndexAsync"/>) merkt sich nur Zeilen-Offsets – und zwar
    /// jeden <see cref="Stride"/>-ten Zeilenanfang (bei vollem Index jeden 2., 4., … – Obergrenze 32 MB) in <c>long[]</c>-Blöcken, nie den Inhalt. <see cref="ReadLines"/> springt zum nächsten
    /// gemerkten Anfang davor und liest nur den benötigten Bereich; das darf schon während des Indexlaufs aus einem anderen Thread geschehen.
    /// Gelesen wird jeweils mit einem eigenen Stream aus <c>open</c>; eine gesperrte Datei meldet <c>open</c> als <see cref="FsException"/>.
    /// Zeilen über <c>maxLineChars</c> Zeichen werden in Teilzeilen gebrochen (Datei ohne Umbrüche). Eine BOM gehört nicht zur ersten Zeile.
    /// </summary>
    public sealed class TextPager : IDisposable
    {
        public const int Stride = 64;                     // Anfangsschrittweite; wächst bei vollem Index (siehe MaxCheckpointsDefault)
        public const int MaxCheckpointsDefault = 4 << 20; // 4 Mi Einträge = 32 MB
        const int BlockSize = 16384;      // 128 KB je Block
        const int IndexChunk = 1 << 20;
        const int ReadChunk = 1 << 16;
        const int FindBatch = 1000;

        readonly Func<Stream> _open;
        readonly Encoding _enc;
        readonly int _max;
        readonly int _maxCheckpoints;
        readonly LineScanner.Kind _kind;

        readonly object _gate = new();
        readonly List<long[]> _blocks = new();
        long _checkpoints;     // Zahl der gespeicherten Anfänge
        long _stride = Stride; // gespeichert wird jeder _stride-te Zeilenanfang
        long _started;         // Zahl der bisher gefundenen Zeilenanfänge
        bool _complete;
        bool _running;
        volatile bool _disposed;

        public TextPager(Func<Stream> open, Encoding enc, int maxLineChars = 4096)
            : this(open, enc, maxLineChars, MaxCheckpointsDefault) { }

        /// <param name="maxCheckpoints">Obergrenze der gemerkten Anfänge; ist sie erreicht, wird jeder zweite verworfen und die Schrittweite verdoppelt.</param>
        internal TextPager(Func<Stream> open, Encoding enc, int maxLineChars, int maxCheckpoints)
        {
            _open = open ?? throw new ArgumentNullException(nameof(open));
            _enc = enc ?? throw new ArgumentNullException(nameof(enc));
            _max = Math.Max(1, maxLineChars);
            _maxCheckpoints = Math.Max(2, maxCheckpoints);
            _kind = LineScanner.KindOf(enc);
        }

        /// <summary>Zeilen, die vollständig bekannt und lesbar sind (die gerade angefangene letzte zählt erst, wenn der Lauf fertig ist).</summary>
        public long KnownLines { get { lock (_gate) return _complete ? _started : Math.Max(0, _started - 1); } }

        public bool IndexComplete { get { lock (_gate) return _complete; } }

        /// <summary>Größe der Indexeinträge in Byte (nur Zeilen-Offsets, nie Inhalt).</summary>
        internal long IndexBytes { get { lock (_gate) return _checkpoints * sizeof(long); } }

        /// <summary>Baut den Zeilenindex stückweise im Hintergrund auf. Fortschritt: gelesene Bytes. Abbruch löst <see cref="OperationCanceledException"/> aus;
        /// bis dahin Gefundenes bleibt lesbar. Gesperrte Datei: <see cref="FsException"/>. Wird das Objekt währenddessen freigegeben, endet der Lauf mit
        /// <see cref="ObjectDisposedException"/>.</summary>
        public Task IndexAsync(IProgress<long>? progress, CancellationToken ct)
        {
            ThrowIfDisposed();
            lock (_gate)
            {
                if (_running) throw new InvalidOperationException("Index läuft bereits");
                _running = true;
                _blocks.Clear(); _checkpoints = 0; _stride = Stride; _started = 0; _complete = false;
            }
            return Task.Run(() =>
            {
                try { IndexCore(progress, ct); }
                finally { lock (_gate) _running = false; }
            }, CancellationToken.None);
        }

        void IndexCore(IProgress<long>? progress, CancellationToken ct)
        {
            using var s = _open();
            var head = new byte[4];
            var headLen = ReadFully(s, head, 0, 4);
            var bom = BomLength(head.AsSpan(0, headLen));
            s.Seek(bom, SeekOrigin.Begin);

            var scanner = new LineScanner(_kind, _max, bom);
            var cps = new List<(long Line, long Offset)>();
            long n = 0;
            long stride = Stride;
            void Emit(long p) { if (n % stride == 0) cps.Add((n, p)); n++; }

            var buf = new byte[IndexChunk + 8];
            var carry = 0;
            long bufOffset = bom;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                ThrowIfDisposed();
                var read = s.Read(buf, carry, IndexChunk);
                var eof = read <= 0;
                var total = carry + Math.Max(read, 0);
                var used = scanner.Scan(buf.AsSpan(0, total), bufOffset, eof, Emit);
                carry = total - used;
                if (carry > 0 && used > 0) Buffer.BlockCopy(buf, used, buf, 0, carry);
                bufOffset += used;
                lock (_gate)
                {
                    foreach (var (line, offset) in cps) AddCheckpoint(line, offset);
                    _started = n;
                    if (eof) _complete = true;
                    stride = _stride;
                }
                cps.Clear();
                progress?.Report(bufOffset);
                if (eof) break;
            }
        }

        // unter _gate; Einträge, die nach einer Verdichtung nicht mehr auf der Schrittweite liegen, entfallen
        void AddCheckpoint(long line, long offset)
        {
            if (line % _stride != 0) return;
            var i = _checkpoints++;
            if (i / BlockSize >= _blocks.Count) _blocks.Add(new long[BlockSize]);
            _blocks[(int)(i / BlockSize)][i % BlockSize] = offset;
            if (_checkpoints >= _maxCheckpoints) Compact();
        }

        // unter _gate: jeden zweiten Eintrag verwerfen, Schrittweite verdoppeln
        void Compact()
        {
            var keep = (_checkpoints + 1) / 2;
            for (long j = 1; j < keep; j++)
                _blocks[(int)(j / BlockSize)][j % BlockSize] = _blocks[(int)(2 * j / BlockSize)][2 * j % BlockSize];
            _checkpoints = keep;
            _stride *= 2;
            var blocksNeeded = (int)((keep + BlockSize - 1) / BlockSize);
            if (_blocks.Count > blocksNeeded) _blocks.RemoveRange(blocksNeeded, _blocks.Count - blocksNeeded);
        }

        // liefert Schrittweite und Anfang gemeinsam, damit beide zusammenpassen
        (long BaseIndex, long Offset) Checkpoint(long line)
        {
            lock (_gate)
            {
                var i = line / _stride;
                if (i < 0 || i >= _checkpoints) throw new InvalidOperationException("Zeile noch nicht indiziert");
                return (i * _stride, _blocks[(int)(i / BlockSize)][i % BlockSize]);
            }
        }

        int BomLength(ReadOnlySpan<byte> head)
        {
            var pre = _enc.GetPreamble();
            return pre.Length > 0 && head.Length >= pre.Length && head[..pre.Length].SequenceEqual(pre) ? pre.Length : 0;
        }

        static int ReadFully(Stream s, byte[] buf, int offset, int count)
        {
            var got = 0;
            while (got < count)
            {
                var n = s.Read(buf, offset + got, count - got);
                if (n <= 0) break;
                got += n;
            }
            return got;
        }

        /// <summary>Liest die Zeilen <paramref name="first"/> … (ohne Zeilenende). Nur bekannte Zeilen (<see cref="KnownLines"/>) werden geliefert,
        /// weniger als gewünscht, wenn der Index noch nicht so weit ist oder die Datei endet.</summary>
        public IReadOnlyList<string> ReadLines(long first, int count)
        {
            ThrowIfDisposed();
            if (first < 0) throw new ArgumentOutOfRangeException(nameof(first));
            using var s = _open();
            return ReadRange(s, first, count, KnownLines, CancellationToken.None);
        }

        List<string> ReadRange(Stream s, long first, int count, long known, CancellationToken ct)
        {
            var lines = new List<string>();
            if (count <= 0 || first >= known) return lines;
            count = (int)Math.Min(count, known - first);

            var (baseIndex, baseOffset) = Checkpoint(first);
            var wanted = first + count - baseIndex + 1;       // Anfänge ab baseIndex, einer mehr als Zeilen (Ende der letzten)
            var starts = new List<long>();
            var scanner = new LineScanner(_kind, _max, baseOffset);
            void Emit(long p) { starts.Add(p); if (starts.Count >= wanted) scanner.Stop = true; }

            s.Seek(baseOffset, SeekOrigin.Begin);
            var data = new byte[ReadChunk];
            var len = 0;
            var consumed = 0;
            var eof = false;
            while (!scanner.Stop)
            {
                ct.ThrowIfCancellationRequested();
                if (!eof)
                {
                    if (len + ReadChunk > data.Length) Array.Resize(ref data, Math.Max(data.Length * 2, len + ReadChunk));
                    var n = s.Read(data, len, ReadChunk);
                    if (n <= 0) eof = true; else len += n;
                }
                consumed += scanner.Scan(data.AsSpan(consumed, len - consumed), baseOffset + consumed, eof, Emit);
                if (eof) break;
            }

            var endOfData = baseOffset + len;
            for (var j = first; j < first + count; j++)
            {
                var rel = (int)(j - baseIndex);
                if (rel >= starts.Count) break;
                var lineStart = starts[rel];
                var lineEnd = rel + 1 < starts.Count ? starts[rel + 1] : endOfData;
                lines.Add(Decode(data, (int)(lineStart - baseOffset), (int)(lineEnd - lineStart)));
            }
            return lines;
        }

        string Decode(byte[] data, int offset, int length)
        {
            var t = _enc.GetString(data, offset, length);
            if (t.EndsWith("\r\n", StringComparison.Ordinal)) return t[..^2];
            if (t.Length > 0 && (t[^1] == '\n' || t[^1] == '\r')) return t[..^1];
            return t;
        }

        /// <summary>Sucht ab <paramref name="fromLine"/> (einschließlich) die nächste Zeile mit <paramref name="text"/> und liefert ihre Nummer;
        /// null heißt: in der ganzen Datei nicht gefunden. Läuft der Index noch, wartet die Suche auf weitere Zeilen, bis ein Treffer da ist oder der Index
        /// fertig ist (abbrechbar). Ohne laufenden und ohne fertigen Index (nie gestartet, abgebrochen, fehlgeschlagen) wirft sie
        /// <see cref="InvalidOperationException"/>, statt ewig zu warten. Treffer über den Bruch einer überlangen Zeile hinweg werden nicht gefunden.</summary>
        public Task<long?> FindAsync(string text, long fromLine, bool matchCase, CancellationToken ct)
        {
            ThrowIfDisposed();
            return Task.Run<long?>(async () =>
            {
                if (string.IsNullOrEmpty(text)) return null;
                var cmp = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                using var s = _open();
                var line = Math.Max(0, fromLine);
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    ThrowIfDisposed();
                    long known; bool complete, running;
                    lock (_gate)
                    {
                        complete = _complete; running = _running;
                        known = complete ? _started : Math.Max(0, _started - 1);
                    }
                    if (line >= known)
                    {
                        if (complete) return null;
                        if (!running) throw new InvalidOperationException("Index nicht verfügbar");
                        await Task.Delay(20, ct).ConfigureAwait(false);     // auf weitere Indexstücke warten
                        continue;
                    }
                    var batch = ReadRange(s, line, FindBatch, known, ct);
                    if (batch.Count == 0) return null;
                    for (var i = 0; i < batch.Count; i++)
                        if (batch[i].Contains(text, cmp)) return line + i;
                    line += batch.Count;
                }
            }, CancellationToken.None);
        }

        void ThrowIfDisposed() { if (_disposed) throw new ObjectDisposedException(nameof(TextPager)); }

        /// <summary>Gibt das Objekt frei; laufende Index- und Suchläufe enden mit <see cref="ObjectDisposedException"/>.</summary>
        public void Dispose() => _disposed = true;
    }
}
