using System;
using System.IO;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading;
using Aitri.Controls;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Ordnergrößen in der Oberfläche (Konzept 5.2): die Größenzelle („…“ beim Berechnen, „mind. …“ bei nicht lesbarem Unterordner, Tooltip),
    /// die Tasten (Leertaste, Alt+Umschalt+Enter, Esc) im Hauptfenster und die Belegung in beiden Vorlagen. In der Sprach-Sammlung wegen
    /// Textvergleichen.
    /// </summary>
    public sealed class FolderSizeUiTests : IDisposable
    {
        public FolderSizeUiTests() => L.Init("de");
        public void Dispose() => L.Init(L.Detect());

        static FileItem Folder(string name = "Rechnungen") => new(new FileEntry { Name = name, Kind = EntryKind.Directory });

        /// <summary>
        /// Setzt, was der Tab sonst setzt (die Setter sind intern im Kern): berechnete Größe und „wartend“. Die Größe „mind. …“ mit nicht
        /// lesbarem Unterordner lässt sich am echten Dateisystem nicht verlässlich herstellen (der Kern prüft sie mit einem Ersatz-Dateisystem).
        /// </summary>
        static void Set(FileItem item, FolderSize? size, bool pending)
        {
            BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            typeof(FileItem).GetProperty(nameof(FileItem.DirSize), any)!.GetSetMethod(nonPublic: true)!.Invoke(item, [size]);
            typeof(FileItem).GetProperty(nameof(FileItem.DirSizePending), any)!.GetSetMethod(nonPublic: true)!.Invoke(item, [pending]);
        }

        [Fact]
        public void SizeCell_PendingEllipsis_AtLeastPrefixAndTooltip()
        {
            var c = System.Globalization.CultureInfo.GetCultureInfo("de");
            FileItem item = Folder();

            // nicht berechnet: „<Ordner>“, ohne Hinweis
            Assert.Equal("<Ordner>", FileColumns.CellText(item, FileColumns.Size, c, splitExt: false));
            Assert.Null(FileColumns.TipOf(item));

            // wartet oder wird berechnet: „…“
            Set(item, null, pending: true);
            Assert.Equal("…", FileColumns.CellText(item, FileColumns.Size, c, splitExt: false));
            Assert.Null(FileColumns.TipOf(item));

            // fertig: die Größe, im Tooltip die Zahl der Dateien
            Set(item, new FolderSize(3 * 1024 * 1024, 1234, false, null), pending: false);
            string size = Format.Size(3 * 1024 * 1024, c);
            Assert.Equal(size, FileColumns.CellText(item, FileColumns.Size, c, splitExt: false));
            Assert.Equal("Dateien: 1.234", FileColumns.TipOf(item));

            // ein Unterordner war nicht lesbar: „mind. …“, der Tooltip nennt ihn
            Set(item, new FolderSize(3 * 1024 * 1024, 7, true, L.F("Nicht lesbar: {0}", "Rechnungen\\Gesperrt")), pending: false);
            Assert.Equal("mind. " + size, FileColumns.CellText(item, FileColumns.Size, c, splitExt: false));
            Assert.Equal("Dateien: 7\nNicht lesbar: Rechnungen\\Gesperrt", FileColumns.TipOf(item));

            // Dateien zeigen ihre eigene Größe; „..“ nichts
            var file = new FileItem(new FileEntry { Name = "a.txt", Size = 2048 });
            Assert.Equal(Format.Size(2048, c), FileColumns.CellText(file, FileColumns.Size, c, splitExt: false));
            Assert.Null(FileColumns.TipOf(file));
            var parent = new FileItem(new FileEntry { Name = "..", Kind = EntryKind.Directory }, isParent: true);
            Assert.Equal("", FileColumns.CellText(parent, FileColumns.Size, c, splitExt: false));
            Assert.Null(FileColumns.TipOf(parent));
        }

        [Theory]
        [InlineData("commander", "Alt+Shift+Enter")]
        [InlineData("mac", "Meta+Alt+S")]
        public void KeyMaps_Space_IsToggleSize_InsertIsToggle_BothTemplates(string template, string sizesAll)
        {
            KeyMap m = KeyMap.FromTemplate(template);
            Assert.Equal("sel.toggleSize", m.Lookup(KeyChord.Parse("Space")));
            Assert.Equal(new[] { KeyChord.Parse("Space") }, m.For("sel.toggleSize"));
            Assert.Equal("dir.sizesAll", m.Lookup(KeyChord.Parse(sizesAll)));
            Assert.Empty(m.Conflicts());
            // „Markieren“ behält seine Taste, die Leertaste gehört ihm nicht mehr
            Assert.DoesNotContain(KeyChord.Parse("Space"), m.For("sel.toggle"));
            Assert.Equal(KeyChord.Parse(template == "commander" ? "Insert" : "Meta+Shift+Space"), Assert.Single(m.For("sel.toggle")));
        }

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
        {
            w.KeyPress(key, mods, physical, null);
            w.KeyRelease(key, mods, physical, null);
            Pump.Until(() => true);
        }

        /// <summary>
        /// Im Hauptfenster: die Leertaste markiert den Ordner und startet seine Berechnung (der Ordner hängt: „…“), Esc in der Liste bricht
        /// sie ab (nichts bleibt „wartend“); danach rechnet Alt+Umschalt+Enter alle Ordner, die Zelle zeigt die Größe, die Statuszeile die Summe.
        /// </summary>
        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void SpaceMeasures_EscCancels_AltShiftEnterMeasuresAll()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            string sub = Directory.CreateDirectory(Path.Combine(a, "sub")).FullName;
            File.WriteAllBytes(Path.Combine(sub, "x.bin"), new byte[2048]);
            var gate = new ManualResetEventSlim(false);
            try
            {
                env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
                env.Session(a, a);
                var rt = env.Start(new HangingPlatform(sub, gate));   // unter „sub“ hängt das Lesen wie bei einem Netzlaufwerk
                var w = App.CreateMainWindow(rt);
                w.Show();
                Pump.Loaded(rt);
                PanelTab tab = rt.Ws.Left.Active;
                Assert.True(tab.View.TrySelect("sub"));
                FileItem folder = tab.View.Current!;

                Press(w, Key.Space, PhysicalKey.Space);
                Pump.Until(() => tab.Measuring);
                Assert.True(folder.Marked);
                Assert.True(folder.DirSizePending);
                Assert.Equal("…", FileColumns.CellText(folder, FileColumns.Size, FileColumns.Culture, splitExt: false));
                Assert.Equal("eins.txt", tab.View.Current!.Entry.Name);   // eine Zeile weiter

                // Esc in der Liste (ohne Filter, ohne Laden) bricht ab
                Press(w, Key.Escape, PhysicalKey.Escape);
                Pump.Until(() => !tab.Measuring);
                Assert.False(folder.DirSizePending);
                Assert.Null(folder.DirSize);
                Assert.True(folder.Marked);   // die Markierung bleibt

                // Alt+Umschalt+Enter: alle Ordner; das Lesen geht jetzt durch
                gate.Set();
                Press(w, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Alt | RawInputModifiers.Shift);
                Pump.Until(() => folder.DirSize != null && !tab.Measuring);
                Assert.Equal(new FolderSize(2048, 1, false, null), folder.DirSize);
                Assert.Equal(Format.Size(2048, FileColumns.Culture), FileColumns.CellText(folder, FileColumns.Size, FileColumns.Culture, splitExt: false));
                Assert.Equal(1, tab.View.Summary().Marked);
                Assert.Equal(2048, tab.View.Summary().MarkedBytes);   // die Summe der Markierung enthält den berechneten Ordner
                w.Close();
            }
            finally { gate.Set(); }
        }
    }
}
