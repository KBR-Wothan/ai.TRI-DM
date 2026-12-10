using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Muster aus Sprache, Kern (<see cref="PatternFromText"/>): was an die KI geht (nur der Satz und höchstens 20 Namen – keine Pfade), das
    /// feste Schema und die strenge Prüfung der Antwort (Review-Schwerpunkt 3): Platzhalter nur mit * ? ;, regulärer Ausdruck nur, wo erlaubt,
    /// und nur kompilierbar; Pfadtrenner, „..“, leeres oder fremdes JSON werden abgelehnt.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class PatternFromTextTests
    {
        public PatternFromTextTests() => L.Init("de");

        static JsonElement Json(string s)
        {
            using var d = JsonDocument.Parse(s);
            return d.RootElement.Clone();
        }

        static string Answer(string pattern, bool regex, string explanation = "Alle PDF-Dateien.")
            => JsonSerializer.Serialize(new { pattern, isRegex = regex, explanation });

        static PatternResult? Parse(string json, out string? problem, bool allowRegex = true)
            => PatternFromText.Parse(Json(json), out problem, allowRegex);

        static string AllText(KiRequest r) => r.System + "\n" + string.Join("\n", r.Parts.Cast<KiText>().Select(t => t.Text));

        [Fact]
        public void Pattern_Request_OnlyNames_Max20()
        {
            string dir = Path.Combine(Path.GetTempPath(), "aitri-test-" + Guid.NewGuid().ToString("N"));
            var names = Enumerable.Range(1, 30).Select(i => $"Datei-{i:D2}.pdf").ToList();
            names[0] = Path.Combine(dir, "Datei-01.pdf");                                            // ein Pfad statt eines Namens: nur der Name geht mit
            const string description = "alle Rechnungen von 2024";
            KiRequest req = PatternFromText.BuildRequest(description, names, allowRegex: false);

            Assert.Equal(KiFeature.Pattern, req.Feature);
            Assert.Equal(KiData.Sentence | KiData.Names, req.Sends);
            Assert.All(req.Parts, p => Assert.IsType<KiText>(p));                                     // keine Bilder
            Assert.Equal(description, ((KiText)req.Parts[^1]).Text);                                // der Satz als eigener, letzter Teil
            string all = AllText(req);
            int sent = names.Select(n => Path.GetFileName(n)).Count(n => all.Contains(n, StringComparison.Ordinal));
            Assert.Equal(PatternFromText.MaxSamples, sent);
            Assert.Equal(20, PatternFromText.MaxSamples);
            Assert.Contains("Datei-01.pdf", all);                                                   // verteilt über die Liste: der erste …
            Assert.Contains("Datei-29.pdf", all);                                                   // … und einer vom Ende
            Assert.DoesNotContain(dir, all, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Path.GetTempPath().TrimEnd('\\', '/'), all, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(":\\", all);

            // ohne Namen: nur der Satz; mit erlaubtem regulärem Ausdruck sagt die Anweisung das
            KiRequest empty = PatternFromText.BuildRequest(description, [], allowRegex: false);
            Assert.Equal(KiData.Sentence | KiData.Names, empty.Sends);
            Assert.DoesNotContain("regular expression", empty.System, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("regular expression", PatternFromText.BuildRequest(description, names, allowRegex: true).System, StringComparison.OrdinalIgnoreCase);

            // festes, strenges Schema
            JsonElement schema = req.Schema;
            Assert.Equal(empty.Schema.GetRawText(), schema.GetRawText());
            Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(new[] { "explanation", "isRegex", "pattern" },
                schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Order().ToArray());
        }

        [Fact]
        public void Pattern_Parse_Wildcard_Regex_InvalidRegexRejected()
        {
            // Platzhalter: getrimmt, mehrere mit ;
            PatternResult? r = Parse(Answer(" *.pdf ; *.docx ", false, "  Alle PDF-\nund Word-Dateien.\t"), out string? problem, allowRegex: false);
            Assert.Null(problem);
            Assert.Equal(new PatternResult("*.pdf;*.docx", false, "Alle PDF- und Word-Dateien."), r);
            Assert.Equal("IMG_????.jpg", Parse(Answer("IMG_????.jpg", false), out _)!.Pattern);

            // regulärer Ausdruck: nur, wo erlaubt, und nur, wenn er sich kompilieren lässt
            r = Parse(Answer(@"^\d{4}-\d{2}-\d{2}_", true, "Datum am Anfang."), out problem);
            Assert.Null(problem);
            Assert.Equal(new PatternResult(@"^\d{4}-\d{2}-\d{2}_", true, "Datum am Anfang."), r);
            Assert.Null(Parse(Answer(@"^\d{4}", true), out problem, allowRegex: false));
            Assert.Equal("Die KI schlägt einen regulären Ausdruck vor – hier gehen nur Platzhalter (* ? ;).", problem);
            Assert.Null(Parse(Answer("([a-z", true), out problem));
            Assert.StartsWith("Ungültiger regulärer Ausdruck: ", problem);
            Assert.Null(Parse(Answer("(?<x", true), out problem));
            Assert.StartsWith("Ungültiger regulärer Ausdruck: ", problem);

            // Platzhalter: keine Pfadtrenner, kein „..“, keine im Namen unzulässigen Zeichen, keine Steuerzeichen
            foreach (string bad in new[] { @"belege\*.pdf", "belege/*.pdf", "..", "*..*", @"C:*.pdf", "*.pdf|*.txt", "<*>", "\"*\"", "a\u0001*" })
            {
                Assert.Null(Parse(Answer(bad, false), out problem));
                Assert.Equal("Das Muster der KI ist ungültig: nur Namen mit * und ?, mehrere mit ; getrennt – keine Pfade.", problem);
            }
            Assert.Null(Parse(Answer(new string('a', PatternFromText.MaxPatternLength + 1), false), out problem));
            Assert.Equal("Das Muster der KI ist zu lang.", problem);

            // kein Muster: die Erklärung der KI
            Assert.Null(Parse(Answer(" ; ", false, "Dafür gibt es kein Muster."), out problem));
            Assert.Equal("Die KI hat kein passendes Muster gefunden: Dafür gibt es kein Muster.", problem);
            Assert.Null(Parse(Answer("", false, ""), out problem));
            Assert.Equal("Die KI hat kein Muster vorgeschlagen.", problem);

            // leeres, fremdes oder unvollständiges JSON
            Assert.Null(Parse("{}", out problem));
            Assert.Equal("In der Antwort der KI fehlt die Angabe „pattern“.", problem);
            Assert.Null(Parse("[]", out problem));
            Assert.Equal("Die Antwort der KI hat nicht das erwartete Format.", problem);
            Assert.Null(Parse("""{"pattern":"*.pdf","isRegex":false,"explanation":"x","command":"del"}""", out problem));
            Assert.Equal("Die Antwort der KI enthält ein unbekanntes Feld: command", problem);
            Assert.Null(Parse("""{"pattern":"*.pdf","isRegex":"nein","explanation":"x"}""", out problem));
            Assert.Equal("Die Angabe „isRegex“ in der Antwort der KI ist ungültig.", problem);
            Assert.Null(Parse("""{"pattern":"*.pdf","isRegex":false}""", out problem));
            Assert.Equal("In der Antwort der KI fehlt die Angabe „explanation“.", problem);

            // die Erklärung wird bereinigt und gekürzt angezeigt
            r = Parse(Answer("*.pdf", false, new string('x', 1000)), out problem);
            Assert.NotNull(r);
            Assert.True(r!.Explanation.Length <= PatternFromText.MaxExplanationLength + 1);
            Assert.EndsWith("…", r.Explanation);
        }
    }
}
