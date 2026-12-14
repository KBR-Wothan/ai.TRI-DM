using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace Aitri.Controls
{
    /// <summary>
    /// Spaltenkopf über der Dateiliste, selbst gezeichnet mit denselben Spalten (<see cref="FileColumns"/>). Klick auf eine Spalte
    /// meldet <see cref="SortRequested"/> (das Panel ruft <see cref="DirectoryView.SetSort"/>); die sortierte Spalte zeigt einen Pfeil
    /// (▲ aufsteigend, ▼ absteigend). Die Kanten zwischen den Spalten lassen sich ziehen: links der Namensspalte wächst die Spalte links
    /// der Kante, rechts davon die Spalte rechts der Kante – die Kante folgt dabei immer der Maus. Rechtsklick meldet
    /// <see cref="MenuRequested"/> (Spalten wählen). Nicht fokussierbar.
    /// </summary>
    public sealed class ColumnHeader : Control
    {
        const double Padding = 6, Grip = 4, DragThreshold = 4;

        public static readonly StyledProperty<FontFamily> FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner<ColumnHeader>();
        public static readonly StyledProperty<double> FontSizeProperty = TextElement.FontSizeProperty.AddOwner<ColumnHeader>();
        public static readonly StyledProperty<IBrush?> ForegroundProperty =
            AvaloniaProperty.Register<ColumnHeader, IBrush?>(nameof(Foreground), Brushes.Black);
        public static readonly StyledProperty<IBrush?> BackgroundProperty =
            AvaloniaProperty.Register<ColumnHeader, IBrush?>(nameof(Background), Brushes.Transparent);
        public static readonly StyledProperty<IBrush?> SeparatorBrushProperty =
            AvaloniaProperty.Register<ColumnHeader, IBrush?>(nameof(SeparatorBrush), Brushes.LightGray);

        static readonly Cursor ResizeCursor = new(StandardCursorType.SizeWestEast);

        FileColumns _columns = new();
        readonly Dictionary<string, TextLayout> _titles = new();
        readonly List<string> _drawnTitles = new();
        int _titlesVersion = -1;
        bool _titlesStale = true;

        // Ziehen/Klicken
        string? _resizeId;            // Spalte, deren Breite sich beim Ziehen ändert
        double _resizeStart;
        bool _resizeGrows;            // true: Breite = Start + Weg; false: Start - Weg
        string? _pressedColumn;
        Point _pressedAt;
        bool _moved;
        bool _menuPending;            // Rechtsklick gedrückt: das Menü öffnet beim Loslassen
        MouseButton _menuButton;

        static ColumnHeader()
        {
            AffectsRender<ColumnHeader>(ForegroundProperty, BackgroundProperty, SeparatorBrushProperty);
            AffectsMeasure<ColumnHeader>(FontSizeProperty);
        }

        public ColumnHeader()
        {
            Focusable = false;
            ClipToBounds = true;
            _columns.Changed += OnColumnsChanged;
        }

        public FontFamily FontFamily { get => GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
        public double FontSize { get => GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
        public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
        public IBrush? Background { get => GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
        public IBrush? SeparatorBrush { get => GetValue(SeparatorBrushProperty); set => SetValue(SeparatorBrushProperty, value); }

        public FileColumns Columns
        {
            get => _columns;
            set
            {
                if (ReferenceEquals(_columns, value)) return;
                _columns.Changed -= OnColumnsChanged;
                _columns = value;
                _columns.Changed += OnColumnsChanged;
                OnColumnsChanged();
            }
        }

        /// <summary>Sortierte Spalte (für den Pfeil).</summary>
        public SortKey Sort { get; private set; }
        public bool Descending { get; private set; }

        /// <summary>Klick auf eine sortierbare Spalte.</summary>
        public event Action<SortKey>? SortRequested;

        /// <summary>Irgendein Druck auf den Kopf (das Panel holt den Fokus in seine Liste).</summary>
        public event Action? Pressed;

        /// <summary>Rechtsklick (bzw. Strg+Klick in der Mac-Vorlage) losgelassen: das Hauptfenster zeigt das Menü des Spaltenkopfs.</summary>
        public event Action? MenuRequested;

        /// <summary>Strg+Klick wirkt wie ein Rechtsklick (Mac-Vorlage).</summary>
        public bool CtrlClickIsRightClick { get; set; }

        public void SetSort(SortKey key, bool descending)
        {
            if (Sort == key && Descending == descending) return;
            Sort = key;
            Descending = descending;
            InvalidateVisual();
        }

        /// <summary>Sprache geändert: Überschriften neu.</summary>
        public void InvalidateTexts()
        {
            _titlesStale = true;
            InvalidateVisual();
        }

        /// <summary>Die Überschriften des letzten Zeichnens (für Tests).</summary>
        internal IReadOnlyList<string> DrawnTitles => _drawnTitles;

        /// <summary>Rand einer gezeigten Spalte in Koordinaten des Kopfs; null, wenn sie nicht gezeigt wird.</summary>
        public Rect? ColumnRect(string id)
        {
            foreach (ColumnSlot s in _columns.Layout(Bounds.Width, ShowHits, ShowFolders))
                if (s.Id == id) return new Rect(s.X, 0, s.Width, Bounds.Height);
            return null;
        }

        /// <summary>Wie <see cref="FileListControl.ShowHits"/>: die Spalte „Fundstelle“ wird nur gelegt, wenn die Liste Fundstellen hat.</summary>
        public bool ShowHits
        {
            get => _showHits;
            set
            {
                if (_showHits == value) return;
                _showHits = value;
                _titlesStale = true;
                InvalidateVisual();
            }
        }

        bool _showHits;

        /// <summary>Wie <see cref="FileListControl.ShowFolders"/>: „Ordner“ wird nur gelegt, wenn die Einträge in verschiedenen Ordnern stehen.</summary>
        public bool ShowFolders
        {
            get => _showFolders;
            set
            {
                if (_showFolders == value) return;
                _showFolders = value;
                _titlesStale = true;
                InvalidateVisual();
            }
        }

        bool _showFolders = true;

        void OnColumnsChanged()
        {
            _titlesStale = true;
            InvalidateVisual();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == FontFamilyProperty || change.Property == FontSizeProperty || change.Property == ForegroundProperty)
            {
                _titlesStale = true;
                InvalidateVisual();
            }
        }

        protected override Size MeasureOverride(Size availableSize)
            => new(double.IsFinite(availableSize.Width) ? availableSize.Width : 0, Math.Ceiling(FontSize * 1.34) + 8);

        // ---- Zeichnen ----

        public override void Render(DrawingContext ctx)
        {
            Size size = Bounds.Size;
            if (Background is { } bg) ctx.FillRectangle(bg, new Rect(size));
            ColumnSlot[] slots = _columns.Layout(size.Width, ShowHits, ShowFolders);
            if (_titlesStale || _titlesVersion != _columns.Version) RebuildTitles();
            IPen? line = SeparatorBrush is { } sb ? new Pen(sb, 1) : null;
            for (int i = 0; i < slots.Length; i++)
            {
                ColumnSlot s = slots[i];
                bool sorted = FileColumns.SortKeyOf(s.Id) == Sort;
                double arrow = sorted ? 12 : 0;
                double maxText = Math.Max(1, s.Width - 2 * Padding - arrow);
                if (_titles.TryGetValue(s.Id, out TextLayout? title))
                {
                    bool right = FileColumns.IsRightAligned(s.Id);
                    double w = Math.Min(title.WidthIncludingTrailingWhitespace, maxText);
                    double x = right ? s.X + s.Width - Padding - w : s.X + Padding;
                    using (ctx.PushClip(new Rect(s.X, 0, Math.Max(0, s.Width - arrow), size.Height)))
                        title.Draw(ctx, new Point(x, (size.Height - title.Height) / 2));
                }
                if (sorted && Foreground is { } fg) DrawArrow(ctx, fg, s.X + s.Width - Padding - 7, size.Height / 2, Descending);
                if (line != null && i < slots.Length - 1)
                {
                    double ex = Math.Round(s.X + s.Width) - 0.5;
                    ctx.DrawLine(line, new Point(ex, 4), new Point(ex, size.Height - 4));
                }
            }
            if (line != null) ctx.DrawLine(line, new Point(0, size.Height - 0.5), new Point(size.Width, size.Height - 0.5));
        }

        static void DrawArrow(DrawingContext ctx, IBrush fill, double x, double cy, bool down)
        {
            var g = new StreamGeometry();
            using (StreamGeometryContext c = g.Open())
            {
                if (down)
                {
                    c.BeginFigure(new Point(x, cy - 2), true);
                    c.LineTo(new Point(x + 7, cy - 2));
                    c.LineTo(new Point(x + 3.5, cy + 2.5));
                }
                else
                {
                    c.BeginFigure(new Point(x, cy + 2), true);
                    c.LineTo(new Point(x + 7, cy + 2));
                    c.LineTo(new Point(x + 3.5, cy - 2.5));
                }
                c.EndFigure(true);
            }
            ctx.DrawGeometry(fill, null, g);
        }

        void RebuildTitles()
        {
            _titles.Clear();
            _drawnTitles.Clear();
            var face = new Typeface(FontFamily, FontStyle.Normal, FontWeight.Normal, FontStretch.Normal);
            foreach (string id in _columns.Visible)
            {
                if ((id == FileColumns.Hit && !ShowHits) || (id == FileColumns.Folder && !ShowFolders)) continue;   // wird nicht gelegt
                string title = FileColumns.Title(id);
                _titles[id] = new TextLayout(title, face, FontSize, Foreground, textWrapping: TextWrapping.NoWrap);
                _drawnTitles.Add(title);
            }
            _titlesVersion = _columns.Version;
            _titlesStale = false;
        }

        // ---- Maus ----

        /// <summary>
        /// Ziehbare Kante unter dem Punkt (Index der Spalte links von ihr) oder -1. Kanten, deren Ziehen eine schmale Spalte
        /// (<see cref="ColumnSlot.Compact"/>) ändern würde, zählen nicht: deren Breite ist fest, ein Ziehen hätte keine sichtbare Wirkung –
        /// dort gibt es weder Ziehgriff noch Ziehen (ein Druck dort ist ein Klick auf die Spalte).
        /// </summary>
        internal static int EdgeAt(double x, ColumnSlot[] slots)
        {
            int nameIndex = Array.FindIndex(slots, s => s.Id == FileColumns.Name);
            for (int i = 0; i < slots.Length - 1; i++)
                if (Math.Abs(slots[i].X + slots[i].Width - x) <= Grip) return slots[ResizedBy(i, nameIndex)].Compact ? -1 : i;
            return -1;
        }

        /// <summary>
        /// Die Spalte, deren Breite das Ziehen an Kante <paramref name="edge"/> ändert: links vom Namen die Spalte links der Kante, rechts vom
        /// Namen (dort sind die Spalten am rechten Rand verankert) die Spalte rechts der Kante.
        /// </summary>
        static int ResizedBy(int edge, int nameIndex) => edge < nameIndex ? edge : edge + 1;

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            Pressed?.Invoke();
            PointerPoint pt = e.GetCurrentPoint(this);
            _menuPending = CommandMenu.IsMenuPress(pt.Properties, e.KeyModifiers, CtrlClickIsRightClick);
            if (_menuPending)
            {
                _menuButton = pt.Properties.IsRightButtonPressed ? MouseButton.Right : MouseButton.Left;
                e.Handled = true;
                return;
            }
            if (!pt.Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            Point p = e.GetPosition(this);
            ColumnSlot[] slots = _columns.Layout(Bounds.Width, ShowHits, ShowFolders);
            int edge = EdgeAt(p.X, slots);
            _pressedAt = p;
            _moved = false;
            e.Pointer.Capture(this);
            if (edge >= 0)
            {
                int nameIndex = Array.FindIndex(slots, s => s.Id == FileColumns.Name);
                _resizeGrows = edge < nameIndex;
                _resizeId = slots[ResizedBy(edge, nameIndex)].Id;
                _resizeStart = _columns.WidthOf(_resizeId);
                _pressedColumn = null;
                return;
            }
            _resizeId = null;
            _pressedColumn = null;
            foreach (ColumnSlot s in slots)
                if (p.X >= s.X && p.X < s.X + s.Width) _pressedColumn = s.Id;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            Point p = e.GetPosition(this);
            if (_resizeId != null)
            {
                double delta = p.X - _pressedAt.X;
                _columns.SetWidth(_resizeId, _resizeGrows ? _resizeStart + delta : _resizeStart - delta);
                return;
            }
            if (_pressedColumn != null)
            {
                if (Math.Abs(p.X - _pressedAt.X) > DragThreshold || Math.Abs(p.Y - _pressedAt.Y) > DragThreshold) _moved = true;
                return;
            }
            Cursor = EdgeAt(p.X, _columns.Layout(Bounds.Width, ShowHits, ShowFolders)) >= 0 ? ResizeCursor : null;
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (_menuPending && e.InitialPressMouseButton == _menuButton)
            {
                _menuPending = false;
                e.Handled = true;
                MenuRequested?.Invoke();
                return;
            }
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            string? column = _pressedColumn;
            bool click = column != null && !_moved;
            _resizeId = null;
            _pressedColumn = null;
            e.Pointer.Capture(null);
            if (!click) return;
            Point p = e.GetPosition(this);
            if (p.X < 0 || p.X > Bounds.Width || p.Y < 0 || p.Y > Bounds.Height) return;
            if (FileColumns.SortKeyOf(column!) is SortKey key) SortRequested?.Invoke(key);
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            _menuPending = false;
            _resizeId = null;
            _pressedColumn = null;
        }
    }
}
