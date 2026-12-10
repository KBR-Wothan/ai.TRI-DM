using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using Aitri.Dialogs;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Mehrfach-Umbenennen an der Oberfläche (Strg+M): Dialog mit den markierten Einträgen, Vorschau, Konflikte, Namen von Hand (F2),
    /// Ausführen über die Warteschlange mit Rückgängig, Vorlagen speichern/laden, Esc. Jeweils durch das echte Hauptfenster bedient.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class MultiRenameUiTests : IDisposable
    {
        public void Dispose() => L.Init(L.Detect());

        // ---- Hilfen ----

        static (MainWindow, AppRuntime) Open(TestEnv env, string dir)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            env.Session(dir, dir);
            var rt = env.Start(new FakePlatform());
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

        /// <summary>Markiert Einträge des linken Panels (die Liste bleibt sortiert, die Reihenfolge des Markierens spielt keine Rolle).</summary>
        static void Mark(AppRuntime rt, params string[] names)
        {
            foreach (string n in names)
            {
                Assert.True(rt.Ws.Left.Active.View.TrySelect(n), n);
                rt.Ws.Left.Active.View.ToggleMark();
            }
        }

        /// <summary>Strg+M; wartet auf den Dialog, die Eingabesperre und die erste fertige Vorschau.</summary>
        static MultiRenameDialog OpenDialog(Window w)
        {
            Press(w, Key.M, PhysicalKey.M, RawInputModifiers.Control);
            MultiRenameDialog? d = null;
            Pump.Until(() => (d = Overlays(w).Current as MultiRenameDialog) != null);
            Pump.Until(() => d!.GuardOver && d.PreviewCurrent);
            return d!;
        }

        static T Ctl<T>(MultiRenameDialog d, string name) where T : Control => d.FindControl<T>(name)!;

        static void Click(MultiRenameDialog d, string name) => Ctl<Button>(d, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        static void WaitClosed(Window w) => Pump.Until(() => Overlays(w).Current == null);

        static string[] Files(string dir) => Directory.GetFileSystemEntries(dir).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal).ToArray();

        // ---- Öffnen und Vorschau ----

        [AvaloniaFact]
        public void CtrlM_OpensWithMarked_PreviewShowsNewNames()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.TXT", "drei.md");
            var (w, rt) = Open(env, a);
            Mark(rt, "zwei.TXT", "eins.txt");                                                // drei.md bleibt unmarkiert

            var d = OpenDialog(w);

            // nur die Markierten, in Panelreihenfolge; Vorgabe [N].[E]: nichts ändert sich
            Assert.Equal(new[] { Path.Combine(a, "eins.txt"), Path.Combine(a, "zwei.TXT") }, d.Rows.Select(r => r.Item.Path));
            Assert.Equal(new[] { "eins.txt", "zwei.TXT" }, d.NewNames);
            Assert.All(d.Rows, r => Assert.Equal(RenameState.Unchanged, r.State));
            Assert.Equal("Nichts zu ändern", d.Status);
            Assert.False(Ctl<Button>(d, "ExecuteButton").IsEnabled);
            Assert.Equal("[N]", Ctl<TextBox>(d, "NameInput").Text);
            Assert.Equal("[E]", Ctl<TextBox>(d, "ExtInput").Text);
            Assert.True(Ctl<TextBox>(d, "NameInput").IsKeyboardFocusWithin);                  // der Cursor steht im Namensfeld
            w.Close();
        }

        [AvaloniaFact]
        public void CtrlM_WithoutMarks_UsesCurrent_AndHintOnParent()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            var (w, rt) = Open(env, a);
            Assert.True(rt.Ws.Left.Active.View.TrySelect("zwei.txt"));
            var d = OpenDialog(w);
            Assert.Equal(new[] { "zwei.txt" }, d.NewNames);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);

            rt.Ws.Left.Active.View.Cursor = 0;                                               // ".."
            Assert.True(rt.Ws.Left.Active.View.Current!.IsParent);
            Press(w, Key.M, PhysicalKey.M, RawInputModifiers.Control);
            Pump.Until(() => w.FindControl<TextBlock>("MessageText")!.Text == "Nichts zum Umbenennen – erst Einträge markieren.");
            Assert.Null(Overlays(w).Current);
            w.Close();
        }

        [AvaloniaFact]
        public void TemplateEdit_UpdatesPreview()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt", "drei.txt");
            var (w, rt) = Open(env, a);
            Mark(rt, "drei.txt", "eins.txt", "zwei.txt");
            var d = OpenDialog(w);

            Ctl<TextBox>(d, "NameInput").Text = "Foto-[C]";
            Ctl<TextBox>(d, "StartInput").Text = "5";
            Ctl<TextBox>(d, "DigitsInput").Text = "3";
            Pump.Until(() => d.PreviewCurrent && d.NewNames.SequenceEqual(new[] { "Foto-005.txt", "Foto-006.txt", "Foto-007.txt" }));
            Assert.Equal(new[] { "drei.txt", "eins.txt", "zwei.txt" }, d.Rows.Select(r => Path.GetFileName(r.Item.Path)));   // Zähler folgt der Panelreihenfolge
            Assert.Equal("Umbenannt werden: 3 von 3", d.Status);
            Assert.True(Ctl<Button>(d, "ExecuteButton").IsEnabled);

            // Suchen/Ersetzen und Schreibweise wirken auf den ganzen neuen Namen
            Ctl<TextBox>(d, "NameInput").Text = "[N]";
            Ctl<TextBox>(d, "SearchInput").Text = "EI";
            Ctl<TextBox>(d, "ReplaceInput").Text = "ai";
            Ctl<ComboBox>(d, "CaseBox").SelectedIndex = (int)CaseMode.Upper;
            Pump.Until(() => d.PreviewCurrent && d.NewNames.SequenceEqual(new[] { "DRAI.TXT", "AINS.TXT", "ZWAI.TXT" }));

            // ungültiger regulärer Ausdruck: alle Zeilen ungültig, mit Meldung
            Ctl<CheckBox>(d, "RegexBox").IsChecked = true;
            Ctl<TextBox>(d, "SearchInput").Text = "(";
            Pump.Until(() => d.PreviewCurrent && d.Rows.All(r => r.State == RenameState.Invalid));
            Assert.False(Ctl<Button>(d, "ExecuteButton").IsEnabled);

            // ungültige Zahl im Zählerfeld: nicht ausführbar, mit Hinweis
            Ctl<TextBox>(d, "SearchInput").Text = "";
            Ctl<TextBox>(d, "StartInput").Text = "x";
            Pump.Until(() => !Ctl<Button>(d, "ExecuteButton").IsEnabled && d.Status.Contains("Zahl"));
            w.Close();
        }

        [AvaloniaFact]
        public void TokenButton_InsertsAtCaret_OfLastFocusedField()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a);
            Mark(rt, "eins.txt");
            var d = OpenDialog(w);
            var name = Ctl<TextBox>(d, "NameInput");
            name.Text = "AB";
            name.Focus();
            name.CaretIndex = 1;

            Click(d, "TokenCounterButton");
            Pump.Until(() => name.Text == "A[C]B");
            Assert.Equal(4, name.CaretIndex);
            Pump.Until(() => d.PreviewCurrent && d.NewNames.SequenceEqual(new[] { "A1B.txt" }));
            w.Close();
        }

        // ---- Konflikte ----

        [AvaloniaFact]
        public void Conflict_Red_ExecuteDisabled()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt", "drei.txt");
            var (w, rt) = Open(env, a);
            Mark(rt, "eins.txt", "zwei.txt");
            var d = OpenDialog(w);

            // beide Zeilen wollen „gleich.txt“
            Ctl<TextBox>(d, "NameInput").Text = "gleich";
            Pump.Until(() => d.PreviewCurrent && d.Rows.All(r => r.State == RenameState.Duplicate));
            Assert.Equal(2, d.ConflictCount);
            Assert.False(Ctl<Button>(d, "ExecuteButton").IsEnabled);
            Assert.Equal("2 Konflikte – erst beheben", d.Status);
            Assert.Contains("error", Ctl<TextBlock>(d, "StatusBlock").Classes);
            Pump.Until(() => d.RedCells >= 2);                                               // Konflikte rot mit Meldung in der Liste
            Assert.All(d.Rows, r => Assert.Equal("Gleicher neuer Name wie in einer anderen Zeile", r.Message));

            // Enter: nichts geschieht außer dem Hinweis; der Dialog bleibt offen
            Press(w, Key.Enter, PhysicalKey.Enter);
            Assert.Same(d, Overlays(w).Current);
            Assert.Equal("2 Konflikte – erst beheben", d.Status);
            Assert.Equal(new[] { "drei.txt", "eins.txt", "zwei.txt" }, Files(a));

            // ein Name, den es im Ordner schon gibt (und der nicht mit umbenannt wird): ein Konflikt
            Ctl<TextBox>(d, "NameInput").Text = "[N]";
            Ctl<TextBox>(d, "SearchInput").Text = "eins";
            Ctl<TextBox>(d, "ReplaceInput").Text = "drei";
            Pump.Until(() => d.PreviewCurrent && d.Rows[0].State == RenameState.Exists);
            Assert.Equal(RenameState.Unchanged, d.Rows[1].State);
            Assert.Equal("1 Konflikt – erst beheben", d.Status);
            Assert.Contains("gibt es hier schon", d.Rows[0].Message);
            Assert.False(Ctl<Button>(d, "ExecuteButton").IsEnabled);
            w.Close();
        }

        // ---- Von Hand ----

        [AvaloniaFact]
        public void RowOverride_ByF2()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            var (w, rt) = Open(env, a);
            Mark(rt, "eins.txt", "zwei.txt");
            var d = OpenDialog(w);
            Ctl<TextBox>(d, "NameInput").Text = "n[C]";
            Pump.Until(() => d.PreviewCurrent && d.NewNames.SequenceEqual(new[] { "n1.txt", "n2.txt" }));

            var list = Ctl<ListBox>(d, "PreviewList");
            list.SelectedIndex = 1;
            d.FocusList();
            Pump.Until(() => list.IsKeyboardFocusWithin);
            Press(w, Key.F2, PhysicalKey.F2);
            Pump.Until(() => d.EditBox is { IsFocused: true });
            Assert.Equal("n2.txt", d.EditBox!.Text);
            d.EditBox.Text = "Sonder.txt";
            Press(w, Key.Enter, PhysicalKey.Enter);

            Assert.Same(d, Overlays(w).Current);                                             // Enter übernimmt nur den Namen
            Pump.Until(() => d.PreviewCurrent && d.NewNames.SequenceEqual(new[] { "n1.txt", "Sonder.txt" }));
            Assert.Null(d.EditBox);

            // die Vorlage ändert diese Zeile nicht mehr
            Ctl<TextBox>(d, "NameInput").Text = "m[C]";
            Pump.Until(() => d.PreviewCurrent && d.NewNames.SequenceEqual(new[] { "m1.txt", "Sonder.txt" }));

            // Esc beim Bearbeiten: nur das Bearbeiten endet
            list.SelectedIndex = 0;
            d.FocusList();
            Press(w, Key.F2, PhysicalKey.F2);
            Pump.Until(() => d.EditBox is { IsFocused: true });
            d.EditBox!.Text = "verworfen.txt";
            Press(w, Key.Escape, PhysicalKey.Escape);
            Assert.Same(d, Overlays(w).Current);
            Assert.Null(d.EditBox);
            Assert.Equal(new[] { "m1.txt", "Sonder.txt" }, d.NewNames);

            // leer = zurück zur Vorlage
            list.SelectedIndex = 1;
            d.FocusList();
            Press(w, Key.F2, PhysicalKey.F2);
            Pump.Until(() => d.EditBox is { IsFocused: true });
            d.EditBox!.Text = "";
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => d.PreviewCurrent && d.NewNames.SequenceEqual(new[] { "m1.txt", "m2.txt" }));
            w.Close();
        }

        // ---- Ausführen ----

        [AvaloniaFact]
        public void Enter_Executes_FilesRenamed_UndoAvailable()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt", "drei.txt");
            var (w, rt) = Open(env, a);
            Mark(rt, "eins.txt", "zwei.txt");
            var d = OpenDialog(w);
            Ctl<TextBox>(d, "NameInput").Text = "Foto-[C]";
            Pump.Until(() => d.PreviewCurrent && d.NewNames.SequenceEqual(new[] { "Foto-1.txt", "Foto-2.txt" }));

            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);

            Pump.Until(() => rt.Services.Queue!.Jobs.Count == 1);
            var job = Assert.IsType<RenameJob>(rt.Services.Queue!.Jobs[0]);
            Pump.Until(() => job.IsFinished, 20000);
            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(new[] { "Foto-1.txt", "Foto-2.txt", "drei.txt" }, Files(a));

            // ein Lauf = eine Rückgängig-Aktion; Strg+Z nimmt ihn zurück
            UndoAction act = rt.Services.Undo!.LatestOpen()!;
            Assert.Equal("Mehrfach-Umbenennen (2)", act.Title);
            Assert.Equal(2, act.Steps.Count);
            Press(w, Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
            UndoConfirmDialog? confirm = null;
            Pump.Until(() => (confirm = Overlays(w).Current as UndoConfirmDialog) != null);
            Pump.Until(() => confirm!.AcceptsInput);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => rt.Services.Queue.Jobs.Count == 2);
            var undo = Assert.IsType<UndoJob>(rt.Services.Queue.Jobs[1]);
            Pump.Until(() => undo.IsFinished, 20000);
            Assert.Equal(new[] { "drei.txt", "eins.txt", "zwei.txt" }, Files(a));
            w.Close();
        }

        [AvaloniaFact]
        public void Enter_WhilePreviewPending_WaitsForCurrentPreview()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            var (w, rt) = Open(env, a);
            Mark(rt, "eins.txt", "zwei.txt");
            var d = OpenDialog(w);

            // Eingabe und sofort Enter: ausgeführt wird die neue Vorschau, nicht die alte (unveränderte)
            Ctl<TextBox>(d, "NameInput").Text = "Neu-[C]";
            Pump.Until(() => !d.PreviewCurrent);                                             // geändert, die neue Vorschau ist noch nicht da
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);

            Pump.Until(() => rt.Services.Queue!.Jobs.Count == 1);
            var job = Assert.IsType<RenameJob>(rt.Services.Queue!.Jobs[0]);
            Pump.Until(() => job.IsFinished, 20000);
            Assert.Equal(new[] { "Neu-1.txt", "Neu-2.txt" }, Files(a));
            w.Close();
        }

        [AvaloniaFact]
        public void Esc_ChangesNothing()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            var (w, rt) = Open(env, a);
            Mark(rt, "eins.txt", "zwei.txt");
            var d = OpenDialog(w);
            Ctl<TextBox>(d, "NameInput").Text = "Foto-[C]";
            Pump.Until(() => d.PreviewCurrent && d.NewNames.SequenceEqual(new[] { "Foto-1.txt", "Foto-2.txt" }));

            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Pump.Until(() => true);

            Assert.Empty(rt.Services.Queue!.Jobs);
            Assert.Null(rt.Services.Undo!.LatestOpen());
            Assert.Equal(new[] { "eins.txt", "zwei.txt" }, Files(a));
            w.Close();
        }

        // ---- Vorlagen ----

        [AvaloniaFact]
        public void SaveLoadTemplate()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a);
            Mark(rt, "eins.txt");
            var d = OpenDialog(w);

            // ohne Namen: Hinweis, nichts gespeichert
            Click(d, "SaveButton");
            Assert.Equal("Bitte einen Namen für die Vorlage angeben.", d.Status);

            Ctl<TextBox>(d, "NameInput").Text = "Foto-[C]";
            Ctl<TextBox>(d, "ExtInput").Text = "jpg";
            Ctl<TextBox>(d, "StartInput").Text = "10";
            Ctl<TextBox>(d, "StepInput").Text = "5";
            Ctl<TextBox>(d, "DigitsInput").Text = "4";
            Ctl<TextBox>(d, "SearchInput").Text = "a";
            Ctl<TextBox>(d, "ReplaceInput").Text = "b";
            Ctl<CheckBox>(d, "MatchCaseBox").IsChecked = true;
            Ctl<ComboBox>(d, "CaseBox").SelectedIndex = (int)CaseMode.Lower;
            Ctl<TextBox>(d, "TemplateNameInput").Text = "Meine Fotos";
            Click(d, "SaveButton");

            Pump.Until(() => d.TemplateNames.SequenceEqual(new[] { "Meine Fotos" }));
            var saved = Assert.Single(new RenameTemplateStore(env.Store).All());
            Assert.Equal("Meine Fotos", saved.Name);
            Assert.Equal(("Foto-[C]", "jpg", 10, 5, 4), (saved.Options.NameTemplate, saved.Options.ExtTemplate, saved.Options.CounterStart, saved.Options.CounterStep, saved.Options.CounterDigits));
            Assert.Equal(("a", "b", true, false, CaseMode.Lower), (saved.Options.Search, saved.Options.Replace, saved.Options.MatchCase, saved.Options.UseRegex, saved.Options.Case));

            // alles ändern, dann die Vorlage wählen und laden
            Ctl<TextBox>(d, "NameInput").Text = "anders";
            Ctl<TextBox>(d, "ExtInput").Text = "[E]";
            Ctl<TextBox>(d, "SearchInput").Text = "";
            Ctl<CheckBox>(d, "MatchCaseBox").IsChecked = false;
            Ctl<ComboBox>(d, "CaseBox").SelectedIndex = 0;
            Ctl<TextBox>(d, "TemplateNameInput").Text = "";
            var box = Ctl<ComboBox>(d, "TemplateBox");
            box.SelectedIndex = -1;
            box.SelectedIndex = 0;
            Pump.Until(() => Ctl<TextBox>(d, "TemplateNameInput").Text == "Meine Fotos");   // die Auswahl trägt den Namen ein
            Click(d, "LoadButton");

            Assert.Equal("Foto-[C]", Ctl<TextBox>(d, "NameInput").Text);
            Assert.Equal("jpg", Ctl<TextBox>(d, "ExtInput").Text);
            Assert.Equal("10", Ctl<TextBox>(d, "StartInput").Text);
            Assert.Equal("5", Ctl<TextBox>(d, "StepInput").Text);
            Assert.Equal("4", Ctl<TextBox>(d, "DigitsInput").Text);
            Assert.Equal("a", Ctl<TextBox>(d, "SearchInput").Text);
            Assert.Equal("b", Ctl<TextBox>(d, "ReplaceInput").Text);
            Assert.True(Ctl<CheckBox>(d, "MatchCaseBox").IsChecked);
            Assert.Equal((int)CaseMode.Lower, Ctl<ComboBox>(d, "CaseBox").SelectedIndex);
            Pump.Until(() => d.PreviewCurrent && d.NewNames.SequenceEqual(new[] { "foto-0010.jpg" }));

            // löschen
            Click(d, "DeleteButton");
            Pump.Until(() => d.TemplateNames.Count == 0);
            Assert.Empty(new RenameTemplateStore(env.Store).All());
            w.Close();
        }

        [AvaloniaFact]
        public void Templates_ListedFromStore_WhenOpened()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var store = new RenameTemplateStore(env.Store);
            store.Save("Zweite", new RenameOptions { NameTemplate = "z" });
            store.Save("Erste", new RenameOptions { NameTemplate = "e" });
            var (w, rt) = Open(env, a);
            Mark(rt, "eins.txt");
            var d = OpenDialog(w);

            Pump.Until(() => d.TemplateNames.SequenceEqual(new[] { "Erste", "Zweite" }));
            w.Close();
        }

        // ---- Darstellung ----

        /// <summary>
        /// Im kleinen Fenster (1.000 × 600, Prüfliste C; noch niedriger 1.000 × 480) bleiben „Umbenennen“, „Abbrechen“ und die Hilfe ganz im
        /// Dialog und im Fenster: zuerst wird die Vorschau kürzer (bis 96 Pixel), dann lässt sich der Regelteil oben blättern. Im großen
        /// Fenster blättert nichts, die Vorschau hat ihre volle Höhe.
        /// </summary>
        [AvaloniaFact]
        public void SmallWindow_1000x600_ButtonsAndHelpInside_RulesScroll()
        {
            using var env = new TestEnv();
            string[] names = Enumerable.Range(1, 30).Select(i => $"datei{i:00}.txt").ToArray();
            string a = env.Folder("a", names);
            var (w, rt) = Open(env, a);
            Mark(rt, names);
            var d = OpenDialog(w);
            w.WindowState = WindowState.Normal;
            void Resize(int height)
            {
                w.Width = 1000;
                w.Height = height;
                Pump.Until(() => w.ClientSize.Height == height);
                Pump.Until(() => true);
            }
            void ButtonsAndHelpInside()
            {
                foreach (string name in new[] { "ExecuteButton", "CancelButton", "HelpText" })
                {
                    Control c = Ctl<Control>(d, name);
                    Point bottom = c.TranslatePoint(new Point(c.Bounds.Width, c.Bounds.Height), d)!.Value;
                    Point inWindow = c.TranslatePoint(new Point(c.Bounds.Width, c.Bounds.Height), w)!.Value;
                    Assert.True(c.IsEffectivelyVisible, name);
                    Assert.True(bottom.Y <= d.Bounds.Height + 0.5, $"{name}: {bottom} außerhalb des Dialogs {d.Bounds.Size}");
                    Assert.True(inWindow.Y <= w.ClientSize.Height && inWindow.X <= w.ClientSize.Width, $"{name}: {inWindow} außerhalb von {w.ClientSize}");
                }
            }

            Resize(600);
            ButtonsAndHelpInside();
            Assert.True(Ctl<ListBox>(d, "PreviewList").Bounds.Height < 200);                // die Vorschau ist kürzer geworden

            Resize(480);
            ButtonsAndHelpInside();
            var rules = Ctl<ScrollViewer>(d, "RuleScroll");
            Assert.Equal(96, Ctl<ListBox>(d, "PreviewList").Bounds.Height, 0.5);            // zuerst die Vorschau kürzer …
            Assert.True(rules.Extent.Height > rules.Viewport.Height);                       // … dann blättert der Regelteil

            Resize(900);                                                                     // wieder groß: nichts zu blättern
            Assert.Equal(200, Ctl<ListBox>(d, "PreviewList").Bounds.Height, 0.5);
            Assert.True(rules.Extent.Height <= rules.Viewport.Height + 0.5);
            w.Close();
        }

        // ---- Prüfbefunde ----

        /// <summary>
        /// Direkt nach Strg+M getippt: kein Zeichen geht verloren (R20); Enter in der Sperre führt nichts aus – auch nicht, wenn die Sperre
        /// danach vorbei ist. Die Sperre wird für den Test auf eine Minute gesetzt (und danach aufgehoben), damit „in der Sperre“ nicht vom
        /// Tempo des Rechners abhängt (die echte ist ≥ 300 ms).
        /// </summary>
        [AvaloniaFact]
        public void TypingRightAfterCtrlM_ReachesNameField_EnterInsideGuard_DoesNothing()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a);
            Mark(rt, "eins.txt");

            Press(w, Key.M, PhysicalKey.M, RawInputModifiers.Control);
            MultiRenameDialog? d = null;
            Pump.Until(() => (d = Overlays(w).Current as MultiRenameDialog) != null);
            Assert.True(d!.ExecuteGuard >= TimeSpan.FromMilliseconds(300));                  // die echte Sperre
            d.ExecuteGuard = TimeSpan.FromMinutes(1);
            Assert.False(d.GuardOver);
            w.KeyTextInput("Neu");                                                           // sofort tippen: kein Zeichen geht verloren
            Pump.Until(() => Ctl<TextBox>(d, "NameInput").Text == "Neu");
            Press(w, Key.Enter, PhysicalKey.Enter);                                          // in der Sperre: führt nichts aus
            Pump.Until(() => d.PreviewCurrent);
            Pump.Until(() => true);
            Assert.Same(d, Overlays(w).Current);
            Assert.Empty(rt.Services.Queue!.Jobs);

            d.ExecuteGuard = TimeSpan.Zero;                                                  // Sperre vorbei: das frühere Enter wirkt nicht nach
            Assert.True(d.GuardOver);
            Pump.Until(() => true);
            Assert.Same(d, Overlays(w).Current);
            Assert.Empty(rt.Services.Queue!.Jobs);
            Assert.Equal(new[] { "eins.txt" }, Files(a));
            w.Close();
        }

        [AvaloniaFact]
        public void Enter_OnCheckBox_WithConflict_KeepsCheckBox_ShowsHint()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            var (w, rt) = Open(env, a);
            Mark(rt, "eins.txt", "zwei.txt");
            var d = OpenDialog(w);
            Ctl<TextBox>(d, "NameInput").Text = "gleich";
            Pump.Until(() => d.PreviewCurrent && d.ConflictCount == 2);
            var box = Ctl<CheckBox>(d, "RegexBox");
            box.Focus(NavigationMethod.Tab);
            Pump.Until(() => box.IsFocused);

            Press(w, Key.Enter, PhysicalKey.Enter);

            Assert.False(box.IsChecked);
            Assert.Same(d, Overlays(w).Current);
            Assert.Equal("2 Konflikte – erst beheben", d.Status);
            w.Close();
        }

        [AvaloniaFact]
        public void AccessKeys_ViaKeyboard_InsertTokenAndToggleCheckBox()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a);
            Mark(rt, "eins.txt");
            var d = OpenDialog(w);
            var name = Ctl<TextBox>(d, "NameInput");
            name.Text = "";
            name.Focus(NavigationMethod.Tab);

            w.KeyPress(Key.Z, RawInputModifiers.Alt, PhysicalKey.Z, "z"); w.KeyRelease(Key.Z, RawInputModifiers.Alt, PhysicalKey.Z, "z");                           // „_Zähler [C]“
            Pump.Until(() => name.Text == "[C]");
            w.KeyPress(Key.G, RawInputModifiers.Alt, PhysicalKey.G, "g"); w.KeyRelease(Key.G, RawInputModifiers.Alt, PhysicalKey.G, "g");                           // „_Groß/Klein beachten“
            Pump.Until(() => Ctl<CheckBox>(d, "MatchCaseBox").IsChecked == true);
            w.Close();
        }

        [Fact]
        public void AccessKeys_Unique_InBothLanguages()
        {
            string[] labels =
            {
                "_Name [N]", "_Teilname [N1-3]", "_Endung [E]", "_Zähler [C]", "_Datum [D]", "Ze_it [T]", "Regulärer _Ausdruck", "_Groß/Klein beachten",
            };
            foreach (string lang in new[] { "de", "en" })
            {
                L.Init(lang);
                var keys = labels.Select(L.T).Select(t => char.ToUpperInvariant(t[t.IndexOf('_') + 1])).ToList();
                Assert.Equal(keys.Count, keys.Distinct().Count());
            }
        }
    }
}
