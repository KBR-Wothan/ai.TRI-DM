using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;
using static Aitri.Core.Tests.OverviewKit;

namespace Aitri.Core.Tests
{
    /// <summary>Gemeinsame Testdaten der eigenen Übersichten (neutrale Absender und Objekte).</summary>
    static class OverviewKit
    {
        internal static readonly DateOnly Today = new(2026, 12, 13);
        static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        internal static DocField F(string name, string value) => new() { Name = name, Value = value, Certainty = Certainty.High, Page = 1 };

        internal static DocRecord Doc(string sha, string type, string? sender, params DocField[] fields) => DocAt(sha, type, sender, "privat", null, fields);

        internal static DocRecord DocAt(string sha, string type, string? sender, string client, string? docDate, params DocField[] fields)
            => new(sha, Path.Combine("Archiv", sha + ".pdf"), client, type, sender, docDate, "", "person", "Belege", "ki", T0, T0, fields, [], false);

        /// <summary>Rechnung mit Datum, Betrag (null = ohne), Objekt und Kostenstelle; Währung nur, wenn angegeben.</summary>
        internal static DocRecord Bill(string sha, string sender, string? date, string? amount, string obj = "Haus A", string? currency = null,
            string type = "rechnung", string client = "privat", params DocField[] extra)
        {
            var f = new List<DocField> { F("objekt", obj), F("kostenstelle", "immobilie") };
            if (date != null) f.Add(F("belegdatum", date));
            if (amount != null) f.Add(F("brutto", amount));
            if (currency != null) f.Add(F("waehrung", currency));
            f.AddRange(extra);
            return DocAt(sha, type, sender, client, null, [.. f]);
        }

        internal static Overviews.Data Data(IEnumerable<DocRecord> docs, IEnumerable<TaskItem>? tasks = null, IReadOnlyCollection<string>? paid = null)
            => new(docs.ToList(), (tasks ?? []).ToList(), [], [], [], paid);

        internal static TaskItem Task(string sha, TaskState state)
            => new(1, "privat", "t", state, null, null, "regel", "zahlung", sha, null, false, "", T0, T0, []);

        internal static OverviewResult Run(OverviewDef def, IEnumerable<DocRecord> docs) => CustomOverviews.Build(def, Data(docs), null, Today);

        /// <summary>Prüfsumme des Belegs, auf den die Zeile zeigt („“ ohne Beleg).</summary>
        internal static string ShaOf(ReportRow r) => r.DocPath == null ? "" : Path.GetFileNameWithoutExtension(r.DocPath);

        internal static string[] Cells(ReportRow r) => [.. r.Cells];
    }

    /// <summary>
    /// Eigene Übersichten (Konzept Stand 5, 5.5): Darstellungen, Kennzahlen, Filter, feste Filter, Ehrlichkeit beim Rechnen (Währungen nie
    /// addiert, „(ohne Angabe)“, Hinweise), Robustheit gegen unbekannte oder kaputte Bausteine, Prüfung für Formular und MCP, JSON-Format.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class CustomOverviewTests : IDisposable
    {
        readonly System.Globalization.CultureInfo _culture = System.Globalization.CultureInfo.CurrentCulture;

        public CustomOverviewTests()
        {
            L.Init("de");
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        }

        public void Dispose() => System.Globalization.CultureInfo.CurrentCulture = _culture;

        static OverviewMeasure Sum(string field) => new() { Fn = MeasureFn.Sum, Field = field };
        static OverviewMeasure Count() => new() { Fn = MeasureFn.Count };

        // ---------- Darstellungen ----------

        [Fact]
        public void List_ColumnsSortTotals()
        {
            DocRecord[] docs =
            [
                Bill("a1", "Stadtwerke Musterstadt", "2025-03-01", "100.00", extra: F("rechnungsnummer", "R-1043")),
                Bill("a2", "Beispiel GmbH", "2025-01-15", "250.50"),
                Bill("a3", "Maler Beispiel", "2024-12-01", "1000.00", obj: "Haus B"),
                Bill("a4", "Glaserei Muster", "2025-02-01", null),
            ];
            var def = new OverviewDef
            {
                Name = "Liste", Layout = OverviewLayout.List, Columns = ["@datum", "@absender", "@nummer", "@objekt", "@betrag", "kostenstelle"],
                Sort = [new() { By = "@objekt", Desc = true }, new() { By = "@betrag", Desc = true }],
            };
            OverviewResult r = Run(def, docs);
            Assert.Empty(r.Problems);
            Assert.Equal(["Datum", "Absender", "Nummer", "Objekt", "Betrag", "Kostenstelle"], r.Table.Columns.Select(c => c.Name));
            Assert.Equal([false, false, false, false, true, false], r.Table.Columns.Select(c => c.Numeric));
            Assert.Equal(["01.12.2024", "Maler Beispiel", "", "Haus B", "1.000,00", "Immobilie"], Cells(r.Table.Rows[0]));
            // Haus A absteigend nach Betrag; ohne Betrag zuletzt
            Assert.Equal(["a3", "a2", "a1", "a4", ""], r.Table.Rows.Select(ShaOf));
            Assert.Equal("R-1043", r.Table.Rows[2].Cells[2]);
            ReportRow total = r.Table.Rows[^1];
            Assert.True(total.Total);
            Assert.Equal(["Summe", "", "", "", "1.350,50", ""], Cells(total));
            Assert.Equal(["1 Beleg ohne Betrag nicht summiert."], r.Table.Notes);
            Assert.Equal("Liste", r.Table.Title);

            // ohne Summen
            def.Totals = false;
            Assert.DoesNotContain(Run(def, docs).Table.Rows, x => x.Total);
        }

        [Fact]
        public void Grouped_TwoLevels_SubAndGrandTotals()
        {
            DocRecord[] docs =
            [
                Bill("a1", "Maler Beispiel", "2025-01-01", "100.00"),
                Bill("a2", "Maler Beispiel", "2025-02-01", "200.00"),
                Bill("a3", "Stadtwerke Musterstadt", "2025-03-01", "50.00"),
                Bill("b1", "Maler Beispiel", "2025-04-01", "300.00", obj: "Haus B"),
            ];
            var def = new OverviewDef
            {
                Name = "Gruppiert", Layout = OverviewLayout.Grouped, GroupBy = ["@objekt", "@absender"], Measures = [Count(), Sum("@betrag")],
            };
            OverviewResult r = Run(def, docs);
            Assert.Empty(r.Problems);
            Assert.Equal(["Objekt", "Absender", "Anzahl", "Summe Betrag"], r.Table.Columns.Select(c => c.Name));
            Assert.Equal([false, false, true, true], r.Table.Columns.Select(c => c.Numeric));
            string[][] expected =
            [
                ["Haus A", "Maler Beispiel", "2", "300,00"],
                ["Haus A", "Stadtwerke Musterstadt", "1", "50,00"],
                ["Haus A", "Summe", "3", "350,00"],
                ["Haus B", "Maler Beispiel", "1", "300,00"],
                ["Haus B", "Summe", "1", "300,00"],
                ["Summe", "", "4", "650,00"],
            ];
            Assert.Equal(expected, r.Table.Rows.Select(Cells));
            Assert.Equal([false, false, true, false, true, true], r.Table.Rows.Select(x => x.Total));
            Assert.Equal(["a2", "a3", "", "b1", "", ""], r.Table.Rows.Select(ShaOf));   // jüngster Beleg der Gruppe

            // nach Kennzahl absteigend: Haus A (350) vor Haus B (300), innen Maler (300) vor Stadtwerke (50)
            def.Sort = [new() { By = OverviewDef.ByMeasure, Desc = true }];
            def.Measures = [Sum("@betrag")];
            OverviewResult s = Run(def, docs);
            Assert.Equal(["Haus A", "Haus A", "Haus A", "Haus B", "Haus B", "Summe"], s.Table.Rows.Select(x => x.Cells[0]));
            Assert.Equal("Maler Beispiel", s.Table.Rows[0].Cells[1]);
        }

        [Fact]
        public void Crosstab_ByYear_RowAndColumnTotals()
        {
            DocRecord[] docs =
            [
                Bill("a1", "Stadtwerke Musterstadt", "2022-03-01", "100.00"), Bill("a2", "Stadtwerke Musterstadt", "2024-03-01", "120.00"),
                Bill("a3", "Maler Beispiel", "2024-05-01", "1000.00"), Bill("a4", "Maler Beispiel", "2024-06-01", "500.00"),
            ];
            var def = new OverviewDef
            {
                Name = "Kreuz", Layout = OverviewLayout.Crosstab, GroupBy = ["@absender"], ColumnsBy = "@jahr", Measures = [Sum("@betrag")],
                Sort = [new() { By = OverviewDef.ByMeasure, Desc = true }],
            };
            OverviewResult r = Run(def, docs);
            Assert.Empty(r.Problems);
            Assert.Equal(["Absender", "2022", "2023", "2024", "Summe"], r.Table.Columns.Select(c => c.Name));   // lückenlos
            Assert.Equal([false, true, true, true, true], r.Table.Columns.Select(c => c.Numeric));
            Assert.Equal(["Maler Beispiel", "", "", "1.500,00", "1.500,00"], Cells(r.Table.Rows[0]));
            Assert.Equal(["Stadtwerke Musterstadt", "100,00", "", "120,00", "220,00"], Cells(r.Table.Rows[1]));
            Assert.Equal(["Summe", "100,00", "", "1.620,00", "1.720,00"], Cells(r.Table.Rows[2]));
            Assert.True(r.Table.Rows[2].Total);
            Assert.Equal(["a4", "a2", ""], r.Table.Rows.Select(ShaOf));
            Assert.Empty(r.Table.Notes);
        }

        [Fact]
        public void Crosstab_ByField()
        {
            DocRecord[] docs =
            [
                Bill("a1", "Maler Beispiel", "2025-01-01", "10.00", extra: F("kategorie", "reparatur")),
                Bill("a2", "Maler Beispiel", "2025-01-02", "10.00", extra: F("kategorie", "reparatur")),
                Bill("a3", "Beispiel GmbH", "2025-01-03", "10.00", extra: F("kategorie", "wiederkehrend")),
                Bill("b1", "Glaserei Muster", "2025-01-04", "10.00", obj: "Haus B", extra: F("kategorie", "reparatur")),
                Bill("b2", "Glaserei Muster", "2025-01-05", "10.00", obj: "Haus B"),
            ];
            var def = new OverviewDef { Name = "Kreuz", Layout = OverviewLayout.Crosstab, GroupBy = ["@objekt"], ColumnsBy = "kategorie", Measures = [Count()] };
            OverviewResult r = Run(def, docs);
            Assert.Empty(r.Problems);
            Assert.Equal(["Objekt", "Reparatur/Wartung", "Wiederkehrend", "(ohne Angabe)", "Summe"], r.Table.Columns.Select(c => c.Name));
            Assert.Equal(["Haus A", "2", "1", "", "3"], Cells(r.Table.Rows[0]));
            Assert.Equal(["Haus B", "1", "", "1", "2"], Cells(r.Table.Rows[1]));
            Assert.Equal(["Summe", "3", "1", "1", "5"], Cells(r.Table.Rows[2]));
            Assert.Equal(["1 Beleg ohne Kategorie steht unter „(ohne Angabe)“."], r.Table.Notes);
        }

        // ---------- Kennzahlen ----------

        [Fact]
        public void Measure_CountSumAvgMinMax()
        {
            DocRecord[] docs = [Bill("a1", "Beispiel GmbH", "2025-01-01", "10.00"), Bill("a2", "Beispiel GmbH", "2025-01-02", "20.00"), Bill("a3", "Beispiel GmbH", "2025-01-03", "30.00")];
            var def = new OverviewDef
            {
                Name = "Kennzahlen", Layout = OverviewLayout.Grouped, GroupBy = ["@typ"],
                Measures = [Count(), Sum("@betrag"), new() { Fn = MeasureFn.Avg, Field = "@betrag" }, new() { Fn = MeasureFn.Min, Field = "@betrag" }, new() { Fn = MeasureFn.Max, Field = "@betrag" }],
            };
            OverviewResult r = Run(def, docs);
            Assert.Empty(r.Problems);
            Assert.Equal(["Typ", "Anzahl", "Summe Betrag", "Durchschnitt Betrag", "Minimum Betrag", "Maximum Betrag"], r.Table.Columns.Select(c => c.Name));
            Assert.Equal(["Rechnung", "3", "60,00", "20,00", "10,00", "30,00"], Cells(r.Table.Rows[0]));
            Assert.Equal(["Summe", "3", "60,00", "20,00", "10,00", "30,00"], Cells(r.Table.Rows[1]));

            // auf einem Zahlenfeld (Verbrauch) ebenso
            DocRecord[] meters = [Doc("v1", "versorgerabrechnung", "Stadtwerke Musterstadt", F("verbrauch", "1500")), Doc("v2", "versorgerabrechnung", "Stadtwerke Musterstadt", F("verbrauch", "2500"))];
            def.Measures = [Sum("verbrauch"), new() { Fn = MeasureFn.Avg, Field = "verbrauch" }];
            Assert.Equal(["Versorgerabrechnung", "4.000,00", "2.000,00"], Cells(Run(def, meters).Table.Rows[0]));
        }

        // ---------- Filter ----------

        static readonly DocRecord[] FilterDocs =
        [
            Bill("d1", "Stadtwerke Musterstadt", "2024-03-01", "10.00"),
            Bill("d2", "Maler Beispiel", "2025-05-01", "20.00", extra: F("kategorie", "reparatur")),
            Bill("d3", "Beispiel GmbH", "2025-07-01", "30.00", extra: F("kategorie", "wiederkehrend")),
            Bill("d4", "Glaserei Muster", null, null),
        ];

        [Theory]
        [InlineData(FilterOp.Eq, "@betrag", new[] { "20" }, "d2")]
        [InlineData(FilterOp.Eq, "@absender", new[] { "maler beispiel" }, "d2")]
        [InlineData(FilterOp.Ne, "@betrag", new[] { "20.00" }, "d1,d3,d4")]
        [InlineData(FilterOp.Contains, "@absender", new[] { "beispiel" }, "d2,d3")]
        [InlineData(FilterOp.StartsWith, "@absender", new[] { "Beispiel" }, "d3")]
        [InlineData(FilterOp.Gt, "@betrag", new[] { "15" }, "d2,d3")]
        [InlineData(FilterOp.Lt, "@betrag", new[] { "15" }, "d1")]
        [InlineData(FilterOp.Lt, "@datum", new[] { "2025-06-01" }, "d1,d2")]
        [InlineData(FilterOp.Between, "@betrag", new[] { "10", "20" }, "d1,d2")]
        [InlineData(FilterOp.Between, "@datum", new[] { "2025-07-01", "2025-01-01" }, "d2,d3")]
        [InlineData(FilterOp.Empty, "@betrag", new string[0], "d4")]
        [InlineData(FilterOp.NotEmpty, "kategorie", new string[0], "d2,d3")]
        [InlineData(FilterOp.In, "@absender", new[] { "Glaserei Muster", "Beispiel GmbH" }, "d3,d4")]
        [InlineData(FilterOp.In, "kategorie", new[] { "reparatur", "wiederkehrend" }, "d2,d3")]
        [InlineData(FilterOp.Gt, "@jahr", new[] { "2024" }, "d2,d3")]
        public void Filter_Ops(FilterOp op, string field, string[] values, string expected)
        {
            var def = new OverviewDef { Name = "Filter", Layout = OverviewLayout.List, Columns = ["@absender"], Filters = [new() { Field = field, Op = op, Values = [.. values] }] };
            OverviewResult r = Run(def, FilterDocs);
            Assert.Empty(r.Problems);
            Assert.Equal(expected, string.Join(",", r.Table.Rows.Select(ShaOf).OrderBy(s => s, StringComparer.Ordinal)));
            Assert.Empty(CustomOverviews.Validate(def));
        }

        [Fact]
        public void Filter_Ops_AllCovered()
        {
            // jede Art des Vergleichs steht mit erwarteter Treffermenge in den Daten der Theorie Filter_Ops (gelesen aus ihren InlineData)
            var data = typeof(CustomOverviewTests).GetMethod(nameof(Filter_Ops))?.GetCustomAttributes(typeof(InlineDataAttribute), false)
                .OfType<InlineDataAttribute>().Select(a => a.Data).ToList() ?? [];
            Assert.All(data, d => Assert.NotEmpty(Assert.IsType<string>(d[3])));
            Assert.Equal(Enum.GetValues<FilterOp>().OrderBy(o => o), data.Select(d => Assert.IsType<FilterOp>(d[0])).Distinct().OrderBy(o => o));
        }

        [Fact]
        public void Sort_ByMeasure_PerCurrency_NeverAdded()
        {
            // A: EUR 100 + CHF 1.000, B: EUR 1.000 – absteigend nach Summe steht B vorn (EUR zuerst verglichen, CHF nie dazugerechnet)
            DocRecord[] docs =
            [
                Bill("a1", "Absender A", "2025-01-01", "100.00"), Bill("a2", "Absender A", "2025-01-02", "1000.00", currency: "CHF"),
                Bill("b1", "Absender B", "2025-01-03", "1000.00"),
            ];
            var grouped = new OverviewDef
            {
                Name = "G", Layout = OverviewLayout.Grouped, GroupBy = ["@absender"], Measures = [Sum("@betrag")],
                Sort = [new() { By = OverviewDef.ByMeasure, Desc = true }],
            };
            Assert.Equal(["Absender B", "Absender A", "Absender A"], Run(grouped, docs).Table.Rows.Where(r => !r.Total).Select(r => r.Cells[0]));
            var cross = new OverviewDef
            {
                Name = "K", Layout = OverviewLayout.Crosstab, GroupBy = ["@absender"], ColumnsBy = "@jahr", Measures = [Sum("@betrag")],
                Sort = [new() { By = OverviewDef.ByMeasure, Desc = true }],
            };
            OverviewResult k = Run(cross, docs);
            Assert.Equal([("Absender B", "EUR"), ("Absender A", "CHF"), ("Absender A", "EUR")], k.Table.Rows.Where(r => !r.Total).Select(r => (r.Cells[0], r.Cells[1])));
            // aufsteigend: A vorn; gleicher EUR-Wert → die nächste Währung entscheidet
            cross.Sort = [new() { By = OverviewDef.ByMeasure }];
            Assert.Equal("Absender A", Run(cross, docs).Table.Rows[0].Cells[0]);
            DocRecord[] tie = [.. docs.Take(2), Bill("b1", "Absender B", "2025-01-03", "100.00")];
            cross.Sort = [new() { By = OverviewDef.ByMeasure, Desc = true }];
            Assert.Equal("Absender A", Run(cross, tie).Table.Rows[0].Cells[0]);
        }

        [Fact]
        public void Filter_AllConditionsMustHold()
        {
            var def = new OverviewDef
            {
                Name = "Zwei", Layout = OverviewLayout.List, Columns = ["@absender"],
                Filters = [new() { Field = "@betrag", Op = FilterOp.Gt, Values = ["5"] }, new() { Field = "@absender", Op = FilterOp.Contains, Values = ["Beispiel"] }],
            };
            Assert.Equal(["d2", "d3"], Run(def, FilterDocs).Table.Rows.Select(ShaOf));
        }

        [Fact]
        public void Filter_FixedTypesClientsPeriod_LastYears()
        {
            DocRecord[] docs =
            [
                Bill("a1", "Beispiel GmbH", "2024-12-31", "1.00"),
                Bill("a2", "Beispiel GmbH", "2025-01-01", "2.00"),
                Bill("a3", "Beispiel GmbH", "2026-12-13", "3.00"),
                Bill("a4", "Beispiel GmbH", "2026-06-01", "4.00", client: "Firma"),
                Bill("a5", "Beispiel GmbH", "2026-06-01", "5.00", type: "immobilienrechnung"),
                Doc("v1", "vertrag", "Beispiel Versicherung", F("belegdatum", "2026-01-01"), F("beitrag", "9.00")),
            ];
            var def = new OverviewDef
            {
                Name = "Fest", Layout = OverviewLayout.List, Columns = ["@betrag"], Totals = false,
                Types = ["rechnung", "vertrag"], Clients = ["PRIVAT"], Period = new() { LastYears = 2 },
            };
            OverviewResult r = Run(def, docs);
            Assert.Empty(r.Problems);
            // letzte 2 Jahre bei heute 13.12.2026: ab 01.01.2025; Mandant ohne Groß/klein; Typen fest
            Assert.Equal(["a2", "v1", "a3"], r.Table.Rows.Select(ShaOf));
            Assert.Empty(r.Table.Notes);

            def.Period = new() { From = "2025-01-01", To = "2025-12-31" };
            Assert.Equal(["a2"], Run(def, docs).Table.Rows.Select(ShaOf));

            // Mandant des Fensters zusätzlich
            def.Clients = [];
            def.Period = new();
            Assert.Equal(["a4"], CustomOverviews.Build(def, Data(docs), "firma", Today).Table.Rows.Select(ShaOf));
        }

        // ---------- Ehrlichkeit ----------

        [Fact]
        public void Currencies_NeverAdded_SplitWithNote()
        {
            DocRecord[] docs = [Bill("e1", "Beispiel GmbH", "2025-01-01", "100.00"), Bill("c1", "Hotel Beispiel", "2025-02-01", "50.00", currency: "CHF")];
            const string note = "Beträge in 2 Währungen – getrennt summiert.";

            var list = new OverviewDef { Name = "L", Layout = OverviewLayout.List, Columns = ["@absender", "@betrag"] };
            OverviewResult l = Run(list, docs);
            Assert.Equal(["Hotel Beispiel", "50,00 CHF"], Cells(l.Table.Rows[1]));
            Assert.Equal([["Summe", "50,00 CHF"], ["Summe", "100,00"]], l.Table.Rows.Where(x => x.Total).Select(Cells));
            Assert.Contains(note, l.Table.Notes);

            var grouped = new OverviewDef { Name = "G", Layout = OverviewLayout.Grouped, GroupBy = ["@typ"], Measures = [Count(), Sum("@betrag")] };
            OverviewResult g = Run(grouped, docs);
            Assert.Equal(["Typ", "Währung", "Anzahl", "Summe Betrag"], g.Table.Columns.Select(c => c.Name));
            Assert.Equal(
            [
                ["Rechnung", "CHF", "1", "50,00 CHF"], ["Rechnung", "EUR", "1", "100,00"],
                ["Summe", "CHF", "1", "50,00 CHF"], ["Summe", "EUR", "1", "100,00"],
            ], g.Table.Rows.Select(Cells));
            Assert.Contains(note, g.Table.Notes);

            var cross = new OverviewDef { Name = "K", Layout = OverviewLayout.Crosstab, GroupBy = ["@typ"], ColumnsBy = "@jahr", Measures = [Sum("@betrag")] };
            OverviewResult k = Run(cross, docs);
            Assert.Equal(["Typ", "Währung", "2025", "Summe"], k.Table.Columns.Select(c => c.Name));
            Assert.Equal(
            [
                ["Rechnung", "CHF", "50,00 CHF", "50,00 CHF"], ["Rechnung", "EUR", "100,00", "100,00"],
                ["Summe", "CHF", "50,00 CHF", "50,00 CHF"], ["Summe", "EUR", "100,00", "100,00"],
            ], k.Table.Rows.Select(Cells));
            Assert.Contains(note, k.Table.Notes);

            // Anzahl allein: nichts zu trennen
            cross.Measures = [Count()];
            OverviewResult n = Run(cross, docs);
            Assert.Equal(["Typ", "2025", "Summe"], n.Table.Columns.Select(c => c.Name));
            Assert.Equal(["Rechnung", "2", "2"], Cells(n.Table.Rows[0]));
            Assert.DoesNotContain(note, n.Table.Notes);
        }

        [Fact]
        public void EmptyGroupField_WithoutGroup_AndNote()
        {
            DocRecord[] docs =
            [
                Bill("a1", "Maler Beispiel", "2025-01-01", "10.00", extra: F("kategorie", "reparatur")),
                Bill("a2", "Beispiel GmbH", "2025-01-02", "20.00"),
                Bill("a3", "Glaserei Muster", "2025-01-03", "30.00"),
            ];
            var def = new OverviewDef { Name = "G", Layout = OverviewLayout.Grouped, GroupBy = ["kategorie"], Measures = [Sum("@betrag")] };
            OverviewResult r = Run(def, docs);
            Assert.Equal([["Reparatur/Wartung", "10,00"], ["(ohne Angabe)", "50,00"], ["Summe", "60,00"]], r.Table.Rows.Select(Cells));
            Assert.Equal(["2 Belege ohne Kategorie stehen unter „(ohne Angabe)“."], r.Table.Notes);
        }

        [Fact]
        public void EmptyMeasureField_CountedInNote()
        {
            DocRecord[] docs =
            [
                Bill("a1", "Maler Beispiel", "2025-01-01", "10.00"), Bill("a2", "Maler Beispiel", "2025-01-02", null),
                Bill("a3", "Maler Beispiel", "2025-01-03", null), Bill("a4", "Beispiel GmbH", "2025-01-04", null), Bill("a5", "Beispiel GmbH", "2025-01-05", "5.00"),
            ];
            var def = new OverviewDef { Name = "G", Layout = OverviewLayout.Grouped, GroupBy = ["@absender"], Measures = [Count(), Sum("@betrag")] };
            OverviewResult r = Run(def, docs);
            Assert.Equal([["Beispiel GmbH", "2", "5,00"], ["Maler Beispiel", "3", "10,00"], ["Summe", "5", "15,00"]], r.Table.Rows.Select(Cells));
            Assert.Equal(["3 Belege ohne Betrag nicht summiert."], r.Table.Notes);
        }

        [Fact]
        public void NoDate_WithPeriod_Note()
        {
            DocRecord[] docs =
            [
                Bill("a1", "Beispiel GmbH", "2025-02-01", "10.00"), Bill("a2", "Beispiel GmbH", "2024-02-01", "10.00"),
                Bill("a3", "Beispiel GmbH", null, "10.00"), Bill("a4", "Beispiel GmbH", null, "10.00"),
            ];
            var def = new OverviewDef { Name = "Z", Layout = OverviewLayout.List, Columns = ["@datum", "@betrag"], Period = new() { From = "2025-01-01" } };
            OverviewResult r = Run(def, docs);
            Assert.Equal(["a1", ""], r.Table.Rows.Select(ShaOf));
            Assert.Equal(["2 Belege ohne Datum liegen außerhalb des Zeitraums."], r.Table.Notes);

            // ohne Zeitraum sind sie da
            def.Period = new();
            Assert.Equal(4, Run(def, docs).Table.Rows.Count(x => !x.Total));
        }

        [Fact]
        public void NeedsReview_RowWarning()
        {
            DocRecord review = Bill("a1", "Beispiel GmbH", "2025-01-01", "10.00") with { NeedsReview = true };
            DocRecord finding = Bill("a2", "Beispiel GmbH", "2025-01-02", "10.00") with { Findings = ["Rechnung geht nicht auf."] };
            DocRecord fine = Bill("a3", "Maler Beispiel", "2025-01-03", "10.00");
            var list = new OverviewDef { Name = "L", Layout = OverviewLayout.List, Columns = ["@absender", "@betrag"] };
            OverviewResult r = Run(list, [review, finding, fine]);
            Assert.Equal([true, true, false, false], r.Table.Rows.Select(x => x.Warning));

            // gruppiert: die Gruppe mit einem solchen Beleg ist markiert, mitgerechnet wird er
            var grouped = new OverviewDef { Name = "G", Layout = OverviewLayout.Grouped, GroupBy = ["@absender"], Measures = [Sum("@betrag")] };
            OverviewResult g = Run(grouped, [review, finding, fine]);
            Assert.Equal([(true, "20,00"), (false, "10,00"), (false, "30,00")], g.Table.Rows.Select(x => (x.Warning, x.Cells[1])));
        }

        // ---------- Robustheit ----------

        [Fact]
        public void UnknownField_FilterIgnored_ProblemShown()
        {
            var def = new OverviewDef
            {
                Name = "U", Layout = OverviewLayout.List, Columns = ["@absender", "altesFeld"],
                Filters = [new() { Field = "xyz", Op = FilterOp.Eq, Values = ["1"] }],
            };
            OverviewResult r = Run(def, FilterDocs);
            Assert.Equal(4, r.Table.Rows.Count);
            Assert.Equal(["Absender"], r.Table.Columns.Select(c => c.Name));
            Assert.Contains("Feld ‚xyz‘ gibt es nicht mehr – Filter ignoriert.", r.Problems);
            Assert.Contains("Feld ‚altesFeld‘ gibt es nicht mehr – Spalte ignoriert.", r.Problems);
        }

        [Fact]
        public void UnknownType_Ignored_Problem()
        {
            DocRecord[] docs = [Bill("a1", "Beispiel GmbH", "2025-01-01", "10.00"), Doc("v1", "vertrag", "Beispiel Versicherung")];
            var def = new OverviewDef { Name = "T", Layout = OverviewLayout.List, Columns = ["@absender"], Types = ["rechnung", "altertyp"] };
            OverviewResult r = Run(def, docs);
            Assert.Equal(["a1"], r.Table.Rows.Select(ShaOf));
            Assert.Equal(["Belegtyp ‚altertyp‘ gibt es nicht mehr – ignoriert."], r.Problems);

            // unbekannter Auswahlwert: Filter ignoriert
            def.Types = [];
            def.Filters = [new() { Field = "kostenstelle", Op = FilterOp.Eq, Values = ["garten"] }];
            OverviewResult c = Run(def, docs);
            Assert.Equal(2, c.Table.Rows.Count);
            Assert.Equal(["Auswahlwert ‚garten‘ gibt es bei ‚Kostenstelle‘ nicht mehr – Filter ignoriert."], c.Problems);
        }

        [Fact]
        public void NewerFormat_Problem()
        {
            var def = new OverviewDef { Format = OverviewDef.CurrentFormat + 1, Name = "N", Layout = OverviewLayout.List, Columns = ["@absender"] };
            OverviewResult r = Run(def, FilterDocs);
            Assert.Equal(["Die Übersicht stammt aus einer neueren Fassung von ai.TRI – nicht alles wird verstanden."], r.Problems);
            Assert.Equal(4, r.Table.Rows.Count);
        }

        public static TheoryData<string> Hostile =>
        [
            """{ "name": "x", "layout": "pie", "filters": [ { "field": "@betrag", "op": "regex", "values": ["1"] } ] }""",
            """{ "name": "x", "filters": [ { "field": "@betrag", "op": "gt", "values": ["viel"] }, { "field": "@datum", "op": "lt", "values": ["2025-13-45"] } ] }""",
            """{ "name": "x", "filters": [ { "field": "@betrag", "op": "between", "values": ["1"] }, { "field": "@absender", "op": "in", "values": [] }, { "field": "@absender", "op": "eq" } ] }""",
            """{ "name": "x", "period": { "lastYears": 2147483647 } }""",
            """{ "name": "x", "period": { "lastYears": -5, "from": "gestern", "to": "2025-02-30" } }""",
            """{ "name": "x", "types": null, "clients": [null, "privat"], "filters": [null], "columns": [null, "@betrag"], "measures": [null], "sort": [null, { "by": null }] }""",
            """{ "name": "x", "layout": "grouped", "groupBy": ["@objekt", "@absender", "@typ", "@jahr", "gibtsnicht"], "measures": [ { "fn": "median", "field": "@betrag" }, { "fn": "sum" }, { "fn": "avg", "field": "@absender" } ] }""",
            """{ "name": "x", "layout": "crosstab", "columnsBy": "gibtsnicht", "measures": [] }""",
            """{ "name": "x", "layout": "crosstab", "groupBy": ["@datei"], "columnsBy": "@datei", "measures": [ { "fn": "count" }, { "fn": "sum", "field": "@betrag" } ] }""",
            """{ "format": 99, "name": "x", "source": "tasks", "layout": 7, "sort": [ { "by": "@measure" }, { "by": "ganzneu", "desc": true } ] }""",
            """{ "name": "x", "filters": [ { "field": "@betrag", "op": "eq", "values": [12.5, true, {"a": 1}] }, { "field": "kostenstelle", "op": "in", "values": ["immobilie", "mond"] } ] }""",
            """{ "name": "x", "types": ["rechnung", 5], "filters": [ { "field": "\u0001\u202E", "op": "eq", "values": ["x"] } ] }""",
        ];

        [Theory]
        [MemberData(nameof(Hostile))]
        public void Hostile_NeverThrows_ProblemsAndErrors(string json)
        {
            // unbekannte Aufzählungswerte, Zahlen statt Text in Listen, null: alles lesbar
            OverviewDef def = Assert.IsType<OverviewDef>(JsonSerializer.Deserialize<OverviewDef>(json, OverviewDef.JsonOptions));
            DocRecord[] docs = [.. FilterDocs, .. Enumerable.Range(0, 300).Select(i => Bill("z" + i, "Absender " + i, "2025-01-01", "1.00"))];
            OverviewResult r = CustomOverviews.Build(def, Data(docs), null, Today);
            Assert.NotEmpty(r.Problems);
            Assert.NotEmpty(CustomOverviews.Validate(def));
            Assert.All(r.Problems, p => Assert.DoesNotContain(p, c => char.IsControl(c) || c == '\u202E'));
        }

        [Fact]
        public void Hostile_ManyColumns_RestCombined()
        {
            DocRecord[] docs = [.. Enumerable.Range(0, 300).Select(i => Bill("z" + i, "Absender " + i.ToString("000"), "2025-01-01", "1.00"))];
            var def = new OverviewDef { Name = "x", Layout = OverviewLayout.Crosstab, GroupBy = ["@typ"], ColumnsBy = "@absender", Measures = [Count()] };
            OverviewResult r = Run(def, docs);
            Assert.True(r.Table.Columns.Count < 110);
            Assert.Equal("(weitere)", r.Table.Columns[^2].Name);
            Assert.Equal("300", r.Table.Rows[0].Cells[^1]);   // die Zeilensumme enthält alles
            Assert.Single(r.Problems);
        }

        // ---------- Prüfen ----------

        [Fact]
        public void Validate_SumOnTextField_Error()
        {
            var def = new OverviewDef { Name = "S", Layout = OverviewLayout.Grouped, GroupBy = ["@objekt"], Measures = [Sum("@absender")] };
            Assert.Equal(["Kennzahl „Summe“ braucht ein Betrags- oder Zahlenfeld (Absender ist keins)."], CustomOverviews.Validate(def));
            def.Measures = [Sum("@betrag"), Count()];
            Assert.Empty(CustomOverviews.Validate(def));
        }

        [Fact]
        public void Validate_MoreThanTwoGroups_Error()
        {
            var def = new OverviewDef { Name = "G", Layout = OverviewLayout.Grouped, GroupBy = ["@objekt", "@absender", "@typ"], Measures = [Count()] };
            Assert.Equal(["Höchstens zwei Gruppierungen."], CustomOverviews.Validate(def));
            def.GroupBy = ["@objekt", "@absender"];
            Assert.Empty(CustomOverviews.Validate(def));
            // Build rechnet trotzdem: die ersten zwei, mit Problem
            def.GroupBy = ["@objekt", "@absender", "@typ"];
            Assert.Equal(["Höchstens zwei Gruppierungen – weitere ignoriert."], Run(def, FilterDocs).Problems);
        }

        [Fact]
        public void Validate_EmptyName_Error()
        {
            var def = new OverviewDef { Name = "  ", Layout = OverviewLayout.List, Columns = ["@absender"] };
            Assert.Equal(["Die Übersicht braucht einen Namen."], CustomOverviews.Validate(def));
            def.Name = "Rechnungen 2025";
            Assert.Empty(CustomOverviews.Validate(def));
            def.Name = "Rechnungen\u202E2025";
            Assert.Equal(["Der Name darf keine Steuerzeichen enthalten."], CustomOverviews.Validate(def));   // ein Satz wie die übrigen Meldungen
            Assert.Equal("Rechnungen?2025", Run(def, FilterDocs).Table.Title);
        }

        [Fact]
        public void Validate_LayoutRules()
        {
            Assert.Contains("Die Liste braucht mindestens eine Spalte.", CustomOverviews.Validate(new OverviewDef { Name = "x" }));
            Assert.Contains("Die Kreuztabelle braucht genau ein Zeilenfeld.", CustomOverviews.Validate(new OverviewDef { Name = "x", Layout = OverviewLayout.Crosstab, ColumnsBy = "@jahr", Measures = [Count()] }));
            Assert.Contains("Die Kreuztabelle braucht ein Spaltenfeld.", CustomOverviews.Validate(new OverviewDef { Name = "x", Layout = OverviewLayout.Crosstab, GroupBy = ["@objekt"], Measures = [Count()] }));
            Assert.Contains("Die Kreuztabelle zeigt genau eine Kennzahl.", CustomOverviews.Validate(new OverviewDef { Name = "x", Layout = OverviewLayout.Crosstab, GroupBy = ["@objekt"], ColumnsBy = "@jahr" }));
            Assert.Contains("Gruppiert braucht ein oder zwei Gruppierfelder.", CustomOverviews.Validate(new OverviewDef { Name = "x", Layout = OverviewLayout.Grouped, Measures = [Count()] }));
            Assert.Contains("Mindestens eine Kennzahl.", CustomOverviews.Validate(new OverviewDef { Name = "x", Layout = OverviewLayout.Grouped, GroupBy = ["@objekt"] }));
            Assert.Contains("Sortierung nach der Kennzahl gibt es nur gruppiert und in der Kreuztabelle.",
                CustomOverviews.Validate(new OverviewDef { Name = "x", Columns = ["@absender"], Sort = [new() { By = OverviewDef.ByMeasure }] }));
            Assert.Contains("Zeitraum: „von“ liegt nach „bis“.", CustomOverviews.Validate(new OverviewDef { Name = "x", Columns = ["@absender"], Period = new() { From = "2025-02-01", To = "2025-01-01" } }));
        }

        // ---------- Leistung ----------

        [Fact]
        public void Build_10000Docs_Runs()
        {
            // die Zeitgrenze (< 1 s) prüft der Selbsttest; hier: alle Darstellungen über 10.000 Belege rechnen richtig
            string[] types = ["rechnung", "immobilienrechnung", "versorgerabrechnung", "vertrag"];
            var docs = new List<DocRecord>(10000);
            for (int i = 0; i < 10000; i++)
            {
                var f = new List<DocField> { F("objekt", "Haus " + (char)('A' + i % 5)), F("kostenstelle", i % 2 == 0 ? "immobilie" : "energie") };
                if (i % 97 != 0) f.Add(F("belegdatum", $"{2015 + i % 12}-{1 + i % 12:00}-{1 + i % 28:00}"));
                if (i % 89 != 0) f.Add(F("brutto", (i % 500 + 0.25m).ToString(System.Globalization.CultureInfo.InvariantCulture)));
                if (i % 20 == 0) f.Add(F("waehrung", "CHF"));
                docs.Add(DocAt("s" + i, types[i % types.Length], "Absender " + i % 50, i % 10 == 0 ? "Firma" : "privat", null, [.. f]));
            }
            Overviews.Data data = Data(docs, [.. Enumerable.Range(0, 2000).Select(i => Task("s" + i * 5, i % 2 == 0 ? TaskState.Open : TaskState.Done))]);
            var defs = new List<OverviewDef>
            {
                new() { Name = "L", Layout = OverviewLayout.List, Columns = ["@datum", "@absender", "@objekt", "@betrag", "@zahlungsstand", "kostenstelle"],
                    Sort = [new() { By = "@objekt" }, new() { By = "@betrag", Desc = true }], Filters = [new() { Field = "@absender", Op = FilterOp.Contains, Values = ["1"] }] },
                new() { Name = "G", Layout = OverviewLayout.Grouped, GroupBy = ["@objekt", "@absender"], Measures = [Count(), Sum("@betrag"), new() { Fn = MeasureFn.Avg, Field = "@betrag" }],
                    Sort = [new() { By = OverviewDef.ByMeasure, Desc = true }] },
                new() { Name = "K", Layout = OverviewLayout.Crosstab, GroupBy = ["@absender"], ColumnsBy = "@jahr", Measures = [Sum("@betrag")], Period = new() { LastYears = 8 } },
            };
            defs.AddRange(new[] { OverviewKind.Invoices, OverviewKind.InvoicesBySender, OverviewKind.InvoicesByObject }.Select(k => OverviewTemplates.For(k) ?? new OverviewDef()));
            foreach (OverviewDef def in defs)
            {
                OverviewResult r = CustomOverviews.Build(def, data, null, Today);
                Assert.Empty(r.Problems);
                Assert.NotEmpty(r.Table.Rows);
            }
            // Gesamtzahl der gruppierten Übersicht: alle Belege, nach Währung getrennt
            OverviewResult g = CustomOverviews.Build(defs[1], data, null, Today);
            Assert.Equal(10000, g.Table.Rows.Where(x => x.Total && x.Cells[0] == "Summe").Sum(x => int.Parse(x.Cells[3], System.Globalization.NumberStyles.AllowThousands, System.Globalization.CultureInfo.CurrentCulture)));
        }

        // ---------- JSON ----------

        const string Example = """
            { "format": 1, "name": "Handwerkerleistungen je Objekt und Jahr", "description": "nur §35a-fähige Anteile", "source": "documents",
              "types": ["immobilienrechnung"], "clients": [], "period": { "lastYears": 5 },
              "filters": [ { "field": "lohnanteil", "op": "notEmpty", "values": [] } ],
              "layout": "crosstab", "groupBy": ["@objekt"], "columnsBy": "@jahr",
              "measures": [ { "fn": "sum", "field": "lohnanteil" } ], "sort": [ { "by": "@measure", "desc": true } ], "totals": true }
            """;

        static string Compact(string json) => JsonSerializer.Serialize(JsonDocument.Parse(json).RootElement);

        [Fact]
        public void Json_SerializesToBriefExample_AndBack()
        {
            var def = new OverviewDef
            {
                Name = "Handwerkerleistungen je Objekt und Jahr", Description = "nur §35a-fähige Anteile", Types = ["immobilienrechnung"],
                Period = new() { LastYears = 5 }, Filters = [new() { Field = "lohnanteil", Op = FilterOp.NotEmpty }],
                Layout = OverviewLayout.Crosstab, GroupBy = ["@objekt"], ColumnsBy = "@jahr", Measures = [new() { Fn = MeasureFn.Sum, Field = "lohnanteil" }],
                Sort = [new() { By = OverviewDef.ByMeasure, Desc = true }],
            };
            string json = JsonSerializer.Serialize(def, OverviewDef.JsonOptions);
            Assert.Equal(Compact(Example), Compact(json));
            Assert.Contains("§35a-fähige", json);   // menschenlesbar, ohne \u-Maskierung
            Assert.Empty(CustomOverviews.Validate(def));

            OverviewDef back = Assert.IsType<OverviewDef>(JsonSerializer.Deserialize<OverviewDef>(Example, OverviewDef.JsonOptions));
            Assert.Equal(Compact(json), Compact(JsonSerializer.Serialize(back, OverviewDef.JsonOptions)));
        }

        [Fact]
        public void Json_MissingFieldsDefaults_UnknownIgnored_NullKeepsDefault()
        {
            OverviewDef d = Assert.IsType<OverviewDef>(JsonSerializer.Deserialize<OverviewDef>("""{ "name": "Kurz", "neuesFeld": { "a": [1] }, "types": null, "source": null, }""", OverviewDef.JsonOptions));
            Assert.Equal((1, "Kurz", "", "documents", OverviewLayout.List, true), (d.Format, d.Name, d.Description, d.Source, d.Layout, d.Totals));
            Assert.Empty(d.Types);
            Assert.Empty(d.Filters);
            Assert.NotNull(d.Period);
            Assert.Null(d.ColumnsBy);

            OverviewDef v = Assert.IsType<OverviewDef>(JsonSerializer.Deserialize<OverviewDef>("""{ "filters": [ { "field": "@betrag", "op": "Between", "values": [10, "20.5", null] } ] }""", OverviewDef.JsonOptions));
            Assert.Equal(FilterOp.Between, v.Filters[0].Op);
            Assert.Equal(["10", "20.5"], v.Filters[0].Values);
        }
    }
}
