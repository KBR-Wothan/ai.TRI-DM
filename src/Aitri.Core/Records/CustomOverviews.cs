using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Aitri
{
    /// <summary>Eine gerechnete eigene Übersicht: die Tabelle (mit Hinweisen unten) und die Probleme der Beschreibung (Hinweise oben).</summary>
    public sealed record OverviewResult(ReportTable Table, IReadOnlyList<string> Problems);

    /// <summary>
    /// Rechnet eigene Übersichten (Konzept Stand 5, 5.5) aus den Belegdaten – rein, ohne Datenbank und Oberfläche. Ehrlich: Beträge
    /// verschiedener Währungen werden nie addiert (getrennt, mit Hinweis), leere Gruppierfelder stehen unter „(ohne Angabe)“, leere
    /// Kennzahlfelder und Belege ohne Datum bei gesetztem Zeitraum stehen als Hinweis da, Belege mit Befund sind markiert. Robust: eine
    /// unbekannte, entfallene oder kaputte Angabe (Feld, Typ, Auswahlwert, Vergleich, Wert, Zeitraum, neuere Formatversion) wird mit
    /// einem Problem übergangen, nie eine Ausnahme; gerechnet wird, was sich rechnen lässt. Jeder Wert eines Belegs wird einmal
    /// bestimmt (Zeilenmodell), Gruppen und Zellen sammeln in einem Durchgang. Die Darstellungen stehen in CustomOverviews.Layouts.cs.
    /// </summary>
    public static partial class CustomOverviews
    {
        /// <summary>Die Quelle in Stand 5: die Belege.</summary>
        public const string Source = @"documents";

        /// <summary>Grenzen gegen ausufernde Beschreibungen (Formular und MCP prüfen sie, das Rechnen hält sich daran).</summary>
        internal const int MaxGroups = 2, MaxCrossColumns = 100, MaxBlocks = 100, MaxMeasures = 10, MaxSorts = 10, MaxNameLength = 100,
            MaxDescriptionLength = 1000, MaxLastYears = 100;

        const int MaxShown = 60;

        // ---------- Zeilenmodell ----------

        /// <summary>Ein Wert eines Belegs: roh, als Zahl (Betrags- und Zahlenfelder) und als Datum (Datumsfelder).</summary>
        readonly record struct Val(string? Raw, decimal? Num, DateOnly? Day);

        /// <summary>Ein verwendetes Feld mit seinem Platz im Zeilenmodell.</summary>
        sealed class Col(OverviewField field, int index)
        {
            public readonly OverviewField Field = field;
            public readonly int Index = index;
            public string Key => Field.Key;
            public DocFieldKind Kind => Field.Kind;
            public bool Numeric => Kind is DocFieldKind.Amount or DocFieldKind.Number;
        }

        /// <summary>Ein Beleg mit allen benötigten Werten (einmal bestimmt) und den angezeigten Texten (bei Bedarf, einmal).</summary>
        sealed class Row(DocRecord doc, Val[] values, string currency, bool warn)
        {
            public readonly DocRecord Doc = doc;
            public readonly Val[] V = values;
            public readonly string?[] Shown = new string?[values.Length];
            public readonly string Currency = currency;
            public readonly bool Warn = warn;
        }

        /// <summary>Alles, was ein Lauf braucht: die verwendeten Felder, Probleme (oben) und Hinweise (unten).</summary>
        sealed class Run
        {
            public readonly Dictionary<string, Col> Cols = new(StringComparer.Ordinal);
            public readonly List<string> Problems = [], Notes = [];
            public string Title = "";
            public DateOnly Today;

            /// <summary>Das Feld zum Schlüssel (angelegt beim ersten Mal) oder null, wenn es das Feld nicht gibt.</summary>
            public Col? Use(string? key)
            {
                if (key == null) return null;
                if (Cols.TryGetValue(key, out Col? c)) return c;
                if (OverviewFields.Get(key) is not { } f) return null;
                c = new Col(f, Cols.Count);
                Cols[key] = c;
                return c;
            }

            public Col Must(string key) => Use(key) ?? throw new InvalidOperationException(key);

            public void Problem(string s) { if (!Problems.Contains(s)) Problems.Add(s); }

            public void Note(string s) { if (!Notes.Contains(s)) Notes.Add(s); }
        }

        /// <summary>Eine aufgelöste Darstellung: rechnet aus den gefilterten, geordneten Zeilen die Tabelle.</summary>
        abstract class Plan
        {
            public abstract ReportTable Render(List<Row> rows, Run run);
        }

        // ---------- Rechnen ----------

        /// <summary>
        /// Rechnet <paramref name="def"/> über <paramref name="data"/> für Mandant <paramref name="client"/> (null = alle; zusätzlich zu den
        /// Mandanten der Beschreibung); <paramref name="today"/> für „letzte n Jahre“. Wirft nie wegen der Beschreibung.
        /// </summary>
        public static OverviewResult Build(OverviewDef def, Overviews.Data data, string? client, DateOnly today)
        {
            ArgumentNullException.ThrowIfNull(def);
            ArgumentNullException.ThrowIfNull(data);
            OverviewDef d = Safe(def);
            var run = new Run { Today = today, Title = d.Name.Trim().Length > 0 ? Clip(d.Name.Trim(), MaxNameLength) : L.T("Eigene Übersicht") };
            if (d.Format > OverviewDef.CurrentFormat) run.Problem(L.T("Die Übersicht stammt aus einer neueren Fassung von ai.TRI – nicht alles wird verstanden."));
            if (!string.Equals(d.Source, Source, StringComparison.OrdinalIgnoreCase))
                run.Problem(L.F("Quelle ‚{0}‘ gibt es (noch) nicht – gezeigt werden die Belege.", Shown(d.Source)));
            OverviewLayout layout = d.Layout;
            if (!Enum.IsDefined(layout))
            {
                run.Problem(L.T("Darstellung unbekannt – als Liste gezeigt."));
                layout = OverviewLayout.List;
            }

            // feste Filter
            var types = new HashSet<string>(StringComparer.Ordinal);
            foreach (string t in d.Types)
                if (DocTypes.Type(t) != null) types.Add(t);
                else run.Problem(L.F("Belegtyp ‚{0}‘ gibt es nicht mehr – ignoriert.", Shown(t)));
            var clients = d.Clients.Where(c => c.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
            (DateOnly? from, DateOnly? to, bool period) = Period(d.Period, run);

            // Bausteine auflösen (legt die benötigten Felder an); Datum, Absender und Währung braucht jede Übersicht
            Col date = run.Must(OverviewFields.Datum), sender = run.Must(OverviewFields.Absender), currency = run.Must(OverviewFields.Waehrung);
            List<Cond> conds = Conditions(d.Filters, run);
            Plan plan = layout switch
            {
                OverviewLayout.Grouped => PlanGrouped(d, run),
                OverviewLayout.Crosstab => PlanCrosstab(d, run),
                _ => PlanList(d, run),
            };

            // Zeilen: jeder Wert einmal
            var ctx = OverviewContext.Of(data.Tasks ?? [], data.Paid);
            Col[] cols = [.. run.Cols.Values.OrderBy(c => c.Index)];
            var rows = new List<Row>();
            int noDate = 0;
            foreach (DocRecord doc in data.Docs ?? [])
            {
                if (doc == null) continue;
                if (client != null && !string.Equals(doc.Client, client, StringComparison.OrdinalIgnoreCase)) continue;
                if (clients.Count > 0 && !clients.Contains(doc.Client ?? "")) continue;
                if (types.Count > 0 && !types.Contains(doc.Type ?? "")) continue;
                var values = new Val[cols.Length];
                foreach (Col c in cols) values[c.Index] = Read(OverviewFields.Value(doc, c.Key, ctx), c.Kind);
                var row = new Row(doc, values, values[currency.Index].Raw ?? @"EUR", doc.NeedsReview || doc.Findings is { Count: > 0 });
                if (!conds.TrueForAll(c => c.Match(row))) continue;
                if (period)
                {
                    if (values[date.Index].Day is not { } day) { noDate++; continue; }
                    if ((from is { } f && day < f) || (to is { } t && day > t)) continue;
                }
                rows.Add(row);
            }
            if (noDate > 0)
                run.Note(noDate == 1 ? L.T("1 Beleg ohne Datum liegt außerhalb des Zeitraums.") : L.F("{0} Belege ohne Datum liegen außerhalb des Zeitraums.", noDate));

            // Grundreihenfolge wie die eingebauten Übersichten: Datum (ohne Datum zuerst), dann Absender
            List<Row> ordered = [.. rows.OrderBy(r => r.V[date.Index].Day ?? DateOnly.MinValue).ThenBy(r => r.V[sender.Index].Raw ?? "", StringComparer.CurrentCultureIgnoreCase)];
            ReportTable table = plan.Render(ordered, run);
            return new OverviewResult(table, run.Problems);
        }

        static Val Read(string? raw, DocFieldKind kind) => raw == null ? default : kind switch
        {
            DocFieldKind.Amount or DocFieldKind.Number => new Val(raw, Overviews.Dec(raw), null),
            DocFieldKind.Date => new Val(raw, null, Overviews.Date(raw)),
            _ => new Val(raw, null, null),
        };

        /// <summary>Der Zeitraum: von/bis (je einschließlich) und „letzte n Jahre“ (ab 1. Januar); gilt beides, das Spätere.</summary>
        static (DateOnly? From, DateOnly? To, bool Set) Period(OverviewPeriod p, Run run)
        {
            DateOnly? from = null, to = null;
            bool set = false;
            if (!string.IsNullOrWhiteSpace(p.From))
            {
                if (Overviews.Date(p.From) is { } f) { from = f; set = true; }
                else run.Problem(L.F("Zeitraum: Datum ‚{0}‘ ungültig – ignoriert.", Shown(p.From)));
            }
            if (!string.IsNullOrWhiteSpace(p.To))
            {
                if (Overviews.Date(p.To) is { } t) { to = t; set = true; }
                else run.Problem(L.F("Zeitraum: Datum ‚{0}‘ ungültig – ignoriert.", Shown(p.To)));
            }
            if (p.LastYears is { } n)
            {
                if (n < 1) run.Problem(L.F("Zeitraum: „letzte {0} Jahre“ ungültig – ignoriert.", n));
                else
                {
                    long first = (long)run.Today.Year - n + 1;
                    var start = new DateOnly((int)Math.Max(first, 1), 1, 1);
                    from = from is { } f && f > start ? f : start;
                    set = true;
                }
            }
            return (from, to, set);
        }

        // ---------- Filter ----------

        /// <summary>Eine gültige Bedingung mit vorab gelesenen Werten.</summary>
        sealed class Cond(Col col, FilterOp op, string[] texts, decimal[] nums, DateOnly[] days)
        {
            readonly HashSet<string>? _set = op == FilterOp.In && !col.Numeric && col.Kind != DocFieldKind.Date
                ? texts.ToHashSet(col.Kind == DocFieldKind.Choice ? StringComparer.OrdinalIgnoreCase : StringComparer.CurrentCultureIgnoreCase) : null;

            public bool Match(Row r)
            {
                Val v = r.V[col.Index];
                switch (op)
                {
                    case FilterOp.Empty: return v.Raw == null;
                    case FilterOp.NotEmpty: return v.Raw != null;
                }
                if (v.Raw == null) return op == FilterOp.Ne;   // leer ist ungleich jedem Wert und erfüllt sonst nichts
                switch (op)
                {
                    case FilterOp.Eq: return Equal(v, 0);
                    case FilterOp.Ne: return !Equal(v, 0);
                    case FilterOp.Contains: return Text(r).Any(s => s.Contains(texts[0], StringComparison.CurrentCultureIgnoreCase));
                    case FilterOp.StartsWith: return Text(r).Any(s => s.StartsWith(texts[0], StringComparison.CurrentCultureIgnoreCase));
                    case FilterOp.Gt: return Compare(v, 0) is > 0;
                    case FilterOp.Lt: return Compare(v, 0) is < 0;
                    case FilterOp.Between: return Compare(v, 0) is >= 0 && Compare(v, 1) is <= 0;
                    case FilterOp.In:
                        if (_set != null) return _set.Contains(v.Raw);
                        for (int i = 0; i < texts.Length; i++) if (Equal(v, i)) return true;
                        return false;
                    default: return true;
                }
            }

            /// <summary>Text für „enthält“/„beginnt mit“: der Rohwert, bei einer Auswahl auch der angezeigte Name.</summary>
            IEnumerable<string> Text(Row r)
            {
                Val v = r.V[col.Index];
                if (v.Raw != null) yield return v.Raw;
                if (col.Kind == DocFieldKind.Choice) yield return ShownOf(r, col);
            }

            bool Equal(Val v, int i) => col.Kind switch
            {
                DocFieldKind.Amount or DocFieldKind.Number => v.Num == nums[i],
                DocFieldKind.Date => v.Day == days[i],
                DocFieldKind.Choice => string.Equals(v.Raw, texts[i], StringComparison.OrdinalIgnoreCase),
                _ => string.Equals(v.Raw, texts[i], StringComparison.CurrentCultureIgnoreCase),
            };

            /// <summary>Vergleich mit Wert <paramref name="i"/>; null, wenn sich der Wert des Belegs nicht vergleichen lässt.</summary>
            int? Compare(Val v, int i) => col.Kind switch
            {
                DocFieldKind.Amount or DocFieldKind.Number => v.Num is { } n ? n.CompareTo(nums[i]) : null,
                DocFieldKind.Date => v.Day is { } d ? d.CompareTo(days[i]) : null,
                _ => string.Compare(v.Raw, texts[i], StringComparison.CurrentCultureIgnoreCase),
            };
        }

        static List<Cond> Conditions(List<OverviewCondition> filters, Run run)
        {
            var list = new List<Cond>();
            if (filters.Count > MaxBlocks) run.Problem(L.F("Mehr als {0} Filter – die übrigen ignoriert.", MaxBlocks));
            foreach (OverviewCondition c in filters.Take(MaxBlocks))
            {
                if (run.Use(c.Field) is not { } col)
                {
                    run.Problem(L.F("Feld ‚{0}‘ gibt es nicht mehr – Filter ignoriert.", Shown(c.Field)));
                    continue;
                }
                if (FilterIssue(c, col.Field, forValidate: false) is { } issue)
                {
                    run.Problem(issue);
                    continue;
                }
                List<string> values = c.Values;
                if (col.Kind == DocFieldKind.Choice && c.Op is FilterOp.Eq or FilterOp.Ne or FilterOp.In)
                {
                    // unbekannte Auswahlwerte: bei „ist einer von“ fällt nur der Wert weg, sonst der Filter
                    var known = new List<string>();
                    foreach (string v in c.Op == FilterOp.In ? values : values.Take(1))
                        if (Canonical(col.Field, v) is { } k) known.Add(k);
                        else run.Problem(c.Op == FilterOp.In
                            ? L.F("Auswahlwert ‚{1}‘ gibt es bei ‚{0}‘ nicht mehr – Wert ignoriert.", col.Field.Name, Shown(v))
                            : L.F("Auswahlwert ‚{1}‘ gibt es bei ‚{0}‘ nicht mehr – Filter ignoriert.", col.Field.Name, Shown(v)));
                    if (known.Count == 0) continue;
                    values = known;
                }
                if (c.Op == FilterOp.Between && Ordered(col, values[0], values[1]) > 0) values = [values[1], values[0]];
                list.Add(new Cond(col, c.Op, [.. values],
                    col.Numeric ? [.. values.Select(v => Overviews.Dec(v) ?? 0m)] : [],
                    col.Kind == DocFieldKind.Date ? [.. values.Select(v => Overviews.Date(v) ?? DateOnly.MinValue)] : []));
            }
            return list;
        }

        /// <summary>Ordnung zweier Filterwerte (für „zwischen“ in beliebiger Reihenfolge).</summary>
        static int Ordered(Col col, string a, string b) => col.Kind switch
        {
            DocFieldKind.Amount or DocFieldKind.Number => (Overviews.Dec(a) ?? 0m).CompareTo(Overviews.Dec(b) ?? 0m),
            DocFieldKind.Date => (Overviews.Date(a) ?? DateOnly.MinValue).CompareTo(Overviews.Date(b) ?? DateOnly.MinValue),
            _ => string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase),
        };

        /// <summary>Der Auswahlschlüssel in seiner festen Schreibweise oder null, wenn es ihn nicht gibt.</summary>
        static string? Canonical(OverviewField f, string value)
            => f.Choices?.FirstOrDefault(c => string.Equals(c, value, StringComparison.OrdinalIgnoreCase));

        static bool Typed(FilterOp op) => op is FilterOp.Eq or FilterOp.Ne or FilterOp.Gt or FilterOp.Lt or FilterOp.Between or FilterOp.In;

        /// <summary>
        /// Was an einer Bedingung (mit bekanntem Feld) nicht stimmt, sonst null: unbekannter Vergleich, falsche Zahl der Werte, Wert passt
        /// nicht zur Art des Felds, Größenvergleich auf einer Auswahl. Unbekannte Auswahlwerte prüfen <see cref="Conditions"/> bzw.
        /// <see cref="Validate"/> selbst. <paramref name="forValidate"/>: strenger (genau ein bzw. zwei Werte), Text ohne „ignoriert“.
        /// </summary>
        static string? FilterIssue(OverviewCondition c, OverviewField f, bool forValidate)
        {
            string name = f.Name;
            if (!Enum.IsDefined(c.Op))
                return forValidate ? L.F("Vergleich bei ‚{0}‘ unbekannt.", name) : L.F("Vergleich bei ‚{0}‘ unbekannt – Filter ignoriert.", name);
            int n = c.Values.Count;
            bool countOk = c.Op switch
            {
                FilterOp.Empty or FilterOp.NotEmpty => true,
                FilterOp.Between => forValidate ? n == 2 : n >= 2,
                FilterOp.In => n >= 1,
                _ => forValidate ? n == 1 : n >= 1,
            };
            if (!countOk)
                return !forValidate ? L.F("Filter auf ‚{0}‘ ohne passenden Wert – ignoriert.", name)
                    : c.Op == FilterOp.Between ? L.F("„zwischen“ bei ‚{0}‘ braucht genau zwei Werte.", name)
                    : c.Op == FilterOp.In ? L.F("„ist einer von“ bei ‚{0}‘ braucht mindestens einen Wert.", name)
                    : L.F("Filter auf ‚{0}‘ braucht genau einen Wert.", name);
            if (f.Kind == DocFieldKind.Choice && c.Op is FilterOp.Gt or FilterOp.Lt or FilterOp.Between)
                return forValidate ? L.F("„größer“, „kleiner“ und „zwischen“ gehen nicht bei ‚{0}‘ (Auswahl).", name)
                    : L.F("„größer“, „kleiner“ und „zwischen“ gehen nicht bei ‚{0}‘ (Auswahl) – Filter ignoriert.", name);
            if (Typed(c.Op) && f.Kind is DocFieldKind.Amount or DocFieldKind.Number or DocFieldKind.Date)
            {
                bool date = f.Kind == DocFieldKind.Date;
                IEnumerable<string> used = c.Op is FilterOp.Between ? c.Values.Take(2) : c.Op is FilterOp.In ? c.Values : c.Values.Take(1);
                foreach (string v in used)
                    if (date ? Overviews.Date(v) == null : Overviews.Dec(v) == null)
                        return !forValidate ? L.F("Filter auf ‚{0}‘: Wert ‚{1}‘ passt nicht zum Feld – ignoriert.", name, Shown(v))
                            : date ? L.F("Filter auf ‚{0}‘: ‚{1}‘ ist kein Datum (JJJJ-MM-TT).", name, Shown(v))
                            : L.F("Filter auf ‚{0}‘: ‚{1}‘ ist keine Zahl.", name, Shown(v));
            }
            return null;
        }

        // ---------- Prüfen ----------

        /// <summary>
        /// Harte Fehler einer Beschreibung für das Formular und für Vorschläge über MCP (übersetzt, je Fehler ein Satz); leer = gültig.
        /// Strenger als <see cref="Build"/>, das Fehlerhaftes mit einem Problem übergeht.
        /// </summary>
        public static IReadOnlyList<string> Validate(OverviewDef def)
        {
            ArgumentNullException.ThrowIfNull(def);
            OverviewDef d = Safe(def);
            var errors = new List<string>();
            void Error(string s) { if (!errors.Contains(s)) errors.Add(s); }
            OverviewField? Known(string key)
            {
                OverviewField? f = OverviewFields.Get(key);
                if (f == null) Error(key.Length == 0 ? L.T("Ein Baustein hat kein Feld.") : L.F("Feld ‚{0}‘ gibt es nicht.", Shown(key)));
                return f;
            }

            if (d.Name.Trim().Length == 0) Error(L.T("Die Übersicht braucht einen Namen."));
            else if (d.Name.Trim().Length > MaxNameLength) Error(L.F("Der Name ist zu lang (höchstens {0} Zeichen).", MaxNameLength));
            if (d.Name.Any(Invisible)) Error(L.T("Der Name darf keine Steuerzeichen enthalten."));
            if (d.Description.Length > MaxDescriptionLength) Error(L.F("Die Beschreibung ist zu lang (höchstens {0} Zeichen).", MaxDescriptionLength));
            if (d.Format != OverviewDef.CurrentFormat) Error(L.F("Formatversion {0} wird nicht unterstützt.", d.Format));
            if (!string.Equals(d.Source, Source, StringComparison.OrdinalIgnoreCase)) Error(L.F("Quelle ‚{0}‘ gibt es nicht.", Shown(d.Source)));
            foreach (string t in d.Types)
                if (DocTypes.Type(t) == null) Error(L.F("Belegtyp ‚{0}‘ gibt es nicht.", Shown(t)));

            DateOnly? from = null, to = null;
            if (!string.IsNullOrWhiteSpace(d.Period.From) && (from = Overviews.Date(d.Period.From)) == null) Error(L.F("Zeitraum: Datum ‚{0}‘ ungültig.", Shown(d.Period.From)));
            if (!string.IsNullOrWhiteSpace(d.Period.To) && (to = Overviews.Date(d.Period.To)) == null) Error(L.F("Zeitraum: Datum ‚{0}‘ ungültig.", Shown(d.Period.To)));
            if (from > to) Error(L.T("Zeitraum: „von“ liegt nach „bis“."));
            if (d.Period.LastYears is { } n && (n < 1 || n > MaxLastYears)) Error(L.F("Zeitraum: „letzte {0} Jahre“ geht nicht (1 bis {1}).", n, MaxLastYears));

            foreach (string e in ConditionErrors(d.Filters)) Error(e);

            if (!Enum.IsDefined(d.Layout)) Error(L.T("Darstellung unbekannt."));
            switch (d.Layout)
            {
                case OverviewLayout.List:
                    if (d.Columns.Count == 0) Error(L.T("Die Liste braucht mindestens eine Spalte."));
                    if (d.Columns.Count > MaxBlocks) Error(L.F("Zu viele Spalten (höchstens {0}).", MaxBlocks));
                    foreach (string k in d.Columns) Known(k);
                    break;
                case OverviewLayout.Grouped:
                    if (d.GroupBy.Count == 0) Error(L.T("Gruppiert braucht ein oder zwei Gruppierfelder."));
                    if (d.GroupBy.Count > MaxGroups) Error(L.T("Höchstens zwei Gruppierungen."));
                    foreach (string k in d.GroupBy) Known(k);
                    if (d.Measures.Count == 0) Error(L.T("Mindestens eine Kennzahl."));
                    break;
                case OverviewLayout.Crosstab:
                    if (d.GroupBy.Count != 1) Error(L.T("Die Kreuztabelle braucht genau ein Zeilenfeld."));
                    foreach (string k in d.GroupBy) Known(k);
                    if (string.IsNullOrWhiteSpace(d.ColumnsBy)) Error(L.T("Die Kreuztabelle braucht ein Spaltenfeld."));
                    else Known(d.ColumnsBy);
                    if (d.Measures.Count != 1) Error(L.T("Die Kreuztabelle zeigt genau eine Kennzahl."));
                    break;
            }
            if (d.Layout is OverviewLayout.Grouped or OverviewLayout.Crosstab)
            {
                if (d.Measures.Count > MaxMeasures) Error(L.F("Zu viele Kennzahlen (höchstens {0}).", MaxMeasures));
                foreach (OverviewMeasure m in d.Measures)
                {
                    if (!Enum.IsDefined(m.Fn)) { Error(L.T("Kennzahl unbekannt.")); continue; }
                    if (m.Fn == MeasureFn.Count) continue;
                    if (string.IsNullOrWhiteSpace(m.Field)) { Error(L.F("Kennzahl „{0}“ braucht ein Feld.", FnName(m.Fn))); continue; }
                    if (Known(m.Field) is { } f && f.Kind is not (DocFieldKind.Amount or DocFieldKind.Number))
                        Error(L.F("Kennzahl „{0}“ braucht ein Betrags- oder Zahlenfeld ({1} ist keins).", FnName(m.Fn), f.Name));
                }
            }
            if (d.Sort.Count > MaxSorts) Error(L.F("Zu viele Sortierungen (höchstens {0}).", MaxSorts));
            foreach (OverviewSort s in d.Sort)
            {
                if (s.By == OverviewDef.ByMeasure)
                {
                    if (d.Layout == OverviewLayout.List) Error(L.T("Sortierung nach der Kennzahl gibt es nur gruppiert und in der Kreuztabelle."));
                    continue;
                }
                if (Known(s.By) is { } f && d.Layout != OverviewLayout.List && !d.GroupBy.Contains(s.By, StringComparer.Ordinal))
                    Error(L.F("Sortierung nach ‚{0}‘ geht hier nur nach einem Gruppierfeld oder der Kennzahl.", f.Name));
            }
            return errors;
        }

        /// <summary>
        /// Harte Fehler von Bedingungen (wie die Filter in <see cref="Validate"/>: unbekanntes Feld, Vergleich, Zahl und Art der Werte, unbekannte
        /// Auswahlwerte, zu viele); leer = gültig. Für Filter einer Beschreibung und für Bedingungen über MCP.
        /// </summary>
        public static IReadOnlyList<string> ConditionErrors(IReadOnlyList<OverviewCondition> conditions)
        {
            ArgumentNullException.ThrowIfNull(conditions);
            var errors = new List<string>();
            void Error(string s) { if (!errors.Contains(s)) errors.Add(s); }
            if (conditions.Count > MaxBlocks) Error(L.F("Zu viele Filter (höchstens {0}).", MaxBlocks));
            foreach (OverviewCondition raw in conditions)
            {
                if (raw == null) continue;
                var c = new OverviewCondition { Field = (raw.Field ?? "").Trim(), Op = raw.Op, Values = Clean(raw.Values) };
                OverviewField? f = OverviewFields.Get(c.Field);
                if (f == null)
                {
                    Error(c.Field.Length == 0 ? L.T("Ein Baustein hat kein Feld.") : L.F("Feld ‚{0}‘ gibt es nicht.", Shown(c.Field)));
                    continue;
                }
                if (FilterIssue(c, f, forValidate: true) is { } issue) { Error(issue); continue; }
                if (f.Kind == DocFieldKind.Choice && c.Op is FilterOp.Eq or FilterOp.Ne or FilterOp.In)
                    foreach (string v in c.Values)
                        if (Canonical(f, v) == null) Error(L.F("Auswahlwert ‚{1}‘ gibt es bei ‚{0}‘ nicht.", f.Name, Shown(v)));
            }
            return errors;
        }

        /// <summary>
        /// Die Belege, die alle <paramref name="conditions"/> erfüllen – dieselbe Auswertung wie die Filter einer eigenen Übersicht (Werte über
        /// <see cref="OverviewFields.Value"/>, Vergleiche wie <see cref="FilterOp"/>), Reihenfolge wie <paramref name="docs"/>. Fehlerhafte
        /// Bedingungen werden übergangen wie in <see cref="Build"/>; wer das nicht will, prüft vorher mit <see cref="ConditionErrors"/>.
        /// </summary>
        public static IReadOnlyList<DocRecord> Where(IEnumerable<DocRecord> docs, IReadOnlyList<OverviewCondition> conditions, OverviewContext ctx)
        {
            ArgumentNullException.ThrowIfNull(docs);
            ArgumentNullException.ThrowIfNull(conditions);
            ArgumentNullException.ThrowIfNull(ctx);
            var run = new Run();
            Col currency = run.Must(OverviewFields.Waehrung);
            List<Cond> conds = Conditions([.. conditions.Where(c => c != null)
                .Select(c => new OverviewCondition { Field = (c.Field ?? "").Trim(), Op = c.Op, Values = Clean(c.Values) })], run);
            Col[] cols = [.. run.Cols.Values.OrderBy(c => c.Index)];
            var list = new List<DocRecord>();
            foreach (DocRecord doc in docs)
            {
                if (doc == null) continue;
                var values = new Val[cols.Length];
                foreach (Col c in cols) values[c.Index] = Read(OverviewFields.Value(doc, c.Key, ctx), c.Kind);
                var row = new Row(doc, values, values[currency.Index].Raw ?? @"EUR", false);
                if (conds.TrueForAll(c => c.Match(row))) list.Add(doc);
            }
            return list;
        }

        // ---------- Helfer ----------

        /// <summary>Eine Kopie ohne null: Listen leer statt null, null-Einträge fallen weg, Texte getrimmt.</summary>
        static OverviewDef Safe(OverviewDef d) => new()
        {
            Format = d.Format,
            Name = d.Name ?? "",
            Description = d.Description ?? "",
            Source = (d.Source ?? Source).Trim(),
            Types = Clean(d.Types),
            Clients = Clean(d.Clients),
            Period = d.Period ?? new OverviewPeriod(),
            Filters = [.. (d.Filters ?? []).Where(f => f != null).Select(f => new OverviewCondition { Field = (f.Field ?? "").Trim(), Op = f.Op, Values = Clean(f.Values) })],
            Layout = d.Layout,
            Columns = Clean(d.Columns),
            GroupBy = Clean(d.GroupBy),
            ColumnsBy = d.ColumnsBy?.Trim(),
            Measures = [.. (d.Measures ?? []).Where(m => m != null).Select(m => new OverviewMeasure { Fn = m.Fn, Field = m.Field?.Trim() })],
            Sort = [.. (d.Sort ?? []).Where(s => s != null).Select(s => new OverviewSort { By = (s.By ?? "").Trim(), Desc = s.Desc })],
            Totals = d.Totals,
        };

        static List<string> Clean(List<string>? list) => list == null ? [] : [.. list.Where(s => s != null).Select(s => s.Trim())];

        /// <summary>Ein Text aus der Beschreibung, sicher zum Anzeigen: Steuer- und unsichtbare Zeichen ersetzt, gekürzt.</summary>
        internal static string Shown(string? s)
        {
            if (s == null) return "";
            var sb = new StringBuilder(Math.Min(s.Length, MaxShown + 1));
            foreach (char c in s)
            {
                if (sb.Length >= MaxShown) { sb.Append('…'); break; }
                sb.Append(Invisible(c) ? '?' : c);
            }
            return sb.ToString();
        }

        /// <summary>Steuer-, Format- (unsichtbare, Richtungswechsel), Trenn-, private und nicht vergebene Zeichen.</summary>
        static bool Invisible(char c) => char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.Surrogate or UnicodeCategory.OtherNotAssigned;

        /// <summary>Der Name als Titel: getrimmt, ohne unsichtbare Zeichen, gekürzt.</summary>
        static string Clip(string s, int max)
        {
            string t = new([.. s.Select(c => Invisible(c) ? '?' : c)]);
            return t.Length <= max ? t : t[..max];
        }

        /// <summary>Name einer Kennzahl.</summary>
        static string FnName(MeasureFn fn) => fn switch
        {
            MeasureFn.Count => L.T("Anzahl"),
            MeasureFn.Sum => L.T("Summe"),
            MeasureFn.Avg => L.T("Durchschnitt"),
            MeasureFn.Min => L.T("Minimum"),
            _ => L.T("Maximum"),
        };

        /// <summary>Der angezeigte Text eines Werts (wie die eingebauten Übersichten), einmal je Zeile und Feld bestimmt; leer → „“.</summary>
        static string ShownOf(Row r, Col c) => r.Shown[c.Index] ??= Display(c, r.V[c.Index], r.Currency);

        static string Display(Col c, Val v, string currency)
        {
            if (v.Raw is not { } raw) return "";
            switch (c.Kind)
            {
                case DocFieldKind.Date: return v.Day is { } d ? Overviews.Shown(d) : raw;
                case DocFieldKind.Amount: return v.Num is { } a ? Overviews.Money(a, currency) : raw;
                case DocFieldKind.Number:
                    return c.Key is OverviewFields.Jahr or OverviewFields.Monat ? raw
                        : v.Num is { } n ? n.ToString(@"#,##0.######", CultureInfo.CurrentCulture) : raw;
                case DocFieldKind.Choice:
                    return c.Key switch
                    {
                        OverviewFields.Typ => DocTypes.TypeName(raw),
                        OverviewFields.Zahlungsstand => Overviews.StateName(raw switch
                        {
                            OverviewFields.StateOpen => PayState.Open,
                            OverviewFields.StatePaid => PayState.Paid,
                            _ => PayState.Unknown,
                        }),
                        _ => Overviews.Choice(raw),
                    };
                default: return raw;
            }
        }
    }
}
