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
    /// Umbenennen nach Beispiel, Kern (<see cref="RenameByExample"/>): gesendet werden nur Namen (die Paare alt → neu und höchstens 20 weitere),
    /// die Antwort wird zur Regel des Mehrfach-Umbenennens – und nur übernommen, wenn sie jedes Beispiel exakt nachbildet (geprüft mit
    /// <see cref="RenamePreview"/>). Unbrauchbare Antworten (Pfadtrenner, fehlerhafte Vorlage, ungültiger Ausdruck, leeres JSON) werden
    /// abgelehnt (Review-Schwerpunkt 3).
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class RenameByExampleTests
    {
        static readonly IFileSystem Fs = TestPlatform.Windows().Fs;
        const string Dir = @"C:\Daten";

        public RenameByExampleTests() => L.Init("de");

        static RenameItem F(string name)
            => new(FsPath.Combine(Dir, name), new FileEntry { Name = name, Kind = EntryKind.File, ModifiedUtc = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc) });

        static JsonElement Json(string s)
        {
            using var d = JsonDocument.Parse(s);
            return d.RootElement.Clone();
        }

        static string Rule(string name = "[N]", string ext = "[E]", int start = 1, int step = 1, int digits = 1, string search = "", string replace = "",
            bool regex = false, bool matchCase = false, string @case = "keep")
            => JsonSerializer.Serialize(new
            {
                nameTemplate = name, extTemplate = ext, counterStart = start, counterStep = step, counterDigits = digits, search, replace,
                useRegex = regex, matchCase, @case,
            });

        static Dictionary<string, string> Examples(params (string Old, string New)[] m)
            => m.ToDictionary(x => FsPath.Combine(Dir, x.Old), x => x.New, StringComparer.OrdinalIgnoreCase);

        static RenameItem[] Items(params string[] names) => names.Select(F).ToArray();

        static RenameOptions? Parse(string json, RenameItem[] items, Dictionary<string, string> examples, out string? problem)
            => RenameByExample.Parse(Json(json), items, examples, Fs, out problem);

        static readonly RenameItem[] Fotos = Items("IMG_0001.jpg", "IMG_0002.jpg", "IMG_0003.jpg", "IMG_0004.jpg");
        static readonly Dictionary<string, string> Urlaub = Examples(("IMG_0001.jpg", "Urlaub-01.jpg"), ("IMG_0003.jpg", "Urlaub-03.jpg"));

        [Fact]
        public void Example_Request_OnlyNames()
        {
            string dir = Path.Combine(Path.GetTempPath(), "aitri-test-" + Guid.NewGuid().ToString("N"));
            var others = Enumerable.Range(1, 30).Select(i => $"Anderes-{i:D2}.jpg").ToList();
            others[0] = Path.Combine(dir, "Anderes-01.jpg");                                          // ein Pfad statt eines Namens: nur der Name geht mit
            KiRequest req = RenameByExample.BuildRequest(
                [(Path.Combine(dir, "IMG_0001.jpg"), "Urlaub-01.jpg"), ("IMG_0003.jpg", "Urlaub-03.jpg")], others, [1, 3]);

            Assert.Equal(KiFeature.RenameByExample, req.Feature);
            Assert.Equal(KiData.Names, req.Sends);                                                   // nur Namen
            Assert.All(req.Parts, p => Assert.IsType<KiText>(p));
            string all = req.System + "\n" + string.Join("\n", req.Parts.Cast<KiText>().Select(t => t.Text));
            foreach (string s in new[] { "IMG_0001.jpg", "Urlaub-01.jpg", "IMG_0003.jpg", "Urlaub-03.jpg" }) Assert.Contains(s, all);
            Assert.Contains("\"position\":3", all);                                                   // die Stelle in der Liste (für den Zähler)
            Assert.Equal(RenameByExample.MaxOtherNames, others.Select(n => Path.GetFileName(n)).Count(n => all.Contains(n, StringComparison.Ordinal)));
            Assert.Equal(20, RenameByExample.MaxOtherNames);
            Assert.DoesNotContain(dir, all, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Path.GetTempPath().TrimEnd('\\', '/'), all, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(":\\", all);

            // festes, strenges Schema: genau die Felder der Regel
            JsonElement schema = req.Schema;
            Assert.Equal(RenameByExample.BuildRequest([("a.txt", "b.txt"), ("c.txt", "d.txt")], []).Schema.GetRawText(), schema.GetRawText());
            Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
            var props = schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order().ToArray();
            Assert.Equal(props, schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).Order().ToArray());
            Assert.Equal(new[] { "case", "counterDigits", "counterStart", "counterStep", "extTemplate", "matchCase", "nameTemplate", "replace", "search", "useRegex" }, props);
        }

        [Fact]
        public void Example_Parse_ReproducesExamples_Accepted()
        {
            // Zähler mit zwei Stellen: die Beispiele (1. und 3. Zeile) stimmen; die übrigen Zeilen folgen der Regel
            RenameOptions? o = Parse(Rule(name: "Urlaub-[C]", digits: 2), Fotos, Urlaub, out string? problem);
            Assert.Null(problem);
            Assert.NotNull(o);
            Assert.Equal(("Urlaub-[C]", "[E]", 1, 1, 2, "", "", false, false, CaseMode.Keep),
                (o!.NameTemplate, o.ExtTemplate, o.CounterStart, o.CounterStep, o.CounterDigits, o.Search, o.Replace, o.UseRegex, o.MatchCase, o.Case));
            Assert.Equal(new[] { "Urlaub-01.jpg", "Urlaub-02.jpg", "Urlaub-03.jpg", "Urlaub-04.jpg" },
                RenamePreview.Build(Fotos, o, Fs, _ => false).Select(r => r.NewName));

            // regulärer Ausdruck über den ganzen Namen, Schreibweise
            RenameItem[] belege = Items("2024-01-05 rechnung.PDF", "2023-12-24 angebot.pdf", "notiz.txt");
            o = Parse(Rule(search: @"^(\d{4}-\d{2}-\d{2}) (.+)\.(pdf)$", replace: "$2 $1.$3", regex: true, @case: "firstUpper"), belege,
                Examples(("2024-01-05 rechnung.PDF", "Rechnung 2024-01-05.pdf"), ("2023-12-24 angebot.pdf", "Angebot 2023-12-24.pdf")), out problem);
            Assert.Null(problem);
            Assert.Equal((true, CaseMode.FirstUpper), (o!.UseRegex, o.Case));
            Assert.Equal("Notiz.txt", RenamePreview.Build(belege, o, Fs, _ => false)[2].NewName);

            // eine Regel, die die Beispiele nachbildet, aber doppelte Zielnamen ergibt: übernommen wird nur die Regel – die Vorschau markiert
            // die Konflikte, ausgeführt wird so nichts
            o = Parse(Rule(name: "Beleg"), Items("a.txt", "b.txt", "c.txt"), Examples(("a.txt", "Beleg.txt"), ("c.txt", "Beleg.txt")), out problem);
            Assert.Null(problem);
            Assert.All(RenamePreview.Build(Items("a.txt", "b.txt", "c.txt"), o!, Fs, _ => false), r => Assert.Equal(RenameState.Duplicate, r.State));
        }

        [Fact]
        public void Example_Parse_DoesNotReproduce_Rejected()
        {
            // eine Stelle zu wenig: beide Beispiele weichen ab – nicht übernommen, die Abweichung steht in der Meldung
            Assert.Null(Parse(Rule(name: "Urlaub-[C]", digits: 1), Fotos, Urlaub, out string? problem));
            Assert.Equal("Die Regel der KI bildet nicht alle Beispiele nach – nicht übernommen:\n"
                + "„IMG_0001.jpg“ → erwartet „Urlaub-01.jpg“, ergab „Urlaub-1.jpg“\n"
                + "„IMG_0003.jpg“ → erwartet „Urlaub-03.jpg“, ergab „Urlaub-3.jpg“", problem);

            // eines stimmt, eines nicht: auch das wird nicht übernommen
            Assert.Null(Parse(Rule(name: "Urlaub-0[C]", step: 1), Fotos,
                Examples(("IMG_0001.jpg", "Urlaub-01.jpg"), ("IMG_0003.jpg", "Urlaub-3.jpg")), out problem));
            Assert.Equal("Die Regel der KI bildet nicht alle Beispiele nach – nicht übernommen:\n"
                + "„IMG_0003.jpg“ → erwartet „Urlaub-3.jpg“, ergab „Urlaub-03.jpg“", problem);

            // Groß-/Kleinschreibung zählt
            Assert.Null(Parse(Rule(name: "urlaub-[C]", digits: 2), Fotos, Urlaub, out problem));
            Assert.StartsWith("Die Regel der KI bildet nicht alle Beispiele nach", problem);

            // unbrauchbare Antworten
            void Rejected(string json, string message)
            {
                Assert.Null(Parse(json, Fotos, Urlaub, out string? p));
                Assert.Equal(message, p);
            }
            Rejected(Rule(name: @"Urlaub\[C]", digits: 2), "Die Regel der KI ist unbrauchbar: „nameTemplate“ enthält einen Pfadtrenner.");
            Rejected(Rule(ext: "../[E]"), "Die Regel der KI ist unbrauchbar: „extTemplate“ enthält einen Pfadtrenner.");
            Rejected(Rule(search: "IMG", replace: "a/b"), "Die Regel der KI ist unbrauchbar: „replace“ enthält einen Pfadtrenner.");
            Rejected(Rule(name: "Urlaub-[X]"), "Die Vorlage der KI ist ungültig: Unbekannter Baustein: [X]");
            Rejected(Rule(name: "Urlaub-[C"), "Die Vorlage der KI ist ungültig: Baustein ohne „]“: [C");
            Rejected(Rule(name: "[D] [N]"), "Die Regel der KI ist unbrauchbar: Datum und Zeit ([D], [T]) kann sie nicht kennen.");
            Rejected(Rule(ext: "[T]"), "Die Regel der KI ist unbrauchbar: Datum und Zeit ([D], [T]) kann sie nicht kennen.");
            Assert.Null(Parse(Rule(search: "([a-z", regex: true), Fotos, Urlaub, out problem));
            Assert.StartsWith("Ungültiger regulärer Ausdruck: ", problem);
            Rejected(Rule(digits: 0), "Die Angabe „counterDigits“ in der Antwort der KI ist ungültig.");
            Rejected(Rule(digits: 21), "Die Angabe „counterDigits“ in der Antwort der KI ist ungültig.");
            Rejected(Rule(start: -1), "Die Angabe „counterStart“ in der Antwort der KI ist ungültig.");
            Rejected(Rule(@case: "title"), "Die Angabe „case“ in der Antwort der KI ist ungültig.");
            Rejected(Rule(name: new string('a', 300)), "Die Angabe „nameTemplate“ in der Antwort der KI ist zu lang.");
            Rejected("{}", "In der Antwort der KI fehlt die Angabe „nameTemplate“.");
            Rejected("[]", "Die Antwort der KI hat nicht das erwartete Format.");
            Rejected(Rule().TrimEnd('}') + ""","command":"del"}""", "Die Antwort der KI enthält ein unbekanntes Feld: command");

            // ohne Beispiele lässt sich nichts prüfen
            Assert.Null(Parse(Rule(), Fotos, Examples(), out problem));
            Assert.Equal("Ohne Beispiele lässt sich die Regel nicht prüfen.", problem);
        }
    }
}
