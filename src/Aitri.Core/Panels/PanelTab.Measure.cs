using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    // Ordnergrößen (Konzept 5.2): die Größe eines Ordners wird Ordner für Ordner auf einem Hintergrundfaden berechnet (FolderSizer); das
    // Ergebnis geht über den Dispatcher an die Zeile (FileItem.DirSize). Bis dahin steht der Ordner „wartend“ (DirSizePending). Ein
    // Ordnerwechsel, Neuladen und Esc brechen ab; was bis dahin fertig war, bleibt. Im zip-Tab kommt die Größe sofort aus dem Ordnerbaum
    // (ZipTree.SizeOf), das Dateisystem wird dort nie berührt.
    public sealed partial class PanelTab
    {
        MeasureRun? _measure;        // nur auf dem Dispatcher-Thread geändert
        int _measuring;              // Ordner, deren Ergebnis noch aussteht

        /// <summary>Es werden gerade Ordnergrößen berechnet (Esc bricht ab, <see cref="CancelMeasure"/>).</summary>
        public bool Measuring => Volatile.Read(ref _measuring) > 0;

        /// <summary>
        /// Berechnet die Größe der Ordner unter <paramref name="folders"/> (Dateien, „..“ und Ordner, die schon warten, werden übergangen),
        /// einen nach dem anderen im Hintergrund. In einem Listen-Tab gilt der volle Pfad des Eintrags (<see cref="PathOf"/>), im zip-Tab der
        /// Ordnerbaum des Archivs. Vom Dispatcher-Thread aufrufen.
        /// </summary>
        public void MeasureFolders(IReadOnlyList<FileItem> folders)
        {
            ArgumentNullException.ThrowIfNull(folders);
            if (_disposed) return;
            if (_list is ZipSource zip)
            {
                MeasureInZip(zip, folders);
                return;
            }
            MeasureRun? run = null;
            foreach (FileItem item in folders)
            {
                if (item.IsParent || !item.Entry.IsDir || item.DirSizePending) continue;
                run ??= _measure ??= new MeasureRun(_fs, this);
                item.DirSize = null;
                item.DirSizePending = true;
                Interlocked.Increment(ref _measuring);
                run.Enqueue(item, PathOf(item));
            }
            if (run != null) Raise();
        }

        /// <summary>
        /// Bricht die Berechnung ab: wartende Ordner verlieren ihr „wartend“ (ohne Größe), fertige behalten ihre. Ohne laufende Berechnung
        /// geschieht nichts. Vom Dispatcher-Thread aufrufen.
        /// </summary>
        public void CancelMeasure()
        {
            if (!StopMeasure()) return;
            Raise();
        }

        /// <summary>Beendet die Berechnung ohne <see cref="Changed"/>; true, wenn eine lief.</summary>
        bool StopMeasure()
        {
            MeasureRun? run = _measure;
            _measure = null;
            if (run == null) return false;
            bool any = run.Cancel();
            Interlocked.Exchange(ref _measuring, 0);
            return any;
        }

        /// <summary>Die Größe kommt sofort aus dem Ordnerbaum des Archivs; ist er noch nicht gelesen, geschieht nichts.</summary>
        void MeasureInZip(ZipSource zip, IReadOnlyList<FileItem> folders)
        {
            ZipTree? tree = zip.Tree;
            if (tree == null) return;
            bool any = false;
            foreach (FileItem item in folders)
            {
                if (item.IsParent || !item.Entry.IsDir) continue;
                if (zip.NodeOf(PathOf(item)) is not { IsDir: true } node) continue;
                (long size, _, int files) = tree.SizeOf(node.Inner);
                item.DirSize = new FolderSize(size, files, false, null);
                item.DirSizePending = false;
                any = true;
            }
            if (!any) return;
            View.SizesChanged();
            Raise();
        }

        /// <summary>Das Ergebnis eines Ordners (Dispatcher): nur wenn die Berechnung nicht abgebrochen wurde und die Zeile noch wartet.</summary>
        void ApplyMeasured(MeasureRun run, FileItem item, FolderSize size)
        {
            if (!ReferenceEquals(run, _measure) || _disposed) return;
            Interlocked.Decrement(ref _measuring);
            if (item.DirSizePending)   // sonst hat die Überwachung den Eintrag inzwischen geändert: das Ergebnis ist veraltet
            {
                item.DirSize = size;
                item.DirSizePending = false;
                View.SizesChanged();
            }
            Raise();
        }

        /// <summary>Eine Berechnung: die Warteschlange der Ordner und der Hintergrundfaden, der sie nacheinander abarbeitet.</summary>
        sealed class MeasureRun
        {
            readonly IFileSystem _fs;
            readonly PanelTab _tab;
            readonly CancellationTokenSource _cts = new();
            readonly object _gate = new();
            readonly Queue<(FileItem Item, string Path)> _queue = new();
            readonly List<FileItem> _all = new();   // alle Zeilen dieser Berechnung, für das Zurücknehmen von „wartend“ beim Abbrechen
            bool _worker;

            public MeasureRun(IFileSystem fs, PanelTab tab)
            {
                _fs = fs;
                _tab = tab;
            }

            public void Enqueue(FileItem item, string path)
            {
                bool start;
                lock (_gate)
                {
                    _all.Add(item);
                    _queue.Enqueue((item, path));
                    start = !_worker;
                    _worker = true;
                }
                if (start) _ = Task.Run(Work);
            }

            /// <summary>Hält den Faden an und nimmt allen noch Wartenden das „wartend“; true, wenn welche warteten.</summary>
            public bool Cancel()
            {
                _cts.Cancel();
                bool any = false;
                lock (_gate)
                {
                    _queue.Clear();
                    foreach (FileItem item in _all)
                    {
                        if (!item.DirSizePending) continue;
                        item.DirSizePending = false;
                        any = true;
                    }
                    _all.Clear();
                }
                return any;
            }

            void Work()
            {
                CancellationToken ct = _cts.Token;
                while (true)
                {
                    (FileItem Item, string Path) next;
                    lock (_gate)
                    {
                        if (ct.IsCancellationRequested || !_queue.TryDequeue(out next)) { _worker = false; return; }
                    }
                    FolderSize size;
                    try { size = FolderSizer.Measure(_fs, next.Path, ct); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                    catch (Exception ex)
                    {
                        // kein Fehler des Dateisystems (die meldet Measure als „mindestens“), sondern etwas Unerwartetes: Größe unbekannt
                        Trace.TraceError("PanelTab: Ordnergröße von " + next.Path + ": " + ex.GetType().Name + ": " + ex.Message);
                        size = new FolderSize(0, 0, true, ex.Message);
                    }
                    FileItem item = next.Item;
                    _tab.Post(() => _tab.ApplyMeasured(this, item, size));
                }
            }
        }
    }
}