using System;
using System.Collections.Generic;
using System.Linq;
using Aitri.Dialogs;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Einstellungen als Zentrale (Knöpfe „Tastenbelegung“, „Spalten“, „Favoriten“ in der Gruppe „Bedienung“) und die Favoriten als
    /// Überlagerung im Hauptfenster (B8).
    /// </summary>
    public sealed class SettingsHubTests : IDisposable
    {
        public void Dispose()
        {
            L.Init(L.Detect());
            App.ApplyTheme(ThemeMode.System);
        }

        static (MainWindow, AppRuntime) Open(TestEnv env, string left, string right)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            env.Session(left, right);
            var rt = env.Start();
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            return (w, rt);
        }

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None, string? symbol = null)
        {
            w.KeyPress(key, mods, physical, symbol);
            w.KeyRelease(key, mods, physical, symbol);
            Pump.Until(() => true);
        }

        static void Click(Button b)
        {
            b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => true);
        }

        static OverlayHost Overlays(Window w) => w.FindControl<OverlayHost>("Overlays")!;

        static T WaitForOverlay<T>(Window w) where T : Overlay
        {
            T? o = null;
            Pump.Until(() => (o = Overlays(w).Current as T) != null);
            return o!;
        }

        static void WaitClosed(Window w) => Pump.Until(() => Overlays(w).Current == null);

        static SettingsWindow OpenSettings(Window w)
        {
            Press(w, Key.OemComma, PhysicalKey.Comma, RawInputModifiers.Control);   // Strg+, (app.settings)
            w.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
            var s = WaitForOverlay<SettingsWindow>(w);
            Pump.Until(() => s.SearchBox.IsFocused);
            return s;
        }

        [AvaloniaFact]
        public void Settings_HubButtons_OpenKeyMapColumnsFavorites()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            var (w, rt) = Open(env, a, a);

            var s = OpenSettings(w);
            Assert.True(s.GroupVisible("operation"));
            Assert.Equal("Bedienung", s.GroupHeader("operation"));

            Click(s.KeyMapButton);
            var keys = WaitForOverlay<KeyMapWindow>(w);
            Assert.True(s.IsClosed);                  // das neue Überlagerung ersetzt die Einstellungen
            Assert.True(s.WasDisplaced);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => keys.IsClosed);
            WaitClosed(w);

            s = OpenSettings(w);
            Click(s.ColumnsButton);
            var columns = WaitForOverlay<ColumnsDialog>(w);
            Assert.True(s.IsClosed);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => columns.IsClosed);
            WaitClosed(w);

            s = OpenSettings(w);
            Click(s.FavoritesButton);
            var favorites = WaitForOverlay<FavoritesDialog>(w);
            Assert.True(s.IsClosed);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => favorites.IsClosed);
            WaitClosed(w);
            w.Close();
        }

        [AvaloniaFact]
        public void Settings_Search_FindsHubButtons()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            var (w, rt) = Open(env, a, a);
            var s = OpenSettings(w);

            w.KeyTextInput("Spalten");
            Pump.Until(() => s.VisibleOptions.SequenceEqual(new[] { "columns" }));
            Assert.True(s.GroupVisible("operation"));
            Assert.False(s.GroupVisible("appearance"));
            Assert.False(s.NoMatchVisible);

            s.SearchBox.Text = "favoriten";
            Pump.Until(() => s.VisibleOptions.SequenceEqual(new[] { "favorites" }));
            s.SearchBox.Text = "tastenbelegung";
            Pump.Until(() => s.VisibleOptions.SequenceEqual(new[] { "keyMap" }));
            s.SearchBox.Text = "";
            Pump.Until(() => s.VisibleOptions.Count > 3);
            Assert.Contains("keyMap", s.VisibleOptions);
            w.Close();
        }

        [AvaloniaFact]
        public void Favorites_IsOverlay_EscCloses()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), f1 = env.Folder("f1");
            var (w, rt) = Open(env, a, a);
            var start = new List<Favorite> { new("Eins", f1, 1) };
            rt.Services.Favorites.Items = new List<Favorite>(start);

            Press(w, Key.D, PhysicalKey.D, RawInputModifiers.Control);
            var d = WaitForOverlay<FavoritesDialog>(w);
            Assert.Same(d, Overlays(w).Current);       // im Hauptfenster, kein eigenes Fenster
            Assert.Empty(w.OwnedWindows);
            Pump.Until(() => d.FindControl<ListBox>("List")!.IsKeyboardFocusWithin);

            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => d.IsClosed);
            WaitClosed(w);
            Assert.Null(d.Result.Result);
            Assert.Equal(start, rt.Services.Favorites.Items);
            w.Close();
        }

        [AvaloniaFact]
        public void Favorites_Empty_ShowsHint()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            var (w, rt) = Open(env, a, a);
            rt.Services.Favorites.Items = new List<Favorite>();

            Press(w, Key.D, PhysicalKey.D, RawInputModifiers.Control);
            var d = WaitForOverlay<FavoritesDialog>(w);
            var hint = d.FindControl<TextBlock>("EmptyHint")!;
            Assert.True(hint.IsVisible);
            Assert.Contains("Noch keine Favoriten", hint.Text);
            Assert.Contains("Aktuellen Ordner hinzufügen", hint.Text);

            Click(d.FindControl<Button>("AddButton")!);
            Pump.Until(() => d.Entries.Count == 1);
            Assert.False(hint.IsVisible);

            Click(d.FindControl<Button>("RemoveButton")!);
            Pump.Until(() => d.Entries.Count == 0);
            Assert.True(hint.IsVisible);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            w.Close();
        }
    }
}
