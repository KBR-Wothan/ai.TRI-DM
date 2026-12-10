using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;

namespace Aitri.Viewer
{
    /// <summary>Zeilen für die <see cref="TextViewControl"/>. <see cref="Read"/> liest die Platte und läuft deshalb nie auf dem UI-Thread.</summary>
    public interface ILineSource
    {
        /// <summary>Bekannte Zeilen; wächst, solange ein Index läuft. Billig, ohne Plattenzugriff.</summary>
        long Count { get; }

        /// <summary>Die Zeilen ab <paramref name="first"/> (höchstens <paramref name="count"/>, weniger am Ende).</summary>
        IReadOnlyList<string> Read(long first, int count);
    }

    /// <summary>
    /// Schreibgeschützte Textansicht für beliebig große Dateien (Text- und Hex-Zeilen): zeichnet nur die sichtbaren Zeilen und holt sie im
    /// Hintergrund aus einer <see cref="ILineSource"/> (ein Block um die sichtbare Seite; ein älteres Ergebnis nach einem Wechsel der Quelle
    /// wird verworfen). Bildlauf mit ↑ ↓ Bild↑ Bild↓ Pos1 Ende (auch mit Strg), Mausrad und Bildlaufleiste, waagrecht mit ← → bzw.
    /// Umschalt+Mausrad; Zeilenumbruch (<see cref="Wrap"/>) bricht lange Zeilen an der Fensterbreite. Eine Zeile lässt sich hervorheben
    /// (Suchtreffer, das gesuchte Wort zusätzlich). Tabulatoren springen auf Vielfache von vier Zeichen, Steuerzeichen erscheinen als Leerzeichen.
    /// </summary>
    public sealed class TextViewControl : Control
    {
        const double Padding = 6;
        const int TabSize = 4, WheelLines = 3, HorizontalChars = 8;

        public static readonly StyledProperty<FontFamily> FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner<TextViewControl>();
        public static readonly StyledProperty<double> FontSizeProperty = TextElement.FontSizeProperty.AddOwner<TextViewControl>();
        public static readonly StyledProperty<IBrush?> ForegroundProperty =
            AvaloniaProperty.Register<TextViewControl, IBrush?>(nameof(Foreground), Brushes.Black);
        public static readonly StyledProperty<IBrush?> HighlightBrushProperty =
            AvaloniaProperty.Register<TextViewControl, IBrush?>(nameof(HighlightBrush), Brushes.LightSteelBlue);
        public static readonly StyledProperty<IBrush?> MatchBrushProperty =
            AvaloniaProperty.Register<TextViewControl, IBrush?>(nameof(MatchBrush), Brushes.Gold);

        readonly ScrollBar _scroll;
        readonly Dictionary<long, TextLayout> _layouts = new();   // Layouts der zuletzt gezeichneten Zeilen
        ILineSource? _source;
        int _version;                 // je Quelle; Ergebnisse einer älteren werden verworfen
        long _cacheFirst;
        IReadOnlyList<string> _cache = Array.Empty<string>();
        bool _fetching, _again;
        long _top, _highlight = -1;
        string? _highlightText;
        double _hOffset, _widest;
        bool _wrap, _syncingScroll, _styleReady;
        Size _arranged;
        Typeface _typeface;
        double _lineHeight = 18, _charWidth = 8, _layoutWidth = -1;

        static TextViewControl()
        {
            FocusableProperty.OverrideDefaultValue<TextViewControl>(true);
            AffectsRender<TextViewControl>(HighlightBrushProperty, MatchBrushProperty);
        }

        public TextViewControl()
        {
            ClipToBounds = true;
            FocusAdorner = null;
            _scroll = new ScrollBar { Orientation = Avalonia.Layout.Orientation.Vertical, SmallChange = 1, IsVisible = false };
            _scroll.ValueChanged += (_, e) =>
            {
                if (!_syncingScroll) SetTop((long)Math.Round(e.NewValue), fromScrollBar: true);
            };
            VisualChildren.Add(_scroll);
            LogicalChildren.Add(_scroll);
        }

        public FontFamily FontFamily { get => GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
        public double FontSize { get => GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
        public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
        /// <summary>Hintergrund der hervorgehobenen Zeile.</summary>
        public IBrush? HighlightBrush { get => GetValue(HighlightBrushProperty); set => SetValue(HighlightBrushProperty, value); }
        /// <summary>Hintergrund des gesuchten Worts in der hervorgehobenen Zeile.</summary>
        public IBrush? MatchBrush { get => GetValue(MatchBrushProperty); set => SetValue(MatchBrushProperty, value); }

        /// <summary>Die Zeile oben im Bild.</summary>
        public long TopLine => _top;

        /// <summary>Hervorgehobene Zeile; −1 = keine.</summary>
        public long HighlightLine => _highlight;

        /// <summary>Ein Lesefehler beim Holen der Zeilen (UI-Thread). Abbruch, Freigabe und „noch nicht indiziert“ zählen nicht.</summary>
        public event Action<Exception>? ReadFailed;

        /// <summary>Lange Zeilen an der Fensterbreite umbrechen (sonst waagrecht blättern).</summary>
        public bool Wrap
        {
            get => _wrap;
            set
            {
                if (_wrap == value) return;
                _wrap = value;
                _hOffset = 0;
                ClearLayouts();
                Refresh();
            }
        }

        /// <summary>Ganz sichtbare Zeilen ab <see cref="TopLine"/> (mindestens 1); mit Umbruch nach den schon geladenen Zeilen.</summary>
        public int PageLines
        {
            get
            {
                double height = Bounds.Height;
                if (height <= 0) return 1;
                EnsureStyle();
                if (!_wrap || _source == null) return Math.Max(1, (int)Math.Floor(height / _lineHeight));
                int lines = 0;
                double y = 0;
                for (long i = _top; i < _source.Count; i++)
                {
                    double h = CachedLine(i) is { } t ? Layout(i, t).Height : _lineHeight;
                    if (y + Math.Max(h, _lineHeight) > height) break;
                    y += Math.Max(h, _lineHeight);
                    lines++;
                }
                return Math.Max(1, lines);
            }
        }

        /// <summary>Neue Quelle (null = leer), oben bei <paramref name="top"/>; keine Hervorhebung.</summary>
        public void SetSource(ILineSource? source, long top = 0)
        {
            _source = source;
            _version++;
            _cache = Array.Empty<string>();
            _cacheFirst = 0;
            _fetching = _again = false;
            _top = Math.Max(0, top);
            _highlight = -1;
            _highlightText = null;
            _hOffset = _widest = 0;
            ClearLayouts();
            Refresh();
        }

        /// <summary>Die Zeilenzahl der Quelle kann sich geändert haben (Index läuft): Bildlauf anpassen, fehlende sichtbare Zeilen holen.</summary>
        public void Refresh()
        {
            _top = Math.Clamp(_top, 0, MaxTop);
            UpdateScrollBar();
            EnsureLines();
            InvalidateVisual();
        }

        /// <summary>Hebt die Zeile hervor (und darin <paramref name="text"/>) und blättert sie ins Bild.</summary>
        public void Highlight(long line, string? text)
        {
            _highlight = line;
            _highlightText = text;
            ScrollIntoView(line);
            InvalidateVisual();
        }

        /// <summary>Blättert so, dass die Zeile zu sehen ist (mit etwas Abstand nach oben), wenn sie es noch nicht ist.</summary>
        public void ScrollIntoView(long line)
        {
            int page = PageLines;
            if (line >= _top && line < _top + page) return;
            SetTop(line - Math.Min(3, page / 3));
        }

        /// <summary>Die geladenen Zeilen, die gerade ganz zu sehen sind (Rohtext, ohne Umwandlung der Tabulatoren); für Tests.</summary>
        internal IReadOnlyList<string> VisibleLines()
        {
            var lines = new List<string>();
            if (_source == null) return lines;
            long end = Math.Min(_source.Count, _top + PageLines);
            for (long i = _top; i < end; i++)
            {
                if (CachedLine(i) is not { } t) break;
                lines.Add(t);
            }
            return lines;
        }

        // ---- Zeilen holen ----

        long Count => _source?.Count ?? 0;

        long MaxTop => Math.Max(0, Count - (_wrap ? 1 : PageLines));

        string? CachedLine(long line)
        {
            long i = line - _cacheFirst;
            return i >= 0 && i < _cache.Count ? _cache[(int)i] : null;
        }

        /// <summary>Holt einen Block um die sichtbare Seite, wenn dort Zeilen fehlen – immer nur ein Lesevorgang zugleich.</summary>
        void EnsureLines()
        {
            if (_source is not { } src) return;
            EnsureStyle();
            long count = src.Count;
            int page = Math.Max(1, (int)Math.Ceiling(Math.Max(Bounds.Height, _lineHeight) / _lineHeight) + 1);
            long end = Math.Min(count, _top + page);
            if (end <= _top) return;
            if (_top >= _cacheFirst && end <= _cacheFirst + _cache.Count) return;
            if (_fetching)
            {
                _again = true;
                return;
            }
            long first = Math.Max(0, _top - page);
            int n = (int)Math.Min(3L * page, count - first);
            _ = FetchAsync(src, _version, first, n);
        }

        async Task FetchAsync(ILineSource src, int version, long first, int count)
        {
            _fetching = true;
            try
            {
                IReadOnlyList<string> lines = await Task.Run(() => src.Read(first, count));
                if (version != _version) return;
                _cacheFirst = first;
                _cache = lines;
                ClearLayouts();
                InvalidateVisual();
            }
            catch (Exception e) when (e is ObjectDisposedException or OperationCanceledException or InvalidOperationException)
            {
                // Quelle freigegeben oder Index neu angefangen: beim nächsten Abgleich wieder
            }
            catch (Exception e)
            {
                if (version == _version) ReadFailed?.Invoke(e);
                else Trace.WriteLine("Betrachter: Lesefehler einer alten Quelle: " + e.Message);
            }
            finally
            {
                if (version == _version)
                {
                    _fetching = false;
                    if (_again)
                    {
                        _again = false;
                        EnsureLines();
                    }
                }
            }
        }

        // ---- Bildlauf ----

        void SetTop(long top, bool fromScrollBar = false)
        {
            top = Math.Clamp(top, 0, MaxTop);
            if (top == _top) return;
            _top = top;
            if (!fromScrollBar) UpdateScrollBar();
            EnsureLines();
            InvalidateVisual();
        }

        void UpdateScrollBar()
        {
            _syncingScroll = true;
            try
            {
                long max = MaxTop;
                int page = _wrap ? 1 : PageLines;
                _scroll.Maximum = max;
                _scroll.ViewportSize = page;
                _scroll.LargeChange = Math.Max(1, page - 1);
                _scroll.Value = Math.Clamp(_top, 0, max);
                _scroll.IsVisible = max > 0;
            }
            finally { _syncingScroll = false; }
        }

        void ScrollHorizontal(double delta)
        {
            if (_wrap) return;
            double max = Math.Max(0, _widest - TextWidth + 2 * Padding);
            double next = Math.Clamp(_hOffset + delta, 0, max);
            if (next == _hOffset) return;
            _hOffset = next;
            InvalidateVisual();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled) return;
            KeyModifiers m = e.KeyModifiers & ~KeyModifiers.Control;
            if (m != KeyModifiers.None) return;
            int page = Math.Max(1, PageLines - 1);
            switch (e.Key)
            {
                case Key.Up: SetTop(_top - 1); break;
                case Key.Down: SetTop(_top + 1); break;
                case Key.PageUp: SetTop(_top - page); break;
                case Key.PageDown: SetTop(_top + page); break;
                case Key.Home: SetTop(0); break;
                case Key.End: SetTop(MaxTop); break;
                case Key.Left: ScrollHorizontal(-HorizontalChars * _charWidth); break;
                case Key.Right: ScrollHorizontal(HorizontalChars * _charWidth); break;
                default: return;
            }
            e.Handled = true;
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            if (e.Handled) return;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.Delta.X != 0)
                ScrollHorizontal(-(e.Delta.X != 0 ? e.Delta.X : e.Delta.Y) * HorizontalChars * _charWidth);
            else SetTop(_top - (long)Math.Round(e.Delta.Y * WheelLines));
            e.Handled = true;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            Focus(NavigationMethod.Pointer);
        }

        // ---- Anordnung und Zeichnen ----

        double TextWidth => Math.Max(1, Bounds.Width - (_scroll.IsVisible ? _scroll.DesiredSize.Width : 0));

        protected override Size MeasureOverride(Size availableSize)
        {
            _scroll.Measure(availableSize);
            double w = double.IsFinite(availableSize.Width) ? availableSize.Width : 400;
            double h = double.IsFinite(availableSize.Height) ? availableSize.Height : 300;
            return new Size(w, h);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double sw = Math.Max(_scroll.DesiredSize.Width, 0);
            _scroll.Arrange(new Rect(Math.Max(0, finalSize.Width - sw), 0, sw, finalSize.Height));
            if (finalSize != _arranged)
            {
                // neue Größe: Bildlauf und fehlende Zeilen danach abgleichen (nicht mitten in der Anordnung)
                _arranged = finalSize;
                Dispatcher.UIThread.Post(Refresh, DispatcherPriority.Render);
            }
            return finalSize;
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == FontFamilyProperty || change.Property == FontSizeProperty || change.Property == ForegroundProperty)
            {
                _styleReady = false;
                ClearLayouts();
                InvalidateVisual();
            }
        }

        void EnsureStyle()
        {
            if (_styleReady) return;
            _styleReady = true;
            _typeface = new Typeface(FontFamily, FontStyle.Normal, FontWeight.Normal, FontStretch.Normal);
            _lineHeight = Math.Max(8, Math.Ceiling(FontSize * 1.34));
            using var probe = new TextLayout("0000000000", _typeface, FontSize, Foreground, textWrapping: TextWrapping.NoWrap);
            _charWidth = probe.Width > 0 ? probe.Width / 10 : FontSize * 0.6;
        }

        void ClearLayouts()
        {
            _layouts.Clear();
            _layoutWidth = -1;
        }

        TextLayout Layout(long line, string raw)
        {
            double width = TextWidth;
            if (_wrap && width != _layoutWidth) ClearLayouts();
            if (_layouts.TryGetValue(line, out TextLayout? layout)) return layout;
            layout = new TextLayout(Display(raw), _typeface, FontSize, Foreground,
                textWrapping: _wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
                maxWidth: _wrap ? Math.Max(1, width - 2 * Padding) : double.PositiveInfinity,
                lineHeight: _lineHeight);
            _layouts[line] = layout;
            _layoutWidth = width;
            return layout;
        }

        public override void Render(DrawingContext ctx)
        {
            Size size = Bounds.Size;
            ctx.FillRectangle(Brushes.Transparent, new Rect(size));   // die ganze Fläche nimmt Mausereignisse an
            if (_source is not { } src || size.Width <= 0 || size.Height <= 0) return;
            EnsureStyle();
            double width = TextWidth, y = 0, x = Padding - (_wrap ? 0 : _hOffset);
            long count = src.Count;
            var drawn = new HashSet<long>();
            using (ctx.PushClip(new Rect(0, 0, width, size.Height)))
            {
                for (long line = _top; line < count && y < size.Height; line++)
                {
                    double h = _lineHeight;
                    if (CachedLine(line) is { } raw)
                    {
                        TextLayout layout = Layout(line, raw);
                        drawn.Add(line);
                        h = Math.Max(_lineHeight, layout.Height);
                        _widest = Math.Max(_widest, layout.WidthIncludingTrailingWhitespace);
                        if (line == _highlight)
                        {
                            if (HighlightBrush is { } hb) ctx.FillRectangle(hb, new Rect(0, y, width, h));
                            DrawMatch(ctx, layout, raw, x, y);
                        }
                        layout.Draw(ctx, new Point(x, y));
                    }
                    y += h;
                }
            }
            // nur die Layouts der gezeichneten Zeilen behalten (der Speicher wächst nie über eine Bildschirmseite)
            if (_layouts.Count > drawn.Count)
                foreach (long k in new List<long>(_layouts.Keys))
                    if (!drawn.Contains(k)) _layouts.Remove(k);
        }

        void DrawMatch(DrawingContext ctx, TextLayout layout, string raw, double x, double y)
        {
            if (_highlightText is not { Length: > 0 } text || MatchBrush is not { } brush) return;
            int at = Display(raw).IndexOf(text, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return;
            foreach (Rect r in layout.HitTestTextRange(at, text.Length)) ctx.FillRectangle(brush, r.Translate(new Vector(x, y)));
        }

        /// <summary>Tabulatoren auf Vielfache von <see cref="TabSize"/> Zeichen, Steuerzeichen als Leerzeichen.</summary>
        static string Display(string raw)
        {
            bool plain = true;
            foreach (char c in raw)
                if (c < ' ') { plain = false; break; }
            if (plain) return raw;
            var sb = new StringBuilder(raw.Length + 16);
            foreach (char c in raw)
            {
                if (c == '\t') sb.Append(' ', TabSize - sb.Length % TabSize);
                else sb.Append(c < ' ' ? ' ' : c);
            }
            return sb.ToString();
        }
    }
}
