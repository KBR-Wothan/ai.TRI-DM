using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Core.Tests;
using Aitri.Platform.Windows;
using Xunit;

namespace Aitri.Mcp.Tests
{
    /// <summary>
    /// Umgebung der Plan-Tests: echter Temp-Ordner mit den Freigaben „Archiv“ und „Ablage“ (lesen und Pläne vorschlagen), „Nur“ (nur lesen) und
    /// dem nicht freigegebenen Ordner „Privat“; Einstellungsort (Pläne, Verlauf, undo.jsonl, Übersichten) daneben; Ersatz-Papierkorb (verschiebt
    /// in einen Ordner außerhalb der Freigaben und holt von dort zurück); eigene Warteschlange mit <see cref="AutoSkipPrompt"/>; stehende Uhr.
    /// </summary>
    internal sealed class PlanEnv : IDisposable
    {
        public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

        public TempTree T { get; } = new("aitri-mcpplan-");
        public McpSettings Settings { get; } = new() { Enabled = true };
        public IFileSystem Fs { get; }
        public StubShell Shell { get; }
        public IPlatform Platform { get; }
        public FakeClock Clock { get; } = new(new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc));
        public JobQueue Queue { get; } = new(new AutoSkipPrompt(), TimeSpan.FromMilliseconds(50));
        public UndoJournal Journal { get; }
        public McpHistory History { get; }
        public PlanStore Store { get; }
        public OverviewStore Overviews { get; }
        public List<IPlanActionKind> Kinds { get; }
        public PlanRunner Runner { get; }

        /// <summary>Papierkorb: Originalpfad → Ablage im Ordner „Papierkorb“ (außerhalb der Freigaben).</summary>
        readonly List<(string Original, string Kept)> _bin = [];

        public bool CanRecycle { get; set; } = true;

        public string SettingsDir => T.P("Einstellungen");

        public PlanEnv(Func<IFileSystem, IFileSystem>? wrap = null)
        {
            L.Init("de");
            T.Dir("Einstellungen");
            T.Dir("Archiv");
            T.Dir("Ablage");
            T.Dir("Nur");
            T.Dir("Privat");
            T.Dir("Papierkorb");
            IFileSystem win = new WinFileSystem();
            Fs = wrap?.Invoke(win) ?? win;
            Shell = new StubShell(new WinShell())
            {
                CanRecycleFunc = _ => CanRecycle,
                RecycleFunc = Recycle,
                RestoreFunc = Restore,
                CanRestoreFunc = (p, _) => { lock (_bin) return _bin.Any(b => Same(b.Original, p)); },
            };
            Platform = new TestPlatform(Fs, Shell);
            Settings.Shares.Add(new McpShare { Path = T.P("Archiv"), Name = "Archiv", Access = McpAccess.Propose });
            Settings.Shares.Add(new McpShare { Path = T.P("Ablage"), Name = "Ablage", Access = McpAccess.Propose });
            Settings.Shares.Add(new McpShare { Path = T.P("Nur"), Name = "Nur", Access = McpAccess.Read });
            Journal = new UndoJournal(SettingsDir);
            History = new McpHistory(SettingsDir, () => Clock.UtcNow);
            Store = new PlanStore(SettingsDir, Clock, History);
            Overviews = new OverviewStore(SettingsDir, Shell);
            Kinds = [new FilePlanKind(Queue, Journal), new OverviewPlanKind()];
            Runner = new PlanRunner(Store, Kinds, Context);
        }

        static bool Same(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

        IReadOnlyList<RecycleFailure> Recycle(IReadOnlyList<string> paths)
        {
            foreach (string p in paths)
            {
                string kept = Path.Combine(T.P("Papierkorb"), Guid.NewGuid().ToString("N"));
                if (File.Exists(p)) File.Move(p, kept);
                else if (Directory.Exists(p)) Directory.Move(p, kept);
                else continue;
                lock (_bin) _bin.Add((p, kept));
            }
            return [];
        }

        RecycleFailure? Restore(string original, DateTime after)
        {
            (string Original, string Kept) b;
            lock (_bin)
            {
                int i = _bin.FindIndex(x => Same(x.Original, original));
                if (i < 0) return new RecycleFailure(original, FsError.NotFound, "nicht im Papierkorb");
                b = _bin[i];
                if (File.Exists(original) || Directory.Exists(original)) return new RecycleFailure(original, FsError.AlreadyExists, "belegt");
                _bin.RemoveAt(i);
            }
            if (File.Exists(b.Kept)) File.Move(b.Kept, original);
            else Directory.Move(b.Kept, original);
            return null;
        }

        public int BinCount { get { lock (_bin) return _bin.Count; } }

        public PlanContext Context() => new(new ShareGuard(Fs, Settings.Shares), Platform, Overviews, Settings);

        public IReadOnlyList<IMcpTool> Tools() => PlanTools.Create(Store, Kinds, Context);

        public async Task<ToolOutcome> Call(string tool, object args, string client = "Test")
        {
            using JsonDocument d = JsonDocument.Parse(JsonSerializer.Serialize(args));
            ToolOutcome o = await Tools().Single(t => t.Name == tool).CallAsync(d.RootElement.Clone(),
                new McpCall(client, Settings, TestContext.Current.CancellationToken));
            Assert.NotNull(o.Result);
            Assert.NotNull(o.Log);
            return o;
        }

        public async Task<JsonObject> Ok(string tool, object args)
        {
            ToolOutcome o = await Call(tool, args);
            Assert.False(o.IsError, o.Result.ToJsonString());
            return Assert.IsType<JsonObject>(o.Result);
        }

        /// <summary>Schlägt einen Dateiplan vor; die Antwort muss einen Plan enthalten.</summary>
        public async Task<(string Id, JsonObject Result)> Propose(params object[] actions)
        {
            JsonObject r = await Ok(PlanTools.ProposeFilePlan, new { actions });
            return ((string)r["plan"]!, r);
        }

        public Task<JsonObject> GetPlan(string id) => Ok(PlanTools.GetPlan, new { plan = id });

        public Task Execute(string id, params int[] selected)
            => Runner.ExecuteAsync(id, new HashSet<int>(selected), TestContext.Current.CancellationToken).WaitAsync(Timeout, TestContext.Current.CancellationToken);

        public Task ExecuteAll(string id)
            => Execute(id, Enumerable.Range(0, Store.Get(id)!.Actions.Count).ToArray());

        /// <summary>Alles unter den Freigaben und „Privat“: relativer Pfad, Größe, Inhalt (SHA-256) und Änderungszeit.</summary>
        public string[] Snapshot()
        {
            var list = new List<string>();
            foreach (string top in new[] { "Archiv", "Ablage", "Nur", "Privat" })
            {
                string root = T.P(top);
                foreach (string p in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories))
                {
                    string rel = Path.GetRelativePath(T.Root, p);
                    if (File.Exists(p))
                        list.Add(rel + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p))) + ":"
                            + File.GetLastWriteTimeUtc(p).Ticks);
                    else list.Add(rel + "/:" + Directory.GetLastWriteTimeUtc(p).Ticks);
                }
            }
            list.Sort(StringComparer.Ordinal);
            return list.ToArray();
        }

        public void Dispose()
        {
            Queue.Cancel(null);
            T.Dispose();
        }
    }

    /// <summary>
    /// Die Plan-Werkzeuge über alle Arten: <c>get_plan</c>, Erweiterbarkeit der Aktionsarten (Konzept 5.6.6) und der Verlauf der Entscheidungen.
    /// </summary>
    public sealed class PlanToolsTests : IDisposable
    {
        readonly PlanEnv _e = new();

        public void Dispose() => _e.Dispose();

        [Fact]
        public async Task GetPlan_UnknownId_NotFound()
        {
            foreach (string id in new[] { "P-ABCDEF", "P-222222", "..\\mcp", "P-ABC", "p-abcdef/../x", "" })
            {
                ToolOutcome o = await _e.Call(PlanTools.GetPlan, new { plan = id });
                Assert.True(o.IsError);
                Assert.Contains("nicht gefunden", o.Result.ToJsonString(), StringComparison.OrdinalIgnoreCase);
                Assert.Equal(McpLogEntry.Denied, o.Log.Result);
            }
        }

        [Fact]
        public async Task GetPlan_ReportsStateClientAndActions()
        {
            _e.T.File("Archiv/R-1043.pdf", "Rechnung");
            var (id, proposed) = await _e.Propose(new { op = "copy", from = "Archiv/R-1043.pdf", to = "Ablage/R-1043.pdf" });
            Assert.Equal("waiting", (string)proposed["state"]!);
            Assert.Matches("^P-[23456789ABCDEFGHJKMNPQRSTUVWXYZ]{6}$", id);
            JsonObject p = await _e.GetPlan(id);
            Assert.Equal(id, (string)p["plan"]!);
            Assert.Equal("waiting", (string)p["state"]!);
            Assert.Equal("Test", (string)p["client"]!);
            Assert.NotNull(p["created"]);
            JsonObject a = Assert.IsType<JsonObject>(Assert.Single((JsonArray)p["actions"]!));
            Assert.Equal(0, (int)a["index"]!);
            Assert.Equal("file", (string)a["kind"]!);
            Assert.Equal("copy", (string)a["op"]!);
            Assert.Equal("Archiv/R-1043.pdf", (string)a["source"]!);
            Assert.Equal("Ablage/R-1043.pdf", (string)a["target"]!);
            Assert.Equal("pending", (string)a["outcome"]!);
            Assert.DoesNotContain(_e.T.Root, p.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task ProposeFile_Over10000_Refused()
        {
            var actions = Enumerable.Range(0, PlanStore.MaxActions + 1).Select(i => new { op = "mkdir", path = "Archiv/N" + i }).ToArray();
            ToolOutcome o = await _e.Call(PlanTools.ProposeFilePlan, new { actions });
            Assert.True(o.IsError);
            Assert.Contains("10", o.Result.ToJsonString());
            Assert.Empty(_e.Store.Waiting());
            Assert.False(Directory.Exists(Path.Combine(_e.SettingsDir, PlanStore.Folder)) && Directory.EnumerateFiles(Path.Combine(_e.SettingsDir, PlanStore.Folder)).Any());
        }


        [Fact]
        public async Task Propose_TooManyWaitingPlans_ToolError_NoNewPlan()
        {
            for (int i = 0; i < PlanStore.MaxWaitingPerClient; i++) await _e.Propose(new { op = "mkdir", path = "Archiv/N" + i });
            ToolOutcome o = await _e.Call(PlanTools.ProposeFilePlan, new { actions = new[] { new { op = "mkdir", path = "Archiv/Zuviel" } } });
            Assert.True(o.IsError);
            Assert.Equal("Zu viele offene Pläne – erst in ai.TRI entscheiden.", o.Result.GetValue<string>());
            Assert.Equal(McpLogEntry.Denied, o.Log.Result);
            Assert.Equal(PlanStore.MaxWaitingPerClient, _e.Store.Waiting().Count);
        }

        [Fact]
        public async Task GetPlan_AtTheCap_StillAnswers_WaitingAndFinished()
        {
            (string done, _) = await _e.Propose(new { op = "mkdir", path = "Archiv/Fertig" });
            await _e.ExecuteAll(done);
            Assert.Equal("done", (string)(await _e.GetPlan(done))["state"]!);
            string waiting = "";
            for (int i = 0; i < PlanStore.MaxWaitingPerClient; i++) (waiting, _) = await _e.Propose(new { op = "mkdir", path = "Archiv/N" + i });
            Assert.True(_e.Store.LimitReached("Test"));

            // der Stand bleibt lesbar: sonst sähe das Programm nie, dass entschieden wurde
            Assert.Equal("waiting", (string)(await _e.GetPlan(waiting))["state"]!);
            JsonObject d = await _e.GetPlan(done);
            Assert.Equal("done", (string)d["state"]!);
            Assert.Equal("done", (string)((JsonArray)d["actions"]!)[0]!["outcome"]!);
            // auch ein anderes Programm, das selbst an keiner Grenze steht
            ToolOutcome other = await _e.Call(PlanTools.GetPlan, new { plan = waiting }, client: "Anderes");
            Assert.False(other.IsError, other.Result.ToJsonString());
        }

        /// <summary>Reicht an ein Werkzeug durch und merkt sich die zuletzt laufende Ausführung (läuft nach der Zeitgrenze weiter).</summary>
        sealed class Watched(IMcpTool inner) : IMcpTool
        {
            public string Name => inner.Name;
            public string Description => inner.Description;
            public JsonObject InputSchema => inner.InputSchema;
            public bool NeedsDocs => inner.NeedsDocs;
            public bool Changes => inner.Changes;
            public Task<ToolOutcome>? Last;

            public Task<ToolOutcome> CallAsync(JsonElement args, McpCall call)
            {
                Task<ToolOutcome> t = Task.Run(() => inner.CallAsync(args, call));
                Last = t;
                return t;
            }
        }

        [Fact]
        public async Task Propose_TimedOut_ThenShareReturns_NoPlanWritten()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            FaultyFileSystem? faulty = null;
            using var e = new PlanEnv(fs => faulty = new FaultyFileSystem(fs));
            using var hangs = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            faulty!.BeforeCall = (_, p) =>
            {
                if (!p.Contains("Haengt", StringComparison.Ordinal) || release.IsSet) return;
                hangs.Set();
                release.Wait(TimeSpan.FromSeconds(60));   // eine Netzfreigabe, die erst nach der Zeitgrenze zurückkommt
            };
            var propose = new Watched(e.Tools().Single(t => t.Name == PlanTools.ProposeFilePlan));
            var clock = new FakeClock(new DateTime(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc)) { HoldDelays = true };
            using var host = new TestHost(propose);
            using McpTestClient c = McpTestClient.ForSession(host, clock);
            await c.InitializeAsync(ct: ct);

            int id = c.NextId();
            var actions = new JsonArray(
                new JsonObject { ["op"] = "mkdir", ["path"] = "Archiv/Haengt" },
                new JsonObject { ["op"] = "mkdir", ["path"] = "Archiv/Danach" });
            await c.SendLineAsync(McpTestClient.Request(id, "tools/call",
                new JsonObject { ["name"] = PlanTools.ProposeFilePlan, ["arguments"] = new JsonObject { ["actions"] = actions } }));
            Assert.True(hangs.Wait(PlanEnv.Timeout, ct), "die Prüfung hängt");
            await Until.True(() => clock.Waiting(McpProtocol.ProposeTimeout) == 1, "die Zeitgrenze läuft");
            clock.Advance(McpProtocol.ProposeTimeout);
            JsonElement r = await c.WaitForAsync(x => McpTestClient.IsResponseTo(x, id), ct);
            Assert.True(McpTestClient.IsToolError(r));

            release.Set();   // die Freigabe ist wieder da: der abgebrochene Vorschlag darf trotzdem keinen Plan anlegen
            Task<ToolOutcome> late = propose.Last!;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => late.WaitAsync(PlanEnv.Timeout, ct));
            Assert.Empty(e.Store.Waiting());
            string dir = Path.Combine(e.SettingsDir, PlanStore.Folder);
            Assert.False(Directory.Exists(dir) && Directory.EnumerateFiles(dir).Any());
        }

        /// <summary>Eine Testart „dummy“: Prüfung, Anzeige und Ausführung laufen über die Schnittstelle, ohne dass PlanRunner sie kennt.</summary>
        sealed class DummyKind : IPlanActionKind
        {
            public string Kind => "dummy";
            public List<string> Executed { get; } = [];
            public int Checks;

            public string? Check(PlanAction a, PlanContext ctx)
            {
                Interlocked.Increment(ref Checks);
                return (string?)a.Data["value"] == "bad" ? "schlecht" : null;
            }

            public PlanActionView Describe(PlanAction a, PlanContext ctx) => new(Kind, "Wert " + (string?)a.Data["value"], null, "Probe");

            public Task ExecuteAsync(Plan plan, IReadOnlyList<PlanAction> chosen, PlanContext ctx, CancellationToken ct)
            {
                foreach (PlanAction a in chosen)
                {
                    Executed.Add((string)a.Data["value"]!);
                    a.Outcome = ActionOutcome.Done;
                }
                return Task.CompletedTask;
            }
        }

        [Fact]
        public async Task PlanKinds_AreExtensible()
        {
            var dummy = new DummyKind();
            _e.Kinds.Add(dummy);
            var runner = new PlanRunner(_e.Store, _e.Kinds, _e.Context);
            Plan plan = _e.Store.Add("Test", [
                new PlanAction { Kind = "dummy", Data = new JsonObject { ["value"] = "eins" } },
                new PlanAction { Kind = "dummy", Data = new JsonObject { ["value"] = "bad" } },
                new PlanAction { Kind = "dummy", Data = new JsonObject { ["value"] = "drei" } },
            ]);
            await runner.ExecuteAsync(plan.Id, new HashSet<int> { 0, 1 }, TestContext.Current.CancellationToken);
            Assert.Equal(["eins"], dummy.Executed);
            Assert.True(dummy.Checks >= 2);
            JsonObject p = await _e.GetPlan(plan.Id);
            Assert.Equal("partial", (string)p["state"]!);
            var actions = ((JsonArray)p["actions"]!).Select(n => (JsonObject)n!).ToArray();
            Assert.Equal("dummy", (string)actions[0]["kind"]!);
            Assert.Equal("Wert eins", (string)actions[0]["source"]!);
            Assert.Equal(["done", "skipped", "deselected"], actions.Select(a => (string)a["outcome"]!));
            Assert.Equal("schlecht", (string)actions[1]["reason"]!);
        }

        [Fact]
        public async Task Execute_UnknownKind_FailsWithoutRunning()
        {
            Plan plan = _e.Store.Add("Test", [new PlanAction { Kind = "unbekannt", Data = new JsonObject() }]);
            await _e.Execute(plan.Id, 0);
            Plan done = _e.Store.Get(plan.Id)!;
            Assert.Equal(PlanState.Partial, done.State);
            Assert.Equal(ActionOutcome.Failed, done.Actions[0].Outcome);
        }

        [Fact]
        public async Task Execute_OnlyWaitingPlans()
        {
            _e.T.File("Archiv/a.txt", "a");
            var (id, _) = await _e.Propose(new { op = "copy", from = "Archiv/a.txt", to = "Ablage/a.txt" });
            _e.Runner.Reject(id);
            await Assert.ThrowsAsync<InvalidOperationException>(() => _e.Execute(id, 0));
            Assert.False(File.Exists(_e.T.P("Ablage/a.txt")));
            await Assert.ThrowsAsync<InvalidOperationException>(() => _e.Execute("P-ZZZZZZ", 0));
        }

        /// <summary>Das Planfenster gibt den Fingerabdruck des gezeigten Plans mit: hat sich die Plan-Datei seither geändert, geschieht nichts.</summary>
        [Fact]
        public async Task Execute_ChangedSinceShown_Refused()
        {
            _e.T.File("Archiv/a.txt", "a");
            var (id, _) = await _e.Propose(new { op = "copy", from = "Archiv/a.txt", to = "Ablage/a.txt" });
            string shown = PlanStore.Fingerprint(_e.Store.Get(id)!);
            Assert.Equal(shown, PlanStore.Fingerprint(_e.Store.Get(id)!));   // stabil

            Plan changed = _e.Store.Get(id)!;
            changed.Actions[0].Data["to"] = "Ablage/b.txt";
            _e.Store.Save(changed);
            Assert.NotEqual(shown, PlanStore.Fingerprint(_e.Store.Get(id)!));
            var e = await Assert.ThrowsAsync<InvalidOperationException>(() => _e.Runner.ExecuteAsync(id, new HashSet<int> { 0 }, TestContext.Current.CancellationToken, shown));
            Assert.Contains("geändert", e.Message);
            Assert.Equal(PlanState.Waiting, _e.Store.Get(id)!.State);
            Assert.False(File.Exists(_e.T.P("Ablage/a.txt")));
            Assert.False(File.Exists(_e.T.P("Ablage/b.txt")));

            // Auswahl und Ergebnis zählen nicht zum Fingerabdruck; mit dem aktuellen läuft er
            string now = PlanStore.Fingerprint(_e.Store.Get(id)!);
            changed = _e.Store.Get(id)!;
            changed.Actions[0].Selected = false;
            _e.Store.Save(changed);
            Assert.Equal(now, PlanStore.Fingerprint(_e.Store.Get(id)!));
            await _e.Runner.ExecuteAsync(id, new HashSet<int> { 0 }, TestContext.Current.CancellationToken, now).WaitAsync(PlanEnv.Timeout, TestContext.Current.CancellationToken);
            Assert.NotEqual(PlanState.Waiting, _e.Store.Get(id)!.State);
        }

        [Fact]
        public async Task Decisions_Logged()
        {
            _e.T.File("Archiv/a.txt", "a");
            _e.T.File("Archiv/b.txt", "b");
            _e.T.File("Archiv/c.txt", "c");
            ToolOutcome proposed = await _e.Call(PlanTools.ProposeFilePlan, new { actions = new[] { new { op = "copy", from = "Archiv/a.txt", to = "Ablage/a.txt" } } });
            string done = (string)proposed.Result["plan"]!;
            Assert.Equal(done, proposed.Log.Plan);
            Assert.Equal(PlanRunner.Proposed, proposed.Log.Decision);
            Assert.Contains("Ablage/a.txt", proposed.Log.Paths);
            var (rejected, _) = await _e.Propose(new { op = "copy", from = "Archiv/b.txt", to = "Ablage/b.txt" });
            var (expired, _) = await _e.Propose(new { op = "copy", from = "Archiv/c.txt", to = "Ablage/c.txt" });
            await _e.ExecuteAll(done);
            _e.Runner.Reject(rejected);
            _e.Clock.Advance(PlanStore.Expiry + TimeSpan.FromMinutes(1));
            Assert.Equal(PlanState.Expired, _e.Store.Get(expired)!.State);

            IReadOnlyList<McpLogEntry> log = _e.History.Read(DateTime.MinValue, DateTime.MaxValue, null, null);
            Assert.Contains(log, e => e.Plan == done && e.Decision == PlanRunner.Executed && e.Client == "Test");
            Assert.Contains(log, e => e.Plan == done && e.Decision == "done");
            Assert.Contains(log, e => e.Plan == rejected && e.Decision == PlanRunner.Rejected);
            Assert.Contains(log, e => e.Plan == expired && e.Decision == "expired");
            // ohne Inhalte und ohne vollständige Pfade
            Assert.All(log, e => Assert.All(e.Paths, p => Assert.DoesNotContain(_e.T.Root, p, StringComparison.OrdinalIgnoreCase)));
        }
    }
}
