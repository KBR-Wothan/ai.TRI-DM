using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Controls;
using Aitri.Views;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;

namespace Aitri
{
    /// <summary>
    /// Ziehen und Ablegen zwischen den Panels und mit anderen Programmen (Avalonia-Datenübergabe, Dateipfade).
    /// <list type="bullet">
    /// <item>Ablegen auf einem Panel = Kopieren in dessen Ordner (auf einer Ordnerzeile: in diesen Ordner), mit Umschalt = Verschieben;
    /// Alt (Verknüpfung, kommt mit Stand 5) gilt bis dahin als Kopieren. Ohne Dialog direkt in die Warteschlange, mit den Kopiervorgaben
    /// der Einstellungen. Nie in denselben Ordner und nie in sich selbst (<see cref="OpChecks.Validate"/>) – das wird gemeldet.</item>
    /// <item>Ziehen aus einer Liste: die markierten Einträge (bzw. der gezogene) – für die Panels als Pfadliste, für andere Programme als
    /// Dateien; aus einem Listen-Tab jeder mit seinem eigenen Ordner. Die Datei-Objekte holt <see cref="ResolveFilesAsync"/> nicht auf dem
    /// UI-Thread (sie prüfen, ob es den Pfad gibt).</item>
    /// <item>Ein Listen-Tab (Suchergebnis, flache Ansicht, zip) ist kein Ziel: Ablegen wird abgelehnt (mit Meldung; beim zip nennt sie das Packen).</item>
    /// <item>Ziehen aus einem zip-Tab ist Entpacken (Festlegung 4): nur in das andere ai.TRI-Panel, nie in andere Programme; die Daten tragen die
    /// Einträge als Quelle (<see cref="ArchiveCommands.SelectionSource"/>, <see cref="CreateZipData"/>), Ablegen reiht ohne Dialog einen
    /// <see cref="ZipExtractJob"/> ein (direkt in den Ordner unter dem Zeiger bzw. des Panels; Umschalt verschiebt nicht – ein zip ist nur lesbar).</item>
    /// </list>
    /// </summary>
    public sealed class DragDropHandler
    {
        /// <summary>Pfadliste für Ziehen innerhalb des Programms (kein Dateisystemzugriff beim Ablegen).</summary>
        static readonly DataFormat<string[]> PanelPaths = DataFormat.CreateInProcessFormat<string[]>("aitri-panel-paths");

        /// <summary>Einträge eines zip-Tabs (Ziehen ins andere Panel = Entpacken) samt der Ansicht, aus der sie kommen.</summary>
        static readonly DataFormat<ZipDrag> ZipEntries = DataFormat.CreateInProcessFormat<ZipDrag>(@"aitri-zip-entries");

        /// <summary>Gezogene Einträge eines zip: die Quelle zum Entpacken und das zip (ein inneres hält der Auftrag fest).</summary>
        sealed record ZipDrag(UnpackSource Source, ZipSource From);

        readonly AppRuntime _rt;
        readonly IUiHost _ui;
        bool _dragging;

        public DragDropHandler(AppRuntime rt, IUiHost ui)
        {
            _rt = rt;
            _ui = ui;
        }

        /// <summary>Macht ein Panel zum Ziel und zur Quelle.</summary>
        public void Attach(FilePanel panel, Side side)
        {
            DragDrop.SetAllowDrop(panel, true);
            panel.AddHandler(DragDrop.DragOverEvent, (_, e) => OnDragOver(side, e));
            panel.AddHandler(DragDrop.DropEvent, (_, e) => OnDrop(panel, side, e));
            panel.DragRequested += (press, items) => _ = StartDragAsync(panel, side, press, items);
        }

        /// <summary>Daten zum Ziehen: die Pfade (für die Panels) und, falls angegeben, die Dateien (für andere Programme).</summary>
        public static DataTransfer CreateData(IReadOnlyList<string> paths, IReadOnlyList<IStorageItem>? files = null)
        {
            var data = new DataTransfer();
            var first = new DataTransferItem();
            first.Set(PanelPaths, paths.ToArray());
            if (files is { Count: > 0 }) first.SetFile(files[0]);
            data.Add(first);
            for (int i = 1; i < (files?.Count ?? 0); i++) data.Add(DataTransferItem.CreateFile(files![i]));
            return data;
        }

        /// <summary>Die abgelegten Pfade: die Pfadliste eines Panels, sonst die lokalen Pfade der Dateien (andere Programme).</summary>
        public static IReadOnlyList<string> ReadPaths(IDataTransfer data)
        {
            if (data.TryGetValue(PanelPaths) is { Length: > 0 } own) return own;
            IStorageItem[]? files = data.TryGetFiles();
            return files == null ? Array.Empty<string>() : files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        }

        /// <summary>Datei-Objekte für andere Programme; prüft die Pfade auf dem Thread-Pool. Fehlende Pfade entfallen.</summary>
        public static Task<IReadOnlyList<IStorageItem>> ResolveFilesAsync(IStorageProvider sp, IReadOnlyList<(string Path, bool IsDir)> items)
            => Task.Run<IReadOnlyList<IStorageItem>>(() =>
            {
                var result = new List<IStorageItem>();
                foreach ((string path, bool isDir) in items)
                {
                    IStorageItem? item = isDir
                        ? sp.TryGetFolderFromPathAsync(path).GetAwaiter().GetResult()
                        : sp.TryGetFileFromPathAsync(path).GetAwaiter().GetResult();
                    if (item != null) result.Add(item);
                }
                return result;
            });

        // ---- Ziel ----

        static bool CanAccept(IDataTransfer data) => data.Contains(PanelPaths) || data.Contains(ZipEntries) || data.Contains(DataFormat.File);

        static bool IsMove(KeyModifiers m) => (m & KeyModifiers.Shift) != 0;

        PanelTab TabOf(Side side) => (side == Side.Left ? _rt.Ws.Left : _rt.Ws.Right).Active;

        void OnDragOver(Side side, DragEventArgs e)
        {
            // eine Liste hat keinen Ordner, in den etwas käme
            if (!CanAccept(e.DataTransfer) || _rt.Services.Queue == null || TabOf(side).IsList) e.DragEffects = DragDropEffects.None;
            else e.DragEffects &= IsMove(e.KeyModifiers) && !e.DataTransfer.Contains(ZipEntries) ? DragDropEffects.Move : DragDropEffects.Copy;
            e.Handled = true;
        }

        void OnDrop(FilePanel panel, Side side, DragEventArgs e)
        {
            e.Handled = true;
            if (!CanAccept(e.DataTransfer)) return;
            if (TabOf(side).IsList)
            {
                // ein zip lässt sich nicht ändern (Konzept 5.1) – der Grund nennt das Packen
                _ui.Notify(TabOf(side).List is ZipSource ? CommandSelection.ZipReadOnlyText(_rt.Services.Keys)
                    : L.T("Eine Liste ist kein Ziel – dort zuerst einen Ordner öffnen."), error: true);
                e.DragEffects = DragDropEffects.None;
                return;
            }
            if (e.DataTransfer.TryGetValue(ZipEntries) is { } zipEntries)
            {
                // aus einem zip-Tab: entpacken (nur kopieren – ein zip ist nur lesbar)
                e.DragEffects = EnqueueExtract(zipEntries, TargetOf(panel, side, e)) ? DragDropEffects.Copy : DragDropEffects.None;
                return;
            }
            // Dateien anderer Programme: Avalonia liefert sie erst nach einer Prüfung je Pfad (wenige, vom Nutzer gezogene Einträge)
            IReadOnlyList<string> paths = ReadPaths(e.DataTransfer);
            if (paths.Count == 0) return;
            bool move = IsMove(e.KeyModifiers);
            string target = TargetOf(panel, side, e);
            e.DragEffects = Enqueue(paths, target, move) ? (move ? DragDropEffects.Move : DragDropEffects.Copy) : DragDropEffects.None;
        }

        /// <summary>Ordner unter dem Mauszeiger (eine Ordnerzeile der Liste), sonst der Ordner des Panels.</summary>
        string TargetOf(FilePanel panel, Side side, DragEventArgs e)
        {
            PanelTab tab = TabOf(side);
            FileListControl list = panel.FileList;
            if (list.ItemAt(e.GetPosition(list)) is { IsParent: false, Entry.IsDir: true } folder) return tab.PathOf(folder);
            return tab.Path;
        }

        /// <summary>Prüft und reiht ein; false (mit Meldung), wenn es nicht geht.</summary>
        bool Enqueue(IReadOnlyList<string> paths, string target, bool move)
        {
            JobQueue? queue = _rt.Services.Queue;
            if (queue == null) return false;
            StringComparer cmp = _rt.Platform.Fs.NameComparer;
            string? invalid = OpChecks.Validate(paths, target, cmp, move);
            if (invalid == null && paths.Any(p => FsPath.Parent(p) is { } parent && cmp.Equals(FsPath.Normalize(parent), FsPath.Normalize(target))))
                invalid = L.T("Quelle und Ziel sind derselbe Ordner.");
            if (invalid != null)
            {
                _ui.Notify(invalid, error: true);
                return false;
            }
            var request = new CopyRequest(paths.ToList(), target, _rt.Services.Settings.Copy.Clone(), move, StartNow: false);
            UndoJournal? undo = _rt.Services.Undo;
            queue.Enqueue(move ? new MoveJob(_rt.Platform, request, undo) : new CopyJob(_rt.Platform, request, undo));
            return true;
        }

        /// <summary>Einträge eines zip-Tabs in <paramref name="target"/> entpacken (direkt hinein, ohne Dialog – wie Ablegen beim Kopieren).</summary>
        bool EnqueueExtract(ZipDrag drag, string target)
        {
            if (_rt.Services.Queue == null) return false;
            ArchiveCommands.EnqueueExtract(_rt.Services, _rt.Platform, new UnpackRequest([drag.Source], target, IntoSubfolder: false), drag.From);
            return true;
        }

        // ---- Quelle ----

        /// <summary>
        /// Daten zum Ziehen aus einem zip-Tab: die Einträge als Quelle zum Entpacken (<see cref="ArchiveCommands.SelectionSource"/>) – nur für die
        /// Panels, keine Dateien für andere Programme. Null, wenn der Tab kein zip zeigt oder nichts zu entpacken ist.
        /// </summary>
        internal static DataTransfer? CreateZipData(PanelTab tab, IReadOnlyList<FileItem> items)
        {
            if (tab.List is not ZipSource zip) return null;
            UnpackSource src = ArchiveCommands.SelectionSource(zip, tab, items);
            if (src.Indexes is not { Count: > 0 }) return null;
            var data = new DataTransfer();
            var item = new DataTransferItem();
            item.Set(ZipEntries, new ZipDrag(src, zip));
            data.Add(item);
            return data;
        }

        async Task StartDragAsync(FilePanel panel, Side side, PointerPressedEventArgs press, IReadOnlyList<FileItem> items)
        {
            if (_dragging || items.Count == 0) return;
            if (TabOf(side).List is ZipSource)
            {
                // Ziehen aus einem zip ist Entpacken – nur ins andere Panel (ohne Dateien für andere Programme), nur Kopieren
                if (CreateZipData(TabOf(side), items) is not { } zipData) return;
                _dragging = true;
                try { await DragDrop.DoDragDropAsync(press, zipData, DragDropEffects.Copy); }
                catch (Exception ex)
                {
                    // bewusst jede Ausnahme: ein gescheitertes Ziehen ändert nichts und darf die Oberfläche nicht beenden
                    Trace.TraceWarning("DragDropHandler: " + ex.GetType().Name + ": " + ex.Message);
                }
                finally
                {
                    _dragging = false;
                }
                return;
            }
            _dragging = true;
            try
            {
                PanelTab tab = TabOf(side);
                var entries = items.Select(i => (tab.PathOf(i), i.Entry.IsDir)).ToList();   // in einer Liste: Ordner des Eintrags
                IReadOnlyList<IStorageItem> files = TopLevel.GetTopLevel(panel)?.StorageProvider is { } sp
                    ? await ResolveFilesAsync(sp, entries)
                    : Array.Empty<IStorageItem>();
                // inzwischen losgelassen: nicht mehr ziehen (sonst würde dort abgelegt, wo der Zeiger gerade steht)
                if (!panel.FileList.IsDragButtonDown) return;
                await DragDrop.DoDragDropAsync(press, CreateData(entries.Select(x => x.Item1).ToList(), files),
                    DragDropEffects.Copy | DragDropEffects.Move);
            }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: ein gescheitertes Ziehen ändert nichts und darf die Oberfläche nicht beenden
                Trace.TraceWarning("DragDropHandler: " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                _dragging = false;
            }
        }
    }
}
