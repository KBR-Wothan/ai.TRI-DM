using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static Aitri.Core.Tests.OverviewKit;

namespace Aitri.Core.Tests
{
    /// <summary>Feldkatalog der eigenen Übersichten: gemeinsame Felder, Typfelder (je Schlüssel einmal), abgeleitete Felder mit den Regeln der eingebauten Übersichten.</summary>
    [Collection(LanguageCollection.Name)]
    public class OverviewFieldsTests : IDisposable
    {
        readonly System.Globalization.CultureInfo _culture = System.Globalization.CultureInfo.CurrentCulture;

        public OverviewFieldsTests()
        {
            L.Init("de");
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        }

        public void Dispose() => System.Globalization.CultureInfo.CurrentCulture = _culture;

        [Fact]
        public void Fields_All_CommonTypeAndDerived_NoDuplicates()
        {
            IReadOnlyList<OverviewField> all = OverviewFields.All;
            Assert.Equal(all.Count, all.Select(f => f.Key).Distinct(StringComparer.Ordinal).Count());
            // jedes Feld der Belegdaten genau einmal, dazu die zwölf abgeleiteten
            Assert.Equal(DocTypes.AllFieldKeys.OrderBy(k => k, StringComparer.Ordinal), all.Where(f => !f.Derived).Select(f => f.Key).OrderBy(k => k, StringComparer.Ordinal));
            string[] derived = ["@typ", "@mandant", "@absender", "@betrag", "@waehrung", "@objekt", "@nummer", "@datum", "@jahr", "@monat", "@zahlungsstand", "@datei"];
            Assert.Equal(derived, all.Where(f => f.Derived).Select(f => f.Key));
            Assert.All(all.Where(f => f.Derived), f => Assert.StartsWith("@", f.Key));
            Assert.All(all.Where(f => !f.Derived), f => Assert.False(f.Key.StartsWith('@')));

            OverviewField brutto = Assert.IsType<OverviewField>(OverviewFields.Get("brutto"));
            Assert.Equal((DocFieldKind.Amount, "Brutto"), (brutto.Kind, brutto.Name));
            Assert.Empty(brutto.Types);   // gemeinsames Feld: alle Typen
            OverviewField nachzahlung = Assert.IsType<OverviewField>(OverviewFields.Get("nachzahlung"));
            Assert.Equal(["versorgerabrechnung", "steuerbescheid"], nachzahlung.Types);   // Typfeld zweier Typen: einmal, mit beiden
            Assert.Equal(["immobilie", "energie", "gesundheit", "privat"], OverviewFields.Get("kostenstelle")?.Choices);
            Assert.Equal(DocFieldKind.Amount, OverviewFields.Get("@betrag")?.Kind);
            Assert.Equal(DocFieldKind.Date, OverviewFields.Get("@datum")?.Kind);
            Assert.Equal(DocTypes.Types.Select(t => t.Key), OverviewFields.Get("@typ")?.Choices);
            Assert.Equal(["offen", "bezahlt", "unbekannt"], OverviewFields.Get("@zahlungsstand")?.Choices);
            Assert.Null(OverviewFields.Get("objekt2"));
            Assert.Null(OverviewFields.Get(""));
        }

        [Fact]
        public void Fields_SameKeyDifferentKinds_OneEntryAsText()
        {
            // „einheit“: Text bei der Immobilienrechnung, Auswahl bei der Versorgerabrechnung → ein Eintrag, Text, ohne feste Werte
            OverviewField e = Assert.IsType<OverviewField>(OverviewFields.Get("einheit"));
            Assert.Equal(DocFieldKind.Text, e.Kind);
            Assert.Null(e.Choices);
            Assert.Equal(["immobilienrechnung", "versorgerabrechnung"], e.Types);
        }

        [Fact]
        public void Derived_BetragObjektNummerDatumJahr_FallbackRules()
        {
            OverviewContext ctx = OverviewContext.Of([], null);
            string? V(DocRecord d, string key) => OverviewFields.Value(d, key, ctx);

            // Betrag: brutto, bei der Versorgerabrechnung ersatzweise die Nachzahlung – bei anderen Typen nicht
            Assert.Equal("120.00", V(Doc("b1", "rechnung", "Beispiel GmbH", F("brutto", "120.00"), F("nachzahlung", "5.00")), "@betrag"));
            Assert.Equal("-12.50", V(Doc("b2", "versorgerabrechnung", "Stadtwerke Musterstadt", F("nachzahlung", "-12.50")), "@betrag"));
            Assert.Null(V(Doc("b3", "steuerbescheid", "Finanzamt Musterstadt", F("nachzahlung", "300.00")), "@betrag"));
            // Objekt: objekt, sonst gebaeude
            Assert.Equal("Haus A", V(Doc("o1", "immobilienrechnung", "x", F("objekt", "Haus A"), F("gebaeude", "Haus B")), "@objekt"));
            Assert.Equal("Haus B", V(Doc("o2", "immobilienrechnung", "x", F("gebaeude", "Haus B")), "@objekt"));
            // Nummer: rechnungsnummer, sonst aktenzeichen
            Assert.Equal("R-1043", V(Doc("n1", "rechnung", "x", F("rechnungsnummer", "R-1043"), F("aktenzeichen", "AZ 7")), "@nummer"));
            Assert.Equal("AZ 7", V(Doc("n2", "gebuehrenbescheid", "x", F("aktenzeichen", "AZ 7")), "@nummer"));
            // Datum: belegdatum, sonst Dokumentdatum; Jahr und Monat daraus
            DocRecord d1 = Doc("d1", "rechnung", "x", F("belegdatum", "2025-03-07"));
            DocRecord d2 = DocAt("d2", "rechnung", "x", "privat", "2024-11-30");
            Assert.Equal(("2025-03-07", "2025", "3"), (V(d1, "@datum"), V(d1, "@jahr"), V(d1, "@monat")));
            Assert.Equal(("2024-11-30", "2024", "11"), (V(d2, "@datum"), V(d2, "@jahr"), V(d2, "@monat")));
            DocRecord d3 = Doc("d3", "rechnung", "x");
            Assert.All(new[] { "@datum", "@jahr", "@monat" }, k => Assert.Null(V(d3, k)));
            // Währung: waehrung, sonst EUR; Absender leer → „(Absender unbekannt)“; Typ, Mandant, Dateiname
            Assert.Equal("CHF", V(Doc("w1", "rechnung", "x", F("waehrung", "CHF")), "@waehrung"));
            Assert.Equal("EUR", V(d3, "@waehrung"));
            Assert.Equal("(Absender unbekannt)", V(Doc("s1", "rechnung", "  "), "@absender"));
            Assert.Equal("(Absender unbekannt)", V(Doc("s2", "rechnung", null), "@absender"));
            Assert.Equal(("rechnung", "privat", "d3.pdf"), (V(d3, "@typ"), V(d3, "@mandant"), V(d3, "@datei")));
            // Felder der Belegdaten roh; fehlend → null; unbekannt → null
            Assert.Equal("immobilie", V(Doc("k1", "rechnung", "x", F("kostenstelle", "immobilie")), "kostenstelle"));
            Assert.Null(V(d3, "kostenstelle"));
            Assert.Null(V(d3, "gibtsnicht"));
        }

        [Fact]
        public void Derived_Zahlungsstand_SameAsBuiltin_IncludesConfirmedPayment()
        {
            DocRecord[] docs =
            [
                Bill("a1", "Stadtwerke Musterstadt", "2025-03-01", "100.00", extra: F("bezahlt", "ja")),
                Bill("a2", "Beispiel Telefon", "2025-04-01", "50.00", extra: F("zahlungsart", "lastschrift")),
                Bill("a3", "Maler Beispiel", "2025-05-01", "200.00"),
                Bill("a4", "Glaserei Muster", "2025-06-01", "300.00"),
                Bill("a5", "Dachdecker Muster", "2025-07-01", "400.00"),
                Bill("a6", "Beispiel GmbH", "2025-08-01", "500.00"),
                Bill("a7", "Beispiel AG", "2025-09-01", "600.00", extra: F("bezahlt", "nein")),
            ];
            TaskItem[] tasks = [Task("a3", TaskState.Open), Task("a4", TaskState.Done)];
            string[] paid = ["a6"];   // bestätigt zugeordneter Kontoumsatz (Stufe F)
            OverviewContext ctx = OverviewContext.Of(tasks, paid);
            Dictionary<string, PayState> builtin = Overviews.Invoices(docs, tasks, paid).ToDictionary(r => r.Sha, r => r.State);
            string Key(PayState s) => s switch { PayState.Open => "offen", PayState.Paid => "bezahlt", _ => "unbekannt" };
            Assert.All(docs, d => Assert.Equal(Key(builtin[d.Sha]), OverviewFields.Value(d, "@zahlungsstand", ctx)));
            Assert.Equal("bezahlt", OverviewFields.Value(docs[5], "@zahlungsstand", ctx));
            Assert.Equal("unbekannt", OverviewFields.Value(docs[5], "@zahlungsstand", OverviewContext.Of(tasks, null)));

            // in der Liste angezeigt wie in der eingebauten Übersicht
            var def = new OverviewDef { Name = "Stand", Layout = OverviewLayout.List, Columns = ["@absender", "@zahlungsstand"] };
            OverviewResult r = CustomOverviews.Build(def, Data(docs, tasks, paid), null, Today);
            Assert.Equal(["bezahlt", "bezahlt", "offen", "bezahlt", "unbekannt", "bezahlt", "offen"], r.Table.Rows.Select(x => x.Cells[1]));
        }
    }
}
