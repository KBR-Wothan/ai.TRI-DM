using System;
using Aitri.Controls;
using Avalonia.Automation;
using Avalonia.Input;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Vor dem Start eines Auftrags: am Ziel fehlt Platz. „Trotzdem beginnen“ oder „Nicht beginnen“ (Standard); liefert true = beginnen.
    /// Ebenso jede andere Ja/Nein-Frage eines Auftrags vor dem Start (<see cref="JobQuestion"/>, z. B. die „zip-Bombe“ beim Entpacken) mit ihren
    /// Texten – Standard ist immer Nein. Esc schließt ohne Antwort (der Auftrag wartet weiter).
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
            Show(L.F("{0}: zu wenig Platz", job.Title), L.F("Am Ziel fehlen {0}. Trotzdem beginnen?", Format.Size(missingBytes, FileColumns.Culture)));
        }

        /// <summary>Eine Ja/Nein-Frage des Auftrags mit ihren Texten; Standard ist „Nein“.</summary>
        public LowSpaceDialog(Job job, JobQuestion q) : this()
        {
            Job = job;
            Show(q.Heading, q.Message);
            StartButton.Content = q.Yes;
            DontStartButton.Content = q.No;
            FooterBlock.Text = L.F("Eingabe: {0} · Esc: später antworten (der Auftrag wartet, siehe Auftragsanzeige)",
                q.No.Replace("_", "", StringComparison.Ordinal));
        }

        void Show(string heading, string message)
        {
            HeadingText.Text = heading;
            AutomationProperties.SetName(this, heading);
            MessageBlock.Text = message;
        }

        /// <summary>Der Auftrag, der fragt.</summary>
        internal Job Job { get; }

        // für Tests
        internal string Heading => HeadingText.Text ?? "";
        internal string Message => MessageBlock.Text ?? "";

        public override void FocusInitial() => DontStartButton.Focus(NavigationMethod.Tab);
    }
}
