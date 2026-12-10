using Aitri.Controls;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Rückfrage vor dem Rückgängigmachen (<see cref="IUiHost.ConfirmUndoAsync"/>): Titel der Aktion, Anzahl der Schritte, Zeit (lokal) und
    /// Herkunft. Ohne Probleme: „Rückgängig machen“ (Standard) und „Abbrechen“; liefert true = zurücknehmen. Fand die Vorprüfung Probleme,
    /// nennt der Dialog sie je Pfad und bietet nur „Schließen“ – zurückgenommen wird dann nichts. Eingaben in der ersten Doppelklickzeit
    /// (mindestens 300 ms) nach dem Erscheinen zählen nicht (<see cref="Overlay.PromptInputGuard"/>).
    /// </summary>
    public partial class UndoConfirmDialog : Overlay
    {
        Button _initial;

        public UndoConfirmDialog()
        {
            InitializeComponent();
            InputGuard = PromptInputGuard;   // ein doppeltes Strg+Z oder Enter bestätigt nie eine Frage, die noch niemand gesehen hat
            _initial = UndoButtonCtl;
            UndoButtonCtl.Click += (_, _) => Close(true);
            CloseButtonCtl.Click += (_, _) => Close(false);
        }

        public UndoConfirmDialog(UndoAction a, UndoCheck check) : this()
        {
            string heading = check.CanUndo ? L.T("Rückgängig machen") : L.T("Lässt sich nicht rückgängig machen");
            HeadingBlock.Text = heading;
            AutomationProperties.SetName(this, heading);
            TitleBlock.Text = a.Title;
            DetailBlock.Text = string.Join(" · ", Steps(a.Steps.Count), Format.Date(a.TimeUtc, FileColumns.Culture), UndoRecorder.DisplayOrigin(a.Origin));
            if (check.CanUndo) return;
            ProblemBlock.Text = string.Join("\n", check.Problems);
            ProblemPanel.IsVisible = true;
            UndoButtonCtl.IsVisible = false;
            UndoButtonCtl.IsDefault = false;
            CloseButtonCtl.Content = L.T("Schließen");
            CloseButtonCtl.IsDefault = true;
            _initial = CloseButtonCtl;
        }

        /// <summary>„1 Schritt“ / „{n} Schritte“ – Einzahl und Mehrzahl als eigene Texte (Ruling R27).</summary>
        internal static string Steps(int n) => n == 1 ? L.T("1 Schritt") : L.F("{0} Schritte", n);

        // für Tests
        internal string Heading => HeadingBlock.Text ?? "";
        internal string TitleText => TitleBlock.Text ?? "";
        internal string DetailText => DetailBlock.Text ?? "";
        internal bool ProblemsVisible => ProblemPanel.IsVisible;
        internal string ProblemsText => ProblemBlock.Text ?? "";
        internal Button UndoButton => UndoButtonCtl;
        internal Button CloseButton => CloseButtonCtl;

        public override void FocusInitial() => _initial.Focus(NavigationMethod.Tab);
    }
}
