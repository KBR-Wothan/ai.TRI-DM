using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Aitri.Controls;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Was der Suchdialog außer dem Vorschlag braucht – alles aus dem Speicher, kein Dateisystem und keine Datenbank (F16): ob ein Ordner einen
    /// Index hat (Suchorte der Einstellungen), warum „Index anlegen“ hier nicht geht (null = geht, F20/M5), die markierten Ordner des aktiven
    /// Panels, die zuletzt benutzten Suchen, die Uhr und die Kultur für Größen und Datum.
    /// </summary>
    public sealed class SearchDialogContext
    {
        public Func<string, bool>? HasIndex { get; init; }
        public string? IndexWhyNot { get; init; }
        public IReadOnlyList<string> MarkedFolders { get; init; } = [];
        public IReadOnlyList<SearchQuery> Recent { get; init; } = [];
        public Func<DateTime> Now { get; init; } = () => DateTime.Now;
        public CultureInfo Culture { get; init; } = FileColumns.Culture;
    }

    /// <summary>
    /// Suchdialog (Alt+F7 / Cmd+F, Konzept 5.3): Enthält Text · Name (Muster, Teilwort, regulärer Ausdruck) · Größe von/bis · Geändert von/bis
    /// mit Zeitraum (heute, letzte 7 Tage, letzte 30 Tage, dieses Jahr) · Typ (alle, Dokumente, Ordner, eigene Endungen) · Attribute · Wo
    /// (aktueller Ordner mit Unterordnern = Vorgabe, alle Suchorte, markierte Ordner) · Index verwenden. Größe, Datum und Typ werden zu
    /// <see cref="FilterCriteria"/> (<see cref="SearchForm.Criteria"/>). Pfeil runter im Textfeld öffnet die zuletzt benutzten Suchen (Enter
    /// übernimmt alle Felder). Enter sucht (ungültige Angaben: rot mit Grund, der Dialog bleibt), Esc bricht ab; jedes Feld hat eine
    /// Zugriffstaste. Ohne Index für den aktuellen Ordner: Hinweis und „Index anlegen“ – danach sucht die Suche gleich ohne Index
    /// (<see cref="CreateIndex"/>). Ergebnis: die <see cref="SearchQuery"/>.
    /// </summary>
    public partial class SearchDialog : Overlay
    {
        readonly SearchDialogContext _ctx = new();
        string _folder = "";
        IReadOnlyList<string> _marked = [];
        IReadOnlyList<SearchQuery> _recent = [];
        bool _filling;

        public SearchDialog()
        {
            InitializeComponent();
            TextLabel.Target = ContainsInput;
            NameLabel.Target = NameInput;
            NameModeLabel.Target = NameModeInput;
            SizeFromLabel.Target = SizeFromInput;
            SizeToLabel.Target = SizeToInput;
            DateFromLabel.Target = DateFromInput;
            DateToLabel.Target = DateToInput;
            PeriodLabel.Target = PeriodInput;
            TypeLabel.Target = TypeInput;
            ExtensionsLabel.Target = ExtensionsInput;
            WhereLabel.Target = WhereInput;
            NameModeInput.ItemsSource = Items(L.T("Muster"), L.T("Teilwort"), L.T("Regulärer Ausdruck"));
            PeriodInput.ItemsSource = Items(L.T("beliebig"), L.T("heute"), L.T("letzte 7 Tage"), L.T("letzte 30 Tage"), L.T("dieses Jahr"));
            TypeInput.ItemsSource = Items(L.T("alle"), L.T("Dokumente (PDF/Word)"), L.T("Ordner"), L.T("eigene Endungen"));
            NameModeInput.SelectedIndex = 0;
            PeriodInput.SelectedIndex = 0;
            TypeInput.SelectedIndex = 0;
            FillWhere();
            SearchButton.Click += (_, _) => Accept(createIndex: false);
            CancelButton.Click += (_, _) => Cancel();
            CreateIndexButton.Click += (_, _) => Accept(createIndex: true);
            PeriodInput.SelectionChanged += (_, _) => ApplyPeriod();
            TypeInput.SelectionChanged += (_, _) => ExtensionsInput.IsEnabled = TypeInput.SelectedIndex == (int)SearchType.Extensions;
            WhereInput.SelectionChanged += (_, _) => UpdateNotice();
            RecentList.RowClicked += _ => ApplyRecent();
            ExtensionsInput.IsEnabled = false;
            // vor den Feldern: Liste der zuletzt benutzten Suchen, Enter sucht
            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            UpdateNotice();
        }

        public SearchDialog(SearchQuery proposal, SearchDialogContext context) : this()
        {
            ArgumentNullException.ThrowIfNull(proposal);
            _ctx = context ?? new SearchDialogContext();
            _folder = proposal.Folders.Count > 0 ? proposal.Folders[0] : "";
            _marked = _ctx.MarkedFolders;
            _recent = _ctx.Recent;
            AutomationProperties.SetName(this, L.T("Suchen"));
            FillWhere();
            Fill(proposal);
        }

        /// <summary>„Index anlegen“ wurde gewählt: die Oberfläche nimmt den aktuellen Ordner als Suchort auf; die Suche läuft ohne Index.</summary>
        public bool CreateIndex { get; private set; }

        // für Tests
        internal TextBox TextBox => ContainsInput;
        internal TextBox NameBox => NameInput;
        internal ComboBox NameModeBox => NameModeInput;
        internal TextBox SizeFromBox => SizeFromInput;
        internal TextBox SizeToBox => SizeToInput;
        internal TextBox DateFromBox => DateFromInput;
        internal TextBox DateToBox => DateToInput;
        internal ComboBox PeriodBox => PeriodInput;
        internal ComboBox TypeBox => TypeInput;
        internal TextBox ExtensionsBox => ExtensionsInput;
        internal CheckBox ReadOnlyBox => ReadOnlyInput;
        internal ComboBox WhereBox => WhereInput;
        internal CheckBox UseIndexBox => UseIndexInput;
        internal Control NoIndexNotice => NoIndexBorder;
        internal TextBlock NoIndexText => NoIndexBlock;
        internal TextBlock CreateIndexReason => CreateIndexWhy;
        internal string ErrorText => ErrorBlock.IsVisible ? ErrorBlock.Text ?? "" : "";

        public override void FocusInitial()
        {
            ContainsInput.Focus(NavigationMethod.Tab);
            ContainsInput.SelectAll();
        }

        static List<ComboBoxItem> Items(params string[] texts) => texts.Select(t => new ComboBoxItem { Content = t }).ToList();

        void FillWhere()
        {
            int selected = Math.Max(0, WhereInput.SelectedIndex);
            var marked = new ComboBoxItem
            {
                Content = _marked.Count > 0 ? L.F("markierte Ordner ({0})", _marked.Count) : L.T("markierte Ordner (keine markiert)"),
                IsEnabled = _marked.Count > 0,
            };
            WhereInput.ItemsSource = new List<ComboBoxItem>
            {
                new() { Content = L.T("aktueller Ordner mit Unterordnern") },
                new() { Content = L.T("alle Suchorte") },
                marked,
            };
            WhereInput.SelectedIndex = selected == (int)SearchWhere.MarkedFolders && _marked.Count == 0 ? 0 : selected;
        }

        /// <summary>Alle Felder aus einer Suche (Vorschlag oder zuletzt benutzte); „aktueller Ordner“ bleibt der Ordner dieses Dialogs.</summary>
        void Fill(SearchQuery q)
        {
            CultureInfo c = _ctx.Culture;
            _filling = true;
            try
            {
                ContainsInput.Text = q.Text;
                NameInput.Text = q.Name;
                NameModeInput.SelectedIndex = (int)q.NameMode;
                FilterCriteria? crit = q.Criteria;
                SizeFromInput.Text = crit?.MinBytes is { } min ? SearchForm.SizeText(min, c) : "";
                SizeToInput.Text = crit?.MaxBytes is { } max ? SearchForm.SizeText(max, c) : "";
                PeriodInput.SelectedIndex = 0;
                DateFromInput.Text = crit?.ModifiedFrom is { } from ? SearchForm.DayText(from, c) : "";
                DateToInput.Text = crit?.ModifiedTo is { } to ? SearchForm.DayText(to, c) : "";
                SearchType type = SearchForm.TypeOf(crit);
                TypeInput.SelectedIndex = (int)type;
                ExtensionsInput.Text = type == SearchType.Extensions ? SearchForm.ExtensionsText(crit) : "";
                ReadOnlyInput.IsChecked = q.AttributesSet.HasFlag(FileAttributes.ReadOnly);
                HiddenInput.IsChecked = q.AttributesSet.HasFlag(FileAttributes.Hidden);
                SystemInput.IsChecked = q.AttributesSet.HasFlag(FileAttributes.System);
                ArchiveInput.IsChecked = q.AttributesSet.HasFlag(FileAttributes.Archive);
                if (q.Where == SearchWhere.MarkedFolders && q.Folders.Count > 0)
                {
                    _marked = q.Folders;
                    FillWhere();
                }
                WhereInput.SelectedIndex = q.Where == SearchWhere.MarkedFolders && _marked.Count == 0 ? 0 : (int)q.Where;
                UseIndexInput.IsChecked = q.UseIndex;
            }
            finally { _filling = false; }
            ShowError(null);
            UpdateNotice();
        }

        /// <summary>Zeitraum gewählt: Von/Bis bis heute.</summary>
        void ApplyPeriod()
        {
            if (_filling || PeriodInput.SelectedIndex <= 0) return;
            (DateTime from, DateTime to) = SearchForm.Range((SearchPeriod)PeriodInput.SelectedIndex, _ctx.Now());
            DateFromInput.Text = SearchForm.DayText(from, _ctx.Culture);
            DateToInput.Text = SearchForm.DayText(to, _ctx.Culture);
        }

        SearchWhere Where => WhereInput.SelectedIndex is >= 0 and <= 2 ? (SearchWhere)WhereInput.SelectedIndex : SearchWhere.CurrentFolder;

        /// <summary>Hinweis „kein Index“ nur für den aktuellen Ordner; „Index anlegen“ nur, wo das Fenster den Index pflegt (sonst der Grund).</summary>
        void UpdateNotice()
        {
            bool noIndex = Where == SearchWhere.CurrentFolder && _folder.Length > 0 && _ctx.HasIndex?.Invoke(_folder) != true;
            NoIndexBorder.IsVisible = noIndex;
            CreateIndexButton.IsEnabled = _ctx.IndexWhyNot == null;
            CreateIndexWhy.Text = _ctx.IndexWhyNot;
            CreateIndexWhy.IsVisible = _ctx.IndexWhyNot != null;
        }

        // ---- Zuletzt benutzte Suchen ----

        void ShowRecent()
        {
            if (_recent.Count == 0) return;
            CultureInfo c = _ctx.Culture;
            RecentList.SetRows(_recent.Select(q => ((Control)new TextBlock
            {
                Text = SearchForm.Describe(q, c),
                TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            }, true)).ToList(), 0);
            RecentList.IsVisible = true;
        }

        void HideRecent() => RecentList.IsVisible = false;

        void ApplyRecent()
        {
            int i = RecentList.SelectedIndex;
            HideRecent();
            if (i >= 0 && i < _recent.Count) Fill(_recent[i]);
            ContainsInput.Focus(NavigationMethod.Tab);
            ContainsInput.CaretIndex = ContainsInput.Text?.Length ?? 0;
        }

        void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Handled || !AcceptsInput) return;
            bool none = e.KeyModifiers == KeyModifiers.None;
            if (RecentList.IsVisible)
            {
                switch (e.Key)
                {
                    case Key.Down when none: RecentList.Move(1); break;
                    case Key.Up when none: RecentList.Move(-1); break;
                    case Key.PageDown when none: RecentList.Page(1); break;
                    case Key.PageUp when none: RecentList.Page(-1); break;
                    case Key.Enter when none: ApplyRecent(); break;
                    case Key.Escape when none: HideRecent(); break;
                    default:
                        HideRecent();   // weitertippen: die Liste geht, die Taste wirkt normal
                        return;
                }
                e.Handled = true;
                return;
            }
            if (!none) return;
            if (e.Key == Key.Down && ReferenceEquals(e.Source, ContainsInput) && _recent.Count > 0)
            {
                ShowRecent();
                e.Handled = true;
                return;
            }
            // Enter sucht – in Textfeldern und auf einer geschlossenen Auswahl; ein Knopf mit Fokus löst sich selbst aus
            if (e.Key == Key.Enter && e.Source is Avalonia.Controls.TextBox or ComboBox { IsDropDownOpen: false })
            {
                Accept(createIndex: false);
                e.Handled = true;
            }
        }

        // ---- Übernehmen ----

        void Accept(bool createIndex)
        {
            if (BuildQuery() is not { } q) return;
            if (createIndex)
            {
                if (NoIndexBorder.IsVisible != true || _ctx.IndexWhyNot != null) return;
                q = q with { UseIndex = false };   // der Index entsteht erst: diese Suche läuft gleich ohne
            }
            CreateIndex = createIndex;
            Close(q);
        }

        /// <summary>Die Suche aus den Feldern; ungültige Größe, Datum oder regulärer Ausdruck: Meldung, null.</summary>
        SearchQuery? BuildQuery()
        {
            CultureInfo c = _ctx.Culture;
            if (!SearchForm.TryParseSize(SizeFromInput.Text, c, out long? min)) return Invalid(L.F("Größe nicht lesbar: {0}", SizeFromInput.Text ?? ""), SizeFromInput);
            if (!SearchForm.TryParseSize(SizeToInput.Text, c, out long? max)) return Invalid(L.F("Größe nicht lesbar: {0}", SizeToInput.Text ?? ""), SizeToInput);
            if (!SearchForm.TryParseDay(DateFromInput.Text, c, out DateTime? from)) return Invalid(L.F("Datum nicht lesbar: {0}", DateFromInput.Text ?? ""), DateFromInput);
            if (!SearchForm.TryParseDay(DateToInput.Text, c, out DateTime? to)) return Invalid(L.F("Datum nicht lesbar: {0}", DateToInput.Text ?? ""), DateToInput);
            var type = (SearchType)Math.Max(0, TypeInput.SelectedIndex);
            if (type == SearchType.Extensions && SearchForm.ParseExtensions(ExtensionsInput.Text).Count == 0)
                return Invalid(L.T("Bitte mindestens eine Endung angeben (z. B. txt; md)."), ExtensionsInput);
            FileAttributes attrs = 0;
            if (ReadOnlyInput.IsChecked == true) attrs |= FileAttributes.ReadOnly;
            if (HiddenInput.IsChecked == true) attrs |= FileAttributes.Hidden;
            if (SystemInput.IsChecked == true) attrs |= FileAttributes.System;
            if (ArchiveInput.IsChecked == true) attrs |= FileAttributes.Archive;
            SearchWhere where = Where;
            IReadOnlyList<string> folders = where switch
            {
                SearchWhere.CurrentFolder => [_folder],
                SearchWhere.MarkedFolders => _marked,
                _ => [],
            };
            var q = new SearchQuery((ContainsInput.Text ?? "").Trim(), (NameInput.Text ?? "").Trim(), (NameMode)Math.Max(0, NameModeInput.SelectedIndex),
                SearchForm.Criteria(min, max, from, to, type, ExtensionsInput.Text), attrs, where, folders, UseIndexInput.IsChecked == true);
            if (q.Validate() is { } problem) return Invalid(problem, NameInput);
            ShowError(null);
            return q;
        }

        SearchQuery? Invalid(string message, Control field)
        {
            ShowError(message);
            field.Focus(NavigationMethod.Tab);
            return null;
        }

        void ShowError(string? message)
        {
            ErrorBlock.Text = message;
            ErrorBlock.IsVisible = message != null;
        }
    }
}
