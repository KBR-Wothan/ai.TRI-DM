using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Threading;
using Aitri.Dialogs;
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
    /// Start-Hooks des Hauptfensters (Konzept 5.1, 5.3): Jobs mit „Beim Öffnen prüfen“ an den Infobereich übergeben oder in die Warteschlange;
    /// ohne Infobereich ungemeldete Meldungen zeigen; vorgemerkte Originale ohne Papierkorb nach Rückfrage (Standard Nein) endgültig löschen.
    /// Dazu der Schalter „Infobereich beim Anmelden starten“ mit dem Autostart-Eintrag (nur im Speicher, nie die Registry). Durch das echte
    /// Hauptfenster; Einstellungsorte nur in Temp-Ordnern; Läufe über <see cref="FakeJobRunner"/>.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class StartupJobsTests : IDisposable
    {
        readonly TestEnv _env = new();

        public void Dispose()
        {
            L.Init(L.Detect());
            _env.Dispose();
        }

        JobStore Store() => new(new SettingsPlace(_env.SettingsDir, true, true, null));

        InboxJob Job(string name, bool runOnAppStart = false)
        {
            var j = new InboxJob { Name = name, InputDir = _env.Folder(name + " Eingang"), ArchiveRoot = _env.Folder(name + " Archiv"), RunOnAppStart = runOnAppStart };
            Store().Save(j, null);
            return j;
        }

        /// <summary>Startet das Hauptfenster (Deutsch, Ersatz-Plattform); <paramref name="before"/> darf die Laufzeit davor anpassen.</summary>
        (MainWindow, AppRuntime) Open(Action<AppRuntime>? before = null, FakePlatform? platform = null)
        {
            _env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            AppRuntime rt = _env.Start(platform ?? new FakePlatform());
            before?.Invoke(rt);
            MainWindow w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            return (w, rt);
        }

        /// <summary>Ein Infobereich-Prozess für den Einstellungsort: sein Kanal mit einem Host, der über <paramref name="runner"/> läuft.</summary>
        JobChannelServer FakeTray(FakeJobRunner runner)
        {
            var server = new JobChannelServer(JobChannelClient.PipeName(_env.SettingsDir), new JobHost(Store(), [runner]));
            server.Start();
            return server;
        }

        static void Click(Button b)
        {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => true);
        }

        static T WaitForDialog<T>(Window owner) where T : Window
        {
            T? d = null;
            Pump.Until(() => (d = owner.OwnedWindows.OfType<T>().FirstOrDefault(x => x.IsVisible)) != null);
            return d!;
        }

        static string MessageOf(Window w) => w.FindControl<TextBlock>("MessageText")!.Text ?? "";

        /// <summary>Eine Taste, die das Fenster schließt: nur gedrückt (das Loslassen erreicht ein geschlossenes Fenster nicht mehr).</summary>
        static void PressClosing(Window w, Key key, PhysicalKey physical)
        {
            w.KeyPress(key, RawInputModifiers.None, physical, null);
            Pump.Until(() => true);
        }

        // ---------- Beim Öffnen prüfen ----------

        [AvaloniaFact]
        public void MainStart_RunOnAppStart_HandsToTrayOrQueues()
        {
            Job("Belege", runOnAppStart: true);
            Job("Ohne");

            // ein Infobereich läuft: der Job geht an ihn (Auslöser Programmstart), nichts in der eigenen Warteschlange
            var trayRunner = new FakeJobRunner();
            var localRunner = new FakeJobRunner();
            using (FakeTray(trayRunner))
            {
                var (w, rt) = Open(r => r.Services.Host = new JobHost(r.Services.Jobs!, [localRunner]));
                Pump.Until(() => w.StartJobs is { IsCompleted: true });
                Pump.Until(() => trayRunner.Calls.Count == 1);
                Assert.Equal(("Belege", RunReason.AppStart), trayRunner.Calls[0]);
                Assert.Empty(localRunner.Calls);
                Assert.DoesNotContain(rt.Services.Queue!.Jobs, j => j is JobRunJob);
                w.Close();
            }

            // ohne Infobereich: als Lauf in der Warteschlange dieses Fensters
            var local = new FakeJobRunner();
            var (w2, rt2) = Open(r => r.Services.Host = new JobHost(r.Services.Jobs!, [local]));
            Pump.Until(() => rt2.Services.Queue!.Jobs.Any(j => j is JobRunJob));
            JobRunJob queued = rt2.Services.Queue!.Jobs.OfType<JobRunJob>().Single();
            Assert.Equal(L.F("{0}: Lauf", "Belege"), queued.Title);
            Pump.Until(() => queued.IsFinished);
            Assert.Equal([("Belege", RunReason.AppStart)], local.Calls);
            w2.Close();
        }

        // ---------- Meldung ohne Infobereich ----------

        [AvaloniaFact]
        public void MainStart_NoTray_ShowsPendingNotice()
        {
            Job("Belege");
            string dir = Store().DirOf("Belege");
            new JobStatus { Notice = "2 Belege warten auf Freigabe", Notified = false, Pending = 2 }.Save(dir);

            var (w, _) = Open();
            NotificationWindow? n = null;
            Pump.Until(() => (n = w.Notice) is { IsVisible: true });
            Assert.Equal(["Belege: 2 Belege warten auf Freigabe"], n!.Lines);
            Assert.False(n.ShowActivated);
            Pump.Until(() => JobStatus.Load(dir).Notified);

            // Klick: der Belegeingang öffnet in diesem Prozess (kein zweites ai.TRI)
            Click(n.LineButtons[0]);
            Assert.Equal("Belege", w.RequestedInbox);
            Pump.Until(() => !n.IsVisible);
            w.Close();

            // gemeldet: beim nächsten Start nicht wieder
            var (w2, _) = Open();
            Pump.Until(() => w2.StartJobs is { IsCompleted: true });
            Assert.Null(w2.Notice);
            w2.Close();

            // läuft ein Infobereich, meldet er – das Fenster nicht
            new JobStatus { Notice = "1 Fehler", Notified = false }.Save(dir);
            using (FakeTray(new FakeJobRunner()))
            {
                var (w3, _) = Open();
                Pump.Until(() => w3.StartJobs is { IsCompleted: true });
                Assert.Null(w3.Notice);
                Assert.False(JobStatus.Load(dir).Notified);
                w3.Close();
            }
        }

        // ---------- Originale ohne Papierkorb ----------

        [AvaloniaFact]
        public void MainStart_OriginalsToDelete_AsksDefaultNo()
        {
            InboxJob job = Job("Belege");
            string dir = Directory.CreateDirectory(Store().DirOf("Belege")).FullName;
            string originals = Directory.CreateDirectory(job.OriginalsPath()).FullName;
            DateTime now = DateTime.UtcNow;
            string Old(string folder, string name)
            {
                string p = Path.Combine(folder, name);
                File.WriteAllText(p, name);
                File.SetCreationTimeUtc(p, now.AddDays(-45));
                File.SetLastWriteTimeUtc(p, now.AddDays(-45));
                return p;
            }
            string a = Old(originals, "Scan 1.pdf"), b = Old(originals, "Scan 2.pdf"), elsewhere = Old(job.InputDir, "Wichtig.pdf");
            // seit wann sie in „Originale“ liegen (Originale.json des Jobs) und vorgemerkt (Zustand.json), wie nach einem Lauf ohne Papierkorb
            File.WriteAllText(Path.Combine(dir, "Originale.json"), JsonSerializer.Serialize(new Dictionary<string, DateTime>
            {
                [a] = now.AddDays(-40), [b] = now.AddDays(-40), [elsewhere] = now.AddDays(-40),
            }));
            new JobStatus { OriginalsToDelete = [a, b, elsewhere] }.Save(dir);

            // Rückfrage mit Zahl und Tagen; Standard (Enter) ist Nein → nichts gelöscht
            var (w, _) = Open();
            ConfirmDialog d = WaitForDialog<ConfirmDialog>(w);
            Assert.Contains(L.F("{0} Originale älter als {1} Tage endgültig löschen?", 2, 30), d.Message);
            Assert.True(d.FindControl<Button>("NoButton")!.IsDefault);
            Assert.False(d.FindControl<Button>("YesButton")!.IsDefault);
            PressClosing(d, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => !d.IsVisible);
            Pump.Until(() => w.StartJobs is { IsCompleted: true });
            Assert.True(File.Exists(a));
            Assert.True(File.Exists(b));
            Assert.True(File.Exists(elsewhere));
            Assert.Equal([a, b], JobStatus.Load(dir).OriginalsToDelete);   // was nicht in „Originale“ liegt, fällt aus der Liste
            w.Close();

            // beim nächsten Start: Ja → genau die beiden endgültig gelöscht, sonst nichts
            var (w2, _) = Open();
            d = WaitForDialog<ConfirmDialog>(w2);
            Click(d.FindControl<Button>("YesButton")!);
            Pump.Until(() => w2.StartJobs is { IsCompleted: true });
            Assert.False(File.Exists(a));
            Assert.False(File.Exists(b));
            Assert.True(File.Exists(elsewhere));
            Assert.Empty(JobStatus.Load(dir).OriginalsToDelete);
            Assert.Contains(L.F("{0} Originale endgültig gelöscht.", 2), MessageOf(w2));
            w2.Close();
        }

        // ---------- Autostart ----------

        /// <summary>
        /// „Infobereich beim Anmelden starten“ (Einstellungen, Gruppe „Jobs“): liegt die exe auf einem Netzlaufwerk, sagt der Schalter es beim
        /// Einschalten; der Eintrag entsteht nur mit einem Job mit Zeitplan und wird beim Ausschalten entfernt.
        /// </summary>
        [AvaloniaFact]
        public void Settings_AutostartSwitch_ExeOnNetwork_ShowsHint()
        {
            const string exe = @"\\nas\programme\ai.TRI\ai.TRI.exe";
            var platform = new FakePlatform();
            var integration = (MemorySystemIntegration)platform.Integration;
            string entry = AutostartPolicy.EntryName(_env.SettingsDir);
            var (w, _) = Open(r => r.ExePath = exe, platform);

            w.Execute("app.settings");
            SettingsWindow s = null!;
            Pump.Until(() => (s = (SettingsWindow)w.FindControl<OverlayHost>("Overlays")!.Current!) != null);
            CheckBox box = s.FindControl<CheckBox>("TrayAtLogonBox")!;
            TextBlock hint = s.FindControl<TextBlock>("TrayAtLogonHint")!;
            Assert.Contains("trayAtLogon", s.VisibleOptions);
            Assert.False(box.IsChecked);
            Assert.False(hint.IsVisible);

            // eingeschaltet, aber kein Job mit Zeitplan: Hinweise, kein Eintrag
            box.IsChecked = true;
            Pump.Until(() => hint.IsVisible);
            Assert.Contains("Netzlaufwerk", hint.Text);
            Assert.Contains("lokalen Programmordner", hint.Text);
            Assert.Contains("Zeitplan", hint.Text);
            Pump.Until(() => _env.Peek<AppSettings>(SettingsStore.SettingsFile).TrayAtLogon);
            Assert.False(integration.GetAutostart(entry));

            // ein Job mit Zeitplan (wie nach dem Speichern eines Jobs geprüft): der Eintrag entsteht
            InboxJob job = Job("Belege");
            job.Schedule = new Schedule(ScheduleKind.EveryMinutes, 60);
            Store().Save(job, job.Name);
            _ = w.ApplyAutostartAsync();
            Pump.Until(() => integration.GetAutostart(entry));
            Assert.Equal("\"" + exe + "\" --tray --autostart", integration.ValueOf(entry));

            // ausgeschaltet: entfernt
            box.IsChecked = false;
            Pump.Until(() => !integration.GetAutostart(entry));
            Assert.False(hint.IsVisible);
            Pump.Until(() => !_env.Peek<AppSettings>(SettingsStore.SettingsFile).TrayAtLogon);
            w.Close();
        }
    }
}
