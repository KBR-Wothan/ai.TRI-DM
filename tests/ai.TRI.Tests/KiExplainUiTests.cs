using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Aitri.Dialogs;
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
    /// Fehler erklären durch das echte Hauptfenster: Knopf „Erklären (KI)“ im Fehlerdialog eines Auftrags (der Auftrag wartet weiter), an einer
    /// beendeten Auftragszeile mit Problemen und Strg+Umschalt+E für den jüngsten solchen Auftrag. Gesendet wird nur nach Rückfrage (Ersatz-
    /// Anbieter, nie ein Netzaufruf), Pfade ohne Benutzerordner (erfunden, unter dem Testordner) und ohne Benutzernamen. Schlüssel nur im Speicher.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public sealed class KiExplainUiTests : IDisposable
    {
        const string Secret = "sk-ant-test-0123456789";
        const string Reply = """{"cause":"Die Datei ist in einem anderen Programm geöffnet.","solution":"Das Programm schließen und dann „Wiederholen“ wählen."}""";
        const string Title = "Kopieren nach Ablage";

        public void Dispose() => L.Init(L.Detect());

        // ---- Aufträge für Tests ----

        /// <summary>Fragt einmal nach einem Fehler (wie ein Kopierauftrag) und merkt sich die Antwort; Überspringen = ein Problem.</summary>
        sealed class AskErrorJob(ErrorInfo error) : Job
        {
            public ErrorAnswer? Answer { get; private set; }
            public override string Title => KiExplainUiTests.Title;

            protected override async Task RunAsync(JobContext ctx)
            {
                Answer = await ctx.Prompt.AskErrorAsync(this, error);
                if (Answer == ErrorAnswer.Skip) AddIssue(new JobIssue(error.Path, error.Message));
            }
        }

        /// <summary>Endet sofort mit den gegebenen Problemen.</summary>
        sealed class IssueJob(string title, params JobIssue[] issues) : Job
        {
            public override string Title => title;

            protected override Task RunAsync(JobContext ctx)
            {
                foreach (JobIssue i in issues) AddIssue(i);
                return Task.CompletedTask;
            }
        }

        // ---- Hilfen ----

        /// <summary>
        /// Startet mit einem Ordner auf beiden Seiten; mit <paramref name="ki"/> ist „Fehler erklären“ auf „Claude“ geleitet (Schlüssel im Speicher),
        /// <paramref name="consent"/> sind die schon erlaubten Datenarten. Der Benutzerordner der Oberfläche ist der erfundene <paramref name="home"/>.
        /// </summary>
        static (MainWindow, AppRuntime) Open(TestEnv env, string home, FakeKiProvider? fake, bool ki = true, KiData consent = KiData.Error)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            var platform = new FakePlatform();
            if (ki)
            {
                var s = new KiSettings();
                s.Providers.Add(new KiProviderConfig { Id = "claude", Name = "Claude", Kind = KiProviderKind.Anthropic });
                s.Routes[KiFeature.ExplainError] = new KiRoute { ProviderId = "claude" };
                env.Store.Save(KiSettings.FileName, s);
                platform.Memory.Seed(KiService.KeyName("claude"), Secret);
            }
            string a = env.Folder("a", "Notiz.txt");
            env.Session(a, a);
            var rt = env.Start(platform, null, (_, _) => fake ?? throw new InvalidOperationException("in diesem Test wird nichts gesendet"));
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            Pump.Until(() => w.Ki.AvailabilityKnown);
            w.Host.KiHome = home;
            if (ki && consent != KiData.None) rt.Services.Ki!.Gate.Confirm(new KiConsent(KiFeature.ExplainError, "claude", consent, DateTime.UtcNow, null));
            return (w, rt);
        }

        /// <summary>Erfundener Benutzerordner unter dem Testordner (Name „Erika Muster“).</summary>
        static string HomeOf(TestEnv env) => Directory.CreateDirectory(Path.Combine(env.Root, "Profil", "Erika Muster")).FullName;

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None, string? symbol = null)
        {
            w.KeyPress(key, mods, physical, symbol);
            if (w.IsVisible) w.KeyRelease(key, mods, physical, symbol);
            Pump.Until(() => true);
        }

        static void CtrlShiftE(Window w) => Press(w, Key.E, PhysicalKey.E, RawInputModifiers.Control | RawInputModifiers.Shift);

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
            Pump.Until(() => o!.AcceptsInput);
            return o!;
        }

        static (OverlayWindow Window, T Dialog) WaitForDialog<T>(Window owner) where T : Overlay
        {
            OverlayWindow? d = null;
            Pump.Until(() => (d = owner.OwnedWindows.OfType<OverlayWindow>().FirstOrDefault(x => x.IsVisible && x.Overlay is T)) != null);
            return (d!, (T)d!.Overlay);
        }

        static bool AnyDialog(Window owner) => owner.OwnedWindows.Any(x => x.IsVisible);

        static string MessageOf(Window w) => w.FindControl<TextBlock>("MessageText")!.Text ?? "";

        static QueueBar BarOf(Window w) => w.FindControl<QueueBar>("Queue")!;

        static string Sent(KiRequest r) => r.System + "\n" + string.Join("\n", r.Parts.OfType<KiText>().Select(t => t.Text));

        static void Settle()
        {
            for (int i = 0; i < 30; i++) Pump.Until(() => true);
        }

        /// <summary>Review-Schwerpunkt 5: weder Benutzerordner noch Testordner noch ein Laufwerk mit Profilordner samt Namen, noch der Benutzername.</summary>
        static void AssertPrivate(string sent, TestEnv env, string home)
        {
            Assert.DoesNotContain(home, sent, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(home.Replace('\\', '/'), sent, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(env.Root, sent, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Erika", sent, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotMatch(new Regex(@"[a-z]:[\\/]users[\\/](?!%USERNAME%)", RegexOptions.IgnoreCase), sent);
            if (Environment.UserName.Length >= 4) Assert.DoesNotContain(Environment.UserName, sent, StringComparison.OrdinalIgnoreCase);
        }

        static (AskErrorJob Job, ErrorDialog Dialog) AskError(Window w, AppRuntime rt, string path)
        {
            var job = new AskErrorJob(new ErrorInfo(path, FsError.InUse, "Die Datei wird von einem anderen Programm verwendet: " + path, []));
            rt.Services.Queue!.Enqueue(job);
            return (job, WaitForOverlay<ErrorDialog>(w));
        }

        static IssueJob Finished(AppRuntime rt, string title, params JobIssue[] issues)
        {
            var job = new IssueJob(title, issues);
            rt.Services.Queue!.Enqueue(job);
            Pump.Until(() => job.IsFinished, 20000);
            return job;
        }

        // ---- Fehlerdialog ----

        [AvaloniaFact]
        public void Explain_ErrorDialog_ButtonOnlyWhenConfigured()
        {
            using var env = new TestEnv();
            string home = HomeOf(env);
            var (w, rt) = Open(env, home, new FakeKiProvider());
            var (job, d) = AskError(w, rt, Path.Combine(home, "a.txt"));
            Assert.True(d.ExplainButton.IsVisible);
            Assert.Equal("_Erklären (KI)", d.ExplainButton.Content);
            Assert.False(d.ExplanationVisible);
            Press(w, Key.Escape, PhysicalKey.Escape);                                                   // später antworten
            rt.Services.Queue!.Cancel(job);
            w.Close();

            using var env2 = new TestEnv();
            string home2 = HomeOf(env2);
            var (w2, rt2) = Open(env2, home2, null, ki: false);
            var (job2, d2) = AskError(w2, rt2, Path.Combine(home2, "a.txt"));
            Assert.False(d2.ExplainButton.IsVisible);
            Assert.True(d2.RetryButton.IsDefault);
            rt2.Services.Queue!.Cancel(job2);
            w2.Close();
        }

        /// <summary>Stand 5: der Knopf „Erklären (KI)“ im Fehlerdialog meldet „läuft gerade“, solange eine andere KI-Funktion läuft; nichts wird gesendet.</summary>
        [AvaloniaFact]
        public void ExplainButton_WhileOtherRunning_ShowsBusyMessage()
        {
            using var env = new TestEnv();
            string home = HomeOf(env);
            var gate = new TaskCompletionSource();
            var fake = new FakeKiProvider().Reply(Reply);
            fake.WaitBefore = gate.Task;
            var (w, rt) = Open(env, home, fake);
            IssueJob finished = Finished(rt, "Löschen", new JobIssue(Path.Combine(home, "neu.txt"), "Neuer Fehler."));
            Task running = w.Host.RunKiToolAsync(KiTool.ExplainError);          // wartet auf die KI
            Pump.Until(() => fake.Calls.Count == 1);

            var error = new ErrorInfo(Path.Combine(home, "a.txt"), FsError.InUse, "Die Datei wird verwendet.", []);
            Task<KiExplanation?> button = w.Host.ExplainErrorAsync(finished, error, TestContext.Current.CancellationToken);
            Pump.Until(() => button.IsCompleted);

            Assert.Null(button.Result);
            Assert.Equal("Eine andere KI-Funktion läuft gerade.", MessageOf(w));
            Assert.Single(fake.Calls);
            gate.SetResult();                                                                           // die erste Funktion zeigt ihr Ergebnis
            WaitForOverlay<KiTextDialog>(w);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => running.IsCompleted);
            w.Close();
        }

        [AvaloniaFact]
        public void Explain_ErrorDialog_ShowsCauseAndSolution_JobStillWaiting()
        {
            using var env = new TestEnv();
            string home = HomeOf(env);
            var fake = new FakeKiProvider().Reply(Reply);
            var (w, rt) = Open(env, home, fake);
            string path = Path.Combine(home, "Dokumente", "Rechnung R-1043.pdf");
            var (job, d) = AskError(w, rt, path);

            Click(d.ExplainButton);
            Pump.Until(() => d.ExplanationVisible);

            Assert.Equal("Ursache: Die Datei ist in einem anderen Programm geöffnet.\n\nLösung: Das Programm schließen und dann „Wiederholen“ wählen.",
                d.ExplanationText);
            Assert.Equal("_Erklären (KI)", d.ExplainButton.Content);
            Assert.Same(d, Overlays(w).Current);                                                        // der Dialog bleibt offen
            Assert.Equal(JobState.WaitingForAnswer, job.State);                                         // der Auftrag wartet weiter
            KiRequest req = fake.Calls.Single().Request;
            Assert.Equal((KiFeature.ExplainError, KiData.Error), (req.Feature, req.Sends));
            string sent = Sent(req);
            Assert.Contains(@"~\\Dokumente\\Rechnung R-1043.pdf", sent);                                // JSON maskiert „\“
            Assert.Contains("InUse", sent);
            AssertPrivate(sent, env, home);

            // „Überspringen“ wirkt wie bisher
            Press(w, Key.S, PhysicalKey.S, RawInputModifiers.Alt, "s");
            Pump.Until(() => job.IsFinished, 20000);
            Assert.Equal(ErrorAnswer.Skip, job.Answer);
            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Single(fake.Calls);
            w.Close();
        }


        [AvaloniaFact]
        public void Explain_ErrorDialog_EmptyMessageAndPath_ShowsFailure_NoCrash()
        {
            using var env = new TestEnv();
            string home = HomeOf(env);
            var fake = new FakeKiProvider().Reply(Reply);
            var (w, rt) = Open(env, home, fake);
            var job = new AskErrorJob(new ErrorInfo("", FsError.InUse, "", []));
            rt.Services.Queue!.Enqueue(job);
            var d = WaitForOverlay<ErrorDialog>(w);

            Click(d.ExplainButton);
            Pump.Until(() => d.ExplanationVisible);

            Assert.StartsWith("Die Erklärung ist fehlgeschlagen:", d.ExplanationText);
            Assert.Empty(fake.Calls);
            Assert.Same(d, Overlays(w).Current);
            rt.Services.Queue!.Cancel(job);
            w.Close();
        }
        [AvaloniaFact]
        public void Explain_ErrorDialog_ConsentCancelled_NothingSent()
        {
            using var env = new TestEnv();
            string home = HomeOf(env);
            var fake = new FakeKiProvider().Reply(Reply);
            var (w, rt) = Open(env, home, fake, consent: KiData.None);
            var (job, d) = AskError(w, rt, Path.Combine(home, "a.txt"));

            Click(d.ExplainButton);
            var (dw, consent) = WaitForDialog<KiConsentDialog>(w);
            Assert.Contains("Fehler erklären", consent.FeatureBlock.Text);
            Pump.Until(() => consent.AcceptsInput);
            Click(consent.CancelButton);
            Pump.Until(() => !dw.IsVisible);
            Settle();

            Assert.Empty(fake.Calls);
            Assert.Same(d, Overlays(w).Current);
            Assert.False(d.ExplanationVisible);
            Assert.Equal("_Erklären (KI)", d.ExplainButton.Content);
            Assert.Equal(JobState.WaitingForAnswer, job.State);
            rt.Services.Queue!.Cancel(job);
            w.Close();
        }

        [AvaloniaFact]
        public void Explain_ErrorDialog_EscCancelsRequestOnly()
        {
            using var env = new TestEnv();
            string home = HomeOf(env);
            var fake = new FakeKiProvider().Reply(Reply);
            var gate = new TaskCompletionSource();
            fake.WaitBefore = gate.Task;
            var (w, rt) = Open(env, home, fake);
            var (job, d) = AskError(w, rt, Path.Combine(home, "a.txt"));

            Click(d.ExplainButton);
            Pump.Until(() => fake.Calls.Count == 1);
            Assert.Equal("Warte auf die KI …", d.ExplainButton.Content);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => fake.Calls[0].Token.IsCancellationRequested);
            gate.SetResult();
            Settle();

            Assert.Same(d, Overlays(w).Current);                                                        // nur die Anfrage ist abgebrochen
            Assert.False(d.ExplanationVisible);
            Assert.Equal("_Erklären (KI)", d.ExplainButton.Content);
            Assert.Equal(JobState.WaitingForAnswer, job.State);

            Press(w, Key.Escape, PhysicalKey.Escape);                                                   // jetzt schließt Esc wie immer
            Pump.Until(() => Overlays(w).Current == null);
            Assert.Equal(JobState.WaitingForAnswer, job.State);
            rt.Services.Queue!.Cancel(job);
            w.Close();
        }

        // ---- Warteschlange und Befehl ----

        [AvaloniaFact]
        public void Explain_QueueRow_Button_OpensTextDialog()
        {
            using var env = new TestEnv();
            string home = HomeOf(env);
            var fake = new FakeKiProvider().Reply(Reply);
            var (w, rt) = Open(env, home, fake);
            string inHome = Path.Combine(home, "Bilder", "Urlaub 2024 001.jpg");
            string outside = Path.Combine(env.Root, "Ablage", "Mietvertrag Musterstraße 1.pdf");
            IssueJob ok = Finished(rt, "Ohne Fehler");
            IssueJob job = Finished(rt, "Verschieben nach " + Path.Combine(home, "Neu"),
                new JobIssue(inHome, "Zugriff verweigert: " + inHome),
                new JobIssue(outside, "Der Pfad ist zu lang."));

            Pump.Until(() => BarOf(w).ExplainButton(job) is { IsVisible: true } && BarOf(w).ExplainButton(ok) != null);
            Button button = BarOf(w).ExplainButton(job)!;
            Assert.True(button.IsVisible);
            Assert.Equal("Erklären (KI)", button.Content);
            Assert.False(BarOf(w).ExplainButton(ok)!.IsVisible);                                       // ohne Probleme kein Knopf

            Click(button);
            KiTextDialog d = WaitForOverlay<KiTextDialog>(w);

            Assert.Equal("Fehler erklärt: " + job.Title, d.Heading);
            Assert.Equal("Ursache: Die Datei ist in einem anderen Programm geöffnet.", d.BodyText);
            Assert.Equal(new[] { "Lösung: Das Programm schließen und dann „Wiederholen“ wählen." }, d.PointTexts);
            Assert.Equal("Gesendet: " + rt.Services.Ki!.DescribeSend(KiFeature.ExplainError, KiData.Error), d.SentText);
            string sent = Sent(fake.Calls.Single().Request);
            Assert.Contains(@"Verschieben nach …", sent);                 // der Zielordner im Titel geht nicht hinaus
            Assert.Contains(@"~\\Bilder\\Urlaub 2024 001.jpg", sent);
            Assert.Contains("Mietvertrag Musterstraße 1.pdf", sent);
            AssertPrivate(sent, env, home);
            w.Close();
        }

        [AvaloniaFact]
        public void Explain_Command_CtrlShiftE_LastJobWithIssues()
        {
            using var env = new TestEnv();
            string home = HomeOf(env);
            var fake = new FakeKiProvider().Reply(Reply);
            var (w, rt) = Open(env, home, fake);
            Finished(rt, "Kopieren", new JobIssue(Path.Combine(home, "alt.txt"), "Alter Fehler."));
            IssueJob last = Finished(rt, "Löschen", new JobIssue(Path.Combine(home, "neu.txt"), "Neuer Fehler."));
            Finished(rt, "Ohne Fehler");
            Settle();
            Assert.Empty(fake.Calls);                                                                   // nichts geht ohne Tastendruck hinaus

            CtrlShiftE(w);
            KiTextDialog d = WaitForOverlay<KiTextDialog>(w);

            Assert.Equal("Fehler erklärt: " + last.Title, d.Heading);
            string sent = Sent(fake.Calls.Single().Request);
            Assert.Contains("Neuer Fehler.", sent);
            Assert.DoesNotContain("Alter Fehler.", sent);
            AssertPrivate(sent, env, home);
            w.Close();
        }

        [AvaloniaFact]
        public void Explain_NotConfigured_NoButton_NotInPalette()
        {
            using var env = new TestEnv();
            string home = HomeOf(env);
            var (w, rt) = Open(env, home, null, ki: false);
            IssueJob job = Finished(rt, "Kopieren", new JobIssue(Path.Combine(home, "a.txt"), "Zugriff verweigert."));
            Pump.Until(() => BarOf(w).ExplainButton(job) != null);

            Assert.False(BarOf(w).ExplainButton(job)!.IsVisible);
            CtrlShiftE(w);
            Pump.Until(() => MessageOf(w) == "Für diese Funktion ist kein KI-Anbieter eingerichtet.");
            Assert.Null(Overlays(w).Current);

            Press(w, Key.P, PhysicalKey.P, RawInputModifiers.Control);
            var palette = WaitForOverlay<CommandPalette>(w);
            Pump.Until(() => palette.QueryBox.IsFocused);
            w.KeyTextInput("fehler");
            Pump.Until(() => palette.QueryBox.Text == "fehler");
            Assert.DoesNotContain(palette.Items, i => i.Id == "ki.explainError");
            Press(w, Key.Escape, PhysicalKey.Escape);
            w.Close();

            // eingerichtet: Knopf und Paletteneintrag
            using var env2 = new TestEnv();
            string home2 = HomeOf(env2);
            var (w2, rt2) = Open(env2, home2, new FakeKiProvider());
            IssueJob job2 = Finished(rt2, "Kopieren", new JobIssue(Path.Combine(home2, "a.txt"), "Zugriff verweigert."));
            Pump.Until(() => BarOf(w2).ExplainButton(job2) is { IsVisible: true });
            Press(w2, Key.P, PhysicalKey.P, RawInputModifiers.Control);
            palette = WaitForOverlay<CommandPalette>(w2);
            Pump.Until(() => palette.QueryBox.IsFocused);
            w2.KeyTextInput("fehler");
            Pump.Until(() => palette.QueryBox.Text == "fehler");
            Assert.Contains(palette.Items, i => i.Id == "ki.explainError" && i.Name == "Letzten Fehler erklären (KI)");
            Press(w2, Key.Escape, PhysicalKey.Escape);
            w2.Close();
        }

        [AvaloniaFact]
        public void Explain_ProviderError_MessageWithoutSecret()
        {
            using var env = new TestEnv();
            string home = HomeOf(env);
            var fake = new FakeKiProvider().Fail(new HttpRequestException("Verbindung fehlgeschlagen, Schlüssel " + Secret));
            var (w, rt) = Open(env, home, fake);
            Finished(rt, "Kopieren", new JobIssue(Path.Combine(home, "a.txt"), "Zugriff verweigert."));

            CtrlShiftE(w);
            Pump.Until(() => fake.Calls.Count == 1);
            Pump.Until(() => MessageOf(w).Length > 0 && MessageOf(w) != "Warte auf die KI …");
            Settle();

            Assert.DoesNotContain(Secret, MessageOf(w));
            Assert.DoesNotContain("sk-ant", MessageOf(w));
            Assert.Null(Overlays(w).Current);                                                           // kein Ergebnisfenster
            Assert.False(AnyDialog(w));

            // auch im Fehlerdialog: Meldung ohne Schlüssel, der Dialog bleibt
            fake.Fail(new HttpRequestException("Fehler " + Secret));
            var (job, d) = AskError(w, rt, Path.Combine(home, "b.txt"));
            Click(d.ExplainButton);
            Pump.Until(() => fake.Calls.Count == 2);
            Settle();
            Assert.DoesNotContain(Secret, MessageOf(w));
            Assert.DoesNotContain(Secret, d.ExplanationText);
            Assert.Same(d, Overlays(w).Current);
            rt.Services.Queue!.Cancel(job);
            w.Close();
        }
    }
}
