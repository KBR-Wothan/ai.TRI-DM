using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using Aitri.Controls;
using Aitri.Dialogs;
using Aitri.Testing;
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
    /// Listen-Tabs an der Oberfläche (Konzept 5.1): Tab-Titel und Spalte „Ordner“, eigene Spaltenauswahl, Esc bricht das Einlesen ab,
    /// Ablegen auf eine Liste wird abgelehnt, Umbenennen in der Liste im Ordner des Eintrags. Texte auf Deutsch.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class ListTabUiTests : IDisposable
    {
        public void Dispose() => L.Init(L.Detect());

        // ---- Hilfen ----

        /// <summary>Erwarteter Hinweis nach Esc in einer Liste – wie <c>PanelStatus.CancelledText</c>, mit der Taste, die das Fenster für „Neu laden“ nennt.</summary>
        internal static string CancelledText(PanelStatus status) => status.RefreshKey?.Invoke() is { Length: > 0 } key
            ? L.F("Von Ihnen abgebrochen (Esc oder „Abbrechen“) – Liste unvollständig, {0} startet neu", key)
            : L.T("Von Ihnen abgebrochen (Esc oder „Abbrechen“) – Liste unvollständig");

        /// <param name="width">Breite des Hauptfensters (breit genug, dass die Spalten der Liste nicht wegfallen).</param>
        static (MainWindow, AppRuntime) Open(TestEnv env, string left, string right, double width = 2000)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            env.Store.Save(SettingsStore.SessionFile, new SessionState
            {
                Width = width,
                LeftTabs = [new TabState { Path = left }],
                RightTabs = [new TabState { Path = right }],
            });
            var rt = env.Start(new FakePlatform());
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            return (w, rt);
        }

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
        {
            w.KeyPress(key, mods, physical, null);
            w.KeyRelease(key, mods, physical, null);
            Pump.Until(() => true);
        }

        static FilePanel PanelOf(Window w, string name) => w.FindControl<FilePanel>(name)!;
        static FileListControl ListOf(Window w, string panel) => PanelOf(w, panel).FindControl<FileListControl>("List")!;
        static ColumnHeader HeaderOf(Window w, string panel) => PanelOf(w, panel).FindControl<ColumnHeader>("Header")!;
        static OverlayHost Overlays(Window w) => w.FindControl<OverlayHost>("Overlays")!;
        static string MessageOf(Window w) => w.FindControl<TextBlock>("MessageText")!.Text ?? "";

        static T WaitForOverlay<T>(Window w) where T : Overlay
        {
            T? o = null;
            Pump.Until(() => (o = Overlays(w).Current as T) != null);
            return o!;
        }

        static string File(string dir, string name)
        {
            Directory.CreateDirectory(dir);
            string p = Path.Combine(dir, name);
            System.IO.File.WriteAllText(p, "x");
            return p;
        }

        /// <summary>Zeigt im aktiven Tab der Seite eine Liste und wartet, bis sie ganz eingelesen und angezeigt ist.</summary>
        static PanelTab ShowList(MainWindow w, AppRuntime rt, Side side, TestListSource source)
        {
            PanelTab tab = (side == Side.Left ? rt.Ws.Left : rt.Ws.Right).Active;
            _ = tab.ShowListAsync(source);
            Pump.Until(() => tab.State == LoadState.Idle && tab.IsList);
            w.SyncPanels();
            Pump.Until(() => true);
            return tab;
        }

        // ---- Titel und Spalte „Ordner“ ----

        /// <summary>
        /// S4-R37 (Final-Review Minor 5): in einem Suchergebnis mit Fundstellen fällt „Fundstelle“ zuletzt weg – bei der Vorgabebreite des
        /// Fensters (1180) bleibt sie sichtbar.
        /// </summary>
        [AvaloniaFact]
        public void ListTab_Hits_DefaultWidth_HitColumnVisible()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            File(Path.Combine(a, "A"), "Rechnung.pdf");
            var (w, rt) = Open(env, a, a, width: 1180);
            ShowList(w, rt, Side.Left, new TestListSource("Suche: rech", a,
                [TestListSource.Entry(Path.Combine(a, "A"), "Rechnung.pdf", hit: new Snippet("die Rechnung", [(4, 8)], 2))], hits: true));
            FileListControl list = ListOf(w, "LeftPanel");
            Pump.Until(() => list.Slots.Length > 0 && HeaderOf(w, "LeftPanel").DrawnTitles.Contains("Name"));
            Pump.Until(() => list.Slots.Any(s => s.Id == "hit") && HeaderOf(w, "LeftPanel").DrawnTitles.Contains("Fundstelle"));
            w.Close();
        }

        [AvaloniaFact]
        public void ListTab_ShowsTitleAndFolderColumn()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            string x = File(Path.Combine(a, "A"), "Rechnung.pdf");
            File(Path.Combine(a, "B", "C"), "Notiz.txt");
            var (w, rt) = Open(env, a, a);
            var strip = PanelOf(w, "LeftPanel").FindControl<TabStrip>("TabBar")!;
            Assert.Equal("a", strip.TitleOf(0));
            Assert.DoesNotContain("Ordner", HeaderOf(w, "LeftPanel").DrawnTitles);

            PanelTab tab = ShowList(w, rt, Side.Left, new TestListSource("Suche: rech", a,
                [TestListSource.Entry(Path.Combine(a, "A"), "Rechnung.pdf"), TestListSource.Entry(Path.Combine(a, "B", "C"), "Notiz.txt")]));

            Pump.Until(() => strip.TitleOf(0) == "Suche: rech");
            Assert.Equal(a, ToolTip.GetTip(strip.Items[0]));   // Hinweis: der Ausgangsordner
            FileListControl list = ListOf(w, "LeftPanel");
            Pump.Until(() => HeaderOf(w, "LeftPanel").DrawnTitles.Contains("Ordner"));
            Assert.Contains("folder", list.Slots.Select(s => s.Id));
            Assert.DoesNotContain("hit", list.Slots.Select(s => s.Id));   // ohne Fundstellen keine Spalte „Fundstelle“
            FileItem item = tab.View.Visible.Single(i => tab.PathOf(i) == x);
            Pump.Until(() => list.DrawnText(item, "folder") == "A");
            Assert.Equal(Path.Combine("B", "C"), list.DrawnText(tab.View.Visible.Single(i => i.Entry.Name == "Notiz.txt"), "folder"));
            // das andere Panel zeigt weiter seinen Ordner mit seinen Spalten
            Assert.DoesNotContain("Ordner", HeaderOf(w, "RightPanel").DrawnTitles);

            // eine Suche mit Fundstellen: die Spalte kommt dazu
            ShowList(w, rt, Side.Left, new TestListSource("Suche: rech", a,
                [TestListSource.Entry(Path.Combine(a, "A"), "Rechnung.pdf", hit: new Snippet("die Rechnung", [(4, 8)], 2))], hits: true));
            Pump.Until(() => list.Slots.Any(s => s.Id == "hit") && HeaderOf(w, "LeftPanel").DrawnTitles.Contains("Fundstelle"));
            item = Assert.Single(tab.View.Visible);
            Pump.Until(() => list.DrawnText(item, "hit") == "Seite 2: die Rechnung");
            w.Close();
        }

        [Fact]
        public void FileColumns_HitText_PageNoteAndMarks()
        {
            L.Init("de");
            var view = new DirectoryView(StringComparer.OrdinalIgnoreCase);
            string root = Path.GetTempPath();
            view.SetListEntries(
            [
                TestListSource.Entry(root, "a.pdf", hit: new Snippet("über die Rechnung", [(9, 8)], 12)),
                TestListSource.Entry(root, "b.docx", hit: new Snippet("Rechnung", [(0, 8)], null), note: "Ort nicht erreichbar"),
            ], root);
            FileItem a = view.Visible.Single(i => i.Entry.Name == "a.pdf"), b = view.Visible.Single(i => i.Entry.Name == "b.docx");
            Assert.Equal("Seite 12: über die Rechnung", FileColumns.CellText(a, FileColumns.Hit, FileColumns.Culture, false));
            HitText parts = FileColumns.HitParts(a)!;
            Assert.Equal(0, parts.NoteLength);
            Assert.Equal(new[] { ("Seite 12: ".Length + 9, 8) }, parts.Marks);
            Assert.Equal("Ort nicht erreichbar Rechnung", FileColumns.CellText(b, FileColumns.Hit, FileColumns.Culture, false));
            parts = FileColumns.HitParts(b)!;
            Assert.Equal("Ort nicht erreichbar".Length, parts.NoteLength);
            Assert.Equal(new[] { ("Ort nicht erreichbar ".Length, 8) }, parts.Marks);
            Assert.Equal("", FileColumns.CellText(a, FileColumns.Folder, FileColumns.Culture, false));   // direkt im Ausgangsordner
            Assert.Equal("Ordner", FileColumns.Title(FileColumns.Folder));
            Assert.Equal(SortKey.Folder, FileColumns.SortKeyOf(FileColumns.Folder));
            Assert.Null(FileColumns.SortKeyOf(FileColumns.Hit));
            // S4-R37: die Liste lässt erst Attribute, Erstellt, Endung, Größe, Geändert und Ordner weg, „Fundstelle“ zuletzt (ohne Fundstellen ist
            // „Ordner“ damit die letzte)
            Assert.Equal(new[] { "attributes", "created", "ext", "size", "modified", "folder", "hit" }, new FileColumns(list: true).HideOrder);
            Assert.Equal(new[] { "attributes", "created", "ext", "size", "modified" }, new FileColumns().HideOrder);
            Assert.Equal(FileColumns.All.Concat(["folder", "hit"]), FileColumns.ListAll);
            // „Ordner“ und „Fundstelle“ gibt es nur in der Liste
            Assert.Equal(new[] { "name", "size" }, new FileColumns(["name", "folder", "hit", "size"]).Visible);
            Assert.Equal(new[] { "name", "folder", "hit", "size" }, new FileColumns(["name", "folder", "hit", "size"], list: true).Visible);
        }

        // ---- Spaltenauswahl ----

        [AvaloniaFact]
        public void ListTab_ColumnsDialog_OffersFolderAndHit_FolderTabDoesNot()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            File(Path.Combine(a, "A"), "Rechnung.pdf");
            var (w, rt) = Open(env, a, a);

            // Ordner-Tab: die bisherigen Spalten
            w.Execute("view.columns");
            var c = WaitForOverlay<ColumnsDialog>(w);
            Assert.Equal(FileColumns.All, c.Ids);
            Assert.False(c.Box("folder").IsVisible);
            Assert.False(c.Box("hit").IsVisible);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => Overlays(w).Current == null);

            // Listen-Tab: dazu „Ordner“ und „Fundstelle“, mit den Spalten der Listen
            ShowList(w, rt, Side.Left, new TestListSource("Suche: rech", a, [TestListSource.Entry(Path.Combine(a, "A"), "Rechnung.pdf")]));
            w.Execute("view.columns");
            c = WaitForOverlay<ColumnsDialog>(w);
            Assert.Equal(FileColumns.ListAll, c.Ids);
            Assert.True(c.Box("folder").IsVisible);
            Assert.True(c.Box("hit").IsVisible);
            Assert.Equal(true, c.Box("folder").IsChecked);
            Assert.Equal(false, c.Box("ext").IsChecked);

            c.Box("folder").IsChecked = false;
            Pump.Until(() => !rt.Services.Settings.ListColumns.Contains("folder"));
            Assert.Equal(new[] { "name", "size", "modified", "hit" }.Order(), rt.Services.Settings.ListColumns.Order());
            Assert.Equal(new[] { "name", "ext", "size", "modified" }, rt.Services.Settings.Columns);   // die Ordner-Tabs behalten ihre
            Pump.Until(() => !HeaderOf(w, "LeftPanel").DrawnTitles.Contains("Ordner"));
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => Overlays(w).Current == null);
            w.Close();
        }

        /// <summary>M7: Eine von Hand bearbeitete settings.json mit leeren oder unbekannten Spalten bringt die Spaltenauswahl nicht zum Absturz.</summary>
        [AvaloniaFact]
        public void ColumnsDialog_NullOrUnknownIds_Tolerated()
        {
            IReadOnlyList<string>? changed = null;
            var dialog = new ColumnsDialog(new string?[] { null, " Folder ", "bogus", "size", null }!, ids => changed = ids, list: true);
            Assert.Equal(true, dialog.Box("name").IsChecked);
            Assert.Equal(true, dialog.Box("folder").IsChecked);
            Assert.Equal(true, dialog.Box("size").IsChecked);
            Assert.Equal(false, dialog.Box("hit").IsChecked);

            dialog.Box("hit").IsChecked = true;
            Assert.Equal(new[] { "name", "folder", "size", "hit" }, changed);   // gezeigte in ihrer Reihenfolge, „Name“ vorn, neu gewählte dahinter

            var folderTab = new ColumnsDialog(new string?[] { null, "ext" }!, _ => { });
            Assert.Equal(true, folderTab.Box("ext").IsChecked);
            Assert.False(folderTab.Box("folder").IsVisible);
        }

        // ---- Esc während des Einlesens ----

        [AvaloniaFact]
        public void ListTab_EscWhileLoading_CancelsKeepsPartial_ShowsHint()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            using var hold = new ManualResetEventSlim(false);
            var source = new TestListSource("Suche: x", a,
                Enumerable.Range(1, 5).Select(i => TestListSource.Entry(a, "f" + i + ".txt")).ToList()) { Chunk = 2, HoldAfterFirst = hold };
            PanelTab tab = rt.Ws.Left.Active;
            _ = tab.ShowListAsync(source);
            Pump.Until(() => tab.View.Visible.Count == 2 && tab.State == LoadState.Loading);
            var status = PanelOf(w, "LeftPanel").FindControl<PanelStatus>("Status")!;
            Pump.Until(() => ListOf(w, "LeftPanel").IsFocused);

            Press(w, Key.Escape, PhysicalKey.Escape);

            Pump.Until(() => tab.State == LoadState.Idle);
            Assert.True(tab.Cancelled);
            Assert.True(tab.IsList);
            Assert.Equal(2, tab.View.Visible.Count);   // die Teilliste bleibt
            Pump.Until(() => status.FindControl<Control>("PartialNotice")!.IsEffectivelyVisible);
            Assert.Equal(ListTabUiTests.CancelledText(status), status.FindControl<TextBlock>("PartialText")!.Text);
            hold.Set();
            w.Close();
        }

        // ---- Ablegen ----

        [AvaloniaFact]
        public void ListTab_DragDropOntoList_Rejected()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            string eins = File(a, "eins.txt");
            var (w, rt) = Open(env, a, b);
            ShowList(w, rt, Side.Right, new TestListSource("Suche: x", b, [TestListSource.Entry(a, "eins.txt")]));
            FileListControl right = ListOf(w, "RightPanel");

            var over = new DragEventArgs(DragDrop.DragOverEvent, DragDropHandler.CreateData([eins]), right, new Point(20, 10), KeyModifiers.None)
            {
                DragEffects = DragDropEffects.Copy | DragDropEffects.Move,
            };
            right.RaiseEvent(over);
            Assert.Equal(DragDropEffects.None, over.DragEffects);

            var drop = new DragEventArgs(DragDrop.DropEvent, DragDropHandler.CreateData([eins]), right, new Point(20, 10), KeyModifiers.None);
            right.RaiseEvent(drop);
            Pump.Until(() => MessageOf(w).Length > 0);
            Assert.Equal("Eine Liste ist kein Ziel – dort zuerst einen Ordner öffnen.", MessageOf(w));
            Assert.Empty(rt.Services.Queue!.Jobs);
            Assert.False(System.IO.File.Exists(Path.Combine(b, "eins.txt")));
            w.Close();
        }

        // ---- Umbenennen in der Liste ----

        [AvaloniaFact]
        public void ListTab_InlineRename_RenamesInEntryFolder()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            string sub = Path.Combine(a, "unter");
            string old = File(sub, "bericht.txt");
            var (w, rt) = Open(env, a, a);
            PanelTab tab = ShowList(w, rt, Side.Left, new TestListSource("Suche: bericht", a, [TestListSource.Entry(sub, "bericht.txt")]));
            Pump.Until(() => ListOf(w, "LeftPanel").IsFocused && tab.View.TrySelectPath(old));

            Press(w, Key.F2, PhysicalKey.F2);
            var ed = WaitForOverlay<InlineRename>(w);
            Pump.Until(() => ed.Box.IsFocused);
            Assert.Equal("bericht.txt", ed.Box.Text);
            ed.Box.Text = "neu.txt";
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => Overlays(w).Current == null);

            string renamed = Path.Combine(sub, "neu.txt");
            Pump.Until(() => System.IO.File.Exists(renamed));
            Assert.False(System.IO.File.Exists(old));
            Assert.False(System.IO.File.Exists(Path.Combine(a, "neu.txt")));   // nicht im Ausgangsordner der Liste
            // die Liste zeigt den neuen Namen, der Cursor steht darauf
            Pump.Until(() => tab.View.Current is { } cur && tab.PathOf(cur) == renamed);
            Assert.True(tab.IsList);
            Assert.Single(tab.View.Visible);
            var step = Assert.Single(Assert.Single(new UndoJournal(env.SettingsDir).Recent()).Action.Steps);
            Assert.Equal(old, step.From, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(renamed, step.To, StringComparer.OrdinalIgnoreCase);
            w.Close();
        }
    }
}
