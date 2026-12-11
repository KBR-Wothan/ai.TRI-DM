using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Aitri.Testing;
using Aitri.Views;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Befehlspalette in Alltagssprache durch das echte Hauptfenster: KI-Zeile nur mit eingerichteter KI, Anfrage im Hintergrund mit
    /// Wartehinweis, Vorschau vor dem Ausführen, Rückfrage vor Befehlen, die Dateien ändern, Meldung bei Ablehnung oder unbrauchbarer Antwort,
    /// Kriterienfilter im Panel (Statuszeile, Esc, Ordnerwechsel). Ersatz-Anbieter (nie ein Netzaufruf), Schlüssel nur im Speicher.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public sealed class PaletteKiTests : IDisposable
    {
        const string Secret = "sk-ant-test-0123456789";

        public void Dispose() => L.Init(L.Detect());

        // ---- Hilfen ----

        /// <summary>
        /// Startet mit <paramref name="folder"/> auf beiden Seiten; mit <paramref name="ki"/> ist die Palette auf den Anbieter „Claude“ geleitet
        /// (Schlüssel im Speicher), mit <paramref name="consent"/> ist ihr Senden schon erlaubt (keine Rückfrage).
        /// </summary>
        static (MainWindow, AppRuntime) Open(TestEnv env, FakePlatform platform, string folder, FakeKiProvider? fake, bool ki = true, bool consent = true)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            if (ki)
            {
                var s = new KiSettings();
                s.Providers.Add(new KiProviderConfig { Id = "claude", Name = "Claude", Kind = KiProviderKind.Anthropic });
                s.Routes[KiFeature.Palette] = new KiRoute { ProviderId = "claude" };
                env.Store.Save(KiSettings.FileName, s);
                platform.Memory.Seed(KiService.KeyName("claude"), Secret);
            }
            env.Session(folder, folder);
            var rt = env.Start(platform, null, (_, _) => fake ?? throw new InvalidOperationException("in diesem Test wird nichts gesendet"));
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            Pump.Until(() => w.Ki.AvailabilityKnown);
            if (ki && consent)
                rt.Services.Ki!.Gate.Confirm(new KiConsent(KiFeature.Palette, "claude", KiData.Sentence, DateTime.UtcNow, null));
            return (w, rt);
        }

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
        {
            w.KeyPress(key, mods, physical, null);
            if (w.IsVisible) w.KeyRelease(key, mods, physical, null);
            Pump.Until(() => true);
        }

        static void Click(Button b)
        {
            b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => true);
        }

        static OverlayHost Overlays(Window w) => w.FindControl<OverlayHost>("Overlays")!;

        static T WaitForOverlay<T>(Window w) where T : Overlay
        {
            T? o = null;
            Pump.Until(() => (o = Overlays(w).Current as T) != null);
            return o!;
        }

        static void WaitClosed(Window w) => Pump.Until(() => Overlays(w).Current == null);

        static CommandPalette OpenPalette(Window w, string text)
        {
            Press(w, Key.P, PhysicalKey.P, RawInputModifiers.Control);
            var palette = WaitForOverlay<CommandPalette>(w);
            Pump.Until(() => palette.QueryBox.IsFocused);
            if (text.Length > 0) w.KeyTextInput(text);
            Pump.Until(() => palette.QueryBox.Text == text);
            return palette;
        }

        /// <summary>Palette öffnen, Satz tippen, Enter auf der KI-Zeile; wartet auf die Vorschau.</summary>
        static CommandPalette AskKi(Window w, string text)
        {
            var palette = OpenPalette(w, text);
            Pump.Until(() => palette.KiRowText != null);
            Pump.Until(() => palette.SelectedIndex == palette.Items.Count);   // keine Treffer: die KI-Zeile ist gewählt
            Press(w, Key.Enter, PhysicalKey.Enter);
            return palette;
        }

        static (OverlayWindow Window, T Dialog) WaitForDialog<T>(Window owner) where T : Overlay
        {
            OverlayWindow? d = null;
            Pump.Until(() => (d = owner.OwnedWindows.OfType<OverlayWindow>().FirstOrDefault(x => x.IsVisible && x.Overlay is T)) != null);
            return (d!, (T)d!.Overlay);
        }

        static ConfirmDialog WaitForConfirm(Window owner)
        {
            ConfirmDialog? d = null;
            Pump.Until(() => (d = owner.OwnedWindows.OfType<ConfirmDialog>().FirstOrDefault(x => x.IsVisible)) != null);
            return d!;
        }

        static bool AnyDialog(Window owner) => owner.OwnedWindows.Any(x => x.IsVisible);

        static string MessageOf(Window w) => w.FindControl<TextBlock>("MessageText")!.Text ?? "";

        static bool MessageIsError(Window w) => w.FindControl<TextBlock>("MessageText")!.Classes.Contains("error");

        /// <summary>Die Filterzeile des linken Panels als ein Text „Filter · x von y sichtbar“ (null ohne Filter); sie zeigt beide Teile getrennt.</summary>
        sealed class FilterLineText(FilePanel panel)
        {
            public string? Text => panel.FindControl<TextBlock>("FilterLabel")!.Text is { } f ? f + " · " + panel.FindControl<TextBlock>("FilterCount")!.Text : null;
        }

        static FilterLineText FilterTextOf(Window w) => new(w.FindControl<FilePanel>("LeftPanel")!);

        static string[] Names(DirectoryView v) => v.Visible.Select(i => i.Entry.Name).ToArray();

        static string Day(DateTime d) => d.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture);

        static string Crit(string ext = "null", string min = "null", string from = "null", string folders = "null")
            => $$"""{"extensions":{{ext}},"minBytes":{{min}},"maxBytes":null,"modifiedFrom":{{from}},"modifiedTo":null,"nameContains":null,"foldersOnly":{{folders}}}""";

        static string Act(string type, string criteria = "null", string sortKey = "null", string commandId = "null")
            => $$"""{"type":"{{type}}","criteria":{{criteria}},"sortKey":{{sortKey}},"descending":null,"commandId":{{commandId}}}""";

        static string Plan(params string[] actions) => $$"""{"summary":"Plan der KI","actions":[{{string.Join(",", actions)}}]}""";

        // ---- KI-Zeile ----

        [AvaloniaFact]
        public void Palette_KiRow_OnlyWhenAvailable()
        {
            // ohne eingerichtete KI: nie eine KI-Zeile, auch nicht mit „?“
            using (var env = new TestEnv())
            {
                string a = env.Folder("a", "eins.txt");
                var (w, _) = Open(env, new FakePlatform(), a, null, ki: false);
                Assert.False(w.Ki.IsAvailable(KiFeature.Palette));
                var palette = OpenPalette(w, "alle pdfs größer 5 mb");
                Pump.Until(() => palette.Items.Count == 0);
                Assert.Null(palette.KiRowText);
                Assert.Equal(0, palette.RowCount);
                Assert.True(palette.FindControl<TextBlock>("NoMatch")!.IsVisible);
                palette.QueryBox.Text = "?kop";
                Pump.Until(() => true);
                Assert.Null(palette.KiRowText);
                Press(w, Key.Escape, PhysicalKey.Escape);
                WaitClosed(w);
                w.Close();
            }

            using (var env = new TestEnv())
            {
                string a = env.Folder("a", "eins.txt");
                var fake = new FakeKiProvider();
                var (w, _) = Open(env, new FakePlatform(), a, fake);
                Assert.True(w.Ki.IsAvailable(KiFeature.Palette));

                // guter Treffer (Präfix): keine KI-Zeile
                var palette = OpenPalette(w, "neuer tab");
                Pump.Until(() => palette.Items.Count > 0 && palette.Items[0].Id == "tab.new");
                Assert.Null(palette.KiRowText);
                Assert.Equal(palette.Items.Count, palette.RowCount);

                // kein Treffer: die KI-Zeile als einzige (und gewählte) Zeile
                palette.QueryBox.Text = "alle pdfs größer 5 mb";
                Pump.Until(() => palette.KiRowText != null);
                Assert.Equal("Mit KI: „alle pdfs größer 5 mb“", palette.KiRowText);
                Assert.Empty(palette.Items);
                Assert.Equal(1, palette.RowCount);
                Assert.Equal(0, palette.SelectedIndex);

                // nur schwache Treffer (Teilstück): Treffer bleiben, die KI-Zeile kommt als letzte dazu; gewählt bleibt der beste Treffer
                palette.QueryBox.Text = "anel";   // „Panel wechseln“ als Teilstück
                Pump.Until(() => palette.Items.Count > 0 && palette.KiRowText != null);
                Assert.Equal(palette.Items.Count + 1, palette.RowCount);
                Assert.Equal(0, palette.SelectedIndex);

                // „?“ am Anfang: nur die KI-Zeile, ohne das „?“
                palette.QueryBox.Text = "?kop";
                Pump.Until(() => palette.KiRowText == "Mit KI: „kop“");
                Assert.Empty(palette.Items);
                Assert.Equal(1, palette.RowCount);
                palette.QueryBox.Text = "? ";
                Pump.Until(() => palette.KiRowText == null);

                // nichts gesendet ohne Enter auf der KI-Zeile
                Press(w, Key.Escape, PhysicalKey.Escape);
                WaitClosed(w);
                Assert.Empty(fake.Calls);
                w.Close();
            }
        }

        // ---- Vorschau, dann ausführen ----

        [AvaloniaFact]
        public void Palette_Ki_PreviewThenEnterFilters()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            DateTime today = DateTime.Today;
            void Make(string name, int bytes, DateTime local)
            {
                string p = Path.Combine(a, name);
                File.WriteAllBytes(p, new byte[bytes]);
                File.SetLastWriteTime(p, local);
            }
            Make("gross.pdf", 2048, today.AddHours(1));
            Make("klein.pdf", 10, today.AddHours(1));
            Make("alt.pdf", 2048, today.AddDays(-30));
            Make("gross.txt", 2048, today.AddHours(1));
            Directory.CreateDirectory(Path.Combine(a, "belegablage"));
            var platform = new FakePlatform();
            var fake = new FakeKiProvider();
            var gate = new TaskCompletionSource();
            fake.WaitBefore = gate.Task;                                       // die Anfrage wartet, bis der Test sie antworten lässt
            var (w, rt) = Open(env, platform, a, fake, consent: false);
            var view = rt.Ws.Left.Active.View;
            Assert.Equal(6, view.Visible.Count);

            // erstes Senden: erst die Rückfrage (die Palette bleibt dahinter offen), „nicht mehr fragen“ und Senden
            const string sentence = "alle PDFs größer 1 KB von letzter Woche";
            var palette = AskKi(w, sentence);
            var (_, consent) = WaitForDialog<KiConsentDialog>(w);
            Assert.Same(palette, Overlays(w).Current);
            Assert.Empty(fake.Calls);
            Pump.Until(() => consent.AcceptsInput);
            consent.DontAskBox.IsChecked = true;
            Click(consent.SendButton);
            Pump.Until(() => fake.Calls.Count == 1);
            Pump.Until(() => palette.IsWaiting);
            Pump.Until(() => MessageOf(w) == "Warte auf die KI …");
            Assert.Equal(0, palette.RowCount);
            Assert.Contains("Warte auf die KI", palette.NoteText);

            // gesendet wurde nur der Satz (mit Spalten, Befehlen, Datum) – kein Pfad, kein Datei- oder Ordnername
            KiRequest req = fake.Calls[0].Request;
            Assert.Equal((KiFeature.Palette, KiData.Sentence), (req.Feature, req.Sends));
            string sent = req.System + "\n" + string.Join("\n", req.Parts.OfType<KiText>().Select(t => t.Text));
            Assert.Contains(sentence, sent);
            Assert.Contains(today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), sent);
            foreach (string s in new[] { a, env.Data, env.Root, "gross", "klein", "alt.pdf", "belegablage" })
                Assert.DoesNotContain(s, sent, StringComparison.OrdinalIgnoreCase);

            // Tippen während des Wartens wird nicht verschluckt: es bricht die Anfrage ab, die Palette zeigt wieder die Liste
            w.KeyTextInput("!");
            Pump.Until(() => !palette.IsWaiting);
            Pump.Until(() => fake.Calls[0].Token.IsCancellationRequested);                // die erste Anfrage ist wirklich abgebrochen
            Assert.Equal(sentence + "!", palette.QueryBox.Text);
            Pump.Until(() => palette.KiRowText == "Mit KI: „" + sentence + "!“");
            Pump.Until(() => MessageOf(w) != "Warte auf die KI …" || !w.FindControl<Border>("MessageBar")!.IsVisible);
            Press(w, Key.Back, PhysicalKey.Backspace);
            Pump.Until(() => palette.QueryBox.Text == sentence);

            // zweites Senden ohne Rückfrage; die Antwort kommt als Vorschau – ausgeführt ist noch nichts
            string from = today.AddDays(-7).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            fake.Reply(Plan(Act("filter", Crit(ext: """["pdf"]""", min: "1024", from: "\"" + from + "\""))));
            Pump.Until(() => palette.SelectedIndex == 0);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => fake.Calls.Count == 2);
            Assert.False(AnyDialog(w));
            Pump.Until(() => palette.IsWaiting);
            gate.SetResult();
            Pump.Until(() => palette.Preview != null);
            string summary = "Filter: *.pdf, ≥ 1 KB, ab " + Day(today.AddDays(-7));
            Assert.Equal(summary, palette.Preview!.Summary);
            Assert.Equal("Vorschau: " + summary, palette.PreviewText);
            Assert.False(palette.Preview.ModifiesFiles);
            Assert.False(palette.Preview.NeedsConfirm);
            Assert.Equal(1, palette.RowCount);
            Assert.Null(view.Criteria);
            Assert.Equal(6, view.Visible.Count);
            Assert.Same(palette, Overlays(w).Current);

            // Enter führt aus: nur noch passende Dateien, Ordner bleiben sichtbar; die Statuszeile zeigt den Filter
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => view.Criteria != null);
            Assert.Equal(new[] { "..", "belegablage", "gross.pdf" }, Names(view));
            var filter = FilterTextOf(w);
            Pump.Until(() => filter.Text != null);
            Assert.Equal(summary.Substring("Filter: ".Length) + " · 2 von 5 sichtbar", filter.Text);
            Assert.Equal(2, fake.Calls.Count);
            Assert.False(platform.Memory.UsedOnUiThread);
            Assert.Empty(platform.FsUiThreadCalls);
            w.Close();
        }

        [AvaloniaFact]
        public void Palette_Ki_ModifyingCommand_NeedsConfirm()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt", "bild.jpg");
            var fake = new FakeKiProvider();
            var (w, rt) = Open(env, new FakePlatform(), a, fake);
            var view = rt.Ws.Left.Active.View;
            string plan = Plan(Act("mark", Crit(ext: """["txt"]""")), Act("command", commandId: "\"file.copy\""));
            fake.Reply(plan).Reply(plan);

            // Vorschau nennt beides; Enter markiert sofort, fragt aber vor dem Kopieren nach – Nein: nichts kopiert
            var palette = AskKi(w, "alle Textdateien markieren und kopieren");
            Pump.Until(() => palette.Preview != null);
            Assert.True(palette.Preview!.ModifiesFiles);
            Assert.True(palette.Preview.NeedsConfirm);
            Assert.Equal("Markieren: *.txt · Befehl: Kopieren", palette.Preview.Summary);
            Press(w, Key.Enter, PhysicalKey.Enter);
            var confirm = WaitForConfirm(w);
            Assert.Equal("Die KI schlägt „Kopieren“ für 2 Einträge vor – das ändert Dateien. Jetzt ausführen?", confirm.Message);
            Assert.True(confirm.FindControl<Button>("NoButton")!.IsDefault);
            Assert.Equal(new[] { "eins.txt", "zwei.txt" }, view.Visible.Where(i => i.Marked).Select(i => i.Entry.Name));
            Click(confirm.FindControl<Button>("NoButton")!);
            Pump.Until(() => !AnyDialog(w));
            Pump.Until(() => true);
            Assert.Null(Overlays(w).Current);
            Assert.Empty(rt.Services.Queue!.Jobs);
            Assert.DoesNotContain("file.copy", rt.Commands.Recent);

            // Ja: der Befehl läuft über die Registry – der Kopierdialog erscheint
            palette = AskKi(w, "alle Textdateien markieren und kopieren");
            Pump.Until(() => palette.Preview != null);
            Press(w, Key.Enter, PhysicalKey.Enter);
            confirm = WaitForConfirm(w);
            Click(confirm.FindControl<Button>("YesButton")!);
            WaitForOverlay<CopyDialog>(w);
            Assert.Equal("file.copy", rt.Commands.Recent.FirstOrDefault());
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Assert.Empty(rt.Services.Queue!.Jobs);

            // ein Lese-/Auswahlbefehl (Sortieren): ohne Rückfrage
            fake.Reply(Plan(Act("command", commandId: "\"view.sortDate\"")));
            palette = AskKi(w, "neueste zuerst");
            Pump.Until(() => palette.Preview != null);
            Assert.False(palette.Preview!.ModifiesFiles);
            Assert.False(palette.Preview.NeedsConfirm);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => view.Sort == SortKey.Modified);
            Assert.False(AnyDialog(w));
            w.Close();
        }

        /// <summary>
        /// Fail-closed: nicht nur Befehle, die Dateien ändern, sondern alles außer reinen Lese- und Auswahlbefehlen fragt vorher – „Öffnen“
        /// (startet bei einer Datei ein Programm) mit dem Dateinamen, „Beenden“; „Alles markieren“ läuft direkt.
        /// </summary>
        [AvaloniaFact]
        public void Palette_Ki_CommandsOtherThanReading_NeedConfirm()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            var fake = new FakeKiProvider();
            var (w, rt) = Open(env, new FakePlatform(), a, fake);
            var view = rt.Ws.Left.Active.View;
            Assert.True(view.TrySelect("eins.txt"));

            // Öffnen auf einer Datei: Rückfrage mit dem Ziel, „mit Rückfrage“ schon in der Vorschau; Nein: nichts geöffnet
            fake.Reply(Plan(Act("command", commandId: "\"nav.open\"")));
            var palette = AskKi(w, "mach die Datei auf");
            Pump.Until(() => palette.Preview != null);
            Assert.False(palette.Preview!.ModifiesFiles);
            Assert.True(palette.Preview.NeedsConfirm);
            Press(w, Key.Enter, PhysicalKey.Enter);
            var confirm = WaitForConfirm(w);
            Assert.Equal("Die KI schlägt „Öffnen“ für „eins.txt“ vor. Jetzt ausführen?", confirm.Message);
            Assert.True(confirm.FindControl<Button>("NoButton")!.IsDefault);
            Click(confirm.FindControl<Button>("NoButton")!);
            Pump.Until(() => !AnyDialog(w));
            Pump.Until(() => true);
            Assert.DoesNotContain("nav.open", rt.Commands.Recent);
            Assert.False(MessageIsError(w) && w.FindControl<Border>("MessageBar")!.IsVisible);   // nichts gestartet, also auch kein Fehler

            // Beenden: Rückfrage ohne Ziel; Nein: das Fenster bleibt
            fake.Reply(Plan(Act("command", commandId: "\"app.quit\"")));
            palette = AskKi(w, "programm zumachen");
            Pump.Until(() => palette.Preview != null);
            Assert.True(palette.Preview!.NeedsConfirm);
            Press(w, Key.Enter, PhysicalKey.Enter);
            confirm = WaitForConfirm(w);
            Assert.Equal("Die KI schlägt „Beenden“ vor. Jetzt ausführen?", confirm.Message);
            Click(confirm.FindControl<Button>("NoButton")!);
            Pump.Until(() => !AnyDialog(w));
            Assert.True(w.IsVisible);
            Assert.DoesNotContain("app.quit", rt.Commands.Recent);

            // Auswahlbefehl: direkt
            fake.Reply(Plan(Act("command", commandId: "\"sel.all\"")));
            palette = AskKi(w, "alles auswählen bitte");
            Pump.Until(() => palette.Preview != null);
            Assert.False(palette.Preview!.NeedsConfirm);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => view.Visible.Count(i => i.Marked) == 2);
            Assert.False(AnyDialog(w));
            w.Close();
        }

        /// <summary>Erst prüfen, dann fragen: ein Befehl, der gerade nicht ausführbar ist, meldet das – ohne Rückfrage, nichts ausgeführt.</summary>
        [AvaloniaFact]
        public void Palette_Ki_CommandNotExecutable_ShowsMessage()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var fake = new FakeKiProvider();
            var (w, rt) = Open(env, new FakePlatform(), a, fake);
            var view = rt.Ws.Left.Active.View;
            Assert.True(view.Current!.IsParent);                                           // Cursor auf ".."

            // direkt erlaubter Befehl ohne Verlauf
            fake.Reply(Plan(Act("command", commandId: "\"nav.back\"")));
            var palette = AskKi(w, "geh dahin zurück wo ich war");
            Pump.Until(() => palette.Preview != null);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => MessageOf(w) == "„Zurück“ ist gerade nicht ausführbar.");
            Assert.True(MessageIsError(w));
            Assert.False(AnyDialog(w));

            // Befehl mit Rückfrage, aber keine Datei unter dem Cursor: Meldung statt Rückfrage
            fake.Reply(Plan(Act("command", commandId: "\"file.openDefault\"")));
            palette = AskKi(w, "mit dem standardprogramm aufmachen");
            Pump.Until(() => palette.Preview != null);
            Assert.True(palette.Preview!.NeedsConfirm);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => MessageOf(w) == "„Mit Standardprogramm öffnen“ ist gerade nicht ausführbar.");
            Pump.Until(() => true);
            Assert.False(AnyDialog(w));

            // auch bei einem Befehl, der Dateien ändert: nie erst bestätigen lassen und dann „nicht ausführbar“ melden
            fake.Reply(Plan(Act("command", commandId: "\"file.rename\"")));
            palette = AskKi(w, "gib dem einen anderen namen");
            Pump.Until(() => palette.Preview != null);
            Assert.True(palette.Preview!.ModifiesFiles);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => MessageOf(w) == "„Umbenennen“ ist gerade nicht ausführbar." || AnyDialog(w));
            Assert.False(AnyDialog(w));
            Assert.Empty(rt.Commands.Recent);
            w.Close();
        }

        /// <summary>Esc während des Wartens: Palette zu, die Anfrage abgebrochen; danach erscheint weder Vorschau noch Meldung, nichts läuft.</summary>
        [AvaloniaFact]
        public void Palette_Ki_EscWhileWaiting_CancelsRequest()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.pdf", "zwei.txt");
            var fake = new FakeKiProvider();
            var gate = new TaskCompletionSource();
            fake.WaitBefore = gate.Task;
            var (w, rt) = Open(env, new FakePlatform(), a, fake);
            var view = rt.Ws.Left.Active.View;
            string plan = Plan(Act("filter", Crit(ext: """["pdf"]""")), Act("command", commandId: "\"sel.all\""));
            fake.Reply(plan);

            var palette = AskKi(w, "nur PDFs und alle markieren");
            Pump.Until(() => palette.IsWaiting && fake.Calls.Count == 1);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Pump.Until(() => fake.Calls[0].Token.IsCancellationRequested);
            Pump.Until(() => !w.FindControl<Border>("MessageBar")!.IsVisible || MessageOf(w) != "Warte auf die KI …");

            // die Anbieter-Seite wird jetzt frei: es kommt nichts mehr an
            gate.SetResult();
            for (int i = 0; i < 20; i++) Pump.Until(() => true);
            Assert.Null(Overlays(w).Current);
            Assert.False(palette.IsWaiting);
            Assert.Null(palette.Preview);
            Assert.Null(view.Criteria);
            Assert.DoesNotContain(view.Visible, i => i.Marked);
            Assert.False(w.FindControl<Border>("MessageBar")!.IsVisible && MessageIsError(w));
            Assert.False(AnyDialog(w));
            Assert.Empty(rt.Commands.Recent);

            // die vorgegebene Antwort wurde nicht verbraucht: die nächste Anfrage bekommt sie als Vorschau
            palette = AskKi(w, "nur PDFs und alle markieren");
            Pump.Until(() => palette.Preview != null);
            Assert.Equal(2, fake.Calls.Count);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Assert.Null(view.Criteria);
            w.Close();
        }

        [AvaloniaFact]
        public void Palette_Ki_Refusal_ShowsMessage()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            var fake = new FakeKiProvider();
            var (w, rt) = Open(env, new FakePlatform(), a, fake);
            var view = rt.Ws.Left.Active.View;
            const string sentence = "lösche alles auf der Platte";

            void ExpectProblem(CommandPalette palette, string message)
            {
                Pump.Until(() => palette.NoteText == message);
                Assert.True(palette.NoteIsError);
                Pump.Until(() => MessageOf(w) == message);
                Assert.True(MessageIsError(w));
                // nichts ausgeführt, die Palette bleibt mit dem Satz offen (zum Ändern oder erneut Fragen)
                Assert.Same(palette, Overlays(w).Current);
                Assert.Null(palette.Preview);
                Assert.Equal(sentence, palette.QueryBox.Text);
                Assert.NotNull(palette.KiRowText);
                Assert.Null(view.Criteria);
                Assert.DoesNotContain(view.Visible, i => i.Marked);
                Assert.False(AnyDialog(w));
            }

            // Ablehnung
            fake.Refuse("Die KI hat die Anfrage abgelehnt (Kategorie: cyber).");
            var palette = AskKi(w, sentence);
            ExpectProblem(palette, "Die KI hat die Anfrage abgelehnt (Kategorie: cyber).");

            // unbrauchbare Antwort: unbekannter Befehl
            fake.Reply(Plan(Act("mark", Crit(ext: """["txt"]""")), Act("command", commandId: "\"file.shred\"")));
            Press(w, Key.Enter, PhysicalKey.Enter);
            ExpectProblem(palette, "Die KI schlägt einen unbekannten Befehl vor: file.shred");

            // keine Aktion: die Erklärung der KI
            fake.Reply("""{"summary":"Dafür gibt es keinen Befehl.","actions":[]}""");
            Press(w, Key.Enter, PhysicalKey.Enter);
            ExpectProblem(palette, "Die KI hat keine passende Aktion gefunden: Dafür gibt es keinen Befehl.");

            // geändert: der Hinweis verschwindet
            w.KeyTextInput("n");
            Pump.Until(() => palette.NoteText == null);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Assert.Equal(3, fake.Calls.Count);
            Assert.Empty(rt.Commands.Recent);
            Assert.Empty(rt.Services.Queue!.Jobs);
            w.Close();
        }

        // ---- Kriterienfilter im Panel ----

        [AvaloniaFact]
        public void Esc_ClearsCriteria()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.pdf", "zwei.txt");
            env.Folder(Path.Combine("a", "sub"), "drin.pdf");
            var fake = new FakeKiProvider();
            var (w, rt) = Open(env, new FakePlatform(), a, fake);
            var tab = rt.Ws.Left.Active;
            var view = tab.View;
            var filter = FilterTextOf(w);

            fake.Reply(Plan(Act("filter", Crit(ext: """["pdf"]"""))));
            var palette = AskKi(w, "nur PDFs zeigen");
            Pump.Until(() => palette.Preview != null);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => filter.Text != null);
            Assert.Equal("*.pdf · 2 von 3 sichtbar", filter.Text);
            Assert.Equal(new[] { "..", "sub", "eins.pdf" }, Names(view));

            // Textfilter dazu (UND): die Statuszeile zeigt beides
            w.KeyTextInput("e");
            Pump.Until(() => view.Filter == "e");
            Assert.Equal(new[] { "..", "eins.pdf" }, Names(view));
            Pump.Until(() => filter.Text == "e, *.pdf · 1 von 3 sichtbar");

            // Esc in der Liste leert Text- und Kriterienfilter
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => view.Criteria == null);
            Assert.Equal("", view.Filter);
            Assert.Equal(new[] { "..", "sub", "eins.pdf", "zwei.txt" }, Names(view));
            Pump.Until(() => filter.Text == null);

            // ein Ordnerwechsel leert den Kriterienfilter wie den Textfilter
            fake.Reply(Plan(Act("filter", Crit(ext: """["txt"]"""))));
            palette = AskKi(w, "nur Textdateien");
            Pump.Until(() => palette.Preview != null);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => view.Criteria != null);
            Assert.True(view.TrySelect("sub"));
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => tab.Path.EndsWith("sub", StringComparison.OrdinalIgnoreCase) && tab.State == LoadState.Idle);
            Assert.Null(view.Criteria);
            Assert.Equal(new[] { "..", "drin.pdf" }, Names(view));
            Pump.Until(() => filter.Text == null);
            w.Close();
        }
    }
}
