using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using Aitri.Dialogs;
using Aitri.Viewer;
using Aitri.Views;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Vergleichsansicht an der Oberfläche (Konzept 5.5 und 6, Task 12): Umschalt+F2 (Mac Cmd+Umschalt+K) öffnet die Optionen, Enter zeigt die
    /// Ansicht über beiden Panels (die Panels bleiben darunter), die Liste füllt sich, Filter „nur Unterschiede“ (Vorgabe an, Alt+0) und je
    /// Zustand (Alt+1 … Alt+9), Ordnerzeilen auf- und zuklappen (→/←/Enter), F3 öffnet die Datei der gewählten Seite (Tab wechselt), Strg+C
    /// kopiert die gefilterte Liste, Strg+S speichert sie als CSV (nie still überschrieben), Esc bricht einen laufenden Vergleich ab (Zeilen
    /// bleiben) bzw. schließt die Ansicht. Alles per Tastatur, mit beiden Vorlagen. Texte auf Deutsch.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class CompareUiTests : IDisposable
    {
        static readonly DateTime T0 = new(2026, 3, 2, 10, 0, 0, DateTimeKind.Utc);

        public CompareUiTests() => L.Init("de");
        public void Dispose() => L.Init(L.Detect());

        sealed record Ui(MainWindow W, AppRuntime Rt, string Left, string Right);

        static string File(string dir, string rel, string content = "x", DateTime? modified = null)
        {
            string p = Path.Combine(dir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            System.IO.File.WriteAllText(p, content);
            System.IO.File.SetLastWriteTimeUtc(p, modified ?? T0);
            return p;
        }

        /// <summary>Links: a.txt (gleich), b.txt (neuer), nurlinks.txt, Steuer\ (nur links, zwei Dateien); rechts: a.txt, b.txt, nurrechts.txt.</summary>
        static Ui Open(TestEnv env, Action<string, string>? extra = null)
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
            extra?.Invoke(left, right);
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            env.Store.Save(SettingsStore.SessionFile, new SessionState
            {
                Width = 2000,
                LeftTabs = [new TabState { Path = left }],
                RightTabs = [new TabState { Path = right }],
            });
            AppRuntime rt = env.Start(new FakePlatform());
            MainWindow w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            return new Ui(w, rt, left, right);
        }

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None, string? text = null)
        {
            w.KeyPress(key, mods, physical, text);
            w.KeyRelease(key, mods, physical, text);
            Pump.Until(() => true);
        }

        static T WaitForOverlay<T>(Window w) where T : Overlay
        {
            var host = w.FindControl<OverlayHost>("Overlays")!;
            T? o = null;
            Pump.Until(() => (o = host.Current as T) != null);
            Pump.Until(() => o!.AcceptsInput);
            return o!;
        }

        static bool OverlayOpen(Window w) => w.FindControl<OverlayHost>("Overlays")!.Current != null;

        static CompareView ViewOf(Window w) => w.FindControl<CompareView>("Compare")!;

        /// <summary>Die Rückfrage (eigenes Fenster über dem Hauptfenster).</summary>
        static ConfirmDialog WaitForConfirm(Window owner)
        {
            ConfirmDialog? d = null;
            Pump.Until(() => (d = owner.OwnedWindows.OfType<ConfirmDialog>().FirstOrDefault(x => x.IsVisible)) != null);
            return d!;
        }

        static string[] Shown(CompareView v) => v.List!.Lines.Select(l => l.Row.Left ?? l.Row.Right ?? "").ToArray();

        /// <summary>Umschalt+F2, Optionen mit Enter bestätigen, warten bis der Vergleich fertig ist.</summary>
        static CompareView Compare(Ui ui, bool mac = false)
        {
            if (mac) Press(ui.W, Key.K, PhysicalKey.K, RawInputModifiers.Meta | RawInputModifiers.Shift);
            else Press(ui.W, Key.F2, PhysicalKey.F2, RawInputModifiers.Shift);
            WaitForOverlay<CompareOptionsDialog>(ui.W);
            Press(ui.W, Key.Enter, PhysicalKey.Enter);
            CompareView v = ViewOf(ui.W);
            Pump.Until(() => v.List is { IsRunning: false });
            return v;
        }

        /// <summary>Wartet, bis Strg+C seinen Text (im Hintergrund gebaut) in die Zwischenablage gelegt hat (höchstens 10 s).</summary>
        static string WaitClipboard(Window w)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string? t;
            while ((t = ClipboardText(w)) == null && sw.ElapsedMilliseconds < 10000) Pump.Until(() => true);
            return t ?? "";
        }

        static string? ClipboardText(Window w)
        {
            string? text = null;
            bool done = false;
            Dispatcher.UIThread.Post(async () =>
            {
                text = await w.Clipboard!.TryGetTextAsync();
                done = true;
            });
            Pump.Until(() => done);
            return text;
        }

        [AvaloniaFact]
        public void ShiftF2_Options_Compare_ShowsRows_Filter()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            Press(ui.W, Key.F2, PhysicalKey.F2, RawInputModifiers.Shift);
            CompareOptionsDialog d = WaitForOverlay<CompareOptionsDialog>(ui.W);
            Assert.True(d.RecursiveBox.IsChecked);
            Assert.True(d.MovedBox.IsChecked);
            Assert.False(d.ContentBox.IsChecked);
            Assert.False(d.HourBox.IsChecked);
            Assert.Equal("Thumbs.db; desktop.ini; ~$*", d.ExcludesBox.Text);
            Press(ui.W, Key.Enter, PhysicalKey.Enter);
            Assert.False(OverlayOpen(ui.W));

            CompareView v = ViewOf(ui.W);
            Pump.Until(() => v.IsVisible);   // nach dem Merken der Optionen (gespeichert im Hintergrund)
            Assert.True(v.IsVisible);
            Assert.False(ui.W.FindControl<Grid>("PanelArea")!.IsVisible);   // die Panels bleiben darunter erhalten
            Pump.Until(() => v.List is { IsRunning: false });
            Assert.Equal(CompareRunState.Done, v.List!.State);
            Assert.Equal(new[] { "b.txt", "nurlinks.txt", "nurrechts.txt", "Steuer" }, Shown(v));
            Assert.Contains("Vergleich " + ui.Left + " ↔ " + ui.Right, v.TitleText);
            Assert.Contains("1 gleich · 5 Unterschiede", v.StatusText);   // Steuer zählt mit seinen zwei Dateien, nicht als eigene Zeile
            Assert.DoesNotContain("unvollständig", v.StatusText);
            CompareLine b = v.List.Lines[0];
            Assert.Equal(CompareState.LeftNewer, b.Row.State);
            Assert.Contains("◀ links neuer", v.RowText(0));

            // Filter je Zustand: Alt+4 = „nur links“ aus und wieder an
            Assert.Equal(CompareState.LeftOnly, CompareList.FilterStates[3]);
            Press(ui.W, Key.D4, PhysicalKey.Digit4, RawInputModifiers.Alt);
            Assert.Equal(new[] { "b.txt", "nurrechts.txt" }, Shown(v));
            Assert.False(v.FilterButton(CompareState.LeftOnly).IsChecked);
            Press(ui.W, Key.D4, PhysicalKey.Digit4, RawInputModifiers.Alt);
            Assert.Equal(4, Shown(v).Length);
            Assert.True(v.FilterButton(CompareState.LeftOnly).IsChecked);
        }

        [AvaloniaFact]
        public void Compare_OnlyDifferencesDefault_ToggleShowsEqual()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            CompareView v = Compare(ui);
            Assert.True(v.OnlyDifferencesBox.IsChecked);
            Assert.DoesNotContain("a.txt", Shown(v));
            Press(ui.W, Key.D0, PhysicalKey.Digit0, RawInputModifiers.Alt);
            Assert.False(v.OnlyDifferencesBox.IsChecked);
            Assert.Equal(new[] { "a.txt", "b.txt", "nurlinks.txt", "nurrechts.txt", "Steuer" }, Shown(v));
            Press(ui.W, Key.D0, PhysicalKey.Digit0, RawInputModifiers.Alt);
            Assert.DoesNotContain("a.txt", Shown(v));
        }

        [AvaloniaFact]
        public void Compare_FolderRowExpands()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            CompareView v = Compare(ui);
            Press(ui.W, Key.End, PhysicalKey.End);
            Assert.Equal(3, v.SelectedIndex);
            Assert.True(v.List!.Lines[3].HasChildren);
            Press(ui.W, Key.Right, PhysicalKey.ArrowRight);
            Assert.Equal(new[] { "b.txt", "nurlinks.txt", "nurrechts.txt", "Steuer",
                Path.Combine("Steuer", "2023.docx"), Path.Combine("Steuer", "2024.docx") }, Shown(v));
            Press(ui.W, Key.Right, PhysicalKey.ArrowRight);   // aufgeklappt: → geht zur ersten Kindzeile
            Assert.Equal(4, v.SelectedIndex);
            Press(ui.W, Key.Left, PhysicalKey.ArrowLeft);     // ← in einer Kindzeile: zurück zur Ordnerzeile
            Assert.Equal(3, v.SelectedIndex);
            Press(ui.W, Key.Left, PhysicalKey.ArrowLeft);
            Assert.Equal(4, Shown(v).Length);
            Press(ui.W, Key.Enter, PhysicalKey.Enter);
            Assert.Equal(6, Shown(v).Length);
            Press(ui.W, Key.Enter, PhysicalKey.Enter);
            Assert.Equal(4, Shown(v).Length);
        }

        [AvaloniaFact]
        public void Compare_F3_OpensLeftOrRight_TabSwitchesSide()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            CompareView v = Compare(ui);
            Assert.Equal(Side.Left, v.ActiveSide);
            Press(ui.W, Key.F3, PhysicalKey.F3);   // b.txt links
            ViewerWindow left = WaitForViewer(ui.W, Path.Combine(ui.Left, "b.txt"));
            left.Close();
            Press(ui.W, Key.Tab, PhysicalKey.Tab);
            Assert.Equal(Side.Right, v.ActiveSide);
            Assert.Contains("active", v.SideHeader(Side.Right).Classes);
            Press(ui.W, Key.F3, PhysicalKey.F3);
            ViewerWindow right = WaitForViewer(ui.W, Path.Combine(ui.Right, "b.txt"));
            right.Close();
            // nur links: rechts gibt es nichts zu zeigen – Meldung, kein Betrachter
            Press(ui.W, Key.Down, PhysicalKey.ArrowDown);
            Press(ui.W, Key.F3, PhysicalKey.F3);
            Assert.Contains("Auf dieser Seite gibt es den Eintrag nicht.", ui.W.FindControl<TextBlock>("MessageText")!.Text);
            Assert.DoesNotContain(ui.W.OwnedWindows.OfType<ViewerWindow>(), x => x.IsVisible);
            Press(ui.W, Key.Tab, PhysicalKey.Tab);
            Assert.Equal(Side.Left, v.ActiveSide);
        }

        static ViewerWindow WaitForViewer(Window owner, string path)
        {
            ViewerWindow? found = null;
            Pump.Until(() => (found = owner.OwnedWindows.OfType<ViewerWindow>().FirstOrDefault(x => x.IsVisible)) != null);
            Assert.Equal(path, found!.CurrentPath, ignoreCase: true);
            return found;
        }

        [AvaloniaFact]
        public void Compare_Esc_ClosesPanelsBack()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            string leftTab = ui.Rt.Ws.Left.Active.Path;
            CompareView v = Compare(ui);
            Press(ui.W, Key.Escape, PhysicalKey.Escape);
            Assert.False(v.IsVisible);
            Assert.True(ui.W.FindControl<Grid>("PanelArea")!.IsVisible);
            Assert.Equal(leftTab, ui.Rt.Ws.Left.Active.Path);
            Pump.Until(() => ui.W.FindControl<FilePanel>("LeftPanel")!.ListHasFocus);
            // die Panels haben die Tasten wieder: Umschalt+F2 öffnet die Optionen erneut
            Press(ui.W, Key.F2, PhysicalKey.F2, RawInputModifiers.Shift);
            WaitForOverlay<CompareOptionsDialog>(ui.W);
        }

        [AvaloniaFact]
        public void Compare_Esc_CancelsRunning_KeepsRows()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            CompareView v = ViewOf(ui.W);
            // ein Vergleich, der nicht fertig wird: eine Seite hängt
            var gate = new System.Threading.ManualResetEventSlim(false);
            v.SideFactory = (fs, root) => root == ui.Right ? new GatedSide(new FsCompareSide(fs, root), gate) : new FsCompareSide(fs, root);
            Press(ui.W, Key.F2, PhysicalKey.F2, RawInputModifiers.Shift);
            WaitForOverlay<CompareOptionsDialog>(ui.W);
            Press(ui.W, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => v.List != null);
            Assert.True(v.List!.IsRunning);
            Assert.StartsWith("vergleicht …", v.StatusText);
            Assert.True(v.CancelVisible);
            Press(ui.W, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !v.List.IsRunning);
            Assert.Equal(CompareRunState.Cancelled, v.List.State);
            Assert.True(v.IsVisible);   // erst das zweite Esc schließt
            Assert.Contains("abgebrochen – Vergleich unvollständig", v.StatusText);
            Press(ui.W, Key.Escape, PhysicalKey.Escape);
            Assert.False(v.IsVisible);
            gate.Set();
        }

        /// <summary>Seite, deren Auflisten wartet, bis das Tor offen ist (hängendes Netzlaufwerk).</summary>
        sealed class GatedSide(ICompareSide inner, System.Threading.ManualResetEventSlim gate) : ICompareSide
        {
            public string Root => inner.Root;
            public StringComparer Names => inner.Names;
            public System.Collections.Generic.IEnumerable<FileEntry> List(string relDir, System.Threading.CancellationToken ct)
            {
                gate.Wait(ct);
                return inner.List(relDir, ct);
            }
            public FileEntry? Stat(string rel) => inner.Stat(rel);
            public Stream OpenRead(string rel) => inner.OpenRead(rel);
        }

        [AvaloniaFact]
        public void Compare_ListTabActive_UnavailableWithReason()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            Press(ui.W, Key.B, PhysicalKey.B, RawInputModifiers.Control);   // flache Ansicht = Listen-Tab
            Pump.Until(() => ui.Rt.Ws.Left.Active.IsList);
            Press(ui.W, Key.F2, PhysicalKey.F2, RawInputModifiers.Shift);
            Assert.False(OverlayOpen(ui.W));
            Assert.False(ViewOf(ui.W).IsVisible);
            Assert.Contains("Vergleichen geht nur mit zwei Ordnern.", ui.W.FindControl<TextBlock>("MessageText")!.Text);
        }

        [AvaloniaFact]
        public void Compare_OptionsRemembered()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            Press(ui.W, Key.F2, PhysicalKey.F2, RawInputModifiers.Shift);
            CompareOptionsDialog d = WaitForOverlay<CompareOptionsDialog>(ui.W);
            // per Zugriffstaste: Inhalt vergleichen an, Unterordner aus; Ausschlüsse ändern
            Press(ui.W, Key.I, PhysicalKey.I, RawInputModifiers.Alt, "i");
            Press(ui.W, Key.U, PhysicalKey.U, RawInputModifiers.Alt, "u");
            Assert.True(d.ContentBox.IsChecked);
            Assert.False(d.RecursiveBox.IsChecked);
            d.ExcludesBox.Text = "*.tmp;  ; Thumbs.db";
            Press(ui.W, Key.Enter, PhysicalKey.Enter);
            CompareView v = ViewOf(ui.W);
            Pump.Until(() => v.List is { IsRunning: false });
            Assert.True(v.List!.Options.Content);
            Assert.False(v.List.Options.Recursive);
            Assert.Equal(new[] { "*.tmp", "Thumbs.db" }, v.List.Options.Excludes);
            Assert.False(v.List.Lines.Single(l => l.Row.Left == "Steuer").HasChildren);   // ohne Unterordner: nicht hineingeschaut
            CompareSettings saved = ui.Rt.Services.Settings.Compare;
            Assert.True(saved.Content);
            Assert.False(saved.Recursive);
            Assert.Equal(new[] { "*.tmp", "Thumbs.db" }, saved.Excludes);
            Pump.Until(() => env.Peek<AppSettings>(SettingsStore.SettingsFile).Compare is { Content: true, Recursive: false });
            Press(ui.W, Key.Escape, PhysicalKey.Escape);

            // beim nächsten Mal steht die Wahl im Overlay
            Press(ui.W, Key.F2, PhysicalKey.F2, RawInputModifiers.Shift);
            CompareOptionsDialog again = WaitForOverlay<CompareOptionsDialog>(ui.W);
            Assert.True(again.ContentBox.IsChecked);
            Assert.False(again.RecursiveBox.IsChecked);
            Assert.Equal("*.tmp; Thumbs.db", again.ExcludesBox.Text);
            Assert.Contains("2 s", again.ToleranceText);
            Press(ui.W, Key.Escape, PhysicalKey.Escape);
            Assert.False(OverlayOpen(ui.W));
            Assert.False(ViewOf(ui.W).IsVisible);
        }

        [AvaloniaFact]
        public void Compare_KeyboardOnly()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            CompareView v = Compare(ui);
            // Navigation
            Assert.Equal(0, v.SelectedIndex);
            Press(ui.W, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(1, v.SelectedIndex);
            Press(ui.W, Key.PageDown, PhysicalKey.PageDown);
            Assert.Equal(3, v.SelectedIndex);
            Press(ui.W, Key.Home, PhysicalKey.Home);
            Assert.Equal(0, v.SelectedIndex);
            Press(ui.W, Key.Up, PhysicalKey.ArrowUp);
            Assert.Equal(0, v.SelectedIndex);
            Press(ui.W, Key.PageUp, PhysicalKey.PageUp);
            Assert.Equal(0, v.SelectedIndex);
            // Tasten der Panels ruhen, solange die Ansicht offen ist: F5 kopiert nichts, Lostippen wirkt nicht
            Press(ui.W, Key.F5, PhysicalKey.F5);
            Assert.False(OverlayOpen(ui.W));
            ui.W.KeyTextInput("n");
            Pump.Until(() => true);
            Assert.Equal(0, v.SelectedIndex);

            // Strg+C: die gefilterte Liste als Text
            Press(ui.W, Key.C, PhysicalKey.C, RawInputModifiers.Control);
            string text = WaitClipboard(ui.W);   // der Text entsteht im Hintergrund (M2)
            string[] lines = text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert.StartsWith("Links\tZustand\tRechts", lines[0]);
            Assert.Equal(7, lines.Length);   // Kopf + 4 Zeilen + 2 Kindzeilen von Steuer
            Assert.DoesNotContain(lines, l => l.StartsWith("a.txt\t", StringComparison.Ordinal));
            Assert.DoesNotContain(ui.Left, text);

            // Strg+S: Name vorgeschlagen im linken Ordner, gespeichert mit BOM
            Press(ui.W, Key.S, PhysicalKey.S, RawInputModifiers.Control);
            NameDialog nd = WaitForOverlay<NameDialog>(ui.W);
            Assert.Matches(@"Vergleich-\d{8}-\d{4}\.csv$", nd.NameBox.Text);
            Assert.StartsWith(Path.Combine(ui.Left, "Vergleich-"), nd.NameBox.Text);
            string target = Path.Combine(env.Data, "Bericht.csv");
            nd.NameBox.Text = target;
            Press(ui.W, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => System.IO.File.Exists(target) && v.SaveCompleted);
            byte[] bytes = System.IO.File.ReadAllBytes(target);
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
            Assert.StartsWith("Links;Zustand;Rechts;", Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));

            // gibt es die Datei schon: Rückfrage, Vorgabe Nein – nichts überschrieben
            System.IO.File.WriteAllText(target, "alt");
            Press(ui.W, Key.S, PhysicalKey.S, RawInputModifiers.Control);
            nd = WaitForOverlay<NameDialog>(ui.W);
            nd.NameBox.Text = target;
            Press(ui.W, Key.Enter, PhysicalKey.Enter);
            ConfirmDialog confirm = WaitForConfirm(ui.W);
            Assert.Contains("gibt es schon", confirm.Message);
            confirm.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);   // Enter = Vorgabe = Nein (das Fenster schließt beim Drücken)
            Pump.Until(() => !OverlayOpen(ui.W) && v.SaveCompleted);
            Assert.Equal("alt", System.IO.File.ReadAllText(target));
            // mit Ja ersetzt
            Press(ui.W, Key.S, PhysicalKey.S, RawInputModifiers.Control);
            nd = WaitForOverlay<NameDialog>(ui.W);
            nd.NameBox.Text = target;
            Press(ui.W, Key.Enter, PhysicalKey.Enter);
            confirm = WaitForConfirm(ui.W);
            confirm.KeyPress(Key.E, RawInputModifiers.Alt, PhysicalKey.E, "e");   // „_Ersetzen“
            Pump.Until(() => !OverlayOpen(ui.W) && v.SaveCompleted && System.IO.File.ReadAllText(target) != "alt");
            Assert.StartsWith("Links;", System.IO.File.ReadAllText(target).TrimStart('\uFEFF'));
            // nach den Dialogen hat die Ansicht die Tasten wieder
            Press(ui.W, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(1, v.SelectedIndex);
            Press(ui.W, Key.Escape, PhysicalKey.Escape);
            Assert.False(v.IsVisible);
        }

        [AvaloniaFact]
        public void Compare_MacTemplate_Keys()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            ui.W.SetKeys(KeyMap.FromTemplate(KeyMapTemplates.Mac));
            CompareView v = Compare(ui, mac: true);
            Assert.Equal(4, Shown(v).Length);
            // Cmd+Y (Betrachter, wie view.file in der Mac-Vorlage); F3 ist dort nicht belegt
            Press(ui.W, Key.F3, PhysicalKey.F3);
            Assert.DoesNotContain(ui.W.OwnedWindows.OfType<ViewerWindow>(), x => x.IsVisible);
            Press(ui.W, Key.Y, PhysicalKey.Y, RawInputModifiers.Meta);
            WaitForViewer(ui.W, Path.Combine(ui.Left, "b.txt")).Close();
            // Cmd+C kopiert, Cmd+S speichert
            Press(ui.W, Key.C, PhysicalKey.C, RawInputModifiers.Meta);
            Assert.StartsWith("Links\tZustand", WaitClipboard(ui.W));
            Press(ui.W, Key.S, PhysicalKey.S, RawInputModifiers.Meta);
            WaitForOverlay<NameDialog>(ui.W);
            Press(ui.W, Key.Escape, PhysicalKey.Escape);
            Assert.False(OverlayOpen(ui.W));
            Assert.True(v.IsVisible);
            Assert.Contains(KeyChord.Parse("Meta+Y").Display(KeyDisplay.Mac), v.HintText);   // der Hinweis nennt die Tasten der geltenden Vorlage
            Press(ui.W, Key.Escape, PhysicalKey.Escape);
            Assert.False(v.IsVisible);
        }
    }
}
