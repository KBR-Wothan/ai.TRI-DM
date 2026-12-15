using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Aitri.Resilienz;
using Aitri.Testing;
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
    /// KI-Aufräum-Hinweise im Prüffenster (Stand 6, Task 3): ausgelöst über „Weitere Prüfungen ▾“ oder den Befehl <c>check.kiHints</c>, gesendet
    /// nur über die gemeinsame KI-Oberfläche (Zustimmung, Meldungen) und nur Namen und Merkmale; die Hinweise erscheinen als Befunde
    /// „KI-Hinweis“ neben den übrigen. Ersatz-Anbieter, nie ein Netzaufruf; Schlüssel nur im Speicher.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class CheckHintsUiTests : IDisposable
    {
        const string Secret = "sk-ant-test-0123456789";
        const KiData Sends = KiData.Names | KiData.FileList;

        public CheckHintsUiTests() => L.Init("de");
        public void Dispose() => L.Init(L.Detect());

        // ---- Hilfen ----

        /// <summary>Ordner „aufr“: ein Angebot mit Kopie, ein Installer, ein alter Bericht und eine desktop.ini (Datenmüll, ein anderer Befund).</summary>
        static string Sample(TestEnv env)
        {
            string root = env.Folder("aufr");
            File.WriteAllText(Path.Combine(root, "Angebot.docx"), "angebot");
            File.WriteAllText(Path.Combine(root, "Angebot - Kopie.docx"), "angebot");
            File.WriteAllText(Path.Combine(root, "Setup.exe"), "setup-programm");
            File.WriteAllText(Path.Combine(root, "Bericht alt.pdf"), "bericht");
            File.WriteAllText(Path.Combine(env.Folder(Path.Combine("aufr", "eins")), "desktop.ini"), "[x]");
            return root;
        }

        /// <summary>Startet ai.TRI (mit oder ohne Anbieter für die Hinweise, mit oder ohne gespeicherte Zustimmung), ohne das Prüffenster.</summary>
        static (MainWindow, AppRuntime) Start(TestEnv env, string folder, FakeKiProvider? fake, bool provider = true, bool consent = true)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            var platform = new FakePlatform();
            if (provider)
            {
                var s = new KiSettings();
                s.Providers.Add(new KiProviderConfig { Id = "claude", Name = "Claude", Kind = KiProviderKind.Anthropic });
                s.Routes[KiFeature.CleanupHints] = new KiRoute { ProviderId = "claude" };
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
            if (provider && consent) rt.Services.Ki!.Gate.Confirm(new KiConsent(KiFeature.CleanupHints, "claude", Sends, DateTime.UtcNow, null));
            return (w, rt);
        }

        /// <summary>Wie <see cref="Start"/>, dazu das Prüffenster für <paramref name="folder"/> mit fertigem Ergebnis.</summary>
        static (MainWindow, CheckWindow, AppRuntime) Open(TestEnv env, string folder, FakeKiProvider? fake, bool provider = true, bool consent = true)
        {
            var (w, rt) = Start(env, folder, fake, provider, consent);
            _ = w.Host.OpenCheckAsync(new[] { folder });
            CheckWindow? cw = null;
            Pump.Until(() => (cw = w.Host.CheckWindow) != null, 20000);
            Pump.Until(() => cw!.Result != null && !cw.Busy, 20000);
            return (w, cw!, rt);
        }

        /// <summary>Antwort der KI zu Dateien nach ihrem Namen (die id steht in der Anfrage).</summary>
        static FakeKiProvider Hints(FakeKiProvider fake, params (string Name, string Kind, string Reason)[] hints)
            => fake.Enqueue((req, model) =>
            {
                JsonArray files = JsonNode.Parse(Sent(req))!["files"]!.AsArray();
                var arr = new JsonArray();
                foreach (var (name, kind, reason) in hints)
                {
                    JsonNode f = files.First(x => x!["path"]!.GetValue<string>().EndsWith("/" + name, StringComparison.Ordinal))!;
                    arr.Add(new JsonObject { ["id"] = f["id"]!.GetValue<int>(), ["kind"] = kind, ["reason"] = reason });
                }
                using JsonDocument d = JsonDocument.Parse(new JsonObject { ["hints"] = arr }.ToJsonString());
                return new KiResult(d.RootElement.Clone(), new KiUsage(100, 20, 0), model, null);
            });

        static string Sent(KiRequest r) => string.Concat(r.Parts.OfType<KiText>().Select(t => t.Text));

        static void ClickItem(MenuItem item)
        {
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump.Until(() => true);
        }

        static void ClickButton(Button b)
        {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => true);
        }

        static void Press(TopLevel w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None, string? symbol = null)
        {
            w.KeyPress(key, mods, physical, symbol);
            w.KeyRelease(key, mods, physical, symbol);
            Pump.Until(() => true);
        }

        static void Settle()
        {
            for (int i = 0; i < 30; i++) Pump.Until(() => true);
        }

        /// <summary>Hinweise starten und warten, bis das Fenster wieder frei ist.</summary>
        static void RunHints(CheckWindow cw)
        {
            ClickItem(cw.HintsItem);
            Pump.Until(() => !cw.Busy, 20000);
            Settle();
        }

        static string[] Findings(CheckWindow cw) => cw.Result!.Recs.Select(r => r.Cat + "|" + r.Problem + "|" + r.FullPath + "|" + r.Detail).Order(StringComparer.Ordinal).ToArray();

        static string MessageOf(Window w) => w.FindControl<TextBlock>("MessageText")!.Text ?? "";

        // ---- Hinweise zeigen ----

        /// <summary>Drei Hinweise in der Antwort: drei Befunde „KI-Hinweis“ mit Art und Begründung, die übrigen Befunde bleiben; „In Dateien zeigen“ geht.</summary>
        [AvaloniaFact]
        public void Hints_Run_ShowsCategoryWithReasons()
        {
            using var env = new TestEnv();
            string root = Sample(env);
            var fake = Hints(new FakeKiProvider(),
                ("Angebot - Kopie.docx", "copy", "Gleich groß wie Angebot.docx."), ("Setup.exe", "installer", "Ein Installationsprogramm."),
                ("Bericht alt.pdf", "version", "Ältere Fassung."));
            var (w, cw, rt) = Open(env, root, fake);
            int before = cw.Result!.Recs.Count;
            Assert.Contains(cw.Result.Recs, r => r.Cat == C.Junk);

            Assert.True(cw.HintsItem.IsEnabled);
            Assert.Equal("KI-_Aufräum-Hinweise …", cw.HintsItem.Header);
            RunHints(cw);

            Assert.Single(fake.Calls);
            List<Rec> hints = cw.Result!.Recs.Where(r => r.Cat == C.KiHint).OrderBy(r => r.Name, StringComparer.Ordinal).ToList();
            Assert.Equal(3, hints.Count);
            Assert.Equal(before + 3, cw.Result.Recs.Count);
            Assert.Equal(new[] { "Angebot - Kopie.docx", "Bericht alt.pdf", "Setup.exe" }, hints.Select(h => h.Name));
            Assert.Equal(new[] { P.HintCopy, P.HintVersion, P.HintInstaller }, hints.Select(h => h.Problem));
            Assert.Equal("Gleich groß wie Angebot.docx.", hints[0].Detail);
            Assert.All(hints, h => Assert.Equal(root, h.Dir));
            Assert.All(hints, h => Assert.Equal(new FileInfo(h.FullPath).Length, h.Size));
            // die volle Änderungszeit (nicht nur das Datum): sonst gälte jeder Hinweis beim Bereinigen als geändert
            Assert.All(hints, h => Assert.Equal(new FileInfo(h.FullPath).LastWriteTimeUtc.ToFileTimeUtc(), h.WriteTime));
            Assert.All(hints, h => Assert.True(CleanupHints.StillValid(h)));
            // Statuszeile: Zahl der Hinweise aus so vielen Dateien (die desktop.ini zählt nicht)
            Assert.Contains("3 Hinweise aus 4 von 4 Dateien", cw.Status);
            Assert.DoesNotContain("verworfen", cw.Status);
            // die Kategorie steht im Filter und ist gewählt
            Assert.Contains(cw.CategoryBox.Items.Cast<string>(), s => s.StartsWith("KI-Hinweis (3)", StringComparison.Ordinal));
            Assert.All(cw.Shown, r => Assert.Equal(C.KiHint, r.Cat));

            // In Dateien zeigen
            int setup = cw.Shown.ToList().FindIndex(r => r.Name == "Setup.exe");
            cw.FindingList.SelectedIndex = setup;
            Pump.Until(() => true);
            ClickButton(cw.ShowButton);
            Pump.Until(() => rt.Ws.Active.Active.View.Current?.Entry.Name == "Setup.exe");
            Assert.Equal(root, rt.Ws.Active.Active.Path);
            cw.Close();
            w.Close();
        }

        /// <summary>Ein neuer Hinweislauf ersetzt die Hinweise des vorigen; die übrigen Befunde bleiben. Verworfene Antworten stehen im Status.</summary>
        [AvaloniaFact]
        public void Hints_Rerun_ReplacesPreviousHints_KeepsOtherFindings()
        {
            using var env = new TestEnv();
            string root = Sample(env);
            var fake = Hints(new FakeKiProvider(), ("Angebot - Kopie.docx", "copy", "Kopie."), ("Setup.exe", "installer", "Installer."));
            // zweiter Lauf: ein anderer Hinweis, dazu eine fremde id (verworfen)
            fake.Enqueue((req, model) =>
            {
                JsonArray files = JsonNode.Parse(Sent(req))!["files"]!.AsArray();
                int id = files.First(x => x!["path"]!.GetValue<string>().EndsWith("/Bericht alt.pdf", StringComparison.Ordinal))!["id"]!.GetValue<int>();
                using JsonDocument d = JsonDocument.Parse("{\"hints\":[{\"id\":" + id + ",\"kind\":\"version\",\"reason\":\"Alt.\"},{\"id\":999,\"kind\":\"copy\",\"reason\":\"fremd\"}]}");
                return new KiResult(d.RootElement.Clone(), new KiUsage(100, 20, 0), model, null);
            });
            var (w, cw, _) = Open(env, root, fake);
            string[] others = cw.Result!.Recs.Select(r => r.FullPath + "|" + r.Cat).Order(StringComparer.Ordinal).ToArray();
            Assert.NotEmpty(others);

            RunHints(cw);
            Assert.Equal(2, cw.Result!.Recs.Count(r => r.Cat == C.KiHint));

            // F5 liest neu ein: die Hinweise bleiben (erst ein neuer Hinweislauf ersetzt sie)
            Press(cw, Key.F5, PhysicalKey.F5);
            Pump.Until(() => !cw.Busy, 20000);
            Settle();
            Assert.Equal(2, cw.Result!.Recs.Count(r => r.Cat == C.KiHint));

            RunHints(cw);
            Assert.Equal(2, fake.Calls.Count);
            Assert.Equal(new[] { Path.Combine(root, "Bericht alt.pdf") }, cw.Result!.Recs.Where(r => r.Cat == C.KiHint).Select(r => r.FullPath));
            Assert.Equal(others, cw.Result.Recs.Where(r => r.Cat != C.KiHint).Select(r => r.FullPath + "|" + r.Cat).Order(StringComparer.Ordinal));
            Assert.Contains("1 Hinweise aus 4 von 4 Dateien", cw.Status);
            Assert.Contains("1 Antworten verworfen", cw.Status);

            // und auch nach einem weiteren Einlesen kommen die alten Hinweise nicht zurück
            Press(cw, Key.F5, PhysicalKey.F5);
            Pump.Until(() => !cw.Busy, 20000);
            Settle();
            Assert.Equal(new[] { Path.Combine(root, "Bericht alt.pdf") }, cw.Result!.Recs.Where(r => r.Cat == C.KiHint).Select(r => r.FullPath));
            cw.Close();
            w.Close();
        }

        // ---- Fehlerfälle (Review Focus 4) ----

        /// <summary>
        /// Ohne Anbieter ist der Menüpunkt gesperrt (mit Grund). Zustimmung abgelehnt, Ablehnung des Anbieters, Netzfehler, Antwort in falscher
        /// Form: Meldung, Befundliste unverändert, danach wieder bedienbar.
        /// </summary>
        [AvaloniaFact]
        public void Hints_NoProviderOrDeclinedOrFailure_NothingChanged()
        {
            using (var env = new TestEnv())
            {
                var (w, cw, _) = Open(env, Sample(env), null, provider: false);
                Assert.False(cw.HintsItem.IsEnabled);
                Assert.Equal("Für diese Funktion ist kein KI-Anbieter eingerichtet.", ToolTip.GetTip(cw.HintsItem));
                Assert.True(ToolTip.GetShowOnDisabled(cw.HintsItem));
                cw.Close();
                w.Close();
            }

            // Zustimmung abgelehnt
            using (var env = new TestEnv())
            {
                var fake = new FakeKiProvider();
                var (w, cw, _) = Open(env, Sample(env), fake, consent: false);
                string[] before = Findings(cw);
                ClickItem(cw.HintsItem);
                OverlayWindow? dw = null;
                Pump.Until(() => (dw = cw.OwnedWindows.OfType<OverlayWindow>().FirstOrDefault(x => x.IsVisible && x.Overlay is KiConsentDialog)) != null);
                Assert.DoesNotContain(w.OwnedWindows.OfType<OverlayWindow>(), x => x.IsVisible);   // modal zum Prüffenster, nicht zum Hauptfenster
                var consent = (KiConsentDialog)dw!.Overlay;
                Pump.Until(() => consent.AcceptsInput);
                Assert.True(cw.Busy);
                ClickButton(consent.CancelButton);
                Pump.Until(() => !cw.Busy, 20000);
                Settle();
                Assert.Empty(fake.Calls);
                Assert.Equal(before, Findings(cw));
                Assert.Contains("nichts geändert", cw.Status);
                Assert.True(cw.HintsItem.IsEnabled);
                Assert.True(cw.MoreButton.IsEnabled);
                cw.Close();
                w.Close();
            }

            // Ablehnung, Netzfehler, falsche Form
            var cases = new (Action<FakeKiProvider> Setup, string Expect)[]
            {
                (f => f.Refuse("Dazu gebe ich keine Hinweise."), "Dazu gebe ich keine Hinweise."),
                (f => f.Fail(new HttpRequestException("Netz weg")), ""),
                (f => f.Reply("{\"hints\":\"keine\"}"), ""),
                (f => f.Reply("{\"hints\":[],\"extra\":1}"), ""),
            };
            foreach (var (setup, expect) in cases)
            {
                using var env = new TestEnv();
                var fake = new FakeKiProvider();
                setup(fake);
                var (w, cw, _) = Open(env, Sample(env), fake);
                string[] before = Findings(cw);
                RunHints(cw);
                Assert.Single(fake.Calls);
                Assert.Equal(before, Findings(cw));
                Assert.Contains("nichts geändert", cw.Status);
                Assert.Contains(expect, cw.Status);
                Assert.True(cw.Status.Length > "Es wurde nichts geändert.".Length + 5, cw.Status);
                Assert.False(cw.Busy);
                Assert.True(cw.MoreButton.IsEnabled);
                cw.Close();
                w.Close();
            }
        }

        // ---- Wartezustand und Abbrechen ----

        /// <summary>Hängt die Abfrage der Auswahl (Netzlaufwerk), ist das Fenster beschäftigt; ein zweiter Start und F5 starten nichts.</summary>
        [AvaloniaFact]
        public void Hints_ProbeHangs_WindowBusyNoSecondStart()
        {
            using var env = new TestEnv();
            Func<string, bool> before = CheckWindow.DirExists;
            TimeSpan limit = CheckWindow.DirProbeLimit;
            var gate = new TaskCompletionSource();
            int calls = 0;
            try
            {
                var fake = Hints(new FakeKiProvider(), ("Setup.exe", "installer", "Installer."));
                var (w, cw, _) = Open(env, Sample(env), fake);
                CheckWindow.DirProbeLimit = TimeSpan.FromMinutes(1);
                CheckWindow.DirExists = p =>
                {
                    System.Threading.Interlocked.Increment(ref calls);
                    gate.Task.Wait();
                    return Directory.Exists(p);
                };

                ClickItem(cw.HintsItem);
                Pump.Until(() => System.Threading.Volatile.Read(ref calls) == 1);
                Assert.True(cw.Busy);
                Assert.False(cw.MoreButton.IsEnabled);
                Assert.False(cw.CleanButton.IsEnabled);

                ClickItem(cw.HintsItem);
                Press(cw, Key.F5, PhysicalKey.F5);
                Settle();
                Assert.Equal(1, System.Threading.Volatile.Read(ref calls));
                Assert.Empty(fake.Calls);

                gate.SetResult();
                Pump.Until(() => !cw.Busy, 20000);
                Settle();
                Assert.Single(fake.Calls);
                Assert.Equal(1, System.Threading.Volatile.Read(ref calls));
                Assert.Single(cw.Result!.Recs, r => r.Cat == C.KiHint);
                Assert.True(cw.MoreButton.IsEnabled);
                cw.Close();
                w.Close();
            }
            finally
            {
                gate.TrySetResult();
                CheckWindow.DirExists = before;
                CheckWindow.DirProbeLimit = limit;
            }
        }

        /// <summary>Esc während die KI antwortet: die Anfrage wird abgebrochen (CancellationToken), nichts ändert sich, das Fenster bleibt offen.</summary>
        [AvaloniaFact]
        public void Hints_CancelDuringRequest_NothingChanged()
        {
            using var env = new TestEnv();
            var wait = new TaskCompletionSource();
            var fake = Hints(new FakeKiProvider { WaitBefore = wait.Task }, ("Setup.exe", "installer", "Installer."));
            try
            {
                var (w, cw, _) = Open(env, Sample(env), fake);
                string[] before = Findings(cw);
                ClickItem(cw.HintsItem);
                Pump.Until(() => fake.Calls.Count == 1, 20000);
                Assert.True(cw.Busy);

                Press(cw, Key.Escape, PhysicalKey.Escape);
                Pump.Until(() => !cw.Busy, 20000);
                Settle();
                Assert.True(fake.Calls.Single().Token.IsCancellationRequested);
                Assert.True(cw.IsVisible);
                Assert.Equal(before, Findings(cw));
                Assert.Contains("Abgebrochen", cw.Status);
                Assert.Contains("nichts geändert", cw.Status);
                cw.Close();
                w.Close();
            }
            finally { wait.TrySetResult(); }
        }

        /// <summary>
        /// Esc im Prüffenster, während die Rückfrage vor dem Senden offen ist: die Rückfrage schließt als Abbrechen, nichts wird gesendet, das
        /// Fenster ist danach wieder bedienbar (nie ein Warten auf eine verdeckte Rückfrage).
        /// </summary>
        [AvaloniaFact]
        public void Hints_EscDuringConsent_NothingSent()
        {
            using var env = new TestEnv();
            var fake = Hints(new FakeKiProvider(), ("Setup.exe", "installer", "Installer."));
            var (w, cw, _) = Open(env, Sample(env), fake, consent: false);
            string[] before = Findings(cw);
            ClickItem(cw.HintsItem);
            OverlayWindow? dw = null;
            Pump.Until(() => (dw = cw.OwnedWindows.OfType<OverlayWindow>().FirstOrDefault(x => x.IsVisible && x.Overlay is KiConsentDialog)) != null);
            Pump.Until(() => ((KiConsentDialog)dw!.Overlay).AcceptsInput);

            Press(cw, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !cw.Busy, 20000);
            Settle();
            Assert.False(dw!.IsVisible);
            Assert.Empty(fake.Calls);
            Assert.True(cw.IsVisible);
            Assert.Equal(before, Findings(cw));
            Assert.Contains("nichts geändert", cw.Status);
            Assert.True(cw.MoreButton.IsEnabled);
            Assert.True(cw.HintsItem.IsEnabled);
            cw.Close();
            w.Close();
        }

        /// <summary>Was sich in der Auswahl nicht lesen lässt, fällt nicht still weg: die Statuszeile nennt es.</summary>
        [AvaloniaFact]
        public void Hints_UnreadableEntries_Named()
        {
            using var env = new TestEnv();
            string root = Sample(env);
            string gone = Path.Combine(env.Data, "fehlt");
            var fake = Hints(new FakeKiProvider(), ("Setup.exe", "installer", "Installer."));
            var (w, _) = Start(env, root, fake);
            _ = w.Host.OpenCheckAsync(new[] { root, gone });
            CheckWindow? cw = null;
            Pump.Until(() => (cw = w.Host.CheckWindow) != null, 20000);
            Pump.Until(() => cw!.Result != null && !cw.Busy, 20000);
            RunHints(cw!);
            Assert.Single(fake.Calls);
            Assert.Contains("1 Hinweise aus 4 von 4 Dateien", cw!.Status);
            // zählt auch einzelne unlesbare Dateien, nicht nur gewählte Einträge: der Text sagt nur „Einträge“
            Assert.Contains("1 Einträge nicht lesbar – nicht angesehen", cw.Status);
            cw.Close();
            w.Close();
        }

        // ---- Datenschutz ----

        /// <summary>Gesendet werden nur Namen und Merkmale: Pfade relativ zum Prüfordner, kein Laufwerksbuchstabe, kein Inhalt.</summary>
        [AvaloniaFact]
        public void Hints_SendsOnlyNamesAndMeta()
        {
            using var env = new TestEnv();
            string root = Sample(env);
            var fake = Hints(new FakeKiProvider());
            var (w, cw, _) = Open(env, root, fake);
            RunHints(cw);

            KiRequest r = fake.Calls.Single().Request;
            Assert.Equal(KiFeature.CleanupHints, r.Feature);
            Assert.Equal(Sends, r.Sends);
            string text = Sent(r);
            Assert.DoesNotMatch(@"[A-Za-z]:[\\/]", text);
            Assert.DoesNotContain(Path.GetTempPath().TrimEnd('\\'), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(env.Data, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("setup-programm", text);   // kein Inhalt
            Assert.DoesNotContain("desktop.ini", text);      // Datenmüll der festen Regel geht nicht mit
            Assert.Contains("\"path\":\"aufr/Setup.exe\"", text);
            Assert.Contains("\"path\":\"aufr/Angebot - Kopie.docx\"", text);
            Assert.Contains(DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)[..4], text);
            Assert.Contains("0 Hinweise aus 4 von 4 Dateien", cw.Status);
            cw.Close();
            w.Close();
        }

        // ---- Befehl ----

        /// <summary><c>check.kiHints</c> aus der Palette: öffnet das Prüffenster für die Auswahl und holt danach die Hinweise.</summary>
        [AvaloniaFact]
        public void Command_KiHints_OpensWindowAndStarts()
        {
            using var env = new TestEnv();
            string root = Sample(env);
            var fake = Hints(new FakeKiProvider(), ("Angebot - Kopie.docx", "copy", "Kopie."));
            var (w, rt) = Start(env, root, fake);
            Assert.True(rt.Commands.CanExecute("check.kiHints", w.NewContext()));
            _ = rt.Commands.ExecuteAsync("check.kiHints", w.NewContext());
            CheckWindow? cw = null;
            Pump.Until(() => (cw = w.Host.CheckWindow) != null, 20000);
            Pump.Until(() => fake.Calls.Count == 1 && cw!.Result != null && !cw.Busy, 20000);
            Settle();
            Assert.Single(fake.Calls);
            Assert.Single(cw!.Result!.Recs, r => r.Cat == C.KiHint && r.Name == "Angebot - Kopie.docx");
            Assert.Contains(cw.Result.Recs, r => r.Cat == C.Junk);   // das Audit lief auch
            cw.Close();
            w.Close();
        }

        /// <summary>
        /// <c>check.kiHints</c>, dann Esc, während die Auswahl noch eingelesen wird: das abgebrochene Einlesen zeigt sein (unvollständiges)
        /// Ergebnis, die Hinweise starten aber nicht – keine Rückfrage, keine Anfrage (auch nicht mit gespeicherter Zustimmung).
        /// </summary>
        [AvaloniaFact]
        public void Command_KiHints_EscDuringRead_NoRequest()
        {
            using var env = new TestEnv();
            string root = Sample(env);
            var fake = Hints(new FakeKiProvider(), ("Setup.exe", "installer", "Installer."));
            var (w, rt) = Start(env, root, fake);
            var gate = new System.Threading.ManualResetEventSlim();
            int reads = 0;
            Action? before = CheckWindow.ReadStarting;
            CheckWindow.ReadStarting = () =>
            {
                System.Threading.Interlocked.Increment(ref reads);
                gate.Wait(TimeSpan.FromSeconds(30));
            };
            try
            {
                _ = rt.Commands.ExecuteAsync("check.kiHints", w.NewContext());
                CheckWindow? cw = null;
                Pump.Until(() => (cw = w.Host.CheckWindow) != null, 20000);
                Pump.Until(() => System.Threading.Volatile.Read(ref reads) == 1, 20000);
                Assert.True(cw!.Busy);
                Press(cw, Key.Escape, PhysicalKey.Escape);
                gate.Set();
                Pump.Until(() => cw.Result != null && !cw.Busy, 20000);
                Settle();
                Assert.True(cw.Result!.Cancelled);
                Assert.Empty(fake.Calls);
                Assert.DoesNotContain(cw.OwnedWindows.OfType<OverlayWindow>(), x => x.IsVisible);
                Assert.DoesNotContain(cw.Result.Recs, r => r.Cat == C.KiHint);
                Assert.True(cw.IsVisible);
                cw.Close();
                w.Close();
            }
            finally
            {
                gate.Set();
                CheckWindow.ReadStarting = before;
            }
        }

        // ---- „KI beim Kürzen“ ----

        /// <summary>Das Häkchen „KI beim Kürzen“ ist ohne eingerichtete Funktion „Namen kürzen“ gesperrt und nennt den Grund.</summary>
        [AvaloniaFact]
        public void KiBox_DisabledWithoutProvider()
        {
            using (var env = new TestEnv())
            {
                var (w, cw, _) = Open(env, Sample(env), null, provider: false);
                Assert.False(cw.KiBox.IsEnabled);
                Assert.Equal("Für diese Funktion ist kein KI-Anbieter eingerichtet.", ToolTip.GetTip(cw.KiBox));
                Assert.True(ToolTip.GetShowOnDisabled(cw.KiBox));
                cw.Close();
                w.Close();
            }
            // Anbieter nur für die Hinweise: „Namen kürzen“ ist nicht eingerichtet
            using (var env = new TestEnv())
            {
                var (w, cw, _) = Open(env, Sample(env), null);
                Assert.True(cw.HintsItem.IsEnabled);
                Assert.False(cw.KiBox.IsEnabled);
                cw.Close();
                w.Close();
            }
        }

        // ---- Tastatur ----

        /// <summary>Alt+W öffnet „Weitere Prüfungen“, der Menüpunkt ist per Tastatur erreichbar und startet die Hinweise.</summary>
        [AvaloniaFact]
        public void HintsWindow_KeyboardOnly()
        {
            using var env = new TestEnv();
            var fake = Hints(new FakeKiProvider(), ("Setup.exe", "installer", "Installer."));
            var (w, cw, _) = Open(env, Sample(env), fake);
            cw.Activate();
            Press(cw, Key.W, PhysicalKey.W, RawInputModifiers.Alt, "w");
            Pump.Until(() => cw.MoreButton.Flyout!.IsOpen);
            Pump.Until(() => true);
            Press(cw, Key.Up, PhysicalKey.ArrowUp);                     // von oben rückwärts: der letzte Punkt
            Press(cw, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => fake.Calls.Count == 1 && !cw.Busy, 20000);
            Settle();
            Assert.Single(cw.Result!.Recs, r => r.Cat == C.KiHint);
            cw.Close();
            w.Close();
        }
    }
}
