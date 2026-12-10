using System;
using System.Collections.Generic;
using System.Linq;
using Aitri.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Rückgängig-Verlauf (<c>undo.history</c>, <see cref="IUiHost.PickUndoAsync"/>) als Überlagerung oben in der Fenstermitte: die neuesten
    /// Aktionen zuerst, je Zeile Zeit (lokal), Titel, Anzahl der Schritte (teilweise zurückgenommene: wie viele noch offen sind, wählbar) und
    /// Herkunft. Schon zurückgenommene sind grau und nicht wählbar
    /// (die Auswahl springt über sie hinweg). ↑/↓, Bild↑/Bild↓, Pos1/Ende wählen, Enter (oder Klick) liefert die gewählte offene Aktion,
    /// Esc schließt.
    /// </summary>
    public partial class UndoHistoryDialog : Overlay
    {
        const string MutedClass = "muted";

        IReadOnlyList<(UndoAction Action, bool Undone)> _items = Array.Empty<(UndoAction, bool)>();
        readonly List<TextBlock[]> _cells = new();

        public UndoHistoryDialog()
        {
            InitializeComponent();
            List.RowClicked += Choose;
        }

        public UndoHistoryDialog(IReadOnlyList<(UndoAction Action, bool Undone)> recent) : this()
        {
            _items = recent;
            List.SetRows(recent.Select(r => (Row(r.Action, r.Undone), !r.Undone)).ToList(), 0);
            NothingOpen.IsVisible = recent.Count > 0 && recent.All(r => r.Undone);
        }

        // für Tests
        internal IReadOnlyList<(UndoAction Action, bool Undone)> Items => _items;
        internal int SelectedIndex => List.SelectedIndex;
        internal string[] Cells(int i) => _cells[i].Select(c => c.Text ?? "").ToArray();
        internal bool IsMuted(int i) => _cells[i].All(c => c.Classes.Contains(MutedClass));

        Control Row(UndoAction a, bool undone)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
            TextBlock[] cells =
            {
                Cell(Format.Date(a.TimeUtc, FileColumns.Culture), 0, new Thickness(0, 0, 16, 0)),
                Cell(a.Title, 1, new Thickness(0)),
                Cell(UndoConfirmDialog.StepsText(a), 2, new Thickness(16, 0, 0, 0)),
                Cell(UndoRecorder.DisplayOrigin(a.Origin), 3, new Thickness(16, 0, 0, 0)),
            };
            cells[1].TextTrimming = TextTrimming.CharacterEllipsis;
            foreach (TextBlock c in cells)
            {
                if (undone) c.Classes.Add(MutedClass);
                grid.Children.Add(c);
            }
            _cells.Add(cells);
            return grid;
        }

        static TextBlock Cell(string text, int column, Thickness margin)
        {
            var t = new TextBlock { Text = text, Margin = margin, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(t, column);
            return t;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Down: List.Move(1); break;
                case Key.Up: List.Move(-1); break;
                case Key.PageDown: List.Page(1); break;
                case Key.PageUp: List.Page(-1); break;
                case Key.Home: List.Select(0); break;
                case Key.End: List.Select(List.Count - 1); break;
                case Key.Enter: Choose(List.SelectedIndex); break;
                default: return;
            }
            e.Handled = true;
        }

        void Choose(int i)
        {
            if (i >= 0 && i < _items.Count && !_items[i].Undone) Close(_items[i].Action);
        }
    }
}
