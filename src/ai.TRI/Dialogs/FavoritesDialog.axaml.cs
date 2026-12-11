using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Favoriten bearbeiten (Strg+D): Liste mit Name, Pfad und Taste (1–9 = Alt+1 … Alt+9, je Taste höchstens ein Favorit).
    /// „Aktuellen Ordner hinzufügen“ (Alt+A), Entfernen (Alt+E oder Entf in der Liste), Reihenfolge mit Alt+↑/↓; eine Ziffer in der Liste
    /// vergibt die Taste (0 nimmt sie weg). Name, Pfad und Taste des gewählten Eintrags darunter. Enter = OK, Esc = Abbrechen.
    /// Ohne Einträge steht ein Hinweis in der Liste. Überlagerung im Hauptfenster; <see cref="Overlay.Result"/> ist die neue Liste
    /// (Einträge ohne Pfad entfallen) oder null.
    /// </summary>
    public partial class FavoritesDialog : Overlay
    {
        readonly List<Favorite> _items = new();
        readonly List<TextBlock[]> _cells = new();
        string _current = "";
        StringComparer _cmp = StringComparer.OrdinalIgnoreCase;
        Func<int, string> _keyLabel = n => n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        bool _updating;   // Felder werden vom Programm gefüllt: deren Änderung nicht zurückschreiben

        public FavoritesDialog()
        {
            InitializeComponent();
            NameLabel.Target = NameBox;
            PathLabel.Target = PathBox;
            KeyLabel.Target = KeyBox;
            List.IsTextSearchEnabled = false;
            ToolTip.SetTip(UpButton, new KeyChord(Mods.Alt, "Up").Display(KeyDisplay.Mac));
            ToolTip.SetTip(DownButton, new KeyChord(Mods.Alt, "Down").Display(KeyDisplay.Mac));

            AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
            List.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
            List.SelectionChanged += (_, _) => ShowSelected();
            AddButton.Click += (_, _) => AddCurrent();
            RemoveButton.Click += (_, _) => RemoveSelected();
            UpButton.Click += (_, _) => MoveSelected(-1);
            DownButton.Click += (_, _) => MoveSelected(1);
            OkButton.Click += (_, _) => Close(Collect());
            CancelButton.Click += (_, _) => Cancel();
            NameBox.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty) Edit(f => f with { Name = NameBox.Text ?? "" });
            };
            PathBox.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty) Edit(f => f with { Path = PathBox.Text ?? "" });
            };
            KeyBox.SelectionChanged += (_, _) =>
            {
                if (!_updating && KeyBox.SelectedIndex >= 0) AssignKey(KeyBox.SelectedIndex == 0 ? null : KeyBox.SelectedIndex);
            };
        }

        /// <param name="items">Die bisherigen Favoriten (werden nicht verändert).</param>
        /// <param name="currentFolder">Ordner des aktiven Panels (für „Aktuellen Ordner hinzufügen“).</param>
        /// <param name="comparer">Pfadvergleich der Plattform.</param>
        /// <param name="keyLabel">Anzeige der Taste 1–9, z. B. "Alt+3".</param>
        public FavoritesDialog(IEnumerable<Favorite> items, string currentFolder, StringComparer comparer, Func<int, string> keyLabel) : this()
        {
            _current = currentFolder;
            _cmp = comparer;
            _keyLabel = keyLabel;
            KeyBox.ItemsSource = new[] { "–" }.Concat(Enumerable.Range(1, 9).Select(keyLabel)).ToList();
            foreach (Favorite f in items) AddRow(f);
            _initial = _items.ToArray();
            if (_items.Count > 0) List.SelectedIndex = 0;
            ShowSelected();
        }

        /// <summary>Die Favoriten beim Öffnen: Vergleichsstand für ungespeicherte Änderungen (Ändern und Zurückändern zählt nicht).</summary>
        Favorite[] _initial = Array.Empty<Favorite>();

        /// <summary>Die Liste weicht vom Stand beim Öffnen ab.</summary>
        protected override bool HasUnsavedChanges => !_items.SequenceEqual(_initial);

        /// <summary>Die Einträge, wie sie gerade im Dialog stehen (für Tests).</summary>
        internal IReadOnlyList<Favorite> Entries => _items.ToList();

        /// <summary>Mit Einträgen: Fokus auf die Liste, sonst auf „Aktuellen Ordner hinzufügen“.</summary>
        public override void FocusInitial()
        {
            if (_items.Count > 0) FocusList();
            else AddButton.Focus(NavigationMethod.Tab);
        }

        // ---- Bearbeiten ----

        void AddCurrent()
        {
            if (string.IsNullOrWhiteSpace(_current)) return;
            string path = FsPath.Normalize(_current);
            int i = _items.FindIndex(f => _cmp.Equals(FsPath.Normalize(f.Path), path));
            if (i < 0)
            {
                string name = FsPath.Name(path);
                AddRow(new Favorite(name.Length > 0 ? name : path, path, null));
                i = _items.Count - 1;
            }
            List.SelectedIndex = i;
            FocusList();
        }

        void RemoveSelected()
        {
            int i = List.SelectedIndex;
            if (i < 0) return;
            _items.RemoveAt(i);
            _cells.RemoveAt(_cells.Count - 1);
            List.Items.RemoveAt(List.Items.Count - 1);
            for (int k = i; k < _items.Count; k++) ShowRow(k);
            List.SelectedIndex = Math.Min(i, _items.Count - 1);
            ShowSelected();
            if (_items.Count > 0) FocusList();
            else AddButton.Focus(NavigationMethod.Tab);
        }

        void MoveSelected(int delta)
        {
            int i = List.SelectedIndex, j = i + delta;
            if (i < 0 || j < 0 || j >= _items.Count) return;
            (_items[i], _items[j]) = (_items[j], _items[i]);
            ShowRow(i);
            ShowRow(j);
            List.SelectedIndex = j;
            FocusList();
        }

        /// <summary>Taste 1–9 für den gewählten Eintrag (null: keine); ein anderer Favorit mit derselben Taste verliert sie.</summary>
        void AssignKey(int? key)
        {
            int i = List.SelectedIndex;
            if (i < 0) return;
            for (int k = 0; k < _items.Count; k++)
                if (k != i && key != null && _items[k].Key == key)
                {
                    _items[k] = _items[k] with { Key = null };
                    ShowRow(k);
                }
            _items[i] = _items[i] with { Key = key };
            ShowRow(i);
            ShowSelected();
        }

        void Edit(Func<Favorite, Favorite> change)
        {
            int i = List.SelectedIndex;
            if (_updating || i < 0) return;
            _items[i] = change(_items[i]);
            ShowRow(i);
        }

        /// <summary>OK: Einträge ohne Pfad entfallen, ein leerer Name wird zum Ordnernamen; "D:Daten" wird zu "D:\Daten" (wie in der Pfadleiste).</summary>
        List<Favorite> Collect()
            => _items.Where(f => !string.IsNullOrWhiteSpace(f.Path))
                .Select(f =>
                {
                    string path = FsPath.AnchorDrive(f.Path.Trim()), name = f.Name.Trim();
                    return f with { Path = path, Name = name.Length > 0 ? name : FsPath.Name(path) };
                })
                .ToList();

        // ---- Anzeige ----

        void AddRow(Favorite f)
        {
            _items.Add(f);
            EmptyHint.IsVisible = false;
            var cells = new[] { new TextBlock(), new TextBlock(), new TextBlock() };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("180,*,80") };
            for (int c = 0; c < cells.Length; c++)
            {
                cells[c].TextTrimming = TextTrimming.CharacterEllipsis;
                cells[c].VerticalAlignment = VerticalAlignment.Center;
                cells[c].Margin = new Thickness(0, 0, 12, 0);
                Grid.SetColumn(cells[c], c);
                grid.Children.Add(cells[c]);
            }
            _cells.Add(cells);
            List.Items.Add(new ListBoxItem { Content = grid });
            ShowRow(_items.Count - 1);
        }

        void ShowRow(int i)
        {
            Favorite f = _items[i];
            _cells[i][0].Text = f.Name;
            _cells[i][1].Text = f.Path;
            _cells[i][2].Text = f.Key is int k ? _keyLabel(k) : "";
        }

        /// <summary>Felder unter der Liste zeigen den gewählten Eintrag (ohne Auswahl leer und gesperrt).</summary>
        void ShowSelected()
        {
            int i = List.SelectedIndex;
            bool any = i >= 0 && i < _items.Count;
            EmptyHint.IsVisible = _items.Count == 0;
            _updating = true;
            try
            {
                NameBox.Text = any ? _items[i].Name : "";
                PathBox.Text = any ? _items[i].Path : "";
                KeyBox.SelectedIndex = any ? _items[i].Key ?? 0 : -1;
            }
            finally { _updating = false; }
            NameBox.IsEnabled = PathBox.IsEnabled = KeyBox.IsEnabled = RemoveButton.IsEnabled = any;
            UpButton.IsEnabled = any && i > 0;
            DownButton.IsEnabled = any && i < _items.Count - 1;
        }

        /// <summary>Fokus auf den gewählten Eintrag der Liste (sichtbar wie per Tastatur).</summary>
        void FocusList()
        {
            List.UpdateLayout();
            if (List.SelectedIndex >= 0 && List.ContainerFromIndex(List.SelectedIndex) is { } c) c.Focus(NavigationMethod.Tab);
            else List.Focus(NavigationMethod.Tab);
        }

        // ---- Tasten ----

        /// <summary>
        /// Alt+↑/↓ verschiebt den gewählten Eintrag, egal wo der Fokus steht. Enter heißt OK – auch in der Liste, die Enter sonst für sich
        /// behält; nur ein Knopf mit Fokus und eine offene Auswahlliste behalten ihr Enter.
        /// </summary>
        void OnWindowKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
            {
                if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Button or ComboBox { IsDropDownOpen: true }) return;
                Close(Collect());
                e.Handled = true;
                return;
            }
            if (e.KeyModifiers != KeyModifiers.Alt) return;
            if (e.Key == Key.Up) MoveSelected(-1);
            else if (e.Key == Key.Down) MoveSelected(1);
            else return;
            e.Handled = true;
        }

        /// <summary>In der Liste: Ziffer 1–9 vergibt die Taste, 0 nimmt sie weg, Entf entfernt den Eintrag.</summary>
        void OnListKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Delete) RemoveSelected();
            else if (Digit(e.Key) is int n) AssignKey(n == 0 ? null : n);
            else return;
            e.Handled = true;
        }

        static int? Digit(Key k) => k switch
        {
            >= Key.D0 and <= Key.D9 => k - Key.D0,
            >= Key.NumPad0 and <= Key.NumPad9 => k - Key.NumPad0,
            _ => null,
        };
    }
}
