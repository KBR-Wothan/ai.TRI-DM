using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Threading.Tasks;
using Aitri.Dialogs;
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
    /// Bildschirmfotos aus Stand 4 (hell/dunkel, deutsch/englisch): Suchdialog, Suchergebnis mit Kopf- und Lückenzeile, Lückenliste, flache
    /// Ansicht, Vergleichsoptionen, Vergleichsansicht, Vorschau des Angleichens und die Einstellungsgruppe „Suche“. Ein neutrales Beispielarchiv
    /// unter „D:\“ (<see cref="MappedPlatform"/>) und seine Kopie; der Suchindex ist ein echter <see cref="IndexStore"/> in einem Testordner,
    /// gefüllt ohne Leseprozess (Text je Datei vorgegeben). Der Suchindex des Programms selbst wird vor dem Fenster beendet – nichts wird
    /// indiziert, gelesen, gesendet, kopiert oder gelöscht.
    /// </summary>
    public partial class ShotTests
    {
        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_Search()
        {
            Variants("search-dialog", 20_000, (lang, theme, file) => RenderStage4(lang, theme, file, Stage4.SearchDialog));
            Variants("search-result", 20_000, (lang, theme, file) => RenderStage4(lang, theme, file, Stage4.SearchResult));
            Variants("search-gaps", 20_000, (lang, theme, file) => RenderStage4(lang, theme, file, Stage4.SearchGaps));
        }

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_FlatView() => Variants("flat-view", 20_000, (lang, theme, file) => RenderStage4(lang, theme, file, Stage4.Flat));

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_CompareAndSync()
        {
            Variants("compare-options", 20_000, (lang, theme, file) => RenderStage4(lang, theme, file, Stage4.CompareOptions));
            Variants("compare", 20_000, (lang, theme, file) => RenderStage4(lang, theme, file, Stage4.Compare));
            Variants("sync-preview", 20_000, (lang, theme, file) => RenderStage4(lang, theme, file, Stage4.SyncPreview));
        }

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_SettingsSearch() => Variants("settings-search", 20_000, (lang, theme, file) => RenderStage4(lang, theme, file, Stage4.SettingsSearch));

        enum Stage4 { SearchDialog, SearchResult, SearchGaps, Flat, CompareOptions, Compare, SyncPreview, SettingsSearch }

        /// <summary>Eine Datei des Beispielarchivs: Seiten (null = kein Dokumenttext), Zustand im Index, „mit Seiten“ (PDF).</summary>
        sealed record ArchiveFile(string Rel, string[]? Pages, TextState State = TextState.Indexed);

        /// <summary>
        /// Beispielarchiv einer Sprache und seine Kopie: <see cref="Moved"/> liegt in der Kopie unter <see cref="MovedTo"/>, der Ordner
        /// <see cref="RenamedFolder"/> heißt dort <see cref="RenamedTo"/>, <see cref="Newer"/> ist im Archiv neuer, <see cref="LeftOnlyFolder"/>
        /// fehlt in der Kopie, <see cref="RightOnly"/> gibt es nur dort; <see cref="Excluded"/> ist vom Suchort ausgeschlossen.
        /// </summary>
        sealed record ArchiveSample(string Label, string Root, string Copy, string Term, string Excluded, ArchiveFile[] Files, string Moved, string MovedTo,
            string RenamedFolder, string RenamedTo, string Newer, string LeftOnlyFolder, string RightOnly)
        {
            public static readonly ArchiveSample German = new("Daten", "Archiv", "Archiv-Kopie", "Kündigung", "Fotos",
            [
                new("Notizen.txt", ["Kündigung Fitnessstudio bis 30.11. abschicken, Kopie in den Ordner Verträge."]),
                new(@"Rechnungen\R-1041.pdf", ["Stadtwerke Musterstadt – Rechnung R-1041 – Abrechnungszeitraum 01.01.–31.12.2025",
                    "Ihr Vertrag läuft unverändert weiter. Eine Kündigung ist mit einem Monat Frist möglich."]),
                new(@"Rechnungen\R-1043.pdf", ["Elektro Beispiel – Rechnung R-1043 – Wartung der Heizungsanlage"]),
                new(@"Verträge\Mietvertrag Musterstraße 5.pdf", ["Mietvertrag über die Wohnung Musterstraße 5, 12345 Musterstadt", "§ 4 Miete und Nebenkosten",
                    "§ 9 Kündigung: Die Kündigungsfrist beträgt drei Monate zum Monatsende."]),
                new(@"Verträge\Stromvertrag 2026.docx", ["Laufzeit zwölf Monate; danach ist eine Kündigung jederzeit mit einem Monat Frist möglich."]),
                new(@"Versicherung\Hausrat Police 2026.pdf", ["Versicherungsschein Hausrat", "Die Kündigung muss drei Monate vor Ablauf in Textform zugehen."]),
                new(@"Versicherung\Kfz Beitragsrechnung 2026.pdf", ["Beitragsrechnung Kfz-Versicherung 2026"]),
                new(@"Scans\Scan_0412.pdf", [], TextState.NoTextLayer),
                new(@"Scans\Scan_0413.pdf", [], TextState.NoTextLayer),
                new(@"Steuer\Bescheid 2025.pdf", [], TextState.Protected),
                new(@"Fotos\Haus.jpg", null),
            ],
            @"Verträge\Mietvertrag Musterstraße 5.pdf", @"Verträge\2024\Mietvertrag Musterstraße 5.pdf", "Versicherung", "Versicherungen",
            @"Rechnungen\R-1043.pdf", "Steuer", @"Fotos\Garten.jpg");

            public static readonly ArchiveSample English = new("Data", "Archive", "Archive copy", "termination", "Photos",
            [
                new("Notes.txt", ["Send the gym membership termination letter by 30 Nov, copy to the Contracts folder."]),
                new(@"Invoices\INV-1041.pdf", ["Example City Utilities – Invoice INV-1041 – billing period 1 Jan–31 Dec 2025",
                    "Your contract continues unchanged. Termination is possible with one month's notice."]),
                new(@"Invoices\INV-1043.pdf", ["Example Electrics – Invoice INV-1043 – heating system maintenance"]),
                new(@"Contracts\Tenancy 5 Example Street.pdf", ["Tenancy agreement for the flat at 5 Example Street, Example City",
                    "Clause 4 Rent and service charges", "Clause 9 Termination: the notice period for termination is three months to the end of a month."]),
                new(@"Contracts\Electricity contract 2026.docx", ["Term twelve months; after that, termination is possible at any time with one month's notice."]),
                new(@"Insurance\Home contents policy 2026.pdf", ["Home contents insurance policy schedule",
                    "Notice of termination must be given in writing three months before expiry."]),
                new(@"Insurance\Car insurance premium 2026.pdf", ["Car insurance premium notice 2026"]),
                new(@"Scans\Scan_0412.pdf", [], TextState.NoTextLayer),
                new(@"Scans\Scan_0413.pdf", [], TextState.NoTextLayer),
                new(@"Tax\Assessment 2025.pdf", [], TextState.Protected),
                new(@"Photos\House.jpg", null),
            ],
            @"Contracts\Tenancy 5 Example Street.pdf", @"Contracts\2024\Tenancy 5 Example Street.pdf", "Insurance", "Insurance policies",
            @"Invoices\INV-1043.pdf", "Tax", @"Photos\Garden.jpg");

            /// <summary>So viele Treffer liefert die Suche nach <see cref="Term"/> (der Text kommt vor, kein ausgeschlossener Ordner).</summary>
            public int Hits => Files.Count(f => f.Pages != null && f.Pages.Any(p => p.Contains(Term, StringComparison.OrdinalIgnoreCase)));

            /// <summary>So viele Dateien hat das Archiv ohne den ausgeschlossenen Ordner keinen lesbaren Text.</summary>
            public int Gaps => Files.Count(f => f.State != TextState.Indexed);

            /// <summary>Inhalt einer Datei (eindeutig je Pfad, damit der Vergleich Verschobene über die Prüfsumme erkennt).</summary>
            public static byte[] Content(string rel, string version = "")
            {
                var sb = new StringBuilder(rel.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? "%PDF-1.7\n" : "");
                sb.Append("% ").Append(rel).Append(version).Append('\n');
                for (int i = 0; i < 40 + rel.Length * 7; i++) sb.Append("Beispielinhalt ").Append(i).Append('\n');
                return Encoding.UTF8.GetBytes(sb.ToString());
            }
        }

        /// <summary>Der Suchindex dieses Fensters für die Bildschirmfotos: ein echter, vorher gefüllter Speicher, gezeigt unter einem neutralen Ort.</summary>
        sealed class ShotIndexControl(ISearchIndex index, IndexPlace place) : IIndexControl
        {
            public IndexPlace? Place => place;
            public ISearchIndex? Index => index;
            public bool Ready => true;
            public bool IsWriter => true;
            public string? Failure => null;
            public IndexProgress Progress => IndexProgress.Idle;
            public event Action? Changed { add { } remove { } }
            public Task UpdateNowAsync() => Task.CompletedTask;
            public void Pause() { }
            public void Resume() { }
            public Task AddLocationAsync(SearchLocation l) => throw new NotSupportedException("Bildschirmfotos ändern den Index nicht");
            public Task RemoveLocationAsync(string path) => throw new NotSupportedException("Bildschirmfotos ändern den Index nicht");
            public Task DeleteIndexAsync(string? location) => throw new NotSupportedException("Bildschirmfotos ändern den Index nicht");
        }

        /// <summary>
        /// Legt Archiv und Kopie unter <paramref name="data"/> an (feste Zeiten): die Kopie mit einer verschobenen Datei, einem umbenannten Ordner,
        /// einer älteren Fassung, einem fehlenden Ordner und einer Datei nur dort.
        /// </summary>
        static void CreateArchive(string data, ArchiveSample x)
        {
            string left = Path.Combine(data, x.Root), right = Path.Combine(data, x.Copy);
            void Write(string root, string rel, byte[] bytes, DateTime when)
            {
                string p = Path.Combine(root, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                File.WriteAllBytes(p, bytes);
                File.SetLastWriteTime(p, when);
                File.SetCreationTime(p, when);
            }
            int n = 0;
            foreach (ArchiveFile f in x.Files)
            {
                DateTime when = ShotStamp.AddDays(-9 * n++).AddMinutes(-37 * n);
                byte[] bytes = ArchiveSample.Content(f.Rel);
                bool newer = f.Rel == x.Newer;
                Write(left, f.Rel, bytes, newer ? when.AddHours(3) : when);
                if (f.Rel.StartsWith(x.LeftOnlyFolder + @"\", StringComparison.Ordinal)) continue;
                string rel = f.Rel == x.Moved ? x.MovedTo
                    : f.Rel.StartsWith(x.RenamedFolder + @"\", StringComparison.Ordinal) ? x.RenamedTo + f.Rel[x.RenamedFolder.Length..]
                    : f.Rel;
                Write(right, rel, newer ? ArchiveSample.Content(f.Rel, " (alt)") : bytes, when);
            }
            Write(right, x.RightOnly, ArchiveSample.Content(x.RightOnly), ShotStamp.AddDays(-2));
            FixFolderTimes(left);
            FixFolderTimes(right);
        }

        /// <summary>
        /// Füllt <paramref name="store"/> wie der Indexer: Suchort „D:\{Root}“ ohne den ausgeschlossenen Ordner, Metadaten aus dem Dateisystem,
        /// Text bzw. Zustand je Dokument vorgegeben.
        /// </summary>
        [SupportedOSPlatform("windows")]
        static void FillIndex(IndexStore store, IFileSystem fs, ArchiveSample x)
        {
            string root = @"D:\" + x.Root, excluded = root + @"\" + x.Excluded;
            store.AddRoot(root, [excluded]);
            store.Batch(() =>
            {
                foreach (ArchiveFile f in x.Files)
                {
                    string path = root + @"\" + f.Rel;
                    if (path.StartsWith(excluded + @"\", StringComparison.OrdinalIgnoreCase)) continue;
                    FileEntry e = fs.Stat(path) ?? throw new InvalidOperationException("fehlt: " + path);
                    if (!store.UpsertMeta(path, e) || f.Pages == null) continue;
                    bool paged = f.Rel.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
                    string? reason = f.State == TextState.Indexed ? null : f.State == TextState.Protected ? L.T("verschlüsselt/geschützt") : L.T("Scan ohne Textebene");
                    store.SetText(path, new IndexText(f.Pages, paged, false, f.State, reason), null, false, e);
                }
            });
            store.SetRootState(root, complete: true, reachable: true);
        }

        /// <summary>
        /// Hauptfenster mit dem Beispielarchiv links und der Kopie rechts; der Suchindex des Programms ist beendet, an seiner Stelle der gefüllte
        /// Testindex (Ort „D:\ai.TRI\Einstellungen\Index“ nur angezeigt). Dann die Szene: Suchdialog mit Begriff; Ergebnis mit Kopf- und
        /// Lückenzeile; Lückenliste (erster Grund aufgeklappt); flache Ansicht (Strg+B); Vergleichsoptionen (Umschalt+F2); Vergleichsansicht;
        /// Vorschau des Angleichens (Strg+Eingabe, danach abgebrochen); Einstellungsgruppe „Suche“.
        /// </summary>
        [SupportedOSPlatform("windows")]
        static void RenderStage4(string lang, ThemeMode theme, string? file, Stage4 kind)
        {
            using var env = new TestEnv();
            L.Init(lang);   // Gründe der Lücken im Index in der Sprache der Oberfläche
            ArchiveSample x = lang == "de" ? ArchiveSample.German : ArchiveSample.English;
            CreateArchive(env.Data, x);
            var platform = new MappedPlatform(@"D:\", env.Data, x.Label);
            string left = @"D:\" + x.Root, right = @"D:\" + x.Copy;
            string indexDir = Directory.CreateDirectory(Path.Combine(env.Root, "ShotIndex")).FullName;
            using IndexStore store = IndexStore.Open(new IndexPlace(indexDir, false), platform.Fs, writer: true, out _)
                ?? throw new InvalidOperationException("Testindex nicht geöffnet");
            FillIndex(store, platform.Fs, x);
            // Suchergebnis und Vergleich breiter: erst ab etwa 1.600 Pixeln hat die Spalte „Fundstelle“ neben Ordner, Größe und Datum Platz
            int width = kind is Stage4.SearchResult or Stage4.SearchGaps or Stage4.Compare or Stage4.SyncPreview ? 1600 : 1180;
            var (w, rt) = StartMain(env, platform, lang, theme, left, right, width: width, prepare: r =>
            {
                // der Suchindex des Programms (leer, ohne Suchort) wird beendet, bevor er etwas tut; an seine Stelle tritt der Testindex
                if (r.Search is { } host) Task.Run(async () => await host.DisposeAsync()).Wait(10000);
                r.Services.IndexControl = new ShotIndexControl(store, new IndexPlace(@"D:\ai.TRI\Einstellungen\Index", false));
                r.Services.Settings.Search = new SearchSettings
                {
                    Locations = [new SearchLocation { Path = left, Excluded = [left + @"\" + x.Excluded] }],
                    ArchiveHintShown = true,
                };
            });

            void Search()
            {
                w.Execute("search.open");
                SearchDialog d = WaitForOverlay<SearchDialog>(w);
                Pump.Until(() => d.AcceptsInput);
                w.KeyTextInput(x.Term);
                Pump.Until(() => true);
            }
            FilePanel panel = w.FindControl<FilePanel>("LeftPanel")!;
            SearchBars gapsBar = panel.FindControl<SearchBars>("SearchFoot")!;
            void Result()
            {
                Search();
                Press(w, Key.Enter, PhysicalKey.Enter);
                PanelTab? tab = null;
                Pump.Until(() => (tab = rt.Ws.Left.Active) is { List: SearchSource s } && tab.State == LoadState.Idle && !s.Running
                    && tab.View.Visible.Count == x.Hits);
                Pump.Until(() => gapsBar.IsEffectivelyVisible && gapsBar.GapText.StartsWith(x.Gaps.ToString(), StringComparison.Ordinal));
            }
            CompareView Compare()
            {
                Press(w, Key.F2, PhysicalKey.F2, RawInputModifiers.Shift);
                w.KeyRelease(Key.LeftShift, RawInputModifiers.None, PhysicalKey.ShiftLeft, null);
                WaitForOverlay<CompareOptionsDialog>(w);
                Press(w, Key.Enter, PhysicalKey.Enter);
                CompareView v = w.FindControl<CompareView>("Compare")!;
                Pump.Until(() => v.List is { IsRunning: false });
                return v;
            }

            switch (kind)
            {
                case Stage4.SearchDialog:
                    Search();
                    break;
                case Stage4.SearchResult:
                    Result();
                    break;
                case Stage4.SearchGaps:
                    Result();
                    gapsBar.GapButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    {
                        GapListDialog g = WaitForOverlay<GapListDialog>(w);
                        Pump.Until(() => g.AcceptsInput && g.Sections.Count > 0);
                        g.Sections[0].IsExpanded = true;
                        Pump.Until(() => true);
                    }
                    break;
                case Stage4.Flat:
                    {
                        PanelTab tab = rt.Ws.Left.Active;
                        int files = Directory.GetFiles(Path.Combine(env.Data, x.Root), "*", SearchOption.AllDirectories).Length;
                        Press(w, Key.B, PhysicalKey.B, RawInputModifiers.Control);
                        Pump.Until(() => tab.IsList && tab.State == LoadState.Idle && tab.View.Visible.Count == files);
                    }
                    break;
                case Stage4.CompareOptions:
                    Press(w, Key.F2, PhysicalKey.F2, RawInputModifiers.Shift);
                    w.KeyRelease(Key.LeftShift, RawInputModifiers.None, PhysicalKey.ShiftLeft, null);
                    { var d = WaitForOverlay<CompareOptionsDialog>(w); Pump.Until(() => d.AcceptsInput); }
                    break;
                case Stage4.Compare:
                    Compare();
                    break;
                case Stage4.SyncPreview:
                    Compare();
                    Press(w, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
                    { var d = WaitForOverlay<SyncPreviewDialog>(w); Pump.Until(() => d.AcceptsInput); }
                    break;
                case Stage4.SettingsSearch:
                    w.Execute("search.locations");
                    {
                        var s = WaitForOverlay<SearchSettingsWindow>(w);
                        Pump.Until(() => s.LocationsList.ItemCount == 1);
                        s.LocationsList.SelectedIndex = 0;
                        Pump.Until(() => s.IndexSize.Text?.Any(char.IsDigit) == true);
                    }
                    break;
            }
            Shoot(w, lang, file);
            if (Overlays(w).Current != null) { Press(w, Key.Escape, PhysicalKey.Escape); Pump.Until(() => Overlays(w).Current == null); }
            if (kind is Stage4.Compare or Stage4.SyncPreview) { Press(w, Key.Escape, PhysicalKey.Escape); }
            w.Close();
        }
    }
}
