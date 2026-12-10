using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace Aitri.Controls
{
    // Zeichnen der Dateiliste: nur die sichtbaren Zeilen; Textlayouts je Zeile zwischengespeichert (siehe RowLayouts).
    public sealed partial class FileListControl
    {
        const double CellPadding = 6, IconSize = 16, IconGap = 4;

        /// <summary>Die Textlayouts einer Zeile (je Spalte eins, null bei leerer Zelle) und wofür sie gebaut wurden.</summary>
        sealed class RowLayouts
        {
            public FileEntry? Entry;
            public bool Marked;
            public int Version = -1;
            public int Frame;
            public TextLayout?[] Cells = [];
        }

        static Geometry? s_folder, s_file, s_parent;

        static Geometry FolderGeometry => s_folder ??= Geometry.Parse("M1.5,3.5 L6,3.5 L7.5,5 L14.5,5 L14.5,13.5 L1.5,13.5 Z");
        static Geometry FileGeometry => s_file ??= Geometry.Parse("M3.5,1.5 L9.5,1.5 L12.5,4.5 L12.5,14.5 L3.5,14.5 Z M9.5,1.5 L9.5,4.5 L12.5,4.5");
        static Geometry ParentGeometry => s_parent ??= Geometry.Parse("M8,2 L13,7.5 L9.5,7.5 L9.5,14 L6.5,14 L6.5,7.5 L3,7.5 Z");

        readonly Dictionary<FileItem, RowLayouts> _rows = new();
        readonly List<FileItem> _stale = new();
        int _layoutVersion, _frame;
        ColumnSlot[] _slots = [];
        double _slotsWidth = -1;
        int _slotsColumnsVersion = -1;
        bool _splitExt;
        bool _styleReady;
        Typeface _typeface, _markedTypeface;
        IPen? _cursorPen, _inactivePen, _iconPen;
        CultureInfo _culture = CultureInfo.InvariantCulture;

        /// <summary>Wie oft gezeichnet wurde, und beim letzten Mal: Zeilen, neutrale Symbole, geladene Symbole (für Tests).</summary>
        internal int RenderCount { get; private set; }
        internal int RowsRendered { get; private set; }
        internal int NeutralIconsRendered { get; private set; }
        internal int BitmapIconsRendered { get; private set; }

        /// <summary>Sprache oder Kultur haben sich geändert: alle Texte neu aufbauen.</summary>
        public void InvalidateTexts()
        {
            InvalidateStyle();
            InvalidateVisual();
        }

        /// <summary>Alle zwischengespeicherten Textlayouts sind veraltet (andere Ansicht, Spalten).</summary>
        void InvalidateRows() => _layoutVersion++;

        /// <summary>Schrift oder Farben haben sich geändert.</summary>
        void InvalidateStyle()
        {
            _styleReady = false;
            _layoutVersion++;
        }

        public override void Render(DrawingContext ctx)
        {
            RenderCount++;
            _frame++;
            int rows = 0, neutral = 0, bitmaps = 0;
            DirectoryView? view = _view;
            Size size = Bounds.Size;
            // durchsichtiger Grund: die ganze Fläche nimmt Mausereignisse an, auch zwischen und unter den Zeilen
            ctx.FillRectangle(Brushes.Transparent, new Rect(size));
            if (view != null && size.Width > 0 && size.Height > 0)
            {
                EnsureStyle();
                EnsureSlots(size.Width);
                double rh = RowHeight;
                int count = view.Visible.Count;
                int top = Math.Clamp(_top, 0, Math.Max(0, count - 1));
                int last = Math.Min(count - 1, top + (int)Math.Ceiling(size.Height / rh) - 1);
                int cursor = view.Cursor;
                bool active = IsActivePanel;
                int pixels = IconPixels();
                string? folder = Folder;
                IconCache? icons = _icons;
                for (int i = top; i <= last; i++)
                {
                    FileItem item = view.Visible[i];
                    double y = (i - top) * rh;
                    if (item.Marked && MarkedBackground is { } markedBg) ctx.FillRectangle(markedBg, new Rect(0, y, size.Width, rh));
                    if (i == cursor)
                    {
                        var frame = new Rect(0.5, y + 0.5, Math.Max(0, size.Width - 1), Math.Max(0, rh - 1));
                        if (active) ctx.DrawRectangle(CursorBackground, _cursorPen, frame);
                        else ctx.DrawRectangle(null, _inactivePen, frame);
                    }

                    RowLayouts cells = LayoutsFor(item);
                    for (int c = 0; c < _slots.Length; c++)
                    {
                        ColumnSlot slot = _slots[c];
                        double x = slot.X + CellPadding;
                        if (slot.Id == FileColumns.Name)
                        {
                            double iy = y + (rh - IconSize) / 2;
                            if (item.IsParent) DrawGlyph(ctx, ParentGeometry, MutedForeground, null, x, iy);
                            else if (folder != null && icons?.Get(folder, item, pixels) is { } image)
                            {
                                ctx.DrawImage(image, new Rect(x, iy, IconSize, IconSize));
                                bitmaps++;
                            }
                            else
                            {
                                if (item.Entry.IsDir) DrawGlyph(ctx, FolderGeometry, FolderIconBrush, _iconPen, x, iy);
                                else DrawGlyph(ctx, FileGeometry, null, _iconPen, x, iy);
                                neutral++;
                            }
                            x += IconSize + IconGap;
                        }
                        if (cells.Cells[c] is { } text) text.Draw(ctx, new Point(x, y + (rh - text.Height) / 2));
                    }
                    rows++;
                }
                Prune();
            }
            RowsRendered = rows;
            NeutralIconsRendered = neutral;
            BitmapIconsRendered = bitmaps;
        }

        static void DrawGlyph(DrawingContext ctx, Geometry g, IBrush? fill, IPen? pen, double x, double y)
        {
            using (ctx.PushTransform(Matrix.CreateTranslation(x, y))) ctx.DrawGeometry(fill, pen, g);
        }

        int IconPixels() => (int)Math.Round(IconSize * (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1));

        void EnsureStyle()
        {
            if (_styleReady) return;
            _styleReady = true;
            FontFamily family = FontFamily;
            _typeface = new Typeface(family, FontStyle.Normal, FontWeight.Normal, FontStretch.Normal);
            _markedTypeface = new Typeface(family, FontStyle.Normal, FontWeight.SemiBold, FontStretch.Normal);
            _cursorPen = CursorBorderBrush is { } cb ? new Pen(cb, 1) : null;
            _inactivePen = InactiveCursorBrush is { } ib ? new Pen(ib, 1) : null;
            _iconPen = MutedForeground is { } mf ? new Pen(mf, 1) : null;
            _culture = FileColumns.Culture;
        }

        void EnsureSlots(double width)
        {
            if (width == _slotsWidth && _columns.Version == _slotsColumnsVersion) return;
            _slots = _columns.Layout(width);
            _slotsWidth = width;
            _slotsColumnsVersion = _columns.Version;
            _splitExt = _columns.Visible.Contains(FileColumns.Ext);
            _layoutVersion++;
        }

        RowLayouts LayoutsFor(FileItem item)
        {
            if (!_rows.TryGetValue(item, out RowLayouts? r))
            {
                r = new RowLayouts();
                _rows.Add(item, r);
            }
            if (r.Version != _layoutVersion || !ReferenceEquals(r.Entry, item.Entry) || r.Marked != item.Marked) Build(r, item);
            r.Frame = _frame;
            return r;
        }

        void Build(RowLayouts r, FileItem item)
        {
            r.Entry = item.Entry;
            r.Marked = item.Marked;
            r.Version = _layoutVersion;
            if (r.Cells.Length != _slots.Length) r.Cells = new TextLayout?[_slots.Length];
            IBrush? fg = item.Marked ? MarkedForeground : Foreground;
            Typeface face = item.Marked ? _markedTypeface : _typeface;
            double fontSize = FontSize;
            for (int c = 0; c < _slots.Length; c++)
            {
                ColumnSlot slot = _slots[c];
                string text = FileColumns.CellText(item, slot.Id, _culture, _splitExt);
                if (text.Length == 0)
                {
                    r.Cells[c] = null;
                    continue;
                }
                double max = Math.Max(1, slot.Width - 2 * CellPadding - (slot.Id == FileColumns.Name ? IconSize + IconGap : 0));
                r.Cells[c] = new TextLayout(text, face, fontSize, fg,
                    textAlignment: FileColumns.IsRightAligned(slot.Id) ? TextAlignment.Right : TextAlignment.Left,
                    textWrapping: TextWrapping.NoWrap, textTrimming: TextTrimming.CharacterEllipsis, maxWidth: max);
            }
        }

        /// <summary>Behält nur die Layouts der eben gezeichneten Zeilen (der Speicher wächst nie über eine Bildschirmseite).</summary>
        void Prune()
        {
            foreach (KeyValuePair<FileItem, RowLayouts> kv in _rows)
                if (kv.Value.Frame != _frame) _stale.Add(kv.Key);
            foreach (FileItem k in _stale) _rows.Remove(k);
            _stale.Clear();
        }
    }
}
