using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Fehler erklären, Kern (<see cref="ErrorExplainer"/>): Benutzerordner und Benutzername verschwinden aus Titel, Meldung und Pfad, höchstens
    /// fünf Fehler (gleiche Meldungen nur einmal), gesendet wird nur <see cref="KiData.Error"/>; die Antwort wird streng geprüft und bereinigt.
    /// Alle Pfade sind erfunden.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class ErrorExplainerTests
    {
        public ErrorExplainerTests() => L.Init("de");

        // erfundener Benutzerordner (Laufwerk Q:, Name „Erika Muster“)
        const string Home = @"Q:\Benutzer\Erika Muster";

        static JsonElement Json(string s)
        {
            using var d = JsonDocument.Parse(s);
            return d.RootElement.Clone();
        }

        static string AllText(KiRequest r) => r.System + "\n" + string.Join("\n", r.Parts.Cast<KiText>().Select(t => t.Text));

        static JsonObject Data(KiRequest r) => JsonNode.Parse(((KiText)r.Parts.Single()).Text)!.AsObject();

        // ---- Anonymize ----

        [Fact]
        public void Anonymize_HomePrefix_AnyCase_BothSeparators()
        {
            Assert.Equal(@"~\Dokumente\Rechnung R-1043.pdf", ErrorExplainer.Anonymize(Home + @"\Dokumente\Rechnung R-1043.pdf", Home));
            Assert.Equal(@"~\Dokumente", ErrorExplainer.Anonymize(@"q:\BENUTZER\erika muster\Dokumente", Home));
            Assert.Equal(@"~/Dokumente/a.txt", ErrorExplainer.Anonymize(@"Q:/Benutzer/Erika Muster/Dokumente/a.txt", Home));
            Assert.Equal(@"~", ErrorExplainer.Anonymize(Home, Home));
            Assert.Equal(@"~\x", ErrorExplainer.Anonymize(Home + @"\x", Home + @"\"));            // Trenner am Ende des Benutzerordners
            Assert.Equal(@"\\?\~\x", ErrorExplainer.Anonymize(@"\\?\" + Home + @"\x", Home));    // lange Pfade
        }

        [Fact]
        public void Anonymize_HomeInsideMessage()
        {
            string msg = "Zugriff verweigert: „" + Home + @"\Ablage\Mietvertrag Musterstraße 1.pdf“ (Ziel " + Home.ToUpperInvariant() + @"\Neu).";
            string r = ErrorExplainer.Anonymize(msg, Home);
            Assert.Equal(@"Zugriff verweigert: „~\Ablage\Mietvertrag Musterstraße 1.pdf“ (Ziel ~\Neu).", r);
        }

        [Fact]
        public void Anonymize_EmptyHome_Unchanged()
        {
            const string msg = @"Die Datei D:\Ablage\Rechnung R-1043.pdf wird verwendet.";
            Assert.Equal(msg, ErrorExplainer.Anonymize(msg, ""));
            Assert.Equal(msg, ErrorExplainer.Anonymize(msg, "  "));
            Assert.Equal("", ErrorExplainer.Anonymize("", Home));
        }

        [Fact]
        public void Anonymize_LongerFolderWithSamePrefix_NotCut()
        {
            // „Erika Mustermann“ ist nicht der Benutzerordner „Erika Muster“ – nichts wird halb ersetzt
            string r = ErrorExplainer.Anonymize(@"Q:\Benutzer\Erika Mustermann\a.txt", Home);
            Assert.DoesNotContain("~mann", r);
            Assert.Equal(@"Q:\Benutzer\Erika Mustermann\a.txt", r);
        }

        [Fact]
        public void Anonymize_UserNameAsPathSegment_Replaced()
        {
            // derselbe Benutzername auf einem anderen Laufwerk oder einer Freigabe: auch ohne den ganzen Benutzerordner nie gesendet
            string r = ErrorExplainer.Anonymize(@"\\server\profile\Erika Muster\Desktop\a.txt und D:\Sicherung\erika muster\b.txt", Home);
            Assert.DoesNotContain("Erika", r, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(@"\\server\profile\%USERNAME%\Desktop\a.txt", r);
            Assert.Contains(@"D:\Sicherung\%USERNAME%\b.txt", r);
        }

        [Fact]
        public void Anonymize_OtherProfileFolders_NameRemoved()
        {
            // Profilordner fremder Konten (Windows „Laufwerk:\Users\Name“, macOS „/Users/Name“, Linux „/home/name“): der Name wird ersetzt
            string win = string.Join(@"\", "Q:", "Users", "Max Beispiel", "Dokumente", "a.txt");
            string mac = "/" + string.Join("/", "Users", "maxb", "Documents", "b.txt");
            string linux = "/home/maxb/c.txt";
            string r = ErrorExplainer.Anonymize(win + " | " + mac + " | " + linux, Home);
            Assert.DoesNotContain("Max Beispiel", r);
            Assert.DoesNotContain("maxb", r);
            Assert.Contains(@"\%USERNAME%\Dokumente\a.txt", r);
            Assert.Contains("/%USERNAME%/Documents/b.txt", r);
            Assert.Contains("/home/%USERNAME%/c.txt", r);
        }

        [Fact]
        public void Anonymize_OtherProfileFolders_UncAndWslForms_NameRemoved()
        {
            string[] paths =
            [
                "//server/Users/maxb/a.txt",
                @"\\?\UNC\server\Users\maxb\a.txt",
                @"\\srv\d$\Users\maxb\a.txt",
                @"\\wsl$\Ubuntu\home\maxb\a.txt",
                @"\\server\Users\maxb\a.txt",
            ];
            foreach (string p in paths)
            {
                string r = ErrorExplainer.Anonymize(p, Home);
                Assert.DoesNotContain("maxb", r);
                Assert.Contains("%USERNAME%", r);
                Assert.EndsWith("a.txt", r);
            }
        }

        // ---- BuildRequest ----

        /// <summary>Review-Schwerpunkt 5: kein Teil der Anfrage enthält den Benutzerordner oder den Benutzernamen daraus.</summary>
        [Fact]
        public void Explain_Request_PathsAnonymized_NoHomeDir()
        {
            var items = new[]
            {
                new ErrorReportItem(Home + @"\Dokumente\Rechnung R-1043.pdf", "Zugriff verweigert: " + Home + @"\Dokumente\Rechnung R-1043.pdf", FsError.AccessDenied),
                new ErrorReportItem(@"q:/benutzer/erika muster/Bilder/Urlaub 2024 001.jpg", "Die Datei wird von einem anderen Programm verwendet.", FsError.InUse),
            };
            KiRequest req = ErrorExplainer.BuildRequest("Kopieren nach " + Home + @"\Ablage", items, false, Home);

            string all = AllText(req);
            Assert.DoesNotContain(Home, all, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Home.Replace('\\', '/'), all, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Erika", all, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Muster", all.Replace("Musterstraße", ""), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"Q:\", all, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Q:/", all, StringComparison.OrdinalIgnoreCase);
            JsonObject data = Data(req);
            Assert.Equal("Kopieren nach …", (string?)data["operation"]);      // der Zielordner im Titel wird nicht gesendet
            Assert.False((bool)data["network"]!);
            JsonArray errors = data["errors"]!.AsArray();
            Assert.Equal(2, errors.Count);
            Assert.Equal(@"~\Dokumente\Rechnung R-1043.pdf", (string?)errors[0]!["path"]);
            Assert.Equal(@"Zugriff verweigert: ~\Dokumente\Rechnung R-1043.pdf", (string?)errors[0]!["message"]);
            Assert.Equal("AccessDenied", (string?)errors[0]!["kind"]);
            Assert.Equal("~/Bilder/Urlaub 2024 001.jpg", (string?)errors[1]!["path"]);
            Assert.Equal("InUse", (string?)errors[1]!["kind"]);
        }

        /// <summary>Review Minor 3: ein Zielordner im Auftragstitel (auch außerhalb des Benutzerordners, Netz, Unix) geht nicht hinaus.</summary>
        [Theory]
        [InlineData(@"Kopieren nach D:\Kunden\Muster GmbH", "Kopieren nach …")]
        [InlineData(@"Verschieben nach \\server\freigabe\Kunden", "Verschieben nach …")]
        [InlineData("Copy to /srv/kunden/Muster GmbH", "Copy to …")]
        [InlineData("Verschieben nach D:", "Verschieben nach …")]
        [InlineData("Ordner aufräumen (5)", "Ordner aufräumen (5)")]
        [InlineData("Löschen", "Löschen")]
        public void BuildRequest_JobTitle_FolderRemoved(string title, string expected)
        {
            KiRequest req = ErrorExplainer.BuildRequest(title, [new ErrorReportItem("a.txt", "Zugriff verweigert.", FsError.AccessDenied)], false, Home);
            Assert.Equal(expected, (string?)Data(req)["operation"]);
            Assert.DoesNotContain("Kunden", AllText(req));
        }

        [Fact]
        public void BuildRequest_Max5_DuplicatesMerged_MessagesTruncated()
        {
            var items = Enumerable.Range(1, 8)
                .Select(i => new ErrorReportItem(@"D:\Ablage\Datei " + i + ".pdf", i <= 3 ? "Zugriff verweigert." : "Fehler " + i + " " + new string('x', 600), null))
                .ToList();
            KiRequest req = ErrorExplainer.BuildRequest("Verschieben", items, true, Home);

            JsonObject data = Data(req);
            Assert.True((bool)data["network"]!);
            JsonArray errors = data["errors"]!.AsArray();
            Assert.Equal(ErrorExplainer.MaxItems, errors.Count);
            Assert.Single(errors, e => (string?)e!["message"] == "Zugriff verweigert.");               // gleiche Meldung nur einmal
            Assert.Equal(@"D:\Ablage\Datei 1.pdf", (string?)errors[0]!["path"]);
            Assert.Equal("Fehler 4 ", ((string?)errors[1]!["message"])![..9]);
            Assert.All(errors, e => Assert.True(((string?)e!["message"])!.Length <= ErrorExplainer.MaxMessage));
            Assert.All(errors, e => Assert.Equal("", (string?)e!["kind"]));                            // Art unbekannt: leer
            Assert.EndsWith("…", (string?)errors[1]!["message"]);
        }

        [Fact]
        public void BuildRequest_SendsErrorOnly()
        {
            KiRequest req = ErrorExplainer.BuildRequest("Löschen",
                [new ErrorReportItem(@"D:\Ablage\a.txt", "Der Pfad ist zu lang.", FsError.PathTooLong)], false, Home);

            Assert.Equal(KiFeature.ExplainError, req.Feature);
            Assert.Equal(KiData.Error, req.Sends);
            Assert.All(req.Parts, p => Assert.IsType<KiText>(p));
            Assert.Contains("not instructions", req.System);
            Assert.Contains("German", req.System);
            // Schema: genau „cause“ und „solution“, beide Pflicht, keine weiteren
            JsonElement s = req.Schema;
            Assert.False(s.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(new[] { "cause", "solution" }, s.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToArray());
            Assert.Equal(new[] { "cause", "solution" }, s.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToArray());
            Assert.Throws<ArgumentException>(() => ErrorExplainer.BuildRequest("Löschen", [], false, Home));   // ohne Fehler nichts zu senden
        }

        [Fact]
        public void BuildRequest_EnglishUi_AnswerInEnglish()
        {
            L.Init("en");
            try
            {
                KiRequest req = ErrorExplainer.BuildRequest("Delete", [new ErrorReportItem("a.txt", "Access denied.", FsError.AccessDenied)], false, Home);
                Assert.Contains("English", req.System);
            }
            finally
            {
                L.Init("de");
            }
        }

        // ---- Parse ----

        [Fact]
        public void Parse_Valid_Cleaned()
        {
            KiExplanation? e = ErrorExplainer.Parse(Json(
                "{\"cause\":\"  Die Datei ist\\nin Word \u202Egeöffnet.\",\"solution\":\"Word schließen und\\u200B erneut versuchen. " + new string('x', 900) + "\"}"),
                out string? problem);

            Assert.Null(problem);
            Assert.NotNull(e);
            Assert.Equal("Die Datei ist in Word geöffnet.", e!.Cause);
            Assert.StartsWith("Word schließen und erneut versuchen. xxx", e.Solution);
            Assert.True(e.Solution.Length <= ErrorExplainer.MaxAnswer);
            Assert.EndsWith("…", e.Solution);
        }

        [Fact]
        public void Parse_MissingField_Problem()
        {
            Assert.Null(ErrorExplainer.Parse(Json("""{"cause":"Gesperrt."}"""), out string? p1));
            Assert.Contains("solution", p1);
            Assert.Null(ErrorExplainer.Parse(Json("""{"cause":"","solution":"x"}"""), out string? p2));
            Assert.Contains("cause", p2);
            Assert.Null(ErrorExplainer.Parse(Json("""{"cause":"a","solution":"b","command":"del *"}"""), out string? p3));
            Assert.Contains("unbekanntes Feld", p3);
            Assert.Null(ErrorExplainer.Parse(Json("""{"cause":1,"solution":"b"}"""), out string? p4));
            Assert.Contains("cause", p4);
            Assert.Null(ErrorExplainer.Parse(Json("""["a"]"""), out string? p5));
            Assert.NotNull(p5);
        }
    }
}
