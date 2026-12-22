using System;
using System.Collections.Generic;
using Aitri.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Aitri.Views
{
    /// <summary>Wo ein Rechtsklickmenü des Panels hingehört (A2).</summary>
    public enum PanelMenu { Row, EmptyArea, Header, Tab }

    /// <summary>
    /// Eine Seite des Hauptfensters: Tab-Leiste, Pfadleiste, Spaltenkopf, Dateiliste und Statuszeile für den aktiven Tab einer
    /// <see cref="PanelSide"/>. Befehle (Strg+T …) kommen über die Tastenweiterleitung des Hauptfensters; was das Panel selbst
    /// auslöst (Klick auf "+"), meldet es über <see cref="CommandRequested"/>, Rechtsklicks über <see cref="MenuRequested"/>. Läuft auf
    /// dem UI-Thread; Dateisystem und Shell nur über die Hintergrund-Helfer von Pfadleiste, Statuszeile und Symbolspeicher.
    /// </summary>
    public partial class FilePanel : UserControl
    {
        const string ActiveClass = "active";
        const string NewTabCommand = "tab.new";
        const string FavoriteCommand = @"tab.favorite";
        const string GapsCommand = @"search.gaps";
        const string CreateIndexCommand = @"index.create";
        const string RenameCommand = @"file.rename";

        PanelSide? _side;
        PanelTab? _tab;
        string? _shownPath;
        ListSource? _shownList;
        FileColumns? _folderColumns, _listColumns;

        public FilePanel()
        {
            InitializeComponent();
            List.GotFocus += (_, _) => Activated?.Invoke();
            List.ItemActivated += _ => ItemActivated?.Invoke();
            List.MarksChanged += UpdateStatus;
            List.CursorMoved += () => CursorMoved?.Invoke();
            QuickPane.AddHandler(PointerPressedEvent, (_, _) => FocusList(), RoutingStrategies.Tunnel);
            List.DragRequested += (press, items) => DragRequested?.Invoke(press, items);
            // Klick auf den Namen des gewählten Eintrags (wie im Explorer): derselbe Befehl wie F2, mit dessen Prüfungen
            List.RenameRequested += _ => CommandRequested?.Invoke(RenameCommand);
            List.ContextMenuRequested += item => MenuRequested?.Invoke(item is null or { IsParent: true } ? PanelMenu.EmptyArea : PanelMenu.Row, item);
            List.SystemMenuRequested += item => SystemMenuRequested?.Invoke(item is null or { IsParent: true } ? PanelMenu.EmptyArea : PanelMenu.Row, item);
            Header.MenuRequested += () => MenuRequested?.Invoke(PanelMenu.Header, null);
            TabBar.TabMenuRequested += index =>
            {
                OnTabClicked(index);   // der Tab wird aktiv: die Befehle des Menüs wirken auf ihn
                MenuRequested?.Invoke(PanelMenu.Tab, null);
            };
            Header.Pressed += FocusList;
            Header.SortRequested += OnSortRequested;
            TabBar.TabClicked += OnTabClicked;
            TabBar.TabFavoriteRequested += _ => CommandRequested?.Invoke(FavoriteCommand);   // der Tab ist durch den ersten Klick schon aktiv
            TabBar.TabCloseRequested += OnTabCloseRequested;
            TabBar.NewTabRequested += () =>
            {
                FocusList();   // macht das Panel aktiv; der Befehl wirkt auf die aktive Seite
                CommandRequested?.Invoke(NewTabCommand);
            };
            PathLine.NavigateRequested += OnNavigateRequested;
            PathLine.EditEnded += FocusList;
            PathLine.Pressed += FocusList;
            PathLine.NavCommandRequested += id => CommandRequested?.Invoke(id);   // macht das Panel aktiv und führt den Befehl aus
            PathLine.CopyPathRequested += text => CopyTextRequested?.Invoke(text);
            Status.CancelRequested += () => _tab?.CancelLoad();
            SearchHead.CancelRequested += () => _tab?.CancelLoad();   // wie Esc: Gefundenes bleibt
            SearchHead.CreateIndexRequested += () => CommandRequested?.Invoke(CreateIndexCommand);
            SearchFoot.GapsRequested += () =>
            {
                FocusList();   // macht das Panel aktiv; der Befehl wirkt auf seinen Tab
                CommandRequested?.Invoke(GapsCommand);
            };
            FilterClose.Click += (_, _) => ClearFilter();
            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Bubble);
        }

        /// <summary>Das Panel hat den Fokus bekommen (Klick oder Tastatur).</summary>
        public event Action? Activated;

        /// <summary>Doppelklick auf einen Eintrag (der Cursor steht darauf).</summary>
        public event Action? ItemActivated;

        /// <summary>Das Panel möchte einen Befehl auf seiner (dann aktiven) Seite ausführen.</summary>
        public event Action<string>? CommandRequested;

        /// <summary>
        /// Rechtsklick (Mac-Vorlage auch Strg+Klick) auf eine Zeile (mit ihrem Eintrag; der Cursor steht darauf), auf die freie Fläche der Liste
        /// bzw. "..", auf den Spaltenkopf oder auf einen Tab (der dann aktiv ist): das Hauptfenster zeigt das passende Menü.
        /// </summary>
        public event Action<PanelMenu, FileItem?>? MenuRequested;

        /// <summary>Umschalt+Rechtsklick auf eine Zeile (<see cref="PanelMenu.Row"/>) bzw. die freie Fläche: gleich das Windows-Menü.</summary>
        public event Action<PanelMenu, FileItem?>? SystemMenuRequested;

        /// <summary>Strg+Klick wirkt in Liste, Spaltenkopf und Tabs wie ein Rechtsklick (Mac-Vorlage).</summary>
        public bool CtrlClickIsRightClick
        {
            get => List.CtrlClickIsRightClick;
            set
            {
                List.CtrlClickIsRightClick = value;
                Header.CtrlClickIsRightClick = value;
                TabBar.CtrlClickIsRightClick = value;
            }
        }

        /// <summary>Die Tab-Leiste (Ziel des Tab-Menüs).</summary>
        public Control Tabs => TabBar;

        /// <summary>Der Spaltenkopf (Ziel seines Menüs).</summary>
        public Control ColumnHeaderControl => Header;

        /// <summary>Tabs wurden per Maus gewechselt oder geschlossen; das Hauptfenster zeigt neu.</summary>
        public event Action? TabsChanged;

        /// <summary>Rechtsklickmenü der Pfadleiste: dieser Text (Ordnerpfad) soll in die Zwischenablage.</summary>
        public event Action<string>? CopyTextRequested;

        /// <summary>Quelle für "▾" der Pfadleiste: die zuletzt besuchten Ordner, neueste zuerst.</summary>
        public Func<IReadOnlyList<string>>? RecentFolders
        {
            get => PathLine.RecentFolders;
            set => PathLine.RecentFolders = value;
        }

        /// <summary>Einträge der Liste werden gezogen (siehe <see cref="FileListControl.DragRequested"/>).</summary>
        public event Action<PointerPressedEventArgs, IReadOnlyList<FileItem>>? DragRequested;

        /// <summary>Der Cursor der Liste steht auf einem anderen Eintrag (Tasten, Maus, Befehle).</summary>
        public event Action? CursorMoved;

        public bool ListHasFocus => List.IsFocused;

        /// <summary>Die Pfadleiste dieses Panels ist gerade ein Textfeld (Strg+L).</summary>
        public bool IsPathEditing => PathLine.IsEditing;

        /// <summary>Die Schnellansicht dieses Panels (sichtbar nur, solange sie die Liste ersetzt).</summary>
        public QuickView Quick => QuickPane;

        /// <summary>Die Dateiliste (Ziel beim Ablegen, Lage der Zeilen).</summary>
        public FileListControl FileList => List;

        /// <summary>
        /// Rand des Namens der Cursorzeile in Koordinaten von <paramref name="relativeTo"/> (die Zeile wird dafür sichtbar gemacht); null,
        /// wenn die Liste nicht angeordnet ist.
        /// </summary>
        public Rect? CursorNameRect(Visual relativeTo)
        {
            if (List.View is not { } view) return null;
            List.EnsureCursorVisible();
            if (List.NameCellRect(view.Cursor) is not { } cell) return null;
            return List.TranslatePoint(cell.TopLeft, relativeTo) is { } at ? new Rect(at, cell.Size) : null;
        }

        /// <summary>
        /// Verbindet das Panel mit Dateisystem, Einstellungen, den gemeinsamen Spalten (<paramref name="columns"/> für Ordner-Tabs,
        /// <paramref name="listColumns"/> für Listen-Tabs) und dem Symbolspeicher (einmal, vor dem ersten <see cref="Show"/>).
        /// </summary>
        public void Init(IFileSystem fs, AppSettings settings, FileColumns columns, FileColumns listColumns, IconCache? icons)
        {
            _folderColumns = columns;
            _listColumns = listColumns;
            List.Columns = columns;
            Header.Columns = columns;
            List.Icons = icons;
            PathLine.Init(fs);
            TabBar.Fs = fs;
            QuickPane.Init(fs);
            Status.Init(fs);
            ApplySettings(settings);
        }

        /// <summary>Schrift, Zeilenhöhe, Sprache neu anwenden (Einstellungen geändert).</summary>
        public void ApplySettings(AppSettings settings)
        {
            List.Compact = settings.Compact;
            List.MarkStyle = settings.Mark;
            if (settings.FontSize is > 4 and < 100)
            {
                List.FontSize = settings.FontSize;
                Header.FontSize = settings.FontSize;
            }
            if (!string.IsNullOrWhiteSpace(settings.FontFamily))
            {
                List.FontFamily = new FontFamily(settings.FontFamily);
                Header.FontFamily = List.FontFamily;
            }
            else
            {
                List.ClearValue(FileListControl.FontFamilyProperty);
                Header.ClearValue(ColumnHeader.FontFamilyProperty);
            }
            List.InvalidateTexts();
            Header.InvalidateTexts();
            FilterBar.Height = List.RowHeight;   // auch eine gerade sichtbare Filterzeile folgt Schriftgröße und kompakten Zeilen
        }

        /// <summary>Sprache umgeschaltet: was Pfadleiste und Statuszeile selbst gesetzt haben, neu (den Rest zeigt <see cref="Show"/>).</summary>
        public void Retranslate()
        {
            PathLine.Retranslate();
            Status.Retranslate();
            TabBar.Retranslate();
            UpdateFilterLine();
            UpdateEmptyHint();
        }

        /// <summary>Zeigt den aktiven Tab der Seite; <paramref name="isActive"/> hebt das Panel hervor. Billig genug für jede Änderung.</summary>
        public void Show(PanelSide side, bool isActive)
        {
            _side = side;
            PanelTab tab = side.Active;
            bool sameTab = ReferenceEquals(tab, _tab);
            _tab = tab;
            SetActive(isActive);
            TabBar.Show(side, isActive);
            PathLine.SetPath(tab.Path, tab.View.ShowHidden);
            // in einer Liste führen ◀ und ↑ in ihren Ordner zurück, ▶ gibt es dort nicht
            PathLine.SetNavState(tab.IsList || tab.History.CanBack, !tab.IsList && tab.History.CanForward,
                tab.IsList || FsPath.Parent(tab.Path) != null);
            // Listen-Tabs haben eigene Spalten („Ordner“ – nicht in der Ordneransicht eines zip –, „Fundstelle“ – nur, wenn die Liste Fundstellen hat)
            if (_folderColumns != null && _listColumns != null)
            {
                FileColumns columns = tab.IsList ? _listColumns : _folderColumns;
                List.Columns = columns;
                Header.Columns = columns;
            }
            bool hits = tab.List?.HasHits == true;
            List.ShowHits = hits;
            Header.ShowHits = hits;
            // die Ordneransicht eines zip zeigt eine Ebene wie ein Ordner: keine (leere) Spalte „Ordner“
            bool folders = tab.List?.HasFolders != false;
            List.ShowFolders = folders;
            Header.ShowFolders = folders;
            List.Folder = tab.Path;
            List.ShellIcons = tab.List is not ZipSource;   // virtuelle Pfade im zip nie ans System
            if (!ReferenceEquals(List.View, tab.View)) List.View = tab.View;
            else if (sameTab && (_shownPath != tab.Path || !ReferenceEquals(_shownList, tab.List))) List.ResetScroll();   // anderer Ordner bzw. andere Liste: von oben
            else List.Refresh();
            _shownPath = tab.Path;
            _shownList = tab.List;
            Header.SetSort(tab.View.Sort, tab.View.Descending);
            Status.Update(tab);
            SearchHead.Show(tab);
            SearchFoot.Show(tab);
            UpdateFilterLine();
            UpdateEmptyHint();
        }

        /// <summary>Hebt Rahmen, Cursor und aktiven Tab hervor, ohne sonst etwas neu aufzubauen.</summary>
        public void SetActive(bool isActive)
        {
            Frame.Classes.Set(ActiveClass, isActive);
            List.IsActivePanel = isActive;
            if (_side != null) TabBar.Show(_side, isActive);
        }

        /// <summary>Tastaturfokus in die Liste (macht das Panel aktiv).</summary>
        public void FocusList()
        {
            // zeigt das Panel die Schnellansicht, ist es inaktiv: Klick oder Fokuswunsch aktiviert es, und die Schnellansicht endet
            if (QuickPane.IsVisible) Activated?.Invoke();
            List.Focus();
        }

        /// <summary>
        /// Schaltet die Schnellansicht dieses Panels ein oder aus: an ersetzt sie Spaltenkopf und Liste, aus gibt sie die gezeigte Datei
        /// frei und zeigt die Liste unverändert wieder (Pfad, Cursor und Markierung gehören dem Tab).
        /// </summary>
        public void SetQuick(bool on)
        {
            if (QuickPane.IsVisible == on) return;
            QuickPane.IsVisible = on;
            List.IsVisible = !on;
            Header.IsVisible = !on;
            if (!on) QuickPane.Stop();
        }

        /// <summary>Strg+L: Pfadleiste wird zur Texteingabe.</summary>
        public void BeginPathEdit() => PathLine.BeginEdit();

        /// <summary>Befehl "Zuletzt besuchte Ordner": die Liste von "▾" der Pfadleiste.</summary>
        public void ShowRecentFolders() => PathLine.ShowRecentFolders();

        /// <summary>Quelle der geltenden Tasten für Rechtsklickmenü und ◀ ▶ ↑ der Pfadleiste und das × der Tabs.</summary>
        public Func<string, string?>? KeyOf
        {
            get => PathLine.KeyOf;
            set
            {
                PathLine.KeyOf = value;
                TabBar.KeyOf = value;
            }
        }

        /// <summary>Freien Platz neu abfragen (nach einem Auftrag).</summary>
        public void RefreshFreeSpace() => Status.RefreshFreeSpace();

        /// <summary>Warum für einen Ordner kein Index angelegt werden kann (null = geht); für „Index anlegen“ in der Kopfzeile eines Suchergebnisses.</summary>
        public Func<string, string?>? IndexWhyNot
        {
            get => SearchHead.IndexWhyNot;
            set => SearchHead.IndexWhyNot = value;
        }

        /// <summary>Taste für „Neu laden“ in der Anzeige (für den Hinweis „Unvollständig – Strg+R lädt neu“ der Statuszeile).</summary>
        public Func<string?>? RefreshKey
        {
            get => Status.RefreshKey;
            set => Status.RefreshKey = value;
        }

        void UpdateStatus()
        {
            if (_tab == null) return;
            Status.Update(_tab);
            UpdateFilterLine();
            UpdateEmptyHint();
        }

        /// <summary>Hinweis in der leeren Liste (B9) neu bestimmen; auch nach geänderter Tastenbelegung (die Tasten stehen im Text).</summary>
        public void UpdateEmptyHint()
        {
            if (_tab == null) return;
            // beim Lesen oder nach einem Lesefehler ist die Ansicht leer, ohne dass der Ordner leer wäre: kein Hinweis
            bool loading = _tab.State is LoadState.Loading or LoadState.Slow or LoadState.Failed;
            List.EmptyHint = EmptyHint.ForList(_tab.View, loading, KeyOf?.Invoke("file.mkdir"), KeyOf?.Invoke("view.hidden"));
        }

        /// <summary>
        /// Filterzeile über dem Spaltenkopf: nur solange der Tab einen Filter hat (jeder Tab hat seinen eigenen). Links der Filter (gekürzt,
        /// wenn der Platz nicht reicht), rechts „x von y sichtbar“ ungekürzt.
        /// </summary>
        void UpdateFilterLine()
        {
            var parts = _tab == null ? null : FilterLine.Parts(_tab.View, FileColumns.Culture);
            FilterBar.IsVisible = parts != null;
            FilterLabel.Text = parts?.Filter;
            FilterCount.Text = parts?.Count;
            if (parts != null) FilterBar.Height = List.RowHeight;
        }

        /// <summary>× der Filterzeile: Text- und Kriterienfilter aufheben; der Fokus bleibt in der Liste.</summary>
        void ClearFilter()
        {
            if (_tab == null) return;
            _tab.View.ClearFilters();
            List.Refresh();
            UpdateStatus();
            FocusList();
            CursorMoved?.Invoke();
        }

        void OnSortRequested(SortKey key)
        {
            if (_tab == null) return;
            _tab.View.SetSort(key);
            Header.SetSort(_tab.View.Sort, _tab.View.Descending);
            List.Refresh();
            UpdateStatus();
        }

        void OnTabClicked(int index)
        {
            if (_side == null || index < 0 || index >= _side.Tabs.Count) return;
            _side.ActiveIndex = index;
            FocusList();
            TabsChanged?.Invoke();
        }

        void OnTabCloseRequested(int index)
        {
            if (_side == null) return;
            _side.CloseTab(index);
            TabsChanged?.Invoke();
        }

        void OnNavigateRequested(string path)
        {
            if (_tab == null) return;
            FocusList();
            // ein Abschnitt der Pfadleiste im zip (…\Archiv.zip\Ordner): dieser Ordner im Archiv – den Pfad gibt es auf dem Datenträger nicht
            if (_tab.List is ZipSource zip && zip.At(path) is { } inZip)
            {
                _ = _tab.ShowListAsync(inZip);
                return;
            }
            _ = _tab.NavigateAsync(path);
        }

        /// <summary>
        /// Esc in der Liste (der Filter ist dann schon geleert: das Lostippen kam zuerst): wird der Ordner noch gelesen, bricht es das Laden ab
        /// (der alte Inhalt bleibt); sonst, solange Ordnergrößen berechnet werden, die Berechnung (fertige Größen bleiben).
        /// </summary>
        void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || _tab == null || !List.IsFocused) return;
            if (_tab.State is LoadState.Loading or LoadState.Slow) _tab.CancelLoad();
            else if (_tab.Measuring) _tab.CancelMeasure();
            else return;
            e.Handled = true;
        }
    }
}
