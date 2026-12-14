using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Controls;
using Aitri.Dialogs;
using Aitri.Views;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Einstellungen, Tastenbelegung und Spaltenauswahl – durch das echte Hauptfenster bedient. Änderungen wirken sofort und stehen gleich
    /// in den Einstellungsdateien. Texte auf Deutsch, außer wo das Umschalten der Sprache geprüft wird.
    /// </summary>
    public sealed class SettingsUiTests : IDisposable
    {
        public void Dispose()
        {
            // Sprache und Thema gelten für die ganze Anwendung: für die übrigen Tests wie beim Start
            L.Init(L.Detect());
            App.ApplyTheme(ThemeMode.System);
        }

        // ---- Hilfen ----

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

        /// <summary>Wie eine echte Taste, die Text erzeugt: Tastendruck, Text, Loslassen.</summary>
        static void Type(Window w, PhysicalKey key, string text)
        {
            w.KeyPressQwerty(key, RawInputModifiers.None);
            w.KeyTextInput(text);
            w.KeyReleaseQwerty(key, RawInputModifiers.None);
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

        static T WaitForDialog<T>(Window owner) where T : Window
        {
            T? d = null;
            Pump.Until(() => (d = owner.OwnedWindows.OfType<T>().FirstOrDefault(x => x.IsVisible)) != null);
            return d!;
        }

        static FilePanel PanelOf(Window w, string name) => w.FindControl<FilePanel>(name)!;

        static FileListControl ListOf(Window w, string panel) => PanelOf(w, panel).FindControl<FileListControl>("List")!;

        static ColumnHeader HeaderOf(Window w, string panel) => PanelOf(w, panel).FindControl<ColumnHeader>("Header")!;

        static string StatusOf(Window w, string panel)
            => PanelOf(w, panel).FindControl<PanelStatus>("Status")!.FindControl<TextBlock>("SummaryText")!.Text ?? "";

        static FKeyBar Bar(Window w) => w.FindControl<FKeyBar>("FKeys")!;

        static string? LabelOf(FKeyBar bar, string commandId) => bar.Shown.FirstOrDefault(k => k.CommandIds.Contains(commandId))?.Label;

        static string MessageOf(Window w) => w.FindControl<TextBlock>("MessageText")!.Text ?? "";

        /// <summary>settings.json, wie sie gerade auf der Platte steht (ohne das Speichern des Programms zu behindern).</summary>
        static AppSettings Saved(TestEnv env) => env.Peek<AppSettings>(SettingsStore.SettingsFile);

        /// <summary>keys.json, wie sie gerade auf der Platte steht ("" ohne Datei).</summary>
        static string SavedKeys(TestEnv env) => env.PeekText(SettingsStore.KeysFile);

        static SettingsWindow OpenSettings(Window w)
        {
            Press(w, Key.OemComma, PhysicalKey.Comma, RawInputModifiers.Control);   // Strg+, (app.settings)
            w.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);   // Strg wieder los (F-Tasten-Leiste ohne Strg)
            var s = WaitForOverlay<SettingsWindow>(w);
            Pump.Until(() => s.SearchBox.IsFocused);
            return s;
        }

        static KeyMapWindow OpenKeyMap(MainWindow w)
        {
            w.Execute("app.keymap");
            var k = WaitForOverlay<KeyMapWindow>(w);
            Pump.Until(() => k.SearchBox.IsFocused);
            return k;
        }

        static KeyChord Chord(string s) => KeyChord.Parse(s);

        /// <summary>Ein Auftrag, der sofort fertig ist.</summary>
        sealed class QuickJob : Job
        {
            public override string Title => "Probe";

            protected override Task RunAsync(JobContext ctx) => Task.CompletedTask;
        }

        // ---- Einstellungen ----

        [AvaloniaFact]
        public void Settings_SearchFiltersOptions()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);

            var s = OpenSettings(w);
            string[] all = s.VisibleOptions.ToArray();
            foreach (string id in new[] { "theme", "font", "fontSize", "compact", "language", "hidden", "confirmRecycle", "copyVerify", "place" })
                Assert.Contains(id, all);
            Assert.True(s.GroupVisible("appearance"));

            // nach dem Namen der Option; Gruppen ohne Treffer verschwinden samt Überschrift
            w.KeyTextInput("papierkorb");
            Pump.Until(() => s.VisibleOptions.SequenceEqual(new[] { "confirmRecycle" }));
            Assert.False(s.GroupVisible("appearance"));
            Assert.False(s.GroupVisible("language"));
            Assert.True(s.GroupVisible("files"));
            Assert.False(s.NoMatchVisible);

            // der Name der Gruppe zeigt alle ihre Optionen, die Unterüberschrift der Kopier-Vorgaben zählt mit
            s.SearchBox.Text = "aussehen";
            Pump.Until(() => s.VisibleOptions.SequenceEqual(new[] { "theme", "font", "fontSize", "mark", "compact" }));
            s.SearchBox.Text = "kopieren";
            Pump.Until(() => s.VisibleOptions.SequenceEqual(new[] { "copyVerify", "copyKeepTimes", "copyKeepAttributes", "copyOnlyNewer" }));

            s.SearchBox.Text = "xyz";
            Pump.Until(() => s.VisibleOptions.Count == 0);
            Assert.True(s.NoMatchVisible);

            // leer: wieder alles; Enter im Suchfeld springt zur ersten passenden Option (schließt nicht), Leertaste schaltet sie
            s.SearchBox.Text = "";
            Pump.Until(() => s.VisibleOptions.SequenceEqual(all));
            w.KeyTextInput("versteckt");
            Pump.Until(() => s.VisibleOptions.SequenceEqual(new[] { "hidden" }));
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => s.HiddenBox.IsFocused);
            Assert.Same(s, Overlays(w).Current);
            Press(w, Key.Space, PhysicalKey.Space);
            Pump.Until(() => rt.Services.Settings.ShowHidden);

            // Tab-Reihenfolge wie gezeigt: Suchfeld, Tastenvorlage und die drei Knöpfe von „Anpassen“, Thema, Schriftart …, zuletzt
            // „Schließen“ (Umschalt+Tab vom Suchfeld aus)
            s.SearchBox.Text = "";
            s.SearchBox.Focus(NavigationMethod.Tab);
            Press(w, Key.Tab, PhysicalKey.Tab);
            Pump.Until(() => s.KeysTemplateBox.IsFocused);
            foreach (Button hub in new[] { s.KeyMapButton, s.ColumnsButton, s.FavoritesButton })
            {
                Press(w, Key.Tab, PhysicalKey.Tab);
                Pump.Until(() => hub.IsFocused);
            }
            Press(w, Key.Tab, PhysicalKey.Tab);
            Pump.Until(() => s.ThemeBox.IsFocused);
            Press(w, Key.Tab, PhysicalKey.Tab);
            Pump.Until(() => s.FontBox.IsFocused);
            s.SearchBox.Focus(NavigationMethod.Tab);
            Press(w, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
            Pump.Until(() => s.CloseButton.IsFocused);

            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Pump.Until(() => ListOf(w, "LeftPanel").IsFocused);
            w.Close();
        }

        [AvaloniaFact]
        public void Settings_ThemeDark_AppliesImmediately_Saved()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            var s = OpenSettings(w);
            Assert.Equal(0, s.ThemeBox.SelectedIndex);                       // wie das System

            // per Tastatur: Alt+T (Zugriffstaste „_Thema“), ↓ wählt „Hell“
            Press(w, Key.T, PhysicalKey.T, RawInputModifiers.Alt, "t");
            Pump.Until(() => s.ThemeBox.IsFocused);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Pump.Until(() => rt.Services.Settings.Theme == ThemeMode.Light);
            Assert.Equal(ThemeVariant.Light, Application.Current!.RequestedThemeVariant);

            s.ThemeBox.SelectedIndex = 2;                                    // Dunkel
            Pump.Until(() => rt.Services.Settings.Theme == ThemeMode.Dark);
            Assert.Equal(ThemeVariant.Dark, Application.Current!.RequestedThemeVariant);
            Assert.Equal(ThemeVariant.Dark, w.ActualThemeVariant);
            Assert.Same(s, Overlays(w).Current);                             // wirkt, ohne das Fenster zu schließen
            Pump.Until(() => Saved(env).Theme == ThemeMode.Dark);           // und ist gleich gespeichert

            // Schrift und kompakte Zeilen: sofort in beiden Listen und Spaltenköpfen
            s.SizeBox.Value = 17;
            Pump.Until(() => ListOf(w, "LeftPanel").FontSize == 17 && ListOf(w, "RightPanel").FontSize == 17);
            Assert.Equal(17, HeaderOf(w, "LeftPanel").FontSize);
            s.CompactBox.Focus(NavigationMethod.Tab);
            Press(w, Key.Space, PhysicalKey.Space);
            Pump.Until(() => ListOf(w, "LeftPanel").Compact && ListOf(w, "RightPanel").Compact);
            Pump.Until(() => Saved(env) is { FontSize: 17, Compact: true, Theme: ThemeMode.Dark });

            // zurück auf „wie das System“
            s.ThemeBox.SelectedIndex = 0;
            Pump.Until(() => Application.Current.RequestedThemeVariant == ThemeVariant.Default);
            Pump.Until(() => Saved(env).Theme == ThemeMode.System);
            w.Close();
        }

        /// <summary>Im Einstellungsfenster hat jede Zugriffstaste genau eine Bedeutung (deutsch und englisch; auch die Gruppe KI und die Knöpfe zum Hinzufügen).</summary>
        [AvaloniaTheory]
        [InlineData("de")]
        [InlineData("en")]
        public void Settings_AccessKeys_Unique(string lang)
        {
            L.Init(lang);
            try
            {
                var s = new SettingsWindow();
                var keys = new List<(char Key, string Text)>();
                foreach (Control c in s.GetLogicalDescendants().OfType<Control>())
                {
                    // alles, was eine Zugriffstaste tragen kann: Beschriftungen, Knöpfe (auch Kästchen und Wahlknöpfe, die von Button
                    // abgeleitet sind), Menüpunkte und Reiter, soweit vorhanden
                    string? text = c switch
                    {
                        Label l => l.Content as string,
                        Button b => b.Content as string,
                        MenuItem m => m.Header as string,
                        TabItem t => t.Header as string,
                        _ => null,
                    };
                    int at = text?.IndexOf('_') ?? -1;
                    if (text == null || at < 0 || at + 1 >= text.Length) continue;
                    Assert.Equal(text.IndexOf('_'), text.LastIndexOf('_'));
                    keys.Add((char.ToLowerInvariant(text[at + 1]), text));
                }
                Assert.True(keys.Count >= 15, $"{lang}: zu wenige Zugriffstasten gefunden ({keys.Count})");
                Assert.Contains(keys, k => k.Text == L.T("_Markierung"));
                // jeder Knopf hat eine (auch „Anbieter entfernen“ und „Schließen“)
                foreach (Button b in s.GetLogicalDescendants().OfType<Button>())
                    Assert.True((b.Content as string ?? "").Contains('_'), $"{lang}: {b.Name} „{b.Content}“ ohne Zugriffstaste");
                foreach (var g in keys.GroupBy(k => k.Key).Where(g => g.Count() > 1))
                    Assert.Fail($"{lang}: Zugriffstaste „{g.Key}“ doppelt: {string.Join(" | ", g.Select(k => k.Text))}");
            }
            finally { L.Init(L.Detect()); }
        }

        /// <summary>
        /// I5 (R49): Lange bestehende Zugriffstasten bleiben – „Rückfrage vor dem Löschen in den Papierkorb“ ist auf Deutsch Alt+R (seit Stand 1),
        /// auf Englisch Alt+S (Stand von main). Das Kästchen des Infobereichs (es ändert den Autostart-Eintrag) hat eine eigene, freie Taste:
        /// Alt+J bzw. Alt+Y – Muskelgedächtnis ändert keine Systemeinstellung.
        /// </summary>
        [AvaloniaTheory]
        [InlineData("de", 'r', 'j')]
        [InlineData("en", 's', 'y')]
        public void Settings_AccessKeys_LongStandingKept(string lang, char recycle, char tray)
        {
            L.Init(lang);
            try
            {
                var s = new SettingsWindow();
                static char Key(CheckBox b)
                {
                    string text = b.Content as string ?? "";
                    int at = text.IndexOf('_');
                    return at >= 0 && at + 1 < text.Length ? char.ToLowerInvariant(text[at + 1]) : '\0';
                }
                Assert.Equal(recycle, Key(s.FindControl<CheckBox>("RecycleBox")!));
                Assert.Equal(tray, Key(s.FindControl<CheckBox>("TrayAtLogonBox")!));
            }
            finally { L.Init(L.Detect()); }
        }

        [AvaloniaFact]
        public void Settings_FilesOptions_ApplyToAllTabs_Saved()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt"), b = env.Folder("b");
            var (w, rt) = Open(env, a, b);
            Press(w, Key.T, PhysicalKey.T, RawInputModifiers.Control);       // zweiter Tab links
            Pump.Until(() => rt.Ws.Left.Tabs.Count == 2);

            var s = OpenSettings(w);
            Assert.Equal(false, s.HiddenBox.IsChecked);
            Assert.Equal(true, s.RecycleBox.IsChecked);
            s.HiddenBox.Focus(NavigationMethod.Tab);
            Press(w, Key.Space, PhysicalKey.Space);
            Pump.Until(() => rt.Services.Settings.ShowHidden);
            Assert.All(rt.Ws.Left.Tabs.Concat(rt.Ws.Right.Tabs), t => Assert.True(t.View.ShowHidden));

            s.RecycleBox.Focus(NavigationMethod.Tab);
            Press(w, Key.Space, PhysicalKey.Space);
            s.VerifyBox.Focus(NavigationMethod.Tab);
            Press(w, Key.Space, PhysicalKey.Space);
            Pump.Until(() => !rt.Services.Settings.ConfirmRecycle && rt.Services.Settings.Copy.Verify);
            Pump.Until(() => Saved(env) is { ShowHidden: true, ConfirmRecycle: false, Copy.Verify: true });

            // Enter auf einem Kästchen: Standardknopf (Schließen), das Kästchen bleibt
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Assert.True(rt.Services.Settings.Copy.Verify);

            // die Kopier-Vorgabe gilt für den nächsten Kopierdialog
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Press(w, Key.F5, PhysicalKey.F5);
            var copy = WaitForOverlay<CopyDialog>(w);
            Assert.Equal(true, copy.VerifyBox.IsChecked);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            w.Close();
        }

        [AvaloniaFact]
        public void Settings_PlaceShown_HintWhenNotWritable()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            var (w, _) = Open(env, a, a);
            var s = OpenSettings(w);
            Assert.Contains(env.SettingsDir, s.PlaceText);
            Assert.Contains("portabel", s.PlaceText);
            Assert.False(s.PlaceWarningVisible);                           // hier kann gespeichert werden
            w.Close();

            // nicht beschreibbar (APPDATA): Hinweis, dass nicht gespeichert wird
            L.Init("de");
            var place = new SettingsPlace(Path.Combine(env.Root, "nirgends"), Portable: false, CanSave: false, Warning: "x");
            var notWritable = new SettingsWindow(new AppSettings(), place, Array.Empty<string>(), _ => { });
            Assert.Contains("APPDATA", notWritable.PlaceText);
            Assert.True(notWritable.PlaceWarningVisible);
        }

        [AvaloniaFact]
        public void Settings_LanguageEn_RetranslatesOpenWindow()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            var left = PanelOf(w, "LeftPanel");
            var bar = Bar(w);
            Press(w, Key.Down, PhysicalKey.ArrowDown);                      // eins.txt: „Kopieren“ auf F5 in der Leiste
            Pump.Until(() => LabelOf(bar, "file.copy") == "Kopieren");
            Assert.Equal("Linkes Panel", AutomationProperties.GetName(left));
            Assert.StartsWith("0 von 1 markiert", StatusOf(w, "LeftPanel"));
            Pump.Until(() => HeaderOf(w, "LeftPanel").DrawnTitles.Contains("Größe"));
            var job = new QuickJob();                                        // ein fertiger Auftrag in der Auftragsanzeige
            rt.Services.Queue!.Enqueue(job);
            var queue = w.FindControl<QueueBar>("Queue")!;
            Pump.Until(() => job.IsFinished && queue.DismissButton(job) is { IsVisible: true });
            Assert.Equal("Ausblenden", queue.DismissButton(job)!.Content);

            var s = OpenSettings(w);
            Assert.Equal("Aussehen", s.GroupHeader("appearance"));
            Assert.Equal(1, s.LanguageBox.SelectedIndex);                    // Deutsch (0 = wie das System)

            s.LanguageBox.SelectedIndex = 2;                                 // English
            Pump.Until(() => L.Current == "en");
            // die offene Überlagerung selbst: Überschriften, Auswahllisten, Knöpfe, Suchfeld
            Assert.Equal("Appearance", s.GroupHeader("appearance"));
            Assert.Equal("Dark", s.ThemeItems[2]);
            Assert.Equal("_Close", s.CloseButton.Content);
            Assert.Equal("Search settings …", s.SearchBox.PlaceholderText);
            Assert.Same(s, Overlays(w).Current);
            // das Fenster dahinter: F-Tasten-Leiste, Statuszeile, Spaltenkopf, Pfadleiste, Bedienhilfen
            Assert.Equal("Copy", LabelOf(bar, "file.copy"));
            Assert.Equal("Left panel", AutomationProperties.GetName(left));
            Assert.Equal("New tab", ToolTip.GetTip(left.FindControl<TabStrip>("TabBar")!.FindControl<Button>("NewTabButton")!));
            Assert.StartsWith("0 of 1 marked", StatusOf(w, "LeftPanel"));
            Assert.Equal("Folders on this level", ToolTip.GetTip(left.FindControl<PathBar>("PathLine")!.DropButtons[0]));
            Assert.Equal("Hide", queue.DismissButton(job)!.Content);
            Assert.Contains("Done", queue.RowText(job));
            Pump.Until(() => HeaderOf(w, "LeftPanel").DrawnTitles.Contains("Size"));
            Pump.Until(() => Saved(env).Language == "en");

            // und zurück: alles wieder deutsch
            s.LanguageBox.SelectedIndex = 1;
            Pump.Until(() => L.Current == "de");
            Assert.Equal("Aussehen", s.GroupHeader("appearance"));
            Assert.Equal("Dunkel", s.ThemeItems[2]);
            Assert.Equal("Kopieren", LabelOf(bar, "file.copy"));
            Assert.Equal("Linkes Panel", AutomationProperties.GetName(left));
            Pump.Until(() => HeaderOf(w, "LeftPanel").DrawnTitles.Contains("Größe"));
            Pump.Until(() => Saved(env).Language == "de");
            Assert.Equal("de", rt.Services.Settings.Language);
            w.Close();
        }

        [AvaloniaFact]
        public void Settings_SaveFails_Notifies_KeepsWorking()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            var (w, rt) = Open(env, a, a);
            var s = OpenSettings(w);
            // die Zwischendatei des Speicherns ist gesperrt: Speichern scheitert
            using (new FileStream(Path.Combine(env.SettingsDir, SettingsStore.SettingsFile + ".tmp"), FileMode.Create, FileAccess.Write, FileShare.None))
            {
                s.ThemeBox.SelectedIndex = 1;                                // Hell
                Pump.Until(() => MessageOf(w).StartsWith("Die Einstellungen konnten nicht gespeichert werden", StringComparison.Ordinal));
            }
            Assert.Equal(ThemeVariant.Light, Application.Current!.RequestedThemeVariant);   // wirkt trotzdem
            Assert.Same(s, Overlays(w).Current);

            // der nächste Versuch gelingt
            s.ThemeBox.SelectedIndex = 2;
            Pump.Until(() => Saved(env).Theme == ThemeMode.Dark);
            Assert.Equal(ThemeMode.Dark, rt.Services.Settings.Theme);
            w.Close();
        }

        // ---- Tastenbelegung ----

        [AvaloniaFact]
        public void KeyMap_RecordNewKey_ConflictShown()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);

            // über die Befehlspalette (app.keymap hat keine Taste)
            Press(w, Key.P, PhysicalKey.P, RawInputModifiers.Control);
            var palette = WaitForOverlay<CommandPalette>(w);
            w.KeyTextInput("tastenbelegung");
            Pump.Until(() => palette.Items.Count > 0 && palette.Items[0].Id == "app.keymap");
            Press(w, Key.Enter, PhysicalKey.Enter);
            var k = WaitForOverlay<KeyMapWindow>(w);
            Pump.Until(() => k.SearchBox.IsFocused);
            Assert.Contains(k.Rows, r => r.Id == "app.keymap" && r.Chord == null);          // ohne Taste: eine leere Zeile

            w.KeyTextInput("neuer tab");
            // trifft auch „In neuem Tab öffnen“ (ohne Taste, dahinter)
            Pump.Until(() => k.Rows.Count == 2 && k.Rows[0].Id == "tab.new" && k.Rows[1].Id == "nav.openInNewTab");
            Assert.Equal("Neuer Tab", k.Rows[0].Name);
            Assert.Equal("Strg+T", k.Rows[0].KeyText);
            Assert.Equal("", k.Rows[0].Conflict);

            // Enter nimmt auf: der nächste Tastendruck ist die neue Taste (hier F5, schon auf „Kopieren“)
            Press(w, Key.Enter, PhysicalKey.Enter);
            Assert.True(k.IsRecording);
            Assert.Contains("Neuer Tab", k.HintText);
            Press(w, Key.F5, PhysicalKey.F5);
            Pump.Until(() => !k.IsRecording);
            Assert.Equal(new[] { Chord("Ctrl+T"), Chord("F5") }, w.Keys.For("tab.new"));
            Assert.Equal("neuer tab", k.SearchBox.Text);
            Assert.Equal(3, k.Rows.Count);
            Assert.Equal(1, k.SelectedIndex);                                // die neue Taste ist gewählt
            // Konflikt rot, mit dem Namen des anderen Befehls – auf beiden Seiten
            Assert.Equal(Chord("F5"), k.Rows[1].Chord);
            Assert.Contains("Kopieren", k.Rows[1].Conflict);
            Assert.True(k.IsConflictShown(1));
            Assert.False(k.IsConflictShown(0));
            k.SearchBox.Text = "F5";
            Pump.Until(() => k.Rows.Any(r => r.Id == "file.copy"));
            int copy = k.Rows.ToList().FindIndex(r => r.Id == "file.copy");
            Assert.Contains("Neuer Tab", k.Rows[copy].Conflict);
            Assert.True(k.IsConflictShown(copy));
            // gleich gespeichert
            Pump.Until(() => SavedKeys(env).Contains("tab.new"));
            Assert.Same(rt.Services.Keys, w.Keys);

            // wirkt sofort: F-Tasten-Leiste und Taste (die eigene Änderung geht der Vorlage vor)
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Pump.Until(() => ListOf(w, "LeftPanel").IsFocused);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Pump.Until(() => LabelOf(Bar(w), "file.copy") == null);          // F5 gehört jetzt „Neuer Tab“: „Kopieren“ zeigt keine falsche Taste
            Press(w, Key.F5, PhysicalKey.F5);
            Pump.Until(() => rt.Ws.Left.Tabs.Count == 2);
            Assert.Empty(rt.Services.Queue!.Jobs);
            w.Close();
        }

        [AvaloniaFact]
        public void KeyMap_ReservedCtrl1_Rejected()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, _) = Open(env, a, a);
            var k = OpenKeyMap(w);
            w.KeyTextInput("neuer tab");
            Pump.Until(() => k.Rows.Count == 2 && k.Rows[0].Id == "tab.new");

            Press(w, Key.Enter, PhysicalKey.Enter);
            Assert.True(k.IsRecording);
            Press(w, Key.D1, PhysicalKey.Digit1, RawInputModifiers.Control, "1");
            Pump.Until(() => !k.IsRecording);
            Assert.True(k.HintIsError);
            Assert.Equal("Strg+1 ist für die Bereichsumschaltung reserviert.", k.HintText);
            Assert.Equal(new[] { Chord("Ctrl+T") }, w.Keys.For("tab.new"));
            Assert.False(w.Keys.HasOverrides);
            Assert.Equal("", SavedKeys(env));

            // Doppelklick nimmt ebenfalls auf; Esc beim Aufnehmen bricht nur das Aufnehmen ab
            var row = k.FindControl<PickList>("List")!.RowContent(0)!;
            var at = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), w)!.Value;
            w.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
            w.MouseUp(at, MouseButton.Left, RawInputModifiers.None);
            w.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
            w.MouseUp(at, MouseButton.Left, RawInputModifiers.None);
            Pump.Until(() => k.IsRecording);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Assert.False(k.IsRecording);
            Assert.Same(k, Overlays(w).Current);
            Assert.True(k.ListHasFocus);                                     // ein Klick in die Liste gibt ihr den Fokus
            Press(w, Key.Enter, PhysicalKey.Enter);
            Assert.True(k.IsRecording);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Assert.False(k.IsRecording);
            Assert.Same(k, Overlays(w).Current);
            Assert.False(w.Keys.HasOverrides);

            // Tasten des Lostippens (Ruling R30): Buchstabe und Leertaste ohne Strg/Alt abgelehnt, die Aufnahme läuft weiter, ihr Text
            // landet nirgends
            Press(w, Key.Enter, PhysicalKey.Enter);
            Type(w, PhysicalKey.Q, "q");
            Assert.True(k.IsRecording);
            Assert.True(k.HintIsError);
            Assert.Contains("Lostippen", k.HintText);
            Type(w, PhysicalKey.Space, " ");
            Assert.True(k.IsRecording);
            w.KeyPress(Key.OemPlus, RawInputModifiers.None, PhysicalKey.Equal, "+");   // „+“ der Haupttastatur: Text, abgelehnt
            w.KeyTextInput("+");
            w.KeyRelease(Key.OemPlus, RawInputModifiers.None, PhysicalKey.Equal, "+");
            Pump.Until(() => true);
            Assert.True(k.IsRecording);
            Assert.True(k.HintIsError);
            Assert.Equal("neuer tab", k.SearchBox.Text);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Assert.False(k.IsRecording);
            Assert.Equal(new[] { Chord("Ctrl+T") }, w.Keys.For("tab.new"));
            Assert.False(w.Keys.HasOverrides);

            // Ziffernblock + ist eine benannte Taste (wie in den Vorlagen für „Nach Muster markieren“): aufgenommen, ihr Text nirgends
            Press(w, Key.Enter, PhysicalKey.Enter);
            Type(w, PhysicalKey.NumPadAdd, "+");
            Pump.Until(() => !k.IsRecording);
            Assert.Equal(new[] { Chord("Ctrl+T"), Chord("Add") }, w.Keys.For("tab.new"));
            Assert.Equal("neuer tab", k.SearchBox.Text);
            Assert.Contains("Nach Muster markieren", k.Rows[k.SelectedIndex].Conflict);
            Press(w, Key.Delete, PhysicalKey.Delete, RawInputModifiers.Control);
            Pump.Until(() => !w.Keys.HasOverrides);
            Assert.Equal(new[] { Chord("Ctrl+T") }, w.Keys.For("tab.new"));

            // Strg+Q dagegen schon. Entf im Suchfeld bearbeitet nur den Text; Strg+Entf entfernt die gewählte Taste
            Press(w, Key.Enter, PhysicalKey.Enter);
            Press(w, Key.Q, PhysicalKey.Q, RawInputModifiers.Control);
            Pump.Until(() => !k.IsRecording);
            Assert.Equal(new[] { Chord("Ctrl+T"), Chord("Ctrl+Q") }, w.Keys.For("tab.new"));
            Assert.Equal(Chord("Ctrl+Q"), k.Rows[k.SelectedIndex].Chord);
            k.SearchBox.Focus(NavigationMethod.Tab);
            k.SearchBox.CaretIndex = 0;
            Press(w, Key.Delete, PhysicalKey.Delete);
            Assert.Equal("euer tab", k.SearchBox.Text);
            Assert.Equal(2, w.Keys.For("tab.new").Count);
            k.SearchBox.Text = "neuer tab";
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(Chord("Ctrl+Q"), k.Rows[k.SelectedIndex].Chord);
            Press(w, Key.Delete, PhysicalKey.Delete, RawInputModifiers.Control);
            Pump.Until(() => w.Keys.For("tab.new").Count == 1);
            Assert.False(w.Keys.HasOverrides);
            Assert.Equal("neuer tab", k.SearchBox.Text);
            Pump.Until(() => SavedKeys(env).Length > 0 && !SavedKeys(env).Contains("tab.new"));

            // beim Aufnehmen gehören auch Zugriffstasten (Alt+E = „Exportieren“) und Tab der Aufnahme
            bool picked = false;
            k.PickFile = _ =>
            {
                picked = true;
                return Task.FromResult<string?>(null);
            };
            Press(w, Key.Enter, PhysicalKey.Enter);
            Press(w, Key.E, PhysicalKey.E, RawInputModifiers.Alt, "e");
            Pump.Until(() => !k.IsRecording);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Press(w, Key.Tab, PhysicalKey.Tab);
            Pump.Until(() => !k.IsRecording);
            Assert.Equal(new[] { Chord("Ctrl+T"), Chord("Alt+E"), Chord("Tab") }, w.Keys.For("tab.new"));
            Assert.False(picked);
            Assert.True(k.SearchBox.IsFocused);
            Assert.Contains("Panel wechseln", k.Rows[k.SelectedIndex].Conflict);   // Tab liegt schon auf „Panel wechseln“

            // Tab (nicht beim Aufnehmen) führt in die Liste: dort entfernt Entf die gewählte Taste; Tippen geht zurück ins Suchfeld
            Press(w, Key.Tab, PhysicalKey.Tab);
            Pump.Until(() => k.ListHasFocus);
            Assert.Equal(Chord("Tab"), k.Rows[k.SelectedIndex].Chord);
            Press(w, Key.Delete, PhysicalKey.Delete);
            Pump.Until(() => w.Keys.For("tab.new").Count == 2);
            Assert.Equal(new[] { Chord("Ctrl+T"), Chord("Alt+E") }, w.Keys.For("tab.new"));
            Assert.True(k.ListHasFocus);
            Type(w, PhysicalKey.X, "x");
            Pump.Until(() => k.SearchBox.IsFocused);
            Assert.Equal("neuer tabx", k.SearchBox.Text);

            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            w.Close();
        }

        [AvaloniaFact]
        public void KeyMap_KeyOnlyCommands_NeverLoseTheirLastKey()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, _) = Open(env, a, a);
            var k = OpenKeyMap(w);
            w.KeyTextInput("befehlspalette");
            Pump.Until(() => k.Rows.Count == 1 && k.Rows[0].Id == "app.palette");

            // die letzte Taste der Palette (nur per Taste erreichbar; dort steht auch die Tastenbelegung): weder Strg+Entf noch Entf
            Press(w, Key.Delete, PhysicalKey.Delete, RawInputModifiers.Control);
            Assert.True(k.HintIsError);
            Assert.Contains("Befehlspalette", k.HintText);
            Assert.Equal(new[] { Chord("Ctrl+P") }, w.Keys.For("app.palette"));
            Press(w, Key.Tab, PhysicalKey.Tab);
            Pump.Until(() => k.ListHasFocus);
            Press(w, Key.Delete, PhysicalKey.Delete);
            Assert.True(k.HintIsError);
            Assert.Equal(new[] { Chord("Ctrl+P") }, w.Keys.For("app.palette"));
            Assert.False(w.Keys.HasOverrides);

            // Strg+P zusätzlich auf einen anderen Befehl: verdeckte die Palette (eigene Änderung geht vor) – abgelehnt
            k.SearchBox.Focus(NavigationMethod.Tab);
            k.SearchBox.Text = "neuer tab";
            Pump.Until(() => k.Rows.Count == 2 && k.Rows[0].Id == "tab.new");
            Press(w, Key.Enter, PhysicalKey.Enter);
            Press(w, Key.P, PhysicalKey.P, RawInputModifiers.Control);
            Pump.Until(() => !k.IsRecording);
            Assert.True(k.HintIsError);
            Assert.Contains("Befehlspalette", k.HintText);
            Assert.Equal(new[] { Chord("Ctrl+T") }, w.Keys.For("tab.new"));
            Assert.Equal("app.palette", w.Keys.Lookup(Chord("Ctrl+P")));

            // hat die Palette noch eine andere Taste, darf Strg+P gehen
            k.SearchBox.Text = "befehlspalette";
            Pump.Until(() => k.Rows.Count == 1);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Press(w, Key.F1, PhysicalKey.F1, RawInputModifiers.Control | RawInputModifiers.Shift);
            Pump.Until(() => w.Keys.For("app.palette").Count == 2);
            Press(w, Key.Up, PhysicalKey.ArrowUp);
            Assert.Equal(Chord("Ctrl+P"), k.Rows[k.SelectedIndex].Chord);
            Press(w, Key.Delete, PhysicalKey.Delete, RawInputModifiers.Control);
            Pump.Until(() => w.Keys.For("app.palette").Count == 1);
            Assert.Equal(new[] { Chord("Ctrl+Shift+F1") }, w.Keys.For("app.palette"));

            // Import einer Belegung, in der die Palette keine Taste hat: nach Rückfrage (eigene Änderungen) übernommen, die Palette bekommt
            // die Taste der Vorlage zurück – mit Hinweis
            string file = Path.Combine(env.Root, "ohne-palette.json");
            File.WriteAllText(file, "{\"template\":\"commander\",\"overrides\":{\"app.palette\":[],\"nav.refresh\":[\"F9\"]}}");
            k.PickFile = _ => Task.FromResult<string?>(file);
            Click(k.ImportButton);
            var d = WaitForDialog<ConfirmDialog>(w);
            Click(d.FindControl<Button>("YesButton")!);
            Pump.Until(() => w.Keys.For("nav.refresh").Contains(Chord("F9")));
            Assert.Equal(new[] { Chord("Ctrl+P") }, w.Keys.For("app.palette"));
            Assert.Contains("Befehlspalette", k.HintText);

            // und die Palette geht per Taste auf
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Press(w, Key.P, PhysicalKey.P, RawInputModifiers.Control);
            WaitForOverlay<CommandPalette>(w);
            w.Close();
        }

        [AvaloniaFact]
        public void KeyMap_LoadedWithoutPaletteKey_RestoredAtStart()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            Directory.CreateDirectory(env.SettingsDir);
            File.WriteAllText(Path.Combine(env.SettingsDir, SettingsStore.KeysFile),
                "{\"template\":\"commander\",\"overrides\":{\"app.palette\":[],\"nav.refresh\":[\"F9\"]}}");
            var (w, _) = Open(env, a, a);
            Assert.Equal(new[] { Chord("Ctrl+P") }, w.Keys.For("app.palette"));
            Assert.Contains(Chord("F9"), w.Keys.For("nav.refresh"));
            Pump.Until(() => MessageOf(w).Contains("Befehlspalette", StringComparison.Ordinal));
            w.Close();
        }

        [AvaloniaFact]
        public void KeyMap_SwitchTemplateMac_BarShowsMacKeys()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            Assert.True(Bar(w).IsVisible);
            var k = OpenKeyMap(w);
            Assert.Equal(0, k.TemplateBox.SelectedIndex);                    // Commander

            // eigene Änderung: der Wechsel fragt nach; Nein (Standard) behält alles
            w.KeyTextInput("neuer tab");
            Pump.Until(() => k.Rows.Count == 2 && k.Rows[0].Id == "tab.new");
            Press(w, Key.Enter, PhysicalKey.Enter);
            Press(w, Key.F9, PhysicalKey.F9);
            Pump.Until(() => w.Keys.HasOverrides);

            // per Tastatur: Tab vom Suchfeld in die Liste, Tab zur Vorlage, ↓ wählt „Mac-tauglich“
            Press(w, Key.Tab, PhysicalKey.Tab);
            Pump.Until(() => k.ListHasFocus);
            Press(w, Key.Tab, PhysicalKey.Tab);
            Pump.Until(() => k.TemplateBox.IsFocused);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            var d = WaitForDialog<ConfirmDialog>(w);
            Assert.Contains("Mac-tauglich", d.Message);
            d.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Pump.Until(() => !d.IsVisible);
            Pump.Until(() => k.TemplateBox.SelectedIndex == 0);
            Assert.Equal(KeyMapTemplates.Commander, w.Keys.Template);
            Assert.True(w.Keys.HasOverrides);
            Assert.True(Bar(w).IsVisible);

            // Ja: Mac-Vorlage ohne F-Tasten – die Leiste verschwindet, Router und Dienste haben die neue Belegung
            k.TemplateBox.SelectedIndex = 1;
            d = WaitForDialog<ConfirmDialog>(w);
            Click(d.FindControl<Button>("YesButton")!);
            Pump.Until(() => w.Keys.Template == KeyMapTemplates.Mac);
            Assert.False(w.Keys.HasOverrides);
            Assert.Same(w.Keys, rt.Services.Keys);
            Assert.True(Bar(w).IsVisible);
            Assert.DoesNotContain(Bar(w).Shown, s => s.KeyText.StartsWith("F", StringComparison.Ordinal));   // Mac-Vorlage: ihre Tasten, keine F-Tasten
            Assert.Null(w.Keys.Lookup(Chord("F5")));
            Assert.Equal(1, k.TemplateBox.SelectedIndex);
            k.SearchBox.Text = "kopieren";
            Pump.Until(() => k.Rows.Any(r => r.Id == "file.copy"));
            Assert.Equal(Chord("Meta+Shift+C"), k.Rows.First(r => r.Id == "file.copy").Chord);
            Pump.Until(() => SavedKeys(env).Contains("\"mac\""));

            // ohne eigene Änderungen: kein Nachfragen
            k.TemplateBox.SelectedIndex = 0;
            Pump.Until(() => w.Keys.Template == KeyMapTemplates.Commander);
            Assert.DoesNotContain(w.OwnedWindows, x => x is ConfirmDialog && x.IsVisible);
            Assert.True(Bar(w).IsVisible);
            Pump.Until(() => SavedKeys(env).Contains("\"commander\""));
            w.Close();
        }

        [AvaloniaFact]
        public void KeyMap_ExportImport_RoundTrip()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            var k = OpenKeyMap(w);
            w.KeyTextInput("neu laden");
            Pump.Until(() => k.Rows.Count == 1 && k.Rows[0].Id == "nav.refresh");
            Press(w, Key.Enter, PhysicalKey.Enter);
            Press(w, Key.F9, PhysicalKey.F9);
            Pump.Until(() => w.Keys.For("nav.refresh").Contains(Chord("F9")));

            // Export: gewählte Datei (Dateidialog ersetzt), geschrieben nicht auf dem UI-Thread
            string dir = Directory.CreateDirectory(Path.Combine(env.Root, "export")).FullName;
            string file = Path.Combine(dir, "meine-tasten.json");
            bool? askedSave = null;
            k.PickFile = save =>
            {
                askedSave = save;
                return Task.FromResult<string?>(file);
            };
            Click(k.ExportButton);
            Pump.Until(() => File.Exists(file) && !k.HintIsError && k.HintText.Contains(file));
            Assert.True(askedSave);
            string exported = File.ReadAllText(file);
            Assert.Contains("F9", exported);

            // andere Vorlage (eigene Änderung verworfen), dann Import: alles wie exportiert
            k.TemplateBox.SelectedIndex = 1;
            Click(WaitForDialog<ConfirmDialog>(w).FindControl<Button>("YesButton")!);
            Pump.Until(() => w.Keys.Template == KeyMapTemplates.Mac);
            Assert.True(Bar(w).IsVisible);
            Assert.DoesNotContain(Bar(w).Shown, s => s.KeyText.StartsWith("F", StringComparison.Ordinal));   // Mac-Vorlage: ihre Tasten, keine F-Tasten

            Click(k.ImportButton);
            Pump.Until(() => w.Keys.Template == KeyMapTemplates.Commander && w.Keys.For("nav.refresh").Contains(Chord("F9")));
            Assert.False(askedSave);
            Assert.Same(w.Keys, rt.Services.Keys);
            Assert.True(Bar(w).IsVisible);
            Assert.Equal(0, k.TemplateBox.SelectedIndex);
            Assert.Contains(k.Rows, r => r.Id == "nav.refresh" && r.Chord == Chord("F9"));
            Pump.Until(() => SavedKeys(env) == exported);

            // keine Tastenbelegung in der Datei (kein JSON, leeres Objekt, eine settings.json): Hinweis, nichts geändert, nichts gefragt
            string[] foreign = { "kein json", "{}", File.ReadAllText(Path.Combine(env.SettingsDir, SettingsStore.SettingsFile)) };   // eine settings.json
            for (int i = 0; i < foreign.Length; i++)
            {
                string bad = Path.Combine(dir, "fremd" + i + ".json");
                File.WriteAllText(bad, foreign[i]);
                k.PickFile = _ => Task.FromResult<string?>(bad);
                Click(k.ImportButton);
                Pump.Until(() => k.HintText.Contains(bad));
                Assert.True(k.HintIsError);
                Assert.Contains("keine gültige Tastenbelegung", k.HintText);
                Assert.Contains(Chord("F9"), w.Keys.For("nav.refresh"));
                Assert.Equal(KeyMapTemplates.Commander, w.Keys.Template);
                Assert.DoesNotContain(w.OwnedWindows, x => x is ConfirmDialog && x.IsVisible);
            }

            // eigene Änderungen vorhanden: Import fragt vorher; Nein (Standard) behält alles
            string other = Path.Combine(dir, "andere.json");
            File.WriteAllText(other, "{\"template\":\"mac\",\"overrides\":{}}");
            k.PickFile = _ => Task.FromResult<string?>(other);
            Click(k.ImportButton);
            var d = WaitForDialog<ConfirmDialog>(w);
            Assert.Contains("andere.json", d.Message);
            d.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Pump.Until(() => !d.IsVisible);
            Pump.Until(() => !k.HintIsError && k.HintText.Length > 0);
            Assert.Equal(KeyMapTemplates.Commander, w.Keys.Template);
            Assert.Contains(Chord("F9"), w.Keys.For("nav.refresh"));

            // Dateidialog abgebrochen: nichts
            k.PickFile = _ => Task.FromResult<string?>(null);
            Click(k.ImportButton);
            Assert.Contains(Chord("F9"), w.Keys.For("nav.refresh"));
            Assert.Same(k, Overlays(w).Current);
            w.Close();
        }

        // ---- Spalten ----

        [AvaloniaFact]
        public void Columns_AddCreated_ShowsColumn()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            var header = HeaderOf(w, "LeftPanel");
            Pump.Until(() => header.DrawnTitles.Contains("Geändert"));
            Assert.DoesNotContain("Erstellt", header.DrawnTitles);

            Press(w, Key.P, PhysicalKey.P, RawInputModifiers.Control);
            var palette = WaitForOverlay<CommandPalette>(w);
            w.KeyTextInput("spalten");
            Pump.Until(() => palette.Items.Count > 0 && palette.Items[0].Id == "view.columns");
            Press(w, Key.Enter, PhysicalKey.Enter);
            var c = WaitForOverlay<ColumnsDialog>(w);

            // in der Reihenfolge der Liste; „Name“ immer an und nicht abwählbar; Fokus auf der ersten wählbaren
            Assert.Equal(new[] { "name", "ext", "size", "modified", "created", "attributes" }, c.Ids);
            Assert.Equal(true, c.Box("name").IsChecked);
            Assert.False(c.Box("name").IsEnabled);
            Assert.Equal(false, c.Box("created").IsChecked);
            Pump.Until(() => c.Box("ext").IsFocused);

            // per Tastatur: Tab bis „Erstellt“, Leertaste – wirkt sofort in beiden Panels und ist gespeichert
            Press(w, Key.Tab, PhysicalKey.Tab);
            Press(w, Key.Tab, PhysicalKey.Tab);
            Press(w, Key.Tab, PhysicalKey.Tab);
            Pump.Until(() => c.Box("created").IsFocused);
            Press(w, Key.Space, PhysicalKey.Space);
            Pump.Until(() => rt.Services.Settings.Columns.Contains("created"));
            Assert.Equal(new[] { "name", "ext", "size", "modified", "created" }, rt.Services.Settings.Columns);
            Pump.Until(() => header.DrawnTitles.Contains("Erstellt") && HeaderOf(w, "RightPanel").DrawnTitles.Contains("Erstellt"));
            Assert.Same(c, Overlays(w).Current);
            Pump.Until(() => Saved(env).Columns.Contains("created"));

            // Endung weg: die Reihenfolge bleibt die der Liste
            c.Box("ext").Focus(NavigationMethod.Tab);
            Press(w, Key.Space, PhysicalKey.Space);
            Pump.Until(() => !rt.Services.Settings.Columns.Contains("ext"));
            Assert.Equal(new[] { "name", "size", "modified", "created" }, rt.Services.Settings.Columns);
            Pump.Until(() => !header.DrawnTitles.Contains("Endung"));
            Pump.Until(() => Saved(env).Columns.SequenceEqual(new[] { "name", "size", "modified", "created" }));

            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Pump.Until(() => ListOf(w, "LeftPanel").IsFocused);
            w.Close();
        }
    }
}
