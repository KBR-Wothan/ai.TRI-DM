using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Testing;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Infobereich-Betrieb (Konzept 5.1): eine Instanz je Einstellungsort (tray.lock), Symbol nach dem Zustand der Läufe, Menü „Jetzt abarbeiten“,
    /// „Belegeingang öffnen“, „Beenden“, eigene kleine Meldung nach Läufen, die etwas zu melden haben. Einstellungsorte nur in Temp-Ordnern; Läufe
    /// über <see cref="FakeJobRunner"/>; gestartete Prozesse nur aufgezeichnet (nie ein echter Prozess, nie ein echter Infobereich-Prozess).
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class TrayTests : IDisposable
    {
        readonly TestEnv _env = new();
        readonly List<IReadOnlyList<string>> _started = new();
        readonly List<TrayHost> _trays = new();
        JobHost? _host;

        public void Dispose()
        {
            foreach (TrayHost t in _trays) t.Dispose();
            _env.Dispose();
        }

        JobStore Store() => new(new SettingsPlace(_env.SettingsDir, true, true, null));

        JobStore WithJobs(params string[] names)
        {
            JobStore store = Store();
            foreach (string n in names) store.Save(new InboxJob { Name = n, InputDir = _env.Folder(n + " Eingang"), ArchiveRoot = _env.Folder(n + " Archiv") }, null);
            return store;
        }

        IReadOnlyList<IReadOnlyList<string>> Started { get { lock (_started) return _started.ToList(); } }

        /// <summary>Startet einen Infobereich wie <c>--tray</c>, mit dem Host <see cref="_host"/> und einem Starter, der nur aufzeichnet.</summary>
        TrayHost Start(JobStore store, IJobRunner runner, IDisposable? instance = null)
        {
            _host = new JobHost(store, [runner]);
            var tray = new TrayHost(store, _host, _env.SettingsDir, SystemClock.Instance, args => { lock (_started) _started.Add(args.ToList()); }, instance);
            _trays.Add(tray);
            tray.Start(atLogon: false);
            Pump.Until(() => tray.Loaded);
            return tray;
        }

        /// <summary>Ein Lauf wie vom Zeitplaner (ohne Fenster) – das Ergebnis kommt über die Ereignisse des Hosts.</summary>
        Task<RunResult> Scheduled(string job) => _host!.RunAsync(job, RunReason.Schedule, CancellationToken.None);

        static void Click(Button b)
        {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => true);
        }

        /// <summary>Der Lauf schreibt seinen Zustand wie der echte (Notice, Notified, Pending, Ergebnis) und liefert ein Ergebnis mit Protokoll.</summary>
        static void Writes(FakeJobRunner runner, string jobDir, Func<(RunOutcome Outcome, int Pending, string Notice)> next)
        {
            runner.OnRun = _ =>
            {
                var (o, p, n) = next();
                JobStatus.Update(jobDir, s =>
                {
                    s.LastRunUtc = DateTime.UtcNow;
                    s.LastOutcome = o.ToString();
                    s.LastSummary = "Zusammenfassung " + o;
                    s.Pending = p;
                    if (n != s.Notice || n.Length == 0) s.Notified = n.Length == 0;
                    s.Notice = n;
                });
            };
            runner.Result = (_, _) => new RunResult(next().Outcome, 0, 0, 0, 0, 0, 0, 0, 0m, "Zusammenfassung " + next().Outcome,
                Path.Combine(jobDir, RunLog.FolderName, "lauf.csv"));
        }

        // ---------- Suchindex ----------

        /// <summary>
        /// Konzept 5.2/8: der Infobereich-Prozess (<c>--tray</c>) pflegt den Suchindex nicht – er legt keinen SearchHost an und hält keine
        /// Schreibsperre; was er ablegt, holt der Abgleich beim nächsten Fensterstart nach. Belegt über die Bedingung, nicht über eine Wartezeit:
        /// ein Hauptfenster, das neben dem laufenden Infobereich startet, wird Schreiber (hielte der Infobereich die Sperre, läse es nur).
        /// </summary>
        [AvaloniaFact]
        public void Host_TrayProcess_NoIndex()
        {
            string indexDir = Path.Combine(_env.SettingsDir, IndexPlace.FolderName);
            AppRuntime? main = null;
            int exit = TrayMode.Run(_env.ExeDir, ["--tray"], start =>
            {
                Assert.False(Directory.Exists(indexDir));   // die Laufzeit des Infobereichs steht, ohne Index
                main = _env.Start(new FakePlatform());
                IIndexControl control = Assert.IsAssignableFrom<IIndexControl>(main.Services.IndexControl);
                Pump.Until(() => control.Ready);
                Assert.True(control.IsWriter);
                Assert.Null(control.Failure);
                return 0;
            });
            Assert.Equal(0, exit);
            Assert.NotNull(main);
            Assert.True(File.Exists(Path.Combine(indexDir, "index.db")));
            Assert.NotNull(main!.Services.Index);
        }

        // ---------- eine Instanz ----------

        [AvaloniaFact]
        public void Tray_SecondInstance_ExitsImmediately()
        {
            Directory.CreateDirectory(_env.SettingsDir);
            IDisposable first = TrayHost.TryAcquireInstance(_env.SettingsDir)!;
            Assert.NotNull(first);
            Assert.True(File.Exists(Path.Combine(_env.SettingsDir, "tray.lock")));
            Assert.Null(TrayHost.TryAcquireInstance(_env.SettingsDir));

            // der Einstieg von --tray: läuft schon einer für diesen Einstellungsort, endet der zweite sofort mit 0 – ohne Oberfläche
            bool ui = false;
            var sw = Stopwatch.StartNew();
            int exit = TrayMode.Run(_env.ExeDir, ["--tray", "--autostart"], _ => { ui = true; return 5; });
            Assert.Equal(0, exit);
            Assert.False(ui);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), sw.Elapsed.ToString());
            Assert.Equal(2, TrayMode.Run(_env.ExeDir, ["--tray", "--unbekannt"], _ => { ui = true; return 5; }));   // falscher Aufruf
            Assert.False(ui);

            // ein laufender Infobereich hält die Sperre bis zum Beenden; danach ist sie frei
            first.Dispose();
            TrayHost tray = Start(WithJobs("Belege"), new FakeJobRunner(), TrayHost.TryAcquireInstance(_env.SettingsDir));
            Assert.Null(TrayHost.TryAcquireInstance(_env.SettingsDir));
            bool exited = false;
            tray.Exited += () => exited = true;
            tray.Exit();
            Pump.Until(() => exited);
            using IDisposable? again = TrayHost.TryAcquireInstance(_env.SettingsDir);
            Assert.NotNull(again);
        }

        // ---------- Symbol ----------

        [AvaloniaFact]
        public void Tray_IconFollowsHostState()
        {
            JobStore store = WithJobs("Belege");
            string dir = store.DirOf("Belege");
            (RunOutcome Outcome, int Pending, string Notice) next = (RunOutcome.DoneWithErrors, 0, "1 Fehler");
            var runner = new FakeJobRunner { Hold = true };
            Writes(runner, dir, () => next);
            TrayHost tray = Start(store, runner);
            var states = new List<TrayState>();
            tray.StateChanged += () => states.Add(tray.State);
            Assert.Equal(TrayState.Idle, tray.State);
            Assert.Same(tray.IconOf(TrayState.Idle), tray.Icon.Icon);
            Assert.True(tray.Icon.IsVisible);

            // läuft → mit Fehlern
            Task<RunResult> run = Scheduled("Belege");
            Pump.Until(() => tray.State == TrayState.Running);
            Assert.Same(tray.IconOf(TrayState.Running), tray.Icon.Icon);
            runner.Release();
            Pump.Until(() => tray.State == TrayState.Error);
            Assert.Same(tray.IconOf(TrayState.Error), tray.Icon.Icon);
            Assert.Contains("Belege: Zusammenfassung DoneWithErrors", tray.Icon.ToolTipText);
            Assert.True(tray.Icon.ToolTipText!.Length < 128);   // Grenze des Infobereichs unter Windows

            // Benennung entfiel, Belege warten
            next = (RunOutcome.KiSkipped, 2, "Zustimmung fehlt – Belege warten im Transferordner");
            run = Scheduled("Belege");
            runner.Release();
            Pump.Until(() => run.IsCompleted && tray.State == TrayState.Waiting);
            Assert.Same(tray.IconOf(TrayState.Waiting), tray.Icon.Icon);

            // alles erledigt: ruhend
            next = (RunOutcome.Done, 0, "");
            run = Scheduled("Belege");
            runner.Release();
            Pump.Until(() => run.IsCompleted && tray.State == TrayState.Idle);
            Assert.Same(tray.IconOf(TrayState.Idle), tray.Icon.Icon);

            // „läuft schon“ (die Laufsperre hält ein anderer; der Zeitplaner versucht es jede Minute): kein Aufblinken, keine Meldung
            tray.Notification?.Close();
            Pump.Until(() => tray.Notification == null);
            states.Clear();
            runner.Hold = false;
            runner.OnRun = null;
            runner.Result = (j, _) => new RunResult(RunOutcome.Busy, 0, 0, 0, 0, 0, 0, 0, 0m, "Der Job läuft gerade – dieser Lauf entfällt.", null);
            for (int i = 0; i < 3; i++)
            {
                run = Scheduled("Belege");
                Pump.Until(() => run.IsCompleted && tray.NoticeChecks.IsCompleted);
            }
            var quiet = Stopwatch.StartNew();
            Pump.Until(() => quiet.Elapsed > TrayHost.RunningDelay + TimeSpan.FromMilliseconds(300));
            Assert.DoesNotContain(TrayState.Running, states);
            Assert.Equal(TrayState.Idle, tray.State);
            Assert.Null(tray.Notification);
        }

        // ---------- Aufgaben (Stufe B) ----------

        /// <summary>
        /// Überfällige Aufgaben in den Belegdaten des Einstellungsorts: Symbol „Belege warten“, der Tooltip nennt sie, eine Meldung kommt einmal
        /// (nicht bei jedem Neulesen); erledigt, ist das Symbol wieder ruhend.
        /// </summary>
        [AvaloniaFact]
        public void Tray_DueTasks_WaitingTooltipNoticeOnce()
        {
            JobStore store = WithJobs("Belege");
            var docs = new DocStore(store.SettingsDir);
            long id = docs.AddTask("Rechnung überweisen", DateOnly.FromDateTime(DateTime.Today).AddDays(-1));
            TrayHost tray = Start(store, new FakeJobRunner());
            Pump.Until(() => tray.State == TrayState.Waiting);
            Assert.Contains(L.T("1 Aufgabe überfällig"), tray.Icon.ToolTipText);
            Pump.Until(() => tray.Notification is { IsVisible: true });
            Assert.Equal([TrayHost.TasksNoticeName + ": " + L.T("1 Aufgabe überfällig")], tray.Notification!.Lines);
            tray.Notification.Close();
            Pump.Until(() => tray.Notification == null);
            tray.Refresh();
            Pump.Until(() => true);
            Assert.Null(tray.Notification);

            docs.SetState(id, TaskState.Done);
            tray.Refresh();
            Pump.Until(() => tray.State == TrayState.Idle);
            Assert.DoesNotContain(L.T("überfällig"), tray.Icon.ToolTipText);
        }

        // ---------- Menü ----------

        [AvaloniaFact]
        public void Tray_MenuRunNow_StartsRun()
        {
            JobStore store = WithJobs("Belege");
            var runner = new FakeJobRunner();
            TrayHost tray = Start(store, runner);
            List<NativeMenuItem> items = tray.Icon.Menu!.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator).ToList();
            Assert.Equal([L.T("Jetzt abarbeiten"), L.T("Belegeingang öffnen"), L.T("Aufgaben öffnen"), L.T("Beenden")], items.Select(i => i.Header));

            // ein Job: „Jetzt abarbeiten“ startet ihn direkt (von Hand – die Meldung sagt das Ergebnis)
            Assert.Null(items[0].Menu);
            items[0].Command!.Execute(null);
            Pump.Until(() => runner.Calls.Count == 1);
            Assert.Equal(("Belege", RunReason.Manual), runner.Calls[0]);
            Pump.Until(() => tray.Notification is { IsVisible: true });
            Assert.Equal(["Belege: Testlauf: Belege"], tray.Notification!.Lines);

            // „Belegeingang öffnen“ mit einem Job: ai.TRI.exe --inbox "<Job>"
            items[1].Command!.Execute(null);
            Pump.Until(() => Started.Count == 1);
            Assert.Equal(["--inbox", "Belege"], Started[0]);

            // mehrere Jobs: Untermenü je Job
            store.Save(new InboxJob { Name = "Andere", InputDir = _env.Folder("Andere Eingang"), ArchiveRoot = _env.Folder("Andere Archiv") }, null);
            tray.Refresh();
            Pump.Until(() => tray.JobNames.Count == 2);
            items = tray.Icon.Menu!.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator).ToList();
            Assert.Equal(L.T("Jetzt abarbeiten"), items[0].Header);
            List<NativeMenuItem> sub = items[0].Menu!.Items.OfType<NativeMenuItem>().ToList();
            Assert.Equal(["Andere", "Belege"], sub.Select(i => i.Header));
            sub[0].Command!.Execute(null);
            Pump.Until(() => runner.Calls.Count == 2);
            Assert.Equal(("Andere", RunReason.Manual), runner.Calls[1]);

            // „Belegeingang öffnen“ mit mehreren Jobs: das Fenster lässt wählen
            items[1].Command!.Execute(null);
            Pump.Until(() => Started.Count == 2);
            Assert.Equal(["--inbox"], Started[1]);

            // „Aufgaben öffnen“: ai.TRI.exe --tasks
            items[2].Command!.Execute(null);
            Pump.Until(() => Started.Count == 3);
            Assert.Equal(["--tasks"], Started[2]);

            // „Beenden“: Symbol weg, der Prozess endet (Exited)
            bool exited = false;
            tray.Exited += () => exited = true;
            items[3].Command!.Execute(null);
            Pump.Until(() => exited);
            Assert.False(tray.Icon.IsVisible);
            Assert.False(JobChannelClient.TryPingAsync(JobChannelClient.PipeName(_env.SettingsDir), CancellationToken.None).GetAwaiter().GetResult());
        }

        // ---------- Meldung ----------

        [AvaloniaFact]
        public void Notification_TextAndNotifiedSet()
        {
            JobStore store = WithJobs("Belege");
            string dir = store.DirOf("Belege");
            var runner = new FakeJobRunner();
            Writes(runner, dir, () => (RunOutcome.DoneWithErrors, 3, "3 Belege warten auf Freigabe, 1 Fehler"));
            TrayHost tray = Start(store, runner);

            Scheduled("Belege");
            Pump.Until(() => tray.Notification is { IsVisible: true });
            NotificationWindow w = tray.Notification!;
            Assert.Equal(["Belege: 3 Belege warten auf Freigabe, 1 Fehler"], w.Lines);
            // eigenes kleines Fenster: stiehlt keinen Fokus, ohne Rahmen und Taskleiste, obenauf, 15 s sichtbar
            Assert.False(w.ShowActivated);
            Assert.True(w.Topmost);
            Assert.False(w.ShowInTaskbar);
            Assert.Equal(WindowDecorations.None, w.WindowDecorations);
            Assert.Equal(TimeSpan.FromSeconds(15), NotificationWindow.Duration);
            Pump.Until(() => JobStatus.Load(dir).Notified);

            // gemeldet: ein Lauf, der nichts Neues bringt (der Lauf lässt „gemeldet“ stehen), zeigt nichts
            w.Close();
            Pump.Until(() => tray.Notification == null);
            Task<RunResult> again = Scheduled("Belege");
            Pump.Until(() => again.IsCompleted && tray.NoticeChecks.IsCompleted);
            Pump.Until(() => true);
            Assert.Null(tray.Notification);

            // eine andere Meldung: wieder gezeigt
            Writes(runner, dir, () => (RunOutcome.KiSkipped, 3, "Monatslimit erreicht – Belege warten im Transferordner"));
            Scheduled("Belege");
            Pump.Until(() => tray.Notification is { IsVisible: true });
            Assert.Equal(["Belege: Monatslimit erreicht – Belege warten im Transferordner"], tray.Notification!.Lines);

            // noch eine, solange diese steht: in demselben Fenster dazu (je Job eine Zeile, die neueste)
            NotificationWindow open = tray.Notification!;
            store.Save(new InboxJob { Name = "Andere", InputDir = _env.Folder("Andere Eingang"), ArchiveRoot = _env.Folder("Andere Archiv") }, null);
            Writes(runner, store.DirOf("Andere"), () => (RunOutcome.Done, 1, "1 Beleg wartet auf Freigabe"));
            Scheduled("Andere");
            Pump.Until(() => open.Lines.Count == 2);
            Assert.Same(open, tray.Notification);
            Assert.Equal(["Belege: Monatslimit erreicht – Belege warten im Transferordner", "Andere: 1 Beleg wartet auf Freigabe"], open.Lines);
        }

        [AvaloniaFact]
        public void Notification_Click_StartsInboxProcess()
        {
            JobStore store = WithJobs("Belege");
            string dir = store.DirOf("Belege");
            var runner = new FakeJobRunner();
            Writes(runner, dir, () => (RunOutcome.Done, 2, "2 Belege warten auf Freigabe"));
            TrayHost tray = Start(store, runner);

            Scheduled("Belege");
            Pump.Until(() => tray.Notification is { IsVisible: true });
            NotificationWindow w = tray.Notification!;
            Assert.Empty(Started);

            // Klick → ai.TRI.exe --inbox "Belege" (eigener Prozess), die Meldung geht zu
            Click(w.LineButtons[0]);
            Pump.Until(() => Started.Count == 1);
            Assert.Equal(["--inbox", "Belege"], Started[0]);
            Pump.Until(() => !w.IsVisible);

            // per Tastatur: Enter auf der Zeile, Esc schließt
            Writes(runner, dir, () => (RunOutcome.Done, 3, "3 Belege warten auf Freigabe"));
            Scheduled("Belege");
            Pump.Until(() => tray.Notification is { IsVisible: true } n && n != w);
            w = tray.Notification!;
            w.LineButtons[0].Focus();
            w.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump.Until(() => Started.Count == 2);
            Assert.Equal(["--inbox", "Belege"], Started[1]);

            Writes(runner, dir, () => (RunOutcome.Done, 4, "4 Belege warten auf Freigabe"));
            Scheduled("Belege");
            Pump.Until(() => tray.Notification is { IsVisible: true } n && n != w);
            w = tray.Notification!;
            w.LineButtons[0].Focus();
            w.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump.Until(() => !w.IsVisible);
            Assert.Equal(2, Started.Count);
        }

        // ---------- Fixrunde 1 ----------

        /// <summary>Ein Doppelklick auf das Symbol (zwei Klicks) startet höchstens ein Fenster; ein späterer Klick wieder eins.</summary>
        [AvaloniaFact]
        public void Tray_DoubleClick_StartsOneWindow()
        {
            TrayHost tray = Start(WithJobs("Belege"), new FakeJobRunner());
            tray.OnIconClicked();
            tray.OnIconClicked();
            Pump.Until(() => Started.Count == 1);
            var pause = Stopwatch.StartNew();
            Pump.Until(() => pause.Elapsed > TimeSpan.FromMilliseconds(300));
            Assert.Equal(["--inbox", "Belege"], Assert.Single(Started));

            Pump.Until(() => pause.Elapsed > TrayHost.ClickPause + TimeSpan.FromMilliseconds(100), 10000);
            tray.OnIconClicked();
            Pump.Until(() => Started.Count == 2);
        }

        /// <summary>
        /// Abmelden/Herunterfahren (die Lebensdauer meldet ShutdownRequested): laufende Läufe werden sauber abgebrochen, der Kanal ist zu, tray.lock
        /// frei. Mit der echten Lebensdauer von Avalonia (nicht gestartet); ein zweiter Empfänger lehnt das Beenden danach ab, damit der Testprozess
        /// weiterläuft.
        /// </summary>
        [AvaloniaFact]
        public void Tray_SessionEnd_CancelsRunsReleasesLock()
        {
            Directory.CreateDirectory(_env.SettingsDir);
            var runner = new FakeJobRunner { Hold = true };
            TrayHost tray = Start(WithJobs("Belege"), runner, TrayHost.TryAcquireInstance(_env.SettingsDir));
            Assert.Null(TrayHost.TryAcquireInstance(_env.SettingsDir));
            Pump.Until(() => JobChannelClient.TryPingAsync(JobChannelClient.PipeName(_env.SettingsDir), CancellationToken.None).GetAwaiter().GetResult());
            using var lifetime = new Avalonia.Controls.ApplicationLifetimes.ClassicDesktopStyleApplicationLifetime();
            App.WireTray(lifetime, tray);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
            Task<RunResult> run = Scheduled("Belege");
            Pump.Until(() => runner.Calls.Count == 1);

            Assert.False(lifetime.TryShutdown());   // wie beim Abmelden: ShutdownRequested
            Pump.Until(() => run.IsCompleted);
            Assert.True(run.IsCanceled);
            Assert.False(tray.Icon.IsVisible);
            using (IDisposable? free = TrayHost.TryAcquireInstance(_env.SettingsDir)) Assert.NotNull(free);
            Assert.False(JobChannelClient.TryPingAsync(JobChannelClient.PipeName(_env.SettingsDir), CancellationToken.None).GetAwaiter().GetResult());
        }

        /// <summary>Sperre, die beim Freigeben scheitert (nachdem sie die echte Sperre freigegeben hat).</summary>
        sealed class FailingRelease(IDisposable inner) : IDisposable
        {
            public void Dispose()
            {
                inner.Dispose();
                throw new IOException("Testfehler beim Freigeben");
            }
        }

        /// <summary>„Beenden“ endet immer: auch wenn ein Schritt scheitert, ist tray.lock frei und <see cref="TrayHost.Exited"/> kommt.</summary>
        [AvaloniaFact]
        public void Tray_Exit_StepFails_StillEndsAndReleases()
        {
            Directory.CreateDirectory(_env.SettingsDir);
            var runner = new FakeJobRunner { Hold = true };
            TrayHost tray = Start(WithJobs("Belege"), runner, new FailingRelease(TrayHost.TryAcquireInstance(_env.SettingsDir)!));
            Task<RunResult> run = Scheduled("Belege");
            Pump.Until(() => runner.Calls.Count == 1);
            bool exited = false;
            tray.Exited += () => exited = true;

            tray.Exit();
            Pump.Until(() => exited);
            Assert.True(run.IsCompleted);   // der Lauf wurde abgebrochen
            using (IDisposable? free = TrayHost.TryAcquireInstance(_env.SettingsDir)) Assert.NotNull(free);
            Assert.False(tray.Icon.IsVisible);
        }

        /// <summary>
        /// Eine gespeicherte, noch nicht gezeigte Meldung (z. B. weil das Zeigen eben nicht ging oder ein Lauf ohne Infobereich lief) zeigt der
        /// Infobereich bei jedem Neulesen, nicht nur beim ersten; danach ist sie gemeldet und kommt nicht wieder.
        /// </summary>
        [AvaloniaFact]
        public void Tray_UnshownNotice_ShownOnLaterRefresh()
        {
            JobStore store = WithJobs("Belege");
            string dir = store.DirOf("Belege");
            TrayHost tray = Start(store, new FakeJobRunner());
            Assert.Null(tray.Notification);

            new JobStatus { Notice = "2 Belege warten auf Freigabe", Notified = false, Pending = 2 }.Save(dir);
            tray.Refresh();
            Pump.Until(() => tray.Notification is { IsVisible: true });
            Assert.Equal(["Belege: 2 Belege warten auf Freigabe"], tray.Notification!.Lines);
            Pump.Until(() => JobStatus.Load(dir).Notified);

            tray.Notification!.Close();
            Pump.Until(() => tray.Notification == null);
            tray.Refresh();
            var wait = Stopwatch.StartNew();
            Pump.Until(() => wait.Elapsed > TimeSpan.FromMilliseconds(500));
            Assert.Null(tray.Notification);
        }

        /// <summary>
        /// I2: Eine Job-Datei, die sich nicht laden lässt (von Hand bearbeitet, Synchronisationskonflikt, neuere Fassung), läuft nicht nach
        /// Zeitplan – das sagt der Infobereich: Symbol „Fehler“, Tooltip mit der Datei, und eine Meldung – einmal je Änderung, nicht bei jedem
        /// Neulesen. Ist die Datei repariert, verschwindet der Hinweis.
        /// </summary>
        [AvaloniaFact]
        public void Tray_DamagedJobFile_TooltipAndNotification_OncePerChange()
        {
            JobStore store = WithJobs("Belege");
            string broken = Path.Combine(_env.SettingsDir, JobStore.FolderName, "Belege privat.json");
            File.WriteAllText(broken, "{ von Hand kaputt");
            TrayHost tray = Start(store, new FakeJobRunner());

            Pump.Until(() => tray.Notification is { IsVisible: true });
            Assert.Contains(tray.Notification!.Lines, l => l.Contains("Belege privat.json"));
            Assert.Contains("Belege privat.json", tray.Icon.ToolTipText);
            Assert.True(tray.Icon.ToolTipText!.Length < 128);
            Assert.Equal(TrayState.Error, tray.State);
            Assert.Equal(["Belege"], tray.JobNames);   // der ladbare Job bleibt im Menü

            // dieselbe Datei beim nächsten Neulesen: keine zweite Meldung
            tray.Notification!.Close();
            Pump.Until(() => tray.Notification == null);
            tray.Refresh();
            var wait = Stopwatch.StartNew();
            Pump.Until(() => wait.Elapsed > TimeSpan.FromMilliseconds(500));
            Assert.Null(tray.Notification);

            // eine weitere: wieder gemeldet
            File.WriteAllText(Path.Combine(_env.SettingsDir, JobStore.FolderName, "Zweiter.json"), "{\"art\":\"sicherung\",\"Name\":\"Zweiter\"}");
            tray.Refresh();
            Pump.Until(() => tray.Notification is { IsVisible: true });
            Assert.Contains(tray.Notification!.Lines, l => l.Contains("Zweiter.json"));

            // repariert (bzw. entfernt): Hinweis weg
            tray.Notification!.Close();
            File.Delete(broken);
            File.Delete(Path.Combine(_env.SettingsDir, JobStore.FolderName, "Zweiter.json"));
            tray.Refresh();
            Pump.Until(() => !(tray.Icon.ToolTipText ?? "").Contains(".json"));
            Assert.Equal(TrayState.Idle, tray.State);
        }
    }
}
