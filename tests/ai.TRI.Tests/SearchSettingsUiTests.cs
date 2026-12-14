using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using Aitri.Controls;
using Aitri.Dialogs;
using Aitri.Platform.Windows;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Einstellungsgruppe „Suche“ (Konzept 5.2/5.3, Task 14) durch das echte Hauptfenster: Suchorte hinzufügen und entfernen (mit Rückfrage, F21),
    /// Ausschlüsse je Suchort, „Versteckte und Systemordner überspringen“, „Everything für die Namenssuche verwenden“, Ort und Größe des Index
    /// (im Hintergrund, F16), Index je Suchort und gesamt löschen, zuletzt benutzte Suchen löschen; im Leser-Fenster gesperrt mit Grund (F20).
    /// Die Einstellungen werden ersetzt, nie verändert (F9); der Index folgt (Fälschung ohne Indexer, die Aufrufe aufzeichnet). Dazu der
    /// einmalige Hinweis auf Belegarchive beim Start. Texte auf Deutsch.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class SearchSettingsUiTests : IDisposable
    {
        public SearchSettingsUiTests() => L.Init("de");
        public void Dispose() => L.Init(L.Detect());

        /// <summary>Suchindex dieses Fensters ohne Indexer: zeichnet die Aufrufe auf (mit „steht der Suchort schon in den Einstellungen?“).</summary>
        sealed class FakeIndexControl : IIndexControl
        {
            public IndexPlace? Place { get; set; }
            public ISearchIndex? Index { get; set; }
            public bool Ready { get; set; } = true;
            public bool IsWriter { get; set; } = true;
            public string? Failure { get; set; }
            public IndexProgress Progress => IndexProgress.Idle;
            public event Action? Changed;
            public void Raise() => Changed?.Invoke();
            public Func<string, bool> InSettings { get; set; } = _ => false;
            public ConcurrentQueue<string> Calls { get; } = new();
            public ConcurrentQueue<(string Path, IReadOnlyList<string> Excluded, bool InSettings)> Added { get; } = new();
            public Task UpdateNowAsync()
            {
                Calls.Enqueue("update");
                return Task.CompletedTask;
            }
            public void Pause() => Calls.Enqueue("pause");
            public void Resume() => Calls.Enqueue("resume");
            public Task AddLocationAsync(SearchLocation l)
            {
                Added.Enqueue((l.Path, l.Excluded.ToList(), InSettings(l.Path)));
                Calls.Enqueue("add " + l.Path);
                return Task.CompletedTask;
            }
            public Task RemoveLocationAsync(string path)
            {
                Calls.Enqueue("remove " + path);
                return Task.CompletedTask;
            }
            public Task DeleteIndexAsync(string? location)
            {
                Calls.Enqueue("delete " + (location ?? "*"));
                return Task.CompletedTask;
            }
        }

        sealed record Ui(MainWindow W, AppRuntime Rt, FakeIndexControl Index);

        static Ui Open(TestEnv env, SearchSettings? search = null, Action<FakeIndexControl>? setup = null)
        {
            var settings = new AppSettings { Language = "de" };
            if (search != null) settings.Search = search;
            if (!File.Exists(Path.Combine(env.SettingsDir, SettingsStore.SettingsFile))) env.Store.Save(SettingsStore.SettingsFile, settings);
            AppRuntime rt = env.Start();
            var control = new FakeIndexControl();
            control.InSettings = p => rt.Services.Settings.Search.Locations.Any(l => string.Equals(l.Path, p, StringComparison.OrdinalIgnoreCase));
            setup?.Invoke(control);
            rt.Services.IndexControl = control;
            MainWindow w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            return new Ui(w, rt, control);
        }

        static SearchSettingsWindow OpenSearchGroup(Ui ui)
        {
            ui.W.Execute("search.locations");
            var host = ui.W.FindControl<OverlayHost>("Overlays")!;
            SearchSettingsWindow? s = null;
            Pump.Until(() => (s = host.Current as SearchSettingsWindow) != null);
            return s!;
        }

        static void Click(Button b)
        {
            Assert.True(b.IsEnabled, "Knopf gesperrt: " + b.Name);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => true);
        }

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
        {
            w.KeyPress(key, mods, physical, null);
            w.KeyRelease(key, mods, physical, null);
            Pump.Until(() => true);
        }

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

        static AppSettings Saved(TestEnv env) => env.Peek<AppSettings>(SettingsStore.SettingsFile);

        static void Select(SearchSettingsWindow s, string path)
        {
            int i = s.SearchLocationPaths.ToList().FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            Assert.True(i >= 0, "nicht in der Liste: " + path);
            s.LocationsList.SelectedIndex = i;
            Pump.Until(() => true);
        }

        // ---- Suchorte ----

        /// <summary>
        /// Hinzufügen über den Pfad: der Suchort steht in den Einstellungen (ersetzt, nicht verändert – F9) und in settings.json, erst danach
        /// nimmt der Index ihn auf (F21: die Einstellungen sind maßgeblich); der Hinweis nennt die Folge. Doppelt oder unvollständig: Grund, nichts
        /// geändert. Entfernen (mit Ja) nimmt ihn heraus und der Index löscht seine Einträge.
        /// </summary>
        [AvaloniaFact]
        public void Settings_SearchGroup_AddRemoveLocation_IndexFollows()
        {
            using var env = new TestEnv();
            string archiv = env.Folder("Archiv");
            Ui ui = Open(env);
            SearchSettings before = ui.Rt.Services.Settings.Search;
            SearchSettingsWindow s = OpenSearchGroup(ui);
            Assert.Empty(s.SearchLocationPaths);

            s.LocationBox.Text = archiv;
            Click(s.AddLocationButton);
            Pump.Until(() => ui.Index.Added.Count == 1);
            var (path, excluded, inSettings) = ui.Index.Added.Single();
            Assert.Equal(archiv, path);
            Assert.Empty(excluded);
            Assert.True(inSettings);
            Assert.Empty(before.Locations);                                               // F9: die alte Gruppe bleibt, wie sie war
            Assert.NotSame(before, ui.Rt.Services.Settings.Search);
            Assert.Equal(new[] { archiv }, ui.Rt.Services.Settings.Search.Locations.Select(l => l.Path));
            Pump.Until(() => Saved(env).Search.Locations is [{ } saved] && saved.Path == archiv);
            Assert.Equal(new[] { archiv }, s.SearchLocationPaths);
            Assert.Contains("Erstaufbau", s.SearchHint.Text);
            Assert.Equal("", s.LocationBox.Text);

            s.LocationBox.Text = archiv.ToUpperInvariant();                               // schon Suchort
            Click(s.AddLocationButton);
            Assert.Contains("schon ein Suchort", s.SearchHint.Text);
            s.LocationBox.Text = "Archiv";                                                // kein vollständiger Pfad
            Click(s.AddLocationButton);
            Assert.Contains("vollständigen Pfad", s.SearchHint.Text);
            Assert.Single(ui.Rt.Services.Settings.Search.Locations);
            Assert.Single(ui.Index.Added);

            Select(s, archiv);
            Click(s.RemoveLocationButton);
            Answer(WaitForConfirm(ui.W), yes: true);
            Pump.Until(() => ui.Index.Calls.Contains("remove " + archiv));
            Assert.Empty(ui.Rt.Services.Settings.Search.Locations);
            Pump.Until(() => Saved(env).Search.Locations.Count == 0);
            Assert.Empty(s.SearchLocationPaths);
        }

        /// <summary>
        /// F21: Entfernen fragt (Nein ist Standard) und sagt, was gelöscht wird – auch erkannte Texte, die nur dieser Suchort benutzt; Nein ändert
        /// nichts. Per Tastatur: Entf in der Liste.
        /// </summary>
        [AvaloniaFact]
        public void Settings_RemoveLocation_AsksAndDeletesItsIndex()
        {
            using var env = new TestEnv();
            string a = env.Folder("A"), b = env.Folder("B");
            Ui ui = Open(env, new SearchSettings { Locations = [new SearchLocation { Path = a }, new SearchLocation { Path = b }] });
            SearchSettingsWindow s = OpenSearchGroup(ui);
            Select(s, b);
            s.LocationsList.ContainerFromIndex(s.LocationsList.SelectedIndex)!.Focus(NavigationMethod.Tab);
            Pump.Until(() => s.LocationsList.IsKeyboardFocusWithin);
            Press(ui.W, Key.Delete, PhysicalKey.Delete);
            ConfirmDialog d = WaitForConfirm(ui.W);
            Assert.Contains(b, d.Message);
            Assert.Contains("Der Index dieses Suchorts wird gelöscht.", d.Message);
            Assert.Contains("erkannten Texte, die nur er benutzt", d.Message);
            Assert.True(d.NoButton.IsDefault);
            Assert.False(d.YesButton.IsDefault);
            Answer(d, yes: false);
            Assert.Equal(2, ui.Rt.Services.Settings.Search.Locations.Count);
            Assert.DoesNotContain(ui.Index.Calls, c => c.StartsWith("remove", StringComparison.Ordinal));

            Select(s, b);
            Click(s.RemoveLocationButton);
            Answer(WaitForConfirm(ui.W), yes: true);
            Pump.Until(() => ui.Index.Calls.Contains("remove " + b));
            Assert.Equal(new[] { a }, ui.Rt.Services.Settings.Search.Locations.Select(l => l.Path));
            Assert.DoesNotContain(ui.Index.Calls, c => c == "remove " + a);

            // Index nur dieses Suchorts löschen: fragt, danach baut er neu auf (er steht weiter in den Einstellungen)
            Select(s, a);
            Click(s.DeleteLocationIndexButton);
            d = WaitForConfirm(ui.W);
            Assert.Contains(a, d.Message);
            Assert.True(d.NoButton.IsDefault);
            Answer(d, yes: true);
            Pump.Until(() => ui.Index.Calls.Contains("delete " + a));
            Assert.Single(ui.Rt.Services.Settings.Search.Locations);
        }

        /// <summary>
        /// Ausschlüsse je Suchort als Ordnerliste: hinzufügen (nur innerhalb des Suchorts) und entfernen; gespeichert und vom Index übernommen
        /// (Abgleich), der Hinweis nennt die Folge.
        /// </summary>
        [AvaloniaFact]
        public void Settings_Exclusions_Saved_Reconciled()
        {
            using var env = new TestEnv();
            string a = env.Folder("A");
            string alt = Path.Combine(a, "Alt");
            Directory.CreateDirectory(alt);
            string other = env.Folder("Woanders");
            Ui ui = Open(env, new SearchSettings { Locations = [new SearchLocation { Path = a }] });
            SearchSettingsWindow s = OpenSearchGroup(ui);
            Select(s, a);
            Assert.Contains(a, s.ExcludedHeader.Text);

            s.ExcludeBox.Text = other;                                                    // außerhalb: abgelehnt
            Click(s.AddExcludeButton);
            Assert.Contains("innerhalb", s.SearchHint.Text);
            Assert.Empty(ui.Index.Added);

            s.ExcludeBox.Text = alt;
            Click(s.AddExcludeButton);
            Pump.Until(() => ui.Index.Added.Count == 1);
            var added = ui.Index.Added.Single();
            Assert.Equal(a, added.Path);
            Assert.Equal(new[] { alt }, added.Excluded);
            Assert.True(added.InSettings);
            Assert.Equal(new[] { alt }, ui.Rt.Services.Settings.Search.Locations[0].Excluded);
            Pump.Until(() => Saved(env).Search.Locations is [{ } saved] && saved.Excluded.Count == 1);
            Assert.Equal(new[] { alt }, s.ExcludedPaths);
            Assert.Contains("Abgleich", s.SearchHint.Text);

            s.ExcludedList.SelectedIndex = 0;
            Click(s.RemoveExcludeButton);
            Pump.Until(() => ui.Index.Added.Count == 2);
            Assert.Empty(ui.Index.Added.Last().Excluded);
            Pump.Until(() => Saved(env).Search.Locations is [{ } saved] && saved.Excluded.Count == 0);

            // Versteckte überspringen: gespeichert, der Index gleicht ab
            Assert.True(s.SkipHiddenBox.IsChecked);
            s.SkipHiddenBox.IsChecked = false;
            Pump.Until(() => ui.Index.Calls.Contains("update"));
            Pump.Until(() => !Saved(env).Search.SkipHidden);

            // Everything: gespeichert, kein Abgleich nötig; Hilfetext nennt Everythings Ausschlüsse
            Assert.True(s.UseEverythingBox.IsChecked);
            Assert.Contains("Ausschlüsse", s.UseEverythingHelp.Text);
            s.UseEverythingBox.IsChecked = false;
            Pump.Until(() => !Saved(env).Search.UseEverything);
            Assert.False(ui.Rt.Services.Settings.Search.UseEverything);
        }

        /// <summary>
        /// Ort des Index mit Pfad (beim Ausweichort der Zusatz zum Einstellungsordner) und Größe, im Hintergrund berechnet; je Suchort der Zustand
        /// aus dem Index („vollständig“, „{0} von {1}“).
        /// </summary>
        [AvaloniaFact]
        public void Settings_IndexPlaceAndSize_Shown_FallbackNote()
        {
            using var env = new TestEnv();
            string a = env.Folder("A"), b = env.Folder("B");
            string dir = env.Folder("Indexort");
            var place = new IndexPlace(dir, Fallback: true);
            using IndexStore store = IndexStore.Open(place, new WinFileSystem(), writer: true, out _)!;
            store.AddRoot(a, []);
            store.SetRootState(a, complete: true, reachable: true);
            store.AddRoot(b, []);
            Ui ui = Open(env, new SearchSettings { Locations = [new SearchLocation { Path = a }, new SearchLocation { Path = b }] }, c =>
            {
                c.Place = place;
                c.Index = store;
            });
            SearchSettingsWindow s = OpenSearchGroup(ui);
            Assert.Equal(dir, s.IndexPlacePath.Text);
            Assert.True(s.IndexPlaceNote.IsVisible);
            Assert.Contains("Einstellungsordner liegt auf einem Netz- oder Wechsellaufwerk", s.IndexPlaceNote.Text);
            Pump.Until(() => s.IndexSize.Text?.Contains(" B", StringComparison.Ordinal) == true || s.IndexSize.Text?.Contains("KB", StringComparison.Ordinal) == true);
            Assert.StartsWith("Größe:", s.IndexSize.Text);
            Pump.Until(() => s.SearchLocationTexts.Any(t => t.Contains("vollständig", StringComparison.Ordinal)));
            Assert.Contains(s.SearchLocationTexts, t => t.StartsWith(a, StringComparison.Ordinal) && t.EndsWith("vollständig", StringComparison.Ordinal));
            Assert.Contains(s.SearchLocationTexts, t => t.StartsWith(b, StringComparison.Ordinal) && t.EndsWith("0 von 0", StringComparison.Ordinal));
            ui.W.Close();

            using var env2 = new TestEnv();
            Ui ui2 = Open(env2, null, c => c.Place = new IndexPlace(env2.Folder("Lokal"), Fallback: false));
            SearchSettingsWindow s2 = OpenSearchGroup(ui2);
            Assert.False(s2.IndexPlaceNote.IsVisible);
            Pump.Until(() => s2.IndexSize.Text == "Größe: unbekannt");
        }

        /// <summary>
        /// „Gesamten Index löschen“ fragt (Nein ist Standard) und nennt den Ort; danach „Jetzt neu aufbauen?“ mit Nein als Standard – Nein hält
        /// das Lesen der Dokumenttexte an (Neuaufbau nur auf Wunsch), Ja baut gleich auf.
        /// </summary>
        [AvaloniaFact]
        public void Settings_DeleteWholeIndex_AsksRebuildDefaultNo()
        {
            using var env = new TestEnv();
            string dir = env.Folder("Indexort");
            Ui ui = Open(env, null, c => c.Place = new IndexPlace(dir, false));
            SearchSettingsWindow s = OpenSearchGroup(ui);

            Click(s.DeleteIndexButton);
            ConfirmDialog d = WaitForConfirm(ui.W);
            Assert.Contains(dir, d.Message);
            Assert.True(d.NoButton.IsDefault);
            Answer(d, yes: false);
            Assert.False(AnyDialog(ui.W));
            Assert.Empty(ui.Index.Calls);

            Click(s.DeleteIndexButton);
            Answer(WaitForConfirm(ui.W), yes: true);
            d = WaitForConfirm(ui.W);
            Assert.Contains("Jetzt neu aufbauen?", d.Message);
            Assert.True(d.NoButton.IsDefault);
            Answer(d, yes: false);
            Pump.Until(() => ui.Index.Calls.Contains("delete *"));
            Assert.Equal(new[] { "pause", "delete *" }, ui.Index.Calls);
            Assert.Contains("angehalten", s.SearchHint.Text);

            Click(s.DeleteIndexButton);
            Answer(WaitForConfirm(ui.W), yes: true);
            Answer(WaitForConfirm(ui.W), yes: true);
            Pump.Until(() => ui.Index.Calls.Count == 4);
            Assert.Equal(new[] { "pause", "delete *", "resume", "delete *" }, ui.Index.Calls);
        }

        /// <summary>„Zuletzt benutzte Suchen löschen“ leert die Liste und speichert; ohne Einträge gesperrt.</summary>
        [AvaloniaFact]
        public void Settings_ClearRecentSearches()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            Pump.Until(() => ui.Rt.Services.Searches!.Loaded);
            ui.Rt.Services.Searches!.Add(new SearchQuery("Rechnung", "", NameMode.Pattern, null, 0, SearchWhere.CurrentFolder, [env.Data], true));
            Pump.Until(() => env.PeekText(SettingsStore.SearchesFile).Contains("Rechnung", StringComparison.Ordinal));
            SearchSettingsWindow s = OpenSearchGroup(ui);
            Click(s.ClearRecentButton);
            Assert.Empty(ui.Rt.Services.Searches.All);
            Pump.Until(() => !env.PeekText(SettingsStore.SearchesFile).Contains("Rechnung", StringComparison.Ordinal));
            Assert.False(s.ClearRecentButton.IsEnabled);
            Assert.Contains("gelöscht", s.SearchHint.Text);
        }

        /// <summary>
        /// F20 mit M5: im Leser-Fenster sind Suchorte, Ausschlüsse, „Versteckte überspringen“ und Löschen gesperrt, mit dem Grund; ist der Index
        /// hier gescheitert, steht dieser Grund da. Everything und die zuletzt benutzten Suchen betreffen den Index nicht und bleiben frei. Wird
        /// das Fenster Schreiber, wird freigegeben.
        /// </summary>
        [AvaloniaFact]
        public void Settings_ReaderWindow_EditingLocked_WithReason()
        {
            using var env = new TestEnv();
            string a = env.Folder("A");
            Ui ui = Open(env, new SearchSettings { Locations = [new SearchLocation { Path = a }] }, c =>
            {
                c.IsWriter = false;
                c.Place = new IndexPlace(env.Folder("Indexort"), false);
            });
            SearchSettingsWindow s = OpenSearchGroup(ui);
            Select(s, a);
            Assert.True(s.LockHint.IsVisible);
            Assert.Equal("Der Index wird von einem anderen ai.TRI-Fenster gepflegt.", s.LockHint.Text);
            foreach (Control c in new Control[] { s.LocationBox, s.AddLocationButton, s.RemoveLocationButton, s.DeleteLocationIndexButton,
                s.ExcludeBox, s.AddExcludeButton, s.DeleteIndexButton, s.SkipHiddenBox })
                Assert.False(c.IsEnabled, c.Name);
            Assert.True(s.UseEverythingBox.IsEnabled);
            Assert.True(s.LocationsList.IsEnabled);                                       // ansehen geht

            ui.Index.Failure = "Der Suchindex ist gerade nicht lesbar – gesucht wird ohne Index: kaputt";
            ui.Index.Raise();
            Pump.Until(() => s.LockHint.Text == ui.Index.Failure);

            ui.Index.Failure = null;
            ui.Index.IsWriter = true;
            ui.Index.Raise();
            Pump.Until(() => !s.LockHint.IsVisible);
            Assert.True(s.AddLocationButton.IsEnabled);
            Assert.True(s.RemoveLocationButton.IsEnabled);
            Assert.True(s.DeleteIndexButton.IsEnabled);
            Assert.True(s.SkipHiddenBox.IsEnabled);
        }

        // ---- Befehl, Einstellungen, Tastatur ----

        /// <summary>
        /// F19: „Suchorte verwalten“ öffnet die Gruppe „Suche“ (eigene Überlagerung), der Fokus steht in ihr; Esc schließt. In den Einstellungen
        /// (Strg+,) führt der Knopf der Gruppe dorthin.
        /// </summary>
        [AvaloniaFact]
        public void SearchLocations_Command_OpensGroup()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            SearchSettingsWindow s = OpenSearchGroup(ui);
            Pump.Until(() => s.LocationBox.IsFocused);                                    // noch kein Suchort: gleich ins Feld
            Press(ui.W, Key.Escape, PhysicalKey.Escape);
            var host = ui.W.FindControl<OverlayHost>("Overlays")!;
            Pump.Until(() => host.Current == null);

            ui.W.Execute("app.settings");
            SettingsWindow? settings = null;
            Pump.Until(() => (settings = host.Current as SettingsWindow) != null);
            Pump.Until(() => settings!.SearchBox.IsFocused);
            Assert.True(settings!.GroupVisible("search"));
            Assert.Equal("Suche", settings.GroupHeader("search"));
            Click(settings.SearchLocationsButton);
            Pump.Until(() => host.Current is SearchSettingsWindow);
        }

        /// <summary>„Suchorte“ (auch „Everything“, „Index löschen“) im Suchfeld der Einstellungen zeigt die Gruppe „Suche“.</summary>
        [AvaloniaFact]
        public void Settings_SearchFindsGroup()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            ui.W.Execute("app.settings");
            var host = ui.W.FindControl<OverlayHost>("Overlays")!;
            SettingsWindow? s = null;
            Pump.Until(() => (s = host.Current as SettingsWindow) != null);
            foreach (string text in new[] { "Suchorte", "Everything", "Index löschen", "suche" })
            {
                s!.SearchBox.Text = text;
                Pump.Until(() => true);
                Assert.True(s.GroupVisible("search"), text);
                Assert.Contains("searchLocations", s.VisibleOptions);
            }
            s!.SearchBox.Text = "Suchorte";
            Pump.Until(() => true);
            Assert.Equal(new[] { "searchLocations" }, s.VisibleOptions);
            Assert.False(s.GroupVisible("files"));
            Press(ui.W, Key.Enter, PhysicalKey.Enter);                                    // zur Option: der Knopf
            Pump.Until(() => s.SearchLocationsButton.IsFocused);
        }

        /// <summary>„Index anlegen“ im Suchfeld der Einstellungen findet beide Wege: den direkten Knopf und die Suchorte.</summary>
        [AvaloniaFact]
        public void Settings_IndexAnlegen_FindsCreateIndex()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            ui.W.Execute("app.settings");
            var host = ui.W.FindControl<OverlayHost>("Overlays")!;
            SettingsWindow? s = null;
            Pump.Until(() => (s = host.Current as SettingsWindow) != null);
            s!.SearchBox.Text = "Index anlegen";
            Pump.Until(() => true);
            Assert.True(s.GroupVisible("search"));
            Assert.Equal(new[] { "searchLocations", "createIndex" }, s.VisibleOptions);
        }

        /// <summary>Jeder Knopf und jede Beschriftung der Gruppe hat eine eigene Zugriffstaste – deutsch wie englisch.</summary>
        [AvaloniaTheory]
        [InlineData("de")]
        [InlineData("en")]
        public void SearchSettings_AccessKeys_Unique(string lang)
        {
            L.Init(lang);
            var s = new SearchSettingsWindow();
            var keys = new List<(char Key, string Text)>();
            foreach (Control c in Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(s).OfType<Control>())
            {
                string? text = c switch
                {
                    Label l => l.Content as string,
                    Button b => b.Content as string,
                    _ => null,
                };
                if (c is Button button) Assert.True((text ?? "").Contains('_'), $"{lang}: {button.Name} „{text}“ ohne Zugriffstaste");
                int at = text?.IndexOf('_') ?? -1;
                if (text == null || at < 0 || at + 1 >= text.Length) continue;
                Assert.Equal(at, text.LastIndexOf('_'));
                keys.Add((char.ToLowerInvariant(text[at + 1]), text));
            }
            Assert.True(keys.Count >= 12, $"{lang}: {keys.Count}");
            foreach (var g in keys.GroupBy(k => k.Key).Where(g => g.Count() > 1))
                Assert.Fail($"{lang}: Zugriffstaste „{g.Key}“ doppelt: {string.Join(" | ", g.Select(k => k.Text))}");
        }

        // ---- Einmaliger Hinweis ----

        static void SaveJob(TestEnv env, string name, string archive)
            => new JobStore(new SettingsPlace(env.SettingsDir, true, true, null)).Save(new InboxJob { Name = name, ArchiveRoot = archive }, null);

        /// <summary>
        /// Einmal beim Start (nur Schreiber): Belegarchive, die noch kein Suchort sind, als Rückfrage – Nein fügt nichts hinzu, Ja fügt hinzu
        /// (Einstellungen zuerst, dann der Index); danach nie wieder. Ein Leser-Fenster fragt nicht und merkt sich nichts. Nie automatisch.
        /// </summary>
        [AvaloniaFact]
        public void ArchiveHint_OnceOnly_NeverAutomatic()
        {
            using var env = new TestEnv { ArchiveHint = true };
            string archiv = env.Folder("Belegarchiv");
            SaveJob(env, "Belege", archiv);

            // Leser-Fenster: keine Frage, nichts gemerkt
            Ui reader = Open(env, null, c => c.IsWriter = false);
            Pump.Until(() => reader.W.ArchiveHint is { IsCompleted: true });
            Assert.False(AnyDialog(reader.W));
            Assert.False(reader.Rt.Services.Settings.Search.ArchiveHintShown);
            reader.W.Close();

            // Schreiber: fragt, Nein ist Standard und fügt nichts hinzu
            Ui no = Open(env);
            ConfirmDialog d = WaitForConfirm(no.W);
            Assert.Contains(archiv, d.Message);
            Assert.Contains("noch nicht durchsuchbar", d.Message);
            Assert.True(d.NoButton.IsDefault);
            Answer(d, yes: false);
            Pump.Until(() => no.W.ArchiveHint is { IsCompleted: true });
            Assert.Empty(no.Rt.Services.Settings.Search.Locations);
            Assert.Empty(no.Index.Added);
            Assert.True(no.Rt.Services.Settings.Search.ArchiveHintShown);
            Pump.Until(() => Saved(env).Search.ArchiveHintShown);
            no.W.Close();

            // nächster Start: keine Frage mehr
            Ui again = Open(env);
            Pump.Until(() => again.W.ArchiveHint is { IsCompleted: true });
            Assert.False(AnyDialog(again.W));
            again.W.Close();

            // anderer Einstellungsort: Ja fügt hinzu
            using var env2 = new TestEnv { ArchiveHint = true };
            string archiv2 = env2.Folder("Belegarchiv");
            SaveJob(env2, "Belege", archiv2);
            Ui yes = Open(env2);
            Answer(WaitForConfirm(yes.W), yes: true);
            Pump.Until(() => yes.Index.Added.Count == 1);
            Assert.Equal(archiv2, yes.Index.Added.Single().Path);
            Assert.True(yes.Index.Added.Single().InSettings);
            Assert.Equal(new[] { archiv2 }, yes.Rt.Services.Settings.Search.Locations.Select(l => l.Path));
            Pump.Until(() => Saved(env2).Search.ArchiveHintShown && Saved(env2).Search.Locations.Count == 1);
        }
    }
}
