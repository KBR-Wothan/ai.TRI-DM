using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Aitri.Inbox;
using Aitri.Testing;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Das Belegeingang-Fenster mit der Vorschlagsliste (Konzept 5.8, 5.9): Vorbelegung, Name und Ziel von Hand mit lokaler Prüfung,
    /// Ordnerauswahl, Freigeben mit Rückgängig im Hauptfenster, Neu vorschlagen mit Hinweis, Im Transfer lassen, Papierkorb ohne Papierkorb,
    /// Bereich „Fehler“, ohne KI, PDF ansehen, Jetzt abarbeiten mit Vorautorisierung, Live-Aktualisierung, Tastatur und Zugriffstasten – durch
    /// das echte Hauptfenster, mit Ersatz-Plattform (externe Programme nur aufgezeichnet), Einstellungsort im Temp-Ordner und nie einer echten
    /// KI-Anfrage. Testdaten: Musterstadt, Max Mustermann, Notar Beispiel. Texte auf Deutsch.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class InboxWindowTests : IDisposable
    {
        const string StromName = "Stadtwerke Musterstadt - Abrechnung Strom - 261204.pdf";
        static readonly string Strom = Path.Combine("Haus", "Energie", "Strom");

        readonly TestEnv _env = new();

        public InboxWindowTests() => L.Init("de");

        public void Dispose()
        {
            L.Init(L.Detect());
            _env.Dispose();
        }

        // ---------- Hilfen ----------

        JobStore Store() => new(new SettingsPlace(_env.SettingsDir, true, true, null));

        string JobDir(string name = "Belege") => Store().DirOf(name);

        /// <summary>
        /// Job „Belege“: Eingang, Archiv mit Haus\Energie\Strom (ein Beleg der Stadtwerke), Versicherung und dem ausgeschlossenen _Bilder;
        /// Absenderliste mit den Stadtwerken.
        /// </summary>
        InboxJob SaveJob(string name = "Belege", Action<InboxJob>? change = null)
        {
            string archive = _env.Folder(name + " Archiv");
            Directory.CreateDirectory(Path.Combine(archive, Strom));
            File.WriteAllText(Path.Combine(archive, Strom, "Stadtwerke Musterstadt - Abrechnung Strom - 251204.pdf"), "alt");
            Directory.CreateDirectory(Path.Combine(archive, "Versicherung"));
            Directory.CreateDirectory(Path.Combine(archive, "_Bilder"));
            var j = new InboxJob { Name = name, InputDir = _env.Folder(name + " Eingang"), ArchiveRoot = archive, Excluded = ["_Bilder"] };
            change?.Invoke(j);
            Store().Save(j, null);
            JobSenders.For(new InboxJob(), Store().DirOf(name)).Add("Stadtwerke Musterstadt GmbH", "Stadtwerke Musterstadt");
            return j;
        }

        static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

        /// <summary>Ein Beleg im Transfer mit Eintrag (wie nach einem Lauf); mit <paramref name="text"/> auch der erkannte Text.</summary>
        TransferEntry Transfer(InboxJob j, string scan, Proposal? p, string? version, TransferState state = TransferState.Proposed,
            Marks marks = Marks.None, bool text = false)
        {
            byte[] data = Encoding.UTF8.GetBytes("%PDF-1.7\n% " + scan + "\n%%EOF\n");
            string dir = Directory.CreateDirectory(j.TransferPath()).FullName;
            string file = Path.Combine(dir, scan);
            File.WriteAllBytes(file, data);
            var e = new TransferEntry
            {
                File = file, Sha = Sha(data), OriginalName = scan, State = state, AddedUtc = DateTime.UtcNow, Proposal = p, Marks = marks,
                SettingsVersion = p == null ? null : version,
            };
            new TransferStore(JobDir(j.Name)).Update(l => l.Add(e));
            if (text)
            {
                string t = Directory.CreateDirectory(Path.Combine(JobDir(j.Name), InboxIntake.TextFolder)).FullName;
                File.WriteAllText(Path.Combine(t, e.Sha + ".txt"), "Stadtwerke Musterstadt, Abrechnung Strom, Musterstadt, 04.12.2026");
            }
            return e;
        }

        static Proposal P(string name, string folder, bool safe = false, string reason = "Briefkopf der Stadtwerke")
            => new() { Name = name, Folder = folder, KiName = name, KiFolder = folder, Reason = reason, Safe = safe };

        IReadOnlyList<TransferEntry> Entries(string job = "Belege") => new TransferStore(JobDir(job)).Read();

        /// <summary>ki.json mit „Claude“ für den Belegeingang; Schlüssel nur im Speicher.</summary>
        KiSettings SeedKi(FakePlatform platform)
        {
            var s = new KiSettings();
            s.Providers.Add(new KiProviderConfig { Id = "claude", Name = "Claude", Kind = KiProviderKind.Anthropic, BaseUrl = "https://api.anthropic.com" });
            s.Routes[KiFeature.Inbox] = new KiRoute { ProviderId = "claude" };
            _env.Store.Save(KiSettings.FileName, s);
            platform.Memory.Seed(KiService.KeyName("claude"), "sk-test-claude");
            return s;
        }

        /// <summary>Vorautorisierung wie bestätigt, samt Zustimmung des Jobs im Tor.</summary>
        void Authorize(InboxJob j, KiSettings ki)
        {
            JobPreauth p = j.Needs(ki);
            p.ConfirmedUtc = DateTime.UtcNow;
            j.Preauth = p;
            new KiGate(ki, _env.Store, new KiUsageLedger(_env.SettingsDir))
                .Confirm(new KiConsent(KiFeature.Inbox, p.ProviderId, p.Sends, p.ConfirmedUtc, j.Id.ToString("N")));
            Store().Save(j, j.Name);
        }

        (MainWindow, AppRuntime) Open(FakePlatform platform, Func<KiProviderConfig, ISecretStore, IKiProvider>? ki = null,
            Action<AppSettings>? settings = null, Action<AppRuntime>? before = null)
        {
            var s = new AppSettings { Language = "de" };
            settings?.Invoke(s);
            _env.Store.Save(SettingsStore.SettingsFile, s);
            AppRuntime rt = _env.Start(platform, kiProviders: ki ?? ((_, _) => throw new InvalidOperationException("dieser Test sendet nie")));
            before?.Invoke(rt);
            MainWindow w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Until(() => w.StartJobs is { IsCompleted: true });
            return (w, rt);
        }

        /// <summary>Öffnet den Belegeingang über die Oberfläche (<see cref="IUiHost.OpenInboxAsync"/>) und wartet, bis er geladen ist.</summary>
        static InboxWindow Inbox(MainWindow w, string? job = null)
        {
            _ = w.NewContext().Ui.OpenInboxAsync(job);
            InboxWindow? iw = null;
            Pump.Until(() => (iw = w.Inbox) is { Idle: true });
            return iw!;
        }

        static void Settle(InboxWindow iw) => Pump.Until(() => iw.Idle);

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None, string? symbol = null)
        {
            w.KeyPress(key, mods, physical, symbol);
            if (w.IsVisible) w.KeyRelease(key, mods, physical, symbol);
            Pump.Until(() => true);
        }

        static void Ctrl(Window w, Key key, PhysicalKey physical) => Press(w, key, physical, RawInputModifiers.Control);

        static void Type(Window w, string text)
        {
            w.KeyTextInput(text);
            Pump.Until(() => true);
        }

        static void Click(Button b)
        {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => true);
        }

        static void Select(InboxWindow iw, string scan)
        {
            int i = iw.Rows.ToList().FindIndex(r => r.Scan == scan);
            Assert.True(i >= 0, scan);
            iw.EntryList.SelectedIndex = i;
            Pump.Until(() => iw.EntryList.ContainerFromIndex(i) != null);
            iw.EntryList.ContainerFromIndex(i)!.Focus(NavigationMethod.Tab);
            Pump.Until(() => true);
        }

        static InboxRow Row(InboxWindow iw, string scan) => iw.Rows.Single(r => r.Scan == scan);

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

        static OverlayHost Overlays(Window w) => w.FindControl<OverlayHost>("Overlays")!;

        // ---------- Liste und Vorbelegung ----------

        /// <summary>
        /// Je Beleg im Transfer eine Zeile; vorbelegt sind nur sichere Vorschläge der jetzigen Fassung – nicht „vor Änderung der Einstellungen
        /// erstellt“ (Marke oder andere Fassung), nicht unsichere, nicht solche ohne Vorschlag. Zustand ✔/⚠, Markierungen unter der Zeile,
        /// Begründung unten; kein Dateizugriff auf dem UI-Thread.
        /// </summary>
        [AvaloniaFact]
        public void Open_ListsEntries_SafePreselected_OldSettingsNot()
        {
            InboxJob j = SaveJob();
            string v = j.SettingsVersion(new KiSettings());
            Transfer(j, "Scan0001.pdf", P(StromName, Strom, safe: true), v);
            Transfer(j, "Scan0002.pdf", P("Stadtwerke Musterstadt - Abrechnung Wasser - 261204.pdf", Strom, safe: true), v, marks: Marks.OldSettings);
            Transfer(j, "Scan0003.pdf", P("Stadtwerke Musterstadt - Abschlag - 261201.pdf", Strom, safe: true), "fassung-vorher");
            Transfer(j, "Scan0004.pdf", P("Neue Versicherung AG - Versicherungsschein - 261201.pdf", Path.Combine("Versicherung", "Neue Versicherung AG")),
                v, marks: Marks.NewSender | Marks.NewFolder | Marks.DateYearOnly);
            Transfer(j, "Scan0005.pdf", null, null, TransferState.New);
            var platform = new FakePlatform();
            var (w, _) = Open(platform);
            platform.FsUiThreadCalls.Clear();

            InboxWindow iw = Inbox(w);
            Assert.Equal("Belegeingang – Belege", iw.Title);
            Assert.Equal(["Scan0001.pdf", "Scan0002.pdf", "Scan0003.pdf", "Scan0004.pdf", "Scan0005.pdf"], iw.Rows.Select(r => r.Scan));
            Assert.Equal([true, false, false, false, false], iw.Rows.Select(r => r.Checked));
            Assert.Equal(["✔", "⚠", "⚠", "⚠", ""], iw.Rows.Select(r => r.State));
            Assert.Contains("vor Änderung der Einstellungen erstellt", Row(iw, "Scan0002.pdf").Details);
            Assert.Contains("vor Änderung der Einstellungen erstellt", Row(iw, "Scan0003.pdf").Details);
            Assert.Equal("Neuer Absender · ★ neuer Ordner · Datum: nur Jahr erkannt", Row(iw, "Scan0004.pdf").Details);
            Assert.StartsWith("noch kein Vorschlag", Row(iw, "Scan0005.pdf").Details);
            Assert.Equal("_Freigeben (1)", iw.ApproveButton.Content);
            Select(iw, "Scan0001.pdf");
            Assert.Equal("Begründung: Briefkopf der Stadtwerke", iw.ReasonText.Text);
            Assert.Equal("Stadtwerke Musterstadt - Abrechnung Strom - 261204", iw.NameBox.Text);
            Assert.Equal(Strom, iw.FolderBox.Text);
            Assert.Equal("5 im Transfer · 0 im Fehlerordner", iw.CountText.Text);
            Assert.DoesNotContain(platform.FsUiThreadCalls, c => c.Contains("Belege"));
            iw.Close();
            w.Close();
        }

        // ---------- Name und Ziel von Hand ----------

        /// <summary>
        /// F2: Name von Hand – lokal neu geprüft (ohne KI), gespeichert, ⚠ mit Marken und angekreuzt, solange nicht ungültig. Ein unbekannter
        /// Absender ist neu, nicht ungültig (R27); ein leerer Name ist ungültig (nur im Fenster, nicht angekreuzt). Kurzformen der Absenderliste
        /// sind Vorschläge beim Tippen. Lässt sich das Ziel nicht prüfen (Netz weg), zeigt die Zeile ⚠ mit Grund – nichts hängt oder stürzt.
        /// </summary>
        [AvaloniaFact]
        public void EditName_Rechecked()
        {
            InboxJob j = SaveJob();
            string v = j.SettingsVersion(new KiSettings());
            Transfer(j, "Scan0004.pdf", P("Neue Versicherung AG - Versicherungsschein - 261201.pdf", "Versicherung"), v, marks: Marks.NewSender);
            var platform = new FakePlatform();
            var (w, _) = Open(platform);
            InboxWindow iw = Inbox(w);
            Assert.Contains("Stadtwerke Musterstadt - ", (IEnumerable<object>)iw.NameBox.ItemsSource!);
            Select(iw, "Scan0004.pdf");
            InboxRow row = Row(iw, "Scan0004.pdf");
            Assert.False(row.Checked);

            Press(iw, Key.F2, PhysicalKey.F2);
            Assert.True(iw.NameBox.IsKeyboardFocusWithin);
            Assert.Equal("Neue Versicherung AG - Versicherungsschein - 261201", iw.NameBox.Text);
            iw.NameBox.Text = "Stadtwerke Musterstadt - Abrechnung Strom - 261204";
            Press(iw, Key.Enter, PhysicalKey.Enter);
            Settle(iw);
            TransferEntry e = Entries().Single();
            Assert.Equal(StromName, e.Proposal!.Name);
            Assert.Equal("Versicherung", e.Proposal.Folder);
            Assert.Equal(Marks.None, e.Marks & (Marks.NewSender | Marks.Invalid));
            Assert.Null(e.SettingsVersion);
            Assert.False(e.Proposal.Safe);
            Assert.True(row.Checked);
            Assert.Equal("⚠", row.State);
            Assert.True(iw.EntryList.IsKeyboardFocusWithin);

            // unbekannter Absender von Hand: neu, nicht ungültig, angekreuzt
            Press(iw, Key.F2, PhysicalKey.F2);
            iw.NameBox.Text = "Max Mustermann - Brief - 261201";
            Press(iw, Key.Enter, PhysicalKey.Enter);
            Settle(iw);
            e = Entries().Single();
            Assert.Equal("Max Mustermann - Brief - 261201.pdf", e.Proposal!.Name);
            Assert.Equal(Marks.NewSender, e.Marks & (Marks.NewSender | Marks.Invalid));
            Assert.Equal("Max Mustermann", e.Proposal.NewSenderShort);
            Assert.True(row.Checked);
            Assert.Contains("Neuer Absender", row.Details);

            // leer: ungültig – nur im Fenster, nicht angekreuzt, gespeichert bleibt der vorige Stand
            Press(iw, Key.F2, PhysicalKey.F2);
            iw.NameBox.Text = "";
            Press(iw, Key.Enter, PhysicalKey.Enter);
            Settle(iw);
            Assert.False(row.Checked);
            Assert.Contains("ungültig", row.Details);
            Assert.Contains("Kein Name", row.Details);
            Assert.Equal("Max Mustermann - Brief - 261201.pdf", Entries().Single().Proposal!.Name);

            // Ziel nicht prüfbar (Netz weg): ⚠ mit Grund, kein Absturz, nichts gespeichert
            platform.Unreachable = p => p.StartsWith(j.ArchiveRoot, StringComparison.OrdinalIgnoreCase);
            Press(iw, Key.F2, PhysicalKey.F2);
            iw.NameBox.Text = "Stadtwerke Musterstadt - Abschlag - 261201";
            Press(iw, Key.Enter, PhysicalKey.Enter);
            Settle(iw);
            Assert.False(row.Checked);
            Assert.Contains("nicht prüfbar", row.Details);
            Assert.Contains("nicht prüfbar", iw.Status);
            Assert.Equal("Max Mustermann - Brief - 261201.pdf", Entries().Single().Proposal!.Name);
            iw.Close();
            w.Close();
        }

        /// <summary>
        /// Strg+O: Ordner unter der Wurzel aus dem Archivbestand ohne ausgeschlossene; Lostippen filtert; ist der getippte Ordner neu, steht
        /// „★ Neuer Ordner“ als Vorschlag darunter (allein, wenn nichts passt). Gewählt wird lokal geprüft: neuer Ordner markiert, angekreuzt.
        /// </summary>
        [AvaloniaFact]
        public void PickFolder_FilterAndNewFolderStar()
        {
            InboxJob j = SaveJob();
            string v = j.SettingsVersion(new KiSettings());
            Transfer(j, "Scan0001.pdf", P(StromName, "Versicherung"), v);
            Transfer(j, "Scan0002.pdf", P("Stadtwerke Musterstadt - Abschlag - 261201.pdf", "Versicherung"), v);
            var (w, _) = Open(new FakePlatform());
            InboxWindow iw = Inbox(w);
            Select(iw, "Scan0001.pdf");

            Ctrl(iw, Key.O, PhysicalKey.O);
            var (dw, pick) = WaitForDialog<FolderPickDialog>(iw);
            Assert.Equal(["Haus", Path.Combine("Haus", "Energie"), Strom, "Versicherung"], pick.Choices.Select(c => c.Folder));
            Assert.All(pick.Choices, c => Assert.False(c.IsNew));
            Assert.Equal(3, pick.SelectedIndex);                                       // der jetzige Ordner
            Assert.True(pick.Filter.IsKeyboardFocusWithin);

            Type(dw, "strom");
            Assert.Equal([new FolderChoice(Strom, false), new FolderChoice("strom", true)], pick.Choices);
            Assert.Equal(0, pick.SelectedIndex);
            pick.Filter.Text = "";
            Type(dw, @"Haus\Wasser");
            Assert.Equal([new FolderChoice(Path.Combine("Haus", "Wasser"), true)], pick.Choices);   // nichts passt: nur der neue
            Press(dw, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => !dw.IsVisible);
            Settle(iw);

            TransferEntry e = Entries().Single(x => x.OriginalName == "Scan0001.pdf");
            Assert.Equal(Path.Combine("Haus", "Wasser"), e.Proposal!.Folder);
            Assert.True(e.Proposal.NewFolder);
            InboxRow row = Row(iw, "Scan0001.pdf");
            Assert.Contains("★ neuer Ordner", row.Details);
            Assert.True(row.Checked);
            Assert.False(Directory.Exists(Path.Combine(j.ArchiveRoot, "Haus", "Wasser")));   // angelegt erst mit der Freigabe

            // abgelegt (der neue Ordner entsteht): die Ordnerauswahl kennt ihn danach als vorhanden (M11), die Meldung bleibt stehen
            Ctrl(iw, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => iw.Rows.Count == 1 && iw.Status.StartsWith("Abgelegt", StringComparison.Ordinal) && iw.Idle, 30000);
            Assert.True(File.Exists(Path.Combine(j.ArchiveRoot, "Haus", "Wasser", StromName)));
            Assert.StartsWith("Abgelegt: 1 Beleg", iw.Status);
            Select(iw, "Scan0002.pdf");
            Ctrl(iw, Key.O, PhysicalKey.O);
            (dw, pick) = WaitForDialog<FolderPickDialog>(iw);
            Assert.Contains(new FolderChoice(Path.Combine("Haus", "Wasser"), false), pick.Choices);
            Assert.DoesNotContain(pick.Choices, c => c.IsNew);
            Assert.StartsWith("Abgelegt: 1 Beleg", iw.Status);
            Press(dw, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !dw.IsVisible);
            iw.Close();
            w.Close();
        }

        // ---------- Freigeben, Rückgängig ----------

        /// <summary>
        /// Strg+Eingabe: die angekreuzten Zeilen als ein Ablage-Auftrag (mit Lernen) in die Warteschlange; danach rückgängig mit Strg+Z im
        /// Hauptfenster – der Beleg kommt unter seinem Scan-Namen in den Transfer zurück.
        /// </summary>
        [AvaloniaFact]
        public void Approve_EnqueuesFilingJob_UndoAvailable()
        {
            InboxJob j = SaveJob();
            string v = j.SettingsVersion(new KiSettings());
            TransferEntry a = Transfer(j, "Scan0001.pdf", P(StromName, Strom, safe: true), v);
            Transfer(j, "Scan0002.pdf", P("Stadtwerke Musterstadt - Abschlag - 261201.pdf", Strom), v);
            var (w, rt) = Open(new FakePlatform());
            InboxWindow iw = Inbox(w);
            Assert.Equal("_Freigeben (1)", iw.ApproveButton.Content);

            Ctrl(iw, Key.Enter, PhysicalKey.Enter);
            FilingJob? filing = null;
            Pump.Until(() => (filing = rt.Services.Queue!.Jobs.OfType<FilingJob>().FirstOrDefault()) != null);
            Assert.Equal("Belege: 1 Beleg ablegen", filing!.Title);
            Pump.Until(() => filing.IsFinished, 30000);
            Assert.Equal(JobState.Done, filing.State);
            string filed = Path.Combine(j.ArchiveRoot, Strom, StromName);
            Assert.True(File.Exists(filed));
            Assert.False(File.Exists(a.File));
            Pump.Until(() => iw.Rows.Count == 1 && iw.Status.StartsWith("Abgelegt", StringComparison.Ordinal) && iw.Idle);
            Assert.Equal("Scan0002.pdf", iw.Rows[0].Scan);
            Assert.StartsWith("Abgelegt: 1 Beleg – Rückgängig mit Strg+Z im Hauptfenster.", iw.Status);
            Assert.Single(new LearnedStore(JobDir()).All());

            // Strg+Z im Hauptfenster (der Nutzer wechselt dorthin: die Liste des Panels hat die Tastatur)
            UndoAction act = rt.Services.Undo!.LatestOpen()!;
            w.Activate();
            w.GetVisualDescendants().OfType<Aitri.Controls.FileListControl>().First(c => c.IsEffectivelyVisible).Focus();
            Pump.Until(() => true);
            Assert.Equal("Belege: 1 Beleg abgelegt", act.Title);
            Ctrl(w, Key.Z, PhysicalKey.Z);
            UndoConfirmDialog? dlg = null;
            Pump.Until(() => (dlg = Overlays(w).Current as UndoConfirmDialog) is { AcceptsInput: true });
            Assert.Equal(act.Title, dlg!.TitleText);
            Press(w, Key.Enter, PhysicalKey.Enter);
            UndoJob undo = null!;
            Pump.Until(() => (undo = rt.Services.Queue.Jobs.OfType<UndoJob>().FirstOrDefault()!) is { IsFinished: true }, 30000);
            Assert.Equal(JobState.Done, undo.State);
            Assert.True(File.Exists(a.File));
            Assert.False(File.Exists(filed));
            iw.Close();
            w.Close();
        }

        // ---------- Neu vorschlagen ----------

        static string Answer(string subject)
        {
            var sure = new Dictionary<string, string>
            {
                ["absender"] = "high", ["betreff"] = "high", ["datum"] = "high", ["person"] = "low", ["objekt"] = "low", ["nummer"] = "low", ["ordner"] = "high",
            };
            var a = new Dictionary<string, object>
            {
                ["absender"] = "Stadtwerke Musterstadt", ["neuerAbsenderLang"] = "", ["betreff"] = subject, ["datum"] = "2026-12-04", ["datumGenauigkeit"] = "full",
                ["person"] = "", ["objekt"] = "", ["nummer"] = "", ["ordner"] = Strom, ["sicherheit"] = sure, ["begruendung"] = "Mahnung der Stadtwerke",
            };
            return JsonSerializer.Serialize(a);
        }

        static string Sent(KiRequest r) => r.System + "\n" + string.Join("\n", r.Parts.OfType<KiText>().Select(t => t.Text));

        /// <summary>
        /// Strg+R: Hinweis für die KI (optional) eingeben, die KI wird für die Zeile erneut gefragt (ohne Fenster, unter der Vorautorisierung des
        /// Jobs) – der Hinweis steht in der Anfrage, der neue Vorschlag in der Liste.
        /// </summary>
        [AvaloniaFact]
        public void Repropose_WithHint_InRequest()
        {
            var platform = new FakePlatform();
            KiSettings ki = SeedKi(platform);
            InboxJob j = SaveJob();
            Authorize(j, ki);
            Transfer(j, "Scan0001.pdf", P("Stadtwerke Musterstadt - Bescheid - 261204.pdf", Strom), j.SettingsVersion(ki), text: true);
            var provider = new FakeKiProvider().Reply(Answer("Mahnung"));
            var (w, _) = Open(platform, (_, _) => provider);
            InboxWindow iw = Inbox(w);
            Select(iw, "Scan0001.pdf");

            Ctrl(iw, Key.R, PhysicalKey.R);
            var (dw, hint) = WaitForDialog<NameDialog>(iw);
            Assert.StartsWith("Neu vorschlagen für 1 Beleg –", hint.Heading);           // wie viele Anfragen es werden (M10)
            Type(dw, "ist eine Mahnung, kein Bescheid");
            Press(dw, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => !dw.IsVisible);
            Pump.Until(() => provider.Calls.Count == 1 && iw.Idle, 30000);
            Pump.Until(() => Row(iw, "Scan0001.pdf").Entry.Proposal!.Name.Contains("Mahnung"));

            Assert.Contains("ist eine Mahnung, kein Bescheid", Sent(provider.Calls[0].Request));
            Assert.Equal("Stadtwerke Musterstadt - Mahnung - 261204.pdf", Entries().Single().Proposal!.Name);
            Assert.StartsWith("Neu vorgeschlagen: 1 Beleg.", iw.Status);
            iw.Close();
            w.Close();
        }

        // ---------- Im Transfer lassen, Papierkorb ----------

        /// <summary>Strg+L: „Im Transfer lassen“ – zurückgestellt, beim nächsten Öffnen nicht vorbelegt und auch von Strg+A nicht angekreuzt.</summary>
        [AvaloniaFact]
        public void Defer_NotPreselected()
        {
            InboxJob j = SaveJob();
            string v = j.SettingsVersion(new KiSettings());
            Transfer(j, "Scan0001.pdf", P(StromName, Strom, safe: true), v);
            Transfer(j, "Scan0002.pdf", P("Stadtwerke Musterstadt - Abschlag - 261201.pdf", Strom, safe: true), v);
            var (w, _) = Open(new FakePlatform());
            InboxWindow iw = Inbox(w);
            Select(iw, "Scan0001.pdf");
            Press(iw, Key.Space, PhysicalKey.Space);                                   // Scan0002 bleibt angekreuzt, Scan0001 nicht mehr
            Assert.Equal([false, true], iw.Rows.Select(r => r.Checked));

            Ctrl(iw, Key.L, PhysicalKey.L);
            Settle(iw);
            Assert.Equal(TransferState.Deferred, Entries().Single(e => e.OriginalName == "Scan0002.pdf").State);
            Assert.Equal(TransferState.Proposed, Entries().Single(e => e.OriginalName == "Scan0001.pdf").State);
            Assert.Contains("im Transfer gelassen", Row(iw, "Scan0002.pdf").Details);
            Assert.False(Row(iw, "Scan0002.pdf").Checked);
            iw.Close();

            iw = Inbox(w);
            Assert.Equal([true, false], iw.Rows.Select(r => r.Checked));
            Select(iw, "Scan0001.pdf");
            Press(iw, Key.Space, PhysicalKey.Space);
            Ctrl(iw, Key.A, PhysicalKey.A);                                            // alle sicheren: nicht der zurückgestellte
            Assert.Equal([true, false], iw.Rows.Select(r => r.Checked));
            iw.Close();
            w.Close();
        }

        /// <summary>Entf ohne Papierkorb (Netzlaufwerk): Rückfrage „Endgültig löschen“, Standard Nein; erst Ja löscht – und der Eintrag geht.</summary>
        [AvaloniaFact]
        public void Delete_NoRecycleBin_AsksPermanent_DefaultNo()
        {
            InboxJob j = SaveJob();
            TransferEntry a = Transfer(j, "Scan0001.pdf", P(StromName, Strom), j.SettingsVersion(new KiSettings()));
            var platform = new FakePlatform { CanRecycleResult = false };
            var (w, _) = Open(platform);
            InboxWindow iw = Inbox(w);
            Select(iw, "Scan0001.pdf");

            Press(iw, Key.Delete, PhysicalKey.Delete);
            ConfirmDialog d = WaitForConfirm(iw, "Kein Papierkorb");
            Assert.Contains("Scan0001.pdf", d.Message);
            Assert.True(d.FindControl<Button>("NoButton")!.IsDefault);
            Assert.False(d.FindControl<Button>("YesButton")!.IsDefault);
            Press(d, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => !d.IsVisible);
            Settle(iw);
            Assert.True(File.Exists(a.File));
            Assert.Single(Entries());

            Press(iw, Key.Delete, PhysicalKey.Delete);
            d = WaitForConfirm(iw, "Kein Papierkorb");
            Click(d.FindControl<Button>("YesButton")!);
            Pump.Until(() => !d.IsVisible);
            Pump.Until(() => iw.Rows.Count == 0 && iw.Idle);
            Assert.False(File.Exists(a.File));
            Assert.Empty(Entries());
            Assert.Empty(platform.Recycled);
            iw.Close();
            w.Close();
        }

        // ---------- Fehler ----------

        /// <summary>
        /// Strg+E: Bereich „Fehler“ mit Grund aus der Begründung. „Erneut versuchen“ legt eine Datei in den Eingang zurück; bei „bereits verarbeitet“
        /// erst nach Rückfrage (Standard Nein), dann ohne den Vermerk in Verarbeitet.json.
        /// </summary>
        [AvaloniaFact]
        public void Errors_RetryMovesBackToInput()
        {
            InboxJob j = SaveJob();
            string errors = Directory.CreateDirectory(j.ErrorPath()).FullName;
            byte[] doppelt = Encoding.UTF8.GetBytes("%PDF-1.7 Musterstadt");
            File.WriteAllBytes(Path.Combine(errors, "doppelt.pdf"), doppelt);
            File.WriteAllText(Path.Combine(errors, "doppelt.pdf.txt"), "Grund: bereits verarbeitet am 01.12.2026 als Scan0001.pdf\nJob: Belege\n");
            File.WriteAllText(Path.Combine(errors, "kaputt.pdf"), "kein PDF");
            File.WriteAllText(Path.Combine(errors, "kaputt.pdf.txt"), "Grund: beschädigt\n");
            new ProcessedList(JobDir()).Upsert(new ProcessedRecord(Sha(doppelt), DateTime.UtcNow, "doppelt.pdf", "doppelt.pdf", null, true));
            var (w, _) = Open(new FakePlatform());
            InboxWindow iw = Inbox(w);
            Assert.Equal("Feh_ler (2)", iw.ErrorsButton.Content);

            Ctrl(iw, Key.E, PhysicalKey.E);
            Assert.True(iw.ErrorsShown);
            Assert.True(iw.ErrorList.IsKeyboardFocusWithin);
            Assert.Equal(["doppelt.pdf – bereits verarbeitet am 01.12.2026 als Scan0001.pdf", "kaputt.pdf – beschädigt"], iw.ErrorList.ItemsSource!.Cast<string>());
            Assert.True(iw.RetryButton.IsVisible);
            Assert.False(iw.ApproveButton.IsVisible);

            // bereits verarbeitet: Rückfrage, Standard Nein
            Ctrl(iw, Key.Enter, PhysicalKey.Enter);
            ConfirmDialog d = WaitForConfirm(iw, "„doppelt.pdf“ wurde schon verarbeitet");
            Assert.True(d.FindControl<Button>("NoButton")!.IsDefault);
            Press(d, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => !d.IsVisible);
            Settle(iw);
            Assert.True(File.Exists(Path.Combine(errors, "doppelt.pdf")));
            Assert.NotNull(new ProcessedList(JobDir()).Find(Sha(doppelt)));

            Ctrl(iw, Key.Enter, PhysicalKey.Enter);
            d = WaitForConfirm(iw, "„doppelt.pdf“ wurde schon verarbeitet");
            Click(d.FindControl<Button>("YesButton")!);
            Pump.Until(() => File.Exists(Path.Combine(j.InputDir, "doppelt.pdf")));
            Settle(iw);
            Assert.Null(new ProcessedList(JobDir()).Find(Sha(doppelt)));
            Assert.False(File.Exists(Path.Combine(errors, "doppelt.pdf.txt")));
            Assert.StartsWith("„doppelt.pdf“ liegt wieder im Eingang", iw.Status);

            // ohne Vermerk: ohne Rückfrage zurück
            Pump.Until(() => iw.ErrorFiles.Count == 1);
            Ctrl(iw, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => File.Exists(Path.Combine(j.InputDir, "kaputt.pdf")));
            Settle(iw);
            Pump.Until(() => iw.ErrorFiles.Count == 0);
            Assert.Equal("Feh_ler (0)", iw.ErrorsButton.Content);
            iw.Close();
            w.Close();
        }

        // ---------- ohne KI ----------

        /// <summary>
        /// Ohne KI-Anbieter (Grundregel 1): „Neu vorschlagen“ sagt, dass es einen Anbieter braucht; alles andere geht – von Hand benennen (F2),
        /// Ziel wählen (Strg+O) und ablegen; der neue Absender kommt mit der Freigabe in die Absenderliste.
        /// </summary>
        [AvaloniaFact]
        public void NoKi_ManualNamingAndFiling()
        {
            InboxJob j = SaveJob();
            TransferEntry a = Transfer(j, "Scan0001.pdf", null, null, TransferState.New);
            var (w, rt) = Open(new FakePlatform());
            InboxWindow iw = Inbox(w);
            Select(iw, "Scan0001.pdf");
            Assert.Equal("", iw.NameBox.Text);

            Ctrl(iw, Key.R, PhysicalKey.R);
            Assert.StartsWith("„Neu vorschlagen“ braucht einen KI-Anbieter", iw.Status);
            Assert.Empty(iw.OwnedWindows);

            Press(iw, Key.F2, PhysicalKey.F2);
            Type(iw, "Max Mustermann - Brief - 261201");
            Press(iw, Key.Enter, PhysicalKey.Enter);
            Settle(iw);
            InboxRow row = Row(iw, "Scan0001.pdf");
            Assert.False(row.Checked);                                                 // noch ohne Ziel: ungültig
            Assert.Contains("Ordner außerhalb des Archivs", row.Details);

            Ctrl(iw, Key.O, PhysicalKey.O);
            var (dw, _) = WaitForDialog<FolderPickDialog>(iw);
            Type(dw, "Versicherung");
            Press(dw, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => !dw.IsVisible);
            Settle(iw);
            Assert.True(row.Checked);
            Assert.Contains("Neuer Absender", row.Details);

            Ctrl(iw, Key.Enter, PhysicalKey.Enter);
            FilingJob? filing = null;
            Pump.Until(() => (filing = rt.Services.Queue!.Jobs.OfType<FilingJob>().FirstOrDefault()) != null);
            Pump.Until(() => filing!.IsFinished, 30000);
            Assert.Equal(JobState.Done, filing!.State);
            Assert.True(File.Exists(Path.Combine(j.ArchiveRoot, "Versicherung", "Max Mustermann - Brief - 261201.pdf")));
            Assert.False(File.Exists(a.File));
            Assert.Equal("Max Mustermann", JobSenders.For(new InboxJob(), JobDir()).Load().ShortFor("Max Mustermann"));
            iw.Close();
            w.Close();
        }

        // ---------- Ansehen ----------

        /// <summary>F3: das PDF im eingestellten Betrachter (Betrachterregel für .pdf) – in der Liste wie im Bereich „Fehler“.</summary>
        [AvaloniaFact]
        public void F3_UsesViewerRule()
        {
            InboxJob j = SaveJob();
            TransferEntry a = Transfer(j, "Scan0001.pdf", P(StromName, Strom), j.SettingsVersion(new KiSettings()));
            string errors = Directory.CreateDirectory(j.ErrorPath()).FullName;
            File.WriteAllText(Path.Combine(errors, "kaputt.pdf"), "kein PDF");
            string viewer = Path.Combine(_env.Root, "Betrachter", "pdfansicht.exe");
            var platform = new FakePlatform();
            var (w, _) = Open(platform, settings: s => s.Tools.Viewers.Add(new ToolRule { Extensions = "pdf", Program = viewer, Arguments = "/ansicht %1" }));
            InboxWindow iw = Inbox(w);
            Select(iw, "Scan0001.pdf");

            Press(iw, Key.F3, PhysicalKey.F3);
            Pump.Until(() => platform.OpenWithCalls.Count == 1);
            Assert.Equal((viewer, "/ansicht %1", a.File, j.TransferPath()), platform.OpenWithCalls.Single());

            Ctrl(iw, Key.E, PhysicalKey.E);
            Press(iw, Key.F3, PhysicalKey.F3);
            Pump.Until(() => platform.OpenWithCalls.Count == 2);
            Assert.Equal(Path.Combine(errors, "kaputt.pdf"), platform.OpenWithCalls.Last().Path);
            iw.Close();
            w.Close();
        }

        // ---------- Jetzt abarbeiten ----------

        /// <summary>
        /// F9 im Belegeingang ohne Zustimmung: erst die Vorautorisierung nur fürs Senden (derselbe Dialog wie im Job-Fenster, über dem Belegeingang);
        /// bestätigt, steht sie in der Job-Datei und im Tor, und der Lauf kommt in die Warteschlange. Über den Befehl der Palette erscheint derselbe
        /// Dialog über dem Hauptfenster – abgebrochen läuft der Lauf trotzdem (ohne Schritt 4), mit Zustimmung wird nicht mehr gefragt.
        /// </summary>
        [AvaloniaFact]
        public void RunNow_FirstWithoutConsent_PreauthSendOnly_ThenQueued()
        {
            var platform = new FakePlatform();
            KiSettings ki = SeedKi(platform);
            InboxJob j = SaveJob();
            var local = new FakeJobRunner();
            var (w, rt) = Open(platform, before: r => r.Services.Host = new JobHost(r.Services.Jobs!, [local]));

            // über die Palette: Dialog über dem Hauptfenster, abgebrochen – der Lauf geht trotzdem
            Task run = rt.Commands.ExecuteAsync("inbox.runNow", w.NewContext());
            var (dw, pd) = WaitForDialog<PreauthDialog>(w);
            Pump.Until(() => pd.AcceptsInput);
            Assert.Equal("Daten dieses Jobs an die KI senden?", pd.Heading.Text);
            Click(pd.CancelButton);
            Pump.Until(() => run.IsCompleted && local.Calls.Count == 1);
            Assert.Null(Store().Get("Belege")!.Preauth);

            // im Belegeingang: Dialog über dem Fenster, bestätigt – gespeichert und im Tor
            InboxWindow iw = Inbox(w);
            Press(iw, Key.F9, PhysicalKey.F9);
            (dw, pd) = WaitForDialog<PreauthDialog>(iw);
            Pump.Until(() => pd.AcceptsInput);
            pd.AllowBox.IsChecked = true;
            Pump.Until(() => pd.ConfirmButton.IsEnabled);
            Click(pd.ConfirmButton);
            Pump.Until(() => !dw.IsVisible && local.Calls.Count == 2);
            Assert.Equal(("Belege", RunReason.Manual), local.Calls[1]);
            InboxJob saved = (InboxJob)Store().Get("Belege")!;
            Assert.NotNull(saved.Preauth);
            Assert.True(saved.PreauthCovers(ki, autoFiling: false));
            Assert.Equal(KiGateResult.Allowed, rt.Services.Ki!.Check(KiFeature.Inbox, saved.Needs(ki).Sends, false, saved.Id.ToString("N"), saved.Route));
            Assert.Equal("Belege: Lauf gestartet.", iw.Status);

            // erteilt: nicht mehr gefragt
            Press(iw, Key.F9, PhysicalKey.F9);
            Pump.Until(() => local.Calls.Count == 3);
            Assert.DoesNotContain(iw.OwnedWindows, x => x is OverlayWindow { IsVisible: true });
            iw.Close();
            w.Close();
        }

        // ---------- Live ----------

        /// <summary>
        /// Was ein anderer Prozess (Lauf im Infobereich) in den Transfer legt bzw. in den Fehlerordner verschiebt, erscheint ohne Zutun – die
        /// Liste folgt Transfer.json und den Ordnern; Kreuze und Auswahl bleiben.
        /// </summary>
        [AvaloniaFact]
        public void LiveUpdate_EntryAddedByOtherProcess()
        {
            InboxJob j = SaveJob();
            string v = j.SettingsVersion(new KiSettings());
            Transfer(j, "Scan0001.pdf", P(StromName, Strom, safe: true), v);
            var (w, _) = Open(new FakePlatform());
            InboxWindow iw = Inbox(w);
            Select(iw, "Scan0001.pdf");
            Press(iw, Key.Space, PhysicalKey.Space);
            Assert.False(iw.Rows[0].Checked);

            Transfer(j, "Scan0002.pdf", P("Stadtwerke Musterstadt - Abschlag - 261201.pdf", Strom, safe: true), v);
            Pump.Until(() => iw.Rows.Count == 2 && iw.Idle);
            Assert.Equal([false, true], iw.Rows.Select(r => r.Checked));              // der neue vorbelegt, das eigene Kreuz bleibt weg
            Assert.Equal("Scan0001.pdf", iw.Current!.Scan);

            File.WriteAllText(Path.Combine(Directory.CreateDirectory(j.ErrorPath()).FullName, "kaputt.pdf"), "kein PDF");
            Pump.Until(() => iw.ErrorFiles.Count == 1 && iw.Idle);
            Assert.Equal("Feh_ler (1)", iw.ErrorsButton.Content);
            iw.Close();
            w.Close();
        }

        // ---------- Tastatur ----------

        /// <summary>
        /// Alles per Tastatur: der Befehl aus der Palette öffnet den Belegeingang; ↓/↑, Leertaste, F2 mit Tippen und Eingabe, Strg+O mit Tippen und
        /// Eingabe, Strg+A, Strg+E hin und zurück, Alt+J öffnet das Job-Fenster (Esc schließt es), Esc schließt den Belegeingang.
        /// </summary>
        [AvaloniaFact]
        public void KeyboardOnly()
        {
            InboxJob j = SaveJob();
            string v = j.SettingsVersion(new KiSettings());
            Transfer(j, "Scan0001.pdf", P(StromName, Strom, safe: true), v);
            Transfer(j, "Scan0002.pdf", null, null, TransferState.New);
            var (w, _) = Open(new FakePlatform());

            // Palette: Strg+P, „Belegeingang öffnen“, Eingabe
            Ctrl(w, Key.P, PhysicalKey.P);
            Pump.Until(() => Overlays(w).Current is CommandPalette);
            Type(w, "Belegeingang öffnen");
            Press(w, Key.Enter, PhysicalKey.Enter);
            InboxWindow? iw = null;
            Pump.Until(() => (iw = w.Inbox) is { Idle: true });
            Pump.Until(() => iw!.EntryList.IsKeyboardFocusWithin);
            Assert.Equal("Scan0001.pdf", iw!.Current!.Scan);

            Press(iw, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal("Scan0002.pdf", iw.Current!.Scan);
            Press(iw, Key.F2, PhysicalKey.F2);
            Type(iw, "Stadtwerke Musterstadt - Abschlag - 261201");
            Press(iw, Key.Enter, PhysicalKey.Enter);
            Settle(iw);
            Assert.True(iw.EntryList.IsKeyboardFocusWithin);
            Ctrl(iw, Key.O, PhysicalKey.O);
            var (dw, _) = WaitForDialog<FolderPickDialog>(iw);
            Type(dw, "Strom");
            Press(dw, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => !dw.IsVisible);
            Settle(iw);
            Assert.Equal(Strom, Entries().Single(e => e.OriginalName == "Scan0002.pdf").Proposal!.Folder);
            Assert.True(iw.Current.Checked);
            Press(iw, Key.Space, PhysicalKey.Space);
            Assert.False(iw.Current.Checked);
            Press(iw, Key.Up, PhysicalKey.ArrowUp);
            Press(iw, Key.Space, PhysicalKey.Space);
            Assert.Equal([false, false], iw.Rows.Select(r => r.Checked));
            Ctrl(iw, Key.A, PhysicalKey.A);
            Assert.Equal([true, true], iw.Rows.Select(r => r.Checked));               // sicher + von Hand geprüft

            Ctrl(iw, Key.E, PhysicalKey.E);
            Assert.True(iw.ErrorsShown);
            Ctrl(iw, Key.E, PhysicalKey.E);
            Assert.False(iw.ErrorsShown);
            Assert.True(iw.EntryList.IsKeyboardFocusWithin);

            Press(iw, Key.J, PhysicalKey.J, RawInputModifiers.Alt, "j");
            var (jw, job) = WaitForDialog<JobWindow>(iw);
            Pump.Until(() => job.Ready);
            Press(jw, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !jw.IsVisible);

            Press(iw, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !iw.IsVisible);
            Assert.Null(w.Inbox);
            w.Close();
        }

        // ---------- Fix-Runde 1 ----------

        /// <summary>Hält die Warteschlange auf, bis der Test ihn freigibt (dahinter eingereihte Aufträge warten).</summary>
        sealed class BlockingJob : Job
        {
            readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public override string Title => "Blocker";

            public void Release() => _gate.TrySetResult();

            protected override Task RunAsync(JobContext ctx) => _gate.Task.WaitAsync(ctx.Token);
        }

        /// <summary>
        /// I1: Der Job wird anderswo geändert (Job-Fenster aus der Palette des Hauptfensters, anderer Prozess), während der Belegeingang offen ist –
        /// hier eine neue Archivwurzel. Strg+Eingabe liest den Job frisch: abgelegt wird unter der neuen Wurzel, nie unter der alten; ein Vorschlag,
        /// der dadurch „vor Änderung der Einstellungen erstellt“ ist, geht nicht mit und wird so gezeigt.
        /// </summary>
        [AvaloniaFact]
        public void Approve_JobChangedElsewhere_NeverOldRoot()
        {
            InboxJob j = SaveJob();
            string oldRoot = j.ArchiveRoot;
            TransferEntry ki = Transfer(j, "Scan0001.pdf", P(StromName, "Versicherung", safe: true), j.SettingsVersion(new KiSettings()));
            Proposal byHand = P("Max Mustermann - Brief - 261201.pdf", "Versicherung");
            byHand.Manual = true;
            Transfer(j, "Scan0002.pdf", byHand, null);
            var (w, rt) = Open(new FakePlatform());
            InboxWindow iw = Inbox(w);
            Select(iw, "Scan0002.pdf");
            Press(iw, Key.Space, PhysicalKey.Space);
            Assert.Equal([true, true], iw.Rows.Select(r => r.Checked));

            string newRoot = _env.Folder("Neues Archiv");
            Directory.CreateDirectory(Path.Combine(newRoot, "Versicherung"));
            var changed = (InboxJob)Store().Get("Belege")!;
            changed.ArchiveRoot = newRoot;
            Store().Save(changed, "Belege");

            Ctrl(iw, Key.Enter, PhysicalKey.Enter);
            FilingJob? filing = null;
            Pump.Until(() => (filing = rt.Services.Queue!.Jobs.OfType<FilingJob>().FirstOrDefault()) != null);
            Assert.Contains("Die Einstellungen des Jobs haben sich geändert", iw.Status);
            Assert.Contains("Scan0001.pdf: vor Änderung der Einstellungen erstellt", iw.Status);
            Pump.Until(() => filing!.IsFinished, 30000);
            Assert.Equal(JobState.Done, filing!.State);
            Assert.Single(filing.Outcomes);
            Assert.True(File.Exists(Path.Combine(newRoot, "Versicherung", "Max Mustermann - Brief - 261201.pdf")));
            Assert.False(File.Exists(Path.Combine(oldRoot, "Versicherung", "Max Mustermann - Brief - 261201.pdf")));
            Assert.False(File.Exists(Path.Combine(oldRoot, "Versicherung", StromName)));
            Assert.True(File.Exists(ki.File));
            Pump.Until(() => iw.Rows.Count == 1 && iw.Idle);
            InboxRow old = Row(iw, "Scan0001.pdf");
            Assert.False(old.Checked);
            Assert.Equal("⚠", old.State);
            Assert.Contains("vor Änderung der Einstellungen erstellt", old.Details);
            Assert.Equal(newRoot, iw.Job!.ArchiveRoot);
            iw.Close();
            w.Close();
        }

        /// <summary>
        /// Zweimal schnell Strg+Eingabe, und noch einmal, während der Auftrag in der Warteschlange wartet: genau ein Ablage-Auftrag, die weiteren
        /// sagen es in der Meldungszeile; abgelegt wird einmal.
        /// </summary>
        [AvaloniaFact]
        public void Approve_Twice_OneFilingJob()
        {
            InboxJob j = SaveJob();
            Transfer(j, "Scan0001.pdf", P(StromName, Strom, safe: true), j.SettingsVersion(new KiSettings()));
            var (w, rt) = Open(new FakePlatform());
            InboxWindow iw = Inbox(w);
            var blocker = new BlockingJob();
            rt.Services.Queue!.Enqueue(blocker);

            Ctrl(iw, Key.Enter, PhysicalKey.Enter);
            Ctrl(iw, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => rt.Services.Queue.Jobs.OfType<FilingJob>().Any() && iw.Idle);
            Ctrl(iw, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => iw.Idle);
            Assert.Contains("Scan0001.pdf: wird schon abgelegt", iw.Status);
            FilingJob filing = Assert.Single(rt.Services.Queue.Jobs.OfType<FilingJob>());

            blocker.Release();
            Pump.Until(() => filing.IsFinished, 30000);
            Assert.Equal(JobState.Done, filing.State);
            Assert.True(File.Exists(Path.Combine(j.ArchiveRoot, Strom, StromName)));
            Assert.Single(rt.Services.Queue.Jobs.OfType<FilingJob>());
            iw.Close();
            w.Close();
        }

        /// <summary>
        /// M1: Strg+A kreuzt sichere Vorschläge der jetzigen Fassung und von Hand geprüfte an – keinen von Hand geprüften, der aus dem Archiv
        /// zurückgeholt wurde („erst nach einem Blick darauf“), und keinen „vor Änderung der Einstellungen erstellten“.
        /// </summary>
        [AvaloniaFact]
        public void CtrlA_SafeAndHandChecked_NotReturnedOrOld()
        {
            InboxJob j = SaveJob();
            string v = j.SettingsVersion(new KiSettings());
            Proposal Hand(string name)
            {
                Proposal p = P(name, "Versicherung");
                p.Manual = true;
                return p;
            }
            Transfer(j, "Scan0001.pdf", P(StromName, Strom, safe: true), v);
            Transfer(j, "Scan0002.pdf", Hand("Max Mustermann - Brief - 261201.pdf"), null);
            Transfer(j, "Scan0003.pdf", Hand("Max Mustermann - Brief - 261202.pdf"), null, marks: Marks.Returned);
            Transfer(j, "Scan0004.pdf", P("Stadtwerke Musterstadt - Abschlag - 261201.pdf", Strom, safe: true), v, marks: Marks.OldSettings);
            var (w, _) = Open(new FakePlatform());
            InboxWindow iw = Inbox(w);
            Assert.Equal([true, false, false, false], iw.Rows.Select(r => r.Checked));

            Ctrl(iw, Key.A, PhysicalKey.A);
            Assert.Equal([true, true, false, false], iw.Rows.Select(r => r.Checked));
            iw.Close();
            w.Close();
        }

        /// <summary>M5: Esc bei aufgeklappter Job-Auswahl klappt sie zu – das Fenster bleibt; das nächste Esc schließt es.</summary>
        [AvaloniaFact]
        public void Esc_ClosesJobDropdownNotWindow()
        {
            SaveJob();
            var (w, _) = Open(new FakePlatform());
            InboxWindow iw = Inbox(w);
            iw.JobBox.Focus(NavigationMethod.Tab);
            iw.JobBox.IsDropDownOpen = true;
            Pump.Until(() => iw.JobBox.IsDropDownOpen);

            Press(iw, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !iw.JobBox.IsDropDownOpen);
            Assert.True(iw.IsVisible);

            Press(iw, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !iw.IsVisible);
            w.Close();
        }

        /// <summary>M12: Ohne Job sagt F9 im Belegeingang dasselbe wie der Befehl der Palette – als Hinweis, nicht als Fehler.</summary>
        [AvaloniaFact]
        public void F9_NoJob_HintLikePalette()
        {
            var (w, _) = Open(new FakePlatform());
            InboxWindow iw = Inbox(w);
            Assert.Null(iw.Job);
            Assert.Equal(InboxCommands.NoJobText, iw.EmptyText.Text);

            Press(iw, Key.F9, PhysicalKey.F9);
            Assert.Equal("Noch kein Belegeingang eingerichtet – mit „Belegeingang: neuer Job …“ anlegen.", iw.Status);
            Assert.False(iw.StatusText.Classes.Contains(RenameRowView.ErrorClass));
            Assert.False(iw.JobProblemText.IsVisible);
            iw.Close();
            w.Close();
        }

        /// <summary>
        /// I2: Eine Job-Datei, die sich nicht laden lässt, verschwindet nicht still – der Kopf des Belegeingangs nennt sie mit Grund (auch neben
        /// anderen Jobs). Gibt es deshalb gar keinen Job, sagt die Liste das statt „Noch kein Belegeingang eingerichtet“, ebenso F9 (als Fehler).
        /// </summary>
        [AvaloniaFact]
        public void DamagedJobFile_NamedInHeader_NotNoJob()
        {
            Directory.CreateDirectory(Path.Combine(_env.SettingsDir, JobStore.FolderName));
            File.WriteAllText(Path.Combine(_env.SettingsDir, JobStore.FolderName, "Belege privat.json"), "{ von Hand kaputt");
            var (w, _) = Open(new FakePlatform());
            InboxWindow iw = Inbox(w);
            Assert.Null(iw.Job);
            Assert.True(iw.JobProblemText.IsVisible);
            Assert.Contains("Belege privat.json", iw.JobProblemText.Text);
            Assert.StartsWith("Kein Job des Belegeingangs geladen: ", iw.EmptyText.Text);
            Assert.Contains("Belege privat.json", iw.EmptyText.Text);
            Press(iw, Key.F9, PhysicalKey.F9);
            Assert.StartsWith("Kein Job des Belegeingangs geladen: ", iw.Status);
            Assert.True(iw.StatusText.Classes.Contains(RenameRowView.ErrorClass));
            iw.Close();

            // neben einem ladbaren Job: der Job wird gezeigt, der Kopf nennt die Datei trotzdem
            SaveJob();
            iw = Inbox(w);
            Assert.Equal("Belege", iw.Job?.Name);
            Assert.True(iw.JobProblemText.IsVisible);
            Assert.Contains("Belege privat.json", iw.JobProblemText.Text);
            iw.Close();
            w.Close();
        }

        /// <summary>
        /// I3: Mit „Jedes Mal fragen“ sagt Strg+R gleich, dass der Belegeingang nie an die KI sendet (auch nicht aus dem Fenster) und dass sich
        /// Belege von Hand benennen lassen – kein Hinweis-Dialog, keine Rede von einer fehlenden Zustimmung.
        /// </summary>
        [AvaloniaFact]
        public void Repropose_AskEveryTime_SaysNeverSends()
        {
            var platform = new FakePlatform();
            KiSettings ki = SeedKi(platform);
            ki.Routes[KiFeature.Inbox] = new KiRoute { ProviderId = "claude", AskEveryTime = true };
            _env.Store.Save(KiSettings.FileName, ki);
            InboxJob j = SaveJob();
            Transfer(j, "Scan0001.pdf", null, null, TransferState.New);
            var (w, _) = Open(platform);
            InboxWindow iw = Inbox(w);
            Select(iw, "Scan0001.pdf");

            Ctrl(iw, Key.R, PhysicalKey.R);
            Pump.Until(() => iw.Idle);
            Assert.Equal(InboxRunner.AskEveryTimeText, iw.Status);
            Assert.Empty(iw.OwnedWindows);
            iw.Close();
            w.Close();
        }

        /// <summary>
        /// M7: „In den Papierkorb“ im Bereich „Fehler“: die Datei samt Begründung über den Papierkorb (Standard Ja); ohne Papierkorb erst
        /// „Endgültig löschen“ mit Standard Nein, dann gelöscht – samt Begründung.
        /// </summary>
        [AvaloniaFact]
        public void Errors_DeleteToRecycleBin_PermanentDefaultNo()
        {
            InboxJob j = SaveJob();
            string errors = Directory.CreateDirectory(j.ErrorPath()).FullName;
            string doppelt = Path.Combine(errors, "doppelt.pdf"), kaputt = Path.Combine(errors, "kaputt.pdf");
            File.WriteAllText(doppelt, "%PDF-1.7 Musterstadt");
            File.WriteAllText(doppelt + ".txt", "Grund: bereits verarbeitet\n");
            File.WriteAllText(kaputt, "kein PDF");
            File.WriteAllText(kaputt + ".txt", "Grund: beschädigt\n");
            var platform = new FakePlatform { CanRecycleResult = true };
            var (w, _) = Open(platform);
            InboxWindow iw = Inbox(w);
            Ctrl(iw, Key.E, PhysicalKey.E);
            Assert.True(iw.ErrorList.IsKeyboardFocusWithin);
            Assert.Equal(0, iw.ErrorList.SelectedIndex);

            Press(iw, Key.Delete, PhysicalKey.Delete);
            ConfirmDialog d = WaitForConfirm(iw, "„doppelt.pdf“ in den Papierkorb?");
            Assert.True(d.FindControl<Button>("YesButton")!.IsDefault);
            Press(d, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => platform.Recycled.Contains(doppelt) && platform.Recycled.Contains(doppelt + ".txt"));   // Ersatz-Papierkorb: nur aufgezeichnet

            platform.CanRecycleResult = false;
            Pump.Until(() => iw.Idle);
            iw.ErrorList.SelectedIndex = 1;
            Pump.Until(() => iw.ErrorList.ContainerFromIndex(1) != null);
            iw.ErrorList.ContainerFromIndex(1)!.Focus(NavigationMethod.Tab);
            Press(iw, Key.Delete, PhysicalKey.Delete);
            d = WaitForConfirm(iw, "Kein Papierkorb: „kaputt.pdf“");
            Assert.True(d.FindControl<Button>("NoButton")!.IsDefault);
            Press(d, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => !d.IsVisible && iw.Idle);
            Assert.True(File.Exists(kaputt));

            iw.ErrorList.ContainerFromIndex(1)!.Focus(NavigationMethod.Tab);
            Press(iw, Key.Delete, PhysicalKey.Delete);
            d = WaitForConfirm(iw, "Kein Papierkorb: „kaputt.pdf“");
            Click(d.FindControl<Button>("YesButton")!);
            Pump.Until(() => !File.Exists(kaputt) && !File.Exists(kaputt + ".txt"), 30000);
            Assert.DoesNotContain(kaputt, platform.Recycled);
            iw.Close();
            w.Close();
        }

        /// <summary>Zugriffstasten eindeutig je Fenster, in beiden Sprachen gleich viele.</summary>
        [AvaloniaFact]
        public void AccessKeys_Unique_InBothLanguages()
        {
            var counts = new Dictionary<string, int>();
            foreach (string lang in new[] { "de", "en" })
            {
                L.Init(lang);
                foreach (Control dialog in new Control[] { new InboxWindow(), new FolderPickDialog() })
                {
                    var keys = dialog.GetLogicalDescendants().OfType<ContentControl>().Select(c => c.Content).OfType<string>()
                        .Where(t => t.Contains('_')).Select(t => char.ToUpperInvariant(t[t.IndexOf('_') + 1])).ToList();
                    string name = dialog.GetType().Name;
                    Assert.True(keys.Count == keys.Distinct().Count(), lang + " " + name + ": " + string.Join(",", keys));
                    if (lang == "de") counts[name] = keys.Count;
                    else Assert.True(counts[name] == keys.Count, name + ": de " + counts[name] + ", en " + keys.Count);
                }
            }
            Assert.True(counts["InboxWindow"] >= 11);
        }
    }
}
