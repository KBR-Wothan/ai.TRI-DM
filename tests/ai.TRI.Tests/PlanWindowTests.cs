using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Aitri.Testing;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Umgebung des Planfensters: Einstellungsort des Test-Programms (Pläne, Verlauf, undo.jsonl, Übersichten), Freigaben „Archiv“ und „Ablage“
    /// (lesen und Pläne vorschlagen), Ersatz-Papierkorb, eigene Warteschlange ohne Rückfragen, verstellbare Uhr. Pläne werden vorgeschlagen wie
    /// über <c>propose_*</c> (prüfen, Stand festhalten, anlegen).
    /// </summary>
    [SupportedOSPlatform("windows")]
    sealed class PlanWinEnv : IDisposable
    {
        public TestEnv Env { get; } = new();
        public FakePlatform Platform { get; } = new();
        public McpSettings Settings { get; } = new() { Enabled = true };
        public TestClock Clock { get; } = new(DateTime.UtcNow);
        public JobQueue Queue { get; } = new(new AutoSkipPrompt(), TimeSpan.FromMilliseconds(50));
        public UndoJournal Journal { get; }
        public PlanStore Store { get; }
        public OverviewStore Overviews { get; }
        public List<IPlanActionKind> Kinds { get; }
        public PlanRunner Runner { get; private set; }
        public string Archiv { get; }
        public string Ablage { get; }
        public Overviews.Data? All { get; set; }

        /// <summary>Gesetzt: das Lesen der Belegdaten (Hintergrund) wartet darauf – wie eine große Datenbank.</summary>
        public ManualResetEventSlim? DataGate { get; set; }

        Overviews.Data? Data()
        {
            DataGate?.Wait(TimeSpan.FromSeconds(30));
            return All == null ? null : DocTools.SharedData(All, Settings);
        }
        readonly List<Window> _windows = [];

        public PlanWinEnv()
        {
            L.Init("de");
            Directory.CreateDirectory(Env.SettingsDir);
            Archiv = Env.Folder("Archiv", "a.txt", "b.txt", "alt.txt");
            Ablage = Env.Folder("Ablage");
            Platform.BinDir = Path.Combine(Env.Root, "Papierkorb");
            Settings.Shares.Add(new McpShare { Path = Archiv, Name = "Archiv", Access = McpAccess.Propose });
            Settings.Shares.Add(new McpShare { Path = Ablage, Name = "Ablage", Access = McpAccess.Propose });
            Journal = new UndoJournal(Env.SettingsDir);
            Store = new PlanStore(Env.SettingsDir, Clock, new McpHistory(Env.SettingsDir, () => Clock.UtcNow));
            Overviews = new OverviewStore(Env.SettingsDir, Platform.Shell);
            Kinds = [new FilePlanKind(Queue, Journal), new OverviewPlanKind()];
            Runner = new PlanRunner(Store, Kinds, Context);
        }

        public void AddKind(IPlanActionKind kind)
        {
            Kinds.Add(kind);
            Runner = new PlanRunner(Store, Kinds, Context);
        }

        public PlanContext Context() => new(new ShareGuard(Platform.Fs, Settings.Shares), Platform, Overviews, Settings);

        /// <summary>Wie das Werkzeug: jede Aktion prüfen und ihren Stand festhalten, dann den Plan anlegen.</summary>
        public Plan Propose(string client, params PlanAction[] actions)
        {
            PlanContext ctx = Context();
            foreach (PlanAction a in actions)
            {
                IPlanActionKind kind = Kinds.Single(k => k.Kind == a.Kind);
                Assert.Null(kind.Check(a, ctx));
                kind.Prepare(a, ctx);
            }
            return Store.Add(client, actions);
        }

        public static PlanAction File(string op, params (string Key, string Value)[] data)
        {
            var o = new JsonObject { ["op"] = op };
            foreach ((string k, string v) in data) o[k] = v;
            return new PlanAction { Kind = FilePlanKind.Name, Data = o };
        }

        /// <summary>Öffnet das Planfenster (wie der Infobereich) und wartet, bis es gelesen hat.</summary>
        public PlanWindow Open(string? select = null)
        {
            var w = new PlanWindow(Runner, Store, Context, Data, select);
            _windows.Add(w);
            w.Show();
            Pump.Until(() => w.Idle && w.Header.Length > 0);
            return w;
        }

        public void Dispose()
        {
            foreach (Window w in _windows)
                if (w.IsVisible) w.Close();
            Queue.Cancel(null);
            Env.Dispose();
            L.Init(L.Detect());
        }
    }

    /// <summary>Uhr zum Verstellen (Ablauf nach 24 h).</summary>
    sealed class TestClock(DateTime utc) : IClock
    {
        public DateTime UtcNow { get; set; } = utc;
        public TimeZoneInfo Zone => TimeZoneInfo.Utc;
        public Task Delay(TimeSpan t, CancellationToken ct) => Task.Delay(t, ct);
    }

    /// <summary>
    /// Das Planfenster im Infobereich (Konzept 5.6.5): Meldung bei einem neuen Plan, Liste der wartenden Pläne, Kopf, Zeilen mit Häkchen,
    /// Ausführen nur der angehakten, Ablehnen, Esc ohne Entscheidung, Sperre gegen ein frühes Enter, Vorschau eigener Übersichten, Fortschritt und
    /// Ergebnis je Aktion, Ablauf mit Hinweis, Bedienung allein mit der Tastatur, Rückgängig im Hauptfenster; ausgeführt wird nur, was gezeigt
    /// wurde.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class PlanWindowTests : IDisposable
    {
        readonly PlanWinEnv _e = new();

        public void Dispose() => _e.Dispose();

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
        {
            w.KeyPress(key, mods, physical, null);
            w.KeyRelease(key, mods, physical, null);
            Pump.Until(() => true);
        }

        /// <summary>Eine Taste, die das Fenster schließt: nur drücken (das Loslassen erreichte ein geschlossenes Fenster).</summary>
        static void PressClosing(Window w, Key key, PhysicalKey physical)
        {
            w.KeyPress(key, RawInputModifiers.None, physical, null);
            Pump.Until(() => true);
        }

        static void Click(Button b)
        {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => true);
        }

        static void Ready(PlanWindow w) => Pump.Until(() => w.AcceptsInput);

        static void Done(PlanWindow w) => Pump.Until(() => w.Idle && !w.Running && w.Status.StartsWith("Fertig", StringComparison.Ordinal), 30000);

        PlanAction Copy(string name, string to) => PlanWinEnv.File(FilePlanKind.Copy, ("from", "Archiv/" + name), ("to", "Ablage/" + to));

        // ---------- Meldung im Infobereich ----------

        [AvaloniaFact]
        public void PlanAdded_ShowsNotification_ClickOpensWindow()
        {
            var jobs = new JobStore(new SettingsPlace(_e.Env.SettingsDir, true, true, null));
            var host = new JobHost(jobs, [new FakeJobRunner()]);
            TrayMcp mcp = TrayMcp.ForTray(_e.Env.SettingsDir, _e.Platform, jobs);
            var tray = new TrayHost(jobs, host, _e.Env.SettingsDir, SystemClock.Instance, _ => { }, null, mcp);
            try
            {
                tray.Start(atLogon: false);
                Pump.Until(() => tray.Loaded);
                Assert.Null(tray.Notification);
                // „Pläne von KI-Programmen prüfen“ steht im Menü des Infobereichs (auch ohne Meldung erreichbar)
                Assert.Contains(tray.Icon.Menu!.Items.OfType<NativeMenuItem>(), i => i.Header == L.T("Pläne von KI-Programmen prüfen"));

                // ein KI-Programm schlägt vor (Thread des Pools, wie die MCP-Sitzung) – es gibt kein Hauptfenster
                Plan plan = Task.Run(() => mcp.Plans.Add("Claude Desktop",
                    [PlanWinEnv.File(FilePlanKind.Mkdir, ("path", "Archiv/Neu")), PlanWinEnv.File(FilePlanKind.Mkdir, ("path", "Archiv/Neu2"))])).GetAwaiter().GetResult();
                Pump.Until(() => tray.Notification is { IsVisible: true });
                NotificationWindow n = tray.Notification!;
                Assert.Equal(["Claude Desktop schlägt einen Plan vor (2 Aktionen)"], n.Lines);
                Assert.Contains("Plan", n.Hint);

                // Klick auf die Zeile: das Planfenster öffnet sich mit diesem Plan, die Meldung schließt
                Click(n.LineButtons[0]);
                Pump.Until(() => tray.Plans is { IsVisible: true } w && w.Idle && w.ShownPlanId == plan.Id);
                Assert.False(n.IsVisible);
                PlanWindow pw = tray.Plans!;
                Assert.Single(pw.PlanLines);
                Assert.Contains("Claude Desktop", pw.PlanLines[0]);
                Assert.Equal(PlanState.Waiting, Task.Run(() => mcp.Plans.Get(plan.Id)!.State).GetAwaiter().GetResult());   // geöffnet ist nicht entschieden

                // noch ein Plan, während das Fenster steht: Meldung und Liste, der gezeigte Plan bleibt
                Plan second = Task.Run(() => mcp.Plans.Add("Testclient", [PlanWinEnv.File(FilePlanKind.Mkdir, ("path", "Archiv/Drei"))])).GetAwaiter().GetResult();
                Pump.Until(() => tray.Notification is { IsVisible: true } && pw.PlanLines.Count == 2 && pw.Idle);
                Assert.Equal(plan.Id, pw.ShownPlanId);
                Assert.Contains("Testclient schlägt einen Plan vor (1 Aktionen)", tray.Notification!.Lines);
                Assert.NotEqual(second.Id, pw.ShownPlanId);

                // der Infobereich bleibt bedienbar: Menü öffnet kein zweites Fenster, sondern holt das stehende nach vorn
                tray.OpenPlans(null);
                Pump.Until(() => true);
                Assert.Same(pw, tray.Plans);
            }
            finally
            {
                tray.Dispose();
            }
            Assert.Null(tray.Plans);
        }

        // ---------- Fenster ----------

        [AvaloniaFact]
        public void Window_ListsWaitingPlans_HeaderOriginTimeCount()
        {
            Plan first = _e.Propose("Claude Desktop", Copy("a.txt", "a.txt"), PlanWinEnv.File(FilePlanKind.Mkdir, ("path", "Ablage/Neu")));
            _e.Clock.UtcNow = _e.Clock.UtcNow.AddMinutes(5);
            Plan second = _e.Propose("Testclient", PlanWinEnv.File(FilePlanKind.Trash, ("path", "Archiv/b.txt")));
            PlanWindow w = _e.Open();

            string t1 = Format.Date(first.CreatedUtc, Aitri.Controls.FileColumns.Culture), t2 = Format.Date(second.CreatedUtc, Aitri.Controls.FileColumns.Culture);
            Assert.Equal([$"Claude Desktop · {t1} · 2 Aktionen", $"Testclient · {t2} · 1 Aktionen"], w.PlanLines);
            Assert.Equal(first.Id, w.ShownPlanId);   // der älteste zuerst
            Assert.Equal($"von Claude Desktop · {t1} · 2 Aktionen", w.Header);
            Assert.Equal(2, w.Rows.Count);
            Assert.Equal("☑", w.Rows[0][0]);
            Assert.Equal("Kopieren", w.Rows[0][1]);
            Assert.Contains("a.txt", w.Rows[0][2]);
            Assert.Contains("→", w.Rows[0][2]);
            Assert.StartsWith("Archiv", w.Rows[0][2], StringComparison.Ordinal);
            Assert.Equal("Ordner anlegen", w.Rows[1][1]);
            Assert.Equal("_Ausführen (2)", w.ExecuteButton.Content);
            // nur Anzeigeschreibweise: nie der vollständige Pfad
            Assert.DoesNotContain(w.Rows, r => r.Any(c => c.Contains(_e.Env.Root, StringComparison.OrdinalIgnoreCase)));

            // der andere Plan über die Liste
            w.PlanList.SelectedIndex = 1;
            Pump.Until(() => w.Idle && w.ShownPlanId == second.Id);
            Assert.Equal($"von Testclient · {t2} · 1 Aktionen", w.Header);
            Assert.Equal("In den Papierkorb", w.Rows[0][1]);
            Assert.StartsWith("Archiv", w.Rows[0][2], StringComparison.Ordinal);
            Assert.EndsWith("b.txt", w.Rows[0][2], StringComparison.Ordinal);
            Assert.DoesNotContain("→", w.Rows[0][2]);
        }

        [AvaloniaFact]
        public void Window_Deselect_ExecuteOnlyChecked()
        {
            Plan plan = _e.Propose("Claude Desktop", Copy("a.txt", "a.txt"), Copy("b.txt", "b.txt"));
            PlanWindow w = _e.Open();
            Ready(w);
            w.ActionList.Focus();
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(1, w.CurrentRow);
            Press(w, Key.Space, PhysicalKey.Space);
            Assert.Equal([true, false], w.Checks);
            Assert.Equal("☐", w.Rows[1][0]);
            Assert.Equal("abgewählt", w.Rows[1][3]);
            Assert.Equal("_Ausführen (1)", w.ExecuteButton.Content);

            Press(w, Key.Enter, PhysicalKey.Enter);
            Done(w);
            Assert.True(File.Exists(Path.Combine(_e.Ablage, "a.txt")));
            Assert.False(File.Exists(Path.Combine(_e.Ablage, "b.txt")));
            Assert.Equal("ausgeführt", w.Rows[0][3]);
            Assert.Equal("abgewählt", w.Rows[1][3]);
            Assert.Contains("ausgeführt", w.Header);
            Plan stored = _e.Store.Get(plan.Id)!;
            Assert.Equal(PlanState.Done, stored.State);
            Assert.Equal([ActionOutcome.Done, ActionOutcome.Deselected], stored.Actions.Select(a => a.Outcome));
            Pump.Until(() => w.Idle && w.PlanLines.Count == 0);   // entschieden: nicht mehr in der Liste
            Assert.False(w.ExecuteButton.IsEnabled);
        }

        [AvaloniaFact]
        public void Window_Reject_NothingChanged()
        {
            Plan plan = _e.Propose("Claude Desktop", Copy("a.txt", "a.txt"));
            PlanWindow w = _e.Open();
            Ready(w);
            Click(w.RejectButton);
            Pump.Until(() => w.Idle && w.PlanLines.Count == 0 && w.ShownPlanId == null);
            Assert.Equal(PlanState.Rejected, _e.Store.Get(plan.Id)!.State);
            Assert.False(File.Exists(Path.Combine(_e.Ablage, "a.txt")));
            Assert.Contains("abgelehnt", w.Status);
            Assert.Equal("Keine Pläne warten auf Bestätigung.", w.Header);
            Assert.False(w.RejectButton.IsEnabled);
        }

        [AvaloniaFact]
        public void Window_EscKeepsPlanWaiting()
        {
            Plan plan = _e.Propose("Claude Desktop", Copy("a.txt", "a.txt"));
            PlanWindow w = _e.Open();
            Ready(w);
            PressClosing(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !w.IsVisible);
            Assert.Equal(PlanState.Waiting, _e.Store.Get(plan.Id)!.State);
            Assert.False(File.Exists(Path.Combine(_e.Ablage, "a.txt")));

            // wieder geöffnet: der Plan ist noch da
            PlanWindow again = _e.Open();
            Assert.Equal(plan.Id, again.ShownPlanId);
        }

        [AvaloniaFact]
        public void Window_InputGuard_EarlyEnterIgnored()
        {
            Plan plan = _e.Propose("Claude Desktop", Copy("a.txt", "a.txt"));
            PlanWindow w = _e.Open();
            Assert.False(w.AcceptsInput);   // eben erschienen
            Press(w, Key.Enter, PhysicalKey.Enter);
            Click(w.ExecuteButton);
            Assert.False(w.Running);
            Assert.Equal(PlanState.Waiting, _e.Store.Get(plan.Id)!.State);

            Ready(w);
            Assert.True(w.ExecuteButton.IsDefault);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Done(w);
            Assert.True(File.Exists(Path.Combine(_e.Ablage, "a.txt")));
        }

        [AvaloniaFact]
        public void Window_OverviewAction_PreviewTableAndDiff()
        {
            _e.Settings.DocsShared = true;
            _e.Settings.Clients.Add("Musterstadt");
            _e.Settings.OverviewsByMcp = true;
            DateTime t0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            DocRecord Bill(string sha, string client, string sender) => new(sha, Path.Combine("Archiv", sha + ".pdf"), client, "rechnung", sender, "2025-03-01", "",
                "person", "Belege", "ki", t0, t0, [new DocField { Name = "brutto", Value = "100,00", Certainty = Certainty.High, Page = 1 }], [], false);
            _e.All = new Overviews.Data([Bill("s1", "Musterstadt", "Stadtwerke Musterstadt"), Bill("s2", "Andere", "Geheim GmbH")], [], [], [], [], null);
            static OverviewDef Def(params string[] columns) => new()
            {
                Name = "Rechnungen", Description = "Rechnungen nach Datum", Types = ["rechnung"], Layout = OverviewLayout.List, Columns = columns.ToList(),
            };
            _e.Overviews.Save(Def("@datum", "@absender"), null, "Test", null);
            var change = new PlanAction
            {
                Kind = OverviewPlanKind.Name,
                Data = new JsonObject { ["op"] = "change", ["name"] = "Rechnungen", ["definition"] = JsonNode.Parse(OverviewStore.Serialize(Def("@datum", "@absender", "@betrag"))) },
            };
            _e.Propose("Claude Desktop", change, PlanWinEnv.File(FilePlanKind.Mkdir, ("path", "Ablage/Neu")));
            PlanWindow w = _e.Open();

            Assert.Equal("Übersicht ändern", w.Rows[0][1]);
            Assert.Contains("Rechnungen", w.Rows[0][2]);
            Assert.Equal(0, w.CurrentRow);
            ReportTable table = Assert.IsType<ReportTable>(w.PreviewTable);
            string cells = string.Join("|", table.Rows.SelectMany(r => r.Cells));
            Assert.Contains("Stadtwerke Musterstadt", cells);
            Assert.DoesNotContain("Geheim GmbH", cells);   // nur freigegebene Mandanten
            string[] cols = Assert.Single(w.DiffRows, d => d[0] == "Spalten");
            Assert.Contains("@absender", cols[1]);
            Assert.DoesNotContain("@betrag", cols[1]);
            Assert.Contains("@betrag", cols[2]);
            Assert.DoesNotContain(w.DiffRows, d => d[0] == "Name");

            // Dateiaktion: keine Vorschau
            w.ActionList.Focus();
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Assert.Null(w.PreviewTable);
            Assert.Empty(w.DiffRows);
        }

        /// <summary>Eine Aktionsart, die nach der ersten Aktion wartet – so lässt sich der Fortschritt mitten im Lauf sehen.</summary>
        sealed class GatedKind : IPlanActionKind
        {
            public readonly SemaphoreSlim Gate = new(0);
            public string Kind => "probe";
            public string? Check(PlanAction a, PlanContext ctx) => (string?)a.Data["value"] == "bad" ? "nicht erlaubt" : null;
            public PlanActionView Describe(PlanAction a, PlanContext ctx) => new(Kind, "Wert " + (string?)a.Data["value"], null, "probe");

            public async Task ExecuteAsync(Plan plan, IReadOnlyList<PlanAction> chosen, PlanContext ctx, CancellationToken ct)
            {
                chosen[0].Outcome = ActionOutcome.Done;
                await Gate.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(false);
                foreach (PlanAction a in chosen.Skip(1)) a.Outcome = ActionOutcome.Done;
            }
        }

        [AvaloniaFact]
        public void Window_ProgressAndResultPerAction()
        {
            var gated = new GatedKind();
            _e.AddKind(gated);
            static PlanAction Probe(string v) => new() { Kind = "probe", Data = new JsonObject { ["value"] = v } };
            Plan plan = _e.Store.Add("Claude Desktop", [Probe("eins"), Probe("zwei"), Probe("bad")]);
            PlanWindow w = _e.Open();
            Assert.Equal("Wert eins", w.Rows[0][2]);
            Ready(w);
            Press(w, Key.Enter, PhysicalKey.Enter);

            // mitten im Lauf: die erste ist erledigt, die zweite läuft, die dritte ist übersprungen (Prüfung vor dem Ausführen)
            Pump.Until(() => w.Rows[0][3] == "ausgeführt" && w.Rows[1][3] == "läuft …", 20000);
            Assert.True(w.Running);
            Assert.Equal("übersprungen: nicht erlaubt", w.Rows[2][3]);
            Assert.Contains("von 3 Aktionen erledigt", w.Status);
            Assert.False(w.ExecuteButton.IsEnabled);
            Assert.False(w.RejectButton.IsEnabled);

            gated.Gate.Release();
            Done(w);
            Assert.Equal(["ausgeführt", "ausgeführt", "übersprungen: nicht erlaubt"], w.Rows.Select(r => r[3]));
            Assert.Contains("teilweise ausgeführt", w.Header);
            Assert.Equal("Fertig: 2 ausgeführt, 1 übersprungen, 0 fehlgeschlagen.", w.Status);
            Assert.Equal(PlanState.Partial, _e.Store.Get(plan.Id)!.State);
        }


        /// <summary>
        /// Ein Plan mit 10.000 Aktionen: die Liste baut nur eine Seite Zeilen (UI-Thread), blättert mit der Tastatur über die Seiten, und das
        /// Neulesen alle 30 s baut bei unverändertem Plan keine Zeile neu (Cursor, Häkchen und Fokus bleiben).
        /// </summary>
        [AvaloniaFact]
        public void Window_10000Actions_OnePageOfRows_RefreshUnchangedBuildsNothing()
        {
            _e.AddKind(new GatedKind());
            var actions = Enumerable.Range(0, PlanStore.MaxActions).Select(i => new PlanAction { Kind = "probe", Data = new JsonObject { ["value"] = i.ToString() } }).ToList();
            Plan plan = _e.Store.Add("Claude Desktop", actions);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            PlanWindow w = _e.Open();
            Assert.Equal(plan.Id, w.ShownPlanId);
            Assert.Equal(PlanWindow.PageSize, w.Rows.Count);
            Assert.Equal(PlanWindow.PageSize, w.RowsBuilt);
            Assert.Equal(PlanWindow.PageSize, w.ActionList.Count);
            Assert.Contains("1 bis 200 von 10000", w.PageInfo);
            Assert.Equal("Quelle: Wert 0", w.Detail);
            Assert.True(sw.ElapsedMilliseconds < 20000, "Öffnen: " + sw.ElapsedMilliseconds + " ms");

            Ready(w);
            w.ActionList.Focus();
            // Ende: letzte Seite, Cursor auf der letzten Aktion; nur diese Seite wird gebaut
            Press(w, Key.End, PhysicalKey.End);
            Assert.Equal(9999, w.CurrentRow);
            Assert.Equal(PlanWindow.PageSize, w.Rows.Count);
            Assert.Equal(2 * PlanWindow.PageSize, w.RowsBuilt);
            Assert.Equal("Quelle: Wert 9999", w.Detail);
            Assert.Contains("9801 bis 10000 von 10000", w.PageInfo);
            Press(w, Key.Space, PhysicalKey.Space);
            Assert.False(w.Checks[9999]);
            Assert.Equal("☐", w.Rows[^1][0]);
            Assert.Equal("_Ausführen (9999)", w.ExecuteButton.Content);
            // ↑ innerhalb der Seite: nichts neu gebaut; über die Seitengrenze: die vorige Seite
            Press(w, Key.Up, PhysicalKey.ArrowUp);
            Assert.Equal(9998, w.CurrentRow);
            Assert.Equal(2 * PlanWindow.PageSize, w.RowsBuilt);
            for (int i = 0; i < 198; i++) Press(w, Key.Up, PhysicalKey.ArrowUp);
            Assert.Equal(9800, w.CurrentRow);
            Press(w, Key.Up, PhysicalKey.ArrowUp);
            Assert.Equal(9799, w.CurrentRow);
            Assert.Equal(3 * PlanWindow.PageSize, w.RowsBuilt);
            Assert.Equal("Wert 9799", w.Rows[^1][2]);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(9800, w.CurrentRow);
            Assert.Equal("Wert 9800", w.Rows[0][2]);
            Press(w, Key.Home, PhysicalKey.Home);
            Assert.Equal(0, w.CurrentRow);
            int built = w.RowsBuilt;

            // Neulesen bei unverändertem Plan (wie alle 30 s): keine neue Zeile, Cursor und Häkchen bleiben
            w.Reload(null);
            Pump.Until(() => w.Idle);
            w.Reload(null);
            Pump.Until(() => w.Idle);
            Assert.Equal(built, w.RowsBuilt);
            Assert.Equal(0, w.CurrentRow);
            Assert.False(w.Checks[9999]);
            Assert.Equal(plan.Id, w.ShownPlanId);
            Assert.True(w.AcceptsInput);   // die Sperre beginnt nicht neu
            Assert.Same(w.ActionList, w.FocusManager?.GetFocusedElement());
        }

        /// <summary>
        /// „Quelle → Ziel“ ist, was bestätigt wird: die Zelle bricht um statt abzuschneiden, „Ergebnis“ ist schmal, solange der Plan wartet,
        /// und unter der Liste stehen Quelle und Ziel der Aktion unter dem Cursor vollständig – allein mit der Tastatur erreichbar.
        /// </summary>
        [AvaloniaFact]
        public void Window_SourceTargetFull_DetailLineByKeyboard_ResultNarrowWhileWaiting()
        {
            const string longName = "Rechnung Musterstadt Stadtwerke Januar bis Dezember 2026 mit einem sehr langen Dateinamen R-1043.txt";
            Plan plan = _e.Propose("Claude Desktop", Copy("a.txt", longName), Copy("b.txt", "b.txt"));
            PlanWindow w = _e.Open();
            Assert.Equal(120, w.ResultColumnWidth);
            Assert.Equal("Archiv/a.txt → Ablage/" + longName, w.Rows[0][2]);
            var grid = Assert.IsType<Grid>(w.ActionList.RowContent(0));
            TextBlock what = grid.Children.OfType<TextBlock>().Single(t => Grid.GetColumn(t) == 2);
            Assert.Equal(Avalonia.Media.TextWrapping.Wrap, what.TextWrapping);
            Assert.Equal(Avalonia.Media.TextTrimming.None, what.TextTrimming);
            Assert.Equal("Quelle: Archiv/a.txt\nZiel: Ablage/" + longName, w.Detail);

            Ready(w);
            w.ActionList.Focus();
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal("Quelle: Archiv/b.txt\nZiel: Ablage/b.txt", w.Detail);
            Press(w, Key.Up, PhysicalKey.ArrowUp);
            Assert.Contains(longName, w.Detail);
            Assert.Equal("", w.PageInfo);   // nur eine Seite

            Press(w, Key.Enter, PhysicalKey.Enter);
            Done(w);
            Assert.Equal(260, w.ResultColumnWidth);   // jetzt mit Ergebnis
            Assert.Equal("ausgeführt", w.Rows[0][3]);
            Assert.True(File.Exists(Path.Combine(_e.Ablage, longName)));
            Assert.Equal(PlanState.Done, _e.Store.Get(plan.Id)!.State);
        }
        [AvaloniaFact]
        public void Window_ExpiredPlanRemovedWithHint()
        {
            Plan plan = _e.Propose("Claude Desktop", Copy("a.txt", "a.txt"));
            PlanWindow w = _e.Open();
            Assert.Equal(plan.Id, w.ShownPlanId);
            Assert.Equal("", w.Notice);

            _e.Clock.UtcNow = _e.Clock.UtcNow + PlanStore.Expiry + TimeSpan.FromMinutes(1);
            w.Reload(null);   // wie die regelmäßige Aktualisierung
            Pump.Until(() => w.Idle && w.PlanLines.Count == 0 && w.Notice.Length > 0);
            Assert.Contains("abgelaufen", w.Notice);
            Assert.Contains("Claude Desktop", w.Notice);
            Assert.Null(w.ShownPlanId);
            Assert.Equal("Keine Pläne warten auf Bestätigung.", w.Header);
            Assert.False(w.ExecuteButton.IsEnabled);
            Assert.Equal(PlanState.Expired, _e.Store.Get(plan.Id)!.State);
        }

        [AvaloniaFact]
        public void Window_PlanChangedSinceShown_NotExecuted()
        {
            Plan plan = _e.Propose("Claude Desktop", Copy("a.txt", "a.txt"));
            PlanWindow w = _e.Open();
            Ready(w);
            Assert.DoesNotContain("x.txt", w.Rows[0][2]);

            // die Plan-Datei ändert sich, nachdem das Fenster sie zeigt
            Plan changed = _e.Store.Get(plan.Id)!;
            PlanAction other = Copy("a.txt", "x.txt");
            _e.Kinds[0].Prepare(other, _e.Context());
            changed.Actions[0].Data = other.Data;
            _e.Store.Save(changed);

            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => w.Idle && !w.Running && w.Rows.Count == 1 && w.Rows[0][2].Contains("x.txt", StringComparison.Ordinal));
            Assert.Contains("geändert", w.Status);
            Assert.False(File.Exists(Path.Combine(_e.Ablage, "a.txt")));
            Assert.False(File.Exists(Path.Combine(_e.Ablage, "x.txt")));
            Assert.Equal(PlanState.Waiting, _e.Store.Get(plan.Id)!.State);
            Assert.False(w.AcceptsInput);   // neu gezeigt: wieder erst nach der Sperre

            // jetzt wird ausgeführt, was nun gezeigt ist
            Ready(w);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Done(w);
            Assert.True(File.Exists(Path.Combine(_e.Ablage, "x.txt")));
        }

        /// <summary>
        /// Ein anderer Plan ist gewählt, lädt aber noch (große Belegdaten für die Vorschau): bis er erscheint, entscheidet weder Enter noch
        /// „Ausführen“ noch „Ablehnen“ über den bisher gezeigten; danach beginnt die Sperre neu.
        /// </summary>
        [AvaloniaFact]
        public void Window_SwitchingPlans_NoDecisionUntilShown()
        {
            _e.Settings.DocsShared = true;
            _e.Settings.Clients.Add("Musterstadt");
            _e.Settings.OverviewsByMcp = true;
            _e.All = new Overviews.Data([], [], [], [], [], null);
            Plan a = _e.Propose("Claude Desktop", Copy("a.txt", "a.txt"));
            _e.Clock.UtcNow = _e.Clock.UtcNow.AddMinutes(1);
            var def = new OverviewDef { Name = "Neu", Types = ["rechnung"], Layout = OverviewLayout.List, Columns = ["@datum", "@absender"] };
            Plan b = _e.Propose("Testclient", new PlanAction
            {
                Kind = OverviewPlanKind.Name,
                Data = new JsonObject { ["op"] = "create", ["name"] = "Neu", ["definition"] = JsonNode.Parse(OverviewStore.Serialize(def)) },
            });
            PlanWindow w = _e.Open();
            Assert.Equal(a.Id, w.ShownPlanId);
            Ready(w);

            using var gate = new ManualResetEventSlim(false);
            _e.DataGate = gate;
            w.PlanList.SelectedIndex = 1;   // B gewählt – lädt
            Pump.Until(() => true);
            Assert.False(w.AcceptsInput);
            Assert.False(w.ExecuteButton.IsEnabled);
            Assert.False(w.RejectButton.IsEnabled);
            Assert.Equal("Plan wird geladen …", w.Header);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Click(w.ExecuteButton);
            Click(w.RejectButton);
            // ein Neulesen dazwischen (neuer Plan, Uhr) bleibt bei B
            w.Reload(null);
            Pump.Until(() => true);
            Assert.False(w.Running);
            Assert.Equal(PlanState.Waiting, _e.Store.Get(a.Id)!.State);
            Assert.Equal(PlanState.Waiting, _e.Store.Get(b.Id)!.State);
            Assert.False(File.Exists(Path.Combine(_e.Ablage, "a.txt")));

            gate.Set();
            Pump.Until(() => w.Idle && w.ShownPlanId == b.Id);
            Assert.False(w.AcceptsInput);   // B eben erschienen: die Sperre beginnt neu
            Assert.Equal("Übersicht anlegen", w.Rows[0][1]);
            Assert.Contains("Testclient", w.Header);
            Assert.True(w.ExecuteButton.IsEnabled);
            Ready(w);
            Assert.Equal(PlanState.Waiting, _e.Store.Get(a.Id)!.State);
            Assert.Equal(PlanState.Waiting, _e.Store.Get(b.Id)!.State);
        }

        [AvaloniaFact]
        public void Window_KeyboardOnly()
        {
            Plan first = _e.Propose("Claude Desktop", Copy("a.txt", "a.txt"));
            _e.Clock.UtcNow = _e.Clock.UtcNow.AddMinutes(1);
            Plan second = _e.Propose("Testclient", Copy("a.txt", "a2.txt"), Copy("b.txt", "b2.txt"), PlanWinEnv.File(FilePlanKind.Mkdir, ("path", "Ablage/Neu")));
            PlanWindow w = _e.Open();
            Pump.Until(() => w.FocusManager?.GetFocusedElement() == w.ActionList);

            // Umschalt+Tab: in die Liste der Pläne, ↓ zum zweiten, Tab zurück zu den Aktionen
            Press(w, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
            Pump.Until(() => w.FocusManager?.GetFocusedElement() is Control c && (c == w.PlanList || c.FindAncestorOfType<ListBox>() == w.PlanList));
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Pump.Until(() => w.Idle && w.ShownPlanId == second.Id);
            Press(w, Key.Tab, PhysicalKey.Tab);
            Pump.Until(() => w.FocusManager?.GetFocusedElement() == w.ActionList);

            Ready(w);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Press(w, Key.Space, PhysicalKey.Space);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Press(w, Key.Space, PhysicalKey.Space);
            Assert.Equal([true, false, false], w.Checks);
            Press(w, Key.A, PhysicalKey.A, RawInputModifiers.Control);
            Assert.Equal([true, true, true], w.Checks);
            Press(w, Key.Up, PhysicalKey.ArrowUp);
            Press(w, Key.Space, PhysicalKey.Space);
            Assert.Equal([true, false, true], w.Checks);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Done(w);
            Assert.True(File.Exists(Path.Combine(_e.Ablage, "a2.txt")));
            Assert.False(File.Exists(Path.Combine(_e.Ablage, "b2.txt")));
            Assert.True(Directory.Exists(Path.Combine(_e.Ablage, "Neu")));
            Assert.Equal(PlanState.Waiting, _e.Store.Get(first.Id)!.State);

            // Esc schließt
            PressClosing(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !w.IsVisible);
        }

        // ---------- Kleinpunkte 0.6.1 ----------

        /// <summary>Der Bildschirmleser hört je Zeile, ob die Aktion angehakt ist – und nach der Leertaste den neuen Stand.</summary>
        [AvaloniaFact]
        public void Window_RowName_SaysCheckedState()
        {
            _e.Propose("Claude Desktop", Copy("a.txt", "a.txt"), Copy("b.txt", "b.txt"));
            PlanWindow w = _e.Open();
            Ready(w);
            Assert.All(w.RowNames, n => Assert.StartsWith("angehakt, ", n, StringComparison.Ordinal));
            w.ActionList.Focus();
            Press(w, Key.Space, PhysicalKey.Space);                     // Zeile 0 ab
            Assert.Equal([false, true], w.Checks);
            Assert.StartsWith("nicht angehakt, ", w.RowNames[0], StringComparison.Ordinal);
            Assert.StartsWith("angehakt, ", w.RowNames[1], StringComparison.Ordinal);
            Press(w, Key.Space, PhysicalKey.Space);                     // wieder an
            Assert.StartsWith("angehakt, ", w.RowNames[0], StringComparison.Ordinal);
        }

        /// <summary>Ein unerwarteter Fehler beim Ausführen: Fehlermeldung statt „wird ausgeführt …“, die Knöpfe gehen wieder, der Plan wartet.</summary>
        [AvaloniaFact]
        public void Window_ExecuteUnexpectedError_StatusAndButtonsBack()
        {
            Plan plan = _e.Propose("Claude Desktop", Copy("a.txt", "a.txt"));
            PlanWindow w = _e.Open();
            Ready(w);
            w.ExecuteCall = (_, _, _) => Task.FromException(new NotSupportedException("unerwartet"));
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => !w.Running && w.Status == "unerwartet", 10000);
            Pump.Until(() => w.Idle && w.ExecuteButton.IsEnabled && w.RejectButton.IsEnabled, 10000);
            Assert.Equal(PlanState.Waiting, _e.Store.Get(plan.Id)!.State);
            Assert.False(File.Exists(Path.Combine(_e.Ablage, "a.txt")));
        }

        /// <summary>Solange „Ablehnen“ läuft, entscheidet weder Enter noch „Ausführen“ noch ein zweites „Ablehnen“.</summary>
        [AvaloniaFact]
        public void Window_RejectRunning_NoSecondDecision()
        {
            Plan plan = _e.Propose("Claude Desktop", Copy("a.txt", "a.txt"));
            PlanWindow w = _e.Open();
            Ready(w);
            using var gate = new ManualResetEventSlim(false);
            int executes = 0, rejects = 0;
            w.RejectCall = id =>
            {
                Interlocked.Increment(ref rejects);
                gate.Wait(TimeSpan.FromSeconds(30));
                _e.Runner.Reject(id);
            };
            w.ExecuteCall = (id, selected, fingerprint) =>
            {
                Interlocked.Increment(ref executes);
                return _e.Runner.ExecuteAsync(id, selected, CancellationToken.None, fingerprint);
            };

            Click(w.RejectButton);
            Pump.Until(() => Volatile.Read(ref rejects) == 1);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Click(w.ExecuteButton);
            Click(w.RejectButton);
            Pump.Until(() => true);
            Assert.Equal(0, Volatile.Read(ref executes));
            Assert.Equal(1, Volatile.Read(ref rejects));
            Assert.False(w.ExecuteButton.IsEnabled);
            Assert.False(w.RejectButton.IsEnabled);

            gate.Set();
            Pump.Until(() => w.Idle && w.ShownPlanId == null && w.PlanLines.Count == 0);
            Assert.Equal(PlanState.Rejected, _e.Store.Get(plan.Id)!.State);
            Assert.False(File.Exists(Path.Combine(_e.Ablage, "a.txt")));
            Assert.Equal(1, Volatile.Read(ref rejects));
        }

        /// <summary>Ein unerwarteter Fehler beim Ablehnen: sofort eine Fehlermeldung, die Knöpfe gehen wieder (nicht erst nach dem Neulesen alle 30 s).</summary>
        [AvaloniaFact]
        public void Window_RejectUnexpectedError_StatusAndButtonsBack()
        {
            Plan plan = _e.Propose("Claude Desktop", Copy("a.txt", "a.txt"));
            PlanWindow w = _e.Open();
            Ready(w);
            w.RejectCall = _ => throw new NotSupportedException("kaputt");
            Click(w.RejectButton);
            Pump.Until(() => w.Status == "kaputt", 5000);
            Pump.Until(() => w.Idle && w.ExecuteButton.IsEnabled && w.RejectButton.IsEnabled, 5000);   // weit unter den 30 s des Neulesens
            Assert.Equal(PlanState.Waiting, _e.Store.Get(plan.Id)!.State);
            Assert.Equal(plan.Id, w.ShownPlanId);
        }

        /// <summary>Ändern sich die Zeilen der Planliste (neuer Plan, Neulesen alle 30 s), bleibt der Tastaturfokus in der Liste.</summary>
        [AvaloniaFact]
        public void Window_PlanListFocusKept_WhenLinesChange()
        {
            Plan first = _e.Propose("Claude Desktop", Copy("a.txt", "a.txt"));
            _e.Clock.UtcNow = _e.Clock.UtcNow.AddMinutes(1);
            _e.Propose("Testclient", Copy("b.txt", "b.txt"));
            PlanWindow w = _e.Open();
            Pump.Until(() => w.FocusManager?.GetFocusedElement() == w.ActionList);
            Press(w, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
            bool InPlanList() => w.FocusManager?.GetFocusedElement() is Control c && (c == w.PlanList || c.FindAncestorOfType<ListBox>() == w.PlanList);
            Pump.Until(InPlanList);

            _e.Clock.UtcNow = _e.Clock.UtcNow.AddMinutes(1);
            _e.Propose("Dritter", Copy("alt.txt", "alt.txt"));
            w.Reload(null);
            Pump.Until(() => w.Idle && w.PlanLines.Count == 3);
            Pump.Until(() => true);
            Assert.True(InPlanList(), "Fokus nicht mehr in der Planliste");
            Assert.Equal(first.Id, w.ShownPlanId);
        }

        // ---------- Rückgängig im Hauptfenster ----------

        [AvaloniaFact]
        public void Execute_InTray_UndoInMainWindow()
        {
            Plan plan = _e.Propose("Claude Desktop", PlanWinEnv.File(FilePlanKind.RenameOp, ("from", "Archiv/alt.txt"), ("newName", "neu.txt")));
            PlanWindow w = _e.Open();
            Ready(w);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Done(w);
            Assert.True(File.Exists(Path.Combine(_e.Archiv, "neu.txt")));
            Assert.False(File.Exists(Path.Combine(_e.Archiv, "alt.txt")));
            w.Close();

            // das Hauptfenster desselben Einstellungsorts: Strg+Z nimmt die Umbenennung des Plans zurück (eine Aktion, Herkunft „MCP: …“)
            _e.Env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            _e.Env.Session(_e.Archiv, _e.Archiv);
            AppRuntime rt = _e.Env.Start(_e.Platform);
            MainWindow main = App.CreateMainWindow(rt);
            main.Show();
            try
            {
                Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
                Pump.Loaded(rt);
                UndoAction act = rt.Services.Undo!.LatestOpen()!;
                Assert.Equal("MCP: Claude Desktop", act.Origin);

                Press(main, Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
                OverlayHost overlays = main.FindControl<OverlayHost>("Overlays")!;
                UndoConfirmDialog? dlg = null;
                Pump.Until(() => (dlg = overlays.Current as UndoConfirmDialog) != null && dlg.AcceptsInput);
                Press(main, Key.Enter, PhysicalKey.Enter);
                Pump.Until(() => File.Exists(Path.Combine(_e.Archiv, "alt.txt")) && !File.Exists(Path.Combine(_e.Archiv, "neu.txt")), 20000);
                Pump.Until(() => rt.Services.Undo!.LatestOpen() == null);
            }
            finally
            {
                main.Close();
            }
        }
    }
}
