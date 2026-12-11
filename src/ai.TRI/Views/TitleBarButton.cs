using System;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Aitri.Views
{
    /// <summary>
    /// Knopf in der eigenen Titelleiste (Zahnrad, Info, Palettenfeld), nach dem Vorbild der Titelleistenknöpfe des ArchiveManagers: nimmt
    /// keinen Fokus (die Tastatur bleibt, wo sie war), gehört nicht zur Zieh-Fläche (Rolle <see cref="WindowDecorationsElementRole.User"/>:
    /// Avalonia reicht Klicks an ihn durch, statt das Fenster zu ziehen), beim Überfahren 10 % abgedunkelt, gedrückt 20 %. Ein Klick ist
    /// Drücken und Loslassen der linken Taste über dem Knopf. Was er tut, legt das Hauptfenster über <see cref="Click"/> fest.
    /// <para>
    /// Mit <see cref="Glyph"/> zeigt er ein Zeichen der Windows-Symbolschrift (Segoe Fluent Icons, sonst Segoe MDL2 Assets) in 14 px; fehlen
    /// beide (z. B. auf dem Mac), das Ersatzzeichen <see cref="Fallback"/> in der normalen Schrift. Ohne Glyph zeigt er seinen Inhalt (Child).
    /// </para>
    /// </summary>
    public sealed class TitleBarButton : Border
    {
        const double SymbolSize = 14;
        static readonly IBrush HoverBrush = new ImmutableSolidColorBrush(Color.FromArgb(26, 0, 0, 0));     // 10 % dunkler
        static readonly IBrush PressedBrush = new ImmutableSolidColorBrush(Color.FromArgb(51, 0, 0, 0));   // 20 % dunkler
        static readonly Lazy<FontFamily?> SymbolFont = new(FindSymbolFont);

        bool _pressed;
        string? _glyph, _fallback;

        public TitleBarButton()
        {
            Focusable = false;
            Background = Brushes.Transparent;   // auch die leere Fläche nimmt Klicks an
            WindowDecorationProperties.SetElementRole(this, WindowDecorationsElementRole.User);
        }

        /// <summary>Linke Taste über dem Knopf gedrückt und losgelassen.</summary>
        public event Action? Click;

        /// <summary>Zeichen der Symbolschrift, z. B. U+E713 (Zahnrad).</summary>
        public string? Glyph
        {
            get => _glyph;
            set
            {
                _glyph = value;
                ShowSymbol();
            }
        }

        /// <summary>Ersatzzeichen ohne Symbolschrift, z. B. ⚙.</summary>
        public string? Fallback
        {
            get => _fallback;
            set
            {
                _fallback = value;
                ShowSymbol();
            }
        }

        /// <summary>Das gezeigte Zeichen (aus der Symbolschrift oder der Ersatz).</summary>
        public string? Symbol { get; private set; }

        /// <summary>Gibt es eine der Symbolschriften (sonst gelten die Ersatzzeichen)?</summary>
        public static bool HasSymbolFont => SymbolFont.Value != null;

        void ShowSymbol()
        {
            if (_glyph == null) return;
            FontFamily? font = SymbolFont.Value;
            Symbol = font != null || _fallback == null ? _glyph : _fallback;
            var text = new TextBlock
            {
                Text = Symbol,
                FontSize = SymbolSize,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
            if (font != null) text.FontFamily = font;
            text.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable(@"AitriForeground"));
            Child = text;
        }

        static FontFamily? FindSymbolFont()
        {
            try
            {
                string[] installed = FontManager.Current.SystemFonts.Select(f => f.Name).ToArray();
                foreach (string name in new[] { @"Segoe Fluent Icons", @"Segoe MDL2 Assets" })
                    if (installed.Contains(name, StringComparer.OrdinalIgnoreCase)) return new FontFamily(name);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning(@"TitleBarButton: Schriften " + ex.GetType().Name);
            }
            return null;
        }

        // ---- Maus ----

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            _pressed = true;
            e.Pointer.Capture(this);
            e.Handled = true;
            UpdateBackground();
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (!_pressed || e.InitialPressMouseButton != MouseButton.Left) return;
            _pressed = false;
            e.Pointer.Capture(null);
            e.Handled = true;
            UpdateBackground();
            if (new Rect(Bounds.Size).Contains(e.GetPosition(this))) Click?.Invoke();
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            _pressed = false;
            UpdateBackground();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsPointerOverProperty) UpdateBackground();
        }

        void UpdateBackground() => Background = _pressed ? PressedBrush : IsPointerOver ? HoverBrush : Brushes.Transparent;
    }
}
