using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Aitri.Core.Tests;
using Xunit;

namespace Aitri.Mcp.Tests
{
    /// <summary>
    /// Dateipläne (Konzept 5.6.5): Vorschlagen ändert nichts; Prüfung je Aktion (Freigaben mit „Pläne vorschlagen“, Quelle da, Ziel frei, Namen,
    /// Papierkorb); Ausführen als ein Auftrag der eigenen Warteschlange mit einer Rückgängig-Aktion; vor jeder Aktion erneute Prüfung (Stempel,
    /// Freigabe, Ziel) – nie überschreiben, nie endgültig löschen; Ergebnisse ohne vollständige Pfade.
    /// </summary>
    public sealed class FilePlanTests : IDisposable
    {
        PlanEnv _e = new();

        public void Dispose() => _e.Dispose();

        static JsonObject[] Actions(JsonObject plan) => ((JsonArray)plan["actions"]!).Select(n => (JsonObject)n!).ToArray();

        static JsonObject[] Rejected(JsonObject result) => ((JsonArray)result["rejected"]!).Select(n => (JsonObject)n!).ToArray();

        [Fact]
        public async Task ProposeFile_CreatesWaitingPlan_NothingChanged()
        {
            _e.T.File("Archiv/R-1043.pdf", "Rechnung", new DateTime(2025, 3, 1, 10, 0, 0, DateTimeKind.Utc));
            _e.T.File("Archiv/Belege/R-1044.pdf", "Rechnung 2", new DateTime(2025, 3, 2, 10, 0, 0, DateTimeKind.Utc));
            _e.T.File("Archiv/Alt.txt", "alt", new DateTime(2025, 3, 3, 10, 0, 0, DateTimeKind.Utc));
            string[] before = _e.Snapshot();
            var (id, r) = await _e.Propose(
                new { op = "copy", from = "Archiv/R-1043.pdf", to = "Ablage/R-1043.pdf" },
                new { op = "move", from = "Archiv/Belege", to = "Ablage/Belege" },
                new { op = "rename", from = "Archiv/Alt.txt", newName = "Neu.txt" },
                new { op = "mkdir", path = "Ablage/2025/Q1" },
                new { op = "trash", path = "Archiv/R-1043.pdf" });
            Assert.Equal("waiting", (string)r["state"]!);
            Assert.Equal(5, (int)r["accepted"]!);
            Assert.Empty(Rejected(r));
            Assert.Equal(before, _e.Snapshot());
            Assert.Equal(0, _e.BinCount);
            Assert.Empty(_e.Queue.Jobs);
            Assert.Null(_e.Journal.LatestOpen());
            Plan p = Assert.Single(_e.Store.Waiting());
            Assert.Equal(id, p.Id);
            Assert.Equal(PlanState.Waiting, p.State);
        }

        [Fact]
        public async Task ProposeFile_InvalidActionsRejectedWithReason_ValidKept()
        {
            _e.T.File("Archiv/a.txt", "a");
            _e.T.File("Privat/geheim.txt", "geheim");
            var (id, r) = await _e.Propose(
                new { op = "copy", from = "Archiv/a.txt", to = "Ablage/a.txt" },                     // 0 gültig
                new { op = "copy", from = "Archiv/fehlt.txt", to = "Ablage/fehlt.txt" },             // 1 Quelle fehlt
                new { op = "copy", from = _e.T.P("Privat/geheim.txt"), to = "Ablage/geheim.txt" },   // 2 außerhalb
                new { op = "copy", from = "Archiv/../Privat/geheim.txt", to = "Ablage/x.txt" },      // 3 ..
                new { op = "rename", from = "Archiv/a.txt", newName = "b/c.txt" },                   // 4 Name mit Pfad
                new { op = "delete", path = "Archiv/a.txt" },                                        // 5 unbekannt (endgültig löschen)
                new { op = "copy", from = "Archiv/a.txt:strom", to = "Ablage/s.txt" },                // 6 Datenstrom
                new { op = "mkdir", path = "Archiv/Neu" },                                           // 7 gültig
                new { op = "copy", from = "Archiv", to = "Archiv/Unter/Archiv" },                    // 8 Ziel in der Quelle
                new { op = "move", from = "Archiv", to = "Ablage/Archiv" },                          // 9 Freigabe selbst
                new { op = "copy", from = "Archiv/a.txt" });                                         // 10 Ziel fehlt
            Assert.Equal(2, (int)r["accepted"]!);
            JsonObject[] rejected = Rejected(r);
            Assert.Equal([1, 2, 3, 4, 5, 6, 8, 9, 10], rejected.Select(x => (int)x["index"]!));
            Assert.All(rejected, x => Assert.False(string.IsNullOrWhiteSpace((string?)x["reason"])));
            // außerhalb, „..“ und nicht vorhanden sind ununterscheidbar
            Assert.Equal((string)rejected[0]["reason"]!, (string)rejected[1]["reason"]!);
            Assert.Equal((string)rejected[0]["reason"]!, (string)rejected[2]["reason"]!);
            Assert.DoesNotContain(_e.T.Root, r.ToJsonString(), StringComparison.OrdinalIgnoreCase);

            Plan p = _e.Store.Get(id)!;
            Assert.Equal(["copy", "mkdir"], p.Actions.Select(a => (string)a.Data["op"]!));
        }

        [Fact]
        public async Task ProposeFile_NoneValid_NoPlan()
        {
            ToolOutcome o = await _e.Call(PlanTools.ProposeFilePlan, new { actions = new[] { new { op = "copy", from = "Archiv/fehlt.txt", to = "Ablage/x.txt" } } });
            Assert.True(o.IsError);
            Assert.Empty(_e.Store.Waiting());
            Assert.Null(o.Log.Plan);
            Assert.Single(Rejected((JsonObject)o.Result));
        }

        [Fact]
        public async Task ProposeFile_ReadOnlyShare_Rejected()
        {
            _e.T.File("Nur/a.txt", "a");
            _e.T.File("Archiv/b.txt", "b");
            ToolOutcome o = await _e.Call(PlanTools.ProposeFilePlan, new
            {
                actions = new object[]
                {
                    new { op = "copy", from = "Archiv/b.txt", to = "Nur/b.txt" },
                    new { op = "move", from = "Nur/a.txt", to = "Archiv/a.txt" },
                    new { op = "trash", path = "Nur/a.txt" },
                    new { op = "mkdir", path = "Nur/Neu" },
                    new { op = "rename", from = "Nur/a.txt", newName = "c.txt" },
                },
            });
            Assert.True(o.IsError);
            JsonObject[] rejected = Rejected((JsonObject)o.Result);
            Assert.Equal(5, rejected.Length);
            Assert.All(rejected, x => Assert.Contains("nur lesen", (string)x["reason"]!, StringComparison.OrdinalIgnoreCase));
            Assert.Empty(_e.Store.Waiting());
        }

        [Fact]
        public async Task ProposeFile_NestedReadOnlyShare_DeepestShareDecides()
        {
            _e.T.File("Archiv/Fest/a.txt", "a");
            _e.T.File("Archiv/b.txt", "b");
            _e.Settings.Shares.Add(new McpShare { Path = _e.T.P("Archiv/Fest"), Name = "Fest", Access = McpAccess.Read });
            ToolOutcome o = await _e.Call(PlanTools.ProposeFilePlan, new
            {
                actions = new object[]
                {
                    new { op = "trash", path = "Archiv/Fest/a.txt" },
                    new { op = "copy", from = "Archiv/b.txt", to = "Archiv/Fest/b.txt" },
                    new { op = "rename", from = "Fest/a.txt", newName = "c.txt" },
                    new { op = "mkdir", path = "Archiv/Fest/Neu" },
                },
            });
            Assert.True(o.IsError);
            JsonObject[] rejected = Rejected((JsonObject)o.Result);
            Assert.Equal(4, rejected.Length);
            Assert.All(rejected, x => Assert.Contains("nur lesen", (string)x["reason"]!, StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task ProposeFile_TargetExists_Rejected()
        {
            _e.T.File("Archiv/a.txt", "a");
            _e.T.File("Ablage/a.txt", "fremd");
            _e.T.File("Archiv/b.txt", "b");
            ToolOutcome o = await _e.Call(PlanTools.ProposeFilePlan, new
            {
                actions = new object[]
                {
                    new { op = "copy", from = "Archiv/a.txt", to = "Ablage/a.txt" },
                    new { op = "move", from = "Archiv/a.txt", to = "Ablage/A.TXT" },
                    new { op = "rename", from = "Archiv/a.txt", newName = "b.txt" },
                    new { op = "mkdir", path = "Ablage/a.txt" },
                },
            });
            Assert.True(o.IsError);
            Assert.Equal(4, Rejected((JsonObject)o.Result).Length);
            Assert.All(Rejected((JsonObject)o.Result), x => Assert.Contains("belegt", (string)x["reason"]!));
        }

        [Fact]
        public async Task ProposeFile_RenameCaseOnly_Allowed()
        {
            _e.T.File("Archiv/rechnung.pdf", "r");
            var (id, _) = await _e.Propose(new { op = "rename", from = "Archiv/rechnung.pdf", newName = "Rechnung.pdf" });
            await _e.ExecuteAll(id);
            Assert.Equal(PlanState.Done, _e.Store.Get(id)!.State);
            Assert.Equal(["Rechnung.pdf"], Directory.GetFiles(_e.T.P("Archiv")).Select(Path.GetFileName));
        }

        [Fact]
        public async Task ProposeFile_NoPermanentDelete_TrashWithoutRecycleBin_Rejected()
        {
            _e.T.File("Archiv/a.txt", "a");
            _e.CanRecycle = false;
            ToolOutcome o = await _e.Call(PlanTools.ProposeFilePlan, new { actions = new[] { new { op = "trash", path = "Archiv/a.txt" } } });
            Assert.True(o.IsError);
            Assert.Contains("Kein Papierkorb", (string)Rejected((JsonObject)o.Result)[0]["reason"]!);
            // „delete“ und „permanent“ gibt es nicht
            ToolOutcome d = await _e.Call(PlanTools.ProposeFilePlan, new { actions = new object[] { new { op = "delete", path = "Archiv/a.txt" }, new { op = "trash", path = "Archiv/a.txt", permanent = true } } });
            Assert.True(d.IsError);
            Assert.Equal(2, Rejected((JsonObject)d.Result).Length);
            Assert.True(File.Exists(_e.T.P("Archiv/a.txt")));
            Assert.DoesNotContain("\"delete\"", PlanTools.Create(_e.Store, _e.Kinds, _e.Context).Single(t => t.Name == PlanTools.ProposeFilePlan).InputSchema.ToJsonString());
        }

        [Fact]
        public async Task Reject_ChangesNothing_StateRejected()
        {
            _e.T.File("Archiv/a.txt", "a");
            string[] before = _e.Snapshot();
            var (id, _) = await _e.Propose(new { op = "move", from = "Archiv/a.txt", to = "Ablage/a.txt" }, new { op = "trash", path = "Archiv/a.txt" });
            _e.Runner.Reject(id);
            Assert.Equal(before, _e.Snapshot());
            Assert.Equal(0, _e.BinCount);
            Assert.Empty(_e.Queue.Jobs);
            JsonObject p = await _e.GetPlan(id);
            Assert.Equal("rejected", (string)p["state"]!);
            Assert.Empty(_e.Store.Waiting());
            Assert.Throws<InvalidOperationException>(() => _e.Runner.Reject(id));
        }

        [Fact]
        public async Task Execute_OnlySelected_DeselectedUnchanged()
        {
            _e.T.File("Archiv/a.txt", "a");
            _e.T.File("Archiv/b.txt", "b");
            var (id, _) = await _e.Propose(
                new { op = "copy", from = "Archiv/a.txt", to = "Ablage/a.txt" },
                new { op = "move", from = "Archiv/b.txt", to = "Ablage/b.txt" });
            await _e.Execute(id, 0);
            Assert.True(File.Exists(_e.T.P("Ablage/a.txt")));
            Assert.True(File.Exists(_e.T.P("Archiv/b.txt")));
            Assert.False(File.Exists(_e.T.P("Ablage/b.txt")));
            JsonObject p = await _e.GetPlan(id);
            Assert.Equal("done", (string)p["state"]!);
            Assert.Equal(["done", "deselected"], Actions(p).Select(a => (string)a["outcome"]!));
        }

        [Fact]
        public async Task Execute_OneQueueJob_OneUndoAction_UndoRestoresAll()
        {
            _e.T.File("Archiv/R-1043.pdf", "Rechnung 1043");
            _e.T.File("Archiv/Belege/2025/R-1044.pdf", "Rechnung 1044");
            _e.T.File("Archiv/Belege/Notiz.txt", "Notiz");
            _e.T.File("Archiv/Alt.txt", "alt");
            _e.T.File("Archiv/Weg.txt", "weg");
            _e.T.File("Archiv/Ordner/x.txt", "x");
            string[] before = _e.Snapshot();
            var (id, _) = await _e.Propose(
                new { op = "copy", from = "Archiv/R-1043.pdf", to = "Ablage/Kopien/R-1043.pdf" },
                new { op = "copy", from = "Archiv/Belege", to = "Ablage/Belege-Kopie" },
                new { op = "move", from = "Archiv/Belege", to = "Ablage/Belege" },
                new { op = "rename", from = "Archiv/Alt.txt", newName = "Neu.txt" },
                new { op = "mkdir", path = "Ablage/2025/Q1" },
                new { op = "trash", path = "Archiv/Weg.txt" },
                new { op = "trash", path = "Archiv/Ordner" });
            await _e.ExecuteAll(id);

            Job job = Assert.Single(_e.Queue.Jobs);
            Assert.Equal(JobState.Done, job.State);
            Assert.Contains(id, job.Title);
            Assert.Contains("Test", job.Title);
            Plan p = _e.Store.Get(id)!;
            Assert.Equal(PlanState.Done, p.State);
            Assert.All(p.Actions, a => Assert.Equal(ActionOutcome.Done, a.Outcome));
            Assert.Equal("Rechnung 1043", File.ReadAllText(_e.T.P("Ablage/Kopien/R-1043.pdf")));
            Assert.Equal("Rechnung 1044", File.ReadAllText(_e.T.P("Ablage/Belege-Kopie/2025/R-1044.pdf")));
            Assert.Equal("Rechnung 1044", File.ReadAllText(_e.T.P("Ablage/Belege/2025/R-1044.pdf")));
            Assert.False(Directory.Exists(_e.T.P("Archiv/Belege")));
            Assert.True(File.Exists(_e.T.P("Archiv/Neu.txt")));
            Assert.True(Directory.Exists(_e.T.P("Ablage/2025/Q1")));
            Assert.False(File.Exists(_e.T.P("Archiv/Weg.txt")));
            Assert.False(Directory.Exists(_e.T.P("Archiv/Ordner")));
            Assert.Equal(2, _e.BinCount);

            // eine Aktion im gemeinsamen Journal, Herkunft „MCP: Test“
            var open = _e.Journal.Recent().Where(x => !x.Undone).ToList();
            UndoAction action = Assert.Single(open).Action;
            Assert.Equal("MCP: Test", action.Origin);

            var undoQueue = new JobQueue(new AutoSkipPrompt(), TimeSpan.FromMilliseconds(50));
            var undo = new UndoJob(_e.Platform, _e.Journal, action);
            undoQueue.Enqueue(undo);
            await undo.Completion.WaitAsync(PlanEnv.Timeout, TestContext.Current.CancellationToken);
            Assert.True(undo.State == JobState.Done, string.Join(" | ", undo.Issues.Select(i => i.Message)));
            // Ausgangszustand (der Ersatz-Papierkorb hält die zurückgenommenen Kopien und Ordner – nichts endgültig gelöscht)
            Assert.Equal(before, _e.Snapshot());
        }

        [Fact]
        public async Task Execute_SourceChangedSinceProposal_Skipped()
        {
            string a = _e.T.File("Archiv/a.txt", "a", new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            _e.T.File("Archiv/b.txt", "b");
            var (id, _) = await _e.Propose(
                new { op = "move", from = "Archiv/a.txt", to = "Ablage/a.txt" },
                new { op = "copy", from = "Archiv/b.txt", to = "Ablage/b.txt" });
            File.WriteAllText(a, "geändert");
            await _e.ExecuteAll(id);
            Assert.Equal("geändert", File.ReadAllText(a));
            Assert.False(File.Exists(_e.T.P("Ablage/a.txt")));
            Assert.True(File.Exists(_e.T.P("Ablage/b.txt")));
            JsonObject p = await _e.GetPlan(id);
            Assert.Equal("partial", (string)p["state"]!);
            JsonObject first = Actions(p)[0];
            Assert.Equal("skipped", (string)first["outcome"]!);
            Assert.Equal("Seit dem Vorschlag geändert", (string)first["reason"]!);
        }

        [Fact]
        public async Task Execute_SourceSwappedForJunction_Skipped()
        {
            _e.T.Dir("Archiv/Belege");
            _e.T.File("Archiv/Belege/a.txt", "a");
            _e.T.File("Privat/geheim.txt", "geheim");
            var (id, _) = await _e.Propose(new { op = "copy", from = "Archiv/Belege", to = "Ablage/Belege" });
            Directory.Delete(_e.T.P("Archiv/Belege"), true);
            string? error = Junction(_e.T.P("Archiv/Belege"), _e.T.P("Privat"));
            Assert.True(error == null, error);
            try
            {
                await _e.ExecuteAll(id);
                Assert.False(Directory.Exists(_e.T.P("Ablage/Belege")));
                Plan p = _e.Store.Get(id)!;
                Assert.Equal(ActionOutcome.Skipped, p.Actions[0].Outcome);
                Assert.DoesNotContain(_e.T.Root, p.Actions[0].Reason!, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                Directory.Delete(_e.T.P("Archiv/Belege"), false);
            }
        }

        [Fact]
        public async Task Execute_ShareNowReadOnly_Skipped()
        {
            _e.T.File("Archiv/a.txt", "a");
            var (id, _) = await _e.Propose(new { op = "trash", path = "Archiv/a.txt" });
            _e.Settings.Shares[0].Access = McpAccess.Read;
            await _e.ExecuteAll(id);
            Assert.True(File.Exists(_e.T.P("Archiv/a.txt")));
            Assert.Equal(ActionOutcome.Skipped, _e.Store.Get(id)!.Actions[0].Outcome);
        }

        [Fact]
        public async Task Execute_TargetAppeared_SkippedNotOverwritten()
        {
            _e.T.File("Archiv/a.txt", "neu");
            _e.T.File("Archiv/b.txt", "b");
            _e.T.File("Archiv/c.txt", "c");
            var (id, _) = await _e.Propose(
                new { op = "copy", from = "Archiv/a.txt", to = "Ablage/a.txt" },
                new { op = "move", from = "Archiv/b.txt", to = "Ablage/b.txt" },
                new { op = "rename", from = "Archiv/c.txt", newName = "d.txt" },
                new { op = "mkdir", path = "Ablage/Neu" });
            _e.T.File("Ablage/a.txt", "fremd");
            _e.T.File("Ablage/b.txt", "fremd b");
            _e.T.File("Archiv/d.txt", "fremd d");
            _e.T.Dir("Ablage/Neu");
            await _e.ExecuteAll(id);
            Assert.Equal("fremd", File.ReadAllText(_e.T.P("Ablage/a.txt")));
            Assert.Equal("fremd b", File.ReadAllText(_e.T.P("Ablage/b.txt")));
            Assert.Equal("b", File.ReadAllText(_e.T.P("Archiv/b.txt")));
            Assert.Equal("fremd d", File.ReadAllText(_e.T.P("Archiv/d.txt")));
            Assert.Equal("c", File.ReadAllText(_e.T.P("Archiv/c.txt")));
            Plan p = _e.Store.Get(id)!;
            Assert.All(p.Actions, a => Assert.Equal(ActionOutcome.Skipped, a.Outcome));
            Assert.All(p.Actions, a => Assert.Equal("Ziel ist belegt – nichts überschrieben", a.Reason));
            Assert.Empty(TempTree.PartFiles(_e.T.Root));
            Assert.Null(_e.Journal.LatestOpen());
        }

        [Fact]
        public async Task Execute_ErrorsWithoutFullPaths()
        {
            _e.Dispose();
            FaultyFileSystem? faulty = null;
            _e = new PlanEnv(fs => faulty = new FaultyFileSystem(fs));
            _e.T.File("Archiv/a.txt", "a");
            _e.T.File("Archiv/b.txt", "b");
            var (id, _) = await _e.Propose(
                new { op = "copy", from = "Archiv/a.txt", to = "Ablage/a.txt" },
                new { op = "rename", from = "Archiv/b.txt", newName = "c.txt" });
            faulty!.BeforeCall = (method, path) =>
            {
                if (method is "OpenRead" or "Rename") throw new IOException("Der Zugriff auf den Pfad \"" + path + "\" wurde verweigert.");
            };
            await _e.ExecuteAll(id);
            JsonObject p = await _e.GetPlan(id);
            Assert.Equal("partial", (string)p["state"]!);
            Assert.All(Actions(p), a => Assert.Equal("failed", (string)a["outcome"]!));
            Assert.All(Actions(p), a => Assert.False(string.IsNullOrWhiteSpace((string?)a["reason"])));
            string json = p.ToJsonString();
            Assert.DoesNotContain(_e.T.Root, json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Path.GetTempPath().TrimEnd('\\'), json.Replace("\\\\", "\\"), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(":\\", json.Replace("\\\\", "\\"));
            Assert.True(File.Exists(_e.T.P("Archiv/b.txt")));
            Assert.False(File.Exists(_e.T.P("Ablage/a.txt")));
            Assert.Empty(TempTree.PartFiles(_e.T.Root));
        }

        [Fact]
        public async Task Execute_MoveAcrossVolumes_CopyThenTrash_Undoable()
        {
            _e.Dispose();
            _e = new PlanEnv(fs => new FaultyFileSystem(fs) { SameVolumeResult = false });
            _e.T.File("Archiv/a.txt", "a");
            _e.T.File("Archiv/Belege/b.txt", "b");
            string[] before = _e.Snapshot();
            var (id, _) = await _e.Propose(
                new { op = "move", from = "Archiv/a.txt", to = "Ablage/a.txt" },
                new { op = "move", from = "Archiv/Belege", to = "Ablage/Belege" });
            await _e.ExecuteAll(id);
            Assert.Equal(PlanState.Done, _e.Store.Get(id)!.State);
            Assert.Equal("a", File.ReadAllText(_e.T.P("Ablage/a.txt")));
            Assert.Equal("b", File.ReadAllText(_e.T.P("Ablage/Belege/b.txt")));
            Assert.False(File.Exists(_e.T.P("Archiv/a.txt")));
            Assert.False(Directory.Exists(_e.T.P("Archiv/Belege")));
            Assert.Equal(2, _e.BinCount);   // Quellen im Papierkorb, nicht endgültig gelöscht

            UndoAction action = _e.Journal.LatestOpen()!;
            var undo = new UndoJob(_e.Platform, _e.Journal, action);
            var q = new JobQueue(new AutoSkipPrompt(), TimeSpan.FromMilliseconds(50));
            q.Enqueue(undo);
            await undo.Completion.WaitAsync(PlanEnv.Timeout, TestContext.Current.CancellationToken);
            Assert.True(undo.State == JobState.Done, string.Join(" | ", undo.Issues.Select(i => i.Message)));
            Assert.Equal(before, _e.Snapshot());
        }

        [Fact]
        public async Task Execute_MoveAcrossVolumes_WithoutRecycleBin_Rejected()
        {
            _e.Dispose();
            _e = new PlanEnv(fs => new FaultyFileSystem(fs) { SameVolumeResult = false });
            _e.T.File("Archiv/a.txt", "a");
            _e.CanRecycle = false;
            ToolOutcome o = await _e.Call(PlanTools.ProposeFilePlan, new { actions = new[] { new { op = "move", from = "Archiv/a.txt", to = "Ablage/a.txt" } } });
            Assert.True(o.IsError);
            Assert.Contains("Kein Papierkorb", o.Result.ToJsonString());
        }

        // ---------- Fix-Runde 1: verschachtelte Freigaben, Dateiverknüpfungen ----------

        [Fact]
        public async Task ProposeFile_AncestorOfNestedShare_TrashMoveRename_Rejected()
        {
            _e.T.File("Archiv/Ablage/Steuer/a.txt", "steuer");
            _e.T.File("Archiv/Projekte/Neu/b.txt", "neu");
            _e.Settings.Shares.Add(new McpShare { Path = _e.T.P("Archiv/Ablage/Steuer"), Name = "Steuer", Access = McpAccess.Read });
            _e.Settings.Shares.Add(new McpShare { Path = _e.T.P("Archiv/Projekte/Neu"), Name = "Neu", Access = McpAccess.Propose });
            string[] before = _e.Snapshot();
            ToolOutcome o = await _e.Call(PlanTools.ProposeFilePlan, new
            {
                actions = new object[]
                {
                    new { op = "trash", path = "Archiv/Ablage" },
                    new { op = "move", from = "Archiv/Ablage", to = "Ablage/Weg" },
                    new { op = "rename", from = "Archiv/Ablage", newName = "Anders" },
                    new { op = "trash", path = "Archiv/Projekte" },
                    new { op = "move", from = "Archiv/Projekte", to = "Ablage/Projekte" },
                    new { op = "rename", from = "Archiv/Projekte", newName = "Alt" },
                    new { op = "trash", path = "Neu" },
                    new { op = "rename", from = "Archiv/Projekte/Neu", newName = "X" },
                    new { op = "move", from = "Archiv", to = "Ablage/Archiv" },
                },
            });
            Assert.True(o.IsError, o.Result.ToJsonString());
            JsonObject[] rejected = Rejected((JsonObject)o.Result);
            Assert.Equal(9, rejected.Length);
            Assert.All(rejected, x => Assert.False(string.IsNullOrWhiteSpace((string?)x["reason"])));
            Assert.Empty(_e.Store.Waiting());
            Assert.Equal(before, _e.Snapshot());
            Assert.Equal(0, _e.BinCount);
        }

        [Fact]
        public async Task Execute_NestedShareAddedAfterProposal_Skipped()
        {
            _e.T.File("Archiv/Ablage/Steuer/a.txt", "steuer");
            var (id, _) = await _e.Propose(new { op = "trash", path = "Archiv/Ablage" }, new { op = "move", from = "Archiv/Ablage", to = "Ablage/Weg" });
            _e.Settings.Shares.Add(new McpShare { Path = _e.T.P("Archiv/Ablage/Steuer"), Name = "Steuer", Access = McpAccess.Read });
            string[] before = _e.Snapshot();
            await _e.ExecuteAll(id);
            Assert.All(_e.Store.Get(id)!.Actions, a => Assert.Equal(ActionOutcome.Skipped, a.Outcome));
            Assert.Equal(before, _e.Snapshot());
            Assert.Equal(0, _e.BinCount);
        }

        /// <summary>Eine echte Dateiverknüpfung; ohne das Recht dazu wird der Test übersprungen.</summary>
        static void FileLink(string link, string target)
        {
            try
            {
                File.CreateSymbolicLink(link, target);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException)
            {
                Assert.Skip("Symbolische Verknüpfungen nicht erlaubt: " + e.GetType().Name);
            }
        }

        [Fact]
        public async Task Execute_FolderCopy_FileLinkInside_NotFollowed()
        {
            _e.T.File("Privat/geheim.txt", "geheim");
            _e.T.File("Archiv/Belege/a.txt", "a");
            string link = _e.T.P("Archiv/Belege/verweis.txt");
            FileLink(link, _e.T.P("Privat/geheim.txt"));
            try
            {
                var (id, _) = await _e.Propose(new { op = "copy", from = "Archiv/Belege", to = "Ablage/Belege" });
                await _e.ExecuteAll(id);
                Assert.Equal("a", File.ReadAllText(_e.T.P("Ablage/Belege/a.txt")));
                Assert.False(File.Exists(_e.T.P("Ablage/Belege/verweis.txt")));
                Assert.DoesNotContain(Directory.EnumerateFiles(_e.T.P("Ablage"), "*", SearchOption.AllDirectories), f => File.ReadAllText(f) == "geheim");
                PlanAction a = _e.Store.Get(id)!.Actions[0];
                Assert.Equal(ActionOutcome.Failed, a.Outcome);
                Assert.Contains("Verknüpfung", a.Reason);
            }
            finally
            {
                File.Delete(link);
            }
        }

        [Fact]
        public async Task Execute_FolderMoveAcrossVolumes_FileLinkInside_NotFollowed_SourceKept()
        {
            _e.Dispose();
            _e = new PlanEnv(fs => new FaultyFileSystem(fs) { SameVolumeResult = false });
            _e.T.File("Privat/geheim.txt", "geheim");
            _e.T.File("Archiv/Belege/a.txt", "a");
            string link = _e.T.P("Archiv/Belege/verweis.txt");
            FileLink(link, _e.T.P("Privat/geheim.txt"));
            try
            {
                var (id, _) = await _e.Propose(new { op = "move", from = "Archiv/Belege", to = "Ablage/Belege" });
                await _e.ExecuteAll(id);
                Assert.False(File.Exists(_e.T.P("Ablage/Belege/verweis.txt")));
                Assert.DoesNotContain(Directory.EnumerateFiles(_e.T.P("Ablage"), "*", SearchOption.AllDirectories), f => File.ReadAllText(f) == "geheim");
                Assert.True(File.Exists(_e.T.P("Archiv/Belege/a.txt")));   // Quelle bleibt
                Assert.NotNull(new FileInfo(link).LinkTarget);
                Assert.Equal(0, _e.BinCount);
                PlanAction a = _e.Store.Get(id)!.Actions[0];
                Assert.Equal(ActionOutcome.Failed, a.Outcome);
                Assert.Contains("Verknüpfung", a.Reason);
            }
            finally
            {
                File.Delete(link);
            }
        }

        [Fact]
        public async Task Execute_SameVolumeMoveAndRename_MoveLinkItself()
        {
            _e.T.File("Privat/geheim.txt", "geheim");
            _e.T.File("Archiv/Belege/a.txt", "a");
            _e.T.File("Archiv/Akten/b.txt", "b");
            string link1 = _e.T.P("Archiv/Belege/verweis.txt"), link2 = _e.T.P("Archiv/Akten/verweis.txt");
            FileLink(link1, _e.T.P("Privat/geheim.txt"));
            FileLink(link2, _e.T.P("Privat/geheim.txt"));
            string moved = _e.T.P("Ablage/Belege/verweis.txt"), renamed = _e.T.P("Archiv/Akten2/verweis.txt");
            try
            {
                var (id, _) = await _e.Propose(
                    new { op = "move", from = "Archiv/Belege", to = "Ablage/Belege" },
                    new { op = "rename", from = "Archiv/Akten", newName = "Akten2" });
                await _e.ExecuteAll(id);
                Assert.Equal(PlanState.Done, _e.Store.Get(id)!.State);
                Assert.NotNull(new FileInfo(moved).LinkTarget);      // die Verknüpfung selbst, keine Kopie ihres Ziels
                Assert.NotNull(new FileInfo(renamed).LinkTarget);
                Assert.Equal("geheim", File.ReadAllText(_e.T.P("Privat/geheim.txt")));
                Assert.Single(Directory.GetFiles(_e.T.P("Privat")));
            }
            finally
            {
                foreach (string l in new[] { link1, link2, moved, renamed })
                    if (new FileInfo(l).LinkTarget != null) File.Delete(l);
            }
        }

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
    }
}
