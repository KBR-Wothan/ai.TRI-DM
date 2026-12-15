using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Reports
{
    /// <summary>
    /// Die Bausteine des Formulars: Aufbau, Füllen aus einer Beschreibung (<see cref="Fill"/>) und Lesen in eine neue Beschreibung
    /// (<see cref="Pull"/>, ohne Nebenwirkung). Werte stehen im Formular wie in der Datei (Datum JJJJ-MM-TT), Zahlen in der Schreibweise der
    /// Ländereinstellung ohne Tausendertrennzeichen („2,5“ bei Dezimalkomma); eingegeben werden dürfen auch TT.MM.JJJJ und Zahlen mit Punkt oder
    /// Komma (bei Dezimalkomma auch mit Tausenderpunkten: „1.234“ = 1234, nicht „0.500“), Auswahlwerte auch mit ihrem angezeigten Namen.
    /// Unveränderte Filterwerte gehen beim Speichern genau so zurück, wie sie in der Datei standen. Zahlenfelder zeigen „(Zahl wie 1234,50)“.
    /// </summary>
    public sealed partial class OverviewEditorWindow
    {
        /// <summary>Eine Filterzeile: Feld · Vergleich · Wert(e) · Entfernen.</summary>
        sealed class FilterRow(ComboBox field, ComboBox op, TextBox value, TextBox value2, Button remove, Control panel)
        {
            public readonly ComboBox Field = field, Op = op;
            public readonly TextBox Value = value, Value2 = value2;
            public readonly Button Remove = remove;
            public readonly Control Panel = panel;
            /// <summary>
            /// Was <see cref="ShowValues"/> aus der Datei gezeigt hat (Feld, Vergleich, die beiden Texte, die Werte der Datei): solange davon nichts
            /// geändert ist, gibt <see cref="ValuesOf"/> die Werte der Datei unverändert zurück – Öffnen und Speichern ändert keinen Wert.
            /// </summary>
            public (string? Field, int Op, string Text, string Text2, List<string> Values)? Filled;
        }

        /// <summary>Eine Zeile mit einem Feld (Spalte der Liste) · Entfernen.</summary>
        sealed class ColumnRow(ComboBox field, Button remove, Control panel)
        {
            public readonly ComboBox Field = field;
            public readonly Button Remove = remove;
            public readonly Control Panel = panel;
        }

        /// <summary>Eine Kennzahl: Art · Feld · Entfernen.</summary>
        sealed class MeasureRow(ComboBox fn, ComboBox field, Button remove, Control panel)
        {
            public readonly ComboBox Fn = fn, Field = field;
            public readonly Button Remove = remove;
            public readonly Control Panel = panel;
        }

        /// <summary>Eine Sortierung: nach (Feld oder Kennzahl) · absteigend · Entfernen.</summary>
        sealed class SortRow(ComboBox by, CheckBox desc, Button remove, Control panel)
        {
            public readonly ComboBox By = by;
            public readonly CheckBox Desc = desc;
            public readonly Button Remove = remove;
            public readonly Control Panel = panel;
        }

        readonly IReadOnlyList<(string Key, string Name, OverviewField Field)> _fields;
        readonly TextBox _nameBox = new() { MaxLength = 200 };
        readonly TextBox _descBox = new() { TextWrapping = TextWrapping.Wrap, MaxLength = 2000 };
        readonly WrapPanel _typesPanel = new();
        readonly List<CheckBox> _typeBoxes = [];
        readonly TextBox _clientsBox = new() { PlaceholderText = L.T("durch Komma getrennt – leer: alle Mandanten") };
        readonly TextBox _fromBox = new() { Width = 130, PlaceholderText = L.T("JJJJ-MM-TT") };
        readonly TextBox _toBox = new() { Width = 130, PlaceholderText = L.T("JJJJ-MM-TT") };
        readonly TextBox _lastYearsBox = new() { Width = 60 };
        readonly StackPanel _filterRows = new() { Spacing = 4 };
        readonly List<FilterRow> _filters = [];
        readonly Button _addFilterButton = new() { Content = L.T("Filter hinzufügen") };
        readonly ComboBox _layoutBox = new() { MinWidth = 200 };
        readonly StackPanel _columnRows = new() { Spacing = 4 };
        readonly List<ColumnRow> _columns = [];
        readonly Button _addColumnButton = new() { Content = L.T("Spalte hinzufügen") };
        readonly ComboBox _group1Box = new(), _group2Box = new(), _columnsByBox = new();
        readonly StackPanel _measureRows = new() { Spacing = 4 };
        readonly List<MeasureRow> _measures = [];
        readonly Button _addMeasureButton = new() { Content = L.T("Kennzahl hinzufügen") };
        readonly StackPanel _sortRows = new() { Spacing = 4 };
        readonly List<SortRow> _sorts = [];
        readonly Button _addSortButton = new() { Content = L.T("Sortierung hinzufügen") };
        readonly CheckBox _totalsBox = new() { Content = L.T("Summen _zeigen") };
        readonly Label _typesLabel = Head(L.T("Beleg_typen (keiner angehakt: alle)"));
        readonly Label _filtersLabel = Head(L.T("_Filter (alle müssen gelten)"));
        readonly Label _columnsLabel = Head(L.T("Spalt_en"));
        readonly Label _groupLabel = Head(L.T("_Gruppierung"));
        readonly Label _measuresLabel = Head(L.T("_Kennzahlen"));
        readonly Label _sortLabel = Head(L.T("S_ortierung"));
        readonly StackPanel _columnsSection = new() { Spacing = 4 };
        readonly StackPanel _groupSection = new() { Spacing = 4 };
        readonly StackPanel _group2Row = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        readonly StackPanel _columnsByRow = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        readonly StackPanel _measuresSection = new() { Spacing = 4 };
        readonly TextBlock _nameErr = ErrorBlock(), _descErr = ErrorBlock(), _typesErr = ErrorBlock(), _periodErr = ErrorBlock(), _filtersErr = ErrorBlock(),
            _layoutErr = ErrorBlock(), _measuresErr = ErrorBlock(), _sortErr = ErrorBlock();
        int _format = OverviewDef.CurrentFormat;
        string _source = CustomOverviews.Source;
        bool _filling;

        // ---- für Tests ----

        internal TextBox NameBox => _nameBox;
        internal TextBox DescriptionBox => _descBox;
        internal IReadOnlyList<CheckBox> TypeBoxes => _typeBoxes;
        internal TextBox ClientsBox => _clientsBox;
        internal TextBox FromBox => _fromBox;
        internal TextBox ToBox => _toBox;
        internal TextBox LastYearsBox => _lastYearsBox;
        internal Button AddFilterButton => _addFilterButton;
        internal ComboBox LayoutBox => _layoutBox;
        internal Button AddColumnButton => _addColumnButton;
        internal ComboBox Group1Box => _group1Box;
        internal ComboBox Group2Box => _group2Box;
        internal ComboBox ColumnsByBox => _columnsByBox;
        internal Button AddMeasureButton => _addMeasureButton;
        internal Button AddSortButton => _addSortButton;
        internal CheckBox TotalsBox => _totalsBox;
        /// <summary>Je Filterzeile: Feld, Vergleich, Wert, zweiter Wert, Entfernen.</summary>
        internal IReadOnlyList<(ComboBox Field, ComboBox Op, TextBox Value, TextBox Value2, Button Remove)> FilterRows
            => [.. _filters.Select(f => (f.Field, f.Op, f.Value, f.Value2, f.Remove))];
        internal IReadOnlyList<(ComboBox Field, Button Remove)> ColumnRows => [.. _columns.Select(c => (c.Field, c.Remove))];
        internal IReadOnlyList<(ComboBox Fn, ComboBox Field, Button Remove)> MeasureRows => [.. _measures.Select(m => (m.Fn, m.Field, m.Remove))];
        internal IReadOnlyList<(ComboBox By, CheckBox Desc, Button Remove)> SortRows => [.. _sorts.Select(s => (s.By, s.Desc, s.Remove))];
        /// <summary>Die Fehler, die am Baustein stehen (Name, Beschreibung, Typen, Zeitraum, Filter, Darstellung, Kennzahlen, Sortierung).</summary>
        internal IReadOnlyDictionary<string, string> ErrorsAtBlocks => new Dictionary<string, string>
        {
            [@"name"] = _nameErr.Text ?? "", [@"description"] = _descErr.Text ?? "", [@"types"] = _typesErr.Text ?? "", [@"period"] = _periodErr.Text ?? "",
            [@"filters"] = _filtersErr.Text ?? "", [@"layout"] = _layoutErr.Text ?? "", [@"measures"] = _measuresErr.Text ?? "", [@"sort"] = _sortErr.Text ?? "",
        };
        /// <summary>Wählt im Auswahlfeld eines Felds den Schlüssel (Tests).</summary>
        internal static bool SelectField(ComboBox box, string key) => SelectTag(box, key);
        /// <summary>Der gewählte Schlüssel eines Feld-Auswahlfelds; null = keiner.</summary>
        internal static string? FieldOf(ComboBox box) => KeyOf(box);

        // ---------- Aufbau ----------

        static Label Head(string text) => new()
        {
            Content = text, FontWeight = FontWeight.SemiBold, Padding = new Thickness(0, 10, 0, 2), VerticalAlignment = VerticalAlignment.Center,
        };

        static Label Inline(string text, IInputElement target) => new() { Content = text, Target = target, VerticalAlignment = VerticalAlignment.Center };

        static TextBlock ErrorBlock() => new() { TextWrapping = TextWrapping.Wrap, Classes = { "error" }, IsVisible = false };

        static StackPanel Row(params Control[] children)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (Control c in children) p.Children.Add(c);
            return p;
        }

        /// <summary>
        /// Die Felder zur Auswahl: zuerst die abgeleiteten (wie in den eingebauten Übersichten), dann die der Belegdaten nach Namen. Gleiche
        /// Anzeigenamen werden unterschieden („Objekt (abgeleitet)“ und „Objekt (Belegdaten)“).
        /// </summary>
        static List<(string Key, string Name, OverviewField Field)> FieldChoices()
        {
            IReadOnlyList<OverviewField> all = OverviewFields.All;
            var dup = all.GroupBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key)
                .ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            string Shown(OverviewField f) => !dup.Contains(f.Name) ? f.Name : f.Derived ? L.F("{0} (abgeleitet)", f.Name) : L.F("{0} (Belegdaten)", f.Name);
            return [.. all.Where(f => f.Derived).Select(f => (f.Key, Shown(f), f))
                .Concat(all.Where(f => !f.Derived).Select(f => (f.Key, Shown(f), f)).OrderBy(x => x.Item2, StringComparer.CurrentCultureIgnoreCase))];
        }

        /// <summary>Auswahlfeld eines Felds; <paramref name="optional"/>: mit „(keines)“, <paramref name="byMeasure"/>: mit „nach der Kennzahl“.</summary>
        ComboBox FieldBox(string? key, string name, bool optional, bool byMeasure = false, bool numericOnly = false)
        {
            var box = new ComboBox();
            InitFieldBox(box, key, name, optional, byMeasure, numericOnly);
            return box;
        }

        void InitFieldBox(ComboBox box, string? key, string name, bool optional, bool byMeasure = false, bool numericOnly = false)
        {
            box.MinWidth = 210;
            box.MaxDropDownHeight = 420;
            AutomationProperties.SetName(box, name);
            if (optional) box.Items.Add(new ComboBoxItem { Content = L.T("(keines)"), Tag = "" });
            if (byMeasure) box.Items.Add(new ComboBoxItem { Content = L.T("nach der Kennzahl"), Tag = OverviewDef.ByMeasure });
            foreach ((string k, string n, OverviewField f) in _fields)
                if (!numericOnly || f.Kind is DocFieldKind.Amount or DocFieldKind.Number)
                    box.Items.Add(new ComboBoxItem { Content = n, Tag = k });
            SelectKey(box, key);
            box.SelectionChanged += (_, _) => Changed();
        }

        /// <summary>
        /// Wählt den Schlüssel; leer → „(keines)“ (bzw. das erste). Einen Schlüssel, den die Liste nicht hat (unbekannt oder unpassend),
        /// fügt es oben ein, damit nichts still verschwindet – die Prüfung meldet ihn.
        /// </summary>
        static void SelectKey(ComboBox box, string? key)
        {
            if (SelectTag(box, key ?? "")) return;
            if (string.IsNullOrEmpty(key))
            {
                box.SelectedIndex = box.Items.Count > 0 ? 0 : -1;
                return;
            }
            int at = box.Items.OfType<ComboBoxItem>().TakeWhile(i => i.Tag is string t && (t.Length == 0 || t == OverviewDef.ByMeasure)).Count();
            string text = OverviewFields.Get(key) is { } f ? f.Name : L.F("‚{0}‘ (unbekannt)", CustomOverviewsText(key));
            box.Items.Insert(at, new ComboBoxItem { Content = text, Tag = key });
            box.SelectedIndex = at;
        }

        /// <summary>Text aus einer Datei sicher zum Anzeigen: Steuer- und unsichtbare Zeichen als „?“.</summary>
        static string CustomOverviewsText(string s)
            => new([.. s.Take(60).Select(c => char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.Surrogate or UnicodeCategory.OtherNotAssigned ? '?' : c)]);

        static bool SelectTag(ComboBox box, object tag)
        {
            for (int i = 0; i < box.Items.Count; i++)
                if (box.Items[i] is ComboBoxItem { Tag: { } t } && t.Equals(tag))
                {
                    box.SelectedIndex = i;
                    return true;
                }
            return false;
        }

        static string? KeyOf(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag is string { Length: > 0 } k ? k : null;

        static int IntOf(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag is int i ? i : -1;

        /// <summary>Auswahlfeld einer Aufzählung (Darstellung, Vergleich, Kennzahl); ein unbekannter Wert aus der Datei erscheint als „unbekannt“.</summary>
        ComboBox EnumBox<T>(T value, string name, Func<T, string> text) where T : struct, Enum
        {
            var box = new ComboBox { MinWidth = 140 };
            AutomationProperties.SetName(box, name);
            foreach (T v in Enum.GetValues<T>()) box.Items.Add(new ComboBoxItem { Content = text(v), Tag = Convert.ToInt32(v, CultureInfo.InvariantCulture) });
            SelectEnum(box, value);
            box.SelectionChanged += (_, _) => Changed();
            return box;
        }

        static void SelectEnum<T>(ComboBox box, T value) where T : struct, Enum
        {
            int v = Convert.ToInt32(value, CultureInfo.InvariantCulture);
            if (SelectTag(box, v)) return;
            box.Items.Insert(0, new ComboBoxItem { Content = L.T("unbekannt"), Tag = v });
            box.SelectedIndex = 0;
        }

        static string LayoutName(OverviewLayout l) => l switch
        {
            OverviewLayout.List => L.T("Liste (eine Zeile je Beleg)"),
            OverviewLayout.Grouped => L.T("Gruppiert (bis zwei Ebenen)"),
            _ => L.T("Kreuztabelle"),
        };

        static string OpName(FilterOp op) => op switch
        {
            FilterOp.Eq => L.T("gleich"),
            FilterOp.Ne => L.T("ungleich"),
            FilterOp.Contains => L.T("enthält"),
            FilterOp.StartsWith => L.T("beginnt mit"),
            FilterOp.Gt => L.T("größer"),
            FilterOp.Lt => L.T("kleiner"),
            FilterOp.Between => L.T("zwischen"),
            FilterOp.Empty => L.T("leer"),
            FilterOp.NotEmpty => L.T("nicht leer"),
            _ => L.T("ist einer von"),
        };

        static string FnName(MeasureFn fn) => fn switch
        {
            MeasureFn.Count => L.T("Anzahl"),
            MeasureFn.Sum => L.T("Summe"),
            MeasureFn.Avg => L.T("Durchschnitt"),
            MeasureFn.Min => L.T("Minimum"),
            _ => L.T("Maximum"),
        };

        Control BuildForm()
        {
            var form = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 12, 0) };
            InitFieldBox(_group1Box, null, L.T("Gruppierung"), optional: true);
            InitFieldBox(_group2Box, null, L.T("Zweite Gruppe"), optional: true);
            InitFieldBox(_columnsByBox, null, L.T("Spalten nach"), optional: true);
            AutomationProperties.SetName(_nameBox, L.T("Name"));
            AutomationProperties.SetName(_descBox, L.T("Beschreibung"));
            AutomationProperties.SetName(_clientsBox, L.T("Mandanten"));
            AutomationProperties.SetName(_fromBox, L.T("Zeitraum von"));
            AutomationProperties.SetName(_toBox, L.T("Zeitraum bis"));
            AutomationProperties.SetName(_lastYearsBox, L.T("letzte n Jahre"));
            AutomationProperties.SetName(_totalsBox, L.T("Summen zeigen"));
            _layoutBox.SelectionChanged += (_, _) => Changed();
            foreach (OverviewLayout l in Enum.GetValues<OverviewLayout>())
                _layoutBox.Items.Add(new ComboBoxItem { Content = LayoutName(l), Tag = (int)l });
            AutomationProperties.SetName(_layoutBox, L.T("Darstellung"));
            foreach (TextBox t in new[] { _nameBox, _descBox, _clientsBox, _fromBox, _toBox, _lastYearsBox }) t.TextChanged += (_, _) => Changed();
            _totalsBox.IsCheckedChanged += (_, _) => Changed();
            _addFilterButton.Click += (_, _) => AddFilter(new OverviewCondition { Field = OverviewFields.Absender, Op = FilterOp.Contains }, focus: true);
            _addColumnButton.Click += (_, _) => AddColumn(NextColumn(), focus: true);
            _addMeasureButton.Click += (_, _) => AddMeasure(new OverviewMeasure { Fn = MeasureFn.Sum, Field = OverviewFields.Betrag }, focus: true);
            _addSortButton.Click += (_, _) => AddSort(new OverviewSort { By = LayoutOf() == OverviewLayout.List ? OverviewFields.Datum : OverviewDef.ByMeasure }, focus: true);

            form.Children.Add(new Label { Content = L.T("_Name"), Target = _nameBox, FontWeight = FontWeight.SemiBold, Padding = new Thickness(0, 0, 0, 2) });
            form.Children.Add(_nameBox);
            form.Children.Add(_nameErr);
            form.Children.Add(new Label { Content = L.T("Beschrei_bung (freiwillig)"), Target = _descBox, FontWeight = FontWeight.SemiBold, Padding = new Thickness(0, 10, 0, 2) });
            form.Children.Add(_descBox);
            form.Children.Add(_descErr);

            form.Children.Add(_typesLabel);
            form.Children.Add(_typesPanel);
            form.Children.Add(_typesErr);
            form.Children.Add(new Label { Content = L.T("_Mandanten"), Target = _clientsBox, FontWeight = FontWeight.SemiBold, Padding = new Thickness(0, 10, 0, 2) });
            form.Children.Add(_clientsBox);

            form.Children.Add(Head(L.T("Zeitraum (über das Datum des Belegs)")));
            form.Children.Add(Row(Inline(L.T("_von"), _fromBox), _fromBox, Inline(L.T("b_is"), _toBox), _toBox,
                Inline(L.T("oder die letzten"), _lastYearsBox), _lastYearsBox, Inline(L.T("_Jahre"), _lastYearsBox)));
            form.Children.Add(_periodErr);

            form.Children.Add(_filtersLabel);
            form.Children.Add(_filterRows);
            form.Children.Add(_addFilterButton);
            form.Children.Add(_filtersErr);

            form.Children.Add(new Label { Content = L.T("_Darstellung"), Target = _layoutBox, FontWeight = FontWeight.SemiBold, Padding = new Thickness(0, 10, 0, 2) });
            form.Children.Add(_layoutBox);
            _columnsSection.Children.Add(_columnsLabel);
            _columnsSection.Children.Add(_columnRows);
            _columnsSection.Children.Add(_addColumnButton);
            form.Children.Add(_columnsSection);
            _groupLabel.Target = _group1Box;
            _groupSection.Children.Add(_groupLabel);
            _groupSection.Children.Add(_group1Box);
            _group2Row.Children.Add(Inline(L.T("Zweite Gr_uppe"), _group2Box));
            _group2Row.Children.Add(_group2Box);
            _groupSection.Children.Add(_group2Row);
            _columnsByRow.Children.Add(Inline(L.T("S_palten nach"), _columnsByBox));
            _columnsByRow.Children.Add(_columnsByBox);
            _groupSection.Children.Add(_columnsByRow);
            form.Children.Add(_groupSection);
            form.Children.Add(_layoutErr);
            _measuresSection.Children.Add(_measuresLabel);
            _measuresSection.Children.Add(_measureRows);
            _measuresSection.Children.Add(_addMeasureButton);
            _measuresSection.Children.Add(_measuresErr);
            form.Children.Add(_measuresSection);

            form.Children.Add(_sortLabel);
            form.Children.Add(_sortRows);
            form.Children.Add(_addSortButton);
            form.Children.Add(_sortErr);
            _totalsBox.Margin = new Thickness(0, 10, 0, 0);
            form.Children.Add(_totalsBox);

            return new ScrollViewer { Content = form, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }

        /// <summary>Die Bausteine, die zur Darstellung gehören, sichtbar; Ziele der Zugriffstasten auf die erste Zeile.</summary>
        void UpdateSections()
        {
            OverviewLayout layout = LayoutOf();
            bool known = Enum.IsDefined(layout);
            _columnsSection.IsVisible = layout == OverviewLayout.List || !known;
            _groupSection.IsVisible = layout is OverviewLayout.Grouped or OverviewLayout.Crosstab || !known;
            _group2Row.IsVisible = layout == OverviewLayout.Grouped || !known;
            _columnsByRow.IsVisible = layout == OverviewLayout.Crosstab || !known;
            _measuresSection.IsVisible = layout is OverviewLayout.Grouped or OverviewLayout.Crosstab || !known;
            _groupLabel.Content = layout == OverviewLayout.Crosstab ? L.T("_Gruppierung (Zeilen der Kreuztabelle)") : L.T("_Gruppierung");
            _typesLabel.Target = _typeBoxes.Count > 0 ? _typeBoxes[0] : null;
            _filtersLabel.Target = _filters.Count > 0 ? _filters[0].Field : _addFilterButton;
            _columnsLabel.Target = _columns.Count > 0 ? _columns[0].Field : _addColumnButton;
            _measuresLabel.Target = _measures.Count > 0 ? _measures[0].Fn : _addMeasureButton;
            _sortLabel.Target = _sorts.Count > 0 ? _sorts[0].By : _addSortButton;
            foreach (MeasureRow m in _measures) m.Field.IsEnabled = (MeasureFn)IntOf(m.Fn) != MeasureFn.Count;
            for (int i = 0; i < _filters.Count; i++) UpdateFilter(_filters[i], i + 1);
            for (int i = 0; i < _columns.Count; i++) NameRow(_columns[i].Field, _columns[i].Remove, L.F("Spalte {0}", i + 1));
            for (int i = 0; i < _measures.Count; i++)
            {
                NameRow(_measures[i].Fn, _measures[i].Remove, L.F("Kennzahl {0}", i + 1));
                AutomationProperties.SetName(_measures[i].Field, L.F("Kennzahl {0}: Feld", i + 1));
            }
            for (int i = 0; i < _sorts.Count; i++)
            {
                NameRow(_sorts[i].By, _sorts[i].Remove, L.F("Sortierung {0}", i + 1));
                AutomationProperties.SetName(_sorts[i].Desc, L.F("Sortierung {0}: absteigend", i + 1));
            }
        }

        static void NameRow(Control first, Button remove, string name)
        {
            AutomationProperties.SetName(first, name);
            AutomationProperties.SetName(remove, L.F("{0} entfernen", name));
        }

        OverviewLayout LayoutOf() => (OverviewLayout)IntOf(_layoutBox);

        /// <summary>Für eine neue Spalte das erste abgeleitete Feld, das die Liste noch nicht zeigt.</summary>
        string NextColumn()
        {
            var used = _columns.Select(c => KeyOf(c.Field)).ToHashSet(StringComparer.Ordinal);
            return _fields.Select(f => f.Key).FirstOrDefault(k => !used.Contains(k)) ?? OverviewFields.Datum;
        }

        Button RemoveButton() => new() { Content = L.T("Entfernen") };

        void AddFilter(OverviewCondition c, bool focus)
        {
            ComboBox field = FieldBox(c.Field, L.T("Filter: Feld"), optional: false);
            ComboBox op = EnumBox(c.Op, L.T("Filter: Vergleich"), OpName);
            var value = new TextBox { MinWidth = 150 };
            var value2 = new TextBox { MinWidth = 110 };
            Button remove = RemoveButton();
            var panel = new WrapPanel();
            foreach (Control x in new Control[] { field, op, value, value2, remove })
            {
                x.Margin = new Thickness(0, 0, 6, 0);
                panel.Children.Add(x);
            }
            var row = new FilterRow(field, op, value, value2, remove, panel);
            ShowValues(row, c.Values);
            value.TextChanged += (_, _) => Changed();
            value2.TextChanged += (_, _) => Changed();
            remove.Click += (_, _) => RemoveRow(_filters, row, row.Panel, _filterRows, _addFilterButton);
            _filters.Add(row);
            _filterRows.Children.Add(panel);
            Changed();
            if (focus) field.Focus(NavigationMethod.Tab);
        }

        void AddColumn(string key, bool focus)
        {
            ComboBox field = FieldBox(key, L.T("Spalte"), optional: false);
            Button remove = RemoveButton();
            StackPanel panel = Row(field, remove);
            var row = new ColumnRow(field, remove, panel);
            remove.Click += (_, _) => RemoveRow(_columns, row, row.Panel, _columnRows, _addColumnButton);
            _columns.Add(row);
            _columnRows.Children.Add(panel);
            Changed();
            if (focus) field.Focus(NavigationMethod.Tab);
        }

        void AddMeasure(OverviewMeasure m, bool focus)
        {
            ComboBox fn = EnumBox(m.Fn, L.T("Kennzahl"), FnName);
            ComboBox field = FieldBox(m.Fn == MeasureFn.Count ? null : m.Field, L.T("Kennzahl: Feld"), optional: true, numericOnly: true);
            Button remove = RemoveButton();
            StackPanel panel = Row(fn, field, remove);
            var row = new MeasureRow(fn, field, remove, panel);
            remove.Click += (_, _) => RemoveRow(_measures, row, row.Panel, _measureRows, _addMeasureButton);
            _measures.Add(row);
            _measureRows.Children.Add(panel);
            Changed();
            if (focus) fn.Focus(NavigationMethod.Tab);
        }

        void AddSort(OverviewSort s, bool focus)
        {
            ComboBox by = FieldBox(s.By, L.T("Sortierung"), optional: false, byMeasure: true);
            var desc = new CheckBox { Content = L.T("absteigend"), IsChecked = s.Desc, VerticalAlignment = VerticalAlignment.Center };
            desc.IsCheckedChanged += (_, _) => Changed();
            Button remove = RemoveButton();
            StackPanel panel = Row(by, desc, remove);
            var row = new SortRow(by, desc, remove, panel);
            remove.Click += (_, _) => RemoveRow(_sorts, row, row.Panel, _sortRows, _addSortButton);
            _sorts.Add(row);
            _sortRows.Children.Add(panel);
            Changed();
            if (focus) by.Focus(NavigationMethod.Tab);
        }

        /// <summary>Entfernt eine Zeile; der Fokus geht auf „… hinzufügen“ des Bausteins (die Tastatur bleibt dort).</summary>
        void RemoveRow<T>(List<T> rows, T row, Control panel, StackPanel container, Button add)
        {
            rows.Remove(row);
            container.Children.Remove(panel);
            Changed();
            add.Focus(NavigationMethod.Tab);
        }

        /// <summary>Wertfelder passend zum Vergleich (keins, eins, zwei) mit Hinweis zum Format bzw. den möglichen Auswahlwerten.</summary>
        static void UpdateFilter(FilterRow row, int n)
        {
            var op = (FilterOp)IntOf(row.Op);
            OverviewField? f = OverviewFields.Get(KeyOf(row.Field) ?? "");
            row.Value.IsVisible = op is not (FilterOp.Empty or FilterOp.NotEmpty);
            row.Value2.IsVisible = op == FilterOp.Between;
            string format = f?.Kind == DocFieldKind.Date ? L.T("JJJJ-MM-TT") : f?.Kind is DocFieldKind.Amount or DocFieldKind.Number
                ? L.F("(Zahl wie {0})", 1234.50m.ToString(@"0.00", CultureInfo.CurrentCulture)) : "";   // das Beispiel so, wie es gelesen wird
            row.Value.PlaceholderText = op == FilterOp.In || !Enum.IsDefined(op) ? L.T("Werte, durch ; getrennt") : op == FilterOp.Between ? L.T("von") + " " + format : L.T("Wert") + " " + format;
            row.Value2.PlaceholderText = L.T("bis") + " " + format;
            string? tip = f is { Kind: DocFieldKind.Choice, Choices: { } choices } ? L.F("Mögliche Werte: {0}", string.Join(", ", choices.Select(c => ChoiceText(f.Key, c)))) : null;
            ToolTip.SetTip(row.Value, tip);
            ToolTip.SetTip(row.Value2, tip);
            AutomationProperties.SetName(row.Field, L.F("Filter {0}: Feld", n));
            AutomationProperties.SetName(row.Op, L.F("Filter {0}: Vergleich", n));
            AutomationProperties.SetName(row.Value, L.F("Filter {0}: Wert", n));
            AutomationProperties.SetName(row.Value2, L.F("Filter {0}: bis", n));
            AutomationProperties.SetName(row.Remove, L.F("Filter {0} entfernen", n));
        }

        // ---------- Werte zwischen Formular und Beschreibung ----------

        /// <summary>Anzeigename eines Auswahlwerts – wie in der Tabelle der eigenen Übersichten.</summary>
        static string ChoiceText(string fieldKey, string key) => fieldKey switch
        {
            OverviewFields.Typ => DocTypes.TypeName(key),
            OverviewFields.Zahlungsstand => Overviews.StateName(key switch
            {
                OverviewFields.StateOpen => PayState.Open,
                OverviewFields.StatePaid => PayState.Paid,
                _ => PayState.Unknown,
            }),
            _ => Overviews.Choice(key),
        };

        /// <summary>
        /// Ein Wert aus der Datei, wie er im Formular steht: Auswahlwerte mit Namen; Zahlen (in der Datei mit Punkt) in der Schreibweise der
        /// Ländereinstellung ohne Tausendertrennzeichen („2.500“ → „2,500“ bei Dezimalkomma) – so liest <see cref="Raw"/> sie als denselben Wert
        /// zurück und nicht als 2500. Sonst unverändert.
        /// </summary>
        static string Display(OverviewField? f, string raw)
        {
            if (f is { Kind: DocFieldKind.Choice, Choices: { } choices } && choices.FirstOrDefault(c => string.Equals(c, raw, StringComparison.OrdinalIgnoreCase)) is { } k)
                return ChoiceText(f.Key, k);
            if (f is { Kind: DocFieldKind.Amount or DocFieldKind.Number }
                && decimal.TryParse(raw, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal v))
                return v.ToString(CultureInfo.CurrentCulture);   // „G“: ohne Gruppentrenner, Nachkommastellen bleiben
            return raw;
        }

        /// <summary>
        /// Zahl mit Tausenderpunkten und ggf. Dezimalkomma: 1.234 · 1.234,50 · -1.234.567 (genau drei Ziffern nach jedem Punkt, die erste Gruppe
        /// beginnt nie mit 0 – „0.500“ ist kein Tausender, sondern ein Dezimalpunkt).
        /// </summary>
        static readonly Regex ThousandsWithComma = new(@"^[+-]?[1-9]\d{0,2}(\.\d{3})+(,\d+)?$", RegexOptions.CultureInvariant);

        /// <summary>Nur für Tests: <see cref="Raw"/> für das Feld <paramref name="fieldKey"/> (z. B. <c>@betrag</c>) in der aktuellen Kultur.</summary>
        internal static string RawForTest(string fieldKey, string text) => Raw(OverviewFields.Get(fieldKey), text);

        /// <summary>
        /// Eine Eingabe als Rohwert: Datum JJJJ-MM-TT (auch aus TT.MM.JJJJ), Zahl mit Punkt (auch mit Komma), Auswahlschlüssel (auch aus dem
        /// angezeigten Namen). Was sich nicht umwandeln lässt, bleibt, wie es ist – die Prüfung meldet es. In einer Kultur mit Dezimalkomma
        /// (z. B. de-DE) gilt der Punkt in „1.234“ und „1.234,50“ als Tausendertrennzeichen (1234 bzw. 1234.50); „1.5“ bleibt 1.5.
        /// </summary>
        static string Raw(OverviewField? f, string? text)
        {
            string t = (text ?? "").Trim();
            if (t.Length == 0 || f == null) return t;
            switch (f.Kind)
            {
                case DocFieldKind.Date: return RawDate(t);
                case DocFieldKind.Amount:
                case DocFieldKind.Number:
                    // Kultur mit Dezimalkomma (de-DE): „1.234“ und „1.234,50“ haben Tausenderpunkte (1234, 1234.50) – vor dem Punkt der Datei geprüft.
                    // Sonst Punkt wie in der Datei, sonst die Schreibweise der Kultur, sonst ein einzelnes Komma als Dezimalzeichen (40,5)
                    const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
                    if (CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator == @"," && ThousandsWithComma.IsMatch(t)
                        && decimal.TryParse(t.Replace(@".", "", StringComparison.Ordinal).Replace(',', '.'), style, CultureInfo.InvariantCulture, out decimal grouped))
                        return grouped.ToString(CultureInfo.InvariantCulture);
                    bool comma = t.Count(c => c == ',') == 1 && !t.Contains('.', StringComparison.Ordinal);
                    return decimal.TryParse(t, style, CultureInfo.InvariantCulture, out decimal v) || decimal.TryParse(t, style, CultureInfo.CurrentCulture, out v)
                        || (comma && decimal.TryParse(t.Replace(',', '.'), style, CultureInfo.InvariantCulture, out v))
                        ? v.ToString(CultureInfo.InvariantCulture) : t;
                case DocFieldKind.Choice:
                    return f.Choices?.FirstOrDefault(c => string.Equals(c, t, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(ChoiceText(f.Key, c), t, StringComparison.CurrentCultureIgnoreCase)) ?? t;
                default: return t;
            }
        }

        static string RawDate(string t)
        {
            if (DateOnly.TryParseExact(t, @"yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return t;
            return DateOnly.TryParseExact(t, [@"d.M.yyyy", @"dd.MM.yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly d)
                || DateOnly.TryParse(t, CultureInfo.CurrentCulture, DateTimeStyles.None, out d)
                ? d.ToString(@"yyyy-MM-dd", CultureInfo.InvariantCulture) : t;
        }

        static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;

        static IEnumerable<string> Split(string? text, char sep) => (text ?? "").Split(sep).Select(s => s.Trim()).Where(s => s.Length > 0);

        static void ShowValues(FilterRow row, List<string> values)
        {
            OverviewField? f = OverviewFields.Get(KeyOf(row.Field) ?? "");
            var op = (FilterOp)IntOf(row.Op);
            List<string> shown = [.. values.Select(v => Display(f, v))];
            if (op == FilterOp.Between)
            {
                row.Value.Text = shown.ElementAtOrDefault(0) ?? "";
                row.Value2.Text = string.Join("; ", shown.Skip(1));
            }
            else
            {
                row.Value.Text = string.Join("; ", shown);
                row.Value2.Text = "";
            }
            row.Filled = (KeyOf(row.Field), IntOf(row.Op), row.Value.Text ?? "", row.Value2.Text ?? "", [.. values]);
        }

        static List<string> ValuesOf(FilterRow row)
        {
            OverviewField? f = OverviewFields.Get(KeyOf(row.Field) ?? "");
            var op = (FilterOp)IntOf(row.Op);
            // unverändert seit dem Öffnen: die Werte der Datei, genau so (auch „.5“ oder „+12.500“ bleiben, wie sie sind)
            if (op is not (FilterOp.Empty or FilterOp.NotEmpty) && row.Filled is { } m && m.Field == KeyOf(row.Field) && m.Op == IntOf(row.Op)
                && m.Text == (row.Value.Text ?? "") && m.Text2 == (row.Value2.Text ?? ""))
                return [.. m.Values];
            return op switch
            {
                FilterOp.Empty or FilterOp.NotEmpty => [],
                FilterOp.Between => [.. new[] { row.Value.Text, row.Value2.Text }.Select(t => Raw(f, t)).Where(s => s.Length > 0)],
                FilterOp.In => [.. Split(row.Value.Text, ';').Select(t => Raw(f, t)).Where(s => s.Length > 0)],
                _ when !Enum.IsDefined(op) => [.. Split(row.Value.Text, ';')],
                _ => Raw(f, row.Value.Text) is { Length: > 0 } v ? [v] : [],
            };
        }

        string? LastYearsError()
        {
            string t = (_lastYearsBox.Text ?? "").Trim();
            return t.Length == 0 || int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) ? null
                : L.T("Zeitraum: „letzte n Jahre“ braucht eine ganze Zahl.");
        }

        /// <summary>Füllt das Formular aus einer Beschreibung (eine eigene Kopie); unbekannte Angaben bleiben sichtbar.</summary>
        void Fill(OverviewDef start)
        {
            OverviewDef d = Clone(start);
            _filling = true;
            try
            {
                _format = d.Format;
                _source = d.Source;
                _nameBox.Text = d.Name;
                _descBox.Text = d.Description;

                _typesPanel.Children.Clear();
                _typeBoxes.Clear();
                var chosen = d.Types.ToHashSet(StringComparer.Ordinal);
                IEnumerable<(string Key, string Name)> types = DocTypes.Types.Select(t => (t.Key, DocTypes.TypeName(t.Key)))
                    .Concat(d.Types.Where(t => DocTypes.Type(t) == null).Distinct(StringComparer.Ordinal).Select(t => (t, L.F("‚{0}‘ (unbekannt)", CustomOverviewsText(t)))));
                foreach ((string key, string name) in types)
                {
                    var box = new CheckBox { Content = name, Tag = key, IsChecked = chosen.Contains(key), Margin = new Thickness(0, 0, 14, 0) };
                    box.IsCheckedChanged += (_, _) => Changed();
                    _typeBoxes.Add(box);
                    _typesPanel.Children.Add(box);
                }

                _clientsBox.Text = string.Join(", ", d.Clients);
                _fromBox.Text = d.Period.From ?? "";
                _toBox.Text = d.Period.To ?? "";
                _lastYearsBox.Text = d.Period.LastYears?.ToString(CultureInfo.InvariantCulture) ?? "";

                _filters.Clear();
                _filterRows.Children.Clear();
                foreach (OverviewCondition c in d.Filters) AddFilter(c, focus: false);

                for (int i = _layoutBox.Items.Count - 1; i >= 0; i--)
                    if (_layoutBox.Items[i] is ComboBoxItem { Tag: int t } && !Enum.IsDefined((OverviewLayout)t)) _layoutBox.Items.RemoveAt(i);
                SelectEnum(_layoutBox, d.Layout);

                _columns.Clear();
                _columnRows.Children.Clear();
                foreach (string k in d.Columns) AddColumn(k, focus: false);
                SelectKey(_group1Box, d.GroupBy.ElementAtOrDefault(0));
                SelectKey(_group2Box, d.GroupBy.ElementAtOrDefault(1));
                SelectKey(_columnsByBox, d.ColumnsBy);

                _measures.Clear();
                _measureRows.Children.Clear();
                foreach (OverviewMeasure m in d.Measures) AddMeasure(m, focus: false);
                _sorts.Clear();
                _sortRows.Children.Clear();
                foreach (OverviewSort s in d.Sort) AddSort(s, focus: false);
                _totalsBox.IsChecked = d.Totals;
                UpdateSections();
            }
            finally
            {
                _filling = false;
            }
            int capacity = d.Layout == OverviewLayout.Grouped ? 2 : d.Layout == OverviewLayout.Crosstab ? 1 : int.MaxValue;
            if (Enum.IsDefined(d.Layout) && d.Layout != OverviewLayout.List && d.GroupBy.Count > capacity)
                ShowStatus(L.F("Die Datei nennt {0} Gruppierfelder – das Formular übernimmt die ersten {1}.", d.GroupBy.Count, capacity), error: false);
        }

        /// <summary>Liest das Formular in eine neue Beschreibung (ohne Nebenwirkung); nur die Bausteine der gewählten Darstellung zählen.</summary>
        OverviewDef Pull()
        {
            OverviewLayout layout = LayoutOf();
            bool known = Enum.IsDefined(layout);
            string? g1 = KeyOf(_group1Box), g2 = KeyOf(_group2Box);
            var d = new OverviewDef
            {
                Format = _format,
                Source = _source,
                Name = _nameBox.Text ?? "",
                Description = _descBox.Text ?? "",
                Types = [.. _typeBoxes.Where(b => b.IsChecked == true).Select(b => b.Tag as string ?? "")],
                Clients = [.. Split(_clientsBox.Text, ',')],
                Period = new OverviewPeriod
                {
                    From = NullIfEmpty(RawDate((_fromBox.Text ?? "").Trim())),
                    To = NullIfEmpty(RawDate((_toBox.Text ?? "").Trim())),
                    LastYears = int.TryParse((_lastYearsBox.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : null,
                },
                Filters = [.. _filters.Select(f => new OverviewCondition { Field = KeyOf(f.Field) ?? "", Op = (FilterOp)IntOf(f.Op), Values = ValuesOf(f) })],
                Layout = layout,
                Sort = [.. _sorts.Select(s => new OverviewSort { By = KeyOf(s.By) ?? "", Desc = s.Desc.IsChecked == true })],
                Totals = _totalsBox.IsChecked == true,
            };
            if (layout == OverviewLayout.List || !known) d.Columns = [.. _columns.Select(c => KeyOf(c.Field) ?? "")];
            if (layout == OverviewLayout.Grouped || !known) d.GroupBy = [.. new[] { g1, g2 }.OfType<string>()];
            if (layout == OverviewLayout.Crosstab) d.GroupBy = [.. new[] { g1 }.OfType<string>()];
            if (layout == OverviewLayout.Crosstab || !known) d.ColumnsBy = KeyOf(_columnsByBox);
            if (layout is OverviewLayout.Grouped or OverviewLayout.Crosstab || !known)
                d.Measures = [.. _measures.Select(m => (MeasureFn)IntOf(m.Fn) is var fn && fn == MeasureFn.Count
                    ? new OverviewMeasure { Fn = fn } : new OverviewMeasure { Fn = fn, Field = KeyOf(m.Field) })];
            return d;
        }
    }
}
