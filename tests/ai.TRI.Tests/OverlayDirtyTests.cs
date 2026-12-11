using System;
using System.Collections.Generic;
using System.Linq;
using Aitri.Dialogs;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Ein Klick neben einen Dialog (Überlagerung im Hauptfenster) bzw. das Schließen seines Fensters über die Titelleiste verwirft keine
    /// ungespeicherten Änderungen: der Dialog bleibt offen, ein Hinweis sagt wie weiter. Ohne Änderungen schließt der Klick wie bisher;
    /// Esc und „Abbrechen“ verwerfen weiter ohne Rückfrage.
    /// </summary>
    public sealed class OverlayDirtyTests : IDisposable
    {
        const string Hint = "Ungespeicherte Änderungen – Esc verwirft sie.";

        public OverlayDirtyTests() => L.Init("de");
        public void Dispose() => L.Init(L.Detect());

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

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
        {
            w.KeyPress(key, mods, physical, null);
            w.KeyRelease(key, mods, physical, null);
            Pump.Until(() => true);
        }

        static OverlayHost Overlays(Window w) => w.FindControl<OverlayHost>("Overlays")!;

        static string MessageOf(Window w) => w.FindControl<TextBlock>("MessageText")!.Text ?? "";

        static FavoritesDialog OpenFavorites(Window w, AppRuntime rt, string folder)
        {
            rt.Services.Favorites.Items = new List<Favorite> { new("Eins", folder, 1), new("Zwei", folder, null) };
            Press(w, Key.D, PhysicalKey.D, RawInputModifiers.Control);
            FavoritesDialog? d = null;
            Pump.Until(() => (d = Overlays(w).Current as FavoritesDialog) != null);
            Pump.Until(() => d!.FindControl<ListBox>("List")!.IsKeyboardFocusWithin && d!.AcceptsInput);
            return d!;
        }

        /// <summary>Klick auf die Fläche des Hosts neben der Überlagerung (obere linke Ecke, die der Dialog nicht deckt).</summary>
        static void ClickBeside(Window w, Overlay overlay)
        {
            OverlayHost host = Overlays(w);
            Point at = host.TranslatePoint(new Point(2, 2), w)!.Value;
            Assert.False(new Rect(overlay.TranslatePoint(new Point(0, 0), w)!.Value, overlay.Bounds.Size).Contains(at), "der Punkt liegt im Dialog");
            w.MouseDown(at, MouseButton.Left);
            w.MouseUp(at, MouseButton.Left);
            Pump.Until(() => true);
        }

        [AvaloniaFact]
        public void Favorites_ClickOutside_WithChanges_StaysOpen_ShowsHint()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            var (w, rt) = Open(env, a, a);
            var d = OpenFavorites(w, rt, a);
            Assert.False(d.HasUnsaved);
            w.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Alt);   // Reihenfolge ändern
            Pump.Until(() => d.Entries[0].Name == "Zwei");
            Assert.True(d.HasUnsaved);

            ClickBeside(w, d);

            Assert.False(d.IsClosed);
            Assert.Same(d, Overlays(w).Current);
            Assert.Equal(Hint, MessageOf(w));
            Assert.Equal("Eins", rt.Services.Favorites.Items[0].Name);   // nichts übernommen, nichts verworfen
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => d.IsClosed);
            w.Close();
        }

        [AvaloniaFact]
        public void Favorites_ChangeUndone_CountsAsNoChange()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            var (w, rt) = Open(env, a, a);
            var d = OpenFavorites(w, rt, a);
            w.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
            Pump.Until(() => d.Entries[0].Name == "Zwei");
            Assert.True(d.HasUnsaved);
            w.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            Pump.Until(() => d.Entries[0].Name == "Eins");
            Assert.False(d.HasUnsaved);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => d.IsClosed);
            w.Close();
        }

        [AvaloniaFact]
        public void Favorites_ClickOutside_NoChanges_Closes()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            var (w, rt) = Open(env, a, a);
            var d = OpenFavorites(w, rt, a);

            ClickBeside(w, d);

            Pump.Until(() => d.IsClosed);
            Assert.Null(Overlays(w).Current);
            Assert.DoesNotContain("Ungespeichert", MessageOf(w));
            w.Close();
        }

        [AvaloniaFact]
        public void Favorites_Esc_WithChanges_Discards()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            var (w, rt) = Open(env, a, a);
            var d = OpenFavorites(w, rt, a);
            w.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
            Pump.Until(() => d.Entries[0].Name == "Zwei");

            Press(w, Key.Escape, PhysicalKey.Escape);

            Pump.Until(() => d.IsClosed);
            Assert.Null(d.Result.Result);
            Assert.Equal("Eins", rt.Services.Favorites.Items[0].Name);
            w.Close();
        }

        /// <summary>
        /// Esc mit Umschalt-, Strg- oder Alt-Taste ist kein Abbrechen: der Dialog mit Änderungen bleibt offen, nichts wird verworfen
        /// (auch der Abbrechen-Knopf mit IsCancel wird dabei nicht ausgelöst). Esc allein verwirft wie bisher.
        /// </summary>
        [AvaloniaTheory]
        [InlineData(RawInputModifiers.Shift)]
        [InlineData(RawInputModifiers.Control)]
        [InlineData(RawInputModifiers.Alt)]
        public void Favorites_EscWithModifier_WithChanges_StaysOpen(RawInputModifiers mods)
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            var (w, rt) = Open(env, a, a);
            var d = OpenFavorites(w, rt, a);
            w.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
            Pump.Until(() => d.Entries[0].Name == "Zwei");
            Assert.True(d.HasUnsaved);

            Press(w, Key.Escape, PhysicalKey.Escape, mods);

            Assert.False(d.IsClosed);
            Assert.Same(d, Overlays(w).Current);
            Assert.True(d.HasUnsaved);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => d.IsClosed);
            Assert.Null(d.Result.Result);
            w.Close();
        }

        // ---- Mehrfach-Umbenennen ----

        [AvaloniaTheory]
        [InlineData(RawInputModifiers.Shift)]
        [InlineData(RawInputModifiers.Control)]
        [InlineData(RawInputModifiers.Alt)]
        public void MultiRename_EscWithModifier_WithChanges_StaysOpen(RawInputModifiers mods)
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            var (w, rt) = Open(env, a, a);
            var d = OpenRename(w, rt, "eins.txt", "zwei.txt");
            var list = d.FindControl<ListBox>("PreviewList")!;
            list.SelectedIndex = 1;
            d.FocusList();
            Pump.Until(() => list.IsKeyboardFocusWithin);
            Press(w, Key.F2, PhysicalKey.F2);
            Pump.Until(() => d.EditBox is { IsFocused: true });
            d.EditBox!.Text = "Sonder.txt";
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => d.PreviewCurrent && d.HasUnsaved && d.IsKeyboardFocusWithin);

            Press(w, Key.Escape, PhysicalKey.Escape, mods);

            Assert.False(d.IsClosed);
            Assert.Same(d, Overlays(w).Current);
            Assert.True(d.HasUnsaved);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => d.IsClosed);
            w.Close();
        }

        static MultiRenameDialog OpenRename(Window w, AppRuntime rt, params string[] names)
        {
            foreach (string n in names)
            {
                Assert.True(rt.Ws.Left.Active.View.TrySelect(n), n);
                rt.Ws.Left.Active.View.ToggleMark();
            }
            Press(w, Key.M, PhysicalKey.M, RawInputModifiers.Control);
            MultiRenameDialog? d = null;
            Pump.Until(() => (d = Overlays(w).Current as MultiRenameDialog) != null);
            Pump.Until(() => d!.GuardOver && d.PreviewCurrent);
            return d!;
        }

        [AvaloniaFact]
        public void MultiRename_ClickOutside_WithHandEditedName_StaysOpen_ShowsHint()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            var (w, rt) = Open(env, a, a);
            var d = OpenRename(w, rt, "eins.txt", "zwei.txt");
            Assert.False(d.HasUnsaved);
            var list = d.FindControl<ListBox>("PreviewList")!;
            list.SelectedIndex = 1;
            d.FocusList();
            Pump.Until(() => list.IsKeyboardFocusWithin);
            Press(w, Key.F2, PhysicalKey.F2);
            Pump.Until(() => d.EditBox is { IsFocused: true });
            d.EditBox!.Text = "Sonder.txt";
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => d.PreviewCurrent && d.NewNames.SequenceEqual(new[] { "eins.txt", "Sonder.txt" }));
            Assert.True(d.HasUnsaved);

            ClickBeside(w, d);

            Assert.False(d.IsClosed);
            Assert.Same(d, Overlays(w).Current);
            Assert.Equal(Hint, MessageOf(w));
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => d.IsClosed);
            w.Close();
        }

        [AvaloniaFact]
        public void MultiRename_ClickOutside_NoChanges_Closes()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            var (w, rt) = Open(env, a, a);
            var d = OpenRename(w, rt, "eins.txt", "zwei.txt");

            ClickBeside(w, d);

            Pump.Until(() => d.IsClosed);
            Assert.Null(Overlays(w).Current);
            w.Close();
        }

        [AvaloniaFact]
        public void MultiRename_RuleFieldOnly_IsNotDirty_ClickOutsideCloses()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            var (w, rt) = Open(env, a, a);
            var d = OpenRename(w, rt, "eins.txt", "zwei.txt");
            d.FindControl<TextBox>("NameInput")!.Text = "Foto-[C]";
            Pump.Until(() => d.PreviewCurrent && d.NewNames.SequenceEqual(new[] { "Foto-1.txt", "Foto-2.txt" }));
            Assert.False(d.HasUnsaved);

            ClickBeside(w, d);

            Pump.Until(() => d.IsClosed);
            Assert.Null(Overlays(w).Current);
            w.Close();
        }

        [AvaloniaFact]
        public void SenderList_ClickOutside_WithChanges_StaysOpen()
        {
            var owner = new Window { Width = 800, Height = 600 };
            owner.Show();
            var dialog = new SenderListDialog(new SenderList());
            _ = OverlayWindow.ShowAsync(owner, dialog);
            OverlayWindow? dw = null;
            Pump.Until(() => (dw = owner.OwnedWindows.OfType<OverlayWindow>().FirstOrDefault(x => x.IsVisible)) != null);
            Assert.False(dialog.HasUnsaved);

            dialog.FindControl<TextBox>("LongInput")!.Text = "Musterbank AG";
            dialog.FindControl<TextBox>("ShortInput")!.Text = "Musterbank";
            dialog.FindControl<Button>("AddButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => dialog.Lines.Length == 1);
            Assert.True(dialog.HasUnsaved);

            dw!.Close();   // Titelleiste: das Fenster ist die „Fläche neben dem Dialog“
            Pump.Until(() => true);

            Assert.True(dw.IsVisible);
            Assert.False(dialog.IsClosed);
            Assert.Equal(Hint, dialog.HintText);

            dw.Close();   // zweimal hilft nicht: der Hinweis bleibt, nichts wird verworfen
            Pump.Until(() => true);
            Assert.False(dialog.IsClosed);

            dialog.Cancel();   // programmatisch/Esc: verwirft ohne Rückfrage
            Pump.Until(() => !dw.IsVisible);
            owner.Close();
        }

        [AvaloniaFact]
        public void SenderList_Close_NoChanges_Closes()
        {
            var owner = new Window { Width = 800, Height = 600 };
            owner.Show();
            var dialog = new SenderListDialog(new SenderList());
            _ = OverlayWindow.ShowAsync(owner, dialog);
            OverlayWindow? dw = null;
            Pump.Until(() => (dw = owner.OwnedWindows.OfType<OverlayWindow>().FirstOrDefault(x => x.IsVisible)) != null);

            dw!.Close();

            Pump.Until(() => dialog.IsClosed && !dw.IsVisible);
            owner.Close();
        }
    }
}
