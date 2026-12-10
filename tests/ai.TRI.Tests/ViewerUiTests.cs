using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using Aitri.Dialogs;
using Aitri.Platform.Windows;
using Aitri.Viewer;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Ansehen und Bearbeiten (F3, Umschalt+F3, F4) durch das echte Hauptfenster: externe Programme je Dateityp (nur aufgezeichnet, es
    /// startet nichts – <see cref="FakePlatform"/>), das eingebaute Betrachterfenster (Text, Hex, Bild, Suche, nächste/vorige Datei,
    /// Meldungen) und die Einstellungsgruppe „Programme“. Gelesen wird nie auf dem UI-Thread (<see cref="FakePlatform.ReadOnUiThread"/>).
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class ViewerUiTests : IDisposable
    {
        public void Dispose() => L.Init(L.Detect());

        // 1×1 Pixel, gültiges PNG
        static readonly byte[] Png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

        // ---- Hilfen ----

        static (MainWindow, AppRuntime, FakePlatform) Open(TestEnv env, string dir, AppSettings? settings = null)
        {
            settings ??= new AppSettings();
            settings.Language = "de";
            env.Store.Save(SettingsStore.SettingsFile, settings);
            env.Session(dir, dir);
            var p = new FakePlatform();
            var rt = env.Start(p);
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            return (w, rt, p);
        }

        static void Press(TopLevel w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
        {
            w.KeyPress(key, mods, physical, null);
            w.KeyRelease(key, mods, physical, null);
            Pump.Until(() => true);
        }

        /// <summary>Esc im Betrachter, das ihn schließt (das Loslassen erreicht ein geschlossenes Fenster nicht mehr).</summary>
        static void PressClosing(ViewerWindow v)
        {
            v.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump.Until(() => !v.IsVisible);
        }

        /// <summary>Tippt Buchstaben wie eine echte Tastatur: je Zeichen Tastendruck, Text, Loslassen.</summary>
        static void Type(TopLevel w, string text)
        {
            foreach (char ch in text)
            {
                var key = (PhysicalKey)Enum.Parse(typeof(PhysicalKey), char.ToUpperInvariant(ch).ToString());
                w.KeyPressQwerty(key, RawInputModifiers.None);
                w.KeyTextInput(ch.ToString());
                w.KeyReleaseQwerty(key, RawInputModifiers.None);
            }
            Pump.Until(() => true);
        }

        static void Select(AppRuntime rt, string name) => Assert.True(rt.Ws.Left.Active.View.TrySelect(name), name);

        static ViewerWindow WaitForViewer(Window owner)
        {
            ViewerWindow? v = null;
            Pump.Until(() => (v = owner.OwnedWindows.OfType<ViewerWindow>().FirstOrDefault(x => x.IsVisible)) != null);
            return v!;
        }

        /// <summary>Wartet, bis der Betrachter Text zeigt, der Index fertig ist und die ersten Zeilen geladen sind.</summary>
        static void WaitText(ViewerWindow v)
            => Pump.Until(() => v.View.Mode == ViewerKind.Text && v.View.IndexComplete && v.View.TextView.VisibleLines().Count > 0);

        static string MessageOf(Window w) => w.FindControl<TextBlock>("MessageText")!.Text ?? "";

        static OverlayHost Overlays(Window w) => w.FindControl<OverlayHost>("Overlays")!;

        static string Utf8File(string dir, string name, string text)
        {
            string path = Path.Combine(dir, name);
            File.WriteAllText(path, text, new UTF8Encoding(false));
            return path;
        }

        // ---- F3, Umschalt+F3, F4 ----

        [AvaloniaFact]
        public void F3_NoRule_OpensBuiltin_TextShown()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            Utf8File(a, "notiz.txt", "Zeile eins\r\nGrüße zwei\r\n");
            var (w, rt, p) = Open(env, a);
            rt.Session.Viewer = new WindowBox { X = 40, Y = 30, Width = 700, Height = 480 };   // zuletzt so groß
            Select(rt, "notiz.txt");

            Press(w, Key.F3, PhysicalKey.F3);
            var v = WaitForViewer(w);
            WaitText(v);

            Assert.Equal(new[] { "Zeile eins", "Grüße zwei" }, v.View.TextView.VisibleLines());
            Assert.Contains("notiz.txt", v.Title);
            Assert.Contains("UTF-8", v.View.Status);
            Assert.Contains("2 Zeilen", v.View.Status);
            Assert.Null(v.View.Message);
            Assert.Equal((700, 480), (v.Width, v.Height));
            Assert.True(v.View.TextView.IsKeyboardFocusWithin);       // Pfeiltasten wirken gleich
            Assert.Empty(p.OpenWithCalls);
            Assert.False(p.ReadOnUiThread);

            // Esc schließt; Lage und Größe stehen in der Sitzung und beim Beenden in session.json
            v.Width = 720;
            Pump.Until(() => true);
            PressClosing(v);
            Assert.Equal(720, rt.Session.Viewer!.Width);
            w.Close();
            Assert.Equal(720, env.Peek<SessionState>(SettingsStore.SessionFile).Viewer?.Width);
        }

        [AvaloniaFact]
        public void F3_Rule_CallsOpenWith_WithQuotedPath()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "mit Leerzeichen.pdf", "notiz.txt");
            var settings = new AppSettings();
            settings.Tools.Viewers.Add(new ToolRule { Extensions = "jpg;PDF", Program = "leser.exe", Arguments = "-view %1" });
            var (w, rt, p) = Open(env, a, settings);
            Select(rt, "mit Leerzeichen.pdf");

            Press(w, Key.F3, PhysicalKey.F3);
            Pump.Until(() => p.OpenWithCalls.Count == 1);

            string file = Path.Combine(a, "mit Leerzeichen.pdf");
            var call = Assert.Single(p.OpenWithCalls);
            Assert.Equal(("leser.exe", "-view %1", file, a), call);
            // so kommt der Aufruf beim Programm an: der Pfad in Anführungszeichen statt %1
            var start = WinShell.BuildOpenWith(call.Program, call.Arguments, call.Path, call.WorkingDir);
            Assert.Equal("-view \"" + file + "\"", start.Arguments);
            Assert.Equal(a, start.WorkingDirectory);
            Pump.Until(() => true);
            Assert.Empty(w.OwnedWindows.OfType<ViewerWindow>());

            // ohne passende Regel: eingebauter Betrachter
            Select(rt, "notiz.txt");
            Press(w, Key.F3, PhysicalKey.F3);
            var v = WaitForViewer(w);
            Pump.Until(() => v.View.Mode == ViewerKind.Text);
            Assert.Single(p.OpenWithCalls);
            w.Close();
        }

        [AvaloniaFact]
        public void ShiftF3_AlwaysBuiltin()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            Utf8File(a, "rechnung.pdf", "%PDF-1.4 Inhalt");
            var settings = new AppSettings();
            settings.Tools.Viewers.Add(new ToolRule { Extensions = "pdf", Program = "leser.exe" });
            var (w, rt, p) = Open(env, a, settings);
            Select(rt, "rechnung.pdf");

            Press(w, Key.F3, PhysicalKey.F3, RawInputModifiers.Shift);
            var v = WaitForViewer(w);
            WaitText(v);

            Assert.Equal(new[] { "%PDF-1.4 Inhalt" }, v.View.TextView.VisibleLines());
            Assert.Equal(Path.Combine(a, "rechnung.pdf"), v.CurrentPath);
            Assert.Empty(p.OpenWithCalls);
            w.Close();
        }

        [AvaloniaFact]
        public void F4_NoRule_EditWithDefault()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "notiz.txt", "liesmich.md", "ordner.md");
            File.Delete(Path.Combine(a, "ordner.md"));
            Directory.CreateDirectory(Path.Combine(a, "ordner.md"));
            var settings = new AppSettings();
            settings.Tools.Editors.Add(new ToolRule { Extensions = "md", Program = "editor.exe", Arguments = "%1 -neu" });
            var (w, rt, p) = Open(env, a, settings);

            Select(rt, "notiz.txt");
            Press(w, Key.F4, PhysicalKey.F4);
            Pump.Until(() => p.Edited.Count == 1);
            Assert.Equal(Path.Combine(a, "notiz.txt"), Assert.Single(p.Edited));
            Assert.Empty(p.OpenWithCalls);

            // mit passender Editorregel das eigene Programm
            Select(rt, "liesmich.md");
            Press(w, Key.F4, PhysicalKey.F4);
            Pump.Until(() => p.OpenWithCalls.Count == 1);
            Assert.Equal(("editor.exe", "%1 -neu", Path.Combine(a, "liesmich.md"), a), Assert.Single(p.OpenWithCalls));

            // Ordner: F4 tut nichts, F3 nennt den Grund
            Select(rt, "ordner.md");
            Press(w, Key.F4, PhysicalKey.F4);
            Press(w, Key.F3, PhysicalKey.F3);
            Pump.Until(() => MessageOf(w) == "Ordner lassen sich nicht ansehen.");
            Assert.Single(p.Edited);
            Assert.Single(p.OpenWithCalls);
            Assert.Empty(w.OwnedWindows.OfType<ViewerWindow>());
            w.Close();
        }

        // ---- Betrachterfenster ----

        [AvaloniaFact]
        public void Viewer_NP_NextPrevFile()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            Utf8File(a, "eins.txt", "1");
            Utf8File(a, "zwei.txt", "2");
            Utf8File(a, "drei.txt", "3");
            Directory.CreateDirectory(Path.Combine(a, "ordner"));
            var (w, rt, p) = Open(env, a);
            Select(rt, "eins.txt");                                     // Reihenfolge im Panel: ordner, drei, eins, zwei

            Press(w, Key.F3, PhysicalKey.F3);
            var v = WaitForViewer(w);
            WaitText(v);
            Assert.Equal(new[] { "1" }, v.View.TextView.VisibleLines());
            Assert.Equal("2 / 3", v.PositionText.Text);

            Press(v, Key.N, PhysicalKey.N);
            Pump.Until(() => v.CurrentPath == Path.Combine(a, "zwei.txt") && v.View.TextView.VisibleLines().SequenceEqual(new[] { "2" }));
            Assert.Contains("zwei.txt", v.Title);
            Assert.Equal("3 / 3", v.PositionText.Text);

            Press(v, Key.N, PhysicalKey.N);                              // schon die letzte: bleibt, mit Hinweis
            Pump.Until(() => v.InfoText.Text == "Letzte Datei");
            Assert.Equal(Path.Combine(a, "zwei.txt"), v.CurrentPath);

            Press(v, Key.P, PhysicalKey.P);
            Press(v, Key.P, PhysicalKey.P);
            Pump.Until(() => v.CurrentPath == Path.Combine(a, "drei.txt") && v.View.TextView.VisibleLines().SequenceEqual(new[] { "3" }));
            Press(v, Key.P, PhysicalKey.P);
            Pump.Until(() => v.InfoText.Text == "Erste Datei");
            Assert.Equal(Path.Combine(a, "drei.txt"), v.CurrentPath);
            Assert.False(p.ReadOnUiThread);
            w.Close();
        }

        [AvaloniaFact]
        public void Viewer_F7_FindsAndScrolls()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            var text = new StringBuilder();
            for (int i = 0; i < 5000; i++)
                text.Append(i switch { 4000 => "hier ist die Nadel", 4500 => "noch eine NADEL", _ => "Zeile " + i }).Append('\n');
            Utf8File(a, "gross.txt", text.ToString());
            var (w, rt, p) = Open(env, a);
            Select(rt, "gross.txt");
            Press(w, Key.F3, PhysicalKey.F3);
            var v = WaitForViewer(w);
            WaitText(v);
            var tv = v.View.TextView;
            Assert.Equal(0, tv.TopLine);
            Assert.Equal(-1, tv.HighlightLine);

            // F7: Eingabezeile mit Fokus; was man tippt, landet darin (n blättert hier nicht zur nächsten Datei)
            Press(v, Key.F7, PhysicalKey.F7);
            Pump.Until(() => v.SearchBar.IsVisible && v.SearchBox.IsFocused);
            Type(v, "nadel");
            Assert.Equal("nadel", v.SearchBox.Text);
            Assert.Equal(Path.Combine(a, "gross.txt"), v.CurrentPath);

            // Enter: erster Treffer (ohne Groß-/Kleinschreibung), sichtbar und hervorgehoben
            Press(v, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => tv.HighlightLine == 4000);
            Pump.Until(() => tv.VisibleLines().Contains("hier ist die Nadel"));
            Assert.InRange(4000, tv.TopLine, tv.TopLine + tv.PageLines - 1);

            // Umschalt+F7: weitersuchen
            Press(v, Key.F7, PhysicalKey.F7, RawInputModifiers.Shift);
            Pump.Until(() => tv.HighlightLine == 4500);
            Assert.InRange(4500, tv.TopLine, tv.TopLine + tv.PageLines - 1);
            Press(v, Key.F7, PhysicalKey.F7, RawInputModifiers.Shift);
            Pump.Until(() => v.InfoText.Text == "„nadel“ nicht gefunden");
            Assert.Equal(4500, tv.HighlightLine);

            // Esc schließt erst die Eingabezeile, dann das Fenster
            v.SearchBox.Focus();
            Press(v, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !v.SearchBar.IsVisible && tv.IsKeyboardFocusWithin);
            Assert.True(v.IsVisible);
            PressClosing(v);
            Assert.False(p.ReadOnUiThread);
            w.Close();
        }

        [AvaloniaFact]
        public void Viewer_Image_ZoomKeys()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            File.WriteAllBytes(Path.Combine(a, "bild.png"), Png);
            var (w, rt, p) = Open(env, a);
            Select(rt, "bild.png");
            Press(w, Key.F3, PhysicalKey.F3);
            var v = WaitForViewer(w);
            Pump.Until(() => v.View.Mode == ViewerKind.Image && v.View.HasImage);
            Assert.True(v.View.ZoomFits);
            double fit = v.View.Zoom;

            Press(v, Key.OemPlus, PhysicalKey.Equal);                     // +
            Assert.Equal(fit * 1.25, v.View.Zoom, 6);
            Assert.False(v.View.ZoomFits);
            Press(v, Key.Add, PhysicalKey.NumPadAdd);                     // Ziffernblock +
            Assert.Equal(fit * 1.25 * 1.25, v.View.Zoom, 6);
            Press(v, Key.OemMinus, PhysicalKey.Minus);                    // -
            Assert.Equal(fit * 1.25, v.View.Zoom, 6);
            Press(v, Key.D0, PhysicalKey.Digit0);                         // 0: wieder eingepasst
            Assert.True(v.View.ZoomFits);
            Assert.Equal(fit, v.View.Zoom, 6);

            // Strg+Mausrad zoomt
            var area = v.View.ImageArea;
            Point at = area.TranslatePoint(new Point(area.Bounds.Width / 2, area.Bounds.Height / 2), v)!.Value;
            v.MouseWheel(at, new Vector(0, 1), RawInputModifiers.Control);
            Pump.Until(() => v.View.Zoom > fit);
            Assert.False(v.View.ZoomFits);

            // 2: Hex, 1: Text, 3: wieder das Bild
            Press(v, Key.D2, PhysicalKey.Digit2);
            Pump.Until(() => v.View.Mode == ViewerKind.Hex && v.View.TextView.VisibleLines().Count > 0);
            Assert.StartsWith("00000000  89 50 4E 47 0D 0A 1A 0A", v.View.TextView.VisibleLines()[0]);
            Press(v, Key.D1, PhysicalKey.Digit1);
            Pump.Until(() => v.View.Mode == ViewerKind.Text);
            Press(v, Key.D3, PhysicalKey.Digit3);
            Pump.Until(() => v.View.Mode == ViewerKind.Image && v.View.HasImage);
            Assert.False(p.ReadOnUiThread);
            w.Close();
        }

        [AvaloniaFact]
        public void Viewer_BinaryFile_ShowsHex_WrapAndTextKeys()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            File.WriteAllBytes(Path.Combine(a, "daten.bin"), Enumerable.Range(0, 40).Select(i => (byte)i).ToArray());
            var (w, rt, p) = Open(env, a);
            Select(rt, "daten.bin");
            Press(w, Key.F3, PhysicalKey.F3);
            var v = WaitForViewer(w);
            Pump.Until(() => v.View.Mode == ViewerKind.Hex && v.View.TextView.VisibleLines().Count == 3);

            Assert.Equal("00000000  00 01 02 03 04 05 06 07  08 09 0A 0B 0C 0D 0E 0F  ................", v.View.TextView.VisibleLines()[0]);
            Assert.StartsWith("00000020  20 21 22 23 24 25 26 27", v.View.TextView.VisibleLines()[2]);
            Assert.Contains("40 Bytes", v.View.Status);

            Press(v, Key.W, PhysicalKey.W);                               // Zeilenumbruch an/aus
            Assert.True(v.View.Wrap);
            Assert.Contains("Umbruch", v.View.Status);
            Press(v, Key.W, PhysicalKey.W);
            Assert.False(v.View.Wrap);

            Press(v, Key.D1, PhysicalKey.Digit1);                         // als Text (Steuerzeichen als Leerzeichen)
            Pump.Until(() => v.View.Mode == ViewerKind.Text && v.View.IndexComplete);
            Press(v, Key.F7, PhysicalKey.F7);                             // Suche geht in der Textansicht
            Pump.Until(() => v.SearchBox.IsFocused);
            Press(v, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !v.SearchBar.IsVisible);
            Press(v, Key.D2, PhysicalKey.Digit2);
            Pump.Until(() => v.View.Mode == ViewerKind.Hex && v.View.TextView.VisibleLines().Count == 3);
            Assert.False(p.ReadOnUiThread);
            w.Close();
        }

        [AvaloniaFact]
        public void Viewer_LockedFile_ShowsMessage()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            string locked = Utf8File(a, "gesperrt.txt", "geheim");
            Utf8File(a, "offen.txt", "lesbar");
            var (w, rt, p) = Open(env, a);
            Select(rt, "gesperrt.txt");

            using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Press(w, Key.F3, PhysicalKey.F3);
                var v = WaitForViewer(w);
                Pump.Until(() => v.View.Message != null);
                Assert.Equal("gesperrt.txt lässt sich nicht anzeigen: Wird gerade von einem anderen Programm oder Benutzer verwendet", v.View.Message);
                Assert.True(v.View.MessageText.IsEffectivelyVisible);
                Assert.Empty(v.View.TextView.VisibleLines());

                // das Fenster bleibt bedienbar: N zeigt die nächste Datei
                Press(v, Key.N, PhysicalKey.N);
                WaitText(v);
                Assert.Equal(new[] { "lesbar" }, v.View.TextView.VisibleLines());
                Assert.Null(v.View.Message);
                Assert.False(v.View.MessageText.IsEffectivelyVisible);
            }
            Assert.False(p.ReadOnUiThread);
            w.Close();
        }

        [AvaloniaFact]
        public void Viewer_KeyThree_LargeFileWithoutImageHeader_Message()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            using (var f = new FileStream(Path.Combine(a, "gross.bin"), FileMode.CreateNew))
                f.SetLength(ViewerView.MaxUnknownImageBytes + 1);               // nur Nullbytes: kein Bildkopf
            var (w, rt, p) = Open(env, a);
            Select(rt, "gross.bin");
            Press(w, Key.F3, PhysicalKey.F3);
            var v = WaitForViewer(w);
            Pump.Until(() => v.View.Mode == ViewerKind.Hex && v.View.TextView.VisibleLines().Count > 0);

            // 3: als Bild – ohne Bildkopf und über der Grenze wird nicht dekodiert, sondern gemeldet
            Press(v, Key.D3, PhysicalKey.Digit3);
            Pump.Until(() => v.View.Message != null);
            Assert.Equal("gross.bin lässt sich nicht anzeigen: Kein unterstütztes Bildformat", v.View.Message);
            Assert.False(v.View.HasImage);

            // 2: wieder Hex, ohne Meldung
            Press(v, Key.D2, PhysicalKey.Digit2);
            Pump.Until(() => v.View.Mode == ViewerKind.Hex && v.View.Message == null && v.View.TextView.VisibleLines().Count > 0);
            Assert.False(p.ReadOnUiThread);
            w.Close();
        }

        [AvaloniaFact]
        public void Decode_MemoryLimited_Cancellable()
        {
            L.Init("de");
            byte[] png = (byte[])Png.Clone();
            int opened = 0;

            // abgebrochen: die Datei wird gar nicht erst geöffnet
            using (var cancelled = new System.Threading.CancellationTokenSource())
            {
                cancelled.Cancel();
                Assert.Throws<OperationCanceledException>(() => ViewerView.Decode(() => { opened++; return new MemoryStream(png); }, cancelled.Token));
                Assert.Equal(0, opened);
            }

            // nicht suchbarer, endloser Datenstrom: nur bis zur Grenze kopiert, dann Meldung statt alles im Speicher
            var endless = new EndlessZeros();
            var e = Assert.Throws<InvalidDataException>(() => ViewerView.Decode(() => endless, default, maxBytes: 1000, maxUnknownBytes: 500));
            Assert.StartsWith("Bild zu groß zum Anzeigen (über ", e.Message);
            Assert.InRange(endless.ReadBytes, 1001, 1000 + 81920);

            // unbekannter Kopf über der Grenze für Unbekanntes: kein Dekodieren
            e = Assert.Throws<InvalidDataException>(() => ViewerView.Decode(() => new MemoryStream(new byte[600]), default, maxBytes: 1000, maxUnknownBytes: 500));
            Assert.Equal("Kein unterstütztes Bildformat", e.Message);

            // erkannter Kopf mit zu vielen Bildpunkten (PNG 20000 × 20000): Meldung mit der Größe
            png[16] = 0; png[17] = 0; png[18] = 0x4E; png[19] = 0x20;
            png[20] = 0; png[21] = 0; png[22] = 0x4E; png[23] = 0x20;
            e = Assert.Throws<InvalidDataException>(() => ViewerView.Decode(() => new MemoryStream(png), default));
            Assert.Equal("Bild zu groß zum Anzeigen (20000 × 20000 Bildpunkte)", e.Message);

            // ein normales Bild wird dekodiert
            var ok = ViewerView.Decode(() => new MemoryStream(Png), default);
            Assert.Equal(new PixelSize(1, 1), ok.Original);
            ok.Bitmap.Dispose();
        }

        [AvaloniaFact]
        public void Viewer_ShowCancelled_StatusReset()
        {
            L.Init("de");
            using var env = new TestEnv();
            string a = env.Folder("a");
            string file = Utf8File(a, "notiz.txt", "Zeile eins");
            using var gate = new System.Threading.ManualResetEventSlim(false);
            var p = new FakePlatform { OpenGate = gate };
            var view = new ViewerView();
            view.Init(p.Fs);
            var window = new Window { Content = view, Width = 600, Height = 400 };
            window.Show();

            // Abbruch, während das Lesen des Anfangs noch hängt: sofort fertig, Statuszeile leer, nichts gezeigt
            using var cts = new System.Threading.CancellationTokenSource();
            var shown = view.ShowAsync(file, cts.Token);
            Assert.Equal("Wird gelesen …", view.Status);
            cts.Cancel();
            Pump.Until(() => shown.IsCompleted);
            Assert.Equal("", view.Status);
            Assert.Null(view.Message);
            Assert.Null(view.Mode);
            gate.Set();                                                         // das Lesen im Hintergrund endet: nichts ändert sich
            Pump.Until(() => true);
            Settle(50);
            Assert.Equal("", view.Status);
            Assert.Null(view.Mode);

            // schon abgebrochener Aufruf: ebenso
            shown = view.ShowAsync(file, cts.Token);
            Pump.Until(() => shown.IsCompleted);
            Assert.Equal("", view.Status);

            // der nächste Aufruf zeigt die Datei wie gewohnt
            shown = view.ShowAsync(file, default);
            Pump.Until(() => view.Mode == ViewerKind.Text && view.IndexComplete && view.TextView.VisibleLines().Count == 1);
            Assert.Contains("1 Zeilen", view.Status);
            Assert.False(p.ReadOnUiThread);
            window.Close();
        }

        static void Settle(int ms)
        {
            System.Threading.Thread.Sleep(ms);
            Pump.Until(() => true);
        }

        /// <summary>Ein nicht suchbarer Datenstrom ohne Ende (Nullbytes), wie eine Quelle, deren Größe man nicht kennt.</summary>
        sealed class EndlessZeros : Stream
        {
            public long ReadBytes;
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }

            public override int Read(byte[] buffer, int offset, int count)
            {
                Array.Clear(buffer, offset, count);
                ReadBytes += count;
                return count;
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        // ---- Einstellungen ----

        [AvaloniaFact]
        public void Settings_ProgramsGroup_AddRule_Saved()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "rechnung.pdf");
            var (w, rt, p) = Open(env, a);

            Press(w, Key.OemComma, PhysicalKey.Comma, RawInputModifiers.Control);   // Strg+,
            w.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
            SettingsWindow? s = null;
            Pump.Until(() => (s = Overlays(w).Current as SettingsWindow) != null && s.SearchBox.IsFocused);

            // die Gruppe ist über die Suche zu finden; Enter springt zu „Betrachter hinzufügen“, Enter legt eine Regel an
            Type(w, "betrachter");
            Pump.Until(() => s!.VisibleOptions.SequenceEqual(new[] { "viewers" }));
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => s!.AddViewerButton.IsFocused);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => s!.ViewerRows.Count == 1 && s.ViewerRows[0].Extensions.IsFocused);

            // Endungen, Tab, Programm (getippt statt gewählt), Argumente
            Type(w, "pdf");
            Press(w, Key.Tab, PhysicalKey.Tab);
            Pump.Until(() => s!.ViewerRows[0].Program.IsFocused);
            Type(w, "leser");
            Press(w, Key.Tab, PhysicalKey.Tab);
            Pump.Until(() => s!.ViewerRows[0].Browse.IsFocused);           // „…“ wählt per Dateiauswahl
            Press(w, Key.Tab, PhysicalKey.Tab);
            Pump.Until(() => s!.ViewerRows[0].Arguments.IsFocused);
            Assert.Equal("%1", s!.ViewerRows[0].Arguments.Text);
            Press(w, Key.A, PhysicalKey.A, RawInputModifiers.Control);       // alles markieren, überschreiben
            w.KeyTextInput("-view %1");
            Pump.Until(() => s.ViewerRows[0].Arguments.Text == "-view %1");

            ToolRule rule = Assert.Single(rt.Services.Settings.Tools.Viewers);
            Assert.Equal(("pdf", "leser", "-view %1"), (rule.Extensions, rule.Program, rule.Arguments));
            Pump.Until(() => env.Peek<AppSettings>(SettingsStore.SettingsFile).Tools.Viewers is [{ Extensions: "pdf", Program: "leser", Arguments: "-view %1" }]);

            // ohne Suchwort wieder alle Optionen; ein Editor dazu, dann wieder entfernt
            s.SearchBox.Text = "";
            Pump.Until(() => s.VisibleOptions.Contains("editors") && s.AddEditorButton.IsEffectivelyVisible);
            s.AddEditorButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => s.EditorRows.Count == 1 && s.EditorRows[0].Extensions.IsFocused);
            Type(w, "md");
            Pump.Until(() => env.Peek<AppSettings>(SettingsStore.SettingsFile).Tools.Editors is [{ Extensions: "md", Program: "", Arguments: "%1" }]);
            s.EditorRows[0].Remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => s.EditorRows.Count == 0);
            Assert.Empty(rt.Services.Settings.Tools.Editors);
            Pump.Until(() => env.Peek<AppSettings>(SettingsStore.SettingsFile) is { Tools.Editors: [], Tools.Viewers.Count: 1 });

            // die Regel wirkt gleich: F3 auf der PDF-Datei startet das Programm
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => Overlays(w).Current == null);
            Select(rt, "rechnung.pdf");
            Press(w, Key.F3, PhysicalKey.F3);
            Pump.Until(() => p.OpenWithCalls.Count == 1);
            Assert.Equal(("leser", "-view %1", Path.Combine(a, "rechnung.pdf"), a), Assert.Single(p.OpenWithCalls));
            w.Close();
        }
    }
}
