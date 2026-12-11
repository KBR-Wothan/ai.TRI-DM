using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Fläche über dem Hauptfenster (unter der Titelleiste) für höchstens eine <see cref="Overlay"/>. Solange eine offen ist, fängt die
    /// Fläche alle Klicks ab – ein Klick neben die Überlagerung bricht sie ab –, sonst ist sie durchlässig. Sie bleibt immer angeordnet,
    /// damit sich Überlagerungen an Panels ausrichten lassen, bevor sie erscheinen.
    /// </summary>
    public sealed class OverlayHost : Panel
    {
        public OverlayHost()
        {
            Background = Brushes.Transparent;
            IsHitTestVisible = false;
        }

        /// <summary>Die offene Überlagerung, sonst null.</summary>
        public Overlay? Current { get; private set; }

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
            Children.Add(overlay);
            IsHitTestVisible = true;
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
