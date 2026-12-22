using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Die Befehle des Stands 1 ohne Dateioperationen (die registriert <c>FileCommands</c>). Tasten: <see cref="KeyMapTemplates"/>.
    /// Ein Befehl, der gerade nichts tun kann (keine Einträge, kein Eintrag unter dem Cursor, kein Verlauf …), ist nicht verfügbar,
    /// statt zu scheitern. Dialoge und Fokus liegen bei <see cref="IUiHost"/>; was danach zu tun ist, erledigt der Befehl hier.
    /// </summary>
    public static class CoreCommands
    {
        const string Nav = "Navigation";
        const string PanelCat = "Panel";
        const string TabsCat = "Tabs";
        const string ViewCat = "Ansicht";
        const string SelCat = "Markierung";
        const string CmdLineCat = "Befehlszeile";
        const string AppCat = "Programm";
        const string SearchCat = "Suche";

        static readonly string[] FavoriteNames =
            { "Favorit 1", "Favorit 2", "Favorit 3", "Favorit 4", "Favorit 5", "Favorit 6", "Favorit 7", "Favorit 8", "Favorit 9" };

        /// <summary>Zeichen, bei denen ein Name in der Befehlszeile in Anführungszeichen gehört.</summary>
        static readonly char[] NeedsQuotes = " \t&()[]{}^=;!'+,`~".ToCharArray();

        public static void Register(CommandRegistry r)
        {
            RegisterNavigation(r);
            RegisterPanelsAndTabs(r);
            RegisterView(r);
            RegisterSelection(r);
            RegisterCommandLine(r);
            RegisterApp(r);
            RegisterIndex(r);
        }

        // ---- Navigation ----

        static void RegisterNavigation(CommandRegistry r)
        {
            // „Öffnen“ startet bei einer Datei ein Programm: nicht direkt für die KI-Palette (kiDirect), die übrigen bleiben in der App
            Add(r, "nav.open", "Öffnen", Nav, c => View(c).Current != null, OpenCurrentAsync);
            // in einer Liste führen „hoch“ und „zurück“ in den Ordner der Liste, mit dem Cursor auf dem, was den Eintrag enthält; im zip eine
            // Ebene höher im Archiv, an seiner Wurzel hinaus (Cursor auf dem Archiv) bzw. zurück ins äußere zip
            Add(r, "nav.parent", "Übergeordneter Ordner", Nav, c => Tab(c).IsList || FsPath.Parent(Tab(c).Path) != null, UpAsync, kiDirect: true,
                keywords: "hoch nach oben übergeordnet");
            Add(r, "nav.root", "Zur Wurzel", Nav,
                c => FsPath.Parent(Tab(c).Path) != null && FsPath.Root(Tab(c).Path).Length > 0,
                c => Tab(c).NavigateAsync(FsPath.Root(Tab(c).Path)), kiDirect: true);
            Add(r, "nav.back", "Zurück", Nav, c => Tab(c).IsList || Tab(c).History.CanBack,
                c => Tab(c).IsList ? UpAsync(c) : Tab(c).GoBackAsync(), kiDirect: true, whyNot: NoHistory);
            Add(r, "nav.forward", "Vor", Nav, c => !Tab(c).IsList && Tab(c).History.CanForward, c => Tab(c).GoForwardAsync(), kiDirect: true,
                whyNot: c => Tab(c).IsList ? L.T("In einer Liste gibt es kein Vor – Zurück führt in ihren Ordner.") : NoHistory(c));
            // in der Ordneransicht eines zip steht jeder Eintrag schon in seinem Ordner (wie im Ordner-Tab)
            Add(r, @"nav.gotoFolder", "Gehe zu Ordner des Eintrags", Nav, c => Tab(c).IsList && !InZipFolder(c) && HasCurrentEntry(c), GotoFolderAsync,
                kiDirect: true, keywords: "ordner öffnen fundort speicherort enthaltender",
                whyNot: c => Tab(c).IsList && !InZipFolder(c) ? CommandRegistry.NoEntry("Gehe zu Ordner des Eintrags")
                    : L.T("Hier steht jeder Eintrag schon in seinem Ordner – „Gehe zu Ordner des Eintrags“ gibt es im Suchergebnis und in der flachen Ansicht."));
            // jede Datei als zip öffnen (Konzept 5.1: .docx, .xlsx, .jar … öffnet Enter mit dem Standardprogramm)
            Add(r, @"nav.openArchive", "Als Archiv öffnen", Nav, c => CurrentFileEntry(c) != null, OpenArchiveAsync, kiDirect: true,
                keywords: "archiv zip öffnen entpacken inhalt",
                whyNot: c => View(c).Current is { IsParent: false, Entry.IsDir: true } ? L.T("Als Archiv öffnen geht nur mit einer Datei.")
                    : CommandRegistry.NoEntry("Als Archiv öffnen"));
            Add(r, "nav.refresh", "Neu laden", Nav, Always, c => Tab(c).RefreshAsync(), kiDirect: true);
            Add(r, "nav.drivesLeft", "Laufwerk links", Nav, Always, c => PickDriveAsync(c, Side.Left), kiDirect: true);
            Add(r, "nav.drivesRight", "Laufwerk rechts", Nav, Always, c => PickDriveAsync(c, Side.Right), kiDirect: true);
            Add(r, "nav.quickJump", "Schnellsprung", Nav, Always, QuickJumpAsync, kiDirect: true);
            Add(r, "nav.favorites", "Favoriten bearbeiten", Nav, Always, c => c.Ui.EditFavoritesAsync());
            for (int n = 1; n <= 9; n++)
            {
                int key = n;
                Add(r, "nav.favorite" + key, FavoriteNames[key - 1], Nav,
                    c => FavoritePath(c, key) != null,
                    c => Tab(c).NavigateAsync(FavoritePath(c, key)!), kiDirect: true);
            }
            Add(r, "nav.openInLeft", "Im linken Panel öffnen", Nav, c => CursorFolder(c) != null, c => c.Ws.OpenInOtherAsync(Side.Left), kiDirect: true);
            Add(r, "nav.openInRight", "Im rechten Panel öffnen", Nav, c => CursorFolder(c) != null, c => c.Ws.OpenInOtherAsync(Side.Right), kiDirect: true);
            Add(r, "nav.editPath", "Pfad eingeben", Nav, Always, c => c.Ui.FocusPathEditAsync(), kiDirect: true);
            Add(r, "nav.recentFolders", "Zuletzt besuchte Ordner", Nav, Always, c => c.Ui.ShowRecentFoldersAsync(), keywords: "verlauf zuletzt besucht");
            Add(r, "nav.copyPath", "Pfad kopieren", Nav, Always, CopyPathAsync, keywords: "adresse pfad kopieren");
            Add(r, "history.clear", "Besuchsverlauf löschen", Nav, c => c.Services.Visits.All.Count > 0, c => Sync(() =>
            {
                c.Services.Visits.Clear();
                c.Ui.Notify(L.T("Besuchsverlauf gelöscht"));
            }));
        }

        /// <summary>
        /// Ordner: hinein; "..": hinauf (Cursor auf den verlassenen Ordner); <c>.zip</c>: als Archiv zeigen (<see cref="ZipCommands.OpenAsync"/>);
        /// Prüfsummendatei (.sha256, .md5, .sha1): Rückfrage prüfen oder öffnen (<see cref="ChecksumCommands.OpenFileAsync"/>);
        /// andere Datei: mit dem Standardprogramm öffnen (nicht auf dem UI-Thread, siehe <see cref="FileCommands.OpenWithDefaultAsync"/>). Im zip:
        /// <see cref="ZipCommands.OpenEntryAsync"/> (Ordner, inneres zip, sonst Ansehen).
        /// </summary>
        static Task OpenCurrentAsync(CommandContext c)
        {
            var tab = Tab(c);
            var cur = tab.View.Current;
            if (cur == null) return Task.CompletedTask;
            if (cur.IsParent) return tab.GoUpAsync();
            if (tab.List is ZipSource zip) return ZipCommands.OpenEntryAsync(c, zip, cur);
            string path = tab.PathOf(cur);
            if (cur.Entry.IsDir) return tab.NavigateAsync(path);   // verlässt eine Liste im selben Tab
            if (ZipCatalog.IsZipName(cur.Entry.Name)) return ZipCommands.OpenAsync(c, path, path, outer: null, anyName: false);
            if (ChecksumFormat.IsChecksumFile(cur.Entry.Name)) return ChecksumCommands.OpenFileAsync(c, path);   // Prüfen (Vorgabe) oder Öffnen
            return FileCommands.OpenWithDefaultAsync(c, path);
        }

        /// <summary>„Als Archiv öffnen“ (Strg+Bild↓): die Datei unter dem Cursor als zip, gleich welche Endung; im zip als inneres zip.</summary>
        static Task OpenArchiveAsync(CommandContext c)
        {
            PanelTab tab = Tab(c);
            if (tab.View.Current is not { IsParent: false, Entry.IsDir: false } cur) return Task.CompletedTask;
            string path = tab.PathOf(cur);
            if (tab.List is ZipSource zip)
                return zip.NodeOf(path) is { } node ? ZipCommands.OpenNestedAsync(c, zip, node, path, anyName: true) : Task.CompletedTask;
            return ZipCommands.OpenAsync(c, path, path, outer: null, anyName: true);
        }

        /// <summary>„Hoch“ und „Zurück“ in einer Liste: im zip <see cref="ZipCommands.UpAsync"/>, sonst die Liste verlassen; im Ordner hinauf.</summary>
        static Task UpAsync(CommandContext c)
        {
            PanelTab tab = Tab(c);
            if (tab.List is ZipSource zip) return ZipCommands.UpAsync(c, zip);
            return tab.IsList ? tab.LeaveListAsync(CommandSelection.CurrentPath(c)) : tab.GoUpAsync();
        }

        /// <summary>Die Ordneransicht eines zip (nicht flach, keine Namenssuche).</summary>
        static bool InZipFolder(CommandContext c) => Tab(c).List is ZipSource { IsFlat: false, NameFilter: null };

        /// <summary>Die Datei unter dem Cursor (kein Ordner, nicht "..").</summary>
        static FileItem? CurrentFileEntry(CommandContext c) => View(c).Current is { IsParent: false, Entry.IsDir: false } cur ? cur : null;

        /// <summary>
        /// „Gehe zu Ordner des Eintrags“ (nur in Listen-Tabs): neuer Tab im selben Panel mit dem Ordner des Eintrags, der Cursor auf ihm;
        /// versteckte Einträge wie im Tab, aus dem er kommt. Die Liste bleibt in ihrem Tab. Im zip (flach, Namenssuche): sein Ordner im Archiv,
        /// im selben Tab.
        /// </summary>
        static Task GotoFolderAsync(CommandContext c)
        {
            PanelTab tab = Tab(c);
            if (tab.List is ZipSource zip) return ZipCommands.GotoFolderAsync(c, zip);
            if (tab.View.Current is not { IsParent: false } cur) return Task.CompletedTask;
            string path = tab.PathOf(cur);
            string dir = FsPath.Parent(path) ?? path;
            bool hidden = tab.View.ShowHidden;
            Task load = c.Ws.Active.OpenTabAsync(dir, cur.Entry.Name);
            c.Ws.Active.Active.View.ShowHidden = hidden;
            return load;
        }

        /// <summary>Laufwerksmenü der Seite; die gewählte Seite wird aktiv und zeigt den Ordner.</summary>
        static async Task PickDriveAsync(CommandContext c, Side side)
        {
            string? path = await c.Ui.PickDriveAsync(side);
            if (string.IsNullOrEmpty(path)) return;
            c.Ws.ActiveSide = side;
            await c.Ws.Active.Active.NavigateAsync(path);
        }

        /// <summary>
        /// Legt die vollständigen Pfade der Auswahl (<see cref="CommandSelection"/>: die markierten Einträge, sonst die Cursorzeile; im
        /// Rechtsklickmenü einer nicht markierten Zeile nur diese), ohne Auswahl den Ordnerpfad, in die Zwischenablage, einen je Zeile; die
        /// Meldung nennt die Zahl. Gelesen wird nur, was die Ansicht schon kennt (<see cref="PathText"/>).
        /// </summary>
        static async Task CopyPathAsync(CommandContext c)
        {
            var paths = PathText.Paths(Tab(c), CommandSelection.Items(c));
            await c.Ui.CopyTextAsync(string.Join(Environment.NewLine, paths));
            c.Ui.Notify(paths.Count == 1 ? L.T("Pfad kopiert") : L.F("{0} Pfade kopiert", paths.Count));
        }

        static async Task QuickJumpAsync(CommandContext c)
        {
            string? path = await c.Ui.PickQuickJumpAsync();
            if (!string.IsNullOrEmpty(path)) await Tab(c).NavigateAsync(path);
        }

        // Grund: nur gefragt, wenn der Befehl nicht verfügbar ist
        static string? NoHistory(CommandContext c) => L.T("Kein Ordner im Verlauf.");

        static string? FavoritePath(CommandContext c, int key)
            => c.Services.Favorites.ByKey(key)?.Path is { } p && !string.IsNullOrWhiteSpace(p) ? p : null;

        /// <summary>Der Ordner unter dem Cursor (bei ".." der übergeordnete), sonst null – wie <see cref="Workspace.OpenInOtherAsync"/>.</summary>
        static string? CursorFolder(CommandContext c)
        {
            var tab = Tab(c);
            var cur = tab.View.Current;
            if (cur == null || tab.List is ZipSource) return null;   // ein Ordner im zip ist kein Ordner auf dem Datenträger
            if (cur.IsParent) return FsPath.Parent(tab.Path);
            return cur.Entry.IsDir ? tab.PathOf(cur) : null;
        }

        // ---- Panels und Tabs ----

        static void RegisterPanelsAndTabs(CommandRegistry r)
        {
            Add(r, "panel.switch", "Panel wechseln", PanelCat, Always, c => Sync(c.Ws.Switch), kiDirect: true);
            Add(r, "panel.swap", "Seiten tauschen", PanelCat, Always, c => Sync(c.Ws.SwapSides), kiDirect: true);
            Add(r, "panel.sameFolder", "Gleichen Ordner im anderen Panel zeigen", PanelCat, c => !Tab(c).IsList, c => c.Ws.ShowSameFolderInOtherAsync(), kiDirect: true);
            Add(r, "tab.new", "Neuer Tab", TabsCat, Always, c => Sync(() =>
            {
                bool hidden = View(c).ShowHidden;
                var tab = c.Ws.Active.NewTab();
                if (hidden) tab.View.ShowHidden = true;   // wie der Tab, aus dem er kommt
            }), kiDirect: true);
            Add(r, "tab.close", "Tab schließen", TabsCat, MoreThanOneTab, c => Sync(() => c.Ws.Active.CloseTab(c.Ws.Active.ActiveIndex)),
                whyNot: OnlyOneTab);
            // ohne Taste: Befehlspalette und Rechtsklickmenü des Tabs
            Add(r, "tab.duplicate", "Tab duplizieren", TabsCat, Always, c => Sync(() => DuplicateTab(c.Ws.Active)),
                keywords: "kopie klonen");
            Add(r, "tab.closeOthers", "Andere Tabs schließen", TabsCat, MoreThanOneTab, c => Sync(() => CloseOtherTabs(c.Ws.Active)),
                whyNot: OnlyOneTab);
            // Doppelklick auf den Reiter; Rechtsklickmenü des Tabs
            Add(r, @"tab.favorite", "Favoritenreiter an/aus", TabsCat, c => !c.Ws.Active.Active.IsList,
                c => Sync(() => c.Ws.Active.ToggleFavorite(c.Ws.Active.ActiveIndex)), keywords: "herz anheften merken immer öffnen start",
                whyNot: _ => L.T("Nur ein Tab mit einem Ordner kann Favoritenreiter sein."));
            Add(r, "tab.next", "Nächster Tab", TabsCat, MoreThanOneTab, c => Sync(() => c.Ws.Active.NextTab(1)), kiDirect: true,
                whyNot: OnlyOneTab);
            Add(r, "tab.prev", "Voriger Tab", TabsCat, MoreThanOneTab, c => Sync(() => c.Ws.Active.NextTab(-1)), kiDirect: true,
                whyNot: OnlyOneTab);
        }

        /// <summary>
        /// Neuer Tab mit dem Ordner des aktiven, gleich dahinter und aktiv; versteckte Dateien und Sortierung wie im Original (Markierung und
        /// Filter nicht). Das ist kein neuer Besuch: der Besuchsverlauf zählt den Ordner nicht noch einmal. Von einer Liste wird ihr Ordner
        /// dupliziert (als Ordner-Tab, nach Name statt nach Ordner sortiert).
        /// </summary>
        static void DuplicateTab(PanelSide side)
        {
            int at = side.ActiveIndex;
            PanelTab original = side.Active;
            PanelTab copy = side.NewTab(original.FolderPath, countVisit: false);   // kein neuer Besuch; aus einem zip: sein Ordner
            copy.View.ShowHidden = original.View.ShowHidden;
            if (original.View.Sort == SortKey.Folder) copy.View.SetSort(SortKey.Name, false);
            else copy.View.SetSort(original.View.Sort, original.View.Descending);
            side.Tabs.RemoveAt(side.Tabs.Count - 1);
            side.Tabs.Insert(at + 1, copy);
            side.ActiveIndex = at + 1;
        }

        /// <summary>Schließt alle Tabs der Seite außer dem aktiven und den Favoritenreitern (und gibt ihre Ordnerüberwachung frei).</summary>
        static void CloseOtherTabs(PanelSide side)
        {
            PanelTab keep = side.Active;
            for (int i = side.Tabs.Count - 1; i >= 0; i--)
                if (!ReferenceEquals(side.Tabs[i], keep) && !side.Tabs[i].IsFavorite) side.CloseTab(i);   // Favoritenreiter bleiben
        }

        static bool MoreThanOneTab(CommandContext c) => c.Ws.Active.Tabs.Count > 1;

        // Grund: nur gefragt, wenn der Befehl nicht verfügbar ist
        static string? OnlyOneTab(CommandContext c) => L.T("Es ist nur ein Tab offen.");

        // ---- Ansicht ----

        static void RegisterView(CommandRegistry r)
        {
            Add(r, "view.hidden", "Versteckte Dateien ein/aus", ViewCat, Always, c => Sync(() =>
            {
                // gilt für alle Tabs beider Seiten
                bool show = !View(c).ShowHidden;
                foreach (var t in c.Ws.Left.Tabs) t.View.ShowHidden = show;
                foreach (var t in c.Ws.Right.Tabs) t.View.ShowHidden = show;
                c.Services.Settings.ShowHidden = show;
            }), kiDirect: true, keywords: "versteckt verborgen");
            Add(r, "view.sortName", "Nach Name sortieren", ViewCat, Always, c => Sync(() => View(c).SetSort(SortKey.Name)), kiDirect: true);
            Add(r, "view.sortExt", "Nach Endung sortieren", ViewCat, Always, c => Sync(() => View(c).SetSort(SortKey.Ext)), kiDirect: true);
            Add(r, "view.sortDate", "Nach Datum sortieren", ViewCat, Always, c => Sync(() => View(c).SetSort(SortKey.Modified)), kiDirect: true);
            Add(r, "view.sortSize", "Nach Größe sortieren", ViewCat, Always, c => Sync(() => View(c).SetSort(SortKey.Size)), kiDirect: true);
            Add(r, @"view.sortCreated", "Nach Erstellungsdatum sortieren", ViewCat, Always, c => Sync(() => View(c).SetSort(SortKey.Created)),
                kiDirect: true, keywords: "erstellt angelegt");
            // die Spalte „Ordner“ gibt es nur in Listen (Suchergebnis, flache Ansicht)
            Add(r, @"view.sortFolder", "Nach Ordner sortieren", ViewCat, c => Tab(c).IsList, c => Sync(() => View(c).SetSort(SortKey.Folder)),
                kiDirect: true, keywords: "ordner pfad fundort speicherort",
                whyNot: _ => L.T("Nach Ordner sortieren geht nur im Suchergebnis und in der flachen Ansicht."));
            // Richtung ausdrücklich (wie „Aufsteigend“/„Absteigend“ unter „Sortieren nach“ im Explorer); die Befehle oben schalten sie um
            Add(r, @"view.sortAscending", "Aufsteigend sortieren", ViewCat, Always, c => Sync(() => View(c).SetSort(View(c).Sort, false)),
                kiDirect: true, keywords: "richtung a-z");
            Add(r, @"view.sortDescending", "Absteigend sortieren", ViewCat, Always, c => Sync(() => View(c).SetSort(View(c).Sort, true)),
                kiDirect: true, keywords: "richtung z-a umgekehrt");
            Add(r, "view.columns", "Spalten wählen", ViewCat, Always, c => c.Ui.ShowColumnsAsync(), kiDirect: true);
            // alle Ordner der Ansicht, einer nach dem anderen im Hintergrund; Esc bricht ab. Liest nur, ändert nichts.
            Add(r, "dir.sizesAll", "Alle Ordnergrößen", ViewCat, HasFolders, c => Sync(() => Tab(c).MeasureFolders(FoldersOf(View(c)))), kiDirect: true,
                keywords: "größe ordnergröße speicherplatz belegt berechnen", whyNot: _ => L.T("Hier gibt es keine Ordner, deren Größe sich berechnen ließe."));
        }

        // ---- Markieren ----

        static void RegisterSelection(CommandRegistry r)
        {
            Add(r, "sel.toggle", "Markieren", SelCat, c => View(c).Current != null && HasEntries(c),
                c => Sync(() => TypeAhead.ToggleMarkAndAdvance(View(c))), kiDirect: true);
            // die Leertaste: markiert wie „Markieren“ und rückt weiter; auf einem Ordner, der dadurch markiert wird, berechnet sie auch seine Größe
            Add(r, "sel.toggleSize", "Markieren und Ordnergröße", SelCat, c => View(c).Current != null && HasEntries(c),
                c => Sync(() => ToggleAndMeasure(Tab(c))), kiDirect: true, keywords: "größe ordnergröße speicherplatz belegt berechnen leertaste");
            Add(r, "sel.pattern", "Nach Muster markieren", SelCat, HasEntries, c => MarkPatternAsync(c, true), kiDirect: true);
            Add(r, "sel.unpattern", "Markierung aufheben", SelCat, HasEntries, c => MarkPatternAsync(c, false), kiDirect: true);
            Add(r, "sel.invert", "Markierung umkehren", SelCat, HasEntries, c => Sync(View(c).InvertMarks), kiDirect: true);
            Add(r, "sel.all", "Alles markieren", SelCat, HasEntries, c => Sync(View(c).MarkAll), kiDirect: true);
            Add(r, "sel.none", "Nichts markieren", SelCat, HasEntries, c => Sync(View(c).UnmarkAll), kiDirect: true);
        }

        /// <summary>
        /// „Markieren und Ordnergröße“: markiert die Cursorzeile und rückt eine Zeile weiter; war es ein Ordner (nicht „..“), der jetzt markiert
        /// ist und noch keine Größe hat, wird sie berechnet (im Hintergrund, <see cref="PanelTab.MeasureFolders"/>). Beim Aufheben der Markierung
        /// bleibt eine berechnete Größe stehen.
        /// </summary>
        static void ToggleAndMeasure(PanelTab tab)
        {
            FileItem? cur = tab.View.Current;
            if (!TypeAhead.ToggleMarkAndAdvance(tab.View) || cur == null) return;
            if (cur is { IsParent: false, Marked: true, DirSize: null, DirSizePending: false, Entry.IsDir: true }) tab.MeasureFolders([cur]);
        }

        static async Task MarkPatternAsync(CommandContext c, bool mark)
        {
            var view = View(c);
            string? pattern = await c.Ui.AskPatternAsync(mark);
            if (!string.IsNullOrWhiteSpace(pattern)) view.MarkPattern(pattern, mark);
        }

        // ---- Befehlszeile ----

        static void RegisterCommandLine(CommandRegistry r)
        {
            Add(r, "cmdline.focus", "Befehlszeile", CmdLineCat, Always, c => c.Ui.FocusCommandLineAsync(null));
            Add(r, "cmdline.insertName", "Namen in Befehlszeile", CmdLineCat, HasCurrentEntry,
                c => c.Ui.FocusCommandLineAsync(Quote(View(c).Current!.Entry.Name) + " "));
            Add(r, "cmdline.insertPath", "Pfad in Befehlszeile", CmdLineCat, HasCurrentEntry,
                c => c.Ui.FocusCommandLineAsync(Quote(CommandSelection.CurrentPath(c)!) + " "));
        }

        static bool HasCurrentEntry(CommandContext c) => View(c).Current is { IsParent: false };

        /// <summary>Für die Befehlszeile: in Anführungszeichen, wenn Leerzeichen oder Sonderzeichen der Shell vorkommen; danach ein Leerzeichen zum Weitertippen.</summary>
        static string Quote(string s) => s.IndexOfAny(NeedsQuotes) >= 0 ? "\"" + s + "\"" : s;

        // ---- Programm ----

        static void RegisterApp(CommandRegistry r)
        {
            Add(r, "app.palette", "Befehlspalette", AppCat, Always, c => c.Ui.ShowPaletteAsync(), inPalette: false);
            Add(r, "app.settings", "Einstellungen", AppCat, Always, c => c.Ui.ShowSettingsAsync(), keywords: "optionen konfiguration");
            Add(r, "app.keymap", "Tastenbelegung", AppCat, Always, c => c.Ui.ShowKeyMapAsync(), keywords: "tasten tastatur kürzel shortcut");
            Add(r, "app.queue", "Aufträge anzeigen", AppCat, Always, c => c.Ui.ShowQueueAsync(), kiDirect: true);
            Add(r, "app.quit", "Beenden", AppCat, Always, c => c.Ui.QuitAsync(), keywords: "schließen ende exit", dangerous: true);
            Add(r, "app.info", "Über ai.TRI", AppCat, Always, c => c.Ui.ShowInfoAsync(), keywords: "über version lizenz hilfe");
            // nur Palette und Info-Fenster; das Updatefenster fragt GitHub ab und installiert eine signierte neuere Version auf Klick
            Add(r, "app.checkUpdates", "Nach Updates suchen", AppCat, Always, c => c.Ui.CheckUpdatesAsync(),
                keywords: "update aktualisierung neue version release download");
            // Programmprotokoll (AppLog): sein Ordner als neuer Tab im aktiven Panel, Cursor auf der laufenden Datei – wie „Gehe zu Ordner“
            Add(r, @"app.log", "Programmprotokoll öffnen", AppCat, _ => AppLog.Folder != null, c => OpenLogFolderAsync(c.Ws),
                keywords: "protokoll log logdatei fehler absturz diagnose",
                whyNot: _ => L.T("Es wird kein Programmprotokoll geschrieben: Der Einstellungsordner ist nicht beschreibbar."));
            // wie ein Rechtsklick auf die Cursorzeile (Kontextmenü-Taste, Umschalt+F10; Mac: eigene Taste)
            Add(r, "app.contextMenu", "Rechtsklickmenü", AppCat, Always, c => c.Ui.ShowContextMenuAsync(), inPalette: false);
        }

        /// <summary>
        /// Öffnet den Ordner des Programmprotokolls (<see cref="AppLog.Folder"/>) als neuen Tab im aktiven Panel, der Cursor auf
        /// <see cref="AppLog.FileName"/>. Ohne Protokoll: nichts.
        /// </summary>
        public static Task OpenLogFolderAsync(Workspace ws)
        {
            ArgumentNullException.ThrowIfNull(ws);
            AppLog.Flush();   // was eben geschah, steht dann schon in der Datei
            return AppLog.Folder is { } dir ? ws.Active.OpenTabAsync(dir, AppLog.FileName) : Task.CompletedTask;
        }

        // ---- Suchindex ----

        static void RegisterIndex(CommandRegistry r)
        {
            // nur das Fenster mit der Schreibsperre pflegt den Index (Konzept 5.2); die übrigen nennen den Grund
            Add(r, @"index.update", "Index jetzt aktualisieren", SearchCat, c => IndexWriter(c) != null, UpdateIndexAsync,
                keywords: "index suchindex aktualisieren neu einlesen", whyNot: IndexWhyNot);
            Add(r, @"index.pause", "Index anhalten oder fortsetzen", SearchCat, c => IndexWriter(c) != null, ToggleIndexPause,
                keywords: "index suchindex anhalten pause fortsetzen weiter", whyNot: IndexWhyNot);
        }

        /// <summary>Der Suchindex dieses Fensters, wenn es ihn pflegt; sonst null.</summary>
        static IIndexControl? IndexWriter(CommandContext c) => c.Services.IndexControl is { Ready: true, IsWriter: true } x ? x : null;

        /// <summary>M5: hier gescheitert – dieser Grund, nicht „ein anderes Fenster“ (eine Stelle für Befehle und den Suchdialog, F20).</summary>
        static string? IndexWhyNot(CommandContext c) => SearchForm.IndexWhyNot(c.Services.IndexControl);

        /// <summary>„Index jetzt aktualisieren“: Abgleich aller Suchorte im Hintergrund; den Stand zeigt die Statuszeile.</summary>
        static Task UpdateIndexAsync(CommandContext c)
        {
            IIndexControl index = IndexWriter(c)!;
            c.Ui.Notify(L.T("Der Index wird aktualisiert."));
            Task run = index.UpdateNowAsync();
            run.ContinueWith(t => Trace.TraceError(@"index.update: " + t.Exception?.GetBaseException()), CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return Task.CompletedTask;
        }

        /// <summary>Hält das Lesen von Dokumenttext an bzw. setzt es fort (wie ein Klick auf den Stand in der Statuszeile).</summary>
        static Task ToggleIndexPause(CommandContext c)
        {
            IIndexControl index = IndexWriter(c)!;
            if (index.Progress.Paused) index.Resume();
            else index.Pause();
            return Task.CompletedTask;
        }

        // ---- Hilfen ----

        /// <param name="whyNot">Eigener Grund, wenn der Befehl nicht verfügbar ist; ohne gilt der Vorgabetext (<see cref="CommandRegistry.WhyNot"/>).</param>
        static void Add(CommandRegistry r, string id, string name, string category, Func<CommandContext, bool> canExecute,
            Func<CommandContext, Task> execute, bool inPalette = true, bool kiDirect = false, Func<CommandContext, string?>? whyNot = null,
            string keywords = "", bool dangerous = false)
        {
            var def = new CommandDef(id, name, category, InPalette: inPalette, KiDirect: kiDirect, Keywords: keywords, Dangerous: dangerous);
            if (whyNot == null) r.Add(def, canExecute, execute);
            else r.Add(def, canExecute, execute, whyNot);
        }

        static bool Always(CommandContext c) => true;

        static Task Sync(Action a)
        {
            a();
            return Task.CompletedTask;
        }

        static PanelTab Tab(CommandContext c) => c.Ws.Active.Active;

        static DirectoryView View(CommandContext c) => Tab(c).View;

        static bool HasEntries(CommandContext c) => TypeAhead.HasEntries(View(c));

        static bool HasFolders(CommandContext c) => FoldersOf(View(c)).Count > 0;

        /// <summary>Die sichtbaren Ordner der Ansicht (ohne „..“).</summary>
        static List<FileItem> FoldersOf(DirectoryView v)
        {
            var folders = new List<FileItem>();
            foreach (FileItem i in v.Visible) if (!i.IsParent && i.Entry.IsDir) folders.Add(i);
            return folders;
        }
    }
}
