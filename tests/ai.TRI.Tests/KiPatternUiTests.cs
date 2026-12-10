using System;
using System.IO;
using System.Linq;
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
    /// Muster aus Sprache (Musterabfrage Num+/Num−, Suchfeld des Mehrfach-Umbenennens) und Umbenennen nach Beispiel durch das echte
    /// Hauptfenster: KI-Bedienelemente nur mit eingerichteter Funktion, gesendet werden nur der Satz und Namen, das Ergebnis steht bearbeitbar
    /// im Feld (mit Erklärung und Trefferzahl) bzw. füllt die Regel – ausgeführt wird erst nach Bestätigung. Eine Regel, die die Beispiele nicht
    /// nachbildet, wird nicht übernommen. Esc bricht die Anfrage ab, Tippen wird nie verschluckt, späte Antworten werden verworfen.
    /// Ersatz-Anbieter (nie ein Netzaufruf), Schlüssel nur im Speicher.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public sealed class KiPatternUiTests : IDisposable
    {
        const string Secret = "sk-ant-test-0123456789";

        public void Dispose() => L.Init(L.Detect());

        // ---- Hilfen ----

        /// <summary>
        /// Startet mit <paramref name="folder"/> auf beiden Seiten; mit <paramref name="ki"/> sind Muster und Beispiel auf den Anbieter „Claude“
        /// geleitet (Schlüssel im Speicher) und ihr Senden ist schon erlaubt (keine Rückfrage).
        /// </summary>
        static (MainWindow, AppRuntime) Open(TestEnv env, FakePlatform platform, string folder, FakeKiProvider? fake, bool ki = true)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            if (ki)
            {
                var s = new KiSettings();
                s.Providers.Add(new KiProviderConfig { Id = "claude", Name = "Claude", Kind = KiProviderKind.Anthropic });
                s.Routes[KiFeature.Pattern] = new KiRoute { ProviderId = "claude" };
                s.Routes[KiFeature.RenameByExample] = new KiRoute { ProviderId = "claude" };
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
            if (ki)
            {
                rt.Services.Ki!.Gate.Confirm(new KiConsent(KiFeature.Pattern, "claude", KiData.Sentence | KiData.Names, DateTime.UtcNow, null));
                rt.Services.Ki!.Gate.Confirm(new KiConsent(KiFeature.RenameByExample, "claude", KiData.Names, DateTime.UtcNow, null));
            }
            return (w, rt);
        }

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None, string? symbol = null)
        {
            w.KeyPress(key, mods, physical, symbol);
            if (w.IsVisible) w.KeyRelease(key, mods, physical, symbol);
            Pump.Until(() => true);
        }

        static void Type(Window w, PhysicalKey key, string text)
        {
            w.KeyPressQwerty(key, RawInputModifiers.None);
            w.KeyTextInput(text);
            w.KeyReleaseQwerty(key, RawInputModifiers.None);
            Pump.Until(() => true);
        }

        static void Click(Button b)
        {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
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

        static T Ctl<T>(Control c, string name) where T : Control => c.FindControl<T>(name)!;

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

        /// <summary>Strg+M; wartet auf den Dialog, die Eingabesperre und die erste fertige Vorschau.</summary>
        static MultiRenameDialog OpenRename(Window w)
        {
            Press(w, Key.M, PhysicalKey.M, RawInputModifiers.Control);
            MultiRenameDialog? d = null;
            Pump.Until(() => (d = Overlays(w).Current as MultiRenameDialog) != null);
            Pump.Until(() => d!.GuardOver && d.PreviewCurrent);
            return d!;
        }

        /// <summary>F2 auf der Zeile <paramref name="row"/>, Namen setzen, Enter.</summary>
        static void SetByHand(Window w, MultiRenameDialog d, int row, string name)
        {
            Ctl<ListBox>(d, "PreviewList").SelectedIndex = row;
            d.FocusList();
            Pump.Until(() => Ctl<ListBox>(d, "PreviewList").IsKeyboardFocusWithin);
            Press(w, Key.F2, PhysicalKey.F2);
            Pump.Until(() => d.EditBox is { IsFocused: true });
            d.EditBox!.Text = name;
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => d.PreviewCurrent && d.NewNames[row] == name);
        }

        static string Rule(string name = "[N]", int digits = 1)
            => $$"""{"nameTemplate":"{{name}}","extTemplate":"[E]","counterStart":1,"counterStep":1,"counterDigits":{{digits}},"search":"","replace":"","useRegex":false,"matchCase":false,"case":"keep"}""";

        // ---- Grundregel 1 ----

        /// <summary>Ohne eingerichtete Funktion gibt es keine KI-Bedienelemente; fällt sie weg, verschwinden sie auch in offenen Dialogen.</summary>
        [AvaloniaFact]
        public void KiControls_OnlyWhenAvailable()
        {
            using (var env = new TestEnv())
            {
                string a = env.Folder("a", "eins.txt", "zwei.txt");
                var (w, rt) = Open(env, new FakePlatform(), a, null, ki: false);
                Type(w, PhysicalKey.NumPadAdd, "+");
                var prompt = WaitForOverlay<PatternPrompt>(w);
                Assert.False(Ctl<CheckBox>(prompt, "DescribeToggle").IsVisible);
                Assert.False(Ctl<TextBox>(prompt, "DescribeInput").IsVisible);
                Press(w, Key.Escape, PhysicalKey.Escape);
                WaitClosed(w);

                Mark(rt, "eins.txt", "zwei.txt");
                var d = OpenRename(w);
                Assert.False(Ctl<Control>(d, "DescribeRow").IsVisible);
                Assert.False(Ctl<Button>(d, "DeriveButton").IsVisible);
                w.Close();
            }

            using (var env = new TestEnv())
            {
                string a = env.Folder("a", "eins.txt", "zwei.txt");
                var (w, rt) = Open(env, new FakePlatform(), a, new FakeKiProvider());
                Mark(rt, "eins.txt", "zwei.txt");
                var d = OpenRename(w);
                Assert.True(Ctl<Control>(d, "DescribeRow").IsVisible);
                var derive = Ctl<Button>(d, "DeriveButton");
                Assert.True(derive.IsVisible);
                Assert.False(derive.IsEnabled);                                                         // erst ab zwei Zeilen von Hand

                // die Funktionen fallen weg (z. B. in den Einstellungen abgeschaltet): die Elemente verschwinden sofort
                rt.Services.Ki!.UpdateSettings(new KiSettings());
                _ = w.Ki.RefreshAvailabilityAsync();
                Pump.Until(() => !derive.IsVisible);
                Assert.False(Ctl<Control>(d, "DescribeRow").IsVisible);
                w.Close();
            }
        }

        // ---- Muster aus Sprache: Musterabfrage ----

        [AvaloniaFact]
        public void NumPlus_Describe_FillsEditablePattern_LiveHits()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "Rechnung-2024-01.pdf", "Rechnung-2024-02.pdf", "Rechnung-2023-12.pdf", "Foto.jpg", "Notiz.txt");
            env.Folder(Path.Combine("a", "Rechnung-2024-Ordner"));
            var platform = new FakePlatform();
            var fake = new FakeKiProvider();
            var gate = new TaskCompletionSource();
            fake.WaitBefore = gate.Task;
            var (w, rt) = Open(env, platform, a, fake);
            var view = rt.Ws.Left.Active.View;
            string[] Marked() => view.Visible.Where(i => i.Marked).Select(i => i.Entry.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

            // Num+: der Umschalter ist da; per Tastatur (Alt+B) an – das Beschreibungsfeld erscheint mit dem Cursor
            Type(w, PhysicalKey.NumPadAdd, "+");
            var prompt = WaitForOverlay<PatternPrompt>(w);
            var toggle = Ctl<CheckBox>(prompt, "DescribeToggle");
            var describe = Ctl<TextBox>(prompt, "DescribeInput");
            Assert.True(toggle.IsVisible);
            Assert.False(describe.IsVisible);
            Pump.Until(() => prompt.PatternBox.IsFocused);
            Press(w, Key.B, PhysicalKey.B, RawInputModifiers.Alt, "b");
            Pump.Until(() => toggle.IsChecked == true && describe.IsVisible && describe.IsFocused);
            Assert.Equal("*.*", prompt.PatternBox.Text);

            // Beschreibung, Enter: Anfrage im Hintergrund mit Wartehinweis – gesendet werden nur der Satz und Dateinamen
            const string sentence = "alle Rechnungen von 2024";
            w.KeyTextInput(sentence);
            Pump.Until(() => describe.Text == sentence);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => fake.Calls.Count == 1 && prompt.IsWaiting);
            Assert.Equal("Warte auf die KI … – Esc bricht ab", prompt.NoteText);
            KiRequest req = fake.Calls[0].Request;
            Assert.Equal((KiFeature.Pattern, KiData.Sentence | KiData.Names), (req.Feature, req.Sends));
            string sent = Sent(req);
            Assert.Contains(sentence, sent);
            foreach (string n in new[] { "Rechnung-2024-01.pdf", "Foto.jpg", "Notiz.txt" }) Assert.Contains(n, sent);
            Assert.DoesNotContain("Rechnung-2024-Ordner", sent);                                        // markiert werden nur Dateien
            foreach (string s in new[] { a, env.Data, env.Root }) Assert.DoesNotContain(s, sent, StringComparison.OrdinalIgnoreCase);

            // Esc während des Wartens bricht nur die Anfrage ab – die Abfrage bleibt mit der Beschreibung offen
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !prompt.IsWaiting && fake.Calls[0].Token.IsCancellationRequested);
            Assert.Same(prompt, Overlays(w).Current);
            Assert.Equal(sentence, describe.Text);
            Assert.Null(prompt.NoteText);

            // Tippen während des Wartens wird nicht verschluckt: es bricht die Anfrage ab; danach kommt nichts mehr an
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => fake.Calls.Count == 2 && prompt.IsWaiting);
            w.KeyTextInput("!");
            Pump.Until(() => !prompt.IsWaiting);
            Pump.Until(() => fake.Calls[1].Token.IsCancellationRequested);
            Assert.Equal(sentence + "!", describe.Text);
            Assert.Null(prompt.NoteText);
            gate.SetResult();
            for (int i = 0; i < 20; i++) Pump.Until(() => true);
            Assert.Equal("*.*", prompt.PatternBox.Text);
            Assert.Same(prompt, Overlays(w).Current);
            Press(w, Key.Back, PhysicalKey.Backspace);
            Pump.Until(() => describe.Text == sentence);

            // die Antwort steht bearbeitbar im Feld (getrimmt), mit bereinigter Erklärung und Trefferzahl im Panel; der Cursor wechselt dorthin
            fake.Reply("""{"pattern":" Rechnung-2024-*.pdf ","isRegex":false,"explanation":"Alle Rechnungen\naus 2024."}""");
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => fake.Calls.Count == 3);
            Pump.Until(() => prompt.PatternBox.Text == "Rechnung-2024-*.pdf");
            Assert.Equal("Alle Rechnungen aus 2024.", prompt.NoteText);
            Assert.False(prompt.NoteIsError);
            Assert.Equal("2 von 5 Dateien im Panel passen", prompt.HitsText);
            Pump.Until(() => prompt.PatternBox.IsFocused);
            Assert.Empty(Marked());                                                                      // nichts ausgeführt

            // bearbeitbar: die Trefferzahl folgt dem Feld
            w.KeyTextInput("x");
            Pump.Until(() => prompt.HitsText == "0 von 5 Dateien im Panel passen");
            prompt.PatternBox.Text = "Rechnung-*.pdf";
            Pump.Until(() => prompt.HitsText == "3 von 5 Dateien im Panel passen");

            // eine unbrauchbare Antwort ändert das Feld nicht
            fake.Reply("""{"pattern":"..\\*.pdf","isRegex":false,"explanation":"Eins höher."}""");
            describe.Focus(NavigationMethod.Tab);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => prompt.NoteIsError);
            Assert.Equal("Das Muster der KI ist ungültig: nur Namen mit * und ?, mehrere mit ; getrennt – keine Pfade.", prompt.NoteText);
            Assert.Equal("Rechnung-*.pdf", prompt.PatternBox.Text);

            // erst Enter im Musterfeld markiert
            prompt.PatternBox.Focus(NavigationMethod.Tab);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => Marked().Length == 3);
            Assert.Equal(new[] { "Rechnung-2023-12.pdf", "Rechnung-2024-01.pdf", "Rechnung-2024-02.pdf" }, Marked());
            Assert.Equal(4, fake.Calls.Count);
            Assert.False(platform.Memory.UsedOnUiThread);
            Assert.Empty(platform.FsUiThreadCalls);
            w.Close();
        }

        // ---- Muster aus Sprache: Suchfeld des Mehrfach-Umbenennens ----

        [AvaloniaFact]
        public void MultiRename_DescribeSearch_FillsRegex_LiveHits()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "2024-01-05 Rechnung.pdf", "2023-12-24 Angebot.pdf", "Notiz.txt");
            var fake = new FakeKiProvider();
            var (w, rt) = Open(env, new FakePlatform(), a, fake);
            Mark(rt, "2024-01-05 Rechnung.pdf", "2023-12-24 Angebot.pdf", "Notiz.txt");
            var d = OpenRename(w);
            var toggle = Ctl<CheckBox>(d, "DescribeToggle");
            var describe = Ctl<TextBox>(d, "DescribeInput");
            var search = Ctl<TextBox>(d, "SearchInput");
            var matchCase = Ctl<CheckBox>(d, "MatchCaseBox");
            matchCase.IsChecked = true;                                                                 // die KI meint ihr Muster ohne Groß/Klein

            toggle.IsChecked = true;
            Pump.Until(() => describe.IsVisible && describe.IsFocused);
            fake.Reply("""{"pattern":"^\\d{4}-\\d{2}-\\d{2} ","isRegex":true,"explanation":"Das Datum am Anfang des Namens."}""");
            w.KeyTextInput("Datum am Anfang");
            Press(w, Key.Enter, PhysicalKey.Enter);                                                    // Enter in der Beschreibung fragt, führt nicht aus
            Pump.Until(() => search.Text == @"^\d{4}-\d{2}-\d{2} ");
            Assert.Same(d, Overlays(w).Current);
            KiRequest req = fake.Calls.Single().Request;
            Assert.Equal((KiFeature.Pattern, KiData.Sentence | KiData.Names), (req.Feature, req.Sends));
            Assert.Contains("Notiz.txt", Sent(req));
            Assert.DoesNotContain(a, Sent(req), StringComparison.OrdinalIgnoreCase);

            // als regulärer Ausdruck ohne Groß/Klein, mit Erklärung und Trefferzahl der Vorschau; die Vorschau zeigt die Wirkung
            Assert.True(Ctl<CheckBox>(d, "RegexBox").IsChecked);
            Assert.False(matchCase.IsChecked);
            Assert.Equal("Das Datum am Anfang des Namens.", d.PatternNoteText);
            Pump.Until(() => d.PreviewCurrent && d.PatternHitsText == "Treffer in der Vorschau: 2 von 3 Namen");
            Assert.Equal(new[] { "Angebot.pdf", "Rechnung.pdf", "Notiz.txt" }, d.NewNames);                    // Panelreihenfolge (nach Name)
            Assert.True(search.IsFocused);

            // bearbeitbar, live
            search.Text = "^2024";
            Pump.Until(() => d.PreviewCurrent && d.PatternHitsText == "Treffer in der Vorschau: 1 von 3 Namen");

            // ein Platzhalter-Muster wird zum gleichwertigen Ausdruck über den ganzen Namen
            fake.Reply("""{"pattern":"*.txt","isRegex":false,"explanation":"Textdateien."}""");
            describe.Focus(NavigationMethod.Tab);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => search.Text == WildcardPattern.ToRegex("*.txt"));
            Pump.Until(() => d.PreviewCurrent && d.PatternHitsText == "Treffer in der Vorschau: 1 von 3 Namen");

            // Umschalter per Tastatur aus, während die Beschreibung den Fokus hat: der Fokus geht ins Suchfeld, nicht verloren
            describe.Focus(NavigationMethod.Tab);
            Pump.Until(() => describe.IsFocused);
            Press(w, Key.B, PhysicalKey.B, RawInputModifiers.Alt, "b");
            Pump.Until(() => toggle.IsChecked == false && !describe.IsVisible);
            Pump.Until(() => search.IsFocused);

            // nichts umbenannt, bis der Nutzer ausführt
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Assert.Equal(new[] { "2023-12-24 Angebot.pdf", "2024-01-05 Rechnung.pdf", "Notiz.txt" }, Files(a));
            w.Close();
        }

        /// <summary>
        /// R20: Während auf ein Muster gewartet wird, bricht jede Eingabe in der Regel (Feld, Kästchen) und das Bearbeiten einer Zeile von Hand
        /// die Anfrage ab – danach überschreibt nichts das Getippte, Suchfeld und Kästchen bleiben, der Fokus bleibt, wo er ist.
        /// </summary>
        [AvaloniaFact]
        public void MultiRename_PatternWhileEditing_OverwritesNothing()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            var fake = new FakeKiProvider();
            var (w, rt) = Open(env, new FakePlatform(), a, fake);
            Mark(rt, "eins.txt", "zwei.txt");
            var d = OpenRename(w);
            var describe = Ctl<TextBox>(d, "DescribeInput");
            var search = Ctl<TextBox>(d, "SearchInput");
            var regex = Ctl<CheckBox>(d, "RegexBox");
            var name = Ctl<TextBox>(d, "NameInput");
            Ctl<CheckBox>(d, "DescribeToggle").IsChecked = true;
            Pump.Until(() => describe.IsVisible && describe.IsFocused);
            w.KeyTextInput("Zahlen im Namen");

            // Enter in der Beschreibung; die Anfrage wartet auf „gate“
            void Ask(TaskCompletionSource gate, int call)
            {
                fake.WaitBefore = gate.Task;
                describe.Focus(NavigationMethod.Tab);
                Pump.Until(() => describe.IsFocused);
                Press(w, Key.Enter, PhysicalKey.Enter);
                Pump.Until(() => fake.Calls.Count == call && d.IsKiWaiting);
            }

            // Tippen im Namensfeld: abgebrochen; das Freigeben danach ändert weder Suchfeld noch Kästchen noch Fokus
            var gate1 = new TaskCompletionSource();
            Ask(gate1, 1);
            name.Focus(NavigationMethod.Tab);
            Pump.Until(() => name.IsFocused);
            name.SelectionStart = name.SelectionEnd = name.CaretIndex = (name.Text ?? "").Length;
            w.KeyTextInput("-neu");
            Pump.Until(() => !d.IsKiWaiting && fake.Calls[0].Token.IsCancellationRequested);
            gate1.SetResult();
            for (int i = 0; i < 20; i++) Pump.Until(() => true);
            Assert.Equal("[N]-neu", name.Text);
            Assert.True(name.IsFocused);
            Assert.Equal("", search.Text ?? "");
            Assert.False(regex.IsChecked);
            Assert.Null(d.PatternNoteText);
            Pump.Until(() => d.PreviewCurrent && d.NewNames.SequenceEqual(new[] { "eins-neu.txt", "zwei-neu.txt" }));

            // ein Kästchen der Regel umgeschaltet: ebenso
            var gate2 = new TaskCompletionSource();
            Ask(gate2, 2);
            regex.IsChecked = true;
            Pump.Until(() => !d.IsKiWaiting && fake.Calls[1].Token.IsCancellationRequested);
            regex.IsChecked = false;
            gate2.SetResult();
            for (int i = 0; i < 20; i++) Pump.Until(() => true);
            Assert.Equal("", search.Text ?? "");
            Assert.False(regex.IsChecked);

            // eine Zeile von Hand bearbeitet (F2): ebenso – der Name von Hand gilt, nichts landet im Suchfeld
            var gate3 = new TaskCompletionSource();
            Ask(gate3, 3);
            Ctl<ListBox>(d, "PreviewList").SelectedIndex = 1;
            d.FocusList();
            Press(w, Key.F2, PhysicalKey.F2);
            Pump.Until(() => !d.IsKiWaiting && fake.Calls[2].Token.IsCancellationRequested);
            Pump.Until(() => d.EditBox is { IsFocused: true });
            d.EditBox!.Text = "Sonder.txt";
            gate3.SetResult();
            for (int i = 0; i < 20; i++) Pump.Until(() => true);
            Assert.True(d.EditBox is { IsFocused: true });
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => d.PreviewCurrent && d.NewNames.SequenceEqual(new[] { "eins-neu.txt", "Sonder.txt" }));
            Assert.Equal("", search.Text ?? "");
            Assert.Same(d, Overlays(w).Current);
            w.Close();
        }

        // ---- Umbenennen nach Beispiel ----

        [AvaloniaFact]
        public void MultiRename_DeriveRule_FillsFields_PreviewUpdated()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "IMG_0001.jpg", "IMG_0002.jpg", "IMG_0003.jpg", "IMG_0004.jpg");
            var platform = new FakePlatform();
            var fake = new FakeKiProvider();
            var gate = new TaskCompletionSource();
            fake.WaitBefore = gate.Task;
            var (w, rt) = Open(env, platform, a, fake);
            Mark(rt, "IMG_0001.jpg", "IMG_0002.jpg", "IMG_0003.jpg", "IMG_0004.jpg");
            var d = OpenRename(w);
            var derive = Ctl<Button>(d, "DeriveButton");
            Assert.False(derive.IsEnabled);

            // zwei Zeilen von Hand: erst dann geht „Regel ableiten (KI)“
            SetByHand(w, d, 0, "Urlaub-01.jpg");
            Assert.False(derive.IsEnabled);
            SetByHand(w, d, 2, "Urlaub-03.jpg");
            Pump.Until(() => derive.IsEnabled);
            var execute = Ctl<Button>(d, "ExecuteButton");
            Assert.True(execute.IsEnabled);

            // Anfrage: nur die Paare (mit ihrer Stelle) und die übrigen Namen; Wartehinweis, „Umbenennen“ gesperrt; Esc bricht ab, der Dialog bleibt
            fake.Reply(Rule("Urlaub-[C]", digits: 2));
            Click(derive);
            Pump.Until(() => fake.Calls.Count == 1 && d.IsKiWaiting);
            Assert.Equal("Warte auf die KI … – Esc bricht ab", d.RuleNoteText);
            Assert.False(execute.IsEnabled);
            KiRequest req = fake.Calls[0].Request;
            Assert.Equal((KiFeature.RenameByExample, KiData.Names), (req.Feature, req.Sends));
            string sent = Sent(req);
            Assert.Contains("""{"position":1,"old":"IMG_0001.jpg","new":"Urlaub-01.jpg"}""", sent);
            Assert.Contains("""{"position":3,"old":"IMG_0003.jpg","new":"Urlaub-03.jpg"}""", sent);
            Assert.Contains("IMG_0004.jpg", sent);
            foreach (string s in new[] { a, env.Data, env.Root }) Assert.DoesNotContain(s, sent, StringComparison.OrdinalIgnoreCase);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !d.IsKiWaiting && fake.Calls[0].Token.IsCancellationRequested);
            Assert.Same(d, Overlays(w).Current);
            Assert.True(execute.IsEnabled);
            gate.SetResult();                                                                           // eine späte Antwort ändert nichts
            for (int i = 0; i < 20; i++) Pump.Until(() => true);
            Assert.Equal("[N]", Ctl<TextBox>(d, "NameInput").Text);

            // die Regel bildet die Beispiele nach: Felder gefüllt, Vorschau aktualisiert, die Zeilen von Hand bleiben gesetzt (Hinweis)
            Click(derive);
            Pump.Until(() => Ctl<TextBox>(d, "NameInput").Text == "Urlaub-[C]");
            Assert.Equal("2", Ctl<TextBox>(d, "DigitsInput").Text);
            Assert.Equal("[E]", Ctl<TextBox>(d, "ExtInput").Text);
            Pump.Until(() => d.PreviewCurrent && d.NewNames.SequenceEqual(new[] { "Urlaub-01.jpg", "Urlaub-02.jpg", "Urlaub-03.jpg", "Urlaub-04.jpg" }));
            Assert.Equal("Regel übernommen – sie bildet alle 2 Beispiele nach. Die von Hand geänderten Zeilen bleiben so, bis sie zurückgesetzt werden (F2, Feld leeren).",
                d.RuleNoteText);
            Assert.False(d.RuleNoteIsError);
            Assert.Equal("Umbenannt werden: 4 von 4", d.Status);
            Assert.Equal(new[] { "IMG_0001.jpg", "IMG_0002.jpg", "IMG_0003.jpg", "IMG_0004.jpg" }, Files(a));   // noch nichts ausgeführt
            Assert.Empty(rt.Services.Queue!.Jobs);

            // erst Enter benennt um
            Ctl<TextBox>(d, "NameInput").Focus(NavigationMethod.Tab);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => Files(a).SequenceEqual(new[] { "Urlaub-01.jpg", "Urlaub-02.jpg", "Urlaub-03.jpg", "Urlaub-04.jpg" }));
            Assert.Equal(2, fake.Calls.Count);
            Assert.False(platform.Memory.UsedOnUiThread);
            Assert.Empty(platform.FsUiThreadCalls);
            w.Close();
        }

        /// <summary>Eine Regel, die ein Beispiel nicht exakt nachbildet: nicht übernommen, die Abweichung steht im Dialog.</summary>
        [AvaloniaFact]
        public void MultiRename_DeriveRule_NotReproduced_NotApplied()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "IMG_0001.jpg", "IMG_0002.jpg", "IMG_0003.jpg");
            var fake = new FakeKiProvider();
            var (w, rt) = Open(env, new FakePlatform(), a, fake);
            Mark(rt, "IMG_0001.jpg", "IMG_0002.jpg", "IMG_0003.jpg");
            var d = OpenRename(w);
            SetByHand(w, d, 0, "Urlaub-01.jpg");
            SetByHand(w, d, 1, "Urlaub-02.jpg");

            fake.Reply(Rule("Urlaub-[C]", digits: 1));
            Click(Ctl<Button>(d, "DeriveButton"));
            Pump.Until(() => d.RuleNoteIsError);
            Assert.Equal("Die Regel der KI bildet nicht alle Beispiele nach – nicht übernommen:\n"
                + "„IMG_0001.jpg“ → erwartet „Urlaub-01.jpg“, ergab „Urlaub-1.jpg“\n"
                + "„IMG_0002.jpg“ → erwartet „Urlaub-02.jpg“, ergab „Urlaub-2.jpg“", d.RuleNoteText);
            Assert.Equal("[N]", Ctl<TextBox>(d, "NameInput").Text);
            Assert.Equal("1", Ctl<TextBox>(d, "DigitsInput").Text);
            Assert.Equal(new[] { "Urlaub-01.jpg", "Urlaub-02.jpg", "IMG_0003.jpg" }, d.NewNames);

            // Ablehnung des Anbieters: Meldung, nichts übernommen
            fake.Refuse("Die KI hat die Anfrage abgelehnt (Kategorie: cyber).");
            Click(Ctl<Button>(d, "DeriveButton"));
            Pump.Until(() => d.RuleNoteText == "Die KI hat die Anfrage abgelehnt (Kategorie: cyber).");
            Assert.True(d.RuleNoteIsError);
            Assert.Equal("[N]", Ctl<TextBox>(d, "NameInput").Text);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Assert.Equal(new[] { "IMG_0001.jpg", "IMG_0002.jpg", "IMG_0003.jpg" }, Files(a));
            w.Close();
        }

        [Fact]
        public void AccessKeys_Unique_InBothLanguages()
        {
            string[] rename =
            {
                "_Name [N]", "_Teilname [N1-3]", "_Endung [E]", "_Zähler [C]", "_Datum [D]", "Ze_it [T]", "Regulärer _Ausdruck", "_Groß/Klein beachten",
                "_Beschreiben (KI)", "Regel ab_leiten (KI)",
            };
            foreach (string lang in new[] { "de", "en" })
            {
                L.Init(lang);
                var keys = rename.Select(L.T).Select(t => char.ToUpperInvariant(t[t.IndexOf('_') + 1])).ToList();
                Assert.Equal(keys.Count, keys.Distinct().Count());
            }
        }
    }
}
