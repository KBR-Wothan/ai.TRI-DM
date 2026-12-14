using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Aitri.Core.Tests;
using Xunit;

namespace Aitri.Mcp.Tests
{
    /// <summary>Der Speicher der Pläne im Einstellungsort: Nummern, Speichern und Lesen, Ablauf nach 24 h und beim Neustart des Infobereichs.</summary>
    public sealed class PlanStoreTests : IDisposable
    {
        readonly TempTree _t = new("aitri-mcpplans-");
        readonly FakeClock _clock = new(new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc));

        public PlanStoreTests() => L.Init("de");

        public void Dispose() => _t.Dispose();

        static PlanAction Action(string value) => new() { Kind = "file", Data = new JsonObject { ["op"] = "mkdir", ["path"] = value } };

        [Fact]
        public void Add_Get_RoundTrip_InSettingsFolder()
        {
            var store = new PlanStore(_t.Root, _clock);
            Plan? added = null;
            store.Added += p => added = p;
            Plan p = store.Add("Claude Desktop", [Action("Archiv/Neu"), Action("Archiv/Ä ö")]);
            Assert.Same(p, added);
            Assert.Matches("^P-[23456789ABCDEFGHJKMNPQRSTUVWXYZ]{6}$", p.Id);
            Assert.True(File.Exists(Path.Combine(_t.Root, PlanStore.Folder, p.Id + ".json")));

            Plan read = new PlanStore(_t.Root, _clock).Get(p.Id)!;
            Assert.Equal("Claude Desktop", read.Client);
            Assert.Equal(PlanState.Waiting, read.State);
            Assert.Equal(_clock.UtcNow, read.CreatedUtc);
            Assert.Equal(["Archiv/Neu", "Archiv/Ä ö"], read.Actions.Select(a => (string)a.Data["path"]!));
            Assert.All(read.Actions, a => Assert.True(a.Selected));
            Assert.All(read.Actions, a => Assert.Equal(ActionOutcome.Pending, a.Outcome));

            read.State = PlanState.Partial;
            read.Actions[1].Outcome = ActionOutcome.Skipped;
            read.Actions[1].Reason = "Grund";
            store.Save(read);
            Plan again = store.Get(p.Id)!;
            Assert.Equal(PlanState.Partial, again.State);
            Assert.Equal(ActionOutcome.Skipped, again.Actions[1].Outcome);
            Assert.Equal("Grund", again.Actions[1].Reason);
        }

        [Fact]
        public void Ids_Unique_AndInvalidIdsNeverTouchFiles()
        {
            var store = new PlanStore(_t.Root, _clock);
            var ids = Enumerable.Range(0, 200).Select(_ => store.Add("T", [Action("a")]).Id).ToList();
            Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            File.WriteAllText(_t.P("geheim.json"), "{}");
            foreach (string bad in new[] { "..\\geheim", "../geheim", "P-ABCDE", "P-ABCDEF0", "P-ABCDE1", "P-abcdef", "", "P-ABC/EF" })
                Assert.Null(store.Get(bad));
        }

        [Fact]
        public void Add_EmptyOrTooMany_Refused()
        {
            var store = new PlanStore(_t.Root, _clock);
            Assert.Throws<ArgumentException>(() => store.Add("T", []));
            Assert.Throws<ArgumentException>(() => store.Add("T", Enumerable.Range(0, PlanStore.MaxActions + 1).Select(i => Action("a" + i)).ToList()));
            Assert.Empty(store.Waiting());
        }

        [Fact]
        public void Plan_ExpiresAfter24h()
        {
            var store = new PlanStore(_t.Root, _clock);
            Plan p = store.Add("T", [Action("a")]);
            _clock.Advance(PlanStore.Expiry - TimeSpan.FromSeconds(1));
            Assert.Equal(PlanState.Waiting, store.Get(p.Id)!.State);
            Assert.Single(store.Waiting());
            _clock.Advance(TimeSpan.FromSeconds(2));
            Assert.Empty(store.Waiting());
            Assert.Equal(PlanState.Expired, store.Get(p.Id)!.State);
            // auch gespeichert
            Assert.Equal(PlanState.Expired, new PlanStore(_t.Root, _clock).Get(p.Id)!.State);
        }

        [Fact]
        public void Plan_TrayRestart_WaitingBecomesExpired()
        {
            var store = new PlanStore(_t.Root, _clock);
            Plan waiting = store.Add("T", [Action("a")]);
            Plan done = store.Add("T", [Action("b")]);
            done.State = PlanState.Done;
            done.Actions[0].Outcome = ActionOutcome.Done;
            store.Save(done);
            Plan running = store.Add("T", [Action("c")]);
            running.State = PlanState.Running;
            store.Save(running);

            var restarted = new PlanStore(_t.Root, _clock);
            restarted.ExpireAllWaiting();
            Assert.Equal(PlanState.Expired, restarted.Get(waiting.Id)!.State);
            Assert.Equal(PlanState.Done, restarted.Get(done.Id)!.State);
            Plan wasRunning = restarted.Get(running.Id)!;
            Assert.Equal(PlanState.Partial, wasRunning.State);
            Assert.Equal(ActionOutcome.Failed, wasRunning.Actions[0].Outcome);
            Assert.Empty(restarted.Waiting());
        }

        [Fact]
        public void BrokenFiles_Skipped()
        {
            var store = new PlanStore(_t.Root, _clock);
            Plan ok = store.Add("T", [Action("a")]);
            Directory.CreateDirectory(Path.Combine(_t.Root, PlanStore.Folder));
            File.WriteAllText(Path.Combine(_t.Root, PlanStore.Folder, "P-ABCDEF.json"), "{ kaputt");
            Assert.Null(store.Get("P-ABCDEF"));
            Assert.Equal([ok.Id], store.Waiting().Select(p => p.Id));
            store.ExpireAllWaiting();
            Assert.Equal("{ kaputt", File.ReadAllText(Path.Combine(_t.Root, PlanStore.Folder, "P-ABCDEF.json")));
        }
    }
}
