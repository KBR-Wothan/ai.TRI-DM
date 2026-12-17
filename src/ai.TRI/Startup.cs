using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Platform.Windows;
using Avalonia.Threading;

namespace Aitri
{
    /// <summary>
    /// Programmstart: Einstellungsort bestimmen, Einstellungen, Sitzung, Tastenbelegung und Favoriten laden, Sprache setzen,
    /// Plattform anlegen, Befehle registrieren, Tabs der Sitzung wiederherstellen. Der Besuchsverlauf kommt erst nach dem ersten
    /// Bild (<see cref="AppRuntime.CompleteStartup"/>). Läuft auf dem UI-Thread, bevor das Fenster erscheint; auf einen Ordner der
    /// Sitzung (z. B. ein hängendes Netzlaufwerk) wartet er nie. Was ohne Oberfläche gleich aufgebaut wird, teilen Hauptfenster und Läufe ohne
    /// Fenster (<see cref="CreateBasics"/>, <see cref="HeadlessRuntime"/>).
    /// </summary>
    public static class Startup
    {
        /// <summary>Fortschritt der Aufträge erreicht die Oberfläche höchstens zehnmal je Sekunde.</summary>
        static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(100);

        /// <summary>
        /// Was Hauptfenster und Läufe ohne Fenster gleich aufbauen, ohne Oberfläche: Einstellungsort und -speicher, Einstellungen (Sprache gesetzt),
        /// Hinweis zum Einstellungsort (in der gewählten Sprache, sonst null), Plattform, KI-Dienst samt den Bauern der Anbieter, den isolierten
        /// Dokumentleser und den Rückgängig-Verlauf (null, wo nicht gespeichert werden darf).
        /// </summary>
        internal sealed record Basics(SettingsPlace Place, SettingsStore Store, AppSettings Settings, string? Warning, IPlatform Platform,
            KiService Ki, Func<KiProviderConfig, ISecretStore, IKiProvider> Providers, IDocumentReader Documents, UndoJournal? Undo);

        /// <param name="platform">Nur für Tests; null = die Plattform dieses Betriebssystems.</param>
        /// <param name="readOnlySettings">
        /// Einstellungen nur lesen (Selbsttest): derselbe Einstellungsort wie sonst, aber keine Einstellungsdatei wird geschrieben – auch
        /// nicht beim Beenden oder für eine kaputte Datei (<see cref="SettingsPlace.CanSave"/> = false).
        /// </param>
        /// <param name="kiProviders">Nur für Tests: baut die KI-Anbieter (sonst <see cref="KiProviderFactory.Create"/>, echtes Netz).</param>
        public static AppRuntime Create(string exeDir, IPlatform? platform = null, bool readOnlySettings = false,
            Func<KiProviderConfig, ISecretStore, IKiProvider>? kiProviders = null)
        {
            Basics b = CreateBasics(exeDir, platform, readOnlySettings, kiProviders);
            SettingsPlace place = b.Place;
            SettingsStore store = b.Store;
            AppSettings settings = b.Settings;
            string? warning = b.Warning;
            platform = b.Platform;

            SessionState session = Repair(store.Load<SessionState>(SettingsStore.SessionFile));
            bool hasSession = File.Exists(Path.Combine(place.Dir, SettingsStore.SessionFile));
            string home = Home(platform);
            List<TabState> left = session.LeftTabs.Count > 0 ? session.LeftTabs : [new TabState()];
            List<TabState> right = session.RightTabs.Count > 0 ? session.RightTabs : [new TabState()];

            KeyMap keys = store.LoadKeys();
            var favorites = new Favorites(platform.Fs.NameComparer)
            {
                Items = store.Load<Favorites>(SettingsStore.FavoritesFile).Items ?? new List<Favorite>(),
            };
            var commands = new CommandRegistry();
            CoreCommands.Register(commands);
            FileCommands.Register(commands);
            UndoCommands.Register(commands);
            ViewCommands.Register(commands);
            InboxCommands.Register(commands);
            KiCommands.Register(commands);
            CheckCommands.Register(commands);
            MirrorCommands.Register(commands);
            BackupCommands.Register(commands);
            SearchCommands.Register(commands);
            CompareCommands.Register(commands);
            ArchiveCommands.Register(commands);
            ChecksumCommands.Register(commands);
            McpCommands.Register(commands);
            ShellCommands.Register(commands, platform.Shell);
            var notices = new List<string>();
            if (warning != null) notices.Add(warning);
            // von Hand bearbeitete keys.json: Befehle, die nur per Taste erreichbar sind, behalten eine Taste
            IReadOnlyList<string> restored = keys.EnsureReachable(commands.All.Where(d => !d.InPalette).Select(d => d.Id));
            if (restored.Count > 0) notices.Add(Dialogs.KeyMapWindow.RestoredMessage(commands.All, restored));
            var prompt = new UiJobPrompt(platform.Fs);
            var services = new AppServices
            {
                Visits = new VisitStore(platform.Fs.NameComparer),
                Favorites = favorites,
                Keys = keys,
                Settings = settings,
                Queue = new JobQueue(prompt, ProgressInterval),
                Undo = b.Undo,
                Documents = b.Documents,
            };
            Func<KiProviderConfig, ISecretStore, IKiProvider> providers = b.Providers;
            KiService ki = b.Ki;
            services.Ki = ki;
            // Jobs: Läufe übernimmt der Infobereich-Prozess; ohne ihn laufen sie hier (als Auftrag in der Warteschlange, Start-Hooks im Hauptfenster)
            var jobs = new JobStore(place);
            services.Jobs = jobs;
            IPdfTools pdf = HeadlessRuntime.CreatePdf(b.Platform);
            services.Pdf = pdf;
            // ob die Werkzeuge der Texterkennung da sind, im Hintergrund fragen (F15: die Frage legt einen Ordner an); die Oberfläche liest den Zwischenspeicher
            services.PdfStatus = new PdfToolsStatus(pdf);
            _ = services.PdfStatus.RefreshAsync();
            services.JobSecrets = HeadlessRuntime.CreateSecrets();
            services.Host = HeadlessRuntime.CreateHost(b, jobs, freshKiSettings: false, pdf, services.JobSecrets);
            services.JobPipe = JobChannelClient.PipeName(place.Dir);
            // der Verbindungstest umgeht den Dienst (keine Zustimmung nötig, keine Daten des Nutzers) – gebucht wird er trotzdem
            KiConnectionTest kiTest = (provider, secrets, model, ct)
                => providers(provider, secrets).TestAsync(model, ct, (answeredBy, usage) => ki.BookTest(provider.Id, answeredBy, usage));

            // der Dispatcher dieses (UI-)Threads, hier festgehalten: gepostet wird aus dem Hintergrund (Laden, Überwachung), und
            // Dispatcher.UIThread legte dort einen neuen an, wenn es gerade keinen gibt (kopflose Tests zwischen zwei Tests)
            Dispatcher ui = Dispatcher.UIThread;
            Action<Action> post = a => ui.Post(a);
            Workspace ws = Restore(platform, session, left, right, home, settings.ShowHidden, post);
            CorrectMissingFolders(platform.Fs, ws, left, right, home, post);   // zuletzt: niemand wartet darauf
            var indexNotices = new NoticeRelay();
            SearchHost? search = StartSearch(place, platform, services, indexNotices);
            CreateSearch(store, platform, services, post);
            return new AppRuntime(ws, commands, services, store, platform, session, hasSession, notices, prompt, kiTest)
            {
                Search = search,
                IndexNotices = indexNotices,
            };
        }

        /// <summary>
        /// Leseprozesse für Dokumenttext (höchstens zwei für Indexer und Suche ohne Index zusammen, F40: je ai.TRI-Prozess; der Einzelleser für KI
        /// und Belegeingang zählt nicht mit) und der Suchindex des Hauptfensters (Konzept 5.2). <see cref="SearchHost.Start(Func{IndexPlace}, IPlatform, ReaderPool, IClock, Func{SearchSettings}, Action{string})"/>
        /// kehrt sofort zurück – Ort, Sperre und Öffnen laufen im Hintergrund (F10). Ohne Speichern (Selbsttest, schreibgeschützter
        /// Einstellungsort) gibt es keinen Index; der Infobereich-Prozess (<c>--tray</c>) kommt hier nie vorbei. Die Einstellungen der Suche
        /// werden je Durchgang frisch geholt (das Einstellungsfenster ersetzt sie, F9).
        /// </summary>
        static SearchHost? StartSearch(SettingsPlace place, IPlatform platform, AppServices services, NoticeRelay notices)
        {
            string program = IsolatedDocumentReader.ProgramIn(AppContext.BaseDirectory);
            services.Readers = new ReaderPool(low => new DocReaderSession(platform.Processes, platform.Fs, program) { LowPriority = low });
            if (!place.CanSave) return null;
            string settingsDir = place.Dir;
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(local)) local = settingsDir;
            SearchHost search = SearchHost.Start(() => IndexPlace.Resolve(settingsDir, platform.Fs, local), platform, services.Readers, SystemClock.Instance,
                () => services.Settings.Search ?? new SearchSettings(), notices.Post);
            services.IndexControl = search;
            return search;
        }

        /// <summary>
        /// Die Suche des Hauptfensters (Konzept 5.3): Index (je Lauf frisch, F1), Leseprozesse, Everything der Plattform (F18; ob es läuft, fragt
        /// erst der Suchlauf – nie der UI-Thread) und die Einstellungen der Suche; dazu die zuletzt benutzten Suchen. searches.json wird im
        /// Hintergrund gelesen und auf dem UI-Thread übernommen (<see cref="RecentSearches.Load"/>); ohne Speichern bleibt die Liste leer.
        /// </summary>
        static void CreateSearch(SettingsStore store, IPlatform platform, AppServices services, Action<Action> post)
        {
            services.Search = new SearchEngine(platform.Fs, () => services.Index, services.Readers, platform.Everything,
                () => services.Settings.Search ?? new SearchSettings(), SystemClock.Instance,
                ocr: () => services.IndexControl?.Place is { } place ? new OcrStore(place.OcrDir) : null);
            var searches = new RecentSearches();
            services.Searches = searches;
            _ = Task.Run(() =>
            {
                List<SearchQuery> items;
                try { items = store.Load<RecentSearchesFile>(SettingsStore.SearchesFile).Items ?? []; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning(@"Startup: searches.json: " + ex.Message);
                    items = [];
                }
                post(() => searches.Load(items));
            });
        }

        /// <summary>
        /// Der Teil des Starts ohne Oberfläche (<see cref="Basics"/>), gemeinsam für Hauptfenster und <see cref="HeadlessRuntime"/>: Sprache des
        /// Systems setzen, Einstellungsort bestimmen (<paramref name="readOnlySettings"/>: nichts schreiben), Einstellungen laden und ihre Sprache
        /// setzen, Plattform anlegen (<paramref name="platform"/> nur für Tests), KI-Dienst (<see cref="CreateKi"/>), isolierter Dokumentleser
        /// und Rückgängig-Verlauf. Liest Einstellungsdateien.
        /// </summary>
        internal static Basics CreateBasics(string exeDir, IPlatform? platform, bool readOnlySettings,
            Func<KiProviderConfig, ISecretStore, IKiProvider>? kiProviders)
        {
            string systemLanguage = L.Detect();
            L.Init(systemLanguage);   // für Hinweise, die schon vor dem Lesen der Einstellungen entstehen
            SettingsPlace place = ResolvePlace(exeDir);
            if (readOnlySettings) place = place with { CanSave = false };
            var store = new SettingsStore(place);

            AppSettings settings = Repair(store.Load<AppSettings>(SettingsStore.SettingsFile));
            L.Init(settings.Language.Length > 0 ? settings.Language : systemLanguage);
            string? warning = place.Warning;
            if (warning != null && L.Current != systemLanguage)
                warning = ResolvePlace(exeDir).Warning ?? warning;   // in der gewählten Sprache

            platform ??= CreatePlatform(place.Dir);
            // Resilienz (Prüfen, später Sichern): resilienz.ini und die Datenordner Pruefen\, Sicherung\ neben den übrigen Einstellungen
            if (OperatingSystem.IsWindows())
            {
                Resilienz.ResilienzPaths.SettingsDir = place.Dir;
                Resilienz.Settings.ReadOnly = !place.CanSave;
                Resilienz.Settings.Load();
            }
            Func<KiProviderConfig, ISecretStore, IKiProvider> providers = kiProviders ?? ((c, s) => KiProviderFactory.Create(c, s));
            KiService ki = CreateKi(store, platform.Secrets, providers);
            // Text und Seitenbilder für „Namen aus dem Inhalt“ und den Belegeingang: gelesen in einem eigenen, abgeschotteten Prozess
            // (aitri-docreader neben ai.TRI) mit Speicher- und Zeitgrenze – eine präparierte Datei kann ai.TRI nicht zum Absturz bringen. Die
            // Datei liest ai.TRI über sein Dateisystem und schickt die Bytes.
            IDocumentReader documents = new IsolatedDocumentReader(platform.Processes, platform.Fs, IsolatedDocumentReader.ProgramIn(AppContext.BaseDirectory));
            // undo.jsonl neben den Einstellungen; wo nicht gespeichert werden darf (Selbsttest, schreibgeschützt), wird nichts aufgezeichnet
            UndoJournal? undo = place.CanSave ? new UndoJournal(place.Dir) : null;
            return new Basics(place, store, settings, warning, platform, ki, providers, documents, undo);
        }

        /// <summary>
        /// KI: Einstellungen aus ki.json (fehlende Listen leer; ohne Schlüssel – die liegen nur in <paramref name="secrets"/>), Verbrauchszähler
        /// und Zustimmungen im Einstellungsordner. Nur der Dienst bekommt die Anbieter zum Senden.
        /// </summary>
        static KiService CreateKi(SettingsStore store, ISecretStore secrets, Func<KiProviderConfig, ISecretStore, IKiProvider> providers)
        {
            KiSettings ki = store.Load<KiSettings>(KiSettings.FileName).Clone();
            var ledger = new KiUsageLedger(store.Place.Dir);
            var gate = new KiGate(ki, store, ledger);
            return new KiService(ki, gate, ledger, c => providers(c, secrets), secrets);
        }

        /// <summary>Zeit seit dem Start des Prozesses.</summary>
        public static TimeSpan SinceProcessStart()
        {
            using var p = Process.GetCurrentProcess();
            return DateTime.Now - p.StartTime;
        }

        // ---- Tabs der Sitzung ----

        /// <summary>
        /// Öffnet die gespeicherten Ordner ungeprüft – das Laden läuft im Hintergrund und zeigt selbst „wird gelesen“, „antwortet nicht“
        /// oder den Fehler. Jede Seite lädt nur ihre eigenen Ordner.
        /// </summary>
        static Workspace Restore(IPlatform platform, SessionState s, List<TabState> left, List<TabState> right, string home, bool showHidden,
            Action<Action> post)
        {
            // ändert die Ansichten nur hier auf dem UI-Thread, bevor ein Laden Ergebnisse liefert (die kommen über den Dispatcher)
            var ws = new Workspace(platform, Unchecked(left[0], home), Unchecked(right[0], home), post);
            for (int i = 1; i < left.Count; i++) ws.Left.NewTab(Unchecked(left[i], home));
            for (int i = 1; i < right.Count; i++) ws.Right.NewTab(Unchecked(right[i], home));
            Apply(ws.Left, left, s.LeftActive, showHidden);
            Apply(ws.Right, right, s.RightActive, showHidden);
            ws.ActiveSide = s.ActiveSide == Side.Right ? Side.Right : Side.Left;
            return ws;
        }

        static void Apply(PanelSide side, List<TabState> states, int active, bool showHidden)
        {
            for (int i = 0; i < side.Tabs.Count; i++)
            {
                DirectoryView v = side.Tabs[i].View;
                TabState st = states[i];
                if (Enum.IsDefined(st.Sort) && st.Sort != SortKey.Folder)   // nach Ordner sortieren nur Listen (die nicht gespeichert werden)
                {
                    if (v.Sort != st.Sort) v.SetSort(st.Sort);
                    if (v.Descending != st.Descending) v.SetSort(st.Sort);   // gleicher Schlüssel kehrt die Richtung um
                }
                v.ShowHidden = showHidden;
                side.Tabs[i].IsFavorite = st.Favorite;
            }
            side.ActiveIndex = Math.Clamp(active, 0, side.Tabs.Count - 1);
        }

        static string Unchecked(TabState t, string home) => string.IsNullOrWhiteSpace(t.Path) ? home : FsPath.Normalize(FsPath.AnchorDrive(t.Path));

        /// <summary>
        /// Prüft die gespeicherten Ordner auf dem Thread-Pool (<see cref="TabState.Resolve"/>; ein Netzlaufwerk kann lange hängen). Gibt es
        /// einen nicht mehr, wechselt sein Tab über den Dispatcher zum nächsten vorhandenen Elternordner (sonst ins Benutzerverzeichnis) –
        /// nur, wenn der Tab bis dahin nichts angezeigt hat und noch auf dem gespeicherten Ordner steht (der Nutzer hat ihn nicht schon
        /// woandershin geschickt).
        /// </summary>
        static void CorrectMissingFolders(IFileSystem fs, Workspace ws, List<TabState> left, List<TabState> right, string home, Action<Action> post)
        {
            foreach ((PanelSide side, List<TabState> states) in new[] { (ws.Left, left), (ws.Right, right) })
            {
                for (int i = 0; i < states.Count; i++)
                {
                    PanelTab tab = side.Tabs[i];
                    TabState state = states[i];
                    string opened = tab.Path;
                    _ = Task.Run(() =>
                    {
                        string target;
                        try { target = state.Resolve(p => DirExists(fs, p), home); }
                        catch (Exception ex)
                        {
                            // ungewöhnlicher Pfad: das Laden des Tabs zeigt den Fehler
                            Trace.TraceError("Startup: Prüfung von " + opened + " warf " + ex.GetType().Name + ": " + ex.Message);
                            return;
                        }
                        if (fs.NameComparer.Equals(target, opened)) return;
                        post(() =>
                        {
                            if (tab.History.Count == 0 && fs.NameComparer.Equals(tab.Path, opened)) _ = tab.NavigateAsync(target);
                        });
                    });
                }
            }
        }

        static bool DirExists(IFileSystem fs, string path)
        {
            try { return fs.Stat(path) is { IsDir: true }; }
            catch (FsException) { return true; }   // nicht lesbar heißt nicht "weg": das Laden zeigt den eigentlichen Fehler
        }

        // ---- Hilfen ----

        /// <summary>Kann im Ordner gespeichert werden? Legt ihn bei Bedarf an und schreibt eine Probedatei, die sich beim Schließen selbst löscht.</summary>
        static bool CanWrite(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, Path.GetRandomFileName());
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        /// <summary>Einstellungsort für ein Programm in <paramref name="exeDir"/> (siehe <see cref="SettingsLocation.Resolve"/>).</summary>
        internal static SettingsPlace ResolvePlace(string exeDir)
            => SettingsLocation.Resolve(exeDir, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), CanWrite);

        /// <summary>Die Plattform dieses Betriebssystems; geschützte Werte liegen im Einstellungsort <paramref name="settingsDir"/>.</summary>
        internal static IPlatform CreatePlatform(string settingsDir)
        {
            if (OperatingSystem.IsWindows()) return new WindowsPlatform(settingsDir);
            throw new PlatformNotSupportedException(L.T("Dieses Betriebssystem wird noch nicht unterstützt."));
        }

        static string Home(IPlatform platform)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home)) return home;
            var drives = platform.Fs.Drives();
            return drives.Count > 0 ? drives[0].Root : "";
        }

        /// <summary>Werte, die in einer von Hand bearbeiteten Datei null sein können, wieder auf die Vorgaben setzen.</summary>
        static AppSettings Repair(AppSettings s)
        {
            var d = new AppSettings();
            s.Language ??= d.Language;
            s.FontFamily ??= d.FontFamily;
            s.Columns ??= d.Columns;
            s.ListColumns ??= d.ListColumns;
            s.Copy ??= d.Copy;
            s.Tools ??= d.Tools;
            s.Tools.Repair();
            return s;
        }

        static SessionState Repair(SessionState s)
        {
            var d = new SessionState();
            s.LeftTabs = (s.LeftTabs ?? d.LeftTabs).Where(t => t != null).ToList();
            s.RightTabs = (s.RightTabs ?? d.RightTabs).Where(t => t != null).ToList();
            s.ColumnWidths ??= d.ColumnWidths;
            s.Area ??= d.Area;
            return s;
        }
    }
}
