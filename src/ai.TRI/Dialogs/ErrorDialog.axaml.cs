using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Fehler bei einer Datei eines Auftrags: Titel „{Auftrag}: Fehler“, Datei, Grund und – falls bekannt – „Verwendet von: …“.
    /// Wiederholen (Standard), Überspringen, Alle überspringen, Auftrag abbrechen; liefert die <see cref="ErrorAnswer"/>. Esc schließt ohne
    /// Antwort (der Auftrag wartet weiter).
    /// <para>
    /// Mit Erklär-Weg (nur bei eingerichteter Funktion „Fehler erklären“) gibt es „Erklären (KI)“: der Klick sendet (Rückfrage wie immer), der
    /// Knopf heißt während des Wartens „Warte auf die KI …“, und Esc bricht dann nur die Anfrage ab, nicht den Dialog. Ursache und Lösung stehen
    /// danach als Text unter dem Grund (schreibgeschützt, scrollbar, im Fokusweg). Die Antworten bleiben unverändert; der Auftrag wartet weiter.
    /// </para>
    /// </summary>
    public partial class ErrorDialog : Overlay
    {
        readonly Func<CancellationToken, Task<KiExplanation?>>? _explain;
        CancellationTokenSource? _explaining;   // läuft eine Anfrage (UI-Thread)

        public ErrorDialog()
        {
            InitializeComponent();
            InputGuard = PromptInputGuard;   // Doppelklick/wiederholte Taste trifft nie die nächste Frage
            Job = null!;
            RetryButton.Click += (_, _) => Close(ErrorAnswer.Retry);
            SkipButton.Click += (_, _) => Close(ErrorAnswer.Skip);
            SkipAllButton.Click += (_, _) => Close(ErrorAnswer.SkipAll);
            AbortButton.Click += (_, _) => Close(ErrorAnswer.Abort);
            ExplainButton.Click += async (_, _) => await ExplainAsync();
            // Esc während des Wartens: nur die Anfrage abbrechen (vor dem Schließen der Überlagerung, das beim Aufsteigen käme)
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || _explaining is not { } cts) return;
                cts.Cancel();
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
        }

        public ErrorDialog(Job job, ErrorInfo e) : this(job, e, null) { }

        /// <param name="job">Der Auftrag, der fragt.</param>
        /// <param name="e">Der Fehler.</param>
        /// <param name="explain">Erklär-Weg (sendet über die KI, liefert die geprüfte Erklärung oder null); null = kein Knopf.</param>
        public ErrorDialog(Job job, ErrorInfo e, Func<CancellationToken, Task<KiExplanation?>>? explain) : this()
        {
            Job = job;
            _explain = explain;
            string heading = L.F("{0}: Fehler", job.Title);
            HeadingText.Text = heading;
            AutomationProperties.SetName(this, heading);
            PathBlock.Text = e.Path;
            ReasonBlock.Text = e.Message;
            if (!string.IsNullOrEmpty(e.Detail))
            {
                DetailBlock.Text = e.Detail;
                DetailBlock.IsVisible = true;
            }
            if (e.LockedBy.Count > 0)
            {
                LockedByBlock.Text = L.F("Verwendet von: {0}", string.Join(", ", e.LockedBy));
                LockedByBlock.IsVisible = true;
            }
            ExplainButton.IsVisible = explain != null;
        }

        /// <summary>Der Auftrag, der fragt.</summary>
        internal Job Job { get; }

        // für Tests
        internal string Heading => HeadingText.Text ?? "";
        internal string PathText => PathBlock.Text ?? "";
        internal string LockedByText => LockedByBlock.Text ?? "";
        internal string DetailText => DetailBlock.IsVisible ? DetailBlock.Text ?? "" : "";
        internal bool LockedByVisible => LockedByBlock.IsVisible;
        internal string ExplanationText => ExplanationBox.Text ?? "";
        internal bool ExplanationVisible => ExplanationBox.IsVisible;

        public override void FocusInitial() => RetryButton.Focus(NavigationMethod.Tab);

        /// <summary>„Erklären (KI)“: eine Anfrage zur Zeit; das Ergebnis erscheint nur, solange der Dialog offen ist und nicht abgebrochen wurde.</summary>
        async Task ExplainAsync()
        {
            if (_explain is not { } explain || _explaining != null || IsClosed) return;
            var cts = new CancellationTokenSource();
            _explaining = cts;
            ExplainButton.Content = L.T("Warte auf die KI …");
            KiExplanation? result = null;
            string? failure = null;
            try
            {
                result = await explain(cts.Token);
            }
            catch (OperationCanceledException)
            {
                // Esc oder der Dialog ging zu: nichts zeigen
            }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme (etwa eine leere Meldung samt Pfad): der Klick startet ohne Aufrufer, ein Fehler wird zur Meldung, nie zum Absturz
                System.Diagnostics.Trace.TraceError(@"Fehler erklären: " + ex.GetType().Name);
                failure = L.F("Die Erklärung ist fehlgeschlagen: {0}", ex.GetType().Name);
            }
            finally
            {
                _explaining = null;
                ExplainButton.Content = L.T("_Erklären (KI)");
            }
            bool cancelled = cts.IsCancellationRequested;
            cts.Dispose();
            if (cancelled || IsClosed) return;
            if (failure != null)
            {
                ExplanationBox.Text = failure;
                ExplanationBox.IsVisible = true;
                ExplanationBox.Focus(NavigationMethod.Tab);
                return;
            }
            if (result == null) return;
            ExplanationBox.Text = L.F("Ursache: {0}", result.Cause) + "\n\n" + L.F("Lösung: {0}", result.Solution);
            ExplanationBox.IsVisible = true;
            ExplanationBox.Focus(NavigationMethod.Tab);   // vorgelesen und mit den Pfeiltasten blätterbar
        }

        /// <summary>Der Dialog verschwindet (beantwortet, Esc, verdrängt): eine laufende Anfrage wird abgebrochen.</summary>
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            _explaining?.Cancel();
        }
    }
}
