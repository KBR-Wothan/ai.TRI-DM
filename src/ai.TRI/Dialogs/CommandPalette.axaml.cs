using System;
using System.Collections.Generic;
using System.Linq;
using Aitri.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Dialogs
{
    /// <summary>Ein Befehl in der Palette: Name und Kategorie übersetzt, Tastenkürzel in der Anzeige der eingestellten Sprache.</summary>
    public sealed record PaletteItem(string Id, string Name, string Category, string Shortcut);

    /// <summary>
    /// Befehlspalette (Strg+P) als Überlagerung oben in der Fenstermitte. Zeigt nur die Befehle, die beim Öffnen ausführbar sind; Tippen
    /// sucht unscharf im Namen (<see cref="FuzzyMatch"/>), ↑/↓/Bild↑/Bild↓ wählen, Enter (oder Klick) liefert die Kennung des Befehls,
    /// Esc schließt. Ausgeführt wird vom Aufrufer über die Registry.
    /// </summary>
    public partial class CommandPalette : Overlay
    {
        IReadOnlyList<PaletteItem> _all = Array.Empty<PaletteItem>();
        IReadOnlyList<string> _recent = Array.Empty<string>();
        List<PaletteItem> _shown = new();

        public CommandPalette()
        {
            InitializeComponent();
            Query.AddHandler(KeyDownEvent, OnQueryKeyDown, RoutingStrategies.Tunnel);
            Query.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty) Refresh();
            };
            List.RowClicked += Choose;
        }

        /// <param name="available">Die jetzt ausführbaren Befehle der Palette, in der Reihenfolge der Registrierung.</param>
        /// <param name="recent">Zuletzt benutzte Befehle, der neueste zuerst (<see cref="CommandRegistry.Recent"/>).</param>
        public CommandPalette(IReadOnlyList<PaletteItem> available, IReadOnlyList<string> recent) : this()
        {
            _all = available;
            _recent = recent;
            Refresh();
        }

        // für Tests
        internal IReadOnlyList<PaletteItem> Items => _shown;
        internal int SelectedIndex => List.SelectedIndex;
        internal TextBox QueryBox => Query;

        public override void FocusInitial() => Query.Focus(NavigationMethod.Tab);

        /// <summary>
        /// Leere Eingabe: zuletzt benutzte (neueste zuerst), dann alle übrigen in ihrer Reihenfolge. Sonst nur Treffer, beste zuerst; bei
        /// gleicher Wertung zuerst die zuletzt benutzten (neueste zuerst), dann nach Name.
        /// </summary>
        internal static List<PaletteItem> Filter(IReadOnlyList<PaletteItem> all, string query, IReadOnlyList<string> recent)
        {
            int Rank(string id)
            {
                for (int i = 0; i < recent.Count; i++)
                    if (recent[i] == id) return i;
                return int.MaxValue;
            }

            if (string.IsNullOrWhiteSpace(query)) return all.OrderBy(p => Rank(p.Id)).ToList();   // stabil: der Rest bleibt in Reihenfolge
            var byName = StringComparer.Create(FileColumns.Culture, ignoreCase: true);
            return all
                .Select(p => (Item: p, Score: FuzzyMatch.Score(query, p.Name)))
                .Where(h => h.Score != null)
                .OrderByDescending(h => h.Score)
                .ThenBy(h => Rank(h.Item.Id))
                .ThenBy(h => h.Item.Name, byName)
                .Select(h => h.Item)
                .ToList();
        }

        void Refresh()
        {
            _shown = Filter(_all, Query.Text ?? "", _recent);
            List.SetRows(_shown.Select(p => (Row(p), true)).ToList(), 0);
            NoMatch.IsVisible = _shown.Count == 0;
        }

        static Control Row(PaletteItem p)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            grid.Children.Add(new TextBlock { Text = p.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            grid.Children.Add(Muted(p.Category, 1, TextAlignment.Left));
            grid.Children.Add(Muted(p.Shortcut, 2, TextAlignment.Right));
            return grid;
        }

        static TextBlock Muted(string text, int column, TextAlignment align)
        {
            var t = new TextBlock { Text = text, Margin = new Thickness(16, 0, 0, 0), TextAlignment = align, VerticalAlignment = VerticalAlignment.Center };
            if (column == 2) t.MinWidth = 110;
            t.Classes.Add("muted");
            Grid.SetColumn(t, column);
            return t;
        }

        void OnQueryKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Down: List.Move(1); break;
                case Key.Up: List.Move(-1); break;
                case Key.PageDown: List.Page(1); break;
                case Key.PageUp: List.Page(-1); break;
                case Key.Enter: Choose(List.SelectedIndex); break;
                case Key.Escape: Cancel(); break;
                default: return;
            }
            e.Handled = true;
        }

        void Choose(int i)
        {
            if (i >= 0 && i < _shown.Count) Close(_shown[i].Id);
        }
    }
}
