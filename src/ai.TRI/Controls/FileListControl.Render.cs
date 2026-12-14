using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;

namespace Aitri.Controls
{
    // Zeichnen der Dateiliste: nur die sichtbaren Zeilen; Textlayouts je Zeile zwischengespeichert (siehe RowLayouts).
    public sealed partial class FileListControl
    {
        // Häkchen-Spalte links in der Namensspalte (vor dem Symbol): immer reserviert, damit Namen beim Markieren nicht springen
        const double CellPadding = 6, IconSize = 16, IconGap = 4, CheckWidth = 14;
        /// <summary>Platz links in der Namensspalte vor dem Text: Häkchen, Symbol, Lücke (Zeichnen, Textbreite und Umbenennen-Feld rechnen alle damit).</summary>
        const double NameInset = CheckWidth + IconSize + IconGap;

        /// <summary>Die Textlayouts einer Zeile (je Spalte eins, null bei leerer Zelle) und wofür sie gebaut wurden.</summary>
        sealed class RowLayouts
        {
            public FileEntry? Entry;
            public string? Folder;   // Spalte „Ordner“ (Listen-Tabs: ändert sich, wenn der Eintrag nachgeführt wird)
            public bool Marked;
            public FolderSize? DirSize;   // Größenzelle eines Ordners: ändert sich, wenn sie berechnet wird
            public bool DirSizePending;
            public int Version = -1;
            public int Frame;
            public IBrush? Fg;
            public TextLayout?[] Cells = [];
            public string[] Texts = [];
        }

        static Geometry? s_folder, s_file, s_parent, s_check;

        static Geometry FolderGeometry => s_folder ??= Geometry.Parse("M1.5,3.5 L6,3.5 L7.5,5 L14.5,5 L14.5,13.5 L1.5,13.5 Z");
        static Geometry FileGeometry => s_file ??= Geometry.Parse("M3.5,1.5 L9.5,1.5 L12.5,4.5 L12.5,14.5 L3.5,14.5 Z M9.5,1.5 L9.5,4.5 L12.5,4.5");
        static Geometry CheckGeometry => s_check ??= Geometry.Parse("M3,7.5 L6,10.5 L11,4.5");
        static Geometry ParentGeometry => s_parent ??= Geometry.Parse("M8,2 L13,7.5 L9.5,7.5 L9.5,14 L6.5,14 L6.5,7.5 L3,7.5 Z");

        readonly Dictionary<FileItem, RowLayouts> _rows = new();
        readonly List<FileItem> _stale = new();
        int _layoutVersion, _frame;
        ColumnSlot[] _slots = [];
        double _slotsWidth = -1;
        int _slotsColumnsVersion = -1;
        bool _slotsHits, _slotsFolders = true;
        bool _splitExt;
        bool _styleReady;
        Typeface _typeface, _markedTypeface;
        IPen? _cursorPen, _inactivePen, _iconPen, _checkPen;
        IBrush? _markBackground;
        bool _markOverlay;           // Akzentdarstellung: der Zeilengrund ist durchscheinend und kommt über den Cursorgrund
        CheckInputs? _checkInputs;   // Akzentdarstellung: die Farben, aus denen das gezeichnete Häkchen zuletzt gerechnet wurde
        CultureInfo _culture = CultureInfo.InvariantCulture;

        /// <summary>Häkchen der Akzentdarstellung: seine Farbe aus dem Thema und die Gründe, auf denen es steht (Tönung mit ihrer Deckkraft).</summary>
        readonly record struct CheckInputs(Color Check, Color? Panel, Color? Tint, double TintAlpha, Color? Cursor);

        /// <summary>Wie oft gezeichnet wurde, und beim letzten Mal: Zeilen, neutrale Symbole, geladene Symbole (für Tests).</summary>
        internal int RenderCount { get; private set; }
        internal int RowsRendered { get; private set; }
        internal int NeutralIconsRendered { get; private set; }
        internal int BitmapIconsRendered { get; private set; }
        /// <summary>Beim letzten Zeichnen wurde der Hinweis für die leere Liste gezeichnet (für Tests).</summary>
        internal bool HintRendered { get; private set; }
        /// <summary>Beim letzten gezeichneten Hinweis: Zahl seiner Zeilen und ob eine davon gekürzt („…“) war (für Tests).</summary>
        internal int HintLines { get; private set; }
        internal bool HintTrimmed { get; private set; }
        /// <summary>Beim letzten Zeichnen: gezeichnete Häkchen und ihr Pinsel (für Tests).</summary>
        internal int ChecksRendered { get; private set; }
        internal IBrush? LastCheckBrush { get; private set; }
        /// <summary>Nur für Tests: wird gesetzt, dann hält das Zeichnen je Zeile die x-Stelle des Namenstexts fest.</summary>
        internal Dictionary<FileItem, double>? NameTextX;

        /// <summary>Pinsel des Textes der Zeile, wie zuletzt gebaut (null, wenn sie nicht gezeichnet wurde; für Tests).</summary>
        internal IBrush? RowTextBrush(FileItem item) => _rows.TryGetValue(item, out RowLayouts? r) ? r.Fg : null;

        /// <summary>Text der Zelle in der Spalte, wie zuletzt gezeichnet (null, wenn Zeile oder Spalte nicht gezeichnet wurde; für Tests).</summary>
        internal string? DrawnText(FileItem item, string columnId)
        {
            if (!_rows.TryGetValue(item, out RowLayouts? r) || r.Version != _layoutVersion) return null;
            int c = Array.FindIndex(_slots, s => s.Id == columnId);
            return c >= 0 && c < r.Texts.Length ? r.Texts[c] : null;
        }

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
            int rows = 0, neutral = 0, bitmaps = 0, checks = 0;
            HintRendered = false;
            DirectoryView? view = _view;
            Size size = Bounds.Size;
            // durchsichtiger Grund: die ganze Fläche nimmt Mausereignisse an, auch zwischen und unter den Zeilen
            ctx.FillRectangle(Brushes.Transparent, new Rect(size));
            if (view != null && size.Width > 0 && size.Height > 0)
            {
                EnsureStyle();
                if (_markOverlay) SyncAccentCheck();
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
                    // Reihenfolge: rot = Zeilengrund, dann Cursor darüber (wie bisher). Akzent = Cursorgrund, dann der durchscheinende
                    // Zeilengrund, zuletzt der Cursorrahmen: Markierung und Cursor bleiben beide zu erkennen. Text und Häkchen zuletzt.
                    var row = new Rect(0, y, size.Width, rh);
                    bool tint = item.Marked && _markBackground != null;
                    if (tint && !_markOverlay) ctx.FillRectangle(_markBackground!, row);
                    if (i == cursor)
                    {
                        var frame = new Rect(0.5, y + 0.5, Math.Max(0, size.Width - 1), Math.Max(0, rh - 1));
                        if (active)
                        {
                            bool over = tint && _markOverlay;
                            ctx.DrawRectangle(CursorBackground, over ? null : _cursorPen, frame);
                            if (over)
                            {
                                ctx.FillRectangle(_markBackground!, row);
                                ctx.DrawRectangle(null, _cursorPen, frame);
                            }
                        }
                        else
                        {
                            if (tint && _markOverlay) ctx.FillRectangle(_markBackground!, row);
                            ctx.DrawRectangle(null, _inactivePen, frame);
                        }
                    }
                    else if (tint && _markOverlay) ctx.FillRectangle(_markBackground!, row);

                    RowLayouts cells = LayoutsFor(item);
                    for (int c = 0; c < _slots.Length; c++)
                    {
                        ColumnSlot slot = _slots[c];
                        double x = slot.X + CellPadding;
                        if (slot.Id == FileColumns.Name)
                        {
                            // Häkchen-Spalte, dann das Symbol; der Name beginnt hinter beiden (NameInset, wie Textbreite und Umbenennen-Feld)
                            double iconX = x + CheckWidth, iy = y + (rh - IconSize) / 2;
                            if (item.Marked && _checkPen != null)
                            {
                                DrawGlyph(ctx, CheckGeometry, null, _checkPen, x, y + (rh - CheckWidth) / 2);
                                checks++;
                                LastCheckBrush = _checkPen.Brush;
                            }
                            if (item.IsParent) DrawGlyph(ctx, ParentGeometry, MutedForeground, null, iconX, iy);
                            // in einer Liste liegt jeder Eintrag in seinem eigenen Ordner
                            else if (ShellIcons && (item.Dir ?? folder) is { } dir && icons?.Get(dir, item, pixels) is { } image)
                            {
                                ctx.DrawImage(image, new Rect(iconX, iy, IconSize, IconSize));
                                bitmaps++;
                            }
                            else
                            {
                                if (item.Entry.IsDir) DrawGlyph(ctx, FolderGeometry, FolderIconBrush, _iconPen, iconX, iy);
                                else DrawGlyph(ctx, FileGeometry, null, _iconPen, iconX, iy);
                                neutral++;
                            }
                            x += NameInset;
                            if (NameTextX != null) NameTextX[item] = x;
                        }
                        if (cells.Cells[c] is { } text) text.Draw(ctx, new Point(x, y + (rh - text.Height) / 2));
                    }
                    rows++;
                }
                Prune();
                if (EmptyHint is { Length: > 0 } hint && MutedForeground != null)
                {
                    // eine Zeilenhöhe unter der letzten gezeichneten Zeile (unter ".."), mittig über die ganze Breite; im schmalen Panel bricht
                    // der Satz um (jede Zeile mittig) statt mit „…“ zu enden; eine Zeile steht mittig in der Zeilenhöhe, mehrere ab deren Oberkante
                    double hy = Math.Max(0, last - top + 1) * rh;
                    var layout = new TextLayout(hint, _typeface, FontSize, MutedForeground, textAlignment: TextAlignment.Center,
                        textWrapping: TextWrapping.Wrap, maxWidth: Math.Max(1, size.Width - 2 * CellPadding));
                    if (hy < size.Height)
                    {
                        layout.Draw(ctx, new Point(CellPadding, hy + Math.Max(0, (rh - layout.Height) / 2)));
                        HintRendered = true;
                        HintLines = layout.TextLines.Count;
                        HintTrimmed = layout.TextLines.Any(l => l.HasCollapsed);
                    }
                }
            }
            ChecksRendered = checks;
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
            bool accent = MarkStyle == MarkStyle.Accent;
            _markOverlay = accent;
            _markBackground = accent ? MarkAccentBackground : MarkedBackground;
            IBrush? check = accent ? MarkAccentForeground : MarkedForeground;
            _checkPen = check != null ? CheckPen(check) : null;
            _checkInputs = null;   // Akzent: SyncAccentCheck rechnet die Farbe beim Zeichnen
        }

        static Pen CheckPen(IBrush brush) => new(brush, 1.8, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

        /// <summary>
        /// Akzentdarstellung: das Häkchen in der Akzentfarbe des Themas, aber für jede Akzentfarbe lesbar (R7) – gegen Panelgrund, markierte
        /// Zeile und markierte Cursorzeile mindestens 3:1 (<see cref="MarkContrast"/>). Neu gerechnet, sobald sich eine dieser Farben ändert:
        /// ändert das System die Akzentfarbe, ändern sich die Farben der Pinsel, nicht die Eigenschaften der Liste.
        /// </summary>
        void SyncAccentCheck()
        {
            if (MarkAccentForeground is not ISolidColorBrush source) return;   // anderer Pinsel: so gezeichnet, wie er ist
            Color? panel = (PanelBackground as ISolidColorBrush)?.Color, cursor = (CursorBackground as ISolidColorBrush)?.Color;
            var tintBrush = MarkAccentBackground as ISolidColorBrush;
            double tintAlpha = tintBrush == null ? 0 : tintBrush.Opacity * tintBrush.Color.A / 255.0;
            var inputs = new CheckInputs(source.Color, panel, tintBrush?.Color, tintAlpha, cursor);
            if (_checkInputs == inputs) return;
            _checkInputs = inputs;
            var grounds = new List<Color>(3);
            if (panel is { } p)
            {
                grounds.Add(p);
                if (tintBrush != null)
                {
                    // markierte Zeile: Tönung über dem Panelgrund; markierte Cursorzeile: Tönung über dem Cursorgrund
                    Color tint = tintBrush.Color;
                    grounds.Add(MarkContrast.Over(tint, tintAlpha, p));
                    if (cursor is { } c) grounds.Add(MarkContrast.Over(tint, tintAlpha, MarkContrast.Over(c, c.A / 255.0, p)));
                }
            }
            Color readable = MarkContrast.Readable(source.Color, grounds);
            _checkPen = CheckPen(readable == source.Color ? source : new ImmutableSolidColorBrush(readable));
        }

        void EnsureSlots(double width)
        {
            bool hits = ShowHits, folders = ShowFolders;
            if (width == _slotsWidth && _columns.Version == _slotsColumnsVersion && hits == _slotsHits && folders == _slotsFolders) return;
            _slots = _columns.Layout(width, hits, folders);
            _slotsWidth = width;
            _slotsColumnsVersion = _columns.Version;
            _slotsHits = hits;
            _slotsFolders = folders;
            _splitExt = Array.Exists(_slots, s => s.Id == FileColumns.Ext);   // nach den gelegten Spalten: fällt "ext" weg, steht die Endung im Namen
            _layoutVersion++;
        }

        /// <summary>Die Spalten, wie sie für die jetzige Breite gelegt sind (für Tests).</summary>
        internal ColumnSlot[] Slots
        {
            get { EnsureSlots(Bounds.Width); return _slots; }
        }

        /// <summary>Ob die Namen ohne Endung gezeichnet werden, weil die Spalte "ext" tatsächlich gelegt ist (für Tests).</summary>
        internal bool SplitExt
        {
            get { EnsureSlots(Bounds.Width); return _splitExt; }
        }

        RowLayouts LayoutsFor(FileItem item)
        {
            if (!_rows.TryGetValue(item, out RowLayouts? r))
            {
                r = new RowLayouts();
                _rows.Add(item, r);
            }
            if (r.Version != _layoutVersion || !ReferenceEquals(r.Entry, item.Entry) || r.Marked != item.Marked
                || !ReferenceEquals(r.Folder, item.FolderText) || !ReferenceEquals(r.DirSize, item.DirSize) || r.DirSizePending != item.DirSizePending) Build(r, item);
            r.Frame = _frame;
            return r;
        }

        void Build(RowLayouts r, FileItem item)
        {
            r.Entry = item.Entry;
            r.Folder = item.FolderText;
            r.Marked = item.Marked;
            r.DirSize = item.DirSize;
            r.DirSizePending = item.DirSizePending;
            r.Version = _layoutVersion;
            if (r.Cells.Length != _slots.Length)
            {
                r.Cells = new TextLayout?[_slots.Length];
                r.Texts = new string[_slots.Length];
            }
            // Akzent: Schrift bleibt in der normalen Farbe (halbfett), nur das Häkchen und der Grund tragen die Akzentfarbe
            IBrush? fg = item.Marked && MarkStyle == MarkStyle.Red ? MarkedForeground : Foreground;
            r.Fg = fg;
            Typeface face = item.Marked ? _markedTypeface : _typeface;
            double fontSize = FontSize;
            for (int c = 0; c < _slots.Length; c++)
            {
                ColumnSlot slot = _slots[c];
                string text = FileColumns.CellText(item, slot.Id, _culture, _splitExt, slot.Compact);
                r.Texts[c] = text;
                if (text.Length == 0)
                {
                    r.Cells[c] = null;
                    continue;
                }
                double max = Math.Max(1, slot.Width - 2 * CellPadding - (slot.Id == FileColumns.Name ? NameInset : 0));
                r.Cells[c] = new TextLayout(text, face, fontSize, fg,
                    textAlignment: FileColumns.IsRightAligned(slot.Id) ? TextAlignment.Right : TextAlignment.Left,
                    textWrapping: TextWrapping.NoWrap, textTrimming: TextTrimming.CharacterEllipsis, maxWidth: max,
                    textStyleOverrides: slot.Id == FileColumns.Hit ? HitStyles(item, face, fontSize) : null);
            }
        }

        /// <summary>
        /// Spalte „Fundstelle“: der Hinweis vorn gedämpft, die Stellen des Suchbegriffs halbfett in der Akzentfarbe (<see cref="FileColumns.HitParts"/>).
        /// </summary>
        IReadOnlyList<ValueSpan<TextRunProperties>>? HitStyles(FileItem item, Typeface face, double fontSize)
        {
            if (FileColumns.HitParts(item) is not { } parts || (parts.NoteLength == 0 && parts.Marks.Count == 0)) return null;
            var spans = new List<ValueSpan<TextRunProperties>>(parts.Marks.Count + 1);
            if (parts.NoteLength > 0)
                spans.Add(new ValueSpan<TextRunProperties>(0, parts.NoteLength, new GenericTextRunProperties(face, fontSize, foregroundBrush: MutedForeground)));
            IBrush? accent = MarkAccentForeground ?? Foreground;
            foreach ((int start, int length) in parts.Marks)
                spans.Add(new ValueSpan<TextRunProperties>(start, length, new GenericTextRunProperties(_markedTypeface, fontSize, foregroundBrush: accent)));
            return spans;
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
