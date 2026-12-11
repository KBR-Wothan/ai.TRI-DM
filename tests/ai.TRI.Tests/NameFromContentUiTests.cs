using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Aitri.Testing;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Namen aus dem Inhalt im Mehrfach-Umbenennen (Quelle „Aus dem Inhalt (KI)“) durch das echte Hauptfenster: Dateien werden im Hintergrund
    /// gelesen (Ersatz-Dokumentleser), je Datei geht eine Anfrage (Ersatz-Anbieter, nie ein Netzaufruf) – nacheinander, abbrechbar, mit
    /// Fortschritt. Die Vorschläge laufen durch die Vorschau: unsichere Zeilen gelb, doppelte/ungültige/zu lange rot; jede Zeile änderbar und
    /// abwählbar; ausgeführt wird erst nach Bestätigung als eine Rückgängig-Aktion. Neue Absender kommen erst beim Ausführen in die Liste.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public sealed class NameFromContentUiTests : IDisposable
    {
        const string Secret = "sk-ant-test-0123456789";
        const KiData AllData = KiData.Content | KiData.Hints | KiData.Names | KiData.Images;

        public void Dispose() => L.Init(L.Detect());

        /// <summary>
        /// Dokumentleser für Tests: Inhalt je Dateiname (sonst ein Text), auf Wunsch eine Ausnahme oder ein Tor, auf das das Lesen wartet;
        /// merkt sich die gelesenen Namen und ob je auf dem UI-Thread gelesen wurde.
        /// </summary>
        sealed class FakeDocuments : IDocumentReader
        {
            public ConcurrentDictionary<string, DocumentContent> Contents { get; } = new();
            public ConcurrentDictionary<string, Exception> Errors { get; } = new();
            public ConcurrentDictionary<string, Task> Gates { get; } = new();
            public ConcurrentQueue<string> Reads { get; } = new();
            public ConcurrentQueue<CancellationToken> Tokens { get; } = new();
            public bool ReadOnUiThread { get; private set; }
            readonly Dispatcher _ui = Dispatcher.UIThread;   // beim Anlegen festgehalten (siehe FakePlatform.Ui)

            public async Task<DocumentContent> ReadAsync(string path, int maxPages, int maxChars, bool imagesIfNoText, CancellationToken ct)
            {
                if (_ui.CheckAccess()) ReadOnUiThread = true;
                string name = Path.GetFileName(path);
                Reads.Enqueue(name);
                Tokens.Enqueue(ct);
                if (Gates.TryGetValue(name, out Task? gate)) await gate.WaitAsync(ct);
                ct.ThrowIfCancellationRequested();
                if (Errors.TryGetValue(name, out Exception? e)) throw e;
                return Contents.TryGetValue(name, out DocumentContent? c) ? c : new DocumentContent("Inhalt von " + name, [], 1, false);
            }
        }

        // ---- Hilfen ----

        /// <summary>
        /// Startet mit <paramref name="folder"/> auf beiden Seiten und dem Ersatz-Dokumentleser; mit <paramref name="ki"/> ist „Namen aus dem
        /// Inhalt“ auf „Claude“ geleitet (Schlüssel im Speicher) und – mit <paramref name="consent"/> – das Senden aller Datenarten schon erlaubt;
        /// <paramref name="configure"/> ändert die KI-Einstellungen vor dem Start. <paramref name="naming"/> wird vorher als naming.json gespeichert.
        /// </summary>
        static (MainWindow, AppRuntime) Open(TestEnv env, FakePlatform platform, string folder, FakeKiProvider? fake, FakeDocuments docs,
            bool ki = true, NamingFile? naming = null, bool consent = true, Action<KiSettings>? configure = null)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            if (naming != null) env.Store.Save(NamingStore.FileName, naming);
            if (ki)
            {
                var s = new KiSettings();
                s.Providers.Add(new KiProviderConfig { Id = "claude", Name = "Claude", Kind = KiProviderKind.Anthropic });
                s.Routes[KiFeature.NameFromContent] = new KiRoute { ProviderId = "claude" };
                configure?.Invoke(s);
                env.Store.Save(KiSettings.FileName, s);
                platform.Memory.Seed(KiService.KeyName("claude"), Secret);
            }
            env.Session(folder, folder);
            var rt = env.Start(platform, null, (_, _) => fake ?? throw new InvalidOperationException("in diesem Test wird nichts gesendet"));
            rt.Services.Documents = docs;
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            Pump.Until(() => w.Ki.AvailabilityKnown);
            if (ki && consent) rt.Services.Ki!.Gate.Confirm(new KiConsent(KiFeature.NameFromContent, "claude", AllData, DateTime.UtcNow, null));
            return (w, rt);
        }

        static bool AnyDialog(Window owner) => owner.OwnedWindows.Any(x => x.IsVisible);

        static KiRequest Request(KiData sends)
            => new(KiFeature.NameFromContent, "Benenne das Dokument.", [new KiText("Inhalt")], ContentNamer.Schema(false), sends);

        static NamingFile Naming(string hints = "", params (string Long, string Short)[] senders) => new()
        {
            Profile = new NamingProfile { Hints = hints },
            Senders = senders.Select(s => new SenderEntry { Long = s.Long, Short = s.Short }).ToList(),
        };

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None, string? symbol = null)
        {
            w.KeyPress(key, mods, physical, symbol);
            if (w.IsVisible) w.KeyRelease(key, mods, physical, symbol);
            Pump.Until(() => true);
        }

        static void Click(Button b)
        {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => true);
        }

        static OverlayHost Overlays(Window w) => w.FindControl<OverlayHost>("Overlays")!;

        static void WaitClosed(Window w) => Pump.Until(() => Overlays(w).Current == null);

        static T Ctl<T>(Control c, string name) where T : Control => c.FindControl<T>(name)!;

        static (OverlayWindow Window, T Dialog) WaitForDialog<T>(Window owner) where T : Overlay
        {
            OverlayWindow? d = null;
            Pump.Until(() => (d = owner.OwnedWindows.OfType<OverlayWindow>().FirstOrDefault(x => x.IsVisible && x.Overlay is T)) != null);
            return (d!, (T)d!.Overlay);
        }

        static string Sent(KiRequest r) => r.System + "\n" + string.Join("\n", r.Parts.OfType<KiText>().Select(t => t.Text));

        static string[] Files(string dir) => Directory.GetFileSystemEntries(dir).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal).ToArray();

        static void Mark(AppRuntime rt, params string[] names)
        {
            foreach (string n in names)
            {
                Assert.True(rt.Ws.Left.Active.View.TrySelect(n), n);
                rt.Ws.Left.Active.View.ToggleMark();
            }
        }

        /// <summary>Strg+M, dann Quelle „Aus dem Inhalt (KI)“ (Alt+K); wartet, bis die Benennung geladen ist und die Vorschau steht.</summary>
        static MultiRenameDialog OpenContent(Window w)
        {
            Press(w, Key.M, PhysicalKey.M, RawInputModifiers.Control);
            MultiRenameDialog? d = null;
            Pump.Until(() => (d = Overlays(w).Current as MultiRenameDialog) != null);
            Pump.Until(() => d!.GuardOver && d.PreviewCurrent);
            Assert.True(Ctl<Control>(d!, "SourceRow").IsVisible);
            Press(w, Key.K, PhysicalKey.K, RawInputModifiers.Alt, "k");
            Pump.Until(() => Ctl<Control>(d!, "ContentFields").IsVisible && d!.NamingLoaded && d.PreviewCurrent);
            Assert.False(Ctl<Control>(d!, "RuleFields").IsVisible);
            return d!;
        }

        /// <summary>Alt+H: Vorschläge holen; wartet, bis alle Anfragen fertig sind und die Vorschau steht.</summary>
        static void Fetch(Window w, MultiRenameDialog d)
        {
            Press(w, Key.H, PhysicalKey.H, RawInputModifiers.Alt, "h");
            Pump.Until(() => !d.IsKiWaiting && d.PreviewCurrent);
        }

        static void SelectRow(MultiRenameDialog d, int row)
        {
            Ctl<ListBox>(d, "PreviewList").SelectedIndex = row;
            d.FocusList();
            Pump.Until(() => Ctl<ListBox>(d, "PreviewList").IsKeyboardFocusWithin);
        }

        static string Answer(string sender, string subject, string date, string precision = "full", string newLong = "", string subjectCertainty = "high",
            string reason = "Briefkopf und Datum oben rechts.")
            => JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["absender"] = sender, ["neuerAbsenderLang"] = newLong, ["betreff"] = subject, ["datum"] = date, ["datumGenauigkeit"] = precision,
                ["person"] = "", ["objekt"] = "", ["nummer"] = "",
                ["sicherheit"] = new Dictionary<string, string>
                {
                    ["absender"] = "high", ["betreff"] = subjectCertainty, ["datum"] = "high", ["person"] = "high", ["objekt"] = "high", ["nummer"] = "high",
                },
                ["begruendung"] = reason,
            });

        static JsonElement Json(string s)
        {
            using var d = JsonDocument.Parse(s);
            return d.RootElement.Clone();
        }

        // ---- Grundregel 1 ----

        /// <summary>Ohne eingerichtete Funktion gibt es keine Quelle „Aus dem Inhalt“; fällt sie weg, kehrt ein offener Dialog zur Vorlage zurück.</summary>
        [AvaloniaFact]
        public void ContentSource_OnlyWhenAvailable()
        {
            using (var env = new TestEnv())
            {
                string a = env.Folder("a", "eins.pdf", "zwei.pdf");
                var (w, rt) = Open(env, new FakePlatform(), a, null, new FakeDocuments(), ki: false);
                Mark(rt, "eins.pdf", "zwei.pdf");
                Press(w, Key.M, PhysicalKey.M, RawInputModifiers.Control);
                MultiRenameDialog? d = null;
                Pump.Until(() => (d = Overlays(w).Current as MultiRenameDialog) != null && d.PreviewCurrent);
                Assert.False(Ctl<Control>(d!, "SourceRow").IsVisible);
                Assert.False(Ctl<Control>(d!, "ContentFields").IsVisible);
                w.Close();
            }

            using (var env = new TestEnv())
            {
                string a = env.Folder("a", "eins.pdf", "zwei.pdf");
                var (w, rt) = Open(env, new FakePlatform(), a, new FakeKiProvider(), new FakeDocuments());
                Mark(rt, "eins.pdf", "zwei.pdf");
                var d = OpenContent(w);

                // die Funktion fällt weg (z. B. in den Einstellungen abgeschaltet): zurück zur Vorlage, die Quelle verschwindet
                rt.Services.Ki!.UpdateSettings(new KiSettings());
                _ = w.Ki.RefreshAvailabilityAsync();
                Pump.Until(() => !Ctl<Control>(d, "SourceRow").IsVisible);
                Assert.False(Ctl<Control>(d, "ContentFields").IsVisible);
                Assert.True(Ctl<Control>(d, "RuleFields").IsVisible);
                w.Close();
            }
        }

        // ---- Vorschläge ----

        [AvaloniaFact]
        public void NameFromContent_PreviewFilled_LowCertaintyYellow()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "a-scan.pdf", "b-scan.pdf", "c-notiz.txt", "d-gesperrt.pdf");
            var platform = new FakePlatform();
            var fake = new FakeKiProvider();
            var docs = new FakeDocuments();
            byte[] page = [0x89, (byte)'P', (byte)'N', (byte)'G', 7];
            docs.Contents["a-scan.pdf"] = new DocumentContent("Finanzamt Musterstadt – Bescheid über den Grundsteuerwert", [], 2, false);
            docs.Contents["b-scan.pdf"] = new DocumentContent("", [page], 1, true);
            docs.Contents["c-notiz.txt"] = new DocumentContent("Einkaufen: Milch", [], 1, false);
            docs.Errors["d-gesperrt.pdf"] = new FsException(FsError.InUse, Path.Combine(a, "d-gesperrt.pdf"), "Die Datei wird von einem anderen Programm verwendet.");
            var (w, rt) = Open(env, platform, a, fake, docs,
                naming: Naming("Personenkürzel: MM = Max Mustermann", ("Finanzamt Musterstadt", "FA Musterstadt"), ("Musterbank AG", "Musterbank")));
            Mark(rt, "a-scan.pdf", "b-scan.pdf", "c-notiz.txt", "d-gesperrt.pdf");
            var d = OpenContent(w);
            Assert.Equal("{Absender} - {Betreff} - {Datum:yyMMdd}", Ctl<TextBox>(d, "ContentTemplateInput").Text);
            Assert.Equal("Personenkürzel: MM = Max Mustermann", Ctl<TextBox>(d, "HintsInput").Text);

            fake.Reply(Answer("FA Musterstadt", "Bescheid Grundsteuerwert", "2023-10-13", reason: "Briefkopf des Finanzamts."));
            fake.Reply(Answer("Musterbank AG", "Kontoauszug", "2024-01-31", subjectCertainty: "low"));
            fake.Reply(Answer("", "Notiz Einkauf", "", precision: "unknown"));
            Fetch(w, d);

            // drei Anfragen (die gesperrte Datei wird nicht gesendet), je Datei nur der Name, Inhalt bzw. Seitenbild, Hinweise, Absenderliste
            Assert.Equal(3, fake.Calls.Count);
            foreach (FakeKiProvider.Call call in fake.Calls)
            {
                Assert.Equal(KiFeature.NameFromContent, call.Request.Feature);
                string sent = Sent(call.Request);
                Assert.Contains("Personenkürzel: MM = Max Mustermann", sent);
                Assert.Contains("""{"long":"Finanzamt Musterstadt","short":"FA Musterstadt"}""", sent);
                foreach (string s in new[] { a, env.Data, env.Root }) Assert.DoesNotContain(s, sent, StringComparison.OrdinalIgnoreCase);
            }
            Assert.Contains("a-scan.pdf", Sent(fake.Calls[0].Request));
            Assert.Contains("Bescheid über den Grundsteuerwert", Sent(fake.Calls[0].Request));
            Assert.Equal(KiData.Content | KiData.Hints | KiData.Names, fake.Calls[0].Request.Sends);
            Assert.Equal(AllData, fake.Calls[1].Request.Sends);                                             // der Scan schickt das Seitenbild
            Assert.Same(page, Assert.Single(fake.Calls[1].Request.Parts.OfType<KiImage>()).Png);

            // die Vorschau: Endung bleibt, Kurzform aus der Liste; unsicher gelb, die gesperrte Datei mit Meldung, nichts rot
            Assert.Equal(new[] { "FA Musterstadt - Bescheid Grundsteuerwert - 231013.pdf", "Musterbank - Kontoauszug - 240131.pdf", "Notiz Einkauf.txt", "d-gesperrt.pdf" },
                d.NewNames);
            Assert.Equal(new[] { false, true, true, false }, d.YellowRows);
            Assert.Equal(0, d.ConflictCount);
            string?[] notes = d.RowNotes;
            Assert.Equal("Vorschlag der KI", notes[0]);
            Assert.Equal("Vorschlag der KI · Unsicher: Betreff", notes[1]);
            Assert.Equal("Vorschlag der KI · Absender fehlt · Datum fehlt", notes[2]);
            Assert.Equal("Die Datei wird von einem anderen Programm verwendet.", notes[3]);
            Assert.Equal("Fertig: 3 Vorschläge, 1 ohne Vorschlag", d.FetchProgressText);
            Assert.Equal("Umbenannt werden: 3 von 4", d.Status);

            // die Begründung der gewählten Zeile steht unter der Liste
            SelectRow(d, 0);
            Pump.Until(() => d.ReasonText == "Begründung der KI: Briefkopf des Finanzamts.");

            // gelesen nur im Hintergrund; nichts umbenannt, bevor bestätigt wird
            Assert.False(docs.ReadOnUiThread);
            Assert.Empty(platform.FsUiThreadCalls);
            Assert.Equal(new[] { "a-scan.pdf", "b-scan.pdf", "c-notiz.txt", "d-gesperrt.pdf" }, Files(a));
            Assert.Empty(rt.Services.Queue!.Jobs);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Assert.Equal(new[] { "a-scan.pdf", "b-scan.pdf", "c-notiz.txt", "d-gesperrt.pdf" }, Files(a));
            w.Close();
        }

        /// <summary>Zwei Dateien mit gleichem Vorschlag: beide rot, nicht ausführbar; ungültige Zeichen und zu lange Namen ebenso (Review-Schwerpunkt 3).</summary>
        [AvaloniaFact]
        public void TwoFilesSameProposal_BothMarkedDuplicate_ExecuteDisabled()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "a.pdf", "b.pdf", "c.pdf", "d.pdf");
            var fake = new FakeKiProvider();
            NamingFile naming = Naming("", ("Finanzamt Musterstadt", "FA Musterstadt"));
            naming.Profile.MaxNameLength = 50;
            var (w, rt) = Open(env, new FakePlatform(), a, fake, new FakeDocuments(), naming: naming);
            Mark(rt, "a.pdf", "b.pdf", "c.pdf", "d.pdf");
            var d = OpenContent(w);

            fake.Reply(Answer("FA Musterstadt", "Bescheid", "2023-10-13"));
            fake.Reply(Answer("FA Musterstadt", "Bescheid", "2023-10-13"));
            fake.Reply(Answer("FA Musterstadt", "Termin 12:30", "2023-10-13"));
            fake.Reply(Answer("FA Musterstadt", "Bescheid über die Feststellung des Grundsteuerwerts", "2023-10-13"));
            Fetch(w, d);

            Assert.Equal(new[]
            {
                "FA Musterstadt - Bescheid - 231013.pdf", "FA Musterstadt - Bescheid - 231013.pdf", "FA Musterstadt - Termin 12-30 - 231013.pdf",
                "FA Musterstadt - Bescheid über die Feststellung des Grundsteuerwerts - 231013.pdf",
            }, d.NewNames);                                                                                   // Zeichen repariert, nichts gekürzt
            Assert.Equal(new[] { RenameState.Duplicate, RenameState.Duplicate, RenameState.Ok, RenameState.Invalid }, d.Rows.Select(r => r.State));
            Assert.Null(d.Rows[2].Message);
            Assert.Equal("Vorschlag der KI · Zeichen ersetzt", d.RowNotes[2]);
            Assert.Equal($"Name zu lang: {d.NewNames[3].Length} Zeichen, höchstens 50", d.Rows[3].Message);
            Assert.Equal(3, d.ConflictCount);
            Assert.True(d.RedCells >= 3);
            var execute = Ctl<Button>(d, "ExecuteButton");
            Assert.False(execute.IsEnabled);
            Assert.Equal("3 Konflikte – erst beheben", d.Status);

            // Enter führt nichts aus
            Ctl<TextBox>(d, "ContentTemplateInput").Focus(NavigationMethod.Tab);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => true);
            Assert.Same(d, Overlays(w).Current);
            Assert.Empty(rt.Services.Queue!.Jobs);

            // Zeilen abwählen (Leertaste): ihr Name bleibt; danach ist nichts mehr doppelt, ungültig oder zu lang
            foreach (int row in new[] { 1, 2, 3 })
            {
                SelectRow(d, row);
                Press(w, Key.Space, PhysicalKey.Space);
            }
            Pump.Until(() => d.PreviewCurrent && d.ConflictCount == 0);
            Assert.Equal(new[] { "FA Musterstadt - Bescheid - 231013.pdf", "b.pdf", "c.pdf", "d.pdf" }, d.NewNames);
            Assert.Equal("abgewählt – Name bleibt", d.RowNotes[1]);
            Assert.True(execute.IsEnabled);
            Assert.Equal(new[] { "a.pdf", "b.pdf", "c.pdf", "d.pdf" }, Files(a));
            w.Close();
        }

        /// <summary>
        /// Eine abgewählte Zeile (Leertaste, nur bei Namen aus dem Inhalt) zählt als ungespeicherte Änderung: ein Klick neben den Dialog
        /// schließt ihn nicht, der Hinweis erscheint. Wieder angewählt ist nichts mehr zu verlieren, und der Klick daneben schließt.
        /// </summary>
        [AvaloniaFact]
        public void ContentMode_DeselectedRow_CountsAsUnsavedChange()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "a.pdf", "b.pdf");
            var (w, rt) = Open(env, new FakePlatform(), a, new FakeKiProvider(), new FakeDocuments());
            Mark(rt, "a.pdf", "b.pdf");
            var d = OpenContent(w);
            Assert.False(d.HasUnsaved);
            void ClickBeside()
            {
                Avalonia.Point at = Avalonia.VisualExtensions.TranslatePoint(Overlays(w), new Avalonia.Point(2, 2), w)!.Value;
                w.MouseDown(at, MouseButton.Left);
                w.MouseUp(at, MouseButton.Left);
                Pump.Until(() => true);
            }

            SelectRow(d, 1);
            Press(w, Key.Space, PhysicalKey.Space);
            Pump.Until(() => d.PreviewCurrent && d.RowNotes[1] == "abgewählt – Name bleibt");
            Assert.True(d.HasUnsaved);
            ClickBeside();
            Assert.False(d.IsClosed);
            Assert.Equal("Ungespeicherte Änderungen – Esc verwirft sie.", w.FindControl<TextBlock>("MessageText")!.Text);

            SelectRow(d, 1);
            Press(w, Key.Space, PhysicalKey.Space);   // wieder angewählt
            Pump.Until(() => d.PreviewCurrent && d.RowNotes[1] != "abgewählt – Name bleibt");
            Assert.False(d.HasUnsaved);
            ClickBeside();
            Pump.Until(() => d.IsClosed);
            w.Close();
        }

        // ---- Ausführen ----

        [AvaloniaFact]
        public void Execute_OneUndoAction()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "a.pdf", "b.pdf", "c.pdf");
            var fake = new FakeKiProvider();
            var (w, rt) = Open(env, new FakePlatform(), a, fake, new FakeDocuments(), naming: Naming("", ("Finanzamt Musterstadt", "FA Musterstadt")));
            Mark(rt, "a.pdf", "b.pdf", "c.pdf");
            var d = OpenContent(w);
            fake.Reply(Answer("FA Musterstadt", "Bescheid", "2023-10-13"));
            fake.Reply(Answer("FA Musterstadt", "Mahnung", "2023-11-02"));
            fake.Reply(Answer("FA Musterstadt", "Erinnerung", "2023-12-24"));
            Fetch(w, d);

            // eine Zeile von Hand ändern (F2), eine Vorlage ändern: alles nur Vorschau, der Name von Hand gilt
            SelectRow(d, 2);
            Press(w, Key.F2, PhysicalKey.F2);
            Pump.Until(() => d.EditBox is { IsFocused: true });
            Assert.Equal("FA Musterstadt - Erinnerung - 231224.pdf", d.EditBox!.Text);
            d.EditBox.Text = "Erinnerung Finanzamt.pdf";
            Press(w, Key.Enter, PhysicalKey.Enter);
            Ctl<TextBox>(d, "ContentTemplateInput").Text = "{Datum:yyyy-MM-dd} {Betreff}";
            Pump.Until(() => d.PreviewCurrent && d.NewNames.SequenceEqual(new[] { "2023-10-13 Bescheid.pdf", "2023-11-02 Mahnung.pdf", "Erinnerung Finanzamt.pdf" }));
            Assert.Equal("von Hand geändert", d.RowNotes[2]);
            Assert.Equal(3, fake.Calls.Count);                                                         // eine andere Vorlage fragt nicht neu

            Ctl<TextBox>(d, "ContentTemplateInput").Focus(NavigationMethod.Tab);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => rt.Services.Queue!.Jobs.Count == 1);
            var job = Assert.IsType<RenameJob>(rt.Services.Queue!.Jobs[0]);
            Pump.Until(() => job.IsFinished, 20000);
            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(new[] { "2023-10-13 Bescheid.pdf", "2023-11-02 Mahnung.pdf", "Erinnerung Finanzamt.pdf" }, Files(a));

            // ein Lauf = eine Rückgängig-Aktion; Strg+Z nimmt alles zurück
            UndoAction act = rt.Services.Undo!.LatestOpen()!;
            Assert.Equal("Mehrfach-Umbenennen (3)", act.Title);
            Assert.Equal(3, act.Steps.Count);
            Press(w, Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
            UndoConfirmDialog? confirm = null;
            Pump.Until(() => (confirm = Overlays(w).Current as UndoConfirmDialog) != null);
            Pump.Until(() => confirm!.AcceptsInput);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => rt.Services.Queue.Jobs.Count == 2);
            var undo = Assert.IsType<UndoJob>(rt.Services.Queue.Jobs[1]);
            Pump.Until(() => undo.IsFinished, 20000);
            Assert.Equal(new[] { "a.pdf", "b.pdf", "c.pdf" }, Files(a));

            // die geänderte Vorlage ist gespeichert
            Pump.Until(() => env.Peek<NamingFile>(NamingStore.FileName).Profile.Template == "{Datum:yyyy-MM-dd} {Betreff}");
            w.Close();
        }

        [AvaloniaFact]
        public void NewSender_AddedOnlyOnExecute()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "a.pdf", "b.pdf");
            var fake = new FakeKiProvider();
            var (w, rt) = Open(env, new FakePlatform(), a, fake, new FakeDocuments(), naming: Naming("", ("Finanzamt Musterstadt", "FA Musterstadt")));
            static bool Has(NamingFile f, string longForm) => f.Senders.Any(s => s.Long == longForm);
            string NewA() => Answer("Neue Versicherung", "Versicherungsschein", "2024-05-02", newLong: "Neue Versicherung AG");
            string NewB() => Answer("Bauamt Muster", "Baugenehmigung", "2024-06-01", newLong: "Bauaufsichtsamt Musterstadt");
            Mark(rt, "a.pdf", "b.pdf");

            // vorgeschlagen, aber abgebrochen: die Liste bleibt, wie sie war
            var d = OpenContent(w);
            fake.Reply(NewA());
            fake.Reply(NewB());
            Fetch(w, d);
            Assert.Equal(new[] { "Neue Versicherung - Versicherungsschein - 240502.pdf", "Bauamt Muster - Baugenehmigung - 240601.pdf" }, d.NewNames);
            Assert.Equal("Vorschlag der KI · Neuer Absender: Neue Versicherung AG → Neue Versicherung", d.RowNotes[0]);
            Assert.Equal(new[] { true, true }, d.YellowRows);
            Pump.Until(() => rt.Saver.Pending == 0);
            Assert.False(Has(env.Peek<NamingFile>(NamingStore.FileName), "Neue Versicherung AG"));
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Pump.Until(() => rt.Saver.Pending == 0);
            NamingFile after = env.Peek<NamingFile>(NamingStore.FileName);
            Assert.False(Has(after, "Neue Versicherung AG"));
            Assert.False(Has(after, "Bauaufsichtsamt Musterstadt"));

            // ausgeführt: nur der Absender der ausgeführten Zeile kommt in die Liste (die abgewählte bleibt draußen)
            d = OpenContent(w);
            fake.Reply(NewA());
            fake.Reply(NewB());
            Fetch(w, d);
            SelectRow(d, 1);
            Press(w, Key.Space, PhysicalKey.Space);
            Pump.Until(() => d.PreviewCurrent && d.NewNames[1] == "b.pdf");
            Ctl<TextBox>(d, "ContentTemplateInput").Focus(NavigationMethod.Tab);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => Has(env.Peek<NamingFile>(NamingStore.FileName), "Neue Versicherung AG"));
            NamingFile saved = env.Peek<NamingFile>(NamingStore.FileName);
            Assert.Equal(new[] { ("Finanzamt Musterstadt", "FA Musterstadt"), ("Neue Versicherung AG", "Neue Versicherung") },
                saved.Senders.Select(s => (s.Long, s.Short)));
            Pump.Until(() => Files(a).SequenceEqual(new[] { "Neue Versicherung - Versicherungsschein - 240502.pdf", "b.pdf" }));

            // beim nächsten Mal steht er in der Liste, die an die KI geht
            Mark(rt, "b.pdf");
            d = OpenContent(w);
            fake.Reply(NewB());
            Fetch(w, d);
            Assert.Contains("""{"long":"Neue Versicherung AG","short":"Neue Versicherung"}""", Sent(fake.Calls[^1].Request));
            w.Close();
        }

        // ---- Abbruch ----

        [AvaloniaFact]
        public void Cancel_StopsFurtherRequests()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "a.pdf", "b.pdf", "c.pdf");
            var fake = new FakeKiProvider();
            var docs = new FakeDocuments();
            var (w, rt) = Open(env, new FakePlatform(), a, fake, docs, naming: Naming("", ("Finanzamt Musterstadt", "FA Musterstadt")));
            Mark(rt, "a.pdf", "b.pdf", "c.pdf");
            var d = OpenContent(w);
            var execute = Ctl<Button>(d, "ExecuteButton");

            // die erste Antwort kommt sofort, die zweite wartet: Fortschritt, „Umbenennen“ gesperrt; Esc bricht ab, der Dialog bleibt
            var gate = new TaskCompletionSource();
            fake.Enqueue((_, model) =>
            {
                fake.WaitBefore = gate.Task;
                return new KiResult(Json(Answer("FA Musterstadt", "Bescheid", "2023-10-13")), fake.DefaultUsage, model, null);
            });
            fake.Reply(Answer("FA Musterstadt", "Mahnung", "2023-11-02"));
            fake.Reply(Answer("FA Musterstadt", "Erinnerung", "2023-12-24"));
            Press(w, Key.H, PhysicalKey.H, RawInputModifiers.Alt, "h");
            Pump.Until(() => fake.Calls.Count == 2 && d.IsKiWaiting);
            Assert.Equal("Vorschlag 2 von 3 …", d.FetchProgressText);
            Assert.False(execute.IsEnabled);
            Assert.True(Ctl<Button>(d, "StopButton").IsVisible);
            Pump.Until(() => d.PreviewCurrent && d.NewNames[0] == "FA Musterstadt - Bescheid - 231013.pdf");   // schon erhalten: steht da

            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !d.IsKiWaiting && fake.Calls[1].Token.IsCancellationRequested);
            Assert.Same(d, Overlays(w).Current);
            Assert.Equal("Angehalten nach 1 von 3 Dateien – erhaltene Vorschläge bleiben.", d.FetchProgressText);
            gate.SetResult();                                                                            // eine späte Antwort ändert nichts
            for (int i = 0; i < 20; i++) Pump.Until(() => true);
            Assert.Equal(2, fake.Calls.Count);                                                           // keine weitere Anfrage
            Assert.DoesNotContain("c.pdf", docs.Reads);                                                  // die dritte Datei wird nicht einmal gelesen
            Pump.Until(() => d.PreviewCurrent);
            Assert.Equal(new[] { "FA Musterstadt - Bescheid - 231013.pdf", "b.pdf", "c.pdf" }, d.NewNames);
            Assert.True(execute.IsEnabled);

            // „Anhalten“ während eine Datei gelesen wird: das Lesen bricht ab, gesendet wird nichts mehr
            var readGate = new TaskCompletionSource();
            docs.Gates["b.pdf"] = readGate.Task;
            int calls = fake.Calls.Count, reads = docs.Reads.Count;
            Click(Ctl<Button>(d, "FetchButton"));
            Pump.Until(() => docs.Reads.Count == reads + 2 && d.IsKiWaiting);                            // a.pdf neu, b.pdf wartet
            Click(Ctl<Button>(d, "StopButton"));
            Pump.Until(() => !d.IsKiWaiting && docs.Tokens.Last().IsCancellationRequested);
            readGate.SetResult();
            for (int i = 0; i < 20; i++) Pump.Until(() => true);
            Assert.Equal(calls + 1, fake.Calls.Count);
            Assert.Equal(reads + 2, docs.Reads.Count);

            // ausgeführt wird nur, was da ist
            Pump.Until(() => d.PreviewCurrent && execute.IsEnabled);
            Ctl<TextBox>(d, "ContentTemplateInput").Focus(NavigationMethod.Tab);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => Files(a).Length == 3 && Files(a).Contains("b.pdf") && Files(a).Contains("c.pdf") && !Files(a).Contains("a.pdf"));
            w.Close();
        }

        /// <summary>Während des Holens abgewählt: eine noch nicht gelesene Datei wird nie gelesen, eine gerade gelesene nie gesendet (Grundregel 3).</summary>
        [AvaloniaFact]
        public void DeselectDuringFetch_NeverReadNorSent()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "a.pdf", "b.pdf", "c.pdf");
            var fake = new FakeKiProvider();
            var docs = new FakeDocuments();
            var readGate = new TaskCompletionSource();
            docs.Gates["b.pdf"] = readGate.Task;
            var (w, rt) = Open(env, new FakePlatform(), a, fake, docs, naming: Naming("", ("Finanzamt Musterstadt", "FA Musterstadt")));
            Mark(rt, "a.pdf", "b.pdf", "c.pdf");
            var d = OpenContent(w);
            fake.Reply(Answer("FA Musterstadt", "Bescheid", "2023-10-13"));
            fake.Reply(Answer("FA Musterstadt", "Mahnung", "2023-11-02"));
            fake.Reply(Answer("FA Musterstadt", "Erinnerung", "2023-12-24"));

            Press(w, Key.H, PhysicalKey.H, RawInputModifiers.Alt, "h");
            Pump.Until(() => fake.Calls.Count == 1 && docs.Reads.Count == 2 && d.IsKiWaiting);         // a gesendet, b wird gelesen
            foreach (int row in new[] { 1, 2 })                                                          // b (wird gelesen) und c abwählen
            {
                SelectRow(d, row);
                Press(w, Key.Space, PhysicalKey.Space);
            }
            readGate.SetResult();
            Pump.Until(() => !d.IsKiWaiting && d.PreviewCurrent);

            Assert.Single(fake.Calls);                                                                   // weder b noch c gesendet
            Assert.Equal(new[] { "a.pdf", "b.pdf" }, docs.Reads);                                        // c nie gelesen
            Assert.Equal(new[] { "FA Musterstadt - Bescheid - 231013.pdf", "b.pdf", "c.pdf" }, d.NewNames);
            Assert.Equal("Fertig: 1 Vorschläge, 0 ohne Vorschlag", d.FetchProgressText);
            w.Close();
        }

        /// <summary>
        /// Eine Rückfrage je Durchgang (R34): sie nennt die Zahl der Dateien, „Senden“ gilt für die weiteren Dateien des Durchgangs; braucht eine
        /// Datei mehr (Seitenbilder), wird neu gefragt; ein neuer Durchgang fragt wieder – abgebrochen hält das Holen an, nichts wird gesendet.
        /// </summary>
        [AvaloniaFact]
        public void OneConsentPerRun_NamesFileCount_AsksAgainForMoreData()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "a.pdf", "b.pdf", "c.pdf");
            var fake = new FakeKiProvider();
            var docs = new FakeDocuments();
            docs.Contents["c.pdf"] = new DocumentContent("", [[0x89, (byte)'P', (byte)'N', (byte)'G']], 1, true);
            var (w, rt) = Open(env, new FakePlatform(), a, fake, docs, naming: Naming("", ("Finanzamt Musterstadt", "FA Musterstadt")), consent: false);
            Mark(rt, "a.pdf", "b.pdf", "c.pdf");
            var d = OpenContent(w);
            fake.Reply(Answer("FA Musterstadt", "Bescheid", "2023-10-13"));
            fake.Reply(Answer("FA Musterstadt", "Mahnung", "2023-11-02"));
            fake.Reply(Answer("FA Musterstadt", "Erinnerung", "2023-12-24"));

            Click(Ctl<Button>(d, "FetchButton"));
            var (dw, consent) = WaitForDialog<KiConsentDialog>(w);
            Assert.Empty(fake.Calls);
            Assert.EndsWith("\nGilt für diesen Durchgang: 3 Dateien, je Datei eine Anfrage.", consent.MessageBlock.Text);
            Pump.Until(() => consent.AcceptsInput);
            Click(consent.SendButton);
            Pump.Until(() => !dw.IsVisible);

            // b ohne Rückfrage; c schickt ein Seitenbild – das war nicht bestätigt: neu gefragt
            Pump.Until(() => fake.Calls.Count == 2 && AnyDialog(w));
            (dw, consent) = WaitForDialog<KiConsentDialog>(w);
            Assert.Contains("Seitenbilder", consent.MessageBlock.Text);
            Pump.Until(() => consent.AcceptsInput);
            Click(consent.SendButton);
            Pump.Until(() => !d.IsKiWaiting && d.PreviewCurrent);
            Assert.Equal(3, fake.Calls.Count);
            Assert.False(File.Exists(Path.Combine(env.SettingsDir, KiGate.ConsentFile)));               // nur für diesen Durchgang, nichts gemerkt
            Assert.True(d.IsKeyboardFocusWithin);

            // ein neuer Durchgang fragt wieder; abgebrochen: angehalten, nichts gesendet, nur die erste Datei gelesen
            int reads = docs.Reads.Count;
            fake.Reply(Answer("FA Musterstadt", "Neu", "2024-01-01"));
            Click(Ctl<Button>(d, "FetchButton"));
            (dw, consent) = WaitForDialog<KiConsentDialog>(w);
            Pump.Until(() => consent.AcceptsInput);
            Press(dw, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !d.IsKiWaiting);
            Assert.Equal(3, fake.Calls.Count);
            Assert.Equal(reads + 1, docs.Reads.Count);
            Assert.Equal("Angehalten nach 0 von 3 Dateien – erhaltene Vorschläge bleiben.", d.FetchProgressText);
            Assert.Equal(new[] { "FA Musterstadt - Bescheid - 231013.pdf", "FA Musterstadt - Mahnung - 231102.pdf", "FA Musterstadt - Erinnerung - 231224.pdf" },
                d.NewNames);
            Assert.Empty(rt.Services.Queue!.Jobs);
            w.Close();
        }

        /// <summary>Der Durchgang an der Sendestelle (KiUi): neu gefragt bei erreichtem Limit und bei einem anderen Anbieter; weniger Daten fragen nicht.</summary>
        [AvaloniaFact]
        public void KiRun_AsksAgain_WhenLimitReachedOrProviderChanges()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "a.pdf");
            var platform = new FakePlatform();
            var fake = new FakeKiProvider();
            var (w, rt) = Open(env, platform, a, fake, new FakeDocuments(), consent: false, configure: s => s.MonthlyLimitUsd = 10m);
            var ct = TestContext.Current.CancellationToken;
            const KiData Text = KiData.Content | KiData.Hints | KiData.Names;
            var run = new KiSendRun(4);
            for (int i = 0; i < 5; i++) fake.Reply("{}");

            Task<KiResult?> t = w.Ki.SendAsync(Request(Text), ct, null, run);
            var (_, consent) = WaitForDialog<KiConsentDialog>(w);
            Assert.Contains("4 Dateien", consent.MessageBlock.Text);
            Assert.False(consent.LimitBlock.IsVisible);
            Pump.Until(() => consent.AcceptsInput);
            Click(consent.SendButton);
            Pump.Until(() => t.IsCompleted);
            Assert.NotNull(t.Result);

            // weniger Datenarten: ohne Rückfrage
            t = w.Ki.SendAsync(Request(KiData.Content | KiData.Names), ct, null, run);
            Pump.Until(() => t.IsCompleted);
            Assert.False(AnyDialog(w));
            Assert.Equal(2, fake.Calls.Count);

            // inzwischen ist das Monatslimit erreicht: neu gefragt, mit dem Limit; danach gilt auch das für den Durchgang
            new KiUsageLedger(env.SettingsDir).Add("claude", "claude-opus-5-5", new KiUsage(0, 0, 0), 12.5m);
            t = w.Ki.SendAsync(Request(Text), ct, null, run);
            (_, consent) = WaitForDialog<KiConsentDialog>(w);
            Assert.True(consent.LimitBlock.IsVisible);
            Assert.Equal(2, fake.Calls.Count);
            Pump.Until(() => consent.AcceptsInput);
            Click(consent.SendButton);
            Pump.Until(() => t.IsCompleted);
            t = w.Ki.SendAsync(Request(Text), ct, null, run);
            Pump.Until(() => t.IsCompleted);
            Assert.False(AnyDialog(w));
            Assert.Equal(4, fake.Calls.Count);

            // ein anderer Anbieter: neu gefragt; abgebrochen: nichts gesendet
            var other = rt.Services.Ki!.Settings.Clone();
            other.Providers.Add(new KiProviderConfig { Id = "claude2", Name = "Claude 2", Kind = KiProviderKind.Anthropic });
            other.Routes[KiFeature.NameFromContent] = new KiRoute { ProviderId = "claude2" };
            platform.Memory.Seed(KiService.KeyName("claude2"), Secret);
            rt.Services.Ki!.UpdateSettings(other);
            t = w.Ki.SendAsync(Request(Text), ct, null, run);
            (_, consent) = WaitForDialog<KiConsentDialog>(w);
            Assert.Contains("Claude 2", consent.MessageBlock.Text);
            Pump.Until(() => consent.AcceptsInput);
            Click(consent.CancelButton);
            Pump.Until(() => t.IsCompleted);
            Assert.Null(t.Result);
            Assert.Equal(4, fake.Calls.Count);
            w.Close();
        }

        /// <summary>
        /// Unbrauchbares bei einzelnen Dateien (Review-Schwerpunkt 3): Ablehnung und Antwort ohne Pflichtfelder → Meldung in der Zeile, die
        /// übrigen laufen weiter; ein Vorschlag ganz ohne Werte → Zeile rot; ausgeführt wird nichts.
        /// </summary>
        [AvaloniaFact]
        public void RefusalUnusableEmpty_RowMarked_OthersContinue()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "a.pdf", "b.pdf", "c.pdf", "d.pdf");
            var fake = new FakeKiProvider();
            var (w, rt) = Open(env, new FakePlatform(), a, fake, new FakeDocuments(), naming: Naming("", ("Finanzamt Musterstadt", "FA Musterstadt")));
            Mark(rt, "a.pdf", "b.pdf", "c.pdf", "d.pdf");
            var d = OpenContent(w);
            fake.Refuse("Die KI hat die Anfrage abgelehnt (Kategorie: cyber).");
            fake.Reply("""{"absender":"FA Musterstadt"}""");
            fake.Reply(Answer("", "", "", precision: "unknown"));
            fake.Reply(Answer("FA Musterstadt", "Bescheid", "2023-10-13"));
            Fetch(w, d);

            Assert.Equal(4, fake.Calls.Count);
            Assert.Equal(new[] { "a.pdf", "b.pdf", ".pdf", "FA Musterstadt - Bescheid - 231013.pdf" }, d.NewNames);
            Assert.Equal("Die KI hat die Anfrage abgelehnt (Kategorie: cyber).", d.RowNotes[0]);
            Assert.Equal("In der Antwort der KI fehlt die Angabe „neuerAbsenderLang“.", d.RowNotes[1]);
            Assert.Equal(new[] { RenameState.Unchanged, RenameState.Unchanged, RenameState.Invalid, RenameState.Ok }, d.Rows.Select(r => r.State));
            Assert.Equal("Der Name vor der Endung ist leer", d.Rows[2].Message);
            Assert.Equal("Fertig: 2 Vorschläge, 2 ohne Vorschlag", d.FetchProgressText);
            Assert.False(Ctl<Button>(d, "ExecuteButton").IsEnabled);
            Assert.Equal(new[] { "a.pdf", "b.pdf", "c.pdf", "d.pdf" }, Files(a));
            Assert.Empty(rt.Services.Queue!.Jobs);
            w.Close();
        }

        /// <summary>
        /// Netz- oder Anmeldefehler träfen jede weitere Datei genauso: nach dem ersten hält der Durchgang an – keine weiteren Lese- oder
        /// Sendeversuche, eine Meldung statt einer je Datei, „Angehalten nach 1 von 3: …“. Eine Abweisung nur dieser Anfrage (Status 400) hält
        /// dagegen nicht an: die Zeile bekommt die Meldung, die übrigen laufen weiter.
        /// </summary>
        [AvaloniaFact]
        public void NetworkOrLoginError_HaltsRun_RequestRejection_DoesNot()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "a.pdf", "b.pdf", "c.pdf");
            var fake = new FakeKiProvider();
            var docs = new FakeDocuments();
            var (w, rt) = Open(env, new FakePlatform(), a, fake, docs);
            Mark(rt, "a.pdf", "b.pdf", "c.pdf");
            var d = OpenContent(w);

            const string offline = "Keine Verbindung zu Claude – bitte die Netzverbindung prüfen.";
            fake.Fail(new System.Net.Http.HttpRequestException(System.Net.Http.HttpRequestError.ConnectionError, offline));
            Fetch(w, d);
            Assert.Single(fake.Calls);                                                      // b und c: nicht gesendet …
            Assert.Equal(new[] { "a.pdf" }, docs.Reads);                                    // … und nicht einmal gelesen
            Assert.Equal("Angehalten nach 1 von 3: " + offline, d.FetchProgressText);
            Assert.Equal(new string?[] { offline, null, null }, d.RowNotes);

            // eine Abweisung nur dieser Anfrage: weiter mit den übrigen
            const string rejected = "Claude hat die Anfrage abgewiesen: Bild zu groß";
            fake.Fail(new System.Net.Http.HttpRequestException(System.Net.Http.HttpRequestError.Unknown, rejected, null, System.Net.HttpStatusCode.BadRequest));
            fake.Reply(Answer("FA Musterstadt", "Bescheid", "2023-10-13"));
            fake.Reply(Answer("FA Musterstadt", "Mahnung", "2023-11-02"));
            Fetch(w, d);
            Assert.Equal(4, fake.Calls.Count);
            Assert.Equal("Fertig: 2 Vorschläge, 1 ohne Vorschlag", d.FetchProgressText);
            Assert.Equal(rejected, d.RowNotes[0]);

            // abgelehnter Schlüssel: wieder angehalten
            const string login = "Der Schlüssel für Claude wurde abgelehnt – bitte in den KI-Einstellungen prüfen.";
            fake.Fail(new System.Net.Http.HttpRequestException(System.Net.Http.HttpRequestError.Unknown, login, null, System.Net.HttpStatusCode.Unauthorized));
            Fetch(w, d);
            Assert.Equal(5, fake.Calls.Count);
            Assert.Equal("Angehalten nach 1 von 3: " + login, d.FetchProgressText);
            Assert.Equal(new[] { "a.pdf", "a.pdf", "b.pdf", "c.pdf", "a.pdf" }, docs.Reads);
            Assert.Equal(new[] { "a.pdf", "b.pdf", "c.pdf" }, Files(a));
            w.Close();
        }

        /// <summary>
        /// Schnell wieder geöffnet, während das Speichern des vorigen Dialogs noch aussteht: gelesen wird erst danach – der eben übernommene
        /// Absender geht nicht verloren.
        /// </summary>
        [AvaloniaFact]
        public void QuickReopen_WaitsForPendingSave_KeepsNewSender()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "a.pdf", "b.pdf");
            var fake = new FakeKiProvider();
            var (w, rt) = Open(env, new FakePlatform(), a, fake, new FakeDocuments(), naming: Naming("", ("Finanzamt Musterstadt", "FA Musterstadt")));
            Mark(rt, "a.pdf");
            var d = OpenContent(w);
            fake.Reply(Answer("Neue Versicherung", "Versicherungsschein", "2024-05-02", newLong: "Neue Versicherung AG"));
            Fetch(w, d);

            // ein anderes Speichern hält die Reihe auf: das Speichern von naming.json beim Ausführen wartet dahinter
            using var blocker = new ManualResetEventSlim();
            _ = rt.Saver.SaveAsync("aufhalter.json", () => blocker.Wait(TimeSpan.FromSeconds(10)));
            Ctl<TextBox>(d, "ContentTemplateInput").Focus(NavigationMethod.Tab);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);

            // sofort wieder öffnen: die Benennung wird noch nicht gelesen
            Mark(rt, "b.pdf");
            Press(w, Key.M, PhysicalKey.M, RawInputModifiers.Control);
            MultiRenameDialog? d2 = null;
            Pump.Until(() => (d2 = Overlays(w).Current as MultiRenameDialog) != null && d2.PreviewCurrent);
            Press(w, Key.K, PhysicalKey.K, RawInputModifiers.Alt, "k");
            Pump.Until(() => Ctl<Control>(d2!, "ContentFields").IsVisible);
            for (int i = 0; i < 20; i++) Pump.Until(() => true);
            Assert.False(d2!.NamingLoaded);
            Assert.False(Ctl<Button>(d2, "FetchButton").IsEnabled);

            // erst nach dem Speichern: der neue Absender ist in der Liste – und bleibt es, wenn dieser Dialog speichert
            blocker.Set();
            Pump.Until(() => d2.NamingLoaded);
            Assert.Contains(("Neue Versicherung AG", "Neue Versicherung"), d2.SenderEntries);
            Ctl<TextBox>(d2, "HintsInput").Text = "Neu";
            fake.Reply(Answer("FA Musterstadt", "Bescheid", "2023-10-13"));
            Fetch(w, d2);                                                                              // speichert die geänderten Hinweise
            Pump.Until(() => env.Peek<NamingFile>(NamingStore.FileName).Profile.Hints == "Neu");
            Assert.Contains(env.Peek<NamingFile>(NamingStore.FileName).Senders, s => s.Long == "Neue Versicherung AG");
            w.Close();
        }

        // ---- Absenderliste ----

        [AvaloniaFact]
        public void SenderList_Keyboard_AddChangeDeleteImportExport()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "a.pdf");
            var fake = new FakeKiProvider();
            var (w, rt) = Open(env, new FakePlatform(), a, fake, new FakeDocuments(), naming: Naming("", ("Finanzamt Musterstadt", "FA Musterstadt")));
            Mark(rt, "a.pdf");
            var d = OpenContent(w);

            Press(w, Key.S, PhysicalKey.S, RawInputModifiers.Alt, "s");                                   // Absenderliste …
            var (dw, list) = WaitForDialog<SenderListDialog>(w);
            Assert.Equal(new[] { "Finanzamt Musterstadt → FA Musterstadt" }, list.Lines);
            var longInput = Ctl<TextBox>(list, "LongInput");
            var shortInput = Ctl<TextBox>(list, "ShortInput");
            Pump.Until(() => longInput.IsFocused);

            // hinzufügen: Eingabe im Feld der Kurzform
            longInput.Text = "Musterbank AG";
            shortInput.Text = "Musterbank";
            shortInput.Focus(NavigationMethod.Tab);
            Press(dw, Key.Enter, PhysicalKey.Enter);
            Assert.Equal(new[] { "Finanzamt Musterstadt → FA Musterstadt", "Musterbank AG → Musterbank" }, list.Lines);
            Assert.Equal("", longInput.Text);
            Assert.True(longInput.IsFocused);

            // ungültig: Meldung, nichts geändert
            longInput.Text = "Ohne Kurzform";
            Press(dw, Key.H, PhysicalKey.H, RawInputModifiers.Alt, "h");
            Assert.Equal("Die Kurzform fehlt.", list.HintText);
            Assert.Equal(2, list.Lines.Length);

            // ändern: Zeile wählen (füllt die Felder), Kurzform ändern, Alt+N
            var entries = Ctl<ListBox>(list, "EntryList");
            entries.SelectedIndex = 1;
            Pump.Until(() => longInput.Text == "Musterbank AG" && shortInput.Text == "Musterbank");
            shortInput.Text = "MB";
            Press(dw, Key.N, PhysicalKey.N, RawInputModifiers.Alt, "n");
            Assert.Equal(new[] { "Finanzamt Musterstadt → FA Musterstadt", "Musterbank AG → MB" }, list.Lines);

            // löschen: Entf in der Liste
            entries.SelectedIndex = 0;
            entries.ContainerFromIndex(0)!.Focus(NavigationMethod.Tab);
            Pump.Until(() => entries.IsKeyboardFocusWithin);
            Press(dw, Key.Delete, PhysicalKey.Delete);
            Assert.Equal(new[] { "Musterbank AG → MB" }, list.Lines);

            // importieren (Alt+I): Einträge kommen dazu, Probleme stehen da
            string import = Path.Combine(env.Root, "absender.txt");
            File.WriteAllText(import, "# Liste\nStadtwerke Musterstadt=SW Musterstadt\nkaputt\n");
            list.PickFile = _ => Task.FromResult<string?>(import);
            Press(dw, Key.I, PhysicalKey.I, RawInputModifiers.Alt, "i");
            Pump.Until(() => list.Lines.Length == 2);
            Assert.Equal(new[] { "Musterbank AG → MB", "Stadtwerke Musterstadt → SW Musterstadt" }, list.Lines);
            Assert.Equal("1 Einträge übernommen, 1 Zeilen übergangen:\nZeile 3: kein „=“ – erwartet wird „Langform=Kurzform“.", list.HintText);

            // exportieren (Alt+E)
            string export = Path.Combine(env.Root, "export.txt");
            list.PickFile = save => Task.FromResult<string?>(save ? export : null);
            Press(dw, Key.E, PhysicalKey.E, RawInputModifiers.Alt, "e");
            Pump.Until(() => File.Exists(export));
            Pump.Until(() => list.HintText?.StartsWith("Absenderliste gespeichert", StringComparison.Ordinal) == true);
            Assert.Equal(new[] { "Musterbank AG=MB", "Stadtwerke Musterstadt=SW Musterstadt" },
                File.ReadAllLines(export).Where(l => l.Length > 0));

            // OK (Eingabe außerhalb der Felder): übernommen und gespeichert; die nächste Anfrage schickt die neue Liste
            entries.ContainerFromIndex(0)!.Focus(NavigationMethod.Tab);
            Press(dw, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => !dw.IsVisible);
            Pump.Until(() => env.Peek<NamingFile>(NamingStore.FileName).Senders.Count == 2);
            Assert.Equal(new[] { ("Musterbank AG", "MB"), ("Stadtwerke Musterstadt", "SW Musterstadt") },
                env.Peek<NamingFile>(NamingStore.FileName).Senders.Select(s => (s.Long, s.Short)));
            Assert.Same(d, Overlays(w).Current);
            Pump.Until(() => Ctl<Button>(d, "SenderListButton").IsFocused);                              // der Fokus ist zurück im Dialog
            fake.Reply(Answer("MB", "Kontoauszug", "2024-01-31"));
            Fetch(w, d);
            Assert.True(d.IsKeyboardFocusWithin);                                                        // gesperrte Knöpfe verlieren den Fokus nicht
            string sent = Sent(fake.Calls[^1].Request);
            Assert.Contains("""{"long":"Stadtwerke Musterstadt","short":"SW Musterstadt"}""", sent);
            Assert.DoesNotContain("Finanzamt Musterstadt", sent);
            Assert.Equal("MB - Kontoauszug - 240131.pdf", d.NewNames[0]);

            // Abbrechen ändert nichts
            Press(w, Key.S, PhysicalKey.S, RawInputModifiers.Alt, "s");
            (dw, list) = WaitForDialog<SenderListDialog>(w);
            Ctl<TextBox>(list, "LongInput").Text = "Weg AG";
            Ctl<TextBox>(list, "ShortInput").Text = "Weg";
            Press(dw, Key.H, PhysicalKey.H, RawInputModifiers.Alt, "h");
            Press(dw, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !dw.IsVisible);
            Pump.Until(() => rt.Saver.Pending == 0);
            Assert.Equal(2, env.Peek<NamingFile>(NamingStore.FileName).Senders.Count);

            // eine fehlerhafte Vorlage wird mit der Liste nicht gespeichert (die gespeicherte bleibt), eine Meldung sagt es
            string savedTemplate = env.Peek<NamingFile>(NamingStore.FileName).Profile.Template;
            Ctl<TextBox>(d, "ContentTemplateInput").Text = "{Firma} - {Betreff}";
            Click(Ctl<Button>(d, "SenderListButton"));
            (dw, list) = WaitForDialog<SenderListDialog>(w);
            Ctl<TextBox>(list, "LongInput").Text = "Neu AG";
            Ctl<TextBox>(list, "ShortInput").Text = "Neu";
            Press(dw, Key.H, PhysicalKey.H, RawInputModifiers.Alt, "h");
            Click(Ctl<Button>(list, "OkButton"));
            Pump.Until(() => !dw.IsVisible);
            Pump.Until(() => env.Peek<NamingFile>(NamingStore.FileName).Senders.Count == 3);
            Assert.Equal(savedTemplate, env.Peek<NamingFile>(NamingStore.FileName).Profile.Template);
            Assert.Equal("Absenderliste gespeichert – die Vorlage der Benennung nicht, sie ist fehlerhaft: Unbekannter Baustein: {Firma}", d.ContentNoteText);
            w.Close();
        }

        [Fact]
        public void AccessKeys_Unique_InBothLanguages()
        {
            string[] rename =
            {
                "_Name [N]", "_Teilname [N1-3]", "_Endung [E]", "_Zähler [C]", "_Datum [D]", "Ze_it [T]", "Regulärer _Ausdruck", "_Groß/Klein beachten",
                "_Beschreiben (KI)", "_Regel ableiten (KI)", "_Vorlage", "Aus dem Inhalt (_KI)", "Ab_senderliste …", "Vorschläge _holen",
            };
            string[] senders = { "_Hinzufügen", "Ä_ndern", "_Löschen", "_Importieren …", "_Exportieren …" };
            foreach (string lang in new[] { "de", "en" })
            {
                L.Init(lang);
                foreach (string[] dialog in new[] { rename, senders })
                {
                    var keys = dialog.Select(L.T).Select(t => char.ToUpperInvariant(t[t.IndexOf('_') + 1])).ToList();
                    Assert.Equal(keys.Count, keys.Distinct().Count());
                }
            }
        }
    }
}
