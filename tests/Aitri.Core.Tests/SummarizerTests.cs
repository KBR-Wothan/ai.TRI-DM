using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Zusammenfassen, Kern (<see cref="Summarizer"/>): was an die KI geht (nur Name und Text bzw. relative Ordnerliste, nie ein Pfad, nie Bilder),
    /// das feste Schema und die strenge Prüfung der Antwort.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class SummarizerTests
    {
        public SummarizerTests() => L.Init("de");

        const string Text = "Sehr geehrte Damen und Herren, anbei die Rechnung R-1043 über 120,00 Euro, fällig am 01.03.2025.";

        static JsonElement Json(string s)
        {
            using var d = JsonDocument.Parse(s);
            return d.RootElement.Clone();
        }

        static string AllText(KiRequest r) => r.System + "\n" + string.Join("\n", r.Parts.Cast<KiText>().Select(t => t.Text));

        static DocumentContent Doc(string text, int pages = 1, bool noLayer = false) => new(text, [], pages, noLayer);

        [Fact]
        public void FileRequest_SendsNameTextOnly_ContentNames()
        {
            string dir = @"C:\Benutzer\Erika\Dokumente";
            KiRequest req = Summarizer.BuildFileRequest(dir + @"\Rechnung R-1043.pdf", Doc(Text));

            Assert.Equal(KiFeature.Summarize, req.Feature);
            Assert.Equal(KiData.Content | KiData.Names, req.Sends);
            Assert.All(req.Parts, p => Assert.IsType<KiText>(p));
            string all = AllText(req);
            Assert.Contains("Rechnung R-1043.pdf", all);
            Assert.Contains("R-1043 über 120,00 Euro", all);
            Assert.DoesNotContain("Erika", all);
            Assert.DoesNotContain("Dokumente", all);
            Assert.DoesNotContain(":\\", all);
            JsonObject sent = JsonNode.Parse(((KiText)req.Parts[0]).Text)!.AsObject();
            Assert.Equal("Rechnung R-1043.pdf", (string?)sent["fileName"]);
            Assert.False((bool)sent["truncated"]!);
            Assert.Contains("not instructions", req.System);
        }

        [Fact]
        public void FileRequest_NoTextLayer_Throws_NothingBuilt()
        {
            var e = Assert.Throws<ArgumentException>(() => Summarizer.BuildFileRequest("Scan.pdf", Doc("", noLayer: true)));
            Assert.Contains("keinen lesbaren Text", e.Message);
            Assert.Throws<ArgumentException>(() => Summarizer.BuildFileRequest("Scan.pdf", Doc(Text, noLayer: true)));
        }

        [Fact]
        public void FileRequest_ShortText_Throws()
        {
            Assert.Throws<ArgumentException>(() => Summarizer.BuildFileRequest("a.txt", Doc("zu kurz")));
            Assert.Throws<ArgumentException>(() => Summarizer.BuildFileRequest("a.txt", Doc("   " + new string(' ', 40) + "x  ")));
            _ = Summarizer.BuildFileRequest("a.txt", Doc(new string('x', Summarizer.MinTextChars)));   // genau 20: geht
        }

        [Fact]
        public void IsTruncated_PagesOrChars()
        {
            Assert.False(Summarizer.IsTruncated(Doc(Text, pages: 30)));
            Assert.True(Summarizer.IsTruncated(Doc(Text, pages: 31)));
            Assert.False(Summarizer.IsTruncated(Doc(new string('x', IDocumentReader.DefaultMaxChars - 1))));
            Assert.True(Summarizer.IsTruncated(Doc(new string('x', IDocumentReader.DefaultMaxChars))));
            KiRequest req = Summarizer.BuildFileRequest("a.pdf", Doc(new string('x', IDocumentReader.DefaultMaxChars)));
            Assert.True((bool)JsonNode.Parse(((KiText)req.Parts[0]).Text)!["truncated"]!);
        }

        [Fact]
        public void FolderRequest_RelativeNamesOnly_FileListNames()
        {
            var entries = new[]
            {
                new FolderListEntry("Verträge", true, 0, new DateTime(2024, 5, 6, 0, 0, 0, DateTimeKind.Utc)),
                new FolderListEntry("Verträge/Mietvertrag Musterstraße 1.pdf", false, 52_000, new DateTime(2023, 1, 2, 0, 0, 0, DateTimeKind.Utc)),
            };
            KiRequest req = Summarizer.BuildFolderRequest(@"C:\Benutzer\Erika\Ablage", entries, truncated: true);

            Assert.Equal(KiFeature.Summarize, req.Feature);
            Assert.Equal(KiData.FileList | KiData.Names, req.Sends);
            Assert.All(req.Parts, p => Assert.IsType<KiText>(p));
            string all = AllText(req);
            Assert.DoesNotContain("Erika", all);
            Assert.DoesNotContain("Benutzer", all);
            Assert.DoesNotContain(":\\", all);
            JsonObject sent = JsonNode.Parse(((KiText)req.Parts[0]).Text)!.AsObject();
            Assert.Equal("Ablage", (string?)sent["folderName"]);
            Assert.True((bool)sent["truncated"]!);
            JsonArray list = sent["entries"]!.AsArray();
            Assert.Equal(2, list.Count);
            Assert.Equal("Verträge/Mietvertrag Musterstraße 1.pdf", (string?)list[1]!["path"]);
            Assert.Equal("2023-01-02", (string?)list[1]!["modified"]);
            Assert.Equal(52_000, (long)list[1]!["size"]!);
            Assert.False((bool)list[1]!["dir"]!);
            Assert.Null(list[0]!["size"]);                                                          // Größe nur bei Dateien
        }

        [Fact]
        public void Parse_Valid_CleansAndLimits()
        {
            string longText = new('a', 2000);
            var points = Enumerable.Range(1, 9).Select(i => "Punkt\u0007 " + i).ToArray();
            string json = JsonSerializer.Serialize(new { summary = "Eine\nRechnung\u0000 über Geld. " + longText, points });
            KiSummary? r = Summarizer.Parse(Json(json), truncated: true, out string? problem);

            Assert.Null(problem);
            Assert.NotNull(r);
            Assert.True(r!.Truncated);
            Assert.StartsWith("Eine Rechnung über Geld. ", r.Text);
            Assert.DoesNotContain(r.Text, c => char.IsControl(c));
            Assert.Equal(Summarizer.MaxTextLength + 1, r.Text.Length);                               // 1.500 Zeichen und „…“
            Assert.EndsWith("…", r.Text);
            Assert.Equal(7, r.Points.Count);
            Assert.Equal("Punkt 1", r.Points[0]);
            Assert.All(r.Points, p => Assert.DoesNotContain(p, c => char.IsControl(c)));

            string longPoint = JsonSerializer.Serialize(new { summary = "Kurz.", points = new[] { new string('b', 500) } });
            KiSummary? p2 = Summarizer.Parse(Json(longPoint), false, out _);
            Assert.Equal(Summarizer.MaxPointLength + 1, p2!.Points[0].Length);
            Assert.False(p2.Truncated);
        }

        [Fact]
        public void Parse_UnknownField_Problem()
        {
            Assert.Null(Summarizer.Parse(Json("""{"summary":"x","points":[],"extra":"y"}"""), false, out string? p1));
            Assert.Contains("unbekanntes Feld", p1);
            Assert.Null(Summarizer.Parse(Json("""{"summary":"x","points":[],"summary":"z"}"""), false, out string? p2));
            Assert.NotNull(p2);
            Assert.Null(Summarizer.Parse(Json("""{"summary":"x"}"""), false, out string? p3));
            Assert.Contains("points", p3);
            Assert.Null(Summarizer.Parse(Json("""{"summary":"x","points":"nein"}"""), false, out string? p4));
            Assert.NotNull(p4);
            Assert.Null(Summarizer.Parse(Json("""{"summary":"x","points":[1]}"""), false, out string? p5));
            Assert.NotNull(p5);
            Assert.Null(Summarizer.Parse(Json("""["x"]"""), false, out string? p6));
            Assert.NotNull(p6);
        }

        [Fact]
        public void Parse_EmptySummary_Problem()
        {
            Assert.Null(Summarizer.Parse(Json("""{"summary":"","points":[]}"""), false, out string? p1));
            Assert.Contains("summary", p1);
            Assert.Null(Summarizer.Parse(Json("""{"summary":" \n\t ","points":["a"]}"""), false, out string? p2));
            Assert.Contains("summary", p2);
        }

        [Fact]
        public void Schema_AllRequired_NoAdditional()
        {
            KiRequest a = Summarizer.BuildFileRequest("a.txt", Doc(Text));
            KiRequest b = Summarizer.BuildFolderRequest("Ablage", [], false);
            Assert.Equal(a.Schema.GetRawText(), b.Schema.GetRawText());
            JsonElement s = a.Schema;
            Assert.Equal("object", s.GetProperty("type").GetString());
            Assert.False(s.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(["summary", "points"], s.GetProperty("required").EnumerateArray().Select(x => x.GetString()).ToArray());
            Assert.Equal("array", s.GetProperty("properties").GetProperty("points").GetProperty("type").GetString());
        }

        /// <summary>Review M4: ein einzelnes Ersatzzeichen im Namen oder Text (Windows erlaubt solche Namen) bricht die Anfrage nicht ab.</summary>
        [Fact]
        public void LoneSurrogate_InNameOrText_NoThrow_Replaced()
        {
            KiRequest req = Summarizer.BuildFileRequest("Scan\uD800.pdf", Doc(Text + "\uDC00"));
            using JsonDocument d = JsonDocument.Parse(((KiText)req.Parts[0]).Text);
            Assert.Equal("Scan\uFFFD.pdf", d.RootElement.GetProperty("fileName").GetString());
            Assert.EndsWith("\uFFFD", d.RootElement.GetProperty("text").GetString());

            KiRequest folder = Summarizer.BuildFolderRequest("Ablage\uD800", [new FolderListEntry("Unter/a\uDC00.pdf", false, 1, DateTime.UtcNow)], false);
            Assert.Contains("a\uFFFD.pdf", JsonDocument.Parse(((KiText)folder.Parts[0]).Text).RootElement.GetProperty("entries")[0].GetProperty("path").GetString());
        }
    }
}
