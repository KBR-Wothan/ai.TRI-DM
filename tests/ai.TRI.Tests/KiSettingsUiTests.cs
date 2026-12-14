using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Controls;
using Aitri.Dialogs;
using Aitri.Testing;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// KI in der Oberfläche: Gruppe „KI“ der Einstellungen (Anbieter, Schlüssel, Verbindungstest, Funktionen, Monatslimit, Verbrauch), die
    /// Rückfrage vor dem Senden und der Sendeweg der Oberfläche (<see cref="KiUi"/>) – durch das echte Hauptfenster, mit Ersatz-Anbietern (nie
    /// ein Netzaufruf) und Schlüsseln nur im Speicher. Texte auf Deutsch.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public sealed class KiSettingsUiTests : IDisposable
    {
        const string Secret = "sk-ant-geheim-0123456789";

        // Minor 5: die Texte werden deutsch verglichen – nicht davon abhängen, welche Sprache ein Test davor hinterließ
        public KiSettingsUiTests() => L.Init("de");

        public void Dispose() => L.Init(L.Detect());

        // ---- Hilfen ----

        static (MainWindow, AppRuntime) Open(TestEnv env, FakePlatform platform, Func<KiProviderConfig, ISecretStore, IKiProvider>? providers = null,
            bool readOnly = false)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            string a = env.Folder("a", "eins.txt");
            env.Session(a, a);
            var rt = env.Start(platform, readOnly ? new SelfTestRequest(SelfTest.Start, null, 1000) : null,
                providers ?? ((_, _) => throw new InvalidOperationException("in diesem Test wird nichts gesendet")));
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            Pump.Until(() => w.Ki.AvailabilityKnown);
            return (w, rt);
        }

        /// <summary>ki.json mit dem Anbieter „Claude“ (Anthropic, Id claude) und Routen dorthin; sein Schlüssel liegt nur im Speicher.</summary>
        static void SeedClaude(TestEnv env, FakePlatform platform, params KiFeature[] routes)
        {
            var s = new KiSettings();
            s.Providers.Add(new KiProviderConfig { Id = "claude", Name = "Claude", Kind = KiProviderKind.Anthropic });
            foreach (KiFeature f in routes) s.Routes[f] = new KiRoute { ProviderId = "claude" };
            env.Store.Save(KiSettings.FileName, s);
            platform.Memory.Seed(KiService.KeyName("claude"), Secret);
        }

        /// <summary>Taste drücken und loslassen; schließt das Drücken ein Dialogfenster, gibt es dort kein Loslassen mehr.</summary>
        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None, string? symbol = null)
        {
            w.KeyPress(key, mods, physical, symbol);
            if (w.IsVisible) w.KeyRelease(key, mods, physical, symbol);
            Pump.Until(() => true);
        }

        static void Click(Button b)
        {
            b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => true);
        }

        /// <summary>Text setzen und die Oberfläche arbeiten lassen (TextChanged kommt erst danach).</summary>
        static void SetText(TextBox b, string text)
        {
            b.Text = text;
            Pump.Until(() => true);
        }

        static OverlayHost Overlays(Window w) => w.FindControl<OverlayHost>("Overlays")!;

        static SettingsWindow OpenSettings(MainWindow w)
        {
            w.Execute("app.settings");
            SettingsWindow? s = null;
            Pump.Until(() => (s = Overlays(w).Current as SettingsWindow) != null);
            return s!;
        }

        /// <summary>Wartet auf ein Dialogfenster über dem Hauptfenster, das diese Überlagerung zeigt (Rückfrage, Anbieter).</summary>
        static (OverlayWindow Window, T Dialog) WaitForDialog<T>(Window owner) where T : Overlay
        {
            OverlayWindow? d = null;
            Pump.Until(() => (d = owner.OwnedWindows.OfType<OverlayWindow>().FirstOrDefault(x => x.IsVisible && x.Overlay is T)) != null);
            return (d!, (T)d!.Overlay);
        }

        static bool AnyDialog(Window owner) => owner.OwnedWindows.Any(x => x.IsVisible);

        static ConfirmDialog WaitForConfirm(Window owner)
        {
            ConfirmDialog? d = null;
            Pump.Until(() => (d = owner.OwnedWindows.OfType<ConfirmDialog>().FirstOrDefault(x => x.IsVisible)) != null);
            return d!;
        }

        static string MessageOf(Window w) => w.FindControl<TextBlock>("MessageText")!.Text ?? "";

        static bool MessageIsError(Window w) => w.FindControl<TextBlock>("MessageText")!.Classes.Contains("error");

        static KiSettings SavedKi(TestEnv env) => env.Peek<KiSettings>(KiSettings.FileName);

        /// <summary>Alle Dateien des Einstellungsordners als Text – gelesen, wenn gerade nichts gespeichert wird.</summary>
        static string AllSettingsText(TestEnv env, AppRuntime rt)
        {
            Pump.Until(() => rt.Saver.Pending == 0);
            return string.Join("\n", Directory.GetFiles(env.SettingsDir).Select(f =>
            {
                using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var r = new StreamReader(fs);
                return r.ReadToEnd();
            }));
        }

        static string ConsentPath(TestEnv env) => Path.Combine(env.SettingsDir, KiGate.ConsentFile);

        static KiRequest Request(KiFeature f = KiFeature.Pattern, KiData sends = KiData.Names | KiData.Sentence)
        {
            using var doc = JsonDocument.Parse("""{"type":"object","properties":{"pattern":{"type":"string"}}}""");
            return new KiRequest(f, "System", [new KiText("alle Rechnungen von 2025")], doc.RootElement.Clone(), sends);
        }

        /// <summary>
        /// Was der Verbindungstest beim Anbieter ankommen ließ (Thread, Anbieter, Modell, Schlüssel) und was er antwortet; jede Antwort meldet
        /// den Verbrauch <see cref="Usage"/> (wie die echten Anbieter), eine Ausnahme keinen.
        /// </summary>
        sealed class Probe
        {
            public ConcurrentQueue<(bool OnUiThread, string Id, string Url, string Model, string? Key)> Calls { get; } = new();
            public readonly Dispatcher Ui = Dispatcher.UIThread;   // beim Anlegen festgehalten (siehe FakePlatform.Ui)
            public TaskCompletionSource? Gate;
            public Exception? Throw;
            public string? Reply;
            public KiUsage Usage = new(1000, 10, 0);
        }

        /// <summary>Anbieter nur für den Verbindungstest: sendet nie über <see cref="KiService"/>.</summary>
        sealed class ProbeProvider(KiProviderConfig config, ISecretStore secrets, Probe probe) : IKiProvider
        {
            public Task<KiResult> SendAsync(KiRequest r, string model, string effort, CancellationToken ct)
                => throw new InvalidOperationException("der Verbindungstest sendet keine Anfrage");

            public async Task<string?> TestAsync(string model, CancellationToken ct, Action<string, KiUsage>? answered = null)
            {
                probe.Calls.Enqueue((probe.Ui.CheckAccess(), config.Id, config.BaseUrl, model, secrets.Get(KiService.KeyName(config.Id))));
                if (probe.Gate is { } gate) await gate.Task.WaitAsync(ct);
                if (probe.Throw is { } e) throw e;
                answered?.Invoke(model, probe.Usage);
                return probe.Reply;
            }
        }

        // ---- Anbieter und Schlüssel ----

        [AvaloniaFact]
        public void AddProvider_KeySavedInSecretsOnly()
        {
            using var env = new TestEnv();
            var platform = new FakePlatform();
            var (w, rt) = Open(env, platform);
            var s = OpenSettings(w);
            Assert.True(s.GroupVisible("ki"));
            Assert.Empty(s.KiProviderTexts);
            Assert.True(s.KiNoProvider.IsVisible);

            // „Anbieter hinzufügen“: eigenes Dialogfenster, die Einstellungen bleiben offen; Schlüssel als Passwortfeld
            Click(s.KiAddButton);
            var (dw, d) = WaitForDialog<KiProviderDialog>(w);
            Assert.Same(s, Overlays(w).Current);
            Assert.Equal(0, d.KindBox.SelectedIndex);                         // Anthropic
            Assert.NotEqual('\0', d.KeyBox.PasswordChar);
            Assert.False(d.KeyBox.RevealPassword);
            Assert.Equal("Kein Schlüssel gespeichert", d.KeyStatus.Text);
            d.NameBox.Text = "Mein Claude";
            d.KeyBox.Focus();
            Pump.Until(() => d.KeyBox.IsFocused);
            dw.KeyTextInput(Secret);                                          // getippt kommt an: Formulare sperren keine Eingaben
            Pump.Until(() => d.KeyBox.Text == Secret);
            Press(dw, Key.Enter, PhysicalKey.Enter);                          // Enter = Übernehmen
            Pump.Until(() => !AnyDialog(w));
            Assert.Same(s, Overlays(w).Current);

            // nach dem Speichern übernommen; der Schlüssel liegt nur in der geschützten Ablage unter ki.<Id>
            Pump.Until(() => rt.Services.Ki!.Settings.Providers.Count == 1);
            KiProviderConfig p = rt.Services.Ki!.Settings.Providers[0];
            Assert.Equal(("Mein Claude", KiProviderKind.Anthropic, false), (p.Name, p.Kind, p.IsLocal));
            Assert.StartsWith("anthropic-", p.Id);
            Assert.Equal(Secret, platform.Memory.Peek(KiService.KeyName(p.Id)));
            Pump.Until(() => s.KiProviderTexts.SingleOrDefault()?.Contains("Schlüssel gespeichert") == true);
            Pump.Until(() => SavedKi(env).Providers.Count == 1);
            string files = AllSettingsText(env, rt);
            Assert.Contains("Mein Claude", files);
            Assert.DoesNotContain(Secret, files);                             // in keiner Einstellungsdatei
            Assert.DoesNotContain(Secret, MessageOf(w));                      // in keiner Meldung
            Assert.DoesNotContain(Secret, string.Join(" ", s.KiProviderTexts));
            Assert.False(platform.Memory.UsedOnUiThread);                      // nur im Hintergrund gelesen und geschrieben

            // bearbeiten: der Schlüssel erscheint nie wieder im Klartext, nur „gespeichert“; ohne neuen Schlüssel bleibt der alte
            s.KiProviderList.SelectedIndex = 0;
            Click(s.KiEditButton);
            (dw, d) = WaitForDialog<KiProviderDialog>(w);
            Assert.Equal("", d.KeyBox.Text ?? "");
            Assert.Equal("Schlüssel gespeichert", d.KeyStatus.Text);
            Assert.Equal("Mein Claude", d.NameBox.Text);
            d.ModelBox.Text = "claude-sonnet-5-5";
            Click(d.OkButton);
            Pump.Until(() => rt.Services.Ki!.Settings.Providers[0].DefaultModel == "claude-sonnet-5-5");
            Assert.Equal(p.Id, rt.Services.Ki!.Settings.Providers[0].Id);
            Assert.Equal(Secret, platform.Memory.Peek(KiService.KeyName(p.Id)));

            // entfernen (mit Rückfrage, Standard Nein): Anbieter weg, sein Schlüssel gelöscht
            s.KiProviderList.SelectedIndex = 0;
            Click(s.KiRemoveButton);
            var confirm = WaitForConfirm(w);
            Assert.True(confirm.FindControl<Button>("NoButton")!.IsDefault);
            Click(confirm.FindControl<Button>("YesButton")!);
            Pump.Until(() => rt.Services.Ki!.Settings.Providers.Count == 0);
            Pump.Until(() => platform.Memory.Peek(KiService.KeyName(p.Id)) == null);
            Pump.Until(() => s.KiProviderTexts.Count == 0 && s.KiNoProvider.IsVisible);
            Assert.False(platform.Memory.UsedOnUiThread);
            w.Close();
        }

        [AvaloniaFact]
        public void NotWritable_KiGroupReadOnly_NothingSaved()
        {
            using var env = new TestEnv();
            var platform = new FakePlatform();
            SeedClaude(env, platform, KiFeature.Pattern);
            string before = File.ReadAllText(Path.Combine(env.SettingsDir, KiSettings.FileName));
            var (w, rt) = Open(env, platform, readOnly: true);
            var s = OpenSettings(w);
            Assert.True(s.KiReadOnlyHint.IsVisible);
            Assert.Single(s.KiProviderTexts);                                 // ansehen geht
            Assert.False(s.KiAddButton.IsEnabled);
            Assert.False(s.KiEditButton.IsEnabled);
            Assert.False(s.KiRemoveButton.IsEnabled);
            Assert.False(s.KiLimitBox.IsEnabled);
            Assert.All(s.KiRouteRows, r => Assert.False(r.Provider.IsEnabled || r.Model.IsEnabled || r.AskEveryTime.IsEnabled || r.Revoke.IsEnabled));
            // Enter in der Liste öffnet nichts
            s.KiProviderList.SelectedIndex = 0;
            s.KiProviderList.Focus();
            Press(w, Key.Enter, PhysicalKey.Enter);
            Assert.False(AnyDialog(w));
            Assert.Equal(before, File.ReadAllText(Path.Combine(env.SettingsDir, KiSettings.FileName)));
            Assert.Equal(Secret, platform.Memory.Peek(KiService.KeyName("claude")));
            w.Close();
        }

        [AvaloniaFact]
        public void TestConnection_RunsOffUiThread_ShowsResult()
        {
            using var env = new TestEnv();
            var platform = new FakePlatform();
            var probe = new Probe();
            var (w, rt) = Open(env, platform, (c, secrets) => new ProbeProvider(c, secrets, probe));
            var s = OpenSettings(w);
            Click(s.KiAddButton);
            var (dw, d) = WaitForDialog<KiProviderDialog>(w);

            // mit eben getipptem, noch nicht gespeichertem Schlüssel; die Oberfläche bleibt bedienbar, während getestet wird
            d.KeyBox.Text = Secret;
            probe.Gate = new TaskCompletionSource();
            Click(d.TestButton);
            Pump.Until(() => probe.Calls.Count == 1);
            Assert.Equal("Verbindung wird getestet …", d.TestResult.Text);
            Assert.False(d.TestButton.IsEnabled);
            probe.Gate.SetResult();
            Pump.Until(() => d.TestResult.Text == "Verbindung in Ordnung.");
            Assert.DoesNotContain("error", d.TestResult.Classes);
            Assert.True(d.TestButton.IsEnabled);
            var call = probe.Calls.Single();
            Assert.False(call.OnUiThread);
            Assert.Equal(("claude-opus-5-5", Secret), (call.Model, call.Key));
            Assert.Null(platform.Memory.Peek(KiService.KeyName(call.Id)));   // der Test speichert nichts
            // die Probeanfrage kostet auch: gebucht unter dem Anbieter (Preis des Modells)
            var booked = Assert.Single(rt.Services.Ki!.Ledger.Month(DateTime.UtcNow));
            Assert.Equal((call.Id, "claude-opus-5-5", 1L, 1000L, 10L, (decimal?)0.0042m), booked);

            // Meldung des Anbieters (z. B. Ablehnung) als Fehler – geantwortet hat er: gebucht
            probe.Gate = null;
            probe.Reply = "Der Schlüssel für Claude wurde abgelehnt.";
            Click(d.TestButton);
            Pump.Until(() => d.TestResult.Text == "Der Schlüssel für Claude wurde abgelehnt.");
            Assert.Contains("error", d.TestResult.Classes);
            Assert.Equal(2L, Assert.Single(rt.Services.Ki!.Ledger.Month(DateTime.UtcNow)).Requests);

            // rohe Ausnahme (Schutz der Ablage, Datei, SDK): verständliche Meldung ohne den Schlüssel, der Dialog bleibt bedienbar; ohne
            // Antwort nichts gebucht
            probe.Reply = null;
            probe.Throw = new CryptographicException("Schutz kaputt bei " + Secret);
            Click(d.TestButton);
            Pump.Until(() => d.TestResult.Text?.StartsWith("Der Verbindungstest ist gescheitert", StringComparison.Ordinal) == true);
            Assert.DoesNotContain(Secret, d.TestResult.Text);
            Assert.Contains("error", d.TestResult.Classes);
            Assert.True(d.TestButton.IsEnabled);
            Assert.Equal(2L, Assert.Single(rt.Services.Ki!.Ledger.Month(DateTime.UtcNow)).Requests);

            // OpenAI-kompatibel und lokal: Adresse und Modell aus dem Formular, ohne Schlüssel
            probe.Throw = null;
            d.KindBox.SelectedIndex = 1;
            d.NameBox.Text = "Ollama";
            d.UrlBox.Text = "http://localhost:11434/v1";
            d.ModelBox.Text = "llama3";
            d.LocalBox.IsChecked = true;
            d.KeyBox.Text = "";
            Click(d.TestButton);
            Pump.Until(() => probe.Calls.Count == 4 && d.TestResult.Text == "Verbindung in Ordnung.");
            var local = probe.Calls.Last();
            Assert.Equal(("http://localhost:11434/v1", "llama3", (string?)null), (local.Url, local.Model, local.Key));
            Assert.All(probe.Calls, c => Assert.False(c.OnUiThread));
            Assert.Equal(("llama3", 1L, (decimal?)null), rt.Services.Ki!.Ledger.Month(DateTime.UtcNow).Where(e => e.Provider == local.Id)
                .Select(e => (e.Model, e.Requests, e.Cost)).Single());                // lokal: nur Tokens

            // Abbrechen: nichts übernommen, nichts gespeichert
            Press(dw, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !AnyDialog(w));
            Assert.Empty(rt.Services.Ki!.Settings.Providers);
            Assert.False(File.Exists(Path.Combine(env.SettingsDir, KiSettings.FileName)));
            Assert.False(platform.Memory.UsedOnUiThread);
            w.Close();
        }

        // ---- Funktionen, Limit, Verbrauch ----

        [AvaloniaFact]
        public void Routes_PerFeature_Saved()
        {
            using var env = new TestEnv();
            var platform = new FakePlatform();
            SeedClaude(env, platform);                                         // Anbieter, noch keine Funktion
            var (w, rt) = Open(env, platform);
            Assert.False(w.Ki.IsAvailable(KiFeature.Pattern));
            var s = OpenSettings(w);
            Assert.Contains("kiRoutes", s.VisibleOptions);
            Assert.Equal(Enum.GetValues<KiFeature>(), s.KiRouteRows.Select(r => r.Feature));
            var pattern = s.KiRouteRows.Single(r => r.Feature == KiFeature.Pattern);
            Assert.Equal(new[] { "(aus)", "Claude" }, pattern.Provider.Items.Cast<object>().Select(o => o.ToString()));
            Assert.Equal(0, pattern.Provider.SelectedIndex);

            // Anbieter, Modell und „jedes Mal fragen“ je Funktion – gespeichert und erst danach übernommen
            pattern.Provider.SelectedIndex = 1;
            Assert.Equal("claude-opus-5-5", pattern.Model.PlaceholderText);    // Vorgabe des Anbieters
            pattern.Model.Text = "claude-sonnet-5-5";
            pattern.AskEveryTime.IsChecked = true;
            Pump.Until(() => SavedKi(env).Routes.TryGetValue(KiFeature.Pattern, out KiRoute? r)
                && r is { ProviderId: "claude", Model: "claude-sonnet-5-5", AskEveryTime: true });
            Pump.Until(() => rt.Services.Ki!.Settings.Routes.TryGetValue(KiFeature.Pattern, out KiRoute? r) && r.AskEveryTime);
            Pump.Until(() => w.Ki.IsAvailable(KiFeature.Pattern));
            Assert.False(w.Ki.IsAvailable(KiFeature.Palette));
            Assert.False(SavedKi(env).Routes.TryGetValue(KiFeature.Palette, out KiRoute? palette) && palette.ProviderId.Length > 0);

            // Monatslimit: Betrag in USD; Ungültiges wird nicht übernommen; leer = kein Limit
            s.KiLimitBox.Text = "12,5";
            Pump.Until(() => SavedKi(env).MonthlyLimitUsd == 12.5m && rt.Services.Ki!.Settings.MonthlyLimitUsd == 12.5m);
            Assert.False(s.KiLimitProblem.IsVisible);
            s.KiLimitBox.Text = "zwölf";
            Pump.Until(() => s.KiLimitProblem.IsVisible);
            Assert.Equal(12.5m, rt.Services.Ki!.Settings.MonthlyLimitUsd);
            s.KiLimitBox.Text = "";
            Pump.Until(() => SavedKi(env).MonthlyLimitUsd == null && rt.Services.Ki!.Settings.MonthlyLimitUsd == null);
            Assert.False(s.KiLimitProblem.IsVisible);

            // gemerkte Zustimmung je Funktion zurücknehmen
            rt.Services.Ki!.Gate.Confirm(new KiConsent(KiFeature.Pattern, "claude", KiData.Names, DateTime.UtcNow, null));
            Assert.Contains("Pattern", File.ReadAllText(ConsentPath(env)));
            Click(pattern.Revoke);
            // erst die Rückmeldung des Zurücknehmens (Erfolg oder Fehler, läuft im Hintergrund), dann die Datei: scheitert es, steht der Grund im Text
            Pump.Until(() => MessageOf(w).Contains("zurückgenommen", StringComparison.Ordinal) || MessageIsError(w));
            Assert.False(MessageIsError(w), MessageOf(w));
            Pump.Until(() => env.PeekText(KiGate.ConsentFile) is { Length: > 0 } t && !t.Contains("Pattern", StringComparison.Ordinal));

            // Funktion aus: nicht mehr verfügbar
            pattern.Provider.SelectedIndex = 0;
            Pump.Until(() => !w.Ki.IsAvailable(KiFeature.Pattern));
            Pump.Until(() => SavedKi(env).Routes.TryGetValue(KiFeature.Pattern, out KiRoute? r) && r.ProviderId == "");
            Assert.False(platform.Memory.UsedOnUiThread);
            w.Close();
        }

        [AvaloniaFact]
        public void Usage_ShowsMonthAndCosts()
        {
            using var env = new TestEnv();
            var platform = new FakePlatform();
            var ki = new KiSettings();
            ki.Providers.Add(new KiProviderConfig { Id = "claude", Name = "Claude", Kind = KiProviderKind.Anthropic });
            ki.Providers.Add(new KiProviderConfig
            {
                Id = "ollama", Name = "Ollama", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = "http://localhost:11434/v1", IsLocal = true, DefaultModel = "llama3",
            });
            env.Store.Save(KiSettings.FileName, ki);
            var ledger = new KiUsageLedger(env.SettingsDir);
            ledger.Add("claude", "claude-opus-5-5", new KiUsage(1_000_000, 100_000, 0), 6m);
            ledger.Add("claude", "claude-opus-5-5", new KiUsage(1_000_000, 100_000, 0), 6m);
            ledger.Add("ollama", "llama3", new KiUsage(500, 50, 0), null);            // ohne Preis: nur Tokens
            ledger.Add("weg", "gpt-x", new KiUsage(10, 1, 0), 0.5m);                   // Anbieter inzwischen entfernt: seine Id

            var (w, _) = Open(env, platform);
            var s = OpenSettings(w);
            Pump.Until(() => s.KiUsageRows.Count == 4);
            CultureInfo c = FileColumns.Culture;
            static string N(long v) => v.ToString("N0", FileColumns.Culture);
            Assert.Equal(new[] { "Claude", "claude-opus-5-5", "2", N(2_000_000), N(200_000), 12m.ToString("N2", c) }, s.KiUsageRows[0]);
            Assert.Equal(new[] { "Ollama", "llama3", "1", "500", "50", "–" }, s.KiUsageRows[1]);
            Assert.Equal(new[] { "weg", "gpt-x", "1", "10", "1", 0.5m.ToString("N2", c) }, s.KiUsageRows[2]);
            Assert.Equal(new[] { "Summe", "", "4", N(2_000_510), N(200_051), 12.5m.ToString("N2", c) }, s.KiUsageRows[3]);
            Assert.Contains(DateTime.UtcNow.ToString("MMMM yyyy", c), s.KiUsageInfo.Text);
            Assert.True(s.KiUsageNote.IsVisible);                              // Hinweis: Modelle ohne Preis zählen nur Tokens
            w.Close();
        }

        // ---- Rückfrage vor dem Senden ----

        [AvaloniaFact]
        public void ConsentDialog_FirstSend_DontAskAgain_StoresConsent()
        {
            using var env = new TestEnv();
            var platform = new FakePlatform();
            SeedClaude(env, platform, KiFeature.Pattern, KiFeature.RenameByExample);
            var fake = new FakeKiProvider();
            var (w, rt) = Open(env, platform, (_, _) => fake);
            var ct = TestContext.Current.CancellationToken;
            Assert.True(w.Ki.IsAvailable(KiFeature.Pattern));

            // erst fragen: welche Datenarten an welchen Anbieter gehen
            fake.Reply("""{"pattern":"*.pdf"}""");
            Task<KiResult?> first = w.Ki.SendAsync(Request(), ct);
            var (dw, d) = WaitForDialog<KiConsentDialog>(w);
            Assert.Empty(fake.Calls);
            Assert.Equal(rt.Services.Ki!.DescribeSend(KiFeature.Pattern, KiData.Names | KiData.Sentence), d.MessageBlock.Text);
            Assert.Contains("Claude", d.MessageBlock.Text);
            Assert.Contains("Dateinamen", d.MessageBlock.Text);
            Assert.Contains("eingegebener Satz", d.MessageBlock.Text);
            Assert.Contains(KiUi.FeatureName(KiFeature.Pattern), d.FeatureBlock.Text);
            Assert.False(d.LimitBlock.IsVisible);
            Assert.True(d.DontAskBox.IsVisible);

            // „Für diese Funktion nicht mehr fragen“ (Alt+N), Senden (Alt+S)
            Pump.Until(() => d.AcceptsInput);
            Press(dw, Key.N, PhysicalKey.N, RawInputModifiers.Alt, "n");
            Pump.Until(() => d.DontAskBox.IsChecked == true);
            Press(dw, Key.S, PhysicalKey.S, RawInputModifiers.Alt, "s");
            Pump.Until(() => first.IsCompleted);
            Assert.Equal("*.pdf", first.Result!.Json!.Value.GetProperty("pattern").GetString());
            Assert.Single(fake.Calls);
            Pump.Until(() => !AnyDialog(w));
            var consent = Assert.Single(env.Peek<List<KiConsent>>(KiGate.ConsentFile));
            Assert.Equal((KiFeature.Pattern, "claude", KiData.Names | KiData.Sentence, (string?)null),
                (consent.Feature, consent.ProviderId, consent.Sends, consent.JobId));

            // dieselbe Funktion wieder: ohne Rückfrage gesendet
            fake.Reply("""{"pattern":"*.docx"}""");
            Task<KiResult?> second = w.Ki.SendAsync(Request(), ct);
            Pump.Until(() => second.IsCompleted);
            Assert.NotNull(second.Result);
            Assert.False(AnyDialog(w));
            Assert.Equal(2, fake.Calls.Count);

            // andere Funktion, nur „Senden“: einmal gesendet, nichts gemerkt – beim nächsten Mal wird wieder gefragt
            fake.Reply("{}").Reply("{}");
            Task<KiResult?> third = w.Ki.SendAsync(Request(KiFeature.RenameByExample, KiData.Names), ct);
            (dw, d) = WaitForDialog<KiConsentDialog>(w);
            Pump.Until(() => d.AcceptsInput);
            Click(d.SendButton);
            Pump.Until(() => third.IsCompleted);
            Assert.NotNull(third.Result);
            Task<KiResult?> fourth = w.Ki.SendAsync(Request(KiFeature.RenameByExample, KiData.Names), ct);
            (dw, d) = WaitForDialog<KiConsentDialog>(w);
            Pump.Until(() => d.AcceptsInput);
            Click(d.SendButton);
            Pump.Until(() => fourth.IsCompleted);
            Assert.Equal(4, fake.Calls.Count);
            Assert.Single(env.Peek<List<KiConsent>>(KiGate.ConsentFile));
            Assert.False(platform.Memory.UsedOnUiThread);
            w.Close();
        }

        [AvaloniaFact]
        public void ConsentDialog_DefaultCancel()
        {
            using var env = new TestEnv();
            var platform = new FakePlatform();
            SeedClaude(env, platform, KiFeature.Pattern);
            var fake = new FakeKiProvider();
            var (w, _) = Open(env, platform, (_, _) => fake);
            var ct = TestContext.Current.CancellationToken;

            Task<KiResult?> t = w.Ki.SendAsync(Request(), ct);
            var (dw, d) = WaitForDialog<KiConsentDialog>(w);
            Assert.Equal(Overlay.PromptInputGuard, d.Guard);
            Assert.True(d.CancelButton.IsDefault);
            Assert.False(d.SendButton.IsDefault);
            Pump.Until(() => d.CancelButton.IsFocused);
            // Enter gleich nach dem Erscheinen zählt nicht (Eingabesperre wie bei anderen Rückfragen)
            Assert.False(d.AcceptsInput);
            Press(dw, Key.Enter, PhysicalKey.Enter);
            Assert.False(t.IsCompleted);
            Assert.True(dw.IsVisible);
            // danach: Enter = Abbrechen – nichts gesendet, nichts gemerkt
            Pump.Until(() => d.AcceptsInput);
            Press(dw, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => t.IsCompleted);
            Assert.Null(t.Result);
            Pump.Until(() => !AnyDialog(w));

            // Enter auf dem angekreuzten Kästchen: Standardknopf, also auch Abbrechen
            t = w.Ki.SendAsync(Request(), ct);
            (dw, d) = WaitForDialog<KiConsentDialog>(w);
            Pump.Until(() => d.AcceptsInput);
            d.DontAskBox.Focus();
            Pump.Until(() => d.DontAskBox.IsFocused);
            Press(dw, Key.Space, PhysicalKey.Space);
            Pump.Until(() => d.DontAskBox.IsChecked == true);
            Press(dw, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => t.IsCompleted);
            Assert.Null(t.Result);

            // Esc und Schließen des Fensters: ebenso
            t = w.Ki.SendAsync(Request(), ct);
            (dw, d) = WaitForDialog<KiConsentDialog>(w);
            Pump.Until(() => d.AcceptsInput);
            Press(dw, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => t.IsCompleted);
            Assert.Null(t.Result);
            t = w.Ki.SendAsync(Request(), ct);
            (dw, _) = WaitForDialog<KiConsentDialog>(w);
            dw.Close();
            Pump.Until(() => t.IsCompleted);
            Assert.Null(t.Result);

            Assert.Empty(fake.Calls);
            Assert.False(File.Exists(ConsentPath(env)));
            w.Close();
        }

        [AvaloniaFact]
        public void ConsentDialog_LimitReached_ShowsDescriptionAndLimit_AskEveryTimeHidesCheckbox()
        {
            using var env = new TestEnv();
            var platform = new FakePlatform();
            var ki = new KiSettings { MonthlyLimitUsd = 10m };
            ki.Providers.Add(new KiProviderConfig { Id = "claude", Name = "Claude", Kind = KiProviderKind.Anthropic });
            ki.Routes[KiFeature.Pattern] = new KiRoute { ProviderId = "claude", AskEveryTime = true };
            env.Store.Save(KiSettings.FileName, ki);
            platform.Memory.Seed(KiService.KeyName("claude"), Secret);
            new KiUsageLedger(env.SettingsDir).Add("claude", "claude-opus-5-5", new KiUsage(0, 0, 0), 12.5m);
            var fake = new FakeKiProvider();
            var (w, rt) = Open(env, platform, (_, _) => fake);

            fake.Reply("{}");
            Task<KiResult?> t = w.Ki.SendAsync(Request(), TestContext.Current.CancellationToken);
            var (_, d) = WaitForDialog<KiConsentDialog>(w);
            Assert.Equal(rt.Services.Ki!.DescribeSend(KiFeature.Pattern, KiData.Names | KiData.Sentence), d.MessageBlock.Text);
            Assert.True(d.LimitBlock.IsVisible);
            Assert.Equal(L.F("Limit erreicht: {0} USD von {1} USD – trotzdem senden?", 12.5m.ToString("N2", FileColumns.Culture), 10m.ToString("N2", FileColumns.Culture)),
                d.LimitBlock.Text);
            Assert.False(d.DontAskBox.IsVisible);                              // „jedes Mal fragen“: nichts zu merken
            Pump.Until(() => d.AcceptsInput);
            Click(d.SendButton);
            Pump.Until(() => t.IsCompleted);
            Assert.NotNull(t.Result);
            Assert.Single(fake.Calls);
            Assert.False(File.Exists(ConsentPath(env)));
            w.Close();
        }

        // ---- Sendeweg der Oberfläche ----

        [AvaloniaFact]
        public void Send_WaitHint_Cancel_Errors_Refusal()
        {
            using var env = new TestEnv();
            var platform = new FakePlatform();
            SeedClaude(env, platform, KiFeature.Pattern);
            var fake = new FakeKiProvider();
            var (w, rt) = Open(env, platform, (_, _) => fake);
            rt.Services.Ki!.Gate.Confirm(new KiConsent(KiFeature.Pattern, "claude", KiData.Names | KiData.Sentence, DateTime.UtcNow, null));
            var ct = TestContext.Current.CancellationToken;

            // Wartehinweis, solange die KI arbeitet; abbrechbar – dann nichts gebucht und kein Hinweis mehr
            var never = new TaskCompletionSource();
            fake.WaitBefore = never.Task;                                      // die Anfrage wartet, bis abgebrochen wird (keine Antwort nötig)
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                Task<KiResult?> t = w.Ki.SendAsync(Request(), cts.Token);
                Pump.Until(() => fake.Calls.Count == 1);
                Pump.Until(() => MessageOf(w) == "Warte auf die KI …");
                cts.Cancel();
                Pump.Until(() => t.IsCompleted);
                Assert.Null(t.Result);
            }
            Pump.Until(() => !w.FindControl<Border>("MessageBar")!.IsVisible || MessageOf(w) != "Warte auf die KI …");
            Assert.Empty(rt.Services.Ki.Ledger.Month(DateTime.UtcNow));

            // Netz- oder Anmeldefehler: Meldung als Fehler, kein Ergebnis
            fake.WaitBefore = null;
            fake.Fail(new HttpRequestException("Keine Verbindung zu Claude – bitte die Netzverbindung prüfen."));
            Task<KiResult?> failed = w.Ki.SendAsync(Request(), ct);
            Pump.Until(() => failed.IsCompleted);
            Assert.Null(failed.Result);
            Assert.Equal("Keine Verbindung zu Claude – bitte die Netzverbindung prüfen.", MessageOf(w));
            Assert.True(MessageIsError(w));

            // Ablehnung: Meldung, kein Ergebnis
            fake.Refuse("Die KI hat die Anfrage abgelehnt.");
            Task<KiResult?> refused = w.Ki.SendAsync(Request(), ct);
            Pump.Until(() => refused.IsCompleted);
            Assert.Null(refused.Result);
            Assert.Equal("Die KI hat die Anfrage abgelehnt.", MessageOf(w));
            Assert.True(MessageIsError(w));

            // Datei- oder Sperrfehler (z. B. Verbrauchszähler): die übersetzte Meldung kommt durch
            fake.Fail(new IOException("Die Sperrdatei des Verbrauchszählers ist belegt."));
            Task<KiResult?> io = w.Ki.SendAsync(Request(), ct);
            Pump.Until(() => io.IsCompleted);
            Assert.Null(io.Result);
            Assert.Equal("Die KI-Anfrage ist gescheitert: Die Sperrdatei des Verbrauchszählers ist belegt.", MessageOf(w));
            // unbekannte Art: nur die Art des Fehlers (nie ein Text, der etwas Geheimes enthalten könnte)
            fake.Fail(new InvalidOperationException("intern " + Secret));
            Task<KiResult?> other = w.Ki.SendAsync(Request(), ct);
            Pump.Until(() => other.IsCompleted);
            Assert.Equal("Die KI-Anfrage ist gescheitert: InvalidOperationException", MessageOf(w));
            Assert.False(platform.Memory.UsedOnUiThread);
            w.Close();
        }

        /// <summary>Kann die Zustimmung nicht gespeichert werden (Einstellungsort nicht beschreibbar), gibt es kein „nicht mehr fragen“.</summary>
        [AvaloniaFact]
        public void ConsentDialog_NotWritable_NoRememberCheckbox()
        {
            using var env = new TestEnv();
            var platform = new FakePlatform();
            SeedClaude(env, platform, KiFeature.Pattern);
            var fake = new FakeKiProvider();
            var (w, _) = Open(env, platform, (_, _) => fake, readOnly: true);

            fake.Reply("{}");
            Task<KiResult?> t = w.Ki.SendAsync(Request(), TestContext.Current.CancellationToken);
            var (_, d) = WaitForDialog<KiConsentDialog>(w);
            Assert.False(d.DontAskBox.IsVisible);
            Pump.Until(() => d.AcceptsInput);
            Click(d.SendButton);
            Pump.Until(() => t.IsCompleted);
            Assert.NotNull(t.Result);
            Assert.False(File.Exists(ConsentPath(env)));
            w.Close();
        }

        /// <summary>
        /// „Lokal“ nur mit einer Adresse in diesem Rechner oder im eigenen Netz: sonst ist das Kästchen nicht setzbar (und wird bei einer
        /// entfernten Adresse wieder abgewählt), mit Hinweis. Sonst sagte die Rückfrage „bleibt im eigenen Rechner bzw. Netz“, und das Limit griffe nicht.
        /// </summary>
        [AvaloniaFact]
        public void ProviderDialog_LocalOnlyWithLocalAddress()
        {
            using var env = new TestEnv();
            var platform = new FakePlatform();
            var (w, rt) = Open(env, platform);
            var s = OpenSettings(w);
            Click(s.KiAddButton);
            var (_, d) = WaitForDialog<KiProviderDialog>(w);
            Assert.False(d.LocalBox.IsEnabled);                                // Anthropic: nie lokal
            d.KindBox.SelectedIndex = 1;
            d.NameBox.Text = "Server";
            d.ModelBox.Text = "llama3";

            SetText(d.UrlBox, "https://api.example.com/v1");
            Assert.False(d.LocalBox.IsEnabled);
            Assert.True(d.LocalHint.IsVisible);
            d.LocalBox.IsChecked = true;                                       // auch von außen gesetzt: gilt nicht
            Assert.NotEqual(true, d.LocalBox.IsChecked);

            foreach (string local in new[] { "http://localhost:11434/v1", "http://192.168.178.20:1234/v1", "http://kiste.local:11434/v1" })
            {
                SetText(d.UrlBox, local);
                Assert.True(d.LocalBox.IsEnabled, local);
                Assert.False(d.LocalHint.IsVisible, local);
            }
            d.LocalBox.IsChecked = true;
            SetText(d.UrlBox, "http://203.0.113.7/v1");                        // wieder entfernt: abgewählt
            Assert.NotEqual(true, d.LocalBox.IsChecked);
            Assert.False(d.LocalBox.IsEnabled);
            Click(d.OkButton);
            Pump.Until(() => rt.Services.Ki!.Settings.Providers.Count == 1);
            Assert.False(rt.Services.Ki!.Settings.Providers[0].IsLocal);
            w.Close();
        }

        /// <summary>
        /// http:// an eine Adresse außerhalb des eigenen Rechners bzw. Netzes: Warnhinweis, Schlüssel und Inhalte wären unterwegs lesbar (bei
        /// jeder Art). https:// oder eine lokale Adresse: kein Hinweis. Übernehmen bleibt möglich.
        /// </summary>
        [AvaloniaFact]
        public void ProviderDialog_HttpToRemoteAddress_Warns()
        {
            using var env = new TestEnv();
            var platform = new FakePlatform();
            var (w, _) = Open(env, platform);
            var s = OpenSettings(w);
            Click(s.KiAddButton);
            var (_, d) = WaitForDialog<KiProviderDialog>(w);
            Assert.False(d.HttpWarning.IsVisible);
            d.KindBox.SelectedIndex = 1;
            d.ModelBox.Text = "llama3";

            foreach (string remote in new[] { "http://203.0.113.7/v1", "http://api.example.com/v1", "HTTP://8.8.8.8:8080/v1" })
            {
                SetText(d.UrlBox, remote);
                Assert.True(d.HttpWarning.IsVisible, remote);
                Assert.True(d.OkButton.IsEnabled, remote);
            }
            Assert.Equal("Unverschlüsselt (http://) an eine Adresse außerhalb des eigenen Netzes – Schlüssel und Inhalte wären unterwegs lesbar.",
                d.HttpWarning.Text);
            foreach (string fine in new[] { "https://api.example.com/v1", "http://localhost:11434/v1", "http://192.168.178.20:1234/v1",
                         "http://kiste.local:11434/v1", "http://[::1]:11434/v1", "" })
            {
                SetText(d.UrlBox, fine);
                Assert.False(d.HttpWarning.IsVisible, fine);
            }
            d.KindBox.SelectedIndex = 0;                                       // auch bei Anthropic
            SetText(d.UrlBox, "http://203.0.113.7");
            Assert.True(d.HttpWarning.IsVisible);
            w.Close();
        }

        /// <summary>
        /// Scheitert das Speichern, zeigt das Fenster trotzdem den zuletzt bearbeiteten Stand (auch nach Schließen und Öffnen), und alles, was
        /// einschränkt – Funktion aus, „jedes Mal fragen“, ein niedrigeres Limit –, gilt sofort: eine gespeicherte Zustimmung sendet dann nicht
        /// mehr ohne die erwartete Rückfrage. Lockerungen (anderes Modell) gelten erst nach dem Speichern.
        /// </summary>
        [AvaloniaFact]
        public void SaveFails_RestrictionsApplyAtOnce_WindowKeepsEdits()
        {
            using var env = new TestEnv();
            var platform = new FakePlatform();
            SeedClaude(env, platform, KiFeature.Pattern, KiFeature.Palette);
            var fake = new FakeKiProvider();
            var (w, rt) = Open(env, platform, (_, _) => fake);
            KiService ki = rt.Services.Ki!;
            ki.Gate.Confirm(new KiConsent(KiFeature.Pattern, "claude", KiData.Names | KiData.Sentence, DateTime.UtcNow, null));
            var ct = TestContext.Current.CancellationToken;
            var s = OpenSettings(w);
            var pattern = s.KiRouteRows.Single(r => r.Feature == KiFeature.Pattern);
            var palette = s.KiRouteRows.Single(r => r.Feature == KiFeature.Palette);

            // die Zwischendatei des Speicherns ist gesperrt: Speichern scheitert
            using (new FileStream(Path.Combine(env.SettingsDir, KiSettings.FileName + ".tmp"), FileMode.Create, FileAccess.Write, FileShare.None))
            {
                pattern.AskEveryTime.IsChecked = true;
                Pump.Until(() => MessageOf(w).StartsWith("Die KI-Einstellungen konnten nicht gespeichert werden", StringComparison.Ordinal));
                Assert.True(ki.Settings.Routes[KiFeature.Pattern].AskEveryTime);   // gilt trotzdem
                palette.Provider.SelectedIndex = 0;                                  // aus
                Assert.Equal("", ki.Settings.Routes[KiFeature.Palette].ProviderId);
                Pump.Until(() => !w.Ki.IsAvailable(KiFeature.Palette));
                s.KiLimitBox.Text = "5";
                Pump.Until(() => ki.Settings.MonthlyLimitUsd == 5m);
                pattern.Model.Text = "claude-sonnet-5-5";                            // Lockerung: wartet aufs Speichern
                Pump.Until(() => rt.Saver.Pending == 0);
                Assert.Equal("", ki.Settings.Routes[KiFeature.Pattern].Model);

                // trotz gespeicherter Zustimmung: erst die Rückfrage („jedes Mal fragen“ gilt schon)
                Task<KiResult?> t = w.Ki.SendAsync(Request(), ct);
                var (_, d) = WaitForDialog<KiConsentDialog>(w);
                Pump.Until(() => d.AcceptsInput);
                Click(d.CancelButton);
                Pump.Until(() => t.IsCompleted);
                Assert.Null(t.Result);
                Assert.Empty(fake.Calls);

                // schließen und wieder öffnen: das Fenster zeigt den bearbeiteten Stand, nicht den geltenden
                Press(w, Key.Escape, PhysicalKey.Escape);
                Pump.Until(() => Overlays(w).Current == null);
                s = OpenSettings(w);
                pattern = s.KiRouteRows.Single(r => r.Feature == KiFeature.Pattern);
                palette = s.KiRouteRows.Single(r => r.Feature == KiFeature.Palette);
                Assert.Equal(true, pattern.AskEveryTime.IsChecked);
                Assert.Equal("claude-sonnet-5-5", pattern.Model.Text);
                Assert.Equal(0, palette.Provider.SelectedIndex);
                Assert.Equal("5", s.KiLimitBox.Text);
            }

            // Speichern geht wieder: der nächste Stand wird gespeichert und gilt ganz (auch die Lockerung)
            pattern.AskEveryTime.IsChecked = false;
            Pump.Until(() => SavedKi(env).Routes.GetValueOrDefault(KiFeature.Pattern) is { Model: "claude-sonnet-5-5", AskEveryTime: false });
            Pump.Until(() => ki.Settings.Routes[KiFeature.Pattern] is { Model: "claude-sonnet-5-5", AskEveryTime: false });
            Assert.Equal(5m, ki.Settings.MonthlyLimitUsd);
            Assert.Equal("", ki.Settings.Routes[KiFeature.Palette].ProviderId);
            w.Close();
        }

        [AvaloniaFact]
        public void NoProvider_NoKiEntriesVisible()
        {
            using var env = new TestEnv();
            var platform = new FakePlatform();
            var fake = new FakeKiProvider();
            var (w, rt) = Open(env, platform, (_, _) => fake);
            Assert.All(Enum.GetValues<KiFeature>(), f => Assert.False(w.Ki.IsAvailable(f)));

            // Palette: kein KI-Eintrag
            w.Execute("app.palette");
            CommandPalette? palette = null;
            Pump.Until(() => (palette = Overlays(w).Current as CommandPalette) != null);
            Assert.DoesNotContain(palette!.Items, i => i.Id.StartsWith("ki.", StringComparison.Ordinal) || i.Category == "KI");
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => Overlays(w).Current == null);

            // der Sendeweg sagt, was fehlt, fragt nichts und sendet nichts
            Task<KiResult?> t = w.Ki.SendAsync(Request(), TestContext.Current.CancellationToken);
            Pump.Until(() => t.IsCompleted);
            Assert.Null(t.Result);
            Assert.False(AnyDialog(w));
            Assert.Empty(fake.Calls);
            Assert.Equal("Für diese Funktion ist kein KI-Anbieter eingerichtet.", MessageOf(w));

            // Einstellungen: Gruppe „KI“ mit Hinweis, ohne Funktionszeilen
            var s = OpenSettings(w);
            Assert.True(s.KiNoProvider.IsVisible);
            Assert.DoesNotContain("kiRoutes", s.VisibleOptions);

            // lokalen Anbieter einrichten und die Palette darauf leiten: sofort verfügbar (ohne Neustart); entfernt: wieder weg
            Click(s.KiAddButton);
            var (_, d) = WaitForDialog<KiProviderDialog>(w);
            d.KindBox.SelectedIndex = 1;
            d.NameBox.Text = "Ollama";
            d.UrlBox.Text = "http://localhost:11434/v1";
            d.ModelBox.Text = "llama3";
            d.LocalBox.IsChecked = true;
            Click(d.OkButton);
            Pump.Until(() => s.VisibleOptions.Contains("kiRoutes"));
            Assert.Contains("lokal – bleibt im eigenen Rechner bzw. Netz", s.KiProviderTexts.Single());
            s.KiRouteRows.Single(r => r.Feature == KiFeature.Palette).Provider.SelectedIndex = 1;
            Pump.Until(() => w.Ki.IsAvailable(KiFeature.Palette));
            Assert.False(w.Ki.IsAvailable(KiFeature.Pattern));
            s.KiProviderList.SelectedIndex = 0;
            Click(s.KiRemoveButton);
            Click(WaitForConfirm(w).FindControl<Button>("YesButton")!);
            Pump.Until(() => !w.Ki.IsAvailable(KiFeature.Palette));
            Pump.Until(() => !s.VisibleOptions.Contains("kiRoutes"));
            Assert.Empty(fake.Calls);
            w.Close();
        }
    }
}
