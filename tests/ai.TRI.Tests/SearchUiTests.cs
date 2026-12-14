using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Controls;
using Aitri.Dialogs;
using Aitri.Viewer;
using Aitri.Views;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Suche an der Oberfläche (Konzept 5.3 und 6, Task 9): Alt+F7 öffnet den Suchdialog (ganz per Tastatur), Enter zeigt das Ergebnis als neuen
    /// Listen-Tab mit Kopfzeile („{Begriff} · {Ort} · {mit|ohne Index} · {Dauer} · {n} Treffer“, im Lauf „sucht …“ mit „Abbrechen“) und
    /// Lückenzeile („{0} Dateien nicht durchsucht“ → Lückenliste je Grund); Esc bricht ab, Gefundenes bleibt; F3 öffnet den Betrachter mit dem
    /// Dokumenttext („— Seite 2 —“) und dem Suchbegriff. Ohne Index für den Ordner bietet der Dialog „Index anlegen“ an (nur im Fenster, das den
    /// Index pflegt) und sucht trotzdem gleich ohne Index. Dokumenttext kommt aus einem Leser im Speicher (kein Leseprozess). Texte auf Deutsch.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class SearchUiTests : IDisposable
    {
        public SearchUiTests() => L.Init("de");
        public void Dispose() => L.Init(L.Detect());

        /// <summary>Leser im Speicher: Text je Pfad; einzelne Pfade warten auf ein Tor.</summary>
        sealed class MemReader : IIndexTextReader
        {
            public ConcurrentDictionary<string, IndexText> Texts { get; } = new(StringComparer.OrdinalIgnoreCase);
            public ConcurrentDictionary<string, TaskCompletionSource> Gates { get; } = new(StringComparer.OrdinalIgnoreCase);

            public async Task<IndexText> ReadAsync(string path, CancellationToken ct)
            {
                if (Gates.TryGetValue(path, out TaskCompletionSource? g)) await g.Task.WaitAsync(ct);
                return Texts.TryGetValue(path, out IndexText? t) ? t : new IndexText([], false, false, TextState.Unreadable, "nicht lesbar");
            }

            public void Pages(string path, params string[] pages) => Texts[path] = new IndexText(pages, true, false, TextState.Indexed, null);
        }

        /// <summary>Suchindex dieses Fensters ohne Datenbank: Schreiber oder Leser, merkt sich die angelegten Suchorte.</summary>
        sealed class FakeIndexControl : IIndexControl
        {
            public IndexPlace? Place { get; set; }
            public ISearchIndex? Index => null;
            public bool Ready { get; set; } = true;
            public bool IsWriter { get; set; } = true;
            public string? Failure { get; set; }
            public IndexProgress Progress => IndexProgress.Idle;
            public event Action? Changed { add { } remove { } }
            public ConcurrentQueue<(string Path, bool InSettings)> Added { get; } = new();
            public Func<string, bool> InSettings { get; set; } = _ => false;
            public Task UpdateNowAsync() => Task.CompletedTask;
            public void Pause() { }
            public void Resume() { }
            public Task AddLocationAsync(SearchLocation l)
            {
                Added.Enqueue((l.Path, InSettings(l.Path)));
                return Task.CompletedTask;
            }
            public Task RemoveLocationAsync(string path) => Task.CompletedTask;
            public Task DeleteIndexAsync(string? location) => Task.CompletedTask;
        }

        sealed record Ui(MainWindow W, AppRuntime Rt, MemReader Reader, FakeIndexControl Index, FakePlatform Platform);

        static Ui Open(TestEnv env, string left, string? right = null, FakePlatform? platform = null)
        {
            platform ??= new FakePlatform();
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            env.Store.Save(SettingsStore.SessionFile, new SessionState
            {
                Width = 2000,
                LeftTabs = [new TabState { Path = left }],
                RightTabs = [new TabState { Path = right ?? left }],
            });
            AppRuntime rt = env.Start(platform);
            // Dokumenttext aus dem Speicher statt aus dem Leseprozess; der Index dieses Fensters ohne Datenbank
            var reader = new MemReader();
            var control = new FakeIndexControl();
            control.InSettings = p => SearchForm.HasIndex(rt.Services.Settings.Search, p, StringComparer.OrdinalIgnoreCase);
            rt.Services.Readers = new ReaderPool(_ => reader);
            rt.Services.IndexControl = control;
            rt.Services.Search = new SearchEngine(rt.Platform.Fs, () => rt.Services.Index, rt.Services.Readers, null,
                () => rt.Services.Settings.Search ?? new SearchSettings());
            MainWindow w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            return new Ui(w, rt, reader, control, platform);
        }

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None, string? text = null)
        {
            w.KeyPress(key, mods, physical, text);
            w.KeyRelease(key, mods, physical, text);
            Pump.Until(() => true);
        }

        static void Type(Window w, string text)
        {
            w.KeyTextInput(text);
            Pump.Until(() => true);
        }

        static void AltF7(Window w) => Press(w, Key.F7, PhysicalKey.F7, RawInputModifiers.Alt);

        static T WaitForOverlay<T>(Window w) where T : Overlay
        {
            var host = w.FindControl<OverlayHost>("Overlays")!;
            T? o = null;
            Pump.Until(() => (o = host.Current as T) != null);
            Pump.Until(() => o!.AcceptsInput);
            return o!;
        }

        static bool OverlayOpen(Window w) => w.FindControl<OverlayHost>("Overlays")!.Current != null;

        static FilePanel PanelOf(Window w, string name = "LeftPanel") => w.FindControl<FilePanel>(name)!;
        static SearchBars HeadOf(Window w) => PanelOf(w).FindControl<SearchBars>("SearchHead")!;
        static SearchBars GapsOf(Window w) => PanelOf(w).FindControl<SearchBars>("SearchFoot")!;
        static string PartialOf(Window w) => PanelOf(w).FindControl<PanelStatus>("Status")!.FindControl<TextBlock>("PartialText")!.Text ?? "";
        static FileListControl ListOf(Window w) => PanelOf(w).FindControl<FileListControl>("List")!;

        static string File(string dir, string name, string content = "x")
        {
            Directory.CreateDirectory(dir);
            string p = Path.Combine(dir, name);
            System.IO.File.WriteAllText(p, content);
            return p;
        }

        static ViewerWindow WaitForViewer(Window owner)
        {
            ViewerWindow? v = null;
            Pump.Until(() => (v = owner.OwnedWindows.OfType<ViewerWindow>().FirstOrDefault(x => x.IsVisible)) != null);
            return v!;
        }

        /// <summary>Die Suche des aktiven linken Tabs, sobald sie fertig ist.</summary>
        static (PanelTab Tab, SearchSource Source) WaitForResult(Ui ui, int hits)
        {
            PanelTab? tab = null;
            Pump.Until(() => (tab = ui.Rt.Ws.Left.Active) is { List: SearchSource s } && tab.State == LoadState.Idle && !s.Running
                && tab.View.Visible.Count == hits);
            return (tab!, (SearchSource)tab!.List!);
        }

        // ---- Ablauf aus Konzept 6 ----

        [AvaloniaFact]
        public void AltF7_Search_Hits_F3_OpensViewerWithTerm()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            string pdf = File(Path.Combine(a, "2026"), "Rechnung.pdf");
            string other = File(a, "Vertrag.pdf");
            var ui = Open(env, a);
            ui.Reader.Pages(pdf, "Deckblatt", "Summe der Rechnung R-1043", "noch eine Rechnung");
            ui.Reader.Pages(other, "ein Vertrag");
            MainWindow w = ui.W;
            Pump.Until(() => ListOf(w).IsFocused);

            AltF7(w);
            var dlg = WaitForOverlay<SearchDialog>(w);
            Assert.True(dlg.TextBox.IsFocused);
            Type(w, "Rechnung");
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => !OverlayOpen(w));

            var (tab, source) = WaitForResult(ui, 1);
            Assert.Equal(2, ui.Rt.Ws.Left.Tabs.Count);                     // neuer Tab, der Ordner-Tab bleibt
            Assert.Equal("Rechnung", source.Query.Text);
            Assert.Equal(pdf, tab.PathOf(tab.View.Visible[0]));
            Pump.Until(() => ListOf(w).IsFocused);

            Press(w, Key.F3, PhysicalKey.F3);
            ViewerWindow v = WaitForViewer(w);
            Pump.Until(() => v.View.Mode == ViewerKind.Document && v.View.IndexComplete && v.View.TextView.VisibleLines().Count > 0);
            IReadOnlyList<string> lines = v.View.TextView.VisibleLines();
            Assert.Equal("Deckblatt", lines[0]);
            Assert.Contains("— Seite 2 —", lines);
            Assert.Contains("— Seite 3 —", lines);
            // Suchzeile mit dem Begriff, das erste Vorkommen markiert
            Pump.Until(() => v.SearchBar.IsVisible && v.SearchBox.Text == "Rechnung");
            int first = lines.ToList().FindIndex(l => l.Contains("Rechnung", StringComparison.Ordinal));
            Pump.Until(() => v.View.TextView.HighlightLine == first);
            // F7 in der gefüllten Suchzeile springt weiter (M5); Enter danach auch (hier: kein weiteres Vorkommen)
            Pump.Until(() => v.SearchBox.IsFocused);
            Press(v, Key.F7, PhysicalKey.F7);
            int second = lines.ToList().FindLastIndex(l => l.Contains("Rechnung", StringComparison.Ordinal));
            Pump.Until(() => v.View.TextView.HighlightLine == second);
            Press(v, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => v.InfoText.Text == "„Rechnung“ nicht gefunden");
            Assert.Equal(second, v.View.TextView.HighlightLine);
            // Esc schließt die Suchzeile; F7 öffnet sie gefüllt und springt in einem Druck weiter (F28): vom ersten zum zweiten Vorkommen
            v.View.TextView.Highlight(first, "Rechnung");
            Press(v, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !v.SearchBar.IsVisible);
            Press(v, Key.F7, PhysicalKey.F7);
            Pump.Until(() => v.SearchBar.IsVisible && v.SearchBox.Text == "Rechnung" && v.View.TextView.HighlightLine == second);
            // 1 zeigt die Datei selbst, 4 wieder den Dokumenttext (M6)
            Press(v, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !v.SearchBar.IsVisible);
            Press(v, Key.D1, PhysicalKey.Digit1);
            Pump.Until(() => v.View.Mode == ViewerKind.Text);
            Press(v, Key.D4, PhysicalKey.Digit4);
            Pump.Until(() => v.View.Mode == ViewerKind.Document && v.View.TextView.VisibleLines().Contains("— Seite 2 —"));
            v.Close();
            Assert.Empty(ui.Platform.FsUiThreadCalls);   // nichts davon las auf dem UI-Thread
            w.Close();
        }

        [AvaloniaFact]
        public void Search_HeaderShowsTermPlaceKindDurationCount()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            string pdf = File(a, "Rechnung.pdf"), slow = File(a, "Langsam.pdf");
            var ui = Open(env, a);
            ui.Reader.Pages(pdf, "die Rechnung");
            ui.Reader.Pages(slow, "noch eine Rechnung");
            var gate = new TaskCompletionSource();
            ui.Reader.Gates[slow] = gate;
            MainWindow w = ui.W;
            try
            {
                Pump.Until(() => ListOf(w).IsFocused);
                AltF7(w);
                WaitForOverlay<SearchDialog>(w);
                Type(w, "Rechnung");
                Press(w, Key.Enter, PhysicalKey.Enter);
                // im Lauf: „sucht …“ und „Abbrechen“
                Pump.Until(() => ui.Rt.Ws.Left.Active.View.Visible.Count == 1 && HeadOf(w).HeadText.Contains("sucht …"));
                Assert.Equal($"Rechnung · {a} · ohne Index · sucht … · 1 Treffer", HeadOf(w).HeadText);
                Assert.True(HeadOf(w).CancelButton.IsEffectivelyVisible);
                Assert.True(HeadOf(w).IsEffectivelyVisible);
                gate.SetResult();
                WaitForResult(ui, 2);
                Pump.Until(() => !HeadOf(w).HeadText.Contains("sucht"));
                Assert.Matches(new Regex("^Rechnung · " + Regex.Escape(a) + @" · ohne Index · [0-9]+,[0-9] s · 2 Treffer$"), HeadOf(w).HeadText);
                Assert.False(HeadOf(w).CancelButton.IsEffectivelyVisible);
                Assert.False(GapsOf(w).IsVisible);                            // keine Lücken: keine Lückenzeile
                // ohne Index und der Ordner kann einen bekommen: „Index für diesen Ordner anlegen“ – ein Klick legt den Suchort an
                Assert.True(HeadOf(w).IndexOffered);
                Button index = HeadOf(w).FindControl<Button>("IndexButton")!;
                index.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(HeadOf(w).IndexOffered);
                Pump.Until(() => ui.Index.Added.Any(x => x.Path == a));
                Assert.Contains(ui.Rt.Services.Settings.Search!.Locations, l => l.Path == a);
                // im Ordner-Tab keine Kopfzeile
                ui.Rt.Ws.Left.ActiveIndex = 0;
                w.SyncPanels();
                Assert.False(HeadOf(w).IsVisible);
            }
            finally { gate.TrySetResult(); }
            w.Close();
        }

        [AvaloniaFact]
        public void Search_EscCancels_HitsStay()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            string pdf = File(a, "Rechnung.pdf"), slow = File(a, "Langsam.pdf");
            var ui = Open(env, a);
            ui.Reader.Pages(pdf, "die Rechnung");
            ui.Reader.Pages(slow, "noch eine Rechnung");
            var gate = new TaskCompletionSource();
            ui.Reader.Gates[slow] = gate;
            MainWindow w = ui.W;
            try
            {
                Pump.Until(() => ListOf(w).IsFocused);
                AltF7(w);
                WaitForOverlay<SearchDialog>(w);
                Type(w, "Rechnung");
                Press(w, Key.Enter, PhysicalKey.Enter);
                PanelTab? tab = null;
                Pump.Until(() => (tab = ui.Rt.Ws.Left.Active).IsList && tab.View.Visible.Count == 1 && tab.State == LoadState.Loading);
                Pump.Until(() => ListOf(w).IsFocused);

                Press(w, Key.Escape, PhysicalKey.Escape);
                Pump.Until(() => tab!.State == LoadState.Idle);
                Assert.True(tab!.Cancelled);
                Assert.Equal(new[] { "Rechnung.pdf" }, tab.View.Visible.Select(i => i.Entry.Name));   // Gefundenes bleibt
                Pump.Until(() => HeadOf(w).HeadText.EndsWith(" · 1 Treffer · unvollständig", StringComparison.Ordinal));
                Assert.False(HeadOf(w).CancelButton.IsEffectivelyVisible);
                // die Statuszeile sagt, wodurch abgebrochen wurde (es gibt kein Zeit- oder Trefferlimit) und wie es weitergeht
                Assert.StartsWith("Von Ihnen abgebrochen (Esc oder „Abbrechen“) – Liste unvollständig", PartialOf(w));
            }
            finally { gate.TrySetResult(); }
            w.Close();
        }

        /// <summary>
        /// I1: Strg+R und dann Esc – die alte, vollständige Liste bleibt stehen, und Kopf- wie Lückenzeile zeigen weiter deren Zahlen (nie die
        /// halben des abgebrochenen Laufs neben der alten Liste).
        /// </summary>
        [AvaloniaFact]
        public void Search_RerunCancelled_HeaderSaysIncomplete_GapsOfShownList()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            string pdf = File(a, "Rechnung.pdf"), scan = File(a, "Scan.pdf");
            var ui = Open(env, a);
            ui.Reader.Pages(pdf, "die Rechnung");
            ui.Reader.Texts[scan] = new IndexText([], true, false, TextState.NoTextLayer, "Scan");
            MainWindow w = ui.W;
            var gate = new TaskCompletionSource();
            try
            {
                Pump.Until(() => ListOf(w).IsFocused);
                AltF7(w);
                WaitForOverlay<SearchDialog>(w);
                Type(w, "Rechnung");
                Press(w, Key.Enter, PhysicalKey.Enter);
                var (tab, source) = WaitForResult(ui, 1);
                Pump.Until(() => GapsOf(w).GapText == "1 Datei nicht durchsucht" && !HeadOf(w).HeadText.Contains("sucht"));
                string header = HeadOf(w).HeadText;
                Assert.EndsWith(" · 1 Treffer", header);

                // erneut suchen; der Lauf hängt am Treffer – Esc bricht ihn ab
                ui.Reader.Gates[pdf] = gate;
                Pump.Until(() => ListOf(w).IsFocused);
                Press(w, Key.R, PhysicalKey.R, RawInputModifiers.Control);
                Pump.Until(() => tab.State == LoadState.Loading && source.Running);
                Pump.Until(() => HeadOf(w).HeadText.Contains("sucht …"));
                Assert.EndsWith(" · 1 Treffer", HeadOf(w).HeadText);           // die gezeigte Liste
                Press(w, Key.Escape, PhysicalKey.Escape);
                Pump.Until(() => tab.State == LoadState.Idle && !source.Running);
                w.SyncPanels();
                Assert.Equal(new[] { "Rechnung.pdf" }, tab.View.Visible.Select(i => i.Entry.Name));
                Assert.Equal(header, HeadOf(w).HeadText);                        // Zahlen der gezeigten, vollständigen Liste
                Assert.Equal("1 Datei nicht durchsucht", GapsOf(w).GapText);
                Assert.True(GapsOf(w).IsVisible);
            }
            finally { gate.TrySetResult(); }
            w.Close();
        }

        /// <summary>
        /// Liegt der Ordner in einem ausgeschlossenen Unterordner eines Suchorts, legt „Index anlegen“ keinen zweiten, verschachtelten Suchort an:
        /// der Knopf ist aus, der Grund sagt, dass die Ausnahme bleibt.
        /// </summary>
        [AvaloniaFact]
        public void Search_ExcludedFolder_CreateIndexRefusedWithReason()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            string privat = Path.Combine(a, "Privat");
            File(privat, "Brief.pdf");
            var ui = Open(env, privat);
            ui.Rt.Services.Settings.Search = new SearchSettings { Locations = [new SearchLocation { Path = a, Excluded = [privat] }] };
            MainWindow w = ui.W;
            Pump.Until(() => ListOf(w).IsFocused);
            AltF7(w);
            var dlg = WaitForOverlay<SearchDialog>(w);
            Assert.True(dlg.NoIndexNotice.IsEffectivelyVisible);
            Assert.False(dlg.CreateIndexButton.IsEffectivelyEnabled);
            Assert.Equal($"Dieser Ordner ist im Suchort „{a}“ ausgeschlossen – die Ausnahme bleibt bestehen, hier entsteht kein eigener Index.",
                dlg.CreateIndexReason.Text);
            Press(w, Key.I, PhysicalKey.I, RawInputModifiers.Alt, "i");
            Assert.False(dlg.IsClosed);
            dlg.Cancel();
            Pump.Until(() => !OverlayOpen(w));
            Assert.Empty(ui.Index.Added);
            Assert.Single(ui.Rt.Services.Settings.Search!.Locations);
            w.Close();
        }

        [AvaloniaFact]
        public void Search_GapLine_OpensGapList_ByReason()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            string pdf = File(a, "Rechnung.pdf"), scan = File(a, "Scan.pdf"), secret = File(a, "Geheim.pdf"), old = File(a, "Alt.doc");
            var ui = Open(env, a);
            ui.Reader.Pages(pdf, "die Rechnung");
            ui.Reader.Texts[scan] = new IndexText([], true, false, TextState.NoTextLayer, "Scan");
            ui.Reader.Texts[secret] = new IndexText([], true, false, TextState.Protected, "Kennwort");
            MainWindow w = ui.W;
            Pump.Until(() => ListOf(w).IsFocused);
            AltF7(w);
            WaitForOverlay<SearchDialog>(w);
            Type(w, "Rechnung");
            Press(w, Key.Enter, PhysicalKey.Enter);
            var (tab, source) = WaitForResult(ui, 1);
            Pump.Until(() => GapsOf(w).IsEffectivelyVisible && GapsOf(w).GapText == "3 Dateien nicht durchsucht");
            Assert.Equal(3, source.Gaps.Count);

            // Klick auf die Lückenzeile: die Liste je Grund, mit Zahl, aufklappbar mit den Pfaden
            GapsOf(w).GapButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var gaps = WaitForOverlay<GapListDialog>(w);
            Assert.Equal(new[] { "Scan ohne Textebene (1)", "verschlüsselt/geschützt (1)", "Format nicht unterstützt (1)" }, gaps.Headings);
            Expander first = gaps.Sections[0];
            Assert.False(first.IsExpanded);
            first.IsExpanded = true;
            Pump.Until(() => true);
            Assert.Equal(new[] { scan }, gaps.PathsOf(0));
            Assert.Equal(new[] { old }, gaps.PathsOf(2));
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !OverlayOpen(w));

            // dasselbe per Befehl (Palette): search.gaps
            w.Execute("search.gaps");
            WaitForOverlay<GapListDialog>(w).Cancel();
            Pump.Until(() => !OverlayOpen(w));
            w.Close();
        }

        /// <summary>
        /// „Text erkennen“ in der Lückenliste: sichtbar bei Scans ohne Textebene, bedienbar für Scans im Suchort (Werkzeuge da, Fenster pflegt den
        /// Index); der Klick schließt die Liste und reiht den Auftrag ein (<c>search.recognize</c>).
        /// </summary>
        [AvaloniaFact]
        public void Search_GapList_RecognizeButton_QueuesJobForScansInSearchLocation()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            string pdf = File(a, "Rechnung.pdf"), scan = File(a, "Scan.pdf");
            var ui = Open(env, a);
            var tools = new Aitri.Core.Tests.FakePdfTools();
            ui.Rt.Services.Pdf = tools;
            ui.Rt.Services.PdfStatus = new PdfToolsStatus(tools);
            ui.Rt.Services.PdfStatus.RefreshAsync().Wait(TestContext.Current.CancellationToken);
            ui.Rt.Services.Settings.Search = new SearchSettings { Locations = [new SearchLocation { Path = a }] };
            ui.Index.Place = new IndexPlace(env.Folder("Index"), false);
            ui.Reader.Pages(pdf, "die Rechnung");
            ui.Reader.Texts[scan] = new IndexText([], true, false, TextState.NoTextLayer, "Scan");
            MainWindow w = ui.W;
            Pump.Until(() => ListOf(w).IsFocused);
            AltF7(w);
            WaitForOverlay<SearchDialog>(w);
            Type(w, "Rechnung");
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitForResult(ui, 1);
            Pump.Until(() => GapsOf(w).IsEffectivelyVisible && GapsOf(w).GapText == "1 Datei nicht durchsucht");

            GapsOf(w).GapButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var gaps = WaitForOverlay<GapListDialog>(w);
            Assert.True(gaps.RecognizeControl.IsEffectivelyVisible);
            Assert.True(gaps.RecognizeControl.IsEffectivelyEnabled);
            Assert.Null(gaps.RecognizeNoteText);
            gaps.RecognizeControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => !OverlayOpen(w));

            Pump.Until(() => ui.Rt.Services.Queue!.Jobs.OfType<OcrIndexJob>().Any());
            OcrIndexJob job = ui.Rt.Services.Queue!.Jobs.OfType<OcrIndexJob>().Single();
            Assert.Equal(new[] { scan }, job.Files);
            w.Close();
        }

        /// <summary>
        /// I1: Scans, bei denen die Erkennung keinen Text fand, stehen eigens in der Lückenliste („Scan, Text erkannt – keiner gefunden“); dort
        /// bietet „Erneut erkennen“ einen neuen Versuch an (Auftrag mit <see cref="OcrIndexJob.RetryBlank"/>).
        /// </summary>
        [AvaloniaFact]
        public void Search_GapList_RecognizeAgainButton_QueuesRetryJob()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            string pdf = File(a, "Rechnung.pdf"), scan = File(a, "Leer.pdf");
            var ui = Open(env, a);
            var tools = new Aitri.Core.Tests.FakePdfTools();
            ui.Rt.Services.Pdf = tools;
            ui.Rt.Services.PdfStatus = new PdfToolsStatus(tools);
            ui.Rt.Services.PdfStatus.RefreshAsync().Wait(TestContext.Current.CancellationToken);
            ui.Rt.Services.Settings.Search = new SearchSettings { Locations = [new SearchLocation { Path = a }] };
            ui.Index.Place = new IndexPlace(env.Folder("Index"), false);
            ui.Reader.Pages(pdf, "die Rechnung");
            MainWindow w = ui.W;
            Pump.Until(() => ListOf(w).IsFocused);
            AltF7(w);
            WaitForOverlay<SearchDialog>(w);
            Type(w, "Rechnung");
            Press(w, Key.Enter, PhysicalKey.Enter);
            var (_, source) = WaitForResult(ui, 1);
            source.Gaps.Add(GapReason.NoTextFound, scan);
            Pump.Until(() => GapsOf(w).IsEffectivelyVisible && GapsOf(w).GapText == "1 Datei nicht durchsucht");

            GapsOf(w).GapButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var gaps = WaitForOverlay<GapListDialog>(w);
            Assert.Contains("Scan, Text erkannt – keiner gefunden (1)", gaps.Headings);
            Assert.False(gaps.RecognizeControl.IsEffectivelyVisible);
            Assert.True(gaps.RecognizeAgainControl.IsEffectivelyVisible);
            Assert.True(gaps.RecognizeAgainControl.IsEffectivelyEnabled);
            gaps.RecognizeAgainControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => !OverlayOpen(w));

            Pump.Until(() => ui.Rt.Services.Queue!.Jobs.OfType<OcrIndexJob>().Any());
            OcrIndexJob job = ui.Rt.Services.Queue!.Jobs.OfType<OcrIndexJob>().Single();
            Assert.Equal(new[] { scan }, job.Files);
            Assert.True(job.RetryBlank);
            w.Close();
        }
        /// <summary>Fehlen die Werkzeuge der Texterkennung (aus dem Zwischenspeicher), ist der Knopf ausgegraut und der Grund steht darüber.</summary>
        [AvaloniaFact]
        public void Search_GapList_RecognizeButton_ToolsMissing_DisabledWithReason()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            string pdf = File(a, "Rechnung.pdf"), scan = File(a, "Scan.pdf");
            var ui = Open(env, a);
            var tools = new Aitri.Core.Tests.FakePdfTools { UnavailableMessage = "Das Programm zur Texterkennung (Tesseract) fehlt." };
            ui.Rt.Services.Pdf = tools;
            ui.Rt.Services.PdfStatus = new PdfToolsStatus(tools);
            ui.Rt.Services.PdfStatus.RefreshAsync().Wait(TestContext.Current.CancellationToken);
            ui.Rt.Services.Settings.Search = new SearchSettings { Locations = [new SearchLocation { Path = a }] };
            ui.Index.Place = new IndexPlace(env.Folder("Index"), false);
            ui.Reader.Pages(pdf, "die Rechnung");
            ui.Reader.Texts[scan] = new IndexText([], true, false, TextState.NoTextLayer, "Scan");
            MainWindow w = ui.W;
            Pump.Until(() => ListOf(w).IsFocused);
            AltF7(w);
            WaitForOverlay<SearchDialog>(w);
            Type(w, "Rechnung");
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitForResult(ui, 1);
            Pump.Until(() => GapsOf(w).IsEffectivelyVisible);
            GapsOf(w).GapButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var gaps = WaitForOverlay<GapListDialog>(w);

            Assert.True(gaps.RecognizeControl.IsEffectivelyVisible);
            Assert.False(gaps.RecognizeControl.IsEffectivelyEnabled);
            Assert.Equal("Das Programm zur Texterkennung (Tesseract) fehlt.", gaps.RecognizeNoteText);
            gaps.Cancel();
            Pump.Until(() => !OverlayOpen(w));
            Assert.Empty(ui.Rt.Services.Queue!.Jobs);
            w.Close();
        }

        /// <summary>Ohne Scans im Ergebnis zeigt die Lückenliste keinen Knopf „Text erkennen“.</summary>
        [AvaloniaFact]
        public void Search_GapList_NoScans_NoRecognizeButton()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            string pdf = File(a, "Rechnung.pdf"), secret = File(a, "Geheim.pdf");
            var ui = Open(env, a);
            ui.Reader.Pages(pdf, "die Rechnung");
            ui.Reader.Texts[secret] = new IndexText([], true, false, TextState.Protected, "Kennwort");
            MainWindow w = ui.W;
            Pump.Until(() => ListOf(w).IsFocused);
            AltF7(w);
            WaitForOverlay<SearchDialog>(w);
            Type(w, "Rechnung");
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitForResult(ui, 1);
            Pump.Until(() => GapsOf(w).IsEffectivelyVisible);
            GapsOf(w).GapButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var gaps = WaitForOverlay<GapListDialog>(w);

            Assert.False(gaps.RecognizeControl.IsEffectivelyVisible);
            gaps.Cancel();
            Pump.Until(() => !OverlayOpen(w));
            w.Close();
        }

        [AvaloniaFact]
        public void Search_NoIndexFolder_OffersCreateIndex_SearchesAnyway()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            string pdf = File(a, "Rechnung.pdf");
            File(b, "Brief.pdf");
            var ui = Open(env, a, b);
            ui.Reader.Pages(pdf, "die Rechnung");
            MainWindow w = ui.W;
            Pump.Until(() => ListOf(w).IsFocused);

            AltF7(w);
            var dlg = WaitForOverlay<SearchDialog>(w);
            Assert.True(dlg.NoIndexNotice.IsEffectivelyVisible);
            Assert.Equal("Für diesen Ordner gibt es keinen Index – gesucht wird ohne Index.", dlg.NoIndexText.Text);
            Assert.Equal("Für diesen Ordner einen _Index anlegen", dlg.CreateIndexButton.Content);
            Assert.True(dlg.CreateIndexButton.IsEffectivelyEnabled);
            Type(w, "Rechnung");
            Press(w, Key.I, PhysicalKey.I, RawInputModifiers.Alt, "i");   // Zugriffstaste: anlegen und gleich suchen
            Pump.Until(() => !OverlayOpen(w));

            var (_, source) = WaitForResult(ui, 1);
            Assert.False(source.Query.UseIndex);       // sucht sofort ohne Index
            Assert.False(source.UsedIndex);
            Pump.Until(() => ui.Index.Added.Count == 1);
            Assert.Equal((a, true), ui.Index.Added.Single());   // erst in den Einstellungen, dann angelegt (F21, Task 6 M6)
            Assert.Contains(ui.Rt.Services.Settings.Search!.Locations, l => l.Path == a);
            Pump.Until(() => env.Peek<AppSettings>(SettingsStore.SettingsFile).Search?.Locations.Any(l => l.Path == a) == true);

            // jetzt hat der Ordner einen Index: kein Hinweis mehr
            ui.Rt.Ws.Left.ActiveIndex = 0;
            w.SyncPanels();
            AltF7(w);
            dlg = WaitForOverlay<SearchDialog>(w);
            Assert.False(dlg.NoIndexNotice.IsVisible);
            dlg.Cancel();
            Pump.Until(() => !OverlayOpen(w));

            // ein Fenster, das den Index nur liest (F20): der Knopf ist aus, der Grund steht da
            ui.Index.IsWriter = false;
            Press(w, Key.Tab, PhysicalKey.Tab);   // rechtes Panel (Ordner b)
            Pump.Until(() => ui.Rt.Ws.ActiveSide == Side.Right);
            AltF7(w);
            dlg = WaitForOverlay<SearchDialog>(w);
            Assert.True(dlg.NoIndexNotice.IsEffectivelyVisible);
            Assert.False(dlg.CreateIndexButton.IsEffectivelyEnabled);
            Assert.Equal("Der Index wird von einem anderen ai.TRI-Fenster gepflegt.", dlg.CreateIndexReason.Text);
            Assert.True(dlg.CreateIndexReason.IsEffectivelyVisible);
            dlg.Cancel();
            Pump.Until(() => !OverlayOpen(w));
            Assert.Single(ui.Index.Added);
            w.Close();
        }

        /// <summary>M5: ist der Index in diesem Fenster gescheitert, nennt der Dialog diesen Grund (nicht „ein anderes Fenster“).</summary>
        [AvaloniaFact]
        public void SearchDialog_CreateIndex_ReasonFromFailure()
        {
            var proposal = new SearchQuery("", "", NameMode.Pattern, null, 0, SearchWhere.CurrentFolder, [Path.GetTempPath()], true);
            var dlg = new SearchDialog(proposal, new SearchDialogContext { IndexWhyNot = "Index beschädigt" });
            Assert.True(dlg.NoIndexNotice.IsVisible);
            Assert.False(dlg.CreateIndexButton.IsEnabled);
            Assert.Equal("Index beschädigt", dlg.CreateIndexReason.Text);
        }

        [AvaloniaFact]
        public void Search_RecentList_ArrowDown_FillsFields()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            var ui = Open(env, a);
            var saved = new SearchQuery("Vertrag", "*.pdf", NameMode.Contains,
                new FilterCriteria(["txt", "md"], 1024, null, new DateTime(2026, 1, 2), null, null, null),
                FileAttributes.ReadOnly, SearchWhere.CurrentFolder, [a], UseIndex: false);
            ui.Rt.Services.Searches!.Add(saved);
            MainWindow w = ui.W;
            Pump.Until(() => ListOf(w).IsFocused);

            AltF7(w);
            var dlg = WaitForOverlay<SearchDialog>(w);
            Assert.False(dlg.RecentList.IsVisible);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Pump.Until(() => dlg.RecentList.IsVisible && dlg.RecentList.Count == 1);
            Press(w, Key.Enter, PhysicalKey.Enter);   // übernimmt alle Felder, sucht noch nicht
            Pump.Until(() => !dlg.RecentList.IsVisible);
            Assert.False(dlg.IsClosed);
            Assert.Equal("Vertrag", dlg.TextBox.Text);
            Assert.Equal("*.pdf", dlg.NameBox.Text);
            Assert.Equal(NameMode.Contains, (NameMode)dlg.NameModeBox.SelectedIndex);
            Assert.Equal("1 KB", dlg.SizeFromBox.Text);
            Assert.Equal("02.01.2026", dlg.DateFromBox.Text);
            Assert.Equal((int)SearchType.Extensions, dlg.TypeBox.SelectedIndex);
            Assert.Equal("txt; md", dlg.ExtensionsBox.Text);
            Assert.True(dlg.ReadOnlyBox.IsChecked);
            Assert.False(dlg.UseIndexBox.IsChecked);
            Assert.True(dlg.TextBox.IsFocused);

            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => dlg.IsClosed);
            var q = Assert.IsType<SearchQuery>(dlg.Result.Result);
            Assert.Equal(RecentSearches.Key(saved), RecentSearches.Key(q));
            w.Close();
        }

        /// <summary>Alles per Tastatur: Zugriffstasten auf jedem Feld (eindeutig, Deutsch und Englisch), Tab bleibt im Dialog, Enter sucht, Esc bricht ab.</summary>
        [AvaloniaFact]
        public void Search_DialogKeyboardOnly()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            File(a, "Rechnung.pdf");
            var ui = Open(env, a);
            MainWindow w = ui.W;
            Pump.Until(() => ListOf(w).IsFocused);

            // Esc: abgebrochen, kein neuer Tab
            AltF7(w);
            WaitForOverlay<SearchDialog>(w);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !OverlayOpen(w));
            Assert.Single(ui.Rt.Ws.Left.Tabs);

            AltF7(w);
            var dlg = WaitForOverlay<SearchDialog>(w);
            Press(w, Key.N, PhysicalKey.N, RawInputModifiers.Alt, "n");
            Pump.Until(() => dlg.NameBox.IsFocused);
            Type(w, "*.pdf");
            Press(w, Key.D, PhysicalKey.D, RawInputModifiers.Alt, "d");   // „Index verwenden“ aus
            Pump.Until(() => dlg.UseIndexBox.IsChecked == false);
            Press(w, Key.G, PhysicalKey.G, RawInputModifiers.Alt, "g");
            Pump.Until(() => dlg.SizeFromBox.IsFocused);
            for (int i = 0; i < 40; i++)
            {
                Press(w, Key.Tab, PhysicalKey.Tab);
                Assert.True(dlg.IsKeyboardFocusWithin, "Tab verlässt den Dialog");
            }
            dlg.NameBox.Focus();
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => !OverlayOpen(w));
            var (_, source) = WaitForResult(ui, 1);
            Assert.Equal("*.pdf", source.Query.Name);
            Assert.False(source.Query.UseIndex);
            Assert.Equal(SearchWhere.CurrentFolder, source.Query.Where);
            Assert.Equal(new[] { a }, source.Query.Folders);

            // Zugriffstasten: jedes Feld hat eine, keine doppelt – auf Deutsch und Englisch
            foreach (string lang in new[] { "de", "en" })
            {
                L.Init(lang);
                var d = new SearchDialog(new SearchQuery("", "", NameMode.Pattern, null, 0, SearchWhere.CurrentFolder, [a], true),
                    new SearchDialogContext { IndexWhyNot = null });
                var keys = new List<char>();
                foreach (Control c in d.GetLogicalDescendants().OfType<Control>())
                {
                    string? text = c switch { Label l => l.Content as string, Button bt => bt.Content as string, _ => null };
                    if (text == null || (c is Button btn && btn.IsCancel)) continue;
                    int at = text.IndexOf('_');
                    Assert.True(at >= 0 && at + 1 < text.Length, $"{lang}: „{text}“ ohne Zugriffstaste");
                    keys.Add(char.ToLowerInvariant(text[at + 1]));
                }
                Assert.True(keys.Count >= 15, lang + ": " + keys.Count);
                Assert.True(keys.Distinct().Count() == keys.Count, $"{lang}: doppelte Zugriffstaste ({string.Join(" ", keys)})");
                foreach (Label l in d.GetLogicalDescendants().OfType<Label>()) Assert.NotNull(l.Target);
            }
            L.Init("de");
            w.Close();
        }

        [AvaloniaFact]
        public void Search_HitColumn_PageAndHighlight()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            string pdf = File(a, "Rechnung.pdf");
            var ui = Open(env, a);
            ui.Reader.Pages(pdf, "Deckblatt", "Summe der Rechnung R-1043");
            MainWindow w = ui.W;
            Pump.Until(() => ListOf(w).IsFocused);
            AltF7(w);
            WaitForOverlay<SearchDialog>(w);
            Type(w, "rechnung");
            Press(w, Key.Enter, PhysicalKey.Enter);
            var (tab, _) = WaitForResult(ui, 1);
            FileListControl list = ListOf(w);
            Pump.Until(() => list.Slots.Any(s => s.Id == "hit"));
            FileItem item = tab.View.Visible[0];
            string? text = null;
            Pump.Until(() => (text = list.DrawnText(item, "hit")) is { Length: > 0 });
            Assert.StartsWith("Seite 2: ", text);
            Assert.Contains("Summe der Rechnung R-1043", text);
            HitText parts = FileColumns.HitParts(item)!;
            (int start, int length) = Assert.Single(parts.Marks);
            Assert.Equal("Rechnung", text!.Substring(start, length));
            w.Close();
        }
    }
}
