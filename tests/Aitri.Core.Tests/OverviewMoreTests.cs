using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Stufe E: Typfelder Prio 4–6, neue Regeln (HU, Leasingende, Mahnung, Einreichen) und die weiteren Übersichten.</summary>
    [Collection(LanguageCollection.Name)]
    public class OverviewMoreTests : IDisposable
    {
        readonly System.Globalization.CultureInfo _culture = System.Globalization.CultureInfo.CurrentCulture;

        public OverviewMoreTests()
        {
            L.Init("de");
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        }

        public void Dispose() => System.Globalization.CultureInfo.CurrentCulture = _culture;

        static DocField F(string name, string value) => new() { Name = name, Value = value, Certainty = Certainty.High, Page = 1 };

        static DocRecord Doc(string sha, string type, string sender, params DocField[] fields)
            => new(sha, @"C:\Archiv\" + sha + ".pdf", "privat", type, sender, null, "", "person", "Belege", "ki", DateTime.UtcNow, DateTime.UtcNow, fields, [], false);

        static Overviews.Data Data(IEnumerable<DocRecord> docs, IEnumerable<TaskItem>? tasks = null)
            => new(docs.ToList(), (tasks ?? []).ToList(), [], [], []);

        static TaskItem Task(string sha, string rule, TaskState state) => new(1, "privat", "t", state, null, null, "regel", rule, sha, null, false, "", DateTime.UtcNow, DateTime.UtcNow, []);

        static ReportTable Build(OverviewKind k, IEnumerable<DocRecord> docs, IEnumerable<TaskItem>? tasks = null) => Overviews.Build(k, Data(docs, tasks), null, null);

        // ---------- Typfelder ----------

        [Fact]
        public void Types_Prio4to6_HaveFields_InSchemaAndParse()
        {
            foreach (string t in new[] { "steuerbescheid", "fahrzeugbeleg", "darlehenKontoauszug", "gesundheitsrechnung", "bestellung" })
                Assert.NotEmpty(DocTypes.Type(t)!.Fields);
            Assert.Contains("tuevBis", DocTypes.AllFieldKeys);
            Assert.Equal(DocTypes.AllFieldKeys.Count, DocTypes.AllFieldKeys.Distinct().Count());
            // ein Steuerbescheid mit Einspruchsfrist und Erstattung
            string json = "{\"typ\":\"steuerbescheid\",\"adressat\":\"\",\"adressatArt\":\"person\",\"felder\":["
                + "{\"name\":\"steuerart\",\"wert\":\"einkommensteuer\",\"sicherheit\":\"high\",\"seite\":1,\"fundstelle\":\"\"},"
                + "{\"name\":\"nachzahlung\",\"wert\":\"-412.50\",\"sicherheit\":\"high\",\"seite\":1,\"fundstelle\":\"\"},"
                + "{\"name\":\"widerspruchBis\",\"wert\":\"2026-03-10\",\"sicherheit\":\"high\",\"seite\":1,\"fundstelle\":\"\"},"
                + "{\"name\":\"tuevBis\",\"wert\":\"2026-03-10\",\"sicherheit\":\"high\",\"seite\":1,\"fundstelle\":\"\"}]}";
            using JsonDocument d = JsonDocument.Parse(json);
            DocData data = DocDataAnswer.Parse(d.RootElement, out _)!;
            Assert.Equal("-412.50", data.Value("nachzahlung"));
            Assert.Null(data.Value("tuevBis"));   // gehört zum Fahrzeugbeleg
            Assert.Contains("Steuerart", DocTypes.FieldName("steuerart"));
            // die Einspruchsfrist führt zur Aufgabe
            Assert.Contains(TaskRules.For("sha1", data, "Finanzamt"), t => t.Rule == "rechtsbehelf" && t.Due == new DateOnly(2026, 3, 10));
        }

        // ---------- Regeln ----------

        [Fact]
        public void Rules_Vehicle_Reminder_Health()
        {
            var car = new DocData { Type = "fahrzeugbeleg" };
            car.Fields.AddRange([F("kennzeichen", "P-AB 123"), F("tuevBis", "2027-05-31"), F("leasingEnde", "2028-01-31")]);
            List<TaskDraft> t = TaskRules.For("sha1", car, "Autohaus").ToList();
            Assert.Contains(t, x => x.Rule == "hu" && x.Due == new DateOnly(2027, 5, 31) && x.Title.Contains("P-AB 123"));
            Assert.Contains(t, x => x.Rule == "leasingende" && x.Remind == new DateOnly(2027, 11, 2));

            var dun = new DocData { Type = "bestellung" };
            dun.Fields.AddRange([F("mahnstufe", "2"), F("bezugRechnung", "R-77"), F("faelligAm", "2026-01-20")]);
            Assert.Contains(TaskRules.For("sha1", dun, "Versand"), x => x.Rule == "mahnung" && x.Title.Contains("R-77") && x.Due == new DateOnly(2026, 1, 20));
            var order = new DocData { Type = "bestellung" };
            order.Fields.Add(F("bestellnummer", "B1"));
            Assert.DoesNotContain(TaskRules.For("sha1", order, "Versand"), x => x.Rule == "mahnung");

            var health = new DocData { Type = "gesundheitsrechnung" };
            Assert.Contains(TaskRules.For("sha1", health, "Praxis"), x => x.Rule == "einreichen");
            health.Fields.Add(F("eingereicht", "ja"));
            Assert.DoesNotContain(TaskRules.For("sha1", health, "Praxis"), x => x.Rule == "einreichen");
        }

        // ---------- Übersichten ----------

        [Fact]
        public void OpenItems_ChainsReminders_SkipsPaid()
        {
            var docs = new[]
            {
                Doc("r1", "rechnung", "Versand", F("belegdatum", "2025-01-05"), F("brutto", "80.00"), F("rechnungsnummer", "R-77"), F("faelligAm", "2025-01-19")),
                Doc("r2", "rechnung", "Telekom", F("belegdatum", "2025-02-01"), F("brutto", "40.00"), F("zahlungsart", "lastschrift")),
                Doc("m1", "bestellung", "Versand", F("belegdatum", "2025-02-01"), F("mahnstufe", "1"), F("bezugRechnung", "r 77")),
                Doc("m2", "bestellung", "Versand", F("belegdatum", "2025-03-01"), F("mahnstufe", "2"), F("bezugRechnung", "R-77")),
                Doc("m3", "bestellung", "Inkasso", F("belegdatum", "2025-03-01"), F("mahnstufe", "1"), F("bezugRechnung", "X-1")),
            };
            ReportTable t = Build(OverviewKind.OpenItems, docs);
            Assert.Equal(2, t.Rows.Count);
            ReportRow r = t.Rows[0];
            Assert.Equal("Versand", r.Cells[1]);
            Assert.Equal("2", r.Cells[6]);
            Assert.Equal("2", r.Cells[7]);
            Assert.True(r.Warning);
            Assert.Equal("Mahnung ohne Rechnung", t.Rows[1].Cells[5]);
        }

        [Fact]
        public void Ancillary_ByBuildingUnitKind_PerYear()
        {
            var docs = new[]
            {
                Doc("a", "immobilienrechnung", "Hausmeister", F("belegdatum", "2024-12-20"), F("leistungBis", "2024-12-31"), F("brutto", "600.00"),
                    F("umlagefaehig", "ja"), F("gebaeude", "Villa"), F("betrkvKostenart", "Hauswart")),
                Doc("b", "immobilienrechnung", "Hausmeister", F("belegdatum", "2026-01-10"), F("leistungBis", "2025-12-31"), F("brutto", "650.00"),
                    F("umlagefaehig", "ja"), F("gebaeude", "Villa"), F("betrkvKostenart", "Hauswart")),
                Doc("c", "gebuehrenbescheid", "Stadt", F("belegdatum", "2025-02-01"), F("brutto", "300.00"), F("umlagefaehig", "ja"), F("gebaeude", "Villa"),
                    F("gebuehrenart", "Müllabfuhr")),
                Doc("d", "immobilienrechnung", "Maler", F("belegdatum", "2025-05-01"), F("brutto", "5000.00"), F("umlagefaehig", "nein")),
            };
            ReportTable t = Build(OverviewKind.AncillaryCosts, docs);
            Assert.Equal(["Gebäude", "Einheit", "Kostenart", "2024", "2025", "Summe"], t.Columns.Select(c => c.Name));
            ReportRow hw = t.Rows.Single(r => r.Cells[2] == "Hauswart");
            Assert.Equal("600,00", hw.Cells[3]);
            Assert.Equal("650,00", hw.Cells[4]);   // Jahr = Ende des Leistungszeitraums
            Assert.Equal("1.550,00", t.Rows[^1].Cells[^1]);
        }

        [Fact]
        public void Contracts_LatestAndPremiumHistory_FlagsRaise()
        {
            var docs = new[]
            {
                Doc("v1", "vertrag", "Allianz", F("belegdatum", "2024-01-02"), F("vertragsnummer", "H-1"), F("beitrag", "300.00"), F("zahlweise", "jaehrlich")),
                Doc("v2", "vertrag", "Allianz", F("belegdatum", "2025-01-02"), F("vertragsnummer", "H-1"), F("beitrag", "330.00"),
                    F("naechsterKuendigungstermin", "2026-01-01"), F("kuendigungsfrist", "3 Monate")),
                Doc("v3", "vertrag", "HUK", F("belegdatum", "2025-03-01"), F("vertragsnummer", "K-9"), F("beitrag", "500.00")),
            };
            ReportTable t = Build(OverviewKind.Contracts, docs);
            Assert.Equal(2, t.Rows.Count);
            ReportRow a = t.Rows[0];
            Assert.Equal("330,00", a.Cells[3]);
            Assert.Equal("jaehrlich", a.Cells[4]);
            Assert.Equal("01.01.2026", a.Cells[6]);
            Assert.Equal("300,00", a.Cells[8]);
            Assert.Equal("330,00", a.Cells[9]);
            Assert.True(a.Warning);
            Assert.False(t.Rows[1].Warning);
        }

        [Fact]
        public void Taxes_And_Wages()
        {
            var docs = new[]
            {
                Doc("s1", "steuerbescheid", "Finanzamt", F("belegdatum", "2025-06-01"), F("steuerart", "einkommensteuer"), F("steuerjahr", "2024"),
                    F("festgesetzt", "10000.00"), F("nachzahlung", "-412.50")),
                Doc("h1", "immobilienrechnung", "Handwerker", F("belegdatum", "2024-04-01"), F("brutto", "1000.00"), F("lohnanteil", "400.00")),
                Doc("h2", "rechnung", "Gärtner", F("belegdatum", "2025-04-01"), F("brutto", "300.00"), F("lohnanteil", "250.00")),
            };
            ReportTable t = Build(OverviewKind.Taxes, docs);
            ReportRow r = Assert.Single(t.Rows);
            Assert.Equal("Einkommensteuer", r.Cells[1]);
            Assert.Equal("-412,50", r.Cells[6]);
            ReportTable w = Build(OverviewKind.TaxWages, docs);
            Assert.Equal("400,00", w.Rows.Single(x => x.Cells[0] == "Handwerker").Cells[2]);
            Assert.Equal("650,00", w.Rows[^1].Cells[^1]);
        }

        [Fact]
        public void Vehicles_Loans_Health()
        {
            var docs = new[]
            {
                Doc("f1", "fahrzeugbeleg", "Tankstelle", F("belegdatum", "2025-01-10"), F("brutto", "80.00"), F("kennzeichen", "P-AB 1"), F("fahrzeugkosten", "kraftstoff"),
                    F("kilometerstand", "45000")),
                Doc("f2", "fahrzeugbeleg", "Werkstatt", F("belegdatum", "2025-06-10"), F("brutto", "420.00"), F("kennzeichen", "P-AB 1"), F("fahrzeugkosten", "werkstatt"),
                    F("tuevBis", "2027-06-30")),
                Doc("d1", "darlehenKontoauszug", "Bank", F("stichtag", "2024-12-31"), F("vertragsnummer", "D1"), F("zinsen", "900.00"), F("tilgung", "3000.00"), F("restschuld", "50000.00")),
                Doc("d2", "darlehenKontoauszug", "Bank", F("stichtag", "2025-12-31"), F("vertragsnummer", "D1"), F("zinsen", "850.00"), F("tilgung", "3050.00"), F("restschuld", "46950.00")),
                Doc("g1", "gesundheitsrechnung", "Praxis", F("belegdatum", "2025-02-01"), F("brutto", "200.00"), F("erstattet", "150.00"), F("erstattungsstelle", "pkv")),
                Doc("g2", "gesundheitsrechnung", "Zahnarzt", F("belegdatum", "2025-03-01"), F("brutto", "500.00")),
                Doc("g3", "gesundheitsrechnung", "Labor", F("belegdatum", "2025-04-01"), F("brutto", "50.00")),
            };
            ReportTable v = Build(OverviewKind.Vehicles, docs);
            Assert.Equal(2, v.Rows.Count(r => !r.Total));
            Assert.Contains(v.Notes, n => n.Contains("45.000 km") && n.Contains("HU bis 30.06.2027"));

            ReportTable l = Build(OverviewKind.Loans, docs);
            Assert.Equal(3, l.Rows.Count);
            Assert.Equal("1.750,00", l.Rows[2].Cells[3]);
            Assert.Equal("46.950,00", l.Rows[2].Cells[5]);

            ReportTable h = Build(OverviewKind.Health, docs, [Task("g3", "einreichen", TaskState.Done)]);
            Assert.Equal(["erstattet", "offen", "eingereicht"], h.Rows.Select(r => r.Cells[5]));
            Assert.Equal("PKV", h.Rows[0].Cells[4]);
            Assert.Equal("50,00", h.Rows[0].Cells[7]);
            Assert.Contains(h.Notes, n => n.StartsWith("2025"));
        }

        [Fact]
        public void AllKinds_BuildEmpty()
        {
            foreach ((OverviewKind k, string name) in Overviews.Kinds)
            {
                ReportTable t = Build(k, []);
                Assert.Equal(name, t.Title);
            }
        }
    }
}
