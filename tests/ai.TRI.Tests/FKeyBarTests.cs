using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Aitri.Views;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>F-Tasten-Leiste (A5): alle Belegungen auf einmal, nicht Verfügbares blass, Umschalttasten heben hervor. Durch das echte Hauptfenster bedient.</summary>
    [SupportedOSPlatform("windows")]
    public sealed class FKeyBarTests : IDisposable
    {
        public void Dispose() => L.Init(L.Detect());

        static (MainWindow, AppRuntime) Open(TestEnv env, string left, string right)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            env.Session(left, right);
            var rt = env.Start(new FakePlatform());
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            return (w, rt);
        }

        static FKeyBar Bar(Window w) => w.FindControl<FKeyBar>("FKeys")!;

        static string MessageOf(Window w) => w.FindControl<TextBlock>("MessageText")!.Text ?? "";

        static void Press(Window w, Key key, PhysicalKey physical)
        {
            w.KeyPress(key, RawInputModifiers.None, physical, null);
            w.KeyRelease(key, RawInputModifiers.None, physical, null);
            Pump.Until(() => true);
        }

        static void ClickButton(Window w, Button button)
        {
            var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), w)!.Value;
            w.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
            w.MouseUp(at, MouseButton.Left, RawInputModifiers.None);
        }

        static readonly string[] AllLabels =
        {
            "Umbenennen", "Ansehen", "Bearbeiten", "Kopieren", "Verschieben", "Neuer Ordner", "Papierkorb", "Neue Datei",
            "Endgültig löschen", "Laufwerk links/rechts", "Sortieren", "Alle Befehle",
        };

        [AvaloniaFact]
        public void Bar_ShowsAllAtOnce()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, _) = Open(env, a, a);
            var bar = Bar(w);
            Assert.True(bar.IsVisible);
            Assert.Equal(AllLabels, bar.Shown.Select(s => s.Label));
            Assert.Equal("Alt+F1/F2", bar.Shown.Single(s => s.Label == "Laufwerk links/rechts").KeyText);
            Assert.Equal("Strg+F3…F6", bar.Shown.Single(s => s.Label == "Sortieren").KeyText);

            // mit gehaltener Umschalttaste bleiben alle Plätze, wo sie sind
            w.KeyPress(Key.LeftShift, RawInputModifiers.Shift, PhysicalKey.ShiftLeft, null);
            Pump.Until(() => bar.IsHot("file.newFile"));
            Assert.Equal(AllLabels, bar.Shown.Select(s => s.Label));
            w.KeyRelease(Key.LeftShift, RawInputModifiers.None, PhysicalKey.ShiftLeft, null);
            w.Close();
        }

        [AvaloniaFact]
        public void Bar_UnavailableFaded_ClickShowsReason()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, _) = Open(env, a, a);
            var bar = Bar(w);

            // Cursor auf "..": Kopieren geht nicht – blass, nicht ausgeblendet; Neuer Ordner geht
            Assert.True(bar.IsFaded("file.copy"));
            Assert.Equal(FKeyBar.FadedOpacity, bar.ButtonFor("file.copy").Opacity);
            Assert.False(bar.IsFaded("file.mkdir"));
            Assert.Contains(bar.Shown, s => s.CommandIds.Contains("file.copy"));
            ClickButton(w, bar.ButtonFor("file.copy"));
            Pump.Until(() => MessageOf(w).Length > 0);
            Assert.Equal("„Kopieren“: nichts ausgewählt – mit ↑/↓ einen Eintrag wählen oder mit Leertaste markieren.", MessageOf(w));

            Press(w, Key.Down, PhysicalKey.ArrowDown);                         // auf eins.txt: Dateibefehle verfügbar
            Pump.Until(() => !bar.IsFaded("file.copy"));
            Assert.Equal(1.0, bar.ButtonFor("file.copy").Opacity);
            Assert.False(bar.IsFaded("view.file"));
            w.Close();
        }

        /// <summary>M5: Jeder Platz hat einen Namen für Bildschirmleser (Befehl und Taste); ein blasser nennt zusätzlich den Grund.</summary>
        [AvaloniaFact]
        public void Bar_AutomationName_AndReasonWhenFaded()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, _) = Open(env, a, a);
            var bar = Bar(w);
            foreach (FKeySlot s in bar.Shown)
                Assert.Equal(s.Label + " (" + s.KeyText + ")", AutomationProperties.GetName(bar.ButtonFor(s.CommandIds[0])));
            Assert.Equal("Kopieren (F5)", AutomationProperties.GetName(bar.ButtonFor("file.copy")));

            // auf "..": Kopieren blass, mit Grund; Neuer Ordner ohne
            Assert.True(bar.IsFaded("file.copy"));
            Assert.Equal("„Kopieren“: nichts ausgewählt – mit ↑/↓ einen Eintrag wählen oder mit Leertaste markieren.",
                AutomationProperties.GetHelpText(bar.ButtonFor("file.copy")));
            Assert.True(string.IsNullOrEmpty(AutomationProperties.GetHelpText(bar.ButtonFor("file.mkdir"))));

            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Pump.Until(() => !bar.IsFaded("file.copy"));
            Assert.True(string.IsNullOrEmpty(AutomationProperties.GetHelpText(bar.ButtonFor("file.copy"))));
            w.Close();
        }

        [AvaloniaFact]
        public void Bar_ModifierHeld_Highlights()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, _) = Open(env, a, a);
            var bar = Bar(w);
            Assert.DoesNotContain(bar.Shown, s => bar.IsHot(s.CommandIds[0]));

            w.KeyPress(Key.LeftShift, RawInputModifiers.Shift, PhysicalKey.ShiftLeft, null);
            Pump.Until(() => bar.IsHot("file.newFile"));
            Assert.True(bar.IsHot("file.deletePermanent"));
            Assert.False(bar.IsHot("file.copy"));
            Assert.False(bar.IsHot("view.sortName"));
            w.KeyRelease(Key.LeftShift, RawInputModifiers.None, PhysicalKey.ShiftLeft, null);
            Pump.Until(() => !bar.IsHot("file.newFile"));

            w.KeyPress(Key.LeftCtrl, RawInputModifiers.Control, PhysicalKey.ControlLeft, null);
            Pump.Until(() => bar.IsHot("view.sortName"));
            Assert.True(bar.IsHot("app.palette"));
            Assert.False(bar.IsHot("file.newFile"));
            w.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);

            w.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, null);
            Pump.Until(() => bar.IsHot("nav.drivesLeft"));
            Assert.False(bar.IsHot("view.sortName"));
            w.KeyRelease(Key.LeftAlt, RawInputModifiers.None, PhysicalKey.AltLeft, null);
            Pump.Until(() => !bar.IsHot("nav.drivesLeft"));
            w.Close();
        }

        [AvaloniaFact]
        public void Bar_Wraps_WhenNarrow()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, _) = Open(env, a, a);
            var bar = Bar(w);
            w.Width = 420;
            Pump.Until(() => bar.Shown.Select((_, i) => bar.ButtonFor(bar.Shown[i].CommandIds[0]).Bounds.Top).Distinct().Count() > 1);
            double[] tops = bar.Shown.Select(s => bar.ButtonFor(s.CommandIds[0]).Bounds.Top).Distinct().ToArray();
            Assert.True(tops.Length >= 2);
            Assert.All(bar.Shown, s => Assert.True(bar.ButtonFor(s.CommandIds[0]).Bounds.Right <= bar.Bounds.Width + 1));   // nichts ragt hinaus
            w.Close();
        }

        [AvaloniaFact]
        public void Bar_SortGroup_Click_OffersFour()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            var bar = Bar(w);
            ClickButton(w, bar.ButtonFor("view.sortName"));
            Pump.Until(() => bar.Choice is { IsOpen: true });
            var items = bar.Choice!.Items.OfType<MenuItem>().ToList();
            Assert.Equal(4, items.Count);
            Assert.Contains("Name", items[0].Header!.ToString());
            Assert.Equal(SortKey.Name, rt.Ws.Left.Active.View.Sort);

            items[3].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));      // „Größe“
            Pump.Until(() => rt.Ws.Left.Active.View.Sort == SortKey.Size);
            w.Close();
        }
    }
}
