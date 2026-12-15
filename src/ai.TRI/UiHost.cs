using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Dialogs;
using System.IO;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Aitri
{
    /// <summary>
    /// Was die Befehle von der Oberfläche brauchen (<see cref="IUiHost"/>): Meldungen, Beenden mit Rückfrage, Pfadeingabe, Befehlspalette,
    /// Schnellsprung, Favoriten, Laufwerksmenü, Musterabfrage, Befehlszeile, die Dialoge der Dateioperationen (Kopieren, Löschen, Name),
    /// Umbenennen in der Liste, Rückgängig (Rückfrage, Verlauf), Betrachterfenster, Infofenster und die Auftragsanzeige; Einstellungen, Tastenbelegung, Spalten und das Speichern der Einstellungsdateien
    /// stehen in UiHost.Settings.cs, die KI (Rückfrage vor dem Senden, Sendeweg <see cref="KiUi"/>, Gruppe „KI“) in UiHost.Ki.cs, das Job-Fenster
    /// des Belegeingangs in UiHost.Jobs.cs.
    /// </summary>
    public sealed partial class UiHost : IUiHost
    {
        const string DefaultPattern = "*.*";
        const string FavoriteCommand = "nav.favorite";

        readonly MainWindow _window;
        readonly AppRuntime _rt;
        // beim Anlegen (UI-Thread) festgehalten: Notify kommt auch aus dem Hintergrund (siehe Startup)
        readonly Dispatcher _dispatcher = Dispatcher.UIThread;
        string _lastPattern = DefaultPattern;   // nur für diese Sitzung
        Task _namingSaved = Task.CompletedTask; // das zuletzt angestoßene Speichern von naming.json (UI-Thread; wirft nie)

        public UiHost(MainWindow window, AppRuntime rt)
        {
            _window = window;
            _rt = rt;
            _rt.Saver.Failed += OnSaveFailed;   // Speichern im Hintergrund gescheitert: Meldung
            Ki = new KiUi(rt.Services.Ki, this, window.ShowBusy);
            rt.Services.KiAvailable = Ki.IsAvailable;   // Befehle von Stand 4.1: Verfügbarkeit aus dem Zwischenspeicher, ohne Dateizugriff
            _ = Ki.RefreshAvailabilityAsync();   // im Hintergrund; bis dahin zeigt keine Funktion einen KI-Eintrag
            if (rt.Services.Searches is { } searches) searches.Changed += () => SaveSearches(searches);
            if (OperatingSystem.IsWindows()) rt.Services.Changes.Changed += DropCheckCaches;
        }

        // ---- Dateioperationen ----

        /// <summary>F5/F6: Kopierdialog mit dem Vorschlag; liefert die bestätigte (ggf. geänderte) Anfrage.</summary>
        public async Task<CopyRequest?> AskCopyAsync(CopyRequest proposal)
            => await _window.ShowOverlayAsync(new CopyDialog(proposal, _rt.Platform.Fs, _rt.Services.Settings.ShowHidden)) as CopyRequest;

        /// <summary>Alt+F5: Packdialog (<see cref="PackDialog"/>) mit dem Vorschlag; liefert die bestätigte Anfrage.</summary>
        public async Task<PackRequest?> AskPackAsync(PackRequest proposal)
            => await _window.ShowOverlayAsync(new PackDialog(proposal)) as PackRequest;

        /// <summary>Alt+F9 bzw. F5 im zip: Entpackdialog (<see cref="UnpackDialog"/>) mit dem Vorschlag; liefert die bestätigte Anfrage.</summary>
        public async Task<UnpackRequest?> AskUnpackAsync(UnpackRequest proposal)
            => await _window.ShowOverlayAsync(new UnpackDialog(proposal, _rt.Platform.Fs)) as UnpackRequest;

        /// <summary>Prüfsummen erstellen (Palette, Rechtsklickmenü): <see cref="ChecksumDialog"/> mit dem Vorschlag; liefert die bestätigte Anfrage.</summary>
        public async Task<ChecksumRequest?> AskChecksumAsync(ChecksumRequest proposal)
            => await _window.ShowOverlayAsync(new ChecksumDialog(proposal)) as ChecksumRequest;

        /// <summary>Enter auf einer Prüfsummendatei: <see cref="ChecksumOpenDialog"/> – Prüfen (Vorgabe) oder Öffnen; Esc = null.</summary>
        public async Task<ChecksumOpen?> AskChecksumOpenAsync(string fileName)
            => await _window.ShowOverlayAsync(new ChecksumOpenDialog(fileName)) is ChecksumOpen choice ? choice : null;

        /// <summary>Das Ergebnis einer Prüfung (<see cref="ChecksumResultWindow"/>, Daten vom fertigen Auftrag); fertig, wenn das Fenster zu ist.</summary>
        public async Task ShowChecksumResultAsync(ChecksumVerifyJob job)
            => await _window.ShowOverlayAsync(new ChecksumResultWindow(job, _rt.Platform.Fs));

        /// <summary>
        /// F8 / Umschalt+F8: Rückfrage vor dem Löschen (Wortlaut und Standardknopf siehe <see cref="DeleteDialog"/>). „Nicht mehr fragen“
        /// (nur beim Papierkorb, nur mit Ja) schaltet <see cref="AppSettings.ConfirmRecycle"/> ab und speichert gleich (nicht auf dem UI-Thread).
        /// </summary>
        public async Task<bool> ConfirmDeleteAsync(DeleteSummary s, bool permanent, bool noRecycle)
        {
            var dialog = new DeleteDialog(s, permanent, noRecycle);
            if (await _window.ShowOverlayAsync(dialog) is not true) return false;
            if (dialog.DontAskAgain && _rt.Services.Settings.ConfirmRecycle)
            {
                _rt.Services.Settings.ConfirmRecycle = false;
                await SaveSettingsAsync();
            }
            return true;
        }

        /// <summary>F7 / Umschalt+F4: Name abfragen; nur gültige Namen (Prüfung bei jedem Tastendruck). Mit Hinweis unter dem Feld (Alt+F7 im zip).</summary>
        public async Task<string?> AskNameAsync(string title, string initial, Func<string, string?> validate, string? hint = null)
            => await _window.ShowOverlayAsync(new NameDialog(title, initial, validate, hint)) as string;

        /// <summary>Alt+Enter im zip: die Angaben des Eintrags (<see cref="ZipEntryInfoDialog"/>, nur aus dem Speicher); Enter und Esc schließen.</summary>
        public async Task ShowZipEntryInfoAsync(ZipNode node, string displayPath)
            => await _window.ShowOverlayAsync(new ZipEntryInfoDialog(node, displayPath));

        /// <summary>„Weitere Optionen (Windows)“: das Windows-Menü am Rechtsklick bzw. an der Cursorzeile (<see cref="MainWindow.ShowSystemMenuAsync"/>).</summary>
        public Task ShowSystemMenuAsync(IReadOnlyList<string> paths, bool background = false) => _window.ShowSystemMenuAsync(paths, background);

        /// <summary>
        /// Strg+M: Mehrfach-Umbenennen (<see cref="MultiRenameDialog"/>). Ob ein neuer Name im Ordner schon vergeben ist, sagt die Namensliste
        /// des aktiven Panels (Kopie, auch ausgeblendete Einträge) – die Vorschau braucht so kein Dateisystem; in einer Liste (Einträge aus
        /// vielen Ordnern) sind es ihre vollen Pfade: was dort nicht steht, fällt erst beim Umbenennen auf (Rückfrage, nichts wird
        /// überschrieben). Mit eingerichteter KI auch
        /// Muster aus Sprache im Suchfeld, Umbenennen nach Beispiel und Namen aus dem Inhalt (Dokumentleser, naming.json – gelesen und
        /// gespeichert im Hintergrund, Speichern der Reihe nach über <see cref="SettingsSaver"/>; gelesen wird erst, wenn ein angestoßenes
        /// Speichern – etwa der eben übernommene Absender des vorigen Dialogs – geschrieben ist, damit nie ein älterer Stand zurückkommt).
        /// Liefert die bestätigte Vorschau ohne Konflikte.
        /// </summary>
        public async Task<IReadOnlyList<RenameRow>?> AskMultiRenameAsync(IReadOnlyList<RenameItem> items)
        {
            if (items.Count == 0) return null;
            IFileSystem fs = _rt.Platform.Fs;
            PanelTab tab = _rt.Ws.Active.Active;
            string dir = FsPath.Normalize(FsPath.Parent(items[0].Path) ?? items[0].Path);
            // Ordnermodus: die Namen des Ordners; Listenmodus: die vollen Pfade der Liste (DirectoryView.AllNames)
            var names = new HashSet<string>(tab.View.AllNames(), fs.NameComparer);
            bool list = tab.IsList;
            bool Exists(string target)
                => list ? names.Contains(FsPath.Normalize(target))
                    : FsPath.Parent(target) is { } parent && fs.NameComparer.Equals(FsPath.Normalize(parent), dir) && names.Contains(FsPath.Name(target));
            ContentNaming? content = null;
            if (_rt.Services.Documents is { } documents)
            {
                var naming = new NamingStore(_rt.Store);
                content = new ContentNaming(documents, () => LoadNamingAsync(naming),
                    (profile, senders) => _namingSaved = _rt.Saver.SaveAsync(NamingStore.FileName, () => naming.Save(profile, senders)));
            }
            var dialog = new MultiRenameDialog(items, fs, Exists, new RenameTemplateStore(_rt.Store), Ki, content);
            return await _window.ShowOverlayAsync(dialog) as IReadOnlyList<RenameRow>;
        }

        /// <summary>naming.json lesen (im Hintergrund), sobald das zuletzt angestoßene Speichern geschrieben ist. Vom UI-Thread aufrufen.</summary>
        async Task<(NamingProfile Profile, SenderList Senders)> LoadNamingAsync(NamingStore naming)
        {
            await _namingSaved;   // der neueste angestoßene Stand (SettingsSaver.SaveAsync wirft nie)
            return await Task.Run(naming.Load);
        }

        /// <summary>
        /// F2: Umbenennen in der Liste – der Eintrag <paramref name="path"/> (Cursorzeile; in einem Listen-Tab in seinem eigenen Ordner).
        /// Umbenannt wird mit <see cref="FileOps.Rename(IFileSystem, string, string, UndoJournal?, Action{string}?)"/> auf dem Thread-Pool
        /// (aufgezeichnet im Rückgängig-Journal) und an <see cref="AppServices.Changes"/> gemeldet (Listen-Tabs führen den Eintrag nach, der
        /// Cursor bleibt darauf); ein Ordner-Tab wird neu gelesen und der Cursor auf den neuen Namen gesetzt (wenn das Panel noch dort steht).
        /// Ließ sich das Journal nicht schreiben, ist trotzdem umbenannt (Meldung).
        /// </summary>
        public async Task BeginInlineRenameAsync(string path)
        {
            PanelTab tab = _rt.Ws.Active.Active;
            if (tab.View.Current is not { IsParent: false } item) return;
            IFileSystem fs = _rt.Platform.Fs;
            UndoJournal? undo = _rt.Services.Undo;
            string dir = FsPath.Parent(path) ?? tab.Path, folder = tab.Path;
            string? undoFailed = null;
            var editor = new Controls.InlineRename(FsPath.Name(path), item.Entry.IsDir, fs.ValidateName,
                name => Task.Run(() => FileOps.Rename(fs, path, name, undo, m => undoFailed = m)));
            _window.AnchorToCursor(editor);
            if (await _window.ShowOverlayAsync(editor) is not string newName) return;
            if (undoFailed != null) Notify(undoFailed, error: true);
            _rt.Services.Changes.Report([new PathChange(path, FsPath.Combine(dir, newName))]);
            if (tab.IsList || !fs.NameComparer.Equals(FsPath.Normalize(tab.Path), FsPath.Normalize(folder))) return;
            await tab.RefreshAsync();
            tab.View.TrySelect(newName);
        }

        /// <summary>
        /// Strg+Z bzw. Wahl im Verlauf: Rückfrage mit Titel, Schritten, Zeit und Herkunft (<see cref="UndoConfirmDialog"/>); mit Problemen der
        /// Vorprüfung nur „Schließen“. True = zurücknehmen.
        /// </summary>
        public async Task<bool> ConfirmUndoAsync(UndoAction a, UndoCheck check)
            => await _window.ShowOverlayAsync(new UndoConfirmDialog(a, check)) is true && check.CanUndo;

        /// <summary>Ab dieser Dauer zeigt <see cref="RunCancelableAsync{T}"/> den Wartehinweis.</summary>
        internal static readonly TimeSpan BusyHintDelay = TimeSpan.FromMilliseconds(300);

        /// <summary>
        /// Arbeit mit Wartehinweis (z. B. die Vorprüfung von Rückgängig): dauert sie länger als <see cref="BusyHintDelay"/>, erscheint
        /// <see cref="BusyHint"/> über dem Hauptfenster; Esc bzw. „Abbrechen“ bricht den Token ab (das Ergebnis ist dann
        /// <see cref="OperationCanceledException"/>). Verdrängt eine andere Überlagerung den Hinweis, läuft die Arbeit ohne ihn weiter. Ist sie
        /// fertig, verschwindet der Hinweis. Vom UI-Thread.
        /// </summary>
        public async Task<T> RunCancelableAsync<T>(string busyText, Func<CancellationToken, Task<T>> work)
        {
            using var cts = new CancellationTokenSource();
            Task<T> task = work(cts.Token);
            if (await Task.WhenAny(task, Task.Delay(BusyHintDelay)) == task) return await task;
            var hint = new BusyHint(busyText);
            Task<object?> shown = _window.ShowOverlayAsync(hint);
            try
            {
                if (await Task.WhenAny(task, shown) == shown && !task.IsCompleted && !hint.WasDisplaced) cts.Cancel();
                return await task;
            }
            finally
            {
                hint.Cancel();   // fertig: der Hinweis geht (schon zu: nichts)
            }
        }

        /// <summary>Rückgängig-Verlauf (<see cref="UndoHistoryDialog"/>); liefert die gewählte offene Aktion.</summary>
        public async Task<UndoAction?> PickUndoAsync(IReadOnlyList<(UndoAction Action, bool Undone)> recent)
            => await _window.ShowOverlayAsync(new UndoHistoryDialog(recent)) as UndoAction;

        /// <summary>
        /// F3 / Umschalt+F3: Betrachterfenster (<see cref="Viewer.ViewerWindow"/>) über dem Hauptfenster, in Lage und Größe des letzten;
        /// wartet nicht, bis es geschlossen ist. Mehrere dürfen gleichzeitig offen sein.
        /// </summary>
        public Task OpenViewerAsync(IReadOnlyList<string> panelFiles, int index, ViewerOptions? options = null)
        {
            if (panelFiles.Count == 0) return Task.CompletedTask;
            new Viewer.ViewerWindow(_rt.Platform.Fs, panelFiles, index, _rt.Session, options).Show(_window);
            return Task.CompletedTask;
        }

        // ---- Suche ----

        /// <summary>
        /// Alt+F7: Suchdialog (<see cref="SearchDialog"/>) – alles aus dem Speicher (F16): „kein Index für diesen Ordner“ aus den Suchorten der
        /// Einstellungen, der Grund, warum „Index anlegen“ hier nicht geht (F20/M5), die markierten Ordner des aktiven Panels und die zuletzt
        /// benutzten Suchen. Wird „Index anlegen“ gewählt, legt <see cref="CreateIndexAsync"/> den Suchort im Hintergrund an; die gelieferte Suche
        /// läuft gleich ohne Index.
        /// </summary>
        public async Task<SearchQuery?> AskSearchAsync(SearchQuery proposal)
        {
            AppServices s = _rt.Services;
            StringComparer names = _rt.Platform.Fs.NameComparer;
            PanelTab tab = _rt.Ws.Active.Active;
            List<string> marked = tab.View.Visible.Where(i => !i.IsParent && i.Marked && i.Entry.IsDir).Select(tab.PathOf).ToList();
            var context = new SearchDialogContext
            {
                HasIndex = folder => SearchForm.HasIndex(s.Settings.Search, folder, names),
                // F20/M5 und: kein verschachtelter Suchort in einem Ausschluss (die Ausnahme bleibt)
                IndexWhyNot = SearchForm.CreateIndexWhyNot(s.IndexControl, s.Settings.Search, proposal.Folders.Count > 0 ? proposal.Folders[0] : "", names),
                MarkedFolders = marked,
                Recent = s.Searches?.All ?? [],
            };
            var dialog = new SearchDialog(proposal, context);
            if (await _window.ShowOverlayAsync(dialog) is not SearchQuery q) return null;
            if (dialog.CreateIndex && q.Folders.Count > 0) _ = CreateIndexAsync(q.Folders[0]);
            return q;
        }

        // ---- Ordnervergleich ----

        /// <summary>
        /// Umschalt+F2: Optionen des Vergleichs (<see cref="CompareOptionsDialog"/>) mit den gemerkten als Vorschlag. Bestätigt: die Wahl wird
        /// gemerkt – die Gruppe ersetzt, nicht verändert (F9) – und settings.json im Hintergrund gespeichert.
        /// </summary>
        public async Task<CompareOptions?> AskCompareAsync(CompareSettings s)
        {
            if (await _window.ShowOverlayAsync(new CompareOptionsDialog(s)) is not CompareOptions o) return null;
            _rt.Services.Settings.Compare = new CompareSettings
            {
                Recursive = o.Recursive,
                DetectMoved = o.DetectMoved,
                Content = o.Content,
                IgnoreHourOffset = o.IgnoreHourOffset,
                Excludes = [.. o.Excludes],
            };
            await SaveSettingsAsync();
            return o;
        }

        /// <summary>Die Vergleichsansicht über beiden Panels (<see cref="Views.CompareView"/>); der Vergleich läuft im Hintergrund.</summary>
        public Task ShowCompareAsync(string left, string right, CompareOptions o)
        {
            _window.ShowCompare(left, right, o);
            return Task.CompletedTask;
        }

        /// <summary>Vorschau des Angleichens (<see cref="SyncPreviewDialog"/>); true = ausführen.</summary>
        public async Task<bool> ConfirmSyncAsync(SyncSummary s, IReadOnlyList<SyncItem> items)
            => await _window.ShowOverlayAsync(new SyncPreviewDialog(s, items)) is true;

        /// <summary>
        /// „Für diesen Ordner einen Index anlegen“ (F20, Task 6 M6): nur im Fenster, das den Index pflegt. Erst in die Einstellungen (sie sind
        /// maßgeblich, F21; die Gruppe wird ersetzt, nicht verändert – F9), speichern, dann <see cref="IIndexControl.AddLocationAsync"/> im
        /// Hintergrund. Scheitert es, eine Meldung.
        /// </summary>
        public async Task CreateIndexAsync(string folder)
        {
            IIndexControl? control = _rt.Services.IndexControl;
            string? why = SearchForm.CreateIndexWhyNot(control, _rt.Services.Settings.Search, folder, _rt.Platform.Fs.NameComparer);
            if (control == null || why != null)
            {
                Notify(why ?? L.T("In diesem Fenster gibt es keinen Suchindex."), error: true);
                return;
            }
            StringComparer names = _rt.Platform.Fs.NameComparer;
            AppSettings settings = _rt.Services.Settings;
            SearchSettings search = (settings.Search ?? new SearchSettings()).Clone();
            SearchLocation? location = search.Locations.FirstOrDefault(l => l != null && names.Equals(FsPath.Normalize(l.Path), FsPath.Normalize(folder)));
            if (location == null)
            {
                location = new SearchLocation { Path = folder };
                search.Locations.Add(location);
                settings.Search = search;
                await SaveSettingsAsync();
            }
            SearchLocation add = location.Clone();
            try
            {
                await Task.Run(() => control.AddLocationAsync(add));
                Notify(L.F("Der Index für „{0}“ wird im Hintergrund aufgebaut.", FsPath.Name(folder)));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // bewusst jede Ausnahme: der Nutzer soll den Grund lesen (z. B. ein anderes Fenster hat das Schreiben übernommen)
                Notify(L.F("Der Index ließ sich nicht anlegen: {0}", e.Message), error: true);
            }
        }

        /// <summary>Die Lückenliste eines Suchergebnisses (Lückenzeile, <c>search.gaps</c>).</summary>
        public async Task ShowGapsAsync(SearchSource s)
        {
            // „Text erkennen“: was es jetzt anbietet, kommt aus dem Speicher; ob die Werkzeuge da sind, wird im Hintergrund neu geprüft (F15) und
            // aktualisiert den Knopf, sobald die Antwort da ist
            PdfToolsStatus? tools = _rt.Services.PdfStatus;
            var dialog = new GapListDialog(s, reason => SearchCommands.RecognizeFiles(_window.NewContext(), reason));
            Action changed = () => _dispatcher.Post(() =>
            {
                if (!dialog.IsClosed) dialog.RefreshRecognize();
            });
            if (tools != null)
            {
                tools.Changed += changed;
                _ = tools.RefreshAsync();
            }
            object? answer;
            try
            {
                answer = await _window.ShowOverlayAsync(dialog);
            }
            finally
            {
                if (tools != null) tools.Changed -= changed;
            }
            string? command = Equals(answer, GapListDialog.RecognizeRequested) ? @"search.recognize"
                : Equals(answer, GapListDialog.RecognizeAgainRequested) ? @"search.recognizeAgain" : null;
            if (command == null) return;
            // M6: ging der Befehl inzwischen nicht mehr, sagt die Meldung warum
            if (_rt.Commands.WhyNot(command, _window.NewContext()) is { } why) Notify(why, error: true);
            else _window.Execute(command);
        }

        /// <summary>searches.json im Hintergrund – erst, wenn die Datei gelesen ist (sonst gingen ältere Suchen verloren).</summary>
        void SaveSearches(RecentSearches searches)
        {
            if (!searches.Loaded) return;
            RecentSearchesFile snapshot = searches.ToFile();
            if (_dispatcher.CheckAccess()) _ = SaveAsync(SettingsStore.SearchesFile, snapshot);
            else _dispatcher.Post(() => _ = SaveAsync(SettingsStore.SearchesFile, snapshot));
        }

        /// <summary>app.info: Infofenster „Über ai.TRI“ mit den Tasten der geltenden Belegung (Enter und Esc schließen).</summary>
        public async Task ShowInfoAsync() => await _window.ShowOverlayAsync(new InfoDialog(_window.Keys, _rt.Commands)
        {
            CheckUpdates = OpenReleasePageAsync,
            OpenLog = AppLog.Folder != null ? () => CoreCommands.OpenLogFolderAsync(_rt.Ws) : null,
        });

        /// <summary>
        /// app.checkUpdates und Knopf im Infofenster: die Seite der Veröffentlichungen (<see cref="InfoDialog.RepositoryUrl"/> + „/releases“) im
        /// Browser. Der Shell-Aufruf läuft im Hintergrund (er kann hängen, z. B. bei einem langsamen Standardprogramm); ein Fehler wird zur Meldung.
        /// </summary>
        public async Task OpenReleasePageAsync()
        {
            string url = InfoDialog.RepositoryUrl + @"/releases";
            IShell shell = _rt.Platform.Shell;
            try
            {
                await Task.Run(() => shell.OpenWithDefault(url));
            }
            catch (Exception e)
            {
                // bewusst jede Ausnahme: ein Browser, der nicht startet, darf das Programm nicht mitreißen
                Notify(L.F("Die Seite {0} lässt sich nicht öffnen: {1}", url, e.Message), error: true);
            }
        }

        /// <summary>Strg+J: Liste der Aufträge ausklappen (Fokus darin; Esc klappt sie ein).</summary>
        public Task ShowQueueAsync()
        {
            _window.ShowQueue();
            return Task.CompletedTask;
        }

        // ---- Palette, Navigation, Eingaben ----

        /// <summary>
        /// Strg+P: Palette mit den jetzt ausführbaren Befehlen; der gewählte läuft danach über die Registry. Ist die Befehlspalette in
        /// Alltagssprache eingerichtet, bietet die Palette zusätzlich „Mit KI: …“ an; einen in der Vorschau bestätigten Plan führt
        /// <see cref="RunPalettePlanAsync"/> aus (UiHost.Ki.cs).
        /// </summary>
        public async Task ShowPaletteAsync()
        {
            CommandContext c = _window.NewContext();
            KeyMap keys = _window.Keys;
            var items = _rt.Commands.All
                .Where(d => d.InPalette && _rt.Commands.CanExecute(d.Id, c))
                .Select(d => new PaletteItem(d.Id, L.T(d.Name), L.T(d.Category), KeyDisplay.Of(keys, d.Id), L.T(d.Keywords), d.Dangerous))
                .ToList();
            Func<string, CancellationToken, Task<PaletteKiAnswer>>? ki = Ki.IsAvailable(KiFeature.Palette) ? AskPaletteKiAsync : null;
            switch (await _window.ShowOverlayAsync(new CommandPalette(items, _rt.Commands.Recent.ToList(), ki)))
            {
                case string id:
                    _window.Execute(id);
                    break;
                case PalettePlan plan:
                    await RunPalettePlanAsync(plan);
                    break;
            }
        }

        /// <summary>Strg+G: Ordner aus Verlauf und Favoriten; Entf im Dialog entfernt Besuche.</summary>
        public async Task<string?> PickQuickJumpAsync()
            => await _window.ShowOverlayAsync(new QuickJumpDialog(_rt.Services.Visits, _rt.Services.Favorites, () => DateTime.UtcNow,
                KeyDisplay.First(_rt.Services.Keys, "nav.favorites"))) as string;

        /// <summary>Strg+D: Favoriten bearbeiten; mit OK übernommen und gleich gespeichert (nicht auf dem UI-Thread).</summary>
        public async Task EditFavoritesAsync()
        {
            Favorites favorites = _rt.Services.Favorites;
            var dialog = new FavoritesDialog(favorites.Items, _rt.Ws.Active.Active.Path, favorites.Comparer, FavoriteKeyLabel);
            if (await _window.ShowOverlayAsync(dialog) is not List<Favorite> result) return;
            favorites.Items = result;
            await SaveAsync(SettingsStore.FavoritesFile, new Favorites { Items = new List<Favorite>(result) });
        }

        /// <summary>Alt+F1 / Alt+F2: Laufwerksmenü am Panel der Seite.</summary>
        public async Task<string?> PickDriveAsync(Side side)
        {
            var menu = new DriveMenu(_rt.Platform.Fs, _rt.Services.Favorites, n => KeyDisplay.First(_window.Keys, FavoriteCommand + n));
            _window.AnchorToPanel(menu, side);
            return await _window.ShowOverlayAsync(menu) as string;
        }

        /// <summary>
        /// Num+ / Num−: Muster abfragen; Vorgabe ist das zuletzt benutzte (anfangs "*.*"). Mit eingerichteter KI auch aus einer Beschreibung
        /// (<see cref="PatternPrompt"/>); Beispiele und Trefferzahl aus den sichtbaren Dateinamen des aktiven Panels (aus dem Speicher).
        /// </summary>
        public async Task<string?> AskPatternAsync(bool mark)
        {
            string title = mark ? L.T("Markieren nach Muster") : L.T("Markierung nach Muster aufheben");
            string[] files = _rt.Ws.Active.Active.View.Visible.Where(i => !i.IsParent && !i.Entry.IsDir).Select(i => i.Entry.Name).ToArray();
            if (await _window.ShowOverlayAsync(new PatternPrompt(title, _lastPattern, files, Ki)) is not string pattern || string.IsNullOrWhiteSpace(pattern))
                return null;
            _lastPattern = pattern.Trim();
            return _lastPattern;
        }

        /// <summary>Strg+K, Strg+Enter, Strg+Umschalt+Enter: Fokus in die Befehlszeile, ggf. mit Text an der Einfügemarke.</summary>
        public Task FocusSearchBoxAsync()
        {
            _window.FocusSearchBox();
            return Task.CompletedTask;
        }

        public Task FocusCommandLineAsync(string? insert)
        {
            _window.FocusCommandLine(insert);
            return Task.CompletedTask;
        }

        /// <summary>Strg+L: Pfadleiste des aktiven Panels als Texteingabe (Enter wechselt, Esc bricht ab); wartet nicht auf die Eingabe.</summary>
        public Task FocusPathEditAsync()
        {
            _window.EditPath();
            return Task.CompletedTask;
        }

        /// <summary>„Pfad kopieren“: legt den Text in die Zwischenablage des Hauptfensters (UI-Thread; kein Dateizugriff).</summary>
        public async Task CopyTextAsync(string text)
        {
            if (_window.Clipboard is not { } clipboard) throw new InvalidOperationException(L.T("Die Zwischenablage ist nicht erreichbar."));
            await clipboard.SetTextAsync(text);
        }

        /// <summary>
        /// Windows-Format, mit dem der Explorer ausgeschnittene von kopierten Dateien unterscheidet: 4 Byte, 2 = verschieben, 5 = kopieren
        /// (DROPEFFECT_MOVE, DROPEFFECT_COPY | DROPEFFECT_LINK).
        /// </summary>
        static readonly DataFormat<byte[]> DropEffectFormat = DataFormat.CreateBytesPlatformFormat(@"Preferred DropEffect");
        const int DropEffectMove = 2, DropEffectCopy = 5;

        /// <summary>Zeitgrenze für das Auflösen der Pfade bei Strg+C / Strg+X (Tests verkürzen sie).</summary>
        internal static TimeSpan ClipboardResolveLimit = TimeSpan.FromSeconds(10);

        /// <summary>Für Tests: löst einen Pfad zum Eintrag der Zwischenablage auf (statt des StorageProvider des Fensters).</summary>
        internal Func<string, Task<IStorageItem?>>? ClipboardItemOf { get; set; }

        /// <summary>Strg+C / Strg+X: Dateien und Ordner als Dateiliste in die Zwischenablage, dazu „ausgeschnitten“ für den Explorer.</summary>
        public async Task SetFileClipboardAsync(IReadOnlyList<string> paths, bool cut)
        {
            if (_window.Clipboard is not { } clipboard) throw new InvalidOperationException(L.T("Die Zwischenablage ist nicht erreichbar."));
            // Datei oder Ordner? Das fragt das Dateisystem – auf einem hängenden Netzlaufwerk beliebig lange. Deshalb im Hintergrund und mit
            // Zeitgrenze (Anti-Freeze); erst die fertigen Einträge kommen auf dem UI-Thread in die Zwischenablage. Der StorageProvider löst
            // lokale Pfade ohne den UI-Thread auf (Datei zuerst; ein Ordner ist keine Datei).
            IStorageProvider storage = _window.StorageProvider;
            Func<string, Task<IStorageItem?>> itemOf = ClipboardItemOf ?? (async path =>
                (IStorageItem?)await storage.TryGetFileFromPathAsync(path).ConfigureAwait(false)
                ?? await storage.TryGetFolderFromPathAsync(path).ConfigureAwait(false));
            Task<List<IStorageItem>> resolve = Task.Run(async () =>
            {
                var found = new List<IStorageItem>();
                foreach (string path in paths)
                    if (await itemOf(path).ConfigureAwait(false) is { } item) found.Add(item);
                return found;
            });
            List<IStorageItem> items;
            try
            {
                items = await resolve.WaitAsync(ClipboardResolveLimit);
            }
            catch (TimeoutException)
            {
                // die Auflösung läuft im Hintergrund weiter, ihr Ergebnis wird verworfen
                _ = resolve.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                throw new InvalidOperationException(L.T("Die Einträge antworten nicht – nichts in die Zwischenablage gelegt."));
            }
            var data = new DataTransfer();
            foreach (IStorageItem item in items) data.Add(DataTransferItem.CreateFile(item));
            if (data.Items.Count == 0) throw new InvalidOperationException(L.T("Die Zwischenablage ist nicht erreichbar."));
            data.Add(DataTransferItem.Create(DropEffectFormat, BitConverter.GetBytes(cut ? DropEffectMove : DropEffectCopy)));
            await clipboard.SetDataAsync(data);
            await clipboard.FlushAsync();   // Windows: bleibt nach dem Beenden für den Explorer erhalten
        }

        /// <summary>Strg+V: die Dateiliste der Zwischenablage (auch aus dem Explorer); ausgeschnitten, wenn „Preferred DropEffect“ verschieben sagt.</summary>
        public async Task<FileClipboard?> GetFileClipboardAsync()
        {
            if (_window.Clipboard is not { } clipboard) throw new InvalidOperationException(L.T("Die Zwischenablage ist nicht erreichbar."));
            using IAsyncDataTransfer? data = await clipboard.TryGetDataAsync();
            if (data == null || await data.TryGetFilesAsync() is not { Length: > 0 } items) return null;
            var paths = items.Select(i => i.TryGetLocalPath()).OfType<string>().ToList();
            if (paths.Count == 0) return null;
            bool cut = data.Contains(DropEffectFormat) && await data.TryGetValueAsync(DropEffectFormat) is { Length: >= 4 } effect
                && (BitConverter.ToInt32(effect, 0) & DropEffectMove) != 0;
            return new FileClipboard(paths, cut);
        }

        /// <summary>Nach dem Einfügen ausgeschnittener Dateien: Zwischenablage leeren (wie der Explorer).</summary>
        public async Task ClearClipboardAsync()
        {
            if (_window.Clipboard is { } clipboard) await clipboard.ClearAsync();
        }

        /// <summary>Befehl „Zuletzt besuchte Ordner“: die ▾-Liste der Pfadleiste des aktiven Panels (wartet nicht auf die Wahl).</summary>
        public Task ShowRecentFoldersAsync()
        {
            _window.ShowRecentFolders();
            return Task.CompletedTask;
        }

        /// <summary>Befehl „Rechtsklickmenü“ (Kontextmenü-Taste, Umschalt+F10): das Menü der Cursorzeile des aktiven Panels (wartet nicht auf die Wahl).</summary>
        public Task ShowContextMenuAsync()
        {
            _window.ShowCursorMenu();
            return Task.CompletedTask;
        }

        /// <summary>Schließt das Hauptfenster; laufen noch Aufträge, fragt das Fenster vorher nach.</summary>
        public Task QuitAsync()
        {
            _window.Close();
            return Task.CompletedTask;
        }

        public void Notify(string message, bool error = false)
        {
            if (_dispatcher.CheckAccess()) _window.ShowMessage(message, error);
            else _dispatcher.Post(() => _window.ShowMessage(message, error));
        }

        /// <summary>Ja/Nein-Frage als Dialog über dem Hauptfenster; true = <paramref name="yes"/> gewählt.</summary>
        public Task<bool> ConfirmAsync(string message, string yes, string no, bool yesIsDefault)
            => ConfirmDialog.AskAsync(_window, message, yes, no, yesIsDefault);

        /// <summary>Taste des Favoriten n, wie die Belegung sie vorsieht (z. B. "Alt+3"), sonst die Ziffer.</summary>
        string FavoriteKeyLabel(int n) => KeyDisplay.First(_window.Keys, FavoriteCommand + n) ?? n.ToString(CultureInfo.InvariantCulture);
    }
}
