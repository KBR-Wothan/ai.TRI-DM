using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Belegdaten (Konzept „Daten aus Belegen“, Stufe A): Schema und Anweisung im Belegeingang, strenge Prüfung des Teils „beleg“ (kaputt →
    /// Name bleibt brauchbar), Normalisierung der Werte, Plausibilität durch ai.TRI selbst, Anzeige und die SQLite-Datenbank im Einstellungsort.
    /// Ohne Dateisystem des Betriebssystems (außer der Datenbank im Temp-Ordner): läuft auch außerhalb von Windows.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class DocDataTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "aitri-docdata-" + Guid.NewGuid().ToString("N"));

        public DocDataTests() => L.Init("de");

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
        }

        static JsonElement Json(string s)
        {
            using var d = JsonDocument.Parse(s);
            return d.RootElement.Clone();
        }

        static object F(string name, string value, string certainty = "high", int page = 1, string excerpt = "")
            => new Dictionary<string, object> { ["name"] = name, ["wert"] = value, ["sicherheit"] = certainty, ["seite"] = page, ["fundstelle"] = excerpt };

        /// <summary>Ein Teil „beleg“: Rechnung der Stadtwerke, die aufgeht.</summary>
        static Dictionary<string, object?> Beleg(params object[] fields) => new()
        {
            ["typ"] = "rechnung", ["adressat"] = "Max Mustermann", ["adressatArt"] = "person",
            ["felder"] = fields.Length > 0 ? fields.ToList() : new List<object>
            {
                F("belegdatum", "2026-11-02", excerpt: "Datum: 02.11.2026"), F("rechnungsnummer", "R-4711"), F("netto", "100.00"), F("ust", "19"),
                F("brutto", "119.00", excerpt: "Gesamtbetrag 119,00 EUR"), F("waehrung", "EUR"), F("faelligAm", "2026-11-16"),
            },
        };

        /// <summary>Eine ganze Antwort des Belegeingangs (Name, Ordner und – wenn nicht null – Belegdaten).</summary>
        static string Answer(object? beleg, bool folder = true)
        {
            var a = new Dictionary<string, object?>
            {
                ["absender"] = "Stadtwerke", ["neuerAbsenderLang"] = "", ["betreff"] = "Rechnung", ["datum"] = "2026-11-02", ["datumGenauigkeit"] = "full",
                ["person"] = "", ["objekt"] = "", ["nummer"] = "R-4711",
                ["sicherheit"] = new Dictionary<string, string>
                {
                    ["absender"] = "high", ["betreff"] = "high", ["datum"] = "high", ["person"] = "low", ["objekt"] = "low", ["nummer"] = "high", ["ordner"] = "high",
                },
                ["begruendung"] = "Briefkopf.", ["ordner"] = @"Haus\Energie",
            };
            if (beleg != null) a["beleg"] = beleg;
            if (!folder)
            {
                a.Remove("ordner");
                ((Dictionary<string, string>)a["sicherheit"]!).Remove("ordner");
            }
            return JsonSerializer.Serialize(a);
        }

        // ---- Schema und Anfrage ----

        [Fact]
        public void Schema_InboxHasStrictBeleg_RenameHasNone()
        {
            JsonElement inbox = ContentNamer.Schema(true);
            Assert.Contains("beleg", inbox.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
            JsonElement beleg = inbox.GetProperty("properties").GetProperty("beleg");
            Assert.False(beleg.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(new[] { "adressat", "adressatArt", "felder", "typ" },
                beleg.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).Order(StringComparer.Ordinal));
            Assert.Equal(DocTypes.Types.Select(t => t.Key), beleg.GetProperty("properties").GetProperty("typ").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
            JsonElement item = beleg.GetProperty("properties").GetProperty("felder").GetProperty("items");
            Assert.False(item.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(DocTypes.AllFieldKeys, item.GetProperty("properties").GetProperty("name").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
            Assert.Equal(DocTypes.AllFieldKeys.Count, DocTypes.AllFieldKeys.Distinct().Count());

            Assert.False(ContentNamer.Schema(false).GetProperty("properties").TryGetProperty("beleg", out _));   // Mehrfach-Umbenennen: unverändert
        }

        [Fact]
        public void Request_InboxAsksForBeleg_ReadOnlyNoGuessing()
        {
            var doc = new DocumentContent("Stadtwerke Musterstadt\nRechnung", [], 1, false);
            KiRequest inbox = ContentNamer.BuildRequest(new NamingProfile(), new SenderList(), doc, "Scan.pdf", includeFolder: true);
            Assert.Contains("\"beleg\"", inbox.System);
            Assert.Contains("never compute, convert or guess", inbox.System);
            Assert.Contains("versorgerabrechnung: zaehlernummer", inbox.System);
            Assert.Contains("kostenstelle = immobilie | energie | gesundheit | privat", inbox.System);
            KiRequest rename = ContentNamer.BuildRequest(new NamingProfile(), new SenderList(), doc, "Scan.pdf", includeFolder: false);
            Assert.DoesNotContain("\"beleg\"", rename.System);
            Assert.Equal(KiData.Content | KiData.Hints | KiData.Names, rename.Sends);   // nichts Neues gesendet
        }

        // ---- Antwort ----

        [Fact]
        public void Parse_ValidBeleg_FieldsNormalizedDefaultClient()
        {
            NamingFields? f = ContentNamer.Parse(Json(Answer(Beleg())), out string? problem, includeFolder: true);
            Assert.Null(problem);
            DocData d = Assert.IsType<DocData>(f!.Data);
            Assert.Null(f.DataProblem);
            Assert.Equal("rechnung", d.Type);
            Assert.Equal(DocTypes.DefaultClient, d.Client);
            Assert.Equal("Max Mustermann", d.Addressee);
            Assert.Equal("19.00", d.Value("ust"));           // Beträge mit zwei Nachkommastellen
            Assert.Equal("2026-11-16", d.Value("faelligAm"));
            Assert.Equal("Gesamtbetrag 119,00 EUR", d.Fields.Single(x => x.Name == "brutto").Excerpt);
            Assert.Equal(1, d.Fields.Single(x => x.Name == "brutto").Page);
            Assert.Empty(d.Notes);
        }

        [Fact]
        public void Parse_NoBeleg_OldAnswerStillValid()
        {
            NamingFields? f = ContentNamer.Parse(Json(Answer(null)), out string? problem, includeFolder: true);
            Assert.Null(problem);
            Assert.Null(f!.Data);
            Assert.Null(f.DataProblem);
        }

        [Fact]
        public void Parse_BelegOnlyInInbox()
        {
            Assert.NotNull(ContentNamer.Parse(Json(Answer(null, folder: false)), out _, includeFolder: false));
            Assert.Null(ContentNamer.Parse(Json(Answer(Beleg(), folder: false)), out string? problem, includeFolder: false));
            Assert.Contains("unbekanntes Feld: beleg", problem);
        }

        [Theory]
        [InlineData("""{"typ":"rechnung","adressat":"","adressatArt":"person"}""")]                                       // felder fehlt
        [InlineData("""{"typ":"rechnung","adressat":"","adressatArt":"person","felder":[],"extra":1}""")]                 // unbekanntes Feld
        [InlineData("""{"typ":"quittung","adressat":"","adressatArt":"person","felder":[]}""")]                          // unbekannter Typ
        [InlineData("""{"typ":"rechnung","adressat":"","adressatArt":"kunde","felder":[]}""")]                           // falsche Art
        [InlineData("""{"typ":"rechnung","adressat":"","adressatArt":"person","felder":{}}""")]                          // kein Array
        [InlineData("""{"typ":"rechnung","adressat":"","adressatArt":"person","felder":[{"name":"netto","wert":"1","sicherheit":"sure","seite":1,"fundstelle":""}]}""")]
        [InlineData("""{"typ":"rechnung","adressat":"","adressatArt":"person","felder":[{"name":"netto","wert":"1","sicherheit":"high","seite":-1,"fundstelle":""}]}""")]
        [InlineData("[]")]
        public void Parse_BrokenBeleg_NameKeptWithProblem(string beleg)
        {
            NamingFields? f = ContentNamer.Parse(Json(Answer(Json(beleg))), out string? problem, includeFolder: true);
            Assert.Null(problem);                       // der Name ist brauchbar
            Assert.NotNull(f);
            Assert.Null(f!.Data);
            Assert.StartsWith("Belegdaten unbrauchbar:", f.DataProblem);
        }

        [Fact]
        public void Parse_TooManyFields_Problem()
        {
            object[] many = Enumerable.Range(0, DocDataAnswer.MaxFields + 1).Select(_ => F("objekt", "Haus")).ToArray();
            NamingFields? f = ContentNamer.Parse(Json(Answer(Beleg(many))), out _, includeFolder: true);
            Assert.Null(f!.Data);
            Assert.NotNull(f.DataProblem);
        }

        [Fact]
        public void Parse_BadFields_DroppedWithNote()
        {
            DocData d = ContentNamer.Parse(Json(Answer(Beleg(
                F("netto", "1.234,50"),                 // Tausenderpunkt, Komma: unbrauchbar
                F("brutto", "119.005"),                 // drei Nachkommastellen
                F("belegdatum", "02.11.2026"),          // falsches Datumsformat
                F("zaehlernummer", "123"),              // passt nicht zur Rechnung
                F("kostenstelle", "haushalt"),          // nicht in der Liste
                F("waehrung", "Euro"),                  // kein ISO-Code
                F("objekt", "Haus A"), F("objekt", "Haus B"),   // doppelt
                F("rechnungsnummer", "  "),             // leer: still weg
                F("kategorie", "wiederkehrend")))), out _, includeFolder: true)!.Data!;
            Assert.Equal(new[] { "objekt", "kategorie" }, d.Fields.Select(x => x.Name));
            Assert.Equal("Haus A", d.Value("objekt"));
            Assert.Equal(7, d.Notes.Count);
            Assert.Contains(d.Notes, n => n.Contains("„zaehlernummer“ passt nicht zum Belegtyp"));
            Assert.Contains(d.Notes, n => n.Contains("„Netto“: Wert „1.234,50“ unbrauchbar"));
        }

        [Theory]
        [InlineData(DocFieldKind.Amount, "-12.5", "-12.50")]
        [InlineData(DocFieldKind.Amount, "1234", "1234.00")]
        [InlineData(DocFieldKind.Amount, "1e3", null)]
        [InlineData(DocFieldKind.Amount, "12.345", null)]
        [InlineData(DocFieldKind.Number, "12345.678", "12345.678")]
        [InlineData(DocFieldKind.Number, "12,5", null)]
        [InlineData(DocFieldKind.Date, "2026-02-30", null)]
        [InlineData(DocFieldKind.Date, "1899-12-31", null)]
        [InlineData(DocFieldKind.Date, "2027-01-15", "2027-01-15")]
        [InlineData(DocFieldKind.Text, " Haus\n A ", "Haus A")]
        public void Normalize_ByKind(DocFieldKind kind, string raw, string? expected)
            => Assert.Equal(expected, DocDataAnswer.Normalize(new DocFieldDef("x", kind), raw));

        [Fact]
        public void Normalize_Rates()
        {
            DocFieldDef rates = DocTypes.Field("gebuehrenbescheid", "raten")!;
            Assert.Equal("2027-02-15=120.50; 2027-05-15=120.50", DocDataAnswer.Normalize(rates, "2027-02-15=120.5;2027-05-15 = 120.50"));
            Assert.Null(DocDataAnswer.Normalize(rates, "15.02.2027=120,50"));
            Assert.Null(DocDataAnswer.Normalize(rates, "2027-02-15"));
            Assert.Null(DocTypes.Field("rechnung", "raten"));   // nur beim Gebührenbescheid
        }

        // ---- Plausibilität ----

        static DocData Data(string type, params (string Name, string Value)[] fields) => new()
        {
            Type = type, Fields = fields.Select(f => new DocField { Name = f.Name, Value = f.Value, Certainty = Certainty.High }).ToList(),
        };

        [Fact]
        public void Check_InvoiceAddsUp_NoFindings()
        {
            DocData d = DocDataCheck.Check(Data("rechnung", ("netto", "100.00"), ("ust", "19.00"), ("brutto", "119.01"), ("belegdatum", "2026-11-02"), ("faelligAm", "2026-11-02")));
            Assert.False(d.NeedsReview);
            Assert.Empty(d.Findings);
        }

        [Theory]
        [InlineData("rechnung", "netto=100.00;ust=19.00;brutto=129.00", "Rechnung geht nicht auf")]
        [InlineData("rechnung", "belegdatum=2026-11-02;faelligAm=2026-10-30", "Fälligkeit liegt vor dem Belegdatum")]
        [InlineData("rechnung", "leistungVon=2026-01-01;leistungBis=2025-12-31", "Leistungszeitraum endet vor seinem Beginn")]
        [InlineData("versorgerabrechnung", "zaehlerstandAlt=1000;zaehlerstandNeu=900", "Zählerwechsel")]
        [InlineData("versorgerabrechnung", "zaehlerstandAlt=1000;zaehlerstandNeu=4000;verbrauch=2500", "passt nicht zur Differenz")]
        [InlineData("versorgerabrechnung", "ablesedatumAlt=2026-01-01;ablesedatumNeu=2025-01-01", "Neue Ablesung liegt vor der alten")]
        public void Check_Implausible_NeedsReview(string type, string fields, string expected)
        {
            var pairs = fields.Split(';').Select(p => p.Split('=')).Select(p => (p[0], p[1])).ToArray();
            DocData d = DocDataCheck.Check(Data(type, pairs));
            Assert.True(d.NeedsReview);
            Assert.Contains(d.Findings, f => f.Contains(expected));
        }

        [Fact]
        public void Check_MeterUsageWithinTolerance_Ok()
        {
            DocData d = DocDataCheck.Check(Data("versorgerabrechnung", ("zaehlerstandAlt", "1000"), ("zaehlerstandNeu", "4000.4"), ("verbrauch", "3000")));
            Assert.False(d.NeedsReview);
        }

        [Fact]
        public void Check_CompanyAddressee_MarkedClientKept()
        {
            DocData d = Data("rechnung");
            d.AddresseeKind = "firma";
            d.Addressee = "Muster GmbH";
            DocDataCheck.Check(d);
            Assert.True(d.NeedsReview);
            Assert.Equal(DocTypes.DefaultClient, d.Client);   // markiert, nie umgehängt
            Assert.Contains(d.Findings, f => f.Contains("Muster GmbH") && f.Contains("Mandant prüfen"));
        }

        [Fact]
        public void Check_LowCertainty_NamedButNotReview_RecheckReplaces()
        {
            DocData d = Data("rechnung", ("brutto", "10.00"));
            d.Fields[0].Certainty = Certainty.Low;
            DocDataCheck.Check(d);
            DocDataCheck.Check(d);
            Assert.False(d.NeedsReview);
            Assert.Equal(new[] { "Unsicher: Brutto" }, d.Findings);   // nicht verdoppelt
        }

        // ---- Anzeige ----

        [Fact]
        public void Text_LinesWithTypeClientFieldsAndFindings()
        {
            DocData d = Data("rechnung", ("brutto", "1234.50"), ("faelligAm", "2026-11-16"), ("rechnungsnummer", "R-1"));
            d.Fields[2].Certainty = Certainty.Low;
            d.Notes.Add("Feld „x“ passt nicht zum Belegtyp – nicht übernommen.");
            DocDataCheck.Check(d);
            var culture = System.Globalization.CultureInfo.CurrentCulture;
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            try
            {
                IReadOnlyList<string> lines = DocDataText.Lines(d, null);
                Assert.Equal("Belegdaten: Rechnung · Mandant privat · Brutto: 1.234,50 · fällig am: 16.11.2026 · Rechnungsnummer: R-1 (?)", lines[0]);
                Assert.StartsWith("Prüfen: Unsicher: Rechnungsnummer · Feld „x“", lines[1]);
            }
            finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
            Assert.Equal(new[] { "Belegdaten unbrauchbar: x" }, DocDataText.Lines(null, "Belegdaten unbrauchbar: x"));
            Assert.Empty(DocDataText.Lines(null, null));
        }

        [Fact]
        public void TypeAndFieldNames_AllTranslatedKeysKnown()
        {
            foreach (DocTypeDef t in DocTypes.Types) Assert.False(string.IsNullOrEmpty(DocTypes.TypeName(t.Key)));
            foreach (string k in DocTypes.AllFieldKeys) Assert.NotEqual(k, DocTypes.FieldName(k));
        }

        // ---- Transfer.json ----

        [Fact]
        public void Transfer_DataSurvivesRoundTrip_CopyIndependent()
        {
            var store = new TransferStore(_dir);
            DocData d = DocDataCheck.Check(Data("versorgerabrechnung", ("zaehlerstandNeu", "4000"), ("einheit", "kWh")));
            store.Update(l => l.Add(new TransferEntry { File = "a.pdf", Sha = "ab", Proposal = new Proposal { Name = "a.pdf", Data = d, DataProblem = null } }));
            Proposal p = store.Read().Single().Proposal!;
            Assert.Equal("versorgerabrechnung", p.Data!.Type);
            Assert.Equal("4000", p.Data.Value("zaehlerstandNeu"));
            Assert.Equal(Certainty.High, p.Data.Fields[0].Certainty);
            Proposal copy = p.Copy();
            copy.Data!.Fields[0].Value = "1";
            Assert.Equal("4000", p.Data.Value("zaehlerstandNeu"));

            // von Hand bearbeitet: fehlende Werte werden ergänzt
            File.WriteAllText(Path.Combine(_dir, TransferStore.FileName),
                """[{"File":"b.pdf","Sha":"cd","Proposal":{"Name":"b.pdf","Data":{"Type":null,"Client":"","Fields":[null,{"Name":"brutto"}]}}}]""");
            DocData e = store.Read().Single().Proposal!.Data!;
            Assert.Equal(DocTypes.Other, e.Type);
            Assert.Equal(DocTypes.DefaultClient, e.Client);
            Assert.Equal("", e.Fields.Single().Value);
            Assert.NotNull(e.Findings);
        }

        // ---- Datenbank ----

        const string Sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

        [Fact]
        public void Store_SaveGet_UpsertBySha_KeepsCreated()
        {
            DateTime now = new(2026, 12, 13, 8, 0, 0, DateTimeKind.Utc);
            var store = new DocStore(_dir, () => now);
            Assert.Null(store.Get(Sha));                  // keine Datei: nichts, nichts angelegt
            Assert.False(File.Exists(store.FilePath));

            DocData d = DocDataCheck.Check(Data("rechnung", ("belegdatum", "2026-11-02"), ("brutto", "119.00")));
            d.Fields[1].Page = 2;
            d.Fields[1].Excerpt = "Gesamt 119,00";
            store.Save(Sha.ToUpperInvariant(), @"C:\Archiv\Haus\Stadtwerke - Rechnung - 261102.pdf", d, "Stadtwerke", "Belege");
            DocRecord r = store.Get(Sha)!;
            Assert.Equal(DocTypes.DefaultClient, r.Client);
            Assert.Equal("rechnung", r.Type);
            Assert.Equal("Stadtwerke", r.Sender);
            Assert.Equal("2026-11-02", r.DocDate);
            Assert.Equal("Belege", r.Job);
            Assert.Equal("ki", r.Source);
            Assert.Equal(now, r.CreatedUtc);
            Assert.Equal(new[] { "belegdatum", "brutto" }, r.Fields.Select(f => f.Name));
            Assert.Equal((2, "Gesamt 119,00", Certainty.High), (r.Fields[1].Page, r.Fields[1].Excerpt, r.Fields[1].Certainty));
            Assert.False(r.NeedsReview);

            // gleiche Prüfsumme: ersetzt (Pfad nachgeführt, Felder neu), erfasst bleibt
            now = now.AddDays(1);
            DocData again = DocDataCheck.Check(Data("immobilienrechnung", ("netto", "1.00"), ("ust", "1.00"), ("brutto", "5.00")));
            again.Client = "Firma A";
            store.Save(Sha, @"C:\Archiv\Neu.pdf", again, null, "Belege");
            r = store.Get(Sha)!;
            Assert.Equal((@"C:\Archiv\Neu.pdf", "immobilienrechnung", "Firma A"), (r.Path, r.Type, r.Client));
            Assert.Null(r.Sender);
            Assert.Null(r.DocDate);
            Assert.Equal(new DateTime(2026, 12, 13, 8, 0, 0, DateTimeKind.Utc), r.CreatedUtc);
            Assert.Equal(now, r.ChangedUtc);
            Assert.Equal(new[] { "netto", "ust", "brutto" }, r.Fields.Select(f => f.Name));
            Assert.True(r.NeedsReview);
            Assert.Single(r.Findings);
            Assert.Single(store.All());
            Assert.Single(store.All("Firma A"));
            Assert.Empty(store.All(DocTypes.DefaultClient));
        }

        [Fact]
        public void Store_UnknownTypeStoredAsOther_EmptyClientIsPrivate()
        {
            var store = new DocStore(_dir);
            DocData d = Data("quittung");
            d.Client = " ";
            store.Save(Sha, "x.pdf", d, null, "");
            Assert.Equal((DocTypes.Other, DocTypes.DefaultClient), (store.Get(Sha)!.Type, store.Get(Sha)!.Client));
        }

        [Fact]
        public void Store_NewerVersion_NeverChanged()
        {
            var store = new DocStore(_dir);
            store.Save(Sha, "x.pdf", Data("rechnung"), null, "");
            using (var c = new SqliteConnection("Data Source=" + store.FilePath + ";Pooling=False"))
            {
                c.Open();
                using SqliteCommand cmd = c.CreateCommand();
                cmd.CommandText = "PRAGMA user_version = 99;";
                cmd.ExecuteNonQuery();
            }
            IOException x = Assert.Throws<IOException>(() => store.Save(Sha, "y.pdf", Data("rechnung"), null, ""));
            Assert.Contains("neueren Fassung", x.Message);
        }

        [Fact]
        public void Store_BrokenFile_IOException()
        {
            Directory.CreateDirectory(_dir);
            var store = new DocStore(_dir);
            File.WriteAllText(store.FilePath, "kein SQLite");
            Assert.Throws<IOException>(() => store.Save(Sha, "x.pdf", Data("rechnung"), null, ""));
            Assert.Throws<IOException>(() => store.Get(Sha));
            Assert.Equal("kein SQLite", File.ReadAllText(store.FilePath));   // nie still überschrieben
        }

        [Fact]
        public void Store_For_SelfTestHasNone()
        {
            Assert.Null(DocStore.For(new JobStore(new SettingsPlace(_dir, false, false, null))));
            Assert.Equal(Path.Combine(_dir, DocStore.FileName), DocStore.For(new JobStore(_dir))!.FilePath);
        }
    }
}
