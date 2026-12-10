using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Befehlspalette in Alltagssprache, Kern (<see cref="PaletteTranslator"/>): was an die KI geht (nur Satz, Spaltennamen, Befehlsliste und
    /// Datum – keine Pfade), das feste Schema und die strenge Prüfung der Antwort (Review-Schwerpunkt 3: nie eine unbrauchbare Antwort ausführen).
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class PaletteTranslatorTests
    {
        const long MB = 1024 * 1024;
        static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

        public PaletteTranslatorTests() => L.Init("de");

        static CommandRegistry Registry()
        {
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            FileCommands.Register(r);
            r.Add(new CommandDef("ki.test", "KI-Testbefehl", "KI"), _ => true, _ => Task.CompletedTask);   // KI-Befehle gehen nie mit
            return r;
        }

        static JsonElement Json(string s)
        {
            using var d = JsonDocument.Parse(s);
            return d.RootElement.Clone();
        }

        static string Crit(string ext = "null", string min = "null", string max = "null", string from = "null", string to = "null",
            string name = "null", string folders = "null")
            => $$"""{"extensions":{{ext}},"minBytes":{{min}},"maxBytes":{{max}},"modifiedFrom":{{from}},"modifiedTo":{{to}},"nameContains":{{name}},"foldersOnly":{{folders}}}""";

        static string Act(string type, string criteria = "null", string sortKey = "null", string descending = "null", string commandId = "null")
            => $$"""{"type":"{{type}}","criteria":{{criteria}},"sortKey":{{sortKey}},"descending":{{descending}},"commandId":{{commandId}}}""";

        static string Plan(params string[] actions) => $$"""{"summary":"Plan der KI","actions":[{{string.Join(",", actions)}}]}""";

        static PalettePlan? Parse(string json, out string? problem) => PaletteTranslator.Parse(Json(json), Registry(), out problem, De);

        // ---- Anfrage ----

        [Fact]
        public void Translator_Request_NoPaths_HasCommandIds_Date()
        {
            CommandRegistry r = Registry();
            var now = new DateTime(2026, 12, 10, 14, 37, 12, DateTimeKind.Local);
            const string sentence = "alle PDFs größer 5 MB von letzter Woche";
            KiRequest req = PaletteTranslator.BuildRequest(sentence, r.All, now);

            Assert.Equal(KiFeature.Palette, req.Feature);
            Assert.Equal(KiData.Sentence, req.Sends);                                     // nur der Satz ist Nutzerdatum
            Assert.All(req.Parts, p => Assert.IsType<KiText>(p));                         // keine Bilder
            Assert.Equal(sentence, ((KiText)req.Parts[^1]).Text);                        // der Satz unverändert, als eigener Teil
            string all = req.System + "\n" + string.Join("\n", req.Parts.Cast<KiText>().Select(t => t.Text));

            // Datum ohne Uhrzeit
            Assert.Contains("2026-12-10", all);
            Assert.DoesNotContain("14:37", all);
            Assert.DoesNotContain(":12", all);
            // Befehlsliste: Id und Name, nur Palettenbefehle, ohne KI-Befehle
            Assert.Contains("file.copy", all);
            Assert.Contains("Kopieren", all);
            Assert.Contains("view.sortDate", all);
            Assert.Contains("sel.all", all);
            Assert.DoesNotContain("app.palette", all);
            Assert.DoesNotContain("cmdline.run", all);
            Assert.DoesNotContain("ki.test", all);
            Assert.DoesNotContain("KI-Testbefehl", all);
            // Spaltennamen mit ihren Sortierschlüsseln
            foreach (string col in new[] { "Name", "Endung", "Größe", "Geändert", "Erstellt" }) Assert.Contains(col, all);
            foreach (string key in new[] { "name", "ext", "size", "modified", "created" }) Assert.Contains(key, all);
            // keine Pfade
            Assert.DoesNotContain(":\\", all);
            Assert.DoesNotContain(Path.GetTempPath().TrimEnd('\\', '/'), all, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Environment.CurrentDirectory, all, StringComparison.OrdinalIgnoreCase);

            // „?“ am Anfang ist nur der Auslöser in der Palette, kein Teil des Satzes
            Assert.Equal("alle PDFs", ((KiText)PaletteTranslator.BuildRequest(" ?alle PDFs ", r.All, now).Parts[^1]).Text);
        }

        [Fact]
        public void Schema_Fixed_StrictEverywhere()
        {
            CommandRegistry r = Registry();
            JsonElement a = PaletteTranslator.BuildRequest("eins", r.All, DateTime.Now).Schema;
            r.Add(new CommandDef("x.neu", "Neu", "Test"), _ => true, _ => Task.CompletedTask);
            JsonElement b = PaletteTranslator.BuildRequest("zwei", r.All, DateTime.Now.AddDays(3)).Schema;
            Assert.Equal(a.GetRawText(), b.GetRawText());                                // fest: hängt weder vom Satz noch von den Befehlen ab

            int objects = 0;
            void Check(JsonElement s)
            {
                if (s.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement e in s.EnumerateArray()) Check(e);
                    return;
                }
                if (s.ValueKind != JsonValueKind.Object) return;
                if (s.TryGetProperty("type", out JsonElement t) && t.ValueKind == JsonValueKind.String && t.GetString() == "object")
                {
                    objects++;
                    Assert.False(s.GetProperty("additionalProperties").GetBoolean());
                    var props = s.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order().ToArray();
                    var required = s.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).Order().ToArray();
                    Assert.Equal(props, required);
                }
                foreach (JsonProperty p in s.EnumerateObject()) Check(p.Value);
            }
            Check(a);
            Assert.Equal(3, objects);                                                     // Plan, Aktion, Kriterien
            Assert.Equal(new[] { "command", "filter", "mark", "sort", "unmark" },
                a.GetProperty("properties").GetProperty("actions").GetProperty("items").GetProperty("properties").GetProperty("type")
                    .GetProperty("enum").EnumerateArray().Select(e => e.GetString()).Order().ToArray());
        }

        // ---- Antwort ----

        [Fact]
        public void Parse_ValidPlan()
        {
            PalettePlan? plan = Parse(Plan(
                Act("filter", Crit(ext: """["PDF", ".docx", "*.txt", "pdf"]""", min: "5242880", from: "\"2026-12-02\"")),
                Act("mark", Crit(name: "\" rechnung \"", folders: "false")),
                Act("unmark", Crit(to: "\"2026-12-01\"", folders: "true")),
                Act("sort", sortKey: "\"size\"", descending: "true"),
                Act("command", commandId: "\"file.copy\"")), out string? problem);

            Assert.Null(problem);
            Assert.NotNull(plan);
            Assert.Equal(5, plan.Actions.Count);
            var f = Assert.IsType<FilterAction>(plan.Actions[0]);
            Assert.Equal(new[] { "pdf", "docx", "txt" }, f.Criteria.Extensions);         // ohne Punkt und Stern, ohne Doppelte
            Assert.Equal(5 * MB, f.Criteria.MinBytes);
            Assert.Null(f.Criteria.MaxBytes);
            Assert.Equal(new DateTime(2026, 12, 2), f.Criteria.ModifiedFrom);
            Assert.Null(f.Criteria.ModifiedTo);
            Assert.Null(f.Criteria.FoldersOnly);
            var m = Assert.IsType<MarkAction>(plan.Actions[1]);
            Assert.True(m.Mark);
            Assert.Equal("rechnung", m.Criteria.NameContains);
            Assert.False(m.Criteria.FoldersOnly);
            var u = Assert.IsType<MarkAction>(plan.Actions[2]);
            Assert.False(u.Mark);
            Assert.Equal(new DateTime(2026, 12, 1), u.Criteria.ModifiedTo);
            Assert.Equal(new SortAction(SortKey.Size, true), plan.Actions[3]);
            Assert.Equal(new CommandAction("file.copy"), plan.Actions[4]);
            Assert.True(plan.ModifiesFiles);
            // Vorschau: was wirklich ausgeführt wird (aus den geprüften Aktionen, nicht der Text der KI)
            Assert.Equal("Filter: *.pdf;*.docx;*.txt, ≥ 5 MB, ab 02.12.2026 · Markieren: nur Dateien, Name enthält „rechnung“ · "
                + "Markierung aufheben: nur Ordner, bis 01.12.2026 · Sortieren: Größe absteigend · Befehl: Kopieren", plan.Summary);

            // nur ansehen/sortieren: ändert keine Dateien; fehlende Kriterienfelder und „descending“ zählen als nicht gesetzt
            plan = Parse("""{"summary":"s","actions":[{"type":"filter","criteria":{"extensions":["jpg"]}},{"type":"sort","sortKey":"modified"},{"type":"command","commandId":"view.sortName"}]}""",
                out problem);
            Assert.Null(problem);
            Assert.NotNull(plan);
            Assert.False(plan.ModifiesFiles);
            Assert.Equal(new SortAction(SortKey.Modified, false), plan.Actions[1]);
            Assert.Equal("Filter: *.jpg · Sortieren: Geändert aufsteigend · Befehl: Nach Name sortieren", plan.Summary);
        }

        [Fact]
        public void Parse_UnknownCommandId_Rejected()
        {
            // unbekannt, nicht in der Palette (app.palette, cmdline.run), KI-Befehl, falsche Schreibweise
            foreach (string id in new[] { "file.shred", "app.palette", "cmdline.run", "ki.test", "FILE.COPY", "file.copy.x" })
            {
                PalettePlan? plan = Parse(Plan(Act("sort", sortKey: "\"name\""), Act("command", commandId: JsonSerializer.Serialize(id))), out string? problem);
                Assert.Null(plan);
                Assert.Equal(L.F("Die KI schlägt einen unbekannten Befehl vor: {0}", id), problem);
            }

            // eine sehr lange oder seltsame Kennung erscheint gekürzt und ohne Steuerzeichen in der Meldung
            string odd = "x\n" + new string('y', 500);
            Assert.Null(Parse(Plan(Act("command", commandId: JsonSerializer.Serialize(odd))), out string? p2));
            Assert.DoesNotContain("\n", p2);
            Assert.True(p2!.Length < 140, p2);
        }

        public static TheoryData<string> Garbage()
        {
            string ok = Act("sort", sortKey: "\"name\"");
            return new TheoryData<string>
            {
                "[]",
                "\"Text\"",
                "null",
                "{}",
                """{"summary":"x"}""",
                """{"actions":[]}""",
                """{"summary":"x","actions":{}}""",
                """{"summary":"x","actions":[1]}""",
                """{"summary":"x","actions":[null]}""",
                """{"summary":1,"actions":[]}""",
                Plan(),                                                                   // leer
                Plan(Act("delete")),                                                      // unbekannter Typ
                Plan(Act("FILTER", Crit(ext: """["pdf"]"""))),
                """{"type":1}""",
                """{"summary":"x","actions":[{"type":1}]}""",
                """{"summary":"x","path":"C:\\","actions":[""" + ok + "]}",               // unbekanntes Feld
                """{"summary":"x","actions":[{"type":"sort","sortKey":"name","shell":"del"}]}""",
                Plan(Act("filter", """{"extensions":["pdf"],"path":"C:\\"}""")),
                """{"summary":"x","summary":"y","actions":[""" + ok + "]}",               // doppeltes Feld
                Plan(Act("filter")),                                                      // fehlende Pflichtfelder
                Plan(Act("mark")),
                Plan(Act("sort")),
                Plan(Act("command")),
                """{"summary":"x","actions":[{"criteria":null}]}""",
                Plan(Act("sort", sortKey: "\"color\"")),                                  // unbekannter Sortierschlüssel
                Plan(Act("sort", sortKey: "\"name\"", descending: "\"ja\"")),
                Plan(Act("filter", Crit(min: "-1"))),                                     // unplausible Werte
                Plan(Act("filter", Crit(max: "-5"))),
                Plan(Act("filter", Crit(min: "10", max: "5"))),
                Plan(Act("filter", Crit(min: "1.5"))),
                Plan(Act("filter", Crit(min: "\"5 MB\""))),
                Plan(Act("filter", Crit(min: "1e30"))),
                Plan(Act("filter", Crit(from: "\"2026-12-05\"", to: "\"2026-12-01\""))),
                Plan(Act("filter", Crit(from: "\"02.12.2026\""))),
                Plan(Act("filter", Crit(from: "\"2026-12-02T10:00:00\""))),
                Plan(Act("filter", Crit(to: "\"2026-02-30\""))),
                Plan(Act("filter", Crit(ext: "\"pdf\""))),
                Plan(Act("filter", Crit(ext: """["../pdf"]"""))),                       // Pfadtrenner, ".."
                Plan(Act("filter", Crit(ext: """["a\\b"]"""))),
                Plan(Act("filter", Crit(ext: """["*"]"""))),
                Plan(Act("filter", Crit(ext: """[""]"""))),
                Plan(Act("filter", Crit(ext: """["p df"]"""))),
                Plan(Act("filter", Crit(ext: """[1]"""))),
                Plan(Act("filter", Crit(ext: "[\"" + new string('x', 40) + "\"]"))),
                Plan(Act("filter", Crit(name: "\"a/b\""))),
                Plan(Act("filter", Crit(name: "\"..\\\\x\""))),
                Plan(Act("filter", Crit(folders: "\"true\""))),
                Plan(Act("filter", Crit())),                                              // keine Bedingung
                Plan(Act("filter", Crit(ext: "[]", name: "\"  \""))),
                Plan(Act("filter", Crit(ext: """["pdf"]""", folders: "true"))),          // Ordner haben weder Endung noch Größe
                Plan(Act("mark", Crit(min: "1", folders: "true"))),
                Plan(Act("command", commandId: "\"view.sortName\""), Act("command", commandId: "\"view.sortDate\"")),   // höchstens ein Befehl, am Ende
                Plan(Act("command", commandId: "\"view.sortName\""), ok),
                Plan(Enumerable.Repeat(ok, 11).ToArray()),                                // zu viele Aktionen
            };
        }

        [Theory]
        [MemberData(nameof(Garbage))]
        public void Parse_Garbage_Rejected(string json)
        {
            PalettePlan? plan = Parse(json, out string? problem);
            Assert.Null(plan);
            Assert.False(string.IsNullOrWhiteSpace(problem));
        }

        [Fact]
        public void Parse_NoAction_ExplanationOfTheKiInProblem()
        {
            Assert.Null(Parse("""{"summary":"Dafür gibt es keinen Befehl.","actions":[]}""", out string? problem));
            Assert.Equal(L.F("Die KI hat keine passende Aktion gefunden: {0}", "Dafür gibt es keinen Befehl."), problem);
            Assert.Null(Parse("""{"summary":" ","actions":[]}""", out problem));
            Assert.Equal(L.T("Die KI hat keine Aktion vorgeschlagen."), problem);
        }
    }
}
