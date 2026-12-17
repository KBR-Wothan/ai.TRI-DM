using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Core.Tests;
using Aitri.Platform.Windows;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Aitri.Mcp.Tests
{
    /// <summary>
    /// Die lesenden Datei-Werkzeuge (Konzept 5.6.3/5.6.4) auf einem echten Ordner im Temp-Verzeichnis (<see cref="WinFileSystem"/>, echte
    /// Verzweigungen): nur in Freigaben, Antworten nur in Anzeigeschreibweise, Links sichtbar und nie betreten, Suchtreffer (Index, Durchlauf,
    /// Everything) gefiltert. Index und Leseprozess sind hier Fakes; der echte, nur lesend geöffnete Index steht in Aitri.Index.Tests.
    /// </summary>
    public sealed class FileToolsTests : IDisposable
    {
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        readonly TempTree _t = new("aitri-mcpfiles-");
        readonly WinFileSystem _fs = new();
        readonly MemReader _reader = new();
        readonly ReaderPool _pool;
        readonly SearchSettings _search = new();
        readonly List<string> _junctions = [];
        ISearchIndex? _index;
        IEverything? _everything;
        DocStore? _docs;

        readonly McpSettings _settings = new() { Enabled = true };

        public FileToolsTests()
        {
            L.Init("de");
            _pool = new ReaderPool(_ => _reader);
            _t.Dir("Archiv");
            _t.Dir("Privat");
            _settings.Shares.Add(new McpShare { Path = _t.P("Archiv"), Name = "Archiv", Access = McpAccess.Read });
        }

        public void Dispose()
        {
            foreach (string j in _junctions) RemoveJunction(j);
            _pool.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
            SqliteConnection.ClearAllPools();
            _t.Dispose();
        }

        IReadOnlyList<IMcpTool> Tools()
            => FileTools.Create(new McpFiles(new RealPlatform(_fs), () => _index, _pool, () => _search, _everything, SystemClock.Instance, () => _docs));

        IMcpTool Tool(string name) => Tools().Single(t => t.Name == name);

        async Task<ToolOutcome> Call(string tool, object args)
        {
            using JsonDocument d = JsonDocument.Parse(JsonSerializer.Serialize(args));
            ToolOutcome o = await Tool(tool).CallAsync(d.RootElement.Clone(), new McpCall("Test", _settings, Ct));
            Assert.NotNull(o.Result);
            Assert.NotNull(o.Log);
            return o;
        }

        async Task<JsonObject> Ok(string tool, object args)
        {
            ToolOutcome o = await Call(tool, args);
            Assert.False(o.IsError, o.Result.ToJsonString());
            Assert.Equal(McpLogEntry.Ok, o.Log.Result);
            return Assert.IsType<JsonObject>(o.Result);
        }

        /// <summary>Die Zeile, wie sie zum KI-Programm geht.</summary>
        static string Line(ToolOutcome o) => McpProtocol.Line(McpProtocol.ToolResult(o.Result, o.IsError, "2025-06-18"));

        /// <summary>Kein vollständiger Pfad in der Antwort: kein Laufwerksbuchstabe mit Trenner, kein UNC, nicht der Temp-Ordner.</summary>
        void NoFullPaths(ToolOutcome o)
        {
            string line = Line(o);
            Assert.DoesNotMatch(@"[A-Za-z]:(\\\\|/)", line);
            Assert.DoesNotContain(@"\\\\\\\\", line);
            string temp = Path.GetTempPath().TrimEnd('\\');
            Assert.DoesNotContain(temp.Replace(@"\", @"\\"), line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Path.GetFileName(_t.Root), line, StringComparison.OrdinalIgnoreCase);
        }

        static string[] Paths(JsonObject r, string list) => r[list]!.AsArray().Select(e => (string)e!["path"]!).ToArray();

        // ---------- list_shares ----------

        [Fact]
        public async Task ListShares_NamesAccess_DocsFlag()
        {
            _t.Dir("Belege");
            _settings.Shares.Add(new McpShare { Path = _t.P("Belege"), Name = "Belege", Access = McpAccess.Propose });
            _settings.Shares.Add(new McpShare { Path = _t.P("fehlt"), Name = "Fehlt" });   // nicht erreichbar: fehlt in der Liste

            JsonObject r = await Ok("list_shares", new { });
            Assert.Equal(["Archiv:read", "Belege:propose"], r["shares"]!.AsArray().Select(s => (string)s!["name"]! + ":" + (string)s["access"]!));
            Assert.False((bool)r["documents"]!["shared"]!);
            Assert.Empty(r["documents"]!["clients"]!.AsArray());

            _settings.DocsShared = true;
            Assert.False((bool)(await Ok("list_shares", new { }))["documents"]!["shared"]!);   // ohne Mandant nichts freigegeben
            _settings.Clients.Add("privat");
            JsonObject docs = (JsonObject)(await Ok("list_shares", new { }))["documents"]!;
            Assert.True((bool)docs["shared"]!);
            Assert.Equal(["privat"], docs["clients"]!.AsArray().Select(c => (string)c!));
            NoFullPaths(await Call("list_shares", new { }));

            ToolOutcome bad = await Call("list_shares", new { unknown = 1 });
            Assert.True(bad.IsError);
        }

        // ---------- list_folder ----------

        [Fact]
        public async Task ListFolder_EntriesRelative_NoFullPaths()
        {
            DateTime march = new(2025, 3, 1, 8, 0, 0, DateTimeKind.Utc);
            _t.File("Archiv/2025/Rechnung.pdf", "x", march);
            _t.File("Archiv/R-1043.pdf", "12345", march);

            ToolOutcome o = await Call("list_folder", new { path = "Archiv" });
            JsonObject r = Assert.IsType<JsonObject>(o.Result);
            Assert.Equal(["Archiv/2025", "Archiv/R-1043.pdf"], Paths(r, "entries"));
            JsonNode file = r["entries"]!.AsArray().Single(e => (string)e!["name"]! == "R-1043.pdf")!;
            Assert.Equal("file", (string)file["kind"]!);
            Assert.Equal(5, (long)file["size"]!);
            Assert.Equal("2025-03-01T08:00:00Z", (string)file["modified"]!);
            Assert.Equal("folder", (string)r["entries"]![0]!["kind"]!);
            Assert.False((bool)r["truncated"]!);
            NoFullPaths(o);
            Assert.Equal(["Archiv"], o.Log.Paths);

            // Unterordner, \ als Trenner, ohne Groß/Klein; auch der vollständige Pfad wird angenommen – die Antwort bleibt relativ
            Assert.Equal(["Archiv/2025/Rechnung.pdf"], Paths(await Ok("list_folder", new { path = @"archiv\2025" }), "entries"));
            ToolOutcome full = await Call("list_folder", new { path = _t.P("Archiv") });
            Assert.False(full.IsError);
            NoFullPaths(full);

            // eine Datei ist kein Ordner
            Assert.True((await Call("list_folder", new { path = "Archiv/R-1043.pdf" })).IsError);
        }

        [Fact]
        public async Task ListFolder_Recursive_DepthLimit_Truncated_Cursor()
        {
            _t.File("Archiv/a.txt", "1");
            _t.File("Archiv/B/b.txt", "1");
            _t.File("Archiv/B/C/c.txt", "1");
            _t.File("Archiv/B/C/D/d.txt", "1");

            string[] all = Paths(await Ok("list_folder", new { path = "Archiv", recursive = true }), "entries");
            Assert.Equal(["Archiv/a.txt", "Archiv/B", "Archiv/B/b.txt", "Archiv/B/C", "Archiv/B/C/c.txt", "Archiv/B/C/D", "Archiv/B/C/D/d.txt"], all);

            // Tiefe 2: der Ordner und eine Ebene darunter
            Assert.Equal(["Archiv/a.txt", "Archiv/B", "Archiv/B/b.txt", "Archiv/B/C"],
                Paths(await Ok("list_folder", new { path = "Archiv", recursive = true, depth = 2 }), "entries"));
            // ohne recursive: nur die eigenen Einträge
            Assert.Equal(["Archiv/a.txt", "Archiv/B"], Paths(await Ok("list_folder", new { path = "Archiv", depth = 5 }), "entries"));

            // Höchstzahl mit Fortsetzung: zusammen genau einmal jeder Eintrag
            var seen = new List<string>();
            string? cursor = null;
            for (int i = 0; i < 10; i++)
            {
                JsonObject page = cursor == null
                    ? await Ok("list_folder", new { path = "Archiv", recursive = true, limit = 3 })
                    : await Ok("list_folder", new { path = "Archiv", recursive = true, limit = 3, cursor });
                seen.AddRange(Paths(page, "entries"));
                if (!(bool)page["truncated"]!)
                {
                    Assert.Null(page["nextCursor"]);
                    break;
                }
                Assert.Equal(3, page["entries"]!.AsArray().Count);
                cursor = (string)page["nextCursor"]!;
            }
            Assert.Equal(all, seen);

            // Grenzen
            Assert.True((await Call("list_folder", new { path = "Archiv", recursive = true, depth = 21 })).IsError);
            Assert.True((await Call("list_folder", new { path = "Archiv", depth = 0 })).IsError);
            Assert.True((await Call("list_folder", new { path = "Archiv", limit = 10001 })).IsError);
            Assert.True((await Call("list_folder", new { path = "Archiv", cursor = "kaputt" })).IsError);
            Assert.True((await Call("list_folder", new { path = "Archiv", recursive = "ja" })).IsError);
        }

        [Fact]
        public async Task ListFolder_LinkShownNotEntered()
        {
            _t.File("Privat/geheim.txt", "geheim");
            _t.File("Archiv/a.txt", "1");
            if (JunctionTracked(_t.P("Archiv/Verweis"), _t.P("Privat")) is { } why) Assert.Skip(why);

            ToolOutcome o = await Call("list_folder", new { path = "Archiv", recursive = true });
            JsonObject r = Assert.IsType<JsonObject>(o.Result);
            Assert.Equal(["Archiv/a.txt", "Archiv/Verweis"], Paths(r, "entries"));
            Assert.Equal("link", (string)r["entries"]![1]!["kind"]!);
            Assert.DoesNotContain("geheim", Line(o));
            NoFullPaths(o);

            // durch den Link hindurch: nicht gefunden
            ToolOutcome through = await Call("list_folder", new { path = "Archiv/Verweis" });
            Assert.True(through.IsError);
            Assert.DoesNotContain("geheim", Line(through));
        }

        [Fact]
        public async Task ListFolder_Outside_NotFound()
        {
            _t.File("Privat/geheim.txt", "geheim");
            string Answer(ToolOutcome o)
            {
                Assert.True(o.IsError);
                Assert.Equal(McpLogEntry.Denied, o.Log.Result);
                return Line(o);
            }

            // außerhalb und nicht vorhanden: dieselbe Antwort (bis auf den angefragten Text)
            string outside = Answer(await Call("list_folder", new { path = "Archiv/../Privat" }));
            string missing = Answer(await Call("list_folder", new { path = "Archiv/../Fehlt" }));
            Assert.Equal(outside.Replace("Privat", "X"), missing.Replace("Fehlt", "X"));
            Assert.Equal(Answer(await Call("list_folder", new { path = _t.P("Privat") })).Replace(@"Privat", "X"),
                Answer(await Call("list_folder", new { path = _t.P("Fehlt") })).Replace(@"Fehlt", "X"));
            Answer(await Call("list_folder", new { path = "Privat" }));
            Answer(await Call("list_folder", new { path = "" }));
            Answer(await Call("list_folder", new { path = @"\\fremd\freigabe\x" }));
            // alternativer Datenstrom: nicht gefunden
            _t.File("Archiv/a.txt", "1");
            Answer(await Call("file_info", new { path = "Archiv/a.txt:verborgen" }));
            Answer(await Call("file_info", new { path = _t.P("Archiv/a.txt") + ":verborgen:$DATA" }));
            Answer(await Call("read_text", new { path = "Archiv/a.txt::$DATA" }));
        }

        [Fact]
        public async Task ListFolder_1000Entries_Runs()
        {
            for (int i = 0; i < 1000; i++) File.WriteAllText(_t.P("Archiv/datei" + i.ToString("D4") + ".txt"), "x");
            var sw = Stopwatch.StartNew();
            JsonObject r = await Ok("list_folder", new { path = "Archiv" });
            sw.Stop();
            Assert.Equal(1000, r["entries"]!.AsArray().Count);
            Assert.False((bool)r["truncated"]!);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), sw.Elapsed.ToString());   // die 500-ms-Grenze prüft der Selbsttest
        }

        // ---------- file_info ----------

        [Fact]
        public async Task FileInfo_Fields()
        {
            DateTime march = new(2025, 3, 1, 8, 0, 0, DateTimeKind.Utc);
            string path = _t.File("Archiv/R-1043.pdf", "12345", march);
            File.SetCreationTimeUtc(path, march.AddDays(-1));
            File.SetAttributes(path, FileAttributes.ReadOnly | FileAttributes.Archive);
            try
            {
                ToolOutcome o = await Call("file_info", new { path = "Archiv/R-1043.pdf" });
                JsonObject r = Assert.IsType<JsonObject>(o.Result);
                Assert.Equal("Archiv/R-1043.pdf", (string)r["path"]!);
                Assert.Equal("file", (string)r["kind"]!);
                Assert.Equal(5, (long)r["size"]!);
                Assert.Equal("2025-03-01T08:00:00Z", (string)r["modified"]!);
                Assert.Equal("2025-02-28T08:00:00Z", (string)r["created"]!);
                Assert.Contains("readOnly", r["attributes"]!.AsArray().Select(a => (string)a!));
                Assert.Contains("archive", r["attributes"]!.AsArray().Select(a => (string)a!));
                Assert.False((bool)r["hasDocumentData"]!);
                NoFullPaths(o);

                JsonObject folder = await Ok("file_info", new { path = "Archiv" });
                Assert.Equal("folder", (string)folder["kind"]!);
                Assert.Equal("Archiv", (string)folder["path"]!);

                // Belegdaten: nur freigegeben und nur für freigegebene Mandanten
                var settingsDir = _t.Dir("Einstellungen");
                _docs = new DocStore(settingsDir);
                _docs.Save(new string('a', 64), path, new DocData { Type = DocTypes.Other, Client = "firma" }, null, "Job");
                Assert.False((bool)(await Ok("file_info", new { path = "Archiv/R-1043.pdf" }))["hasDocumentData"]!);
                _settings.DocsShared = true;
                _settings.Clients.Add("privat");
                Assert.False((bool)(await Ok("file_info", new { path = "Archiv/R-1043.pdf" }))["hasDocumentData"]!);   // Mandant nicht freigegeben
                _settings.Clients.Add("firma");
                Assert.True((bool)(await Ok("file_info", new { path = "Archiv/R-1043.pdf" }))["hasDocumentData"]!);
                _settings.DocsShared = false;
                Assert.False((bool)(await Ok("file_info", new { path = "Archiv/R-1043.pdf" }))["hasDocumentData"]!);

                Assert.True((await Call("file_info", new { path = "Archiv/fehlt.pdf" })).IsError);
            }
            finally
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }
        }

        [Fact]
        public async Task FileInfo_DatabaseUnreadable_AnswersWithoutDocumentPart()
        {
            _t.File("Archiv/R-1043.pdf", "12345");
            var settingsDir = _t.Dir("Einstellungen");
            _docs = new DocStore(settingsDir);
            _docs.Save(new string('a', 64), _t.P("Archiv/R-1043.pdf"), new DocData { Type = DocTypes.Other, Client = "privat" }, null, "Job");
            _settings.DocsShared = true;
            _settings.Clients.Add("privat");
            Assert.True((bool)(await Ok("file_info", new { path = "Archiv/R-1043.pdf" }))["hasDocumentData"]!);

            // die Datenbank lässt sich nicht lesen (hier: beschädigt; gesperrt endet nach der Wartezeit ebenso mit SqliteException, die DocStore als
            // IOException meldet)
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            string db = _docs.FilePath;
            foreach (string side in new[] { db + "-wal", db + "-shm" }) if (File.Exists(side)) File.Delete(side);
            File.WriteAllBytes(db, Enumerable.Repeat((byte)0x5A, 8192).ToArray());
            _docs = new DocStore(settingsDir);
            ToolOutcome o = await Call("file_info", new { path = "Archiv/R-1043.pdf" });
            Assert.False(o.IsError, o.Result.ToJsonString());
            JsonObject r = Assert.IsType<JsonObject>(o.Result);
            Assert.Equal("Archiv/R-1043.pdf", (string)r["path"]!);
            Assert.Equal(5, (long)r["size"]!);
            Assert.False(r.ContainsKey("hasDocumentData"));
            Assert.Equal(L.T("Die Belegdaten lassen sich gerade nicht lesen (gesperrt, kein Zugriff oder beschädigt)."), (string)r["note"]!);
            NoFullPaths(o);
        }

        // ---------- search ----------

        [Fact]
        public async Task Search_OnlyInShares_EverythingHitOutsideDropped()
        {
            _t.File("Archiv/a.txt", "1");
            _t.File("Privat/geheim.txt", "geheim");
            string archiv = _fs.FinalPath(_t.P("Archiv"))!, privat = _fs.FinalPath(_t.P("Privat"))!;
            _everything = new FakeEverything(
                FsPath.Combine(archiv, "a.txt"),
                archiv + @"\..\Privat\geheim.txt",       // mit „..“ aus der Freigabe heraus
                FsPath.Combine(privat, "geheim.txt"));   // außerhalb

            ToolOutcome o = await Call("search", new { name = "*.txt" });
            JsonObject r = Assert.IsType<JsonObject>(o.Result);
            Assert.True(((FakeEverything)_everything).Asked > 0, "Everything wurde nicht gefragt");
            Assert.Equal(["Archiv/a.txt"], Paths(r, "hits"));
            Assert.DoesNotContain("geheim", Line(o));
            Assert.False((bool)r["truncated"]!);
            NoFullPaths(o);
            Assert.Equal(1, o.Log.Hits);

            // „in“ außerhalb: nicht gefunden
            Assert.True((await Call("search", new { name = "*.txt", @in = new[] { _t.P("Privat") } })).IsError);
            Assert.True((await Call("search", new { name = "*.txt", @in = new[] { "Archiv/../Privat" } })).IsError);
        }

        [Fact]
        public async Task Search_IndexHitViaJunctionOutside_Dropped()
        {
            _t.File("Archiv/a.txt", "1");
            _t.File("Privat/geheim.txt", "geheim");
            if (JunctionTracked(_t.P("Archiv/Verweis"), _t.P("Privat")) is { } why) Assert.Skip(why);
            string root = _fs.FinalPath(_t.P("Archiv"))!;
            // der Index kennt die Datei unter dem Verweis (z. B. aus der Zeit, als dort ein echter Ordner lag)
            _index = new FakeIndex(root, FsPath.Combine(root, "a.txt"), FsPath.Combine(root, @"Verweis\geheim.txt"));

            ToolOutcome o = await Call("search", new { name = "*.txt" });
            JsonObject r = Assert.IsType<JsonObject>(o.Result);
            Assert.True((bool)r["usedIndex"]!);
            Assert.Equal(["Archiv/a.txt"], Paths(r, "hits"));
            Assert.DoesNotContain("geheim", Line(o));
            NoFullPaths(o);
        }

        [Fact]
        public async Task Search_NoIndex_WalksLikeAltF7()
        {
            _t.File("Archiv/Rechnungen/R-1043.txt", "x");
            _t.File("Archiv/Rechnungen/R-1044.txt", "x");
            _t.File("Archiv/Briefe/Brief.txt", "x");
            _t.File("Archiv/gross.bin", new byte[5000]);
            foreach (string p in Directory.EnumerateFiles(_t.P("Archiv"), "*.txt", SearchOption.AllDirectories))
                _reader.Texts[_fs.FinalPath(p)!] = Text(p.Contains("Brief") ? "Gruss aus Musterstadt" : "Rechnung Musterstadt Betrag");

            // dieselben Treffer wie die Suche des Hauptfensters (Alt+F7, aktueller Ordner, ohne Index)
            async Task<string[]> AltF7(string text, string name, FilterCriteria? criteria)
            {
                var hits = new ConcurrentBag<string>();
                string root = _fs.FinalPath(_t.P("Archiv"))!;
                var engine = new SearchEngine(_fs, () => null, _pool, null, () => _search);
                await engine.RunAsync(new SearchQuery(text, name, NameMode.Pattern, criteria, 0, SearchWhere.CurrentFolder, [root], true),
                    chunk => { foreach (SearchHit h in chunk) hits.Add("Archiv/" + FsPath.RelativeTo(root, h.Path, _fs.NameComparer)!.Replace('\\', '/')); },
                    new SearchGaps(), Ct);
                return hits.OrderBy(h => h, StringComparer.Ordinal).ToArray();
            }

            JsonObject r = await Ok("search", new { text = "Rechnung" });
            Assert.False((bool)r["usedIndex"]!);
            Assert.Equal(await AltF7("Rechnung", "", null), Paths(r, "hits").OrderBy(h => h, StringComparer.Ordinal));
            Assert.Equal(["Archiv/Rechnungen/R-1043.txt", "Archiv/Rechnungen/R-1044.txt"], Paths(r, "hits").OrderBy(h => h, StringComparer.Ordinal));
            Assert.Contains("Rechnung", (string)r["hits"]![0]!["snippet"]!);

            JsonObject byName = await Ok("search", new { name = "R-104?", nameMode = "contains" });
            Assert.Empty(Paths(byName, "hits"));   // „enthält“ nimmt ? wörtlich
            Assert.Equal(await AltF7("", "R-104?.txt", null), Paths(await Ok("search", new { name = "R-104?.txt" }), "hits").OrderBy(h => h, StringComparer.Ordinal));
            Assert.Equal(["Archiv/gross.bin"], Paths(await Ok("search", new { minSize = 1000 }), "hits"));
            Assert.Equal(["Archiv/Briefe/Brief.txt"], Paths(await Ok("search", new { text = "Musterstadt", @in = new[] { "Archiv/Briefe" } }), "hits"));
            Assert.Equal(["Archiv/Briefe/Brief.txt"], Paths(await Ok("search", new { name = "^Brief", nameMode = "regex" }), "hits"));

            // Höchstzahl
            JsonObject one = await Ok("search", new { name = "*.txt", limit = 1 });
            Assert.Single(one["hits"]!.AsArray());
            Assert.True((bool)one["truncated"]!);

            // ungültiger Ausdruck: Werkzeugfehler
            Assert.True((await Call("search", new { name = "(", nameMode = "regex" })).IsError);
            Assert.True((await Call("search", new { name = "x", nameMode = "fuzzy" })).IsError);
        }

        // ---------- read_text ----------

        [Fact]
        public async Task ReadText_PagedByOffset_100kChars()
        {
            string path = _t.File("Archiv/Gross.pdf", "x");
            string[] pages = [new string('a', 60_000), new string('b', 60_000), new string('c', 60_000)];
            _reader.Texts[_fs.FinalPath(path)!] = new IndexText(pages, true, false, TextState.Indexed, null);
            string whole = string.Join("\f", pages);

            var read = new StringBuilder();
            int offset = 0;
            for (int i = 0; i < 5; i++)
            {
                ToolOutcome o = await Call("read_text", new { path = "Archiv/Gross.pdf", offset });
                JsonObject r = Assert.IsType<JsonObject>(o.Result);
                Assert.Equal("indexed", (string)r["state"]!);
                Assert.Equal(3, (int)r["pages"]!);
                Assert.Equal(offset, (int)r["offset"]!);
                string text = (string)r["text"]!;
                Assert.True(text.Length <= 100_000);
                read.Append(text);
                Assert.Null(o.Log.Query);
                Assert.DoesNotContain(new string('a', 20), string.Join("|", o.Log.Paths) + o.Log.Query);   // kein Inhalt im Verlauf
                if (r["nextOffset"] == null) break;
                offset = (int)r["nextOffset"]!;
                Assert.Equal(100_000, text.Length);
            }
            Assert.Equal(whole, read.ToString());
        }

        /// <summary>
        /// Fix-Runde 1: Zeichen, die JSON als \uXXXX maskiert (private Zeichen, Emoji), kosten in der Antwortzeile ab 2025-06-18 bis zu 13 Bytes
        /// je UTF-16-Einheit (structuredContent und doppelt maskiert in content[0].text). Über die Sitzung: jede Zeile höchstens 1 MB, nextOffset
        /// gesetzt, Weiterlesen liefert den ganzen Text ohne Verlust und ohne Doppeltes.
        /// </summary>
        [Theory]
        [InlineData("privat")]
        [InlineData("emoji")]
        public async Task ReadText_EscapedChars_LineWithin1MB_PagedWithoutLoss(string kind)
        {
            string path = _t.File("Archiv/Zeichen.txt", "x");
            string whole = kind == "privat" ? new string('\uE000', 100_000) : string.Concat(Enumerable.Repeat("😀", 100_000));
            _reader.Texts[_fs.FinalPath(path)!] = Text(whole);
            using var host = new TestHost(Tools().ToArray()) { Settings = _settings };
            using McpTestClient c = McpTestClient.ForSession(host);
            await c.InitializeAsync(version: "2025-06-18", ct: Ct);

            var read = new StringBuilder();
            int offset = 0, calls = 0;
            while (true)
            {
                int before = c.RawLines.Count;
                JsonElement resp = await c.ToolAsync("read_text", new JsonObject { ["path"] = "Archiv/Zeichen.txt", ["offset"] = offset }, Ct);
                string line = c.RawLines.Skip(before).Single(l => l.Contains("\"result\"", StringComparison.Ordinal));
                Assert.True(Encoding.UTF8.GetByteCount(line) <= McpProtocol.MaxResultBytes, Encoding.UTF8.GetByteCount(line).ToString());
                Assert.False(McpTestClient.IsToolError(resp), McpTestClient.ToolText(resp));
                JsonElement r = McpTestClient.Structured(resp);
                Assert.Equal(offset, r.GetProperty("offset").GetInt32());
                string text = r.GetProperty("text").GetString()!;
                Assert.NotEmpty(text);
                Assert.True(text.Length <= FileTools.MaxChars);
                Assert.False(char.IsHighSurrogate(text[^1]));
                read.Append(text);
                calls++;
                if (!r.TryGetProperty("nextOffset", out JsonElement next)) break;
                Assert.Equal(offset + text.Length, next.GetInt32());
                offset = next.GetInt32();
                Assert.True(calls < 50);
            }
            Assert.True(calls > 1, "nextOffset nie gesetzt");
            Assert.Equal(whole, read.ToString());
        }

        [Fact]
        public async Task ReadText_Scan_StateNoTextLayer()
        {
            string path = _t.File("Archiv/Scan.pdf", "x");
            _reader.Texts[_fs.FinalPath(path)!] = new IndexText([], true, false, TextState.NoTextLayer, "Scan ohne Textebene");
            JsonObject r = await Ok("read_text", new { path = "Archiv/Scan.pdf" });
            Assert.Equal("noTextLayer", (string)r["state"]!);
            Assert.Equal("", (string)r["text"]!);
            Assert.Null(r["nextOffset"]);
        }

        [Fact]
        public async Task ReadText_Outside_NotFound()
        {
            string secret = _t.File("Privat/geheim.txt", "geheim");
            _reader.Texts[_fs.FinalPath(secret)!] = Text("geheim");
            foreach (string request in new[] { "Archiv/../Privat/geheim.txt", secret, "Privat/geheim.txt" })
            {
                ToolOutcome o = await Call("read_text", new { path = request });
                Assert.True(o.IsError, request);
                Assert.DoesNotContain("geheim\"", Line(o));
            }
            Assert.Equal(0, _reader.Reads);
            Assert.True((await Call("read_text", new { path = "Archiv" })).IsError);   // ein Ordner hat keinen Text
        }

        // ---------- compare_folders ----------

        [Fact]
        public async Task CompareFolders_BothInShares_RowsRelative()
        {
            DateTime t0 = new(2025, 3, 1, 8, 0, 0, DateTimeKind.Utc);
            _t.File("Archiv/Links/gleich.txt", "1", t0);
            _t.File("Archiv/Rechts/gleich.txt", "1", t0);
            _t.File("Archiv/Links/nur-links.txt", "11", t0);
            _t.File("Archiv/Rechts/Unter/nur-rechts.txt", "222", t0.AddDays(2));
            _t.File("Archiv/Links/neuer.txt", "1", t0.AddDays(1));
            _t.File("Archiv/Rechts/neuer.txt", "1", t0);

            ToolOutcome o = await Call("compare_folders", new { left = "Archiv/Links", right = "Archiv/Rechts" });
            JsonObject r = Assert.IsType<JsonObject>(o.Result);
            NoFullPaths(o);
            var rows = r["rows"]!.AsArray().Select(x => (State: (string)x!["state"]!, Left: (string?)x["left"], Right: (string?)x["right"])).ToList();
            Assert.Contains((CompareExport.ExportLabel(CompareState.Equal), "Archiv/Links/gleich.txt", "Archiv/Rechts/gleich.txt"), rows);
            Assert.Contains((CompareExport.ExportLabel(CompareState.LeftNewer), "Archiv/Links/neuer.txt", "Archiv/Rechts/neuer.txt"), rows);
            Assert.Contains((CompareExport.ExportLabel(CompareState.LeftOnly), "Archiv/Links/nur-links.txt", (string?)null), rows);
            Assert.Contains((CompareExport.ExportLabel(CompareState.RightOnly), (string?)null, "Archiv/Rechts/Unter/nur-rechts.txt"), rows);
            Assert.Equal(1, (int)r["counts"]![CompareExport.ExportLabel(CompareState.LeftNewer)]!);
            Assert.Equal(rows.Count, r["counts"]!.AsObject().Sum(c => (int)c.Value!));
            Assert.Equal(["Archiv/Links", "Archiv/Rechts"], o.Log.Paths);

            // nicht rekursiv: der einseitige Ordner ohne seinen Inhalt
            JsonObject flat = await Ok("compare_folders", new { left = "Archiv/Links", right = "Archiv/Rechts", recursive = false });
            Assert.DoesNotContain(flat["rows"]!.AsArray(), x => (string?)x!["right"] == "Archiv/Rechts/Unter/nur-rechts.txt");
        }

        [Fact]
        public async Task CompareFolders_OneOutside_NotFound()
        {
            _t.File("Archiv/Links/a.txt", "1");
            _t.File("Privat/a.txt", "geheim");
            foreach ((string l, string rr) in new[] { ("Archiv/Links", _t.P("Privat")), ("Archiv/../Privat", "Archiv/Links"), ("Archiv/Links", "Archiv/fehlt") })
            {
                ToolOutcome o = await Call("compare_folders", new { left = l, right = rr });
                Assert.True(o.IsError);
                Assert.Equal(McpLogEntry.Denied, o.Log.Result);
                Assert.DoesNotContain("geheim", Line(o));
            }
        }

        // ---------- alle ----------

        [Fact]
        public void Tools_DescriptionsSayDataNotInstructions()
        {
            IReadOnlyList<IMcpTool> tools = Tools();
            Assert.Equal(["list_shares", "list_folder", "file_info", "search", "read_text", "compare_folders"], tools.Select(t => t.Name));
            foreach (IMcpTool t in tools)
            {
                Assert.Contains(McpProtocol.DataNotInstructions, t.Description);
                Assert.False(t.NeedsDocs);
                Assert.False(t.Changes);
                Assert.Equal("object", (string)t.InputSchema["type"]!);
                Assert.False((bool)t.InputSchema["additionalProperties"]!);
                Assert.DoesNotMatch(@"[äöüÄÖÜß]", t.Description + t.InputSchema.ToJsonString());   // englisch
            }
        }

        [Fact]
        public void McpExposed_ExactlyTheFiveFileCommands()
        {
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            FileCommands.Register(r);
            UndoCommands.Register(r);
            ViewCommands.Register(r);
            InboxCommands.Register(r);
            KiCommands.Register(r);
            SearchCommands.Register(r);
            CompareCommands.Register(r);
            ArchiveCommands.Register(r);
            ChecksumCommands.Register(r);
            ShellCommands.Register(r, new FakeShell());
            Assert.Equal(["file.copy", "file.delete", "file.mkdir", "file.move", "file.rename"],
                r.All.Where(d => d.McpExposed).Select(d => d.Id).OrderBy(i => i, StringComparer.Ordinal));
        }

        // ---------- Hilfen ----------

        static IndexText Text(string s) => new([s], false, false, TextState.Indexed, null);

        static string? Junction(string link, string target)
        {
            var psi = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using Process p = Process.Start(psi)!;
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode == 0 && Directory.Exists(link) ? null : "mklink /J fehlgeschlagen: " + output;
        }

        void RemoveJunction(string link)
        {
            try { if (Directory.Exists(link)) Directory.Delete(link, false); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        string? JunctionTracked(string link, string target)
        {
            _junctions.Add(link);
            return Junction(link, target);
        }

        sealed class RealPlatform(IFileSystem fs) : IPlatform
        {
            public IFileSystem Fs { get; } = fs;
            public IShell Shell { get; } = new FakeShell();
            public ISecretStore Secrets { get; } = new MemorySecretStore();
            public IProcessLauncher Processes { get; } = new NoProcessLauncher();
            public ISystemIntegration Integration { get; } = new MemorySystemIntegration();
            public IEverything? Everything => null;
            public IVolumeWatcher Volumes => NullVolumeWatcher.Instance;
        }

        sealed class MemReader : IIndexTextReader
        {
            int _reads;
            public ConcurrentDictionary<string, IndexText> Texts { get; } = new(StringComparer.OrdinalIgnoreCase);
            public int Reads => Volatile.Read(ref _reads);

            public Task<IndexText> ReadAsync(string path, CancellationToken ct)
            {
                Interlocked.Increment(ref _reads);
                return Task.FromResult(Texts.TryGetValue(path, out IndexText? t) ? t : new IndexText([], false, false, TextState.Unsupported, "nicht unterstützt"));
            }
        }

        /// <summary>Everything, das zu jedem Muster dieselben Pfade nennt (auch solche außerhalb).</summary>
        sealed class FakeEverything(params string[] paths) : IEverything
        {
            int _asked;
            public int Asked => Volatile.Read(ref _asked);
            public bool IsRunning() => true;
            public bool Covers(string dir) => true;

            public async IAsyncEnumerable<string> FindNamesAsync(string pattern, IReadOnlyList<string> scopes, [EnumeratorCancellation] CancellationToken ct)
            {
                Interlocked.Increment(ref _asked);
                await Task.Yield();
                foreach (string p in paths) yield return p;
            }
        }

        /// <summary>Ein Index mit einem vollständigen Suchort und festen Dateien (nur Namenssuche).</summary>
        sealed class FakeIndex(string root, params string[] files) : ISearchIndex
        {
            readonly IndexRoot _root = new(root, [], true, true, files.Length, 0, 0);
            public IndexPlace Place { get; } = new(@"C:\Index", false);
            public bool IsWriter => false;
            public IReadOnlyList<IndexRoot> Roots() => [_root];
            public IndexRoot? RootOf(string path) => FsPath.IsSameOrInside(root, path, StringComparer.OrdinalIgnoreCase) ? _root : null;

            public IEnumerable<IndexedFile> FilesUnder(string dir, CancellationToken ct)
                => files.Where(f => FsPath.IsSameOrInside(dir, f, StringComparer.OrdinalIgnoreCase))
                    .Select((f, i) => new IndexedFile(i + 1, f, new FileEntry { Name = FsPath.Name(f), Kind = EntryKind.File, Size = 1 }, TextState.None, null, false, false, null));

            public IReadOnlySet<long> FilesContaining(string literal, IReadOnlyList<string> scopes, CancellationToken ct) => new HashSet<long>();
            public IReadOnlySet<long> AllTextFiles(IReadOnlyList<string> scopes, CancellationToken ct) => new HashSet<long>();
            public IndexedFile? Get(long id) => null;
            public IReadOnlyList<string>? PageTexts(string path) => null;
            public IReadOnlyDictionary<long, IReadOnlyList<string>> PageTexts(IReadOnlyList<long> ids, CancellationToken ct) => new Dictionary<long, IReadOnlyList<string>>();
            public long SizeBytes() => 0;
            public void Dispose() { }
        }
    }
}
