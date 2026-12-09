using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Liest einen Ordner auf dem Thread-Pool und liefert ihn in Blöcken. Der erste Block kommt spätestens nach
    /// 500 Einträgen oder 50 ms, die weiteren nach <c>chunkSize</c> Einträgen (oder wenn das Lesen stockt, nach 250 ms).
    /// <c>onChunk</c> und <c>onSlow</c> werden vom Hintergrundthread aufgerufen; wer eine Oberfläche hat, marshalt selbst.
    /// Es gibt immer mindestens einen Block (bei einem leeren Ordner einen leeren). Abbruch wirft <see cref="OperationCanceledException"/>,
    /// Dateisystemfehler (auch ein fehlender Ordner) werfen <see cref="FsException"/>.
    /// </summary>
    public sealed class DirectoryLoader
    {
        const int FirstChunkEntries = 500;
        const int FirstChunkMs = 50;
        const int StalledChunkMs = 250;

        readonly IFileSystem _fs;
        readonly TimeSpan _slowAfter;
        readonly int _chunkSize;

        public DirectoryLoader(IFileSystem fs, TimeSpan slowAfter, int chunkSize)
        {
            _fs = fs;
            _slowAfter = slowAfter;
            _chunkSize = Math.Max(1, chunkSize);
        }

        /// <summary>Nach dieser Zeit ohne Ende gilt ein Ordner als „antwortet nicht“ (auch PanelTab nutzt sie für das Öffnen der Überwachung).</summary>
        public TimeSpan SlowAfter => _slowAfter;

        public Task LoadAsync(string dir, Action<IReadOnlyList<FileEntry>> onChunk, Action onSlow, CancellationToken ct)
            => Task.Run(() => Run(dir, onChunk, onSlow, ct), ct);

        void Run(string dir, Action<IReadOnlyList<FileEntry>> onChunk, Action onSlow, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            bool finished = false;
            var gate = new object();
            using var slow = new Timer(_ =>
            {
                lock (gate)
                {
                    if (finished || ct.IsCancellationRequested) return;
                    onSlow();
                }
            }, null, _slowAfter, Timeout.InfiniteTimeSpan);
            try
            {
                var buffer = new List<FileEntry>();
                var watch = Stopwatch.StartNew();
                bool first = true;
                long lastFlushMs = 0;
                foreach (var e in _fs.Enumerate(dir, ct))
                {
                    ct.ThrowIfCancellationRequested();
                    buffer.Add(e);
                    long now = watch.ElapsedMilliseconds;
                    bool flush = first
                        ? buffer.Count >= FirstChunkEntries || now >= FirstChunkMs
                        : buffer.Count >= _chunkSize || now - lastFlushMs >= StalledChunkMs;
                    if (!flush) continue;
                    var chunk = buffer;
                    buffer = new List<FileEntry>();
                    first = false;
                    lastFlushMs = now;
                    onChunk(chunk);
                }
                ct.ThrowIfCancellationRequested();
                if (buffer.Count > 0 || first) onChunk(buffer);
            }
            finally
            {
                lock (gate) finished = true;
            }
        }
    }
}
