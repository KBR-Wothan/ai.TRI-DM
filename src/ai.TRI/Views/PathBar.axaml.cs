using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Aitri.Views
{
    /// <summary>
    /// Pfadleiste eines Panels. Normal: ein Knopf je Pfadteil (Klick wechselt dorthin) und daneben "▾" mit den Ordnern auf derselben
    /// Ebene (bei der Wurzel: die Laufwerke). Mit <see cref="BeginEdit"/> (Strg+L) wird sie ein Textfeld mit Vervollständigung:
    /// ↑/↓ wählen einen Vorschlag, Tab übernimmt ihn, Enter wechselt (zum gewählten Vorschlag oder zum getippten Pfad), Esc schließt
    /// erst die Vorschläge und dann die Eingabe.
    /// <para>
    /// Geschwisterordner, Laufwerke und Vorschläge werden nie auf dem UI-Thread gelesen (Task.Run, abbrechbar; ein hängendes Laufwerk
    /// hält nur sein Menü auf). Bis die Ordner da sind, zeigt das Menü "…"; Vorschläge erst, wenn das Tippen 150 ms ruht.
    /// </para>
    /// </summary>
    public partial class PathBar : UserControl
    {
        const int MaxSiblings = 300, MaxCompletions = 50;
        static readonly TimeSpan CompletionDelay = TimeSpan.FromMilliseconds(150);
        static readonly NaturalComparer Natural = new();
        const string SelectedClass = "selected";

        readonly List<Button> _segments = new(), _drops = new();
        readonly List<string> _completions = new();
        IFileSystem? _fs;
        string _path = "";
        bool _showHidden;
        ObservableCollection<object>? _siblings;   // Einträge des zuletzt geöffneten Geschwister-Menüs
        CancellationTokenSource? _completionCts;
        int _completionGen;
        string _completionDir = "";
        int _completionIndex = -1;
        string? _quietText;   // vom Programm gesetzter Text: dessen (verzögert gemeldete) Änderung löst keine Vorschläge aus
        MenuItem _copyItem = null!, _editItem = null!;   // Rechtsklickmenü
        ObservableCollection<object>? _recent;           // Einträge der zuletzt geöffneten Liste „zuletzt besuchte Ordner“
        Button[] _navButtons = [];                        // ◀ ▶ ↑
        Button? _hoveredNav;                              // der davon unter dem Mauszeiger bei der letzten Bewegung (null: keiner)

        public PathBar()
        {
            InitializeComponent();
            CompletionPopup.PlacementTarget = Edit;
            Edit.AddHandler(KeyDownEvent, OnEditKeyDown, RoutingStrategies.Tunnel);
            // freie Fläche rechts neben den Pfadteilen: wie im Explorer wird die Leiste zum Eingabefeld (Pfad markiert)
            Segments.PointerPressed += OnFreeAreaPressed;
            RecentButton.Click += (_, _) =>
            {
                Pressed?.Invoke();
                ShowRecent();
            };
            InitNavButtons();
            ToolTip.SetTip(RecentButton, RecentTip);
            InitContextMenu();
            Edit.TextChanged += (_, _) =>
            {
                // TextChanged kommt verzögert: den vom Programm gesetzten Text einmal überspringen, jede Eingabe danach zählt
                if (_quietText != null && Edit.Text == _quietText)
                {
                    _quietText = null;
                    return;
                }
                _quietText = null;
                if (IsEditing) StartCompletion();
            };
            // Fokus woanders hin (Klick in eine Liste, Tab): Eingabe beenden, ohne zu wechseln – und den Fokus dort lassen
            Edit.LostFocus += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (IsEditing && !Edit.IsFocused) EndEdit(returnFocus: false);
            }, DispatcherPriority.Input);
        }

        /// <summary>Wechsel in einen Ordner (Segment, Geschwister-Menü, Eingabe).</summary>
        public event Action<string>? NavigateRequested;

        /// <summary>Die Eingabe ist mit Enter oder Esc beendet; das Panel gibt seiner Liste den Fokus zurück.</summary>
        public event Action? EditEnded;

        /// <summary>Ein Segment oder "▾" wurde angeklickt (das Panel wird aktiv).</summary>
        public event Action? Pressed;

        /// <summary>◀ ▶ ↑ angeklickt: die Befehls-Id (nav.back, nav.forward, nav.parent); das Hauptfenster führt sie auf diesem Panel aus.</summary>
        public event Action<string>? NavCommandRequested;

        /// <summary>Rechtsklickmenü „Pfad kopieren“: der Ordnerpfad soll in die Zwischenablage (das Hauptfenster legt ihn ab und meldet es).</summary>
        public event Action<string>? CopyPathRequested;

        /// <summary>
        /// Liefert die zuletzt besuchten Ordner, neueste zuerst, für "▾" ganz rechts (bereits begrenzt; nur Speicher, kein Dateizugriff).
        /// Ohne Quelle bleibt die Liste leer.
        /// </summary>
        public Func<IReadOnlyList<string>>? RecentFolders { get; set; }

        public bool IsEditing => Edit.IsVisible;

        // für Tests
        internal IReadOnlyList<Button> SegmentButtons => _segments;
        internal IReadOnlyList<Button> DropButtons => _drops;
        internal IReadOnlyList<MenuItem> SiblingItems => _siblings?.OfType<MenuItem>().ToList() ?? new List<MenuItem>();
        internal IReadOnlyList<string> Completions => _completions;
        internal int CompletionIndex => _completionIndex;
        internal IReadOnlyList<MenuItem> RecentItems => _recent?.OfType<MenuItem>().ToList() ?? new List<MenuItem>();
        internal IReadOnlyList<MenuItem> ContextItems => new[] { _copyItem, _editItem };

        public void Init(IFileSystem fs) => _fs = fs;

        /// <summary>Zeigt den Pfad (baut die Segmente nur bei einem anderen Pfad neu). Während der Eingabe bleibt das Textfeld unberührt.</summary>
        public void SetPath(string path, bool showHidden)
        {
            _showHidden = showHidden;
            if (path == _path) return;
            _path = path;
            BuildSegments();
        }

        /// <summary>Sprache umgeschaltet: Hinweise der Segmente neu.</summary>
        public void Retranslate()
        {
            foreach (Button drop in _drops) ToolTip.SetTip(drop, DropTip);
            ToolTip.SetTip(RecentButton, RecentTip);
            RefreshContextMenu();
            RefreshNavButtons();
        }

        static string DropTip => L.T("Ordner auf dieser Ebene");

        static string RecentTip => L.T("Zuletzt besuchte Ordner");

        // ---- ◀ ▶ ↑ vor der Pfadleiste ----

        const string BackCommand = "nav.back", ForwardCommand = "nav.forward", ParentCommand = "nav.parent";

        (Button Button, string Command, string Name)[] NavButtons => new[]
        {
            (NavBack, BackCommand, L.T("Zurück")),
            (NavForward, ForwardCommand, L.T("Vor")),
            (NavUp, ParentCommand, L.T("Übergeordneter Ordner")),
        };

        void InitNavButtons()
        {
            _navButtons = [NavBack, NavForward, NavUp];
            foreach ((Button button, string command, _) in NavButtons)
            {
                string id = command;
                ToolTip.SetShowOnDisabled(button, true);
                button.Click += (_, _) =>
                {
                    Pressed?.Invoke();
                    NavCommandRequested?.Invoke(id);
                };
            }
            // die Taste kann umbelegt worden sein: der Hinweis folgt ihr, sobald die Maus auf einen der Knöpfe fährt – neu gesetzt nur, wenn
            // ein anderer Knopf überfahren wird, nicht bei jeder Bewegung (nach Lage, damit auch abgeblendete Knöpfe zählen)
            AddHandler(PointerMovedEvent, (_, e) =>
            {
                Button? over = Array.Find(_navButtons, b => new Rect(b.Bounds.Size).Contains(e.GetPosition(b)));
                if (ReferenceEquals(over, _hoveredNav)) return;
                _hoveredNav = over;
                if (over == null) return;
                NavHoverRefreshCount++;
                RefreshNavButtons();
            }, RoutingStrategies.Bubble, handledEventsToo: true);
            PointerExited += (_, _) => _hoveredNav = null;
            RefreshNavButtons();
        }

        /// <summary>Verfügbarkeit von ◀ ▶ ↑ (vom Panel nach jedem Ordner- und Tab-Wechsel gesetzt; billig, nur Speicher).</summary>
        public void SetNavState(bool canBack, bool canForward, bool canUp)
        {
            NavBack.IsEnabled = canBack;
            NavForward.IsEnabled = canForward;
            NavUp.IsEnabled = canUp;
            RefreshNavButtons();
        }

        /// <summary>
        /// Wie oft die Hinweise von ◀ ▶ ↑ durch das Überfahren eines anderen Knopfes neu gesetzt wurden (für Tests). Nicht mitgezählt werden die
        /// Auffrischungen durch <see cref="SetNavState"/>: sie kommen mit jedem Neuzeichnen der Panels, zu einem vom Dispatcher bestimmten
        /// Zeitpunkt, und machten die Zählung für einen Test, der nur das Überfahren prüft, vom Zeitverhalten abhängig.
        /// </summary>
        internal int NavHoverRefreshCount { get; private set; }

        /// <summary>Hinweis (Befehlsname und geltende Taste) und Name für die Sprachausgabe der drei Knöpfe.</summary>
        void RefreshNavButtons()
        {
            foreach ((Button button, string command, string name) in NavButtons)
            {
                string tip = WithKeyText(name, KeyOf?.Invoke(command));
                if (!Equals(ToolTip.GetTip(button), tip)) ToolTip.SetTip(button, tip);
                Avalonia.Automation.AutomationProperties.SetName(button, name);
            }
        }

        /// <summary>"Zurück (Alt+←)"; ohne Taste nur der Name.</summary>
        static string WithKeyText(string name, string? key) => string.IsNullOrEmpty(key) ? name : name + @" (" + key + @")";

        // ---- Maus: freie Fläche, Rechtsklick, zuletzt besuchte Ordner ----

        /// <summary>Taste (Anzeigetext) für einen Befehl der Belegung; null, wenn keine gilt. Ohne Quelle zeigt das Menü keine Tasten.</summary>
        public Func<string, string?>? KeyOf { get; set; }

        /// <summary>
        /// Texte der Menüpunkte neu: "Ordnerpfad kopieren" (der Ordner, nicht die Auswahl wie beim Befehl "Pfad kopieren"; kein eigener
        /// Befehl, also keine Taste) und "Pfad bearbeiten" mit der geltenden Taste von nav.editPath (ohne Taste ohne Tastentext).
        /// </summary>
        void RefreshContextMenu()
        {
            _copyItem.Header = L.T("Ordnerpfad kopieren");
            _editItem.Header = WithKey(L.T("Pfad bearbeiten"), KeyOf?.Invoke(EditPathCommand));
        }

        const string EditPathCommand = "nav.editPath";

        /// <summary>Name, rechts daneben die Taste (gedämpft); ohne Taste nur der Name.</summary>
        static object WithKey(string name, string? key)
        {
            if (string.IsNullOrEmpty(key)) return name;
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            grid.Children.Add(new TextBlock { Text = name });
            var k = new TextBlock { Text = key, Margin = new Thickness(24, 0, 0, 0), Opacity = 0.6, Tag = "key" };
            Grid.SetColumn(k, 1);
            grid.Children.Add(k);
            return grid;
        }

        /// <summary>Für Tests: Name und Taste eines Menüpunkts (Taste null, wenn keine gezeigt wird).</summary>
        internal static (string Name, string? Key) HeaderOf(MenuItem item)
            => item.Header is Grid g
                ? (((TextBlock)g.Children[0]).Text ?? "", ((TextBlock)g.Children[1]).Text)
                : (item.Header as string ?? "", null);


        void InitContextMenu()
        {
            _copyItem = new MenuItem();
            _copyItem.Click += (_, _) => CopyPathRequested?.Invoke(_path);
            _editItem = new MenuItem();
            // erst nach dem Schließen des Menüs: dessen Fokus-Rückgabe nähme dem Feld sonst gleich den Fokus
            _editItem.Click += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                Pressed?.Invoke();
                BeginEdit();
            }, DispatcherPriority.Input);
            ContextMenu = new ContextMenu { ItemsSource = new object[] { _copyItem, _editItem } };
            ContextMenu.Opening += (_, _) => RefreshContextMenu();   // Tasten und Sprache gelten beim Öffnen
            ContextRequested += (_, _) => RefreshContextMenu();
            RefreshContextMenu();
        }

        /// <summary>Linksklick auf die freie Fläche (nicht auf einen Pfadteil oder sein "▾"): Eingabefeld mit markiertem Pfad.</summary>
        void OnFreeAreaPressed(object? sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || IsEditing) return;
            for (Visual? v = e.Source as Visual; v != null && !ReferenceEquals(v, Segments); v = v.GetVisualParent())
                if (v is Button) return;
            e.Handled = true;
            Pressed?.Invoke();
            // nach dem Klick: sonst nähme dessen eigene Fokusbehandlung dem Feld den Fokus gleich wieder
            Dispatcher.UIThread.Post(BeginEdit, DispatcherPriority.Input);
        }

        /// <summary>Befehl "Zuletzt besuchte Ordner": öffnet die Liste von "▾" (eine laufende Eingabe endet dabei).</summary>
        public void ShowRecentFolders()
        {
            EndEdit(returnFocus: false);
            ShowRecent();
        }

        /// <summary>
        /// Liste der zuletzt besuchten Ordner (aus <see cref="RecentFolders"/>, im Speicher); die Wahl öffnet den Ordner in diesem Panel.
        /// Tastatur: Pfeile und Enter, Esc schließt; danach hat die Liste des Panels wieder den Fokus.
        /// </summary>
        void ShowRecent()
        {
            IReadOnlyList<string> folders = RecentFolders?.Invoke() ?? Array.Empty<string>();
            var items = new ObservableCollection<object>();
            string? chosen = null;
            var flyout = new MenuFlyout { ItemsSource = items, Placement = PlacementMode.BottomEdgeAlignedRight };
            foreach (string folder in folders)
            {
                string path = folder;
                var mi = new MenuItem { Header = path, Tag = path };
                mi.Click += (_, _) =>
                {
                    chosen = path;
                    flyout.Hide();
                };
                items.Add(mi);
            }
            if (folders.Count == 0) items.Add(new MenuItem { Header = L.T("(kein Verlauf)"), IsEnabled = false });
            _recent = items;
            flyout.Closed += (_, _) =>
            {
                if (chosen != null) NavigateRequested?.Invoke(chosen);
                else EditEnded?.Invoke();
            };
            flyout.ShowAt(RecentButton);
        }

        // ---- Segmente ----

        void BuildSegments()
        {
            SegmentHost.Children.Clear();
            _segments.Clear();
            _drops.Clear();
            string[] parts = FsPath.Segments(_path);
            string acc = "";
            for (int i = 0; i < parts.Length; i++)
            {
                acc = i == 0 ? parts[0] : FsPath.Combine(acc, parts[i]);
                string target = acc;
                var seg = new Button { Content = parts[i], Focusable = false, Tag = target };
                seg.Classes.Add("segment");
                seg.Click += (_, _) =>
                {
                    Pressed?.Invoke();
                    NavigateRequested?.Invoke(target);
                };
                var drop = new Button { Content = "▾", Focusable = false, Tag = target };
                drop.Classes.Add("drop");
                ToolTip.SetTip(drop, DropTip);
                drop.Click += (_, _) =>
                {
                    Pressed?.Invoke();
                    ShowSiblings(drop, target);
                };
                SegmentHost.Children.Add(seg);
                SegmentHost.Children.Add(drop);
                _segments.Add(seg);
                _drops.Add(drop);
                // erstes Segment einer Laufwerkswurzel: Hinweis mit der Bezeichnung des Laufwerks („C:\  Windows“), im Hintergrund geholt
                if (i == 0 && _fs is { } fs && DriveLabels.IsRoot(target)) _ = AddDriveLabelAsync(seg, fs, target);
            }
        }

        async Task AddDriveLabelAsync(Button seg, IFileSystem fs, string root)
        {
            string? label = await DriveLabels.LabelAsync(fs, root);
            // inzwischen neu aufgebaut: das Segment gehört nicht mehr zur Leiste
            if (label == null || !_segments.Contains(seg)) return;
            ToolTip.SetTip(seg, DriveLabels.Tip(root, label));
        }

        /// <summary>Menü mit den Ordnern neben <paramref name="segPath"/> (bei einer Wurzel: Laufwerke); erst "…", dann die Liste.</summary>
        void ShowSiblings(Control anchor, string segPath)
        {
            if (_fs == null) return;
            var items = new ObservableCollection<object> { new MenuItem { Header = "…", IsEnabled = false } };
            _siblings = items;
            var flyout = new MenuFlyout { ItemsSource = items, Placement = PlacementMode.BottomEdgeAlignedLeft };
            var cts = new CancellationTokenSource();
            flyout.Closed += (_, _) => cts.Cancel();
            flyout.ShowAt(anchor);
            _ = LoadSiblingsAsync(flyout, items, _fs, FsPath.Parent(segPath), segPath, _showHidden, cts.Token);
        }

        async Task LoadSiblingsAsync(MenuFlyout flyout, ObservableCollection<object> items, IFileSystem fs, string? parent, string self,
            bool hidden, CancellationToken ct)
        {
            List<(string Title, string Path)> found;
            int more = 0;
            string? error = null;
            try
            {
                (found, more) = await Task.Run(() => parent == null ? Drives(fs) : Folders(fs, parent, hidden, ct), ct);
            }
            catch (OperationCanceledException) { return; }   // Menü schon zu
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: das Menü zeigt den Grund statt der Ordner
                Trace.TraceWarning("PathBar: " + (parent ?? self) + ": " + ex.GetType().Name + ": " + ex.Message);
                found = [];
                error = ex.Message;
            }
            if (ct.IsCancellationRequested) return;
            items.Clear();
            foreach ((string title, string path) in found)
            {
                var mi = new MenuItem { Header = title, Tag = path };
                if (fs.NameComparer.Equals(path, self)) mi.FontWeight = FontWeight.Bold;
                mi.Click += (_, _) =>
                {
                    flyout.Hide();
                    NavigateRequested?.Invoke(path);
                };
                items.Add(mi);
            }
            if (more > 0) items.Add(new MenuItem { Header = L.F("… und {0} weitere", more), IsEnabled = false });
            if (error != null) items.Add(new MenuItem { Header = error, IsEnabled = false });
            else if (found.Count == 0) items.Add(new MenuItem { Header = L.T("(keine Ordner)"), IsEnabled = false });
        }

        /// <summary>Hintergrund: Unterordner, natürlich sortiert, höchstens <see cref="MaxSiblings"/> (dazu die Zahl der übrigen).</summary>
        static (List<(string, string)>, int) Folders(IFileSystem fs, string dir, bool hidden, CancellationToken ct)
        {
            List<string> names = SubFolders(fs, dir, hidden, "", ct);
            int more = Math.Max(0, names.Count - MaxSiblings);
            return (names.Take(MaxSiblings).Select(n => (n, FsPath.Combine(dir, n))).ToList(), more);
        }

        /// <summary>Hintergrund: Laufwerke (kann bei getrennten Netzlaufwerken dauern).</summary>
        static (List<(string, string)>, int) Drives(IFileSystem fs)
            => (fs.Drives().Select(d => (d.Label.Length > 0 ? d.Root + "  " + d.Label : d.Root, d.Root)).ToList(), 0);

        /// <summary>
        /// Hintergrund: Namen der Unterordner, die mit <paramref name="prefix"/> beginnen (ohne Groß-/Kleinschreibung). Auch für den
        /// Kopierdialog; nie auf dem UI-Thread aufrufen.
        /// </summary>
        internal static List<string> SubFolders(IFileSystem fs, string dir, bool hidden, string prefix, CancellationToken ct)
        {
            var names = new List<string>();
            foreach (FileEntry e in fs.Enumerate(dir, ct))
            {
                ct.ThrowIfCancellationRequested();
                if (!e.IsDir || (!hidden && (e.IsHidden || e.IsSystem))) continue;
                if (e.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) names.Add(e.Name);
            }
            names.Sort(Natural);
            return names;
        }

        // ---- Eingabe ----

        /// <summary>Strg+L: Textfeld mit dem ganzen Pfad (markiert) statt der Segmente.</summary>
        public void BeginEdit()
        {
            if (!IsEditing)
            {
                SetText(_path);
                Segments.IsVisible = false;
                Edit.IsVisible = true;
            }
            Edit.Focus(NavigationMethod.Tab);
            Edit.SelectAll();
        }

        /// <summary>Segmente statt Textfeld; <paramref name="returnFocus"/> (Enter, Esc): die Liste des Panels bekommt den Fokus zurück.</summary>
        void EndEdit(bool returnFocus)
        {
            if (!IsEditing) return;
            CloseCompletion();
            Edit.IsVisible = false;
            Segments.IsVisible = true;
            if (returnFocus) EditEnded?.Invoke();
        }

        /// <summary>Setzt den Text, ohne Vorschläge auszulösen.</summary>
        void SetText(string text)
        {
            _quietText = text;
            Edit.Text = text;
            Edit.CaretIndex = text.Length;
        }

        void OnEditKeyDown(object? sender, KeyEventArgs e)
        {
            bool open = _completions.Count > 0;
            switch (e.Key)
            {
                case Key.F4 when e.KeyModifiers == KeyModifiers.None:
                case Key.Down when e.KeyModifiers == KeyModifiers.Alt:
                    // wie in der Adresszeile des Explorers: die Liste der zuletzt besuchten Ordner
                    EndEdit(returnFocus: false);
                    ShowRecent();
                    break;
                case Key.Enter:
                    string text = open && _completionIndex >= 0 ? FsPath.Combine(_completionDir, _completions[_completionIndex]) : Edit.Text ?? "";
                    Commit(text);
                    break;
                case Key.Escape:
                    if (open) CloseCompletion();
                    else EndEdit(returnFocus: true);
                    break;
                case Key.Down when open:
                    Select(Math.Min(_completionIndex + 1, _completions.Count - 1));
                    break;
                case Key.Up when open:
                    Select(Math.Max(_completionIndex - 1, 0));
                    break;
                case Key.Tab when open && e.KeyModifiers == KeyModifiers.None:
                    Accept(Math.Max(_completionIndex, 0));
                    break;
                default:
                    return;
            }
            e.Handled = true;
        }

        /// <summary>Übernimmt einen Vorschlag ins Feld, mit Trennzeichen am Ende (zum Weitertippen).</summary>
        void Accept(int i)
        {
            string path = FsPath.Combine(_completionDir, _completions[i]);
            CloseCompletion();
            Edit.Text = path + Path.DirectorySeparatorChar;   // löst die Vorschläge für den Ordner aus
            Edit.CaretIndex = Edit.Text.Length;
        }

        void Commit(string text)
        {
            string? target = Resolve(text, _path);
            EndEdit(returnFocus: true);
            if (target != null) NavigateRequested?.Invoke(target);
        }

        /// <summary>Getippter Pfad, wie <see cref="Resolve"/> ihn liest: Anführungszeichen und Leerraum weg, Umgebungsvariablen ersetzt, "D:x" = "D:\x".</summary>
        static string Clean(string text) => FsPath.AnchorDrive(Environment.ExpandEnvironmentVariables(text.Trim().Trim('"').Trim()));

        /// <summary>
        /// Ist der getippte Pfad vollständig (Laufwerk mit Trennzeichen oder UNC, gelesen wie in <see cref="Resolve"/>)? Dann braucht er keinen
        /// aktuellen Ordner; "Daten", "..\Daten" und "\Daten" brauchen einen.
        /// </summary>
        internal static bool IsAbsolute(string text) => FsPath.IsFullyQualified(Clean(text));

        /// <summary>
        /// Getippter Pfad → vollständiger Ordner: Anführungszeichen und Leerraum weg, Umgebungsvariablen (%USERPROFILE%) ersetzt,
        /// relativ zum aktuellen Ordner, "." und ".." aufgelöst. "D:backup" heißt "D:\backup", "D:" heißt "D:\" (<see cref="FsPath.AnchorDrive"/>),
        /// "\Daten" liegt auf dem Laufwerk des aktuellen Ordners. Null bei leerer Eingabe. Auch für das Ziel im Kopierdialog.
        /// </summary>
        internal static string? Resolve(string text, string current)
        {
            string t = Clean(text);
            if (t.Length == 0) return null;
            string typedRoot = FsPath.Root(t);
            if (typedRoot.Length == 0) t = FsPath.Combine(current, t);
            else if (!FsPath.IsFullyQualified(t)) t = FsPath.Combine(FsPath.Root(current), t.Substring(typedRoot.Length));   // "\Daten"
            string root = FsPath.Root(t);
            var parts = new List<string>();
            string[] segs = FsPath.Segments(t);
            for (int i = root.Length > 0 ? 1 : 0; i < segs.Length; i++)
            {
                if (segs[i] == ".") continue;
                if (segs[i] == "..")
                {
                    if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                    continue;
                }
                parts.Add(segs[i]);
            }
            string result = root;
            foreach (string p in parts) result = FsPath.Combine(result, p);
            return FsPath.Normalize(result);
        }

        // ---- Vorschläge ----

        /// <summary>
        /// Getippter Pfad → Ordner, in dem gesucht wird, und Anfang des gesuchten Namens ("C:\Da" → "C:\", "Da"; "C:\Daten\" → "C:\Daten", "").
        /// False ohne vollständigen Pfad (dann keine Vorschläge); "D:Da" sucht wie <see cref="Resolve"/> in "D:\". Reine Textarbeit; auch
        /// für den Kopierdialog.
        /// </summary>
        internal static bool CompletionQuery(string input, out string dir, out string prefix)
        {
            string text = FsPath.AnchorDrive(Environment.ExpandEnvironmentVariables(input.Trim().Trim('"')));
            string root = FsPath.Root(text);
            dir = prefix = "";
            if (root.Length == 0 || !FsPath.IsFullyQualified(text)) return false;
            char last = text[^1];
            if (text.Length <= root.Length || last == Path.DirectorySeparatorChar || last == Path.AltDirectorySeparatorChar)
                dir = FsPath.Normalize(text);
            else
            {
                dir = FsPath.Parent(text) ?? root;
                prefix = FsPath.Name(text);
            }
            return true;
        }

        /// <summary>Nach jedem Tastendruck: bricht die vorige Suche ab und sucht neu, sobald das Tippen <see cref="CompletionDelay"/> ruht.</summary>
        void StartCompletion()
        {
            if (!IsEditing || _fs == null) return;
            if (!CompletionQuery(Edit.Text ?? "", out string dir, out string prefix))
            {
                CloseCompletion();
                return;
            }
            _completionCts?.Cancel();
            var cts = _completionCts = new CancellationTokenSource();
            int gen = ++_completionGen;
            _ = CompleteAsync(gen, _fs, dir, prefix, _showHidden, cts.Token);
        }

        async Task CompleteAsync(int gen, IFileSystem fs, string dir, string prefix, bool hidden, CancellationToken ct)
        {
            List<string> names;
            try
            {
                await Task.Delay(CompletionDelay, ct);
                names = await Task.Run(() => SubFolders(fs, dir, hidden, prefix, ct), ct);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: ein nicht lesbarer Ordner hat einfach keine Vorschläge
                Trace.TraceWarning("PathBar: Vorschläge für " + dir + ": " + ex.GetType().Name + ": " + ex.Message);
                names = [];
            }
            if (gen != _completionGen || !IsEditing || !Edit.IsFocused) return;   // Fokus schon woanders: nichts mehr öffnen
            if (names.Count > MaxCompletions) names.RemoveRange(MaxCompletions, names.Count - MaxCompletions);
            ShowCompletions(dir, names);
        }

        void ShowCompletions(string dir, List<string> names)
        {
            _completionDir = dir;
            _completions.Clear();
            _completions.AddRange(names);
            _completionIndex = -1;
            CompletionHost.Children.Clear();
            for (int i = 0; i < names.Count; i++)
            {
                int index = i;
                var row = new Border { Child = new TextBlock { Text = names[i], VerticalAlignment = VerticalAlignment.Center } };
                row.Classes.Add("completion");
                // nicht fokussierbar: ein Klick nimmt dem Textfeld den Fokus nicht
                row.PointerPressed += (_, e) =>
                {
                    e.Handled = true;
                    Commit(FsPath.Combine(_completionDir, _completions[index]));
                };
                CompletionHost.Children.Add(row);
            }
            CompletionPopup.IsOpen = names.Count > 0;
        }

        void Select(int i)
        {
            if (_completionIndex >= 0 && _completionIndex < CompletionHost.Children.Count)
                CompletionHost.Children[_completionIndex].Classes.Remove(SelectedClass);
            _completionIndex = i;
            if (i < 0 || i >= CompletionHost.Children.Count) return;
            Control row = CompletionHost.Children[i];
            row.Classes.Add(SelectedClass);
            row.BringIntoView();
        }

        void CloseCompletion()
        {
            _completionGen++;
            _completionCts?.Cancel();
            _completionCts = null;
            _completions.Clear();
            _completionIndex = -1;
            CompletionHost.Children.Clear();
            CompletionPopup.IsOpen = false;
        }
    }
}
