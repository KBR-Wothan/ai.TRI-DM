using Aitri.Controls;
using Avalonia.Automation;
using Avalonia.Input;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Vor dem Start eines Auftrags: am Ziel fehlt Platz. „Trotzdem beginnen“ oder „Nicht beginnen“ (Standard); liefert true = beginnen.
    /// Esc schließt ohne Antwort (der Auftrag wartet weiter).
    /// </summary>
    public partial class LowSpaceDialog : Overlay
    {
        public LowSpaceDialog()
        {
            InitializeComponent();
            InputGuard = PromptInputGuard;   // Doppelklick/wiederholte Taste trifft nie die nächste Frage
            Job = null!;
            StartButton.Click += (_, _) => Close(true);
            DontStartButton.Click += (_, _) => Close(false);
        }

        public LowSpaceDialog(Job job, long missingBytes) : this()
        {
            Job = job;
            string heading = L.F("{0}: zu wenig Platz", job.Title);
            HeadingText.Text = heading;
            AutomationProperties.SetName(this, heading);
            MessageBlock.Text = L.F("Am Ziel fehlen {0}. Trotzdem beginnen?", Format.Size(missingBytes, FileColumns.Culture));
        }

        /// <summary>Der Auftrag, der fragt.</summary>
        internal Job Job { get; }

        // für Tests
        internal string Heading => HeadingText.Text ?? "";

        public override void FocusInitial() => DontStartButton.Focus(NavigationMethod.Tab);
    }
}
