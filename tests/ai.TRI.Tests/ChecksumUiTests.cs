using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Aitri.Controls;
using Aitri.Dialogs;
using Aitri.Views;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Prüfsummen (Konzept 5.3) durch das echte Hauptfenster: Befehlspalette → Dialog → Auftrag; Enter auf einer Prüfsummendatei fragt „Prüfen oder
    /// Öffnen“ und zeigt das Ergebnis; das Ergebnisfenster ist nur mit der Tastatur bedienbar und exportiert Text. Das Dateisystem wird nie auf dem
    /// UI-Thread angefasst (<see cref="FakePlatform.FsUiThreadCalls"/>).
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class ChecksumUiTests : IDisposable
    {
        public void Dispose() => L.Init(L.Detect());

        static (MainWindow, AppRuntime, FakePlatform) Open(TestEnv env, string left, string right)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            env.Session(left, right);
            var p = new FakePlatform();
            var rt = env.Start(p);
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            return (w, rt, p);
        }

        static void Press(TopLevel w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None, string? symbol = null)
        {
            w.KeyPress(key, mods, physical, symbol);
            w.KeyRelease(key, mods, physical, symbol);
            Pump.Until(() => true);
        }

        /// <summary>Alt+Buchstabe/Ziffer wie auf der Tastatur (die Zugriffstaste wertet das Zeichen der Taste aus).</summary>
        static void Alt(TopLevel w, Key key, PhysicalKey physical, string symbol) => Press(w, key, physical, RawInputModifiers.Alt, symbol);

        static OverlayHost Overlays(Window w) => w.FindControl<OverlayHost>("Overlays") ?? throw new InvalidOperationException("Overlays");

        static T WaitForOverlay<T>(Window w) where T : Overlay
        {
            T? o = null;
            Pump.Until(() => (o = Overlays(w).Current as T) != null);
            return o ?? throw new InvalidOperationException(typeof(T).Name);
        }

        static void WaitClosed(Window w) => Pump.Until(() => Overlays(w).Current == null);

        static T WaitForJob<T>(AppRuntime rt, int count = 1) where T : Job
        {
            Pump.Until(() => rt.Services.Queue?.Jobs.Count >= count);
            T job = Assert.IsType<T>(rt.Services.Queue?.Jobs[count - 1]);
            Pump.Until(() => job.IsFinished, 20000);
            Assert.Equal(JobState.Done, job.State);
            return job;
        }

        static void Select(AppRuntime rt, string name) => Assert.True(rt.Ws.Left.Active.View.TrySelect(name), name);

        static string Hex(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

        const string Sha256Abc = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

        /// <summary>Ctrl+P, den Namen des Befehls tippen, Enter – nur mit der Tastatur.</summary>
        static void RunFromPalette(Window w, string query, string id)
        {
            Press(w, Key.P, PhysicalKey.P, RawInputModifiers.Control);
            var palette = WaitForOverlay<CommandPalette>(w);
            Pump.Until(() => palette.QueryBox.IsFocused);
            w.KeyTextInput(query);
            Pump.Until(() => palette.Items.Count > 0 && palette.Items[0].Id == id);
            Press(w, Key.Enter, PhysicalKey.Enter);
        }

        [AvaloniaFact]
        public void Palette_ChecksumCreate_Dialog_DefaultSha256Common()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            File.WriteAllText(Path.Combine(a, "Notiz.txt"), "abc");
            var (w, rt, p) = Open(env, a, b);
            Select(rt, "Notiz.txt");

            RunFromPalette(w, "prüfsummen erstellen", "checksum.create");
            var dlg = WaitForOverlay<ChecksumDialog>(w);
            Assert.Equal(HashKind.Sha256, dlg.Kind);
            Assert.False(dlg.PerFile);
            Assert.Contains("Notiz.txt", dlg.SourceText, StringComparison.Ordinal);
            Assert.Equal("Es entsteht „a.sha256“ in " + a, dlg.TargetInfoText);
            Pump.Until(() => dlg.Sha256Button.IsFocused);

            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            var job = WaitForJob<ChecksumCreateJob>(rt);
            Assert.Equal((a, HashKind.Sha256, false), (job.Request.BaseDir, job.Request.Kind, job.Request.PerFile));
            Assert.Equal(Sha256Abc + "  Notiz.txt\n", File.ReadAllText(Path.Combine(a, "a.sha256")));
            Assert.Empty(p.FsUiThreadCalls);
            w.Close();
        }

        /// <summary>Der Dialog nur mit der Tastatur: Alt+M (MD5), Alt+J (je Datei), Enter erstellt; Esc bricht ab, ohne Auftrag.</summary>
        [AvaloniaFact]
        public void Dialog_KeyboardOnly_KindPerFile_EscCancels()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            File.WriteAllText(Path.Combine(a, "Notiz.txt"), "abc");
            var (w, rt, p) = Open(env, a, b);
            Select(rt, "Notiz.txt");

            RunFromPalette(w, "prüfsummen erstellen", "checksum.create");
            WaitForOverlay<ChecksumDialog>(w);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Assert.Empty(rt.Services.Queue?.Jobs ?? []);

            RunFromPalette(w, "prüfsummen erstellen", "checksum.create");
            var dlg = WaitForOverlay<ChecksumDialog>(w);
            Alt(w, Key.M, PhysicalKey.M, "m");
            Assert.Equal(HashKind.Md5, dlg.Kind);
            Alt(w, Key.J, PhysicalKey.J, "j");
            Assert.True(dlg.PerFile);
            Assert.Equal("Neben jeder Datei entsteht eine Datei mit der Endung „.md5“.", dlg.TargetInfoText);
            Alt(w, Key.G, PhysicalKey.G, "g");
            Assert.False(dlg.PerFile);
            Alt(w, Key.J, PhysicalKey.J, "j");
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            var job = WaitForJob<ChecksumCreateJob>(rt);
            Assert.Equal((HashKind.Md5, true), (job.Request.Kind, job.Request.PerFile));
            Assert.Equal("900150983cd24fb0d6963f7d28e17f72  Notiz.txt\n", File.ReadAllText(Path.Combine(a, "Notiz.txt.md5")));
            Assert.Empty(p.FsUiThreadCalls);
            w.Close();
        }

        /// <summary>Enter auf einer .sha256-Datei: Rückfrage „Prüfen“ (Vorgabe) oder „Öffnen“, Esc tut nichts; Prüfen zeigt das Ergebnis.</summary>
        [AvaloniaFact]
        public void Enter_OnSha256_AsksVerifyOrOpen_VerifyShowsResult()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            File.WriteAllText(Path.Combine(a, "Notiz.txt"), "abc");
            File.WriteAllText(Path.Combine(a, "Anlage.txt"), "inhalt");
            File.WriteAllText(Path.Combine(a, "a.sha256"), Sha256Abc + "  Notiz.txt\n" + Hex("anderer") + "  Anlage.txt\n" + Sha256Abc + "  fehlt.txt\n");
            var (w, rt, p) = Open(env, a, b);
            Select(rt, "a.sha256");

            // Esc: nichts passiert (weder geprüft noch geöffnet)
            Press(w, Key.Enter, PhysicalKey.Enter);
            var ask = WaitForOverlay<ChecksumOpenDialog>(w);
            Pump.Until(() => ask.VerifyButton.IsFocused);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Assert.Empty(rt.Services.Queue?.Jobs ?? []);
            Assert.Empty(p.OpenDefaultCalls);

            // Tab, Enter: „Öffnen“ startet die Datei mit dem Standardprogramm (Ersatz: aufgezeichnet)
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitForOverlay<ChecksumOpenDialog>(w);
            Press(w, Key.Tab, PhysicalKey.Tab);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Pump.Until(() => !p.OpenDefaultCalls.IsEmpty);
            Assert.Equal(new[] { Path.Combine(a, "a.sha256") }, p.OpenDefaultCalls.ToArray());
            Assert.Empty(rt.Services.Queue?.Jobs ?? []);

            // Enter, Enter: „Prüfen“ ist der Standard – danach das Ergebnisfenster aus den Daten des fertigen Auftrags
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitForOverlay<ChecksumOpenDialog>(w);
            Press(w, Key.Enter, PhysicalKey.Enter);
            var job = WaitForJob<ChecksumVerifyJob>(rt);
            var result = WaitForOverlay<ChecksumResultWindow>(w);
            Assert.Equal("Prüfsummen prüfen: a.sha256", job.Title);
            Assert.Equal("OK: 1 · Abweichend: 1 · Fehlt: 1 · Nicht lesbar: 0", result.CountsText);
            Assert.Equal(3, result.ShownLines.Count);
            Assert.StartsWith("Abweichend", result.ShownLines[0], StringComparison.Ordinal);   // Probleme oben
            Assert.StartsWith("Fehlt", result.ShownLines[1], StringComparison.Ordinal);
            Assert.StartsWith("OK", result.ShownLines[2], StringComparison.Ordinal);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            Assert.Empty(p.FsUiThreadCalls);
            w.Close();
        }

        /// <summary>Das Ergebnisfenster nur mit der Tastatur: Filter (↓), Strg+S exportiert den Text im Hintergrund, Esc schließt.</summary>
        [AvaloniaFact]
        public void ResultWindow_KeyboardOnly_ExportText()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            File.WriteAllText(Path.Combine(a, "Notiz.txt"), "abc");
            File.WriteAllText(Path.Combine(a, "Anlage.txt"), "inhalt");
            File.WriteAllText(Path.Combine(a, "SUMS.txt"), Sha256Abc + "  Notiz.txt\n" + Hex("anderer") + "  Anlage.txt\n");   // keine Endung: die Länge zählt
            var (w, rt, p) = Open(env, a, b);
            Select(rt, "SUMS.txt");

            RunFromPalette(w, "prüfsummen prüfen", "checksum.verify");
            var job = WaitForJob<ChecksumVerifyJob>(rt);
            var win = WaitForOverlay<ChecksumResultWindow>(w);
            Pump.Until(() => win.IsKeyboardFocusWithin);          // der Fokus steht im Fenster, nicht mehr in der Dateiliste
            Assert.Equal(2, win.ShownLines.Count);
            // in der Liste, nicht auf „Schließen“ (auch wenn die Zeilen beim Öffnen noch nicht angelegt waren): ↓ blättert, Enter schließt nicht vorschnell
            Pump.Until(() => win.List.IsKeyboardFocusWithin);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(1, win.List.SelectedIndex);
            Press(w, Key.Up, PhysicalKey.ArrowUp);
            Assert.Equal(0, win.List.SelectedIndex);

            // Filter: Fokus ins Auswahlfeld, ↓ = „Abweichend“
            win.Filter.Focus(NavigationMethod.Tab);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(1, win.Filter.SelectedIndex);
            Assert.Single(win.ShownLines);
            Assert.StartsWith("Abweichend", win.ShownLines[0], StringComparison.Ordinal);
            Press(w, Key.Up, PhysicalKey.ArrowUp);
            Assert.Equal(2, win.ShownLines.Count);

            // Strg+S: der Dateidialog (hier ein Ersatz) nennt den Pfad, der Text wird im Hintergrund geschrieben
            string export = Path.Combine(b, "Ergebnis.txt");
            string? suggested = null;
            win.PickPath = name =>
            {
                suggested = name;
                return Task.FromResult<string?>(export);
            };
            Press(w, Key.S, PhysicalKey.S, RawInputModifiers.Control);
            Pump.Until(() => win.Exporting.IsCompleted && File.Exists(export));
            Assert.Equal("SUMS.txt.txt", suggested);
            Assert.Equal(job.ToText(), File.ReadAllText(export));
            Assert.Equal("Gespeichert: " + export, win.StatusLine);
            Assert.StartsWith("Prüfsummen prüfen: SUMS.txt\n", File.ReadAllText(export), StringComparison.Ordinal);

            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Assert.Empty(p.FsUiThreadCalls);
            w.Close();
        }

        static void AddEntry(System.IO.Compression.ZipArchive za, string name, string text)
        {
            using var w = new StreamWriter(za.CreateEntry(name).Open(), new UTF8Encoding(false));
            w.Write(text);
        }

        /// <summary>Im zip-Tab gibt es keine Prüfsummen (nur Dateien auf dem Datenträger); sonst nennen die Befehle ihren Grund.</summary>
        [AvaloniaFact]
        public void Commands_InZipTab_Unavailable_WithReason()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            string zip = Path.Combine(a, "Archiv.zip");
            using (var za = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            {
                AddEntry(za, "Notiz.txt", "abc");
                AddEntry(za, "Archiv.sha256", Sha256Abc + "  Notiz.txt\n");
            }
            var (w, rt, p) = Open(env, a, b);
            Select(rt, "Archiv.zip");
            Press(w, Key.Enter, PhysicalKey.Enter);
            PanelTab tab = rt.Ws.Left.Active;
            Pump.Until(() => tab.List is ZipSource && tab.State == LoadState.Idle && tab.View.Visible.Count > 0);
            Select(rt, "Archiv.sha256");

            var ctx = new CommandContext { Ws = rt.Ws, Platform = rt.Platform, Ui = new FakeUiHost(), Services = rt.Services };
            Assert.False(rt.Commands.CanExecute("checksum.create", ctx));
            Assert.False(rt.Commands.CanExecute("checksum.verify", ctx));
            Assert.Contains("zip-Archive lassen sich nicht ändern", rt.Commands.WhyNot("checksum.create", ctx), StringComparison.Ordinal);
            Assert.Contains("Im zip lassen sich nur Dateien", rt.Commands.WhyNot("checksum.verify", ctx), StringComparison.Ordinal);

            Assert.Empty(rt.Services.Queue?.Jobs ?? []);
            w.Close();
        }

        [AvaloniaFact]
        public void KeyMaps_Checksum_PaletteOnly_NoKey()
        {
            using var env = new TestEnv();
            var rt = env.Start(new FakePlatform());
            var create = rt.Commands.All.Single(d => d.Id == "checksum.create");
            var verify = rt.Commands.All.Single(d => d.Id == "checksum.verify");
            Assert.True(create.ModifiesFiles && create.InPalette && !verify.ModifiesFiles && verify.InPalette);
            Assert.All(new[] { create, verify }, d => Assert.Contains("sha256", d.Keywords, StringComparison.Ordinal));
            foreach (string template in KeyMapTemplates.Names)
            {
                KeyMap m = KeyMap.FromTemplate(template);
                Assert.Empty(m.Conflicts());
                Assert.Empty(m.For("checksum.create"));
                Assert.Empty(m.For("checksum.verify"));
            }
        }
    }
}
