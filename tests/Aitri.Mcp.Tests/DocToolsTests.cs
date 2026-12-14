using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Core.Tests;
using Aitri.Platform.Windows;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Aitri.Mcp.Tests
{
    /// <summary>
    /// Die lesenden Belegdaten-Werkzeuge (Konzept 5.6.3/5.6.4) auf einer echten Datenbank im Temp-Verzeichnis: nur freigegebene Mandanten
    /// (gefiltert vor dem Rechnen), Belegpfade nur in Freigaben, Datenbank nur lesend.
    /// </summary>
    public sealed class DocToolsTests : IDisposable
    {
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        readonly TempTree _t = new("aitri-mcpdocs-");
        readonly WinFileSystem _fs = new();
        readonly DocStore _store;
        readonly string _settingsDir;
        readonly FakeClock _clock = new(new DateTime(2026, 6, 15, 10, 0, 0, DateTimeKind.Utc));
        readonly McpSettings _settings = new() { Enabled = true, DocsShared = true, Clients = ["privat"] };

        public DocToolsTests()
        {
            L.Init("de");
            _settingsDir = _t.Dir("Einstellungen");
            _t.Dir("Archiv");
            _t.Dir("Privat");
            _store = new DocStore(_settingsDir, () => new DateTime(2026, 6, 1, 8, 0, 0, DateTimeKind.Utc));
            _settings.Shares.Add(new McpShare { Path = _t.P("Archiv"), Name = "Archiv", Access = McpAccess.Read });
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            _t.Dispose();
        }

        IReadOnlyList<IMcpTool> Tools()
            => DocTools.Create(() => DocStore.ReadOnly(_settingsDir), () => new OverviewStore(_settingsDir, null), s => new ShareGuard(_fs, s.Shares), _clock);

        async Task<ToolOutcome> Call(string tool, object args)
        {
            using JsonDocument d = JsonDocument.Parse(JsonSerializer.Serialize(args));
            ToolOutcome o = await Tools().Single(t => t.Name == tool).CallAsync(d.RootElement.Clone(), new McpCall("Test", _settings, Ct));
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

        async Task<string> Error(string tool, object args)
        {
            ToolOutcome o = await Call(tool, args);
            Assert.True(o.IsError, o.Result.ToJsonString());
            return (string)o.Result!;
        }

        static string Line(ToolOutcome o) => McpProtocol.Line(McpProtocol.ToolResult(o.Result, o.IsError, "2025-06-18"));

        static string Sha(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

        /// <summary>Ein gespeicherter Beleg; die Datei entsteht unter <paramref name="rel"/>.</summary>
        string Doc(string rel, string client, string type, string? sender, params (string Key, string Value)[] fields)
        {
            string path = _t.File(rel, "Beleg " + rel);
            string sha = Sha(rel);
            var data = new DocData
            {
                Type = type,
                Client = client,
                Fields = fields.Select(f => new DocField { Name = f.Key, Value = f.Value, Certainty = Certainty.High, Page = 1, Excerpt = "Seite 1: " + f.Value }).ToList(),
            };
            _store.Save(sha, path, data, sender, "Eingang");
            return sha;
        }

        static string[] Ids(JsonObject r) => r["documents"]!.AsArray().Select(d => (string)d!["id"]!).ToArray();

        // ---------- Sichtbarkeit ----------

        sealed class Host(IReadOnlyList<IMcpTool> tools) : IMcpHost, IDisposable
        {
            readonly TempTree _dir = new("aitri-mcpdocs-host-");
            public McpSettings Settings { get; set; } = new() { Enabled = true };
            public McpSettings LoadSettings() => Settings;
            public IReadOnlyList<IMcpTool> Tools(McpSettings s) => tools;
            public McpHistory History => _history ??= new McpHistory(_dir.Root, () => DateTime.UtcNow);
            McpHistory? _history;
            public void Dispose() => _dir.Dispose();
        }

        static string[] ToolNames(JsonElement list) => list.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToArray();

        [Fact]
        public async Task DocsOff_ToolsHidden_CallNotFound()
        {
            Doc("Archiv/R-1043.pdf", "privat", "rechnung", "Musterwerk", ("brutto", "10.00"));
            using var host = new Host(Tools()) { Settings = new McpSettings { Enabled = true, DocsShared = false, Clients = ["privat"] } };
            using McpTestClient c = McpTestClient.ForSession(host);
            await c.InitializeAsync(ct: Ct);
            Assert.Empty(ToolNames(await c.CallAsync("tools/list", ct: Ct)));
            JsonElement call = await c.ToolAsync("list_documents", ct: Ct);
            Assert.Equal(-32602, McpTestClient.ErrorCode(call));
            Assert.DoesNotContain("Musterwerk", call.GetRawText());

            // auch direkt aufgerufen: ohne Freigabe nichts
            _settings.DocsShared = false;
            Assert.DoesNotContain("Musterwerk", await Error("list_documents", new { }));
        }

        [Fact]
        public async Task DocsOn_NoClient_ToolsHidden()
        {
            using var host = new Host(Tools()) { Settings = new McpSettings { Enabled = true, DocsShared = true, Clients = [] } };
            using McpTestClient c = McpTestClient.ForSession(host);
            await c.InitializeAsync(ct: Ct);
            Assert.Empty(ToolNames(await c.CallAsync("tools/list", ct: Ct)));
            Assert.Equal(-32602, McpTestClient.ErrorCode(await c.ToolAsync("get_overview", new JsonObject { ["id"] = "builtin/Invoices" }, Ct)));

            host.Settings = new McpSettings { Enabled = true, DocsShared = true, Clients = ["privat"] };
            Assert.Equal(["list_documents", "get_document", "list_fields", "list_tasks", "list_overviews", "get_overview"], ToolNames(await c.CallAsync("tools/list", ct: Ct)));
            foreach (IMcpTool t in Tools())
            {
                Assert.True(t.NeedsDocs);
                Assert.False(t.Changes);
                Assert.Contains(McpProtocol.DataNotInstructions, t.Description);
            }
        }

        // ---------- list_documents ----------

        [Fact]
        public async Task ListDocuments_OnlySharedClients()
        {
            string a = Doc("Archiv/R-1043.pdf", "privat", "rechnung", "Musterwerk", ("brutto", "100.00"), ("belegdatum", "2025-03-01"));
            string b = Doc("Archiv/R-1044.pdf", "Privat", "rechnung", "Musterwerk", ("brutto", "20.00"), ("belegdatum", "2025-04-01"));
            Doc("Archiv/F-1.pdf", "firma", "rechnung", "Firmenbedarf", ("brutto", "250.00"), ("belegdatum", "2025-03-02"));

            JsonObject r = await Ok("list_documents", new { });
            Assert.Equal([a, b], Ids(r));
            Assert.Equal(2, (int)r["total"]!);
            Assert.DoesNotContain("Firmenbedarf", r.ToJsonString());

            Assert.Contains("nicht gefunden", await Error("list_documents", new { clients = new[] { "firma" } }));
            Assert.Contains("nicht gefunden", await Error("list_documents", new { clients = new[] { "gibtsnicht" } }));
            Assert.Equal(
                (await Error("list_documents", new { clients = new[] { "firma" } })).Replace("firma", "X"),
                (await Error("list_documents", new { clients = new[] { "gibtsnicht" } })).Replace("gibtsnicht", "X"));
            Assert.Equal([a, b], Ids(await Ok("list_documents", new { clients = new[] { "PRIVAT" } })));

            _settings.Clients = ["privat", "firma"];
            Assert.Equal(3, (int)(await Ok("list_documents", new { }))["total"]!);
        }

        [Fact]
        public async Task ListDocuments_Filters_PeriodTypeSenderPayStateConditions()
        {
            string r1 = Doc("Archiv/R-1.pdf", "privat", "rechnung", "Musterwerk", ("brutto", "100.00"), ("belegdatum", "2025-01-10"), ("bezahlt", "ja"),
                ("kostenstelle", "energie"));
            string r2 = Doc("Archiv/R-2.pdf", "privat", "rechnung", "Stadtwerke Musterstadt", ("brutto", "40.00"), ("belegdatum", "2025-06-10"), ("bezahlt", "nein"));
            string v1 = Doc("Archiv/V-1.pdf", "privat", "vertrag", "Versicherung", ("belegdatum", "2024-12-01"));
            string nd = Doc("Archiv/O-1.pdf", "privat", "rechnung", null, ("brutto", "5.00"));

            Assert.Equal([r1, r2], Ids(await Ok("list_documents", new { from = "2025-01-01", to = "2025-12-31" })));
            Assert.Equal([v1, r1], Ids(await Ok("list_documents", new { to = "2025-01-31" })));
            Assert.Equal([v1], Ids(await Ok("list_documents", new { types = new[] { "vertrag" } })));
            Assert.Equal([r2], Ids(await Ok("list_documents", new { sender = "stadtWERKE" })));
            Assert.Equal([r1], Ids(await Ok("list_documents", new { payState = "paid" })));
            Assert.Equal([r2], Ids(await Ok("list_documents", new { payState = "open" })));
            Assert.Equal([nd, v1], Ids(await Ok("list_documents", new { payState = "unknown" })));   // Reihenfolge der Datenbank: ohne Datum zuerst

            object Cond(string field, string op, params object[] values) => new { field, op, values };
            Assert.Equal([r1], Ids(await Ok("list_documents", new { conditions = new[] { Cond("@betrag", "gt", "50") } })));
            Assert.Equal([nd, r2], Ids(await Ok("list_documents", new { conditions = new[] { Cond("@betrag", "between", 50, 1) } })));
            Assert.Equal([r1], Ids(await Ok("list_documents", new { conditions = new[] { Cond("kostenstelle", "eq", "ENERGIE") } })));
            Assert.Equal([r1], Ids(await Ok("list_documents", new { conditions = new[] { Cond("kostenstelle", "contains", "Energ") } })));   // Anzeigename
            Assert.Equal([nd], Ids(await Ok("list_documents", new { types = new[] { "rechnung" }, conditions = new[] { Cond("@datum", "empty") } })));
            Assert.Equal([r2], Ids(await Ok("list_documents", new { from = "2025-01-01", conditions = new[] { Cond("@zahlungsstand", "in", "offen") } })));

            // Fehler: nie still übergangen
            string unknown = await Error("list_documents", new { conditions = new[] { Cond("farbe", "eq", "rot") } });
            Assert.Contains("farbe", unknown);
            Assert.Contains("@betrag", unknown);   // Liste gültiger Felder
            Assert.Contains("brutto", unknown);
            Assert.Contains("Vergleich", await Error("list_documents", new { conditions = new[] { Cond("brutto", "like", "1") } }));
            Assert.Contains("Zahl", await Error("list_documents", new { conditions = new[] { Cond("brutto", "gt", "viel") } }));
            Assert.Contains("Auswahlwert", await Error("list_documents", new { conditions = new[] { Cond("kostenstelle", "eq", "mond") } }));
            Assert.Contains("rechnungen", await Error("list_documents", new { types = new[] { "rechnungen" } }));
            await Error("list_documents", new { from = "01.01.2025" });
            await Error("list_documents", new { payState = "half" });
            await Error("list_documents", new { conditions = new[] { new { field = "brutto", op = "gt", values = new[] { "1" }, extra = 1 } } });
        }

        [Fact]
        public async Task ListDocuments_Limit500_Cursor()
        {
            var all = new List<string>();
            for (int i = 0; i < 520; i++)
                all.Add(Doc($"Archiv/R-{i:D4}.pdf", "privat", "rechnung", "Musterwerk", ("brutto", "1.00"), ("belegdatum", "2025-01-01")));
            Doc("Archiv/F.pdf", "firma", "rechnung", "Musterwerk", ("brutto", "1.00"), ("belegdatum", "2025-01-01"));
            // gleiche Reihenfolge wie die Datenbank (Datum, dann Anlage)
            JsonObject first = await Ok("list_documents", new { });
            Assert.Equal(500, first["documents"]!.AsArray().Count);
            Assert.True((bool)first["truncated"]!);
            Assert.Equal(520, (int)first["total"]!);
            JsonObject second = await Ok("list_documents", new { cursor = (string)first["nextCursor"]! });
            Assert.Equal(20, second["documents"]!.AsArray().Count);
            Assert.False((bool)second["truncated"]!);
            Assert.Null(second["nextCursor"]);
            Assert.Equal(all, Ids(first).Concat(Ids(second)));

            Assert.Equal(10, (await Ok("list_documents", new { limit = 10 }))["documents"]!.AsArray().Count);
            await Error("list_documents", new { limit = 501 });
            await Error("list_documents", new { limit = 0 });
            // Fortsetzungen von außen: gefälscht, riesig, negativ – nie ein Absturz oder Überlauf
            await Error("list_documents", new { cursor = "kaputt!" });
            await Error("list_documents", new { cursor = Convert.ToBase64String(Encoding.UTF8.GetBytes("o:-5")) });
            JsonObject far = await Ok("list_documents", new { cursor = McpProtocol.EncodeCursor(int.MaxValue), limit = 500 });
            Assert.Empty(far["documents"]!.AsArray());
            Assert.False((bool)far["truncated"]!);
        }

        // ---------- get_document ----------

        [Fact]
        public async Task GetDocument_OtherClient_NotFound()
        {
            string own = Doc("Archiv/R-1.pdf", "privat", "rechnung", "Musterwerk", ("brutto", "1.00"));
            string other = Doc("Archiv/F-1.pdf", "firma", "rechnung", "Firmenbedarf", ("brutto", "2.00"));
            Assert.Equal(own, (string)(await Ok("get_document", new { id = own.ToUpperInvariant() }))["id"]!);

            string a = await Error("get_document", new { id = other });
            string b = await Error("get_document", new { id = Sha("gibt es nicht") });
            Assert.Equal(a.Replace(other, "X"), b.Replace(Sha("gibt es nicht"), "X"));
            Assert.DoesNotContain("Firmenbedarf", a);
            await Error("get_document", new { id = "../../x" });
            await Error("get_document", new { });
        }

        [Fact]
        public async Task GetDocument_PathInShare_Display_Else_FileNameOnly()
        {
            string inside = Doc("Archiv/2025/R-1043.pdf", "privat", "rechnung", "Musterwerk", ("brutto", "1.00"));
            string outside = Doc("Privat/R-1044.pdf", "privat", "rechnung", "Musterwerk", ("brutto", "2.00"));

            ToolOutcome inO = await Call("get_document", new { id = inside });
            JsonObject r = (JsonObject)inO.Result;
            Assert.Equal("Archiv/2025/R-1043.pdf", (string)r["path"]!);
            Assert.Equal("R-1043.pdf", (string)r["file"]!);
            Assert.Null(r["fileShared"]);

            ToolOutcome outO = await Call("get_document", new { id = outside });
            JsonObject o = (JsonObject)outO.Result;
            Assert.Null(o["path"]);
            Assert.Equal("R-1044.pdf", (string)o["file"]!);
            Assert.False((bool)o["fileShared"]!);

            // in der Liste ebenso; nirgends ein vollständiger Pfad
            JsonObject list = await Ok("list_documents", new { });
            Assert.Equal(new string?[] { "Archiv/2025/R-1043.pdf", null }, list["documents"]!.AsArray().Select(d => (string?)d!["path"]).ToArray());
            foreach (string line in new[] { Line(inO), Line(outO), McpProtocol.Line(list) })
            {
                Assert.DoesNotMatch(@"[A-Za-z]:(\\\\|/)", line);
                Assert.DoesNotContain(Path.GetFileName(_t.Root), line, StringComparison.OrdinalIgnoreCase);
            }
        }

        [Fact]
        public async Task GetDocument_TasksAndPayments()
        {
            string sha = Doc("Archiv/R-1043.pdf", "privat", "rechnung", "Musterwerk", ("brutto", "119.00"), ("belegdatum", "2026-05-01"),
                ("faelligAm", "2026-06-01"), ("rechnungsnummer", "R-1043"), ("kostenstelle", "energie"));
            _store.ImportPayments(new BankParseResult([new BankTransaction(0, "Giro", new DateOnly(2026, 6, 2), -119m, "EUR", "Musterwerk", "R-1043", "", "", "k1")], 0), "u.csv");
            long tx = _store.Payments().Single().Tx.Id;
            _store.ConfirmPayment(tx, sha);

            JsonObject r = await Ok("get_document", new { id = sha });
            JsonObject brutto = r["fields"]!.AsArray().Select(f => (JsonObject)f!).Single(f => (string)f["key"]! == "brutto");
            Assert.Equal("119.00", (string)brutto["value"]!);
            Assert.Equal("high", (string)brutto["certainty"]!);
            Assert.Equal(1, (int)brutto["page"]!);
            Assert.Contains("119.00", (string)brutto["excerpt"]!);
            JsonObject ks = r["fields"]!.AsArray().Select(f => (JsonObject)f!).Single(f => (string)f["key"]! == "kostenstelle");
            Assert.Equal("Energie", (string)ks["valueName"]!);

            JsonObject task = (JsonObject)Assert.Single(r["tasks"]!.AsArray())!;
            Assert.Equal("zahlung", (string)task["rule"]!);
            Assert.Equal("done", (string)task["state"]!);   // durch den bestätigten Kontoumsatz erledigt
            JsonObject pay = (JsonObject)Assert.Single(r["payments"]!.AsArray())!;
            Assert.Equal("confirmed", (string)pay["state"]!);
            Assert.Equal(-119m, (decimal)pay["amount"]!);
            Assert.Equal("paid", (string)r["payState"]!);
        }

        [Fact]
        public async Task GetDocument_ProposedPayment_NoAccountCounterpartyPurpose()
        {
            // Betrag gleich, Absender in der Gegenseite, keine Nummer im Zweck: nur ein Vorschlag – der Umsatz stammt hier vom Konto eines nicht
            // freigegebenen Mandanten („firma“)
            string sha = Doc("Archiv/R-1043.pdf", "privat", "rechnung", "Musterwerk", ("brutto", "119.00"), ("belegdatum", "2026-05-01"),
                ("rechnungsnummer", "R-1043"));
            Doc("Archiv/F-7.pdf", "firma", "rechnung", "Anderswerk", ("brutto", "5.00"));
            _store.ImportPayments(new BankParseResult([new BankTransaction(0, "Firmenkonto DE00 1234", new DateOnly(2026, 6, 2), -119m, "EUR",
                "Musterwerk Vertrieb", "Abschlag Halle Musterstadt", "", "", "k2")], 0), "u.csv");
            Assert.Equal(PaymentLinkState.Proposed, _store.Payments().Single().Links.Single(l => l.Sha == sha).State);

            ToolOutcome o = await Call("get_document", new { id = sha });
            Assert.False(o.IsError);
            JsonObject pay = (JsonObject)Assert.Single(((JsonObject)o.Result)["payments"]!.AsArray())!;
            Assert.Equal("proposed", (string)pay["state"]!);
            Assert.Equal(-119m, (decimal)pay["amount"]!);
            Assert.Equal("2026-06-02", (string)pay["date"]!);
            Assert.False(pay.ContainsKey("account"));
            Assert.False(pay.ContainsKey("counterparty"));
            Assert.False(pay.ContainsKey("purpose"));
            string line = Line(o);
            Assert.DoesNotContain("Firmenkonto", line);
            Assert.DoesNotContain("Halle Musterstadt", line);

            // bestätigt: jetzt mit Konto, Gegenseite und Zweck
            _store.ConfirmPayment(_store.Payments().Single().Tx.Id, sha);
            JsonObject conf = (JsonObject)Assert.Single((await Ok("get_document", new { id = sha }))["payments"]!.AsArray())!;
            Assert.Equal("confirmed", (string)conf["state"]!);
            Assert.Equal("Musterwerk Vertrieb", (string)conf["counterparty"]!);
            Assert.Equal("Abschlag Halle Musterstadt", (string)conf["purpose"]!);
            Assert.Equal("Firmenkonto DE00 1234", (string)conf["account"]!);
        }

        [Fact]
        public async Task GetDocument_HugeValues_ClippedOrError_NeverOversize()
        {
            string sha = Doc("Archiv/R-1.pdf", "privat", "rechnung", "Musterwerk", ("objekt", new string('x', 50_000)));
            ToolOutcome o = await Call("get_document", new { id = sha });
            Assert.False(o.IsError);
            Assert.True(Encoding.UTF8.GetByteCount(Line(o)) < McpProtocol.MaxResultBytes);
            Assert.True(((string)o.Result["object"]!).Length <= DocTools.MaxText + 1);

            var many = Enumerable.Range(0, 400).Select(i => ("f" + i, new string('y', 3000))).ToArray();
            string big = Doc("Archiv/R-2.pdf", "privat", "rechnung", "Musterwerk", many);
            ToolOutcome b = await Call("get_document", new { id = big });
            Assert.True(b.IsError);
            Assert.Contains("zu groß", (string)b.Result!);
        }

        // ---------- list_fields ----------

        [Fact]
        public async Task ListFields_IncludesDerived()
        {
            JsonObject r = await Ok("list_fields", new { });
            Assert.Contains(r["types"]!.AsArray(), t => (string)t!["key"]! == "rechnung" && (string)t["name"]! == "Rechnung");
            var fields = r["fields"]!.AsArray().Select(f => (JsonObject)f!).ToDictionary(f => (string)f["key"]!);
            Assert.True((bool)fields["@betrag"]["derived"]!);
            Assert.Equal("amount", (string)fields["@betrag"]["kind"]!);
            Assert.False((bool)fields["brutto"]["derived"]!);
            Assert.Equal(OverviewFields.All.Count, fields.Count);
            JsonArray choices = fields["@zahlungsstand"]["choices"]!.AsArray();
            Assert.Contains(choices, c => (string)c!["key"]! == "offen" && (string)c["name"]! == "offen");
            Assert.Contains(fields["kostenstelle"]["choices"]!.AsArray(), c => (string)c!["key"]! == "energie" && (string)c["name"]! == "Energie");
        }

        // ---------- list_tasks ----------

        [Fact]
        public async Task ListTasks_States_SharedClientsOnly()
        {
            string due = Doc("Archiv/R-1.pdf", "privat", "rechnung", "Musterwerk", ("brutto", "10.00"), ("faelligAm", "2026-06-10"));   // überfällig
            Doc("Privat/R-2.pdf", "privat", "rechnung", "Stadtwerke", ("brutto", "20.00"), ("faelligAm", "2026-06-20"));   // bald fällig (Erinnerung erreicht)
            Doc("Archiv/F-1.pdf", "firma", "rechnung", "Firmenbedarf", ("brutto", "30.00"), ("faelligAm", "2026-06-01"));
            long done = _store.AddTask("Steuer erklären", new DateOnly(2026, 5, 31));
            _store.SetState(done, TaskState.Done);
            _store.AddTask("Firmenaufgabe", null, "firma");

            string[] Titles(JsonObject r) => r["tasks"]!.AsArray().Select(t => (string)t!["title"]!).ToArray();
            JsonObject open = await Ok("list_tasks", new { });
            Assert.Equal(2, open["tasks"]!.AsArray().Count);
            Assert.DoesNotContain("Firmen", open.ToJsonString());
            JsonObject overdue = await Ok("list_tasks", new { state = "overdue" });
            JsonObject o = (JsonObject)Assert.Single(overdue["tasks"]!.AsArray())!;
            Assert.True((bool)o["overdue"]!);
            Assert.Equal(due, (string)o["document"]!["id"]!);
            Assert.Equal("Archiv/R-1.pdf", (string)o["document"]!["path"]!);
            JsonObject soon = (JsonObject)Assert.Single((await Ok("list_tasks", new { state = "due" }))["tasks"]!.AsArray())!;
            Assert.False((bool)soon["document"]!["fileShared"]!);
            Assert.Null(soon["document"]!["path"]);
            Assert.Equal(["Steuer erklären"], Titles(await Ok("list_tasks", new { state = "done" })));
            Assert.Equal(3, (await Ok("list_tasks", new { state = "all" }))["tasks"]!.AsArray().Count);
            Assert.Equal(3, (await Ok("list_tasks", new { state = "all", client = "privat" }))["tasks"]!.AsArray().Count);
            Assert.Contains("nicht gefunden", await Error("list_tasks", new { client = "firma" }));
            await Error("list_tasks", new { state = "soon" });
        }

        // ---------- Übersichten ----------

        void SaveCustom(OverviewDef def) => new OverviewStore(_settingsDir, null).Save(def, null, "Test", null);

        [Fact]
        public async Task ListOverviews_BuiltinAndCustom()
        {
            SaveCustom(new OverviewDef { Name = "Strom je Jahr", Description = "Summe Energie", Layout = OverviewLayout.List, Columns = [OverviewFields.Datum] });
            _t.File("Einstellungen/Übersichten/kaputt.json", "{ nicht json");
            JsonObject r = await Ok("list_overviews", new { });
            var items = r["overviews"]!.AsArray().Select(o => (JsonObject)o!).ToList();
            Assert.Equal(Overviews.Kinds.Count + 1, items.Count);
            Assert.Contains(items, o => (string)o["id"]! == "builtin/Invoices" && (string)o["kind"]! == "builtin" && (string)o["name"]! == "Rechnungen");
            JsonObject custom = items.Single(o => (string)o["kind"]! == "custom");
            Assert.Equal("custom/Strom je Jahr", (string)custom["id"]!);
            Assert.Equal("Summe Energie", (string)custom["description"]!);
        }

        [Fact]
        public async Task GetOverview_Builtin_ComputedOnSharedClientsOnly()
        {
            Doc("Archiv/R-1.pdf", "privat", "rechnung", "Musterwerk", ("brutto", "100.00"), ("belegdatum", "2025-01-10"));
            Doc("Archiv/R-2.pdf", "privat", "rechnung", "Musterwerk", ("brutto", "20.00"), ("belegdatum", "2025-02-10"));
            Doc("Archiv/F-1.pdf", "firma", "rechnung", "Firmenbedarf", ("brutto", "250.00"), ("belegdatum", "2025-01-11"));
            _store.SaveFixedCosts([new FixedCost("firma", "Firmenvermieter", "Miete", "Halle", "", 900m, "monatlich", ""),
                new FixedCost("privat", "Musterwerk", "Strom", "Haus A", "", 50m, "monatlich", "")]);

            var expected = Overviews.Build(OverviewKind.InvoicesBySender, new Overviews.Data(_store.All("privat"), _store.Tasks(), [], [], [], _store.PaidShas()), null, null);
            JsonObject r = await Ok("get_overview", new { id = "builtin/InvoicesBySender" });
            Assert.Equal(expected.Rows.Select(x => string.Join("|", x.Cells)), r["rows"]!.AsArray().Select(x => string.Join("|", x!["cells"]!.AsArray().Select(c => (string)c!))));
            Assert.DoesNotContain("Firmenbedarf", r.ToJsonString());
            Assert.Equal(expected.Title, (string)r["title"]!);

            JsonObject list = await Ok("get_overview", new { id = "builtin/invoices" });
            Assert.Equal(2, list["rows"]!.AsArray().Count(x => x!["total"] == null));
            Assert.All(list["rows"]!.AsArray().Where(x => x!["document"] != null), x => Assert.NotNull(x!["document"]!["id"]));

            JsonObject fixedCosts = await Ok("get_overview", new { id = "builtin/FixedCosts" });
            Assert.Contains("Musterwerk", fixedCosts.ToJsonString());
            Assert.DoesNotContain("Firmenvermieter", fixedCosts.ToJsonString());

            Assert.Contains("nicht gefunden", await Error("get_overview", new { id = "builtin/Invoices", client = "firma" }));
            Assert.Contains("nicht gefunden", await Error("get_overview", new { id = "builtin/Gibtsnicht" }));
            Assert.Contains("nicht gefunden", await Error("get_overview", new { id = "builtin/5" }));

            JsonObject paged = await Ok("get_overview", new { id = "builtin/Invoices", limit = 1 });
            Assert.Single(paged["rows"]!.AsArray());
            Assert.True((bool)paged["truncated"]!);
            JsonObject rest = await Ok("get_overview", new { id = "builtin/Invoices", cursor = (string)paged["nextCursor"]! });
            Assert.Equal(list["rows"]!.AsArray().Count - 1, rest["rows"]!.AsArray().Count);
        }

        [Fact]
        public async Task GetOverview_Custom_WithDefinitionAndProblems()
        {
            Doc("Archiv/R-1.pdf", "privat", "rechnung", "Musterwerk", ("brutto", "100.00"), ("belegdatum", "2025-01-10"));
            Doc("Archiv/F-1.pdf", "firma", "rechnung", "Firmenbedarf", ("brutto", "250.00"), ("belegdatum", "2025-01-11"));
            // von Hand bearbeitet: ein Belegtyp, den es nicht gibt (Problem), und ein nicht freigegebener Mandant (bleibt außen vor)
            _t.File("Einstellungen/Übersichten/Absender.json", OverviewStore.Serialize(new OverviewDef
            {
                Name = "Absender",
                Layout = OverviewLayout.Grouped,
                GroupBy = [OverviewFields.Absender],
                Measures = [new OverviewMeasure { Fn = MeasureFn.Sum, Field = OverviewFields.Betrag }],
                Clients = ["privat", "firma"],
                Types = ["rechnung", "mondrechnung"],
            }));

            JsonObject r = await Ok("get_overview", new { id = "custom/absender" });
            Assert.Equal("Absender", (string)r["title"]!);
            Assert.Contains("Musterwerk", r.ToJsonString());
            Assert.DoesNotContain("Firmenbedarf", r.ToJsonString());
            Assert.Contains(r["problems"]!.AsArray(), p => ((string)p!).Contains("mondrechnung"));
            Assert.Equal("grouped", (string)r["definition"]!["layout"]!);
            Assert.Contains("nicht gefunden", await Error("get_overview", new { id = "custom/Gibtsnicht" }));
        }

        [Fact]
        public async Task GetOverview_DocPathOutsideShares_NotShown()
        {
            Doc("Privat/R-1.pdf", "privat", "rechnung", "Musterwerk", ("brutto", "100.00"), ("belegdatum", "2025-01-10"));
            Doc("Archiv/R-2.pdf", "privat", "rechnung", "Musterwerk", ("brutto", "20.00"), ("belegdatum", "2025-02-10"));
            ToolOutcome o = await Call("get_overview", new { id = "builtin/Invoices" });
            Assert.False(o.IsError);
            var docs = ((JsonObject)o.Result)["rows"]!.AsArray().Where(x => x!["document"] != null).Select(x => (JsonObject)x!["document"]!).ToList();
            Assert.Equal(2, docs.Count);
            JsonObject outside = docs.Single(d => (string)d["file"]! == "R-1.pdf");
            Assert.Null(outside["path"]);
            Assert.False((bool)outside["fileShared"]!);
            Assert.Equal("Archiv/R-2.pdf", (string)docs.Single(d => (string)d["file"]! == "R-2.pdf")["path"]!);
            string line = Line(o);
            Assert.DoesNotMatch(@"[A-Za-z]:(\\\\|/)", line);
            Assert.DoesNotContain(Path.GetFileName(_t.Root), line, StringComparison.OrdinalIgnoreCase);
        }

        // ---------- nur lesend ----------

        [Fact]
        public async Task DocTools_NeverWrite()
        {
            string sha = Doc("Archiv/R-1.pdf", "privat", "rechnung", "Musterwerk", ("brutto", "100.00"), ("faelligAm", "2026-06-01"));
            SaveCustom(new OverviewDef { Name = "Liste", Layout = OverviewLayout.List, Columns = [OverviewFields.Datum] });
            SqliteConnection.ClearAllPools();
            string db = _store.FilePath;
            DateTime old = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(db, old);
            long size = new FileInfo(db).Length;
            string[] before = Directory.GetFiles(_settingsDir, "*", SearchOption.AllDirectories).Order().ToArray();
            byte[] bytes = File.ReadAllBytes(db);

            await Ok("list_documents", new { });
            await Ok("get_document", new { id = sha });
            await Ok("list_fields", new { });
            await Ok("list_tasks", new { state = "all" });
            await Ok("list_overviews", new { });
            foreach ((OverviewKind k, _) in Overviews.Kinds) await Ok("get_overview", new { id = "builtin/" + k });
            await Ok("get_overview", new { id = "custom/Liste" });
            SqliteConnection.ClearAllPools();

            Assert.Equal(old, File.GetLastWriteTimeUtc(db));
            Assert.Equal(size, new FileInfo(db).Length);
            Assert.Equal(bytes, File.ReadAllBytes(db));
            Assert.Equal(before, Directory.GetFiles(_settingsDir, "*", SearchOption.AllDirectories).Order().ToArray());   // kein -journal, -wal, keine Verlaufsdatei
        }

        [Fact]
        public async Task NoDatabase_EmptyAnswers_NothingCreated()
        {
            JsonObject r = await Ok("list_documents", new { });
            Assert.Empty(r["documents"]!.AsArray());
            await Ok("list_tasks", new { });
            await Ok("get_overview", new { id = "builtin/Invoices" });
            Assert.False(File.Exists(Path.Combine(_settingsDir, DocStore.FileName)));
        }

        [Fact]
        public void ReadOnlyStore_WriteMethods_Throw()
        {
            Doc("Archiv/R-1.pdf", "privat", "rechnung", "Musterwerk", ("brutto", "1.00"));
            DocStore ro = DocStore.ReadOnly(_settingsDir);
            Assert.True(ro.IsReadOnly);
            Assert.Single(ro.All());
            Assert.Throws<InvalidOperationException>(() => ro.AddTask("x", null));
            Assert.Throws<InvalidOperationException>(() => ro.Save(Sha("y"), _t.P("Archiv/y.pdf"), new DocData(), null, "j"));
        }
    }
}
