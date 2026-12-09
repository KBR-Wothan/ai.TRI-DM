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
    /// Bild (<see cref="AppRuntime.CompleteStartup"/>). Läuft auf dem UI-Thread, bevor das Fenster erscheint.
    /// </summary>
    public static class Startup
    {
        /// <summary>So lange darf die Prüfung der Sitzungsordner den Start höchstens aufhalten (hängendes Netzlaufwerk).</summary>
        static readonly TimeSpan ResolveTimeout = TimeSpan.FromMilliseconds(300);

        /// <summary>Fortschritt der Aufträge erreicht die Oberfläche höchstens zehnmal je Sekunde.</summary>
        static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(100);

        public static AppRuntime Create(string exeDir)
        {
            string systemLanguage = L.Detect();
            L.Init(systemLanguage);   // für Hinweise, die schon vor dem Lesen der Einstellungen entstehen
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            SettingsPlace place = SettingsLocation.Resolve(exeDir, appData, CanWrite);
            var store = new SettingsStore(place);

            AppSettings settings = Repair(store.Load<AppSettings>(SettingsStore.SettingsFile));
            L.Init(settings.Language.Length > 0 ? settings.Language : systemLanguage);
            string? warning = place.Warning;
            if (warning != null && L.Current != systemLanguage)
                warning = SettingsLocation.Resolve(exeDir, appData, CanWrite).Warning ?? warning;   // in der gewählten Sprache

            SessionState session = Repair(store.Load<SessionState>(SettingsStore.SessionFile));
            bool hasSession = File.Exists(Path.Combine(place.Dir, SettingsStore.SessionFile));
            IPlatform platform = CreatePlatform();
            string home = Home(platform);
            List<TabState> left = session.LeftTabs.Count > 0 ? session.LeftTabs : [new TabState()];
            List<TabState> right = session.RightTabs.Count > 0 ? session.RightTabs : [new TabState()];
            Task<string>[] checks = StartResolve(platform.Fs, left.Concat(right).ToList(), home);   // läuft, während der Rest lädt

            KeyMap keys = store.LoadKeys();
            var favorites = new Favorites(platform.Fs.NameComparer)
            {
                Items = store.Load<Favorites>(SettingsStore.FavoritesFile).Items ?? new List<Favorite>(),
            };
            var commands = new CommandRegistry();
            CoreCommands.Register(commands);
            FileCommands.Register(commands);
            var services = new AppServices
            {
                Visits = new VisitStore(platform.Fs.NameComparer),
                Favorites = favorites,
                Keys = keys,
                Settings = settings,
                Queue = new JobQueue(new UiJobPrompt(), ProgressInterval),
            };

            string[] paths = FinishResolve(checks, left.Concat(right).ToList(), home);
            Workspace ws = Restore(platform, session, left, right, paths, settings.ShowHidden);
            return new AppRuntime(ws, commands, services, store, platform, session, hasSession, warning);
        }

        /// <summary>Zeit seit dem Start des Prozesses.</summary>
        public static TimeSpan SinceProcessStart()
        {
            using var p = Process.GetCurrentProcess();
            return DateTime.Now - p.StartTime;
        }

        // ---- Tabs der Sitzung ----

        static Workspace Restore(IPlatform platform, SessionState s, List<TabState> left, List<TabState> right, string[] paths, bool showHidden)
        {
            string[] lp = paths[..left.Count], rp = paths[left.Count..];
            // ändert die Ansichten nur hier auf dem UI-Thread, bevor ein Laden Ergebnisse liefert (die kommen über den Dispatcher)
            var ws = new Workspace(platform, lp[0], a => Dispatcher.UIThread.Post(a));
            if (!platform.Fs.NameComparer.Equals(lp[0], rp[0])) _ = ws.Right.Active.NavigateAsync(rp[0]);
            for (int i = 1; i < lp.Length; i++) ws.Left.NewTab(lp[i]);
            for (int i = 1; i < rp.Length; i++) ws.Right.NewTab(rp[i]);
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
                if (Enum.IsDefined(st.Sort))
                {
                    if (v.Sort != st.Sort) v.SetSort(st.Sort);
                    if (v.Descending != st.Descending) v.SetSort(st.Sort);   // gleicher Schlüssel kehrt die Richtung um
                }
                v.ShowHidden = showHidden;
            }
            side.ActiveIndex = Math.Clamp(active, 0, side.Tabs.Count - 1);
        }

        /// <summary>Prüft die gespeicherten Ordner auf dem Thread-Pool (ein Netzlaufwerk kann lange hängen).</summary>
        static Task<string>[] StartResolve(IFileSystem fs, List<TabState> tabs, string home)
            => tabs.Select(t => Task.Run(() => t.Resolve(p => DirExists(fs, p), home))).ToArray();

        /// <summary>
        /// Wartet höchstens <see cref="ResolveTimeout"/>. Was bis dahin nicht geprüft ist, öffnet ungeprüft – das Panel zeigt dann selbst
        /// „antwortet nicht“ bzw. den Fehler, statt den Start aufzuhalten.
        /// </summary>
        static string[] FinishResolve(Task<string>[] checks, List<TabState> tabs, string home)
        {
            try { Task.WaitAll(checks, ResolveTimeout); }
            catch (AggregateException) { }   // eine gescheiterte Prüfung fällt unten auf den gespeicherten Pfad zurück
            var r = new string[checks.Length];
            for (int i = 0; i < checks.Length; i++)
                r[i] = checks[i].IsCompletedSuccessfully ? checks[i].Result
                    : string.IsNullOrWhiteSpace(tabs[i].Path) ? home : FsPath.Normalize(tabs[i].Path);
            return r;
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

        static IPlatform CreatePlatform()
        {
            if (OperatingSystem.IsWindows()) return new WindowsPlatform();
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
            s.Copy ??= d.Copy;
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
