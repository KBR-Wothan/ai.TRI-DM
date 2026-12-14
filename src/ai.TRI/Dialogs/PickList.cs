using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Auswahlliste der Überlagerungen: Zeilen beliebigen Inhalts untereinander, eine davon gewählt (hervorgehoben), mit Bildlauf.
    /// Von sich aus nicht fokussierbar – die Tasten kommen von der Überlagerung (<see cref="Move"/>, <see cref="Page"/>); eine Überlagerung
    /// kann sie fokussierbar machen und ihre Tasten selbst behandeln (Tastenbelegung). Ein Klick auf eine Zeile wählt
    /// sie und meldet <see cref="RowClicked"/> (ein Doppelklick zusätzlich <see cref="RowDoubleClicked"/>). Hinweiszeilen (nicht wählbar,
    /// z. B. „…“ oder Überschriften) werden übersprungen.
    /// </summary>
    public sealed class PickList : Border
    {
        const string RowClass = "pickrow", InfoClass = "pickinfo", SelectedClass = "selected";
        const double FallbackRowHeight = 24;

        readonly StackPanel _host = new();
        readonly ScrollViewer _scroll;
        readonly List<Border> _rows = new();
        readonly List<bool> _selectable = new();

        public PickList()
        {
            _scroll = new ScrollViewer
            {
                Content = _host,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
            };
            Child = _scroll;
        }

        public int Count => _rows.Count;

        /// <summary>Die gewählte Zeile, -1 wenn keine wählbar ist.</summary>
        public int SelectedIndex { get; private set; } = -1;

        /// <summary>Eine wählbare Zeile wurde angeklickt (sie ist schon gewählt).</summary>
        public event Action<int>? RowClicked;

        /// <summary>Zweiter Klick eines Doppelklicks auf eine wählbare Zeile (nach <see cref="RowClicked"/>).</summary>
        public event Action<int>? RowDoubleClicked;

        /// <summary>Ersetzt alle Zeilen und wählt <paramref name="selected"/> (bzw. die nächste wählbare).</summary>
        public void SetRows(IReadOnlyList<(Control Content, bool Selectable)> rows, int selected)
        {
            _host.Children.Clear();
            _rows.Clear();
            _selectable.Clear();
            SelectedIndex = -1;
            for (int i = 0; i < rows.Count; i++)
            {
                int index = i;
                var row = new Border { Child = rows[i].Content };
                row.Classes.Add(rows[i].Selectable ? RowClass : InfoClass);
                if (rows[i].Selectable)
                    row.PointerPressed += (_, e) =>
                    {
                        e.Handled = true;
                        Select(index);
                        RowClicked?.Invoke(index);
                        if (e.ClickCount == 2) RowDoubleClicked?.Invoke(index);
                    };
                _host.Children.Add(row);
                _rows.Add(row);
                _selectable.Add(rows[i].Selectable);
            }
            Select(selected);
        }

        /// <summary>Wählt Zeile <paramref name="i"/>; ist sie nicht wählbar, die nächste wählbare danach, sonst davor.</summary>
        public void Select(int i)
        {
            i = Math.Clamp(i, 0, Math.Max(0, _rows.Count - 1));
            int found = Find(i, 1);
            if (found < 0) found = Find(i, -1);
            SetSelected(found);
        }

        /// <summary>Um <paramref name="delta"/> wählbare Zeilen weiter (negativ: zurück); bleibt an den Enden stehen.</summary>
        public void Move(int delta)
        {
            if (SelectedIndex < 0)
            {
                Select(delta > 0 ? 0 : _rows.Count - 1);
                return;
            }
            int step = Math.Sign(delta), at = SelectedIndex;
            for (int n = Math.Abs(delta); n > 0; n--)
            {
                int next = Find(at + step, step);
                if (next < 0) break;
                at = next;
            }
            SetSelected(at);
        }

        /// <summary>So viele Zeilen passen etwa in den sichtbaren Bereich (mindestens 1) – Schrittweite von Bild↑/↓.</summary>
        public int RowsPerPage
        {
            get
            {
                double rowHeight = SelectedIndex >= 0 && _rows[SelectedIndex].Bounds.Height > 0 ? _rows[SelectedIndex].Bounds.Height : FallbackRowHeight;
                return Math.Max(1, (int)(_scroll.Viewport.Height / rowHeight) - 1);
            }
        }

        /// <summary>Eine Seite weiter (1) oder zurück (-1).</summary>
        public void Page(int direction) => Move(direction * RowsPerPage);

        /// <summary>Der Inhalt einer Zeile (für Tests).</summary>
        internal Control? RowContent(int i) => i >= 0 && i < _rows.Count ? _rows[i].Child : null;

        int Find(int from, int step)
        {
            for (int i = from; i >= 0 && i < _rows.Count; i += step)
                if (_selectable[i]) return i;
            return -1;
        }

        void SetSelected(int i)
        {
            if (SelectedIndex >= 0 && SelectedIndex < _rows.Count) _rows[SelectedIndex].Classes.Remove(SelectedClass);
            SelectedIndex = i;
            if (i < 0) return;
            _rows[i].Classes.Add(SelectedClass);
            _rows[i].BringIntoView();
        }
    }
}
