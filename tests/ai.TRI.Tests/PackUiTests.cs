using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using Aitri.Controls;
using Aitri.Dialogs;
using Aitri.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Packen (Alt+F5) und Entpacken (Alt+F9) durch das echte Hauptfenster (Konzept 5.1): Dialoge mit Vorschlag (Ziel im anderen Panel), nur mit
    /// der Tastatur bedienbar, Auftrag in der Warteschlange; Ziehen aus einem zip-Tab ins andere Panel entpackt; Tasten in beiden Vorlagen.
    /// Das Dateisystem wird nie auf dem UI-Thread angefasst (<see cref="FakePlatform.FsUiThreadCalls"/>).
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class PackUiTests : IDisposable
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

        /// <summary>Alt+Buchstabe wie auf der Tastatur (die Zugriffstaste wertet das Zeichen der Taste aus).</summary>
        static void Alt(TopLevel w, Key key, PhysicalKey physical) => Press(w, key, physical, RawInputModifiers.Alt, key.ToString().ToLowerInvariant());

        static T Find<T>(Control c, string name) where T : Control => c.FindControl<T>(name) ?? throw new InvalidOperationException(name);

        static OverlayHost Overlays(Window w) => Find<OverlayHost>(w, "Overlays");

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

        static FileListControl ListOf(Window w, string panel) => Find<FilePanel>(w, panel).FindControl<FileListControl>("List")
            ?? throw new InvalidOperationException(panel);

        /// <summary>Archiv.zip in <paramref name="dir"/>: Notiz.txt, Rechnungen\R-1043.pdf, Rechnungen\R-1100.pdf (oben zwei Einträge).</summary>
        static string MakeZip(string dir)
        {
            string path = Path.Combine(dir, "Archiv.zip");
            using (var za = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                Add(za, "Notiz.txt", "Zeile eins");
                Add(za, "Rechnungen/R-1043.pdf", "%PDF-1.4 eins");
                Add(za, "Rechnungen/R-1100.pdf", "%PDF-1.4 zwei");
            }
            return path;
        }

        static void Add(ZipArchive za, string name, string text)
        {
            using var w = new StreamWriter(za.CreateEntry(name).Open(), new UTF8Encoding(false));
            w.Write(text);
        }

        static string[] Entries(string zip)
        {
            using ZipArchive za = ZipFile.OpenRead(zip);
            return za.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        }

        [AvaloniaFact]
        public void AltF5_Dialog_PackIntoOtherPanel()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            Directory.CreateDirectory(Path.Combine(a, "Rechnungen"));
            File.WriteAllText(Path.Combine(a, "Rechnungen", "R-1043.pdf"), "%PDF-1.4");
            var (w, rt, p) = Open(env, a, b);
            Select(rt, "Rechnungen");

            Press(w, Key.F5, PhysicalKey.F5, RawInputModifiers.Alt);
            var dlg = WaitForOverlay<PackDialog>(w);
            Assert.Equal(Path.Combine(b, "Rechnungen.zip"), dlg.TargetBox.Text);
            Assert.Contains("Rechnungen", dlg.SummaryText, StringComparison.Ordinal);
            Assert.Equal(ZipCompression.Normal, dlg.Compression);
            Pump.Until(() => dlg.TargetBox.IsFocused);

            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            var job = WaitForJob<ZipPackJob>(rt);
            Assert.Equal(a, job.Request.BaseDir);
            Assert.Equal(new[] { "Rechnungen/", "Rechnungen/R-1043.pdf" }, Entries(Path.Combine(b, "Rechnungen.zip")));
            Assert.Empty(p.FsUiThreadCalls);
            w.Close();
        }

        [AvaloniaFact]
        public void AltF9_Dialog_SubfolderDefault_Unpacks()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            MakeZip(a);
            var (w, rt, p) = Open(env, a, b);
            Select(rt, "Archiv.zip");

            Press(w, Key.F9, PhysicalKey.F9, RawInputModifiers.Alt);
            var dlg = WaitForOverlay<UnpackDialog>(w);
            Assert.Equal(b, dlg.TargetBox.Text);
            Assert.True(dlg.IntoSubfolder);   // oben zwei Einträge: Vorgabe Unterordner
            Assert.Equal("in _Unterordner „Archiv“", dlg.SubfolderText);
            Pump.Until(() => dlg.TargetBox.IsFocused);

            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            var job = WaitForJob<ZipExtractJob>(rt);
            Assert.True(job.Request.IntoSubfolder);
            Assert.Equal("Zeile eins", File.ReadAllText(Path.Combine(b, "Archiv", "Notiz.txt")));
            Assert.Equal("%PDF-1.4 zwei", File.ReadAllText(Path.Combine(b, "Archiv", "Rechnungen", "R-1100.pdf")));
            Assert.Empty(p.FsUiThreadCalls);
            w.Close();
        }

        /// <summary>Beide Dialoge nur mit der Tastatur: Alt+O (ohne Komprimierung), Alt+D (direkt hinein), Enter bestätigt, Esc bricht ab.</summary>
        [AvaloniaFact]
        public void PackUnpack_KeyboardOnly()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            File.WriteAllText(Path.Combine(a, "Notiz.txt"), new string('x', 5000));
            var (w, rt, _) = Open(env, a, b);
            Select(rt, "Notiz.txt");

            // Esc: nichts gepackt
            Press(w, Key.F5, PhysicalKey.F5, RawInputModifiers.Alt);
            WaitForOverlay<PackDialog>(w);
            Press(w, Key.Escape, PhysicalKey.Escape);
            WaitClosed(w);
            Assert.Empty(rt.Services.Queue?.Jobs ?? []);

            // Alt+O: ungepackt; der Name ohne „.zip“ ist markiert und wird überschrieben
            Press(w, Key.F5, PhysicalKey.F5, RawInputModifiers.Alt);
            var pack = WaitForOverlay<PackDialog>(w);
            Pump.Until(() => pack.TargetBox.IsFocused);
            Assert.Equal("Notiz", pack.TargetBox.SelectedText);
            Alt(w, Key.O, PhysicalKey.O);
            Assert.Equal(ZipCompression.None, pack.Compression);
            pack.TargetBox.Focus();
            pack.TargetBox.SelectedText = "Paket";
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            var packJob = WaitForJob<ZipPackJob>(rt);
            string zip = Path.Combine(b, "Paket.zip");
            Assert.Equal(zip, packJob.Request.TargetZip);
            using (ZipArchive za = ZipFile.OpenRead(zip))
                Assert.Equal(za.Entries[0].Length, za.Entries[0].CompressedLength);   // ohne Komprimierung

            // ins rechte Panel (Tab), dort das neue zip entpacken: Alt+D „direkt hinein“, Ziel das linke Panel
            Press(w, Key.Tab, PhysicalKey.Tab);
            Pump.Until(() => rt.Ws.ActiveSide == Side.Right);
            Pump.Until(() => rt.Ws.Right.Active.View.TrySelect("Paket.zip"));
            File.Delete(Path.Combine(a, "Notiz.txt"));
            Press(w, Key.F9, PhysicalKey.F9, RawInputModifiers.Alt);
            var unpack = WaitForOverlay<UnpackDialog>(w);
            Assert.False(unpack.IntoSubfolder);   // oben ein Eintrag
            Alt(w, Key.U, PhysicalKey.U);
            Assert.True(unpack.IntoSubfolder);
            Alt(w, Key.D, PhysicalKey.D);
            Assert.False(unpack.IntoSubfolder);
            Press(w, Key.Enter, PhysicalKey.Enter);
            WaitClosed(w);
            WaitForJob<ZipExtractJob>(rt, 2);
            Assert.Equal(5000, new FileInfo(Path.Combine(a, "Notiz.txt")).Length);
            w.Close();
        }

        [AvaloniaFact]
        public void KeyMaps_PackUnpack_BothTemplates_NoConflict()
        {
            using var env = new TestEnv();
            var rt = env.Start(new FakePlatform());
            Assert.Contains(rt.Commands.All, d => d.Id == "zip.pack" && d.ModifiesFiles && d.Keywords.Contains("komprimieren", StringComparison.Ordinal));
            Assert.Contains(rt.Commands.All, d => d.Id == "zip.unpack" && d.ModifiesFiles && d.Keywords.Contains("entpacken", StringComparison.Ordinal));
            foreach (string template in KeyMapTemplates.Names)
            {
                KeyMap m = KeyMap.FromTemplate(template);
                Assert.Empty(m.Conflicts());
                bool mac = template == KeyMapTemplates.Mac;
                Assert.Equal("zip.pack", m.Lookup(KeyChord.Parse(mac ? "Meta+Alt+P" : "Alt+F5")));
                Assert.Equal("zip.unpack", m.Lookup(KeyChord.Parse(mac ? "Meta+Alt+X" : "Alt+F9")));
            }
        }

        /// <summary>
        /// Ziehen aus einem zip-Tab ins andere Panel = Entpacken der gezogenen Einträge (ohne Dialog, direkt in den Ordner des Panels); Umschalt
        /// verschiebt nicht – ein zip ist nur lesbar.
        /// </summary>
        [AvaloniaFact]
        public void Zip_DragToOtherPanel_Extracts()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            string zip = MakeZip(a);
            var (w, rt, p) = Open(env, a, b);
            Select(rt, "Archiv.zip");
            Press(w, Key.Enter, PhysicalKey.Enter);
            PanelTab tab = rt.Ws.Left.Active;
            Pump.Until(() => tab.List is ZipSource && tab.State == LoadState.Idle && tab.View.Visible.Count > 0);
            Select(rt, "Rechnungen");
            DataTransfer data = DragDropHandler.CreateZipData(tab, tab.View.MarkedOrCurrent()) ?? throw new InvalidOperationException("keine Daten");

            FileListControl right = ListOf(w, "RightPanel");
            var over = new DragEventArgs(DragDrop.DragOverEvent, data, right, new Point(20, right.Bounds.Height - 4), KeyModifiers.Shift)
            {
                DragEffects = DragDropEffects.Copy | DragDropEffects.Move,
            };
            right.RaiseEvent(over);
            Assert.Equal(DragDropEffects.Copy, over.DragEffects);   // auch mit Umschalt nur kopieren

            var drop = new DragEventArgs(DragDrop.DropEvent, data, right, new Point(20, right.Bounds.Height - 4), KeyModifiers.Shift);
            right.RaiseEvent(drop);
            Pump.Until(() => true);
            Assert.Null(Overlays(w).Current);   // ohne Dialog
            var job = WaitForJob<ZipExtractJob>(rt);
            Assert.Equal(b, job.Request.TargetDir);
            Assert.Equal("%PDF-1.4 eins", File.ReadAllText(Path.Combine(b, "Rechnungen", "R-1043.pdf")));
            Assert.Equal("%PDF-1.4 zwei", File.ReadAllText(Path.Combine(b, "Rechnungen", "R-1100.pdf")));
            Assert.False(File.Exists(Path.Combine(b, "Notiz.txt")));
            Assert.True(File.Exists(zip));   // das zip bleibt, wie es ist
            Assert.Empty(p.FsUiThreadCalls);
            w.Close();
        }
    }
}
