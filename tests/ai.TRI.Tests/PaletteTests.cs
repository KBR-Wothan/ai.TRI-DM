using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using Aitri.Controls;
using Aitri.Dialogs;
using Aitri.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Befehlspalette, Schnellsprung, Favoriten, Laufwerksmenü, Musterabfrage, F-Tasten-Leiste und Befehlszeile – jeweils durch das
    /// echte Hauptfenster bedient (Tasten über die Tastenweiterleitung). Texte auf Deutsch, außer wo ausdrücklich Englisch geprüft wird.
    /// </summary>
    public sealed class PaletteTests : IDisposable
    {
        public void Dispose() => L.Init(L.Detect());   // Sprache für die übrigen Tests wie beim Start

        // ---- Hilfen ----

        static (MainWindow, AppRuntime) Open(TestEnv env, string left, string right, IPlatform? platform = null, string language = "de")
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = language });
            env.Session(left, right);
            var rt = env.Start(platform);
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);   // Verlauf geladen
            Pump.Loaded(rt);
            return (w, rt);
        }

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
        {
            w.KeyPress(key, mods, physical, null);
            w.KeyRelease(key, mods, physical, null);
            Pump.Until(() => true);
        }

        /// <summary>Wie eine echte Taste, die Text erzeugt: Tastendruck, Text, Loslassen.</summary>
        static void Type(Window w, PhysicalKey key, string text)
        {
            w.KeyPressQwerty(key, RawInputModifiers.None);
            w.KeyTextInput(text);
            w.KeyReleaseQwerty(key, RawInputModifiers.None);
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

        static FileListControl ListOf(Window w, string panel) => w.FindControl<FilePanel>(panel)!.FindControl<FileListControl>("List")!;

        static T WaitForDialog<T>(Window owner) where T : Window
        {
            T? d = null;
            Pump.Until(() => (d = owner.OwnedWindows.OfType<T>().FirstOrDefault(x => x.IsVisible)) != null);
            return d!;
        }

        // ---- Befehlspalette ----

        [AvaloniaFact]
        public void Palette_TypeKop_FirstHitCopy_EnterExecutes()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            var view = rt.Ws.Left.Active.View;
            Assert.True(view.TrySelect("eins.txt"));

            Press(w, Key.P, PhysicalKey.P, RawInputModifiers.Control);
            var palette = WaitForOverlay<CommandPalette>(w);
            Pump.Until(() => palette.QueryBox.IsFocused);
            w.KeyTextInput("kop");
            Pump.Until(() => palette.Items.Count > 0 && palette.Items[0].Id == "file.copy");
            Assert.Equal("Kopieren", palette.Items[0].Name);
            Assert.Equal(0, palette.SelectedIndex);
            Assert.Equal("", view.Filter);            // getippt wurde in die Palette, nicht in die Liste

            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitForOverlay<CopyDialog>(w);                                         // über die Registry ausgeführt: der Kopierdialog
            Assert.Equal("file.copy", rt.Commands.Recent.FirstOrDefault());
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Assert.Empty(rt.Services.Queue!.Jobs);
            Pump.Until(() => ListOf(w, "LeftPanel").IsFocused);
            w.Close();
        }

        [AvaloniaFact]
        public void Palette_HidesUnavailable()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);

            Press(w, Key.P, PhysicalKey.P, RawInputModifiers.Control);
            var palette = WaitForOverlay<CommandPalette>(w);
            var ids = palette.Items.Select(i => i.Id).ToList();
            Assert.Contains("tab.new", ids);
            Assert.Contains("nav.quickJump", ids);
            // nur ein Tab, kein Verlauf, keine Aufträge; die Palette selbst und cmdline.run gehören nie hinein
            foreach (string id in new[] { "tab.close", "tab.next", "nav.back", "nav.forward", "queue.cancelAll", "app.palette", "cmdline.run" })
                Assert.DoesNotContain(id, ids);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Assert.Empty(rt.Commands.Recent);         // Esc führt nichts aus

            Press(w, Key.T, PhysicalKey.T, RawInputModifiers.Control);
            Pump.Until(() => rt.Ws.Left.Tabs.Count == 2);
            Press(w, Key.P, PhysicalKey.P, RawInputModifiers.Control);
            palette = WaitForOverlay<CommandPalette>(w);
            Assert.Contains("tab.close", palette.Items.Select(i => i.Id));
            w.Close();
        }

        [AvaloniaFact]
        public void Palette_ShowsLocalizedShortcut()
        {
            // app.palette (Strg+P) selbst steht nicht in der Palette; geprüft wird dieselbe Anzeige an Strg+G und Strg+Umschalt+A
            foreach ((string lang, string quick, string none, string name) in new[]
            {
                ("de", "Strg+G", "Strg+Umschalt+A", "Schnellsprung"),
                ("en", "Ctrl+G", "Ctrl+Shift+A", "Quick jump"),
            })
            {
                using var env = new TestEnv();
                string a = env.Folder("a", "eins.txt");
                var (w, _) = Open(env, a, a, language: lang);

                Press(w, Key.P, PhysicalKey.P, RawInputModifiers.Control);
                var palette = WaitForOverlay<CommandPalette>(w);
                var q = palette.Items.Single(i => i.Id == "nav.quickJump");
                Assert.Equal(quick, q.Shortcut);
                Assert.Equal(name, q.Name);
                Assert.Equal(none, palette.Items.Single(i => i.Id == "sel.none").Shortcut);
                Assert.Equal("", palette.Items.Single(i => i.Id == "app.keymap").Shortcut);   // ohne Taste: nur über die Palette
                w.Close();
            }
        }

        [AvaloniaFact]
        public void Palette_EqualScores_RecentFirst_EmptyQueryShowsRecent()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);

            Press(w, Key.F6, PhysicalKey.F6, RawInputModifiers.Control);   // nach Größe sortieren
            Pump.Until(() => rt.Commands.Recent.FirstOrDefault() == "view.sortSize");

            Press(w, Key.P, PhysicalKey.P, RawInputModifiers.Control);
            var palette = WaitForOverlay<CommandPalette>(w);
            Assert.Equal("view.sortSize", palette.Items[0].Id);            // leere Eingabe: zuletzt benutzte oben, dann alle verfügbaren
            CommandContext c = w.NewContext();
            Assert.Equal(rt.Commands.All.Count(d => d.InPalette && rt.Commands.CanExecute(d.Id, c)), palette.Items.Count);

            // gleiche Wertung für alle vier: zuletzt benutzter zuerst, dann nach Name
            w.KeyTextInput("sortieren");
            Pump.Until(() => palette.Items.Count == 4);
            Assert.Equal(new[] { "view.sortSize", "view.sortDate", "view.sortExt", "view.sortName" }, palette.Items.Select(i => i.Id));

            // Pfeiltasten wählen, Enter führt den gewählten aus
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(2, palette.SelectedIndex);
            Press(w, Key.Up, PhysicalKey.ArrowUp);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => rt.Ws.Left.Active.View.Sort == SortKey.Modified);
            w.Close();
        }

        [AvaloniaFact]
        public void Overlay_ClickRowChooses_ClickBesideCancels_EscCancels()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            var (w, rt) = Open(env, a, a);
            var view = rt.Ws.Left.Active.View;
            int cursor = view.Cursor;

            // Klick neben die Palette: zu, nichts ausgeführt, die Liste darunter unberührt
            Press(w, Key.P, PhysicalKey.P, RawInputModifiers.Control);
            WaitForOverlay<CommandPalette>(w);
            var list = ListOf(w, "LeftPanel");
            var beside = list.TranslatePoint(new Point(10, list.RowRect(2)!.Value.Center.Y), w)!.Value;   // links neben der Palette
            w.MouseDown(beside, MouseButton.Left, RawInputModifiers.None);
            w.MouseUp(beside, MouseButton.Left, RawInputModifiers.None);
            WaitClosed(w);
            Assert.Equal(cursor, view.Cursor);
            Assert.Empty(rt.Commands.Recent);
            Pump.Until(() => list.IsFocused);

            // Klick auf eine Zeile: führt sie aus
            Press(w, Key.P, PhysicalKey.P, RawInputModifiers.Control);
            var palette = WaitForOverlay<CommandPalette>(w);
            w.KeyTextInput("datum");
            Pump.Until(() => palette.Items.Count == 1 && palette.Items[0].Id == "view.sortDate");
            var row = palette.FindControl<PickList>("List")!.RowContent(0)!;
            var at = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), w)!.Value;
            w.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
            w.MouseUp(at, MouseButton.Left, RawInputModifiers.None);
            WaitClosed(w);
            Pump.Until(() => view.Sort == SortKey.Modified);

            // Esc im Laufwerksmenü: zu, die Seite bleibt
            Press(w, Key.F1, PhysicalKey.F1, RawInputModifiers.Alt);
            WaitForOverlay<DriveMenu>(w);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Assert.Equal(a, rt.Ws.Left.Active.Path);
            Pump.Until(() => list.IsFocused);
            w.Close();
        }

        static void ClickAt(Window w, Visual v, Point local)
        {
            var at = v.TranslatePoint(local, w)!.Value;
            w.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
            w.MouseUp(at, MouseButton.Left, RawInputModifiers.None);
            Pump.Until(() => true);
        }

        [AvaloniaFact]
        public void Overlay_ClickOnNonFocusablePart_KeyboardStaysInOverlay_EscCloses()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            var (w, rt) = Open(env, a, a);
            var view = rt.Ws.Left.Active.View;
            rt.Services.Visits.Record(a, DateTime.UtcNow);

            // Palette: Klick auf den Hinweis „Kein passender Befehl“ und auf den Rand – Tasten gehen weiter in die Palette
            Press(w, Key.P, PhysicalKey.P, RawInputModifiers.Control);
            var palette = WaitForOverlay<CommandPalette>(w);
            w.KeyTextInput("qqqq");
            Pump.Until(() => palette.Items.Count == 0);
            var hint = palette.FindControl<TextBlock>("NoMatch")!;
            Assert.True(hint.IsEffectivelyVisible);
            ClickAt(w, hint, new Point(hint.Bounds.Width / 2, hint.Bounds.Height / 2));
            ClickAt(w, palette, new Point(2, 2));
            Assert.Same(palette, Overlays(w).Current);
            Type(w, PhysicalKey.X, "x");
            Assert.Equal("qqqqx", palette.QueryBox.Text);
            Assert.Equal("", view.Filter);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Assert.Equal("", view.Filter);

            // Schnellsprung: Klick auf die Hinweiszeile unten
            Press(w, Key.G, PhysicalKey.G, RawInputModifiers.Control);
            var jump = WaitForOverlay<QuickJumpDialog>(w);
            var help = jump.FindControl<TextBlock>("Help")!;
            ClickAt(w, help, new Point(help.Bounds.Width / 2, help.Bounds.Height / 2));
            Assert.Same(jump, Overlays(w).Current);
            Type(w, PhysicalKey.Y, "y");
            Assert.Equal("y", jump.QueryBox.Text);
            Assert.Equal("", view.Filter);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Pump.Until(() => ListOf(w, "LeftPanel").IsFocused);
            w.Close();
        }

        [AvaloniaFact]
        public void Overlay_FocusTakenAway_KeysNeverReachPanel_EscCloses()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            var (w, rt) = Open(env, a, a);
            var view = rt.Ws.Left.Active.View;
            var list = ListOf(w, "LeftPanel");

            // was auch immer der Überlagerung den Fokus nimmt (hier: die Liste dahinter selbst): Tasten erreichen das Panel nicht
            Press(w, Key.P, PhysicalKey.P, RawInputModifiers.Control);
            var palette = WaitForOverlay<CommandPalette>(w);
            list.Focus();
            Pump.Until(() => true);
            Type(w, PhysicalKey.Z, "z");
            Assert.Equal("", view.Filter);
            Assert.Equal("z", palette.QueryBox.Text);
            Assert.True(palette.IsKeyboardFocusWithin);

            list.Focus();
            Pump.Until(() => true);
            Press(w, Key.Escape, PhysicalKey.Escape);                         // Esc schließt trotzdem
            WaitClosed(w);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(1, view.Cursor);                                     // danach wieder normal
            w.Close();
        }

        // ---- Schnellsprung ----

        [AvaloniaFact]
        public void QuickJump_EnterNavigatesActivePanel()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("projekt-b", "x.txt"), c = env.Folder("c");
            var (w, rt) = Open(env, a, c);
            rt.Services.Visits.Record(b, DateTime.UtcNow);
            Press(w, Key.Tab, PhysicalKey.Tab);
            Assert.Equal(Side.Right, rt.Ws.ActiveSide);

            Press(w, Key.G, PhysicalKey.G, RawInputModifiers.Control);
            var jump = WaitForOverlay<QuickJumpDialog>(w);
            Pump.Until(() => jump.QueryBox.IsFocused);
            w.KeyTextInput("proj");
            Pump.Until(() => jump.Hits.Count == 1 && jump.Hits[0].Path == b);
            // der getippte Teil ist hervorgehoben
            var runs = jump.PathBlock(0).Inlines!.OfType<Run>().ToList();
            Assert.Contains(runs, r => string.Equals(r.Text, "proj", StringComparison.OrdinalIgnoreCase) && r.FontWeight == FontWeight.Bold);
            Assert.Equal(jump.Hits[0].Path, string.Concat(runs.Select(r => r.Text)));

            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => rt.Ws.Right.Active.Path == b && rt.Ws.Right.Active.State == LoadState.Idle);
            Assert.Equal(a, rt.Ws.Left.Active.Path);
            Pump.Until(() => ListOf(w, "RightPanel").IsFocused);
            w.Close();
        }

        [AvaloniaFact]
        public void QuickJump_DeleteRemovesVisit()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), x = env.Folder("alt-x"), y = env.Folder("alt-y"), z = env.Folder("fav-z");
            var (w, rt) = Open(env, a, a);
            rt.Services.Visits.Record(x, DateTime.UtcNow);
            rt.Services.Visits.Record(y, DateTime.UtcNow);
            rt.Services.Favorites.Items.Add(new Favorite("Zett", z, null));

            Press(w, Key.G, PhysicalKey.G, RawInputModifiers.Control);
            var jump = WaitForOverlay<QuickJumpDialog>(w);
            Assert.Equal(3, jump.Hits.Count);
            Assert.True(jump.Hits[0].IsFavorite);                         // Favoriten zuerst und mit Stern
            Assert.Equal("★", jump.StarText(0));
            Assert.Equal("", jump.StarText(1));

            w.KeyTextInput("alt-x");
            Pump.Until(() => jump.Hits.Count == 1 && jump.Hits[0].Path == x);
            Press(w, Key.Delete, PhysicalKey.Delete);
            Pump.Until(() => jump.Hits.Count == 0);
            Assert.DoesNotContain(rt.Services.Visits.All, v => v.Path == x);
            Assert.Contains(rt.Services.Visits.All, v => v.Path == y);
            Assert.Equal("alt-x", jump.QueryBox.Text);                    // Entf hat nichts aus dem Suchtext gelöscht

            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Assert.Equal(a, rt.Ws.Left.Active.Path);
            w.Close();
        }

        // ---- Favoriten ----

        [AvaloniaFact]
        public void Favorites_AddCurrent_AssignKey3_AltD3Navigates()
        {
            using var env = new TestEnv();
            string a = env.Folder("lieblinge", "eins.txt"), b = env.Folder("b", "zwei.txt");
            var (w, rt) = Open(env, a, a);

            Press(w, Key.D, PhysicalKey.D, RawInputModifiers.Control);
            var d = WaitForDialog<FavoritesDialog>(w);
            Pump.Until(() => d.FindControl<Button>("AddButton")!.IsFocused);   // ohne Favoriten: Fokus auf „hinzufügen“
            d.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.Alt);           // Zugriffstaste von „_Aktuellen Ordner hinzufügen“
            d.KeyReleaseQwerty(PhysicalKey.A, RawInputModifiers.Alt);
            Pump.Until(() => d.Entries.Count == 1);
            Assert.Equal(new Favorite("lieblinge", a, null), d.Entries[0]);

            d.KeyPressQwerty(PhysicalKey.Digit3, RawInputModifiers.None);     // Ziffer in der Liste = Taste Alt+3
            d.KeyTextInput("3");
            d.KeyReleaseQwerty(PhysicalKey.Digit3, RawInputModifiers.None);
            Pump.Until(() => d.Entries[0].Key == 3);
            Assert.Equal("Alt+3", d.FindControl<ComboBox>("KeyBox")!.SelectedItem as string);

            d.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);      // Standardknopf OK
            Pump.Until(() => !d.IsVisible);
            Assert.Equal(new[] { new Favorite("lieblinge", a, 3) }, rt.Services.Favorites.Items);
            Pump.Until(() => File.Exists(Path.Combine(env.SettingsDir, SettingsStore.FavoritesFile)));   // sofort gespeichert
            Assert.Equal(3, env.Store.Load<Favorites>(SettingsStore.FavoritesFile).Items.Single().Key);

            _ = rt.Ws.Left.Active.NavigateAsync(b);
            Pump.Until(() => rt.Ws.Left.Active.Path == b && rt.Ws.Left.Active.State == LoadState.Idle);
            Pump.Until(() => ListOf(w, "LeftPanel").IsFocused);
            Press(w, Key.D3, PhysicalKey.Digit3, RawInputModifiers.Alt);
            Pump.Until(() => rt.Ws.Left.Active.Path == a && rt.Ws.Left.Active.State == LoadState.Idle);
            w.Close();
        }

        [AvaloniaFact]
        public void Favorites_ReorderAltUpDown_KeysUnique_EscCancels()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), f1 = env.Folder("f1"), f2 = env.Folder("f2"), f3 = env.Folder("f3");
            var (w, rt) = Open(env, a, a);
            var start = new List<Favorite> { new("Eins", f1, 1), new("Zwei", f2, null), new("Drei", f3, null) };
            rt.Services.Favorites.Items = new List<Favorite>(start);

            // Esc verwirft alle Änderungen
            Press(w, Key.D, PhysicalKey.D, RawInputModifiers.Control);
            var d = WaitForDialog<FavoritesDialog>(w);
            var list = d.FindControl<ListBox>("List")!;
            Pump.Until(() => list.IsKeyboardFocusWithin && list.SelectedIndex == 0);
            d.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
            Pump.Until(() => d.Entries[1].Name == "Eins");
            d.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Pump.Until(() => !d.IsVisible);
            Assert.Equal(start, rt.Services.Favorites.Items);

            // Drei nach oben, Taste 1 dorthin (Eins verliert sie), Name ändern, OK
            Press(w, Key.D, PhysicalKey.D, RawInputModifiers.Control);
            d = WaitForDialog<FavoritesDialog>(w);
            list = d.FindControl<ListBox>("List")!;
            Pump.Until(() => list.IsKeyboardFocusWithin);
            d.KeyPressQwerty(PhysicalKey.End, RawInputModifiers.None);
            Pump.Until(() => list.SelectedIndex == 2);
            d.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            Pump.Until(() => list.SelectedIndex == 1 && d.Entries[1].Name == "Drei");
            d.KeyPressQwerty(PhysicalKey.Digit1, RawInputModifiers.None);
            Pump.Until(() => d.Entries[1].Key == 1);
            Assert.Null(d.Entries[0].Key);
            d.FindControl<TextBox>("NameBox")!.Text = "Drittens";
            Pump.Until(() => d.Entries[1].Name == "Drittens");
            d.FindControl<Button>("OkButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => !d.IsVisible);
            Assert.Equal(new[] { new Favorite("Eins", f1, null), new Favorite("Drittens", f3, 1), new Favorite("Zwei", f2, null) },
                rt.Services.Favorites.Items);
            w.Close();
        }

        /// <summary>Pfad "D:backup" (ohne Trennzeichen nach dem Laufwerk) wird wie in der Pfadleiste zu "D:\backup" – nicht zu "D:\ackup".</summary>
        [AvaloniaFact]
        public void Favorites_DriveWithoutSeparator_StoredAsDriveRoot()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            var (w, rt) = Open(env, a, a);
            rt.Services.Favorites.Items = new List<Favorite> { new("Sicherung", a, null) };

            Press(w, Key.D, PhysicalKey.D, RawInputModifiers.Control);
            var d = WaitForDialog<FavoritesDialog>(w);
            Pump.Until(() => d.FindControl<ListBox>("List")!.SelectedIndex == 0);
            d.FindControl<TextBox>("PathBox")!.Text = "D:backup";
            Pump.Until(() => d.Entries[0].Path == "D:backup");
            d.FindControl<Button>("OkButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => !d.IsVisible);
            Assert.Equal(new[] { new Favorite("Sicherung", @"D:\backup", null) }, rt.Services.Favorites.Items);
            w.Close();
        }

        // ---- Laufwerksmenü ----

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void DriveMenu_TypeLetter_Selects()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), sys = env.Folder("system"), fav = env.Folder("fav");
            char own = char.ToUpperInvariant(env.Data[0]);
            char[] other = "ABXYZ".Where(ch => ch != own).Take(2).ToArray();
            string floppy = other[0] + ":\\", net = other[1] + ":\\";
            var gate = new ManualResetEventSlim(false);
            var platform = new FakePlatform
            {
                DrivesGate = gate,
                DriveList =
                [
                    new DriveEntry(floppy, "Diskette", DriveKind.Removable, 0, 0),
                    new DriveEntry(net, "Archiv", DriveKind.Network, 1L << 30, 4L << 30),
                    new DriveEntry(sys, "System", DriveKind.Fixed, 5_000_000_000, 10_000_000_000),
                ],
            };
            try
            {
                var (w, rt) = Open(env, a, a, platform);
                rt.Services.Favorites.Items.Add(new Favorite("Lieblingsordner", fav, 2));

                Press(w, Key.F2, PhysicalKey.F2, RawInputModifiers.Alt);   // rechte Seite
                var menu = WaitForOverlay<DriveMenu>(w);
                // sofort da: „…“ statt der Laufwerke (die noch hängen), danach die Favoriten
                Assert.Equal("…", menu.Entries[0].Text);
                Assert.False(menu.Entries[0].Selectable);
                Assert.Equal(fav, menu.Entries[^1].Path);
                Assert.Contains("Lieblingsordner", menu.Entries[^1].Text);

                // am rechten Panel verankert
                var right = w.FindControl<FilePanel>("RightPanel")!;
                Assert.True(menu.TranslatePoint(new Point(0, 0), w)!.Value.X >= right.TranslatePoint(new Point(0, 0), w)!.Value.X);

                // Buchstabe schon vor den Laufwerken getippt: wird gewählt, sobald sie da sind
                w.KeyTextInput(char.ToLowerInvariant(other[1]).ToString());
                gate.Set();
                Pump.Until(() => menu.Entries.Any(e => e.Path == sys));
                Assert.False(platform.DrivesOnUiThread);
                // lokale Laufwerke, dann Netzlaufwerke, dann Favoriten
                Assert.Equal(new[] { floppy, sys, net, fav }, menu.Entries.Where(e => e.Selectable).Select(e => e.Path));
                Assert.Equal(net, menu.SelectedPath);
                var sysEntry = menu.Entries.Single(e => e.Path == sys);
                Assert.Contains("System", sysEntry.Text);
                Assert.Contains(L.F("{0} frei", Format.Size(5_000_000_000, FileColumns.Culture)), sysEntry.Text);

                w.KeyTextInput(char.ToLowerInvariant(own).ToString());
                Pump.Until(() => menu.SelectedPath == sys);
                Assert.Equal(a, rt.Ws.Right.Active.Path);                 // Tippen wählt nur

                Press(w, Key.Enter, PhysicalKey.Enter);
                WaitClosed(w);
                Pump.Until(() => rt.Ws.Right.Active.Path == sys && rt.Ws.Right.Active.State == LoadState.Idle);
                Assert.Equal(Side.Right, rt.Ws.ActiveSide);
                Assert.Equal(a, rt.Ws.Left.Active.Path);
                w.Close();
            }
            finally { gate.Set(); }
        }

        // ---- Muster ----

        [AvaloniaFact]
        public void Pattern_NumPlus_DefaultStarDotStar_RemembersLast()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.pdf", "drei.txt");
            var (w, rt) = Open(env, a, a);
            var view = rt.Ws.Left.Active.View;
            string[] Marked() => view.Visible.Where(i => i.Marked).Select(i => i.Entry.Name).OrderBy(n => n).ToArray();

            Type(w, PhysicalKey.NumPadAdd, "+");
            var prompt = WaitForOverlay<PatternPrompt>(w);
            Assert.Equal("Markieren nach Muster", prompt.Title);
            Pump.Until(() => prompt.PatternBox.IsFocused);
            Assert.Equal("*.*", prompt.PatternBox.Text);                  // das „+“ der Taste landet nicht im Feld
            w.KeyTextInput("*.txt");                                       // ersetzt die markierte Vorgabe
            Assert.Equal("*.txt", prompt.PatternBox.Text);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => Marked().Length == 2);
            Assert.Equal(new[] { "drei.txt", "eins.txt" }, Marked());

            // Num−: andere Überschrift, letztes Muster vorgegeben; Esc ändert nichts
            Type(w, PhysicalKey.NumPadSubtract, "-");
            prompt = WaitForOverlay<PatternPrompt>(w);
            Assert.Equal("Markierung nach Muster aufheben", prompt.Title);
            Assert.Equal("*.txt", prompt.PatternBox.Text);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Assert.Equal(2, Marked().Length);
            Pump.Until(() => ListOf(w, "LeftPanel").IsFocused);

            Type(w, PhysicalKey.NumPadSubtract, "-");
            prompt = WaitForOverlay<PatternPrompt>(w);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => Marked().Length == 0);
            Assert.Equal("", view.Filter);
            w.Close();
        }

        // ---- F-Tasten-Leiste ----

        static FKeyBar Bar(Window w) => w.FindControl<FKeyBar>("FKeys")!;

        static string? IdOf(FKeyBar bar, string key) => bar.Shown.FirstOrDefault(k => k.Key == key)?.Id;

        static string[] KeysOf(FKeyBar bar) => bar.Shown.Select(k => k.Key).ToArray();

        [AvaloniaFact]
        public void FKeyBar_ShiftHeld_ShowsShiftF8()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, _) = Open(env, a, a);
            var bar = Bar(w);
            Assert.True(bar.IsVisible);
            Press(w, Key.Down, PhysicalKey.ArrowDown);                         // von ".." auf eins.txt: Dateibefehle verfügbar
            Pump.Until(() => IdOf(bar, "F8") == "file.delete");
            Assert.Equal("In den Papierkorb", bar.Shown.Single(k => k.Key == "F8").Label);

            w.KeyPress(Key.LeftShift, RawInputModifiers.Shift, PhysicalKey.ShiftLeft, null);
            Pump.Until(() => IdOf(bar, "F8") == "file.deletePermanent");
            Assert.Equal("Endgültig löschen", bar.Shown.Single(k => k.Key == "F8").Label);
            Assert.Equal("file.newFile", IdOf(bar, "F4"));
            Assert.Equal("file.rename", IdOf(bar, "F6"));
            Assert.Equal("view.fileBuiltin", IdOf(bar, "F3"));
            Assert.Null(IdOf(bar, "F5"));

            w.KeyRelease(Key.LeftShift, RawInputModifiers.None, PhysicalKey.ShiftLeft, null);
            Pump.Until(() => IdOf(bar, "F8") == "file.delete");
            Assert.Equal("file.copy", IdOf(bar, "F5"));
            w.Close();
        }

        [AvaloniaFact]
        public void FKeyBar_OnlyAvailable_ViewEditOnFiles()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            Directory.CreateDirectory(Path.Combine(a, "ordner"));
            var (w, rt) = Open(env, a, a);
            var bar = Bar(w);

            // nur Tasten mit verfügbarem Befehl: auf ".." nur „Neuer Ordner“; auf einem Ordner Ansehen (F3 nennt den Grund), nicht
            // Bearbeiten; auf einer Datei Ansehen (F3) und Bearbeiten (F4)
            Assert.Equal(new[] { "F7" }, KeysOf(bar));
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Pump.Until(() => KeysOf(bar).SequenceEqual(new[] { "F2", "F3", "F5", "F6", "F7", "F8" }));
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Pump.Until(() => KeysOf(bar).SequenceEqual(new[] { "F2", "F3", "F4", "F5", "F6", "F7", "F8" }));
            Assert.Equal("Ansehen", bar.Shown.Single(k => k.Key == "F3").Label);
            Assert.Equal("Bearbeiten", bar.Shown.Single(k => k.Key == "F4").Label);
            CommandContext c = w.NewContext();
            Assert.All(bar.Shown, k => Assert.True(rt.Commands.CanExecute(k.Id, c)));

            w.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, null);
            Pump.Until(() => bar.Shown.Select(k => k.Key).SequenceEqual(new[] { "F1", "F2", "F4" }));
            w.KeyRelease(Key.LeftAlt, RawInputModifiers.None, PhysicalKey.AltLeft, null);

            // mit Strg: Sortieren auf F3 … F6; ein Klick führt den Befehl aus
            w.KeyPress(Key.LeftCtrl, RawInputModifiers.Control, PhysicalKey.ControlLeft, null);
            Pump.Until(() => bar.Shown.Select(k => k.Key).SequenceEqual(new[] { "F3", "F4", "F5", "F6" }));
            Assert.Equal("view.sortSize", IdOf(bar, "F6"));
            var button = bar.ButtonFor("F6");
            var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), w)!.Value;
            w.MouseDown(at, MouseButton.Left, RawInputModifiers.Control);
            w.MouseUp(at, MouseButton.Left, RawInputModifiers.Control);
            Pump.Until(() => rt.Ws.Left.Active.View.Sort == SortKey.Size);
            w.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
            Pump.Until(() => IdOf(bar, "F5") == "file.copy");
            Assert.True(ListOf(w, "LeftPanel").IsFocused);                 // der Klick nimmt der Liste den Fokus nicht
            w.Close();
        }

        [AvaloniaFact]
        public void FKeyBar_EmptyFolder_HidesUnavailable_FollowsNavigationAndMarks()
        {
            using var env = new TestEnv();
            string leer = env.Folder("leer"), b = env.Folder("b", "eins.txt", "zwei.txt");
            var (w, rt) = Open(env, leer, leer);
            var bar = Bar(w);
            var tab = rt.Ws.Left.Active;

            // leerer Ordner: nichts zu kopieren, verschieben, löschen, umbenennen – nur „Neuer Ordner“
            Assert.Equal(new[] { "F7" }, KeysOf(bar));
            Assert.Null(IdOf(bar, "F5"));

            // nach dem Wechsel in einen Ordner mit Dateien: Klick auf eine Datei, dann markieren
            _ = tab.NavigateAsync(b);
            Pump.Until(() => tab.Path == b && tab.State == LoadState.Idle);
            Pump.Until(() => KeysOf(bar).SequenceEqual(new[] { "F7" }));     // Cursor auf ".."
            var list = ListOf(w, "LeftPanel");
            ClickAt(w, list, list.RowRect(1)!.Value.Center);                  // Maus: Cursor auf eins.txt
            Pump.Until(() => IdOf(bar, "F2") == "file.rename");
            Press(w, Key.Insert, PhysicalKey.Insert);                         // markiert eins.txt, Cursor auf zwei.txt
            Pump.Until(() => IdOf(bar, "F5") == "file.copy");
            Press(w, Key.Up, PhysicalKey.ArrowUp);
            Press(w, Key.Up, PhysicalKey.ArrowUp);                            // Cursor wieder auf "..", Markierung bleibt: F5 bleibt
            Assert.Equal("..", tab.View.Current!.Entry.Name);
            Pump.Until(() => true);
            Assert.Equal("file.copy", IdOf(bar, "F5"));
            Assert.Null(IdOf(bar, "F2"));                                     // Umbenennen braucht einen Eintrag unter dem Cursor

            // zurück in den leeren Ordner: wieder nur F7
            _ = tab.NavigateAsync(leer);
            Pump.Until(() => tab.Path == leer && tab.State == LoadState.Idle);
            Pump.Until(() => KeysOf(bar).SequenceEqual(new[] { "F7" }));
            w.Close();
        }

        // ---- Befehlszeile ----

        static CommandLine Cmd(Window w) => w.FindControl<CommandLine>("CmdLine")!;

        [AvaloniaFact]
        public void CommandLine_CtrlEnter_InsertsName()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei drei.txt");
            var (w, rt) = Open(env, a, a);
            var view = rt.Ws.Left.Active.View;
            var cmd = Cmd(w);
            var input = cmd.InputBox;
            Assert.Equal(a + ">", cmd.PromptText);
            Assert.True(view.TrySelect("eins.txt"));

            // aus der Liste: Name an der Einfügemarke, Fokus in die Befehlszeile
            Press(w, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
            Pump.Until(() => input.IsFocused);
            Assert.Equal("eins.txt ", input.Text);
            w.KeyTextInput("x");
            Assert.Equal("eins.txt x", input.Text);
            Assert.Equal("", view.Filter);

            // Esc: zurück in die Liste; Strg+Umschalt+Enter fügt den vollständigen Pfad ein (mit Leerzeichen in Anführungszeichen)
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => ListOf(w, "LeftPanel").IsFocused);
            Assert.True(view.TrySelect("zwei drei.txt"));
            Press(w, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control | RawInputModifiers.Shift);
            Pump.Until(() => input.IsFocused);
            string quoted = "\"" + Path.Combine(a, "zwei drei.txt") + "\" ";
            Assert.Equal("eins.txt x" + quoted, input.Text);

            // in der Befehlszeile selbst: Strg+Enter fügt an der Einfügemarke ein
            input.CaretIndex = 0;
            input.SelectionStart = input.SelectionEnd = 0;
            Press(w, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
            Pump.Until(() => input.Text!.StartsWith("\"zwei drei.txt\" "));
            Assert.Equal("\"zwei drei.txt\" eins.txt x" + quoted, input.Text);
            Assert.True(input.IsFocused);
            w.Close();
        }

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void CommandLine_EnterRunsInTerminal_HistoryUpDown_EscBack()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt"), b = env.Folder("b");
            var platform = new FakePlatform();
            var (w, rt) = Open(env, a, b, platform);
            var cmd = Cmd(w);
            var input = cmd.InputBox;

            Press(w, Key.K, PhysicalKey.K, RawInputModifiers.Control);
            Pump.Until(() => input.IsFocused);
            w.KeyTextInput("echo eins");
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => platform.TerminalRuns.Count == 1 && input.Text == "");
            Assert.Equal(("echo eins", a), platform.TerminalRuns.Single());
            Assert.True(input.IsFocused);
            w.KeyTextInput("echo zwei");
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => platform.TerminalRuns.Count == 2 && input.Text == "");

            w.KeyTextInput("ent");                                             // Entwurf bleibt beim Blättern erhalten
            Press(w, Key.Up, PhysicalKey.ArrowUp);
            Assert.Equal("echo zwei", input.Text);
            Press(w, Key.Up, PhysicalKey.ArrowUp);
            Assert.Equal("echo eins", input.Text);
            Press(w, Key.Up, PhysicalKey.ArrowUp);
            Assert.Equal("echo eins", input.Text);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal("echo zwei", input.Text);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal("ent", input.Text);

            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => ListOf(w, "LeftPanel").IsFocused);
            Assert.Equal("", rt.Ws.Left.Active.View.Filter);
            Press(w, Key.Tab, PhysicalKey.Tab);                               // Eingabeaufforderung folgt dem aktiven Panel
            Pump.Until(() => cmd.PromptText == b + ">");

            // Tab in der Befehlszeile: zurück ins aktive (rechte) Panel
            Press(w, Key.K, PhysicalKey.K, RawInputModifiers.Control);
            Pump.Until(() => input.IsFocused);
            Press(w, Key.Tab, PhysicalKey.Tab);
            Pump.Until(() => ListOf(w, "RightPanel").IsFocused);
            Assert.Equal(Side.Right, rt.Ws.ActiveSide);

            // Verlauf: höchstens 50, nur zur Laufzeit
            Press(w, Key.K, PhysicalKey.K, RawInputModifiers.Control);
            Pump.Until(() => input.IsFocused);
            input.Text = "";
            for (int i = 1; i <= 52; i++)
            {
                w.KeyTextInput("c" + i.ToString(CultureInfo.InvariantCulture));
                Press(w, Key.Enter, PhysicalKey.Enter);
                Pump.Until(() => input.Text == "");
            }
            Pump.Until(() => platform.TerminalRuns.Count == 54);
            Assert.Equal(50, cmd.History.Count);
            Assert.Equal("c52", cmd.History[^1]);
            Assert.Equal("c3", cmd.History[0]);
            Assert.All(platform.TerminalRuns.Skip(2), r => Assert.Equal(b, r.Dir));
            w.Close();
        }
    }
}
