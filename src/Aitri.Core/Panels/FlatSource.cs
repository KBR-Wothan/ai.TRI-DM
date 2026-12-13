using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Flache Ansicht (Konzept 5.4): alle Dateien unter <c>root</c> und seinen Unterordnern als Liste „Flach: {Ordnername}“ – Ordner selbst
    /// erscheinen nicht, die Spalte „Ordner“ steht relativ zu <c>root</c> (<see cref="ListEntry.RelDir"/>). Durchlauf über
    /// <see cref="TreeWalker"/> mit <c>rules</c> (Links und Junctions nie verfolgt, versteckte und Systemordner nach Einstellung), im
    /// Hintergrund; Blöcke zu höchstens <see cref="ChunkSize"/> Einträgen, und spätestens alle <see cref="FlushInterval"/> erscheint, was
    /// gefunden ist – auch wenn das Lesen eines Ordners gerade stockt. Abbruch (Esc): die Teilliste bleibt (<see cref="PanelTab"/>), samt allem,
    /// was bis dahin gefunden war (der Rest des Puffers wird vor dem Ende noch geliefert).
    /// <para>
    /// Ein Unterordner, der sich nicht lesen lässt, wird nicht still übergangen: der Durchlauf geht weiter, am Ende meldet die Quelle die Liste
    /// als unvollständig (<see cref="IListSink.Incomplete"/>, mit dem Ordner bzw. der Zahl der Ordner). Ist schon <c>root</c> nicht lesbar,
    /// scheitert der Lauf mit dessen <see cref="FsException"/>.
    /// </para>
    /// <para>
    /// Mit Suchindex (<c>index</c>, je Lauf einmal geholt): liegt <c>root</c> in einem vollständigen, erreichbaren Suchort, steht die Liste
    /// sofort aus dem Index da; der Durchlauf ersetzt sie danach mit einem Mal (<see cref="IListSink.Replace"/>, Markierungen bleiben über den
    /// Pfad). Abbruch lässt dann die Liste aus dem Index stehen.
    /// </para>
    /// </summary>
    public sealed class FlatSource : ListSource
    {
        /// <summary>Höchstens so viele Einträge je Block.</summary>
        public const int ChunkSize = 2000;

        /// <summary>Spätestens nach dieser Zeit erscheint, was gefunden ist.</summary>
        public static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(100);

        readonly IFileSystem _fs;
        readonly WalkRules _rules;
        readonly string _root;
        readonly Func<ISearchIndex?>? _index;

        public FlatSource(IFileSystem fs, string root, WalkRules rules, Func<ISearchIndex?>? index = null)
        {
            ArgumentNullException.ThrowIfNull(fs);
            ArgumentException.ThrowIfNullOrEmpty(root);
            ArgumentNullException.ThrowIfNull(rules);
            _fs = fs;
            _rules = rules;
            _root = FsPath.Normalize(root);
            _index = index;
        }

        /// <summary>„Flach: {Ordnername}“, bei einem Laufwerk dessen Wurzel.</summary>
        public override string Title => L.F("Flach: {0}", FsPath.Name(_root));

        public override string? BaseDir => _root;

        public override ListKind Kind => ListKind.Flat;

        public override Task RunAsync(IListSink sink, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(sink);
            return Task.Run(() => Run(sink, ct), ct);
        }

        void Run(IListSink sink, CancellationToken ct)
        {
            var unreadable = new List<string>();   // Unterordner, die sich nicht (ganz) lesen ließen
            FsException? rootError;
            if (FromIndex(sink, ct))
            {
                // die Liste steht schon (aus dem Index): der Durchlauf ersetzt sie am Ende mit einem Mal – Markierungen bleiben über den Pfad;
                // ein Abbruch (Esc) lässt die Liste aus dem Index stehen
                var all = new List<ListEntry>();
                rootError = Walk(all.Add, unreadable, ct);
                ct.ThrowIfCancellationRequested();
                if (rootError == null) sink.Replace(all);
            }
            else rootError = WalkInChunks(sink, unreadable, ct);

            ct.ThrowIfCancellationRequested();
            if (rootError != null) ExceptionDispatchInfo.Throw(rootError);
            if (unreadable.Count == 1)
                sink.Incomplete(L.F("Nicht lesbar: {0} – Liste unvollständig", FsPath.RelativeTo(_root, unreadable[0], _fs.NameComparer) ?? unreadable[0]));
            else if (unreadable.Count > 1)
                sink.Incomplete(L.F("{0} Ordner nicht lesbar – Liste unvollständig", unreadable.Count));
        }

        /// <summary>
        /// Konzept 5.4: liegt <c>root</c> in einem Suchort, dessen Erstaufbau fertig ist (und der erreichbar ist), kommt die Liste zuerst aus dem
        /// Index (<see cref="ISearchIndex.FilesUnder"/>, sofort). Der Index wird einmal je Lauf geholt (F1: er kann wechseln). true = geliefert.
        /// Ist er nicht zu gebrauchen (entsorgt, nicht lesbar), bleibt es beim Durchlauf – der Index beschleunigt nur.
        /// </summary>
        bool FromIndex(IListSink sink, CancellationToken ct)
        {
            if (_index?.Invoke() is not { } index) return false;
            bool delivered = false;
            try
            {
                if (index.RootOf(_root) is not { Complete: true, Reachable: true }) return false;
                var chunk = new List<ListEntry>();
                string? lastDir = null, rel = null;
                foreach (IndexedFile f in index.FilesUnder(_root, ct))
                {
                    string dir = FsPath.Parent(f.Path) ?? _root;
                    if (!string.Equals(dir, lastDir, StringComparison.Ordinal))
                    {
                        lastDir = dir;
                        rel = FsPath.RelativeTo(_root, dir, _fs.NameComparer);
                    }
                    chunk.Add(new ListEntry(dir, f.Entry, rel));
                    if (chunk.Count < ChunkSize) continue;
                    sink.Add(chunk);
                    delivered = true;
                    chunk = new List<ListEntry>();
                }
                if (chunk.Count > 0) sink.Add(chunk);
                return true;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // z. B. gerade übernommen oder gelöscht (entsorgt) oder nicht lesbar
                Trace.TraceWarning(@"FlatSource: Index nicht nutzbar: " + e.GetType().Name + @": " + e.Message);
                return delivered;   // schon Geliefertes ersetzt der Durchlauf
            }
        }

        /// <summary>Der Durchlauf: jeder Eintrag an <paramref name="add"/>, nicht lesbare Unterordner in <paramref name="unreadable"/>; Rückgabe: der Fehler von <c>root</c> oder null.</summary>
        FsException? Walk(Action<ListEntry> add, List<string> unreadable, CancellationToken ct)
        {
            FsException? rootError = null;
            void OnError(string dir, FsException e)
            {
                if (_fs.NameComparer.Equals(dir, _root)) rootError ??= e;
                else unreadable.Add(dir);
            }

            string? lastDir = null, rel = null;
            foreach (WalkItem item in TreeWalker.Walk(_fs, _root, _rules, includeDirs: false, OnError, ct))
            {
                // die Einträge eines Ordners kommen zusammen: der relative Ordner einmal je Ordner
                if (!string.Equals(item.Dir, lastDir, StringComparison.Ordinal))
                {
                    lastDir = item.Dir;
                    rel = FsPath.RelativeTo(_root, item.Dir, _fs.NameComparer);
                }
                add(new ListEntry(item.Dir, item.Entry, rel));
            }
            return rootError;
        }

        /// <summary>Der Durchlauf, stückweise sichtbar: Blöcke zu <see cref="ChunkSize"/>, spätestens alle <see cref="FlushInterval"/>.</summary>
        FsException? WalkInChunks(IListSink sink, List<string> unreadable, CancellationToken ct)
        {
            var gate = new object();
            var buffer = new List<ListEntry>();
            bool open = true;   // unter gate; false: nichts mehr liefern (fertig oder abgebrochen)

            // unter gate: aus dem Durchlauf (voller Block) und aus dem Zeitgeber (stockt das Lesen, erscheint trotzdem, was da ist)
            void Flush()
            {
                if (!open || buffer.Count == 0) return;
                List<ListEntry> chunk = buffer;
                buffer = new List<ListEntry>();
                sink.Add(chunk);
            }

            using (new Timer(_ =>
            {
                lock (gate)
                {
                    if (!ct.IsCancellationRequested) Flush();
                }
            }, null, FlushInterval, FlushInterval))
            {
                bool deliver = false;   // fertig oder abgebrochen: der Rest im Puffer erscheint noch (nicht bei einem Programmfehler)
                try
                {
                    FsException? rootError = Walk(entry =>
                    {
                        lock (gate)
                        {
                            buffer.Add(entry);
                            if (buffer.Count >= ChunkSize) Flush();
                        }
                    }, unreadable, ct);
                    deliver = true;
                    return rootError;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    deliver = true;   // Abbruch (Esc): Gefundenes bleibt – auch, was noch auf den nächsten Block wartet
                    throw;
                }
                finally
                {
                    // danach liefert auch ein Zeitgeber, der gerade noch läuft, nichts mehr
                    lock (gate)
                    {
                        if (deliver) Flush();
                        open = false;
                    }
                }
            }
        }
    }
}
