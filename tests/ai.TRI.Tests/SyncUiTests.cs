using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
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
    /// Angleichen an der Oberfläche (Konzept 5.6 und 6, Task 13): in der Vergleichsansicht die Aktion je Zeile (Spalte „Aktion“, Leertaste wechselt),
    /// Strg+Eingabe (Mac Cmd+Eingabe) zeigt die Vorschau, „Angleichen“ startet einen Auftrag, danach werden die betroffenen Zeilen neu bestimmt,
    /// Übersprungenes trägt seinen Grund; Strg+Z nimmt das Angleichen als Ganzes zurück. Alles per Tastatur. Texte auf Deutsch.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class SyncUiTests : IDisposable
    {
        static readonly DateTime T0 = new(2026, 3, 2, 10, 0, 0, DateTimeKind.Utc);

        public SyncUiTests() => L.Init("de");
        public void Dispose() => L.Init(L.Detect());

        sealed record Ui(MainWindow W, AppRuntime Rt, FakePlatform P, string Left, string Right);

        static string File(string dir, string rel, string content, DateTime? modified = null)
        {
            string p = Path.Combine(dir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            System.IO.File.WriteAllText(p, content);
            System.IO.File.SetLastWriteTimeUtc(p, modified ?? T0);
            return p;
        }

        /// <summary>Links: a.txt (gleich), b.txt (neuer), nurlinks.txt, Steuer\ (nur links, zwei Dateien); rechts: a.txt, b.txt (alt), nurrechts.txt.</summary>
        static Ui Open(TestEnv env)
        {
            string left = Path.Combine(env.Data, "Links"), right = Path.Combine(env.Data, "Rechts");
            File(left, "a.txt", "gleich");
            File(right, "a.txt", "gleich");
            File(left, "b.txt", "neu", T0.AddHours(3));
            File(right, "b.txt", "alt");
            File(left, "nurlinks.txt", "l");
            File(right, "nurrechts.txt", "r");
            File(left, Path.Combine("Steuer", "2023.docx"), "s1");
            File(left, Path.Combine("Steuer", "2024.docx"), "s22");
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            env.Store.Save(SettingsStore.SessionFile, new SessionState
            {
                Width = 2000,
                LeftTabs = [new TabState { Path = left }],
                RightTabs = [new TabState { Path = right }],
            });
            var p = new FakePlatform { BinDir = Path.Combine(env.Data, "Korb") };
            AppRuntime rt = env.Start(p);
            MainWindow w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            return new Ui(w, rt, p, left, right);
        }

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None, string? text = null)
        {
            w.KeyPress(key, mods, physical, text);
            w.KeyRelease(key, mods, physical, text);
            Pump.Until(() => true);
        }

        static void Alt(Window w, Key key, PhysicalKey physical) => Press(w, key, physical, RawInputModifiers.Alt, key.ToString().ToLowerInvariant());

        static T WaitForPrompt<T>(Window w) where T : Overlay
        {
            var host = w.FindControl<OverlayHost>("Overlays")!;
            T? o = null;
            Pump.Until(() => (o = host.Current as T) != null);
            Pump.Until(() => o!.AcceptsInput);
            return o!;
        }

        static bool OverlayOpen(Window w) => w.FindControl<OverlayHost>("Overlays")!.Current != null;

        static CompareView Compare(Ui ui)
        {
            Press(ui.W, Key.F2, PhysicalKey.F2, RawInputModifiers.Shift);
            WaitForPrompt<CompareOptionsDialog>(ui.W);
            Press(ui.W, Key.Enter, PhysicalKey.Enter);
            CompareView v = ui.W.FindControl<CompareView>("Compare")!;
            Pump.Until(() => v.List is { IsRunning: false });
            return v;
        }

        static string[] Shown(CompareView v) => v.List!.Lines.Select(l => l.Row.Left ?? l.Row.Right ?? "").ToArray();

        static void CtrlEnter(Window w) => Press(w, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);

        static string R(Ui ui, string rel) => Path.Combine(ui.Right, rel);

        [AvaloniaFact]
        public void Compare_Filter_Sync_Preview_Run_CtrlZ()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            CompareView v = Compare(ui);
            Assert.Equal(new[] { "b.txt", "nurlinks.txt", "nurrechts.txt", "Steuer" }, Shown(v));
            Assert.Contains("→ überschreiben", v.RowText(0));   // Spalte „Aktion“ mit der Vorbelegung
            Assert.Contains("← kopieren", v.RowText(2));

            // Filter: „nur rechts“ aus – was nicht zu sehen ist, wird nicht angeglichen
            Press(ui.W, Key.D5, PhysicalKey.Digit5, RawInputModifiers.Alt);
            Assert.Equal(new[] { "b.txt", "nurlinks.txt", "Steuer" }, Shown(v));

            CtrlEnter(ui.W);
            SyncPreviewDialog d = WaitForPrompt<SyncPreviewDialog>(ui.W);
            Assert.StartsWith("Kopieren → 5 · Kopieren ← 0 · Verschieben 0 · Löschen 0 · Überschreiben 1", d.CountsText);
            Assert.Equal(5, d.Lines.Count);
            Assert.Equal("", d.NotUndoableText);
            Assert.True(d.CancelButton.IsDefault);   // überschreibt: Abbrechen ist Standard
            Alt(ui.W, Key.A, PhysicalKey.A);          // _Angleichen: ausdrücklich gewählt
            Pump.Until(() => !OverlayOpen(ui.W));
            Pump.Until(() => v.LastSync is { IsFinished: true } && !v.SyncRunning, 20000);

            SyncJob job = v.LastSync!;
            Assert.Equal(JobState.Done, job.State);
            Assert.Equal("neu", System.IO.File.ReadAllText(R(ui, "b.txt")));
            Assert.Equal("l", System.IO.File.ReadAllText(R(ui, "nurlinks.txt")));
            Assert.Equal("s22", System.IO.File.ReadAllText(R(ui, Path.Combine("Steuer", "2024.docx"))));
            Assert.False(System.IO.File.Exists(Path.Combine(ui.Left, "nurrechts.txt")));   // ausgeblendet: nicht angeglichen
            // die betroffenen Zeilen neu bestimmt: jetzt gleich
            Assert.Empty(Shown(v));
            Assert.Equal(5, v.List!.CountOf(CompareState.Equal));
            Assert.DoesNotContain(ui.P.FsUiThreadCalls, c => c.Contains(ui.Right, StringComparison.OrdinalIgnoreCase));

            // Strg+Z: das ganze Angleichen zurück
            Press(ui.W, Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
            var undoDlg = WaitForPrompt<UndoConfirmDialog>(ui.W);
            Assert.False(undoDlg.ProblemsVisible, undoDlg.ProblemsText);
            Assert.Equal(job.UndoActionId, ui.Rt.Services.Undo!.LatestOpen()?.Id);   // Strg+Z bietet die Aktion des Angleichens an
            Press(ui.W, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => ui.Rt.Services.Queue!.Jobs.OfType<UndoJob>().Any(j => j.IsFinished), 20000);
            Assert.Equal(JobState.Done, ui.Rt.Services.Queue!.Jobs.OfType<UndoJob>().Single().State);
            Assert.Equal("alt", System.IO.File.ReadAllText(R(ui, "b.txt")));
            Assert.False(System.IO.File.Exists(R(ui, "nurlinks.txt")));
            Assert.False(Directory.Exists(R(ui, "Steuer")));
            // danach vergleicht die Ansicht neu
            Pump.Until(() => v.List is { State: CompareRunState.Done } && Shown(v).Contains("Steuer"), 20000);
            Assert.Contains("b.txt", Shown(v));
        }

        static CompareRow Row(CompareState s, string? left, string? right)
            => new(s, left, right, left == null ? null : new FileEntry { Name = left, Kind = EntryKind.File, Size = 10 },
                right == null ? null : new FileEntry { Name = right, Kind = EntryKind.File, Size = 20 }, false, null, []);

        /// <summary>Stand 5: genau eine Aktion ohne Papierkorb heißt „1 Aktion lässt sich nicht …“ (Einzahl), mehrere bleiben in der Mehrzahl.</summary>
        [AvaloniaFact]
        public void SyncPreview_OneNotUndoable_Singular()
        {
            string l = Path.Combine(Path.GetTempPath(), "links"), r = Path.Combine(Path.GetTempPath(), "rechts");
            var one = SyncPlanner.Plan([Row(CompareState.LeftOnly, "neu.txt", null)], SyncTemplate.RightLikeLeft);
            var d = new SyncPreviewDialog(SyncPlanner.Summarize(one, l, r, _ => false), one);
            Assert.StartsWith("1 Aktion lässt sich nicht rückgängig machen (kein Papierkorb).", d.NotUndoableText);
            Assert.DoesNotContain("1 Aktionen", d.NotUndoableText);

            var two = SyncPlanner.Plan([Row(CompareState.LeftOnly, "a.txt", null), Row(CompareState.LeftOnly, "b.txt", null)], SyncTemplate.RightLikeLeft);
            d = new SyncPreviewDialog(SyncPlanner.Summarize(two, l, r, _ => false), two);
            Assert.StartsWith("2 Aktionen lassen sich nicht rückgängig machen (kein Papierkorb).", d.NotUndoableText);
        }

        /// <summary>
        /// Review M3: der Hinweis ohne Papierkorb sagt nur, was zutrifft (endgültig gelöscht, überschrieben, neu angelegt), was „Rückgängig“ danach
        /// noch zurücknimmt, und die Vorschau nennt die Zeilen, die der Filter ausblendet und die unverändert bleiben.
        /// </summary>
        [AvaloniaFact]
        public void Preview_NotUndoable_WordingByKind_HiddenRowsNamed()
        {
            string l = Path.Combine(Path.GetTempPath(), "links"), r = Path.Combine(Path.GetTempPath(), "rechts");
            var copyOnly = SyncPlanner.Plan([Row(CompareState.LeftOnly, "neu.txt", null)], SyncTemplate.RightLikeLeft);
            SyncSummary s = SyncPlanner.Summarize(copyOnly, l, r, _ => false) with { Hidden = 2 };
            var d = new SyncPreviewDialog(s, copyOnly);
            Assert.Contains("1 Aktion lässt sich nicht rückgängig machen (kein Papierkorb).", d.NotUndoableText);
            Assert.DoesNotContain("gelöscht", d.NotUndoableText);
            Assert.DoesNotContain("überschrieben", d.NotUndoableText);
            Assert.Contains("Neu angelegt, bleibt auch nach „Rückgängig“: 1", d.NotUndoableText);
            Assert.Contains("Strg+Z nimmt danach nichts davon zurück.", d.NotUndoableText);   // alles endgültig
            Assert.Contains("2 ausgeblendete Zeilen bleiben unverändert.", d.CountsText);

            var all = SyncPlanner.Plan([Row(CompareState.LeftOnly, "neu.txt", null), Row(CompareState.LeftNewer, "b.txt", "b.txt"),
                Row(CompareState.RightOnly, null, "weg.txt")], SyncTemplate.RightLikeLeft);
            SyncSummary s2 = SyncPlanner.Summarize(all, l, r, _ => false);
            var d2 = new SyncPreviewDialog(s2, all);
            Assert.Contains("Endgültig gelöscht: 1", d2.NotUndoableText);
            Assert.Contains("Endgültig überschrieben: 1", d2.NotUndoableText);
            Assert.Contains("Neu angelegt, bleibt auch nach „Rückgängig“: 1", d2.NotUndoableText);
            Assert.DoesNotContain("ausgeblendete", d2.CountsText);
        }

        /// <summary>
        /// Final-Review Minor 6: nach einem gemischten Angleichen (eine Seite mit, eine ohne Papierkorb) sagt die Vorschau, was Strg+Z danach noch
        /// zurücknimmt – nicht nur, dass das Ganze nicht rückgängig zu machen ist.
        /// </summary>
        [AvaloniaFact]
        public void Preview_Mixed_SaysWhatUndoStillRestores()
        {
            string l = Path.Combine(Path.GetTempPath(), "links"), r = Path.Combine(Path.GetTempPath(), "rechts");
            var items = SyncPlanner.Plan([Row(CompareState.LeftOnly, "neu.txt", null), Row(CompareState.RightOnly, null, "a.txt"),
                Row(CompareState.RightNewer, "b.txt", "b.txt")], SyncTemplate.BothComplete);
            // links mit Papierkorb, rechts ohne
            SyncSummary s = SyncPlanner.Summarize(items, l, r, p => p.StartsWith(l, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(1, s.NotUndoable);
            var d = new SyncPreviewDialog(s, items);
            Assert.Contains("1 Aktion lässt sich nicht rückgängig machen (kein Papierkorb).", d.NotUndoableText);
            Assert.Contains("Strg+Z nimmt danach 2 der 3 Aktionen zurück", d.NotUndoableText);
            Assert.DoesNotContain("nichts davon", d.NotUndoableText);
        }

        [AvaloniaFact]
        public void Preview_HighlightsOverwriteAndDelete_CancelDefault()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            CompareView v = Compare(ui);
            Press(ui.W, Key.Down, PhysicalKey.ArrowDown);
            Press(ui.W, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(2, v.SelectedIndex);
            Press(ui.W, Key.Space, PhysicalKey.Space, text: " ");   // ← kopieren → rechts löschen
            Assert.Contains("✕ rechts löschen", v.RowText(2));

            CtrlEnter(ui.W);
            SyncPreviewDialog d = WaitForPrompt<SyncPreviewDialog>(ui.W);
            Assert.Contains("Löschen 1 · Überschreiben 1", d.CountsText);
            Assert.True(d.CancelButton.IsDefault);
            Assert.False(d.RunButton.IsDefault);
            TextBlock over = d.Lines.Single(t => t.Text!.Contains("b.txt"));
            TextBlock del = d.Lines.Single(t => t.Text!.Contains("nurrechts.txt"));
            Assert.Contains("danger", over.Classes);
            Assert.Contains("danger", del.Classes);
            Assert.DoesNotContain(d.Lines.Single(t => t.Text!.Contains("nurlinks.txt")).Classes, c => c == "danger");
            Press(ui.W, Key.Enter, PhysicalKey.Enter);             // Enter führt nie aus
            Pump.Until(() => !OverlayOpen(ui.W));
            Assert.Empty(ui.Rt.Services.Queue!.Jobs.OfType<SyncJob>());
            Assert.True(System.IO.File.Exists(R(ui, "nurrechts.txt")));
            Assert.Equal("alt", System.IO.File.ReadAllText(R(ui, "b.txt")));

            // ohne Papierkorb: Hinweis und Pflicht-Kästchen
            ui.P.CanRecycleResult = false;
            CtrlEnter(ui.W);
            d = WaitForPrompt<SyncPreviewDialog>(ui.W);
            Assert.Contains("6 Aktionen lassen sich nicht rückgängig machen (kein Papierkorb)", d.NotUndoableText);
            Assert.Contains(d.Lines, t => t.Text!.Contains("nurrechts.txt") && t.Text.Contains("endgültig"));
            Assert.True(d.Understood.IsVisible);
            Assert.False(d.RunButton.IsEnabled);
            Alt(ui.W, Key.I, PhysicalKey.I);                       // _Ich habe verstanden
            Assert.True(d.Understood.IsChecked);
            Assert.True(d.RunButton.IsEnabled);
            Press(ui.W, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !OverlayOpen(ui.W));
            Assert.Empty(ui.Rt.Services.Queue!.Jobs.OfType<SyncJob>());
        }

        [AvaloniaFact]
        public void AfterSync_RowsRefreshed_SkippedShowReason()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            CompareView v = Compare(ui);
            File(ui.Right, "nurlinks.txt", "rechts inzwischen entstanden");   // seit dem Vergleich belegt
            CtrlEnter(ui.W);
            WaitForPrompt<SyncPreviewDialog>(ui.W);
            Alt(ui.W, Key.A, PhysicalKey.A);
            Pump.Until(() => v.LastSync is { IsFinished: true } && !v.SyncRunning, 20000);

            Assert.Equal("rechts inzwischen entstanden", System.IO.File.ReadAllText(R(ui, "nurlinks.txt")));
            int i = Array.IndexOf(Shown(v), "nurlinks.txt");
            Assert.True(i >= 0, string.Join(", ", Shown(v)));
            Assert.Contains("Übersprungen: Ziel ist inzwischen belegt – nichts überschrieben", v.RowText(i));
            Assert.Equal("r", System.IO.File.ReadAllText(Path.Combine(ui.Left, "nurrechts.txt")));   // die übrigen liefen
            Assert.Contains("1 übersprungen", ui.W.FindControl<TextBlock>("MessageText")!.Text);
        }
    }
}
