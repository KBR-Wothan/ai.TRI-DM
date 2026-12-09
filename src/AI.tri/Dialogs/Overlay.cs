using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Überlagerung im Hauptfenster (Befehlspalette, Schnellsprung, Laufwerksmenü, Musterabfrage), gezeigt von <see cref="OverlayHost"/>.
    /// Das Ergebnis kommt über <see cref="Result"/> (null = abgebrochen). Esc bricht ab; Tab bleibt innerhalb der Überlagerung.
    /// </summary>
    public class Overlay : UserControl
    {
        // Fortsetzungen nie mitten im Tastenereignis, das die Überlagerung schließt
        readonly TaskCompletionSource<object?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Overlay()
        {
            KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
                Cancel();
                e.Handled = true;
            }, RoutingStrategies.Bubble);
        }

        /// <summary>Ergebnis der Überlagerung, sobald sie geschlossen ist; null = abgebrochen.</summary>
        public Task<object?> Result => _result.Task;

        public bool IsClosed => _result.Task.IsCompleted;

        public void Cancel() => Close(null);

        protected void Close(object? value) => _result.TrySetResult(value);

        /// <summary>Tastaturfokus beim Erscheinen, sichtbar wie per Tastatur.</summary>
        public virtual void FocusInitial() => Focus(NavigationMethod.Tab);
    }
}
