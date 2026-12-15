using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Aitri.Testing;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Einstellungen „KI-Programme (MCP)“, Claude-Desktop-Eintrag und MCP-Verlauf (Konzept 5.6.1, 5.6.7; Task 17) durch das echte Hauptfenster.
    /// Claude Desktop nur in Temp-Ordnern (<see cref="TestEnv.AppDataDir"/>), die exe ein Temp-Pfad – nie die echte Konfiguration, kein Start
    /// eines KI-Programms. Texte auf Deutsch.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class McpSettingsUiTests : IDisposable
    {
        const string Sentence = "Was ein KI-Programm über ai.TRI liest, geht an den Anbieter dieses Programms (bei Claude Desktop an Anthropic); ai.TRI selbst sendet dabei nichts.";

        readonly TestEnv _env = new();

        public McpSettingsUiTests() => L.Init("de");

        public void Dispose()
        {
            L.Init(L.Detect());
            _env.Dispose();
        }

        string Exe => Path.Combine(_env.Root, "programm", "ai.TRI.exe");

        string ClaudeFile => Path.Combine(_env.AppDataDir, "Claude", ClaudeDesktopConfig.FileName);

        /// <summary>Startet das Hauptfenster (Deutsch, Ersatz-Plattform, exe im Temp-Ordner); wartet auf die Start-Hooks, außer <paramref name="waitStart"/> ist false.</summary>
        (MainWindow W, AppRuntime Rt) Open(McpSettings? mcp = null, string? exe = null, bool waitStart = true, string? folder = null)
        {
            _env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            if (mcp != null) _env.Store.Save(McpSettings.FileName, mcp);
            string dir = folder ?? _env.Folder("Archiv", "R-1043.pdf");
            _env.Session(dir, dir);
            AppRuntime rt = _env.Start(new FakePlatform());
            rt.ExePath = exe ?? Exe;
            MainWindow w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            if (waitStart) Pump.Until(() => w.StartJobs?.IsCompleted == true);
            return (w, rt);
        }

        static OverlayHost Overlays(Window w) => w.FindControl<OverlayHost>("Overlays")!;

        static T WaitForOverlay<T>(Window w) where T : Overlay
        {
            T? o = null;
            Pump.Until(() => (o = Overlays(w).Current as T) != null);
            return o!;
        }

        static void WaitClosed(Window w) => Pump.Until(() => Overlays(w).Current == null);

        static McpSettingsWindow OpenMcp(MainWindow w)
        {
            w.Execute(McpCommands.SettingsId);
            McpSettingsWindow m = WaitForOverlay<McpSettingsWindow>(w);
            WaitReady(m);
            return m;
        }

        static void WaitReady(McpSettingsWindow m)
            => Pump.Until(() => m.IsReady && m.ClaudeLoading.IsCompleted && m.ClientsLoading.IsCompleted && m.Working.IsCompleted);

        static void Click(Button b)
        {
            Assert.True(b.IsEffectivelyEnabled, "Knopf gesperrt: " + b.Content);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => true);
        }

        static void Press(TopLevel w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None, string? symbol = null)
        {
            w.KeyPress(key, mods, physical, symbol);
            w.KeyRelease(key, mods, physical, symbol);
            Pump.Until(() => true);
        }

        static void Alt(TopLevel w, Key key, PhysicalKey physical, string symbol) => Press(w, key, physical, RawInputModifiers.Alt, symbol);

        static ConfirmDialog WaitForConfirm(Window owner)
        {
            ConfirmDialog? d = null;
            Pump.Until(() => (d = owner.OwnedWindows.OfType<ConfirmDialog>().FirstOrDefault(x => x.IsVisible)) != null);
            return d!;
        }

        static void Answer(ConfirmDialog d, bool yes)
        {
            (yes ? d.YesButton : d.NoButton).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => !d.IsVisible);
        }

        static bool AnyDialog(Window owner) => owner.OwnedWindows.Any(x => x.IsVisible);

        /// <summary>mcp.json, sobald kein Speichern mehr läuft (wie das Programm sie liest).</summary>
        McpSettings Saved(AppRuntime rt)
        {
            Pump.Until(() => rt.Saver.Pending == 0);
            return McpSettings.Load(_env.SettingsDir);
        }

        void WriteClaude(string text, bool bom = false)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ClaudeFile)!);
            byte[] body = Encoding.UTF8.GetBytes(text);
            File.WriteAllBytes(ClaudeFile, bom ? [0xEF, 0xBB, 0xBF, .. body] : body);
        }

        string[] Backups() => Directory.Exists(Path.GetDirectoryName(ClaudeFile))
            ? Directory.GetFiles(Path.GetDirectoryName(ClaudeFile)!, ClaudeDesktopConfig.FileName + ".ai.TRI-*.bak") : [];

        // ---- Einstellungsfenster ----

        /// <summary>Die Gruppe „KI-Programme (MCP)“ im Einstellungsfenster: über die Suche gefunden (auch über die Zeile, z. B. „Claude“); der Knopf öffnet die Überlagerung.</summary>
        [AvaloniaFact]
        public void Settings_McpGroup_FoundBySearch_OpensWindow()
        {
            var (w, _) = Open();
            w.Execute("app.settings");
            SettingsWindow s = WaitForOverlay<SettingsWindow>(w);
            Assert.True(s.GroupVisible(McpCommands.SettingsGroup));
            Assert.Equal("KI-Programme (MCP)", s.GroupHeader(McpCommands.SettingsGroup));
            s.SearchBox.Text = "claude";
            Pump.Until(() => true);
            Assert.Equal(["mcp"], s.VisibleOptions);
            s.SearchBox.Text = "freigegebene ordner";
            Pump.Until(() => true);
            Assert.Equal(["mcp"], s.VisibleOptions);
            s.SearchBox.Text = "KI-Programme";
            Pump.Until(() => true);
            Assert.Contains("mcp", s.VisibleOptions);

            Click(s.McpButton);
            McpSettingsWindow m = WaitForOverlay<McpSettingsWindow>(w);
            WaitReady(m);
            Assert.False(m.EnableBox.IsChecked);   // Vorgabe: aus
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);

            // die Gruppe direkt (F19) öffnet die Überlagerung
            _ = w.Host.ShowSettingsAsync(McpCommands.SettingsGroup);
            WaitReady(WaitForOverlay<McpSettingsWindow>(w));
            w.Close();
        }

        /// <summary>Beim ersten Einschalten der Satz (Abbrechen: bleibt aus, nichts gespeichert); danach nie wieder.</summary>
        [AvaloniaFact]
        public void Enable_FirstTime_ExplainsOnce()
        {
            var (w, rt) = Open();
            McpSettingsWindow m = OpenMcp(w);

            m.EnableBox.IsChecked = true;
            ConfirmDialog d = WaitForConfirm(w);
            Assert.Equal(Sentence, d.Message);
            Answer(d, yes: false);
            Assert.False(m.EnableBox.IsChecked);
            Assert.False(File.Exists(Path.Combine(_env.SettingsDir, McpSettings.FileName)));

            m.EnableBox.IsChecked = true;
            Answer(WaitForConfirm(w), yes: true);
            Pump.Until(() => m.Working.IsCompleted);
            McpSettings saved = Saved(rt);
            Assert.True(saved.Enabled);
            Assert.True(saved.Explained);

            m.EnableBox.IsChecked = false;
            Pump.Until(() => m.Working.IsCompleted);
            Assert.False(AnyDialog(w));
            Assert.False(Saved(rt).Enabled);
            m.EnableBox.IsChecked = true;
            Pump.Until(() => m.Working.IsCompleted);
            Assert.False(AnyDialog(w));
            Assert.True(Saved(rt).Enabled);

            // auch in einem neuen Fenster: kein Satz mehr
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            m = OpenMcp(w);
            Assert.True(m.EnableBox.IsChecked);
            m.EnableBox.IsChecked = false;
            m.EnableBox.IsChecked = true;
            Pump.Until(() => m.Working.IsCompleted);
            Assert.False(AnyDialog(w));
            w.Close();
        }

        /// <summary>„Aktuellen Ordner hinzufügen“: Vorgabe „nur lesen“, umstellbar auf „lesen und Pläne vorschlagen“; doppelt nicht; Listen-Tab nicht.</summary>
        [AvaloniaFact]
        public void Shares_AddCurrentFolder_DefaultReadOnly_SwitchToPropose()
        {
            string archiv = _env.Folder("Archiv", "R-1043.pdf");
            var (w, rt) = Open(folder: archiv);
            McpSettingsWindow m = OpenMcp(w);
            Assert.Empty(m.ShareTexts);   // Vorgabe leer

            Click(m.AddCurrentButton);
            McpSettings saved = Saved(rt);
            McpShare share = Assert.Single(saved.Shares);
            Assert.Equal(archiv, share.Path);
            Assert.Equal(McpAccess.Read, share.Access);
            Assert.Equal([archiv + "  ·  nur lesen"], m.ShareTexts);
            Assert.Equal(0, m.AccessBox.SelectedIndex);

            m.AccessBox.SelectedIndex = 1;
            Pump.Until(() => true);
            Assert.Equal(McpAccess.Propose, Assert.Single(Saved(rt).Shares).Access);
            Assert.Equal([archiv + "  ·  lesen und Pläne vorschlagen"], m.ShareTexts);

            // derselbe Ordner noch einmal: bleibt einer
            Click(m.AddCurrentButton);
            Assert.Single(Saved(rt).Shares);
            Assert.Contains("schon freigegeben", m.StatusText, StringComparison.Ordinal);

            // im Listen-Tab gibt es keinen Ordner zum Freigeben
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            PanelTab tab = rt.Ws.Active.Active;
            _ = tab.ShowListAsync(new TestListSource("Suche: rech", archiv, []));
            Pump.Until(() => tab.State == LoadState.Idle && tab.IsList);
            m = OpenMcp(w);
            Click(m.AddCurrentButton);
            Assert.Contains("Liste oder ein zip", m.StatusText, StringComparison.Ordinal);
            Assert.Single(Saved(rt).Shares);

            // Entf in der Liste entfernt
            m.SharesList.Focus();
            m.SharesList.SelectedIndex = 0;
            Press(w, Key.Delete, PhysicalKey.Delete);
            Assert.Empty(Saved(rt).Shares);
            Assert.Empty(m.ShareTexts);
            w.Close();
        }

        /// <summary>Belegdaten: Mandanten aus der Datenbank als Häkchenliste (im Hintergrund), Vorgabe keiner; wählbar erst mit „Belegdaten freigeben“.</summary>
        [AvaloniaFact]
        public void Docs_ClientsChecklist_DefaultNone()
        {
            Directory.CreateDirectory(_env.SettingsDir);
            var store = new DocStore(_env.SettingsDir);
            string a = _env.Folder("Belege", "R-1043.pdf", "R-1044.pdf");
            store.Save(new string('a', 64), Path.Combine(a, "R-1043.pdf"), new DocData { Type = "Rechnung", Client = "Musterstadt GmbH" }, null, "Eingang");
            store.Save(new string('b', 64), Path.Combine(a, "R-1044.pdf"), new DocData { Type = "Rechnung", Client = "Privat" }, null, "Eingang");
            var (w, rt) = Open();
            McpSettingsWindow m = OpenMcp(w);

            Assert.Equal(["Musterstadt GmbH", "Privat"], m.ClientBoxes.Select(c => (string)c.Content!));
            Assert.All(m.ClientBoxes, c => Assert.False(c.IsChecked));
            Assert.All(m.ClientBoxes, c => Assert.False(c.IsEnabled));   // erst mit „Belegdaten freigeben“
            Assert.False(m.DocsBox.IsChecked);
            Assert.True(m.OverviewsBox.IsChecked);   // Vorgabe an

            m.DocsBox.IsChecked = true;
            Pump.Until(() => m.ClientBoxes.All(c => c.IsEnabled));
            McpSettings saved = Saved(rt);
            Assert.True(saved.DocsShared);
            Assert.Empty(saved.Clients);
            Assert.False(saved.DocsVisible);   // ohne Mandant sieht ein KI-Programm nichts

            m.ClientBoxes.Single(c => (string)c.Content! == "Privat").IsChecked = true;
            saved = Saved(rt);
            Assert.Equal(["Privat"], saved.Clients);
            Assert.True(saved.DocsVisible);

            m.OverviewsBox.IsChecked = false;
            Assert.False(Saved(rt).OverviewsByMcp);
            w.Close();
        }

        // ---- Claude Desktop ----

        /// <summary>Eintragen: Rückfrage nennt die Datei (Nein: nichts geschrieben); Ja: Sicherungskopie, BOM und andere Einträge bleiben.</summary>
        [AvaloniaFact]
        public void Register_AsksNamesFile_BackupWritten_OthersKept()
        {
            const string json = "{\n  \"globalShortcut\": \"Ctrl+Space\",\n  \"mcpServers\": { \"notes\": { \"command\": \"notes.exe\", \"args\": [] } }\n}";
            WriteClaude(json, bom: true);
            byte[] original = File.ReadAllBytes(ClaudeFile);
            var (w, _) = Open();
            McpSettingsWindow m = OpenMcp(w);
            Assert.Equal(ClaudeEntryState.Missing, m.ClaudeState);
            Assert.Contains(ClaudeFile, m.ClaudeStateText, StringComparison.Ordinal);
            Assert.False(m.SnippetVisible);
            Assert.False(m.UnregisterButton.IsEffectivelyEnabled);

            Click(m.RegisterButton);
            ConfirmDialog d = WaitForConfirm(w);
            Assert.Contains(ClaudeFile, d.Message, StringComparison.Ordinal);
            Answer(d, yes: false);
            Pump.Until(() => m.Working.IsCompleted);
            Assert.Equal(original, File.ReadAllBytes(ClaudeFile));
            Assert.Empty(Backups());

            Click(m.RegisterButton);
            Answer(WaitForConfirm(w), yes: true);
            Pump.Until(() => m.Working.IsCompleted && m.ClaudeLoading.IsCompleted && m.ClaudeState == ClaudeEntryState.Current);
            string backup = Assert.Single(Backups());
            Assert.Equal(original, File.ReadAllBytes(backup));
            Assert.Contains("Sicherungskopie: " + backup, m.StatusText, StringComparison.Ordinal);
            byte[] now = File.ReadAllBytes(ClaudeFile);
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, now.Take(3));
            JsonObject root = JsonNode.Parse(Encoding.UTF8.GetString(now, 3, now.Length - 3))!.AsObject();
            Assert.Equal("Ctrl+Space", (string?)root["globalShortcut"]);
            Assert.Equal(["notes", "ai.TRI"], root["mcpServers"]!.AsObject().Select(p => p.Key));
            Assert.Equal(Exe, (string?)root["mcpServers"]!["ai.TRI"]!["command"]);
            Assert.True(m.UnregisterButton.IsEffectivelyEnabled);
            Assert.False(m.RegisterButton.IsEffectivelyEnabled);   // schon aktuell
            w.Close();
        }

        /// <summary>Nicht streng lesbar (Kommentar) oder nicht gefunden: der Text zum Einfügen steht da, nichts wird geschrieben oder angelegt.</summary>
        [AvaloniaFact]
        public void Register_Unreadable_ShowsSnippet_NothingWritten()
        {
            // nicht gefunden: kein Ordner von Claude Desktop
            var (w, _) = Open();
            McpSettingsWindow m = OpenMcp(w);
            Assert.Null(m.ClaudeState);
            Assert.Equal("Claude Desktop wurde nicht gefunden.", m.ClaudeStateText);
            Assert.True(m.SnippetVisible);
            Assert.Equal(ClaudeDesktopConfig.Snippet(Exe), m.SnippetText);
            Assert.Equal(ClaudeDesktopConfig.ClaudeCodeLine(Exe), m.CodeLineText);
            Click(m.RegisterButton);
            Pump.Until(() => m.Working.IsCompleted);
            Assert.False(AnyDialog(w));
            Assert.False(Directory.Exists(Path.GetDirectoryName(ClaudeFile)));
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);

            // Kommentar: kein streng gültiges JSON
            WriteClaude("{\n  // von Hand\n  \"mcpServers\": {}\n}");
            byte[] original = File.ReadAllBytes(ClaudeFile);
            m = OpenMcp(w);
            Assert.Equal(ClaudeEntryState.Unreadable, m.ClaudeState);
            Assert.True(m.SnippetVisible);
            Assert.Contains("von Hand", m.SnippetHintText, StringComparison.Ordinal);
            Click(m.RegisterButton);
            Pump.Until(() => m.Working.IsCompleted);
            Assert.False(AnyDialog(w));
            Assert.Contains("nichts geschrieben", m.StatusText, StringComparison.Ordinal);
            Assert.Equal(original, File.ReadAllBytes(ClaudeFile));
            Assert.Empty(Backups());
            w.Close();
        }

        /// <summary>Ein unerwarteter Fehler beim Schreiben: Fehlermeldung, die Knöpfe gehen wieder (nicht dauerhaft gesperrt), nichts geschrieben.</summary>
        [AvaloniaFact]
        public void WriteClaude_UnexpectedError_ButtonsFreeAgain()
        {
            WriteClaude("{}");
            var (w, _) = Open();
            McpSettingsWindow m = OpenMcp(w);
            Assert.True(m.RegisterButton.IsEffectivelyEnabled);
            Task t = m.WriteClaudeForTestAsync(_ => throw new InvalidOperationException("kaputt"));
            Pump.Until(() => t.IsCompleted);
            Pump.Until(() => m.ClaudeLoading.IsCompleted);
            Assert.True(m.RegisterButton.IsEffectivelyEnabled);
            Assert.Contains("kaputt", m.StatusText, StringComparison.Ordinal);
            Assert.Equal("{}", File.ReadAllText(ClaudeFile));
            Assert.Empty(Backups());
            w.Close();
        }

        /// <summary>Austragen: Rückfrage nennt die Datei; nur der eigene Eintrag geht, mit Sicherungskopie.</summary>
        [AvaloniaFact]
        public void Unregister_RemovesOnlyOwn()
        {
            WriteClaude(ClaudeDesktopConfig.WithEntry("{ \"mcpServers\": { \"notes\": { \"command\": \"notes.exe\" } }, \"x\": 1 }", Exe)!);
            var (w, _) = Open();
            McpSettingsWindow m = OpenMcp(w);
            Assert.Equal(ClaudeEntryState.Current, m.ClaudeState);

            Click(m.UnregisterButton);
            ConfirmDialog d = WaitForConfirm(w);
            Assert.Contains(ClaudeFile, d.Message, StringComparison.Ordinal);
            Answer(d, yes: true);
            Pump.Until(() => m.Working.IsCompleted && m.ClaudeLoading.IsCompleted && m.ClaudeState == ClaudeEntryState.Missing);
            JsonObject root = JsonNode.Parse(File.ReadAllText(ClaudeFile))!.AsObject();
            Assert.Equal(1, (int)root["x"]!);
            Assert.Equal(["notes"], root["mcpServers"]!.AsObject().Select(p => p.Key));
            Assert.Single(Backups());
            w.Close();
        }

        /// <summary>Gespeichert wird mcp.json (atomar, ohne Reste); der Infobereich liest sie bei der nächsten Anfrage neu.</summary>
        [AvaloniaFact]
        public void Save_WritesMcpJson_TrayReadsNextCall()
        {
            string archiv = _env.Folder("Archiv", "R-1043.pdf");
            var (w, rt) = Open(folder: archiv);
            using var tray = new TrayMcp(_env.SettingsDir);
            Assert.False(tray.LoadSettings().Enabled);

            McpSettingsWindow m = OpenMcp(w);
            m.EnableBox.IsChecked = true;
            Answer(WaitForConfirm(w), yes: true);
            Pump.Until(() => m.Working.IsCompleted);
            Saved(rt);
            Assert.True(tray.LoadSettings().Enabled);

            Click(m.AddCurrentButton);
            Saved(rt);
            McpSettings seen = tray.LoadSettings();
            Assert.Equal(archiv, Assert.Single(seen.Shares).Path);
            Assert.Empty(Directory.GetFiles(_env.SettingsDir, "*.tmp"));
            w.Close();
        }

        /// <summary>
        /// Start-Hook (im Hintergrund, das Fenster ist schon da): nur mit erlaubtem Server und veraltetem Eintrag eine Frage; Nein → für diese exe
        /// nie wieder; eine andere exe fragt wieder, Ja korrigiert (Sicherungskopie, andere Einträge bleiben).
        /// </summary>
        [AvaloniaFact]
        public void StaleEntry_OnStart_AskedOnce_InBackground()
        {
            string old = Path.Combine(_env.Root, "alt", "ai.TRI.exe");
            WriteClaude(ClaudeDesktopConfig.WithEntry("{ \"mcpServers\": { \"notes\": { \"command\": \"notes.exe\" } } }", old)!);

            // Server aus: keine Frage
            var (w, _) = Open(new McpSettings { Enabled = false, Explained = true });
            Assert.False(AnyDialog(w));
            w.Close();

            // Server an: eine Frage, während das Fenster bedienbar ist
            (w, AppRuntime rt) = Open(new McpSettings { Enabled = true, Explained = true }, waitStart: false);
            ConfirmDialog d = WaitForConfirm(w);
            Assert.StartsWith("Der Eintrag in Claude Desktop zeigt auf eine andere ai.TRI.exe – korrigieren?", d.Message, StringComparison.Ordinal);
            Assert.Contains(ClaudeFile, d.Message, StringComparison.Ordinal);
            Assert.False(w.StartJobs!.IsCompleted);
            Assert.True(rt.StartupTime > TimeSpan.Zero);
            Answer(d, yes: false);
            Pump.Until(() => w.StartJobs!.IsCompleted);
            Assert.Equal(Exe, Saved(rt).ClaudeStaleDeclined);
            Assert.Equal(ClaudeEntryState.Stale, ClaudeDesktopConfig.Inspect(File.ReadAllText(ClaudeFile), Exe));
            w.Close();

            // dieselbe exe: nicht wieder gefragt
            (w, _) = Open();
            Pump.Until(() => true);
            Assert.False(AnyDialog(w));
            w.Close();

            // eine andere exe (wieder verschoben): gefragt; Ja korrigiert
            string moved = Path.Combine(_env.Root, "neu", "ai.TRI.exe");
            (w, rt) = Open(exe: moved, waitStart: false);
            Answer(WaitForConfirm(w), yes: true);
            Pump.Until(() => w.StartJobs!.IsCompleted);
            string text = File.ReadAllText(ClaudeFile);
            Assert.Equal(ClaudeEntryState.Current, ClaudeDesktopConfig.Inspect(text, moved));
            Assert.Equal(["notes", "ai.TRI"], JsonNode.Parse(text)!["mcpServers"]!.AsObject().Select(p => p.Key));
            Assert.Single(Backups());
            w.Close();
        }

        /// <summary>
        /// Fix-Runde 1 (I1): „Nein“ auf die Startfrage schreibt nicht das beim Start gelesene mcp.json zurück. Was während der Frage geändert
        /// wurde (Server aus, eine Freigabe entfernt, eine hinzu, ein Mandant) bleibt, nur der Vermerk kommt dazu; ist die Datei in dem Moment
        /// kaputt, wird nichts geschrieben.
        /// </summary>
        [AvaloniaFact]
        public void StaleEntry_No_KeepsChangesMadeDuringQuestion_UnreadableNotWritten()
        {
            string a = _env.Folder("A"), b = _env.Folder("B"), c = _env.Folder("C");
            WriteClaude(ClaudeDesktopConfig.WithEntry(null, Path.Combine(_env.Root, "alt", "ai.TRI.exe"))!);
            var start = new McpSettings
            {
                Enabled = true, Explained = true,
                Shares = [new McpShare { Path = a }, new McpShare { Path = b, Access = McpAccess.Propose }],
            };
            var (w, rt) = Open(start, waitStart: false);
            ConfirmDialog d = WaitForConfirm(w);

            // während die Frage offen ist (z. B. in einem anderen Fenster): Server aus, A entfernt, C hinzu, Mandant gewählt
            _env.Store.Save(McpSettings.FileName, new McpSettings
            {
                Enabled = false, Explained = true, DocsShared = true, Clients = ["Privat"],
                Shares = [new McpShare { Path = b, Access = McpAccess.Propose }, new McpShare { Path = c }],
            });
            Answer(d, yes: false);
            Pump.Until(() => w.StartJobs!.IsCompleted);
            McpSettings saved = Saved(rt);
            Assert.False(saved.Enabled);
            Assert.Equal([b, c], saved.Shares.Select(s => s.Path));
            Assert.Equal(McpAccess.Propose, saved.Shares[0].Access);
            Assert.Equal(["Privat"], saved.Clients);
            Assert.True(saved.DocsShared);
            Assert.Equal(Exe, saved.ClaudeStaleDeclined);
            w.Close();

            // mcp.json ist während der Frage kaputt: „Nein“ schreibt nichts
            string other = Path.Combine(_env.Root, "anders", "ai.TRI.exe");
            _env.Store.Save(McpSettings.FileName, start);
            (w, rt) = Open(exe: other, waitStart: false);
            d = WaitForConfirm(w);
            string file = Path.Combine(_env.SettingsDir, McpSettings.FileName);
            File.WriteAllText(file, "{ \"Enabled\": true, ");
            Answer(d, yes: false);
            Pump.Until(() => w.StartJobs!.IsCompleted && rt.Saver.Pending == 0);
            Assert.Equal("{ \"Enabled\": true, ", File.ReadAllText(file));
            w.Close();
        }

        // ---- Verlauf ----

        /// <summary>Verlauf-Fenster: Filter Programm/Werkzeug/Zeitraum, CSV der gezeigten Zeilen; „Verlauf leeren“ mit Rückfrage, Fehler als Hinweis.</summary>
        [AvaloniaFact]
        public void History_FilterAndCsv_Clear()
        {
            DateTime now = DateTime.UtcNow;
            var history = new McpHistory(_env.SettingsDir, () => now);
            history.Append(new McpLogEntry(now.AddDays(-1), "Claude Desktop", "list_folder", ["Archiv/2025"], null, 12, 34, McpLogEntry.Ok));
            history.Append(new McpLogEntry(now.AddHours(-2), "Claude Code", "propose_file_plan", ["Archiv/a.pdf"], null, 1, 80, McpLogEntry.Ok, "P-ABC234", "rejected"));
            history.Append(new McpLogEntry(now.AddDays(-40), "Claude Desktop", "search", [], "=SUMME(A1)", 3, 5, McpLogEntry.Denied));
            var (w, _) = Open();

            McpSettingsWindow m = OpenMcp(w);
            Click(m.OpenHistoryButton);
            McpHistoryWindow h = WaitForOverlay<McpHistoryWindow>(w);
            Pump.Until(() => h.Loading.IsCompleted);
            Assert.Equal(2, h.Shown.Count);                      // Vorgabe: letzte 30 Tage
            Assert.Equal("propose_file_plan", h.Shown[0].Tool);   // neueste zuerst
            Assert.Contains("P-ABC234", h.ShownLines[0], StringComparison.Ordinal);
            Assert.Contains("abgelehnt", h.ShownLines[0], StringComparison.Ordinal);
            Assert.Equal("2 Einträge", h.CountText);

            h.PeriodBox.SelectedIndex = 3;   // alles
            Pump.Until(() => true);
            Assert.Equal(3, h.Shown.Count);
            h.ClientBox.SelectedItem = "Claude Desktop";
            Pump.Until(() => true);
            Assert.Equal(["list_folder", "search"], h.Shown.Select(e => e.Tool));
            h.ToolBox.SelectedItem = "search";
            Pump.Until(() => true);
            Assert.Single(h.Shown);

            // CSV: die gezeigten Zeilen; Formeln entschärft
            string csv = Path.Combine(_env.Data, "Verlauf.csv");
            h.PickPath = _ => Task.FromResult<string?>(csv);
            Click(h.ExportButton);
            Pump.Until(() => h.Exporting.IsCompleted && File.Exists(csv));
            Assert.Equal(McpHistory.ToCsv(h.Shown), File.ReadAllText(csv));
            Assert.Contains("'=SUMME(A1)", File.ReadAllText(csv), StringComparison.Ordinal);
            Assert.Equal("Gespeichert: " + csv, h.StatusText);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);

            // leeren: gesperrte Datei → Hinweis statt Absturz; danach geleert
            string dir = Path.Combine(_env.SettingsDir, McpHistory.Folder);
            m = OpenMcp(w);
            using (new FileStream(Directory.GetFiles(dir)[0], FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Click(m.ClearHistoryButton);
                ConfirmDialog d = WaitForConfirm(w);
                Assert.Contains("MCP-Verlauf löschen", d.Message, StringComparison.Ordinal);
                Answer(d, yes: true);
                Pump.Until(() => m.Working.IsCompleted && m.StatusText.Length > 0);
                Assert.StartsWith("Der Verlauf ließ sich nicht ganz leeren", m.StatusText, StringComparison.Ordinal);
            }
            Click(m.ClearHistoryButton);
            Answer(WaitForConfirm(w), yes: false);
            Assert.NotEmpty(Directory.GetFiles(dir));
            Click(m.ClearHistoryButton);
            Answer(WaitForConfirm(w), yes: true);
            Pump.Until(() => m.Working.IsCompleted && m.StatusText == "Der MCP-Verlauf ist geleert.");
            Assert.Empty(Directory.GetFiles(dir));
            w.Close();
        }

        // ---- Befehle und Tastatur ----

        /// <summary>Beide Befehle stehen in der Palette (Programm, mit Suchwörtern), ohne Taste; Enter führt aus.</summary>
        [AvaloniaFact]
        public void Commands_McpSettingsHistory_InPalette()
        {
            var (w, rt) = Open();
            CommandDef settings = rt.Commands.All.Single(c => c.Id == McpCommands.SettingsId);
            CommandDef history = rt.Commands.All.Single(c => c.Id == McpCommands.HistoryId);
            Assert.Equal(("KI-Programme (MCP)", "Programm", true), (settings.Name, settings.Category, settings.InPalette));
            Assert.Equal(("MCP-Verlauf", "Programm", true), (history.Name, history.Category, history.InPalette));
            Assert.Contains("claude desktop", settings.Keywords, StringComparison.Ordinal);
            foreach (string template in new[] { KeyMapTemplates.Commander, KeyMapTemplates.Mac })
            {
                KeyMap keys = KeyMap.FromTemplate(template);
                Assert.Empty(keys.Effective(McpCommands.SettingsId));
                Assert.Empty(keys.Effective(McpCommands.HistoryId));
            }

            RunFromPalette(w, "ki-programme", McpCommands.SettingsId);
            WaitReady(WaitForOverlay<McpSettingsWindow>(w));
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            RunFromPalette(w, "mcp-verlauf", McpCommands.HistoryId);
            Pump.Until(() => WaitForOverlay<McpHistoryWindow>(w).Loading.IsCompleted);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            RunFromPalette(w, "claude desktop", null);
            w.Close();
        }

        static void RunFromPalette(Window w, string query, string? id)
        {
            Press(w, Key.P, PhysicalKey.P, RawInputModifiers.Control);
            var palette = WaitForOverlay<CommandPalette>(w);
            Pump.Until(() => palette.QueryBox.IsFocused);
            w.KeyTextInput(query);
            if (id == null)
            {
                // über die Suchwörter: beide Befehle gefunden
                Pump.Until(() => palette.Items.Any(i => i.Id == McpCommands.SettingsId) && palette.Items.Any(i => i.Id == McpCommands.HistoryId));
                Press(w, Key.Escape, PhysicalKey.Escape);
                WaitClosed(w);
                return;
            }
            Pump.Until(() => palette.Items.Count > 0 && palette.Items[0].Id == id);
            Press(w, Key.Enter, PhysicalKey.Enter);
        }

        /// <summary>Beide Fenster nur mit der Tastatur: Zugriffstasten, Auswahlfeld mit ↓, Entf in der Liste, Esc schließt.</summary>
        [AvaloniaFact]
        public void McpWindows_KeyboardOnly()
        {
            string archiv = _env.Folder("Archiv", "R-1043.pdf");
            new McpHistory(_env.SettingsDir, () => DateTime.UtcNow).Append(
                new McpLogEntry(DateTime.UtcNow.AddMinutes(-5), "Claude Desktop", "list_folder", ["Archiv"], null, 1, 3, McpLogEntry.Ok));
            var (w, rt) = Open(folder: archiv);
            McpSettingsWindow m = OpenMcp(w);
            Pump.Until(() => m.EnableBox.IsFocused);

            // Alt+R: MCP-Server erlauben (mit dem Satz beim ersten Mal)
            Alt(w, Key.R, PhysicalKey.R, "r");
            ConfirmDialog d = WaitForConfirm(w);
            Answer(d, yes: true);
            Pump.Until(() => m.Working.IsCompleted);
            Assert.True(Saved(rt).Enabled);

            // Alt+O: aktuellen Ordner hinzufügen; Alt+W: Rechte, ↓ = lesen und Pläne vorschlagen
            Alt(w, Key.O, PhysicalKey.O, "o");
            Assert.Equal(archiv, Assert.Single(Saved(rt).Shares).Path);
            Alt(w, Key.W, PhysicalKey.W, "w");
            Pump.Until(() => m.AccessBox.IsKeyboardFocusWithin);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(McpAccess.Propose, Assert.Single(Saved(rt).Shares).Access);

            // Alt+G: Liste, Entf entfernt
            Alt(w, Key.G, PhysicalKey.G, "g");
            Pump.Until(() => m.SharesList.IsKeyboardFocusWithin);
            Press(w, Key.Delete, PhysicalKey.Delete);
            Assert.Empty(Saved(rt).Shares);

            // Alt+B: Belegdaten freigeben
            Alt(w, Key.B, PhysicalKey.B, "b");
            Assert.True(Saved(rt).DocsShared);

            // Alt+V: Verlauf; dort Alt+Z Zeitraum, ↓; Esc schließt
            Alt(w, Key.V, PhysicalKey.V, "v");
            McpHistoryWindow h = WaitForOverlay<McpHistoryWindow>(w);
            Pump.Until(() => h.Loading.IsCompleted);
            Assert.Single(h.Shown);
            Alt(w, Key.Z, PhysicalKey.Z, "z");
            Pump.Until(() => h.PeriodBox.IsKeyboardFocusWithin);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(2, h.PeriodBox.SelectedIndex);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);

            // Esc schließt auch die Einstellungen
            m = OpenMcp(w);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            w.Close();
        }
    }

    /// <summary>Host ohne Programm für Tests, die das Fenster nur anlegen (Knopfregeln): nichts gefunden, nichts gespeichert, keine Dateien.</summary>
    sealed class FakeMcpSettingsHost : IMcpSettingsHost
    {
        public Task<McpSettings> LoadAsync() => Task.FromResult(new McpSettings());
        public Task SaveAsync(McpSettings snapshot) => Task.CompletedTask;
        public bool CanSave => true;
        public string ExePath => Path.Combine(Path.GetTempPath(), "aitri-test", "ai.TRI.exe");
        public StringComparer Names => StringComparer.OrdinalIgnoreCase;
        public Task<ClaudeTarget?> FindClaudeAsync() => Task.FromResult<ClaudeTarget?>(null);
        public Task<IReadOnlyList<string>> ClientsAsync() => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<string>> ShareProblemsAsync(IReadOnlyList<McpShare> shares) => Task.FromResult<IReadOnlyList<string>>([]);
        public string? CurrentFolder(out string? whyNot)
        {
            whyNot = "kein Panel";
            return null;
        }
        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
        public Task<bool> ConfirmAsync(string message, string yes, string no) => Task.FromResult(false);
        public Task CopyTextAsync(string text) => Task.CompletedTask;
        public void OpenHistory() { }
        public Task ClearHistoryAsync() => Task.CompletedTask;
    }
}
