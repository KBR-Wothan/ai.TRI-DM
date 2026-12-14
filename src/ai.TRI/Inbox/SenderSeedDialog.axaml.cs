using System;
using System.Collections.Generic;
using System.Linq;
using Aitri.Dialogs;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Aitri.Inbox
{
    /// <summary>
    /// Erstbefüllung der Absenderliste aus dem Archiv (Konzept 5.6): je Gruppe ähnlicher Schreibweisen (<see cref="SenderSeeding.Groups"/>) eine
    /// Zeile mit Haken und Häufigkeit, vorbelegt mit der häufigsten Schreibweise als Kurzform. Klick auf den Haken oder Leertaste wählt die
    /// Gruppe an oder ab, „Alle an“/„Alle aus“ alle; die Kurzform lässt
    /// sich eintippen oder aus den Schreibweisen wählen. Ergebnis (Übernehmen, Eingabe): je angewählter Gruppe jede Schreibweise als Langform
    /// mit der Kurzform der Gruppe; null bei Esc/Abbrechen. Im Archiv wird nichts umbenannt. Ganz per Tastatur.
    /// </summary>
    public partial class SenderSeedDialog : Overlay
    {
        const string On = "☑", Off = "☐";

        IReadOnlyList<SenderGroup> _groups = [];
        readonly List<ListBoxItem> _items = new();
        readonly List<CheckBox> _checks = new();
        readonly List<TextBlock> _texts = new();
        bool[] _included = [];
        string[] _shorts = [];
        bool _updating;
        int _shown = -1;   // die Gruppe, deren Kurzform das Feld zeigt

        public SenderSeedDialog()
        {
            InitializeComponent();
            ShortLabel.Target = ShortBox;
            SpellingLabel.Target = SpellingBox;
            GroupList.SelectionChanged += (_, _) => ShowSelected();
            ShortBox.TextChanged += (_, _) =>
            {
                if (!_updating) PullShort();
            };
            SpellingBox.SelectionChanged += (_, _) =>
            {
                if (_updating || Selected() is not int i || SpellingBox.SelectedIndex < 0) return;
                ShortBox.Text = _groups[i].Spellings[SpellingBox.SelectedIndex].Spelling;
            };
            ApplyButton.Click += (_, _) => Apply();
            AllOnButton.Click += (_, _) => SetAll(true);
            AllOffButton.Click += (_, _) => SetAll(false);
            CancelButton.Click += (_, _) => Cancel();
            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        }

        /// <param name="groups">Die Gruppen aus dem Archivbestand (häufigste zuerst).</param>
        public SenderSeedDialog(IReadOnlyList<SenderGroup> groups) : this()
        {
            _groups = groups;
            _included = Enumerable.Repeat(true, groups.Count).ToArray();
            _shorts = groups.Select(g => g.Suggested).ToArray();
            for (int i = 0; i < groups.Count; i++)
            {
                int at = i;
                // der Haken nimmt den Fokus nicht: die Tastatur bleibt in der Liste (Leertaste schaltet dort)
                var check = new CheckBox { IsChecked = true, Focusable = false, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, MinWidth = 0 };
                Avalonia.Automation.AutomationProperties.SetName(check, L.T("Gruppe übernehmen"));
                check.IsCheckedChanged += (_, _) =>
                {
                    if (_updating) return;
                    _included[at] = check.IsChecked == true;
                    ShowRow(at);
                };
                var text = new TextBlock { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
                var row = new DockPanel();
                DockPanel.SetDock(check, Dock.Left);
                row.Children.Add(check);
                row.Children.Add(text);
                _checks.Add(check);
                _texts.Add(text);
                _items.Add(new ListBoxItem { Content = row });
                ShowRow(i);
            }
            GroupList.ItemsSource = _items;
            InfoBlock.Text = L.F("Im Archiv gefunden: {0} Schreibweisen von Absendern in {1} Gruppen. Ähnliche Schreibweisen sind zusammengefasst; die Kurzform gilt für alle in der Gruppe. Im Archiv wird nichts umbenannt.",
                groups.Sum(g => g.Spellings.Count), groups.Count);
            if (groups.Count > 0) GroupList.SelectedIndex = 0;
        }

        // für Tests
        internal IReadOnlyList<string> Rows => Enumerable.Range(0, _groups.Count).Select(i => (_included[i] ? On : Off) + " " + _texts[i].Text).ToList();

        internal void ClickCheck(int i) => _checks[i].IsChecked = !(_checks[i].IsChecked == true);

        /// <summary>Fokus auf die gewählte Gruppe; gibt es ihre Zeile noch nicht (vor dem ersten Anordnen), gleich danach.</summary>
        public override void FocusInitial()
        {
            if (FocusRow()) return;
            ApplyButton.Focus(NavigationMethod.Tab);
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!IsClosed && ApplyButton.IsFocused) FocusRow();
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        }

        bool FocusRow()
            => GroupList.SelectedIndex >= 0 && GroupList.ContainerFromIndex(GroupList.SelectedIndex) is { } row && row.Focus(NavigationMethod.Tab);

        int? Selected()
        {
            int i = GroupList.SelectedIndex;
            return i >= 0 && i < _groups.Count ? i : null;
        }

        /// <summary>Zeile einer Gruppe: an/ab, Kurzform ← Schreibweisen mit Zahl der Dateien.</summary>
        void ShowRow(int i)
        {
            string spellings = string.Join(", ", _groups[i].Spellings.Select(s => s.Spelling + " (" + s.Count.ToString(Controls.FileColumns.Culture) + ")"));
            _texts[i].Text = (_shorts[i].Length > 0 ? _shorts[i] : @"…") + " ← " + spellings;
            if (_checks[i].IsChecked != _included[i])
            {
                bool updating = _updating;
                _updating = true;
                try { _checks[i].IsChecked = _included[i]; }
                finally { _updating = updating; }
            }
            ShowCount();
        }

        /// <summary>Wie viele Gruppen „Übernehmen“ übernimmt.</summary>
        void ShowCount()
        {
            CountBlock.Text = L.F("Angehakt: {0} von {1} Gruppen – „Übernehmen“ übernimmt alle angehakten.", _included.Count(x => x), _groups.Count);
        }

        void SetAll(bool on)
        {
            for (int i = 0; i < _groups.Count; i++)
            {
                _included[i] = on;
                ShowRow(i);
            }
        }

        /// <summary>
        /// Die Kurzform aus dem Feld in die Gruppe, die es zeigt – direkt gelesen: TextChanged kommt erst über die Warteschlange des UI-Threads,
        /// ein eben getippter Text stünde sonst beim Übernehmen noch nicht darin.
        /// </summary>
        void PullShort()
        {
            if (_shown < 0 || _shown >= _groups.Count) return;
            string text = (ShortBox.Text ?? "").Trim();
            if (text == _shorts[_shown]) return;
            _shorts[_shown] = text;
            ShowRow(_shown);
        }

        /// <summary>Kurzform und Schreibweisen der gewählten Gruppe in die Felder.</summary>
        void ShowSelected()
        {
            if (Selected() is not int i) return;
            PullShort();   // was im Feld steht, gehört noch zur bisher gezeigten Gruppe
            _updating = true;
            try
            {
                _shown = i;
                ShortBox.Text = _shorts[i];
                SpellingBox.ItemsSource = _groups[i].Spellings.Select(s => L.F("{0} ({1})", s.Spelling, Format.Counts(s.Count, 0))).ToList();
                SpellingBox.SelectedIndex = -1;
            }
            finally { _updating = false; }
        }

        /// <summary>Leertaste in der Liste: Gruppe an/ab; Eingabe (außer auf Knöpfen und in der offenen Auswahl): übernehmen – die Liste schluckte sie sonst.</summary>
        void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Space && GroupList.IsKeyboardFocusWithin && Selected() is int i)
            {
                _included[i] = !_included[i];
                ShowRow(i);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && e.Source is not Button && !SpellingBox.IsDropDownOpen)
            {
                Apply();
                e.Handled = true;
            }
        }

        /// <summary>
        /// Ergänzt <paramref name="list"/> um die gewählten Einträge: nur Langformen, die es noch nicht gibt – vorhandene Einträge behalten ihre
        /// Kurzform. Ungültige (z. B. „=“ in einer Schreibweise aus dem Archiv) werden übergangen. Liefert die Zahlen für <see cref="Summary"/>.
        /// </summary>
        internal static (int Added, int Kept, int Skipped) AddNew(SenderList list, IEnumerable<(string Long, string Short)> chosen)
        {
            int added = 0, kept = 0, skipped = 0;
            foreach (var (longForm, shortForm) in chosen)
            {
                if (list.Entries.Any(e => SenderList.Same(e.Long, longForm)))
                {
                    kept++;
                    continue;
                }
                try
                {
                    list.Add(longForm, shortForm);
                    added++;
                }
                catch (ArgumentException)
                {
                    skipped++;
                }
            }
            return (added, kept, skipped);
        }

        /// <summary>„{n} Absender in die Liste übernommen.“ – mit vorhandenen und übergangenen, wenn es welche gab.</summary>
        internal static string Summary(int added, int kept, int skipped)
        {
            string text = L.F("{0} Absender in die Liste übernommen.", added);
            if (kept > 0) text += " " + L.F("{0} standen schon darin und bleiben, wie sie sind.", kept);
            if (skipped > 0) text += " " + L.F("{0} übergangen (als Absender ungültig).", skipped);
            return text;
        }

        /// <summary>Die angewählten Gruppen als Einträge; eine angewählte Gruppe ohne Kurzform wird erklärt, nicht übergangen.</summary>
        void Apply()
        {
            PullShort();
            var result = new List<(string Long, string Short)>();
            for (int i = 0; i < _groups.Count; i++)
            {
                if (!_included[i]) continue;
                if (_shorts[i].Length == 0)
                {
                    GroupList.SelectedIndex = i;
                    HintBlock.Text = L.T("Bitte eine Kurzform eingeben oder die Gruppe abwählen (Leertaste).");
                    HintBlock.Classes.Set(Dialogs.RenameRowView.ErrorClass, true);
                    ShortBox.Focus(NavigationMethod.Tab);
                    return;
                }
                foreach (var (spelling, _) in _groups[i].Spellings) result.Add((spelling, _shorts[i]));
            }
            Close(result);
        }
    }
}
