using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Xunit;

namespace Aitri.Tests
{
    public class AppShellTests
    {
        // ---- Fenster ----

        [AvaloniaFact]
        public void MainWindow_Title_ContainsNameAndVersion()
        {
            using var env = new TestEnv();
            var w = App.CreateMainWindow(env.Start());

            Assert.Matches(@"^ai\.TRI DATAmanager \d+\.\d+\.\d+$", w.Title);
            // eigene Titelleiste zeigt denselben Text; die Zeile der Bereichsumschaltung gibt es, sichtbar ist sie in Stand 1 nicht
            Assert.Equal(w.Title, w.FindControl<TextBlock>("TitleText")!.Text);
            Assert.False(w.FindControl<Control>("AreaBar")!.IsVisible);
        }

        /// <summary>M7 (Task 8): beim Beenden der Laufzeit wird die Plattform beendet (Thread der Everything-Anbindung).</summary>
        [AvaloniaFact]
        public void Runtime_Dispose_DisposesPlatform()
        {
            using var env = new TestEnv();
            var platform = new FakePlatform();
            AppRuntime rt = env.Start(platform);
            rt.Dispose();
            Assert.Equal(1, platform.DisposeCount);
        }

        [AvaloniaFact]
        public void Theme_Dark_AppliesDarkBackground()
        {
            using var env = new TestEnv();
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Theme = ThemeMode.Dark });
            try
            {
                var w = App.CreateMainWindow(env.Start());
                w.Show();
                Pump.Until(() => true);

                Assert.Equal(ThemeVariant.Dark, w.ActualThemeVariant);
                Assert.True(Luminance(w.Background) < 0.25);
                Assert.True(w.TryFindResource("AitriActivePanelBrush", w.ActualThemeVariant, out _));

                App.ApplyTheme(ThemeMode.Light);
                Pump.Until(() => true);
                Assert.True(Luminance(w.Background) > 0.75);

                // "System" folgt der Einstellung des Betriebssystems (auch bei Änderung zur Laufzeit)
                App.ApplyTheme(ThemeMode.System);
                Assert.Equal(ThemeVariant.Default, Application.Current!.RequestedThemeVariant);
                w.Close();
            }
            finally { App.ApplyTheme(ThemeMode.System); }
        }

        [AvaloniaFact]
        public void TrExtension_TranslatesXamlTexts()
        {
            using var env = new TestEnv();
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "en" });
            try
            {
                var w = App.CreateMainWindow(env.Start());
                Assert.Equal("Left panel", AutomationProperties.GetName(w.FindControl<Control>("LeftPanel")!));
                Assert.Equal("Right panel", AutomationProperties.GetName(w.FindControl<Control>("RightPanel")!));
            }
            finally { L.Init(L.Detect()); }
        }

        [AvaloniaFact]
        public void Session_WindowPlacement_RestoredAndSaved()
        {
            using var env = new TestEnv();
            env.Store.Save(SettingsStore.SessionFile, new SessionState
            {
                Width = 900, Height = 600, Maximized = true,
                LeftTabs = [new TabState { Path = env.Data }], RightTabs = [new TabState { Path = env.Data }],
            });
            var w = App.CreateMainWindow(env.Start());
            Assert.Equal(900, w.Width);
            Assert.Equal(600, w.Height);
            Assert.Equal(WindowState.Maximized, w.WindowState);

            w.Show();
            Pump.Until(() => true);
            w.Close();
            Pump.Until(() => !w.IsVisible);

            // maximiert gespeichert, mit der Größe von vor dem Maximieren
            var s = env.Store.Load<SessionState>(SettingsStore.SessionFile);
            Assert.True(s.Maximized);
            Assert.Equal(900, s.Width);
            Assert.Equal(600, s.Height);
        }

        static double Luminance(IBrush? b)
        {
            var c = Assert.IsAssignableFrom<ISolidColorBrush>(b).Color;
            return (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
        }

        // ---- Start und Sitzung ----

        [AvaloniaFact]
        public void Startup_RestoresTabsFromSession()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b"), c = env.Folder("c");
            string gone = Path.Combine(env.Data, "weg", "tiefer");
            env.Store.Save(SettingsStore.SessionFile, new SessionState
            {
                LeftTabs = [new TabState { Path = a }, new TabState { Path = b, Sort = SortKey.Size, Descending = true }],
                LeftActive = 1,
                RightTabs = [new TabState { Path = c }, new TabState { Path = gone }],
                RightActive = 1,
                ActiveSide = Side.Right,
            });

            var rt = env.Start();
            Pump.Loaded(rt);

            Assert.Equal(new[] { a, b }, rt.Ws.Left.Tabs.Select(t => t.Path));
            Assert.Equal(1, rt.Ws.Left.ActiveIndex);
            var bv = rt.Ws.Left.Tabs[1].View;
            Assert.Equal(SortKey.Size, bv.Sort);
            Assert.True(bv.Descending);
            // ein verschwundener Ordner öffnet den nächsten vorhandenen Elternordner
            Assert.Equal(new[] { c, env.Data }, rt.Ws.Right.Tabs.Select(t => t.Path));
            Assert.Equal(1, rt.Ws.Right.ActiveIndex);
            Assert.Equal(Side.Right, rt.Ws.ActiveSide);
        }

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Startup_HungSessionFolder_DelaysNeitherStartNorOtherSide()
        {
            using (var warm = new TestEnv()) warm.Start();   // erste Aufrufe (JIT) nicht mitmessen
            using var env = new TestEnv();
            string netz = Path.Combine(env.Data, "netz"), hung = Path.Combine(netz, "freigabe");
            string b = env.Folder("b", "zwei.txt");
            env.Session(hung, b);
            var gate = new ManualResetEventSlim(false);
            var platform = new HangingPlatform(netz, gate);
            try
            {
                var sw = Stopwatch.StartNew();
                var rt = env.Start(platform);
                long createMs = sw.ElapsedMilliseconds;
                var w = App.CreateMainWindow(rt);
                w.Show();
                Pump.Until(() => rt.StartupTime > TimeSpan.Zero);   // erstes Bild, während die Prüfung des Ordners hängt

                Assert.True(createMs < 200, $"Startup.Create dauerte {createMs} ms");
                Assert.True(platform.StatBlocked.Wait(2000));      // die Prüfung läuft und hängt noch
                Assert.False(gate.IsSet);
                Assert.Equal(hung, rt.Ws.Left.Active.Path);         // ungeprüft geöffnet

                // die andere Seite ist sofort bedienbar
                Pump.Until(() => rt.Ws.Right.Active.State == LoadState.Idle && rt.Ws.Right.Active.View.Visible.Count > 0);
                w.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                w.KeyPress(Key.Z, RawInputModifiers.None, PhysicalKey.Z, null);
                w.KeyTextInput("z");
                Pump.Until(() => true);
                Assert.Equal("z", rt.Ws.Right.Active.View.Filter);

                // die Prüfung kehrt zurück: den Ordner gibt es nicht, die Seite wechselt zum nächsten vorhandenen Elternordner
                gate.Set();
                Pump.Until(() => rt.Ws.Left.Active.Path == env.Data && rt.Ws.Left.Active.State == LoadState.Idle);
                w.Close();
            }
            finally { gate.Set(); }
        }

        [AvaloniaFact]
        public void Startup_WritableProgramFolder_UsesPortableSettings_ProbeLeavesNothing()
        {
            using var env = new TestEnv();
            var rt = env.Start();

            Assert.Equal(env.SettingsDir, rt.Store.Place.Dir);
            Assert.True(rt.Store.Place.Portable);
            Assert.True(rt.Store.Place.CanSave);
            Assert.Null(rt.Store.Place.Warning);
            Assert.Equal(new[] { SettingsStore.SessionFile }, Directory.GetFiles(env.SettingsDir).Select(Path.GetFileName));
        }

        [AvaloniaFact]
        public void Startup_LockedSettingsFile_ShowsNoticeAfterStart()
        {
            using var env = new TestEnv();
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings());
            AppRuntime rt;
            using (new FileStream(Path.Combine(env.SettingsDir, SettingsStore.SettingsFile), FileMode.Open, FileAccess.Read, FileShare.None))
                rt = env.Start();
            Assert.Contains(SettingsStore.SettingsFile, rt.Store.Unreadable);

            var w = App.CreateMainWindow(rt);
            w.Show();
            var message = w.FindControl<TextBlock>("MessageText")!;
            Pump.Until(() => message.IsEffectivelyVisible);
            Assert.Contains(SettingsStore.SettingsFile, message.Text);
            w.Close();
        }

        [AvaloniaFact]
        public void FirstFrame_SetsStartupTime_ThenLoadsVisits()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            var visits = new VisitStore();
            visits.Record(a, DateTime.UtcNow);
            env.Store.Save(SettingsStore.VisitsFile, visits);
            env.Session(a, a);

            var rt = env.Start();
            Assert.Empty(rt.Services.Visits.All);          // Verlauf erst nach dem ersten Bild
            Assert.Equal(TimeSpan.Zero, rt.StartupTime);

            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            Assert.Contains(rt.Services.Visits.All, v => v.Path == a);

            // danach zählt jeder neu geöffnete Ordner als Besuch
            _ = rt.Ws.Left.Active.NavigateAsync(b);
            Pump.Until(() => rt.Services.Visits.All.Any(v => v.Path == b));
            w.Close();
        }

        [AvaloniaFact]
        public void Close_SavesSessionAndSettings()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b"), c = env.Folder("c");
            env.Session(a, b);
            var rt = env.Start();
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Loaded(rt);

            rt.Ws.Right.NewTab(c);
            rt.Ws.ActiveSide = Side.Right;
            rt.Ws.Left.Active.View.SetSort(SortKey.Size);
            rt.Services.Settings.ShowHidden = true;
            Pump.Loaded(rt);
            w.Close();
            Pump.Until(() => !w.IsVisible);

            var s = env.Store.Load<SessionState>(SettingsStore.SessionFile);
            Assert.Equal(new[] { a }, s.LeftTabs.Select(t => t.Path));
            Assert.Equal(SortKey.Size, s.LeftTabs[0].Sort);
            Assert.Equal(new[] { b, c }, s.RightTabs.Select(t => t.Path));
            Assert.Equal(1, s.RightActive);
            Assert.Equal(Side.Right, s.ActiveSide);
            Assert.True(env.Peek<AppSettings>(SettingsStore.SettingsFile).ShowHidden);
        }

        [AvaloniaFact]
        public void Close_SaveFails_OtherFilesSaved_WindowCloses()
        {
            using var env = new TestEnv();
            var rt = env.Start();
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Loaded(rt);
            rt.Services.Settings.ConfirmRecycle = false;

            string session = Path.Combine(env.SettingsDir, SettingsStore.SessionFile);
            byte[] before = File.ReadAllBytes(session);
            using (new FileStream(session, FileMode.Open, FileAccess.Read, FileShare.None))   // session.json kann nicht ersetzt werden
            {
                w.Close();
                Pump.Until(() => !w.IsVisible);
            }

            Assert.Equal(before, File.ReadAllBytes(session));
            Assert.False(env.Peek<AppSettings>(SettingsStore.SettingsFile).ConfirmRecycle);
            Assert.Empty(Directory.GetFiles(env.SettingsDir, "*.tmp"));
        }

        [AvaloniaFact]
        public void Close_WithRunningJob_Asks()
        {
            using var env = new TestEnv();
            var rt = env.Start();
            var job = new BlockingJob();
            rt.Services.Queue!.Enqueue(job);
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Loaded(rt);
            Pump.Until(() => job.State == JobState.Running);

            // Esc = Standard "weiterlaufen lassen": Fenster bleibt, Auftrag läuft weiter
            w.Close();
            var ask = WaitForDialog(w);
            Assert.Equal(L.T("Aufträge laufen – abbrechen und beenden?"), ask.Message);
            Assert.True(w.IsVisible);
            ask.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Pump.Until(() => !ask.IsVisible);
            Assert.True(w.IsVisible);
            Assert.Equal(JobState.Running, job.State);

            // bestätigt: Aufträge werden abgebrochen, dann schließt das Fenster
            w.Close();
            ask = WaitForDialog(w);
            ask.FindControl<Button>("YesButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => !w.IsVisible);
            Assert.Equal(JobState.Cancelled, job.State);
        }

        static ConfirmDialog WaitForDialog(Window owner)
        {
            ConfirmDialog? d = null;
            Pump.Until(() => (d = owner.OwnedWindows.OfType<ConfirmDialog>().FirstOrDefault(x => x.IsVisible)) != null);
            return d!;
        }

        sealed class BlockingJob : Job
        {
            public override string Title => nameof(BlockingJob);
            protected override Task RunAsync(JobContext ctx) => Task.Delay(Timeout.Infinite, ctx.Token);
        }

        // ---- Tastenweiterleitung ----

        static KeyRouter Router(AppRuntime rt, FakeUiHost ui)
            => new(new CommandRunner(rt.Commands, () => new CommandContext { Ws = rt.Ws, Platform = rt.Platform, Ui = ui, Services = rt.Services },
                m => ui.Notify(m)), rt.Services.Keys);

        static KeyEventArgs Down(Key k, KeyModifiers m = KeyModifiers.None)
            => new() { RoutedEvent = InputElement.KeyDownEvent, Key = k, KeyModifiers = m };

        static AppRuntime Loaded(TestEnv env, params string[] files)
        {
            string a = env.Folder("a", files);
            env.Session(a, a);
            var rt = env.Start();
            Pump.Loaded(rt);
            return rt;
        }

        [AvaloniaFact]
        public void KeyRouter_CtrlP_ExecutesPaletteCommand()
        {
            using var env = new TestEnv();
            var rt = Loaded(env);
            var ui = new FakeUiHost();
            var r = Router(rt, ui);

            Assert.True(r.HandleKeyDown(Down(Key.P, KeyModifiers.Control)));
            Assert.Equal(1, ui.Count(nameof(IUiHost.ShowPaletteAsync)));
        }

        [AvaloniaFact]
        public void KeyRouter_PrintableChar_GoesToFilter()
        {
            using var env = new TestEnv();
            var rt = Loaded(env, "alpha.txt", "beta.txt");
            var r = Router(rt, new FakeUiHost());
            var v = rt.Ws.Active.Active.View;

            Assert.False(r.HandleKeyDown(Down(Key.B)));   // Buchstaben sind keine Befehle: der Text folgt
            Assert.True(r.HandleTextInput("b"));

            Assert.Equal("b", v.Filter);
            Assert.Contains(v.Visible, i => i.Entry.Name == "beta.txt");
            Assert.DoesNotContain(v.Visible, i => i.Entry.Name == "alpha.txt");
        }

        [AvaloniaFact]
        public void KeyRouter_AltGrChar_IsText()
        {
            using var env = new TestEnv();
            var rt = Loaded(env);
            var ui = new FakeUiHost();
            var r = Router(rt, ui);
            rt.Services.Keys.Set("app.palette", [new KeyChord(Mods.Ctrl | Mods.Alt, "Q")]);

            // AltGr+Q (deutsche Tastatur) kommt unter Windows als Strg+Alt+Q mit dem Zeichen "@"
            var altGrQ = new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent, Key = Key.Q, KeyModifiers = KeyModifiers.Control | KeyModifiers.Alt,
                KeyText = "@", ConsumedModifiers = KeyModifiers.Control | KeyModifiers.Alt,
            };
            Assert.False(r.HandleKeyDown(altGrQ));
            Assert.True(r.HandleTextInput("@"));
            Assert.Equal("@", rt.Ws.Active.Active.View.Filter);
            Assert.Equal(0, ui.Count(nameof(IUiHost.ShowPaletteAsync)));

            // dieselben Tasten ohne Zeichen sind ein Kürzel
            Assert.True(r.HandleKeyDown(Down(Key.Q, KeyModifiers.Control | KeyModifiers.Alt)));
            Assert.Equal(1, ui.Count(nameof(IUiHost.ShowPaletteAsync)));
        }

        [AvaloniaFact]
        public void KeyRouter_Space_KeyAndText_ActOnce()
        {
            using var env = new TestEnv();
            var rt = Loaded(env, "eins.txt", "zwei.txt");
            var r = Router(rt, new FakeUiHost());
            var v = rt.Ws.Active.Active.View;
            Assert.True(v.TrySelect("eins.txt"));

            Assert.True(r.HandleKeyDown(Down(Key.Space)));
            Assert.True(r.HandleTextInput(" "));            // dieselbe Taste als Text: nichts mehr

            Assert.Equal("", v.Filter);
            Assert.Equal(new[] { "eins.txt" }, v.Visible.Where(i => i.Marked).Select(i => i.Entry.Name));
            Assert.Equal("zwei.txt", v.Current!.Entry.Name);
        }

        [AvaloniaFact]
        public void KeyRouter_NumPlus_KeyAndText_ActOnce()
        {
            using var env = new TestEnv();
            var rt = Loaded(env, "eins.txt");
            var ui = new FakeUiHost();
            var r = Router(rt, ui);
            var v = rt.Ws.Active.Active.View;

            Assert.True(r.HandleKeyDown(Down(Key.Add)));
            Assert.True(r.HandleTextInput("+"));
            Assert.Equal(1, ui.Count(nameof(IUiHost.AskPatternAsync)));
            Assert.Equal("", v.Filter);

            // "+" der Haupttastatur ist kein Befehl und kommt in den Filter
            Assert.False(r.HandleKeyDown(Down(Key.OemPlus)));
            Assert.True(r.HandleTextInput("+"));
            Assert.Equal("+", v.Filter);
            Assert.Equal(1, ui.Count(nameof(IUiHost.AskPatternAsync)));
        }

        [AvaloniaFact]
        public void KeyRouter_KeyWithoutText_DoesNotSwallowFollowingText()
        {
            using var env = new TestEnv();
            var rt = Loaded(env, "eins.txt");
            var r = Router(rt, new FakeUiHost());

            Assert.True(r.HandleKeyDown(Down(Key.Tab)));          // Panel wechseln: erzeugt keinen Text
            Assert.True(r.HandleTextInput("e"));                  // z. B. Text einer Eingabehilfe ohne eigenen Tastendruck
            Assert.Equal("e", rt.Ws.Active.Active.View.Filter);
        }

        [AvaloniaFact]
        public void KeyRouter_Backspace_WithoutFilter_GoesToParent()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), sub = env.Folder(Path.Combine("a", "sub"));
            env.Session(sub, sub);
            var rt = env.Start();
            Pump.Loaded(rt);
            var r = Router(rt, new FakeUiHost());

            Assert.True(r.HandleKeyDown(Down(Key.Back)));
            Pump.Until(() => rt.Ws.Active.Active.Path == a && rt.Ws.Active.Active.State == LoadState.Idle);
            Assert.Equal("sub", rt.Ws.Active.Active.View.Current!.Entry.Name);
        }

        [AvaloniaFact]
        public void KeyRouter_Bypassed_LeavesKeysAlone()
        {
            using var env = new TestEnv();
            var rt = Loaded(env, "eins.txt");
            var ui = new FakeUiHost();
            var r = Router(rt, ui);
            r.IsBypassed = () => true;   // Texteingabe oder Dialog hat die Tastatur

            Assert.False(r.HandleKeyDown(Down(Key.P, KeyModifiers.Control)));
            Assert.False(r.HandleKeyDown(Down(Key.Space)));
            Assert.False(r.HandleTextInput("x"));
            Assert.Empty(ui.Calls);
            Assert.Equal("", rt.Ws.Active.Active.View.Filter);
            Assert.DoesNotContain(rt.Ws.Active.Active.View.Visible, i => i.Marked);
        }

        [AvaloniaFact]
        public void MainWindow_TabAndTyping_ReachActivePanel()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt"), b = env.Folder("b", "drei.txt");
            env.Session(a, b);
            var rt = env.Start();
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Loaded(rt);

            w.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Pump.Until(() => true);
            Assert.Equal(Side.Right, rt.Ws.ActiveSide);

            w.KeyTextInput("d");
            Pump.Until(() => true);
            Assert.Equal("d", rt.Ws.Right.Active.View.Filter);
            Assert.Equal("", rt.Ws.Left.Active.View.Filter);
            w.Close();
        }

        [AvaloniaFact]
        public void MainWindow_TextBoxWithFocus_GetsKeys_PanelUntouched()
        {
            using var env = new TestEnv();
            string sub = env.Folder(Path.Combine("a", "sub"), "eins.txt", "zwei.txt");
            env.Session(sub, sub);
            var rt = env.Start();
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Loaded(rt);
            var view = rt.Ws.Left.Active.View;
            int cursor = view.Cursor;

            // ein Textfeld in der Panelfläche (wie später die Pfadleiste) und eines außerhalb (wie später die Befehlszeile)
            var inPanel = new TextBox();
            w.FindControl<Grid>("PanelArea")!.Children.Add(inPanel);
            var outside = new TextBox();
            Grid.SetRow(outside, 3);
            ((Grid)w.Content!).Children.Add(outside);
            Pump.Until(() => true);

            foreach (var box in new[] { inPanel, outside })
            {
                box.Focus();
                Pump.Until(() => box.IsFocused);
                Type(w, PhysicalKey.X, "x");
                Type(w, PhysicalKey.Space, " ");
                Type(w, PhysicalKey.Y, "y");
                Type(w, PhysicalKey.Backspace, null);
                Type(w, PhysicalKey.NumPadAdd, "+");
                Pump.Until(() => true);
                Assert.Equal("x +", box.Text);
            }

            Assert.Equal("", view.Filter);
            Assert.DoesNotContain(view.Visible, i => i.Marked);
            Assert.Equal(cursor, view.Cursor);
            Assert.Equal(sub, rt.Ws.Left.Active.Path);      // Rücktaste ging nicht an das Panel
            Assert.Equal(Side.Left, rt.Ws.ActiveSide);
            w.Close();
        }

        /// <summary>Wie eine echte Taste: Tastendruck, dann (falls die Taste Text erzeugt) der Text.</summary>
        static void Type(Window w, PhysicalKey key, string? text)
        {
            w.KeyPressQwerty(key, RawInputModifiers.None);
            if (text != null) w.KeyTextInput(text);
            w.KeyReleaseQwerty(key, RawInputModifiers.None);
        }

        [AvaloniaFact]
        public void MainWindow_FocusInOtherPanel_MakesItActive()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt"), b = env.Folder("b", "zwei.txt");
            env.Session(a, b);
            var rt = env.Start();
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Loaded(rt);
            Assert.Equal(Side.Left, rt.Ws.ActiveSide);

            // Klick auf die zweite Zeile der rechten Liste: Seite wird aktiv, Cursor steht dort
            var list = w.FindControl<Control>("RightPanel")!.FindControl<Aitri.Controls.FileListControl>("List")!;
            var row = list.RowRect(1)!.Value;
            var at = list.TranslatePoint(new Point(10, row.Center.Y), w)!.Value;
            w.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
            w.MouseUp(at, MouseButton.Left, RawInputModifiers.None);
            Pump.Until(() => true);
            Assert.Equal(Side.Right, rt.Ws.ActiveSide);
            Assert.Equal("zwei.txt", rt.Ws.Right.Active.View.Current!.Entry.Name);
            w.Close();
        }

        // ---- Selbsttest ----

        [Fact]
        public void SelfTest_Start_ParsesOptions_AndWritesResultLine()
        {
            Assert.True(SelfTest.TryParse(["--selftest", "start", "out=x.txt", "limit=2000"], out var r, out _));
            Assert.Equal(new SelfTestRequest("start", "x.txt", 2000), r);
            Assert.True(SelfTest.TryParse(["--selftest", "start"], out r, out _));
            Assert.Equal(new SelfTestRequest("start", null, 1000), r);
            Assert.False(SelfTest.TryParse(["--selftest", "schnell"], out _, out string? error));
            Assert.Contains("schnell", error);
            Assert.False(SelfTest.TryParse(["--selftest", "start", "limit=schnell"], out _, out error));
            Assert.Contains("limit=schnell", error);

            Assert.Equal("start=412ms 1000ms ok", SelfTest.Line("start", TimeSpan.FromMilliseconds(411.2), 1000));
            Assert.Equal("start=1001ms 1000ms ZU LANGSAM", SelfTest.Line("start", TimeSpan.FromMilliseconds(1000.5), 1000));
        }

        // ---- Tastennamen ----

        [Fact]
        public void AvaloniaKeys_ProducesOnlyKnownKeyNames()
        {
            foreach (Key k in Enum.GetValues<Key>())
            {
                if (AvaloniaKeys.ToChord(new KeyEventArgs { Key = k }) is { } c)
                    Assert.Equal(c.Key, KeyNames.Canonical(c.Key));
            }
            Assert.Equal(new KeyChord(Mods.None, "Add"), AvaloniaKeys.ToChord(new KeyEventArgs { Key = Key.Add }));
            Assert.Equal(new KeyChord(Mods.None, "Subtract"), AvaloniaKeys.ToChord(new KeyEventArgs { Key = Key.Subtract }));
            Assert.Equal(new KeyChord(Mods.None, "Multiply"), AvaloniaKeys.ToChord(new KeyEventArgs { Key = Key.Multiply }));
            Assert.Equal(new KeyChord(Mods.None, "Enter"), AvaloniaKeys.ToChord(new KeyEventArgs { Key = Key.Return }));
            Assert.Equal(new KeyChord(Mods.Ctrl, "OemPipe"), AvaloniaKeys.ToChord(new KeyEventArgs { Key = Key.OemPipe, KeyModifiers = KeyModifiers.Control }));
            Assert.Equal(new KeyChord(Mods.Ctrl | Mods.Shift, "Tab"),
                AvaloniaKeys.ToChord(new KeyEventArgs { Key = Key.Tab, KeyModifiers = KeyModifiers.Control | KeyModifiers.Shift }));
            Assert.Equal(new KeyChord(Mods.Alt, "F4"), AvaloniaKeys.ToChord(new KeyEventArgs { Key = Key.F4, KeyModifiers = KeyModifiers.Alt }));
            Assert.Null(AvaloniaKeys.ToChord(new KeyEventArgs { Key = Key.LeftCtrl, KeyModifiers = KeyModifiers.Control }));
            Assert.Null(AvaloniaKeys.ToChord(new KeyEventArgs { Key = Key.NumPad1 }));
        }
    }
}
