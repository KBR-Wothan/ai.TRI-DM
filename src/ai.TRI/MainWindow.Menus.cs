using System;
using System.Collections.Generic;
using System.Linq;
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
    public partial class MainWindow
    {
        static readonly CommandMenuEntry Sep = CommandMenuEntry.Separator;

        ContextMenu? _menu;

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
                    entries = RowEntries(items.Count > 1, tab.IsList, items.Count == 1 && items[0].Entry.IsDir);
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
                    // der Tab, auf den geklickt wurde (er ist jetzt aktiv): wird bis zum Klick ein anderer aktiv, wirkt das Menü nicht mehr
                    PanelTab clicked = (ReferenceEquals(panel, LeftPanel) ? _rt.Ws.Left : _rt.Ws.Right).Active;
                    entries = new[]
                    {
                        new CommandMenuEntry("tab.close", "Schließen"),
                        new CommandMenuEntry("tab.duplicate", "Duplizieren"),
                        new CommandMenuEntry("tab.closeOthers", "Andere schließen"),
                        Sep,
                        new CommandMenuEntry(@"tab.favorite", "Favoritenreiter", () => clicked.IsFavorite),
                    };
                    unchanged = () => ReferenceEquals(_rt!.Ws.Active.Active, clicked);
                    gone = L.T("Der Tab ist nicht mehr aktiv.");
                    break;
                default:
                    entries = EmptyAreaEntries(tab);
                    break;
            }
            _menu?.Close();
            ContextMenu menu = CommandMenu.Build(title, entries, _rt.Commands, NewContext(currentOnly), Keys, id => RunFromMenu(id, currentOnly, unchanged, gone));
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
        /// Freie Fläche, aufgebaut wie im Explorer: Ansicht › · Sortieren nach › | Einfügen · Rückgängig | Neu › | Neu laden · Prüfen | In Terminal öffnen ·
        /// Eigenschaften (des Ordners). Was es hier (noch) nicht gibt – Symbolansichten, Gruppieren –, fehlt statt ausgegraut zu sein.
        /// </summary>
        IReadOnlyList<CommandMenuEntry> EmptyAreaEntries(PanelTab tab)
        {
            DirectoryView v = tab.View;
            CommandMenuEntry Sort(string id, string label, SortKey key) => new(id, label, () => v.Sort == key) { Radio = true };
            var sort = new List<CommandMenuEntry>
            {
                Sort("view.sortName", "Name", SortKey.Name),
                Sort("view.sortDate", "Änderungsdatum", SortKey.Modified),
                Sort("view.sortExt", "Typ", SortKey.Ext),
                Sort("view.sortSize", "Größe", SortKey.Size),
                Sort("view.sortCreated", "Erstelldatum", SortKey.Created),
            };
            if (tab.IsList) sort.Add(Sort(@"view.sortFolder", "Ordner", SortKey.Folder));
            sort.Add(Sep);
            sort.Add(new CommandMenuEntry(@"view.sortAscending", "Aufsteigend", () => !v.Descending) { Radio = true });
            sort.Add(new CommandMenuEntry(@"view.sortDescending", "Absteigend", () => v.Descending) { Radio = true });
            return new[]
            {
                CommandMenuEntry.Sub("Ansicht",
                    new CommandMenuEntry("view.hidden", "Ausgeblendete Elemente", () => v.ShowHidden),
                    new CommandMenuEntry(@"view.flat", "Flache Ansicht", () => tab.List is { Kind: ListKind.Flat }),
                    new CommandMenuEntry("view.quick", "Schnellansicht", () => _rt!.Ws.QuickView),
                    Sep,
                    new CommandMenuEntry("view.columns", "Spalten …")),
                CommandMenuEntry.Sub("Sortieren nach", sort.ToArray()),
                Sep,
                new CommandMenuEntry("clip.paste"),
                new CommandMenuEntry("undo.last"),
                Sep,
                CommandMenuEntry.Sub("Neu",
                    new CommandMenuEntry("file.mkdir", "Ordner"),
                    new CommandMenuEntry("file.newFile", "Datei")),
                Sep,
                new CommandMenuEntry("nav.refresh"),
                new CommandMenuEntry("check.auditFolder"),
                Sep,
                new CommandMenuEntry("nav.terminal"),
                new CommandMenuEntry("nav.folderProperties", "Eigenschaften"),
            };
        }

        /// <summary>
        /// Auf einem Eintrag, aufgebaut wie im Explorer: Öffnen · Öffnen mit … (Datei) bzw. In neuem Tab öffnen (Ordner) · Ansehen · Bearbeiten |
        /// Ausschneiden · Kopieren (Zwischenablage) · In anderes Panel kopieren/verschieben · Umbenennen (bei mehreren: Mehrfach-Umbenennen) | In den Papierkorb · Endgültig löschen | Als Pfad kopieren ·
        /// Prüfen (Archivtauglichkeit) | in einer Liste „Gehe zu Ordner des Eintrags“ | Eigenschaften. „Öffnen mit“ und „In neuem Tab öffnen“
        /// stehen nur bei einem einzelnen Eintrag der passenden Art.
        /// </summary>
        static IReadOnlyList<CommandMenuEntry> RowEntries(bool several, bool list, bool folder)
        {
            var entries = new List<CommandMenuEntry> { new("nav.open") };
            if (!several) entries.Add(folder ? new CommandMenuEntry("nav.openInNewTab") : new CommandMenuEntry("file.openWith"));
            entries.AddRange(new[]
            {
                new CommandMenuEntry("view.file"),
                new CommandMenuEntry("edit.file"),
                Sep,
                new CommandMenuEntry("clip.cut"),
                new CommandMenuEntry("clip.copy", "Kopieren"),
                new CommandMenuEntry("file.copy", "In anderes Panel kopieren"),
                new CommandMenuEntry("file.move", "In anderes Panel verschieben"),
                new CommandMenuEntry(several ? "file.multiRename" : "file.rename"),
                Sep,
                new CommandMenuEntry("file.delete"),
                new CommandMenuEntry("file.deletePermanent"),
                Sep,
                new CommandMenuEntry("nav.copyPath", "Als Pfad kopieren"),
                new CommandMenuEntry("check.audit"),
                Sep,
            });
            if (list) entries.Add(new CommandMenuEntry(@"nav.gotoFolder"));
            entries.Add(Sep);
            entries.Add(new CommandMenuEntry("file.properties"));
            return entries;
        }

        /// <summary>
        /// Ein Eintrag wurde gewählt: erst nach dem Schließen des Menüs ausführen (seine Fokus-Rückgabe nähme einem Dialog sonst gleich den
        /// Fokus), mit derselben Auswahl wie beim Öffnen; ein inzwischen nicht mehr verfügbarer Befehl meldet seinen Grund. Hat sich die
        /// Auswahl eines Zeilenmenüs seitdem geändert (<paramref name="unchanged"/>: Eintrag verschwunden, anderer Tab …) bzw. ist beim
        /// Tab-Menü ein anderer Tab aktiv geworden, wird nichts ausgeführt, nur <paramref name="gone"/> gemeldet (R13).
        /// </summary>
        void RunFromMenu(string id, bool currentOnly, Func<bool>? unchanged, string gone)
            => _uiDispatcher.Post(() =>
            {
                if (unchanged != null && !unchanged())
                {
                    _ui!.Notify(gone, error: true);
                    return;
                }
                _router!.Execute(id, NewContext(currentOnly));
            }, DispatcherPriority.Input);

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
