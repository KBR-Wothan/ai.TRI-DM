using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Aitri.Inbox;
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
    /// Job-Fenster des Belegeingangs (Konzept 5.1, 5.6, 5.8, 5.9; Hauptkonzept 5.6 und 5.7a Regel 8): Einrichten und jederzeit Ändern jeder
    /// Einstellung, Prüfung beim Speichern (Pflichtfelder, Ordner, UNC), Meldung mit den Folgen, Vorautorisierung (Zeitplan, Beim Öffnen prüfen,
    /// automatisches Ablegen, erweitertes Senden), „Jedes Mal fragen“, Erlaubnis entziehen, Absender-Erstbefüllung, Absenderliste
    /// (Zusammenführen, aus dem Archiv), Gelerntes, Zieländerung eines Anbieters – durch das echte Hauptfenster, mit Ersatz-Plattform (Autostart
    /// nur im Speicher, nie die Registry), Einstellungsort im Temp-Ordner und ohne je zu senden. Texte auf Deutsch.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class JobWindowTests : IDisposable
    {
        // I3: sagt, dass der Belegeingang mit „Jedes Mal fragen“ nie sendet – auch nicht aus dem Fenster (nicht nur „nicht ohne Fenster“)
        const string AskEveryTimeText = "Mit ‚Jedes Mal fragen‘ sendet der Belegeingang nie an die KI – auch nicht aus dem Fenster. Belege lassen sich von Hand benennen. Zeitplan und automatisches Ablegen sind aus.";
        const string AutoText = "Was ohne Rückfrage geändert wird: Sicher erkannte Belege werden umbenannt und in vorhandene Ablageordner verschoben – rückgängig machbar und im Protokoll. Neue Ordner werden nie automatisch angelegt.";

        readonly TestEnv _env = new();

        public JobWindowTests() => L.Init("de");

        public void Dispose()
        {
            L.Init(L.Detect());
            _env.Dispose();
        }

        // ---------- Hilfen ----------

        JobStore Store() => new(new SettingsPlace(_env.SettingsDir, true, true, null));

        string JobDir(string name) => Store().DirOf(name);

        string ConsentPath => Path.Combine(_env.SettingsDir, KiGate.ConsentFile);

        InboxJob SaveJob(string name, Action<InboxJob>? change = null)
        {
            var j = new InboxJob { Name = name, InputDir = _env.Folder(name + " Eingang"), ArchiveRoot = _env.Folder(name + " Archiv") };
            change?.Invoke(j);
            Store().Save(j, null);
            return j;
        }

        InboxJob Load(string name) => (InboxJob)Store().Get(name)!;

        static KiSettings Ki(Action<KiSettings>? change = null)
        {
            var s = new KiSettings();
            s.Providers.Add(new KiProviderConfig { Id = "claude", Name = "Claude", Kind = KiProviderKind.Anthropic, BaseUrl = "https://api.anthropic.com" });
            s.Routes[KiFeature.Inbox] = new KiRoute { ProviderId = "claude" };
            change?.Invoke(s);
            return s;
        }

        /// <summary>ki.json mit „Claude“ für den Belegeingang (und was <paramref name="change"/> ergänzt); Schlüssel nur im Speicher.</summary>
        KiSettings SeedKi(FakePlatform platform, Action<KiSettings>? change = null)
        {
            KiSettings s = Ki(change);
            _env.Store.Save(KiSettings.FileName, s);
            foreach (KiProviderConfig p in s.Providers) platform.Memory.Seed(KiService.KeyName(p.Id), "sk-test-" + p.Id);
            return s;
        }

        /// <summary>Vorautorisierung wie bestätigt: was der Job jetzt braucht, samt Zustimmung im Tor (ki-consent.json).</summary>
        void Authorize(InboxJob j, KiSettings ki)
        {
            JobPreauth p = j.Needs(ki);
            p.ConfirmedUtc = DateTime.UtcNow;
            j.Preauth = p;
            new KiGate(ki, _env.Store, new KiUsageLedger(_env.SettingsDir))
                .Confirm(new KiConsent(KiFeature.Inbox, p.ProviderId, p.Sends, p.ConfirmedUtc, j.Id.ToString("N")));
        }

        List<KiConsent> Consents() => File.Exists(ConsentPath) ? _env.Store.Load<List<KiConsent>>(KiGate.ConsentFile) ?? [] : [];

        (MainWindow, AppRuntime) Open(FakePlatform platform, bool trayAtLogon = false)
        {
            _env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de", TrayAtLogon = trayAtLogon });
            AppRuntime rt = _env.Start(platform, kiProviders: (_, _) => throw new InvalidOperationException("das Job-Fenster sendet nie"));
            MainWindow w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Until(() => w.StartJobs is { IsCompleted: true });
            return (w, rt);
        }

        static OverlayHost Overlays(Window w) => w.FindControl<OverlayHost>("Overlays")!;

        /// <summary>Öffnet das Job-Fenster über die Oberfläche (<see cref="IUiHost.EditJobAsync"/>) und wartet, bis es fertig geladen ist.</summary>
        static (JobWindow Window, Task<InboxJob?> Result) Edit(MainWindow w, InboxJob? job)
        {
            Task<InboxJob?> result = w.NewContext().Ui.EditJobAsync(job);
            JobWindow? jw = null;
            Pump.Until(() => (jw = Overlays(w).Current as JobWindow) != null);
            Pump.Until(() => jw!.Ready);
            return (jw!, result);
        }

        static void Click(Button b)
        {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => true);
        }

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None, string? symbol = null)
        {
            w.KeyPress(key, mods, physical, symbol);
            if (w.IsVisible) w.KeyRelease(key, mods, physical, symbol);
            Pump.Until(() => true);
        }

        static void Alt(Window w, Key key, PhysicalKey physical, string symbol) => Press(w, key, physical, RawInputModifiers.Alt, symbol);

        /// <summary>Wartet auf ein Dialogfenster über <paramref name="owner"/>, das diese Überlagerung zeigt.</summary>
        static (OverlayWindow Window, T Dialog) WaitForDialog<T>(Window owner) where T : Overlay
        {
            OverlayWindow? d = null;
            Pump.Until(() => (d = owner.OwnedWindows.OfType<OverlayWindow>().FirstOrDefault(x => x.IsVisible && x.Overlay is T)) != null);
            return (d!, (T)d!.Overlay);
        }

        static ConfirmDialog WaitForConfirm(Window owner, string startsWith)
        {
            ConfirmDialog? d = null;
            Pump.Until(() => (d = owner.OwnedWindows.OfType<ConfirmDialog>().FirstOrDefault(x => x.IsVisible && x.Message.StartsWith(startsWith, StringComparison.Ordinal))) != null);
            return d!;
        }

        static void Answer(ConfirmDialog d, bool yes)
        {
            Click(d.FindControl<Button>(yes ? "YesButton" : "NoButton")!);
            Pump.Until(() => !d.IsVisible);
        }

        /// <summary>Vorautorisierung im Dialog: Pflicht-Kästchen setzen und bestätigen (oder abbrechen).</summary>
        static PreauthDialog Preauth(MainWindow w, bool confirm)
        {
            var (dw, pd) = WaitForDialog<PreauthDialog>(w);
            Pump.Until(() => pd.AcceptsInput);
            if (confirm)
            {
                Assert.False(pd.ConfirmButton.IsEnabled);   // erst mit „Ich erlaube das für diesen Job“
                pd.AllowBox.IsChecked = true;
                Pump.Until(() => pd.ConfirmButton.IsEnabled);
                Click(pd.ConfirmButton);
            }
            else Click(pd.CancelButton);
            Pump.Until(() => !dw.IsVisible);
            return pd;
        }

        static string Summary => L.T("Speichern hat diese Folgen:");

        /// <summary>Speichern (mit der Meldung der Folgen, die bestätigt wird) und warten, bis das Fenster fertig ist.</summary>
        static void SaveConfirmed(MainWindow w, JobWindow jw)
        {
            Click(jw.SaveButton);
            Answer(WaitForConfirm(w, Summary), yes: true);
            Pump.Until(() => jw.Idle);
        }

        static string MessageOf(Window w) => w.FindControl<TextBlock>("MessageText")!.Text ?? "";

        static void Close(MainWindow w, JobWindow jw)
        {
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => jw.IsClosed);
        }

        // ---------- Einrichten, Prüfen beim Speichern ----------

        /// <summary>Neuer Job: Vorgaben aus Konzept 5.1; ohne Eingang, Archivordner oder Namen wird nichts gespeichert (übersetzte Gründe).</summary>
        [AvaloniaFact]
        public void NewJob_RequiredFields()
        {
            var (w, _) = Open(new FakePlatform());
            var (jw, result) = Edit(w, null);
            Assert.Equal(L.T("Neuer Job – Belegeingang"), jw.Heading.Text);
            Assert.True(jw.NameBox.IsFocused);
            // Vorgaben
            Pump.Until(() => jw.Ready);
            Assert.Contains("{Absender} - {Betreff} - {Datum:yyMMdd}", jw.NamingSummary.Text);   // Benennung für alle Jobs: nur angezeigt
            Assert.Equal(255m, jw.MaxPathBox.Value);
            Assert.Equal(["deu", "eng"], jw.OcrLanguageEntries);
            Assert.Empty(jw.ExcludedEntries);
            Assert.True(jw.ExcludedEmpty.IsVisible);
            Assert.Equal(300m, jw.OcrDpiBox.Value);
            Assert.Equal(true, jw.OcrRotateBox.IsChecked);
            Assert.Equal(true, jw.OcrSkipTextBox.IsChecked);
            Assert.Equal(true, jw.KeepOriginalsBox.IsChecked);
            Assert.Equal(30m, jw.KeepDaysBox.Value);
            Assert.Equal(0, jw.ScheduleBox.SelectedIndex);
            Assert.Equal(false, jw.RunOnStartBox.IsChecked);
            Assert.Equal(0, jw.FilingBox.SelectedIndex);
            Assert.Equal(100m, jw.MaxMbBox.Value);
            Assert.Equal(200m, jw.MaxPdfPagesBox.Value);
            Assert.Equal(30m, jw.MaxExamplesBox.Value);
            Assert.Equal(false, jw.ImagesBox.IsChecked);
            Assert.False(jw.SendersButton.IsEnabled);   // erst nach dem Speichern: der Job braucht seinen Ordner
            Assert.False(jw.LearnedButton.IsEnabled);
            Assert.True(jw.PrivacyText.IsVisible);       // „Was gesendet wird“ dauerhaft sichtbar, auch ohne Anbieter

            Click(jw.SaveButton);
            Pump.Until(() => jw.Idle);
            Assert.Equal(L.T("Bitte einen Eingangsordner angeben."), jw.StatusMessage);
            Assert.True(jw.StatusIsError);
            jw.InputBox.Text = _env.Folder("Scan");
            Click(jw.SaveButton);
            Pump.Until(() => jw.Idle);
            Assert.Equal(L.T("Bitte einen Ablageordner angeben."), jw.StatusMessage);
            jw.ArchiveBox.Text = _env.Folder("Archiv");
            Click(jw.SaveButton);
            Pump.Until(() => jw.Idle);
            Assert.Equal(L.T("Bitte einen Namen für den Job eingeben."), jw.StatusMessage);
            jw.NameBox.Text = "Belege/privat";
            Click(jw.SaveButton);
            Pump.Until(() => jw.Idle);
            Assert.StartsWith(L.F("„{0}“ ist als Name eines Jobs nicht möglich", "Belege/privat"), jw.StatusMessage);
            Assert.Empty(Store().All());

            jw.NameBox.Text = "Belege";
            Click(jw.SaveButton);
            Pump.Until(() => jw.Idle && Store().Get("Belege") != null);
            Assert.False(jw.StatusIsError);
            Assert.Equal(L.F("Job „{0}“ – Belegeingang", "Belege"), jw.Heading.Text);
            Assert.True(jw.SendersButton.IsEnabled);
            InboxJob saved = Load("Belege");
            Assert.Equal(_env.Folder("Scan"), saved.InputDir);
            Assert.Equal(new NamingProfile().MaxNameLength, saved.Naming.MaxNameLength);   // die gemeinsame Benennung aller Jobs (Vorgabe)
            Close(w, jw);
            Pump.Until(() => result.IsCompleted);
            Assert.Equal(saved.Id, result.Result!.Id);
            w.Close();
        }

        /// <summary>
        /// M2: Bei einem neuen Job gibt es keine Rückfrage „Speichern / Zurück“ – die Folgen stehen nach dem Speichern in der Statuszeile, auch
        /// eine erst beim Speichern abgelehnte Erlaubnis (Zeitplan danach aus), und bleiben dort, während das Archiv eingelesen wird.
        /// </summary>
        [AvaloniaFact]
        public void NewJob_NotesShown_PreauthDeclinedAtSave()
        {
            var platform = new FakePlatform();
            SeedKi(platform);
            var (w, _) = Open(platform);
            var (jw, _) = Edit(w, null);
            jw.NameBox.Text = "Belege";
            jw.InputBox.Text = _env.Folder("Scan");
            jw.ArchiveBox.Text = _env.Folder("Archiv");
            jw.ProviderBox.SelectedIndex = jw.ProviderIndexOf("claude");   // eigene Route
            jw.ScheduleBox.SelectedIndex = 1;
            Preauth(w, confirm: true);
            Pump.Until(() => jw.Idle && jw.Draft.Preauth != null);
            jw.ModelBox.Text = "claude-sonnet-5-5";   // anderes Modell: die Erlaubnis deckt es nicht – gefragt wird beim Speichern
            Click(jw.SaveButton);
            Preauth(w, confirm: false);
            Pump.Until(() => jw.Idle && Store().Get("Belege") != null);
            Assert.Equal(ScheduleKind.Off, Load("Belege").Schedule.Kind);
            Assert.False(jw.StatusIsError);
            Assert.StartsWith(L.T("Gespeichert."), jw.StatusMessage);
            Assert.Contains(L.T("Zeitplan, „Beim Öffnen prüfen“ und automatisches Ablegen sind aus – ohne Erlaubnis läuft der Job nicht ohne Fenster."), jw.StatusMessage);
            Assert.Contains(L.T("Neuer Job: Nach dem Speichern wird der Archivbestand eingelesen; danach lässt sich die Absenderliste aus dem Archiv befüllen – im Archiv wird dabei nichts umbenannt."), jw.StatusMessage);
            Assert.Contains(L.F("Archiv eingelesen: {0} in {1} Ordnern.", L.F("{0} Dateien", 0), 0), jw.StatusMessage);
            w.Close();
        }

        /// <summary>Ordner verschieden und nicht ineinander (außer den Vorgabe-Unterordnern im Eingang); Archivwurzel nicht im Eingang und umgekehrt.</summary>
        [AvaloniaFact]
        public void NestedFolders_Rejected()
        {
            var (w, _) = Open(new FakePlatform());
            var (jw, _) = Edit(w, null);
            string scan = _env.Folder("Scan");
            jw.NameBox.Text = "Belege";
            jw.InputBox.Text = scan;
            jw.ArchiveBox.Text = Path.Combine(scan, "Archiv");
            Click(jw.SaveButton);
            Pump.Until(() => jw.Idle);
            Assert.True(jw.StatusIsError);
            Assert.Equal(L.F("Die Ordner des Jobs widersprechen sich: {0} ({1}) liegt in einem anderen Ordner des Jobs – {2} ({3}).",
                L.T("der Ablageordner"), Path.Combine(scan, "Archiv"), L.T("der Eingang"), scan), jw.StatusMessage);

            string archive = _env.Folder("Archiv");
            jw.ArchiveBox.Text = archive;
            jw.InputBox.Text = Path.Combine(archive, "Scan");          // Eingang im Archiv
            Click(jw.SaveButton);
            Pump.Until(() => jw.Idle);
            Assert.Contains(L.T("der Eingang"), jw.StatusMessage);
            Assert.True(jw.StatusIsError);

            jw.InputBox.Text = scan;
            jw.TransferBox.Text = archive;                              // Transfer = Archiv
            Click(jw.SaveButton);
            Pump.Until(() => jw.Idle);
            Assert.Equal(L.F("Die Ordner des Jobs widersprechen sich: {0} und {1} sind derselbe Ordner ({2}).", L.T("der Transferordner"), L.T("der Ablageordner"), archive), jw.StatusMessage);

            jw.TransferBox.Text = Path.Combine(scan, "Zwischen");        // eigener Unterordner im Eingang: keine Vorgabe
            Click(jw.SaveButton);
            Pump.Until(() => jw.Idle);
            Assert.True(jw.StatusIsError);
            Assert.Empty(Store().All());

            jw.TransferBox.Text = Path.Combine(scan, "Transfer");        // die Vorgabe selbst: in Ordnung
            Click(jw.SaveButton);
            Pump.Until(() => jw.Idle && Store().Get("Belege") != null);
            Assert.False(jw.StatusIsError);
            w.Close();
        }

        /// <summary>Laufwerksbuchstaben verbundener Netzlaufwerke werden beim Speichern zu UNC-Pfaden (im Hintergrund, nie auf dem UI-Thread).</summary>
        [AvaloniaFact]
        public void MappedDrive_SavedAsUnc()
        {
            var platform = new FakePlatform { Unreachable = p => p.StartsWith(@"\\nas\", StringComparison.OrdinalIgnoreCase) };
            var integration = (MemorySystemIntegration)platform.Integration;
            integration.UncMap["X:"] = @"\\nas\freigabe";
            var (w, _) = Open(platform);
            var (jw, _) = Edit(w, null);
            jw.NameBox.Text = "Netz";
            jw.InputBox.Text = @"X:\Scans";
            jw.ArchiveBox.Text = @"x:\Archiv";
            jw.ErrorBox.Text = @"X:\Fehler";
            Click(jw.SaveButton);
            // I1: der Eingang ist (hier) nicht erreichbar – ob dort schon Dateien liegen, ließ sich nicht prüfen: gefragt, Standard „Zurück“
            ConfirmDialog question = WaitForConfirm(w, "Ob im Eingang „" + @"\\nas\freigabe\Scans" + "“ schon Dateien liegen, ließ sich nicht prüfen");
            Assert.True(question.FindControl<Button>("NoButton")!.IsDefault);
            Answer(question, yes: true);
            Pump.Until(() => jw.Idle && Store().Get("Netz") != null);
            InboxJob saved = Load("Netz");
            Assert.Equal(@"\\nas\freigabe\Scans", saved.InputDir);
            Assert.Equal(@"\\nas\freigabe\Archiv", saved.ArchiveRoot);
            Assert.Equal(@"\\nas\freigabe\Fehler", saved.ErrorDir);
            Assert.Equal(@"\\nas\freigabe\Scans", jw.InputBox.Text);   // das Fenster zeigt, was gespeichert ist
            Assert.False(integration.UncOnUiThread);
            Assert.Empty(platform.FsUiThreadCalls);
            // das Archiv ist (hier) nicht erreichbar: das Einlesen meldet es, der Job bleibt gespeichert
            Pump.Until(() => jw.StatusIsError && jw.StatusMessage.Contains("Netzwerkpfad nicht erreichbar"));
            w.Close();
        }

        /// <summary>
        /// Jobs immer änderbar (Hauptkonzept 5.6): jede Einstellung des Jobs lässt sich im Fenster ändern, wird gespeichert und neu geladen so
        /// gezeigt. Zeitplan und Automatik mit Vorautorisierung.
        /// </summary>
        [AvaloniaFact]
        public void EverySettingEditableLater_RoundTrip()
        {
            var platform = new FakePlatform();
            KiSettings ki = SeedKi(platform, s => s.Providers.Add(new KiProviderConfig
            {
                Id = "lokal", Name = "Ollama", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = "http://localhost:11434/v1", IsLocal = true, DefaultModel = "llama3",
            }));
            SaveJob("Anderer");
            SaveJob("Belege");
            var (w, _) = Open(platform);
            var (jw, _) = Edit(w, Load("Belege"));
            Assert.Equal(L.F("Job „{0}“ – Belegeingang", "Belege"), jw.Heading.Text);

            string input = _env.Folder("Neuer Eingang"), archive = _env.Folder("Neues Archiv"), transfer = _env.Folder("T"), error = _env.Folder("F"),
                originals = _env.Folder("O");
            jw.NameBox.Text = "Belege privat";
            jw.InputBox.Text = input;
            jw.ArchiveBox.Text = archive;
            jw.TransferBox.Text = transfer;
            jw.ErrorBox.Text = error;
            jw.OriginalsBox.Text = originals;
            jw.KeepOriginalsBox.IsChecked = false;
            jw.KeepDaysBox.Value = 14;
            jw.AddExcluded("_Bilder", subfolders: true);
            jw.AddExcluded("Alt" + Path.DirectorySeparatorChar + "2010", subfolders: true);
            jw.AddExcluded("Privat", subfolders: false);
            jw.SetOcrLanguages("deu");
            jw.OcrDpiBox.Value = 400;
            jw.OcrRotateBox.IsChecked = false;
            jw.OcrSkipTextBox.IsChecked = false;
            jw.MaxPathBox.Value = 200;
            jw.ProviderBox.SelectedIndex = jw.ProviderIndexOf("lokal");
            jw.ModelBox.Text = "llama3.1";
            jw.MaxMbBox.Value = 50;
            jw.MaxPdfPagesBox.Value = 120;
            jw.MaxExamplesBox.Value = 12;
            Pump.Until(() => true);
            // Seitenbilder, Zeitplan, Beim Öffnen prüfen, Automatik: ohne Zeitplan noch keine Erlaubnis nötig, dann je einmal bestätigen
            jw.ImagesBox.IsChecked = true;
            jw.ScheduleBox.SelectedIndex = 2;   // täglich um
            Preauth(w, confirm: true);
            jw.AtBox.Text = "07:45";
            jw.RunOnStartBox.IsChecked = true;   // gedeckt: ohne Fenster ist schon erlaubt
            jw.FilingBox.SelectedIndex = 1;
            Preauth(w, confirm: true);
            Pump.Until(() => true);
            Assert.True(jw.Dirty);
            SaveConfirmed(w, jw);

            Assert.Null(Store().Get("Belege"));
            InboxJob s = Load("Belege privat");
            Assert.Equal((input, archive, transfer, error, originals), (s.InputDir, s.ArchiveRoot, s.TransferDir, s.ErrorDir, s.OriginalsDir));
            Assert.False(s.KeepOriginals);
            Assert.Equal(14, s.KeepDays);
            Assert.Equal(["_Bilder", "Alt" + Path.DirectorySeparatorChar + "2010"], s.Excluded);
            Assert.Equal(["Privat"], s.ExcludedFolderOnly);
            Assert.Equal(("deu", 400, false, false), (s.OcrLanguages, s.OcrDpi, s.OcrRotate, s.OcrSkipText));
            Assert.Equal(200, s.MaxPathLength);
            Assert.Equal(("lokal", "llama3.1", false), (s.Route!.ProviderId, s.Route.Model, s.Route.AskEveryTime));
            Assert.True(s.SendPageImages);
            Assert.Equal(FilingMode.AutoSafe, s.Filing);
            Assert.Equal((50, 120, 12), (s.MaxMb, s.MaxPdfPages, s.MaxExamples));
            Assert.Equal(new Schedule(ScheduleKind.DailyAt, 60, new TimeOnly(7, 45)), s.Schedule);
            Assert.True(s.RunOnAppStart);
            Assert.NotNull(s.Preauth);
            Assert.True(s.PreauthCovers(ki));
            Assert.Equal((true, true, "lokal"), (s.Preauth!.Scheduled, s.Preauth.AutoChanges, s.Preauth.ProviderId));
            Assert.True(s.Preauth.Sends.HasFlag(KiData.Images));
            Close(w, jw);

            // neu geöffnet zeigt das Fenster genau das; noch einmal alles zurück (auch die eigene Route auf „wie in den KI-Einstellungen“)
            var (again, _) = Edit(w, s);
            Assert.Equal("Belege privat", again.NameBox.Text);
            Assert.Equal(2, again.ScheduleBox.SelectedIndex);
            Assert.Equal("07:45", again.AtBox.Text);
            Assert.Equal("llama3.1", again.ModelBox.Text);
            Assert.Equal([("_Bilder", true), ("Alt" + Path.DirectorySeparatorChar + "2010", true), ("Privat", false)], again.ExcludedEntries);
            Assert.Equal(["deu"], again.OcrLanguageEntries);
            again.ScheduleBox.SelectedIndex = 1;   // alle N Minuten: Zeitplan bleibt an, gedeckt
            again.MinutesBox.Value = 45;
            again.TransferBox.Text = "";            // zurück zur Vorgabe
            again.ProviderBox.SelectedIndex = 0;    // wie in den KI-Einstellungen: anderes Ziel → neu bestätigen
            Preauth(w, confirm: true);
            again.KeepOriginalsBox.IsChecked = true;
            SaveConfirmed(w, again);
            InboxJob t = Load("Belege privat");
            Assert.Equal(new Schedule(ScheduleKind.EveryMinutes, 45, new TimeOnly(7, 45)), t.Schedule);
            Assert.Equal("", t.TransferDir);
            Assert.Null(t.Route);
            Assert.True(t.KeepOriginals);
            Assert.Equal("claude", t.Preauth!.ProviderId);
            Assert.True(t.PreauthCovers(ki));
            w.Close();
        }

        /// <summary>
        /// Ausgeschlossene Ablageordner und Sprachen als Listen: „+“ wählt einen Ordner der Ablage (relativ gespeichert; außerhalb oder ohne
        /// Ablageordner eine Meldung, doppelt nur einmal), „Unterordner einschließen“ trennt Teilbaum und Einzelordner, „−“ entfernt;
        /// Sprachen mit „+“ verbunden. Jede Beschriftung hat eine Mouse-over-Hilfe.
        /// </summary>
        [AvaloniaFact]
        public void Lists_ExcludedFoldersAndLanguages()
        {
            var (w, _) = Open(new FakePlatform());
            var (jw, _) = Edit(w, null);
            string archive = _env.Folder("Ablage"), inside = _env.Folder(Path.Combine("Ablage", "Bilder")), outside = _env.Folder("Woanders");
            string? next = inside;
            jw.PickFolder = _ => Task.FromResult<string?>(next);

            Click(jw.ExcludedAdd);   // ohne Ablageordner
            Pump.Until(() => jw.Idle);
            Assert.Equal(L.T("Bitte zuerst den Ablageordner angeben – ausgeschlossen werden Ordner darin."), jw.StatusMessage);
            Assert.Empty(jw.ExcludedEntries);

            jw.ArchiveBox.Text = archive;
            Click(jw.ExcludedAdd);
            Pump.Until(() => jw.ExcludedEntries.Count == 1);
            Assert.Equal(("Bilder", true), jw.ExcludedEntries[0]);
            Assert.False(jw.ExcludedEmpty.IsVisible);
            Click(jw.ExcludedAdd);   // schon da
            Pump.Until(() => jw.StatusMessage == L.F("„{0}“ ist schon ausgeschlossen.", "Bilder"));
            Assert.Single(jw.ExcludedEntries);
            next = outside;
            Click(jw.ExcludedAdd);
            Pump.Until(() => jw.StatusIsError);
            Assert.Equal(L.F("„{0}“ liegt nicht im Ablageordner „{1}“ – ausschließen lassen sich nur Ordner darin.", outside, archive), jw.StatusMessage);
            Assert.Single(jw.ExcludedEntries);

            jw.SetExcludedSubfolders(0, false);
            Pump.Until(() => true);
            Assert.Equal((string[])[], jw.Draft.Excluded);
            Assert.Equal(["Bilder"], jw.Draft.ExcludedFolderOnly);
            jw.RemoveExcludedAt(0);
            Pump.Until(() => true);
            Assert.Empty(jw.Draft.ExcludedFolderOnly);
            Assert.True(jw.ExcludedEmpty.IsVisible);

            Click(jw.OcrLanguageAdd);
            Pump.Until(() => jw.OcrLanguageEntries.Count == 3);
            jw.SetOcrLanguages("deu", "fra", " ");
            Pump.Until(() => true);
            Assert.Equal("deu+fra", jw.Draft.OcrLanguages);
            jw.RemoveOcrLanguageAt(0);
            Pump.Until(() => true);
            Assert.Equal("fra", jw.Draft.OcrLanguages);

            // Mouse-over-Hilfe auch auf den Beschriftungen
            foreach (Control c in new Control[] { jw.InputLabel, jw.TransferLabel, jw.ArchiveLabel, jw.ErrorLabel, jw.ExcludedLabel, jw.OcrLanguagesLabel,
                jw.KeepOriginalsBox, jw.OriginalsBox, jw.ExcludedAdd, jw.OcrLanguageAdd, jw.SaveButton, jw.CloseButton })
                Assert.NotNull(ToolTip.GetTip(c));
            w.Close();
        }

        // ---------- Vorautorisierung ----------

        /// <summary>
        /// Zeitplan oder automatisches Ablegen einschalten öffnet die Vorautorisierung (was gesendet wird, bei Automatik was ohne Rückfrage
        /// geändert wird, Pflicht-Kästchen); Abbrechen lässt die Schalter aus. Bestätigt: Zustimmung des Jobs im Tor, Vorautorisierung gespeichert,
        /// Autostart folgt den Jobs.
        /// </summary>
        [AvaloniaFact]
        public void ScheduleOn_RequiresPreauth_CancelKeepsOff()
        {
            var platform = new FakePlatform();
            KiSettings ki = SeedKi(platform);
            InboxJob job = SaveJob("Belege");
            var integration = (MemorySystemIntegration)platform.Integration;
            string entry = AutostartPolicy.EntryName(_env.SettingsDir);
            var (w, rt) = Open(platform, trayAtLogon: true);
            var (jw, _) = Edit(w, Load("Belege"));
            Assert.False(jw.RevokeButton.IsEnabled);
            Assert.Equal(L.T("Keine Erlaubnis für Läufe ohne Fenster – Zeitplan und automatisches Ablegen fragen beim Einschalten danach."), jw.PreauthText.Text);

            jw.ScheduleBox.SelectedIndex = 1;   // alle N Minuten
            var (dw, pd) = WaitForDialog<PreauthDialog>(w);
            KiData sends = KiData.Content | KiData.Hints | KiData.Names | KiData.FileList;
            Assert.Equal(rt.Services.Ki!.DescribeSend(KiFeature.Inbox, sends, null), pd.SendBlock.Text);
            Assert.Contains("Claude", pd.SendBlock.Text);
            Assert.Equal(InboxPrivacy.Describe(ki.Providers[0], 5, false), pd.DetailBlock.Text);
            Assert.True(pd.ScheduledBlock.IsVisible);
            Assert.False(pd.AutoBlock.IsVisible);
            Pump.Until(() => pd.AcceptsInput);
            Assert.False(pd.ConfirmButton.IsEnabled);
            Click(pd.CancelButton);
            Pump.Until(() => !dw.IsVisible);
            Pump.Until(() => jw.ScheduleBox.SelectedIndex == 0);
            Assert.Equal(ScheduleKind.Off, jw.Draft.Schedule.Kind);
            Assert.Null(jw.Draft.Preauth);
            Assert.Empty(Consents());

            // automatisches Ablegen: dazu „was ohne Rückfrage geändert wird“
            jw.FilingBox.SelectedIndex = 1;
            var (dw2, pd2) = WaitForDialog<PreauthDialog>(w);
            Assert.True(pd2.AutoBlock.IsVisible);
            Assert.Equal(AutoText, pd2.AutoBlock.Text);
            Pump.Until(() => pd2.AcceptsInput);
            pd2.AllowBox.IsChecked = true;
            Click(pd2.ConfirmButton);
            Pump.Until(() => !dw2.IsVisible && jw.Draft.Preauth != null);
            Assert.Equal(1, jw.FilingBox.SelectedIndex);
            Assert.True(jw.Draft.Preauth!.AutoChanges);
            Assert.False(jw.Draft.Preauth.Scheduled);
            KiConsent c = Assert.Single(Consents());
            Assert.Equal((KiFeature.Inbox, "claude", job.Id.ToString("N"), sends), (c.Feature, c.ProviderId, c.JobId, c.Sends));
            Assert.True(jw.RevokeButton.IsEnabled);

            // Zeitplan dazu: ohne Fenster ist noch nicht erlaubt – erneut fragen
            jw.ScheduleBox.SelectedIndex = 1;
            Preauth(w, confirm: true);
            Pump.Until(() => jw.Draft.Preauth!.Scheduled);
            Assert.False(integration.GetAutostart(entry));
            SaveConfirmed(w, jw);

            InboxJob saved = Load("Belege");
            Assert.Equal(ScheduleKind.EveryMinutes, saved.Schedule.Kind);
            Assert.Equal(FilingMode.AutoSafe, saved.Filing);
            Assert.True(saved.PreauthCovers(ki));
            Assert.Equal((ki.Providers[0].TargetKey(), "claude-opus-5-5"), (saved.Preauth!.Target, saved.Preauth.Model));
            // nach dem Speichern folgt der Autostart-Eintrag den Jobs
            Pump.Until(() => integration.GetAutostart(entry));
            w.Close();
        }

        /// <summary>Mehr senden als bestätigt (Seitenbilder) bei eingeschaltetem Zeitplan: erneut bestätigen; abgebrochen ist der Zeitplan aus.</summary>
        [AvaloniaFact]
        public void ImagesOn_AfterPreauth_ReconfirmRequired()
        {
            var platform = new FakePlatform();
            KiSettings ki = SeedKi(platform);
            SaveJob("Belege", j =>
            {
                j.Schedule = new Schedule(ScheduleKind.EveryMinutes, 30);
                Authorize(j, ki);
            });
            var (w, _) = Open(platform);
            var (jw, _) = Edit(w, Load("Belege"));
            Assert.StartsWith(L.T("Erlaubt am"), jw.PreauthText.Text);
            Assert.Equal(1, jw.ScheduleBox.SelectedIndex);

            jw.ImagesBox.IsChecked = true;
            var (_, pd) = WaitForDialog<PreauthDialog>(w);
            Assert.Contains(L.T("Seitenbilder"), pd.SendBlock.Text);
            Assert.Contains(L.T("Seitenbilder"), pd.DetailBlock.Text);
            Preauth(w, confirm: false);
            Pump.Until(() => jw.ScheduleBox.SelectedIndex == 0);
            Assert.Equal(true, jw.ImagesBox.IsChecked);                 // die Änderung bleibt, nur ohne Fenster läuft nichts mehr
            Assert.False(jw.Draft.Preauth!.Sends.HasFlag(KiData.Images));  // die alte Erlaubnis bleibt, deckt aber keine Bilder

            jw.ScheduleBox.SelectedIndex = 1;
            Preauth(w, confirm: true);
            Pump.Until(() => jw.Draft.Preauth!.Sends.HasFlag(KiData.Images));
            SaveConfirmed(w, jw);
            InboxJob saved = Load("Belege");
            Assert.True(saved.SendPageImages);
            Assert.True(saved.PreauthCovers(ki));
            Assert.Contains(Consents(), c => c.JobId == saved.Id.ToString("N") && c.Sends.HasFlag(KiData.Images));
            w.Close();
        }

        /// <summary>„Erlaubnis entziehen“: Vorautorisierung weg (gespeichert), Zustimmung des Jobs zurückgenommen, Zeitplan und Automatik aus, Autostart folgt.</summary>
        [AvaloniaFact]
        public void Revoke_TurnsOffScheduleAndAuto()
        {
            var platform = new FakePlatform();
            KiSettings ki = SeedKi(platform);
            InboxJob job = SaveJob("Belege", j =>
            {
                j.Schedule = new Schedule(ScheduleKind.DailyAt, 60, new TimeOnly(7, 30));
                j.RunOnAppStart = true;
                j.Filing = FilingMode.AutoSafe;
                Authorize(j, ki);
            });
            var integration = (MemorySystemIntegration)platform.Integration;
            string entry = AutostartPolicy.EntryName(_env.SettingsDir);
            var (w, _) = Open(platform, trayAtLogon: true);
            _ = w.ApplyAutostartAsync();
            Pump.Until(() => integration.GetAutostart(entry));
            var (jw, result) = Edit(w, Load("Belege"));
            Assert.True(jw.RevokeButton.IsEnabled);
            Assert.Single(Consents());

            Click(jw.RevokeButton);
            Pump.Until(() => jw.Idle && Load("Belege").Preauth == null);
            InboxJob saved = Load("Belege");
            Assert.Equal(ScheduleKind.Off, saved.Schedule.Kind);
            Assert.False(saved.RunOnAppStart);
            Assert.Equal(FilingMode.ProposalList, saved.Filing);
            Assert.Empty(Consents());
            Assert.Equal((0, false, 0), (jw.ScheduleBox.SelectedIndex, jw.RunOnStartBox.IsChecked == true, jw.FilingBox.SelectedIndex));
            Assert.False(jw.RevokeButton.IsEnabled);
            Assert.False(jw.StatusIsError);
            Pump.Until(() => !integration.GetAutostart(entry));
            // nichts weiter geändert: Schließen fragt nicht
            Close(w, jw);
            Pump.Until(() => result.IsCompleted);
            Assert.Null(result.Result!.Preauth);
            Assert.Equal(job.Id, result.Result.Id);
            w.Close();
        }

        /// <summary>Lässt sich die Zustimmung nicht speichern, bleibt alles aus: keine Vorautorisierung, Schalter aus, Meldung im Fenster.</summary>
        [AvaloniaFact]
        public void PreauthConfirmFails_SwitchesStayOff()
        {
            var platform = new FakePlatform();
            SeedKi(platform);
            SaveJob("Belege");
            Directory.CreateDirectory(ConsentPath);   // ki-consent.json ist ein Ordner: nicht zu schreiben
            var (w, _) = Open(platform);
            var (jw, _) = Edit(w, Load("Belege"));
            jw.ScheduleBox.SelectedIndex = 3;   // beim Anmelden
            Preauth(w, confirm: true);
            Pump.Until(() => jw.Idle && jw.StatusIsError);
            Assert.StartsWith(L.F("Die Erlaubnis ließ sich nicht speichern: {0}", ""), jw.StatusMessage);
            Assert.Equal(0, jw.ScheduleBox.SelectedIndex);
            Assert.Null(jw.Draft.Preauth);
            Assert.Equal(ScheduleKind.Off, jw.Draft.Schedule.Kind);
            Assert.False(jw.RevokeButton.IsEnabled);
            w.Close();
        }

        /// <summary>
        /// M3: „Erlaubnis entziehen“ nimmt zuerst die Zustimmung im Tor zurück – lässt sich die Job-Datei danach nicht ändern (schreibgeschützt),
        /// sendet der Job ohne Fenster trotzdem nichts mehr, und die Statuszeile sagt, was in der Datei noch steht.
        /// </summary>
        [AvaloniaFact]
        public void Revoke_JobFileNotWritable_GateConsentGone_StatusSays()
        {
            var platform = new FakePlatform();
            KiSettings ki = SeedKi(platform);
            InboxJob job = SaveJob("Belege", j =>
            {
                j.Schedule = new Schedule(ScheduleKind.EveryMinutes, 30);
                Authorize(j, ki);
            });
            KiData sends = job.Preauth!.Sends;
            string jobId = job.Id.ToString("N");
            string file = Path.Combine(_env.SettingsDir, JobStore.FolderName, "Belege.json");
            File.SetAttributes(file, FileAttributes.ReadOnly);
            try
            {
                var (w, rt) = Open(platform);
                KiGate gate = rt.Services.Ki!.Gate;
                Assert.Equal(KiGateResult.Allowed, gate.Check(KiFeature.Inbox, sends, false, jobId));
                var (jw, _) = Edit(w, Load("Belege"));
                Click(jw.RevokeButton);
                Pump.Until(() => jw.Idle);
                Assert.True(jw.StatusIsError);
                Assert.Contains(L.T("Dort stehen Zeitplan und automatisches Ablegen noch an – ohne Zustimmung sendet der Job ohne Fenster trotzdem nichts. Bitte speichern, sobald die Datei wieder beschreibbar ist."), jw.StatusMessage);
                // die Zustimmung ist weg: der nächste Lauf sendet nichts – die Datei steht unverändert
                Assert.Empty(Consents());
                Assert.Equal(KiGateResult.Denied, gate.Check(KiFeature.Inbox, sends, false, jobId));
                InboxJob stored = Load("Belege");
                Assert.NotNull(stored.Preauth);
                Assert.Equal(ScheduleKind.EveryMinutes, stored.Schedule.Kind);
                // das Fenster zeigt den entzogenen Stand und gilt als ungespeichert
                Assert.Equal(0, jw.ScheduleBox.SelectedIndex);
                Assert.False(jw.RevokeButton.IsEnabled);
                Assert.True(jw.Dirty);
                w.Close();
            }
            finally { File.SetAttributes(file, FileAttributes.Normal); }
        }

        /// <summary>M7: Ein neuer Job, der nie gespeichert wird, hinterlässt beim Schließen keine Zustimmung im Tor.</summary>
        [AvaloniaFact]
        public void NewJob_ClosedUnsaved_ConsentForgotten()
        {
            var platform = new FakePlatform();
            SeedKi(platform);
            var (w, _) = Open(platform);
            var (jw, _) = Edit(w, null);
            jw.ScheduleBox.SelectedIndex = 1;
            Preauth(w, confirm: true);
            Pump.Until(() => jw.Idle && jw.Draft.Preauth != null);
            string jobId = jw.Draft.Id.ToString("N");
            Assert.Contains(Consents(), c => c.JobId == jobId);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Answer(WaitForConfirm(w, L.T("Die Änderungen am Job sind nicht gespeichert.")), yes: true);
            Pump.Until(() => jw.IsClosed);
            Pump.Until(() => !Consents().Any(c => c.JobId == jobId));
            Assert.Empty(Store().All());
            w.Close();
        }

        /// <summary>
        /// Wirksame Route mit „Jedes Mal fragen“ (Festlegung R23): dauerhafter Hinweis, Zeitplan, Beim Öffnen prüfen und Automatik aus und nicht
        /// einschaltbar – auch für eine eigene Route des Jobs. Hatte die Job-Datei die Schalter noch an, zeigt das Fenster sie aus, gilt als
        /// ungespeichert (Schließen fragt, Speichern schreibt „aus“) und sagt warum (M8).
        /// </summary>
        [AvaloniaFact]
        public void AskEveryTimeRoute_HintShown_ScheduleAndAutoLocked()
        {
            var platform = new FakePlatform();
            SeedKi(platform, s => s.Routes[KiFeature.Inbox].AskEveryTime = true);
            SaveJob("Belege", j =>
            {
                j.Schedule = new Schedule(ScheduleKind.EveryMinutes, 30);   // aus der Zeit vor „Jedes Mal fragen“
                j.Filing = FilingMode.AutoSafe;
            });
            var (w, _) = Open(platform);
            var (jw, _) = Edit(w, Load("Belege"));
            Assert.True(jw.AskEveryTimeHint.IsVisible);
            Assert.Equal(AskEveryTimeText, jw.AskEveryTimeHint.Text);
            Assert.Equal((0, 0), (jw.ScheduleBox.SelectedIndex, jw.FilingBox.SelectedIndex));
            Assert.False(jw.ScheduleBox.IsEnabled);
            Assert.False(jw.FilingBox.IsEnabled);
            Assert.False(jw.RunOnStartBox.IsEnabled);
            // die Job-Datei hat sie noch an: ungespeichert, mit Grund; Schließen fragt
            Assert.True(jw.Dirty);
            Assert.Equal(L.T("Wegen ‚Jedes Mal fragen‘ sind Zeitplan und automatisches Ablegen hier aus – erst mit dem Speichern auch in der Job-Datei."), jw.StatusMessage);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Answer(WaitForConfirm(w, L.T("Die Änderungen am Job sind nicht gespeichert.")), yes: false);
            Assert.False(jw.IsClosed);

            // eigene Route ohne „Jedes Mal fragen“: wieder einschaltbar; mit: wieder gesperrt
            jw.ProviderBox.SelectedIndex = jw.ProviderIndexOf("claude");
            Pump.Until(() => !jw.AskEveryTimeHint.IsVisible);
            Assert.True(jw.ScheduleBox.IsEnabled);
            Assert.True(jw.AskEveryTimeBox.IsEnabled);
            jw.AskEveryTimeBox.IsChecked = true;
            Pump.Until(() => jw.AskEveryTimeHint.IsVisible);
            Assert.False(jw.ScheduleBox.IsEnabled);
            Assert.False(jw.FilingBox.IsEnabled);
            Assert.DoesNotContain(w.OwnedWindows, x => x.IsVisible);   // keine Vorautorisierung gefragt

            SaveConfirmed(w, jw);
            InboxJob saved = Load("Belege");
            Assert.Equal(ScheduleKind.Off, saved.Schedule.Kind);
            Assert.Equal(FilingMode.ProposalList, saved.Filing);
            Assert.True(saved.Route!.AskEveryTime);
            Assert.Null(saved.Preauth);
            Assert.False(jw.Dirty);
            w.Close();
        }

        /// <summary>
        /// I1: „Jedes Mal fragen“ gehört zu einem Anbieter. Eigene Route mit „Jedes Mal fragen“, dann „Aus“: ohne Anbieter sendet der Job nichts –
        /// kein Hinweis, Zeitplan und Automatik einschaltbar (ohne Vorautorisierung), gespeichert ohne „Jedes Mal fragen“; neu geöffnet nicht gesperrt.
        /// </summary>
        [AvaloniaFact]
        public void AskEveryTimeOwnRoute_ThenOff_NotLocked()
        {
            var platform = new FakePlatform();
            SeedKi(platform);
            SaveJob("Belege");
            var (w, _) = Open(platform);
            var (jw, _) = Edit(w, Load("Belege"));
            jw.ProviderBox.SelectedIndex = jw.ProviderIndexOf("claude");
            jw.AskEveryTimeBox.IsChecked = true;
            Pump.Until(() => jw.AskEveryTimeHint.IsVisible && !jw.ScheduleBox.IsEnabled);

            jw.ProviderBox.SelectedIndex = jw.ProviderIndexOf("");   // Aus – dieser Job benutzt keine KI
            Pump.Until(() => !jw.AskEveryTimeHint.IsVisible);
            Assert.True(jw.ScheduleBox.IsEnabled);
            Assert.True(jw.FilingBox.IsEnabled);
            Assert.True(jw.RunOnStartBox.IsEnabled);
            Assert.NotEqual(true, jw.AskEveryTimeBox.IsChecked);
            jw.ScheduleBox.SelectedIndex = 1;   // ohne Anbieter: keine Vorautorisierung nötig
            Pump.Until(() => jw.Idle);
            Assert.DoesNotContain(w.OwnedWindows, x => x.IsVisible);
            Assert.Equal(1, jw.ScheduleBox.SelectedIndex);
            SaveConfirmed(w, jw);
            InboxJob saved = Load("Belege");
            Assert.Equal(("", false), (saved.Route!.ProviderId, saved.Route.AskEveryTime));
            Assert.Equal(ScheduleKind.EveryMinutes, saved.Schedule.Kind);
            Close(w, jw);

            // auch eine von Hand so gespeicherte Route (ohne Anbieter, mit „Jedes Mal fragen“) sperrt nicht
            InboxJob hand = Load("Belege");
            hand.Route!.AskEveryTime = true;
            Store().Save(hand, hand.Name);
            var (again, _) = Edit(w, Load("Belege"));
            Assert.False(again.AskEveryTimeHint.IsVisible);
            Assert.True(again.ScheduleBox.IsEnabled);
            Assert.Equal(1, again.ScheduleBox.SelectedIndex);
            Assert.False(again.Dirty);
            w.Close();
        }

        /// <summary>„Was gesendet wird“ ist dauerhaft sichtbar; „lokal“ nur über StaysLocal (als lokal eingerichtet und mit lokaler Adresse).</summary>
        [AvaloniaFact]
        public void PrivacyBox_LocalProvider()
        {
            var platform = new FakePlatform();
            var ollama = new KiProviderConfig { Id = "ollama", Name = "Ollama", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = "http://localhost:11434/v1", IsLocal = true, DefaultModel = "llama3" };
            var remote = new KiProviderConfig { Id = "fern", Name = "Fern", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = "https://ki.example.com/v1", IsLocal = true, DefaultModel = "x" };
            SeedKi(platform, s =>
            {
                s.Providers.Add(ollama);
                s.Providers.Add(remote);
                s.Routes[KiFeature.Inbox] = new KiRoute { ProviderId = "ollama" };
            });
            SaveJob("Belege");
            var (w, _) = Open(platform);
            var (jw, _) = Edit(w, Load("Belege"));
            Assert.Equal(InboxPrivacy.Describe(ollama, 5, false), jw.PrivacyText.Text);
            Assert.Contains(L.F("{0} ist als lokal eingerichtet – die Daten bleiben im eigenen Rechner bzw. Netz.", "Ollama"), jw.PrivacyText.Text);

            jw.ProviderBox.SelectedIndex = jw.ProviderIndexOf("fern");   // als lokal markiert, aber entfernte Adresse
            Pump.Until(() => jw.PrivacyText.Text == InboxPrivacy.Describe(remote, 5, false));
            Assert.DoesNotContain(L.T("bleibt im eigenen Rechner bzw. Netz"), jw.PrivacyText.Text);
            Assert.DoesNotContain("lokal", jw.PrivacyText.Text);

            jw.ImagesBox.IsChecked = true;
            Pump.Until(() => jw.PrivacyText.Text == InboxPrivacy.Describe(remote, 5, true));
            jw.ProviderBox.SelectedIndex = 1;   // aus
            Pump.Until(() => jw.PrivacyText.Text == L.T("Ohne KI-Anbieter sendet dieser Job nichts: Die Dateien werden geprüft und texterkannt und warten im Transferordner auf Benennung von Hand."));
            Assert.True(jw.PrivacyText.IsVisible);
            w.Close();
        }

        // ---------- Folgen beim Speichern ----------

        /// <summary>
        /// Ordner geändert, im bisherigen liegen Dateien: Frage „verschieben“ oder „liegen lassen“. Liegen lassen vermerkt den bisherigen Ordner
        /// (der Job arbeitet ihn weiter ab); verschieben geht über die Warteschlange und vermerkt ihn ebenso, wenn für die Rolle kein anderer
        /// vermerkt ist (R37); sonst gibt es nur „verschieben“, und der Vermerk bleibt.
        /// </summary>
        [AvaloniaFact]
        public void FolderChangedWithFiles_MoveOrKeep_KeepSetsLegacy()
        {
            var platform = new FakePlatform();
            InboxJob job = SaveJob("Belege");
            File.WriteAllText(Path.Combine(job.InputDir, "scan1.pdf"), "%PDF-1.4");
            File.WriteAllText(Path.Combine(job.InputDir, "scan2.pdf"), "%PDF-1.4");
            string neu = _env.Folder("Neuer Eingang");
            var (w, rt) = Open(platform);
            var (jw, _) = Edit(w, Load("Belege"));
            jw.InputBox.Text = neu;
            Click(jw.SaveButton);
            ConfirmDialog q = WaitForConfirm(w, L.F("Im {0} „{1}“ liegen noch {2}.", L.T("bisherigen Eingang"), job.InputDir, Format.Counts(2, 0)));
            Assert.True(q.FindControl<Button>("NoButton")!.IsDefault);   // liegen lassen ist die sichere Wahl
            Assert.Equal(L.T("_Liegen lassen"), q.FindControl<Button>("NoButton")!.Content);
            Answer(q, yes: false);
            ConfirmDialog summary = WaitForConfirm(w, Summary);
            Assert.Contains(L.T("Die Dateien bleiben dort; der Job arbeitet sie weiter ab."), summary.Message);
            Answer(summary, yes: true);
            Pump.Until(() => jw.Idle && Load("Belege").InputDir == neu);
            InboxJob saved = Load("Belege");
            Assert.Equal(job.InputDir, saved.Legacy.Input);
            Assert.True(File.Exists(Path.Combine(job.InputDir, "scan1.pdf")));
            Assert.DoesNotContain(rt.Services.Queue!.Jobs, j => j is MoveJob);

            // eigener Transferordner, im bisherigen (Vorgabe im neuen Eingang) liegt ein Beleg: verschieben
            string oldTransfer = Directory.CreateDirectory(Path.Combine(neu, InboxJob.TransferFolder)).FullName;
            File.WriteAllText(Path.Combine(oldTransfer, "beleg.pdf"), "%PDF-1.4");
            string transfer = _env.Folder("Transfer neu");
            jw.TransferBox.Text = transfer;
            Click(jw.SaveButton);
            ConfirmDialog move = WaitForConfirm(w, L.F("Im {0} „{1}“ liegen noch {2}.", L.T("bisherigen Transferordner"), oldTransfer, Format.Counts(1, 0)));
            Assert.Contains(L.T("Verschobene Belege werden neu vorgeschlagen."), move.Message);
            Answer(move, yes: true);
            summary = WaitForConfirm(w, Summary);
            Assert.Contains(L.F("Die Dateien werden nach „{0}“ verschoben; was dabei liegen bleibt (Konflikt, Fehler, Abbruch), arbeitet der Job im bisherigen Ordner weiter ab, bis er leer ist.", transfer), summary.Message);
            Answer(summary, yes: true);
            Pump.Until(() => jw.Idle && File.Exists(Path.Combine(transfer, "beleg.pdf")));
            Assert.False(File.Exists(Path.Combine(oldTransfer, "beleg.pdf")));
            saved = Load("Belege");
            Assert.Equal(transfer, saved.TransferDir);
            // R37: auch verschoben bleibt der bisherige Ordner vermerkt – was der Auftrag nicht schafft, arbeitet der Job dort weiter ab
            Assert.Equal(oldTransfer, saved.Legacy.Transfer);
            Assert.Equal(job.InputDir, saved.Legacy.Input);
            Assert.Contains(rt.Services.Queue!.Jobs, j => j is MoveJob);

            // Eingang noch einmal geändert, der vermerkte bisherige Eingang ist noch nicht abgearbeitet: nur verschieben, sein Vermerk bleibt
            File.WriteAllText(Path.Combine(neu, "scan3.pdf"), "%PDF-1.4");
            string third = _env.Folder("Dritter Eingang");
            jw.InputBox.Text = third;
            Click(jw.SaveButton);
            ConfirmDialog only = WaitForConfirm(w, L.F("Im {0} „{1}“ liegen noch {2}.", L.T("bisherigen Eingang"), neu, Format.Counts(1, 0)));
            Assert.Equal(L.T("_Zurück"), only.FindControl<Button>("NoButton")!.Content);
            Answer(only, yes: true);
            summary = WaitForConfirm(w, Summary);
            Assert.Contains(L.F("Die Dateien werden nach „{0}“ verschoben.", third), summary.Message);
            Answer(summary, yes: true);
            Pump.Until(() => jw.Idle && File.Exists(Path.Combine(third, "scan3.pdf")));
            saved = Load("Belege");
            Assert.Equal(third, saved.InputDir);
            Assert.Equal(job.InputDir, saved.Legacy.Input);
            w.Close();
        }

        /// <summary>
        /// M6: Der neue Eingang liegt in einem Unterordner des bisherigen, dort liegt noch ein Scan. „Liegen lassen“ ergäbe einen ungültigen Job
        /// (die neuen Vorgabe-Unterordner lägen im vermerkten bisherigen Eingang) – die Frage bietet es gar nicht an und sagt warum; verschoben
        /// wird ohne Vermerk, gespeichert wird ohne Fehler.
        /// </summary>
        [AvaloniaFact]
        public void InputMovedIntoOldInput_OnlyMoveOffered_SavedWithoutLegacy()
        {
            var platform = new FakePlatform();
            InboxJob job = SaveJob("Belege");
            File.WriteAllText(Path.Combine(job.InputDir, "scan1.pdf"), "%PDF-1.4");
            string inner = Directory.CreateDirectory(Path.Combine(job.InputDir, "Neu")).FullName;
            var (w, rt) = Open(platform);
            var (jw, _) = Edit(w, Load("Belege"));
            jw.InputBox.Text = inner;
            Click(jw.SaveButton);
            ConfirmDialog q = WaitForConfirm(w, L.F("Im {0} „{1}“ liegen noch {2}.", L.T("bisherigen Eingang"), job.InputDir, Format.Counts(1, 0)));
            Assert.Contains("Liegen lassen geht hier nicht: Die Ordner des Jobs widersprechen sich", q.Message);
            Assert.Equal(L.T("_Zurück"), q.FindControl<Button>("NoButton")!.Content);
            Answer(q, yes: true);
            ConfirmDialog summary = WaitForConfirm(w, Summary);
            Assert.Contains(L.F("Die Dateien werden nach „{0}“ verschoben.", inner), summary.Message);
            Answer(summary, yes: true);
            Pump.Until(() => jw.Idle && File.Exists(Path.Combine(inner, "scan1.pdf")));
            Assert.False(jw.StatusIsError);
            InboxJob saved = Load("Belege");
            Assert.Equal(inner, saved.InputDir);
            Assert.Null(saved.Legacy.Input);
            Assert.Contains(rt.Services.Queue!.Jobs, j => j is MoveJob);
            w.Close();
        }

        /// <summary>
        /// I1: Liegen im Eingang eines neuen Jobs schon Dateien (z. B. der Desktop als Eingang), fragt das Speichern vorher – mit Zahl und Folge
        /// (Nicht-PDFs in den Fehlerordner, Originale später in den Papierkorb). Standard ist „Zurück“: nichts gespeichert. Erst „Speichern“
        /// legt den Job an. Gezählt wird im Hintergrund.
        /// </summary>
        [AvaloniaFact]
        public void NewJob_InputWithFiles_AskedFirst_DefaultBack()
        {
            var (w, _) = Open(new FakePlatform());
            var (jw, _) = Edit(w, null);
            jw.NameBox.Text = "Belege";
            string input = _env.Folder("Desktop", "Brief.docx", "Rechnung.pdf");
            jw.InputBox.Text = input;
            jw.ArchiveBox.Text = _env.Folder("Archiv");
            string start = L.F("Im Eingang „{0}“ liegen schon {1}.", input, Format.Counts(2, 0));

            Click(jw.SaveButton);
            ConfirmDialog q = WaitForConfirm(w, start);
            Assert.Contains(L.T("Nicht-PDFs kommen in den Fehlerordner"), q.Message);
            Button no = q.FindControl<Button>("NoButton")!;
            Assert.True(no.IsDefault);
            Assert.Equal(L.T("_Zurück"), no.Content);
            Assert.Equal(L.T("_Speichern"), q.FindControl<Button>("YesButton")!.Content);
            Answer(q, yes: false);
            Pump.Until(() => jw.Idle);
            Assert.Equal(L.T("Nicht gespeichert."), jw.StatusMessage);
            Assert.Empty(Store().All());

            Click(jw.SaveButton);
            Answer(WaitForConfirm(w, start), yes: true);
            Pump.Until(() => jw.Idle && Store().Get("Belege") != null);
            Assert.Equal(input, Load("Belege").InputDir);
            w.Close();
        }

        /// <summary>
        /// I1: „Verschieben“ beim Wechsel des Ordners der Originale vermerkt die verschobenen Originale an ihrem neuen Ort (Originale.json) – nur
        /// die, die der Eingang dorthin gebracht und vermerkt hatte; eine fremde Datei bleibt ohne Vermerk (sie läuft nie ab).
        /// </summary>
        [AvaloniaFact]
        public void OriginalsFolderMoved_RecordedOriginalsRecordedAtNewPlace()
        {
            var platform = new FakePlatform();
            InboxJob job = SaveJob("Belege");
            string old = Directory.CreateDirectory(Path.Combine(job.InputDir, InboxJob.OriginalsFolder)).FullName;
            string mine = Path.Combine(old, "Scan1.pdf"), foreign = Path.Combine(old, "Fremd.pdf");
            File.WriteAllText(mine, "%PDF-1.4");
            File.WriteAllText(foreign, "%PDF-1.4 fremd");
            string ledger = Path.Combine(JobDir("Belege"), "Originale.json");
            Directory.CreateDirectory(JobDir("Belege"));
            File.WriteAllText(ledger, System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, DateTime> { [mine] = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc) }));
            string neu = _env.Folder("Neue Originale");
            var (w, _) = Open(platform);
            var (jw, _) = Edit(w, Load("Belege"));
            jw.OriginalsBox.Text = neu;

            Click(jw.SaveButton);
            Answer(WaitForConfirm(w, L.F("Im {0} „{1}“ liegen noch {2}.", L.T("bisherigen Ordner der Originale"), old, Format.Counts(2, 0))), yes: true);
            Answer(WaitForConfirm(w, Summary), yes: true);
            string moved = Path.Combine(neu, "Scan1.pdf");
            // Ursache des Wacklers: Originale.json wird unter der Sperre (FileLock) atomar ersetzt; ein Leser ohne Sperre – hier die
            // Warteschleife des Tests, die laufend las – hält die Datei im ungünstigen Augenblick offen, das Ersetzen scheitert, und der
            // Vermerk des verschobenen Originals geht verloren (das Programm lässt das Original dann lieber ohne Ablauf liegen). Gelesen wird
            // deshalb wie vom Programm: unter derselben Sperre.
            Dictionary<string, DateTime> Recorded()
            {
                using (FileLock.Acquire(ledger, TimeSpan.FromSeconds(5)))
                {
                    if (!File.Exists(ledger)) return new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
                    var read = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, DateTime>>(File.ReadAllText(ledger));
                    return new Dictionary<string, DateTime>(read ?? new Dictionary<string, DateTime>(), StringComparer.OrdinalIgnoreCase);
                }
            }
            try
            {
                Pump.Until(() => jw.Idle && File.Exists(moved) && File.Exists(Path.Combine(neu, "Fremd.pdf")) && Recorded().ContainsKey(moved));
            }
            catch (TimeoutException)
            {
                // sagt, welcher Teil fehlte (ein Fehlschlag allein sagte nur „Bedingung nicht erreicht“)
                throw new Xunit.Sdk.XunitException($"Zeitgrenze: Idle={jw.Idle}, verschoben={File.Exists(moved)}, fremd={File.Exists(Path.Combine(neu, "Fremd.pdf"))}, "
                    + $"Vermerke=[{string.Join("; ", Recorded().Keys)}], Status=\"{jw.StatusMessage}\"");
            }
            Dictionary<string, DateTime> since = Recorded();
            Assert.False(since.ContainsKey(Path.Combine(neu, "Fremd.pdf")));
            Assert.False(since.ContainsKey(mine));
            Assert.Equal(neu, Load("Belege").OriginalsDir);
            w.Close();
        }

        /// <summary>
        /// M4: Einlesen des Archivs mit Fortschritt und „Einlesen abbrechen“; ein zweites Speichern während des Einlesens bricht das alte still ab
        /// (Fortschritt und Statuszeile gehören dem neuen); Schließen bricht ein laufendes Einlesen ab – danach wird nichts mehr gespeichert.
        /// </summary>
        [AvaloniaFact]
        public void ArchiveRead_Progress_Cancel_NoOverlap_CloseCancels()
        {
            using var gate = new ManualResetEventSlim(false);
            var platform = new FakePlatform
            {
                EnumerateGate = gate,
                EnumerateGated = d => string.Equals(Path.GetFileName(d), "Langsam", StringComparison.OrdinalIgnoreCase),
            };
            string archive = _env.Folder("Archiv", "A - Brief - 240101.pdf", "B - Brief - 240102.pdf");
            Directory.CreateDirectory(Path.Combine(archive, "Langsam"));
            string archive2 = _env.Folder("Archiv2", "C - Brief - 240103.pdf");
            Directory.CreateDirectory(Path.Combine(archive2, "Langsam"));
            try
            {
                var (w, _) = Open(platform);
                var (jw, _) = Edit(w, null);
                jw.NameBox.Text = "Belege";
                jw.InputBox.Text = _env.Folder("Scan");
                jw.ArchiveBox.Text = archive;
                Click(jw.SaveButton);
                // Fortschritt: die Dateien der Wurzel sind gezählt, der Unterordner hängt
                Pump.Until(() => jw.ReadPanel.IsVisible && jw.ReadText.Text == L.F("Archiv wird eingelesen … {0} Dateien", 2));
                string dir = JobDir("Belege");

                // noch einmal gespeichert (andere Wurzel): das erste Einlesen endet still, das neue zeigt seinen Fortschritt
                jw.ArchiveBox.Text = archive2;
                Click(jw.SaveButton);
                Answer(WaitForConfirm(w, Summary), yes: true);
                Pump.Until(() => jw.ReadText.Text == L.F("Archiv wird eingelesen … {0} Dateien", 1));
                for (int i = 0; i < 20; i++) Pump.Until(() => true);
                Assert.True(jw.ReadPanel.IsVisible);
                Assert.DoesNotContain(L.T("Einlesen abgebrochen"), jw.StatusMessage);

                // Einlesen abbrechen
                Click(jw.CancelReadButton);
                Pump.Until(() => jw.Idle);
                Assert.False(jw.ReadPanel.IsVisible);
                Assert.Contains(L.T("Einlesen abgebrochen – der nächste Lauf liest das Archiv ein."), jw.StatusMessage);
                Assert.Null(ArchiveIndex.Load(dir));

                // Schließen bricht ab
                jw.ArchiveBox.Text = archive;
                Click(jw.SaveButton);
                Answer(WaitForConfirm(w, Summary), yes: true);
                Pump.Until(() => jw.ReadPanel.IsVisible && jw.ReadText.Text == L.F("Archiv wird eingelesen … {0} Dateien", 2));
                Close(w, jw);
                Pump.Until(() => jw.Idle);
                gate.Set();
                for (int i = 0; i < 20; i++) Pump.Until(() => true);
                Assert.Null(ArchiveIndex.Load(dir));
                w.Close();
            }
            finally { gate.Set(); }
        }

        /// <summary>Neue Archivwurzel: der Beispielbestand wird im Hintergrund neu eingelesen; Gelerntes bleibt (und wird im Fenster „Gelernt“ als andere Wurzel gezeigt).</summary>
        [AvaloniaFact]
        public void ArchiveRootChanged_Reindex_LearnedKept()
        {
            var platform = new FakePlatform();
            InboxJob job = SaveJob("Belege");
            File.WriteAllText(Path.Combine(job.ArchiveRoot, "Alt AG - Brief - 240101.pdf"), "");
            string dir = JobDir("Belege");
            ArchiveIndex.BuildAsync(platform.Fs, job.ArchiveRoot, [], job.Naming.Template, null, null, TestContext.Current.CancellationToken).Result.Save(dir);
            new LearnedStore(dir).Add(new LearnedEntry("ab12", job.ArchiveRoot, "Alt AG - Brief - 240101.pdf", "Briefe", "Alt AG - Brief - 240101.pdf", "Briefe", "Alt AG", false, DateTime.UtcNow));
            string neu = _env.Folder("Neues Archiv");
            Directory.CreateDirectory(Path.Combine(neu, "Rechnungen"));
            File.WriteAllText(Path.Combine(neu, "Rechnungen", "Neu GmbH - Rechnung - 250505.pdf"), "");
            var (w, _) = Open(platform);
            var (jw, _) = Edit(w, Load("Belege"));
            jw.ArchiveBox.Text = neu;
            Click(jw.SaveButton);
            ConfirmDialog summary = WaitForConfirm(w, Summary);
            Assert.Contains(L.T("Ablageordner geändert: Der Beispielbestand wird neu eingelesen; Gelerntes mit Zielen außerhalb der neuen Wurzel wird nicht mehr verwendet, aber nicht gelöscht."), summary.Message);
            Answer(summary, yes: true);
            Pump.Until(() => jw.Idle && ArchiveIndex.Load(dir) is { } i && i.Files.Any(f => f.Name == "Neu GmbH - Rechnung - 250505"));
            ArchiveIndex index = ArchiveIndex.Load(dir)!;
            Assert.Equal(FsPath.Normalize(neu), FsPath.Normalize(index.Root));
            Assert.DoesNotContain(index.Files, f => f.Name.StartsWith("Alt AG", StringComparison.Ordinal));
            Assert.Single(new LearnedStore(dir).All());
            Assert.Null(w.OwnedWindows.OfType<OverlayWindow>().FirstOrDefault(x => x.IsVisible));   // ein bestehender Job: keine Erstbefüllung

            Click(jw.LearnedButton);
            var (lw, learned) = WaitForDialog<LearnedWindow>(w);
            Pump.Until(() => learned.Lines.Count == 1);
            Assert.Contains(L.T("andere Archivwurzel – wird nicht verwendet"), learned.Lines[0]);
            Press(lw, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !lw.IsVisible);
            w.Close();
        }

        // ---------- Absenderliste, Gelerntes ----------

        /// <summary>Neuer Job: nach dem Speichern wird das Archiv eingelesen und die Erstbefüllung angeboten; die gewählte Kurzform gilt für die ganze Gruppe.</summary>
        [AvaloniaFact]
        public void SenderSeed_ChooseShort_Applied()
        {
            var platform = new FakePlatform();
            string archive = _env.Folder("Archiv", "Notar Beispiel - Vertrag - 240101.pdf", "Notar Beispiel - Rechnung - 240301.pdf",
                "Notar Beispiell - Kosten - 240401.pdf", "Stadtwerke Musterstadt - Abrechnung - 240505.pdf");
            var (w, _) = Open(platform);
            var (jw, _) = Edit(w, null);
            jw.NameBox.Text = "Belege";
            jw.InputBox.Text = _env.Folder("Scan");
            jw.ArchiveBox.Text = archive;
            Click(jw.SaveButton);

            var (dw, sd) = WaitForDialog<SenderSeedDialog>(w);
            Assert.Equal(2, sd.Rows.Count);
            Assert.Contains("Notar Beispiel (2)", sd.Rows[0]);
            Assert.Contains("Notar Beispiell (1)", sd.Rows[0]);
            Assert.Contains("Stadtwerke Musterstadt (1)", sd.Rows[1]);
            Assert.Equal(0, sd.GroupList.SelectedIndex);
            Assert.Equal("Notar Beispiel", sd.ShortBox.Text);   // Vorschlag: die häufigste Schreibweise
            // Schreibweisen zur Wahl, Einzahl und Mehrzahl richtig (M10)
            Assert.Equal([L.F("{0} ({1})", "Notar Beispiel", Format.Counts(2, 0)), L.F("{0} ({1})", "Notar Beispiell", Format.Counts(1, 0))],
                sd.SpellingBox.Items.Cast<string>().ToArray());
            sd.ShortBox.Text = "Notar B.";
            Click(sd.ApplyButton);
            Pump.Until(() => !dw.IsVisible);
            // die Absenderliste gilt für alle Jobs (Einstellungsort), nicht mehr je Job
            Pump.Until(() => jw.Idle && JobSenders.For(new InboxJob(), JobDir("Belege")).Load().Entries.Count == 3);
            SenderList list = JobSenders.For(new InboxJob(), JobDir("Belege")).Load();
            Assert.Equal([("Notar Beispiel", "Notar B."), ("Notar Beispiell", "Notar B."), ("Stadtwerke Musterstadt", "Stadtwerke Musterstadt")],
                list.Entries.OrderBy(e => e.Long, StringComparer.Ordinal).ToArray());
            // im Archiv wird nichts umbenannt
            Assert.True(File.Exists(Path.Combine(archive, "Notar Beispiell - Kosten - 240401.pdf")));
            Assert.EndsWith(L.F("{0} Absender in die Liste übernommen.", 3), jw.StatusMessage);
            w.Close();
        }

        /// <summary>
        /// Erstbefüllung: Haken lassen sich per Klick ab- und wieder anwählen, „Alle aus“/„Alle an“ schalten alle; die Zählzeile sagt, dass
        /// „Übernehmen“ alle angehakten übernimmt; das Ergebnis enthält nur die angehakten Gruppen.
        /// </summary>
        [AvaloniaFact]
        public void SenderSeed_Checkboxes_ClickAndAll()
        {
            var groups = new List<SenderGroup>
            {
                new([("Stadtwerke", 3), ("Stadtwerk", 1)], "Stadtwerke"),
                new([("Notar", 2)], "Notar"),
            };
            var sd = new SenderSeedDialog(groups);
            Assert.All(sd.Rows, r => Assert.StartsWith("☑", r));
            sd.ClickCheck(1);
            Assert.StartsWith("☐", sd.Rows[1]);
            Assert.Equal(L.F("Angehakt: {0} von {1} Gruppen – „Übernehmen“ übernimmt alle angehakten.", 1, 2), sd.CountBlock.Text);
            Click(sd.AllOffButton);
            Assert.All(sd.Rows, r => Assert.StartsWith("☐", r));
            Click(sd.AllOnButton);
            Assert.All(sd.Rows, r => Assert.StartsWith("☑", r));
            sd.ClickCheck(0);
            Assert.StartsWith("☐", sd.Rows[0]);
            sd.ClickCheck(0);
            Assert.StartsWith("☑", sd.Rows[0]);
            Assert.NotNull(ToolTip.GetTip(sd.ApplyButton));
        }

        /// <summary>Benennung für alle Jobs: Abkürzungen mit + und −, leere Zeilen fallen weg, doppelter Begriff und kaputte Vorlage werden gemeldet.</summary>
        [AvaloniaFact]
        public void NamingSettings_TermsAndChecks()
        {
            var profile = new NamingProfile { Hints = "MM = Max Mustermann", MaxNameLength = 94 };
            var d = new NamingSettingsDialog(profile, [("Oberlandesgericht", "OLG")]);
            Assert.Equal([("Oberlandesgericht", "OLG")], d.TermEntries);
            Assert.Equal(90m, d.MaxNameBox.Value);
            d.AddTerm("Amtsgericht", "AG");
            d.AddTerm("", "");                                     // leer: fällt weg
            d.AddTerm("oberlandesgericht", "OLG2");
            d.ClickOk();
            Assert.False(d.IsClosed);
            Assert.Equal(L.F("Der Begriff „{0}“ steht doppelt in der Liste.", "oberlandesgericht"), d.HintText);
            d.RemoveTermAt(3);
            d.SetTemplate("{Absender");
            d.ClickOk();
            Assert.False(d.IsClosed);
            Assert.StartsWith(L.F("Die Vorlage ist fehlerhaft: {0}", ""), d.HintText);
            d.SetTemplate("{Absender} {Betreff}");
            d.ClickOk();
            var r = Assert.IsType<NamingSettingsDialog.Edited>(d.Result.Result);
            Assert.Equal([("Oberlandesgericht", "OLG"), ("Amtsgericht", "AG")], r.Terms);
            Assert.Equal(("{Absender} {Betreff}", "MM = Max Mustermann", 94), (r.Profile.Template, r.Profile.Hints, r.Profile.MaxNameLength));
        }

        /// <summary>Absenderliste: mehrere markierte Einträge (Strg/Umschalt+Klick) löscht „Löschen“ gemeinsam; einer: mit Namen gemeldet.</summary>
        [AvaloniaFact]
        public void SenderList_DeleteSeveralMarked()
        {
            var list = new SenderList();
            list.Add("Alpha GmbH", "Alpha");
            list.Add("Beta AG", "Beta");
            list.Add("Gamma KG", "Gamma");
            list.Add("Delta eG", "Delta");
            var dialog = new SenderListDialog(list);
            dialog.Mark(0, 2, 3);
            Click(dialog.RemoveButton);
            Assert.Equal(["Beta AG → Beta"], dialog.Lines);
            Assert.Equal(L.F("{0} Einträge gelöscht.", 3), dialog.HintText);
            dialog.Mark(0);
            Click(dialog.RemoveButton);
            Assert.Empty(dialog.Lines);
            Assert.Equal(L.F("Gelöscht: {0}", "Beta AG"), dialog.HintText);
        }

        /// <summary>Absenderliste: „Zusammenführen“ gibt allen Einträgen der Kurzform der gewählten Zeile die Kurzform aus dem Feld; „Aus dem Archiv …“ ergänzt.</summary>
        [AvaloniaFact]
        public void SenderList_Merge()
        {
            var platform = new FakePlatform();
            InboxJob job = SaveJob("Belege");
            File.WriteAllText(Path.Combine(job.ArchiveRoot, "Stadtwerke Musterstadt - Abrechnung - 240505.pdf"), "");
            string dir = JobDir("Belege");
            ArchiveIndex.BuildAsync(platform.Fs, job.ArchiveRoot, [], job.Naming.Template, null, null, TestContext.Current.CancellationToken).Result.Save(dir);
            var senders = JobSenders.For(new InboxJob(), dir);
            senders.Add("Notar Beispiel AG", "Notar Beispiel");
            senders.Add("Notar Beispiell", "Notar Beispiell");
            senders.Add("Notariat Beispiell", "Notar Beispiell");
            var (w, _) = Open(platform);
            var (jw, _) = Edit(w, Load("Belege"));
            Click(jw.SendersButton);
            var (dw, list) = WaitForDialog<SenderListDialog>(w);
            Assert.True(list.ArchiveButton.IsVisible);
            list.EntryList.SelectedIndex = 1;   // Notar Beispiell → in die Felder
            Pump.Until(() => list.ShortInput.Text == "Notar Beispiell");
            list.ShortInput.Text = "Notar Beispiel";
            Click(list.MergeButton);
            Assert.Equal(["Notar Beispiel AG → Notar Beispiel", "Notar Beispiell → Notar Beispiel", "Notariat Beispiell → Notar Beispiel"], list.Lines);
            Assert.Equal(L.F("„{0}“ mit „{1}“ zusammengeführt: {2} Einträge.", "Notar Beispiell", "Notar Beispiel", 2), list.HintText);

            // aus dem Archiv ergänzen (Dialog über dem Dialog)
            Click(list.ArchiveButton);
            var (sw, seed) = WaitForDialog<SenderSeedDialog>(dw);
            Assert.Single(seed.Rows);
            Click(seed.ApplyButton);
            Pump.Until(() => !sw.IsVisible && list.Lines.Length == 4);
            Assert.Contains("Stadtwerke Musterstadt → Stadtwerke Musterstadt", list.Lines);

            Click(list.OkButton);
            Pump.Until(() => !dw.IsVisible);
            Pump.Until(() => jw.Idle && JobSenders.For(new InboxJob(), dir).Load().Entries.Count == 4);
            Assert.All(JobSenders.For(new InboxJob(), dir).Load().Entries.Where(e => e.Long.StartsWith("Notar", StringComparison.Ordinal)), e => Assert.Equal("Notar Beispiel", e.Short));
            w.Close();
        }

        /// <summary>Fenster „Gelernt“: Datum, KI-Vorschlag → Endgültig, Korrektur ja/nein, neueste zuerst; Entf löscht einzeln.</summary>
        [AvaloniaFact]
        public void Learned_DeleteSingle()
        {
            var platform = new FakePlatform();
            InboxJob job = SaveJob("Belege");
            string dir = JobDir("Belege");
            var store = new LearnedStore(dir);
            store.Add(new LearnedEntry("aa", job.ArchiveRoot, "Stadtwerke - Strom - 240101.pdf", "Haus", "Stadtwerke - Strom - 240101.pdf", "Haus", "Stadtwerke", false, new DateTime(2026, 1, 5, 9, 0, 0, DateTimeKind.Utc)));
            store.Add(new LearnedEntry("bb", job.ArchiveRoot, "Schornsteinfeger - RE 1 - 240923.pdf", "Haus" + Path.DirectorySeparatorChar + "Rechnungen",
                "Schornsteinfeger - RE 1 - 240923.pdf", "Haus" + Path.DirectorySeparatorChar + "Schornsteinfeger", "Schornsteinfeger", true, new DateTime(2026, 2, 5, 9, 0, 0, DateTimeKind.Utc)));
            var (w, _) = Open(platform);
            var (jw, _) = Edit(w, Load("Belege"));
            Click(jw.LearnedButton);
            var (lw, learned) = WaitForDialog<LearnedWindow>(w);
            Pump.Until(() => learned.Lines.Count == 2);
            Assert.Contains("Schornsteinfeger", learned.Lines[0]);   // neueste zuerst
            Assert.Contains(L.T("Korrektur: ja"), learned.Lines[0]);
            Assert.Contains(Path.Combine("Haus", "Rechnungen", "Schornsteinfeger - RE 1 - 240923.pdf") + " → " + Path.Combine("Haus", "Schornsteinfeger", "Schornsteinfeger - RE 1 - 240923.pdf"), learned.Lines[0]);
            Assert.Contains(L.T("Korrektur: nein"), learned.Lines[1]);

            learned.EntryList.SelectedIndex = 0;
            learned.EntryList.ContainerFromIndex(0)!.Focus(NavigationMethod.Tab);
            Press(lw, Key.Delete, PhysicalKey.Delete);
            Pump.Until(() => learned.Lines.Count == 1);
            Assert.Equal("aa", Assert.Single(store.All()).Sha);
            Press(lw, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !lw.IsVisible);
            w.Close();
        }

        // ---------- Zieländerung eines Anbieters ----------

        /// <summary>
        /// Ändert sich bei einem Anbieter Art, Adresse oder „lokal“: Zustimmungen der Jobs dieses Anbieters zurückgenommen, bei Jobs, deren
        /// wirksame Route ihn benutzt, Vorautorisierung weg und Zeitplan und Automatik aus, Meldung mit ihren Namen. Jobs anderer Anbieter bleiben.
        /// </summary>
        [AvaloniaFact]
        public void ProviderTargetChanged_JobConsentsRevoked_PreauthCleared()
        {
            var platform = new FakePlatform();
            KiSettings ki = SeedKi(platform, s => s.Providers.Add(new KiProviderConfig
            {
                Id = "other", Name = "Anderer", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = "https://api.other.example/v1", DefaultModel = "m1",
            }));
            InboxJob a = SaveJob("Belege A", j =>
            {
                j.Schedule = new Schedule(ScheduleKind.EveryMinutes, 30);
                j.Filing = FilingMode.AutoSafe;
                Authorize(j, ki);
            });
            InboxJob b = SaveJob("Belege B", j =>
            {
                j.Route = new KiRoute { ProviderId = "other" };
                j.Schedule = new Schedule(ScheduleKind.EveryMinutes, 30);
                Authorize(j, ki);
            });
            var integration = (MemorySystemIntegration)platform.Integration;
            string entry = AutostartPolicy.EntryName(_env.SettingsDir);
            var (w, _) = Open(platform, trayAtLogon: true);
            _ = w.ApplyAutostartAsync();
            Pump.Until(() => integration.GetAutostart(entry));

            w.Execute("app.settings");
            SettingsWindow? s = null;
            Pump.Until(() => (s = Overlays(w).Current as SettingsWindow) != null);
            s!.KiProviderList.SelectedIndex = 0;   // Claude
            Click(s.KiEditButton);
            var (_, d) = WaitForDialog<KiProviderDialog>(w);
            d.UrlBox.Text = "https://proxy.example.com";
            Pump.Until(() => true);
            Click(d.OkButton);

            Pump.Until(() => Load("Belege A").Preauth == null);
            InboxJob savedA = Load("Belege A");
            Assert.Equal(ScheduleKind.Off, savedA.Schedule.Kind);
            Assert.Equal(FilingMode.ProposalList, savedA.Filing);
            InboxJob savedB = Load("Belege B");
            Assert.NotNull(savedB.Preauth);
            Assert.Equal(ScheduleKind.EveryMinutes, savedB.Schedule.Kind);
            List<KiConsent> consents = Consents();
            Assert.DoesNotContain(consents, c => c.JobId == a.Id.ToString("N"));
            Assert.Contains(consents, c => c.JobId == b.Id.ToString("N"));
            Pump.Until(() => MessageOf(w).Contains("Belege A", StringComparison.Ordinal));
            Assert.Contains(L.F("Erlaubnis entzogen, Zeitplan und automatisches Ablegen aus: {0}", "Belege A"), MessageOf(w));
            Assert.DoesNotContain("Belege B", MessageOf(w));
            Assert.True(integration.GetAutostart(entry));   // Job B hat weiter einen Zeitplan
            w.Close();
        }

        /// <summary>
        /// M3: Lässt sich bei der Zieländerung die Datei eines Jobs nicht ändern (schreibgeschützt), geht es mit den übrigen weiter; die Meldung
        /// nennt ihn. Seine Zustimmung im Tor ist trotzdem weg (der nächste Lauf sendet nichts), die Anbieteränderung gilt, und seine
        /// Vorautorisierung deckt das neue Ziel nicht – das Job-Fenster sagt es.
        /// </summary>
        [AvaloniaFact]
        public void ProviderTargetChanged_JobFileNotWritable_OthersContinue_Named()
        {
            var platform = new FakePlatform();
            KiSettings ki = SeedKi(platform);
            InboxJob a = SaveJob("Belege A", j =>
            {
                j.Schedule = new Schedule(ScheduleKind.EveryMinutes, 30);
                Authorize(j, ki);
            });
            SaveJob("Belege C", j =>
            {
                j.Schedule = new Schedule(ScheduleKind.EveryMinutes, 30);
                Authorize(j, ki);
            });
            string fileA = Path.Combine(_env.SettingsDir, JobStore.FolderName, "Belege A.json");
            File.SetAttributes(fileA, FileAttributes.ReadOnly);
            try
            {
                var (w, rt) = Open(platform);
                w.Execute("app.settings");
                SettingsWindow? s = null;
                Pump.Until(() => (s = Overlays(w).Current as SettingsWindow) != null);
                s!.KiProviderList.SelectedIndex = 0;
                Click(s.KiEditButton);
                var (_, d) = WaitForDialog<KiProviderDialog>(w);
                d.UrlBox.Text = "https://proxy.example.com";
                Pump.Until(() => true);
                Click(d.OkButton);

                Pump.Until(() => Load("Belege C").Preauth == null);
                Pump.Until(() => MessageOf(w).Contains(L.F("Erlaubnis konnte nicht entzogen werden: {0}", "Belege A"), StringComparison.Ordinal));
                Assert.Contains(L.F("Erlaubnis entzogen, Zeitplan und automatisches Ablegen aus: {0}", "Belege C"), MessageOf(w));
                // die Anbieteränderung gilt trotzdem
                Pump.Until(() => rt.Services.Ki!.Settings.Providers.Count == 1 && rt.Services.Ki.Settings.Providers[0].BaseUrl == "https://proxy.example.com");
                InboxJob storedA = Load("Belege A");
                Assert.NotNull(storedA.Preauth);
                Assert.False(storedA.PreauthCovers(rt.Services.Ki!.Settings));
                Assert.Equal(KiGateResult.Denied, rt.Services.Ki.Gate.Check(KiFeature.Inbox, storedA.Preauth!.Sends, false, a.Id.ToString("N")));
                Assert.DoesNotContain(Consents(), c => c.JobId == a.Id.ToString("N"));

                // im Job-Fenster: die Erlaubnis deckt die jetzigen Einstellungen nicht
                Press(w, Key.Escape, PhysicalKey.Escape);
                Pump.Until(() => Overlays(w).Current == null);
                var (jw, _) = Edit(w, storedA);
                Assert.Contains(L.T("Sie deckt die jetzigen Einstellungen nicht ab (z. B. anderer Anbieter, anderes Modell oder mehr Daten) – ohne erneute Bestätigung sendet der Job ohne Fenster nichts."), jw.PreauthText.Text);
                w.Close();
            }
            finally { File.SetAttributes(fileA, FileAttributes.Normal); }
        }

        // ---------- Tastatur ----------

        /// <summary>
        /// Alle Fenster dieser Aufgabe ganz per Tastatur: Zugriffstasten (Alt+Buchstabe) für Felder und Knöpfe, Tab, Enter speichert bzw.
        /// übernimmt, Esc schließt bzw. bricht ab, Leertaste wählt Gruppen an und ab, Entf löscht; Ordnerwahl über den Knopf „…“.
        /// </summary>
        [AvaloniaFact]
        public void AllDialogs_KeyboardOnly()
        {
            var platform = new FakePlatform();
            SeedKi(platform);
            string archive = _env.Folder("Archiv", "Notar Beispiel - Vertrag - 240101.pdf", "Stadtwerke - Abrechnung - 240505.pdf");
            string scan = _env.Folder("Scan");
            var (w, _) = Open(platform);
            var (jw, _) = Edit(w, null);
            var picked = new List<string>();
            jw.PickFolder = title =>
            {
                picked.Add(title);
                return Task.FromResult<string?>(scan);
            };

            // Name tippen, Alt+E: Eingangsordner, Tab zum Knopf „…“, Enter: Ordnerwahl
            Assert.True(jw.NameBox.IsFocused);
            w.KeyTextInput("Belege");
            Pump.Until(() => jw.NameBox.Text == "Belege");
            Alt(w, Key.E, PhysicalKey.E, "e");
            Pump.Until(() => jw.InputBox.IsFocused);
            Press(w, Key.Tab, PhysicalKey.Tab);
            Pump.Until(() => jw.InputPick.IsFocused);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => jw.InputBox.Text == scan);
            Assert.Single(picked);
            Alt(w, Key.A, PhysicalKey.A, "a");
            Pump.Until(() => jw.ArchiveBox.IsFocused);
            w.KeyTextInput(archive);
            Pump.Until(() => jw.ArchiveBox.Text == archive);

            // Alt+Z: Zeitplan, ↓ wählt „alle N Minuten“ → Vorautorisierung: Alt+E (Kästchen), Alt+B (Bestätigen)
            Alt(w, Key.Z, PhysicalKey.Z, "z");
            Pump.Until(() => jw.ScheduleBox.IsFocused);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            var (dw, pd) = WaitForDialog<PreauthDialog>(w);
            Assert.Equal(1, jw.ScheduleBox.SelectedIndex);
            Pump.Until(() => pd.AcceptsInput);
            Assert.True(pd.CancelButton.IsFocused);   // Standard: Abbrechen
            Alt(dw, Key.E, PhysicalKey.E, "e");
            Pump.Until(() => pd.AllowBox.IsChecked == true);
            Alt(dw, Key.B, PhysicalKey.B, "b");
            Pump.Until(() => !dw.IsVisible && jw.Draft.Preauth != null);

            // Alt+N zurück zum Namen, Enter speichert (neuer Job: ohne Rückfrage), dann die Erstbefüllung: ↓, Leertaste wählt ab, Enter übernimmt
            Alt(w, Key.N, PhysicalKey.N, "n");
            Pump.Until(() => jw.NameBox.IsFocused);
            Press(w, Key.Enter, PhysicalKey.Enter);
            var (sw, sd) = WaitForDialog<SenderSeedDialog>(w);
            Assert.Equal(2, sd.Rows.Count);
            Assert.True(sd.GroupList.IsKeyboardFocusWithin);
            Press(sw, Key.Down, PhysicalKey.ArrowDown);
            Pump.Until(() => sd.GroupList.SelectedIndex == 1);
            Press(sw, Key.Space, PhysicalKey.Space, symbol: " ");
            Pump.Until(() => sd.Rows[1].StartsWith("☐", StringComparison.Ordinal));
            Press(sw, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => !sw.IsVisible);
            Pump.Until(() => jw.Idle && JobSenders.For(new InboxJob(), JobDir("Belege")).Load().Entries.Count == 1);

            // Alt+B: Absenderliste; Umschalt+Tab in die Liste, Pos1 wählt die erste Zeile (in die Felder), Tab Tab zur Kurzform, Strg+A und
            // neu tippen, Alt+F (Zusammenführen), Esc verwirft
            Alt(w, Key.B, PhysicalKey.B, "b");
            var (lw, list) = WaitForDialog<SenderListDialog>(w);
            Pump.Until(() => list.LongInput.IsFocused);
            Press(lw, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
            Pump.Until(() => list.EntryList.IsKeyboardFocusWithin);
            Press(lw, Key.Home, PhysicalKey.Home);
            Pump.Until(() => list.EntryList.SelectedIndex == 0 && list.ShortInput.Text?.Length > 0);
            Press(lw, Key.Tab, PhysicalKey.Tab);
            Pump.Until(() => list.LongInput.IsFocused);
            Press(lw, Key.Tab, PhysicalKey.Tab);
            Pump.Until(() => list.ShortInput.IsFocused);
            Press(lw, Key.A, PhysicalKey.A, RawInputModifiers.Control, "a");
            lw.KeyTextInput("Notar B.");
            Pump.Until(() => list.ShortInput.Text == "Notar B.");
            Alt(lw, Key.F, PhysicalKey.F, "f");
            Pump.Until(() => list.Lines[0].EndsWith("Notar B.", StringComparison.Ordinal));
            Press(lw, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !lw.IsVisible);

            // Alt+G: Gelernt; leer; Esc schließt
            Alt(w, Key.G, PhysicalKey.G, "g");
            var (gw, learned) = WaitForDialog<LearnedWindow>(w);
            Pump.Until(() => learned.Ready);
            Assert.Empty(learned.Lines);
            Press(gw, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !gw.IsVisible);

            // Alt+N: Name tippen – ungespeichert geändert, Esc: Rückfrage (Standard: zurück ins Fenster); dann verwerfen
            Alt(w, Key.N, PhysicalKey.N, "n");
            Pump.Until(() => jw.NameBox.IsFocused);
            w.KeyTextInput("geändert");
            Pump.Until(() => jw.Dirty);
            Press(w, Key.Escape, PhysicalKey.Escape);
            ConfirmDialog discard = WaitForConfirm(w, L.T("Die Änderungen am Job sind nicht gespeichert."));
            Assert.True(discard.FindControl<Button>("NoButton")!.IsDefault);
            Answer(discard, yes: false);
            Assert.False(jw.IsClosed);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Answer(WaitForConfirm(w, L.T("Die Änderungen am Job sind nicht gespeichert.")), yes: true);
            Pump.Until(() => jw.IsClosed);
            Assert.Equal("", Load("Belege").Naming.Hints);
            w.Close();
        }

        /// <summary>
        /// Zugriffstasten jedes Fensters dieser Aufgabe sind in beiden Sprachen eindeutig – und jede, die es auf Deutsch gibt, gibt es auch auf
        /// Englisch (M9: „Welche Absenderliste“ hatte englisch keine).
        /// </summary>
        [AvaloniaFact]
        public void AccessKeys_Unique_InBothLanguages()
        {
            var counts = new Dictionary<string, int>();
            foreach (string lang in new[] { "de", "en" })
            {
                L.Init(lang);
                foreach (Control dialog in new Control[]
                {
                    new JobWindow(), new PreauthDialog(), new SenderSeedDialog(), new LearnedWindow(), new SenderListDialog(new SenderList(), () => Task.FromResult<IReadOnlyList<SenderGroup>?>(null)),
                    new NamingSettingsDialog(new NamingProfile(), [], () => Task.CompletedTask),
                })
                {
                    var keys = dialog.GetLogicalDescendants().OfType<ContentControl>().Select(c => c.Content).OfType<string>()
                        .Where(t => t.Contains('_')).Select(t => char.ToUpperInvariant(t[t.IndexOf('_') + 1])).ToList();
                    Assert.True(keys.Count > 0, dialog.GetType().Name);
                    Assert.True(keys.Count == keys.Distinct().Count(), lang + " " + dialog.GetType().Name + ": " + string.Join(",", keys));
                    string name = dialog.GetType().Name;
                    if (lang == "de") counts[name] = keys.Count;
                    else Assert.True(counts[name] == keys.Count, name + ": de " + counts[name] + ", en " + keys.Count);
                }
            }
        }
    }
}
