using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static Aitri.Core.Tests.OverviewKit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Eingebaute Rechnungsübersichten als Vorlage: die Kopie rechnet für Belege in EUR mit Datum dieselben Zahlen wie das Original und zeigt
    /// zusätzlich, was das Original mit Hinweis weglässt (andere Währungen getrennt, ohne Datum unter „(ohne Angabe)“). Die eingebauten
    /// Übersichten bleiben unverändert.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class OverviewTemplateTests : IDisposable
    {
        readonly System.Globalization.CultureInfo _culture = System.Globalization.CultureInfo.CurrentCulture;

        public OverviewTemplateTests()
        {
            L.Init("de");
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        }

        public void Dispose() => System.Globalization.CultureInfo.CurrentCulture = _culture;

        static readonly OverviewKind[] Copyable = [OverviewKind.Invoices, OverviewKind.InvoicesBySender, OverviewKind.InvoicesByCostCenter, OverviewKind.InvoicesByObject, OverviewKind.InvoicesByCategory];

        static IEnumerable<(string, string?, bool)> Shape(ReportTable t) => t.Rows.Select(r => (string.Join("|", r.Cells), r.DocPath, r.Total));

        static OverviewDef Template(OverviewKind k) => Assert.IsType<OverviewDef>(OverviewTemplates.For(k));

        /// <summary>Rechnungen in EUR mit Datum und Betrag, mit allem, was die Langzeitvergleiche gruppieren, über mehrere Jahre mit Lücke.</summary>
        static DocRecord[] EurWithDate() =>
        [
            Bill("a1", "Stadtwerke Musterstadt", "2022-03-01", "100.00", extra: [F("kategorie", "wiederkehrend")]),
            Bill("a2", "Stadtwerke Musterstadt", "2024-03-01", "120.00", obj: "Haus B", extra: [F("kategorie", "wiederkehrend")]),
            Bill("a3", "Maler Beispiel", "2024-05-01", "1000.00", extra: [F("kategorie", "reparatur")]),
            Bill("a4", "maler beispiel", "2024-06-01", "500.00", type: "immobilienrechnung", extra: [F("kategorie", "sanierung")]),
            Bill("a5", "Beispiel GmbH", "2025-01-15", "80.50", obj: "Haus B", extra: [F("kategorie", "reparatur")]),
            DocAt("v1", "versorgerabrechnung", "Stadtwerke Musterstadt", "privat", null,
                F("belegdatum", "2025-02-01"), F("nachzahlung", "-40.00"), F("gebaeude", "Haus B"), F("kostenstelle", "energie"), F("kategorie", "wiederkehrend")),
            DocAt("g1", "gebuehrenbescheid", "Stadt Musterstadt", "privat", "2023-07-01",
                F("brutto", "300.00"), F("aktenzeichen", "AZ 7"), F("gebaeude", "Haus A"), F("kostenstelle", "immobilie"), F("kategorie", "wiederkehrend")),
            Bill("f1", "Beispiel AG", "2024-01-01", "999.00", client: "Firma", extra: [F("kategorie", "sonstiges")]),
            Doc("x1", "vertrag", "Beispiel Versicherung", F("belegdatum", "2024-01-01"), F("brutto", "55.00")),   // kein Rechnungstyp
        ];

        [Fact]
        public void Templates_OnlyFiveInvoiceKinds_CanCopy()
        {
            foreach (OverviewKind k in Enum.GetValues<OverviewKind>())
            {
                Assert.Equal(Copyable.Contains(k), OverviewTemplates.CanCopy(k));
                OverviewDef? def = OverviewTemplates.For(k);
                Assert.Equal(Copyable.Contains(k), def != null);
                if (def == null) continue;
                Assert.Empty(CustomOverviews.Validate(def));
                Assert.Equal(["rechnung", "immobilienrechnung", "gebuehrenbescheid", "versorgerabrechnung", "gesundheitsrechnung", "fahrzeugbeleg"], def.Types);
                Assert.NotSame(def, OverviewTemplates.For(k));   // jede Kopie eigenständig
            }
            Assert.Equal("Kopie von Rechnungen", Template(OverviewKind.Invoices).Name);
            Assert.Equal("Kopie von Rechnungen je Jahr nach Absender", Template(OverviewKind.InvoicesBySender).Name);
            OverviewDef bySender = Template(OverviewKind.InvoicesBySender);
            Assert.Equal((OverviewLayout.Crosstab, "@absender", "@jahr", MeasureFn.Sum, "@betrag"),
                (bySender.Layout, bySender.GroupBy.Single(), bySender.ColumnsBy, bySender.Measures.Single().Fn, bySender.Measures.Single().Field));
            Assert.Equal(["kostenstelle", "@objekt", "kategorie"],
                new[] { OverviewKind.InvoicesByCostCenter, OverviewKind.InvoicesByObject, OverviewKind.InvoicesByCategory }.Select(k => Template(k).GroupBy.Single()));
        }

        [Fact]
        public void Template_Invoices_SameRowsAndTotalsAsBuiltin()
        {
            DocRecord[] docs =
            [
                .. EurWithDate(),
                Bill("n1", "Ohne Datum GmbH", null, "70.00"),
                Bill("n2", "Ohne Betrag GmbH", "2024-06-01", null, extra: [F("rechnungsnummer", "R-1043"), F("faelligAm", "2024-07-01")]),
                Bill("c1", "Hotel Beispiel", "2024-06-01", "80.00", currency: "CHF", extra: [F("bezahlt", "ja")]),
                Bill("p1", "Beispiel Handwerk", "2024-06-01", "45.00"),
            ];
            Overviews.Data data = Data(docs, [Task("a3", TaskState.Open), Task("a5", TaskState.Done)], ["p1"]);
            OverviewDef def = Template(OverviewKind.Invoices);
            foreach (string? client in new[] { null, "privat", "Firma" })
            {
                ReportTable builtin = Overviews.Build(OverviewKind.Invoices, data, client, null);
                OverviewResult copy = CustomOverviews.Build(def, data, client, Today);
                Assert.Empty(copy.Problems);
                Assert.Equal(Shape(builtin), Shape(copy.Table));
                Assert.Equal(builtin.Columns, copy.Table.Columns);   // alle Spalten wie die eingebaute Liste, auch „Stand“ und „Fällig“
            }
            Assert.Equal("bezahlt", CustomOverviews.Build(def, data, null, Today).Table.Rows.Single(r => ShaOf(r) == "p1").Cells[8]);
        }

        [Fact]
        public void Template_InvoicesBySender_SameNumbersAsBuiltin_ForEurWithDate() => SameAsBuiltin(OverviewKind.InvoicesBySender);

        [Theory]
        [InlineData(OverviewKind.InvoicesByCostCenter)]
        [InlineData(OverviewKind.InvoicesByObject)]
        [InlineData(OverviewKind.InvoicesByCategory)]
        public void Template_InvoicesByField_SameNumbersAsBuiltin_ForEurWithDate(OverviewKind kind) => SameAsBuiltin(kind);

        static void SameAsBuiltin(OverviewKind kind)
        {
            Overviews.Data data = Data(EurWithDate());
            foreach (string? client in new[] { null, "privat" })
            {
                ReportTable builtin = Overviews.Build(kind, data, client, null);
                OverviewResult copy = CustomOverviews.Build(Template(kind), data, client, Today);
                Assert.Empty(copy.Problems);
                Assert.Equal(builtin.Columns, copy.Table.Columns);
                Assert.Equal(Shape(builtin), Shape(copy.Table));
                Assert.Empty(builtin.Notes);
                Assert.Empty(copy.Table.Notes);
                Assert.True(builtin.Rows.Count >= 3);
            }

            // dazu Rechnungen ohne Betrag (eine spätere beim selben Absender, eine allein und Jahre außerhalb) und eine mit leerem
            // Gruppierfeld: dieselben Jahre, Zeilen und Belege je Zeile wie das Original; leer heißt in der Kopie „(ohne Angabe)“
            DocRecord[] more =
            [
                .. EurWithDate(),
                Bill("m1", "Maler Beispiel", "2026-01-01", null, extra: [F("kategorie", "reparatur")]),
                Bill("m2", "Ohne Betrag GmbH", "2019-05-01", null, obj: "Haus C", extra: [F("kategorie", "sonstiges")]),
                DocAt("e1", "rechnung", null, "privat", null, F("belegdatum", "2023-02-01"), F("brutto", "60.00")),
            ];
            ReportTable original = Overviews.Build(kind, Data(more), null, null);
            OverviewResult wide = CustomOverviews.Build(Template(kind), Data(more), null, Today);
            Assert.Empty(wide.Problems);
            Assert.Equal(original.Columns, wide.Table.Columns);
            Assert.Equal(["2022", "2023", "2024", "2025"], wide.Table.Columns.Skip(1).SkipLast(1).Select(c => c.Name));   // nicht 2019 bis 2026
            Assert.Equal(Shape(original).Select(r => (r.Item1.Replace("(ohne)", "(ohne Angabe)"), r.Item2, r.Item3)), Shape(wide.Table));
            Assert.Contains("2 Belege ohne Betrag nicht summiert.", wide.Table.Notes);
            Assert.DoesNotContain(wide.Table.Rows, r => r.Cells[0] == "Ohne Betrag GmbH" || ShaOf(r) is "m1" or "m2");
            if (kind != OverviewKind.InvoicesBySender) Assert.Contains(wide.Table.Rows, r => r.Cells[0] == "(ohne Angabe)" && ShaOf(r) == "e1");
        }

        [Fact]
        public void Template_ShowsWhatBuiltinOmits()
        {
            DocRecord[] docs =
            [
                Bill("a1", "Stadtwerke Musterstadt", "2023-03-01", "100.00"),
                Bill("a2", "Maler Beispiel", "2024-05-01", "1000.00"),
                Bill("c1", "Hotel Beispiel", "2024-02-01", "80.00", currency: "CHF"),
                Bill("n1", "Maler Beispiel", null, "70.00"),
            ];
            ReportTable builtin = Overviews.Build(OverviewKind.InvoicesBySender, Data(docs), null, null);
            Assert.DoesNotContain(builtin.Rows, r => r.Cells[0] == "Hotel Beispiel");
            Assert.Equal(["2 Belege ohne Betrag, Datum oder in anderer Währung als EUR sind nicht mitgezählt."], builtin.Notes);
            Assert.Equal("1.000,00", builtin.Rows.Single(r => r.Cells[0] == "Maler Beispiel").Cells[^1]);

            OverviewResult copy = CustomOverviews.Build(Template(OverviewKind.InvoicesBySender), Data(docs), null, Today);
            Assert.Equal(["Absender", "Währung", "2023", "2024", "(ohne Angabe)", "Summe"], copy.Table.Columns.Select(c => c.Name));
            Assert.Equal(["Maler Beispiel", "EUR", "", "1.000,00", "70,00", "1.070,00"], Cells(copy.Table.Rows.Single(r => r.Cells[0] == "Maler Beispiel")));
            Assert.Equal(["Hotel Beispiel", "CHF", "", "80,00 CHF", "", "80,00 CHF"], Cells(copy.Table.Rows.Single(r => r.Cells[0] == "Hotel Beispiel")));
            Assert.Equal([["Summe", "CHF", "", "80,00 CHF", "", "80,00 CHF"], ["Summe", "EUR", "100,00", "1.000,00", "70,00", "1.170,00"]],
                copy.Table.Rows.Where(r => r.Total).Select(Cells));
            Assert.Contains("Beträge in 2 Währungen – getrennt summiert.", copy.Table.Notes);
            Assert.Contains("1 Beleg ohne Jahr steht unter „(ohne Angabe)“.", copy.Table.Notes);
        }

        [Fact]
        public void Builtins_Unchanged()
        {
            // Zahlungsstand nach dem Herauslösen von PayStateOf: wie bisher, bestätigter Kontoumsatz → bezahlt
            DocRecord[] docs =
            [
                Bill("a1", "Stadtwerke Musterstadt", "2025-03-01", "100.00", extra: [F("bezahlt", "ja")]),
                Bill("a2", "Beispiel Telefon", "2025-04-01", "50.00", extra: [F("zahlungsart", "karte")]),
                Bill("a3", "Maler Beispiel", "2025-05-01", "200.00"),
                Bill("a4", "Glaserei Muster", "2025-06-01", "300.00"),
                Bill("a5", "Beispiel GmbH", "2025-07-01", "400.00"),
                Bill("a6", "Beispiel AG", "2025-08-01", "500.00", extra: [F("bezahlt", "nein")]),
                Bill("a7", "Beispiel KG", "2025-09-01", "600.00"),
            ];
            Overviews.Data data = Data(docs, [Task("a3", TaskState.Open), Task("a4", TaskState.Done), Task("a6", TaskState.Waiting)], ["a7"]);
            ReportTable t = Overviews.Build(OverviewKind.Invoices, data, null, null);
            Assert.Equal(["bezahlt", "bezahlt", "offen", "bezahlt", "unbekannt", "offen", "bezahlt"], t.Rows.Where(r => !r.Total).Select(r => r.Cells[8]));
            Assert.Equal(["Summe", "", "", "", "", "", "", "2.150,00", "", ""], Cells(t.Rows[^1]));
            Assert.Equal(["a1", "a2", "a4", "a7"], Overviews.Build(OverviewKind.Invoices, data, null, PayState.Paid).Rows.Where(r => !r.Total).Select(ShaOf));
        }
    }
}
