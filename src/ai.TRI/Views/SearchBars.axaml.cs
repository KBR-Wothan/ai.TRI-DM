using System;
using System.Collections.Generic;
using Aitri.Controls;
using Avalonia.Controls;

namespace Aitri.Views
{
    /// <summary>
    /// Kopf- bzw. Lückenzeile eines Suchergebnisses (Konzept 5.3); das Panel hat zwei davon: über der Liste die Kopfzeile, darunter
    /// (<see cref="IsGapLine"/>) die Lückenzeile. Außerhalb eines Suchergebnisses unsichtbar.
    /// <list type="bullet">
    /// <item>Kopfzeile: „{Begriff} · {Ort} · {mit Index|ohne Index} · {Dauer} · {n} Treffer“ (<see cref="SearchForm.Header"/>); während des
    /// Laufs „sucht …“ und „Abbrechen“ (wie Esc: Gefundenes bleibt). Fertig, aber nicht vollständig – Hinweise zum Lauf, abgebrochen,
    /// gescheitert – steht „unvollständig“ dahinter; ein Teilergebnis gilt nie als vollständig. Kamen Namen über Everything, sagt sie das (S4-R28).</item>
    /// <item>Lückenzeile: „{0} Dateien nicht durchsucht“ (nur, wenn es Lücken gibt) und die Orte, an denen Everything anderes kannte und die
    /// selbst durchsucht wurden; ein Klick öffnet die Lückenliste (<see cref="GapsRequested"/>; per Tastatur über die Befehlspalette).</item>
    /// </list>
    /// Liest nur Zustand im Speicher (UI-Thread, billig bei jeder Änderung).
    /// </summary>
    public partial class SearchBars : UserControl
    {
        public SearchBars()
        {
            InitializeComponent();
            CancelButton.Click += (_, _) => CancelRequested?.Invoke();
            GapButton.Click += (_, _) => GapsRequested?.Invoke();
        }

        /// <summary>Diese Zeile ist die Lückenzeile (unter der Liste); sonst die Kopfzeile.</summary>
        public bool IsGapLine { get; set; }

        /// <summary>„Abbrechen“ in der Kopfzeile.</summary>
        public event Action? CancelRequested;

        /// <summary>Klick auf die Lückenzeile.</summary>
        public event Action? GapsRequested;

        // für Tests
        internal string HeadText => HeadLine.Text ?? "";
        internal string GapText => GapLine.Text ?? "";

        /// <summary>Zeigt den Stand des Tabs; ohne Suchergebnis unsichtbar.</summary>
        public void Show(PanelTab tab)
        {
            if (tab.List is not SearchSource s)
            {
                IsVisible = false;
                return;
            }
            bool running = tab.State is LoadState.Loading or LoadState.Slow;
            SearchGaps gaps = s.Gaps;
            if (IsGapLine)
            {
                var parts = new List<string>(2);
                int count = gaps.Count;
                if (count > 0) parts.Add(SearchForm.GapLine(count));
                if (gaps.EverythingMismatch is { Count: > 0 } mismatch) parts.Add(SearchForm.MismatchLine(mismatch));
                GapLine.Text = string.Join(@" · ", parts);
                GapBar.IsVisible = parts.Count > 0;
                IsVisible = parts.Count > 0;
                return;
            }
            bool incomplete = tab.Cancelled || s.LastRunCancelled || tab.IncompleteReason != null || tab.State == LoadState.Failed || gaps.Problems.Count > 0;
            HeadLine.Text = SearchForm.Header(s.Term, s.Query, s.UsedIndex, s.Elapsed, s.HitCount, running, incomplete, gaps.UsedEverything,
                FileColumns.Culture);
            CancelButton.IsVisible = running;
            HeadBar.IsVisible = true;
            IsVisible = true;
        }
    }
}
