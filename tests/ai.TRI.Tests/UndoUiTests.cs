using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using Aitri.Controls;
using Aitri.Dialogs;
using Aitri.Views;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Rückgängig an der Oberfläche: Strg+Z mit Rückfrage, Rückfrage mit Problemen (nur „Schließen“), der Rückgängig-Verlauf und Strg+Z in
    /// Textfeldern – jeweils durch das echte Hauptfenster bedient. Aufgezeichnet wird im Journal des Test-Einstellungsordners. Texte auf Deutsch.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class UndoUiTests : IDisposable
    {
        public void Dispose() => L.Init(L.Detect());

        // ---- Hilfen ----

        static (MainWindow, AppRuntime) Open(TestEnv env, string dir, FakePlatform? platform = null)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            env.Session(dir, dir);
            var rt = env.Start(platform ?? new FakePlatform());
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

        static void CtrlZ(Window w) => Press(w, Key.Z, PhysicalKey.Z, RawInputModifiers.Control);

        static OverlayHost Overlays(Window w) => w.FindControl<OverlayHost>("Overlays")!;

        static T WaitForOverlay<T>(Window w) where T : Overlay
        {
            T? o = null;
            Pump.Until(() => (o = Overlays(w).Current as T) != null);
            return o!;
        }

        /// <summary>Rückfrage: erst nach der Sperre nach dem Erscheinen (Doppelklickzeit, mindestens 300 ms) zählen Eingaben.</summary>
        static T WaitForPrompt<T>(Window w) where T : Overlay
        {
            T o = WaitForOverlay<T>(w);
            Pump.Until(() => o.AcceptsInput);
            return o;
        }

        static void WaitClosed(Window w) => Pump.Until(() => Overlays(w).Current == null);

        static string MessageOf(Window w) => w.FindControl<TextBlock>("MessageText")!.Text ?? "";

        /// <summary>Benennt um wie F2 (aufgezeichnet im Journal des Programms) und liefert die Aktion.</summary>
        static UndoAction Rename(AppRuntime rt, string dir, string from, string to)
        {
            Assert.Null(FileOps.Rename(rt.Platform.Fs, Path.Combine(dir, from), to, rt.Services.Undo));
            return rt.Services.Undo!.LatestOpen()!;
        }

        // ---- Strg+Z ----

        [AvaloniaFact]
        public void CtrlZ_ShowsConfirm_EnterUndoes()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "alt.txt");
            var (w, rt) = Open(env, a);
            UndoAction act = Rename(rt, a, "alt.txt", "neu.txt");

            CtrlZ(w);
            var dlg = WaitForPrompt<UndoConfirmDialog>(w);
            Assert.Equal("Rückgängig machen", dlg.Heading);
            Assert.Equal(act.Title, dlg.TitleText);
            Assert.Contains("1 Schritt", dlg.DetailText);
            Assert.Contains(Format.Date(act.TimeUtc, FileColumns.Culture), dlg.DetailText);
            Assert.Contains("Benutzer", dlg.DetailText);                                     // Herkunft übersetzt
            Assert.False(dlg.ProblemsVisible);
            Assert.False(dlg.NotesVisible);                                                  // eine Datei: nichts, was mitgeht
            Assert.True(dlg.UndoButton.IsVisible && dlg.UndoButton.IsDefault);
            Assert.Empty(rt.Services.Queue!.Jobs);

            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => rt.Services.Queue.Jobs.Count == 1);
            var job = Assert.IsType<UndoJob>(rt.Services.Queue.Jobs[0]);
            Pump.Until(() => job.IsFinished, 20000);
            Assert.Equal(JobState.Done, job.State);
            Assert.True(File.Exists(Path.Combine(a, "alt.txt")));
            Assert.False(File.Exists(Path.Combine(a, "neu.txt")));
            Assert.Null(rt.Services.Undo!.LatestOpen());

            // nichts mehr offen: nur ein Hinweis, kein Dialog
            CtrlZ(w);
            Pump.Until(() => MessageOf(w) == "Nichts rückgängig zu machen");
            Assert.Null(Overlays(w).Current);
            w.Close();
        }

        [AvaloniaFact]
        public void CtrlZ_WithProblems_OnlyClose()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "alt.txt");
            var (w, rt) = Open(env, a);
            UndoAction act = Rename(rt, a, "alt.txt", "neu.txt");
            string neu = Path.Combine(a, "neu.txt");
            File.WriteAllText(neu, "seither bearbeitet");

            CtrlZ(w);
            var dlg = WaitForPrompt<UndoConfirmDialog>(w);
            Assert.Equal("Lässt sich nicht rückgängig machen", dlg.Heading);
            Assert.True(dlg.ProblemsVisible);
            Assert.Contains("Seither verändert", dlg.ProblemsText);
            Assert.Contains(neu, dlg.ProblemsText);
            Assert.False(dlg.UndoButton.IsVisible);                                          // nur „Schließen“
            Assert.Equal("Schließen", dlg.CloseButton.Content);
            Assert.True(dlg.CloseButton.IsDefault);

            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => true);
            Assert.Empty(rt.Services.Queue!.Jobs);
            Assert.Equal("seither bearbeitet", File.ReadAllText(neu));
            Assert.False(File.Exists(Path.Combine(a, "alt.txt")));
            Assert.Equal(act.Id, rt.Services.Undo!.LatestOpen()!.Id);                       // bleibt offen
            w.Close();
        }

        /// <summary>
        /// Ein kopierter Ordner aus einer älteren Aufzeichnung (ohne Zusammenfassung seines Inhalts, R39): die Rücknahme geht, aber die
        /// Rückfrage sagt ehrlich, wie viele Einträge mit ihm in den Papierkorb wandern. Abbrechen nimmt nichts zurück.
        /// </summary>
        [AvaloniaFact]
        public void CtrlZ_OldFolderStep_ConfirmNamesEntries()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            string kopie = env.Folder(Path.Combine("a", "Kopie"), "eins.txt", "zwei.txt");
            Directory.CreateDirectory(Path.Combine(kopie, "Unter"));
            var (w, rt) = Open(env, a);
            var stamp = FileStamp.From(rt.Platform.Fs.Stat(kopie)!);
            rt.Services.Undo!.Append(new UndoAction(Guid.NewGuid(), DateTime.UtcNow, "Kopieren nach a", UndoRecorder.UserOrigin,
                new[] { new UndoStep(UndoStepKind.Copied, Path.Combine(env.Data, "Kopie"), kopie, stamp) }));

            CtrlZ(w);
            var dlg = WaitForPrompt<UndoConfirmDialog>(w);
            Assert.Equal("Rückgängig machen", dlg.Heading);
            Assert.True(dlg.NotesVisible);
            Assert.Equal("Ordner „" + kopie + "“ mit 3 Einträgen wandert in den Papierkorb.", dlg.NotesText);
            Assert.True(dlg.UndoButton.IsVisible && dlg.UndoButton.IsDefault);

            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Pump.Until(() => true);
            Assert.Empty(rt.Services.Queue!.Jobs);
            Assert.True(Directory.Exists(kopie));
            w.Close();
        }

        /// <summary>In Textfeldern (Befehlszeile, Umbenennen in der Liste) gehört Strg+Z dem Textfeld, nicht dem Rückgängig der Dateien.</summary>
        [AvaloniaFact]
        public void CtrlZ_InTextBox_StaysWithTextBox()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "alt.txt", "zweite.txt");
            var (w, rt) = Open(env, a);
            UndoAction act = Rename(rt, a, "alt.txt", "neu.txt");

            TextBox box = w.FindControl<CommandLine>("CmdLine")!.InputBox;
            box.Focus();
            Pump.Until(() => box.IsFocused);
            w.KeyTextInput("abc");
            Pump.Until(() => box.Text == "abc");
            CtrlZ(w);
            Pump.Until(() => box.Text != "abc");                                             // das Rückgängig des Textfelds
            Assert.Null(Overlays(w).Current);
            Press(w, Key.Escape, PhysicalKey.Escape);                                        // Fokus zurück in die Liste
            Pump.Until(() => !box.IsFocused);

            Pump.Until(() => rt.Ws.Left.Active.View.TrySelect("zweite.txt"));
            Press(w, Key.F2, PhysicalKey.F2);
            var ed = WaitForOverlay<InlineRename>(w);
            Pump.Until(() => ed.Box.IsFocused);
            CtrlZ(w);
            Assert.Same(ed, Overlays(w).Current);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);

            Pump.Until(() => true);
            Assert.Empty(rt.Services.Queue!.Jobs);
            Assert.Equal(act.Id, rt.Services.Undo!.LatestOpen()!.Id);
            Assert.True(File.Exists(Path.Combine(a, "neu.txt")));
            w.Close();
        }

        // ---- Verlauf ----

        [AvaloniaFact]
        public void History_ListsUndone_GreyedAndNotSelectable()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt", "drei.txt");
            var (w, rt) = Open(env, a);
            UndoAction eins = Rename(rt, a, "eins.txt", "eins-neu.txt");
            UndoAction zwei = Rename(rt, a, "zwei.txt", "zwei-neu.txt");
            UndoAction drei = Rename(rt, a, "drei.txt", "drei-neu.txt");
            rt.Services.Undo!.MarkUndone(zwei.Id);                                          // schon zurückgenommen

            w.Execute("undo.history");                                                       // nur über die Palette erreichbar
            var h = WaitForOverlay<UndoHistoryDialog>(w);
            // neueste oben; Spalten Zeit (lokal), Titel, Anzahl Schritte, Herkunft
            Assert.Equal(new[] { drei.Id, zwei.Id, eins.Id }, h.Items.Select(i => i.Action.Id));
            Assert.Equal(new[] { Format.Date(drei.TimeUtc, FileColumns.Culture), drei.Title, "1 Schritt", "Benutzer" }, h.Cells(0));
            Assert.Equal(zwei.Title, h.Cells(1)[1]);
            Assert.False(h.IsMuted(0));
            Assert.True(h.IsMuted(1));                                                       // grau
            Assert.False(h.IsMuted(2));
            Assert.Equal(0, h.SelectedIndex);

            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(2, h.SelectedIndex);                                                // nicht wählbar: übersprungen
            Press(w, Key.Up, PhysicalKey.ArrowUp);
            Assert.Equal(0, h.SelectedIndex);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Press(w, Key.Enter, PhysicalKey.Enter);

            // Enter auf einer offenen Aktion: Vorprüfung, dann die Rückfrage für genau diese
            var dlg = WaitForPrompt<UndoConfirmDialog>(w);
            Assert.Equal(eins.Title, dlg.TitleText);
            Assert.True(dlg.UndoButton.IsVisible);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Pump.Until(() => true);
            Assert.Empty(rt.Services.Queue!.Jobs);
            Assert.True(File.Exists(Path.Combine(a, "eins-neu.txt")));
            w.Close();
        }

        /// <summary>Teilweise zurückgenommen (erledigte Schritte im Journal): im Verlauf so benannt, nicht grau, wählbar; die Rückfrage nennt den Rest.</summary>
        [AvaloniaFact]
        public void History_PartiallyUndone_ShownAndSelectable()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "x.txt", "y.txt");
            var (w, rt) = Open(env, a);
            UndoStep Created(string name) => new(UndoStepKind.Created, "", Path.Combine(a, name), FileStamp.From(rt.Platform.Fs.Stat(Path.Combine(a, name))!));
            var act = new UndoAction(Guid.NewGuid(), DateTime.UtcNow, "Zwei neue Dateien", UndoRecorder.UserOrigin, new[] { Created("x.txt"), Created("y.txt") });
            rt.Services.Undo!.Append(act);
            rt.Services.Undo.MarkStepsUndone(act.Id, new[] { 0 });

            w.Execute("undo.history");
            var h = WaitForOverlay<UndoHistoryDialog>(w);
            Assert.Equal("teilweise zurückgenommen – 1 von 2 Schritten offen", h.Cells(0)[2]);
            Assert.False(h.IsMuted(0));
            Assert.Equal(0, h.SelectedIndex);
            Press(w, Key.Enter, PhysicalKey.Enter);

            var dlg = WaitForPrompt<UndoConfirmDialog>(w);
            Assert.Contains("teilweise zurückgenommen – 1 von 2 Schritten offen", dlg.DetailText);
            Assert.False(dlg.ProblemsVisible);                                               // der erledigte Schritt ist kein Problem
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            w.Close();
        }

        /// <summary>Viele Probleme: höchstens 20 Zeilen plus „… und n weitere“; die Liste lässt sich per Tastatur blättern (Fokus auf „Schließen“).</summary>
        [AvaloniaFact]
        public void ConfirmDialog_ManyProblems_CappedAndScrollableByKeyboard()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "da.txt");
            var (w, rt) = Open(env, a);
            var stamp = new FileStamp(1, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), false);
            var steps = Enumerable.Range(1, 25).Select(i => new UndoStep(UndoStepKind.Created, "", Path.Combine(a, "weg" + i + ".txt"), stamp)).ToArray();
            rt.Services.Undo!.Append(new UndoAction(Guid.NewGuid(), DateTime.UtcNow, "Viele", UndoRecorder.UserOrigin, steps));

            CtrlZ(w);
            var dlg = WaitForPrompt<UndoConfirmDialog>(w);
            Assert.Equal("Diese Aktion lässt sich nicht zurücknehmen:", dlg.ProblemIntro);
            string[] lines = dlg.ProblemsText.Split('\n');
            Assert.Equal(21, lines.Length);
            Assert.All(lines.Take(20), l => Assert.StartsWith("Nicht mehr vorhanden: ", l));
            Assert.Equal("… und 5 weitere", lines[20]);
            Pump.Until(() => dlg.CloseButton.IsFocused && dlg.ProblemScroller.Extent.Height > dlg.ProblemScroller.Viewport.Height);
            ScrollViewer sv = dlg.ProblemScroller;
            Assert.Equal(0, sv.Offset.Y);

            Press(w, Key.PageDown, PhysicalKey.PageDown);
            Pump.Until(() => sv.Offset.Y > 0);
            Press(w, Key.End, PhysicalKey.End);
            Pump.Until(() => Math.Abs(sv.Offset.Y - (sv.Extent.Height - sv.Viewport.Height)) < 1);
            Press(w, Key.Home, PhysicalKey.Home);
            Pump.Until(() => sv.Offset.Y == 0);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Pump.Until(() => sv.Offset.Y > 0);
            Press(w, Key.Up, PhysicalKey.ArrowUp);
            Pump.Until(() => sv.Offset.Y == 0);
            Assert.True(dlg.CloseButton.IsFocused);
            Assert.Same(dlg, Overlays(w).Current);

            Press(w, Key.Enter, PhysicalKey.Enter);                                          // Schließen
            WaitClosed(w);
            Assert.Empty(rt.Services.Queue!.Jobs);
            w.Close();
        }

        // ---- langsame Vorprüfung ----

        /// <summary>
        /// Ein neuer Ordner (aufgezeichnet mit der Zusammenfassung seines Inhalts) und eine Ersatz-Plattform, deren Aufzählen genau dieses Ordners
        /// wartet – wie ein großer Ordner auf einem NAS. Liefert Fenster, Laufzeit, Plattform und den Ordner.
        /// </summary>
        static (MainWindow W, AppRuntime Rt, FakePlatform P, string Folder) SlowFolder(TestEnv env)
        {
            string a = env.Folder("a", "x.txt");
            var platform = new FakePlatform();
            var (w, rt) = Open(env, a, platform);
            Assert.Null(FileOps.CreateFolder(rt.Platform.Fs, a, "Neu", rt.Services.Undo));
            string neu = Path.Combine(a, "Neu");
            Assert.NotNull(rt.Services.Undo!.LatestOpen()!.Steps.Single().Tree);
            platform.EnumerateGate = new System.Threading.ManualResetEventSlim(false);
            platform.EnumerateGated = d => string.Equals(FsPath.Normalize(d), FsPath.Normalize(neu), StringComparison.OrdinalIgnoreCase);
            return (w, rt, platform, neu);
        }

        /// <summary>
        /// Dauert die Vorprüfung länger als 300 ms, erscheint ein Wartehinweis mit „Abbrechen“; Esc bricht die Prüfung bis in den Baumdurchlauf ab –
        /// keine Rückfrage, nichts bewegt, die Meldung sagt es.
        /// </summary>
        [AvaloniaFact]
        public void Undo_SlowPrecheck_BusyHint_EscCancels_NothingMoved()
        {
            using var env = new TestEnv();
            var (w, rt, platform, neu) = SlowFolder(env);

            CtrlZ(w);
            BusyHint hint = WaitForOverlay<BusyHint>(w);
            Assert.Equal("Rückgängig wird geprüft …", hint.Text);
            Assert.True(hint.CancelButton.IsFocused);
            Assert.Equal(1, platform.EnumerateGatedCalls);                                   // die Prüfung wartet im Baumdurchlauf

            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => MessageOf(w) == "Rückgängig abgebrochen – nichts verändert.");
            Assert.Null(Overlays(w).Current);
            Assert.Empty(rt.Services.Queue!.Jobs);
            Assert.True(Directory.Exists(neu));
            Assert.NotNull(rt.Services.Undo!.LatestOpen());

            // danach geht Strg+Z wieder (keine hängende Sperre)
            platform.EnumerateGate!.Set();
            CtrlZ(w);
            var dlg = WaitForPrompt<UndoConfirmDialog>(w);
            Assert.Equal("Rückgängig machen", dlg.Heading);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            w.Close();
        }

        /// <summary>
        /// Ein zweites Strg+Z, während die Vorprüfung noch läuft, startet keine zweite (Hinweis „Rückgängig wird schon geprüft.“); nach der
        /// Prüfung kommt genau eine Rückfrage.
        /// </summary>
        [AvaloniaFact]
        public void Undo_CtrlZTwice_OnePrecheck()
        {
            using var env = new TestEnv();
            var (w, rt, platform, _) = SlowFolder(env);

            CtrlZ(w);
            CtrlZ(w);
            Pump.Until(() => MessageOf(w) == "Rückgängig wird schon geprüft.");
            Pump.Until(() => platform.EnumerateGatedCalls == 1);
            platform.EnumerateGate!.Set();
            var dlg = WaitForPrompt<UndoConfirmDialog>(w);
            Assert.Equal(1, platform.EnumerateGatedCalls);
            CtrlZ(w);                                                                        // gehört der offenen Rückfrage
            Pump.Until(() => true);
            Assert.Same(dlg, Overlays(w).Current);
            Assert.Equal(1, platform.EnumerateGatedCalls);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Assert.Empty(rt.Services.Queue!.Jobs);
            w.Close();
        }

        /// <summary>
        /// Strg+Z überspringt eine neuere Aktion, die sich nie zurücknehmen lässt (neuer Ordner ohne Papierkorb) – ohne ihren Baum zu durchlaufen
        /// (M4: erst die Frage nach dem Papierkorb). Die Rückfrage für die ältere nennt die übersprungene und hat „Abbrechen“ als Standard (M3):
        /// ein gewohntes Strg+Z, Eingabe nimmt nichts zurück.
        /// </summary>
        [AvaloniaFact]
        public void CtrlZ_SkippedNewer_DefaultCancel_NoTreeWalkWithoutBin()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "alt.txt");
            var platform = new FakePlatform();
            var (w, rt) = Open(env, a, platform);
            UndoAction rename = Rename(rt, a, "alt.txt", "neu.txt");
            Assert.Null(FileOps.CreateFolder(rt.Platform.Fs, a, "NAS", rt.Services.Undo));
            UndoAction stuck = rt.Services.Undo!.LatestOpen()!;
            string nas = Path.Combine(a, "NAS");
            platform.CanRecycleResult = false;                                               // wie ein NAS ohne Papierkorb
            platform.EnumerateGate = new System.Threading.ManualResetEventSlim(false);       // ein Baumdurchlauf hinge hier
            platform.EnumerateGated = d => string.Equals(FsPath.Normalize(d), FsPath.Normalize(nas), StringComparison.OrdinalIgnoreCase);

            CtrlZ(w);
            var dlg = WaitForPrompt<UndoConfirmDialog>(w);
            Assert.Equal(rename.Title, dlg.TitleText);
            Assert.True(dlg.NotesVisible);
            Assert.Contains("„" + stuck.Title + "“", dlg.NotesText);
            Assert.True(dlg.CloseButton.IsDefault);
            Assert.False(dlg.UndoButton.IsDefault);
            Assert.True(dlg.CloseButton.IsFocused);
            Assert.Equal(0, platform.EnumerateGatedCalls);

            Press(w, Key.Enter, PhysicalKey.Enter);                                          // Abbrechen
            WaitClosed(w);
            Assert.Empty(rt.Services.Queue!.Jobs);
            Assert.True(File.Exists(Path.Combine(a, "neu.txt")));
            Assert.True(Directory.Exists(nas));
            w.Close();
        }
    }
}
