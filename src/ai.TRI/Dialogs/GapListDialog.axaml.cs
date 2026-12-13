using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Die Lücken eines Suchergebnisses (Konzept 5.3, „ehrlich über Lücken“): je Grund eine Überschrift mit Zahl („Scan ohne Textebene (3)“),
    /// aufklappbar mit den vollen Pfaden; dazu die Hinweise zum ganzen Lauf (dann ist das Ergebnis unvollständig) und die Orte, an denen
    /// Everything anderes kannte und die deshalb selbst durchsucht wurden (S4-R28). Ein Schnappschuss beim Öffnen; ganz per Tastatur (Tab von
    /// Überschrift zu Überschrift, Leertaste klappt auf), Enter/Esc schließen.
    /// </summary>
    public partial class GapListDialog : Overlay
    {
        /// <summary>So viele Pfade zeigt ein aufgeklappter Grund höchstens; der Rest wird gezählt.</summary>
        const int MaxPaths = 2000;

        /// <summary>Das Ergebnis, wenn „Text erkennen“ gewählt wurde (der Aufrufer führt <c>search.recognize</c> aus, sobald der Dialog zu ist).</summary>
        public const string RecognizeRequested = @"recognize";

        readonly List<Expander> _sections = new();
        readonly List<IReadOnlyList<string>> _paths = new();
        readonly SearchSource? _source;
        readonly Func<SearchCommands.RecognizeOffer>? _offer;

        public GapListDialog()
        {
            InitializeComponent();
            CloseButton.Click += (_, _) => Cancel();
            RecognizeButton.Click += (_, _) =>
            {
                if (RecognizeButton.IsEnabled) Close(RecognizeRequested);
            };
        }

        /// <param name="offer">Was „Text erkennen“ jetzt anbietet (<see cref="SearchCommands.RecognizeFiles"/>, nur aus dem Speicher); null = ohne den Knopf.</param>
        public GapListDialog(SearchSource s, Func<SearchCommands.RecognizeOffer>? offer = null) : this()
        {
            ArgumentNullException.ThrowIfNull(s);
            _source = s;
            _offer = offer;
            AutomationProperties.SetName(this, L.T("Nicht durchsuchte Dateien"));
            SearchGaps gaps = s.Gaps;
            int count = gaps.Count;
            SummaryBlock.Text = count > 0 ? SearchForm.GapLine(count) : L.T("Alle Dateien wurden durchsucht.");
            IReadOnlyList<string> problems = gaps.Problems;
            ProblemsBlock.IsVisible = problems.Count > 0;
            ProblemsBlock.Text = problems.Count > 0 ? L.F("Ergebnis unvollständig: {0}", string.Join(@" · ", problems)) : null;
            IReadOnlyDictionary<GapReason, IReadOnlyList<string>> byReason = gaps.ByReason;
            foreach (GapReason r in Enum.GetValues<GapReason>())
                if (byReason.TryGetValue(r, out IReadOnlyList<string>? paths) && paths.Count > 0)
                    AddSection(SearchForm.ReasonText(r) + @" (" + paths.Count.ToString(Controls.FileColumns.Culture) + @")", paths);
            if (gaps.EverythingMismatch is { Count: > 0 } mismatch)
                AddSection(L.F("Everything kannte anders – selbst durchsucht ({0})", mismatch.Count), mismatch);
            RefreshRecognize();
        }

        /// <summary>
        /// „Text erkennen“: sichtbar, wenn das Ergebnis Scans ohne Textebene hat; bedienbar, wenn <c>search.recognize</c> es jetzt anbietet,
        /// sonst ausgegraut mit dem Grund darüber (Werkzeuge fehlen, kein Suchort, anderes Fenster pflegt den Index). Nur Speicher, kein
        /// Dateizugriff – auch aufgerufen, sobald die Werkzeugprüfung im Hintergrund fertig ist (aus dem UI-Thread).
        /// </summary>
        public void RefreshRecognize()
        {
            bool scans = _source != null && _offer != null
                && _source.Gaps.ByReason.TryGetValue(GapReason.NoTextLayer, out IReadOnlyList<string>? list) && list.Count > 0;
            RecognizeButton.IsVisible = scans;
            if (!scans)
            {
                RecognizeNote.IsVisible = false;
                return;
            }
            SearchCommands.RecognizeOffer offer = _offer!();
            RecognizeButton.IsEnabled = offer.Reason == null;
            string? note = offer.Reason ?? (offer.Outside > 0 ? L.F("{0} Dateien liegen in keinem Suchort und bleiben aus.", offer.Outside) : null);
            RecognizeNote.Text = note;
            RecognizeNote.IsVisible = note != null;
        }

        // für Tests
        internal Button RecognizeControl => RecognizeButton;
        internal string? RecognizeNoteText => RecognizeNote.IsVisible ? RecognizeNote.Text : null;

        // für Tests
        internal IReadOnlyList<Expander> Sections => _sections;
        internal IReadOnlyList<string> Headings => _sections.Select(x => x.Header as string ?? "").ToList();
        internal IReadOnlyList<string> PathsOf(int section) => _paths[section];

        public override void FocusInitial()
        {
            if (_sections.Count > 0) _sections[0].Focus(NavigationMethod.Tab);
            else CloseButton.Focus(NavigationMethod.Tab);
        }

        void AddSection(string heading, IReadOnlyList<string> paths)
        {
            var body = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var expander = new Expander
            {
                Header = heading,
                Content = body,
                IsExpanded = false,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetName(expander, heading);
            // die Pfade erst beim Aufklappen (es können viele sein)
            expander.PropertyChanged += (_, e) =>
            {
                if (e.Property != Expander.IsExpandedProperty || !expander.IsExpanded || body.Text != null) return;
                string text = string.Join(Environment.NewLine, paths.Take(MaxPaths));
                if (paths.Count > MaxPaths) text += Environment.NewLine + L.F("… und {0} weitere", paths.Count - MaxPaths);
                body.Text = text;
            };
            _sections.Add(expander);
            _paths.Add(paths);
            SectionsPanel.Children.Add(expander);
        }
    }
}
