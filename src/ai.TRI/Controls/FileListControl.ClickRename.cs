using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace Aitri.Controls
{
    // Umbenennen per Klick wie im Windows-Explorer: ein Klick mit der linken Taste auf den Namen des Eintrags, der schon vorher allein gewählt
    // war, beginnt nach der Doppelklickzeit des Systems das Umbenennen in der Zeile (RenameRequested; das Hauptfenster führt „Umbenennen“ aus,
    // also denselben Weg wie F2). Ein Doppelklick in dieser Zeit öffnet den Eintrag stattdessen. Kein Umbenennen mit Strg oder Umschalt, bei
    // mehreren markierten Einträgen, beim Ziehen, mit der rechten Taste und beim ersten Klick, der Fenster oder Liste aktiviert. Bildlauf, ein
    // anderer Eintrag oder andere Markierungen, Neuladen, eine Taste oder Fokusverlust brechen das geplante Umbenennen ab.
    public sealed partial class FileListControl
    {
        static readonly TimeSpan DefaultDoubleClickTime = TimeSpan.FromMilliseconds(500);

        FileItem? _renameCandidate;   // gedrückt auf den Namen des allein gewählten Eintrags: beim Loslassen (ohne Ziehen) planen
        FileItem? _renameItem;        // geplant: dieser Eintrag
        int _renameGeneration;        // jedes Planen und Abbrechen zählt weiter: eine ältere Wartezeit tut beim Ablauf nichts
        long _activatedAt;            // Fenster zuletzt aktiviert (Stopwatch); 0 = noch nie
        WindowBase? _window;

        /// <summary>
        /// Doppelklickzeit des Systems (<see cref="ISystemIntegration.DoubleClickTime"/>), bei jedem Klick neu gefragt; ohne: die Einstellung, die
        /// Avalonia meldet, sonst 500 ms.
        /// </summary>
        public Func<TimeSpan>? DoubleClickTime { get; set; }

        /// <summary>Ein Klick auf den Namen des schon gewählten Eintrags verlangt nach der Doppelklickzeit das Umbenennen (der Cursor steht darauf).</summary>
        public event Action<FileItem>? RenameRequested;

        /// <summary>Für Tests: ein Umbenennen per Klick ist geplant.</summary>
        internal bool IsClickRenamePending => _renameItem != null;

        TimeSpan ClickRenameDelay
        {
            get
            {
                TimeSpan t = DoubleClickTime?.Invoke()
                    ?? Application.Current?.PlatformSettings?.GetDoubleTapTime(PointerType.Mouse)
                    ?? DefaultDoubleClickTime;
                return t > TimeSpan.Zero ? t : DefaultDoubleClickTime;
            }
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _window = TopLevel.GetTopLevel(this) as WindowBase;
            if (_window == null) return;
            _window.Activated += OnWindowActivated;
            _window.Deactivated += OnWindowDeactivated;
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            CancelClickRename();
            if (_window == null) return;
            _window.Activated -= OnWindowActivated;
            _window.Deactivated -= OnWindowDeactivated;
            _window = null;
        }

        void OnWindowActivated(object? sender, EventArgs e) => _activatedAt = Stopwatch.GetTimestamp();

        void OnWindowDeactivated(object? sender, EventArgs e) => CancelClickRename();

        /// <summary>
        /// Den Fokus hat eben ein Mausdruck gebracht: Avalonia fokussiert schon vor <see cref="OnPointerPressed"/>, dieser Klick hat die Liste also
        /// erst aktiviert. Beim Drücken gelesen und zurückgesetzt (<see cref="TakeFocusBeforePress"/>).
        /// </summary>
        bool _focusedByPress;

        protected override void OnGotFocus(FocusChangedEventArgs e)
        {
            base.OnGotFocus(e);
            _focusedByPress = e.NavigationMethod == NavigationMethod.Pointer;
        }

        /// <summary>Hatte die Liste den Fokus schon vor diesem Drücken? (Zu Beginn jedes Drückens gerufen.)</summary>
        bool TakeFocusBeforePress()
        {
            bool had = IsFocused && !_focusedByPress;
            _focusedByPress = false;
            return had;
        }

        protected override void OnLostFocus(FocusChangedEventArgs e)
        {
            base.OnLostFocus(e);
            CancelClickRename();
        }

        /// <summary>
        /// Beim Drücken der linken Taste ohne Umschalttasten (Einfachklick), bevor die Liste den Fokus nimmt und den Cursor setzt: merkt den Eintrag
        /// vor, wenn der Klick wie im Explorer ein Umbenennen beginnen darf.
        /// </summary>
        /// <param name="hadFocus">Die Liste hatte schon vor dem Drücken den Fokus (sonst aktiviert dieser Klick sie nur).</param>
        void NoteRenameCandidate(int row, Point at, bool hadFocus)
        {
            _renameCandidate = null;
            if (_view is not { } v || !hadFocus || JustActivated() || _window is { IsActive: false }) return;
            FileItem item = v.Visible[row];
            if (item.IsParent || v.Cursor != row || !IsAloneSelected(v, item)) return;
            if (NameTextRect(row) is not { } name || !name.Contains(at)) return;
            _renameCandidate = item;
        }

        /// <summary>Dieser Klick hat das Fenster eben erst aktiviert (das Aktivieren kommt kurz vor dem Drücken an).</summary>
        bool JustActivated() => _activatedAt != 0 && Stopwatch.GetElapsedTime(_activatedAt) < ClickRenameDelay;

        /// <summary>Allein gewählt: der Cursor steht darauf, und kein anderer Eintrag ist markiert.</summary>
        static bool IsAloneSelected(DirectoryView v, FileItem item)
        {
            foreach (FileItem i in v.Visible)
                if (i.Marked && !ReferenceEquals(i, item)) return false;
            return true;
        }

        /// <summary>Linke Taste losgelassen, ohne gezogen zu haben: das vorgemerkte Umbenennen planen.</summary>
        void ScheduleClickRename()
        {
            FileItem? item = _renameCandidate;
            _renameCandidate = null;
            if (item == null) return;
            CancelClickRename();
            _renameItem = item;
            _ = RenameAfterAsync(_renameGeneration, ClickRenameDelay);
        }

        /// <summary>Wartet die Doppelklickzeit ab und prüft dann auf dem UI-Thread, ob das Umbenennen noch gilt.</summary>
        async Task RenameAfterAsync(int generation, TimeSpan delay)
        {
            await Task.Delay(delay).ConfigureAwait(false);
            Dispatcher.UIThread.Post(() =>
            {
                if (generation == _renameGeneration) OnRenameDue();
            });
        }

        /// <summary>Bricht ein geplantes (und ein vorgemerktes) Umbenennen per Klick ab.</summary>
        internal void CancelClickRename()
        {
            _renameCandidate = null;
            _renameItem = null;
            _renameGeneration++;
        }

        void OnRenameDue()
        {
            FileItem? item = _renameItem;
            CancelClickRename();
            // noch alles wie beim Klick? (Neuladen legt neue Einträge an, andere Markierungen, Fokus woanders, Taste gedrückt)
            if (item == null || _view is not { } v || !ReferenceEquals(v.Current, item) || !IsAloneSelected(v, item)) return;
            if (!IsFocused || !IsEffectivelyVisible || IsDragButtonDown || _window is { IsActive: false }) return;
            RenameRequested?.Invoke(item);
        }

        /// <summary>
        /// Rand des gezeichneten Namens einer Zeile (nur der Text, ohne Häkchen und Symbol) in Koordinaten der Liste – dort beginnt ein Klick das
        /// Umbenennen. Null, wenn die Zeile nicht sichtbar ist.
        /// </summary>
        internal Rect? NameTextRect(int index)
        {
            if (_view == null || RowRect(index) is not { } row) return null;
            EnsureStyle();
            EnsureSlots(Bounds.Width);
            for (int c = 0; c < _slots.Length; c++)
            {
                ColumnSlot s = _slots[c];
                if (s.Id != FileColumns.Name) continue;
                double x = s.X + CellPadding + NameInset;
                RowLayouts cells = LayoutsFor(_view.Visible[index]);
                double w = c < cells.Cells.Length && cells.Cells[c] is { } text ? text.WidthIncludingTrailingWhitespace : 0;
                return new Rect(x, row.Y, Math.Clamp(w, 0, Math.Max(0, s.X + s.Width - x)), row.Height);
            }
            return null;
        }
    }
}
