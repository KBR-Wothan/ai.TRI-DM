using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Überlagerung im Hauptfenster (Befehlspalette, Schnellsprung, Laufwerksmenü, Musterabfrage, Dialoge der Dateioperationen), gezeigt
    /// von <see cref="OverlayHost"/>. Das Ergebnis kommt über <see cref="Result"/> (null = abgebrochen). Esc bricht ab (über
    /// <see cref="RequestCancel"/>, das eine beschäftigte Überlagerung ablehnen darf); Tab bleibt innerhalb der Überlagerung.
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
                RequestCancel();
                e.Handled = true;
            }, RoutingStrategies.Bubble);
            // Enter auf einem Kästchen: Standardknopf (wie überall Enter), nicht das Kästchen umschalten
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Handled || e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || e.Source is not CheckBox) return;
                if (DefaultButton() is not { } b) return;
                b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
        }

        /// <summary>Der sichtbare, bedienbare Standardknopf (IsDefault) der Überlagerung, falls es einen gibt.</summary>
        protected Button? DefaultButton()
            => this.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsDefault && b.IsEffectivelyVisible && b.IsEffectivelyEnabled);

        /// <summary>Ergebnis der Überlagerung, sobald sie geschlossen ist; null = abgebrochen.</summary>
        public Task<object?> Result => _result.Task;

        public bool IsClosed => _result.Task.IsCompleted;

        /// <summary>Wurde von einer anderen Überlagerung verdrängt (nicht vom Nutzer abgebrochen).</summary>
        public bool WasDisplaced { get; private set; }

        /// <summary>Schließt ohne Ergebnis, immer (Programm).</summary>
        public void Cancel() => Close(null);

        /// <summary>Der Nutzer will abbrechen (Esc, Klick daneben): schließt, wenn <see cref="CanCancel"/> es erlaubt.</summary>
        public void RequestCancel()
        {
            if (CanCancel) Cancel();
        }

        /// <summary>Eine neue Überlagerung nimmt den Platz ein.</summary>
        internal void Displace()
        {
            if (IsClosed) return;
            WasDisplaced = true;
            Cancel();
        }

        /// <summary>False, solange der Nutzer nicht abbrechen darf (z. B. während eine Änderung am Dateisystem läuft).</summary>
        protected virtual bool CanCancel => true;

        protected void Close(object? value) => _result.TrySetResult(value);

        /// <summary>Tastaturfokus beim Erscheinen, sichtbar wie per Tastatur.</summary>
        public virtual void FocusInitial() => Focus(NavigationMethod.Tab);
    }
}
