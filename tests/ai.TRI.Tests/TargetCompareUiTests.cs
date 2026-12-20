using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Aitri.Views;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Zielvergleich (Stand 8, Task 12, Spec 4.10): Quellen ↔ Ziel eines Jobs mit Zielen in der Vergleichsansicht des Hauptfensters, nur lesen
    /// (kein Angleichen), F5 auf der Zielseite = „Kopie holen“ mit <see cref="FetchDialog"/> (Vorgabe: Ordner des aktiven Panels, Einwände live) und
    /// einem Auftrag der Warteschlange; „_Vergleichen“ im Fenster der Jobs, gesperrt für verschlüsselte Ziele mit dem Weg „Wiederherstellen …“.
    /// Die Quelle ist ein Ersatz (der echte Kern hat eigene Tests in <c>CompareTests</c>).
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class TargetCompareUiTests : IDisposable
    {
        public TargetCompareUiTests() => L.Init("de");
        public void Dispose() => L.Init(L.Detect());

        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        /// <summary>Ersatz der Quelle: feste Zeilen, Einwand für Ordner in <see cref="Source"/>, Holen nach Drehbuch.</summary>
        internal sealed class FakeSource(string source) : ITargetCompareSource
        {
            public string Source { get; } = source;
            public string LeftTitle => Source;
            public string RightTitle => @"E:\Sicherung\aktuell";
            public readonly List<string> Fetches = [];
            /// <summary>Holen wartet, bis abgebrochen.</summary>
            public bool Hangs;
            /// <summary>Holen legt diese Datei im Zielordner ab.</summary>
            public string? Writes;
            /// <summary>Hinweise nach dem Laden (z. B. ein Name am Ziel mehrfach).</summary>
            public readonly List<string> Warns = [];
            public IReadOnlyList<string> Warnings => Warns;

            static FileEntry E(string name, long size, bool dir = false) => new() { Name = name, Size = size, Kind = dir ? EntryKind.Directory : EntryKind.File, ModifiedUtc = new DateTime(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc) };

            public Task<IReadOnlyList<CompareRow>> LoadAsync(IProgress<string>? progress, CancellationToken ct)
            {
                progress?.Report("Lese Ziel …");
                CompareRow[] kids =
                [
                    new(CompareState.RightOnly, null, "Docs/alt.txt", null, E("alt.txt", 4), false, null, []),
                    new(CompareState.Different, "Docs/b.txt", "Docs/b.txt", E("b.txt", 1), E("b.txt", 2), false, null, []),
                    new(CompareState.Equal, "Docs/gleich.txt", "Docs/gleich.txt", E("gleich.txt", 1), E("gleich.txt", 1), false, null, []),
                    new(CompareState.LeftOnly, "Docs/neu.txt", null, E("neu.txt", 3), null, false, null, []),
                ];
                IReadOnlyList<CompareRow> rows = [new CompareRow(CompareState.Equal, "Docs", "Docs", E("Docs", 0, true), E("Docs", 0, true), true, null, kids)];
                return Task.FromResult(rows);
            }

            public string? FetchProblem(string localDir) =>
                localDir.StartsWith(Source, StringComparison.OrdinalIgnoreCase) ? "Der Ordner liegt in der Quelle „" + Source + "“." : null;

            public async Task<int> FetchAsync(string baseRel, IReadOnlyList<string> rels, string localDir, IProgress<JobRunProgress>? progress, CancellationToken ct)
            {
                lock (Fetches) Fetches.Add(baseRel + "|" + string.Join(",", rels) + "|" + localDir);
                progress?.Report(new JobRunProgress(RightTitle, 1, 1, "Hole Dateien vom Ziel …", 1, 4, null, false));
                if (Hangs) await Task.Delay(Timeout.Infinite, ct);
                if (Writes != null) await File.WriteAllTextAsync(Path.Combine(localDir, Writes), "vom Ziel", ct);
                return 1;
            }
        }

        sealed record Ui(MainWindow W, AppRuntime Rt, string Left, string Right, FakeSource Source);

        static Ui Open(TestEnv env)
        {
            string left = env.Folder("Links", "x.txt"), right = env.Folder("Rechts", "y.txt");
            string source = env.Folder("Quelle", "q.txt");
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
            return new Ui(w, rt, left, right, new FakeSource(source));
        }

        static CompareView Show(Ui ui)
        {
            ui.W.ShowCompareTarget(ui.Source);
            CompareView v = ui.W.FindControl<CompareView>("Compare")!;
            Pump.Until(() => v.List is { IsRunning: false });
            return v;
        }

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
        {
            w.KeyPress(key, mods, physical, null);
            w.KeyRelease(key, mods, physical, null);
            Pump.Until(() => true);
        }

        /// <summary>Klappt „Docs“ auf und wählt die Zeile mit <paramref name="rel"/> (links oder rechts).</summary>
        static void SelectRow(Ui ui, CompareView v, string rel)
        {
            Press(ui.W, Key.Right, PhysicalKey.ArrowRight);
            int i = v.List!.Lines.ToList().FindIndex(l => (l.Row.Right ?? l.Row.Left) == rel);
            Assert.True(i > 0, string.Join(", ", v.List.Lines.Select(l => l.Row.Right ?? l.Row.Left)));
            for (int k = 0; k < i; k++) Press(ui.W, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(i, v.SelectedIndex);
        }

        static FetchDialog? FetchDialogOf(Window w) => w.OwnedWindows.OfType<FetchDialog>().FirstOrDefault(d => d.IsVisible);

        static FetchDialog WaitFetchDialog(Window w)
        {
            FetchDialog? d = null;
            try { Pump.Until(() => (d = FetchDialogOf(w)) != null); }
            catch (TimeoutException)
            {
                Task f = w.FindControl<CompareView>("Compare")!.FetchCompletion;
                throw new Xunit.Sdk.XunitException("kein FetchDialog; Fenster: " + string.Join(", ", w.OwnedWindows.Select(x => x.GetType().Name + (x.IsVisible ? "" : " (zu)")))
                    + "; Kopie holen: " + f.Status + " " + f.Exception);
            }
            Pump.Until(() => !d!.Checking);
            return d!;
        }

        [AvaloniaFact]
        public void CompareView_Target_ReadOnly_Title_NoSync()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            CompareView v = Show(ui);

            Assert.Equal($"Vergleich {ui.Source.Source} ↔ {ui.Source.RightTitle} (nur lesen)", v.TitleText);
            Assert.Equal("Quelle", v.SideHeader(Side.Left).Text);
            Assert.Equal("Ziel", v.SideHeader(Side.Right).Text);
            Assert.StartsWith("Nur lesen", v.HintText);
            Assert.Contains("Kopie holen", v.HintText);
            Assert.DoesNotContain("angleichen", v.HintText);
            Assert.Same(ui.Source, v.TargetSource);
            Assert.Equal(3, v.List!.Differences);   // nur Quelle, nur Ziel, verschieden – „gleich“ ist kein Unterschied

            // Angleichen ist aus: keine Aktion in den Zeilen, Leertaste, Strg+T, Strg+Eingabe und Strg+Z tun nichts
            SelectRow(ui, v, "Docs/b.txt");
            Assert.Equal("", v.RowText(v.SelectedIndex).Split(" | ")[7]);   // Spalte „Aktion“ leer
            Press(ui.W, Key.Space, PhysicalKey.Space);
            Press(ui.W, Key.T, PhysicalKey.T, RawInputModifiers.Control);
            Press(ui.W, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
            Press(ui.W, Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
            Assert.Null(v.LastSync);
            Assert.False(v.SyncRunning);
            Assert.Equal(SyncTemplate.BothComplete, v.Template);
            Assert.Null(ui.W.FindControl<OverlayHost>("Overlays")!.Current);
            Assert.DoesNotContain(ui.Rt.Services.Queue!.Jobs, j => j is SyncJob);
            for (int i = 0; i < v.List.Lines.Count; i++) Assert.Equal("", v.RowText(i).Split(" | ")[7]);

            // Esc schließt; ein Ordnervergleich danach ist wieder einer mit Angleichen
            Press(ui.W, Key.Escape, PhysicalKey.Escape);
            Assert.False(v.IsVisible);
            Assert.Null(v.TargetSource);
            ui.W.ShowCompare(ui.Left, ui.Right, new CompareOptions(true, false, false, false, []));
            Pump.Until(() => v.List is { IsRunning: false });
            Assert.StartsWith("Vergleich " + ui.Left, v.TitleText);
            Assert.Equal("Links", v.SideHeader(Side.Left).Text);
            Assert.Contains("angleichen", v.HintText);
        }

        [AvaloniaFact]
        public void CompareView_Target_F5_RightSelection_OpensFetchDialog_DefaultActivePanel()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            CompareView v = Show(ui);
            SelectRow(ui, v, "Docs/alt.txt");
            Press(ui.W, Key.Tab, PhysicalKey.Tab);
            Assert.Equal(Side.Right, v.ActiveSide);

            Press(ui.W, Key.F5, PhysicalKey.F5);
            FetchDialog d = WaitFetchDialog(ui.W);
            Assert.Equal(ui.Left, d.Parts.Folder.Text);              // Ordner des aktiven Panels
            Assert.Equal("Der Ordner passt.", d.Parts.Message.Text);
            Assert.True(d.Parts.Ok.IsEnabled);
            Assert.Contains("alt.txt", d.GetLogicalText());
            Click(d.Parts.Cancel);
            Pump.Until(() => !d.IsVisible);
            Pump.Until(() => v.FetchCompletion.IsCompleted);
            Assert.Empty(ui.Source.Fetches);
            Assert.DoesNotContain(ui.Rt.Services.Queue!.Jobs, j => j is FetchQueueJob);
        }

        /// <summary>0.8.1 (Review T12 M1): Hinweise des Kerns nach dem Laden (z. B. ein Name am Ziel mehrfach) gehen nicht verloren – Meldung.</summary>
        [AvaloniaFact]
        public void CompareView_Target_Warnings_Shown()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            ui.Source.Warns.Add("Am Ziel gibt es diesen Namen mehrfach: Docs/A.txt");
            Show(ui);
            Pump.Until(() => (ui.W.FindControl<TextBlock>("MessageText")!.Text ?? "").Contains("mehrfach"));
        }

        /// <summary>
        /// 0.8.1 (Review T12 M6): Ist „In anderes Panel kopieren“ (file.copy) zusätzlich auf Strg+C gelegt, bleibt Strg+C im Zielvergleich das
        /// Kopieren der Ansicht – nur F5 und die übrigen Tasten von file.copy holen eine Kopie.
        /// </summary>
        [AvaloniaFact]
        public void CompareView_Target_FetchKeyBoundToOwnChord_ViewKeepsIt()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            ui.W.Keys.Set("file.copy", new[] { KeyChord.Parse("F5"), KeyChord.Parse("Ctrl+C"), KeyChord.Parse("Ctrl+Shift+K") });
            CompareView v = Show(ui);
            SelectRow(ui, v, "Docs/alt.txt");
            Press(ui.W, Key.Tab, PhysicalKey.Tab);

            Press(ui.W, Key.C, PhysicalKey.C, RawInputModifiers.Control);
            Pump.Until(() => v.FetchCompletion.IsCompleted);
            Assert.Null(FetchDialogOf(ui.W));

            Press(ui.W, Key.K, PhysicalKey.K, RawInputModifiers.Control | RawInputModifiers.Shift);
            FetchDialog d = WaitFetchDialog(ui.W);
            Click(d.Parts.Cancel);
            Pump.Until(() => !d.IsVisible);
            Pump.Until(() => v.FetchCompletion.IsCompleted);
        }

        [AvaloniaFact]
        public void F5_LeftSide_DoesNothing()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            CompareView v = Show(ui);
            SelectRow(ui, v, "Docs/b.txt");
            Assert.Equal(Side.Left, v.ActiveSide);

            Press(ui.W, Key.F5, PhysicalKey.F5);
            Pump.Until(() => v.FetchCompletion.IsCompleted);
            Assert.Null(FetchDialogOf(ui.W));
            Assert.Empty(ui.Source.Fetches);
            Assert.DoesNotContain(ui.Rt.Services.Queue!.Jobs, j => j is FetchQueueJob);
            Assert.True(v.IsVisible);
        }

        [AvaloniaFact]
        public void Fetch_IntoSource_RefusedWithReason()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            CompareView v = Show(ui);
            SelectRow(ui, v, "Docs/alt.txt");
            Press(ui.W, Key.Tab, PhysicalKey.Tab);
            Press(ui.W, Key.F5, PhysicalKey.F5);
            FetchDialog d = WaitFetchDialog(ui.W);

            d.Parts.Folder.Text = Path.Combine(ui.Source.Source, "zurueck");
            Pump.Until(() => !d.Checking);
            Assert.Contains("liegt in der Quelle", d.Parts.Message.Text);
            Assert.False(d.Parts.Ok.IsEnabled);
            Click(d.Parts.Ok);   // gesperrt: nichts geschieht
            Pump.Until(() => true);
            Assert.True(d.IsVisible);

            // leer: auch ein Einwand
            d.Parts.Folder.Text = "";
            Pump.Until(() => !d.Checking);
            Assert.Equal("Bitte einen Zielordner wählen.", d.Parts.Message.Text);
            Assert.False(d.Parts.Ok.IsEnabled);
            Click(d.Parts.Cancel);
            Pump.Until(() => v.FetchCompletion.IsCompleted);
            Assert.Empty(ui.Source.Fetches);
        }

        [AvaloniaFact]
        public void Fetch_RunsAsQueueJob_ProgressAndCancel()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            ui.Source.Hangs = true;
            CompareView v = Show(ui);
            SelectRow(ui, v, "Docs/alt.txt");
            Press(ui.W, Key.Tab, PhysicalKey.Tab);
            Press(ui.W, Key.F5, PhysicalKey.F5);
            FetchDialog d = WaitFetchDialog(ui.W);
            string holen = Path.Combine(env.Data, "Holen");
            d.Parts.Folder.Text = holen;
            Pump.Until(() => !d.Checking && d.Parts.Ok.IsEnabled);
            Click(d.Parts.Ok);
            Pump.Until(() => !d.IsVisible);

            JobQueue queue = ui.Rt.Services.Queue!;
            FetchQueueJob? job = null;
            Pump.Until(() => (job = queue.Jobs.OfType<FetchQueueJob>().FirstOrDefault()) != null);
            Pump.Until(() => job!.Progress.CurrentFile == "Hole Dateien vom Ziel …");
            Assert.Equal(JobState.Running, job!.State);
            Assert.Equal(holen, job.Dir);
            Assert.Equal(["Docs|alt.txt|" + holen], ui.Source.Fetches);
            Assert.Contains("Docs/alt.txt", job.Title);

            queue.Cancel(job);
            Pump.Until(() => job.IsFinished && v.FetchJobsDone.IsCompleted);
            Assert.Equal(JobState.Cancelled, job.State);
            Assert.Null(job.Files);
            Assert.Contains("abgebrochen", job.ResultText);
        }

        // Review I1: ein laufender Auftrag „Kopie holen“ (langsames Ziel) sperrt F5 nicht – die nächste Zeile lässt sich gleich holen
        [AvaloniaFact]
        public void Fetch_TwoInARow_SecondWhileFirstRunning()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            ui.Source.Hangs = true;
            CompareView v = Show(ui);
            SelectRow(ui, v, "Docs/alt.txt");
            Press(ui.W, Key.Tab, PhysicalKey.Tab);
            JobQueue queue = ui.Rt.Services.Queue!;

            Press(ui.W, Key.F5, PhysicalKey.F5);
            FetchDialog first = WaitFetchDialog(ui.W);
            Click(first.Parts.Ok);
            Pump.Until(() => !first.IsVisible && v.FetchCompletion.IsCompleted);
            FetchQueueJob? one = null;
            Pump.Until(() => (one = queue.Jobs.OfType<FetchQueueJob>().FirstOrDefault()) is { State: JobState.Running });

            // die nächste Zeile, während der erste Auftrag noch läuft
            Press(ui.W, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal("Docs/b.txt", v.List!.Lines[v.SelectedIndex].Row.Right);
            Press(ui.W, Key.F5, PhysicalKey.F5);
            FetchDialog second = WaitFetchDialog(ui.W);
            Assert.NotSame(first, second);
            Click(second.Parts.Ok);
            Pump.Until(() => !second.IsVisible && v.FetchCompletion.IsCompleted);
            Pump.Until(() => queue.Jobs.OfType<FetchQueueJob>().Count() == 2);
            FetchQueueJob two = queue.Jobs.OfType<FetchQueueJob>().Single(j => !ReferenceEquals(j, one));
            Assert.Contains("Docs/b.txt", two.Title);
            Assert.False(one!.IsFinished);

            queue.Cancel(two);
            queue.Cancel(one);
            Pump.Until(() => one.IsFinished && two.IsFinished && v.FetchJobsDone.IsCompleted);
            Assert.Equal(JobState.Cancelled, one.State);
        }

        [AvaloniaFact]
        public void Fetch_Done_ActivePanelReloaded()
        {
            using var env = new TestEnv();
            Ui ui = Open(env);
            ui.Source.Writes = "alt.txt";
            CompareView v = Show(ui);
            SelectRow(ui, v, "Docs/alt.txt");
            Press(ui.W, Key.Tab, PhysicalKey.Tab);
            Press(ui.W, Key.F5, PhysicalKey.F5);
            FetchDialog d = WaitFetchDialog(ui.W);
            Click(d.Parts.Ok);
            Pump.Until(() => !d.IsVisible);
            Pump.Until(() => v.FetchCompletion.IsCompleted && ui.Rt.Services.Queue!.Jobs.OfType<FetchQueueJob>().Any());
            Pump.Until(() => v.FetchJobsDone.IsCompleted);
            FetchQueueJob job = ui.Rt.Services.Queue!.Jobs.OfType<FetchQueueJob>().Single();
            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(1, job.Files);
            Assert.Contains("Kopie geholt: 1 Dateien", job.ResultText);
            // das Panel mit dem Zielordner (links, aktiv) liest neu und zeigt die geholte Datei
            Pump.Until(() => ui.Rt.Ws.Left.Active.View.Visible.Any(i => !i.IsParent && i.Entry.Name == "alt.txt"));
        }

        // ---------- Fenster der Jobs ----------

        [AvaloniaFact]
        public void Window_Compare_DisabledForEncrypted_Reason()
        {
            using var host = new FakeTargetJobHost(BackupJobDefinition.Art);
            var j = new BackupJobDefinition { Name = "Nur verschlüsselt", SecretStamp = BackupJobDefinition.NewSecretStamp(), Sources = [new JobSource { Path = Path.Combine(host.Root, "Quelle"), Name = "Quelle" }] };
            j.Targets.Add(new JobTarget { Name = "Tresor", Path = Path.Combine(host.Root, "Tresor"), Store = TargetStore.Encrypted });
            host.Jobs.Save(j, null);
            var w = new TargetJobWindow(host);
            w.Show();
            Pump.Until(() => !w.Loading && w.Rows.Count == 1);
            Assert.Equal("_Vergleichen", w.CompareButton.Content);
            Assert.False(w.CompareButton.IsEnabled);
            string tip = ToolTip.GetTip(w.CompareButton) as string ?? "";
            Assert.StartsWith("Verschlüsselte Ziele lassen sich nicht vergleichen", tip);
            Assert.Contains("Wiederherstellen", tip);
            Assert.Equal(tip, Avalonia.Automation.AutomationProperties.GetHelpText(w.CompareButton));

            // auch auf anderem Weg: abgelehnt, bevor der Host etwas liest
            Task t = w.CompareAsync(j.Targets[0].Id);
            Pump.Until(() => t.IsCompleted);
            Assert.StartsWith("Verschlüsselte Ziele", w.Parts.Status.Text);
            Assert.DoesNotContain(host.Calls, c => c.StartsWith("compare:"));
            Assert.Empty(host.Opened);

            // ein Zeitreise-Ziel dazu: vergleichbar, öffnet die Ansicht
            var src = new FakeSource(Path.Combine(host.Root, "Quelle"));
            host.Compare = (_, _) => src;
            BackupJobDefinition stored = host.LoadBackup(j.Name);
            stored.Targets.Add(new JobTarget { Name = "Platte", Path = Path.Combine(host.Root, "Platte") });
            host.Jobs.Save(stored, stored.Name);
            Task reload = w.ReloadAsync();
            Pump.Until(() => reload.IsCompleted && !w.Loading);
            Assert.True(w.CompareButton.IsEnabled);
            t = w.CompareAsync(stored.Targets[1].Id);
            Pump.Until(() => t.IsCompleted);
            Assert.Same(src, Assert.Single(host.Opened));
            Assert.Contains("compare:Nur verschlüsselt:Platte", host.Calls);
            w.Close();
        }

        /// <summary>0.8.1 (Review T12 M2): Fenster und Sicherungskern sagen mit denselben Worten, warum verschlüsselte Ziele nicht verglichen werden.</summary>
        [Fact]
        public void CompareEncryptedText_SameAsCore_BothLanguages()
        {
            if (!OperatingSystem.IsWindows()) return;
            foreach (string lang in new[] { "de", "en" })
            {
                L.Init(lang);
                Assert.Equal(Aitri.Resilienz.TargetCompareSource.EncryptedText, TargetJobTexts.CompareEncrypted);
            }
        }

        /// <summary>
        /// 0.8.1 (Review T12 M3, M4): ein Job mit mehreren Zielen – der Knopf öffnet das Menü „Welches Ziel vergleichen?“: das verschlüsselte Ziel
        /// gesperrt mit Grund, das vergleichbare wählbar; ein „_“ im Namen bleibt ein Unterstrich (keine Zugriffstaste).
        /// </summary>
        [AvaloniaFact]
        public void Window_Compare_SeveralTargets_MenuEncryptedDisabled()
        {
            using var host = new FakeTargetJobHost(BackupJobDefinition.Art);
            var j = new BackupJobDefinition { Name = "Zwei", SecretStamp = BackupJobDefinition.NewSecretStamp(), Sources = [new JobSource { Path = Path.Combine(host.Root, "Quelle"), Name = "Quelle" }] };
            j.Targets.Add(new JobTarget { Name = "Tresor_A", Path = Path.Combine(host.Root, "Tresor"), Store = TargetStore.Encrypted });
            j.Targets.Add(new JobTarget { Name = "Platte_B", Path = Path.Combine(host.Root, "Platte") });
            host.Jobs.Save(j, null);
            var src = new FakeSource(Path.Combine(host.Root, "Quelle"));
            host.Compare = (_, _) => src;
            var w = new TargetJobWindow(host);
            w.Show();
            Pump.Until(() => !w.Loading && w.Rows.Count == 1);
            w.Parts.List.SelectedIndex = 0;
            Pump.Until(() => w.CompareButton.IsEnabled);
            Click(w.CompareButton);
            Pump.Until(() => w.CompareMenu is { IsOpen: true });
            List<MenuItem> items = w.CompareMenu!.Items.Cast<MenuItem>().ToList();
            Assert.Equal(2, items.Count);
            Assert.False(items[0].IsEnabled);
            Assert.StartsWith("Tresor__A – Verschlüsselte Ziele lassen sich nicht vergleichen", items[0].Header as string);
            Assert.True(items[1].IsEnabled);
            Assert.Equal("Platte__B", items[1].Header);
            items[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump.Until(() => host.Opened.Count == 1);
            Assert.Same(src, host.Opened[0]);
            Assert.Contains("compare:Zwei:Platte_B", host.Calls);
            w.CompareMenu.Close();
            w.Close();
        }

        [AvaloniaFact]
        public void Window_Mirror_HasCompare()
        {
            using var host = new FakeTargetJobHost();
            host.Save("Spiegel", Path.Combine(host.Root, "Ziel"));
            var src = new FakeSource(Path.Combine(host.Root, "Quelle"));
            host.Compare = (_, _) => src;
            var w = new TargetJobWindow(host);
            w.Show();
            Pump.Until(() => !w.Loading && w.Rows.Count == 1);
            Assert.True(w.CompareButton.IsEnabled);
            Click(w.CompareButton);
            Pump.Until(() => host.Opened.Count == 1);
            Assert.Same(src, host.Opened[0]);
            w.Close();
        }

        // ---------- Host (ai.TRI über den Sicherungskern) ----------

        [AvaloniaFact]
        public void Source_Encrypted_NotOffered()
        {
            using var env = new TestEnv();
            AppRuntime rt = env.Start();
            MainWindow main = App.CreateMainWindow(rt);
            main.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            ITargetJobHost host = main.Host.TargetJobHostFor(BackupJobDefinition.Art)!;
            var j = new BackupJobDefinition { Name = "Tresor-Job", SecretStamp = BackupJobDefinition.NewSecretStamp(), Sources = [new JobSource { Path = env.Folder("Q"), Name = "Q" }] };
            j.Targets.Add(new JobTarget { Name = "Tresor", Path = Path.Combine(env.Data, "Tresor"), Store = TargetStore.Encrypted });
            host.Jobs.Save(j, null);

            ITargetCompareSource? s = host.CompareSource(j, j.Targets[0], out string? why);
            Assert.Null(s);
            Assert.NotNull(why);
            Assert.StartsWith("Verschlüsselte Ziele lassen sich nicht vergleichen", why);
            Assert.Contains("Wiederherstellen", why);
            Assert.False(Directory.Exists(Path.Combine(env.Data, "Tresor")));   // nichts angefasst

            // ein entferntes Ziel: auch keine Quelle, mit Grund
            var gone = new JobTarget { Name = "Weg", Path = Path.Combine(env.Data, "Weg") };
            Assert.Null(host.CompareSource(j, gone, out why));
            Assert.Equal("Das Ziel gibt es nicht mehr.", why);
        }
    }

    static class LogicalText
    {
        /// <summary>Alle Texte (TextBlock) eines Fensters, mit Zeilenumbruch verbunden.</summary>
        public static string GetLogicalText(this Window w) =>
            string.Join("\n", Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(w).OfType<TextBlock>().Select(t => t.Text ?? ""));
    }
}
