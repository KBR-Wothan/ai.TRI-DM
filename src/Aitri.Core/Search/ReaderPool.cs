using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Die Leseprozesse für Dokumenttext (Konzept 5.2): höchstens <c>slots</c> (Vorgabe 2) Leser gleichzeitig – für Indexer und Suche ohne Index
    /// <b>zusammen</b>, je ai.TRI-Prozess (F40; der abgeschottete Einzelleser für KI und Belegeingang zählt nicht mit). Wartende Anfragen der
    /// Suche (<c>interactive</c>) kommen vor denen des Indexers dran; ihre Leser laufen mit normaler Priorität, die des Indexers mit niedriger
    /// (F7: <c>create(lowPriority)</c>). Ein ruhender Leser der anderen Priorität wird dafür beendet und ersetzt. Ruhende Leser (jeder hält einen
    /// Leseprozess) werden nach <see cref="IdleTimeout"/> beendet.
    /// <para>Ein Leser, der mit einer Ausnahme scheitert (z. B. <see cref="FsException"/>: der Leseprozess lässt sich nicht starten), wird
    /// verworfen; die Ausnahme geht an den Aufrufer. Ein Abbruch über ct behält den Leser.</para>
    /// </summary>
    public sealed class ReaderPool : IAsyncDisposable
    {
        readonly Func<bool, IIndexTextReader> _create;
        readonly int _slots;
        readonly object _lock = new();
        /// <summary>Ruhende Leser, der älteste zuerst.</summary>
        readonly List<Reader> _idle = [];
        readonly LinkedList<Waiter> _interactive = new(), _background = new();
        /// <summary>Belegte Plätze: Leser in Benutzung, ruhend oder gerade zugeteilt.</summary>
        int _used;
        Timer? _trim;
        bool _disposed;

        /// <param name="create">Baut einen Leser; das Argument sagt, ob er mit niedriger Priorität laufen soll.</param>
        /// <param name="slots">Höchstens so viele Leser gleichzeitig.</param>
        public ReaderPool(Func<bool, IIndexTextReader> create, int slots = 2)
        {
            ArgumentNullException.ThrowIfNull(create);
            ArgumentOutOfRangeException.ThrowIfLessThan(slots, 1);
            _create = create;
            _slots = slots;
        }

        /// <summary>So lange bleibt ein ruhender Leser (samt Leseprozess) bereit, dann wird er beendet.</summary>
        public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(30);

        sealed class Reader(IIndexTextReader inner, bool low)
        {
            public IIndexTextReader Inner { get; } = inner;
            public bool Low { get; } = low;
            public long IdleSince;
        }

        /// <summary>Eine wartende Anfrage; ihr Ergebnis ist ein Leser oder null (= ein Platz ist frei, einen neuen bauen).</summary>
        sealed class Waiter(bool interactive)
        {
            public bool Interactive { get; } = interactive;
            public TaskCompletionSource<Reader?> Grant { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public LinkedListNode<Waiter>? Node;
        }

        /// <summary>
        /// Liest den Text einer Datei, sobald ein Platz frei ist. <paramref name="interactive"/>: Suche ohne Index (Vorrang, normale Priorität);
        /// sonst der Indexer (niedrige Priorität). Ausnahmen wie <see cref="IIndexTextReader.ReadAsync"/>.
        /// </summary>
        public async Task<IndexText> ReadAsync(string path, bool interactive, CancellationToken ct)
        {
            ArgumentException.ThrowIfNullOrEmpty(path);
            Reader reader = await AcquireAsync(interactive, ct).ConfigureAwait(false);
            bool keep = true;
            try
            {
                return await reader.Inner.ReadAsync(path, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;   // der Leser bleibt brauchbar (sein Prozess ist beendet, der nächste startet neu)
            }
            catch
            {
                keep = false;   // z. B. Leseprozess nicht startbar: verwerfen, der nächste Versuch bekommt einen frischen
                throw;
            }
            finally
            {
                Release(reader, keep);
            }
        }

        async Task<Reader> AcquireAsync(bool interactive, CancellationToken ct)
        {
            bool low = !interactive;
            Reader? swap = null;
            Waiter? wait = null;
            lock (_lock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                ct.ThrowIfCancellationRequested();
                int same = _idle.FindIndex(r => r.Low == low);
                if (same >= 0)
                {
                    Reader r = _idle[same];
                    _idle.RemoveAt(same);
                    return r;
                }
                if (_used < _slots) _used++;                      // freier Platz: neuer Leser
                else if (_idle.Count > 0)
                {
                    swap = _idle[0];                                // ruhender Leser der anderen Priorität: ersetzen
                    _idle.RemoveAt(0);
                }
                else
                {
                    wait = new Waiter(interactive);
                    wait.Node = (interactive ? _interactive : _background).AddLast(wait);
                }
            }
            // erst beenden, dann den neuen bauen: nie mehr Leseprozesse als Plätze, auch nicht kurz
            if (swap != null) await DisposeAsync(swap.Inner).ConfigureAwait(false);
            if (wait == null) return Build(low);

            Reader? granted;
            using (ct.Register(() => Withdraw(wait, ct)))
                granted = await wait.Grant.Task.ConfigureAwait(false);
            return granted ?? Build(low);
        }

        /// <summary>Ein Platz ist schon belegt: den Leser bauen; scheitert das, wird der Platz wieder frei.</summary>
        Reader Build(bool low)
        {
            try
            {
                return new Reader(_create(low), low);
            }
            catch
            {
                Release(null, keep: false);
                throw;
            }
        }

        /// <summary>Abbruch einer wartenden Anfrage; wurde ihr schon ein Platz zugeteilt, gibt <see cref="ReadAsync"/> ihn zurück.</summary>
        void Withdraw(Waiter w, CancellationToken ct)
        {
            lock (_lock)
            {
                if (w.Node?.List == null) return;
                w.Node.List.Remove(w.Node);
            }
            w.Grant.TrySetCanceled(ct);
        }

        /// <summary>
        /// Gibt einen Platz zurück (<paramref name="reader"/> null: nur der Platz). Wartet jemand, bekommt er ihn – Suche vor Indexer – samt Leser,
        /// wenn die Priorität passt; sonst ruht der Leser.
        /// </summary>
        void Release(Reader? reader, bool keep)
        {
            Reader? drop = keep ? null : reader;
            if (!keep) reader = null;
            Waiter? next = null;
            Reader? grant = null;
            lock (_lock)
            {
                if (_disposed)
                {
                    drop = reader ?? drop;
                    _used--;
                }
                else
                {
                    LinkedList<Waiter> queue = _interactive.Count > 0 ? _interactive : _background;
                    if (queue.First is { } node)
                    {
                        next = node.Value;
                        queue.RemoveFirst();
                        next.Node = null;
                        if (reader != null && reader.Low == !next.Interactive) grant = reader;
                        else drop ??= reader;                       // andere Priorität: beenden, der Wartende baut einen neuen
                    }
                    else if (reader != null)
                    {
                        reader.IdleSince = Stopwatch.GetTimestamp();
                        _idle.Add(reader);
                        _trim ??= new Timer(_ => Trim(), null, IdleTimeout, Timeout.InfiniteTimeSpan);
                    }
                    else _used--;
                }
            }
            if (next == null)
            {
                if (drop != null) Dispose(drop);
                return;
            }
            // der Wartende baut seinen Leser erst, wenn der alte beendet ist (nie mehr Leseprozesse als Plätze)
            if (drop == null) next.Grant.TrySetResult(grant);
            else _ = HandOverAsync(drop, next, grant);
        }

        /// <summary>Beendet Leser, die länger als <see cref="IdleTimeout"/> ruhen.</summary>
        void Trim()
        {
            var old = new List<Reader>();
            lock (_lock)
            {
                _trim?.Dispose();
                _trim = null;
                if (_disposed) return;
                long now = Stopwatch.GetTimestamp();
                for (int i = _idle.Count - 1; i >= 0; i--)
                {
                    if (Stopwatch.GetElapsedTime(_idle[i].IdleSince, now) < IdleTimeout) continue;
                    old.Add(_idle[i]);
                    _idle.RemoveAt(i);
                    _used--;
                }
                if (_idle.Count > 0) _trim = new Timer(_ => Trim(), null, IdleTimeout, Timeout.InfiniteTimeSpan);
            }
            foreach (Reader r in old) Dispose(r);
        }

        static void Dispose(Reader r) => _ = DisposeAsync(r.Inner);

        static async Task HandOverAsync(Reader drop, Waiter next, Reader? grant)
        {
            await DisposeAsync(drop.Inner).ConfigureAwait(false);
            next.Grant.TrySetResult(grant);
        }

        static async Task DisposeAsync(IIndexTextReader r)
        {
            try
            {
                if (r is IAsyncDisposable ad) await ad.DisposeAsync().ConfigureAwait(false);
                else if (r is IDisposable d) d.Dispose();
            }
            catch (Exception e)
            {
                Trace.TraceWarning(@"ReaderPool: Beenden eines Lesers warf " + e.GetType().Name + @": " + e.Message);
            }
        }

        /// <summary>Beendet die ruhenden Leser; wartende Anfragen scheitern, Leser in Benutzung werden nach ihrer Anfrage beendet.</summary>
        public async ValueTask DisposeAsync()
        {
            List<Reader> idle;
            List<Waiter> waiting;
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                _trim?.Dispose();
                _trim = null;
                idle = [.. _idle];
                _used -= _idle.Count;
                _idle.Clear();
                waiting = [.. _interactive, .. _background];
                _interactive.Clear();
                _background.Clear();
            }
            foreach (Waiter w in waiting) w.Grant.TrySetException(new ObjectDisposedException(nameof(ReaderPool)));
            foreach (Reader r in idle) await DisposeAsync(r.Inner).ConfigureAwait(false);
        }
    }
}
