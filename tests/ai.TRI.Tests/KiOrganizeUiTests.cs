using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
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
    /// Ordner aufräumen (Strg+Umschalt+O) durch das echte Hauptfenster: Auftrag beschreiben, Vorschlag nur nach Rückfrage (Ersatz-Anbieter, nie
    /// ein Netzaufruf, gesendet nur Namen, Größe, Datum und Unterordner), Vorschau gruppiert nach Zielordner (abwählen, F2 ändern, Konflikte
    /// sperren das Ausführen), Ausführen als ein Auftrag mit einer Rückgängig-Aktion. Vor „Ausführen“ ändert sich nichts. Schlüssel nur im Speicher.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public sealed class KiOrganizeUiTests : IDisposable
    {
        const string Secret = "sk-ant-test-0123456789";
        const KiData Sends = KiData.Names | KiData.FileList | KiData.Sentence;

        static readonly string[] Five =
            ["Rechnung R-1043.pdf", "Rechnung R-1044.pdf", "Mietvertrag Musterstraße 1.pdf", "Urlaub 2024 001.jpg", "Notiz.txt"];

        public void Dispose() => L.Init(L.Detect());

        // ---- Hilfen ----

        /// <summary>Ordner „Ablage“ mit den fünf Dateien und dem Unterordner „Rechnungen“.</summary>
        static string Ablage(TestEnv env)
        {
            string a = env.Folder("Ablage", Five);
            File.WriteAllText(Path.Combine(a, "Rechnung R-1043.pdf"), "1234567");
            Directory.CreateDirectory(Path.Combine(a, "Rechnungen"));
            return a;
        }

        /// <summary>Die übliche Antwort: Rechnungen in den vorhandenen Ordner, Vertrag und Foto in neue, die Notiz bleibt.</summary>
        static string Standard() => Answer(
            ("Rechnung R-1043.pdf", "Rechnungen", ""), ("Rechnung R-1044.pdf", "Rechnungen", ""),
            ("Mietvertrag Musterstraße 1.pdf", "Verträge", ""), ("Urlaub 2024 001.jpg", "Fotos", ""));

        static string Answer(params (string File, string Folder, string Name)[] rows)
        {
            var arr = new JsonArray();
            foreach (var (file, folder, name) in rows) arr.Add(new JsonObject { ["file"] = file, ["folder"] = folder, ["newName"] = name });
            return new JsonObject { ["assignments"] = arr, ["explanation"] = "Nach Art geordnet." }.ToJsonString();
        }

        static (MainWindow, AppRuntime) Open(TestEnv env, FakePlatform platform, string folder, FakeKiProvider? fake, KiData consent = Sends)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            var s = new KiSettings();
            s.Providers.Add(new KiProviderConfig { Id = "claude", Name = "Claude", Kind = KiProviderKind.Anthropic });
            s.Routes[KiFeature.Organize] = new KiRoute { ProviderId = "claude" };
            env.Store.Save(KiSettings.FileName, s);
            platform.Memory.Seed(KiService.KeyName("claude"), Secret);
            env.Session(folder, folder);
            var rt = env.Start(platform, null, (_, _) => fake ?? throw new InvalidOperationException("in diesem Test wird nichts gesendet"));
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            Pump.Until(() => w.Ki.AvailabilityKnown);
            if (consent != KiData.None) rt.Services.Ki!.Gate.Confirm(new KiConsent(KiFeature.Organize, "claude", consent, DateTime.UtcNow, null));
            return (w, rt);
        }

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None, string? symbol = null)
        {
            w.KeyPress(key, mods, physical, symbol);
            if (w.IsVisible) w.KeyRelease(key, mods, physical, symbol);
            Pump.Until(() => true);
        }

        static void CtrlShiftO(Window w) => Press(w, Key.O, PhysicalKey.O, RawInputModifiers.Control | RawInputModifiers.Shift);
        static void Enter(Window w) => Press(w, Key.Enter, PhysicalKey.Enter);
        static void Esc(Window w) => Press(w, Key.Escape, PhysicalKey.Escape);
        static void Space(Window w) => Press(w, Key.Space, PhysicalKey.Space, symbol: " ");
        static void Down(Window w) => Press(w, Key.Down, PhysicalKey.ArrowDown);
        static void Tab(Window w, bool back = false) => Press(w, Key.Tab, PhysicalKey.Tab, back ? RawInputModifiers.Shift : RawInputModifiers.None);
        static void Alt(Window w, Key key, PhysicalKey physical, string symbol) => Press(w, key, physical, RawInputModifiers.Alt, symbol);

        static void Click(Button b)
        {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => true);
        }

        static OverlayHost Overlays(Window w) => w.FindControl<OverlayHost>("Overlays")!;

        static T WaitForOverlay<T>(Window w) where T : Overlay
        {
            T? o = null;
            try
            {
                Pump.Until(() => (o = Overlays(w).Current as T) != null);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                throw new InvalidOperationException($"{typeof(T).Name} fehlt; offen: {Overlays(w).Current?.GetType().Name ?? "nichts"}; Meldung: {MessageOf(w)}", e);
            }
            Pump.Until(() => o!.AcceptsInput);
            return o!;
        }

        static (OverlayWindow Window, T Dialog) WaitForDialog<T>(Window owner) where T : Overlay
        {
            OverlayWindow? d = null;
            Pump.Until(() => (d = owner.OwnedWindows.OfType<OverlayWindow>().FirstOrDefault(x => x.IsVisible && x.Overlay is T)) != null);
            return (d!, (T)d!.Overlay);
        }

        static string MessageOf(Window w) => w.FindControl<TextBlock>("MessageText")!.Text ?? "";

        static void Settle()
        {
            for (int i = 0; i < 30; i++) Pump.Until(() => true);
        }

        /// <summary>Alle Einträge unter dem Ordner, relativ, sortiert (Ordner mit „/“ am Ende).</summary>
        static string[] Tree(string dir) => Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(dir, p).Replace('\\', '/') + (Directory.Exists(p) ? "/" : ""))
            .Order(StringComparer.Ordinal).ToArray();

        static JsonNode SentData(FakeKiProvider fake) => JsonNode.Parse(fake.Calls.Single().Request.Parts.OfType<KiText>().Single().Text)!;

        /// <summary>Strg+Umschalt+O, Startdialog (Vorgabe), „Vorschlag holen“ → die Vorschau.</summary>
        static OrganizePreviewDialog Preview(Window w)
        {
            CtrlShiftO(w);
            WaitForOverlay<OrganizeStartDialog>(w);
            Enter(w);
            return WaitForOverlay<OrganizePreviewDialog>(w);
        }

        /// <summary>Cursor der Vorschau per Pfeiltasten auf die Zeile dieser Datei.</summary>
        static void GoTo(Window w, OrganizePreviewDialog d, string file)
        {
            Press(w, Key.Home, PhysicalKey.Home);
            for (int i = 0; i < 20 && d.CurrentRow?.Item.Name != file; i++) Down(w);
            Assert.Equal(file, d.CurrentRow?.Item.Name);
        }

        static OrganizeRow Row(OrganizePreviewDialog d, string file) => d.Rows.Single(r => r.Item.Name == file);

        static OrganizeJob RunAndWait(Window w, AppRuntime rt)
        {
            Enter(w);
            Pump.Until(() => Overlays(w).Current == null);
            Pump.Until(() => rt.Services.Queue!.Jobs.Count == 1);
            var job = Assert.IsType<OrganizeJob>(rt.Services.Queue!.Jobs[0]);
            Pump.Until(() => job.IsFinished, 20000);
            return job;
        }

        // ---- Anfrage ----

        /// <summary>Stand 5: läuft „Ordner aufräumen“ (Startdialog offen), meldet ein zweites KI-Werkzeug „läuft gerade“ statt still nichts zu tun.</summary>
        [AvaloniaFact]
        public void Summary_WhileOrganizeRunning_ShowsBusyMessage()
        {
            using var env = new TestEnv();
            string a = Ablage(env);
            var fake = new FakeKiProvider().Reply(Standard());
            var (w, rt) = Open(env, new FakePlatform(), a, fake);
            CtrlShiftO(w);
            WaitForOverlay<OrganizeStartDialog>(w);

            Task second = w.Host.RunKiToolAsync(KiTool.Summarize);
            Pump.Until(() => second.IsCompleted);

            Assert.Equal("Eine andere KI-Funktion läuft gerade.", MessageOf(w));
            Assert.Empty(fake.Calls);
            Esc(w);
            w.Close();
        }

        [AvaloniaFact]
        public void Organize_CtrlShiftO_StartDialog_SendsNamesOnly()
        {
            using var env = new TestEnv();
            string a = Ablage(env);
            var fake = new FakeKiProvider().Reply(Standard());
            var (w, rt) = Open(env, new FakePlatform(), a, fake);

            CtrlShiftO(w);
            var start = WaitForOverlay<OrganizeStartDialog>(w);
            Assert.Equal("5 Dateien in „Ablage“ ordnen", start.Heading);
            Assert.True(start.KindRadio.IsChecked);
            Assert.False(start.RenameBox.IsChecked);
            Assert.False(start.FreeInput.IsEnabled);
            Assert.True(start.FetchButton.IsDefault);
            Assert.Contains("keine Inhalte", start.SentNote);
            Assert.Empty(fake.Calls);
            Enter(w);
            WaitForOverlay<OrganizePreviewDialog>(w);

            KiRequest req = fake.Calls.Single().Request;
            Assert.Equal((KiFeature.Organize, Sends), (req.Feature, req.Sends));
            JsonNode data = SentData(fake);
            Assert.Equal(Five.Order(StringComparer.Ordinal), data["files"]!.AsArray().Select(f => (string)f!["name"]!).Order(StringComparer.Ordinal));
            JsonNode r1043 = data["files"]!.AsArray().Single(f => (string)f!["name"]! == "Rechnung R-1043.pdf")!;
            Assert.Equal(7, (long)r1043["size"]!);
            Assert.Equal(File.GetLastWriteTimeUtc(Path.Combine(a, "Rechnung R-1043.pdf")).ToString("yyyy-MM-dd"), (string)r1043["modified"]!);
            Assert.Equal(new[] { "Rechnungen" }, data["existingFolders"]!.AsArray().Select(x => (string)x!));
            Assert.False((bool)data["renameAllowed"]!);
            string sent = req.System + "\n" + data.ToJsonString();
            foreach (string s in new[] { a, env.Data, env.Root, a.Replace('\\', '/') }) Assert.DoesNotContain(s, sent, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(rt.Platform is FakePlatform fp ? fp.FsUiThreadCalls : []);
            w.Close();
        }

        [AvaloniaFact]
        public void Organize_ConsentCancelled_NothingSent_NothingChanged()
        {
            using var env = new TestEnv();
            string a = Ablage(env);
            string[] before = Tree(a);
            var fake = new FakeKiProvider().Reply(Standard());
            var (w, rt) = Open(env, new FakePlatform(), a, fake, consent: KiData.None);

            CtrlShiftO(w);
            WaitForOverlay<OrganizeStartDialog>(w);
            Enter(w);
            var (dw, consent) = WaitForDialog<KiConsentDialog>(w);
            Assert.Contains("Ordner aufräumen", consent.FeatureBlock.Text);
            Pump.Until(() => consent.AcceptsInput);
            Click(consent.CancelButton);
            Pump.Until(() => !dw.IsVisible);
            Settle();

            Assert.Empty(fake.Calls);
            Assert.Null(Overlays(w).Current);
            Assert.Empty(rt.Services.Queue!.Jobs);
            Assert.Equal(before, Tree(a));
            w.Close();
        }

        [AvaloniaFact]
        public void Organize_MarkedFilesOnly()
        {
            using var env = new TestEnv();
            string a = Ablage(env);
            var fake = new FakeKiProvider().Reply(Answer(("Rechnung R-1043.pdf", "Rechnungen", ""), ("Notiz.txt", "Notizen", "")));
            var (w, rt) = Open(env, new FakePlatform(), a, fake);
            foreach (string n in new[] { "Rechnung R-1043.pdf", "Notiz.txt", "Rechnungen" })
            {
                Assert.True(rt.Ws.Left.Active.View.TrySelect(n), n);
                rt.Ws.Left.Active.View.ToggleMark();
            }

            CtrlShiftO(w);
            var start = WaitForOverlay<OrganizeStartDialog>(w);
            Assert.Equal("2 Dateien in „Ablage“ ordnen", start.Heading);
            Enter(w);
            var d = WaitForOverlay<OrganizePreviewDialog>(w);

            Assert.Equal(new[] { "Notiz.txt", "Rechnung R-1043.pdf" },
                SentData(fake)["files"]!.AsArray().Select(f => (string)f!["name"]!).Order(StringComparer.Ordinal));
            Assert.Equal(2, d.Rows.Count);
            w.Close();
        }

        [AvaloniaFact]
        public void Organize_MoreThan300_Message_NothingSent()
        {
            using var env = new TestEnv();
            string a = env.Folder("Ablage", Enumerable.Range(1, 301).Select(i => $"Urlaub 2024 {i:000}.jpg").ToArray());
            var fake = new FakeKiProvider();
            var (w, rt) = Open(env, new FakePlatform(), a, fake);

            CtrlShiftO(w);
            Pump.Until(() => MessageOf(w) == "Höchstens 300 Dateien auf einmal – bitte einen Teil markieren.");
            Settle();
            Assert.Null(Overlays(w).Current);
            Assert.Empty(fake.Calls);
            w.Close();
        }

        [AvaloniaFact]
        public void Organize_InvalidAnswer_Message_NoPreview()
        {
            using var env = new TestEnv();
            string a = Ablage(env);
            string[] before = Tree(a);
            var fake = new FakeKiProvider().Reply("""{"assignments":"alles nach C:/","explanation":"x"}""");
            var (w, rt) = Open(env, new FakePlatform(), a, fake);

            CtrlShiftO(w);
            WaitForOverlay<OrganizeStartDialog>(w);
            Enter(w);
            Pump.Until(() => MessageOf(w).Contains("assignments"));
            Settle();
            Assert.Null(Overlays(w).Current);
            Assert.Empty(rt.Services.Queue!.Jobs);
            Assert.Equal(before, Tree(a));
            w.Close();
        }

        // ---- Vorschau ----

        [AvaloniaFact]
        public void Organize_Preview_GroupedByFolder_NewMarked_HeaderCounts()
        {
            using var env = new TestEnv();
            string a = Ablage(env);
            var fake = new FakeKiProvider().Reply(Standard());
            var (w, rt) = Open(env, new FakePlatform(), a, fake);

            var d = Preview(w);

            Assert.Equal("4 Dateien in 3 Ordner (2 neu) · 0 umbenannt · 1 bleiben", d.Header);
            Assert.Equal(new[] { "Fotos (neu)", "Rechnungen", "Verträge (neu)", "Bleiben, wie sie sind" }, d.GroupTitles);
            // Reihenfolge der Liste: je Gruppe Kopfzeile, dann ihre Dateien; Unverändertes am Ende
            Assert.Equal(new[] { "Urlaub 2024 001.jpg", "Rechnung R-1043.pdf", "Rechnung R-1044.pdf", "Mietvertrag Musterstraße 1.pdf", "Notiz.txt" },
                d.ListedRows.Select(r => r.Item.Name));
            Assert.Equal(new[] { "☑", "Urlaub 2024 001.jpg", "Fotos", "", "wird verschoben" }, d.Cells(Row(d, "Urlaub 2024 001.jpg")));
            Assert.True(d.IsMuted(Row(d, "Notiz.txt")));
            Assert.False(d.IsSelectable(Row(d, "Notiz.txt")));
            Assert.True(d.CanRun);
            Assert.Equal("_Ausführen (4)", d.ExecuteButton.Content);
            Assert.True(d.ExecuteButton.IsDefault);
            Assert.Equal("Erklärung der KI: Nach Art geordnet.", d.ExplanationText);
            Assert.Equal("", d.UnknownText);
            w.Close();
        }

        [AvaloniaFact]
        public void Organize_UnknownFiles_Noted_AnswerShownSanitized()
        {
            using var env = new TestEnv();
            string a = Ablage(env);
            var fake = new FakeKiProvider().Reply(Answer(("Rechnung R-1043.pdf", "Rech\u202Enungen\u200B", ""), ("geheim.exe", "x", ""),
                ("Urlaub 2024 001.jpg", "../../Windows", "")));
            var (w, rt) = Open(env, new FakePlatform(), a, fake);

            var d = Preview(w);

            Assert.Equal("Die KI nannte 1 unbekannte Dateien – nicht übernommen.", d.UnknownText);
            OrganizeRow bad = Row(d, "Rechnung R-1043.pdf");
            Assert.Equal(OrganizeState.Invalid, bad.State);
            Assert.All(d.Cells(bad).Concat(d.GroupTitles), c => Assert.False(DisplayText.HasInvisible(c), c));
            Assert.Contains("Rechnungen", d.Cells(bad)[2]);
            Assert.True(d.IsRed(bad));
            Assert.Equal(OrganizeState.Invalid, Row(d, "Urlaub 2024 001.jpg").State);
            Assert.False(d.CanRun);
            w.Close();
        }

        [AvaloniaFact]
        public void Organize_NothingChangedBeforeRun()
        {
            using var env = new TestEnv();
            string a = Ablage(env);
            string[] before = Tree(a);
            var fake = new FakeKiProvider().Reply(Standard());
            var (w, rt) = Open(env, new FakePlatform(), a, fake);

            var d = Preview(w);
            Settle();
            Assert.Equal(before, Tree(a));
            Assert.Empty(rt.Services.Queue!.Jobs);

            Esc(w);
            Pump.Until(() => Overlays(w).Current == null);
            Settle();
            Assert.Equal(before, Tree(a));
            Assert.Empty(rt.Services.Queue.Jobs);
            Assert.Null(rt.Services.Undo!.LatestOpen());
            w.Close();
        }

        [AvaloniaFact]
        public void Organize_PreviewInputGuard_EarlyEnterIgnored()
        {
            using var env = new TestEnv();
            string a = Ablage(env);
            string[] before = Tree(a);
            var fake = new FakeKiProvider().Reply(Standard());
            var (w, rt) = Open(env, new FakePlatform(), a, fake);

            CtrlShiftO(w);
            WaitForOverlay<OrganizeStartDialog>(w);
            Enter(w);
            OrganizePreviewDialog? d = null;
            Pump.Until(() => (d = Overlays(w).Current as OrganizePreviewDialog) != null);
            Assert.True(d!.Guard >= Overlay.PromptInputGuard);
            Assert.False(d.AcceptsInput);
            Enter(w);                                                                    // gleich nach dem Erscheinen: zählt nicht
            Settle();
            Assert.Same(d, Overlays(w).Current);
            Assert.Empty(rt.Services.Queue!.Jobs);
            Assert.Equal(before, Tree(a));

            Pump.Until(() => d.AcceptsInput);
            RunAndWait(w, rt);
            w.Close();
        }

        // ---- Ausführen und Rückgängig ----

        [AvaloniaFact]
        public void Organize_Run_OneJob_FilesMoved_CtrlZ_RestoresAll()
        {
            using var env = new TestEnv();
            string a = Ablage(env);
            string[] before = Tree(a);
            var fake = new FakeKiProvider().Reply(Standard());
            // der Ersatz-Papierkorb merkt sich nur Pfade (nichts verschwindet): ohne Papierkorb zeichnet der Auftrag neue Ordner nicht auf, sie bleiben
            // nach Strg+Z leer stehen (Papierkorb und Ordner: OrganizeJobTests)
            var platform = new FakePlatform { CanRecycleResult = false };
            var (w, rt) = Open(env, platform, a, fake);

            Preview(w);
            OrganizeJob job = RunAndWait(w, rt);

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(new[]
            {
                "Fotos/", "Fotos/Urlaub 2024 001.jpg", "Notiz.txt", "Rechnungen/", "Rechnungen/Rechnung R-1043.pdf", "Rechnungen/Rechnung R-1044.pdf",
                "Verträge/", "Verträge/Mietvertrag Musterstraße 1.pdf",
            }, Tree(a));
            Assert.Equal("Ordner aufräumen läuft – Strg+Z nimmt alles zurück.", MessageOf(w));
            UndoAction act = rt.Services.Undo!.LatestOpen()!;
            Assert.Equal("Ordner aufräumen (4)", act.Title);
            Assert.Single(rt.Services.Undo.Recent());
            Assert.Empty(platform.FsUiThreadCalls);

            Press(w, Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
            var confirm = WaitForOverlay<UndoConfirmDialog>(w);
            Assert.False(confirm.ProblemsVisible, confirm.ProblemsText);
            Assert.Equal("Ordner aufräumen (4)", confirm.TitleText);
            Enter(w);
            Pump.Until(() => rt.Services.Queue!.Jobs.Count == 2);
            var undo = Assert.IsType<UndoJob>(rt.Services.Queue!.Jobs[1]);
            Pump.Until(() => undo.IsFinished, 20000);
            Assert.Equal(JobState.Done, undo.State);
            // alle Dateien an ihren alten Namen zurück; die neuen Ordner stehen leer da, nichts wurde gelöscht
            Assert.Equal(before, Tree(a).Where(p => p is not ("Fotos/" or "Verträge/")));
            Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(a, "Fotos")));
            Assert.Empty(platform.Recycled);
            w.Close();
        }

        /// <summary>
        /// Ruling S41-R4, ab Stand 5: liegt inzwischen eine eigene Datei in einem neuen Ordner, nimmt Strg+Z alles Übrige zurück – die
        /// Rückfrage nennt den Ordner als Hinweis, der Ordner bleibt mit der fremden Datei stehen; nichts geht verloren.
        /// </summary>
        [AvaloniaFact]
        public void Organize_Undo_ForeignFileInNewFolder_FilesBack_FolderKept()
        {
            using var env = new TestEnv();
            string a = Ablage(env);
            string[] before = Tree(a);
            var fake = new FakeKiProvider().Reply(Standard());
            var platform = new FakePlatform { BinDir = Path.Combine(env.Root, "korb") };      // Ersatz-Papierkorb: neue Ordner werden aufgezeichnet und wirklich entfernt
            var (w, rt) = Open(env, platform, a, fake);
            Preview(w);
            RunAndWait(w, rt);
            string foreign = Path.Combine(a, "Fotos", "eigene.txt");
            File.WriteAllText(foreign, "meins");

            Press(w, Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
            var confirm = WaitForOverlay<UndoConfirmDialog>(w);
            Assert.False(confirm.ProblemsVisible, confirm.ProblemsText);
            Assert.True(confirm.UndoButton.IsVisible);
            Assert.True(confirm.NotesVisible);
            Assert.Equal("Ordner " + Path.Combine(a, "Fotos") + " bleibt – darin liegt inzwischen anderes", confirm.NotesText);
            Enter(w);
            Pump.Until(() => rt.Services.Queue!.Jobs.Count == 2);
            var undo = Assert.IsType<UndoJob>(rt.Services.Queue!.Jobs[1]);
            Pump.Until(() => undo.IsFinished, 20000);

            Assert.Equal(JobState.DoneWithIssues, undo.State);
            Assert.Equal("meins", File.ReadAllText(foreign));
            // die Dateien an ihren alten Namen zurück; der saubere neue Ordner im Papierkorb, der mit der fremden Datei bleibt stehen
            Assert.Equal(before.Concat(new[] { "Fotos/", "Fotos/eigene.txt" }).Order(StringComparer.Ordinal), Tree(a));
            Assert.Equal(new[] { Path.Combine(a, "Verträge") }, platform.Recycled.ToArray());
            w.Close();
        }

        [AvaloniaFact]
        public void Organize_DeselectRow_NotMoved()
        {
            using var env = new TestEnv();
            string a = Ablage(env);
            var fake = new FakeKiProvider().Reply(Standard());
            var (w, rt) = Open(env, new FakePlatform(), a, fake);

            var d = Preview(w);
            GoTo(w, d, "Mietvertrag Musterstraße 1.pdf");
            Space(w);
            OrganizeRow row = Row(d, "Mietvertrag Musterstraße 1.pdf");
            Assert.False(row.Selected);
            Assert.Equal("☐", d.Cells(row)[0]);
            Assert.Equal("3 Dateien in 2 Ordner (1 neu) · 0 umbenannt · 2 bleiben", d.Header);
            Assert.Equal("_Ausführen (3)", d.ExecuteButton.Content);
            Assert.True(d.HasUnsaved);
            OrganizeJob job = RunAndWait(w, rt);

            Assert.Equal(JobState.Done, job.State);
            Assert.True(File.Exists(Path.Combine(a, "Mietvertrag Musterstraße 1.pdf")));
            Assert.False(Directory.Exists(Path.Combine(a, "Verträge")));
            Assert.True(File.Exists(Path.Combine(a, "Fotos", "Urlaub 2024 001.jpg")));
            w.Close();
        }

        [AvaloniaFact]
        public void Organize_ConflictRow_RunDisabled_UntilDeselected()
        {
            using var env = new TestEnv();
            string a = Ablage(env);
            var fake = new FakeKiProvider().Reply(Answer(("Rechnung R-1043.pdf", "Rechnungen", ""), ("Notiz.txt", "C:/Windows", "")));
            var (w, rt) = Open(env, new FakePlatform(), a, fake);

            var d = Preview(w);
            OrganizeRow bad = Row(d, "Notiz.txt");
            Assert.Equal(OrganizeState.Invalid, bad.State);
            Assert.True(bad.Selected);
            Assert.True(d.IsRed(bad));
            Assert.False(d.CanRun);
            Assert.False(d.ExecuteButton.IsEnabled);
            Assert.Equal("Zuerst die rot markierten Zeilen ändern oder abwählen.", ToolTip.GetTip(d.ExecuteButton));
            Enter(w);
            Settle();
            Assert.Same(d, Overlays(w).Current);
            Assert.Empty(rt.Services.Queue!.Jobs);

            GoTo(w, d, "Notiz.txt");
            Space(w);
            Assert.True(d.CanRun);
            Assert.True(d.ExecuteButton.IsEnabled);
            RunAndWait(w, rt);
            Assert.True(File.Exists(Path.Combine(a, "Notiz.txt")));
            Assert.True(File.Exists(Path.Combine(a, "Rechnungen", "Rechnung R-1043.pdf")));
            w.Close();
        }

        [AvaloniaFact]
        public void Organize_F2_EditFolder_Rechecked_ConflictBlocksRun()
        {
            using var env = new TestEnv();
            string a = Ablage(env);
            Directory.CreateDirectory(Path.Combine(a, "Archiv"));
            File.WriteAllText(Path.Combine(a, "Archiv", "Urlaub 2024 001.jpg"), "alt");
            var fake = new FakeKiProvider().Reply(Standard());
            var platform = new FakePlatform();
            var (w, rt) = Open(env, platform, a, fake);

            var d = Preview(w);
            GoTo(w, d, "Urlaub 2024 001.jpg");
            Press(w, Key.F2, PhysicalKey.F2);
            Pump.Until(() => d.FolderBox.IsFocused);
            Assert.Equal("Fotos", d.FolderBox.Text);
            Assert.False(d.NameBox.IsVisible);                                        // ohne „umbenennen“ nur der Ordner
            d.FolderBox.Text = "../Fotos";
            Enter(w);
            OrganizeRow row = Row(d, "Urlaub 2024 001.jpg");
            Assert.Equal(OrganizeState.Invalid, row.State);
            Assert.False(d.CanRun);
            Assert.False(d.Editing);

            // ein neu eingegebener Ordner wird im Hintergrund gelesen: dort liegt schon eine Datei gleichen Namens
            Press(w, Key.F2, PhysicalKey.F2);
            Pump.Until(() => d.FolderBox.IsFocused);
            d.FolderBox.Text = "archiv";
            Enter(w);
            Pump.Until(() => !d.Reading);
            Assert.Equal(OrganizeState.Exists, row.State);
            Assert.Equal("Archiv", row.Folder);                                        // Schreibweise wie vorhanden
            Assert.False(d.CanRun);
            Assert.Empty(platform.FsUiThreadCalls);

            // Esc im Bearbeiten verwirft nur die Eingabe, nicht die Vorschau
            Press(w, Key.F2, PhysicalKey.F2);
            Pump.Until(() => d.FolderBox.IsFocused);
            d.FolderBox.Text = "Bilder";
            Esc(w);
            Assert.False(d.Editing);
            Assert.Same(d, Overlays(w).Current);
            Assert.Equal("Archiv", row.Folder);

            Press(w, Key.F2, PhysicalKey.F2);
            Pump.Until(() => d.FolderBox.IsFocused);
            d.FolderBox.Text = "Bilder";
            Enter(w);
            Pump.Until(() => !d.Reading);
            Assert.Equal(OrganizeState.Ok, row.State);
            Assert.True(d.CanRun);
            Assert.Contains("Bilder (neu)", d.GroupTitles);
            RunAndWait(w, rt);
            Assert.True(File.Exists(Path.Combine(a, "Bilder", "Urlaub 2024 001.jpg")));
            Assert.Equal("alt", File.ReadAllText(Path.Combine(a, "Archiv", "Urlaub 2024 001.jpg")));
            w.Close();
        }

        [AvaloniaFact]
        public void Organize_RenameNotAllowed_NewNameFieldHidden_AnswerWithNameInvalid()
        {
            using var env = new TestEnv();
            string a = Ablage(env);
            var fake = new FakeKiProvider().Reply(Answer(("Rechnung R-1043.pdf", "Rechnungen", "2024-01 Rechnung R-1043.pdf"),
                ("Rechnung R-1044.pdf", "Rechnungen", "")));
            var (w, rt) = Open(env, new FakePlatform(), a, fake);

            var d = Preview(w);
            OrganizeRow row = Row(d, "Rechnung R-1043.pdf");
            Assert.Equal(OrganizeState.Invalid, row.State);
            Assert.Equal("Umbenennen ist nicht erlaubt.", d.Cells(row)[4]);
            Assert.False(d.CanRun);
            GoTo(w, d, "Rechnung R-1043.pdf");
            Press(w, Key.F2, PhysicalKey.F2);
            Pump.Until(() => d.FolderBox.IsFocused);
            Assert.False(d.NameBox.IsVisible);
            Esc(w);
            w.Close();
        }

        [AvaloniaFact]
        public void Organize_RenameAllowed_F2_EditsName()
        {
            using var env = new TestEnv();
            string a = Ablage(env);
            var fake = new FakeKiProvider().Reply(Answer(("Rechnung R-1043.pdf", "Rechnungen", "2024-01 Rechnung R-1043.pdf"),
                ("Rechnung R-1044.pdf", "Rechnungen", "")));
            var (w, rt) = Open(env, new FakePlatform(), a, fake);

            CtrlShiftO(w);
            var start = WaitForOverlay<OrganizeStartDialog>(w);
            Alt(w, Key.U, PhysicalKey.U, "u");
            Assert.True(start.RenameBox.IsChecked);
            Enter(w);
            var d = WaitForOverlay<OrganizePreviewDialog>(w);
            Assert.True((bool)SentData(fake)["renameAllowed"]!);
            OrganizeRow row = Row(d, "Rechnung R-1043.pdf");
            Assert.Equal(OrganizeState.Ok, row.State);
            Assert.Equal("2 Dateien in 1 Ordner (0 neu) · 1 umbenannt · 3 bleiben", d.Header);

            GoTo(w, d, "Rechnung R-1043.pdf");
            Press(w, Key.F2, PhysicalKey.F2);
            Pump.Until(() => d.FolderBox.IsFocused);
            Assert.True(d.NameBox.IsVisible);
            Assert.Equal("2024-01 Rechnung R-1043.pdf", d.NameBox.Text);
            d.NameBox.Text = "Rechnung R-1043.txt";
            Enter(w);
            Assert.Equal(OrganizeState.Invalid, row.State);                               // Endung darf sich nicht ändern
            Assert.False(d.CanRun);
            w.Close();
        }

        /// <summary>Prüfung Task 5, M1: nach F2 zurück auf den Ausgangszustand bleibt die Zeile änderbar.</summary>
        [AvaloniaFact]
        public void Organize_F2_RevertToOriginal_RowStaysEditable()
        {
            using var env = new TestEnv();
            string a = Ablage(env);
            var fake = new FakeKiProvider().Reply(Standard());
            var (w, rt) = Open(env, new FakePlatform(), a, fake);

            var d = Preview(w);
            OrganizeRow row = Row(d, "Urlaub 2024 001.jpg");
            GoTo(w, d, "Urlaub 2024 001.jpg");
            Press(w, Key.F2, PhysicalKey.F2);
            Pump.Until(() => d.FolderBox.IsFocused);
            d.FolderBox.Text = "";                                                         // zurück: bleibt, wo sie ist
            Enter(w);
            Assert.Equal(OrganizeState.Unchanged, row.State);

            GoTo(w, d, "Urlaub 2024 001.jpg");                                             // jetzt grau am Ende
            Press(w, Key.F2, PhysicalKey.F2);
            Pump.Until(() => d.FolderBox.IsFocused);
            Assert.True(d.Editing);
            d.FolderBox.Text = "Fotos";
            Enter(w);
            Pump.Until(() => !d.Reading);
            Assert.Equal(OrganizeState.Ok, row.State);
            Assert.True(row.Selected);
            Assert.Contains("Fotos (neu)", d.GroupTitles);

            // Leertaste an einer unveränderten Zeile wählt weiter nichts an (Festlegung 9)
            GoTo(w, d, "Notiz.txt");
            OrganizeRow note = Row(d, "Notiz.txt");
            bool before = note.Selected;
            Space(w);
            Assert.Equal(before, note.Selected);
            Assert.Equal(OrganizeState.Unchanged, note.State);
            w.Close();
        }

        /// <summary>Prüfung Task 5, M3: auf dem Mac (ohne F-Tasten) öffnet Cmd+R die Felder wie F2.</summary>
        [AvaloniaFact]
        public void Organize_CmdR_EditsRow_LikeF2()
        {
            using var env = new TestEnv();
            string a = Ablage(env);
            var fake = new FakeKiProvider().Reply(Standard());
            var (w, rt) = Open(env, new FakePlatform(), a, fake);

            var d = Preview(w);
            GoTo(w, d, "Urlaub 2024 001.jpg");
            Press(w, Key.R, PhysicalKey.R, RawInputModifiers.Meta);
            Pump.Until(() => d.FolderBox.IsFocused);
            Assert.True(d.Editing);
            Assert.Equal("Fotos", d.FolderBox.Text);
            d.FolderBox.Text = "Bilder";
            Enter(w);
            Pump.Until(() => !d.Reading);
            Assert.Equal("Bilder", Row(d, "Urlaub 2024 001.jpg").Folder);
            Assert.Same(d, Overlays(w).Current);                                           // nichts ausgeführt
            Assert.Empty(rt.Services.Queue!.Jobs);
            Esc(w);
            w.Close();
        }

        [AvaloniaFact]
        public void Organize_KeyboardOnly()
        {
            using var env = new TestEnv();
            string a = Ablage(env);
            var fake = new FakeKiProvider().Reply(Standard());
            var (w, rt) = Open(env, new FakePlatform(), a, fake);

            CtrlShiftO(w);
            var start = WaitForOverlay<OrganizeStartDialog>(w);
            Alt(w, Key.F, PhysicalKey.F, "f");                                           // „_Frei beschreiben“
            Assert.True(start.FreeRadio.IsChecked);
            Pump.Until(() => start.FreeInput.IsFocused);
            Enter(w);                                                                      // Pflichtfeld leer: bleibt offen
            Assert.Same(start, Overlays(w).Current);
            Assert.NotEqual("", start.ErrorText);
            Assert.Empty(fake.Calls);
            start.FreeInput.Text = "nach Kunde";
            Enter(w);
            var d = WaitForOverlay<OrganizePreviewDialog>(w);
            Assert.Equal("nach Kunde", (string)SentData(fake)["instruction"]!);

            Assert.True(d.ListBox.IsFocused);
            Down(w);
            Space(w);
            Assert.Single(d.Rows, r => !r.Selected);
            Press(w, Key.A, PhysicalKey.A, RawInputModifiers.Control, "a");               // Strg+A: alle Konfliktfreien wieder an
            Assert.All(d.Rows, r => Assert.True(r.Selected));
            Tab(w);
            Assert.True(d.ExecuteButton.IsFocused);
            Tab(w);
            Assert.True(d.CancelButton.IsFocused);
            Tab(w);
            Assert.True(d.ListBox.IsFocused);
            Tab(w, back: true);
            Assert.True(d.CancelButton.IsFocused);
            Tab(w, back: true);
            Assert.True(d.ExecuteButton.IsFocused);
            Enter(w);
            Pump.Until(() => rt.Services.Queue!.Jobs.Count == 1);
            var job = Assert.IsType<OrganizeJob>(rt.Services.Queue!.Jobs[0]);
            Pump.Until(() => job.IsFinished, 20000);
            Assert.Equal(JobState.Done, job.State);
            w.Close();
        }
    }
}
