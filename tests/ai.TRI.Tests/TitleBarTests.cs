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

        // ---- Bereichsleiste: Funktionsbereiche mit Menüs unter der Titelleiste ----

        [AvaloniaFact]
        public void FeatureBar_AreasInOrder_MenusHoldRegisteredCommands_PlannedDisabled()
        {
            using var env = new TestEnv();
            var (w, rt) = Open(env);
            var bar = Find<StackPanel>(w, "FeatureBar");
            Assert.True(bar.IsEffectivelyVisible);
            var buttons = bar.Children.OfType<Button>().ToList();
            Assert.Equal(new[] { "Dateien", "Belege", "Wissen", "Ziele & Aufgaben", "Daten verteilen", "Resilienz" },
                buttons.Select(b => AutomationProperties.GetName(b)).ToArray());
            for (int i = 0; i < buttons.Count; i++)
            {
                Button b = buttons[i];
                MainWindow.FeatureArea area = MainWindow.FeatureAreas[i];
                Assert.False(b.Focusable, area.Name);
                Assert.True(b.Bounds.Width > 0, area.Name);
                var items = ((MenuFlyout)b.Flyout!).Items.OfType<MenuItem>().ToList();
                Assert.Equal(area.Items.Count, items.Count);   // kein Befehl fehlt in der Registrierung
                for (int k = 0; k < items.Count; k++)
                {
                    MainWindow.FeatureItem item = area.Items[k];
                    if (item.CommandId is { } id)
                    {
                        Assert.Contains(rt.Commands.All, d => d.Id == id);
                        Assert.Equal(id, items[k].Tag);
                        Assert.True(items[k].IsEnabled, id);
                    }
                    else
                        Assert.False(items[k].IsEnabled, item.Planned);
                }
            }
            // Geplantes führt nichts aus und ist als solches benannt
            MenuItem[] resilienz = ((MenuFlyout)buttons[5].Flyout!).Items.OfType<MenuItem>().ToArray();
            Assert.Equal(new object?[] { "check.audit", "check.auditFolder", null }, resilienz.Select(m => m.Tag).ToArray());
            Assert.Equal(new[] { "Daten sichern (kommt noch)" },
                resilienz.Where(m => m.Tag == null).Select(m => (string)m.Header!).ToArray());

            // Englisch: Leiste neu aufgebaut
            L.Init("en");
            w.Retranslate();
            Assert.Equal("Files", AutomationProperties.GetName(Find<StackPanel>(w, "FeatureBar").Children.OfType<Button>().First()));
            w.Close();
        }

        [AvaloniaFact]
        public void FeatureBar_MenuItem_RunsCommand()
        {
            using var env = new TestEnv();
            var (w, _) = Open(env);
            var dateien = Find<StackPanel>(w, "FeatureBar").Children.OfType<Button>().First();
            var palette = ((MenuFlyout)dateien.Flyout!).Items.OfType<MenuItem>().First(m => (string?)m.Tag == "app.palette");
            palette.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            var p = WaitForOverlay<CommandPalette>(w);
            p.Cancel();
            Pump.Until(() => Overlays(w).Current == null);
            w.Close();
        }

        /// <summary>
        /// Strg+1 … Strg+6 öffnen die Bereichsmenüs in der Reihenfolge der Leiste; der Tooltip nennt die Taste; solange Strg gedrückt ist,
        /// zeigen die Knöpfe ihre Ziffer. Alt+Ziffer bleibt bei den Favoriten.
        /// </summary>
        [AvaloniaFact]
        public void FeatureBar_CtrlDigit_OpensArea_TooltipAndDigits()
        {
            using var env = new TestEnv();
            var (w, _) = Open(env);
            var buttons = Find<StackPanel>(w, "FeatureBar").Children.OfType<Button>().ToList();
            Assert.Equal("Belege (Strg+2)", ToolTip.GetTip(buttons[1]));
            Assert.Equal("Resilienz (Strg+6)", ToolTip.GetTip(buttons[5]));

            w.KeyPress(Key.LeftCtrl, RawInputModifiers.Control, PhysicalKey.ControlLeft, null);
            Pump.Until(() => w.AreaDigitsShown);
            w.KeyPress(Key.D2, RawInputModifiers.Control, PhysicalKey.Digit2, "2");
            Pump.Until(() => buttons[1].Flyout!.IsOpen);
            Assert.False(w.AreaDigitsShown);                                   // das Menü ist offen: Ziffern weg
            w.KeyRelease(Key.D2, RawInputModifiers.Control, PhysicalKey.Digit2, "2");
            w.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
            buttons[1].Flyout!.Hide();
            Pump.Until(() => !buttons[1].Flyout!.IsOpen);

            w.KeyPress(Key.LeftCtrl, RawInputModifiers.Control, PhysicalKey.ControlLeft, null);
            Pump.Until(() => w.AreaDigitsShown);
            w.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
            Pump.Until(() => !w.AreaDigitsShown);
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
