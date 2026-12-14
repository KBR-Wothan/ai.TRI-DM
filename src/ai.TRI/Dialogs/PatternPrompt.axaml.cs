using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Kleine Abfrage eines Dateimusters (Num+ markieren, Num− Markierung aufheben) oben in der Fenstermitte. Der Vorschlag ist markiert,
    /// Tippen ersetzt ihn; Enter liefert den Text, Esc bricht ab.
    /// <para>
    /// Muster aus Sprache – nur wenn die Funktion eingerichtet ist (<see cref="KiUi.IsAvailable"/>, folgt <see cref="KiUi.AvailabilityChanged"/>):
    /// „Beschreiben (KI)“ (Alt+B) zeigt ein Feld für die Beschreibung; Enter darin fragt die KI im Hintergrund (nur der Satz und Dateinamen des
    /// Panels, <see cref="PatternFromText"/>). Solange steht der Wartehinweis; Esc bricht nur die Anfrage ab, Weitertippen in einem der Felder
    /// ebenso (nichts Getipptes geht verloren, eine späte Antwort wird verworfen). Die geprüfte Antwort steht bearbeitbar im Musterfeld,
    /// darunter die Erklärung der KI und wie viele Dateien des Panels passen – live beim Bearbeiten. Markiert wird erst mit Enter im
    /// Musterfeld; eine unbrauchbare Antwort ändert nichts und steht als Meldung da.
    /// </para>
    /// </summary>
    public partial class PatternPrompt : Overlay
    {
        /// <summary>Leichte Auswahl am Ort: das Fenster bleibt hell.</summary>
        public override bool DimsBackground => false;

        const string ErrorClass = "error", MutedClass = "muted";

        readonly KiRequestRun _run = new();
        IReadOnlyList<string> _names = Array.Empty<string>();   // Dateinamen des Panels: Beispiele für die KI, Grundlage der Trefferzahl
        KiUi? _ki;
        bool _showHits;   // ein Muster der KI steht im Feld: Trefferzahl zeigen

        public PatternPrompt()
        {
            InitializeComponent();
            Pattern.AddHandler(KeyDownEvent, OnPatternKeyDown, RoutingStrategies.Tunnel);
            DescribeInput.AddHandler(KeyDownEvent, OnDescribeKeyDown, RoutingStrategies.Tunnel);
            AddHandler(KeyDownEvent, OnEscapeWhileWaiting, RoutingStrategies.Tunnel);
            DescribeToggle.IsCheckedChanged += (_, _) => OnToggle();
            DescribeInput.TextChanged += (_, _) => OnTyped(clearProblem: true);
            Pattern.TextChanged += (_, _) =>
            {
                OnTyped(clearProblem: false);
                UpdateHits();
            };
        }

        public PatternPrompt(string title, string initial) : this(title, initial, Array.Empty<string>(), null) { }

        /// <param name="names">Die Dateinamen im Panel (sichtbar, ohne Ordner): Beispiele für die KI und Grundlage der Trefferzahl.</param>
        /// <param name="ki">Die KI der Oberfläche; null = ohne KI.</param>
        public PatternPrompt(string title, string initial, IReadOnlyList<string> names, KiUi? ki) : this()
        {
            Heading.Text = title;
            AutomationProperties.SetName(this, title);
            Pattern.Text = initial;
            _names = names;
            _ki = ki;
            UpdateAvailability();
        }

        // für Tests
        internal string Title => Heading.Text ?? "";
        internal TextBox PatternBox => Pattern;
        internal bool IsWaiting => _run.IsRunning;
        internal string? NoteText => KiNote.IsVisible ? KiNote.Text : null;
        internal bool NoteIsError => KiNote.Classes.Contains(ErrorClass);
        internal string? HitsText => HitsBlock.IsVisible ? HitsBlock.Text : null;

        public override void FocusInitial()
        {
            Pattern.Focus(NavigationMethod.Tab);
            Pattern.SelectAll();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (_ki == null) return;
            _ki.AvailabilityChanged += UpdateAvailability;
            UpdateAvailability();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            if (_ki != null) _ki.AvailabilityChanged -= UpdateAvailability;
            _run.Cancel();   // geschlossen oder verdrängt: eine laufende Anfrage bricht ab
        }

        /// <summary>Den Umschalter gibt es nur mit eingerichteter Funktion; fällt sie weg, endet eine laufende Anfrage.</summary>
        void UpdateAvailability()
        {
            bool available = _ki?.IsAvailable(KiFeature.Pattern) == true;
            bool hadFocus = DescribeToggle.IsKeyboardFocusWithin || DescribeInput.IsKeyboardFocusWithin;
            DescribeToggle.IsVisible = available;
            DescribeInput.IsVisible = available && DescribeToggle.IsChecked == true;
            if (available) return;
            CancelKi();
            if (hadFocus) Pattern.Focus(NavigationMethod.Tab);
        }

        void OnToggle()
        {
            bool on = DescribeToggle.IsChecked == true && DescribeToggle.IsVisible;
            DescribeInput.IsVisible = on;
            if (on)
            {
                DescribeInput.Focus(NavigationMethod.Tab);
                return;
            }
            CancelKi();
            Pattern.Focus(NavigationMethod.Tab);
        }

        /// <summary>Getippt (Beschreibung oder Muster): eine laufende Anfrage gilt nicht mehr – ihre Antwort überschriebe das Getippte.</summary>
        void OnTyped(bool clearProblem)
        {
            if (_run.IsRunning) CancelKi();
            else if (clearProblem && NoteIsError) KiNote.IsVisible = false;
        }

        void CancelKi()
        {
            if (!_run.IsRunning) return;
            _run.Cancel();
            KiNote.IsVisible = false;
        }

        void OnPatternKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Enter) Close(Pattern.Text ?? "");
            else if (e.Key == Key.Escape) Cancel();
            else return;
            e.Handled = true;
        }

        void OnDescribeKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Enter) _ = DescribeAsync();
            else if (e.Key == Key.Escape) Cancel();
            else return;
            e.Handled = true;
        }

        /// <summary>Esc während des Wartens bricht nur die Anfrage ab, nicht die Abfrage (vor den Behandlern der Felder).</summary>
        void OnEscapeWhileWaiting(object? sender, KeyEventArgs e)
        {
            if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || !_run.IsRunning) return;
            CancelKi();
            e.Handled = true;
        }

        /// <summary>Fragt die KI nach einem Muster für die Beschreibung; danach Muster, Erklärung und Trefferzahl – oder die Meldung.</summary>
        async Task DescribeAsync()
        {
            string description = (DescribeInput.Text ?? "").Trim();
            if (_ki is not { } ki || description.Length == 0 || !ki.IsAvailable(KiFeature.Pattern)) return;
            KiRequest r = PatternFromText.BuildRequest(description, _names, allowRegex: false);
            ShowNote(L.T("Warte auf die KI … – Esc bricht ab"), error: false);
            string? failed = null;
            try
            {
                var (current, res) = await _run.RunAsync(ct => ki.SendAsync(r, ct, m => failed = m));
                if (!current || IsClosed) return;   // abgebrochen oder abgelöst: nichts mehr zeigen
                if (res?.Json is not { } json)
                {
                    if (failed != null) ShowNote(failed, error: true);
                    else KiNote.IsVisible = false;   // nicht gesendet (Rückfrage abgebrochen)
                    return;
                }
                PatternResult? p = PatternFromText.Parse(json, out string? problem, allowRegex: false);
                if (p == null) ShowNote(problem!, error: true);
                else Apply(p);
            }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: eine KI-Anfrage darf die Abfrage nie beenden; die Meldung nennt nur die Art des Fehlers
                Trace.TraceError(@"PatternPrompt: KI " + ex.GetType().Name);
                if (!IsClosed) ShowNote(L.F("Die KI-Anfrage ist gescheitert: {0}", ex.GetType().Name), error: true);
            }
        }

        /// <summary>Das Muster der KI ins Feld (bearbeitbar, Cursor am Ende), Erklärung und Trefferzahl darunter; ausgeführt wird nichts.</summary>
        void Apply(PatternResult p)
        {
            _showHits = true;
            Pattern.Text = p.Pattern;
            if (p.Explanation.Length > 0) ShowNote(p.Explanation, error: false);
            else KiNote.IsVisible = false;
            UpdateHits();
            Pattern.Focus(NavigationMethod.Tab);
            Pattern.SelectionStart = Pattern.SelectionEnd = Pattern.CaretIndex = p.Pattern.Length;
        }

        /// <summary>Wie viele Dateien des Panels zum Muster im Feld passen (nach einem Muster der KI, live).</summary>
        void UpdateHits()
        {
            HitsBlock.IsVisible = _showHits;
            if (!_showHits) return;
            string pattern = Pattern.Text ?? "";
            int hits = _names.Count(n => WildcardPattern.IsMatch(n, pattern));
            HitsBlock.Text = L.F("{0} von {1} Dateien im Panel passen", hits, _names.Count);
        }

        void ShowNote(string text, bool error)
        {
            KiNote.Text = text;
            KiNote.Classes.Set(ErrorClass, error);
            KiNote.Classes.Set(MutedClass, !error);
            KiNote.IsVisible = true;
        }
    }
}
