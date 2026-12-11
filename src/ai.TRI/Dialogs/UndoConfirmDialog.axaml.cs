using System.Collections.Generic;
using System.Linq;
using Aitri.Controls;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Rückfrage vor dem Rückgängigmachen (<see cref="IUiHost.ConfirmUndoAsync"/>): Titel der Aktion, Anzahl der Schritte (bei einer teilweise
    /// zurückgenommenen Aktion: wie viele noch offen sind), Zeit (lokal) und Herkunft. Ohne Probleme: „Rückgängig machen“ (Standard) und
    /// „Abbrechen“, dazu die Hinweise der Vorprüfung (<see cref="UndoCheck.Notes"/>, höchstens <see cref="MaxNotes"/> Zeilen); liefert
    /// true = zurücknehmen. Hat Strg+Z neuere Aktionen übersprungen (<see cref="UndoCheck.Skipped"/>), ist „Abbrechen“ der Standard. Fand die Vorprüfung Probleme, nennt der Dialog sie je Pfad (höchstens
    /// <see cref="MaxProblems"/> Zeilen, dann „… und n weitere“) und bietet nur „Schließen“ – zurückgenommen wird dann nichts. Die Liste
    /// blättern ↑/↓, Bild↑/Bild↓, Pos1/Ende, während der Fokus auf „Schließen“ bleibt. Eingaben in der ersten Doppelklickzeit (mindestens
    /// 300 ms) nach dem Erscheinen zählen nicht (<see cref="Overlay.PromptInputGuard"/>).
    /// </summary>
    public partial class UndoConfirmDialog : Overlay
    {
        /// <summary>So viele Probleme nennt die Liste höchstens.</summary>
        public const int MaxProblems = 20;

        /// <summary>So viele Hinweise (z. B. Ordner, die samt Inhalt in den Papierkorb wandern) nennt die Rückfrage höchstens.</summary>
        public const int MaxNotes = 5;

        Button _initial;

        public UndoConfirmDialog()
        {
            InitializeComponent();
            InputGuard = PromptInputGuard;   // ein doppeltes Strg+Z oder Enter bestätigt nie eine Frage, die noch niemand gesehen hat
            _initial = UndoButtonCtl;
            UndoButtonCtl.Click += (_, _) => Close(true);
            CloseButtonCtl.Click += (_, _) => Close(false);
            AddHandler(KeyDownEvent, OnScrollKey, RoutingStrategies.Tunnel);
        }

        public UndoConfirmDialog(UndoAction a, UndoCheck check) : this()
        {
            string heading = check.CanUndo ? L.T("Rückgängig machen") : L.T("Lässt sich nicht rückgängig machen");
            HeadingBlock.Text = heading;
            AutomationProperties.SetName(this, heading);
            TitleBlock.Text = a.Title;
            DetailBlock.Text = string.Join(" · ", StepsText(a), Format.Date(a.TimeUtc, FileColumns.Culture), UndoRecorder.DisplayOrigin(a.Origin));
            if (check.CanUndo)
            {
                // ehrlich sagen, was mitgeht (ein Ordner ohne aufgezeichnete Zusammenfassung samt allem darin)
                NoteBlock.Text = Capped(check.Notes, MaxNotes);
                NoteBlock.IsVisible = check.Notes.Count > 0;
                if (check.Skipped > 0)
                {
                    // angeboten wird eine ältere Aktion als die neueste: ein gewohntes Strg+Z, Eingabe nimmt sie nicht unbemerkt zurück
                    UndoButtonCtl.IsDefault = false;
                    CloseButtonCtl.IsDefault = true;
                    _initial = CloseButtonCtl;
                }
                return;
            }
            ProblemBlock.Text = Capped(check.Problems, MaxProblems);
            ProblemPanel.IsVisible = true;
            UndoButtonCtl.IsVisible = false;
            UndoButtonCtl.IsDefault = false;
            CloseButtonCtl.Content = L.T("Schließen");
            CloseButtonCtl.IsDefault = true;
            _initial = CloseButtonCtl;
        }

        /// <summary>Höchstens <paramref name="max"/> Zeilen, dann „… und n weitere“ (Einzahl/Mehrzahl als eigene Texte, R27).</summary>
        static string Capped(IReadOnlyList<string> all, int max)
        {
            var lines = all.Take(max).ToList();
            int more = all.Count - max;
            if (more > 0) lines.Add(more == 1 ? L.T("… und 1 weiteres") : L.F("… und {0} weitere", more));
            return string.Join("\n", lines);
        }

        /// <summary>
        /// Schritte einer Aktion: „1 Schritt“ / „{n} Schritte“ (Einzahl und Mehrzahl als eigene Texte, Ruling R27); hat eine frühere Rücknahme
        /// schon Schritte zurückgenommen: „teilweise zurückgenommen – {offen} von {alle} Schritten offen“.
        /// </summary>
        internal static string StepsText(UndoAction a)
        {
            int total = a.Steps.Count, open = total - a.UndoneSteps.Count;
            if (open == total) return total == 1 ? L.T("1 Schritt") : L.F("{0} Schritte", total);
            return L.F("teilweise zurückgenommen – {0} von {1} Schritten offen", open, total);
        }

        /// <summary>Pfeile, Bild↑/↓, Pos1/Ende blättern die Problemliste (ein Knopf braucht diese Tasten nicht).</summary>
        void OnScrollKey(object? sender, KeyEventArgs e)
        {
            if (e.Handled || !ProblemPanel.IsVisible || e.KeyModifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Down: ProblemScroll.LineDown(); break;
                case Key.Up: ProblemScroll.LineUp(); break;
                case Key.PageDown: ProblemScroll.PageDown(); break;
                case Key.PageUp: ProblemScroll.PageUp(); break;
                case Key.Home: ProblemScroll.ScrollToHome(); break;
                case Key.End: ProblemScroll.ScrollToEnd(); break;
                default: return;
            }
            e.Handled = true;
        }

        // für Tests
        internal string Heading => HeadingBlock.Text ?? "";
        internal string TitleText => TitleBlock.Text ?? "";
        internal string DetailText => DetailBlock.Text ?? "";
        internal bool ProblemsVisible => ProblemPanel.IsVisible;
        internal string ProblemIntro => ProblemIntroBlock.Text ?? "";
        internal string ProblemsText => ProblemBlock.Text ?? "";
        internal bool NotesVisible => NoteBlock.IsVisible;
        internal string NotesText => NoteBlock.Text ?? "";
        internal ScrollViewer ProblemScroller => ProblemScroll;
        internal Button UndoButton => UndoButtonCtl;
        internal Button CloseButton => CloseButtonCtl;

        public override void FocusInitial() => _initial.Focus(NavigationMethod.Tab);
    }
}
