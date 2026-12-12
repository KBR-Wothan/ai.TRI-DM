using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Testing
{
    /// <summary>
    /// Listenquelle für Tests: liefert ihre Einträge in Blöcken zu <see cref="Chunk"/>, zählt die Läufe (<see cref="Runs"/>). Mit
    /// <see cref="HoldAfterFirst"/> wartet sie nach dem ersten Block (abbrechbar); <see cref="Next"/> liefert für spätere Läufe andere
    /// Einträge; <see cref="Script"/> ersetzt den ganzen Lauf (z. B. erst Add, dann Replace).
    /// </summary>
    public sealed class TestListSource : ListSource
    {
        readonly string _title;
        readonly string? _baseDir;
        readonly IReadOnlyList<ListEntry> _entries;
        int _runs;

        public TestListSource(string title, string? baseDir, IReadOnlyList<ListEntry> entries, ListKind kind = ListKind.Search, bool hits = false)
        {
            _title = title;
            _baseDir = baseDir;
            _entries = entries;
            Kind = kind;
            HasHits = hits;
        }

        public override string Title => _title;
        public override string? BaseDir => _baseDir;
        public override ListKind Kind { get; }
        public override bool HasHits { get; }

        public int Chunk { get; set; } = 1000;
        public int Runs => Volatile.Read(ref _runs);
        public ManualResetEventSlim? HoldAfterFirst { get; set; }
        public Func<IReadOnlyList<ListEntry>>? Next { get; set; }
        public Func<IListSink, CancellationToken, Task>? Script { get; set; }

        public override async Task RunAsync(IListSink sink, CancellationToken ct)
        {
            int run = Interlocked.Increment(ref _runs);
            if (Script != null)
            {
                await Script(sink, ct).ConfigureAwait(false);
                return;
            }
            IReadOnlyList<ListEntry> list = run > 1 && Next != null ? Next() : _entries;
            for (int i = 0; i < list.Count; i += Chunk)
            {
                ct.ThrowIfCancellationRequested();
                sink.Add(list.Skip(i).Take(Chunk).ToList());
                if (i == 0 && HoldAfterFirst != null) HoldAfterFirst.Wait(ct);
            }
            ct.ThrowIfCancellationRequested();
        }

        /// <summary>Ein Eintrag aus einem Ordner (Datei oder Ordner) – wie eine Quelle ihn liefert.</summary>
        public static ListEntry Entry(string dir, string name, bool isDir = false, long size = 1, string? relDir = null, Snippet? hit = null,
            string? note = null)
            => new(dir, new FileEntry { Name = name, Kind = isDir ? EntryKind.Directory : EntryKind.File, Size = size }, relDir, hit, note);
    }
}
