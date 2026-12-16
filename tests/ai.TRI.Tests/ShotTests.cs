using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Controls;
using Aitri.Dialogs;
using Aitri.Platform.Windows;
using Aitri.Testing;
using Aitri.Viewer;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Bildschirmfotos – hell/dunkel, deutsch/englisch – über das kopflose Rendern (nie eine Bildschirmaufnahme): das Hauptfenster, die
    /// Ansichten aus Stand 2 (Betrachter mit Text, Hex und Bild; Mehrfach-Umbenennen mit Konflikten und KI-Muster; Namen aus dem Inhalt;
    /// Absenderliste; KI-Einstellungen; Rückfrage vor dem Senden; Rückgängig-Verlauf), aus Stand 2.1 (Rechtsklickmenüs, Info, Löschdialog), aus
    /// Zwischenstand 3.1 (je Ansicht ein Test) und aus Stand 3 (Belegeingang-Fenster, Job-Fenster, Vorautorisierung, Meldung am Infobereich).
    /// PNGs entstehen nur, wenn <see cref="Variable"/> auf einen Ordner zeigt (tools\shots.ps1); dann zeichnet die Testanwendung echt über
    /// Skia (<see cref="TestAppBuilder"/>). Ohne die
    /// Variable läuft derselbe Aufbau ohne Bilder, und die englischen Fenster werden auf deutsche Texte geprüft. Gezeigt werden neutrale
    /// Beispielordner unter „D:\“ (<see cref="MappedPlatform"/>), nie echte Pfade; die KI ist ein Ersatz-Anbieter (nie ein Netzaufruf).
    /// </summary>
    public partial class ShotTests
    {
        public const string Variable = "AITRI_SHOTS";

        public static string? ShotsDir => Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } d ? d : null;

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_RenderMainWindowLightDarkDeEn() => Variants("main", 20_000, Render);

        /// <summary>
        /// Eine Ansicht in allen vier Fassungen (deutsch/englisch, hell/dunkel); mit <see cref="Variable"/> als
        /// <c>&lt;name&gt;-&lt;light|dark&gt;-&lt;de|en&gt;.png</c>, jede eine PNG-Datei mit mindestens <paramref name="minBytes"/> Byte.
        /// </summary>
        [SupportedOSPlatform("windows")]
        static void Variants(string name, int minBytes, Action<string, ThemeMode, string?> render)
        {
            string? dir = ShotsDir;
            if (dir != null) Directory.CreateDirectory(dir);
            var written = new List<string>();
            try
            {
                foreach (string lang in new[] { "de", "en" })
                {
                    foreach (ThemeMode theme in new[] { ThemeMode.Light, ThemeMode.Dark })
                    {
                        string? file = dir == null ? null : Path.Combine(dir, $"{name}-{(theme == ThemeMode.Light ? "light" : "dark")}-{lang}.png");
                        render(lang, theme, file);
                        if (file != null) written.Add(file);
                    }
                }
            }
            finally
            {
                L.Init(L.Detect());
                App.ApplyTheme(ThemeMode.System);
            }

            if (dir == null) return;
            Assert.Equal(4, written.Count);
            foreach (string f in written)
            {
                using var png = File.OpenRead(f);
                var head = new byte[8];
                Assert.Equal(8, png.Read(head));
                Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, head);   // PNG-Signatur
                Assert.True(png.Length > minBytes, f + " ist verdächtig klein");
            }
        }

        /// <summary>Wartet, bis gezeichnet ist (Symbole und Bilder kommen im Hintergrund; nur im Bild zu sehen), prüft im Englischen die Texte und speichert.</summary>
        static void Shoot(Window w, string lang, string? file)
        {
            var sw = Stopwatch.StartNew();
            Pump.Until(() => sw.ElapsedMilliseconds > (file != null ? 1200 : 50));
            if (lang == "en") AssertNoGermanTexts(w);
            if (file == null) return;
            var frame = w.CaptureRenderedFrame();
            Assert.NotNull(frame);
            frame.Save(file, PngBitmapEncoderOptions.Default);
        }

        /// <summary>Ein Fenster mit Beispielordnern in Sprache und Thema; mit <paramref name="file"/> als PNG gespeichert.</summary>
        [SupportedOSPlatform("windows")]
        static void Render(string lang, ThemeMode theme, string? file)
        {
            using var env = new TestEnv();
            Sample s = lang == "de" ? Sample.German : Sample.English;
            s.Create(env.Data);
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = lang, Theme = theme });
            env.Store.Save(SettingsStore.SessionFile, new SessionState
            {
                Width = 1180, Height = 640,
                LeftTabs = [new TabState { Path = @"D:\" + s.Left }, new TabState { Path = @"D:\" + s.Left + @"\" + s.LeftFolders[1] }],
                RightTabs = [new TabState { Path = @"D:\" + s.Right }],
            });
            var platform = new MappedPlatform(@"D:\", env.Data, s.DriveLabel);
            var rt = env.Start(platform);
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Loaded(rt);

            // Cursor auf die erste Datei, zwei Dateien markieren (Einfg markiert und rückt weiter)
            for (int i = 0; i <= s.LeftFolders.Length; i++) w.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            w.KeyPress(Key.Insert, RawInputModifiers.None, PhysicalKey.Insert, null);
            w.KeyPress(Key.Insert, RawInputModifiers.None, PhysicalKey.Insert, null);
            var sw = Stopwatch.StartNew();
            Pump.Until(() => sw.ElapsedMilliseconds > (file != null ? 1500 : 100));   // Symbole kommen im Hintergrund (nur im Bild zu sehen)
            Assert.Equal(2, rt.Ws.Left.Active.View.Visible.Count(i => i.Marked));

            Shoot(w, lang, file);
            w.Close();
        }

        /// <summary>Kein sichtbarer Text des Fensters ist ein deutscher Quelltext, für den es eine (andere) Übersetzung gibt.</summary>
        static void AssertNoGermanTexts(Window w)
        {
            var texts = w.GetVisualDescendants().OfType<TextBlock>()
                .Where(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text))
                .Select(t => t.Text!).Distinct().ToList();
            Assert.NotEmpty(texts);
            foreach (string t in texts) Assert.True(L.T(t) == t, $"„{t}“ ist nicht übersetzt");
        }

        /// <summary>Beispielordner einer Sprache: links ein Projektordner, rechts Fotos.</summary>
        sealed record Sample(string DriveLabel, string Left, string[] LeftFolders, string[] LeftFiles, string Right, string[] RightFolders, string[] RightFiles)
        {
            public static readonly Sample German = new("Daten", "Projekte",
                ["Angebote", "Archiv", "Entwürfe", "Rechnungen"],
                ["Budget 2026.xlsx", "Kickoff-Protokoll.docx", "Logo.png", "Notizen.txt", "Präsentation.pptx", "Projektplan.pdf", "Zeitplan.csv"],
                @"Fotos\2026", ["Sommer", "Winter"],
                ["IMG_0101.jpg", "IMG_0102.jpg", "IMG_0103.jpg", "IMG_0147.jpg", "IMG_0148.jpg", "Panorama.jpg", "Video_Ausflug.mp4"]);

            public static readonly Sample English = new("Data", "Projects",
                ["Archive", "Drafts", "Invoices", "Quotes"],
                ["Budget 2026.xlsx", "Kickoff notes.docx", "Logo.png", "Notes.txt", "Presentation.pptx", "Project plan.pdf", "Schedule.csv"],
                @"Photos\2026", ["Summer", "Winter"],
                ["IMG_0101.jpg", "IMG_0102.jpg", "IMG_0103.jpg", "IMG_0147.jpg", "IMG_0148.jpg", "Panorama.jpg", "Video_trip.mp4"]);

            // Größen in der Reihenfolge der Dateien (für beide Sprachen gleich)
            static readonly long[] LeftSizes = { 24_576, 18_944, 145_408, 2_150, 2_481_152, 364_544, 5_120 };
            static readonly long[] RightSizes = { 3_342_336, 3_178_496, 2_965_504, 4_014_080, 3_801_088, 9_437_184, 48_234_496 };

            /// <summary>Legt die Ordner und Dateien mit festen Größen und Zeiten an.</summary>
            public void Create(string data)
            {
                var stamp = new DateTime(2026, 11, 3, 9, 14, 0, DateTimeKind.Local);
                int n = 0;
                void Folder(string dir, string[] folders, string[] files, long[] sizes)
                {
                    foreach (string f in folders) Directory.SetLastWriteTime(Directory.CreateDirectory(Path.Combine(dir, f)).FullName, stamp.AddDays(-3 * n++).AddMinutes(17 * n));
                    for (int i = 0; i < files.Length; i++)
                    {
                        string p = Path.Combine(dir, files[i]);
                        using (var fs = File.Create(p)) fs.SetLength(sizes[i]);
                        File.SetLastWriteTime(p, stamp.AddDays(-2 * n++).AddMinutes(41 * n));
                    }
                    Directory.SetLastWriteTime(dir, stamp);
                }
                Folder(Directory.CreateDirectory(Path.Combine(data, Left)).FullName, LeftFolders, LeftFiles, LeftSizes);
                Folder(Directory.CreateDirectory(Path.Combine(data, Right)).FullName, RightFolders, RightFiles, RightSizes);
                Folder(Path.Combine(data, Left, LeftFolders[1]), [], LeftFiles.Take(3).ToArray(), LeftSizes);
            }
        }

        // ==== Stand 2: Betrachter, Mehrfach-Umbenennen, KI, Rückgängig ====

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_Viewer_TextHexImage()
        {
            foreach (ViewerKind kind in new[] { ViewerKind.Text, ViewerKind.Hex, ViewerKind.Image })
                Variants("viewer-" + kind.ToString().ToLowerInvariant(), 10_000, (lang, theme, file) => RenderViewer(kind, lang, theme, file));
        }

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_MultiRename_ConflictsAndKiPattern() => Variants("rename", 20_000, RenderMultiRename);

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_NameFromContent_AndSenderList()
        {
            Variants("rename-content", 20_000, (lang, theme, file) => RenderNameFromContent(lang, theme, file, null));
            Variants("senders", 5_000, (lang, theme, file) => RenderNameFromContent(lang, theme, null, file));
        }

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_KiSettings()
        {
            Variants("ki-settings", 20_000, (lang, theme, file) => RenderKiSettings(lang, theme, file, usage: false));
            Variants("ki-usage", 20_000, (lang, theme, file) => RenderKiSettings(lang, theme, file, usage: true));
        }

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_KiConsent() => Variants("ki-consent", 5_000, RenderKiConsent);

        // ==== Stand 4.1: Zusammenfassen, Ordner aufräumen, Fehler erklären ====

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_KiSummary() => Variants("ki-summary", 20_000, RenderKiSummary);

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_KiOrganizeStart() => Variants("ki-organize-start", 20_000, (lang, theme, file) => RenderKiOrganize(lang, theme, file, preview: false));

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_KiOrganizePreview() => Variants("ki-organize-preview", 20_000, (lang, theme, file) => RenderKiOrganize(lang, theme, file, preview: true));

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_KiExplain() => Variants("ki-explain", 20_000, RenderKiExplain);

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_UndoHistory() => Variants("undo-history", 20_000, RenderUndoHistory);

        // ==== Stand 2.1: Rechtsklickmenüs, Infofenster, Löschdialog mit Namen (Titelleiste und F-Tasten-Leiste zeigt schon "main") ====

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_ContextMenus()
        {
            Variants("menu-row", 20_000, (lang, theme, file) => RenderStage21(lang, theme, file, Stage21.RowMenu));
            Variants("menu-empty", 20_000, (lang, theme, file) => RenderStage21(lang, theme, file, Stage21.EmptyMenu));
            Variants("menu-tab", 20_000, (lang, theme, file) => RenderStage21(lang, theme, file, Stage21.TabMenu));
        }

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_Info() => Variants("info", 20_000, (lang, theme, file) => RenderStage21(lang, theme, file, Stage21.Info));

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_DeleteWithNames() => Variants("delete-names", 20_000, (lang, theme, file) => RenderStage21(lang, theme, file, Stage21.Delete));

        // ==== Stand 3: Belegeingang-Fenster, Job-Fenster, Vorautorisierung, Meldung ====

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_Inbox() => Variants("inbox", 20_000, RenderInbox);

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_JobWindowAndPreauth()
        {
            Variants("job", 20_000, (lang, theme, file) => RenderJob(lang, theme, file, JobShot.Top));
            Variants("job-naming", 20_000, (lang, theme, file) => RenderJob(lang, theme, file, JobShot.Naming));
            Variants("job-ki", 20_000, (lang, theme, file) => RenderJob(lang, theme, file, JobShot.Ki));
            Variants("preauth", 5_000, (lang, theme, file) => RenderJob(lang, theme, file, JobShot.Preauth));
        }

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_Notification() => Variants("notification", 2_000, RenderNotification);

        enum Stage21 { RowMenu, EmptyMenu, TabMenu, Info, Delete }

        // ==== Zwischenstand 3.1: Pfadleiste und Tabs, Filterzeile, Markierung, Knöpfe, Gruppe „Anpassen“, leere Ordner, schmales Fenster ====

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_PathBarTabs() => Variants("pathbar-tabs", 20_000, (lang, theme, file) => RenderStage31(lang, theme, file, Stage31.PathBarTabs));

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_FilterLine() => Variants("filter-line", 20_000, (lang, theme, file) => RenderStage31(lang, theme, file, Stage31.FilterLine));

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_MarkAccent() => Variants("mark-accent", 20_000, (lang, theme, file) => RenderStage31(lang, theme, file, Stage31.MarkAccent));

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_MarkRed() => Variants("mark-red", 20_000, (lang, theme, file) => RenderStage31(lang, theme, file, Stage31.MarkRed));

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_CopyDialog() => Variants("copy-dialog", 20_000, (lang, theme, file) => RenderStage31(lang, theme, file, Stage31.Copy));

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_DeleteDanger() => Variants("delete-danger", 20_000, (lang, theme, file) => RenderStage31(lang, theme, file, Stage31.DeleteDanger));

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_SettingsHub() => Variants("settings-hub", 20_000, (lang, theme, file) => RenderStage31(lang, theme, file, Stage31.SettingsHub));

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_FavoritesEmpty() => Variants("favorites-empty", 20_000, (lang, theme, file) => RenderStage31(lang, theme, file, Stage31.FavoritesEmpty));

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_EmptyFolder() => Variants("empty-folder", 20_000, (lang, theme, file) => RenderStage31(lang, theme, file, Stage31.EmptyFolder));

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_NarrowWindow() => Variants("narrow-window", 10_000, (lang, theme, file) => RenderStage31(lang, theme, file, Stage31.Narrow));

        enum Stage31 { PathBarTabs, FilterLine, MarkAccent, MarkRed, Copy, DeleteDanger, SettingsHub, FavoritesEmpty, EmptyFolder, Narrow }

        [SupportedOSPlatform("windows")]
        static void RenderStage31(string lang, ThemeMode theme, string? file, Stage31 kind)
        {
            using var env = new TestEnv();
            Sample s = lang == "de" ? Sample.German : Sample.English;
            s.Create(env.Data);
            string emptyName = lang == "de" ? "Leer" : "Empty";
            Directory.CreateDirectory(Path.Combine(env.Data, emptyName));
            string left = @"D:\" + s.Left, photos = @"D:\" + s.Right;
            var platform = new MappedPlatform(@"D:\", env.Data, s.DriveLabel);
            string[] allSix = ["name", "ext", "size", "modified", "created", "attributes"];
            var (w, rt) = StartMain(env, platform, lang, theme, kind == Stage31.EmptyFolder ? @"D:\" + emptyName : left, photos,
                tweak: a =>
                {
                    if (kind == Stage31.MarkRed) a.Mark = MarkStyle.Red;
                    if (kind == Stage31.Narrow) a.Columns = [.. allSix];
                },
                moreLeftTabs: kind == Stage31.PathBarTabs ? [left + @"\" + s.LeftFolders[1]] : null,
                width: kind == Stage31.Narrow ? 640 : 1180);
            if (kind == Stage31.Narrow)
            {
                w.Width = 640;
                Pump.Until(() => Math.Abs(w.Bounds.Width - 640) < 0.5);
            }
            DirectoryView view = rt.Ws.Left.Active.View;
            switch (kind)
            {
                case Stage31.PathBarTabs:
                    Assert.Equal(2, rt.Ws.Left.Tabs.Count);
                    break;
                case Stage31.FilterLine:
                    w.KeyTextInput("pro");
                    Pump.Until(() => view.IsFiltered);
                    break;
                case Stage31.MarkAccent:
                case Stage31.MarkRed:
                    foreach (string n in new[] { s.LeftFiles[0], s.LeftFiles[2], s.LeftFiles[3] })
                    {
                        Assert.True(view.TrySelect(n), n);
                        Press(w, Key.Insert, PhysicalKey.Insert);
                    }
                    Assert.True(view.TrySelect(s.LeftFiles[2]));   // Cursor auf einer markierten Zeile
                    {
                        // TrySelect setzt nur den Cursor: neu zeichnen und warten, bis das Bild mit Cursor und den drei Häkchen gezeichnet ist
                        var marked = w.FindControl<Aitri.Views.FilePanel>("LeftPanel")!.FileList;
                        int before = marked.RenderCount;
                        marked.InvalidateVisual();
                        Pump.Until(() => marked.RenderCount > before && marked.ChecksRendered == 3);
                    }
                    break;
                case Stage31.Copy:
                    Assert.True(view.TrySelect(s.LeftFiles[1]));
                    w.Execute("file.copy");
                    { var d = WaitForOverlay<CopyDialog>(w); Pump.Until(() => d.AcceptsInput); }
                    break;
                case Stage31.DeleteDanger:
                    Assert.True(view.TrySelect(s.LeftFiles[1]));
                    w.Execute("file.deletePermanent");
                    { var d = WaitForOverlay<DeleteDialog>(w); Pump.Until(() => d.AcceptsInput); }
                    break;
                case Stage31.SettingsHub:
                    w.Execute("app.settings");
                    { var d = WaitForOverlay<SettingsWindow>(w); Pump.Until(() => d.SearchBox.IsFocused); }
                    break;
                case Stage31.FavoritesEmpty:
                    w.Execute("nav.favorites");
                    { var d = WaitForOverlay<FavoritesDialog>(w); Pump.Until(() => d.AcceptsInput); }
                    break;
                case Stage31.EmptyFolder:
                    var list = w.FindControl<Aitri.Views.FilePanel>("LeftPanel")!.FileList;
                    Pump.Until(() => list.EmptyHint != null && list.HintRendered);
                    break;
            }
            Shoot(w, lang, file);
            if (Overlays(w).Current != null) { Press(w, Key.Escape, PhysicalKey.Escape); Pump.Until(() => Overlays(w).Current == null); }
            w.Close();
        }

        [SupportedOSPlatform("windows")]
        static void RenderStage21(string lang, ThemeMode theme, string? file, Stage21 kind)
        {
            using var env = new TestEnv();
            Sample s = lang == "de" ? Sample.German : Sample.English;
            s.Create(env.Data);
            string left = @"D:\" + s.Left, photos = @"D:\" + s.Right;
            var platform = new MappedPlatform(@"D:\", env.Data, s.DriveLabel);
            var (w, rt) = StartMain(env, platform, lang, theme, left, photos);
            DirectoryView view = rt.Ws.Left.Active.View;
            foreach (string n in new[] { s.LeftFiles[0], s.LeftFiles[1], s.LeftFiles[3] })
            {
                Assert.True(view.TrySelect(n), n);
                Press(w, Key.Insert, PhysicalKey.Insert);
            }
            var panel = w.FindControl<Aitri.Views.FilePanel>("LeftPanel")!;
            FileListControl list = panel.FileList;
            Point Row(string name) => list.TranslatePoint(list.RowRect(view.Visible.ToList().FindIndex(i => !i.IsParent && i.Entry.Name == name))!.Value.Center, w)!.Value;
            void RightClick(Point at)
            {
                w.MouseDown(at, MouseButton.Right);
                w.MouseUp(at, MouseButton.Right);
                Pump.Until(() => w.OpenMenu != null);
            }
            switch (kind)
            {
                case Stage21.RowMenu: RightClick(Row(s.LeftFiles[1])); break;
                case Stage21.EmptyMenu: RightClick(list.TranslatePoint(new Point(list.Bounds.Width / 2, list.Bounds.Height - 4), w)!.Value); break;
                case Stage21.TabMenu:
                    var tab = panel.FindControl<Aitri.Views.TabStrip>("TabBar")!.Items[0];
                    RightClick(tab.TranslatePoint(new Point(tab.Bounds.Width / 2, tab.Bounds.Height / 2), w)!.Value);
                    break;
                case Stage21.Info: w.Execute("app.info"); { var d = WaitForOverlay<InfoDialog>(w); Pump.Until(() => d.AcceptsInput); } break;
                case Stage21.Delete: w.Execute("file.deletePermanent"); { var d = WaitForOverlay<DeleteDialog>(w); Pump.Until(() => d.AcceptsInput); } break;
            }
            Shoot(w, lang, file);
            if (w.OpenMenu != null) { w.OpenMenu.Close(); Pump.Until(() => w.OpenMenu == null); }
            else { Press(w, Key.Escape, PhysicalKey.Escape); Pump.Until(() => Overlays(w).Current == null); }
            w.Close();
        }

        /// <summary>
        /// Startet das Hauptfenster in Sprache und Thema mit je einem Tab links und rechts (Pfade unter „D:\“); <paramref name="ki"/> beantwortet
        /// KI-Anfragen (ohne: jede Anfrage scheitert – Bildschirmfotos senden nur, was die Szene vorgibt). Wartet, bis geladen ist und die
        /// KI-Verfügbarkeit feststeht.
        /// </summary>
        [SupportedOSPlatform("windows")]
        static (MainWindow W, AppRuntime Rt) StartMain(TestEnv env, MappedPlatform platform, string lang, ThemeMode theme, string left, string right,
            int height = 720, FakeKiProvider? ki = null, Action<AppSettings>? tweak = null, string[]? moreLeftTabs = null, int width = 1180,
            Action<AppRuntime>? prepare = null)
        {
            var settings = new AppSettings { Language = lang, Theme = theme };
            tweak?.Invoke(settings);
            env.Store.Save(SettingsStore.SettingsFile, settings);
            env.Store.Save(SettingsStore.SessionFile, new SessionState
            {
                Width = width, Height = height,
                LeftTabs = [new TabState { Path = left }, .. (moreLeftTabs ?? []).Select(p => new TabState { Path = p })],
                RightTabs = [new TabState { Path = right }],
            });
            var rt = env.Start(platform, null, (_, _) => ki ?? throw new InvalidOperationException("Bildschirmfotos senden nichts"));
            prepare?.Invoke(rt);
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            Pump.Until(() => w.Ki.AvailabilityKnown);
            return (w, rt);
        }

        /// <summary>
        /// ki.json mit „Claude“ (Anthropic, Schlüssel nur im Speicher), auf Wunsch einem lokalen „Ollama“ und einem OpenAI-kompatiblen Dienst;
        /// alle vier Funktionen auf Claude, außer <paramref name="routes"/> gibt andere vor.
        /// </summary>
        [SupportedOSPlatform("windows")]
        static void SeedKi(TestEnv env, MappedPlatform platform, bool more = false, Action<KiSettings>? routes = null)
        {
            var s = new KiSettings();
            s.Providers.Add(new KiProviderConfig { Id = "claude", Name = "Claude", Kind = KiProviderKind.Anthropic });
            platform.Memory.Seed(KiService.KeyName("claude"), "sk-ant-beispiel-0123456789");
            if (more)
            {
                s.Providers.Add(new KiProviderConfig
                {
                    Id = "ollama", Name = "Ollama", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = "http://localhost:11434/v1", IsLocal = true,
                    DefaultModel = "llama3.2",
                });
                s.Providers.Add(new KiProviderConfig
                {
                    Id = "cloud", Name = "Cloud API", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = "https://api.example.com/v1",
                    DefaultModel = "model-x",
                });
                platform.Memory.Seed(KiService.KeyName("cloud"), "beispiel-0123456789");
            }
            foreach (KiFeature f in Enum.GetValues<KiFeature>()) s.Routes[f] = new KiRoute { ProviderId = "claude" };
            routes?.Invoke(s);
            env.Store.Save(KiSettings.FileName, s);
        }

        /// <summary>
        /// Taste drücken und loslassen, danach auch die Umschalttasten (sonst zeigte die F-Tasten-Leiste im Bild weiter die Belegung mit Strg
        /// bzw. Alt).
        /// </summary>
        static void Press(TopLevel w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None, string? symbol = null)
        {
            w.KeyPress(key, mods, physical, symbol);
            if (w.IsVisible) w.KeyRelease(key, mods, physical, symbol);
            if (w.IsVisible && mods.HasFlag(RawInputModifiers.Control)) w.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
            if (w.IsVisible && mods.HasFlag(RawInputModifiers.Alt)) w.KeyRelease(Key.LeftAlt, RawInputModifiers.None, PhysicalKey.AltLeft, null);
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

        static (OverlayWindow Window, T Dialog) WaitForDialog<T>(Window owner) where T : Overlay
        {
            OverlayWindow? d = null;
            Pump.Until(() => (d = owner.OwnedWindows.OfType<OverlayWindow>().FirstOrDefault(x => x.IsVisible && x.Overlay is T)) != null);
            return (d!, (T)d!.Overlay);
        }

        static T Ctl<T>(Control c, string name) where T : Control => c.FindControl<T>(name)!;

        /// <summary>Markiert Einträge des linken Panels wie von Hand (Cursor darauf, Einfg) – so zählt auch die Statuszeile mit.</summary>
        static void Mark(Window w, AppRuntime rt, params string[] names)
        {
            foreach (string n in names)
            {
                Assert.True(rt.Ws.Left.Active.View.TrySelect(n), n);
                Press(w, Key.Insert, PhysicalKey.Insert);
            }
            Assert.Equal(names.Length, rt.Ws.Left.Active.View.Visible.Count(i => i.Marked));
        }

        /// <summary>Strg+M; wartet auf den Dialog, die Eingabesperre und die erste fertige Vorschau.</summary>
        static MultiRenameDialog OpenMultiRename(Window w)
        {
            Press(w, Key.M, PhysicalKey.M, RawInputModifiers.Control);
            MultiRenameDialog d = WaitForOverlay<MultiRenameDialog>(w);
            Pump.Until(() => d.GuardOver && d.PreviewCurrent);
            return d;
        }

        // ---- Betrachter ----

        const string NotesDe = """
            Projekt Gartenhaus – Notizen
            ============================

            Stand: 3. November 2026

            1. Fundament
               - Streifenfundament 30 × 80 cm, frostfrei gegründet
               - Beton C25/30, Lieferung in Kalenderwoche 46
               - Bewehrung vor dem Betonieren abnehmen lassen

            2. Holzbau
               - Konstruktionsvollholz 10 × 12 cm, Fichte
               - Dachneigung 15°, Eindeckung mit Trapezblech
               - Regenrinne und Fallrohr auf der Nordseite

            3. Offene Punkte
               - Angebot Elektro: zwei Steckdosen außen, Licht innen
               - Grenzabstand von 3 m prüfen (Lageplan liegt bei)
               - Farbe der Fassade: Schwedenrot oder Lichtgrau

            Kosten (Schätzung)
               Fundament        1.850 €
               Holz             4.200 €
               Dach               960 €
               Summe            7.010 €
            """;

        const string NotesEn = """
            Garden shed project – notes
            ===========================

            As of: 3 November 2026

            1. Foundation
               - Strip foundation 30 × 80 cm, below frost line
               - Concrete C25/30, delivery in calendar week 46
               - Have the reinforcement inspected before pouring

            2. Timber frame
               - Structural timber 10 × 12 cm, spruce
               - Roof pitch 15°, trapezoidal sheet roofing
               - Gutter and downpipe on the north side

            3. Open points
               - Electrical quote: two outdoor sockets, indoor light
               - Check the 3 m boundary distance (site plan attached)
               - Facade colour: Falu red or light grey

            Costs (estimate)
               Foundation       € 1,850
               Timber           € 4,200
               Roof               € 960
               Total            € 7,010
            """;

        /// <summary>Betrachter (F3) über dem Hauptfenster: Notizen als Text, ein Bild als Bild und als Hex (Taste 2).</summary>
        [SupportedOSPlatform("windows")]
        static void RenderViewer(ViewerKind kind, string lang, ThemeMode theme, string? file)
        {
            using var env = new TestEnv();
            bool de = lang == "de";
            Sample s = de ? Sample.German : Sample.English;
            s.Create(env.Data);
            string dir = Path.Combine(env.Data, s.Left);
            string notes = de ? "Notizen.txt" : "Notes.txt", picture = de ? "Titelbild.png" : "Cover.png";
            File.WriteAllText(Path.Combine(dir, notes), (de ? NotesDe : NotesEn).Replace("\n", "\r\n"), new UTF8Encoding(false));
            File.WriteAllBytes(Path.Combine(dir, picture), Landscape(640, 400));
            var platform = new MappedPlatform(@"D:\", env.Data, s.DriveLabel);
            var (w, rt) = StartMain(env, platform, lang, theme, @"D:\" + s.Left, @"D:\" + s.Right);
            rt.Session.Viewer = new WindowBox { X = 40, Y = 30, Width = 900, Height = 600 };
            Assert.True(rt.Ws.Left.Active.View.TrySelect(kind == ViewerKind.Text ? notes : picture));

            Press(w, Key.F3, PhysicalKey.F3);
            ViewerWindow? v = null;
            Pump.Until(() => (v = w.OwnedWindows.OfType<ViewerWindow>().FirstOrDefault(x => x.IsVisible)) != null);
            if (kind == ViewerKind.Text)
                Pump.Until(() => v!.View.Mode == ViewerKind.Text && v.View.IndexComplete && v.View.TextView.VisibleLines().Count > 0);
            else
            {
                Pump.Until(() => v!.View.Mode == ViewerKind.Image && v.View.HasImage);
                if (kind == ViewerKind.Hex)
                {
                    Press(v!, Key.D2, PhysicalKey.Digit2);
                    Pump.Until(() => v!.View.Mode == ViewerKind.Hex && v.View.TextView.VisibleLines().Count > 0);
                }
            }
            Shoot(v!, lang, file);
            v!.Close();
            w.Close();
        }

        /// <summary>
        /// Ein PNG (RGB, 8 Bit) mit einer berechneten Landschaft – Himmel im Verlauf, Sonne, Berge, Wiese; keine fremde Bilddatei. Geschrieben
        /// von Hand (IHDR, IDAT mit zlib, IEND), damit es ohne Grafikbibliothek entsteht.
        /// </summary>
        static byte[] Landscape(int width, int height)
        {
            var raw = new byte[height * (width * 3 + 1)];
            double sunX = width * 0.74, sunY = height * 0.26, sunR = height * 0.075;
            for (int y = 0; y < height; y++)
            {
                int row = y * (width * 3 + 1);
                raw[row] = 0;                                                                    // Filter: keiner
                for (int x = 0; x < width; x++)
                {
                    double t = (double)y / height;
                    double ridge = height * (0.50 + 0.07 * Math.Sin(x * 0.013) + 0.05 * Math.Sin(x * 0.037 + 1.3) + 0.02 * Math.Sin(x * 0.11));
                    double hill = height * (0.70 + 0.035 * Math.Sin(x * 0.008 + 2.1) + 0.015 * Math.Sin(x * 0.029));
                    double r, g, b;
                    if (y >= hill)
                    {
                        double k = (y - hill) / (height - hill + 1);
                        (r, g, b) = (96 - 40 * k, 156 - 50 * k, 78 - 30 * k);                     // Wiese, unten dunkler
                    }
                    else if (y >= ridge)
                    {
                        double k = (y - ridge) / (hill - ridge + 1);
                        bool snow = y < ridge + 6 && ridge < height * 0.48;
                        (r, g, b) = snow ? (236, 240, 246) : (104 + 20 * k, 118 + 22 * k, 146 + 6 * k);   // Berge, Gipfel weiß
                    }
                    else
                    {
                        (r, g, b) = (72 + 140 * t, 128 + 100 * t, 200 + 48 * t);                  // Himmel, zum Horizont heller
                        double d = Math.Sqrt((x - sunX) * (x - sunX) + (y - sunY) * (y - sunY));
                        double glow = Math.Clamp(1.0 - (d - sunR) / (sunR * 2.5), 0, 1);
                        if (d <= sunR) (r, g, b) = (255, 238, 176);
                        else (r, g, b) = (r + (255 - r) * glow * 0.45, g + (238 - g) * glow * 0.45, b + (176 - b) * glow * 0.45);
                    }
                    int p = row + 1 + x * 3;
                    raw[p] = (byte)Math.Clamp(r, 0, 255);
                    raw[p + 1] = (byte)Math.Clamp(g, 0, 255);
                    raw[p + 2] = (byte)Math.Clamp(b, 0, 255);
                }
            }

            using var png = new MemoryStream();
            png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
            var header = new byte[13];
            WriteBigEndian(header, 0, (uint)width);
            WriteBigEndian(header, 4, (uint)height);
            header[8] = 8;                                                                       // 8 Bit je Kanal
            header[9] = 2;                                                                       // RGB
            Chunk(png, "IHDR", header);
            using (var packed = new MemoryStream())
            {
                using (var z = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) z.Write(raw);
                Chunk(png, "IDAT", packed.ToArray());
            }
            Chunk(png, "IEND", []);
            return png.ToArray();
        }

        static void WriteBigEndian(byte[] b, int at, uint v)
        {
            b[at] = (byte)(v >> 24);
            b[at + 1] = (byte)(v >> 16);
            b[at + 2] = (byte)(v >> 8);
            b[at + 3] = (byte)v;
        }

        static void Chunk(Stream s, string type, byte[] data)
        {
            var len = new byte[4];
            WriteBigEndian(len, 0, (uint)data.Length);
            s.Write(len);
            byte[] typeAndData = [.. Encoding.ASCII.GetBytes(type), .. data];
            s.Write(typeAndData);
            var crc = new byte[4];
            WriteBigEndian(crc, 0, Crc32(typeAndData));
            s.Write(crc);
        }

        static uint Crc32(byte[] data)
        {
            uint c = 0xFFFFFFFF;
            foreach (byte b in data)
            {
                c ^= b;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }
            return c ^ 0xFFFFFFFF;
        }

        // ---- Mehrfach-Umbenennen ----

        /// <summary>
        /// Strg+M auf Fotos: Muster aus Sprache (Beschreiben (KI)) füllt das Suchfeld mit einem regulären Ausdruck, ersetzt wird durch „Sommer “;
        /// ein Zielname ist schon belegt (rot), eine Zeile ist von Hand geändert, eine bleibt unverändert. Nichts wird umbenannt.
        /// </summary>
        [SupportedOSPlatform("windows")]
        static void RenderMultiRename(string lang, ThemeMode theme, string? file)
        {
            using var env = new TestEnv();
            bool de = lang == "de";
            Sample s = de ? Sample.German : Sample.English;
            s.Create(env.Data);
            string season = de ? "Sommer " : "Summer ";
            File.WriteAllBytes(Path.Combine(env.Data, s.Right, season + "103.jpg"), new byte[2_965_504]);   // belegt: Konflikt
            var platform = new MappedPlatform(@"D:\", env.Data, s.DriveLabel);
            SeedKi(env, platform);
            var fake = new FakeKiProvider();
            var (w, rt) = StartMain(env, platform, lang, theme, @"D:\" + s.Right, @"D:\" + s.Left, height: 760, ki: fake);
            rt.Services.Ki!.Gate.Confirm(new KiConsent(KiFeature.Pattern, "claude", KiData.Sentence | KiData.Names, DateTime.UtcNow, null));
            Mark(w, rt, "IMG_0101.jpg", "IMG_0102.jpg", "IMG_0103.jpg", "IMG_0147.jpg", "IMG_0148.jpg", "Panorama.jpg", s.RightFiles[^1]);

            MultiRenameDialog d = OpenMultiRename(w);
            var toggle = Ctl<CheckBox>(d, "DescribeToggle");
            var describe = Ctl<TextBox>(d, "DescribeInput");
            var search = Ctl<TextBox>(d, "SearchInput");
            Assert.True(Ctl<Control>(d, "DescribeRow").IsVisible);
            toggle.IsChecked = true;
            Pump.Until(() => describe.IsVisible && describe.IsFocused);
            fake.Reply(JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["pattern"] = "^IMG_0*", ["isRegex"] = true,
                ["explanation"] = de ? "„IMG_“ am Anfang des Namens samt führender Nullen der Nummer." : "“IMG_” at the start of the name, including leading zeros of the number.",
            }));
            describe.Text = de ? "IMG_ mit den Nullen davor" : "IMG_ with the zeros in front";
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => search.Text == "^IMG_0*");
            Ctl<TextBox>(d, "ReplaceInput").Text = season;
            Pump.Until(() => d.PreviewCurrent && d.ConflictCount == 1);

            // die Panoramazeile von Hand (F2): bleibt beim Muster außen vor
            int row = d.Rows.Select(r => r.Item.Path).ToList().FindIndex(p => p.EndsWith("Panorama.jpg", StringComparison.Ordinal));
            Ctl<ListBox>(d, "PreviewList").SelectedIndex = row;
            d.FocusList();
            Pump.Until(() => Ctl<ListBox>(d, "PreviewList").IsKeyboardFocusWithin);
            Press(w, Key.F2, PhysicalKey.F2);
            Pump.Until(() => d.EditBox is { IsFocused: true });
            string byHand = season + (de ? "Bergsee-Panorama.jpg" : "lake panorama.jpg");
            d.EditBox!.Text = byHand;
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => d.PreviewCurrent && d.NewNames[row] == byHand);
            Assert.Equal(1, d.ConflictCount);
            Assert.NotNull(d.PatternNoteText);
            Assert.Single(fake.Calls);

            Shoot(w, lang, file);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => Overlays(w).Current == null);
            w.Close();
        }

        // ---- Namen aus dem Inhalt, Absenderliste ----

        /// <summary>Dokumentleser für Bildschirmfotos: liefert je Datei einen festen Text, liest nichts vom Datenträger.</summary>
        sealed class FixedDocuments(Dictionary<string, string> texts) : IDocumentReader
        {
            public Task<DocumentContent> ReadAsync(string path, int maxPages, int maxChars, bool imagesIfNoText, CancellationToken ct)
                => Task.FromResult(new DocumentContent(texts.GetValueOrDefault(Path.GetFileName(path)) ?? "", [], 1, false));
        }

        static string Answer(string sender, string newLong, string subject, string date, string precision, string subjectCertainty, string reason)
            => JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["absender"] = sender, ["neuerAbsenderLang"] = newLong, ["betreff"] = subject, ["datum"] = date, ["datumGenauigkeit"] = precision,
                ["person"] = "", ["objekt"] = "", ["nummer"] = "",
                ["sicherheit"] = new Dictionary<string, string>
                {
                    ["absender"] = "high", ["betreff"] = subjectCertainty, ["datum"] = "high", ["person"] = "high", ["objekt"] = "high", ["nummer"] = "high",
                },
                ["begruendung"] = reason,
            });

        /// <summary>
        /// Mehrfach-Umbenennen mit der Quelle „Aus dem Inhalt (KI)“ nach dem Holen der Vorschläge (eine Zeile unsicher, ein neuer Absender,
        /// die Begründung der ersten Zeile unter der Liste) – mit <paramref name="contentFile"/> gespeichert; danach die Absenderliste – mit
        /// <paramref name="sendersFile"/>. Gelesen wird über einen Ersatz-Dokumentleser, geantwortet vom Ersatz-Anbieter.
        /// </summary>
        [SupportedOSPlatform("windows")]
        static void RenderNameFromContent(string lang, ThemeMode theme, string? contentFile, string? sendersFile)
        {
            using var env = new TestEnv();
            bool de = lang == "de";
            Sample s = de ? Sample.German : Sample.English;
            s.Create(env.Data);
            string inbox = de ? "Posteingang" : "Inbox";
            string[] scans = ["Scan_0001.pdf", "Scan_0002.pdf", "Scan_0003.pdf", "Scan_0004.pdf"];
            string dir = Directory.CreateDirectory(Path.Combine(env.Data, inbox)).FullName;
            foreach (string f in scans) File.WriteAllBytes(Path.Combine(dir, f), new byte[184_320]);
            env.Store.Save(NamingStore.FileName, new NamingFile
            {
                Profile = new NamingProfile { Hints = de ? "Objekte: Wohnhaus, Gartenhaus" : "Properties: main house, garden shed" },
                Senders = (de
                    ? new[] { ("Finanzamt Musterstadt", "FA Musterstadt"), ("Musterbank AG", "Musterbank"), ("Hausverwaltung Beispiel GmbH", "Hausverwaltung"),
                              ("Allgemeine Beispiel-Versicherung", "Versicherung") }
                    : new[] { ("Example City Tax Office", "Tax Office"), ("Example Bank plc", "Example Bank"), ("Example Property Management Ltd", "Property Mgmt"),
                              ("General Example Insurance", "Insurance") })
                    .Select(p => new SenderEntry { Long = p.Item1, Short = p.Item2 }).ToList(),
            });
            var platform = new MappedPlatform(@"D:\", env.Data, s.DriveLabel);
            SeedKi(env, platform);
            var fake = new FakeKiProvider();
            var (w, rt) = StartMain(env, platform, lang, theme, @"D:\" + inbox, @"D:\" + s.Left, height: 760, ki: fake);
            rt.Services.Documents = new FixedDocuments(scans.ToDictionary(f => f, f => "…"));
            rt.Services.Ki!.Gate.Confirm(new KiConsent(KiFeature.NameFromContent, "claude",
                KiData.Content | KiData.Hints | KiData.Names | KiData.Images, DateTime.UtcNow, null));
            Mark(w, rt, scans);

            MultiRenameDialog d = OpenMultiRename(w);
            Ctl<RadioButton>(d, "SourceContentRadio").IsChecked = true;
            Pump.Until(() => Ctl<Control>(d, "ContentFields").IsVisible && d.NamingLoaded && d.PreviewCurrent);
            if (de)
            {
                fake.Reply(Answer("FA Musterstadt", "", "Grundsteuerbescheid", "2026-10-13", "full", "high", "Briefkopf des Finanzamts, Datum des Bescheids oben rechts."));
                fake.Reply(Answer("Stadtwerke", "Stadtwerke Musterstadt GmbH", "Jahresabrechnung Strom", "2026-10-28", "full", "high",
                    "Absender nicht in der Liste: Briefkopf der Stadtwerke; Rechnungsdatum unter der Anschrift."));
                fake.Reply(Answer("Musterbank", "", "Kontoauszug", "2026-10-31", "full", "low", "Kontoauszug Nr. 10, Betreff nur aus der Tabellenüberschrift."));
                fake.Reply(Answer("Hausverwaltung", "", "Nebenkostenabrechnung 2025", "2026", "year", "high", "Abrechnungszeitraum 2025, nur das Jahr ist angegeben."));
            }
            else
            {
                fake.Reply(Answer("Tax Office", "", "Property tax assessment", "2026-10-13", "full", "high", "Tax office letterhead, date of the notice at the top right."));
                fake.Reply(Answer("Utilities", "Example City Utilities Ltd", "Annual electricity bill", "2026-10-28", "full", "high",
                    "Sender not in the list: utility company letterhead; invoice date below the address."));
                fake.Reply(Answer("Example Bank", "", "Account statement", "2026-10-31", "full", "low", "Statement no. 10, subject taken only from the table heading."));
                fake.Reply(Answer("Property Mgmt", "", "Service charge statement 2025", "2026", "year", "high", "Billing period 2025, only the year is given."));
            }
            var fetch = Ctl<Button>(d, "FetchButton");
            Pump.Until(() => fetch.IsEnabled);
            Click(fetch);
            Pump.Until(() => !d.IsKiWaiting && d.PreviewCurrent && fake.Calls.Count == scans.Length);
            Ctl<ListBox>(d, "PreviewList").SelectedIndex = 0;
            d.FocusList();
            Pump.Until(() => d.ReasonText != null);
            Assert.Equal(0, d.ConflictCount);
            Assert.Contains(true, d.YellowRows);

            if (sendersFile == null) Shoot(w, lang, contentFile);
            else
            {
                Click(Ctl<Button>(d, "SenderListButton"));
                var (dw, list) = WaitForDialog<SenderListDialog>(w);
                Pump.Until(() => list.Lines.Length == 4);
                Shoot(dw, lang, sendersFile);
                dw.Close();
                Pump.Until(() => !dw.IsVisible);
            }
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => Overlays(w).Current == null);
            w.Close();
        }

        // ---- KI-Einstellungen, Rückfrage ----

        /// <summary>
        /// Einstellungen (Strg+,) bei der Gruppe „KI“: drei Anbieter (Claude, lokal Ollama, ein OpenAI-kompatibler Dienst), die Funktionen auf
        /// verschiedene Anbieter geleitet, eine mit „jedes Mal fragen“; mit <paramref name="usage"/> bis hinunter zu Monatslimit und Verbrauch
        /// des Monats (der Speicherort darunter mit dem echten Testpfad bleibt außerhalb des Bildes).
        /// </summary>
        [SupportedOSPlatform("windows")]
        static void RenderKiSettings(string lang, ThemeMode theme, string? file, bool usage)
        {
            using var env = new TestEnv();
            Sample s = lang == "de" ? Sample.German : Sample.English;
            s.Create(env.Data);
            var platform = new MappedPlatform(@"D:\", env.Data, s.DriveLabel);
            SeedKi(env, platform, more: true, routes: k =>
            {
                k.Routes[KiFeature.RenameByExample] = new KiRoute { ProviderId = "ollama" };
                k.Routes[KiFeature.Pattern] = new KiRoute { ProviderId = "cloud" };
                k.Routes[KiFeature.NameFromContent] = new KiRoute { ProviderId = "claude", AskEveryTime = true };
                k.MonthlyLimitUsd = 20m;
            });
            var ledger = new KiUsageLedger(env.SettingsDir);
            for (int i = 0; i < 37; i++) ledger.Add("claude", "claude-opus-5-5", new KiUsage(1_830 + 17 * i, 240 + 3 * i, 0), 0.0122m);
            for (int i = 0; i < 12; i++) ledger.Add("claude", "claude-opus-5-5", new KiUsage(6_200, 410, 0), 0.0330m);
            for (int i = 0; i < 9; i++) ledger.Add("ollama", "llama3.2", new KiUsage(640, 90, 0), null);
            for (int i = 0; i < 5; i++) ledger.Add("cloud", "model-x", new KiUsage(1_120, 130, 0), null);
            var (w, _) = StartMain(env, platform, lang, theme, @"D:\" + s.Left, @"D:\" + s.Right, height: 900);

            w.Execute("app.settings");
            SettingsWindow sw = WaitForOverlay<SettingsWindow>(w);
            Pump.Until(() => Ctl<Control>(sw, "KiGroup").IsVisible && sw.KiUsageRows.Count == 4 && sw.KiRouteRows.Count == Enum.GetValues<KiFeature>().Length);
            var group = Ctl<Control>(sw, "KiGroup");
            var usageSection = Ctl<Control>(sw, "KiUsageSection");
            var scroll = group.FindAncestorOfType<ScrollViewer>()!;
            Pump.Until(() => group.Bounds.Height > 0 && usageSection.Bounds.Height > 0);
            var content = (Visual)scroll.Content!;
            double y = usage
                ? usageSection.TranslatePoint(new Point(0, usageSection.Bounds.Height + 6), content)!.Value.Y - scroll.Viewport.Height
                : group.TranslatePoint(new Point(0, 0), content)!.Value.Y;
            scroll.Offset = new Vector(0, y);
            Pump.Until(() => Math.Abs(scroll.Offset.Y - Math.Min(y, scroll.Extent.Height - scroll.Viewport.Height)) < 1);

            Shoot(w, lang, file);
            Press(w, Key.Escape, PhysicalKey.Escape);
            w.Close();
        }

        /// <summary>Rückfrage vor dem ersten Senden von „Namen aus dem Inhalt“ an Claude (eigenes Fenster); abgebrochen – nichts wird gesendet.</summary>
        [SupportedOSPlatform("windows")]
        static void RenderKiConsent(string lang, ThemeMode theme, string? file)
        {
            using var env = new TestEnv();
            Sample s = lang == "de" ? Sample.German : Sample.English;
            s.Create(env.Data);
            var platform = new MappedPlatform(@"D:\", env.Data, s.DriveLabel);
            SeedKi(env, platform);
            var fake = new FakeKiProvider();
            var (w, _) = StartMain(env, platform, lang, theme, @"D:\" + s.Left, @"D:\" + s.Right, ki: fake);

            var request = new KiRequest(KiFeature.NameFromContent, "System", [new KiText("…")], ContentNamer.Schema(false),
                KiData.Content | KiData.Hints | KiData.Names);
            Task<KiResult?> sent = w.Ki.SendAsync(request, TestContext.Current.CancellationToken);
            var (dw, d) = WaitForDialog<KiConsentDialog>(w);
            Pump.Until(() => d.AcceptsInput);

            Shoot(dw, lang, file);
            Click(Ctl<Button>(d, "CancelButton"));
            Pump.Until(() => sent.IsCompleted);
            Assert.Null(sent.Result);
            Assert.Empty(fake.Calls);
            w.Close();
        }

        // ---- Stand 4.1: Zusammenfassen, Ordner aufräumen, Fehler erklären ----

        /// <summary>Beispielordner „Ablage“ bzw. „Filing“ mit fünf Dateien (feste Größe und Zeit) und dem Unterordner für Rechnungen.</summary>
        [SupportedOSPlatform("windows")]
        static (string Folder, string[] Files) SeedFiling(TestEnv env, bool de)
        {
            string name = de ? "Ablage" : "Filing";
            string dir = Directory.CreateDirectory(Path.Combine(env.Data, name)).FullName;
            string[] files = de
                ? ["Rechnung R-1043.pdf", "Rechnung R-1044.pdf", "Mietvertrag Musterstraße 1.pdf", "Urlaub 2024 001.jpg", "Notiz.txt"]
                : ["Invoice R-1043.pdf", "Invoice R-1044.pdf", "Lease Sample Street 1.pdf", "Holiday 2024 001.jpg", "Notes.txt"];
            int[] sizes = [184_320, 176_128, 412_672, 2_965_504, 1_024];
            for (int i = 0; i < files.Length; i++) File.WriteAllBytes(Path.Combine(dir, files[i]), new byte[sizes[i]]);
            Directory.CreateDirectory(Path.Combine(dir, de ? "Rechnungen" : "Invoices"));
            foreach (string f in files) File.SetLastWriteTime(Path.Combine(dir, f), ShotStamp);
            FixFolderTimes(dir);
            Directory.SetLastWriteTime(dir, ShotStamp);
            return (name, files);
        }

        /// <summary>Zusammenfassen (Strg+Umschalt+Q) einer Rechnung: Text, Stichpunkte, „Gesendet: …“; Ersatzleser und Ersatz-Anbieter.</summary>
        [SupportedOSPlatform("windows")]
        static void RenderKiSummary(string lang, ThemeMode theme, string? file)
        {
            using var env = new TestEnv();
            bool de = lang == "de";
            var (folder, files) = SeedFiling(env, de);
            var platform = new MappedPlatform(@"D:\", env.Data, de ? "Daten" : "Data");
            SeedKi(env, platform);
            var fake = new FakeKiProvider().Reply(JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["summary"] = de
                    ? "Rechnung der Musterstadtwerke GmbH über den Stromverbrauch des dritten Quartals, zahlbar innerhalb von 14 Tagen."
                    : "Invoice from Example City Utilities Ltd for the electricity used in the third quarter, payable within 14 days.",
                ["points"] = de
                    ? new[] { "Rechnungsnummer: R-1043", "Betrag: 120,00 Euro", "Fällig: 15. November 2026" }
                    : new[] { "Invoice number: R-1043", "Amount: 120.00 EUR", "Due: 15 November 2026" },
            }));
            var (w, rt) = StartMain(env, platform, lang, theme, @"D:\" + folder, @"D:\" + folder, ki: fake);
            rt.Services.Documents = new FixedDocuments(new Dictionary<string, string> { [files[0]] = de ? "Rechnung Nr. R-1043 der Musterstadtwerke GmbH. Stromverbrauch drittes Quartal. Betrag 120,00 Euro, zahlbar bis 15. November 2026." : "Invoice no. R-1043 from Example City Utilities Ltd. Electricity used in the third quarter. Amount 120.00 EUR, payable by 15 November 2026." });
            rt.Services.Ki!.Gate.Confirm(new KiConsent(KiFeature.Summarize, "claude", KiData.Content | KiData.Names, DateTime.UtcNow, null));
            Assert.True(rt.Ws.Left.Active.View.TrySelect(files[0]));

            Press(w, Key.Q, PhysicalKey.Q, RawInputModifiers.Control | RawInputModifiers.Shift);
            var d = WaitForOverlay<KiTextDialog>(w);
            Pump.Until(() => d.AcceptsInput);
            Assert.Single(fake.Calls);

            Shoot(w, lang, file);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => Overlays(w).Current == null);
            w.Close();
        }

        /// <summary>Ordner aufräumen (Strg+Umschalt+O): der Startdialog („Wonach ordnen?“) bzw. – mit <paramref name="preview"/> – die Vorschau; ausgeführt wird nichts.</summary>
        [SupportedOSPlatform("windows")]
        static void RenderKiOrganize(string lang, ThemeMode theme, string? file, bool preview)
        {
            using var env = new TestEnv();
            bool de = lang == "de";
            var (folder, files) = SeedFiling(env, de);
            var platform = new MappedPlatform(@"D:\", env.Data, de ? "Daten" : "Data");
            SeedKi(env, platform);
            string invoices = de ? "Rechnungen" : "Invoices", contracts = de ? "Verträge" : "Contracts", photos = de ? "Fotos" : "Photos";
            var fake = new FakeKiProvider().Reply(JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["assignments"] = new object[]
                {
                    new Dictionary<string, string> { ["file"] = files[0], ["folder"] = invoices, ["newName"] = "" },
                    new Dictionary<string, string> { ["file"] = files[1], ["folder"] = invoices, ["newName"] = "" },
                    new Dictionary<string, string> { ["file"] = files[2], ["folder"] = contracts, ["newName"] = "" },
                    new Dictionary<string, string> { ["file"] = files[3], ["folder"] = photos, ["newName"] = "" },
                },
                ["explanation"] = de ? "Nach Art geordnet: Rechnungen, Verträge und Fotos." : "Organized by kind: invoices, contracts and photos.",
            }));
            var (w, rt) = StartMain(env, platform, lang, theme, @"D:\" + folder, @"D:\" + folder, height: 760, ki: fake);
            rt.Services.Ki!.Gate.Confirm(new KiConsent(KiFeature.Organize, "claude", KiData.Names | KiData.FileList | KiData.Sentence, DateTime.UtcNow, null));

            Press(w, Key.O, PhysicalKey.O, RawInputModifiers.Control | RawInputModifiers.Shift);
            var start = WaitForOverlay<OrganizeStartDialog>(w);
            Pump.Until(() => start.AcceptsInput);
            if (!preview)
            {
                Assert.Empty(fake.Calls);
                Shoot(w, lang, file);
                Press(w, Key.Escape, PhysicalKey.Escape);
                Pump.Until(() => Overlays(w).Current == null);
                w.Close();
                return;
            }

            Press(w, Key.Enter, PhysicalKey.Enter);
            var d = WaitForOverlay<OrganizePreviewDialog>(w);
            Pump.Until(() => d.AcceptsInput && d.ListedRows.Count > 0);
            Assert.Single(fake.Calls);
            Assert.Equal(files.Length, d.Rows.Count);

            Shoot(w, lang, file);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => Overlays(w).Current == null);
            Assert.Equal(files.Length, Directory.GetFiles(Path.Combine(env.Data, folder)).Length);   // nichts verändert
            w.Close();
        }

        /// <summary>Auftrag, der einmal nach einem Fehler fragt (wie ein Kopierauftrag) – für den Fehlerdialog mit der Erklärung.</summary>
        sealed class AskErrorJob(ErrorInfo error, string title) : Job
        {
            public override string Title => title;

            protected override async Task RunAsync(JobContext ctx)
            {
                if (await ctx.Prompt.AskErrorAsync(this, error) == ErrorAnswer.Skip) AddIssue(new JobIssue(error.Path, error.Message));
            }
        }

        /// <summary>Fehlerdialog eines Kopierauftrags mit der Erklärung der KI („Erklären (KI)“ gedrückt); der Auftrag wartet, nichts wird geändert.</summary>
        [SupportedOSPlatform("windows")]
        static void RenderKiExplain(string lang, ThemeMode theme, string? file)
        {
            using var env = new TestEnv();
            bool de = lang == "de";
            var (folder, files) = SeedFiling(env, de);
            var platform = new MappedPlatform(@"D:\", env.Data, de ? "Daten" : "Data");
            SeedKi(env, platform);
            var fake = new FakeKiProvider().Reply(JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["cause"] = de ? "Die Datei ist noch in einem anderen Programm geöffnet, zum Beispiel in einem Textverarbeitungsprogramm."
                               : "The file is still open in another program, for example in a word processor.",
                ["solution"] = de ? "Das Programm schließen und dann „Wiederholen“ wählen. Hilft das nicht, die Datei später noch einmal kopieren."
                                  : "Close that program and then choose “Retry”. If that does not help, copy the file again later.",
            }));
            var (w, rt) = StartMain(env, platform, lang, theme, @"D:\" + folder, @"D:\" + folder, height: 760, ki: fake);
            w.Host.KiHome = @"D:\Benutzer\Max Mustermann";   // erfundener Benutzerordner (nur für das Anonymisieren der Anfrage)
            rt.Services.Ki!.Gate.Confirm(new KiConsent(KiFeature.ExplainError, "claude", KiData.Error, DateTime.UtcNow, null));

            string path = @"D:\Benutzer\Max Mustermann\Dokumente\" + files[0];
            string message = de ? "Die Datei wird von einem anderen Programm verwendet: " + path : "The file is in use by another program: " + path;
            var job = new AskErrorJob(new ErrorInfo(path, FsError.InUse, message, []), de ? "Kopieren nach Ablage" : "Copy to Filing");
            rt.Services.Queue!.Enqueue(job);
            var d = WaitForOverlay<ErrorDialog>(w);
            Pump.Until(() => d.AcceptsInput && d.ExplainButton.IsVisible);
            Click(d.ExplainButton);
            Pump.Until(() => d.ExplanationVisible);
            Assert.Single(fake.Calls);

            Shoot(w, lang, file);
            rt.Services.Queue!.Cancel(job);
            Pump.Until(() => job.IsFinished, 20000);
            w.Close();
        }


        // ---- Rückgängig-Verlauf ----

        /// <summary>
        /// Rückgängig-Verlauf (Befehlspalette → „Rückgängig-Verlauf …“) mit sechs Aktionen in der Sprache der Oberfläche: offene, eine teilweise
        /// und zwei ganz zurückgenommene (grau). Das Journal wird vor dem Start geschrieben; zurückgenommen wird nichts.
        /// </summary>
        [SupportedOSPlatform("windows")]
        static void RenderUndoHistory(string lang, ThemeMode theme, string? file)
        {
            using var env = new TestEnv();
            L.Init(lang);   // die Titel stehen in der Sprache, in der die Aktionen liefen
            bool de = lang == "de";
            Sample s = de ? Sample.German : Sample.English;
            s.Create(env.Data);
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = lang, Theme = theme });   // legt den Einstellungsordner an
            string left = @"D:\" + s.Left, photos = @"D:\" + s.Right;
            var journal = new UndoJournal(env.SettingsDir);
            var at = new DateTime(2026, 11, 3, 8, 2, 0, DateTimeKind.Utc);
            UndoAction Add(int minutes, string title, UndoStepKind kind, params string[] names)
            {
                var a = new UndoAction(Guid.NewGuid(), at.AddMinutes(minutes), title, UndoRecorder.UserOrigin,
                    names.Select(n => new UndoStep(kind, kind == UndoStepKind.Created ? "" : left + @"\" + n, left + @"\" + n, null)).ToList());
                journal.Append(a);
                return a;
            }

            UndoAction folder = Add(0, L.F("Neuer Ordner: {0}", s.LeftFolders[2]), UndoStepKind.Created, s.LeftFolders[2]);
            Add(8, L.F("Kopieren nach {0}", left + @"\" + s.LeftFolders[1]), UndoStepKind.Copied, s.LeftFiles[0], s.LeftFiles[1], s.LeftFiles[2]);
            UndoAction one = Add(19, L.F("Umbenennen: {0} → {1}", de ? "Notiz.txt" : "Note.txt", s.LeftFiles[3]), UndoStepKind.Renamed, s.LeftFiles[3]);
            UndoAction moved = Add(33, L.F("Verschieben nach {0}", photos + @"\" + s.RightFolders[0]), UndoStepKind.Moved,
                s.RightFiles[0], s.RightFiles[1], s.RightFiles[2], s.RightFiles[3]);
            Add(46, L.F("In den Papierkorb: {0}", L.F("{0} Elemente", 2)), UndoStepKind.Recycled, s.LeftFiles[5], s.LeftFiles[6]);
            Add(63, L.F("Mehrfach-Umbenennen ({0})", 5), UndoStepKind.Renamed, s.RightFiles.Take(5).ToArray());
            journal.MarkUndone(folder.Id);
            journal.MarkUndone(one.Id);
            journal.MarkStepsUndone(moved.Id, [0, 1]);

            var platform = new MappedPlatform(@"D:\", env.Data, s.DriveLabel);
            var (w, _) = StartMain(env, platform, lang, theme, left, photos);
            w.Execute("undo.history");
            UndoHistoryDialog d = WaitForOverlay<UndoHistoryDialog>(w);
            Pump.Until(() => d.Items.Count == 6);
            Assert.True(d.IsMuted(3) && d.IsMuted(5) && !d.IsMuted(2));

            Shoot(w, lang, file);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => Overlays(w).Current == null);
            w.Close();
        }

        // ---- Belegeingang (Stand 3) ----

        /// <summary>
        /// Beispiel eines Belegeingangs in einer Sprache: Job, Eingang und Archiv unter „D:\“, Archivordner mit je einem abgelegten Beleg (ein
        /// ausgeschlossener Bilderordner), Absenderliste und Hinweise. Alle Namen erfunden (Musterstadt, Max Mustermann).
        /// </summary>
        sealed record InboxSample(string Job, string OtherJob, string Input, string Archive, string Excluded, (string Folder, string File)[] Filed,
            (string Long, string Short)[] Senders, string Hints)
        {
            public static readonly InboxSample German = new("Belegeingang privat", "Scanner Büro", "Scan", "Archiv", "_Bilder",
                [
                    (@"Haus\Energie\Strom", "Stadtwerke Musterstadt - Abrechnung Strom (SW0012345678) - 251204.pdf"),
                    (@"Haus\Energie\Gas", "Stadtwerke Musterstadt - Abrechnung Gas (SW0012345679) - 251204.pdf"),
                    (@"Haus\Handwerker", "Schornsteinfeger Muster - RE 123-4567 - Gartenhaus - 240923.pdf"),
                    (@"Steuer\Grundsteuer", "FA Musterstadt - Bescheid Grundsteuerwert Hauptfeststellung 1.1.2022 - 231013.pdf"),
                    (@"Versicherung\Musterversicherung", "Musterversicherung - Beitragsrückerstattung für das Jahr 2025 - 260721.pdf"),
                ],
                [
                    ("Stadtwerke Musterstadt GmbH", "Stadtwerke Musterstadt"), ("Finanzamt Musterstadt", "FA Musterstadt"),
                    ("Musterversicherung a.G.", "Musterversicherung"), ("Bezirksschornsteinfeger Muster", "Schornsteinfeger Muster"),
                ],
                "Personenkürzel: MM = Max Mustermann\nObjekte: Wohnhaus, Gartenhaus");

            public static readonly InboxSample English = new("Home receipts", "Office scanner", "Scans", "Archive", "_Pictures",
                [
                    (@"House\Energy\Electricity", "Example City Utilities - Electricity bill (SW0012345678) - 251204.pdf"),
                    (@"House\Energy\Gas", "Example City Utilities - Gas bill (SW0012345679) - 251204.pdf"),
                    (@"House\Trades", "Chimney Sweep Example - INV 123-4567 - Garden shed - 240923.pdf"),
                    (@"Tax\Property tax", "Tax Office Example City - Property value assessment 1.1.2022 - 231013.pdf"),
                    (@"Insurance\Example Insurance", "Example Insurance - Premium refund for 2025 - 260721.pdf"),
                ],
                [
                    ("Example City Utilities Ltd", "Example City Utilities"), ("Example City Tax Office", "Tax Office Example City"),
                    ("Example Insurance Mutual", "Example Insurance"), ("Example Chimney Sweeping", "Chimney Sweep Example"),
                ],
                "Initials: MM = Max Mustermann\nProperties: main house, garden shed");

            public string InputDir => @"D:\" + Input;
            public string ArchiveRoot => @"D:\" + Archive;
        }

        /// <summary>Feste Zeit der Beispieldateien und -ordner des Belegeingangs: die Bilder hängen nicht von der Uhr ab.</summary>
        static readonly DateTime ShotStamp = new(2026, 11, 3, 9, 14, 0, DateTimeKind.Local);

        /// <summary>Setzt die Änderungszeit von <paramref name="root"/> und allen Ordnern darunter auf <see cref="ShotStamp"/>, die tiefsten zuerst.</summary>
        static void FixFolderTimes(string root)
        {
            foreach (string d in Directory.GetDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).Append(root))
                Directory.SetLastWriteTime(d, ShotStamp);
        }

        /// <summary>
        /// Legt Eingang, Archiv (Ordner, Belege, Archivbestand Archiv.json) und den Job samt Absenderliste an – Pfade des Jobs unter „D:\“ über
        /// <paramref name="platform"/>. Mit <paramref name="change"/> vor dem Speichern geändert. Liefert den Job und seinen Ordner im Einstellungsort.
        /// </summary>
        [SupportedOSPlatform("windows")]
        static (InboxJob Job, string JobDir) SeedInbox(TestEnv env, MappedPlatform platform, InboxSample x, Action<InboxJob>? change = null)
        {
            string input = Directory.CreateDirectory(Path.Combine(env.Data, x.Input)).FullName;
            string archive = Directory.CreateDirectory(Path.Combine(env.Data, x.Archive)).FullName;
            Directory.CreateDirectory(Path.Combine(archive, x.Excluded));
            foreach (var (folder, name) in x.Filed)
            {
                string dir = Directory.CreateDirectory(Path.Combine(archive, folder)).FullName;
                string p = Path.Combine(dir, name);
                File.WriteAllBytes(p, Encoding.ASCII.GetBytes("%PDF-1.7\n%%EOF\n"));
                File.SetLastWriteTime(p, ShotStamp);
            }
            // feste Zeiten auch für die Ordner (das Hauptfenster zeigt sie hinter dem Job-Fenster) – von innen nach außen, erst nach den Dateien
            FixFolderTimes(archive);
            FixFolderTimes(input);
            var job = new InboxJob { Name = x.Job, InputDir = x.InputDir, ArchiveRoot = x.ArchiveRoot, Excluded = [x.Excluded] };
            job.Naming.Hints = x.Hints;
            change?.Invoke(job);
            var store = new JobStore(new SettingsPlace(env.SettingsDir, true, true, null));
            store.Save(job, null);
            string jobDir = store.DirOf(job.Name);
            var senders = JobSenders.For(new InboxJob(), jobDir);
            foreach (var (l, s) in x.Senders) senders.Add(l, s);
            ArchiveIndex index = ArchiveIndex.BuildAsync(platform.Fs, x.ArchiveRoot, job.Excluded, job.Naming.Template, null, null, CancellationToken.None)
                .GetAwaiter().GetResult();
            index.Save(jobDir);
            return (job, jobDir);
        }

        /// <summary>
        /// Belegeingang-Fenster (Befehl „Belegeingang öffnen“) mit sechs Belegen im Transfer: zwei sichere (vorbelegt), einer mit neuem Absender,
        /// neuem Ordner und nur dem Jahr, eine E-Rechnung aus einer E-Mail, einer „vor Änderung der Einstellungen erstellt“ und einer ohne
        /// Vorschlag; eine Datei im Fehlerordner. Die erste Zeile ist gewählt (Begründung, Name und Ziel unten). Nichts wird gesendet oder abgelegt.
        /// </summary>
        [SupportedOSPlatform("windows")]
        static void RenderInbox(string lang, ThemeMode theme, string? file)
        {
            using var env = new TestEnv();
            L.Init(lang);   // Texte der Beispieldateien (Begründung im Fehlerordner) in der Sprache der Oberfläche
            bool de = lang == "de";
            Sample s = de ? Sample.German : Sample.English;
            InboxSample x = de ? InboxSample.German : InboxSample.English;
            s.Create(env.Data);
            var platform = new MappedPlatform(@"D:\", env.Data, s.DriveLabel);
            SeedKi(env, platform);
            var (job, jobDir) = SeedInbox(env, platform, x);
            var (w, rt) = StartMain(env, platform, lang, theme, @"D:\" + x.Input, @"D:\" + x.Archive, height: 760);
            Pump.Until(() => w.StartJobs is { IsCompleted: true });

            // Belege im Transfer, wie ein Lauf sie hinterlässt (Fassung der Einstellungen wie jetzt; einer mit einer älteren)
            string version = job.SettingsVersion(rt.Services.Ki!.Settings);
            string transfer = Directory.CreateDirectory(Path.Combine(env.Data, x.Input, InboxJob.TransferFolder)).FullName;
            var added = new DateTime(2026, 12, 10, 8, 12, 0, DateTimeKind.Utc);
            var entries = new List<TransferEntry>();
            void Add(string scan, Proposal? p, Marks marks = Marks.None, string? v = null)
            {
                byte[] data = Encoding.ASCII.GetBytes("%PDF-1.7\n% " + scan + "\n%%EOF\n");
                File.WriteAllBytes(Path.Combine(transfer, scan), data);
                entries.Add(new TransferEntry
                {
                    File = x.InputDir + @"\" + InboxJob.TransferFolder + @"\" + scan, Sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(data)),
                    OriginalName = scan, State = p == null ? TransferState.New : TransferState.Proposed, AddedUtc = added.AddMinutes(entries.Count),
                    Proposal = p, Marks = marks, SettingsVersion = p == null ? null : v ?? version,
                });
            }
            static Proposal P(string name, string folder, bool safe, string reason, bool newFolder = false, (string Long, string Short)? sender = null)
                => new()
                {
                    Name = name, Folder = folder, KiName = name, KiFolder = folder, Reason = reason, Safe = safe, NewFolder = newFolder,
                    NewSenderLong = sender?.Long, NewSenderShort = sender?.Short,
                };
            if (de)
            {
                Add("Scan_0812.pdf", P("Stadtwerke Musterstadt - Abrechnung Strom (SW0012345678) - 261204.pdf", @"Haus\Energie\Strom", true,
                    "Briefkopf der Stadtwerke Musterstadt, Vertragsnummer wie bei der Abrechnung im Archiv; Rechnungsdatum 04.12.2026 oben rechts."));
                Add("Scan_0813.pdf", P("Musterversicherung - Leistungsabrechnung MM - 261201.pdf", @"Versicherung\Musterversicherung", true,
                    "Leistungsabrechnung für Max Mustermann (MM laut Hinweis), Datum des Schreibens 01.12.2026."));
                Add("Scan_0814.pdf", P("Neue Versicherung AG - Versicherungsschein - 2026.pdf", @"Versicherung\Neue Versicherung AG", false,
                    "Absender nicht in der Liste; im Dokument ist nur das Jahr 2026 zu erkennen.", newFolder: true,
                    sender: ("Neue Versicherung AG", "Neue Versicherung AG")), Marks.NewSender | Marks.NewFolder | Marks.DateYearOnly);
                Add("RE-2026-0815.pdf", P("Elektro Beispiel - RE 2026-0815 - Wohnhaus - 261128.pdf", @"Haus\Handwerker", false,
                    "Rechnung aus einer E-Mail mit eingebetteter Rechnungs-XML; Absender noch nicht in der Liste.",
                    sender: ("Elektro Beispiel GmbH", "Elektro Beispiel")), Marks.NewSender | Marks.EInvoice);
                Add("Scan_0816.pdf", P("FA Musterstadt - Bescheid Grundsteuerwert - 261013.pdf", @"Steuer\Grundsteuer", true,
                    "Briefkopf des Finanzamts, Datum des Bescheids 13.10.2026."), v: "fassung-vorher");
                Add("Scan_0817.pdf", null);
            }
            else
            {
                Add("Scan_0812.pdf", P("Example City Utilities - Electricity bill (SW0012345678) - 261204.pdf", @"House\Energy\Electricity", true,
                    "Letterhead of Example City Utilities, contract number as on the bill in the archive; invoice date 04.12.2026 at the top right."));
                Add("Scan_0813.pdf", P("Example Insurance - Benefit statement MM - 261201.pdf", @"Insurance\Example Insurance", true,
                    "Benefit statement for Max Mustermann (MM per the hints), letter dated 01.12.2026."));
                Add("Scan_0814.pdf", P("New Insurance plc - Policy schedule - 2026.pdf", @"Insurance\New Insurance plc", false,
                    "Sender not in the list; only the year 2026 can be read in the document.", newFolder: true,
                    sender: ("New Insurance plc", "New Insurance plc")), Marks.NewSender | Marks.NewFolder | Marks.DateYearOnly);
                Add("INV-2026-0815.pdf", P("Example Electrics - INV 2026-0815 - Main house - 261128.pdf", @"House\Trades", false,
                    "Invoice from an e-mail with an embedded invoice XML; sender not yet in the list.",
                    sender: ("Example Electrics Ltd", "Example Electrics")), Marks.NewSender | Marks.EInvoice);
                Add("Scan_0816.pdf", P("Tax Office Example City - Property value assessment - 261013.pdf", @"Tax\Property tax", true,
                    "Tax office letterhead, notice dated 13.10.2026."), v: "earlier-settings");
                Add("Scan_0817.pdf", null);
            }
            new TransferStore(jobDir).Update(l => l.AddRange(entries));
            // eine abgewiesene Datei mit Begründung im Fehlerordner
            string errors = Directory.CreateDirectory(Path.Combine(env.Data, x.Input, InboxJob.ErrorFolder)).FullName;
            File.WriteAllBytes(Path.Combine(errors, "Scan_0809.pdf"), Encoding.ASCII.GetBytes("%PDF-1.7\n%%EOF\n"));
            File.WriteAllText(Path.Combine(errors, "Scan_0809.pdf.txt"), L.F("Grund: {0}", L.F("enthält aktive Inhalte: {0}", "JavaScript")) + "\r\n",
                new UTF8Encoding(true));
            foreach (string f in Directory.GetFiles(Path.Combine(env.Data, x.Input), "*", SearchOption.AllDirectories)) File.SetLastWriteTime(f, ShotStamp);
            FixFolderTimes(Path.Combine(env.Data, x.Input));

            _ = w.NewContext().Ui.OpenInboxAsync(null);
            Aitri.Inbox.InboxWindow? opened = null;
            Pump.Until(() => (opened = w.Inbox) is { Idle: true } && opened.Rows.Count == entries.Count);
            Aitri.Inbox.InboxWindow iw = opened!;
            iw.Width = 1180;
            iw.Height = 640;
            Pump.Until(() => iw.ErrorFiles.Count == 1 && iw.Current != null);
            Assert.Equal([true, true, false, false, false, false], iw.Rows.Select(r => r.Checked));

            Shoot(iw, lang, file);
            iw.Close();
            w.Close();
        }

        enum JobShot { Top, Naming, Ki, Preauth }

        /// <summary>
        /// Job-Fenster des Beispiel-Jobs (Befehl „Belegeingang: Job bearbeiten …“) über dem Hauptfenster: <see cref="JobShot.Top"/> oben (Name,
        /// Ordner, Zeitplan), <see cref="JobShot.Naming"/> ab der Benennung (Vorlage mit Live-Beispiel aus dem Archiv, Hinweise, Höchstlängen),
        /// <see cref="JobShot.Ki"/> ab der KI mit „Was gesendet wird“ und der Erlaubnis bis zum Ende; <see cref="JobShot.Preauth"/>: der Job
        /// läuft täglich um 07:30 (Vorautorisierung erteilt), „sicher erkannte automatisch ablegen“ fragt die erweiterte Vorautorisierung – das
        /// Bild zeigt sie, danach abgebrochen. Gespeichert und gesendet wird nichts.
        /// </summary>
        [SupportedOSPlatform("windows")]
        static void RenderJob(string lang, ThemeMode theme, string? file, JobShot shot)
        {
            using var env = new TestEnv();
            bool de = lang == "de";
            Sample s = de ? Sample.German : Sample.English;
            InboxSample x = de ? InboxSample.German : InboxSample.English;
            s.Create(env.Data);
            var platform = new MappedPlatform(@"D:\", env.Data, s.DriveLabel);
            SeedKi(env, platform);
            var ki = env.Store.Load<KiSettings>(KiSettings.FileName)!;
            var (job, _) = SeedInbox(env, platform, x, j =>
            {
                j.Schedule = new Schedule(ScheduleKind.DailyAt, At: new TimeOnly(7, 30));
                JobPreauth p = j.Needs(ki);
                p.ConfirmedUtc = new DateTime(2026, 12, 10, 7, 0, 0, DateTimeKind.Utc);
                j.Preauth = p;
                new KiGate(ki, env.Store, new KiUsageLedger(env.SettingsDir))
                    .Confirm(new KiConsent(KiFeature.Inbox, p.ProviderId, p.Sends, p.ConfirmedUtc, j.Id.ToString("N")));
            });
            // ein zweiter Job (die Absenderliste ließe sich von ihm mitbenutzen)
            new JobStore(new SettingsPlace(env.SettingsDir, true, true, null))
                .Save(new InboxJob { Name = x.OtherJob, InputDir = @"D:\" + x.OtherJob, ArchiveRoot = x.ArchiveRoot }, null);
            var (w, _) = StartMain(env, platform, lang, theme, @"D:\" + x.Input, @"D:\" + x.Archive, height: 900);
            Pump.Until(() => w.StartJobs is { IsCompleted: true });

            _ = w.NewContext().Ui.EditJobAsync(job);
            Aitri.Inbox.JobWindow? found = null;
            Pump.Until(() => (found = Overlays(w).Current as Aitri.Inbox.JobWindow) is { Ready: true });
            Aitri.Inbox.JobWindow jw = found!;
            // das Live-Beispiel der Vorlage stammt aus dem Archivbestand
            Pump.Until(() => jw.TemplateExample.Text?.Contains(x.Filed[0].File[..20], StringComparison.Ordinal) == true);
            // blättert die Einstellungen so, dass die Gruppe über dem Feld oben steht
            void ScrollTo(Control field)
            {
                var scroll = jw.GetVisualDescendants().OfType<ScrollViewer>().First();
                var content = (Visual)scroll.Content!;
                Pump.Until(() => field.Bounds.Height > 0);
                double y = field.TranslatePoint(new Point(0, 0), content)!.Value.Y - 40;
                scroll.Offset = new Vector(0, y);
                Pump.Until(() => Math.Abs(scroll.Offset.Y - Math.Min(y, scroll.Extent.Height - scroll.Viewport.Height)) < 1);
            }
            switch (shot)
            {
                case JobShot.Top:
                    Shoot(w, lang, file);
                    break;
                case JobShot.Naming:
                    ScrollTo(jw.NamingButton);
                    Shoot(w, lang, file);
                    break;
                case JobShot.Ki:
                    ScrollTo(jw.ProviderBox);
                    Shoot(w, lang, file);
                    break;
                case JobShot.Preauth:
                    jw.FilingBox.SelectedIndex = 1;
                    var (dw, pd) = WaitForDialog<Aitri.Inbox.PreauthDialog>(w);
                    Pump.Until(() => pd.AcceptsInput);
                    Shoot(dw, lang, file);
                    Click(pd.CancelButton);
                    Pump.Until(() => !dw.IsVisible && jw.Idle);
                    Assert.Equal(0, jw.FilingBox.SelectedIndex);   // abgebrochen: bleibt bei der Vorschlagsliste
                    break;
            }
            w.Close();
        }

        /// <summary>
        /// Die Meldung am Infobereich (eigenes kleines Fenster) nach Läufen zweier Jobs, in den Texten des Laufs: „3 Belege warten auf Freigabe,
        /// 1 Fehler“ und „2 Belege automatisch abgelegt, 1 Beleg wartet auf Freigabe“.
        /// </summary>
        [SupportedOSPlatform("windows")]
        static void RenderNotification(string lang, ThemeMode theme, string? file)
        {
            L.Init(lang);
            App.ApplyTheme(theme);
            InboxSample x = lang == "de" ? InboxSample.German : InboxSample.English;
            var notices = new List<JobNotice>
            {
                new(x.Job, L.F("{0} Belege warten auf Freigabe", 3) + ", " + L.T("1 Fehler"), true),
                new(x.OtherJob, L.F("{0} Belege automatisch abgelegt", 2) + ", " + L.T("1 Beleg wartet auf Freigabe"), true),
            };
            NotificationWindow n = NotificationWindow.Show(null, notices, _ => { });
            Pump.Until(() => n.IsVisible && n.Lines.Count == 2);
            Shoot(n, lang, file);
            n.Close();
        }
    }

    /// <summary>
    /// Die Windows-Plattform, aber ein gedachter Ordner (z. B. „D:\“) steht für einen echten Testordner: Bilder und Pfadleiste zeigen
    /// neutrale Pfade. Laufwerksliste und freier Platz sind fest; Programme werden nie gestartet.
    /// </summary>
    [SupportedOSPlatform("windows")]
    sealed class MappedPlatform : IPlatform
    {
        const long Free = 412L * 1024 * 1024 * 1024, Total = 953L * 1024 * 1024 * 1024;
        readonly string _virtual, _real;

        public MappedPlatform(string virtualRoot, string realRoot, string label)
        {
            _virtual = virtualRoot;
            _real = realRoot;
            Fs = new MappedFs(new WinFileSystem(), this, new DriveEntry(virtualRoot, label, DriveKind.Fixed, Free, Total));
            Shell = new MappedShell(new WinShell(), this);
        }

        public IFileSystem Fs { get; }
        public IShell Shell { get; }
        public ISecretStore Secrets => Memory;
        public IProcessLauncher Processes { get; } = new WinProcessLauncher();
        public ISystemIntegration Integration { get; } = new MemorySystemIntegration();
        public IEverything? Everything => null;
        public IVolumeWatcher Volumes => NullVolumeWatcher.Instance;

        /// <summary>Die geschützten Werte (nur im Speicher, z. B. ein Beispielschlüssel für die KI-Ansichten).</summary>
        public MemorySecretStore Memory { get; } = new();

        string Real(string path)
        {
            if (!path.StartsWith(_virtual, StringComparison.OrdinalIgnoreCase)) return path;
            string rest = path.Substring(_virtual.Length).TrimStart('\\');
            return rest.Length == 0 ? _real : Path.Combine(_real, rest);
        }

        sealed class MappedFs(IFileSystem inner, MappedPlatform map, DriveEntry drive) : IFileSystem
        {
            public StringComparer NameComparer => inner.NameComparer;
            public IEnumerable<FileEntry> Enumerate(string dir, CancellationToken ct) => inner.Enumerate(map.Real(dir), ct);
            public FileEntry? Stat(string path) => inner.Stat(map.Real(path));
            public void CreateDirectory(string path) => inner.CreateDirectory(map.Real(path));
            public void CreateFile(string path) => inner.CreateFile(map.Real(path));
            public void Rename(string from, string to, bool replace, bool durable = false) => inner.Rename(map.Real(from), map.Real(to), replace, durable);
            public bool IsSameFile(string a, string b) => inner.IsSameFile(map.Real(a), map.Real(b));
            public void DeleteFile(string path) => inner.DeleteFile(map.Real(path));
            public void DeleteEmptyDirectory(string path) => inner.DeleteEmptyDirectory(map.Real(path));
            public Stream OpenRead(string path) => inner.OpenRead(map.Real(path));
            public Stream Create(string path, bool overwrite) => inner.Create(map.Real(path), overwrite);
            public void SetMetadata(string path, DateTime modifiedUtc, DateTime createdUtc, FileAttributes? attributes)
                => inner.SetMetadata(map.Real(path), modifiedUtc, createdUtc, attributes);
            public long FreeSpace(string dir) => drive.Free;
            public bool SameVolume(string a, string b) => inner.SameVolume(map.Real(a), map.Real(b));
            public bool IsInUse(string path) => inner.IsInUse(map.Real(path));
            public bool IsNetwork(string path) => false;
            public IReadOnlyList<DriveEntry> Drives() => [drive];
            public string? ValidateName(string name) => inner.ValidateName(name);
        }

        sealed class MappedShell(IShell inner, MappedPlatform map) : IShell
        {
            public bool CanRecycle(string path) => inner.CanRecycle(map.Real(path));
            public IReadOnlyList<RecycleFailure> Recycle(IReadOnlyList<string> paths) => throw new NotSupportedException("Bildschirmfotos löschen nichts");
            public RecycleFailure? RestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc) => throw new NotSupportedException("Bildschirmfotos löschen nichts");
            public bool CanRestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc) => false;
            public void OpenWithDefault(string path) => throw new NotSupportedException("Tests öffnen keine Programme");
            public bool EditWithDefault(string path) => throw new NotSupportedException("Tests öffnen keine Programme");
            public void OpenWith(string program, string arguments, string path, string workingDir) => throw new NotSupportedException("Tests öffnen keine Programme");
            public void RunInTerminal(string? command, string workingDir) => throw new NotSupportedException("Tests öffnen keine Programme");
            public bool IsDangerousType(string path) => inner.IsDangerousType(map.Real(path));
            public byte[]? IconPng(string path, bool isDir, int size) => inner.IconPng(map.Real(path), isDir, size);
            public IReadOnlyList<string> WhoLocks(string path) => inner.WhoLocks(map.Real(path));
            public IDirWatcher Watch(string dir) => inner.Watch(map.Real(dir));
            public IDirWatcher WatchTree(string dir) => inner.WatchTree(map.Real(dir));
        }
    }
}
