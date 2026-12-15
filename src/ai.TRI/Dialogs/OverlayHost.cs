using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Fläche über dem Hauptfenster (unter der Titelleiste) für höchstens eine <see cref="Overlay"/>. Solange eine offen ist, fängt die
    /// Fläche alle Klicks ab – ein Klick neben die Überlagerung bricht sie ab –, sonst ist sie durchlässig. Sie bleibt immer angeordnet,
    /// damit sich Überlagerungen an Panels ausrichten lassen, bevor sie erscheinen. Hinter einem Dialog (<see cref="Overlay.DimsBackground"/>)
    /// ist das Fenster abgedunkelt (<c>AitriOverlayDim</c>, folgt dem Thema), damit sofort erkennbar ist, was oben liegt; der Dialog
    /// blendet kurz ein (<see cref="FadeIn"/>).
    /// </summary>
    public sealed class OverlayHost : Panel
    {
        /// <summary>Dauer des Einblendens einer Überlagerung.</summary>
        public static readonly TimeSpan FadeIn = TimeSpan.FromMilliseconds(120);

        const string DimKey = @"AitriOverlayDim";

        IDisposable? _dim;

        public OverlayHost()
        {
            Background = Brushes.Transparent;
            IsHitTestVisible = false;
        }

        /// <summary>Ist das Fenster gerade abgedunkelt (für Tests)?</summary>
        internal bool IsDimmed => _dim != null;

        /// <summary>Abdunkeln an bzw. aus; die Farbe folgt dem Thema, auch wenn es bei offenem Dialog wechselt (Einstellungen).</summary>
        void Dim(bool on)
        {
            if (on == (_dim != null)) return;
            if (on) _dim = Bind(BackgroundProperty, this.GetResourceObservable(DimKey));
            else
            {
                _dim!.Dispose();
                _dim = null;
                Background = Brushes.Transparent;
            }
        }

        /// <summary>Die offene Überlagerung, sonst null.</summary>
        public Overlay? Current { get; private set; }

        /// <summary>Eine Überlagerung ist aufgegangen (das Hauptfenster sperrt solange seine Menüleiste).</summary>
        public event Action? Opened;

        /// <summary>Die Überlagerung ist zu und keine neue offen (das Hauptfenster gibt der Liste den Fokus zurück).</summary>
        public event Action? Closed;

        /// <summary>
        /// Zeigt die Überlagerung (eine schon offene wird verdrängt, siehe <see cref="Overlay.WasDisplaced"/>) und liefert ihr Ergebnis,
        /// sobald sie geschlossen ist.
        /// </summary>
        public async Task<object?> ShowAsync(Overlay overlay)
        {
            Current?.Displace();
            Current = overlay;
            Opened?.Invoke();
            overlay.Opacity = 0;
            overlay.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = FadeIn } };
            Children.Add(overlay);
            IsHitTestVisible = true;
            Dim(overlay.DimsBackground);
            overlay.Opacity = 1;
            UpdateLayout();   // Inhalt der Überlagerung anlegen, damit er den Fokus annehmen kann
            overlay.FocusInitial();
            if (!overlay.IsKeyboardFocusWithin)
                Dispatcher.UIThread.Post(() =>
                {
                    if (!overlay.IsClosed) overlay.FocusInitial();
                }, DispatcherPriority.Loaded);

            object? result = await overlay.Result;
            Children.Remove(overlay);
            if (!ReferenceEquals(Current, overlay)) return result;   // schon von einer neuen abgelöst
            Current = null;
            IsHitTestVisible = false;
            Dim(false);
            Closed?.Invoke();
            return result;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (Current == null || !ReferenceEquals(e.Source, this)) return;
            Current.DismissByPointer(Notice);
            e.Handled = true;
        }

        /// <summary>Meldung an den Nutzer (Meldungszeile des Hauptfensters), z. B. dass ein Klick daneben ungespeicherte Änderungen nicht verwirft.</summary>
        public Action<string>? Notice { get; set; }
    }
}
