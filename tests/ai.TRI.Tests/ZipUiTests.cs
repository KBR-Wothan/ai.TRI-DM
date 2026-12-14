using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using Aitri.Controls;
using Aitri.Dialogs;
using Aitri.Viewer;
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
    /// zip-Archive an der Oberfläche (Konzept 5.1) durch das echte Hauptfenster: Enter öffnet das Archiv, Enter auf einer Datei darin zeigt
    /// sie im Betrachter (entpackt in den Temp-Ordner, gelöscht beim Schließen), Schnellansicht, Eigenschaften (Alt+Enter), verschlüsselte
    /// Einträge mit Schloss und Hinweis, Ziehen und Ablegen mit Grund, Temp-Ordner beim Beenden weg. Das Dateisystem wird nie auf dem
    /// UI-Thread angefasst (<see cref="FakePlatform.FsUiThreadCalls"/>).
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class ZipUiTests : IDisposable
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

        static void Press(TopLevel w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
        {
            w.KeyPress(key, mods, physical, null);
            w.KeyRelease(key, mods, physical, null);
            Pump.Until(() => true);
        }

        static void Enter(TopLevel w) => Press(w, Key.Enter, PhysicalKey.Enter);

        static void Select(AppRuntime rt, string name) => Assert.True(rt.Ws.Left.Active.View.TrySelect(name), name);

        static T Find<T>(Control c, string name) where T : Control => c.FindControl<T>(name) ?? throw new InvalidOperationException(name);

        static FilePanel PanelOf(Window w, string name) => Find<FilePanel>(w, name);

        static string MessageOf(Window w) => Find<TextBlock>(w, "MessageText").Text ?? "";

        static OverlayHost Overlays(Window w) => Find<OverlayHost>(w, "Overlays");

        /// <summary>Archiv.zip im Ordner: Notiz.txt (zwei Zeilen), Rechnungen\R-1043.pdf, Rechnungen\R-1100.pdf.</summary>
        static string MakeZip(string dir)
        {
            string path = Path.Combine(dir, "Archiv.zip");
            using (var za = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                Add(za, "Notiz.txt", "Zeile eins\r\nZeile zwei\r\n");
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

        /// <summary>Enter auf Archiv.zip im linken Panel; wartet, bis der Inhalt da ist.</summary>
        static PanelTab OpenZip(MainWindow w, AppRuntime rt)
        {
            Select(rt, "Archiv.zip");
            Enter(w);
            PanelTab tab = rt.Ws.Left.Active;
            Pump.Until(() => tab.List is ZipSource && tab.State == LoadState.Idle && tab.View.Visible.Count > 0);
            w.SyncPanels();
            Pump.Until(() => true);
            return tab;
        }

        static ViewerWindow WaitForViewer(Window owner)
        {
            ViewerWindow? v = null;
            Pump.Until(() => (v = owner.OwnedWindows.OfType<ViewerWindow>().FirstOrDefault(x => x.IsVisible)) != null);
            return v ?? throw new InvalidOperationException("kein Betrachter");
        }

        [AvaloniaFact]
        public void Zip_Enter_F3_ViewerShowsText_TempGoneAfterClose()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b", "rechts.txt");
            string zip = MakeZip(a);
            var (w, rt, p) = Open(env, a, b);
            PanelTab tab = OpenZip(w, rt);
            Assert.Equal(zip, tab.Path);
            Pump.Until(() => Find<PathBar>(PanelOf(w, "LeftPanel"), "PathLine").SegmentButtons.Any(s => Equals(s.Content, "Archiv.zip")));

            Select(rt, "Notiz.txt");
            Enter(w);   // Enter auf einer Datei im zip = Ansehen
            ViewerWindow v = WaitForViewer(w);
            Pump.Until(() => v.View.Mode == ViewerKind.Text && v.View.IndexComplete && v.View.TextView.VisibleLines().Count > 0);
            Assert.Equal(new[] { "Zeile eins", "Zeile zwei" }, v.View.TextView.VisibleLines());
            Assert.Contains("Notiz.txt", v.Title);
            string copy = v.CurrentPath;
            Assert.True(File.Exists(copy));
            Assert.NotEqual(Path.Combine(zip, "Notiz.txt"), copy);   // eine Kopie im Temp-Ordner …
            Assert.Equal(Path.Combine(zip, "Notiz.txt"), Find<TextBlock>(v, "FileText").Text);   // … gezeigt wird der Pfad im zip

            v.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump.Until(() => !v.IsVisible);
            Pump.Until(() => !File.Exists(copy));   // Betrachter zu: die Kopie ist weg

            // F3 ebenso; beim Beenden verschwindet der ganze Temp-Ordner
            Press(w, Key.F3, PhysicalKey.F3);
            ViewerWindow v2 = WaitForViewer(w);
            string? folder = rt.Services.ZipTemp?.Folder;
            Assert.NotNull(folder);
            Assert.True(File.Exists(v2.CurrentPath));
            Assert.Empty(p.FsUiThreadCalls);
            Assert.False(p.ReadOnUiThread);
            w.Close();
            Pump.Until(() => !Directory.Exists(folder));   // gelöscht im Hintergrund, das Beenden wartet nicht darauf
        }


        /// <summary>
        /// Die Ordneransicht eines zip zeigt eine Ebene wie ein Ordner: keine (immer leere) Spalte „Ordner“ – wie ein Listen-Tab ohne Fundstellen
        /// keine „Fundstelle“ hat. Flach (Strg+B) stehen die Einträge in verschiedenen Ordnern des Archivs: dann ist „Ordner“ da und gefüllt.
        /// </summary>
        [AvaloniaFact]
        public void Zip_FolderView_NoEmptyFolderColumn_FlatViewHasIt()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b", "rechts.txt");
            MakeZip(a);
            var (w, rt, _) = Open(env, a, b);
            PanelTab tab = OpenZip(w, rt);
            FilePanel panel = PanelOf(w, "LeftPanel");
            FileListControl list = Find<FileListControl>(panel, "List");
            ColumnHeader header = Find<ColumnHeader>(panel, "Header");
            Pump.Until(() => list.Slots.Length > 0 && header.DrawnTitles.Contains("Name"));
            Assert.Contains("folder", rt.Services.Settings.ListColumns);   // gewählt ist sie …
            Assert.DoesNotContain("folder", list.Slots.Select(s => s.Id));   // … gelegt nicht
            Assert.DoesNotContain("Ordner", header.DrawnTitles);

            // flach: Einträge aus verschiedenen Ordnern des Archivs, die Spalte ist da und gefüllt
            Press(w, Key.B, PhysicalKey.B, RawInputModifiers.Control);
            Pump.Until(() => tab.List is ZipSource { IsFlat: true } && tab.State == LoadState.Idle && tab.View.Visible.Count == 3);
            w.SyncPanels();
            Pump.Until(() => list.Slots.Any(s => s.Id == "folder") && header.DrawnTitles.Contains("Ordner"));
            FileItem r = tab.View.Visible.Single(i => i.Entry.Name == "R-1043.pdf");
            Pump.Until(() => list.DrawnText(r, "folder") == "Rechnungen");
        }
        [AvaloniaFact]
        public void Zip_QuickView_ShowsEntry()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b", "rechts.txt");
            MakeZip(a);
            var (w, rt, p) = Open(env, a, b);
            OpenZip(w, rt);
            Select(rt, "Notiz.txt");
            QuickView q = PanelOf(w, "RightPanel").Quick;

            Press(w, Key.Q, PhysicalKey.Q, RawInputModifiers.Control);
            Pump.Until(() => q.Viewer.Mode == ViewerKind.Text && q.Viewer.IndexComplete && q.Viewer.TextView.VisibleLines().Count > 0);
            Assert.Equal(new[] { "Zeile eins", "Zeile zwei" }, q.Viewer.TextView.VisibleLines());
            string copy = Assert.Single(q.LoadedPaths);
            Assert.EndsWith("Notiz.txt", copy);

            // ein Ordner im zip: Anzahl und Größe aus dem Inhaltsverzeichnis; die Kopie davor wird gelöscht
            Select(rt, "Rechnungen");
            w.SyncPanels();
            Pump.Until(() => q.InfoTitle == "Rechnungen" && q.InfoText.StartsWith("Dateien: 2", StringComparison.Ordinal));
            Pump.Until(() => !File.Exists(copy));
            Assert.Empty(p.FsUiThreadCalls);
            w.Close();
        }

        [AvaloniaFact]
        public void Zip_AltEnter_ShowsEntryInfo()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            MakeZip(a);
            var (w, rt, _) = Open(env, a, b);
            OpenZip(w, rt);
            Select(rt, "Notiz.txt");

            Press(w, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Alt);
            ZipEntryInfoDialog? d = null;
            Pump.Until(() => (d = Overlays(w).Current as ZipEntryInfoDialog) != null);
            ZipEntryInfoDialog info = Assert.IsType<ZipEntryInfoDialog>(d);
            Assert.Contains(("Pfad im zip", "Notiz.txt"), info.Lines);
            Assert.Contains(("Größe entpackt", "24 B"), info.Lines);
            Assert.Contains(("Verschlüsselt", "nein"), info.Lines);
            Assert.Contains(info.Lines, l => l.Label == "Archiv" && l.Value.EndsWith("Archiv.zip", StringComparison.Ordinal));
            Assert.Contains(info.Lines, l => l.Label == "Größe gepackt");

            Press(w, Key.Escape, PhysicalKey.Escape);   // nur per Tastatur wieder zu
            Pump.Until(() => Overlays(w).Current == null);
            w.Close();
        }

        [AvaloniaFact]
        public void Zip_EncryptedEntry_SymbolAndMessage()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            File.WriteAllBytes(Path.Combine(a, "Archiv.zip"), EncryptedZip());
            var (w, rt, _) = Open(env, a, b);
            PanelTab tab = OpenZip(w, rt);
            Select(rt, "geheim.txt");
            FileItem item = Assert.IsAssignableFrom<FileItem>(tab.View.Current);
            Assert.True(item.Encrypted);
            FileListControl list = PanelOf(w, "LeftPanel").FileList;
            Pump.Until(() => list.DrawnText(item, FileColumns.Name)?.StartsWith(FileColumns.Locked, StringComparison.Ordinal) == true);
            Assert.StartsWith("\U0001F512 geheim", list.DrawnText(item, FileColumns.Name));   // Schloss vor dem Namen

            // Hinweis „verschlüsselt“ beim Zeigen auf die Zeile
            Rect cell = list.NameCellRect(tab.View.Cursor) ?? throw new InvalidOperationException("Zeile nicht gezeichnet");
            w.MouseMove(list.TranslatePoint(cell.Center, w) ?? throw new InvalidOperationException("kein Punkt"));
            Pump.Until(() => Equals(ToolTip.GetTip(list), "verschlüsselt"));

            Press(w, Key.F3, PhysicalKey.F3);
            Pump.Until(() => MessageOf(w).Contains("verschlüsselt – mit einem anderen Programm entpacken", StringComparison.Ordinal));
            Assert.Empty(w.OwnedWindows.OfType<ViewerWindow>());
            w.Close();
        }

        /// <summary>
        /// Ablegen auf einem zip-Tab wird abgelehnt (ein zip ist nur lesbar, der Grund nennt das Packen); Ziehen aus dem zip ist Entpacken
        /// (<see cref="PackUiTests.Zip_DragToOtherPanel_Extracts"/>).
        /// </summary>
        [AvaloniaFact]
        public void Zip_DropOnZipTab_RefusedWithReason()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b", "neu.txt");
            MakeZip(a);
            var (w, rt, _) = Open(env, a, b);
            OpenZip(w, rt);
            var data = DragDropHandler.CreateData([Path.Combine(b, "neu.txt")]);
            FilePanel left = PanelOf(w, "LeftPanel");
            var drop = new DragEventArgs(DragDrop.DropEvent, data, left, new Point(10, 10), KeyModifiers.None) { DragEffects = DragDropEffects.Copy };
            left.RaiseEvent(drop);
            Pump.Until(() => MessageOf(w).Contains("zip-Archive lassen sich nicht ändern – neu packen (Alt+F5).", StringComparison.Ordinal));
            Assert.Equal(DragDropEffects.None, drop.DragEffects);
            Assert.Empty(rt.Services.Queue?.Jobs ?? []);
            w.Close();
        }

        [AvaloniaFact]
        public void KeyMaps_OpenArchive_BothTemplates_NoConflict()
        {
            using var env = new TestEnv();
            var rt = env.Start(new FakePlatform());
            Assert.Contains(rt.Commands.All, d => d.Id == "nav.openArchive" && d.KiDirect && d.Keywords.Contains("zip", StringComparison.Ordinal));
            Assert.Contains(rt.Commands.All, d => d.Id == "shell.properties");
            foreach (string template in KeyMapTemplates.Names)
            {
                KeyMap m = KeyMap.FromTemplate(template);
                Assert.Empty(m.Conflicts());
                bool mac = template == KeyMapTemplates.Mac;
                Assert.Equal("nav.openArchive", m.Lookup(KeyChord.Parse(mac ? "Meta+Alt+Down" : "Ctrl+PageDown")));
                Assert.Equal("shell.properties", m.Lookup(KeyChord.Parse(mac ? "Meta+I" : "Alt+Enter")));
                Assert.Equal("zip.pack", m.Lookup(KeyChord.Parse(mac ? "Meta+Alt+P" : "Alt+F5")));
            }
        }

        /// <summary>Ein zip mit einem als verschlüsselt (ZipCrypto) gekennzeichneten Eintrag, von Hand gebaut.</summary>
        static byte[] EncryptedZip()
        {
            byte[] name = Encoding.ASCII.GetBytes("geheim.txt");
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(0x04034b50u); w.Write((ushort)20); w.Write((ushort)1); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)0x21);
            w.Write(0u); w.Write(0u); w.Write(0u); w.Write((ushort)name.Length); w.Write((ushort)0);
            w.Write(name);
            uint cd = (uint)ms.Position;
            w.Write(0x02014b50u); w.Write((ushort)20); w.Write((ushort)20); w.Write((ushort)1); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)0x21);
            w.Write(0u); w.Write(0u); w.Write(0u); w.Write((ushort)name.Length); w.Write((ushort)0); w.Write((ushort)0);
            w.Write((ushort)0); w.Write((ushort)0); w.Write(0u); w.Write(0u);
            w.Write(name);
            uint size = (uint)ms.Position - cd;
            w.Write(0x06054b50u); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)1); w.Write(size); w.Write(cd); w.Write((ushort)0);
            w.Flush();
            return ms.ToArray();
        }
    }
}
