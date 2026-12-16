using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace Aitri.Controls
{
    // Tastatur und Maus der Dateiliste. Nur Bewegen und Markieren beim Bewegen gehören der Liste; alle anderen Tasten bleiben
    // unbehandelt und erreichen über die Tastenweiterleitung die Befehle. Ziehen mit der linken Taste meldet die Liste nur
    // (DragRequested); Daten und Ablegen regelt der DragDropHandler.
    public sealed partial class FileListControl
    {
        const double WheelRows = 3;
        /// <summary>So weit muss die Maus mit gedrückter linker Taste wandern, bis Ziehen beginnt.</summary>
        const double DragDistance = 5;

        bool? _shiftMark;   // Umschalt+Bewegen: markieren (true) oder entmarkieren, festgelegt beim ersten Schritt
        double _wheel;      // angefangene Zeilen des Mausrads
        PointerPressedEventArgs? _dragPress;   // linke Taste auf einem Eintrag gedrückt: Ziehen möglich
        Point _dragOrigin;
        FileItem? _dragItem;
        bool _menuPending;          // Rechtsklick (bzw. Strg+Klick in der Mac-Vorlage) gedrückt: das Menü öffnet beim Loslassen
        MouseButton _menuButton;
        FileItem? _menuItem;        // … für diese Zeile (null: freie Fläche)
        bool _menuSystem;           // … mit Umschalt: gleich das Windows-Menü

        /// <summary>
        /// Mit gedrückter linker Taste von einem Eintrag weggezogen: die Einträge zum Ziehen (die markierten, wenn der gezogene markiert
        /// ist, sonst nur er) und das Drücken, mit dem das Ziehen beginnen muss.
        /// </summary>
        public event Action<PointerPressedEventArgs, IReadOnlyList<FileItem>>? DragRequested;

        /// <summary>
        /// Rechtsklick losgelassen (wie unter Windows erscheint das Menü beim Loslassen): der Eintrag der Zeile – der Cursor steht schon
        /// darauf, die Markierung ist unverändert – bzw. null auf der freien Fläche unter den Einträgen. Das Menü baut das Hauptfenster.
        /// </summary>
        public event Action<FileItem?>? ContextMenuRequested;

        /// <summary>
        /// Wie <see cref="ContextMenuRequested"/>, aber mit Umschalt beim Drücken (Umschalt+Rechtsklick wie im Explorer): gleich das Kontextmenü
        /// des Systems („Weitere Optionen (Windows)“) statt des eigenen.
        /// </summary>
        public event Action<FileItem?>? SystemMenuRequested;

        /// <summary>Wo das letzte Rechtsklickmenü angefordert wurde (Stelle des Loslassens, in Koordinaten der Liste).</summary>
        public Point MenuPoint { get; private set; }

        /// <summary>Strg+Klick wirkt wie ein Rechtsklick und Cmd+Klick markiert (Mac-Vorlage); sonst markiert Strg+Klick.</summary>
        public bool CtrlClickIsRightClick { get; set; }

        /// <summary>Die linke Taste ist seit dem Drücken in der Liste noch nicht losgelassen.</summary>
        public bool IsDragButtonDown { get; private set; }

        /// <summary>Eintrag an einem Punkt der Liste; null außerhalb der Einträge.</summary>
        public FileItem? ItemAt(Point p)
        {
            if (_view == null || p.X < 0 || p.X > Bounds.Width) return null;
            int row = RowAt(p.Y);
            return row >= 0 ? _view.Visible[row] : null;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            CancelClickRename();   // eine Taste (auch F2, Enter) bricht das geplante Umbenennen per Klick ab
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
        /// Links: Cursor setzen, Doppelklick öffnet, Strg (Mac-Vorlage: Cmd) markiert/entmarkiert, Umschalt markiert den Bereich vom Cursor
        /// bis hierher.
        /// Rechts (in der Mac-Vorlage auch Strg+Klick, <see cref="CtrlClickIsRightClick"/>): der Cursor springt auf die Zeile, die Markierung
        /// bleibt; beim Loslassen <see cref="ContextMenuRequested"/> (mit Umschalt <see cref="SystemMenuRequested"/>). Auf der freien Fläche bleibt
        /// der Cursor stehen.
        /// </summary>
        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            bool hadFocus = TakeFocusBeforePress();   // sonst aktiviert dieser Klick die Liste nur (kein Umbenennen per Klick)
            if (e.Handled || IsInScrollBar(e.Source)) return;
            // Zurück/Vor-Tasten der Maus gehören dem Hauptfenster; kommen sie hier an (Überlagerung offen, Pfad in Bearbeitung), tut die Liste nichts
            if (e.GetCurrentPoint(this).Properties is { IsXButton1Pressed: true } or { IsXButton2Pressed: true }) return;
            CancelClickRename();         // jedes Drücken – auch das zweite eines Doppelklicks – bricht ein geplantes Umbenennen ab
            Focus(NavigationMethod.Pointer);
            _shiftMark = null;
            _dragPress = null;
            _menuPending = false;
            e.Handled = true;
            PointerPoint pt = e.GetCurrentPoint(this);
            IsDragButtonDown = pt.Properties.IsLeftButtonPressed;
            KeyModifiers m = e.KeyModifiers;
            if (CommandMenu.IsMenuPress(pt.Properties, m, CtrlClickIsRightClick))
            {
                PressForMenu(pt, system: (m & KeyModifiers.Shift) != 0);
                return;
            }
            if (_view == null) return;
            int row = RowAt(pt.Position.Y);
            if (row < 0) return;
            DirectoryView v = _view;
            FileItem item = v.Visible[row];
            bool marked = false;
            // markieren: Strg+Klick, in der Mac-Vorlage Cmd+Klick wie im Finder (dort öffnet Strg+Klick das Menü, R14)
            KeyModifiers markKey = CtrlClickIsRightClick ? KeyModifiers.Meta : KeyModifiers.Control;
            if (pt.Properties.IsLeftButtonPressed)
            {
                if (e.ClickCount >= 2 && m == KeyModifiers.None)
                {
                    v.Cursor = row;
                    EnsureCursorVisible();
                    ItemActivated?.Invoke(item);
                    return;
                }
                if (m == KeyModifiers.None && !item.IsParent)
                {
                    // Klick auf den Namen des schon allein gewählten Eintrags: nach dem Loslassen Umbenennen planen (wie im Explorer)
                    NoteRenameCandidate(row, pt.Position, hadFocus);
                    // Ziehen beginnt erst, wenn die Maus ein Stück wandert
                    _dragPress = e;
                    _dragOrigin = pt.Position;
                    _dragItem = item;
                }
                marked = (m & (markKey | KeyModifiers.Shift)) != 0;
                if ((m & markKey) != 0) SetMark(item, !item.Marked);
                else if ((m & KeyModifiers.Shift) != 0)
                {
                    int c = Math.Clamp(v.Cursor, 0, v.Visible.Count - 1);
                    for (int i = Math.Min(c, row); i <= Math.Max(c, row); i++) SetMark(v.Visible[i], true);
                }
            }
            else return;
            v.Cursor = row;
            EnsureCursorVisible();
            if (marked) MarksChanged?.Invoke();
        }

        /// <summary>
        /// Drücken für das Rechtsklickmenü: Cursor auf die Zeile (nicht auf der freien Fläche), Markierung unverändert. <paramref name="system"/>:
        /// mit Umschalt – beim Loslassen das Windows-Menü.
        /// </summary>
        void PressForMenu(PointerPoint pt, bool system)
        {
            _menuPending = true;
            _menuSystem = system;
            _menuButton = pt.Properties.IsRightButtonPressed ? MouseButton.Right : MouseButton.Left;
            _menuItem = null;
            if (_view == null) return;
            int row = RowAt(pt.Position.Y);
            if (row < 0) return;
            _menuItem = _view.Visible[row];
            _view.Cursor = row;
            EnsureCursorVisible();
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (_dragPress != null) TryStartDrag(e);
            // Hinweis der Zeile unter dem Zeiger (verschlüsselter zip-Eintrag: „verschlüsselt“); nur setzen, wenn er sich ändert
            string? tip = FileColumns.TipOf(ItemAt(e.GetPosition(this)));
            if (!Equals(ToolTip.GetTip(this), tip)) ToolTip.SetTip(this, tip);
        }

        /// <summary>Linke Taste gedrückt und weit genug gewandert: Ziehen anfordern. True = angefordert.</summary>
        bool TryStartDrag(PointerEventArgs e)
        {
            PointerPoint p = e.GetCurrentPoint(this);
            if (!p.Properties.IsLeftButtonPressed || _view == null || _dragItem == null)
            {
                _dragPress = null;
                return false;
            }
            Vector d = p.Position - _dragOrigin;
            if (Math.Abs(d.X) < DragDistance && Math.Abs(d.Y) < DragDistance) return false;
            CancelClickRename();   // gezogen: kein Umbenennen
            PointerPressedEventArgs press = _dragPress!;
            FileItem item = _dragItem;
            _dragPress = null;
            _dragItem = null;
            IReadOnlyList<FileItem> items = item.Marked
                ? _view.Visible.Where(i => i.Marked && !i.IsParent).ToList()
                : new List<FileItem> { item };
            DragRequested?.Invoke(press, items);
            return true;
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (e.InitialPressMouseButton == MouseButton.Left)
            {
                _dragPress = null;
                IsDragButtonDown = false;
                ScheduleClickRename();
            }
            if (!_menuPending || e.InitialPressMouseButton != _menuButton) return;
            _menuPending = false;
            e.Handled = true;
            FileItem? item = _menuItem;
            _menuItem = null;
            MenuPoint = e.GetPosition(this);
            if (_menuSystem) SystemMenuRequested?.Invoke(item);
            else ContextMenuRequested?.Invoke(item);
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            _renameCandidate = null;
            _menuPending = false;
            _dragPress = null;
            IsDragButtonDown = false;
        }

        /// <summary>Das Mausrad rollt (drei Zeilen je Raste); der Cursor bleibt, wo er ist.</summary>
        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            CancelClickRename();   // gerollt: kein Umbenennen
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
