using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Übersichten aus den Belegdaten (Konzept Stufe C): Rechnungen mit Zahlungsstand und Langzeitvergleich je Jahr, Fixkosten aus Belegen und
    /// Liste, Zähler, Ablesungen, Verbrauch und Arbeitspreis; Einlesen der Excel-Listen (.xlsx und .csv) und CSV-Export. Ohne Dateisystem des
    /// Betriebssystems (außer der Datenbank im Temp-Ordner).
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class OverviewTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "aitri-overview-" + Guid.NewGuid().ToString("N"));

        readonly System.Globalization.CultureInfo _culture = System.Globalization.CultureInfo.CurrentCulture;

        public OverviewTests()
        {
            L.Init("de");
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        }

        public void Dispose()
        {
            System.Globalization.CultureInfo.CurrentCulture = _culture;
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
        }

        static DocField F(string name, string value) => new() { Name = name, Value = value, Certainty = Certainty.High, Page = 1 };

        static DocRecord Doc(string sha, string type, string sender, string client = "privat", params DocField[] fields)
            => new(sha, @"C:\Archiv\" + sha + ".pdf", client, type, sender, null, "", "person", "Belege", "ki", DateTime.UtcNow, DateTime.UtcNow, fields, [], false);

        static DocRecord Bill(string sha, string sender, string date, string amount, string category = "", string obj = "Haus A", params DocField[] extra)
            => Doc(sha, "rechnung", sender, "privat", new[] { F("belegdatum", date), F("brutto", amount), F("objekt", obj), F("kostenstelle", "immobilie") }
                .Concat(category.Length > 0 ? [F("kategorie", category)] : Array.Empty<DocField>()).Concat(extra).ToArray());

        static DocRecord Utility(string sha, string meter, string from, string old, string to, string @new, string used, string price)
            => Doc(sha, "versorgerabrechnung", "Stadtwerke", "privat", F("belegdatum", to), F("zaehlernummer", meter), F("ablesedatumAlt", from), F("zaehlerstandAlt", old),
                F("ablesedatumNeu", to), F("zaehlerstandNeu", @new), F("verbrauch", used), F("einheit", "kWh"), F("arbeitspreis", price), F("nachzahlung", "12.00"));

        static Overviews.Data Data(IEnumerable<DocRecord> docs, IEnumerable<TaskItem>? tasks = null, IEnumerable<MeterInfo>? meters = null,
            IEnumerable<MeterReading>? readings = null, IEnumerable<FixedCost>? costs = null)
            => new(docs.ToList(), (tasks ?? []).ToList(), (meters ?? []).ToList(), (readings ?? []).ToList(), (costs ?? []).ToList());

        static TaskItem Task(string sha, TaskState state) => new(1, "privat", "t", state, null, null, "regel", "zahlung", sha, null, false, "", DateTime.UtcNow, DateTime.UtcNow, []);

        // ---------- Rechnungen ----------

        [Fact]
        public void Invoices_StateFromFieldsAndTasks()
        {
            var docs = new[]
            {
                Bill("a1", "Stadtwerke", "2025-03-01", "100.00", extra: F("bezahlt", "ja")),
                Bill("a2", "Telekom", "2025-04-01", "50.00", extra: F("zahlungsart", "lastschrift")),
                Bill("a3", "Maler", "2025-05-01", "200.00"),
                Bill("a4", "Glaser", "2025-06-01", "300.00"),
                Bill("a5", "Dachdecker", "2025-07-01", "400.00"),
                Doc("v1", "vertrag", "Versicherung", "privat", F("beitrag", "99.00")),
            };
            List<InvoiceRow> rows = Overviews.Invoices(docs, [Task("a3", TaskState.Open), Task("a4", TaskState.Done)]);
            Assert.Equal(5, rows.Count);
            Assert.Equal([PayState.Paid, PayState.Paid, PayState.Open, PayState.Paid, PayState.Unknown], rows.Select(r => r.State));
            Assert.Equal("Immobilie", rows[0].CostCenter);
        }

        [Fact]
        public void InvoiceList_FilteredTotalsAndPaths()
        {
            var docs = new[] { Bill("a1", "Stadtwerke", "2025-03-01", "100.00"), Bill("a2", "Telekom", "2025-04-01", "50.50"), Bill("a3", "Ohne", "2025-04-02", "") };
            ReportTable t = Overviews.Build(OverviewKind.Invoices, Data(docs, [Task("a2", TaskState.Open)]), null, null);
            Assert.Equal(10, t.Columns.Count);
            Assert.Equal(4, t.Rows.Count);
            Assert.True(t.Rows[^1].Total);
            Assert.Equal("150,50", t.Rows[^1].Cells[7]);
            Assert.Equal(@"C:\Archiv\a1.pdf", t.Rows[0].DocPath);
            Assert.Contains("1 Beleg ohne Betrag ist nicht mitgezählt.", t.Notes);
            ReportTable open = Overviews.Build(OverviewKind.Invoices, Data(docs, [Task("a2", TaskState.Open)]), null, PayState.Open);
            Assert.Equal("Telekom", open.Rows[0].Cells[1]);
            Assert.Equal(2, open.Rows.Count);
        }

        [Fact]
        public void ByYear_SenderPivotSortedWithGapYearsAndTotal()
        {
            var docs = new[]
            {
                Bill("a1", "Stadtwerke", "2022-03-01", "100.00"), Bill("a2", "Stadtwerke", "2024-03-01", "120.00"),
                Bill("a3", "Maler", "2024-05-01", "1000.00"), Bill("a4", "Maler", "2024-06-01", "500.00"),
                Doc("x", "rechnung", "Hotel", "privat", F("belegdatum", "2024-01-01"), F("brutto", "80.00"), F("waehrung", "CHF")),
            };
            ReportTable t = Overviews.Build(OverviewKind.InvoicesBySender, Data(docs), null, null);
            Assert.Equal(["Absender", "2022", "2023", "2024", "Summe"], t.Columns.Select(c => c.Name));
            Assert.Equal(["Maler", "", "", "1.500,00", "1.500,00"], t.Rows[0].Cells);
            Assert.Equal(["Stadtwerke", "100,00", "", "120,00", "220,00"], t.Rows[1].Cells);
            Assert.Equal(["Summe", "100,00", "", "1.620,00", "1.720,00"], t.Rows[2].Cells);
            Assert.Single(t.Notes);
        }

        [Fact]
        public void ByYear_ClientFilter()
        {
            var docs = new[] { Bill("a1", "Stadtwerke", "2024-03-01", "100.00"), Doc("f1", "rechnung", "Steuerberater", "Firma", F("belegdatum", "2024-01-01"), F("brutto", "500.00")) };
            ReportTable t = Overviews.Build(OverviewKind.InvoicesByCostCenter, Data(docs), "privat", null);
            Assert.Equal("Immobilie", t.Rows[0].Cells[0]);
            Assert.Equal(2, t.Rows.Count);
        }

        // ---------- Fixkosten ----------

        [Fact]
        public void FixedCosts_RecurringFromDocsMergedWithList()
        {
            var docs = new List<DocRecord>();
            for (int m = 1; m <= 12; m++) docs.Add(Bill("h" + m, "Hausmeister Muster", $"2024-{m:00}-05", "80.00"));
            docs.Add(Bill("h13", "Hausmeister Muster", "2025-01-05", "85.00"));
            docs.Add(Bill("g1", "Gartenbau", "2025-04-01", "300.00", "wiederkehrend"));
            docs.Add(Bill("r1", "Glaser", "2025-04-01", "900.00", "reparatur"));
            var list = new[]
            {
                new FixedCost("privat", "Hausmeister Muster", "Hausmeisterdienst", "Haus A", "immobilie", 80m, "monatlich", ""),
                new FixedCost("privat", "Versicherung AG", "Gebäudeversicherung", "Haus A", "immobilie", 600m, "jährlich", ""),
            };
            ReportTable t = Overviews.Build(OverviewKind.FixedCosts, Data(docs, costs: list), null, null);
            Assert.Equal(["Wer", "Wofür", "Objekt", "Rhythmus", "Betrag zuletzt", "2024", "2025", "Quelle"], t.Columns.Select(c => c.Name));
            Assert.Equal(3, t.Rows.Count);
            ReportRow h = t.Rows.Single(r => r.Cells[0] == "Hausmeister Muster");
            Assert.Equal(["Hausmeister Muster", "Hausmeisterdienst", "Haus A", "monatlich", "85,00", "960,00", "85,00", "Liste + Belege"], h.Cells);
            Assert.Equal(@"C:\Archiv\h13.pdf", h.DocPath);
            Assert.Equal("jährlich", t.Rows.Single(r => r.Cells[0] == "Gartenbau").Cells[3]);
            Assert.Equal("Liste", t.Rows.Single(r => r.Cells[0] == "Versicherung AG").Cells[^1]);
            Assert.DoesNotContain(t.Rows, r => r.Cells[0] == "Glaser");
            Assert.Empty(t.Notes);
        }

        // ---------- Zähler ----------

        [Fact]
        public void Meters_ReadingsConsumptionPrice()
        {
            var docs = new[]
            {
                Utility("u1", "1 ESY 1234", "2023-01-01", "1000", "2023-12-31", "4000", "3000", "0.30"),
                Utility("u2", "1ESY1234", "2023-12-31", "4000", "2024-12-31", "8500", "4500", "0.32"),
            };
            var meters = new[] { new MeterInfo("1ESY1234", "privat", "Haus A", "Strom", "kWh", "Stadtwerke", "VK-9", "Hauptzähler", ""), new MeterInfo("W-77", "privat", "Haus A", "Wasser", "m3", "", "", "", "") };
            var listed = new[] { new MeterReading("1ESY1234", new DateOnly(2020, 12, 31), 200m, "liste"), new MeterReading("W77", new DateOnly(2024, 12, 31), 50m, "liste") };

            ReportTable m = Overviews.Build(OverviewKind.Meters, Data(docs, meters: meters, readings: listed), null, null);
            Assert.Equal(2, m.Rows.Count);
            ReportRow strom = m.Rows.Single(r => r.Cells[0] == "1ESY1234");
            Assert.Equal("31.12.2024", strom.Cells[7]);
            Assert.Equal("8.500", strom.Cells[8]);
            Assert.Equal("Liste + Belege", strom.Cells[9]);
            Assert.Equal(@"C:\Archiv\u2.pdf", strom.DocPath);
            Assert.Equal("Liste", m.Rows.Single(r => r.Cells[0] == "W77").Cells[9]);

            ReportTable r = Overviews.Build(OverviewKind.Readings, Data(docs, meters: meters, readings: listed), null, null);
            Assert.Equal(5, r.Rows.Count);   // 3 Belegablesungen (31.12.2023 einmal) + 2 aus der Liste
            Assert.Equal(["1ESY1234", "31.12.2020", "200", "", "Liste"], r.Rows[0].Cells);
            Assert.Equal("4.500", r.Rows[3].Cells[3]);

            ReportTable c = Overviews.Build(OverviewKind.Consumption, Data(docs), null, null);
            Assert.Equal(["Zähler", "Einheit", "2023", "2024", "Änderung zum Vorjahr"], c.Columns.Select(x => x.Name));
            Assert.Equal(["1ESY1234", "kWh", "3.000", "4.500", "50 %"], c.Rows[0].Cells);
            Assert.True(c.Rows[0].Warning);
            Assert.Contains(c.Notes, n => n.Contains("30 %"));

            ReportTable p = Overviews.Build(OverviewKind.UnitPrice, Data(docs), null, null);
            Assert.Equal(["1ESY1234", "EUR/kWh", "0,3000", "0,3200"], p.Rows[0].Cells);
        }

        [Fact]
        public void Readings_FallingMarked()
        {
            var listed = new[] { new MeterReading("Z1", new DateOnly(2022, 1, 1), 500m, "liste"), new MeterReading("Z1", new DateOnly(2023, 1, 1), 100m, "liste") };
            ReportTable r = Overviews.Build(OverviewKind.Readings, Data([], readings: listed), null, null);
            Assert.True(r.Rows[1].Warning);
            Assert.Single(r.Notes);
        }

        [Fact]
        public void Empty_NotesExplain()
        {
            foreach (var (kind, _) in Overviews.Kinds)
            {
                ReportTable t = Overviews.Build(kind, Data([]), null, null);
                Assert.DoesNotContain(t.Rows, r => !r.Total);
            }
            Assert.NotEmpty(Overviews.Build(OverviewKind.Meters, Data([]), null, null).Notes);
        }

        // ---------- Dateien ----------

        [Fact]
        public void Csv_QuotedSemicolon()
        {
            var t = new ReportTable("x", [new("A"), new("B", true)], [new ReportRow(["Müller; Söhne", "1.234,50"]), new ReportRow(["Sag \"Hallo\"", ""])], []);
            Assert.Equal("A;B\r\n\"Müller; Söhne\";1.234,50\r\n\"Sag \"\"Hallo\"\"\";\r\n", TableFiles.Csv(t));
            Assert.Equal([0xEF, 0xBB, 0xBF], TableFiles.CsvEncoding.GetPreamble());
        }

        [Fact]
        public void ReadCsv_SeparatorEncodingQuotes()
        {
            byte[] ansi = EncodingDetector.Windows1252.GetBytes("Zählernummer;Gebäude;Stand\r\n\"A;1\";Haus Süd;12,5\r\n\r\nB2;;\n");
            List<string[]> rows = TableFiles.ReadCsv(ansi);
            Assert.Equal(3, rows.Count);
            Assert.Equal(["A;1", "Haus Süd", "12,5"], rows[1]);
            Assert.Equal(["Wer", "Betrag"], TableFiles.ReadCsv(Encoding.UTF8.GetBytes("\uFEFFWer,Betrag\nX,1")).First());
        }

        [Theory]
        [InlineData("1.234,56 €", "1234.56")]
        [InlineData("1234.5", "1234.5")]
        [InlineData("-12,3", "-12.3")]
        [InlineData("1.000.000", "1000000")]
        [InlineData("1.234 €", "1234")]
        [InlineData("1,234.50", "1234.50")]
        [InlineData("abc", null)]
        public void ParseNumber(string text, string? expected)
            => Assert.Equal(expected == null ? null : decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), TableFiles.ParseNumber(text));

        [Theory]
        [InlineData("31.12.2024", "2024-12-31")]
        [InlineData("1.2.24", "2024-02-01")]
        [InlineData("2024-03-04", "2024-03-04")]
        [InlineData("45657", "2024-12-31")]
        [InlineData("Haus", null)]
        public void ParseDate(string text, string? expected)
            => Assert.Equal(expected, TableFiles.ParseDate(text)?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));

        /// <summary>Minimale .xlsx wie aus Excel: gemeinsame Texte, Zahl, Datum als Seriennummer, Lücke in der Zeile, zweites Blatt.</summary>
        static byte[] Xlsx(params (string Ref, string Type, string Value)[][] rows)
        {
            var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                void Put(string name, string xml)
                {
                    using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                    w.Write(xml);
                }
                var strings = rows.SelectMany(r => r).Where(c => c.Type == "s").Select(c => c.Value).Distinct().ToList();
                const string ns = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"";
                const string rns = "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";
                Put("xl/workbook.xml", $"<workbook {ns} {rns}><sheets><sheet name=\"Zähler\" sheetId=\"1\" r:id=\"rId7\"/><sheet name=\"Alt\" sheetId=\"2\" r:id=\"rId1\"/></sheets></workbook>");
                Put("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId7\" Target=\"worksheets/sheet2.xml\"/></Relationships>");
                Put("xl/sharedStrings.xml", $"<sst {ns}>" + string.Concat(strings.Select(s => $"<si><r><t>{s[..1]}</t></r><r><t>{s[1..]}</t></r></si>")) + "</sst>");
                Put("xl/worksheets/sheet1.xml", $"<worksheet {ns}><sheetData><row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>falsches Blatt</t></is></c></row></sheetData></worksheet>");
                var sb = new StringBuilder($"<worksheet {ns}><sheetData>");
                int n = 1;
                foreach (var row in rows)
                {
                    sb.Append($"<row r=\"{n++}\">");
                    foreach (var (r, type, v) in row)
                        sb.Append(type == "s" ? $"<c r=\"{r}\" t=\"s\"><v>{strings.IndexOf(v)}</v></c>" : $"<c r=\"{r}\"><v>{v}</v></c>");
                    sb.Append("</row>");
                }
                Put("xl/worksheets/sheet2.xml", sb.Append("</sheetData></worksheet>").ToString());
            }
            return ms.ToArray();
        }

        [Fact]
        public void ReadXlsx_FirstSheetSharedStringsGaps()
        {
            byte[] x = Xlsx(
                [("A1", "s", "Zählerliste Haus")],
                [("A2", "s", "Zählernummer"), ("B2", "s", "Gebäude"), ("C2", "s", "Medium"), ("E2", "n", "45657"), ("F2", "s", "2019")],
                [("A3", "s", "1ESY1234"), ("B3", "s", "Haus A"), ("C3", "s", "Strom"), ("E3", "n", "8500.5"), ("F3", "n", "1200")]);
            List<string[]> rows = TableFiles.ReadXlsx(x);
            Assert.Equal(3, rows.Count);
            Assert.Equal(["Zählernummer", "Gebäude", "Medium", "", "45657", "2019"], rows[1]);
            Assert.Equal("8500.5", rows[2][4]);

            ImportResult<MeterInfo> m = MasterImport.Meters(rows);
            Assert.Null(m.Problem);
            MeterInfo z = Assert.Single(m.Items);
            Assert.Equal(("1ESY1234", "Haus A", "Strom"), (z.Number, z.Object, z.Medium));
            Assert.Equal([(new DateOnly(2024, 12, 31), 8500.5m), (new DateOnly(2019, 12, 31), 1200m)], m.Readings.Select(r => (r.Date, r.Value)));
        }

        [Fact]
        public void Import_MetersOneRowPerReading()
        {
            var rows = new List<string[]>
            {
                new[] { "Zähler-Nr.", "Objekt", "Versorger", "Ablesedatum", "Zählerstand" },
                new[] { "W 77", "Haus B", "Wasserwerk", "31.12.2021", "100" },
                new[] { "", "", "", "31.12.2022", "150" },
                new[] { "", "", "", "kein Datum", "x" },
                new[] { "", "", "", "", "" },
            };
            ImportResult<MeterInfo> m = MasterImport.Meters(rows);
            Assert.Equal(["W 77"], m.Items.Select(i => i.Number));
            Assert.Equal(2, m.Readings.Count);
            Assert.Single(m.Skipped);
            Assert.NotNull(MasterImport.Meters([new[] { "Name", "Wert" }]).Problem);
        }

        [Fact]
        public void Import_FixedCosts()
        {
            var rows = new List<string[]>
            {
                new[] { "Fixkosten 2024" },
                new[] { "Empfänger", "Bezeichnung", "Objekt", "Betrag in €", "Zahlweise" },
                new[] { "Versicherung AG", "Gebäudeversicherung", "Haus A", "612,40 €", "jährlich" },
                new[] { "Hausmeister", "Dienst", "Haus A", "?", "monatlich" },
                new[] { "", "Leer", "", "", "" },
                new[] { "Summe", "", "", "700", "" },
            };
            ImportResult<FixedCost> f = MasterImport.FixedCosts(rows);
            Assert.Equal(2, f.Items.Count);
            Assert.Equal(612.40m, f.Items[0].Amount);
            Assert.Null(f.Items[1].Amount);
            Assert.Equal(3, f.Skipped.Count);
        }

        // ---------- Datenbank ----------

        [Fact]
        public void Store_MastersUpsertAndMigrateFromV2()
        {
            var s = new DocStore(_dir);
            Assert.Empty(s.Meters());
            s.AddTask("x", null);   // legt die Datei an
            Assert.Equal((1, 2), s.SaveMeters([new MeterInfo("1 ESY-1234", "", "Haus A", "Strom", "kWh", "", "", "", "")],
                [new MeterReading("1ESY1234", new DateOnly(2024, 12, 31), 8500m, "liste"), new MeterReading("1ESY1234", new DateOnly(2023, 12, 31), 4000m, "")]));
            s.SaveMeters([new MeterInfo("1ESY1234", "privat", "Haus B", "Strom", "kWh", "", "", "", "")], [new MeterReading("1ESY1234", new DateOnly(2024, 12, 31), 8600m, "liste")]);
            MeterInfo m = Assert.Single(s.Meters());
            Assert.Equal(("1ESY1234", "Haus B", "privat"), (m.Number, m.Object, m.Client));
            Assert.Equal([4000m, 8600m], s.Readings().Select(r => r.Value));
            Assert.Equal(2, s.SaveFixedCosts([new FixedCost("", "Versicherung AG", "Gebäude", "Haus A", "", 612.4m, "jährlich", ""), new FixedCost("", "X", "", "", "", null, "", "")]));
            s.SaveFixedCosts([new FixedCost("", "Versicherung AG", "Gebäude", "Haus A", "", 650m, "jährlich", "")]);
            Assert.Equal([650m, null], s.FixedCosts().OrderBy(f => f.Who).Select(f => f.Amount));
        }

        [Fact]
        public void Store_OpenV2File_TablesAdded()
        {
            Directory.CreateDirectory(_dir);
            string file = Path.Combine(_dir, DocStore.FileName);
            using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString()))
            {
                c.Open();
                using SqliteCommand cmd = c.CreateCommand();
                cmd.CommandText = "CREATE TABLE beleg (id INTEGER PRIMARY KEY, sha TEXT NOT NULL UNIQUE, pfad TEXT NOT NULL, mandant TEXT NOT NULL DEFAULT 'privat', typ TEXT NOT NULL, absender TEXT, belegdatum TEXT, adressat TEXT NOT NULL DEFAULT '', adressat_art TEXT NOT NULL DEFAULT 'unbekannt', job TEXT NOT NULL DEFAULT '', quelle TEXT NOT NULL DEFAULT 'ki', zu_pruefen INTEGER NOT NULL DEFAULT 0, befunde TEXT NOT NULL DEFAULT '', erfasst_utc TEXT NOT NULL, geaendert_utc TEXT NOT NULL); PRAGMA user_version = 2;";
                cmd.ExecuteNonQuery();
            }
            var s = new DocStore(_dir);
            Assert.Empty(s.FixedCosts());
            Assert.Equal(1, s.SaveFixedCosts([new FixedCost("", "A", "", "", "", 1m, "", "")]));
        }
    }
}
