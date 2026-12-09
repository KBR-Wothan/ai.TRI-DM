using System;
using Avalonia;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace Aitri.Controls
{
    // Tastatur und Maus der Dateiliste. Nur Bewegen und Markieren beim Bewegen gehören der Liste; alle anderen Tasten bleiben
    // unbehandelt und erreichen über die Tastenweiterleitung die Befehle.
    public sealed partial class FileListControl
    {
        const double WheelRows = 3;

        bool? _shiftMark;   // Umschalt+Bewegen: markieren (true) oder entmarkieren, festgelegt beim ersten Schritt
        bool? _rightMark;   // Ziehen mit der rechten Taste: markieren oder entmarkieren
        double _wheel;      // angefangene Zeilen des Mausrads

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || _view == null) return;
            KeyModifiers m = e.KeyModifiers;
            if ((m & ~(KeyModifiers.Shift | KeyModifiers.Control)) != 0) return;
            bool shift = (m & KeyModifiers.Shift) != 0, ctrl = (m & KeyModifiers.Control) != 0;
            int c = _view.Cursor, page = Math.Max(1, VisibleRows - 1);
            int target;
            switch (e.Key)
            {
                case Key.Up when !ctrl: target = c - 1; break;
                case Key.Down when !ctrl: target = c + 1; break;
                case Key.PageUp when !ctrl: target = c - page; break;
                case Key.PageDown when !ctrl: target = c + page; break;
                case Key.Home: target = 0; break;
                case Key.End: target = Count - 1; break;
                default: return;
            }
            MoveCursor(target, shift);
            e.Handled = true;
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (e.Key is Key.LeftShift or Key.RightShift) _shiftMark = null;
        }

        /// <summary>
        /// Bewegt den Cursor. Mit Umschalt werden die überstrichenen Zeilen (ab der alten Cursorzeile, ohne die neue) markiert – oder
        /// entmarkiert, wenn die Bewegung auf einer markierten Zeile begann; am Rand nur die Zeile unter dem Cursor.
        /// </summary>
        void MoveCursor(int target, bool shift)
        {
            DirectoryView v = _view!;
            int n = v.Visible.Count;
            if (n == 0) return;
            target = Math.Clamp(target, 0, n - 1);
            int c = v.Cursor;
            if (shift)
            {
                _shiftMark ??= v.Current is not { IsParent: false, Marked: true };
                bool state = _shiftMark.Value;
                if (target == c) SetMark(v.Visible[c], state);
                else for (int i = c; i != target; i += Math.Sign(target - c)) SetMark(v.Visible[i], state);
            }
            else _shiftMark = null;
            v.Cursor = target;
            EnsureCursorVisible();
            if (shift) MarksChanged?.Invoke();
        }

        static void SetMark(FileItem item, bool state)
        {
            if (!item.IsParent) item.Marked = state;
        }

        /// <summary>Zeile unter einem Punkt der Liste; -1 außerhalb der Einträge.</summary>
        int RowAt(double y)
        {
            if (y < 0) return -1;
            int i = _top + (int)(y / RowHeight);
            return i < Count ? i : -1;
        }

        bool IsInScrollBar(object? source)
            => source is Visual v && (ReferenceEquals(v, _scroll) || _scroll.IsVisualAncestorOf(v));

        /// <summary>
        /// Links: Cursor setzen, Doppelklick öffnet, Strg markiert/entmarkiert, Umschalt markiert den Bereich vom Cursor bis hierher.
        /// Rechts: markiert/entmarkiert (Commander-Gewohnheit, kein Kontextmenü); Ziehen mit gedrückter rechter Taste setzt den
        /// Zustand für alle überstrichenen Zeilen.
        /// </summary>
        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (e.Handled || IsInScrollBar(e.Source)) return;
            Focus(NavigationMethod.Pointer);
            _shiftMark = null;
            e.Handled = true;
            if (_view == null) return;
            PointerPoint pt = e.GetCurrentPoint(this);
            int row = RowAt(pt.Position.Y);
            if (row < 0) return;
            DirectoryView v = _view;
            FileItem item = v.Visible[row];
            KeyModifiers m = e.KeyModifiers;
            bool marked = false;
            if (pt.Properties.IsLeftButtonPressed)
            {
                if (e.ClickCount >= 2 && m == KeyModifiers.None)
                {
                    v.Cursor = row;
                    EnsureCursorVisible();
                    ItemActivated?.Invoke(item);
                    return;
                }
                marked = (m & (KeyModifiers.Control | KeyModifiers.Shift)) != 0;
                if ((m & KeyModifiers.Control) != 0) SetMark(item, !item.Marked);
                else if ((m & KeyModifiers.Shift) != 0)
                {
                    int c = Math.Clamp(v.Cursor, 0, v.Visible.Count - 1);
                    for (int i = Math.Min(c, row); i <= Math.Max(c, row); i++) SetMark(v.Visible[i], true);
                }
            }
            else if (pt.Properties.IsRightButtonPressed)
            {
                _rightMark = !item.Marked;
                SetMark(item, _rightMark.Value);
                marked = true;
                e.Pointer.Capture(this);
            }
            else return;
            v.Cursor = row;
            EnsureCursorVisible();
            if (marked) MarksChanged?.Invoke();
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (_rightMark is not bool state || _view == null) return;
            if (!e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
            {
                _rightMark = null;
                return;
            }
            int row = RowAt(e.GetPosition(this).Y);
            DirectoryView v = _view;
            if (row < 0 || row == v.Cursor) return;
            int c = Math.Clamp(v.Cursor, 0, v.Visible.Count - 1);
            for (int i = c; ; i += Math.Sign(row - c))
            {
                SetMark(v.Visible[i], state);   // auch bei schnellen Bewegungen keine Zeile auslassen
                if (i == row) break;
            }
            v.Cursor = row;
            EnsureCursorVisible();
            MarksChanged?.Invoke();
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (e.InitialPressMouseButton != MouseButton.Right || _rightMark == null) return;
            _rightMark = null;
            e.Pointer.Capture(null);
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            _rightMark = null;
        }

        /// <summary>Das Mausrad rollt (drei Zeilen je Raste); der Cursor bleibt, wo er ist.</summary>
        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            if (e.Handled || _view == null) return;
            _wheel -= e.Delta.Y * WheelRows;
            int rows = (int)Math.Truncate(_wheel);
            if (rows != 0)
            {
                _wheel -= rows;
                SetTop(_top + rows);
            }
            e.Handled = true;
        }
    }
}
