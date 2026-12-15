using System;
using System.Linq;
using System.Runtime.Versioning;
using Aitri.Dialogs;
using Aitri.Views;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Titelleiste (A4, B1, A1): Programmsymbol, Palettenfeld mit der geltenden Taste, Zahnrad und Info samt Infofenster. Durch das echte
    /// Hauptfenster bedient, Texte auf Deutsch. Die Fensterknöpfe zeichnet Avalonia nur auf einer echten Plattform; ihre Breite kommt im Test
    /// aus der Vorlage des Themas (dieselbe, die unter Windows gezeichnet wird).
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class TitleBarTests : IDisposable
    {
        public void Dispose() => L.Init(L.Detect());

        static (MainWindow, AppRuntime) Open(TestEnv env, double width = 1200)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            string a = env.Folder("a", "eins.txt");
            env.Session(a, a);
            var rt = env.Start(new FakePlatform());
            var w = App.CreateMainWindow(rt);
            w.Show();
            w.Width = width;
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            Pump.Until(() => Math.Abs(w.Bounds.Width - width) < 0.5);
            return (w, rt);
        }

        static T Find<T>(Window w, string name) where T : Control => w.FindControl<T>(name)!;

        static OverlayHost Overlays(Window w) => Find<OverlayHost>(w, "Overlays");

        static T WaitForOverlay<T>(Window w) where T : Overlay
        {
            T? o = null;
            Pump.Until(() => (o = Overlays(w).Current as T) != null);
            return o!;
        }

        static Rect BoundsIn(Window w, Control c) => new(c.TranslatePoint(new Point(0, 0), w)!.Value, c.Bounds.Size);

        static void Click(Window w, Control c)
        {
            Point at = BoundsIn(w, c).Center;
            w.MouseMove(at);
            w.MouseDown(at, MouseButton.Left);
            w.MouseUp(at, MouseButton.Left);
            Pump.Until(() => true);
        }

        static void Press(Window w, Key key, PhysicalKey physical)
        {
            w.KeyPress(key, RawInputModifiers.None, physical, null);
            w.KeyRelease(key, RawInputModifiers.None, physical, null);
            Pump.Until(() => true);
        }

        /// <summary>
        /// Rolle für den Treffertest der Fensterdekoration, wie Avalonia sie ermittelt: das oberste getroffene Element und seine Vorfahren,
        /// die erste gesetzte Rolle zählt.
        /// </summary>
        static WindowDecorationsElementRole RoleAt(Window w, Point p)
        {
            for (Visual? v = w.InputHitTest(p) as Visual; v != null; v = v.GetVisualParent())
                if (WindowDecorationProperties.GetElementRole(v) is var role && role != WindowDecorationsElementRole.None) return role;
            return WindowDecorationsElementRole.None;
        }

        // ---- A4: Programmsymbol ----

        [AvaloniaFact]
        public void Window_HasIcon()
        {
            using var env = new TestEnv();
            var (w, _) = Open(env);
            Assert.NotNull(w.Icon);
            // die eigenen Fenster: Betrachter und Fenster für Überlagerungen (Rückfrage vor dem Senden an die KI)
            foreach (Window other in new Window[] { new Viewer.ViewerWindow(), new OverlayWindow(new Overlay()) })
            {
                other.Show();
                Assert.NotNull(other.Icon);
                other.Close();
            }
            w.Close();
        }

        [AvaloniaFact]
        public void TitleBar_SymbolShown()
        {
            using var env = new TestEnv();
            var (w, _) = Open(env);
            var icon = Find<Image>(w, "TitleIcon");
            var title = Find<TextBlock>(w, "TitleText");
            Assert.True(icon.IsEffectivelyVisible);
            Assert.NotNull(icon.Source);
            Assert.Equal(new Size(16, 16), icon.Bounds.Size);
            Assert.True(BoundsIn(w, icon).Right <= BoundsIn(w, title).Left);   // vor dem Titel
            Assert.False(icon.IsHitTestVisible);                                // gehört zur Zieh-Fläche
            // scharf bei 125–200 %: die passende Datei (kleinste, die die Pixel deckt)
            Assert.Equal(16, TitleIcon.PixelsFor(1.0));
            Assert.Equal(20, TitleIcon.PixelsFor(1.25));
            Assert.Equal(24, TitleIcon.PixelsFor(1.5));
            Assert.Equal(32, TitleIcon.PixelsFor(1.75));
            Assert.Equal(32, TitleIcon.PixelsFor(2.0));
            Assert.Equal(32, TitleIcon.PixelsFor(3.0));
            w.Close();
        }

        // ---- B1: Palettenfeld ----

        [AvaloniaFact]
        public void PaletteField_ShowsCurrentKey_AndUpdatesAfterRebinding()
        {
            using var env = new TestEnv();
            var (w, rt) = Open(env);
            var field = Find<TitleBarButton>(w, "PaletteField");
            var key = Find<TextBlock>(w, "PaletteKeyText");
            Assert.True(field.IsEffectivelyVisible);
            Assert.Equal("Befehl suchen …", Find<TextBlock>(w, "PaletteFieldText").Text);
            Assert.Equal("Strg+P", key.Text);
            Assert.True(key.IsVisible);

            // Umbelegen wie im Tastenbelegungsfenster (an Ort und Stelle, danach KeysEdited)
            w.Keys.Set("app.palette", [KeyChord.Parse("Ctrl+Shift+P")]);
            w.KeysEdited();
            Assert.Equal("Strg+Umschalt+P", key.Text);
            Assert.Contains("Strg+Umschalt+P", ToolTip.GetTip(field) as string);

            // ohne Taste kein Tastentext (keine falsche Taste)
            w.Keys.Set("app.palette", []);
            w.KeysEdited();
            Assert.False(key.IsVisible);
            Assert.Equal("", key.Text);
            Assert.Equal("Befehlspalette", ToolTip.GetTip(field));

            // neue Belegung als Ganzes (Vorlage gewechselt, eingelesen)
            var mac = KeyMap.FromTemplate("mac");
            mac.Set("app.palette", [KeyChord.Parse("Ctrl+Alt+P")]);
            w.SetKeys(mac);
            Assert.Equal("Strg+Alt+P", key.Text);
            Assert.True(key.IsVisible);
            Assert.Same(mac, rt.Services.Keys);
            w.Close();
        }

        [AvaloniaFact]
        public void PaletteField_Click_OpensPalette()
        {
            using var env = new TestEnv();
            var (w, _) = Open(env);
            Click(w, Find<TitleBarButton>(w, "PaletteField"));
            var palette = WaitForOverlay<CommandPalette>(w);
            palette.Cancel();
            Pump.Until(() => Overlays(w).Current == null);
            w.Close();
        }

        [AvaloniaFact]
        public void PaletteField_HiddenWhenNarrow()
        {
            using var env = new TestEnv();
            var (w, _) = Open(env, 760);
            var field = Find<TitleBarButton>(w, "PaletteField");
            Assert.True(field.IsVisible);
            Assert.Equal(260, field.Bounds.Width);

            w.Width = 759;
            Pump.Until(() => Math.Abs(w.Bounds.Width - 759) < 0.5);
            Assert.False(field.IsVisible);

            w.Width = 900;
            Pump.Until(() => Math.Abs(w.Bounds.Width - 900) < 0.5);
            Assert.True(field.IsVisible);
            w.Close();
        }

        // ---- A1: Zahnrad und Info ----

        [AvaloniaFact]
        public void Gear_Click_OpensSettings()
        {
            using var env = new TestEnv();
            var (w, rt) = Open(env);
            var gear = Find<TitleBarButton>(w, "SettingsButton");
            Assert.Equal(new Size(42, 32), gear.Bounds.Size);
            Assert.Equal("Einstellungen (" + KeyDisplay.First(rt.Services.Keys, "app.settings") + ")", ToolTip.GetTip(gear));
            Assert.Equal(TitleBarButton.HasSymbolFont ? "\uE713" : "⚙", gear.Symbol);

            // beim Überfahren 10 % abgedunkelt, gedrückt 20 %
            Point at = BoundsIn(w, gear).Center;
            w.MouseMove(at);
            Pump.Until(() => true);
            Assert.Equal(Color.FromArgb(26, 0, 0, 0), ((ISolidColorBrush)gear.Background!).Color);
            w.MouseDown(at, MouseButton.Left);
            Pump.Until(() => true);
            Assert.Equal(Color.FromArgb(51, 0, 0, 0), ((ISolidColorBrush)gear.Background!).Color);
            w.MouseUp(at, MouseButton.Left);
            Pump.Until(() => true);

            var settings = WaitForOverlay<SettingsWindow>(w);
            settings.Cancel();
            Pump.Until(() => Overlays(w).Current == null);
            w.Close();
        }

        [AvaloniaFact]
        public void Info_Click_ShowsVersionAndSections_EscCloses()
        {
            using var env = new TestEnv();
            var (w, rt) = Open(env);
            var info = Find<TitleBarButton>(w, "InfoButton");
            Assert.Equal("Über ai.TRI", ToolTip.GetTip(info));   // ohne Vorgabetaste: nur der Name
            Assert.Equal(TitleBarButton.HasSymbolFont ? "\uE946" : "ⓘ", info.Symbol);
            Assert.True(rt.Commands.All.Single(d => d.Id == "app.info").InPalette);
            Assert.Empty(rt.Services.Keys.For("app.info"));

            Click(w, info);
            var dlg = WaitForOverlay<InfoDialog>(w);
            string text = dlg.AllText;
            Assert.Contains("ai.TRI DATAmanager", text);
            Assert.Contains(AppInfo.Version, text);
            Assert.Contains("Dateimanager mit KI", text);
            foreach (string section in new[] { "Zweck und Aufgabe", "Funktionen", "Bedienung", "Urheber", "Nutzungsbedingungen", "Haftungsausschluss" })
                Assert.Contains(section, dlg.Sections);
            Assert.Contains("Strg+P", text);                                    // Tasten aus der geltenden Belegung
            Assert.Contains("cyberknud", text);                                 // wie in LICENSE
            Assert.Contains("https://github.com/KBR-Wothan/ai.TRI-DM", text);
            Assert.Contains("MIT", text);

            // per Tastatur scrollbar
            ScrollViewer scroll = dlg.Scroller;
            Pump.Until(() => scroll.Extent.Height > scroll.Viewport.Height);
            Press(w, Key.End, PhysicalKey.End);
            Assert.True(scroll.Offset.Y > 0);
            Press(w, Key.Home, PhysicalKey.Home);
            Assert.Equal(0, scroll.Offset.Y);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Assert.True(scroll.Offset.Y > 0);

            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => Overlays(w).Current == null);

            // auch über die Befehlspalette (app.info) erreichbar; Enter schließt
            _ = rt.Commands.ExecuteAsync("app.info", w.NewContext());
            dlg = WaitForOverlay<InfoDialog>(w);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => Overlays(w).Current == null);
            w.Close();
        }

        /// <summary>
        /// M5: Palettenfeld, Zahnrad und Info haben einen Namen für Bildschirmleser („Name (Taste)“ wie der Tooltip), in der eingestellten
        /// Sprache und nach dem Sprachwechsel neu. I1: eine verdeckte Taste nennen weder Feld noch Name.
        /// </summary>
        [AvaloniaFact]
        public void TitleBar_AutomationNames_Translated()
        {
            using var env = new TestEnv();
            var (w, rt) = Open(env);
            string[] names = { "PaletteField", "SettingsButton", "InfoButton" };
            foreach (string n in names)
            {
                Control c = Find<Control>(w, n);
                Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(c)), n);
                Assert.Equal(ToolTip.GetTip(c), AutomationProperties.GetName(c));
            }
            Assert.Equal("Einstellungen (" + KeyDisplay.First(rt.Services.Keys, "app.settings") + ")", AutomationProperties.GetName(Find<Control>(w, "SettingsButton")));
            Assert.Equal("Über ai.TRI", AutomationProperties.GetName(Find<Control>(w, "InfoButton")));

            L.Init("en");
            w.Retranslate();
            Assert.Equal("About ai.TRI", AutomationProperties.GetName(Find<Control>(w, "InfoButton")));
            Assert.StartsWith("Settings (", AutomationProperties.GetName(Find<Control>(w, "SettingsButton")));

            // Strg+P verdeckt (eigene Änderung auf „Neuer Tab“): kein Tastentext im Feld, Name ohne Taste
            w.Keys.Set("tab.new", new[] { KeyChord.Parse("Ctrl+T"), KeyChord.Parse("Ctrl+P") });
            w.KeysEdited();
            Assert.False(Find<TextBlock>(w, "PaletteKeyText").IsVisible);
            Assert.DoesNotContain("Ctrl+P", AutomationProperties.GetName(Find<Control>(w, "PaletteField")));
            Assert.DoesNotContain("(", AutomationProperties.GetName(Find<Control>(w, "PaletteField")));
            w.Close();
        }

        /// <summary>Review Focus 4: die Zieh-Fläche bleibt (auch Doppelklick zum Maximieren), die neuen Knöpfe gehören nicht dazu.</summary>
        [AvaloniaFact]
        public void TitleButtons_NotFocusable_NotDragArea()
        {
            using var env = new TestEnv();
            var (w, _) = Open(env);
            var bar = Find<Control>(w, "TitleBar");
            Assert.Equal(WindowDecorationsElementRole.TitleBar, WindowDecorationProperties.GetElementRole(bar));
            var buttons = new[] { "PaletteField", "SettingsButton", "InfoButton" }.Select(n => Find<TitleBarButton>(w, n)).ToList();
            foreach (var b in buttons)
            {
                Assert.False(b.Focusable, b.Name);
                Assert.Equal(WindowDecorationsElementRole.User, WindowDecorationProperties.GetElementRole(b));
                Assert.Equal(WindowDecorationsElementRole.User, RoleAt(w, BoundsIn(w, b).Center));
            }
            // Titel, Symbol und der freie Platz zwischen Palettenfeld und Zahnrad: Zieh-Fläche
            Assert.Equal(WindowDecorationsElementRole.TitleBar, RoleAt(w, BoundsIn(w, Find<TextBlock>(w, "TitleText")).Center));
            Assert.Equal(WindowDecorationsElementRole.TitleBar, RoleAt(w, BoundsIn(w, Find<Image>(w, "TitleIcon")).Center));
            // rechts davon steht das Suchfeld (eigene Fläche, kein Ziehen), sofern das Fenster breit genug ist
            var search = Find<Control>(w, "SearchBoxHost");
            double right = search.IsVisible ? BoundsIn(w, search).Left : BoundsIn(w, buttons[1]).Left;
            double gap = (BoundsIn(w, buttons[0]).Right + right) / 2;
            Assert.Equal(WindowDecorationsElementRole.TitleBar, RoleAt(w, new Point(gap, 16)));
            if (search.IsVisible) Assert.Equal(WindowDecorationsElementRole.User, RoleAt(w, BoundsIn(w, search).Center));

            // ein Klick nimmt der Liste den Fokus nicht
            var list = Find<FilePanel>(w, "LeftPanel").FileList;
            Pump.Until(() => list.IsFocused);
            Click(w, buttons[2]);
            var dlg = WaitForOverlay<InfoDialog>(w);
            dlg.Cancel();
            Pump.Until(() => Overlays(w).Current == null && list.IsFocused);
            w.Close();
        }

        // ---- Menüleiste: Funktionsbereiche, Ansicht und Hilfe als Menütitel unter der Titelleiste ----

        static Menu Bar(Window w) => Find<Menu>(w, "MenuBar");

        static MenuItem[] Tops(Window w) => Bar(w).Items.OfType<MenuItem>().ToArray();

        static MenuItem[] Entries(MenuItem top) => top.Items.OfType<MenuItem>().ToArray();

        static IInputElement? Focused(Window w) => w.FocusManager!.GetFocusedElement();

        static bool FocusInMenuBar(Window w) => Focused(w) is Visual v && (ReferenceEquals(v, Bar(w)) || v.FindAncestorOfType<Menu>() == Bar(w));

        static void Down(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None, string? text = null)
        {
            w.KeyPress(key, mods, physical, text);
            Pump.Until(() => true);
        }

        static void Up(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None, string? text = null)
        {
            w.KeyRelease(key, mods, physical, text);
            Pump.Until(() => true);
        }

        /// <summary>Alt allein drücken und loslassen.</summary>
        static void TapAlt(Window w)
        {
            Down(w, Key.LeftAlt, PhysicalKey.AltLeft, RawInputModifiers.Alt);
            Up(w, Key.LeftAlt, PhysicalKey.AltLeft);
        }

        /// <summary>Alt+Buchstabe (Zugriffstaste).</summary>
        static void AltLetter(Window w, char letter)
        {
            var key = (Key)((int)Key.A + (char.ToUpperInvariant(letter) - 'A'));
            var physical = (PhysicalKey)((int)PhysicalKey.A + (char.ToUpperInvariant(letter) - 'A'));
            Down(w, Key.LeftAlt, PhysicalKey.AltLeft, RawInputModifiers.Alt);
            string symbol = char.ToLowerInvariant(letter).ToString();
            Down(w, key, physical, RawInputModifiers.Alt, symbol);
            Up(w, key, physical, RawInputModifiers.Alt, symbol);
            Up(w, Key.LeftAlt, PhysicalKey.AltLeft);
        }

        static void CloseMenus(Window w)
        {
            // Esc, bis die Leiste zu ist (ein Esc zu viel ginge an das Feld, das den Fokus zurückbekommt)
            for (int i = 0; i < 3 && Bar(w).IsOpen; i++) Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !Bar(w).IsOpen);
        }

        /// <summary>Der Buchstabe nach „_“ im Menütitel (groß).</summary>
        static char AccessKeyOf(MenuItem top)
        {
            string h = (string)top.Header!;
            int i = h.IndexOf('_');
            Assert.True(i >= 0 && i + 1 < h.Length, h);
            return char.ToUpperInvariant(h[i + 1]);
        }

        [AvaloniaFact]
        public void MenuBar_AreasInOrder_WithAnsichtAndHilfe()
        {
            using var env = new TestEnv();
            var (w, rt) = Open(env);
            Assert.True(Bar(w).IsEffectivelyVisible);
            Assert.True(Bar(w).Bounds.Height <= 28, $"Menüleiste {Bar(w).Bounds.Height} px hoch");   // kompakt wie eine klassische Menüleiste
            MenuItem[] tops = Tops(w);
            Assert.Equal(new[] { "Dateien", "Belege", "Wissen", "Ziele & Aufgaben", "Daten verteilen", "Resilienz", "Ansicht", "Hilfe" },
                tops.Select(t => AutomationProperties.GetName(t)).ToArray());
            Assert.Equal(new[] { "Da_teien", "_Belege", "_Wissen", "_Ziele & Aufgaben", "Daten vertei_len", "_Resilienz", "_Ansicht", "_Hilfe" },
                tops.Select(t => (string)t.Header!).ToArray());
            Assert.Equal(MainWindow.MenuBarMenus.Count, tops.Length);
            for (int i = 0; i < tops.Length; i++)
            {
                MainWindow.FeatureArea area = MainWindow.MenuBarMenus[i];
                Assert.True(tops[i].Bounds.Width > 0, area.Name);
                MenuItem[] items = Entries(tops[i]);
                MainWindow.FeatureItem[] expected = area.Items.Where(x => !x.IsSeparator && (x.CommandId == null || rt.Commands.All.Any(d => d.Id == x.CommandId))).ToArray();
                Assert.Equal(expected.Length, items.Length);
                for (int k = 0; k < items.Length; k++)
                {
                    if (expected[k].CommandId is { } id)
                    {
                        Assert.Equal(id, items[k].Tag);
                        Assert.True(items[k].IsEnabled, id);
                        Assert.Equal(L.T(rt.Commands.All.First(d => d.Id == id).Name), items[k].Header);
                    }
                    else
                        Assert.False(items[k].IsEnabled, expected[k].Planned);
                }
            }
            // die Bereiche wie bisher: kein Befehl fehlt in der Registrierung
            foreach (MainWindow.FeatureArea area in MainWindow.FeatureAreas)
                foreach (MainWindow.FeatureItem item in area.Items)
                    if (item.CommandId is { } id) Assert.Contains(rt.Commands.All, d => d.Id == id);
            // Ansicht und Hilfe: nur vorhandene Befehle
            string?[] ansicht = Entries(tops[6]).Select(m => m.Tag as string).ToArray();
            Assert.Equal(new[] { "nav.refresh", "view.hidden", "view.flat", "view.quick", "view.columns", "view.sortName", "view.sortExt",
                "view.sortDate", "view.sortSize", "panel.swap" }, ansicht);
            string?[] hilfe = Entries(tops[7]).Select(m => m.Tag as string).ToArray();
            Assert.Equal(new[] { "app.palette", "app.keymap", "ki.explainError", "app.checkUpdates", "app.info" }, hilfe);
            Assert.Equal(3, tops[6].Items.OfType<Separator>().Count());

            // dasselbe Modell als NativeMenu (für die Menüleiste des Mac)
            NativeMenu native = NativeMenu.GetMenu(w)!;
            Assert.Equal(tops.Select(t => AutomationProperties.GetName(t)).ToArray(),
                native.Items.OfType<NativeMenuItem>().Select(i => i.Header).ToArray());
            for (int i = 0; i < tops.Length; i++)
            {
                NativeMenuItem[] sub = native.Items.OfType<NativeMenuItem>().ElementAt(i).Menu!.Items.OfType<NativeMenuItem>().Where(s => s is not NativeMenuItemSeparator).ToArray();
                Assert.Equal(Entries(tops[i]).Select(m => (string)m.Header!).ToArray(), sub.Select(s => s.Header).ToArray());
                Assert.Equal(Entries(tops[i]).Select(m => m.IsEnabled).ToArray(), sub.Select(s => s.IsEnabled).ToArray());
            }

            // Englisch: Leiste neu aufgebaut
            L.Init("en");
            w.Retranslate();
            Assert.Equal("Files", AutomationProperties.GetName(Tops(w)[0]));
            Assert.Equal(new[] { "_Files", "D_ocuments", "_Knowledge", "_Goals & tasks", "D_istribute data", "_Resilience", "Vie_w", "_Help" },
                Tops(w).Select(t => (string)t.Header!).ToArray());
            w.Close();
        }

        [AvaloniaFact]
        public void MenuBar_ItemsShowGestureFromKeyTemplate()
        {
            using var env = new TestEnv();
            var (w, _) = Open(env);
            MenuItem palette = Entries(Tops(w)[0]).First(m => (string?)m.Tag == "app.palette");
            Assert.Equal(new KeyGesture(Key.P, KeyModifiers.Control), palette.InputGesture);
            Assert.Equal("Strg+P", MainWindow.GetGestureText(palette));
            MenuItem compare = Entries(Tops(w)[0]).First(m => (string?)m.Tag == "compare.folders");
            Assert.Equal(new KeyGesture(Key.F2, KeyModifiers.Shift), compare.InputGesture);
            Assert.Equal("Umschalt+F2", MainWindow.GetGestureText(compare));
            foreach (MenuItem top in Tops(w))
                foreach (MenuItem m in Entries(top).Where(m => m.Tag is string))
                {
                    string id = (string)m.Tag!;
                    Assert.Equal(KeyDisplay.First(w.Keys, id), MainWindow.GetGestureText(m));
                    Assert.Equal(w.Keys.Effective(id).Count > 0, m.InputGesture != null);
                }
            // angezeigt wird der Tastentext in der Sprache des Programms (nicht „Ctrl+P“)
            Assert.True(w.OpenArea(0));
            Pump.Until(() => Tops(w)[0].IsSubMenuOpen);
            palette = Entries(Tops(w)[0]).First(m => (string?)m.Tag == "app.palette");
            Pump.Until(() => palette.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Name == "PART_InputGestureText"));
            Assert.Equal("Strg+P", palette.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "PART_InputGestureText").Text);
            CloseMenus(w);

            // andere Vorlage: neu aufgebaut, mit deren Tasten
            foreach (string template in new[] { KeyMapTemplates.Mac, KeyMapTemplates.Explorer })
            {
                w.SetKeys(KeyMap.FromTemplate(template));
                foreach (MenuItem top in Tops(w))
                    foreach (MenuItem m in Entries(top).Where(m => m.Tag is string))
                    {
                        string id = (string)m.Tag!;
                        Assert.Equal(KeyDisplay.First(w.Keys, id), MainWindow.GetGestureText(m));
                        Assert.Equal(w.Keys.Effective(id).Count > 0 ? MainWindow.ToGesture(w.Keys.Effective(id)[0]) : null, m.InputGesture);
                    }
            }
            Assert.Equal(new KeyGesture(Key.F5, KeyModifiers.None),
                Entries(Tops(w)[6]).First(m => (string?)m.Tag == "nav.refresh").InputGesture);   // Explorer: F5 lädt neu
            w.Close();
        }

        /// <summary>
        /// Jeder Menütitel hat eine eigene Zugriffstaste (Deutsch und Englisch), und keine liegt auf einer Alt-Taste einer Vorlage: Alt+Buchstabe
        /// bzw. Alt+Umschalt+Buchstabe in Commander, Explorer und Mac. Alt+B öffnet „Belege“; Alt+D bleibt in der Explorer-Vorlage bei der
        /// Adressleiste.
        /// </summary>
        [AvaloniaFact]
        public void MenuBar_AccessKeysUnique_NoClashWithTemplateAltChords()
        {
            using var env = new TestEnv();
            var (w, rt) = Open(env);
            foreach (string lang in new[] { "de", "en" })
            {
                L.Init(lang);
                w.Retranslate();
                char[] keys = Tops(w).Select(AccessKeyOf).ToArray();
                Assert.Equal(keys.Length, keys.Distinct().Count());
                foreach (string template in KeyMapTemplates.Names)
                {
                    KeyMap map = KeyMap.FromTemplate(template);
                    foreach (CommandDef d in rt.Commands.All)
                        foreach (KeyChord k in map.Effective(d.Id))
                        {
                            if ((k.Mods & ~Mods.Shift) != Mods.Alt || k.Key.Length != 1 || !char.IsLetter(k.Key[0])) continue;
                            Assert.DoesNotContain(char.ToUpperInvariant(k.Key[0]), keys);
                        }
                }
            }
            L.Init("de");
            w.Retranslate();

            AltLetter(w, 'B');
            Pump.Until(() => Tops(w)[1].IsSubMenuOpen);
            CloseMenus(w);

            // Explorer: Alt+D gehört der Adressleiste (keine Zugriffstaste darauf)
            w.SetKeys(KeyMap.FromTemplate(KeyMapTemplates.Explorer));
            var list = Find<FilePanel>(w, "LeftPanel").FileList;
            list.Focus();
            Pump.Until(() => list.IsFocused);
            AltLetter(w, 'D');
            Pump.Until(() => Focused(w) is TextBox);
            Assert.False(Bar(w).IsOpen);
            w.Close();
        }

        /// <summary>
        /// Strg+1 … Strg+6 öffnen die Menüs der Bereiche in der Reihenfolge der Leiste (auch, wenn schon eins offen ist); der Tooltip nennt die
        /// Taste. Mac-Vorlage: Cmd+1 … Cmd+6. Alt+Ziffer bleibt bei den Favoriten.
        /// </summary>
        [AvaloniaFact]
        public void CtrlDigit_OpensAreaMenu()
        {
            using var env = new TestEnv();
            var (w, _) = Open(env);
            MenuItem[] tops = Tops(w);
            Assert.Equal("Belege (Strg+2)", ToolTip.GetTip(tops[1]));
            Assert.Equal("Resilienz (Strg+6)", ToolTip.GetTip(tops[5]));
            Assert.Null(ToolTip.GetTip(tops[6]));

            Down(w, Key.LeftCtrl, PhysicalKey.ControlLeft, RawInputModifiers.Control);
            Down(w, Key.D2, PhysicalKey.Digit2, RawInputModifiers.Control, "2");
            Pump.Until(() => tops[1].IsSubMenuOpen && Bar(w).IsOpen);
            Up(w, Key.D2, PhysicalKey.Digit2, RawInputModifiers.Control, "2");
            Down(w, Key.D6, PhysicalKey.Digit6, RawInputModifiers.Control, "6");
            Pump.Until(() => tops[5].IsSubMenuOpen && !tops[1].IsSubMenuOpen);
            Up(w, Key.D6, PhysicalKey.Digit6, RawInputModifiers.Control, "6");
            Up(w, Key.LeftCtrl, PhysicalKey.ControlLeft);
            CloseMenus(w);
            var list = Find<FilePanel>(w, "LeftPanel").FileList;
            Pump.Until(() => list.IsFocused);

            // Mac-Vorlage: Cmd+3
            w.SetKeys(KeyMap.FromTemplate(KeyMapTemplates.Mac));
            tops = Tops(w);
            Down(w, Key.LWin, PhysicalKey.MetaLeft, RawInputModifiers.Meta);
            Down(w, Key.D3, PhysicalKey.Digit3, RawInputModifiers.Meta, "3");
            Pump.Until(() => tops[2].IsSubMenuOpen);
            Up(w, Key.D3, PhysicalKey.Digit3, RawInputModifiers.Meta, "3");
            Up(w, Key.LWin, PhysicalKey.MetaLeft);
            CloseMenus(w);
            w.Close();
        }

        /// <summary>
        /// Alt allein und F10 holen die Menüleiste in den Fokus (der erste Menütitel ist gewählt), Esc gibt ihn der Dateiliste zurück. Nach
        /// Alt+← (Zurück) bleibt die Leiste zu. Liegt F10 auf einem Befehl, gehört F10 ihm.
        /// </summary>
        [AvaloniaFact]
        public void AltOrF10_FocusesMenuBar()
        {
            using var env = new TestEnv();
            var (w, rt) = Open(env);
            var list = Find<FilePanel>(w, "LeftPanel").FileList;
            Pump.Until(() => list.IsFocused);

            TapAlt(w);
            Pump.Until(() => Bar(w).IsOpen && FocusInMenuBar(w));
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !Bar(w).IsOpen && list.IsFocused);

            Assert.Null(w.Keys.Lookup(new KeyChord(Mods.None, "F10")));   // keine Vorlage belegt F10 allein
            Press(w, Key.F10, PhysicalKey.F10);
            Pump.Until(() => Bar(w).IsOpen && FocusInMenuBar(w));
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !Bar(w).IsOpen && list.IsFocused);

            // Alt mit einer anderen Taste: kein Menü
            Down(w, Key.LeftAlt, PhysicalKey.AltLeft, RawInputModifiers.Alt);
            Down(w, Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
            Up(w, Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
            Up(w, Key.LeftAlt, PhysicalKey.AltLeft);
            Pump.Until(() => true);
            Assert.False(Bar(w).IsOpen);

            // ein Dialog im Fenster (hier die Befehlspalette): Alt und F10 gehören ihm, die Leiste ist gesperrt
            Down(w, Key.P, PhysicalKey.P, RawInputModifiers.Control);
            Up(w, Key.P, PhysicalKey.P, RawInputModifiers.Control);
            var p = WaitForOverlay<CommandPalette>(w);
            Pump.Until(() => p.IsKeyboardFocusWithin);
            Assert.False(Bar(w).IsEffectivelyEnabled);
            TapAlt(w);
            Press(w, Key.F10, PhysicalKey.F10);
            Assert.False(Bar(w).IsOpen);
            Assert.True(p.IsKeyboardFocusWithin);
            p.Cancel();
            Pump.Until(() => Overlays(w).Current == null && list.IsFocused && Bar(w).IsEffectivelyEnabled);

            // F10 auf einem Befehl: der Befehl, kein Menü
            KeyMap keys = KeyMap.FromTemplate(KeyMapTemplates.Commander);
            keys.Set("view.hidden", new[] { new KeyChord(Mods.None, "F10") });
            w.SetKeys(keys);
            bool hidden = rt.Services.Settings.ShowHidden;
            list.Focus();
            Pump.Until(() => list.IsFocused);
            Press(w, Key.F10, PhysicalKey.F10);
            Pump.Until(() => rt.Services.Settings.ShowHidden != hidden);
            Assert.False(Bar(w).IsOpen);
            w.Close();
        }

        /// <summary>
        /// Beim Aufklappen: was gerade nicht geht, ist blass, nennt den Grund als Hinweis und beim Wählen in der Meldungszeile (wie die
        /// F-Tasten-Leiste); in „Ansicht“ zeigen Haken bzw. Punkt den Zustand.
        /// </summary>
        [AvaloniaFact]
        public void MenuBar_UnavailableItemsShowReason_ViewItemsChecked()
        {
            using var env = new TestEnv();
            var (w, rt) = Open(env);
            Assert.True(w.OpenArea(1));
            Pump.Until(() => Tops(w)[1].IsSubMenuOpen);
            CommandContext c = w.NewContext();
            foreach (MenuItem m in Entries(Tops(w)[1]).Where(m => m.Tag is string))
            {
                string? why = rt.Commands.WhyNot((string)m.Tag!, c);
                Assert.Equal(why, ToolTip.GetTip(m));
                Assert.Equal(why == null ? 1 : MainWindow.UnavailableOpacity, m.Opacity);
                Assert.True(m.IsEnabled);   // per Tastatur erreichbar
            }
            MenuItem edit = Entries(Tops(w)[1]).First(m => (string?)m.Tag == "ki.organize");
            string reason = Assert.IsType<string>(ToolTip.GetTip(edit));   // ohne KI-Anbieter: nicht verfügbar
            edit.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Pump.Until(() => w.FindControl<TextBlock>("MessageText")!.Text == reason);
            CloseMenus(w);

            // Ansicht: Haken nach dem Zustand beim Aufklappen
            Assert.True(w.OpenArea(6));
            Pump.Until(() => Tops(w)[6].IsSubMenuOpen);
            MenuItem Item(string id) => Entries(Tops(w)[6]).First(m => (string?)m.Tag == id);
            Assert.Equal(MenuItemToggleType.CheckBox, Item("view.hidden").ToggleType);
            Assert.Equal(MenuItemToggleType.Radio, Item("view.sortName").ToggleType);
            Assert.Equal(MenuItemToggleType.None, Item("nav.refresh").ToggleType);
            bool hidden = rt.Ws.Active.Active.View.ShowHidden;
            Assert.Equal(hidden, Item("view.hidden").IsChecked);
            Assert.True(Item("view.sortName").IsChecked);
            Assert.False(Item("view.sortSize").IsChecked);
            Assert.False(Item("view.flat").IsChecked);
            CloseMenus(w);
            Down(w, Key.H, PhysicalKey.H, RawInputModifiers.Control);   // Strg+H: versteckte Dateien um
            Up(w, Key.H, PhysicalKey.H, RawInputModifiers.Control);
            Pump.Until(() => rt.Ws.Active.Active.View.ShowHidden != hidden);
            Assert.True(w.OpenArea(6));
            Pump.Until(() => Tops(w)[6].IsSubMenuOpen);
            Assert.Equal(!hidden, Item("view.hidden").IsChecked);
            CloseMenus(w);
            w.Close();
        }

        /// <summary>
        /// AltGr (Windows: Strg links + Alt rechts), Umschalt+Alt und Alt+Druck öffnen die Leiste nicht – das Suchfeld behält den Fokus,
        /// AltGr-Zeichen kommen an. Strg+2 und Esc Esc geben den Fokus dorthin zurück, wo er war; F10 schaltet die Leiste an und aus.
        /// </summary>
        [AvaloniaFact]
        public void AltGrAndModifiedAlt_DoNotOpenMenuBar_FocusReturns()
        {
            using var env = new TestEnv();
            var (w, _) = Open(env);
            var search = Find<TextBox>(w, "SearchBox");
            search.Focus();
            Pump.Until(() => search.IsFocused);

            // AltGr allein
            Down(w, Key.LeftCtrl, PhysicalKey.ControlLeft, RawInputModifiers.Control);
            Down(w, Key.RightAlt, PhysicalKey.AltRight, RawInputModifiers.Control | RawInputModifiers.Alt);
            Up(w, Key.RightAlt, PhysicalKey.AltRight, RawInputModifiers.Control);
            Up(w, Key.LeftCtrl, PhysicalKey.ControlLeft);
            Assert.False(Bar(w).IsOpen);
            Assert.True(search.IsFocused);

            // AltGr+Q (@) und AltGr+L (ł, polnisch): Zeichen im Feld, kein Menü
            foreach ((Key key, PhysicalKey physical, string ch) in new[] { (Key.Q, PhysicalKey.Q, "@"), (Key.L, PhysicalKey.L, "ł") })
            {
                Down(w, Key.LeftCtrl, PhysicalKey.ControlLeft, RawInputModifiers.Control);
                Down(w, Key.RightAlt, PhysicalKey.AltRight, RawInputModifiers.Control | RawInputModifiers.Alt);
                Down(w, key, physical, RawInputModifiers.Control | RawInputModifiers.Alt, ch);
                w.KeyTextInput(ch);
                Up(w, key, physical, RawInputModifiers.Control | RawInputModifiers.Alt, ch);
                Up(w, Key.RightAlt, PhysicalKey.AltRight, RawInputModifiers.Control);
                Up(w, Key.LeftCtrl, PhysicalKey.ControlLeft);
                Assert.False(Bar(w).IsOpen);
                Assert.All(Tops(w), t => Assert.False(t.IsSubMenuOpen));
                Assert.True(search.IsFocused);
            }
            Assert.Equal("@ł", search.Text);

            // Umschalt+Alt (Tastaturwechsel)
            Down(w, Key.LeftShift, PhysicalKey.ShiftLeft, RawInputModifiers.Shift);
            Down(w, Key.LeftAlt, PhysicalKey.AltLeft, RawInputModifiers.Shift | RawInputModifiers.Alt);
            Up(w, Key.LeftAlt, PhysicalKey.AltLeft, RawInputModifiers.Shift);
            Up(w, Key.LeftShift, PhysicalKey.ShiftLeft);
            Assert.False(Bar(w).IsOpen);
            Assert.True(search.IsFocused);

            // Alt+Druck (meldet nur das Loslassen)
            Down(w, Key.LeftAlt, PhysicalKey.AltLeft, RawInputModifiers.Alt);
            Up(w, Key.PrintScreen, PhysicalKey.PrintScreen, RawInputModifiers.Alt);
            Up(w, Key.LeftAlt, PhysicalKey.AltLeft);
            Assert.False(Bar(w).IsOpen);
            Assert.True(search.IsFocused);

            // Strg+2 aus dem Suchfeld, Esc Esc: zurück ins Suchfeld
            Down(w, Key.LeftCtrl, PhysicalKey.ControlLeft, RawInputModifiers.Control);
            Down(w, Key.D2, PhysicalKey.Digit2, RawInputModifiers.Control, "2");
            Up(w, Key.D2, PhysicalKey.Digit2, RawInputModifiers.Control, "2");
            Up(w, Key.LeftCtrl, PhysicalKey.ControlLeft);
            Pump.Until(() => Tops(w)[1].IsSubMenuOpen);
            CloseMenus(w);
            Pump.Until(() => search.IsFocused);

            // F10 an, F10 aus; der Fokus geht zurück ins Suchfeld
            Press(w, Key.F10, PhysicalKey.F10);
            Pump.Until(() => Bar(w).IsOpen && FocusInMenuBar(w));
            Press(w, Key.F10, PhysicalKey.F10);
            Pump.Until(() => !Bar(w).IsOpen && search.IsFocused);
            w.Close();
        }

        /// <summary>
        /// Alt+Mausklick ist eine Kombination, also kein Menü beim Loslassen: Alt gedrückt, in die Dateiliste klicken, Alt los – die Menüleiste
        /// bekommt den Fokus nicht. Alt allein danach schon.
        /// </summary>
        [AvaloniaFact]
        public void AltClick_DoesNotOpenMenuBar()
        {
            using var env = new TestEnv();
            var (w, _) = Open(env);
            var list = Find<FilePanel>(w, "LeftPanel").FileList;
            Pump.Until(() => list.IsFocused);

            Down(w, Key.LeftAlt, PhysicalKey.AltLeft, RawInputModifiers.Alt);
            Point at = BoundsIn(w, list).Center;
            w.MouseMove(at, RawInputModifiers.Alt);
            w.MouseDown(at, MouseButton.Left, RawInputModifiers.Alt);
            w.MouseUp(at, MouseButton.Left, RawInputModifiers.Alt);
            Pump.Until(() => true);
            Up(w, Key.LeftAlt, PhysicalKey.AltLeft);
            Pump.Until(() => true);
            Assert.False(Bar(w).IsOpen);
            Assert.False(FocusInMenuBar(w));

            // Gegenprobe: Alt allein holt die Leiste
            TapAlt(w);
            Pump.Until(() => Bar(w).IsOpen && FocusInMenuBar(w));
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !Bar(w).IsOpen);
            w.Close();
        }

        /// <summary>
        /// Alt+Tab: Alt gedrückt, das Fenster verliert die Aktivierung (über den Testhaken des Hauptfensters – Headless kann nicht deaktivieren), Alt wird erst
        /// losgelassen, als das Fenster wieder vorn ist – die Menüleiste bekommt den Fokus nicht. Alt allein danach schon.
        /// </summary>
        [AvaloniaFact]
        public void AltTab_DoesNotOpenMenuBar()
        {
            using var env = new TestEnv();
            var (w, _) = Open(env);
            var list = Find<FilePanel>(w, "LeftPanel").FileList;
            Pump.Until(() => list.IsFocused);

            Down(w, Key.LeftAlt, PhysicalKey.AltLeft, RawInputModifiers.Alt);
            w.DeactivatedForTest();                                      // das Fenster verliert die Aktivierung (Testhaken, siehe dort)
            Pump.Until(() => true);
            Up(w, Key.LeftAlt, PhysicalKey.AltLeft);
            Pump.Until(() => true);
            Assert.False(Bar(w).IsOpen);
            Assert.False(FocusInMenuBar(w));

            // Gegenprobe: wieder vorn, Alt allein holt die Leiste
            w.Activate();
            list.Focus();
            Pump.Until(() => list.IsFocused);
            TapAlt(w);
            Pump.Until(() => Bar(w).IsOpen && FocusInMenuBar(w));
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !Bar(w).IsOpen);
            w.Close();
        }

        [AvaloniaFact]
        public void PlannedItems_Disabled()
        {
            using var env = new TestEnv();
            var (w, _) = Open(env);
            MenuItem[] verteilen = Entries(Tops(w)[4]);
            Assert.Equal(new[] { "Spiegeln (kommt noch)" }, verteilen.Select(m => (string)m.Header!).ToArray());
            Assert.All(verteilen, m => Assert.False(m.IsEnabled));
            MenuItem[] resilienz = Entries(Tops(w)[5]);
            Assert.Equal(new object?[] { "check.audit", "check.auditFolder", null }, resilienz.Select(m => m.Tag).ToArray());
            Assert.Equal(new[] { "Daten sichern (kommt noch)" }, resilienz.Where(m => m.Tag == null).Select(m => (string)m.Header!).ToArray());
            Assert.False(resilienz[2].IsEnabled);
            Assert.True(resilienz[0].IsEnabled);
            // Geplantes führt nichts aus: per Tastatur nicht anwählbar, Enter öffnet nichts
            Assert.True(w.OpenArea(4));
            Pump.Until(() => Tops(w)[4].IsSubMenuOpen);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Assert.Null(Overlays(w).Current);
            CloseMenus(w);
            w.Close();
        }

        /// <summary>
        /// Nur Tastatur: Alt, ↓ öffnet „Dateien“, zweimal ↓ zur Befehlspalette, Enter führt sie aus; Esc schließt sie und die Dateiliste hat den
        /// Fokus. Alt+H öffnet „Hilfe“, → wechselt zum nächsten Menü (zurück zum ersten), Esc Esc schließt.
        /// </summary>
        [AvaloniaFact]
        public void MenuBar_KeyboardOnly()
        {
            using var env = new TestEnv();
            var (w, _) = Open(env);
            var list = Find<FilePanel>(w, "LeftPanel").FileList;
            Pump.Until(() => list.IsFocused);

            TapAlt(w);
            Pump.Until(() => Bar(w).IsOpen);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Pump.Until(() => Tops(w)[0].IsSubMenuOpen);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Press(w, Key.Enter, PhysicalKey.Enter);
            var p = WaitForOverlay<CommandPalette>(w);
            Assert.False(Bar(w).IsOpen);
            p.Cancel();
            Pump.Until(() => Overlays(w).Current == null && list.IsFocused);

            AltLetter(w, 'H');
            Pump.Until(() => Tops(w)[7].IsSubMenuOpen);
            Press(w, Key.Right, PhysicalKey.ArrowRight);
            Pump.Until(() => Tops(w)[0].IsSubMenuOpen && !Tops(w)[7].IsSubMenuOpen);
            CloseMenus(w);
            Pump.Until(() => list.IsFocused);

            // ein Klick mit der Maus auf einen Eintrag führt den Befehl aus wie bisher
            MenuItem palette = Entries(Tops(w)[7]).First(m => (string?)m.Tag == "app.palette");
            palette.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            p = WaitForOverlay<CommandPalette>(w);
            p.Cancel();
            Pump.Until(() => Overlays(w).Current == null);
            w.Close();
        }

        /// <summary>Review Focus 4: bei kleinster Fensterbreite liegen Zahnrad und Info links der Fensterknöpfe, mit 8 px Abstand.</summary>
        [AvaloniaFact]
        public void TitleButtons_NeverOverlapCaptionButtons_AtMinWidth()
        {
            // Breite der Fensterknöpfe aus der Vorlage des Themas (Minimieren, Maximieren, Schließen, wie im Hauptfenster eingestellt)
            Assert.True(Application.Current!.TryFindResource(typeof(WindowDrawnDecorations), out object? theme));
            var template = (IWindowDrawnDecorationsTemplate)((ControlTheme)theme!).Setters.OfType<Setter>()
                .First(s => s.Property == WindowDrawnDecorations.TemplateProperty).Value!;
            var overlay = (Control)template.Build().Result.Overlay!;
            var host = new Window { Width = 800, Height = 200, Content = overlay };
            host.Show();
            host.UpdateLayout();
            var caption = overlay.GetVisualDescendants().OfType<Control>().Where(c => WindowDecorationProperties.GetElementRole(c)
                is WindowDecorationsElementRole.MinimizeButton or WindowDecorationsElementRole.MaximizeButton or WindowDecorationsElementRole.CloseButton).ToList();
            Assert.Equal(3, caption.Count);
            double captionWidth = host.Bounds.Width - caption.Min(c => c.TranslatePoint(new Point(0, 0), host)!.Value.X);
            Assert.True(captionWidth <= MainWindow.CaptionButtonsWidth, $"Fensterknöpfe {captionWidth} px, vorgesehen {MainWindow.CaptionButtonsWidth} px");
            host.Close();

            using var env = new TestEnv();
            var (w, _) = Open(env, 640);
            Assert.Equal(640, w.MinWidth);
            Rect gear = BoundsIn(w, Find<Control>(w, "SettingsButton")), info = BoundsIn(w, Find<Control>(w, "InfoButton"));
            Rect title = BoundsIn(w, Find<Control>(w, "TitleText"));
            Assert.True(gear.Right <= info.Left);
            Assert.Equal(w.Bounds.Width - MainWindow.CaptionButtonsWidth - 8, info.Right, 3);
            Assert.True(title.Right <= gear.Left);
            Assert.False(Find<Control>(w, "PaletteField").IsVisible);
            w.Close();
        }
    }
}
