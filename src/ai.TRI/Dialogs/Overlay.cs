using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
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
    /// Mit <see cref="InputGuard"/> ignoriert sie Eingaben kurz nach dem Erscheinen (Rückfragen, Löschen).
    /// </summary>
    public class Overlay : UserControl
    {
        static readonly TimeSpan MinPromptInputGuard = TimeSpan.FromMilliseconds(300);

        /// <summary>
        /// Sperre für Rückfragen der Aufträge und den Löschdialog: Die nächste Frage erscheint oft Millisekunden nach der vorigen, mit den
        /// Knöpfen an derselben Stelle – ein Doppelklick oder eine wiederholte Taste darf nicht eine Frage beantworten, die der Nutzer noch
        /// gar nicht gesehen hat. So lang wie die Doppelklickzeit des Systems (Windows-Einstellung, über Avalonia gelesen), mindestens 300 ms.
        /// </summary>
        public static TimeSpan PromptInputGuard => GuardFor(Application.Current?.PlatformSettings?.GetDoubleTapTime(PointerType.Mouse));

        /// <summary>Sperre zur Doppelklickzeit des Systems: diese, mindestens 300 ms (unbekannt: 300 ms).</summary>
        internal static TimeSpan GuardFor(TimeSpan? doubleClick)
            => doubleClick is { } d && d > MinPromptInputGuard ? d : MinPromptInputGuard;

        /// <summary>
        /// Dunkelt das Fenster dahinter ab (Dialoge). Leichte Auswahlen am Ort – Befehlspalette, Schnellsprung, Laufwerksmenü,
        /// Musterabfrage, Umbenennen in der Zeile, Hinweis „beschäftigt“ – lassen es hell.
        /// </summary>
        public virtual bool DimsBackground => true;

        /// <summary>Die Sperre dieser Überlagerung (für Tests).</summary>
        internal TimeSpan Guard => InputGuard;

        // Fortsetzungen nie mitten im Tastenereignis, das die Überlagerung schließt
        readonly TaskCompletionSource<object?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        long _shownAt;          // Zeitpunkt des Erscheinens (Stopwatch); 0 = noch nicht gezeigt
        bool _pressAccepted;    // der Mausdruck zum nächsten Loslassen kam nach der Sperre in dieser Überlagerung an

        public Overlay()
        {
            KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
            // Sperre zuerst (Tunnel, vor allen anderen Behandlern): behandelt = Knöpfe, Standardknopf und Zugriffstasten sehen nichts
            AddHandler(KeyDownEvent, SwallowWhileGuarded, RoutingStrategies.Tunnel);
            AddHandler(KeyUpEvent, SwallowWhileGuarded, RoutingStrategies.Tunnel);
            AddHandler(TextInputEvent, SwallowWhileGuarded, RoutingStrategies.Tunnel);
            AddHandler(PointerPressedEvent, (_, e) =>
            {
                if (InputGuard <= TimeSpan.Zero) return;
                if (!AcceptsInput) e.Handled = true;
                else _pressAccepted = true;
            }, RoutingStrategies.Tunnel);
            AddHandler(PointerReleasedEvent, (_, e) =>
            {
                if (InputGuard <= TimeSpan.Zero) return;
                // auch nach der Sperre: ein Loslassen, dessen Drücken vor dem Erscheinen (oder in der Sperre) lag, ist kein Klick hier
                if (!AcceptsInput || !_pressAccepted) e.Handled = true;
                _pressAccepted = false;
            }, RoutingStrategies.Tunnel);
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Handled || e.Key != Key.Escape) return;
                // Esc mit Umschalt-, Strg- oder Alt-Taste ist kein Abbrechen: verschluckt, ohne etwas zu tun – sonst klickte der
                // Wurzel-Handler eines Abbrechen-Knopfs (IsCancel) an RequestCancel (CanCancel, Sperre, Änderungen) vorbei
                if (e.KeyModifiers == KeyModifiers.None) RequestCancel();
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

        /// <summary>So lange nach dem Erscheinen werden Tasten, Text und Maus ignoriert; null/Zero = keine Sperre.</summary>
        protected TimeSpan InputGuard { get; set; }

        /// <summary>Die Sperre nach dem Erscheinen ist abgelaufen (ohne Sperre immer true).</summary>
        public bool AcceptsInput => InputGuard <= TimeSpan.Zero || (_shownAt != 0 && Stopwatch.GetElapsedTime(_shownAt) >= InputGuard);

        void SwallowWhileGuarded(object? sender, RoutedEventArgs e)
        {
            if (!AcceptsInput) e.Handled = true;
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _shownAt = Stopwatch.GetTimestamp();
            _pressAccepted = false;
        }

        /// <summary>Ergebnis der Überlagerung, sobald sie geschlossen ist; null = abgebrochen.</summary>
        public Task<object?> Result => _result.Task;

        public bool IsClosed => _result.Task.IsCompleted;

        /// <summary>Wurde von einer anderen Überlagerung verdrängt (nicht vom Nutzer abgebrochen).</summary>
        public bool WasDisplaced { get; private set; }

        /// <summary>Schließt ohne Ergebnis, immer (Programm).</summary>
        public void Cancel() => Close(null);

        /// <summary>Der Nutzer will abbrechen (Esc, Klick daneben): schließt, wenn <see cref="CanCancel"/> es erlaubt und die Sperre vorbei ist.</summary>
        public void RequestCancel()
        {
            if (CanCancel && AcceptsInput) Cancel();
        }

        /// <summary>
        /// Der Nutzer hat neben die Überlagerung geklickt (oder ihr Fenster über die Titelleiste geschlossen): ohne ungespeicherte Änderungen
        /// wie <see cref="RequestCancel"/>; mit ihnen bleibt sie offen und <paramref name="notify"/> (sowie <see cref="ShowUnsavedHint"/>) sagt,
        /// wie es weitergeht – Esc und „Abbrechen“ verwerfen weiter ohne Rückfrage. Liefert true, wenn sie offen bleibt.
        /// </summary>
        internal virtual bool DismissByPointer(Action<string>? notify)
        {
            if (IsClosed) return false;
            if (!AcceptsInput || !CanCancel || KeepsUnsavedChanges(notify)) return true;
            Cancel();
            return false;
        }

        /// <summary>
        /// Die eine Sperre „ungespeicherte Änderungen“ für Klick daneben (<see cref="DismissByPointer"/>) und das Schließen des eigenen Fensters
        /// über die Titelleiste (<see cref="OverlayWindow"/>): true, solange die offene Überlagerung Änderungen hat, die ein Schließen verwürfe –
        /// dann bleibt sie offen; den Hinweis (<paramref name="notify"/>, <see cref="ShowUnsavedHint"/>) gibt es nur, wenn der Nutzer jetzt
        /// abbrechen dürfte (Sperre nach dem Erscheinen vorbei, nicht beschäftigt).
        /// </summary>
        internal bool KeepsUnsavedChanges(Action<string>? notify)
        {
            if (IsClosed || !HasUnsavedChanges) return false;
            if (AcceptsInput && CanCancel)
            {
                string text = L.T("Ungespeicherte Änderungen – Esc verwirft sie.");
                notify?.Invoke(text);
                ShowUnsavedHint(text);
            }
            return true;
        }

        /// <summary>Hat die Überlagerung Änderungen gesammelt, die erst „OK“ übernimmt? Dann verwirft ein Klick daneben sie nicht.</summary>
        protected virtual bool HasUnsavedChanges => false;

        /// <summary>Für Tests: <see cref="HasUnsavedChanges"/>.</summary>
        internal bool HasUnsaved => HasUnsavedChanges;

        /// <summary>Zeigt den Hinweis zu ungespeicherten Änderungen in der Überlagerung selbst (z. B. in einem eigenen Fenster ohne Meldungszeile).</summary>
        protected virtual void ShowUnsavedHint(string text) { }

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
