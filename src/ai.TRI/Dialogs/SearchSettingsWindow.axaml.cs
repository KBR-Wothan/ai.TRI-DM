using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Controls;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Aitri.Dialogs
{
    /// <summary>Was die Gruppe „Suche“ über den Index zeigt (im Hintergrund ermittelt, F16): Suchorte mit Zählern und Größe; null = unbekannt.</summary>
    public sealed record SearchIndexInfo(IReadOnlyList<IndexRoot>? Roots, long? SizeBytes);

    /// <summary>Was sich an der Suche geändert hat – daraus folgt, was der Index tun muss.</summary>
    public enum SearchEditKind
    {
        /// <summary>Ein Suchort ist dazugekommen: Erstaufbau.</summary>
        Added,
        /// <summary>Ein Suchort ist entfernt (bestätigt): seine Einträge und die erkannten Texte, die nur er benutzt, werden gelöscht.</summary>
        Removed,
        /// <summary>Die Ausschlüsse eines Suchorts: Abgleich.</summary>
        Excluded,
        /// <summary>„Versteckte und Systemordner überspringen“: Abgleich aller Suchorte.</summary>
        SkipHidden,
        /// <summary>„Everything für die Namenssuche verwenden“: betrifft den Index nicht.</summary>
        UseEverything,
    }

    /// <summary>Eine Änderung der Suche; <paramref name="Path"/>: der betroffene Suchort.</summary>
    public sealed record SearchEdit(SearchEditKind Kind, string? Path = null);

    /// <summary>
    /// Was die Gruppe „Suche“ braucht. Gerufen wird auf dem UI-Thread; Datei- und Datenbankzugriffe laufen dahinter im Hintergrund, Fehler meldet
    /// der Host selbst.
    /// </summary>
    public interface ISearchSettingsHost
    {
        /// <summary>Die geltenden Sucheinstellungen – nie ändern (F9), sondern über <see cref="ReplaceAsync"/> ersetzen.</summary>
        SearchSettings Search { get; }

        /// <summary>Vergleich von Pfaden wie das Dateisystem.</summary>
        StringComparer Names { get; }

        /// <summary>Warum dieses Fenster Suchorte und Index nicht ändern darf (übersetzt, wie Task 6 M5); null = es darf.</summary>
        string? LockedReason { get; }

        /// <summary>Wo der Index liegt; null, solange der Ort noch bestimmt wird.</summary>
        IndexPlace? Place { get; }

        /// <summary>Zustand des Index hat sich geändert (beliebiger Thread).</summary>
        event Action? IndexChanged;

        /// <summary>Suchorte und Größe aus dem Index, im Hintergrund.</summary>
        Task<SearchIndexInfo> InfoAsync();

        /// <summary>Ordnerauswahl des Systems; der Pfad oder null.</summary>
        Task<string?> PickFolderAsync();

        /// <summary>Ja/Nein-Rückfrage, Nein ist der Standard; true = <paramref name="yes"/>.</summary>
        Task<bool> ConfirmAsync(string message, string yes, string no);

        /// <summary>Ersetzt die Sucheinstellungen (<paramref name="next"/> gehört danach dem Host), speichert und lässt den Index folgen.</summary>
        Task ReplaceAsync(SearchSettings next, SearchEdit edit);

        /// <summary>
        /// Löscht den Index eines Suchorts bzw. den ganzen (null). <paramref name="readTexts"/> false: das Lesen der Dokumenttexte bleibt danach
        /// angehalten (Neuaufbau nur auf Wunsch).
        /// </summary>
        Task DeleteIndexAsync(string? location, bool readTexts);

        /// <summary>Wie viele zuletzt benutzte Suchen es gibt.</summary>
        int RecentCount { get; }

        /// <summary>Löscht die zuletzt benutzten Suchen (und speichert).</summary>
        void ClearRecent();
    }

    /// <summary>
    /// Einstellungsgruppe „Suche“ als eigene Überlagerung (Befehl <c>search.locations</c> „Suchorte verwalten“, Knopf in den Einstellungen; Konzept
    /// 5.2/5.3): Liste der Suchorte mit Zustand („vollständig“, „{0} von {1}“, „nicht erreichbar“; auch Suchorte, die nur noch im Index stehen),
    /// hinzufügen über Pfad oder Ordnerwahl (leeres Feld), entfernen mit Rückfrage (F21: sagt, was gelöscht wird), Ausschlüsse des gewählten
    /// Suchorts als Ordnerliste, „Versteckte und Systemordner überspringen“, „Everything für die Namenssuche verwenden“ (S4-R28), Ort und Größe
    /// des Index (im Hintergrund, F16), Index je Suchort und gesamt löschen, zuletzt benutzte Suchen löschen. Jede Änderung ersetzt die
    /// Sucheinstellungen (F9) und gilt sofort; der Hinweis darunter nennt die Folge. Im Leser-Fenster ist alles gesperrt, was den Index ändert –
    /// mit Grund (F20). Ganz per Tastatur: Zugriffstasten, Entf in den Listen, Enter in den Feldern fügt hinzu, Esc schließt.
    /// </summary>
    public partial class SearchSettingsWindow : Overlay
    {
        /// <summary>Eine Zeile der Suchorte: Pfad, steht er in den Einstellungen (sonst nur noch im Index), Text mit Zustand.</summary>
        sealed record LocationItem(string Path, bool InSettings, string Text)
        {
            public override string ToString() => Text;
        }

        readonly ISearchSettingsHost? _host;
        SearchIndexInfo? _info;
        bool _infoRunning, _infoAgain;
        bool _updating;   // Listen und Schalter werden vom Programm gefüllt: deren Änderung nicht als Eingabe werten

        public SearchSettingsWindow()
        {
            InitializeComponent();
            LocationsLabel.Target = LocationsList;
            ExcludedLabel.Target = ExcludedList;
        }

        public SearchSettingsWindow(ISearchSettingsHost host) : this()
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            CloseButton.Click += (_, _) => Cancel();
            AddLocationButton.Click += (_, _) => _ = AddLocationAsync();
            RemoveLocationButton.Click += (_, _) => _ = RemoveLocationAsync();
            DeleteLocationIndexButton.Click += (_, _) => _ = DeleteLocationIndexAsync();
            AddExcludeButton.Click += (_, _) => _ = AddExcludeAsync();
            RemoveExcludeButton.Click += (_, _) => _ = RemoveExcludeAsync();
            DeleteIndexButton.Click += (_, _) => _ = DeleteWholeIndexAsync();
            ClearRecentButton.Click += (_, _) => ClearRecent();
            LocationsList.SelectionChanged += (_, _) =>
            {
                if (!_updating) ShowState();
            };
            ExcludedList.SelectionChanged += (_, _) =>
            {
                if (!_updating) ShowButtons();
            };
            LocationsList.AddHandler(KeyDownEvent, (_, e) => OnListDelete(e, RemoveLocationButton, RemoveLocationAsync), RoutingStrategies.Tunnel);
            ExcludedList.AddHandler(KeyDownEvent, (_, e) => OnListDelete(e, RemoveExcludeButton, RemoveExcludeAsync), RoutingStrategies.Tunnel);
            LocationBox.AddHandler(KeyDownEvent, (_, e) => OnBoxEnter(e, AddLocationAsync), RoutingStrategies.Tunnel);
            ExcludeBox.AddHandler(KeyDownEvent, (_, e) => OnBoxEnter(e, AddExcludeAsync), RoutingStrategies.Tunnel);
            SkipHiddenBox.IsCheckedChanged += (_, _) =>
            {
                if (_updating) return;
                bool on = SkipHiddenBox.IsChecked == true;
                _ = ReplaceAsync(s => s.SkipHidden = on, new SearchEdit(SearchEditKind.SkipHidden),
                    L.T("Gilt jetzt – der Abgleich der Suchorte läuft im Hintergrund."));
            };
            UseEverythingBox.IsCheckedChanged += (_, _) =>
            {
                if (_updating) return;
                bool on = UseEverythingBox.IsChecked == true;
                _ = ReplaceAsync(s => s.UseEverything = on, new SearchEdit(SearchEditKind.UseEverything), null);
            };

            Action changed = () => Dispatcher.UIThread.Post(() =>
            {
                if (IsClosed) return;
                ShowState();
                RefreshInfo();
            });
            host.IndexChanged += changed;
            _ = Result.ContinueWith(_ => host.IndexChanged -= changed, TaskScheduler.Default);
            ShowAll();
            RefreshInfo();
        }

        // für Tests
        internal IReadOnlyList<string> SearchLocationPaths => Items().Select(i => i.Path).ToList();
        internal IReadOnlyList<string> SearchLocationTexts => Items().Select(i => i.Text).ToList();
        internal IReadOnlyList<string> ExcludedPaths => ExcludedList.Items.Cast<object?>().Select(o => o?.ToString() ?? "").ToList();

        IEnumerable<LocationItem> Items() => LocationsList.Items.OfType<LocationItem>();

        /// <summary>Fokus auf die Liste der Suchorte, ohne Suchort ins Feld für einen neuen.</summary>
        public override void FocusInitial()
        {
            Control target = LocationsList.ItemCount > 0 ? LocationsList : LocationBox.IsEnabled ? LocationBox : CloseButton;
            if (target.Focus(NavigationMethod.Tab)) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsClosed) target.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
        }

        /// <summary>Liste, Schalter, Ort und Größe mit dem geltenden Stand.</summary>
        void ShowAll()
        {
            if (_host is not { } host) return;
            bool updating = _updating;
            _updating = true;
            try
            {
                SearchSettings s = host.Search;
                string? selected = Selected()?.Path;
                var items = new List<LocationItem>();
                foreach (SearchLocation l in s.Locations ?? [])
                    if (l != null && !string.IsNullOrWhiteSpace(l.Path)) items.Add(new LocationItem(l.Path, true, l.Path + @"  ·  " + StateOf(l.Path)));
                foreach (IndexRoot r in _info?.Roots ?? [])
                    if (!items.Exists(i => host.Names.Equals(FsPath.Normalize(i.Path), FsPath.Normalize(r.Path))))
                        items.Add(new LocationItem(r.Path, false, r.Path + @"  ·  " + L.T("nur noch im Index – steht nicht in den Einstellungen")));
                LocationsList.ItemsSource = items;
                int at = selected == null ? -1 : items.FindIndex(i => host.Names.Equals(i.Path, selected));
                LocationsList.SelectedIndex = at >= 0 ? at : items.Count > 0 ? 0 : -1;
                NoLocations.IsVisible = items.Count == 0;
                SkipHiddenBox.IsChecked = s.SkipHidden;
                UseEverythingBox.IsChecked = s.UseEverything;
                IndexPlace? place = host.Place;
                IndexPlacePath.Text = place?.Dir ?? L.T("wird gerade bestimmt …");
                IndexPlaceNote.IsVisible = place?.Fallback == true;
                IndexSize.Text = _info == null ? L.T("Größe: wird berechnet …")
                    : _info.SizeBytes is { } size ? L.F("Größe: {0}", Format.Size(size, FileColumns.Culture)) : L.T("Größe: unbekannt");
            }
            finally { _updating = updating; }
            ShowState();
        }

        /// <summary>Ausschlüsse des gewählten Suchorts, dann die Knöpfe.</summary>
        void ShowState()
        {
            if (_host is not { } host) return;
            bool updating = _updating;
            _updating = true;
            try
            {
                SearchLocation? loc = Selected() is { InSettings: true } item ? Find(host.Search, item.Path) : null;
                ExcludedSection.IsVisible = loc != null;
                ExcludedHeader.Text = loc == null ? "" : L.F("Ordner in „{0}“, die nicht durchsucht werden.", loc.Path);
                string? exSelected = ExcludedList.SelectedItem as string;
                List<string> excluded = loc?.Excluded?.Where(x => !string.IsNullOrWhiteSpace(x)).ToList() ?? [];
                ExcludedList.ItemsSource = excluded;
                int ex = exSelected == null ? -1 : excluded.IndexOf(exSelected);
                ExcludedList.SelectedIndex = ex >= 0 ? ex : excluded.Count > 0 ? 0 : -1;
            }
            finally { _updating = updating; }
            ShowButtons();
        }

        /// <summary>Gesperrte Knöpfe und der Grund (F20): Ändern nur im Fenster, das den Index pflegt.</summary>
        void ShowButtons()
        {
            if (_host is not { } host) return;
            bool updating = _updating;
            _updating = true;
            try
            {
                string? reason = host.LockedReason;
                bool free = reason == null;
                LockHint.Text = reason ?? "";
                LockHint.IsVisible = !free;
                LocationItem? item = Selected();
                bool loc = item is { InSettings: true };
                LocationBox.IsEnabled = AddLocationButton.IsEnabled = free;
                RemoveLocationButton.IsEnabled = free && item != null;
                DeleteLocationIndexButton.IsEnabled = free && item != null;
                ExcludeBox.IsEnabled = AddExcludeButton.IsEnabled = free && loc;
                RemoveExcludeButton.IsEnabled = free && loc && ExcludedList.SelectedIndex >= 0;
                SkipHiddenBox.IsEnabled = free;
                DeleteIndexButton.IsEnabled = free && host.Place != null;
                ClearRecentButton.IsEnabled = host.RecentCount > 0;
            }
            finally { _updating = updating; }
        }

        /// <summary>Zustand eines Suchorts aus dem Index: „vollständig“, „{0} von {1}“ (Dokumente mit Text), „nicht erreichbar“.</summary>
        string StateOf(string path)
        {
            if (_info?.Roots is not { } roots) return _host?.Place == null ? "" : L.T("Zustand wird ermittelt …");
            IndexRoot? r = roots.FirstOrDefault(x => _host!.Names.Equals(FsPath.Normalize(x.Path), FsPath.Normalize(path)));
            if (r == null) return L.T("noch nicht im Index");
            if (!r.Reachable) return L.T("nicht erreichbar");
            if (r.Complete && r.Pending == 0) return L.T("vollständig");
            return L.F("{0} von {1}", (r.Documents - r.Pending).ToString(@"N0", FileColumns.Culture), r.Documents.ToString(@"N0", FileColumns.Culture));
        }

        LocationItem? Selected() => LocationsList.SelectedItem as LocationItem;

        SearchLocation? Find(SearchSettings s, string path)
            => s.Locations?.FirstOrDefault(l => l != null && _host!.Names.Equals(FsPath.Normalize(l.Path), FsPath.Normalize(path)));

        /// <summary>Größe und Zustände im Hintergrund neu holen; läuft schon ein Holen, danach (höchstens einmal je Sekunde) noch einmal.</summary>
        void RefreshInfo()
        {
            if (_host is not { } host) return;
            if (_infoRunning)
            {
                _infoAgain = true;
                return;
            }
            _infoRunning = true;
            _ = LoadInfoAsync(host);
        }

        async Task LoadInfoAsync(ISearchSettingsHost host)
        {
            try
            {
                SearchIndexInfo info;
                try { info = await host.InfoAsync(); }
                catch (Exception ex)
                {
                    // bewusst jede Ausnahme: dann sind Größe und Zustand eben unbekannt
                    Trace.TraceWarning(@"SearchSettingsWindow: index info " + ex.GetType().Name);
                    info = new SearchIndexInfo(null, null);
                }
                if (IsClosed) return;
                _info = info;
                ShowAll();
                if (_infoAgain) await Task.Delay(1000);
            }
            finally
            {
                _infoRunning = false;
                if (_infoAgain && !IsClosed)
                {
                    _infoAgain = false;
                    RefreshInfo();
                }
            }
        }

        /// <summary>Ersetzt die Sucheinstellungen durch eine geänderte Kopie (F9) und zeigt die Folge.</summary>
        async Task ReplaceAsync(Action<SearchSettings> change, SearchEdit edit, string? hint)
        {
            if (_host is not { } host) return;
            SearchSettings next = (host.Search ?? new SearchSettings()).Clone();
            change(next);
            Hint(hint);
            Task done = host.ReplaceAsync(next, edit);
            ShowAll();
            try { await done; }
            catch (Exception ex)
            {
                // der Host meldet selbst; hier nur nicht unbeobachtet lassen
                Trace.TraceWarning(@"SearchSettingsWindow: replace " + ex.GetType().Name);
            }
            if (!IsClosed) RefreshInfo();
        }

        void Hint(string? text)
        {
            SearchHint.Text = text ?? "";
            SearchHint.IsVisible = !string.IsNullOrEmpty(text);
        }

        /// <summary>Der Pfad im Feld als voller Ordnerpfad; leeres Feld: Ordnerwahl. Sonst null (mit Grund im Hinweis bzw. abgebrochen).</summary>
        async Task<string?> PathOfAsync(TextBox box)
        {
            string text = (box.Text ?? "").Trim();
            if (text.Length == 0)
            {
                try { text = (await _host!.PickFolderAsync())?.Trim() ?? ""; }
                catch (Exception ex)
                {
                    // die Auswahl des Systems scheiterte: der Pfad lässt sich eintippen
                    Trace.TraceError(@"SearchSettingsWindow: pick folder " + ex);
                    text = "";
                }
                if (IsClosed || text.Length == 0)
                {
                    if (!IsClosed) box.Focus(NavigationMethod.Tab);
                    return null;
                }
            }
            text = FsPath.AnchorDrive(text);
            if (!FsPath.IsFullyQualified(text))
            {
                Hint(L.T("Bitte einen vollständigen Pfad angeben, mit Laufwerk bzw. Server."));
                return null;
            }
            return FsPath.Normalize(text);
        }

        /// <summary>„Suchort hinzufügen“: in die Einstellungen, dann Erstaufbau.</summary>
        async Task AddLocationAsync()
        {
            if (_host is not { LockedReason: null } host || await PathOfAsync(LocationBox) is not { } path) return;
            if (Find(host.Search, path) is { } existing)
            {
                Hint(L.F("„{0}“ ist schon ein Suchort.", existing.Path));
                return;
            }
            if (SearchForm.ExcludingLocation(host.Search, path, host.Names) is { } outer)
            {
                Hint(L.F("Dieser Ordner ist im Suchort „{0}“ ausgeschlossen – die Ausnahme bleibt bestehen, hier entsteht kein eigener Index.", outer));
                return;
            }
            LocationBox.Text = "";
            await ReplaceAsync(s => s.Locations.Add(new SearchLocation { Path = path }), new SearchEdit(SearchEditKind.Added, path),
                L.F("„{0}“ ist jetzt Suchort – der Erstaufbau läuft im Hintergrund.", path));
            int at = Items().ToList().FindIndex(i => host.Names.Equals(i.Path, path));
            if (at >= 0) LocationsList.SelectedIndex = at;
        }

        /// <summary>
        /// „Suchort entfernen“ (Entf in der Liste): fragt (Nein ist Standard) und sagt, was gelöscht wird (F21). Ein Suchort, der nur noch im
        /// Index steht, verliert dabei seinen Index.
        /// </summary>
        async Task RemoveLocationAsync()
        {
            if (_host is not { LockedReason: null } host || Selected() is not { } item) return;
            if (!item.InSettings)
            {
                await DeleteLocationIndexAsync();
                return;
            }
            string message = L.F("Suchort „{0}“ entfernen? Der Index dieses Suchorts wird gelöscht. Gelöscht werden seine Einträge und die erkannten Texte, die nur er benutzt; die Dateien selbst bleiben unberührt.", item.Path);
            if (!await host.ConfirmAsync(message, L.T("Entfernen"), L.T("Abbrechen")) || IsClosed) return;
            int at = LocationsList.SelectedIndex;
            await ReplaceAsync(s => s.Locations.RemoveAll(l => l != null && host.Names.Equals(FsPath.Normalize(l.Path), FsPath.Normalize(item.Path))),
                new SearchEdit(SearchEditKind.Removed, item.Path), L.F("„{0}“ ist kein Suchort mehr; sein Index wird gelöscht.", item.Path));
            int count = LocationsList.ItemCount;
            LocationsList.SelectedIndex = count == 0 ? -1 : Math.Min(at, count - 1);
            FocusSoon(count == 0 ? LocationBox : LocationsList);
        }

        /// <summary>„Index dieses Suchorts löschen“: fragt (Nein ist Standard); steht er in den Einstellungen, wird er danach neu aufgebaut.</summary>
        async Task DeleteLocationIndexAsync()
        {
            if (_host is not { LockedReason: null } host || Selected() is not { } item) return;
            string message = item.InSettings
                ? L.F("Index von „{0}“ löschen? Gelöscht werden seine Einträge und die erkannten Texte, die nur er benutzt; danach wird er neu aufgebaut.", item.Path)
                : L.F("Index von „{0}“ löschen? Er steht nicht mehr in den Einstellungen; gelöscht werden seine Einträge und die erkannten Texte, die nur er benutzt.", item.Path);
            if (!await host.ConfirmAsync(message, L.T("Löschen"), L.T("Abbrechen")) || IsClosed) return;
            Hint(item.InSettings ? L.F("Der Index von „{0}“ wird gelöscht und neu aufgebaut.", item.Path) : L.F("Der Index von „{0}“ wird gelöscht.", item.Path));
            await Run(host.DeleteIndexAsync(item.Path, readTexts: true));
        }

        /// <summary>
        /// „Gesamten Index löschen“: fragt (Nein ist Standard) und nennt den Ort; danach „Jetzt neu aufbauen?“ (Nein ist Standard). Die Suchorte
        /// bleiben (die Einstellungen sind maßgeblich); bei Nein bleibt das Lesen der Dokumenttexte angehalten, bis der Nutzer es fortsetzt.
        /// </summary>
        async Task DeleteWholeIndexAsync()
        {
            if (_host is not { LockedReason: null, Place: { } place } host) return;
            string message = L.F("Gesamten Index löschen? Er liegt in {0}. Gelöscht werden alle Einträge und alle erkannten Texte; die Dateien selbst bleiben unberührt.", place.Dir);
            if (!await host.ConfirmAsync(message, L.T("Löschen"), L.T("Abbrechen")) || IsClosed) return;
            bool rebuild = await host.ConfirmAsync(
                L.T("Jetzt neu aufbauen? Nein: die Suchorte werden nur nach Ordnern und Namen neu eingelesen, das Lesen der Dokumenttexte bleibt angehalten, bis Sie es fortsetzen („Index anhalten oder fortsetzen“). Wer gar keinen Index will, entfernt die Suchorte."),
                L.T("Neu aufbauen"), L.T("Nein"));
            if (IsClosed) return;
            Hint(rebuild ? L.T("Der Index wird gelöscht und neu aufgebaut.")
                : L.T("Der Index wird gelöscht; das Lesen der Dokumenttexte ist angehalten."));
            await Run(host.DeleteIndexAsync(null, rebuild));
        }

        async Task Run(Task work)
        {
            try { await work; }
            catch (Exception ex)
            {
                // der Host meldet selbst
                Trace.TraceWarning(@"SearchSettingsWindow: delete index " + ex.GetType().Name);
            }
            if (!IsClosed) RefreshInfo();
        }

        /// <summary>„Ausschluss hinzufügen“: nur ein Ordner innerhalb des gewählten Suchorts.</summary>
        async Task AddExcludeAsync()
        {
            if (_host is not { LockedReason: null } host || Selected() is not { InSettings: true } item || await PathOfAsync(ExcludeBox) is not { } path) return;
            if (host.Names.Equals(path, FsPath.Normalize(item.Path)) || !FsPath.IsSameOrInside(item.Path, path, host.Names))
            {
                Hint(L.F("Ein Ausschluss muss ein Ordner innerhalb von „{0}“ sein.", item.Path));
                return;
            }
            if (Find(host.Search, item.Path)?.Excluded?.Any(x => host.Names.Equals(FsPath.Normalize(x), path)) == true)
            {
                Hint(L.F("„{0}“ ist schon ausgeschlossen.", path));
                return;
            }
            ExcludeBox.Text = "";
            await ReplaceAsync(s => Find(s, item.Path)?.Excluded.Add(path), new SearchEdit(SearchEditKind.Excluded, item.Path),
                L.F("Ausschlüsse von „{0}“ gelten jetzt – der Abgleich läuft im Hintergrund, Einträge im Ausschluss werden aus dem Index entfernt.", item.Path));
        }

        /// <summary>„Ausschluss entfernen“ (Entf in der Liste): der Ordner wird wieder durchsucht.</summary>
        async Task RemoveExcludeAsync()
        {
            if (_host is not { LockedReason: null } host || Selected() is not { InSettings: true } item || ExcludedList.SelectedItem is not string path) return;
            int at = ExcludedList.SelectedIndex;
            await ReplaceAsync(s => Find(s, item.Path)?.Excluded.RemoveAll(x => host.Names.Equals(x, path)), new SearchEdit(SearchEditKind.Excluded, item.Path),
                L.F("Ausschlüsse von „{0}“ gelten jetzt – der Abgleich läuft im Hintergrund.", item.Path));
            int count = ExcludedList.ItemCount;
            ExcludedList.SelectedIndex = count == 0 ? -1 : Math.Min(at, count - 1);
            FocusSoon(count == 0 ? ExcludeBox : ExcludedList);
        }

        void ClearRecent()
        {
            if (_host is not { } host) return;
            host.ClearRecent();
            Hint(L.T("Die zuletzt benutzten Suchen sind gelöscht."));
            ShowButtons();
            if (!ClearRecentButton.IsEnabled) FocusSoon(CloseButton);
        }

        /// <summary>Fokus auf ein Element – sofort, sonst sobald es angeordnet ist.</summary>
        void FocusSoon(Control target)
        {
            if (target.Focus(NavigationMethod.Tab)) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsClosed) target.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
        }

        void OnListDelete(KeyEventArgs e, Button button, Func<Task> remove)
        {
            if (e.Key != Key.Delete || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            if (button.IsEnabled) _ = remove();
        }

        static void OnBoxEnter(KeyEventArgs e, Func<Task> add)
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;   // nicht „Schließen“ (Standardknopf)
            _ = add();
        }
    }
}
