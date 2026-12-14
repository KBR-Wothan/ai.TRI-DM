using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Aitri
{
    /// <summary>Die Darstellungen der eigenen Übersichten: Liste, gruppiert (bis zwei Ebenen) und Kreuztabelle.</summary>
    public static partial class CustomOverviews
    {
        static string NoValue => L.T("(ohne Angabe)");

        /// <summary>
        /// Spaltenkopf eines Felds in allen Tabellen der eigenen Übersichten: wie die eingebauten Übersichten („Stand“, „Fällig“), sonst der
        /// Name aus dem Feldkatalog (Formular und Hinweise nennen weiter den vollen Namen).
        /// </summary>
        static string Header(Col c) => c.Key switch
        {
            OverviewFields.Zahlungsstand => L.T("Stand"),
            @"faelligAm" => L.T("Fällig"),
            _ => c.Field.Name,
        };

        // ---------- Kennzahlen ----------

        /// <summary>Eine gültige Kennzahl; <see cref="Col"/> ist bei der Anzahl null.</summary>
        sealed class Measure(MeasureFn fn, Col? col)
        {
            public readonly MeasureFn Fn = fn;
            public readonly Col? Col = col;

            /// <summary>Rechnet mit Beträgen – dann zählt die Währung.</summary>
            public bool IsAmount => Fn != MeasureFn.Count && Col?.Kind == DocFieldKind.Amount;

            public string Name => Fn switch
            {
                MeasureFn.Count => L.T("Anzahl"),
                MeasureFn.Sum => L.F("Summe {0}", Col?.Field.Name ?? ""),
                MeasureFn.Avg => L.F("Durchschnitt {0}", Col?.Field.Name ?? ""),
                MeasureFn.Min => L.F("Minimum {0}", Col?.Field.Name ?? ""),
                _ => L.F("Maximum {0}", Col?.Field.Name ?? ""),
            };
        }

        /// <summary>Gesammelte Werte einer Zelle: Anzahl der Belege und der Werte, Summe, kleinster und größter Wert.</summary>
        sealed class Agg
        {
            int _count, _n;
            decimal _sum, _min, _max;
            bool _overflow;

            public int Count => _count;

            public void Add(Row r, Measure m)
            {
                _count++;
                if (m.Col == null || r.V[m.Col.Index].Num is not { } v) return;
                if (_n == 0) { _min = v; _max = v; }
                else { if (v < _min) _min = v; if (v > _max) _max = v; }
                _n++;
                try { _sum += v; }
                catch (OverflowException) { _overflow = true; }
            }

            /// <summary>Der Wert der Kennzahl; null, wenn es keinen gibt (keine Werte, Summe zu groß).</summary>
            public decimal? Value(MeasureFn fn) => fn switch
            {
                MeasureFn.Count => _count,
                _ when _n == 0 || (_overflow && fn is MeasureFn.Sum or MeasureFn.Avg) => null,
                MeasureFn.Sum => _sum,
                MeasureFn.Avg => _sum / _n,
                MeasureFn.Min => _min,
                _ => _max,
            };

            public bool Overflow => _overflow;
        }

        static Agg[] Aggregate(IEnumerable<Row> rows, List<Measure> measures)
        {
            Agg[] aggs = [.. measures.Select(_ => new Agg())];
            foreach (Row r in rows)
                for (int i = 0; i < measures.Count; i++) aggs[i].Add(r, measures[i]);
            return aggs;
        }

        /// <summary>Text einer Kennzahl: Anzahl ganzzahlig, Beträge mit Währungskürzel (nicht EUR), sonst zwei Nachkommastellen.</summary>
        static string Cell(Measure m, Agg? a, string currency, bool blankZero)
        {
            if (a == null || a.Count == 0) return "";
            if (a.Overflow && m.Fn is MeasureFn.Sum or MeasureFn.Avg) return L.T("(zu groß)");
            if (a.Value(m.Fn) is not { } v || (blankZero && v == 0)) return "";
            if (m.Fn == MeasureFn.Count) return Overviews.Num(v, decimals: 0);
            return m.IsAmount ? Overviews.Money(v, currency) : Overviews.Num(v);
        }

        static List<Measure> Measures(OverviewDef d, Run run)
        {
            var list = new List<Measure>();
            if (d.Measures.Count > MaxMeasures) run.Problem(L.F("Mehr als {0} Kennzahlen – die übrigen ignoriert.", MaxMeasures));
            foreach (OverviewMeasure m in d.Measures.Take(MaxMeasures))
            {
                if (!Enum.IsDefined(m.Fn)) { run.Problem(L.T("Kennzahl unbekannt – ignoriert.")); continue; }
                if (m.Fn == MeasureFn.Count) { list.Add(new Measure(MeasureFn.Count, null)); continue; }
                if (string.IsNullOrWhiteSpace(m.Field)) { run.Problem(L.F("Kennzahl „{0}“ ohne Feld – ignoriert.", FnName(m.Fn))); continue; }
                if (run.Use(m.Field) is not { } c) { run.Problem(L.F("Feld ‚{0}‘ gibt es nicht mehr – Kennzahl ignoriert.", Shown(m.Field))); continue; }
                if (!c.Numeric)
                {
                    run.Problem(L.F("Kennzahl „{0}“ braucht ein Betrags- oder Zahlenfeld ({1} ist keins) – ignoriert.", FnName(m.Fn), c.Field.Name));
                    continue;
                }
                list.Add(new Measure(m.Fn, c));
            }
            if (list.Count == 0)
            {
                run.Problem(L.T("Keine Kennzahl – gezeigt wird die Anzahl."));
                list.Add(new Measure(MeasureFn.Count, null));
            }
            return list;
        }

        // ---------- Ehrlichkeit ----------

        /// <summary>
        /// Trennt nach Währung, wenn die Beträge in <paramref name="amounts"/> in mehr als einer Währung vorliegen (mit Hinweis);
        /// <paramref name="single"/>: die eine Währung sonst (EUR, wenn es keine Beträge gibt).
        /// </summary>
        static bool Split(List<Row> rows, List<Col> amounts, Run run, out string single)
        {
            var currencies = new SortedSet<string>(StringComparer.Ordinal);
            if (amounts.Count > 0)
                foreach (Row r in rows)
                    if (amounts.Exists(c => r.V[c.Index].Num != null)) currencies.Add(r.Currency);
            single = currencies.Count > 0 ? currencies.Min ?? @"EUR" : @"EUR";
            if (currencies.Count <= 1) return false;
            run.Note(L.F("Beträge in {0} Währungen – getrennt summiert.", currencies.Count));
            return true;
        }

        /// <summary>Die Zeilen je Währung (nach Kürzel geordnet) bzw. alle unter der einen Währung.</summary>
        static IEnumerable<(string Currency, List<Row> Rows)> ByCurrency(List<Row> rows, bool split, string single)
            => split ? rows.GroupBy(r => r.Currency, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (g.Key, g.ToList()))
                : [(single, rows)];

        /// <summary>Hinweis: Belege ohne Wert im Kennzahl- bzw. Summenfeld werden nicht gerechnet.</summary>
        static void NoteNotSummed(List<Row> rows, IEnumerable<Col> cols, Run run)
        {
            foreach (Col c in cols.Distinct())
            {
                int n = rows.Count(r => r.V[c.Index].Num == null);
                if (n > 0) run.Note(n == 1 ? L.F("1 Beleg ohne {0} nicht summiert.", c.Field.Name) : L.F("{0} Belege ohne {1} nicht summiert.", n, c.Field.Name));
            }
        }

        /// <summary>Hinweis: Belege ohne Wert im Gruppier- bzw. Spaltenfeld stehen unter „(ohne Angabe)“.</summary>
        static void NoteWithoutValue(List<Row> rows, Col? col, Run run)
        {
            if (col == null) return;
            int n = rows.Count(r => r.V[col.Index].Raw == null);
            if (n > 0)
                run.Note(n == 1 ? L.F("1 Beleg ohne {0} steht unter „(ohne Angabe)“.", col.Field.Name) : L.F("{0} Belege ohne {1} stehen unter „(ohne Angabe)“.", n, col.Field.Name));
        }

        // ---------- Ordnen und Gruppieren ----------

        /// <summary>Rang eines Werts für eine durchgängige Ordnung: leer, lesbar (Zahl/Datum), sonst Text.</summary>
        static int Rank(Col c, Val v) => v.Raw == null ? 0 : (c.Numeric && v.Num != null) || (c.Kind == DocFieldKind.Date && v.Day != null) ? 1 : 2;

        /// <summary>Vergleicht zwei Belege nach dem Feld <paramref name="c"/>: leer zuerst, Zahlen und Daten nach Wert, sonst der angezeigte Text.</summary>
        static int CompareBy(Col c, Row a, Row b)
        {
            Val x = a.V[c.Index], y = b.V[c.Index];
            int rx = Rank(c, x), ry = Rank(c, y);
            if (rx != ry) return rx.CompareTo(ry);
            return rx switch
            {
                0 => 0,
                1 when c.Numeric => (x.Num ?? 0m).CompareTo(y.Num ?? 0m),
                1 => (x.Day ?? default).CompareTo(y.Day ?? default),
                _ => string.Compare(ShownOf(a, c), ShownOf(b, c), StringComparison.CurrentCultureIgnoreCase),
            };
        }

        /// <summary>Eine Gruppierebene: ein Feld oder – ohne Feld – eine Zeile für alle Belege.</summary>
        sealed class Level(Col? col, string name)
        {
            public readonly Col? Col = col;
            public readonly string Name = name;

            public string Label(Row r) => Col == null ? L.T("Alle Belege") : r.V[Col.Index].Raw == null ? NoValue : ShownOf(r, Col);

            public bool Empty(Row r) => Col != null && r.V[Col.Index].Raw == null;
        }

        sealed class Group(string label, bool empty, Row first)
        {
            public readonly string Label = label;
            public readonly bool Empty = empty;
            public readonly Row First = first;
            public readonly List<Row> Rows = [];
        }

        /// <summary>Gruppen nach dem angezeigten Wert (ohne Groß/klein, wie die eingebauten Übersichten), in der Reihenfolge des ersten Auftretens.</summary>
        static List<Group> GroupRows(IEnumerable<Row> rows, Level level)
        {
            var map = new Dictionary<string, Group>(StringComparer.CurrentCultureIgnoreCase);
            var list = new List<Group>();
            foreach (Row r in rows)
            {
                string label = level.Label(r);
                if (!map.TryGetValue(label, out Group? g))
                {
                    g = new Group(label, level.Empty(r), r);
                    map[label] = g;
                    list.Add(g);
                }
                g.Rows.Add(r);
            }
            return list;
        }

        /// <summary>Wie eine Ebene sortiert wird: nach der (ersten) Kennzahl oder nach ihrem Feld; null = nach dem Feld aufsteigend.</summary>
        sealed record SortRule(bool ByMeasure, bool Desc);

        static SortRule? RuleFor(Level level, List<OverviewSort> sorts)
            => sorts.Where(s => s.By == OverviewDef.ByMeasure || (level.Col != null && s.By == level.Col.Key))
                .Select(s => new SortRule(s.By == OverviewDef.ByMeasure, s.Desc)).FirstOrDefault();

        /// <summary>
        /// Ordnet Gruppen: nach Kennzahl (stabil, bei Gleichstand wie zuerst aufgetreten – wie die eingebauten Übersichten) oder nach dem
        /// Wert des Felds, „(ohne Angabe)“ dann zuletzt. Ist nach Währung getrennt (<paramref name="split"/>) und rechnet die Kennzahl mit
        /// Beträgen, wird auch zum Ordnen nichts über Währungen hinweg gerechnet: der Schlüssel ist der Wert je Währung (EUR zuerst, dann
        /// nach Kürzel), verglichen der Reihe nach – erst EUR, bei Gleichstand die nächste Währung; ohne Wert in einer Währung zählt als kleinster.
        /// </summary>
        static List<Group> Order(List<Group> groups, Level level, SortRule? rule, Measure first, bool split = false)
        {
            if (rule is { ByMeasure: true })
            {
                if (split && first.IsAmount)
                {
                    string[] order = [.. groups.SelectMany(g => g.Rows).Select(r => r.Currency).Distinct(StringComparer.Ordinal)
                        .OrderBy(c => c == @"EUR" ? 0 : 1).ThenBy(c => c, StringComparer.Ordinal)];
                    var perCurrency = groups.Select(g => (Group: g, Key: order.Select(c => Aggregate(g.Rows.Where(r => r.Currency == c), [first])[0].Value(first.Fn)).ToArray())).ToList();
                    var lexical = Comparer<decimal?[]>.Create(CompareKeys);
                    return [.. (rule.Desc ? perCurrency.OrderByDescending(x => x.Key, lexical) : perCurrency.OrderBy(x => x.Key, lexical)).Select(x => x.Group)];
                }
                var keyed = groups.Select(g => (Group: g, Value: Aggregate(g.Rows, [first])[0].Value(first.Fn) ?? decimal.MinValue)).ToList();
                return [.. (rule.Desc ? keyed.OrderByDescending(x => x.Value) : keyed.OrderBy(x => x.Value)).Select(x => x.Group)];
            }
            if (level.Col is not { } col) return groups;
            var cmp = Comparer<Group>.Create((a, b) => CompareBy(col, a.First, b.First));
            List<Group> filled = [.. groups.Where(g => !g.Empty)];
            IEnumerable<Group> sorted = rule is { Desc: true } ? filled.OrderByDescending(g => g, cmp) : filled.OrderBy(g => g, cmp);
            return [.. sorted, .. groups.Where(g => g.Empty)];
        }

        /// <summary>Vergleicht zwei Schlüssel je Währung der Reihe nach; kein Wert ist kleiner als jeder Wert.</summary>
        static int CompareKeys(decimal?[]? a, decimal?[]? b)
        {
            int n = Math.Min(a?.Length ?? 0, b?.Length ?? 0);
            for (int i = 0; i < n; i++)
            {
                decimal? x = a?[i], y = b?[i];
                int c = x is { } p ? y is { } q ? p.CompareTo(q) : 1 : y is null ? 0 : -1;
                if (c != 0) return c;
            }
            return 0;
        }

        /// <summary>Sortierungen für gruppiert und Kreuztabelle: nach der Kennzahl oder einem Gruppierfeld; andere mit Problem übergangen.</summary>
        static List<OverviewSort> GroupSorts(OverviewDef d, List<Level> levels, Run run)
        {
            var list = new List<OverviewSort>();
            if (d.Sort.Count > MaxSorts) run.Problem(L.F("Mehr als {0} Sortierungen – die übrigen ignoriert.", MaxSorts));
            foreach (OverviewSort s in d.Sort.Take(MaxSorts))
            {
                if (s.By == OverviewDef.ByMeasure || levels.Exists(l => l.Col?.Key == s.By)) list.Add(s);
                else if (OverviewFields.Get(s.By) is { } f)
                    run.Problem(L.F("Sortierung nach ‚{0}‘ geht hier nur nach einem Gruppierfeld oder der Kennzahl – ignoriert.", f.Name));
                else run.Problem(L.F("Feld ‚{0}‘ gibt es nicht mehr – Sortierung ignoriert.", Shown(s.By)));
            }
            return list;
        }

        static List<Level> Levels(OverviewDef d, Run run, int max, string tooMany, string none)
        {
            var levels = new List<Level>();
            foreach (string k in d.GroupBy)
                if (run.Use(k) is { } c) levels.Add(new Level(c, Header(c)));
                else run.Problem(L.F("Feld ‚{0}‘ gibt es nicht mehr – Gruppierung ignoriert.", Shown(k)));
            if (levels.Count > max)
            {
                run.Problem(tooMany);
                levels = levels.Take(max).ToList();
            }
            if (levels.Count == 0)
            {
                run.Problem(none);
                levels.Add(new Level(null, L.T("Belege")));
            }
            return levels;
        }

        // ---------- Liste ----------

        static Plan PlanList(OverviewDef d, Run run)
        {
            var cols = new List<Col>();
            if (d.Columns.Count > MaxBlocks) run.Problem(L.F("Mehr als {0} Spalten – die übrigen ignoriert.", MaxBlocks));
            foreach (string k in d.Columns.Take(MaxBlocks))
                if (run.Use(k) is { } c) cols.Add(c);
                else run.Problem(L.F("Feld ‚{0}‘ gibt es nicht mehr – Spalte ignoriert.", Shown(k)));
            if (cols.Count == 0)
            {
                run.Problem(L.T("Keine Spalten – gezeigt werden Datum, Absender, Typ und Betrag."));
                cols = [.. new[] { OverviewFields.Datum, OverviewFields.Absender, OverviewFields.Typ, OverviewFields.Betrag }.Select(run.Must)];
            }
            var sorts = new List<(Col Col, bool Desc)>();
            if (d.Sort.Count > MaxSorts) run.Problem(L.F("Mehr als {0} Sortierungen – die übrigen ignoriert.", MaxSorts));
            foreach (OverviewSort s in d.Sort.Take(MaxSorts))
                if (s.By == OverviewDef.ByMeasure) run.Problem(L.T("Sortierung nach der Kennzahl gibt es nur gruppiert und in der Kreuztabelle – ignoriert."));
                else if (run.Use(s.By) is { } c) sorts.Add((c, s.Desc));
                else run.Problem(L.F("Feld ‚{0}‘ gibt es nicht mehr – Sortierung ignoriert.", Shown(s.By)));
            return new ListPlan(cols, sorts, d.Totals);
        }

        /// <summary>Eine Zeile je Beleg mit den gewählten Spalten; Summenzeile je Währung für Betragsspalten.</summary>
        sealed class ListPlan(List<Col> cols, List<(Col Col, bool Desc)> sorts, bool totals) : Plan
        {
            public override ReportTable Render(List<Row> rows, Run run)
            {
                IEnumerable<Row> sorted = rows;
                if (sorts.Count > 0)
                {
                    IOrderedEnumerable<Row>? o = null;
                    foreach ((Col c, bool desc) in sorts)
                    {
                        var cmp = Comparer<Row>.Create((a, b) => CompareBy(c, a, b));
                        o = o == null ? (desc ? rows.OrderByDescending(r => r, cmp) : rows.OrderBy(r => r, cmp))
                            : desc ? o.ThenByDescending(r => r, cmp) : o.ThenBy(r => r, cmp);
                    }
                    sorted = o ?? sorted;
                }
                var list = new List<ReportRow>();
                foreach (Row r in sorted)
                    list.Add(new ReportRow([.. cols.Select(c => ShownOf(r, c))], r.Doc.Path, Warning: r.Warn));

                List<Col> amounts = [.. cols.Where(c => c.Kind == DocFieldKind.Amount).Distinct()];
                if (totals && amounts.Count > 0 && rows.Count > 0)
                {
                    NoteNotSummed(rows, amounts, run);
                    bool split = Split(rows, amounts, run, out string single);
                    var withAmount = rows.Where(r => amounts.Exists(c => r.V[c.Index].Num != null)).ToList();
                    foreach ((string cur, List<Row> rs) in ByCurrency(withAmount, split, single))
                    {
                        if (rs.Count == 0) continue;
                        var cells = new string[cols.Count];
                        Array.Fill(cells, "");
                        cells[0] = L.T("Summe");
                        for (int i = 0; i < cols.Count; i++)
                        {
                            if (cols[i].Kind != DocFieldKind.Amount) continue;
                            var sum = new Agg();
                            var m = new Measure(MeasureFn.Sum, cols[i]);
                            foreach (Row r in rs) sum.Add(r, m);
                            cells[i] = Cell(m, sum, cur, blankZero: false);
                        }
                        list.Add(new ReportRow(cells, Total: true));
                    }
                }
                return new ReportTable(run.Title, [.. cols.Select(c => new ReportColumn(Header(c), c.Numeric))], list, run.Notes);
            }
        }

        // ---------- Gruppiert ----------

        static Plan PlanGrouped(OverviewDef d, Run run)
        {
            List<Level> levels = Levels(d, run, MaxGroups, L.T("Höchstens zwei Gruppierungen – weitere ignoriert."),
                L.T("Gruppiert ohne Gruppierfeld – eine Zeile für alle Belege."));
            List<Measure> measures = Measures(d, run);
            return new GroupedPlan(levels, measures, GroupSorts(d, levels, run), d.Totals);
        }

        /// <summary>Bis zwei Gruppierebenen (innerste ggf. „Währung“), je Gruppe die Kennzahlen, Zwischen- und Gesamtsummen.</summary>
        sealed class GroupedPlan(List<Level> levels, List<Measure> measures, List<OverviewSort> sorts, bool totals) : Plan
        {
            public override ReportTable Render(List<Row> rows, Run run)
            {
                foreach (Level l in levels) NoteWithoutValue(rows, l.Col, run);
                NoteNotSummed(rows, measures.Where(m => m.Fn != MeasureFn.Count).Select(m => m.Col).OfType<Col>(), run);
                bool split = Split(rows, [.. measures.Where(m => m.IsAmount).Select(m => m.Col).OfType<Col>()], run, out string single);

                var cols = levels.Select(l => new ReportColumn(l.Name)).ToList();
                if (split) cols.Add(new ReportColumn(L.T("Währung")));
                cols.AddRange(measures.Select(m => new ReportColumn(m.Name, true)));
                var list = new List<ReportRow>();
                SortRule?[] rules = [.. levels.Select(l => RuleFor(l, sorts))];

                List<string> Cells(IEnumerable<string> keys, string cur, List<Row> rs)
                {
                    var cells = keys.ToList();
                    if (split) cells.Add(cur);
                    Agg[] aggs = Aggregate(rs, measures);
                    for (int i = 0; i < measures.Count; i++) cells.Add(Cell(measures[i], aggs[i], cur, blankZero: false));
                    return cells;
                }

                void Emit(List<Row> part, int depth, List<string> path)
                {
                    foreach (Group g in Order(GroupRows(part, levels[depth]), levels[depth], rules[depth], measures[0], split))
                    {
                        path.Add(g.Label);
                        if (depth == levels.Count - 1)
                        {
                            foreach ((string cur, List<Row> rs) in ByCurrency(g.Rows, split, single))
                                list.Add(new ReportRow(Cells(path, cur, rs), rs[^1].Doc.Path, Warning: rs.Exists(r => r.Warn)));
                        }
                        else
                        {
                            Emit(g.Rows, depth + 1, path);
                            if (totals)
                                foreach ((string cur, List<Row> rs) in ByCurrency(g.Rows, split, single))
                                    list.Add(new ReportRow(Cells([.. path, L.T("Summe"), .. Enumerable.Repeat("", levels.Count - depth - 2)], cur, rs), Total: true));
                        }
                        path.RemoveAt(path.Count - 1);
                    }
                }

                if (rows.Count > 0)
                {
                    Emit(rows, 0, []);
                    if (totals)
                        foreach ((string cur, List<Row> rs) in ByCurrency(rows, split, single))
                            list.Add(new ReportRow(Cells([L.T("Summe"), .. Enumerable.Repeat("", levels.Count - 1)], cur, rs), Total: true));
                }
                return new ReportTable(run.Title, cols, list, run.Notes);
            }
        }

        // ---------- Kreuztabelle ----------

        static Plan PlanCrosstab(OverviewDef d, Run run)
        {
            Level level = Levels(d, run, 1, L.T("Die Kreuztabelle hat ein Zeilenfeld – weitere ignoriert."),
                L.T("Kreuztabelle ohne Zeilenfeld – eine Zeile für alle Belege."))[0];
            Col? by = null;
            if (string.IsNullOrWhiteSpace(d.ColumnsBy)) run.Problem(L.T("Kreuztabelle ohne Spaltenfeld – Spalten nach Jahr."));
            else if ((by = run.Use(d.ColumnsBy)) == null) run.Problem(L.F("Feld ‚{0}‘ gibt es nicht mehr – Spalten nach Jahr.", Shown(d.ColumnsBy)));
            by ??= run.Must(OverviewFields.Jahr);
            List<Measure> measures = Measures(d, run);
            if (measures.Count > 1) run.Problem(L.T("Die Kreuztabelle zeigt nur die erste Kennzahl."));
            return new CrossPlan(level, by, measures[0], GroupSorts(d, [level], run), d.Totals);
        }

        /// <summary>
        /// Zeilen nach dem Zeilenfeld (je Währung, wenn Beträge mehrerer Währungen), Spalten nach Jahr (lückenlos) oder den Werten eines
        /// Felds, eine Kennzahl je Zelle, Zeilen- und Spaltensummen. Mehr als <see cref="MaxCrossColumns"/> Spalten: der Rest in „(weitere)“.
        /// Zeilen, Spalten (Jahresbereich) und der Beleg einer Zeile kommen nur aus Belegen, die zur Kennzahl beitragen (Anzahl: alle;
        /// sonst die mit Wert) – wie die eingebauten Langzeitvergleiche; die übrigen nennt der Hinweis „… nicht summiert“.
        /// </summary>
        sealed class CrossPlan(Level level, Col by, Measure measure, List<OverviewSort> sorts, bool totals) : Plan
        {
            public override ReportTable Render(List<Row> all, Run run)
            {
                if (measure.Col is { } mc) NoteNotSummed(all, [mc], run);
                List<Row> rows = measure.Col is { } vc ? [.. all.Where(r => r.V[vc.Index].Num != null)] : all;
                NoteWithoutValue(rows, level.Col, run);
                NoteWithoutValue(rows, by, run);
                bool split = Split(rows, measure.IsAmount && measure.Col is { } ac ? [ac] : [], run, out string single);

                (List<string> heads, Func<Row, int> index) = by.Key == OverviewFields.Jahr ? YearColumns(rows, run) : ValueColumns(rows, run);
                var cols = new List<ReportColumn> { new(level.Name) };
                if (split) cols.Add(new ReportColumn(L.T("Währung")));
                cols.AddRange(heads.Select(h => new ReportColumn(h, true)));
                string totalName = measure.Fn is MeasureFn.Count or MeasureFn.Sum ? L.T("Summe") : L.T("Gesamt");
                if (totals) cols.Add(new ReportColumn(totalName, true));

                List<string> Cells(string label, string cur, List<Row> rs)
                {
                    var cells = new Agg?[heads.Count];
                    var whole = new Agg();
                    foreach (Row r in rs)
                    {
                        (cells[index(r)] ??= new Agg()).Add(r, measure);
                        whole.Add(r, measure);
                    }
                    var list = new List<string> { label };
                    if (split) list.Add(cur);
                    list.AddRange(cells.Select(a => Cell(measure, a, cur, blankZero: true)));
                    if (totals) list.Add(Cell(measure, whole, cur, blankZero: false));
                    return list;
                }

                var table = new List<ReportRow>();
                foreach (Group g in Order(GroupRows(rows, level), level, RuleFor(level, sorts), measure, split))
                    foreach ((string cur, List<Row> rs) in ByCurrency(g.Rows, split, single))
                        table.Add(new ReportRow(Cells(g.Label, cur, rs), rs[^1].Doc.Path, Warning: rs.Exists(r => r.Warn)));
                if (totals && rows.Count > 0)
                    foreach ((string cur, List<Row> rs) in ByCurrency(rows, split, single))
                        table.Add(new ReportRow(Cells(totalName, cur, rs), Total: true));
                return new ReportTable(run.Title, cols, table, run.Notes);
            }

            /// <summary>Lückenloser Jahresbereich wie die eingebauten Übersichten (zu viele: die jüngsten, ältere in „(weitere)“ vorn), „(ohne Angabe)“ zuletzt.</summary>
            (List<string>, Func<Row, int>) YearColumns(List<Row> rows, Run run)
            {
                List<int> years = Overviews.Years(rows.Select(r => r.V[by.Index].Num).OfType<decimal>().Select(y => (int)y));
                int skip = Math.Max(0, years.Count - MaxCrossColumns);
                var heads = new List<string>();
                if (skip > 0)
                {
                    run.Problem(L.F("Mehr als {0} Spalten – der Rest steht unter „(weitere)“.", MaxCrossColumns));
                    heads.Add(L.T("(weitere)"));
                }
                int offset = heads.Count, first = years.Count > 0 ? years[skip] : 0;
                heads.AddRange(years.Skip(skip).Select(y => y.ToString(CultureInfo.InvariantCulture)));
                int empty = heads.Count;
                if (rows.Exists(r => r.V[by.Index].Num == null)) heads.Add(NoValue);
                return (heads, r => r.V[by.Index].Num is { } y ? (int)y < first ? 0 : offset + (int)y - first : empty);
            }

            /// <summary>Die Werte des Spaltenfelds aufsteigend, „(ohne Angabe)“ zuletzt; zu viele: der Rest in „(weitere)“.</summary>
            (List<string>, Func<Row, int>) ValueColumns(List<Row> rows, Run run)
            {
                var colLevel = new Level(by, by.Field.Name);
                List<Group> values = Order(GroupRows(rows, colLevel), colLevel, null, measure);
                var map = new Dictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);
                var heads = new List<string>();
                for (int i = 0; i < values.Count; i++)
                {
                    if (i == MaxCrossColumns)
                    {
                        run.Problem(L.F("Mehr als {0} Spalten – der Rest steht unter „(weitere)“.", MaxCrossColumns));
                        heads.Add(L.T("(weitere)"));
                    }
                    if (i < MaxCrossColumns) heads.Add(values[i].Label);
                    map[values[i].Label] = Math.Min(i, MaxCrossColumns);
                }
                return (heads, r => map[colLevel.Label(r)]);
            }
        }
    }
}
