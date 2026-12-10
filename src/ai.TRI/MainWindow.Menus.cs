using System.Collections.Generic;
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
            IReadOnlyList<CommandMenuEntry> entries;
            Control target = panel.FileList;
            switch (kind)
            {
                case PanelMenu.Row when item != null:
                    // nicht markiert: nur diese Zeile, auch wenn andere markiert sind
                    currentOnly = !item.Marked;
                    IReadOnlyList<FileItem> items = CommandSelection.Items(NewContext(currentOnly));
                    title = items.Count == 1 ? items[0].Entry.Name : L.F("{0} markierte Elemente", items.Count);
                    entries = RowEntries(items.Count > 1);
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
                    break;
                default:
                    entries = new[]
                    {
                        new CommandMenuEntry("file.mkdir"),
                        new CommandMenuEntry("file.newFile"),
                        Sep,
                        new CommandMenuEntry("nav.refresh"),
                        Sep,
                        new CommandMenuEntry("view.hidden", "Ausgeblendete Dateien", () => tab.View.ShowHidden),
                        new CommandMenuEntry("view.columns", "Spalten …"),
                    };
                    break;
            }
            _menu?.Close();
            ContextMenu menu = CommandMenu.Build(title, entries, _rt.Commands, NewContext(currentOnly), Keys, id => RunFromMenu(id, currentOnly));
            if (atCursor)
            {
                // per Tastatur: unter dem Namen der Cursorzeile (ohne sichtbare Zeile oben an der Liste)
                FileListControl list = panel.FileList;
                Rect at = list.View is { } v && list.NameCellRect(v.Cursor) is { } r ? r : new Rect(0, 0, 1, 1);
                menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
                menu.PlacementRect = at;
                // Avalonia schließt ein offenes Kontextmenü beim Loslassen der Kontextmenü-Taste bzw. von Umschalt+F10; das Loslassen der
                // Taste, die es gerade geöffnet hat (der Befehl läuft beim Drücken), darf es nicht gleich wieder schließen
                bool first = true;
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
        /// Papierkorb · Endgültig löschen | Pfad kopieren | Neuer Ordner.
        /// </summary>
        static IReadOnlyList<CommandMenuEntry> RowEntries(bool several) => new[]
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
            new CommandMenuEntry("file.mkdir"),
        };

        /// <summary>
        /// Ein Eintrag wurde gewählt: erst nach dem Schließen des Menüs ausführen (seine Fokus-Rückgabe nähme einem Dialog sonst gleich den
        /// Fokus), mit derselben Auswahl wie beim Öffnen; ein inzwischen nicht mehr verfügbarer Befehl meldet seinen Grund.
        /// </summary>
        void RunFromMenu(string id, bool currentOnly)
            => _uiDispatcher.Post(() => _router!.Execute(id, NewContext(currentOnly)), DispatcherPriority.Input);
    }
}
