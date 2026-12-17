using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Controls;
using Aitri.Dialogs;
using Aitri.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Dateioperationen an der Oberfläche: Kopierdialog, Rückfragen der Aufträge (Konflikt, Fehler), Löschdialog, Namensabfrage,
    /// Auftragsanzeige, Umbenennen in der Liste, Ziehen und Ablegen – jeweils durch das echte Hauptfenster bedient. Texte auf Deutsch.
    /// Nichts landet im echten Papierkorb (<see cref="FakePlatform"/> merkt sich die Pfade nur).
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class OperationsUiTests : IDisposable
    {
        public void Dispose() => L.Init(L.Detect());

        // ---- Hilfen ----

        static (MainWindow, AppRuntime) Open(TestEnv env, string left, string right, IPlatform? platform = null)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            env.Session(left, right);
            var rt = env.Start(platform ?? new FakePlatform());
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

        /// <summary>Alt+Buchstabe wie auf der Tastatur (die Zugriffstaste wertet das Zeichen der Taste aus).</summary>
        static void Alt(Window w, Key key, PhysicalKey physical) => Press(w, key, physical, RawInputModifiers.Alt, key.ToString().ToLowerInvariant());

        static OverlayHost Overlays(Window w) => w.FindControl<OverlayHost>("Overlays")!;

        static T WaitForOverlay<T>(Window w) where T : Overlay
        {
            T? o = null;
            Pump.Until(() => (o = Overlays(w).Current as T) != null);
            return o!;
        }

        /// <summary>
        /// Rückfrage bzw. Löschdialog: erst, wenn die Sperre nach dem Erscheinen (<see cref="Overlay.PromptInputGuard"/>: Doppelklickzeit des
        /// Systems, mindestens 300 ms) vorbei ist, zählen Eingaben.
        /// </summary>
        static T WaitForPrompt<T>(Window w) where T : Overlay
        {
            T o = WaitForOverlay<T>(w);
            Pump.Until(() => o.AcceptsInput);
            return o;
        }

        static Point CenterOf(Window w, Control c) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), w)!.Value;

        static void WaitClosed(Window w) => Pump.Until(() => Overlays(w).Current == null);

        static FilePanel PanelOf(Window w, string name) => w.FindControl<FilePanel>(name)!;

        static FileListControl ListOf(Window w, string panel) => PanelOf(w, panel).FindControl<FileListControl>("List")!;

        static QueueBar BarOf(Window w) => w.FindControl<QueueBar>("Queue")!;

        static string MessageOf(Window w) => w.FindControl<TextBlock>("MessageText")!.Text ?? "";

        static void Click(Button b)
        {
            b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => true);
        }

        static Job WaitForJob(AppRuntime rt, int count = 1)
        {
            Pump.Until(() => rt.Services.Queue!.Jobs.Count >= count);
            return rt.Services.Queue!.Jobs[count - 1];
        }

        static void WaitFinished(Job job) => Pump.Until(() => job.IsFinished, 20000);

        static string File(string dir, string name, string content = "")
        {
            string p = Path.Combine(dir, name);
            System.IO.File.WriteAllText(p, content);
            return p;
        }

        /// <summary>Meldet Fortschritt (1 GB gesamt, 4 MB je 40 ms), bis er abgebrochen wird.</summary>
        sealed class ProgressJob : Job
        {
            public override string Title => "Fortschrittsprobe";

            protected override async Task RunAsync(JobContext ctx)
            {
                ctx.Report(p =>
                {
                    p.BytesTotal = 1L << 30;
                    p.FilesTotal = 1;
                    p.CurrentFile = "probe.bin";
                });
                while (true)
                {
                    await Task.Delay(40, ctx.Token);
                    ctx.Report(p => p.BytesDone = Math.Min(p.BytesTotal - 1, p.BytesDone + (4L << 20)));
                }
            }
        }

        // ---- Suchindex in der Statuszeile ----

        /// <summary>Steuerung des Suchindex für die Statuszeile: Stand von Hand, zählt Anhalten und Fortsetzen.</summary>
        sealed class StatusIndexControl : IIndexControl
        {
            public IndexPlace? Place => null;
            public ISearchIndex? Index => null;
            public bool Ready => true;
            public string? Failure => null;
            public bool IsWriter => true;
            public IndexProgress Progress { get; set; } = IndexProgress.Idle;
            public int Pauses, Resumes;
            public event Action? Changed;
            public void Raise() => Changed?.Invoke();
            public Task UpdateNowAsync() => Task.CompletedTask;
            public void Pause() => Pauses++;
            public void Resume() => Resumes++;
            public Task AddLocationAsync(SearchLocation l) => throw new NotSupportedException();
            public Task RemoveLocationAsync(string path) => throw new NotSupportedException();
            public Task DeleteIndexAsync(string? location) => throw new NotSupportedException();
        }

        /// <summary>
        /// Konzept 5.2: „Index: 1.240 von 8.300“ in der Statuszeile (Tausenderpunkt), auch ohne Aufträge; ein Klick hält an bzw. setzt fort;
        /// fertig verschwindet die Anzeige. Lässt sich Dokumenttext gerade nicht lesen, steht der Grund da.
        /// </summary>
        [AvaloniaFact]
        public void QueueBar_IndexProgress_ShownClickPauses()
        {
            L.Init("de");
            var control = new StatusIndexControl { Progress = new IndexProgress(true, false, 1240, 8300, Path.Combine(Path.GetTempPath(), "Archiv")) };
            var bar = new QueueBar();
            var w = new Window { Content = bar, Width = 800, Height = 200 };
            w.Show();
            try
            {
                bar.InitIndex(control);
                Pump.Until(() => bar.IsVisible && bar.IndexText == "Index: 1.240 von 8.300");
                Assert.True(bar.IndexButton.IsVisible);
                Click(bar.IndexButton);
                Assert.Equal(1, control.Pauses);

                control.Progress = new IndexProgress(true, true, 1240, 8300, null);
                control.Raise();
                Pump.Until(() => bar.IndexText == "Index: 1.240 von 8.300 · angehalten");
                Click(bar.IndexButton);
                Assert.Equal(1, control.Resumes);

                control.Progress = new IndexProgress(false, false, 0, 0, null, "Dokumenttext lässt sich gerade nicht lesen: fehlt");
                control.Raise();
                Pump.Until(() => bar.IndexText == "Index: Dokumenttext lässt sich gerade nicht lesen: fehlt");

                control.Progress = IndexProgress.Idle;                   // fertig: keine Anzeige, ohne Aufträge auch keine Statuszeile
                control.Raise();
                Pump.Until(() => !bar.IsVisible);
            }
            finally
            {
                bar.DetachIndex();
                w.Close();
            }
        }

        // ---- Kopierdialog ----

        [AvaloniaFact]
        public void F5_OpensCopyDialog_TargetIsOtherPanel_EnterEnqueues()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            File(a, "eins.txt", "hallo");
            var (w, rt) = Open(env, a, b);
            Pump.Until(() => rt.Ws.Left.Active.View.TrySelect("eins.txt"));

            Press(w, Key.F5, PhysicalKey.F5);
            var dlg = WaitForOverlay<CopyDialog>(w);
            Assert.Equal(b, dlg.TargetBox.Text);
            Pump.Until(() => dlg.TargetBox.IsFocused);
            Assert.Contains("eins.txt", dlg.SummaryText);
            Pump.Until(() => dlg.SummaryText.Contains("5 B"));              // Größe im Hintergrund nachgetragen
            Assert.False(dlg.VerifyBox.IsChecked);                            // Vorgaben aus den Einstellungen
            Assert.True(dlg.KeepTimesBox.IsChecked);
            Assert.True(dlg.KeepAttributesBox.IsChecked);
            Assert.False(dlg.OnlyNewerBox.IsChecked);

            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            var job = Assert.IsType<CopyJob>(WaitForJob(rt));
            Assert.False(job.Parallel);
            Assert.Equal(b, job.Request.TargetDir);
            Assert.False(job.Request.Move);
            WaitFinished(job);
            Assert.Equal(JobState.Done, job.State);
            Assert.Equal("hallo", System.IO.File.ReadAllText(Path.Combine(b, "eins.txt")));
            w.Close();
        }

        [AvaloniaFact]
        public void CopyDialog_AltS_StartsNow()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt"), b = env.Folder("b"), c = env.Folder("c");
            var (w, rt) = Open(env, a, b);
            Pump.Until(() => rt.Ws.Left.Active.View.TrySelect("eins.txt"));

            Press(w, Key.F6, PhysicalKey.F6);                                  // Verschieben
            var dlg = WaitForOverlay<CopyDialog>(w);
            Pump.Until(() => dlg.TargetBox.IsFocused);
            dlg.TargetBox.Text = c;                                            // Ziel geändert
            Alt(w, Key.P, PhysicalKey.P);                                      // Prüfsumme an
            Assert.True(dlg.VerifyBox.IsChecked);
            Alt(w, Key.S, PhysicalKey.S);                                      // Sofort parallel
            WaitClosed(w);

            var job = Assert.IsType<MoveJob>(WaitForJob(rt));
            Assert.True(job.Parallel);
            Assert.Equal(c, job.Request.TargetDir);
            Assert.True(job.Request.Options.Verify);
            Assert.False(rt.Services.Settings.Copy.Verify);                    // die Einstellungen bleiben unberührt
            WaitFinished(job);
            Assert.True(System.IO.File.Exists(Path.Combine(c, "eins.txt")));
            Assert.False(System.IO.File.Exists(Path.Combine(a, "eins.txt")));

            // Esc bricht ab, nichts wird eingereiht
            Pump.Until(() => rt.Ws.Right.Active.View.Visible.Count > 0);
            Press(w, Key.F5, PhysicalKey.F5);
            WaitForOverlay<CopyDialog>(w);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Assert.Single(rt.Services.Queue!.Jobs);
            w.Close();
        }

        // ---- Konflikt ----

        [AvaloniaFact]
        public void ConflictDialog_SameFile_HidesOverwrite()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            File(a, "eins.txt", "x");
            var (w, rt) = Open(env, a, a);
            Pump.Until(() => rt.Ws.Left.Active.View.TrySelect("eins.txt"));

            Press(w, Key.F5, PhysicalKey.F5);
            WaitForOverlay<CopyDialog>(w);
            Press(w, Key.Enter, PhysicalKey.Enter);
            var dlg = WaitForPrompt<ConflictDialog>(w);
            Job job = rt.Services.Queue!.Jobs.Single();
            Assert.Same(job, dlg.Job);
            Assert.Equal(job.Title + ": Konflikt", dlg.Heading);
            Assert.False(dlg.OverwriteButton.IsVisible);
            Assert.False(dlg.NewerButton.IsVisible);
            Assert.True(dlg.SkipButton.IsVisible);
            Assert.True(dlg.RenameButton.IsVisible);
            Assert.Equal(JobState.WaitingForAnswer, job.State);

            Alt(w, Key.U, PhysicalKey.U);                                      // Umbenennen, Namensfeld leer: freier Name
            WaitClosed(w);
            WaitFinished(job);
            Assert.Equal(JobState.Done, job.State);
            Assert.Equal("x", System.IO.File.ReadAllText(Path.Combine(a, "eins (2).txt")));
            w.Close();
        }

        [AvaloniaFact]
        public void ConflictDialog_ForAll_AppliesToRest()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            foreach (string n in new[] { "x1.txt", "x2.txt", "x3.txt" })
            {
                File(a, n, "neu");
                File(b, n, "alt");
            }
            var (w, rt) = Open(env, a, b);
            Press(w, Key.A, PhysicalKey.A, RawInputModifiers.Control);         // alle markieren
            Pump.Until(() => rt.Ws.Left.Active.View.MarkedOrCurrent().Count == 3);

            Press(w, Key.F5, PhysicalKey.F5);
            WaitForOverlay<CopyDialog>(w);
            Press(w, Key.Enter, PhysicalKey.Enter);
            var dlg = WaitForPrompt<ConflictDialog>(w);
            Assert.True(dlg.OverwriteButton.IsVisible);
            Assert.Contains("rückgängig", dlg.WarningText);
            Assert.False(dlg.ForAllBox.IsChecked);
            Alt(w, Key.A, PhysicalKey.A);                                      // für alle weiteren
            Assert.True(dlg.ForAllBox.IsChecked);
            Alt(w, Key.B, PhysicalKey.B);                                      // Überschreiben
            Job job = rt.Services.Queue!.Jobs.Single();
            WaitFinished(job);

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(1, rt.JobPrompt.ShownCount);                          // nur einmal gefragt
            foreach (string n in new[] { "x1.txt", "x2.txt", "x3.txt" })
                Assert.Equal("neu", System.IO.File.ReadAllText(Path.Combine(b, n)));
            Assert.Null(Overlays(w).Current);
            w.Close();
        }

        /// <summary>Zwei Konflikte hintereinander; liefert das Fenster, den Auftrag und den (eingabebereiten) ersten Dialog.</summary>
        static (MainWindow, AppRuntime, string a, string b, ConflictDialog) TwoConflicts(TestEnv env)
        {
            string a = env.Folder("a"), b = env.Folder("b");
            foreach (string n in new[] { "x1.txt", "x2.txt" })
            {
                File(a, n, "neu");
                File(b, n, "alt");
            }
            var (w, rt) = Open(env, a, b);
            Press(w, Key.A, PhysicalKey.A, RawInputModifiers.Control);
            Pump.Until(() => rt.Ws.Left.Active.View.MarkedOrCurrent().Count == 2);
            Press(w, Key.F5, PhysicalKey.F5);
            WaitForOverlay<CopyDialog>(w);
            Press(w, Key.Enter, PhysicalKey.Enter);
            return (w, rt, a, b, WaitForPrompt<ConflictDialog>(w));
        }

        static ConflictDialog WaitForNext(Window w, ConflictDialog previous)
        {
            ConflictDialog? next = null;
            Pump.Until(() => (next = Overlays(w).Current as ConflictDialog) != null && !ReferenceEquals(next, previous));
            return next!;
        }

        [AvaloniaFact]
        public void ConflictDialog_DoubleClickOnOverwrite_AnswersOnlyTheFirst()
        {
            using var env = new TestEnv();
            var (w, rt, _, b, first) = TwoConflicts(env);
            Job job = rt.Services.Queue!.Jobs.Single();
            Point at = CenterOf(w, first.OverwriteButton);
            w.MouseDown(at, MouseButton.Left);                                 // erster Klick: überschreibt x1
            w.MouseUp(at, MouseButton.Left);
            var second = WaitForNext(w, first);
            // die nächste Frage liegt mit ihrem Überschreiben-Knopf genau unter dem Zeiger
            var hit = w.InputHitTest(at) as Visual;
            Assert.True(ReferenceEquals(hit, second.OverwriteButton) || second.OverwriteButton.IsVisualAncestorOf(hit!));
            w.MouseDown(at, MouseButton.Left);                                 // zweiter Klick des Doppelklicks
            w.MouseUp(at, MouseButton.Left);
            Pump.Until(() => true);
            Assert.Same(second, Overlays(w).Current);                         // nicht beantwortet
            Assert.Equal(JobState.WaitingForAnswer, job.State);

            Pump.Until(() => second.AcceptsInput);
            Alt(w, Key.S, PhysicalKey.S);                                      // jetzt bewusst: überspringen
            WaitFinished(job);
            Assert.Equal("neu", System.IO.File.ReadAllText(Path.Combine(b, "x1.txt")));
            Assert.Equal("alt", System.IO.File.ReadAllText(Path.Combine(b, "x2.txt")));
            w.Close();
        }

        /// <summary>
        /// Die Sperre nach dem Erscheinen dauert so lang wie die Doppelklickzeit des Systems (Windows: bis 900 ms einstellbar), mindestens
        /// 300 ms – ein langsamer Doppelklick auf „Überschreiben“ beantwortet nie die nächste Frage.
        /// </summary>
        [Fact]
        public void PromptInputGuard_IsSystemDoubleClickTime_AtLeast300ms()
        {
            Assert.Equal(TimeSpan.FromMilliseconds(500), Overlay.GuardFor(TimeSpan.FromMilliseconds(500)));
            Assert.Equal(TimeSpan.FromMilliseconds(900), Overlay.GuardFor(TimeSpan.FromMilliseconds(900)));
            Assert.Equal(TimeSpan.FromMilliseconds(300), Overlay.GuardFor(TimeSpan.FromMilliseconds(200)));
            Assert.Equal(TimeSpan.FromMilliseconds(300), Overlay.GuardFor(null));
        }

        [AvaloniaFact]
        public void PromptDialogs_UseSystemDoubleClickTime()
        {
            TimeSpan doubleClick = Application.Current!.PlatformSettings!.GetDoubleTapTime(PointerType.Mouse);
            Assert.Equal(Overlay.GuardFor(doubleClick), Overlay.PromptInputGuard);
            Assert.True(Overlay.PromptInputGuard >= doubleClick);
            Assert.Equal(Overlay.PromptInputGuard, new ErrorDialog().Guard);
            Assert.Equal(Overlay.PromptInputGuard, new ConflictDialog().Guard);
            Assert.Equal(Overlay.PromptInputGuard, new LowSpaceDialog().Guard);
            Assert.Equal(Overlay.PromptInputGuard, new DeleteDialog(new DeleteSummary(1, 0, 1, new[] { "a" }), permanent: false, noRecycle: false).Guard);
        }

        [AvaloniaFact]
        public void ConflictDialog_AltOTwiceQuickly_AnswersOnlyTheFirst()
        {
            using var env = new TestEnv();
            var (w, rt, _, b, first) = TwoConflicts(env);
            Job job = rt.Services.Queue!.Jobs.Single();
            Alt(w, Key.B, PhysicalKey.B);                                      // überschreibt x1
            var second = WaitForNext(w, first);
            Assert.False(second.AcceptsInput);
            Alt(w, Key.B, PhysicalKey.B);                                      // wiederholt – trifft die neue Frage nicht
            Press(w, Key.Enter, PhysicalKey.Enter);
            Assert.Same(second, Overlays(w).Current);
            Assert.Equal(JobState.WaitingForAnswer, job.State);
            Assert.Equal("alt", System.IO.File.ReadAllText(Path.Combine(b, "x2.txt")));

            Pump.Until(() => second.AcceptsInput);
            Alt(w, Key.S, PhysicalKey.S);
            WaitFinished(job);
            Assert.Equal("neu", System.IO.File.ReadAllText(Path.Combine(b, "x1.txt")));
            Assert.Equal("alt", System.IO.File.ReadAllText(Path.Combine(b, "x2.txt")));
            w.Close();
        }

        [AvaloniaFact]
        public void DeleteDialog_CountTexts_SingularAndPlural()
        {
            static string Text(int files, int folders, long bytes, bool permanent, bool noRecycle)
            {
                var d = new DeleteDialog(new DeleteSummary(files, folders, bytes, Enumerable.Range(1, files + folders).Select(i => "n" + i).ToList()), permanent, noRecycle);
                return d.AffectedText + "\n" + d.MessageText;
            }

            L.Init("de");
            Assert.Contains("1 Datei (5 B)\nEndgültig löschen?", Text(1, 0, 5, true, false));
            Assert.Contains("1 Ordner, 2 Dateien (5 B)\nEndgültig löschen?", Text(2, 1, 5, true, false));
            Assert.Contains("2 Ordner (0 B)\nDiese Einträge können nicht in den Papierkorb", Text(0, 2, 0, false, true));
            Assert.Equal("1 Element: n1\n1 Ordner\nIn den Papierkorb verschieben?", Text(0, 1, 0, false, false));
            Assert.StartsWith("3 markierte Elemente\nn1, n2, n3\n1 Ordner, 2 Dateien\n", Text(2, 1, 0, false, false));   // Papierkorb: Ordner nicht durchgezählt, keine Größe

            L.Init("en");
            Assert.Contains("1 file (5 B)\nPermanently delete?", Text(1, 0, 5, true, false));
            Assert.Contains("1 folder, 2 files (5 B)\nPermanently delete?", Text(2, 1, 5, true, false));
            Assert.Contains("2 folders (0 B)\nThese items cannot go to the recycle bin", Text(0, 2, 0, false, true));
            Assert.Contains("No cancels the whole deletion", Text(0, 2, 0, false, true));
            Assert.Equal("1 item: n1\n1 folder\nMove to the recycle bin?", Text(0, 1, 0, false, false));
            Assert.StartsWith("3 marked items\nn1, n2, n3\n1 folder, 2 files", Text(2, 1, 0, false, false));
        }

        [AvaloniaFact]
        public void ConflictDialog_JobCancelled_DialogCloses_EscDismisses_QueueBringsBack()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            File(a, "eins.txt", "neu");
            File(b, "eins.txt", "alt");
            var (w, rt) = Open(env, a, b);
            Pump.Until(() => rt.Ws.Left.Active.View.TrySelect("eins.txt"));
            Press(w, Key.F5, PhysicalKey.F5);
            WaitForOverlay<CopyDialog>(w);
            Press(w, Key.Enter, PhysicalKey.Enter);
            var dlg = WaitForPrompt<ConflictDialog>(w);
            Job job = dlg.Job;

            // Esc: der Dialog geht zu, der Auftrag wartet weiter; die Auftragsanzeige bringt ihn zurück
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Assert.Equal(JobState.WaitingForAnswer, job.State);
            var bar = BarOf(w);
            Pump.Until(() => bar.IsVisible && bar.SummaryText.Contains("wartet auf Antwort"));
            Pump.Until(() => ListOf(w, "LeftPanel").IsFocused);
            Press(w, Key.J, PhysicalKey.J, RawInputModifiers.Control);         // Liste ausklappen
            Pump.Until(() => bar.IsExpanded && bar.RowText(job).Contains("wartet auf Antwort"));
            Pump.Until(() => bar.AnswerButton(job) is { IsEffectivelyVisible: true });
            Click(bar.AnswerButton(job)!);
            var again = WaitForPrompt<ConflictDialog>(w);
            Assert.Same(job, again.Job);

            // Auftrag abbrechen, während gefragt wird: der Dialog schließt sich
            rt.Services.Queue!.Cancel(job);
            WaitClosed(w);
            WaitFinished(job);
            Assert.Equal(JobState.Cancelled, job.State);
            Assert.Equal("alt", System.IO.File.ReadAllText(Path.Combine(b, "eins.txt")));
            w.Close();
        }

        [AvaloniaFact]
        public void ConflictDialogs_OfParallelJobs_ShownOneAfterAnother()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b"), c = env.Folder("c");
            File(a, "eins.txt", "neu");
            File(b, "eins.txt", "alt");
            File(c, "eins.txt", "alt");
            var (w, rt) = Open(env, a, b);
            JobQueue q = rt.Services.Queue!;
            var toB = new CopyJob(rt.Platform, new CopyRequest([Path.Combine(a, "eins.txt")], b, new CopyDefaults(), false, true));
            var toC = new CopyJob(rt.Platform, new CopyRequest([Path.Combine(a, "eins.txt")], c, new CopyDefaults(), false, true));
            q.StartNow(toB);
            q.StartNow(toC);
            Pump.Until(() => toB.State == JobState.WaitingForAnswer && toC.State == JobState.WaitingForAnswer);

            var first = WaitForPrompt<ConflictDialog>(w);
            Pump.Until(() => true);
            Assert.Same(first, Overlays(w).Current);                           // der zweite wartet, bis der erste beantwortet ist
            Assert.StartsWith(first.Job.Title, first.Heading);
            Alt(w, Key.S, PhysicalKey.S);                                      // Überspringen
            ConflictDialog? second = null;
            Pump.Until(() => (second = Overlays(w).Current as ConflictDialog) != null && !ReferenceEquals(second, first));
            Assert.NotSame(first.Job, second!.Job);
            Assert.StartsWith(second.Job.Title, second.Heading);
            Pump.Until(() => second.AcceptsInput);                             // Sperre nach dem Erscheinen
            Press(w, Key.Enter, PhysicalKey.Enter);                            // Standard: Überspringen
            WaitFinished(toB);
            WaitFinished(toC);
            Assert.Equal("alt", System.IO.File.ReadAllText(Path.Combine(b, "eins.txt")));
            Assert.Equal("alt", System.IO.File.ReadAllText(Path.Combine(c, "eins.txt")));
            WaitClosed(w);
            w.Close();
        }

        [AvaloniaFact]
        public void CopyDialog_TargetSuggestsFolders_TabAccepts()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt"), b = env.Folder("b");
            env.Folder(Path.Combine("b", "Archiv"));
            env.Folder(Path.Combine("b", "Ablage"));
            env.Folder(Path.Combine("b", "Zettel"));
            var (w, rt) = Open(env, a, b);
            Pump.Until(() => rt.Ws.Left.Active.View.TrySelect("eins.txt"));

            Press(w, Key.F5, PhysicalKey.F5);
            var dlg = WaitForOverlay<CopyDialog>(w);
            Pump.Until(() => dlg.TargetBox.IsFocused);
            Pump.Until(() => true);
            Assert.Empty(dlg.SuggestionNames);                                 // beim Öffnen keine Vorschläge
            dlg.TargetBox.Text = Path.Combine(b, "A");
            dlg.TargetBox.CaretIndex = dlg.TargetBox.Text.Length;
            Pump.Until(() => dlg.SuggestionNames.Count == 2);
            Assert.Equal(new[] { "Ablage", "Archiv" }, dlg.SuggestionNames);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Press(w, Key.Tab, PhysicalKey.Tab);                                // übernimmt „Archiv“
            Assert.Equal(Path.Combine(b, "Archiv") + Path.DirectorySeparatorChar, dlg.TargetBox.Text);
            Assert.True(dlg.TargetBox.IsFocused);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            var job = Assert.IsType<CopyJob>(WaitForJob(rt));
            Assert.Equal(Path.Combine(b, "Archiv"), job.Request.TargetDir);
            WaitFinished(job);
            w.Close();
        }

        // ---- zu wenig Platz ----

        [AvaloniaFact]
        public void LowSpace_AsksBeforeStart_DefaultDoesNotStart()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            File(a, "gross.bin", new string('x', 4000));
            var platform = new FakePlatform { FreeSpaceResult = 100 };
            var (w, rt) = Open(env, a, b, platform);
            Pump.Until(() => rt.Ws.Left.Active.View.TrySelect("gross.bin"));

            Press(w, Key.F5, PhysicalKey.F5);
            WaitForOverlay<CopyDialog>(w);
            Press(w, Key.Enter, PhysicalKey.Enter);
            var dlg = WaitForPrompt<LowSpaceDialog>(w);
            Job job = rt.Services.Queue!.Jobs.Single();
            Assert.Same(job, dlg.Job);
            Assert.StartsWith(job.Title, dlg.Heading);
            Press(w, Key.Enter, PhysicalKey.Enter);                            // Standard: nicht beginnen
            WaitFinished(job);
            Assert.Equal(JobState.Cancelled, job.State);
            Assert.False(System.IO.File.Exists(Path.Combine(b, "gross.bin")));
            w.Close();
        }

        // ---- Fehler ----

        [AvaloniaFact]
        public void ErrorDialog_ShowsLockedBy()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            string locked = File(a, "gesperrt.txt", "inhalt");
            var platform = new FakePlatform { WhoLocksResult = ["Beispielprogramm"] };
            var (w, rt) = Open(env, a, b, platform);
            Pump.Until(() => rt.Ws.Left.Active.View.TrySelect("gesperrt.txt"));

            using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Press(w, Key.F5, PhysicalKey.F5);
                WaitForOverlay<CopyDialog>(w);
                Press(w, Key.Enter, PhysicalKey.Enter);
                var dlg = WaitForPrompt<ErrorDialog>(w);
                Job job = rt.Services.Queue!.Jobs.Single();
                Assert.Equal(job.Title + ": Fehler", dlg.Heading);
                Assert.Contains("gesperrt.txt", dlg.PathText);
                Assert.Equal("Verwendet von: Beispielprogramm", dlg.LockedByText);
                Assert.True(dlg.LockedByVisible);
                Assert.Equal("Gescheitert beim Schritt: Lesen der Quelle", dlg.DetailText);   // welcher Schritt des Kopierens
                Alt(w, Key.S, PhysicalKey.S);                                  // Überspringen
                WaitFinished(job);
                Assert.Equal(JobState.DoneWithIssues, job.State);
            }
            Assert.False(System.IO.File.Exists(Path.Combine(b, "gesperrt.txt")));
            w.Close();
        }

        // ---- Löschen ----

        [AvaloniaFact]
        public void DeletePermanent_DefaultButtonIsCancel_EnterDoesNothing()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            string victim = File(a, "aitri-test-weg.txt", "12345");
            var (w, rt) = Open(env, a, a);
            Pump.Until(() => rt.Ws.Left.Active.View.TrySelect("aitri-test-weg.txt"));

            Press(w, Key.F8, PhysicalKey.F8, RawInputModifiers.Shift);
            var dlg = WaitForPrompt<DeleteDialog>(w);
            Assert.Equal("1 Element: aitri-test-weg.txt\n1 Datei (5 B)", dlg.AffectedText);
            Assert.Contains("Endgültig löschen?", dlg.MessageText);
            Assert.Contains("Das lässt sich nicht rückgängig machen.", dlg.MessageText);
            Assert.True(dlg.CancelButton.IsDefault);
            Assert.False(dlg.DeleteButton.IsDefault);
            Assert.False(dlg.DontAskBox.IsVisible);
            Pump.Until(() => dlg.CancelButton.IsFocused);

            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => true);
            Assert.True(System.IO.File.Exists(victim));
            Assert.Empty(rt.Services.Queue!.Jobs);

            // auch mit dem Fokus auf dem Löschknopf löscht Enter nicht – mit keiner Umschalttaste
            foreach (RawInputModifiers mods in new[] { RawInputModifiers.None, RawInputModifiers.Shift, RawInputModifiers.Control, RawInputModifiers.Alt })
            {
                Press(w, Key.F8, PhysicalKey.F8, RawInputModifiers.Shift);
                dlg = WaitForPrompt<DeleteDialog>(w);
                Pump.Until(() => dlg.CancelButton.IsFocused);
                dlg.DeleteButton.Focus(NavigationMethod.Tab);
                Press(w, Key.Enter, PhysicalKey.Enter, mods);
                WaitClosed(w);
                Pump.Until(() => true);
                Assert.True(System.IO.File.Exists(victim), "Enter mit " + mods);
                Assert.Empty(rt.Services.Queue!.Jobs);
            }

            // gleich nach dem Erscheinen zählt keine Eingabe (auch keine Zugriffstaste)
            Press(w, Key.F8, PhysicalKey.F8, RawInputModifiers.Shift);
            dlg = WaitForOverlay<DeleteDialog>(w);
            Assert.False(dlg.AcceptsInput);
            Alt(w, Key.E, PhysicalKey.E);
            Assert.Same(dlg, Overlays(w).Current);
            Assert.Empty(rt.Services.Queue!.Jobs);
            Pump.Until(() => dlg.AcceptsInput);
            Alt(w, Key.E, PhysicalKey.E);                                      // _Endgültig löschen: ausdrücklich gewählt
            WaitClosed(w);
            WaitFinished(WaitForJob(rt));
            Assert.False(System.IO.File.Exists(victim));
            w.Close();
        }

        [AvaloniaFact]
        public void DeleteRecycle_DontAskAgain_SetsSetting()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            string item = File(a, "aitri-test-papierkorb.txt");
            var platform = new FakePlatform { CanRecycleResult = true };
            var (w, rt) = Open(env, a, a, platform);
            Pump.Until(() => rt.Ws.Left.Active.View.TrySelect("aitri-test-papierkorb.txt"));

            Press(w, Key.F8, PhysicalKey.F8);
            var dlg = WaitForPrompt<DeleteDialog>(w);
            Assert.Equal("1 Element: aitri-test-papierkorb.txt\n1 Datei (0 B)", dlg.AffectedText);
            Assert.Equal("In den Papierkorb verschieben?", dlg.MessageText);
            Assert.True(dlg.DontAskBox.IsVisible);
            Assert.True(dlg.DeleteButton.IsDefault);                           // Papierkorb lässt sich rückgängig machen
            Alt(w, Key.N, PhysicalKey.N);                                      // Nicht mehr fragen
            Assert.True(dlg.DontAskBox.IsChecked);
            dlg.DontAskBox.Focus(NavigationMethod.Tab);
            Press(w, Key.Enter, PhysicalKey.Enter);                            // Enter auf dem Kästchen: Standardknopf, nicht umschalten
            WaitClosed(w);
            WaitFinished(WaitForJob(rt));
            Assert.Equal(new[] { item }, platform.Recycled.ToArray());
            Assert.False(rt.Services.Settings.ConfirmRecycle);
            Pump.Until(() => env.Peek<AppSettings>(SettingsStore.SettingsFile) is { ConfirmRecycle: false });   // gleich gespeichert (nur gelesen, wenn nicht gerade gespeichert wird)

            Press(w, Key.F8, PhysicalKey.F8);                                  // jetzt ohne Rückfrage
            WaitFinished(WaitForJob(rt, 2));
            Assert.Null(Overlays(w).Current);
            Assert.Equal(2, platform.Recycled.Count);
            w.Close();
        }

        [AvaloniaFact]
        public void DeleteWithoutRecycleBin_SaysNoCancelsAll_DefaultIsNo()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            string item = File(a, "aitri-test-netz.txt", "abc");
            var platform = new FakePlatform { CanRecycleResult = false };
            var (w, rt) = Open(env, a, a, platform);
            Pump.Until(() => rt.Ws.Left.Active.View.TrySelect("aitri-test-netz.txt"));

            Press(w, Key.F8, PhysicalKey.F8);
            var dlg = WaitForPrompt<DeleteDialog>(w);
            Assert.Equal("1 Element: aitri-test-netz.txt\n1 Datei (3 B)", dlg.AffectedText);
            Assert.Contains("Das lässt sich nicht rückgängig machen.", dlg.MessageText);
            Assert.Contains("Nein bricht das ganze Löschen ab", dlg.MessageText);
            Assert.True(dlg.CancelButton.IsDefault);
            Assert.False(dlg.DontAskBox.IsVisible);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => true);
            Assert.True(System.IO.File.Exists(item));
            Assert.Empty(rt.Services.Queue!.Jobs);
            Assert.Empty(platform.Recycled);
            w.Close();
        }

        // ---- Namensabfrage ----

        [AvaloniaFact]
        public void F7_NameDialog_InvalidShowsMessage_EnterCreatesAndSelects()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);

            Press(w, Key.F7, PhysicalKey.F7);
            var dlg = WaitForOverlay<NameDialog>(w);
            Assert.Equal("Neuer Ordner", dlg.Heading);
            Pump.Until(() => dlg.NameBox.IsFocused);
            w.KeyTextInput("a:b");
            Pump.Until(() => dlg.ErrorText.Length > 0);
            Assert.Equal("Der Name darf das Zeichen : nicht enthalten", dlg.ErrorText);
            Press(w, Key.Enter, PhysicalKey.Enter);                            // ungültig: bleibt offen
            Assert.Same(dlg, Overlays(w).Current);

            dlg.NameBox.Text = "Neu";
            Pump.Until(() => dlg.ErrorText.Length == 0);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => Directory.Exists(Path.Combine(a, "Neu")) && rt.Ws.Left.Active.View.Current?.Entry.Name == "Neu");
            w.Close();
        }

        // ---- Auftragsanzeige ----

        [AvaloniaFact]
        public void QueueBar_ShowsSpeedAndRemaining()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            var bar = BarOf(w);
            Assert.False(bar.IsVisible);                                       // ohne Aufträge unsichtbar

            var job = new ProgressJob();
            rt.Services.Queue!.Enqueue(job);
            Pump.Until(() => bar.IsVisible);
            Pump.Until(() => bar.SummaryText.Contains("/s") && bar.SummaryText.Contains("noch"), 15000);
            Assert.InRange(bar.Progress, 0.0001, 1);

            // Strg+J klappt die Liste aus: Titel, Zustand, aktuelle Datei; Esc klappt sie wieder ein
            Press(w, Key.J, PhysicalKey.J, RawInputModifiers.Control);
            Pump.Until(() => bar.IsExpanded);
            Pump.Until(() => bar.RowText(job).Contains("Fortschrittsprobe") && bar.RowText(job).Contains("probe.bin"));
            Assert.Contains("Läuft", bar.RowText(job));
            Assert.Contains("0 von 1 Datei ·", bar.RowText(job));               // Einzahl (R27)
            Pump.Until(() => bar.IsKeyboardFocusWithin);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !bar.IsExpanded && ListOf(w, "LeftPanel").IsFocused);

            rt.Services.Queue.Cancel(job);
            WaitFinished(job);
            Pump.Until(() => bar.RowText(job).Contains("Abgebrochen"));
            Press(w, Key.J, PhysicalKey.J, RawInputModifiers.Control);
            Pump.Until(() => bar.DismissButton(job) is { IsEffectivelyVisible: true });
            Click(bar.DismissButton(job)!);                                    // „Ausblenden“
            Pump.Until(() => rt.Services.Queue.Jobs.Count == 0 && !bar.IsVisible);
            w.Close();
        }

        // ---- Umbenennen in der Liste ----

        [AvaloniaFact]
        public void InlineRename_EnterRenames_EscCancels_InvalidCharShowsMessage()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "bericht.txt", "andere.txt");
            var (w, rt) = Open(env, a, a);
            var view = rt.Ws.Left.Active.View;
            Pump.Until(() => view.TrySelect("bericht.txt"));

            Press(w, Key.F2, PhysicalKey.F2);
            var ed = WaitForOverlay<InlineRename>(w);
            Pump.Until(() => ed.Box.IsFocused);
            Assert.Equal("bericht.txt", ed.Box.Text);
            Assert.Equal((0, 7), (ed.Box.SelectionStart, ed.Box.SelectionEnd));   // Name ohne Endung
            Press(w, Key.Tab, PhysicalKey.Tab);
            Assert.Equal((8, 11), (ed.Box.SelectionStart, ed.Box.SelectionEnd));  // Tab: die Endung
            Assert.True(ed.Box.IsFocused);

            w.KeyTextInput("t:x");                                             // verbotenes Zeichen getippt: verworfen, Hinweis wie im Explorer
            Pump.Until(() => ed.ErrorVisible);
            Assert.Equal("bericht.tx", ed.Box.Text);
            Assert.StartsWith("Ein Dateiname darf keines der folgenden Zeichen enthalten:", ed.ErrorText);
            ed.Box.Text = "bericht.t:x";                                       // eingefügt: ungültig, sofort gemeldet
            Pump.Until(() => ed.IsInvalid);
            Assert.Equal("Der Name darf das Zeichen : nicht enthalten", ed.ErrorText);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => true);
            Assert.Same(ed, Overlays(w).Current);                              // bleibt offen
            Assert.True(System.IO.File.Exists(Path.Combine(a, "bericht.txt")));

            ed.Box.Text = "andere.txt";                                        // gibt es schon: Meldung, Feld bleibt offen
            Pump.Until(() => !ed.ErrorVisible);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => ed.ErrorVisible && ed.ErrorText.Contains("gibt es hier schon"));
            Assert.Same(ed, Overlays(w).Current);

            ed.Box.Text = "neu.txt";
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => System.IO.File.Exists(Path.Combine(a, "neu.txt")) && view.Current?.Entry.Name == "neu.txt");
            Assert.False(System.IO.File.Exists(Path.Combine(a, "bericht.txt")));
            // aufgezeichnet im Journal des Einstellungsordners (die gescheiterten Versuche nicht)
            var step = Assert.Single(Assert.Single(new UndoJournal(env.SettingsDir).Recent()).Action.Steps);
            Assert.Equal(UndoStepKind.Renamed, step.Kind);
            Assert.Equal(Path.Combine(a, "bericht.txt"), step.From, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(Path.Combine(a, "neu.txt"), step.To, StringComparer.OrdinalIgnoreCase);

            // Esc bricht ab
            Press(w, Key.F2, PhysicalKey.F2);
            ed = WaitForOverlay<InlineRename>(w);
            Pump.Until(() => ed.Box.IsFocused);
            w.KeyTextInput("anders");
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Pump.Until(() => ListOf(w, "LeftPanel").IsFocused);
            Assert.True(System.IO.File.Exists(Path.Combine(a, "neu.txt")));
            Assert.False(System.IO.File.Exists(Path.Combine(a, "anders.txt")));
            w.Close();
        }

        // ---- Ziehen und Ablegen ----

        static void Drop(FileListControl list, IDataTransfer data, KeyModifiers mods)
        {
            var e = new DragEventArgs(DragDrop.DropEvent, data, list, new Point(20, list.Bounds.Height - 4), mods);
            list.RaiseEvent(e);
            Pump.Until(() => true);
        }

        [AvaloniaFact]
        public void DragBetweenPanels_EnqueuesCopy_ShiftMoves()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            string eins = File(a, "eins.txt", "1"), zwei = File(a, "zwei.txt", "2"), drei = File(a, "drei.txt", "3");
            var (w, rt) = Open(env, a, b);
            var right = ListOf(w, "RightPanel");

            // Ablegen = Kopieren, ohne Dialog, mit den Kopiervorgaben
            Drop(right, DragDropHandler.CreateData([eins]), KeyModifiers.None);
            Assert.Null(Overlays(w).Current);
            var copy = Assert.IsType<CopyJob>(WaitForJob(rt));
            Assert.Equal(b, copy.Request.TargetDir);
            WaitFinished(copy);
            Assert.True(System.IO.File.Exists(Path.Combine(b, "eins.txt")));
            Assert.True(System.IO.File.Exists(eins));

            // Umschalt = Verschieben
            Drop(right, DragDropHandler.CreateData([zwei]), KeyModifiers.Shift);
            var move = Assert.IsType<MoveJob>(WaitForJob(rt, 2));
            WaitFinished(move);
            Assert.True(System.IO.File.Exists(Path.Combine(b, "zwei.txt")));
            Assert.False(System.IO.File.Exists(zwei));

            // Alt (Verknüpfung erst in Stand 5) = Kopieren; Dateien wie aus einem anderen Programm (nur Dateiformat)
            var external = new DataTransfer();
            IStorageFile file = TopLevel.GetTopLevel(w)!.StorageProvider.TryGetFileFromPathAsync(drei).GetAwaiter().GetResult()!;
            external.Add(DataTransferItem.CreateFile(file));
            Drop(right, external, KeyModifiers.Alt);
            var alt = Assert.IsType<CopyJob>(WaitForJob(rt, 3));
            WaitFinished(alt);
            Assert.True(System.IO.File.Exists(Path.Combine(b, "drei.txt")));
            Assert.True(System.IO.File.Exists(drei));

            // nie in denselben Ordner
            Drop(ListOf(w, "LeftPanel"), DragDropHandler.CreateData([eins]), KeyModifiers.None);
            Pump.Until(() => MessageOf(w) == "Quelle und Ziel sind derselbe Ordner.");
            Assert.Equal(3, rt.Services.Queue!.Jobs.Count);
            // jedes Ablegen ist eine Aktion im Rückgängig-Journal
            Assert.Equal(new[] { UndoStepKind.Copied, UndoStepKind.Moved, UndoStepKind.Copied },
                new UndoJournal(env.SettingsDir).Recent().Reverse().Select(x => Assert.Single(x.Action.Steps).Kind));
            w.Close();
        }

        [AvaloniaFact]
        public void DragData_CarriesPathsForPanelsAndFilesForOtherPrograms()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            string odd = File(a, "a#b c%20ä.txt"), sub = env.Folder(Path.Combine("a", "unter"));
            var (w, rt) = Open(env, a, a);
            IStorageProvider sp = TopLevel.GetTopLevel(w)!.StorageProvider;

            // Dateiformat (für andere Programme): die Pfade kommen unverändert an, auch mit # und %
            var files = DragDropHandler.ResolveFilesAsync(sp, [(odd, false), (sub, true)]).GetAwaiter().GetResult();
            Assert.Equal(new[] { odd, sub }, files.Select(f => f.TryGetLocalPath()));
            var data = DragDropHandler.CreateData([odd, sub], files);
            Assert.Contains(DataFormat.File, data.Formats);
            Assert.Equal(new[] { odd, sub }, DragDropHandler.ReadPaths(data));

            // nur das Dateiformat (wie aus dem Explorer)
            var external = new DataTransfer();
            foreach (IStorageItem f in files) external.Add(DataTransferItem.CreateFile(f));
            Assert.Equal(new[] { odd, sub }, DragDropHandler.ReadPaths(external));
            w.Close();
        }
    }
}
