using System;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;

namespace Aitri.Controls
{
    /// <summary>
    /// Die Dateiliste eines Panels: selbst gezeichnet und virtualisiert – gezeichnet werden nur die sichtbaren Zeilen, ihre Textlayouts
    /// bleiben zwischengespeichert, solange die Zeile sichtbar und unverändert ist. Feste Zeilenhöhe (kompakt 20, normal 24; größer
    /// nur, wenn die Schrift es verlangt). Die Liste zeigt eine <see cref="DirectoryView"/>, ändert an ihr nur Cursor und Markierung
    /// (Tastatur und Maus) und weiß sonst nichts vom Dateisystem; wer die Ansicht von außen ändert, ruft danach <see cref="Refresh"/>.
    /// <para>
    /// Aufgeteilt: hier Eigenschaften, Bildlauf und Anordnung; Zeichnen in FileListControl.Render.cs; Tastatur und Maus in
    /// FileListControl.Input.cs. Alle übrigen Tasten (Enter, Rücktaste, Leertaste, Einfg, Buchstaben …) behandelt die Liste nicht –
    /// sie gehen über die Tastenweiterleitung des Hauptfensters an die Befehle.
    /// </para>
    /// </summary>
    public sealed partial class FileListControl : Control
    {
        public const double CompactRowHeight = 20, NormalRowHeight = 24;

        public static readonly StyledProperty<bool> IsActivePanelProperty =
            AvaloniaProperty.Register<FileListControl, bool>(nameof(IsActivePanel));
        public static readonly StyledProperty<bool> CompactProperty =
            AvaloniaProperty.Register<FileListControl, bool>(nameof(Compact));
        public static readonly StyledProperty<FontFamily> FontFamilyProperty =
            TextElement.FontFamilyProperty.AddOwner<FileListControl>();
        public static readonly StyledProperty<double> FontSizeProperty =
            TextElement.FontSizeProperty.AddOwner<FileListControl>();
        public static readonly StyledProperty<IBrush?> ForegroundProperty =
            AvaloniaProperty.Register<FileListControl, IBrush?>(nameof(Foreground), Brushes.Black);
        public static readonly StyledProperty<IBrush?> MutedForegroundProperty =
            AvaloniaProperty.Register<FileListControl, IBrush?>(nameof(MutedForeground), Brushes.Gray);
        public static readonly StyledProperty<string?> EmptyHintProperty =
            AvaloniaProperty.Register<FileListControl, string?>(nameof(EmptyHint));
        public static readonly StyledProperty<IBrush?> MarkedForegroundProperty =
            AvaloniaProperty.Register<FileListControl, IBrush?>(nameof(MarkedForeground), Brushes.Red);
        public static readonly StyledProperty<IBrush?> MarkedBackgroundProperty =
            AvaloniaProperty.Register<FileListControl, IBrush?>(nameof(MarkedBackground));
        public static readonly StyledProperty<IBrush?> MarkAccentForegroundProperty =
            AvaloniaProperty.Register<FileListControl, IBrush?>(nameof(MarkAccentForeground), Brushes.SteelBlue);
        public static readonly StyledProperty<IBrush?> MarkAccentBackgroundProperty =
            AvaloniaProperty.Register<FileListControl, IBrush?>(nameof(MarkAccentBackground));
        public static readonly StyledProperty<MarkStyle> MarkStyleProperty =
            AvaloniaProperty.Register<FileListControl, MarkStyle>(nameof(MarkStyle), MarkStyle.Accent);
        public static readonly StyledProperty<IBrush?> CursorBackgroundProperty =
            AvaloniaProperty.Register<FileListControl, IBrush?>(nameof(CursorBackground), Brushes.LightSteelBlue);
        public static readonly StyledProperty<IBrush?> CursorBorderBrushProperty =
            AvaloniaProperty.Register<FileListControl, IBrush?>(nameof(CursorBorderBrush), Brushes.SteelBlue);
        public static readonly StyledProperty<IBrush?> InactiveCursorBrushProperty =
            AvaloniaProperty.Register<FileListControl, IBrush?>(nameof(InactiveCursorBrush), Brushes.Gray);
        public static readonly StyledProperty<IBrush?> FolderIconBrushProperty =
            AvaloniaProperty.Register<FileListControl, IBrush?>(nameof(FolderIconBrush), Brushes.Goldenrod);
        public static readonly StyledProperty<IBrush?> PanelBackgroundProperty =
            AvaloniaProperty.Register<FileListControl, IBrush?>(nameof(PanelBackground));

        /// <summary>Bildlaufposition je Ansicht: ein Tab, zu dem man zurückwechselt, steht wieder da, wo er war.</summary>
        static readonly ConditionalWeakTable<DirectoryView, StrongBox<int>> TopOf = new();

        readonly ScrollBar _scroll;
        DirectoryView? _view;
        FileColumns _columns = new();
        IconCache? _icons;
        int _top;                     // erste sichtbare Zeile
        FileItem? _shownCurrent;      // Eintrag unter dem Cursor beim letzten Abgleich (Cursor von außen bewegt?)
        bool _ensurePending;          // Cursor sichtbar machen, sobald die Höhe bekannt ist
        bool _syncingScroll;
        Size _arranged;

        static FileListControl()
        {
            AffectsRender<FileListControl>(IsActivePanelProperty);
            FocusableProperty.OverrideDefaultValue<FileListControl>(true);
        }

        public FileListControl()
        {
            ClipToBounds = true;
            FocusAdorner = null;   // den Fokus zeigen Cursorzeile und Rahmen des aktiven Panels
            _scroll = new ScrollBar { Orientation = Avalonia.Layout.Orientation.Vertical, SmallChange = 1, IsVisible = false };
            _scroll.ValueChanged += (_, e) =>
            {
                if (_syncingScroll) return;
                SetTop((int)Math.Round(e.NewValue), fromScrollBar: true);
            };
            VisualChildren.Add(_scroll);
            LogicalChildren.Add(_scroll);
            _columns.Changed += OnColumnsChanged;
        }

        // ---- Eigenschaften ----

        /// <summary>Die gezeigte Ansicht. Beim Wechsel wird die Bildlaufposition der alten gemerkt und die der neuen wiederhergestellt.</summary>
        public DirectoryView? View
        {
            get => _view;
            set
            {
                if (ReferenceEquals(_view, value))
                {
                    Refresh();
                    return;
                }
                CancelClickRename();   // anderer Tab bzw. Ordner
                if (_view != null) TopOf.AddOrUpdate(_view, new StrongBox<int>(_top));
                _view = value;
                _top = value != null && TopOf.TryGetValue(value, out var box) ? box.Value : 0;
                _shownCurrent = null;
                InvalidateRows();
                Refresh();
            }
        }

        /// <summary>Panel ist aktiv: Cursorzeile gefüllt mit Rahmen in Akzentfarbe; sonst nur ein gedämpfter Rahmen.</summary>
        public bool IsActivePanel
        {
            get => GetValue(IsActivePanelProperty);
            set => SetValue(IsActivePanelProperty, value);
        }

        /// <summary>Kompakte Zeilen (20 statt 24).</summary>
        public bool Compact
        {
            get => GetValue(CompactProperty);
            set => SetValue(CompactProperty, value);
        }

        public FontFamily FontFamily
        {
            get => GetValue(FontFamilyProperty);
            set => SetValue(FontFamilyProperty, value);
        }

        public double FontSize
        {
            get => GetValue(FontSizeProperty);
            set => SetValue(FontSizeProperty, value);
        }

        public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
        /// <summary>Hinweis für eine Liste ohne Einträge (B9): gedämpft, mittig unter der letzten Zeile gezeichnet; kein Klickziel, ohne Wirkung auf Cursor und Auswahl.</summary>
        public string? EmptyHint { get => GetValue(EmptyHintProperty); set => SetValue(EmptyHintProperty, value); }
        public IBrush? MutedForeground { get => GetValue(MutedForegroundProperty); set => SetValue(MutedForegroundProperty, value); }
        public IBrush? MarkedForeground { get => GetValue(MarkedForegroundProperty); set => SetValue(MarkedForegroundProperty, value); }
        public IBrush? MarkedBackground { get => GetValue(MarkedBackgroundProperty); set => SetValue(MarkedBackgroundProperty, value); }
        /// <summary>Häkchen und Zeilengrund einer markierten Zeile in der Akzentdarstellung (der Grund ist durchscheinend: Cursor und Panelgrund bleiben darunter zu sehen).</summary>
        public IBrush? MarkAccentForeground { get => GetValue(MarkAccentForegroundProperty); set => SetValue(MarkAccentForegroundProperty, value); }
        public IBrush? MarkAccentBackground { get => GetValue(MarkAccentBackgroundProperty); set => SetValue(MarkAccentBackgroundProperty, value); }
        /// <summary>Akzentfarbe mit Häkchen (Vorgabe) oder rote Schrift mit Häkchen (<see cref="AppSettings.Mark"/>).</summary>
        public MarkStyle MarkStyle { get => GetValue(MarkStyleProperty); set => SetValue(MarkStyleProperty, value); }
        public IBrush? CursorBackground { get => GetValue(CursorBackgroundProperty); set => SetValue(CursorBackgroundProperty, value); }
        public IBrush? CursorBorderBrush { get => GetValue(CursorBorderBrushProperty); set => SetValue(CursorBorderBrushProperty, value); }
        public IBrush? InactiveCursorBrush { get => GetValue(InactiveCursorBrushProperty); set => SetValue(InactiveCursorBrushProperty, value); }
        public IBrush? FolderIconBrush { get => GetValue(FolderIconBrushProperty); set => SetValue(FolderIconBrushProperty, value); }
        /// <summary>Grund des Panels unter der (durchsichtigen) Liste: gegen ihn wird das Häkchen lesbar gehalten (<see cref="MarkContrast"/>).</summary>
        public IBrush? PanelBackground { get => GetValue(PanelBackgroundProperty); set => SetValue(PanelBackgroundProperty, value); }

        /// <summary>Spalten (gemeinsam mit dem Spaltenkopf und dem anderen Panel; Ordner- und Listen-Tabs haben je eigene).</summary>
        public FileColumns Columns
        {
            get => _columns;
            set
            {
                if (ReferenceEquals(_columns, value)) return;
                _columns.Changed -= OnColumnsChanged;
                _columns = value;
                _columns.Changed += OnColumnsChanged;
                _slotsWidth = -1;   // die Versionsnummer der anderen Spalten sagt nichts über diese: neu legen
                OnColumnsChanged();
            }
        }

        /// <summary>Symbole; null = nur neutrale Symbole.</summary>
        public IconCache? Icons
        {
            get => _icons;
            set
            {
                if (ReferenceEquals(_icons, value)) return;
                if (_icons != null) _icons.Loaded -= InvalidateVisual;
                _icons = value;
                if (_icons != null) _icons.Loaded += InvalidateVisual;
                InvalidateVisual();
            }
        }

        /// <summary>Ordner der Ansicht (für die Symbole der Einträge; in einer Liste hat jeder Eintrag seinen eigenen).</summary>
        public string? Folder { get; set; }

        /// <summary>
        /// Symbole vom System holen (Vorgabe). Aus: neutrale Symbole – im zip, dessen virtuelle Pfade es auf dem Datenträger nicht gibt und nie
        /// ans System gehen.
        /// </summary>
        public bool ShellIcons { get; set; } = true;

        /// <summary>Die gezeigte Liste hat Fundstellen: die Spalte „Fundstelle“ wird gelegt (sonst nicht, auch wenn sie gewählt ist).</summary>
        public bool ShowHits
        {
            get => _showHits;
            set
            {
                if (_showHits == value) return;
                _showHits = value;
                InvalidateRows();
                InvalidateVisual();
            }
        }

        bool _showHits;

        /// <summary>Die Einträge der Liste stehen in verschiedenen Ordnern: die Spalte „Ordner“ wird gelegt (die Ordneransicht eines zip nicht).</summary>
        public bool ShowFolders
        {
            get => _showFolders;
            set
            {
                if (_showFolders == value) return;
                _showFolders = value;
                InvalidateRows();
                InvalidateVisual();
            }
        }

        bool _showFolders = true;

        /// <summary>Doppelklick auf einen Eintrag (der Cursor steht dann darauf).</summary>
        public event Action<FileItem>? ItemActivated;

        /// <summary>Tastatur (Umschalt+Pfeile) oder Maus haben Markierungen geändert (die Statuszeile zählt neu).</summary>
        public event Action? MarksChanged;

        /// <summary>Der Cursor steht auf einem anderen Eintrag als beim letzten Abgleich (Tasten, Maus, Befehle, Neuladen).</summary>
        public event Action? CursorMoved;

        /// <summary>Höhe einer Zeile.</summary>
        public double RowHeight => Math.Max(Compact ? CompactRowHeight : NormalRowHeight, Math.Ceiling(FontSize * 1.34) + 2);

        /// <summary>Erste sichtbare Zeile.</summary>
        public int TopRow => _top;

        /// <summary>Zahl der vollständig sichtbaren Zeilen (mindestens 1).</summary>
        public int VisibleRows => Math.Max(1, (int)Math.Floor(Bounds.Height / RowHeight));

        int Count => _view?.Visible.Count ?? 0;

        int MaxTop => Math.Max(0, Count - VisibleRows);

        // ---- Abgleich und Bildlauf ----

        /// <summary>
        /// Nach einer Änderung der Ansicht von außen (Laden, Filter, Sortieren, Befehle): Bildlauf begrenzen, und wenn der Cursor auf einen
        /// anderen Eintrag gewechselt ist, ihn sichtbar machen; neu zeichnen.
        /// </summary>
        public void Refresh()
        {
            if (_view != null && !ReferenceEquals(_view.Current, _shownCurrent))
            {
                EnsureCursorVisible();
                return;
            }
            _top = Math.Clamp(_top, 0, MaxTop);
            UpdateScrollBar();
            InvalidateVisual();
        }

        /// <summary>Nach dem Wechsel in einen anderen Ordner: von oben, dann den Cursor sichtbar machen.</summary>
        public void ResetScroll()
        {
            CancelClickRename();
            _top = 0;
            _shownCurrent = null;
            Refresh();
        }

        /// <summary>Rollt so wenig wie nötig, damit die Cursorzeile ganz sichtbar ist.</summary>
        public void EnsureCursorVisible()
        {
            FileItem? current = _view?.Current;
            bool moved = !ReferenceEquals(current, _shownCurrent);
            _shownCurrent = current;
            if (moved)
            {
                CancelClickRename();   // anderer Eintrag (auch nach dem Neuladen: neue Einträge)
                CursorMoved?.Invoke();
            }
            if (_view == null) return;
            if (Bounds.Height <= 0)
            {
                _ensurePending = true;   // nach der ersten Anordnung
                InvalidateVisual();
                return;
            }
            int c = _view.Cursor, rows = VisibleRows;
            if (c < _top) _top = c;
            else if (c >= _top + rows) _top = c - rows + 1;
            _top = Math.Clamp(_top, 0, MaxTop);
            UpdateScrollBar();
            InvalidateVisual();
        }

        /// <summary>Rand einer Zeile in Koordinaten der Liste; null, wenn sie nicht sichtbar ist.</summary>
        public Rect? RowRect(int index)
        {
            double rh = RowHeight;
            if (index < _top || index >= Count || (index - _top) * rh >= Bounds.Height) return null;
            return new Rect(0, (index - _top) * rh, Bounds.Width, rh);
        }

        /// <summary>
        /// Rand des Namens einer Zeile (rechts vom Symbol, bis zum Ende der Namensspalte) in Koordinaten der Liste – dort liegt das Feld zum
        /// Umbenennen. Null, wenn die Zeile nicht sichtbar ist.
        /// </summary>
        public Rect? NameCellRect(int index)
        {
            if (RowRect(index) is not { } row) return null;
            EnsureSlots(Bounds.Width);
            foreach (ColumnSlot s in _slots)
            {
                if (s.Id != FileColumns.Name) continue;
                double x = s.X + CellPadding + NameInset - 4;   // das Feld hat selbst etwas Innenabstand
                return new Rect(x, row.Y, Math.Max(80, s.X + s.Width - x), row.Height);
            }
            return row;
        }

        void SetTop(int top, bool fromScrollBar = false)
        {
            top = Math.Clamp(top, 0, MaxTop);
            if (top == _top) return;
            CancelClickRename();   // gerollt (Rad, Leiste)
            _top = top;
            if (!fromScrollBar) UpdateScrollBar();
            InvalidateVisual();
        }

        void UpdateScrollBar()
        {
            _syncingScroll = true;
            try
            {
                int max = MaxTop, rows = VisibleRows;
                _scroll.Maximum = max;
                _scroll.ViewportSize = rows;
                _scroll.LargeChange = Math.Max(1, rows - 1);
                _scroll.Value = Math.Clamp(_top, 0, max);
                _scroll.IsVisible = max > 0;
            }
            finally { _syncingScroll = false; }
        }

        void OnColumnsChanged()
        {
            InvalidateRows();
            InvalidateVisual();
        }

        // ---- Anordnung ----

        protected override Size MeasureOverride(Size availableSize)
        {
            _scroll.Measure(availableSize);
            double h = double.IsFinite(availableSize.Height) ? availableSize.Height : RowHeight * 10;
            double w = double.IsFinite(availableSize.Width) ? availableSize.Width : 400;
            return new Size(w, h);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double sw = Math.Max(_scroll.DesiredSize.Width, 0);
            _scroll.Arrange(new Rect(Math.Max(0, finalSize.Width - sw), 0, sw, finalSize.Height));
            if (finalSize != _arranged)
            {
                // neue Höhe: Bildlauf und Leiste danach abgleichen (nicht mitten in der Anordnung)
                _arranged = finalSize;
                bool ensure = _ensurePending && finalSize.Height > 0;
                if (ensure) _ensurePending = false;
                Dispatcher.UIThread.Post(ensure ? EnsureCursorVisible : Refresh, DispatcherPriority.Render);
            }
            return finalSize;
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            AvaloniaProperty p = change.Property;
            if (p == EmptyHintProperty) InvalidateVisual();
            if (p == FontFamilyProperty || p == FontSizeProperty || p == CompactProperty || p == ForegroundProperty
                || p == MutedForegroundProperty || p == MarkedForegroundProperty || p == MarkedBackgroundProperty
                || p == MarkAccentForegroundProperty || p == MarkAccentBackgroundProperty || p == MarkStyleProperty
                || p == CursorBackgroundProperty || p == CursorBorderBrushProperty || p == InactiveCursorBrushProperty
                || p == FolderIconBrushProperty || p == PanelBackgroundProperty)
            {
                InvalidateStyle();
                if (p == FontSizeProperty || p == CompactProperty) Refresh();
                InvalidateVisual();
            }
        }
    }
}
