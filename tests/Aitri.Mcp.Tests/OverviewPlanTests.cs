using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Mcp.Tests
{
    /// <summary>
    /// Pläne für eigene Übersichten (Konzept 5.6.5, 5.5): nur mit freigegebenen Belegdaten und eingeschaltetem Schalter; Beschreibung vollständig
    /// und geprüft; ausgeführt über den Speicher der Übersichten (Herkunft „MCP: {Programm}“, Rückgängig dort); eine inzwischen geänderte
    /// Übersicht wird nie still überschrieben (Review Focus 4).
    /// </summary>
    public sealed class OverviewPlanTests : IDisposable
    {
        readonly PlanEnv _e = new();

        public OverviewPlanTests()
        {
            _e.Settings.DocsShared = true;
            _e.Settings.Clients.Add("Musterstadt");
            _e.Settings.OverviewsByMcp = true;
        }

        public void Dispose() => _e.Dispose();

        static OverviewDef Def(string name, params string[] columns) => new()
        {
            Name = name,
            Description = "Rechnungen nach Datum",
            Types = ["rechnung"],
            Layout = OverviewLayout.List,
            Columns = columns.Length > 0 ? columns.ToList() : ["@datum", "@absender", "@betrag"],
        };

        static JsonNode Json(OverviewDef d) => JsonNode.Parse(OverviewStore.Serialize(d))!;

        async Task<string> Propose(object args)
        {
            JsonObject r = await _e.Ok(PlanTools.ProposeOverview, args);
            Assert.Equal("waiting", (string)r["state"]!);
            return (string)r["plan"]!;
        }

        OverviewDef? Stored(string name) => _e.Overviews.LoadAll().FirstOrDefault(s => s.Def?.Name == name)?.Def;

        [Fact]
        public async Task ProposeOverview_RequiresDocsAndSwitch()
        {
            IMcpTool tool = _e.Tools().Single(t => t.Name == PlanTools.ProposeOverview);
            Assert.True(tool.NeedsDocs);
            Assert.True(tool.Changes);
            var args = new { op = "create", name = "Rechnungen 2025", definition = Json(Def("Rechnungen 2025")) };

            _e.Settings.OverviewsByMcp = false;
            ToolOutcome off = await _e.Call(PlanTools.ProposeOverview, args);
            Assert.True(off.IsError);
            Assert.Equal(McpLogEntry.Denied, off.Log.Result);

            _e.Settings.OverviewsByMcp = true;
            _e.Settings.Clients.Clear();
            Assert.True((await _e.Call(PlanTools.ProposeOverview, args)).IsError);

            _e.Settings.Clients.Add("Musterstadt");
            _e.Settings.DocsShared = false;
            Assert.True((await _e.Call(PlanTools.ProposeOverview, args)).IsError);
            Assert.Empty(_e.Store.Waiting());

            _e.Settings.DocsShared = true;
            await Propose(args);
            Assert.Single(_e.Store.Waiting());
            Assert.Empty(_e.Overviews.LoadAll());   // vorgeschlagen, nicht gespeichert
        }

        [Fact]
        public async Task ProposeOverview_InvalidDefinition_RejectedWithValidateErrors()
        {
            ToolOutcome bad = await _e.Call(PlanTools.ProposeOverview,
                new { op = "create", name = "Kaputt", definition = Json(Def("Kaputt", "@datum", "@gibtsnicht")) });
            Assert.True(bad.IsError);
            string reason = (string)((JsonObject)bad.Result)["rejected"]![0]!["reason"]!;
            Assert.Contains("@gibtsnicht", reason);
            Assert.Contains(CustomOverviews.Validate(Def("Kaputt", "@datum", "@gibtsnicht"))[0], reason);

            ToolOutcome wrongType = await _e.Call(PlanTools.ProposeOverview,
                new { op = "create", name = "Falsch", definition = new { name = "Falsch", columns = 5 } });
            Assert.True(wrongType.IsError);

            ToolOutcome missing = await _e.Call(PlanTools.ProposeOverview, new { op = "create", name = "Ohne" });
            Assert.True(missing.IsError);

            _e.Overviews.Save(Def("Vorhanden"), null, "Fenster", null);
            ToolOutcome taken = await _e.Call(PlanTools.ProposeOverview, new { op = "create", name = "vorhanden", definition = Json(Def("vorhanden")) });
            Assert.True(taken.IsError);
            ToolOutcome gone = await _e.Call(PlanTools.ProposeOverview, new { op = "delete", name = "Gibt es nicht" });
            Assert.True(gone.IsError);
            Assert.Empty(_e.Store.Waiting());
        }

        [Fact]
        public async Task ExecuteOverview_Create_Change_Rename_Delete_UndoableInStore()
        {
            string create = await Propose(new { op = "create", name = "Rechnungen 2025", definition = Json(Def("Rechnungen 2025")) });
            await _e.ExecuteAll(create);
            Assert.Equal(PlanState.Done, _e.Store.Get(create)!.State);
            Assert.Equal(["@datum", "@absender", "@betrag"], Stored("Rechnungen 2025")!.Columns);

            string change = await Propose(new { op = "change", name = "Rechnungen 2025", definition = Json(Def("Rechnungen 2025", "@datum", "@betrag")) });
            await _e.ExecuteAll(change);
            Assert.Equal(["@datum", "@betrag"], Stored("Rechnungen 2025")!.Columns);

            string rename = await Propose(new { op = "rename", name = "Rechnungen 2025", newName = "Ausgaben 2025" });
            await _e.ExecuteAll(rename);
            Assert.Null(Stored("Rechnungen 2025"));
            Assert.Equal(["@datum", "@betrag"], Stored("Ausgaben 2025")!.Columns);

            string delete = await Propose(new { op = "delete", name = "Ausgaben 2025" });
            await _e.ExecuteAll(delete);
            Assert.Empty(_e.Overviews.LoadAll());

            var history = _e.Overviews.History();
            Assert.Equal(4, history.Count);
            Assert.All(history, h => Assert.Equal("MCP: Test", h.Origin));

            // Strg+Z im Übersichtsfenster: Schritt für Schritt zurück
            Assert.NotNull(_e.Overviews.UndoLast(out _));
            Assert.NotNull(Stored("Ausgaben 2025"));
            Assert.NotNull(_e.Overviews.UndoLast(out _));
            Assert.Equal(["@datum", "@betrag"], Stored("Rechnungen 2025")!.Columns);
            Assert.NotNull(_e.Overviews.UndoLast(out _));
            Assert.Equal(["@datum", "@absender", "@betrag"], Stored("Rechnungen 2025")!.Columns);
            Assert.NotNull(_e.Overviews.UndoLast(out _));
            Assert.Empty(_e.Overviews.LoadAll());
        }

        [Fact]
        public async Task OverviewPlan_ChangedSinceProposal_Skipped()
        {
            _e.Overviews.Save(Def("Rechnungen"), null, "Fenster", null);
            string plan = await Propose(new { op = "change", name = "Rechnungen", definition = Json(Def("Rechnungen", "@betrag")) });

            // im Formular eines anderen Fensters geändert und gespeichert (eigene Instanz des Speichers, wie das Hauptfenster)
            var window = new OverviewStore(_e.SettingsDir, _e.Shell);
            StoredOverview opened = window.LoadAll().Single();
            window.Save(Def("Rechnungen", "@absender"), "Rechnungen", "Fenster", opened.ChangedUtc);

            await _e.ExecuteAll(plan);
            Plan p = _e.Store.Get(plan)!;
            Assert.Equal(ActionOutcome.Skipped, p.Actions[0].Outcome);
            Assert.Equal("Seit dem Vorschlag geändert", p.Actions[0].Reason);
            Assert.Equal(["@absender"], Stored("Rechnungen")!.Columns);
        }

        [Fact]
        public async Task OverviewPlan_ChangedSameTickByHand_Skipped()
        {
            _e.Overviews.Save(Def("Rechnungen"), null, "Fenster", null);
            string file = Path.Combine(_e.Overviews.Dir, OverviewStore.FileNameFor("Rechnungen"));
            string plan = await Propose(new { op = "delete", name = "Rechnungen" });

            // von Hand im Editor geändert, Änderungszeit wie vorher (gleicher Zeitstempel)
            DateTime stamp = File.GetLastWriteTimeUtc(file);
            File.WriteAllText(file, OverviewStore.Serialize(Def("Rechnungen", "@absender")));
            File.SetLastWriteTimeUtc(file, stamp);

            await _e.ExecuteAll(plan);
            Assert.Equal(ActionOutcome.Skipped, _e.Store.Get(plan)!.Actions[0].Outcome);
            Assert.True(File.Exists(file));
            Assert.Equal(["@absender"], Stored("Rechnungen")!.Columns);
        }

        [Fact]
        public async Task OverviewPlan_SwitchOffBeforeExecute_Skipped()
        {
            string plan = await Propose(new { op = "create", name = "Neu", definition = Json(Def("Neu")) });
            _e.Settings.OverviewsByMcp = false;
            await _e.ExecuteAll(plan);
            Assert.Equal(ActionOutcome.Skipped, _e.Store.Get(plan)!.Actions[0].Outcome);
            Assert.Empty(_e.Overviews.LoadAll());
        }

        [Fact]
        public async Task GetPlan_Overview_DescribesNames()
        {
            string plan = await Propose(new { op = "create", name = "Rechnungen 2025", definition = Json(Def("Rechnungen 2025")) });
            JsonObject p = await _e.GetPlan(plan);
            JsonObject a = (JsonObject)((JsonArray)p["actions"]!)[0]!;
            Assert.Equal("overview", (string)a["kind"]!);
            Assert.Equal("create", (string)a["op"]!);
            Assert.Equal("Rechnungen 2025", (string)a["source"]!);
        }
    }
}
