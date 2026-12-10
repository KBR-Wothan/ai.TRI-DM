using Avalonia.Automation;
using Avalonia.Input;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Fehler bei einer Datei eines Auftrags: Titel „{Auftrag}: Fehler“, Datei, Grund und – falls bekannt – „Verwendet von: …“.
    /// Wiederholen (Standard), Überspringen, Alle überspringen, Auftrag abbrechen; liefert die <see cref="ErrorAnswer"/>. Esc schließt ohne
    /// Antwort (der Auftrag wartet weiter).
    /// </summary>
    public partial class ErrorDialog : Overlay
    {
        public ErrorDialog()
        {
            InitializeComponent();
            InputGuard = PromptInputGuard;   // Doppelklick/wiederholte Taste trifft nie die nächste Frage
            Job = null!;
            RetryButton.Click += (_, _) => Close(ErrorAnswer.Retry);
            SkipButton.Click += (_, _) => Close(ErrorAnswer.Skip);
            SkipAllButton.Click += (_, _) => Close(ErrorAnswer.SkipAll);
            AbortButton.Click += (_, _) => Close(ErrorAnswer.Abort);
        }

        public ErrorDialog(Job job, ErrorInfo e) : this()
        {
            Job = job;
            string heading = L.F("{0}: Fehler", job.Title);
            HeadingText.Text = heading;
            AutomationProperties.SetName(this, heading);
            PathBlock.Text = e.Path;
            ReasonBlock.Text = e.Message;
            if (e.LockedBy.Count > 0)
            {
                LockedByBlock.Text = L.F("Verwendet von: {0}", string.Join(", ", e.LockedBy));
                LockedByBlock.IsVisible = true;
            }
        }

        /// <summary>Der Auftrag, der fragt.</summary>
        internal Job Job { get; }

        // für Tests
        internal string Heading => HeadingText.Text ?? "";
        internal string PathText => PathBlock.Text ?? "";
        internal string LockedByText => LockedByBlock.Text ?? "";
        internal bool LockedByVisible => LockedByBlock.IsVisible;

        public override void FocusInitial() => RetryButton.Focus(NavigationMethod.Tab);
    }
}
