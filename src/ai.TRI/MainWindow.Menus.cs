using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Controls;
using Aitri.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Aitri
{
    // Die Rechtsklickmenüs der Panels (A2), gebaut aus den Befehlen (CommandMenu). Zeile: Rechtsklick auf eine markierte Zeile wirkt auf alle
    // Markierten, auf eine nicht markierte nur auf sie (CommandContext.CurrentOnly) – der Cursor steht schon darauf, die Markierung bleibt.
    // Verfügbarkeit und Ausführung benutzen dieselbe Auswahl (R1). Kontextmenü-Taste/Umschalt+F10 (Befehl app.contextMenu) öffnen das Menü
    // der Cursorzeile. Die Pfadleiste hat ihr eigenes Menü (PathBar).
    // „Weitere Optionen (Windows)“ (shell.systemMenu, nur wenn die Shell ein Windows-Menü hat) ist der letzte Eintrag von Zeilen- und
    // Leerflächenmenü (dort das Menü der freien Fläche des Ordners); Umschalt+Rechtsklick öffnet es direkt, mit den erweiterten Einträgen.
    // Es erscheint am Mauszeiger, wenn ein Rechtsklick es ausgelöst hat, sonst an der Cursorzeile; der UI-Thread wartet nie darauf
    // (ShowSystemMenuAsync).
    public partial class MainWindow
    {
        static readonly CommandMenuEntry Sep = CommandMenuEntry.Separator;
        const string SystemMenuCommand = @"shell.systemMenu";

        ContextMenu? _menu;
        PixelPoint? _systemMenuAt;                  // nur während ein Befehl aus einem Mausmenü startet: die Stelle des Rechtsklicks
        bool _systemMenuExtended;                   // … und ob es Umschalt+Rechtsklick war (erweiterte Einträge)
        CancellationTokenSource? _systemMenuCts;    // das offene Windows-Menü (höchstens eins; ein neues oder das Schließen bricht es ab)

        /// <summary>Hat die Shell ein Windows-Menü (dann ist der Befehl registriert)?</summary>
        bool HasSystemMenu => _rt!.Commands.All.Any(d => d.Id == SystemMenuCommand);

        /// <summary>Das zuletzt geöffnete Rechtsklickmenü, solange es offen ist (für Tests).</summary>
        internal ContextMenu? OpenMenu => _menu is { IsOpen: true } m ? m : null;

        /// <summary>Strg+Klick wirkt in der Mac-Vorlage wie ein Rechtsklick; nach dem Wechsel der Tastenbelegung neu.</summary>
        void ApplyCtrlClick()
        {
            bool mac = Keys.Template == KeyMapTemplates.Mac;
            LeftPanel.CtrlClickIsRightClick = mac;
            RightPanel.CtrlClickIsRightClick = mac;
        }

        /// <summary>Befehl app.contextMenu: das Menü der Cursorzeile des aktiven Panels, an der Zeile (nicht am Mauszeiger).</summary>
        internal void ShowCursorMenu()
        {
            PanelTab tab = _rt!.Ws.Active.Active;
            FileItem? item = tab.View.Current;
            ShowPanelMenu(ActivePanel, item is null or { IsParent: true } ? PanelMenu.EmptyArea : PanelMenu.Row, item, atCursor: true);
        }

        /// <summary>Baut das Menü für die Stelle und öffnet es (am Mauszeiger, bzw. mit <paramref name="atCursor"/> an der Cursorzeile).</summary>
        void ShowPanelMenu(FilePanel panel, PanelMenu kind, FileItem? item, bool atCursor = false)
        {
            if (_rt == null) return;
            PanelTab tab = _rt.Ws.Active.Active;
            bool currentOnly = false;
            bool emptyArea = kind == PanelMenu.EmptyArea;
            bool systemMenu = HasSystemMenu;
            // per Maus: die Stelle des Rechtsklicks (für das Windows-Menü); per Tastatur: die Cursorzeile
            PixelPoint? mouseAt = !atCursor && kind is PanelMenu.Row or PanelMenu.EmptyArea ? MenuScreenPoint(panel) : null;
            string? title = null;
            Func<bool>? unchanged = null;   // Zeile bzw. Tab: gilt das vom Öffnen noch?
            string gone = "";               // die Meldung, wenn nicht
            IReadOnlyList<CommandMenuEntry> entries;
            Control target = panel.FileList;
            switch (kind)
            {
                case PanelMenu.Row when item != null:
                    // nicht markiert: nur diese Zeile, auch wenn andere markiert sind
                    currentOnly = !item.Marked;
                    IReadOnlyList<FileItem> items = CommandSelection.Items(NewContext(currentOnly));
                    title = items.Count == 1 ? Format.Shorten(CommandSelection.DisplayName(tab, items[0])) : L.F("{0} markierte Elemente", items.Count);
                    entries = RowEntries(items.Count > 1, tab.IsList, systemMenu);
                    // festhalten, worauf das Menü wirkt: ändert sich die Liste bis zum Klick, trifft der Befehl sonst die Nachbarzeile (R13);
                    // über die vollen Pfade – in einer Liste können gleiche Namen aus verschiedenen Ordnern stehen
                    string cursor = tab.PathOf(item);
                    string[] paths = items.Select(tab.PathOf).ToArray();
                    bool only = currentOnly;
                    unchanged = () => SameSelection(tab, cursor, paths, only);
                    gone = L.T("Der Eintrag ist nicht mehr da.");
                    break;
                case PanelMenu.Header:
                    target = panel.ColumnHeaderControl;
                    entries = new[] { new CommandMenuEntry("view.columns", "Spalten wählen …") };
                    break;
                case PanelMenu.Tab:
                    target = panel.Tabs;
                    entries = new[]
                    {
                        new CommandMenuEntry("tab.close", "Schließen"),
                        new CommandMenuEntry("tab.duplicate", "Duplizieren"),
                        new CommandMenuEntry("tab.closeOthers", "Andere schließen"),
                    };
                    // der Tab, auf den geklickt wurde (er ist jetzt aktiv): wird bis zum Klick ein anderer aktiv, wirkt das Menü nicht mehr
                    PanelTab clicked = (ReferenceEquals(panel, LeftPanel) ? _rt.Ws.Left : _rt.Ws.Right).Active;
                    unchanged = () => ReferenceEquals(_rt!.Ws.Active.Active, clicked);
                    gone = L.T("Der Tab ist nicht mehr aktiv.");
                    break;
                default:
                    var area = new List<CommandMenuEntry>
                    {
                        new CommandMenuEntry("file.mkdir"),
                        new CommandMenuEntry("file.newFile"),
                        Sep,
                        new CommandMenuEntry("nav.refresh"),
                        Sep,
                        new CommandMenuEntry("view.hidden", "Ausgeblendete Dateien", () => tab.View.ShowHidden),
                        new CommandMenuEntry("view.columns", "Spalten …"),
                    };
                    if (systemMenu) area.AddRange([Sep, new CommandMenuEntry(SystemMenuCommand)]);   // das Menü der freien Fläche des Ordners
                    entries = area;
                    break;
            }
            _menu?.Close();
            ContextMenu menu = CommandMenu.Build(title, entries, _rt.Commands, NewContext(currentOnly, emptyArea), Keys,
                id => RunFromMenu(id, currentOnly, emptyArea, mouseAt, unchanged, gone));
            if (atCursor)
            {
                // per Tastatur: unter dem Namen der Cursorzeile (ohne sichtbare Zeile oben an der Liste)
                FileListControl list = panel.FileList;
                Rect at = list.View is { } v && list.NameCellRect(v.Cursor) is { } r ? r : new Rect(0, 0, 1, 1);
                menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
                menu.PlacementRect = at;
                // Avalonia schließt ein offenes Kontextmenü beim Loslassen der Kontextmenü-Taste bzw. von Umschalt+F10; das Loslassen der
                // Taste, die es gerade geöffnet hat (der Befehl läuft beim Drücken), darf es nicht gleich wieder schließen – nur dieses eine
                // Loslassen: jeder Tastendruck im Menü beendet die Ausnahme
                bool first = true;
                menu.AddHandler(KeyDownEvent, (_, _) => first = false, RoutingStrategies.Tunnel, handledEventsToo: true);
                menu.AddHandler(KeyUpEvent, (_, e) =>
                {
                    if (first && e.Key is Key.Apps or Key.F10) e.Handled = true;
                    first = false;
                }, RoutingStrategies.Tunnel);
            }
            _menu = menu;
            menu.Open(target);
        }

        /// <summary>
        /// Auf einem Eintrag: Öffnen · Ansehen · Bearbeiten | Kopieren · Verschieben · Umbenennen (bei mehreren: Mehrfach-Umbenennen) | In den
        /// Papierkorb · Endgültig löschen | Pfad kopieren | Prüfsummen erstellen · prüfen | Neuer Ordner – in einer Liste statt „Neuer Ordner“ (dort gibt es keinen
        /// Zielordner) „Gehe zu Ordner des Eintrags“ | zuletzt, mit <paramref name="systemMenu"/>, „Weitere Optionen (Windows)“.
        /// </summary>
        static IReadOnlyList<CommandMenuEntry> RowEntries(bool several, bool list, bool systemMenu)
        {
            CommandMenuEntry[] own = OwnRowEntries(several, list);
            return systemMenu ? [.. own, Sep, new CommandMenuEntry(SystemMenuCommand)] : own;
        }

        static CommandMenuEntry[] OwnRowEntries(bool several, bool list) => new[]
        {
            new CommandMenuEntry("nav.open"),
            new CommandMenuEntry("view.file"),
            new CommandMenuEntry("edit.file"),
            Sep,
            new CommandMenuEntry("file.copy"),
            new CommandMenuEntry("file.move"),
            new CommandMenuEntry(several ? "file.multiRename" : "file.rename"),
            Sep,
            new CommandMenuEntry("file.delete"),
            new CommandMenuEntry("file.deletePermanent"),
            Sep,
            new CommandMenuEntry("nav.copyPath"),
            Sep,
            new CommandMenuEntry("checksum.create"),
            new CommandMenuEntry("checksum.verify"),
            Sep,
            new CommandMenuEntry(list ? @"nav.gotoFolder" : "file.mkdir"),
        };

        /// <summary>
        /// Ein Eintrag wurde gewählt: erst nach dem Schließen des Menüs ausführen (seine Fokus-Rückgabe nähme einem Dialog sonst gleich den
        /// Fokus), mit derselben Auswahl wie beim Öffnen; ein inzwischen nicht mehr verfügbarer Befehl meldet seinen Grund. Hat sich die
        /// Auswahl eines Zeilenmenüs seitdem geändert (<paramref name="unchanged"/>: Eintrag verschwunden, anderer Tab …) bzw. ist beim
        /// Tab-Menü ein anderer Tab aktiv geworden, wird nichts ausgeführt, nur <paramref name="gone"/> gemeldet (R13).
        /// </summary>
        void RunFromMenu(string id, bool currentOnly, bool emptyArea, PixelPoint? mouseAt, Func<bool>? unchanged, string gone)
            => _uiDispatcher.Post(() =>
            {
                if (unchanged != null && !unchanged())
                {
                    _ui!.Notify(gone, error: true);
                    return;
                }
                RunMenuCommand(id, currentOnly, emptyArea, mouseAt);
            }, DispatcherPriority.Input);

        /// <summary>
        /// Führt einen Befehl eines Menüs aus; <paramref name="mouseAt"/>: die Stelle des Rechtsklicks, an der ein Windows-Menü erscheint,
        /// <paramref name="extended"/>: Umschalt+Rechtsklick (erweiterte Einträge). Das Windows-Menü übernimmt beides beim Start des Befehls, der
        /// bis dahin ohne Warten läuft; danach gilt es nicht mehr.
        /// </summary>
        void RunMenuCommand(string id, bool currentOnly, bool emptyArea, PixelPoint? mouseAt, bool extended = false)
        {
            _systemMenuAt = mouseAt;
            _systemMenuExtended = extended;
            try { _router!.Execute(id, NewContext(currentOnly, emptyArea)); }
            finally
            {
                _systemMenuAt = null;
                _systemMenuExtended = false;
            }
        }

        /// <summary>
        /// Umschalt+Rechtsklick: gleich „Weitere Optionen (Windows)“ am Mauszeiger, mit den erweiterten Einträgen wie im Explorer – für die Zeile
        /// (wie das Zeilenmenü: markiert alle Markierten, sonst nur sie) bzw. auf der freien Fläche das Menü der freien Fläche des Ordners. Ohne
        /// Windows-Menü (Mac) das eigene Menü; im zip meldet der Befehl seinen Grund.
        /// </summary>
        void ShowSystemMenuAtMouse(FilePanel panel, PanelMenu kind, FileItem? item)
        {
            if (_rt == null) return;
            if (!HasSystemMenu)
            {
                ShowPanelMenu(panel, kind, item);
                return;
            }
            _menu?.Close();
            bool row = kind == PanelMenu.Row && item != null;
            RunMenuCommand(SystemMenuCommand, currentOnly: row && item is { Marked: false }, emptyArea: !row, MenuScreenPoint(panel), extended: true);
        }

        /// <summary>Bildschirmstelle (physische Pixel) des letzten Rechtsklicks in der Liste des Panels.</summary>
        static PixelPoint MenuScreenPoint(FilePanel panel) => panel.FileList.PointToScreen(panel.FileList.MenuPoint);

        /// <summary>Bildschirmstelle unter dem Namen der Cursorzeile des aktiven Panels (wie das Menü per Tastatur).</summary>
        PixelPoint CursorScreenPoint()
        {
            FileListControl list = ActivePanel.FileList;
            Rect cell = list.View is { } v && list.NameCellRect(v.Cursor) is { } r ? r : new Rect(0, 0, 1, 1);
            return list.PointToScreen(cell.BottomLeft);
        }

        /// <summary>
        /// „Weitere Optionen (Windows)“ (<see cref="IUiHost.ShowSystemMenuAsync"/>): das Windows-Menü der Shell am Rechtsklick bzw. an der
        /// Cursorzeile, Besitzer dieses Fenster. Aufbau und Anzeige laufen auf einem eigenen Faden der Plattform; hier wird nur auf die Aufgabe
        /// gewartet, die Oberfläche bleibt bedienbar. Ein neues Windows-Menü und das Schließen des Fensters brechen ein offenes ab.
        /// <paramref name="background"/>: das Menü der freien Fläche des Ordners; nach Umschalt+Rechtsklick mit den erweiterten Einträgen.
        /// </summary>
        internal async Task ShowSystemMenuAsync(IReadOnlyList<string> paths, bool background)
        {
            PixelPoint at = _systemMenuAt ?? CursorScreenPoint();
            SystemMenuOptions options = (background ? SystemMenuOptions.Background : SystemMenuOptions.None)
                | (_systemMenuExtended ? SystemMenuOptions.ExtendedVerbs : SystemMenuOptions.None);
            _systemMenuAt = null;
            _systemMenuExtended = false;
            nint owner = TryGetPlatformHandle()?.Handle ?? 0;
            _systemMenuCts?.Cancel();
            var cts = new CancellationTokenSource();
            _systemMenuCts = cts;
            SystemMenuResult result;
            try
            {
                result = await _rt!.Platform.Shell.ShowSystemContextMenuAsync(paths, owner, at.X, at.Y, options, cts.Token);
            }
            finally
            {
                if (ReferenceEquals(_systemMenuCts, cts)) _systemMenuCts = null;
                cts.Dispose();
            }
            if (result == SystemMenuResult.TimedOut)
                _ui!.Notify(L.T("Das Windows-Menü antwortet nicht (z. B. Netzlaufwerk oder eine Erweiterung) – später erneut versuchen."), error: true);
            else if (result == SystemMenuResult.Unavailable)
                _ui!.Notify(L.T("Für diese Auswahl gibt es kein Windows-Menü."), error: true);
        }

        /// <summary>Schließen des Fensters: ein offenes Windows-Menü schließen (es führt dann nichts mehr aus).</summary>
        void CancelSystemMenu() => _systemMenuCts?.Cancel();

        /// <summary>
        /// Wirkt ein Zeilenmenü noch auf dasselbe wie beim Öffnen? Derselbe Tab ist aktiv, der Cursor steht auf dem Eintrag mit dem
        /// vollen Pfad <paramref name="cursor"/>, und die Auswahl (<see cref="CommandSelection"/>) hat dieselben Pfade (Reihenfolge egal).
        /// Nur aus der Ansicht, ohne Dateizugriff.
        /// </summary>
        bool SameSelection(PanelTab tab, string cursor, string[] paths, bool currentOnly)
        {
            if (!ReferenceEquals(_rt!.Ws.Active.Active, tab)) return false;
            if (tab.View.Current is not { IsParent: false } cur || !string.Equals(tab.PathOf(cur), cursor, StringComparison.Ordinal)) return false;
            string[] now = CommandSelection.Paths(NewContext(currentOnly)).ToArray();
            return now.Length == paths.Length && now.Order(StringComparer.Ordinal).SequenceEqual(paths.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        }
    }
}
