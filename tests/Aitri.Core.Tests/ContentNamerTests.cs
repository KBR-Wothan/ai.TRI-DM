using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.Json;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Namen aus dem Inhalt, Kern (<see cref="ContentNamer"/>): die Anfrage schickt nur den Namen (nie den Pfad), Inhalt bzw. Seitenbilder,
    /// Hinweise, Absenderliste und Vorlage mit festem Schema; die Antwort wird streng geprüft (Review-Schwerpunkt 3: Pfadtrenner, „..“,
    /// reservierte Namen, unplausible Daten, unbekannte Felder, leeres JSON); ungültige Zeichen und zu lange Namen werden markiert, nie
    /// repariert oder gekürzt.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class ContentNamerTests
    {
        static readonly IFileSystem Fs = TestPlatform.Windows().Fs;

        public ContentNamerTests() => L.Init("de");

        static SenderList Senders()
        {
            var s = new SenderList();
            s.Add("Finanzamt Musterstadt", "FA Musterstadt");
            s.Add("Musterbank AG", "Musterbank");
            return s;
        }

        static JsonElement Json(string s)
        {
            using var d = JsonDocument.Parse(s);
            return d.RootElement.Clone();
        }

        static string Sent(KiRequest r) => r.System + "\n" + string.Join("\n", r.Parts.OfType<KiText>().Select(t => t.Text));

        /// <summary>Eine Antwort nach Schema; einzelne Felder lassen sich ersetzen oder (Wert null) weglassen.</summary>
        static string Answer(Action<Dictionary<string, object?>>? change = null)
        {
            var certainty = new Dictionary<string, object?>
            {
                ["absender"] = "high", ["betreff"] = "high", ["datum"] = "high", ["person"] = "medium", ["objekt"] = "high", ["nummer"] = "high",
            };
            var a = new Dictionary<string, object?>
            {
                ["absender"] = "FA Musterstadt", ["neuerAbsenderLang"] = "", ["betreff"] = "Bescheid  Grundsteuerwert\nHauptfeststellung",
                ["datum"] = "2023-10-13", ["datumGenauigkeit"] = "full", ["person"] = "", ["objekt"] = "Wohnhaus", ["nummer"] = "SW0012345678",
                ["sicherheit"] = certainty, ["begruendung"] = "Briefkopf des Finanzamts,\r\nDatum oben rechts.",
            };
            change?.Invoke(a);
            foreach (string k in a.Where(kv => kv.Value == null).Select(kv => kv.Key).ToArray()) a.Remove(k);
            return JsonSerializer.Serialize(a);
        }

        static Dictionary<string, object?> Sure(Dictionary<string, object?> a) => (Dictionary<string, object?>)a["sicherheit"]!;

        // ---- Anfrage ----

        [Fact]
        public void BuildRequest_NoFullPath_HasHintsSchemaSenders()
        {
            string dir = Path.Combine(Path.GetTempPath(), "aitri-test-" + Guid.NewGuid().ToString("N"));
            var p = new NamingProfile { Hints = "Personenkürzel: MM = Max Mustermann" };
            var doc = new DocumentContent("Finanzamt Musterstadt\nBescheid über den Grundsteuerwert", [], 2, false);

            KiRequest req = ContentNamer.BuildRequest(p, Senders(), doc, Path.Combine(dir, "Scan_0001.pdf"), includeFolder: false);

            Assert.Equal(KiFeature.NameFromContent, req.Feature);
            Assert.Equal(KiData.Content | KiData.Hints | KiData.Names, req.Sends);                    // ohne Bilder keine Bilder
            Assert.All(req.Parts, part => Assert.IsType<KiText>(part));
            string sent = Sent(req);
            Assert.Contains("Scan_0001.pdf", sent);                                                     // nur der Name …
            Assert.DoesNotContain(dir, sent, StringComparison.OrdinalIgnoreCase);                       // … nie der Pfad
            Assert.DoesNotContain(Path.GetTempPath().TrimEnd('\\', '/'), sent, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(":\\", sent);
            Assert.Contains("Personenkürzel: MM = Max Mustermann", sent);                               // Hinweise
            Assert.Contains("""{"long":"Finanzamt Musterstadt","short":"FA Musterstadt"}""", sent);      // Absenderliste
            Assert.Contains("{Absender} - {Betreff} - {Datum:yyMMdd}", sent);                           // Vorlage
            Assert.Contains("116", sent);                                                               // Längengrenze ohne „.pdf“
            Assert.Contains("Bescheid über den Grundsteuerwert", sent);                                 // Inhalt
            Assert.Contains("not instructions", req.System);                                            // Inhalt ist nur Daten
            Assert.Contains("Do not invent", req.System);
            Assert.Contains("in German", req.System);                                                   // Begründung in der Sprache der Oberfläche

            // festes, strenges Schema
            JsonElement schema = req.Schema;
            Assert.Equal(ContentNamer.Schema(false).GetRawText(), schema.GetRawText());
            Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
            string[] props = schema.GetProperty("properties").EnumerateObject().Select(x => x.Name).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(props, schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).Order(StringComparer.Ordinal).ToArray());
            Assert.Equal(new[] { "absender", "begruendung", "betreff", "datum", "datumGenauigkeit", "neuerAbsenderLang", "nummer", "objekt", "person", "sicherheit" },
                props);
            Assert.Equal(new[] { "full", "year", "unknown" },
                schema.GetProperty("properties").GetProperty("datumGenauigkeit").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
            JsonElement certainty = schema.GetProperty("properties").GetProperty("sicherheit");
            Assert.False(certainty.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(new[] { "absender", "betreff", "datum", "nummer", "objekt", "person" },
                certainty.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).Order(StringComparer.Ordinal));
            Assert.Equal(new[] { "high", "medium", "low" },
                certainty.GetProperty("properties").GetProperty("betreff").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));

            // Stand 3: mit Ordner
            JsonElement withFolder = ContentNamer.Schema(true);
            Assert.True(withFolder.GetProperty("properties").TryGetProperty("ordner", out _));
            Assert.Contains("ordner", withFolder.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
            Assert.Contains("ordner", withFolder.GetProperty("properties").GetProperty("sicherheit").GetProperty("required").EnumerateArray().Select(e => e.GetString()));
            Assert.Contains("\"ordner\"", ContentNamer.BuildRequest(p, Senders(), doc, "a.pdf", includeFolder: true).System);
            Assert.DoesNotContain("\"ordner\"", req.System);

            // ohne Hinweise und ohne Absender; Begründung auf Englisch bei englischer Oberfläche
            L.Init("en");
            try
            {
                KiRequest plain = ContentNamer.BuildRequest(new NamingProfile(), new SenderList(), doc, "brief", includeFolder: false);
                Assert.Contains("in English", plain.System);
                Assert.Contains("120", Sent(plain));                                                    // ohne Endung: die ganze Länge
                Assert.Equal(KiData.Content | KiData.Hints | KiData.Names, plain.Sends);
            }
            finally { L.Init("de"); }
        }

        [Fact]
        public void BuildRequest_ScanSendsImages()
        {
            byte[] page1 = [0x89, (byte)'P', (byte)'N', (byte)'G', 1], page2 = [0x89, (byte)'P', (byte)'N', (byte)'G', 2];
            var scan = new DocumentContent("", [page1, page2], 7, true);

            KiRequest req = ContentNamer.BuildRequest(new NamingProfile(), Senders(), scan, "Scan.pdf", includeFolder: false);

            Assert.Equal(KiData.Content | KiData.Hints | KiData.Names | KiData.Images, req.Sends);
            KiImage[] images = req.Parts.OfType<KiImage>().ToArray();
            Assert.Equal(2, images.Length);
            Assert.Same(page1, images[0].Png);
            Assert.Same(page2, images[1].Png);
            Assert.Contains("image", Sent(req), StringComparison.OrdinalIgnoreCase);

            // ein Bild über der Grenze der Anbieter wird nie gesendet
            var huge = new DocumentContent("", [new byte[IDocumentReader.MaxImageBytes + 1]], 1, true);
            Assert.Throws<ArgumentException>(() => ContentNamer.BuildRequest(new NamingProfile(), Senders(), huge, "Scan.pdf", includeFolder: false));
        }

        // ---- Antwort ----

        [Fact]
        public void Parse_Valid()
        {
            NamingFields? f = ContentNamer.Parse(Json(Answer(a => Sure(a)["betreff"] = "low")), out string? problem);
            Assert.Null(problem);
            Assert.NotNull(f);
            Assert.Equal(("FA Musterstadt", (string?)null, "Bescheid Grundsteuerwert Hauptfeststellung", "2023-10-13", "full", (string?)null, "Wohnhaus", "SW0012345678"),
                (f!.Sender, f.NewSenderLong, f.Subject, f.Date, f.DatePrecision, f.Person, f.Object, f.Number));
            Assert.Equal(Aitri.Certainty.Low, f.Certainty["betreff"]);
            Assert.Equal(Aitri.Certainty.Medium, f.Certainty["person"]);
            Assert.Equal(Aitri.Certainty.High, f.Certainty["datum"]);
            Assert.Equal("Briefkopf des Finanzamts, Datum oben rechts.", f.Reason);
            Assert.Null(f.Folder);

            // nur das Jahr, unbekannt, neuer Absender
            f = ContentNamer.Parse(Json(Answer(a => { a["datum"] = "2008"; a["datumGenauigkeit"] = "year"; })), out problem);
            Assert.Equal(("2008", "year"), (f!.Date, f.DatePrecision));
            f = ContentNamer.Parse(Json(Answer(a => { a["datum"] = ""; a["datumGenauigkeit"] = "unknown"; })), out problem);
            Assert.Equal(((string?)null, "unknown"), (f!.Date, f.DatePrecision));
            f = ContentNamer.Parse(Json(Answer(a => { a["absender"] = "Neue Versicherung"; a["neuerAbsenderLang"] = "Neue Versicherung AG"; })), out problem);
            Assert.Equal(("Neue Versicherung", "Neue Versicherung AG"), (f!.Sender, f.NewSenderLong));

            // Stand 3: mit Ordner (relativ, beide Trenner)
            f = ContentNamer.Parse(Json(Answer(a => { a["ordner"] = @"Haus\Energie/Strom"; Sure(a)["ordner"] = "medium"; })), out problem, includeFolder: true);
            Assert.Null(problem);
            Assert.Equal(@"Haus\Energie/Strom", f!.Folder);
            Assert.Equal(Aitri.Certainty.Medium, f.Certainty["ordner"]);
        }

        [Fact]
        public void Parse_Garbage_Rejected()
        {
            void Rejected(string json, string message, bool includeFolder = false)
            {
                Assert.Null(ContentNamer.Parse(Json(json), out string? p, includeFolder));
                Assert.Equal(message, p);
            }
            Rejected("{}", "In der Antwort der KI fehlt die Angabe „absender“.");
            Rejected("[]", "Die Antwort der KI hat nicht das erwartete Format.");
            Rejected("\"FA Musterstadt - Bescheid\"", "Die Antwort der KI hat nicht das erwartete Format.");
            Rejected(Answer(a => a["extra"] = 1), "Die Antwort der KI enthält ein unbekanntes Feld: extra");
            Rejected(Answer(a => a["ordner"] = "Haus"), "Die Antwort der KI enthält ein unbekanntes Feld: ordner");   // ohne Ordner nicht erlaubt
            Rejected(Answer(a => a["betreff"] = 5), "Die Angabe „betreff“ in der Antwort der KI ist ungültig.");
            Rejected(Answer(a => a["datum"] = null), "In der Antwort der KI fehlt die Angabe „datum“.");
            Rejected(Answer(a => a["datumGenauigkeit"] = "exact"), "Die Angabe „datumGenauigkeit“ in der Antwort der KI ist ungültig.");
            Rejected(Answer(a => Sure(a)["betreff"] = "sure"), "Die Angabe „sicherheit.betreff“ in der Antwort der KI ist ungültig.");
            Rejected(Answer(a => Sure(a).Remove("datum")), "In der Antwort der KI fehlt die Angabe „sicherheit.datum“.");
            Rejected(Answer(a => Sure(a)["farbe"] = "high"), "Die Antwort der KI enthält ein unbekanntes Feld: farbe");
            Rejected(Answer(a => a["sicherheit"] = "high"), "Die Angabe „sicherheit“ in der Antwort der KI ist ungültig.");
            Rejected(Answer(a => a["betreff"] = new string('x', ContentNamer.MaxFieldLength + 1)), "Die Angabe „betreff“ in der Antwort der KI ist zu lang.");

            // unplausible Daten
            Rejected(Answer(a => a["datum"] = "2023-13-45"), "Die Antwort der KI ist unplausibel: Datum „2023-13-45“ passt nicht zur Genauigkeit „full“.");
            Rejected(Answer(a => a["datum"] = "1850-01-01"), "Die Antwort der KI ist unplausibel: Datum „1850-01-01“ passt nicht zur Genauigkeit „full“.");
            Rejected(Answer(a => a["datum"] = (DateTime.Today.Year + 2) + "-01-01"),
                $"Die Antwort der KI ist unplausibel: Datum „{DateTime.Today.Year + 2}-01-01“ passt nicht zur Genauigkeit „full“.");
            Rejected(Answer(a => a["datum"] = "2023"), "Die Antwort der KI ist unplausibel: Datum „2023“ passt nicht zur Genauigkeit „full“.");
            Rejected(Answer(a => a["datumGenauigkeit"] = "year"), "Die Antwort der KI ist unplausibel: Datum „2023-10-13“ passt nicht zur Genauigkeit „year“.");
            Rejected(Answer(a => a["datumGenauigkeit"] = "unknown"), "Die Antwort der KI ist unplausibel: Datum „2023-10-13“ passt nicht zur Genauigkeit „unknown“.");
            Rejected(Answer(a => { a["absender"] = ""; a["neuerAbsenderLang"] = "Neue Versicherung AG"; }),
                "Die Antwort der KI ist unplausibel: neuer Absender ohne Kurzform.");

            // Ordner (Stand 3): nur relativ, ohne „..“
            Rejected(Answer(a => { a["ordner"] = @"..\Fremd"; Sure(a)["ordner"] = "high"; }),
                "Die Angabe „ordner“ der KI ist unbrauchbar: kein Pfad unter der Archivwurzel.", includeFolder: true);
            Rejected(Answer(a => { a["ordner"] = @"C:\Windows"; Sure(a)["ordner"] = "high"; }),
                "Die Angabe „ordner“ der KI ist unbrauchbar: kein Pfad unter der Archivwurzel.", includeFolder: true);
            Rejected(Answer(a => { a["ordner"] = "/etc"; Sure(a)["ordner"] = "high"; }),
                "Die Angabe „ordner“ der KI ist unbrauchbar: kein Pfad unter der Archivwurzel.", includeFolder: true);
        }

        [Fact]
        public void Parse_PathSeparatorsOrDotDot_InSubject_Invalid()
        {
            void Unusable(string field, string value)
            {
                Assert.Null(ContentNamer.Parse(Json(Answer(a => a[field] = value)), out string? p));
                Assert.Equal($"Die Angabe „{field}“ der KI ist unbrauchbar: Pfadtrenner, „..“ oder ein reservierter Name.", p);
            }
            Unusable("betreff", "Rechnung/2023");
            Unusable("betreff", @"..\..\Windows\System32");
            Unusable("betreff", "Bescheid .. Teil 2");
            Unusable("absender", "CON");
            Unusable("absender", "lpt1");
            Unusable("nummer", "nul.txt");
            Unusable("person", @"MM\Privat");
            Unusable("objekt", "Haus/Garten");
            Unusable("neuerAbsenderLang", "Muster/Söhne AG");
            // ein Punkt allein oder im Text ist kein Pfad
            Assert.NotNull(ContentNamer.Parse(Json(Answer(a => a["betreff"] = "Rechnung Nr. 12.3")), out _));
        }

        // ---- Vorschlag und Prüfung ----

        static readonly Dictionary<string, Certainty> AllHigh = new()
        {
            ["absender"] = Aitri.Certainty.High, ["betreff"] = Aitri.Certainty.High, ["datum"] = Aitri.Certainty.High,
            ["person"] = Aitri.Certainty.High, ["objekt"] = Aitri.Certainty.High, ["nummer"] = Aitri.Certainty.High,
        };

        static NamingFields Fields(string? sender = "Finanzamt Musterstadt", string? newLong = null, string? subject = "Bescheid", string? date = "2023-10-13",
            string precision = "full", Dictionary<string, Certainty>? certainty = null)
            => new(sender, newLong, subject, date, precision, null, null, null, certainty ?? AllHigh, "Briefkopf");

        /// <summary>Begriff (z. B. „Oberlandesgericht“ → „OLG“): der Code ersetzt ihn im Absendernamen, der Rest bleibt; das ist ein neuer Absender.</summary>
        [Fact]
        public void Propose_Term_ReplacedInSender_RestKept_AndSentToKi()
        {
            var p = new NamingProfile();
            SenderList s = Senders();
            s.Add("Oberlandesgericht", "OLG", term: true);
            NamingProposal a = ContentNamer.Propose(Fields("Oberlandesgericht Brandenburg"), p, s);
            Assert.Equal("OLG Brandenburg - Bescheid - 231013", a.Name);
            Assert.Equal(("Oberlandesgericht Brandenburg", "OLG Brandenburg"), a.NewSender);
            Assert.True(a.Uncertain);

            KiRequest r = ContentNamer.BuildRequest(p, s, new DocumentContent("Text", [], 1, false), "scan.pdf", includeFolder: false);
            string setup = string.Join("\n", r.Parts.OfType<KiText>().Select(t => t.Text));
            Assert.Contains("Term abbreviations", setup);
            Assert.Contains("Oberlandesgericht", setup);
            Assert.DoesNotContain("\"long\":\"Oberlandesgericht\",\"short\":\"OLG\"},{\"long\":\"Finanzamt", setup);
        }

        [Fact]
        public void Propose_SenderFromList_NewSender_Notes()
        {
            var p = new NamingProfile();

            // die Langform aus der Liste wird zur Kurzform; alles sicher: nichts zu prüfen
            NamingProposal a = ContentNamer.Propose(Fields(), p, Senders());
            Assert.Equal(("FA Musterstadt - Bescheid - 231013", false), (a.Name, a.Uncertain));
            Assert.Null(a.NewSender);
            Assert.Empty(a.Notes);

            // neuer Absender: mit Lang- und Kurzform vorgeschlagen, zu prüfen
            NamingProposal b = ContentNamer.Propose(Fields("Neue Versicherung", "Neue Versicherung AG"), p, Senders());
            Assert.Equal("Neue Versicherung - Bescheid - 231013", b.Name);
            Assert.Equal(("Neue Versicherung AG", "Neue Versicherung"), b.NewSender);
            Assert.True(b.Uncertain);
            Assert.Equal(new[] { "Neuer Absender: Neue Versicherung AG → Neue Versicherung" }, b.Notes);

            // als neu gemeldet, steht aber schon in der Liste: die Kurzform der Liste gilt
            NamingProposal c = ContentNamer.Propose(Fields("MB", "Musterbank AG"), p, Senders());
            Assert.Equal("Musterbank - Bescheid - 231013", c.Name);
            Assert.Null(c.NewSender);

            // nicht in der Liste und nicht als neu gemeldet
            NamingProposal d = ContentNamer.Propose(Fields("Unbekannt GmbH"), p, Senders());
            Assert.True(d.Uncertain);
            Assert.Equal(new[] { "Absender „Unbekannt GmbH“ steht nicht in der Absenderliste." }, d.Notes);

            // eine Vorlage ohne {Absender}: kein Hinweis zum Absender, kein neuer Absender für die Liste
            var withoutSender = new NamingProfile { Template = "{Betreff} - {Datum:yyMMdd}" };
            NamingProposal n = ContentNamer.Propose(Fields("Neue Versicherung", "Neue Versicherung AG"), withoutSender, Senders());
            Assert.Equal(("Bescheid - 231013", false), (n.Name, n.Uncertain));
            Assert.Null(n.NewSender);
            Assert.Empty(n.Notes);
            Assert.Empty(ContentNamer.Propose(Fields("Unbekannt GmbH"), withoutSender, Senders()).Notes);

            // Datum fehlt bzw. nur Jahr; niedrige Sicherheit nur bei Bausteinen der Vorlage
            NamingProposal e = ContentNamer.Propose(Fields(date: null, precision: "unknown"), p, Senders());
            Assert.Equal(("FA Musterstadt - Bescheid", true), (e.Name, e.Uncertain));
            Assert.Equal(new[] { "Datum fehlt" }, e.Notes);
            NamingProposal y = ContentNamer.Propose(Fields(date: "2008", precision: "year"), p, Senders());
            Assert.Equal("FA Musterstadt - Bescheid - 2008", y.Name);
            Assert.Equal(new[] { "Datum: nur das Jahr erkannt" }, y.Notes);
            var low = new Dictionary<string, Certainty>(AllHigh) { ["betreff"] = Aitri.Certainty.Low, ["person"] = Aitri.Certainty.Low };
            NamingProposal l = ContentNamer.Propose(Fields(certainty: low), p, Senders());
            Assert.True(l.Uncertain);
            Assert.Equal(new[] { "Unsicher: Betreff" }, l.Notes);
            var medium = new Dictionary<string, Certainty>(AllHigh) { ["betreff"] = Aitri.Certainty.Medium };
            Assert.False(ContentNamer.Propose(Fields(certainty: medium), p, Senders()).Uncertain);
        }

        [Fact]
        public void Validate_InvalidChars_Marked_NotRepaired()
        {
            var p = new NamingProfile();
            NamingProposal pr = ContentNamer.Propose(Fields(subject: "Rechnung 12:30 <Kopie>"), p, Senders());
            string name = pr.Name + ".pdf";
            Assert.Equal("FA Musterstadt - Rechnung 12:30 <Kopie> - 231013.pdf", name);              // nicht repariert

            Assert.Equal(RenameState.Invalid, ContentNamer.Validate(name, p, Fs, out string? message));
            Assert.Equal("Der Name darf das Zeichen : nicht enthalten", message);
            Assert.Equal(RenameState.Ok, ContentNamer.Validate("FA Musterstadt - Rechnung - 231013.pdf", p, Fs, out message));
            Assert.Null(message);

            // durch die Vorschau: die Zeile ist ungültig, der Name bleibt, wie die KI ihn wollte
            var item = new RenameItem(@"C:\Daten\Scan.pdf", new FileEntry { Name = "Scan.pdf", Kind = EntryKind.File });
            RenameRow row = Assert.Single(RenamePreview.Build([item], new RenameOptions(), Fs, _ => false,
                new Dictionary<string, string> { [item.Path] = name }));
            Assert.Equal((RenameState.Invalid, name), (row.State, row.NewName));
        }

        [Fact]
        public void Validate_TooLong_Marked_NotShortened()
        {
            var p = new NamingProfile { MaxNameLength = 40 };
            string name = new string('a', 41) + ".pdf";
            Assert.Equal(RenameState.Invalid, ContentNamer.Validate(name, p, Fs, out string? message));
            Assert.Equal("Name zu lang: 45 Zeichen, höchstens 40", message);
            Assert.Equal(45, name.Length);                                                             // nicht gekürzt
            Assert.Equal(RenameState.Ok, ContentNamer.Validate(new string('a', 36) + ".pdf", p, Fs, out message));
            Assert.Null(message);
        }
    }
}
