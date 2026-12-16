using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;

namespace Aitri
{
    internal static class Program
    {
        /// <summary>Der Schalter, der nach dem Start den Belegeingang öffnet: <c>--inbox</c>, wahlweise gefolgt vom Namen des Jobs.</summary>
        public const string InboxOption = @"--inbox";

        /// <summary>Der Schalter, der nach dem Start das Aufgabenfenster öffnet (Menü und Meldung des Infobereichs).</summary>
        public const string TasksOption = @"--tasks";

        /// <summary>
        /// Ohne Angaben: das Programm. <c>--selftest …</c>: Selbsttest (siehe <see cref="SelfTest"/>) – <c>perf</c> ohne Fenster,
        /// <c>start</c> mit dem normalen Fenster. Ungültige Angaben dazu beenden mit Exit <see cref="SelfTest.ErrorExit"/> und einer
        /// Meldung auf stderr, ohne ein Fenster zu öffnen. <c>--job "&lt;Name&gt;"</c>: den Job einmal abarbeiten, ohne Fenster und bevor
        /// Avalonia startet (<see cref="CommandLineJob"/>); Rückgabewert nach dem Ergebnis des Laufs. <c>--cli job …</c>: Kommandozeile des ArchiveManagers
        /// (<see cref="CommandLineCli"/>). <c>--tray [--autostart]</c>: der
        /// Infobereich-Prozess ohne Hauptfenster (<see cref="TrayMode"/>; läuft für den Einstellungsort schon einer, sofort Exit 0).
        /// <c>--inbox ["&lt;Job&gt;"]</c>: das Programm, danach den Belegeingang öffnen (<see cref="IUiHost.OpenInboxAsync"/>) – so öffnet der
        /// Klick auf eine Meldung des Infobereichs ai.TRI. <c>--tasks</c>: das Programm, danach das Aufgabenfenster
        /// (<see cref="IUiHost.OpenTasksAsync"/>). <c>--update-ok "&lt;Datei&gt;"</c>: das Programm nach einem Update (gestartet vom Hilfsprozess
        /// aitri-updater); nach dem ersten Bild entsteht die Datei – das Zeichen, dass die neue Fassung läuft. <c>--mcp</c>: die MCP-Brücke zwischen stdio und dem Infobereich (<see cref="McpBridge"/>), vor
        /// allem anderen und ohne Avalonia.
        /// </summary>
        [STAThread]
        public static int Main(string[] args)
        {
            // MCP-Brücke vor allem anderen: kein Avalonia, kein Fenster (Run lädt Avalonia erst, wenn es selbst läuft)
            if (args.Length > 0 && args[0] == McpBridge.Option) return McpBridge.RunFromArgs(args);
            return Run(args);
        }

        /// <summary>Alles außer <c>--mcp</c>; eigene Methode, damit die Brücke Avalonia nicht einmal lädt.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int Run(string[] args)
        {
            string? process = ProcessName(args);
            if (process != null) StartLog(process);
            int exit = -1;
            try
            {
                exit = RunCore(args);
                return exit;
            }
            finally
            {
                if (process != null) AppLog.Stop(@"Ende " + process + @", Rückgabewert " + exit);
            }
        }

        /// <summary>Wie der Prozess im Programmprotokoll heißt; null = kein Protokoll (Selbsttest: er verändert nichts beim Nutzer).</summary>
        internal static string? ProcessName(string[] args)
        {
            if (args.Length == 0) return @"Fenster";
            return args[0] switch
            {
                CommandLineJob.Option => @"Job",
                CommandLineCli.Option => @"Job",
                TrayMode.Option => @"Infobereich",
                SelfTest.Option => null,
                _ => @"Fenster",
            };
        }

        /// <summary>
        /// Programmprotokoll im Einstellungsordner (<see cref="AppLog"/>), wenn dort gespeichert werden darf. Die Startzeile nennt Version,
        /// Betriebssystem, .NET und den Einstellungsordner – keine Angaben des Nutzers.
        /// </summary>
        static void StartLog(string process)
        {
            try
            {
                SettingsPlace place = Startup.ResolvePlace(AppContext.BaseDirectory);
                if (!place.CanSave) return;
                AppLog.Start(place.Dir, process, @"Start " + process + @", " + AppInfo.Title + @", " + RuntimeInformation.OSDescription + @", .NET "
                    + Environment.Version + @", Einstellungsordner " + (place.Portable ? @"portabel" : @"APPDATA") + @": " + place.Dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // ohne Protokoll weiter: das Programm startet trotzdem
            }
        }

        static int RunCore(string[] args)
        {
            if (args.Length > 0 && args[0] == CommandLineJob.Option) return CommandLineJob.RunFromArgs(args);
            if (args.Length > 0 && args[0] == CommandLineCli.Option) return CommandLineCli.RunFromArgs(args);
            if (args.Length > 0 && args[0] == TrayMode.Option) return TrayMode.RunFromArgs(args);
            SelfTestRequest? selfTest = null;
            if (args.Length > 0 && args[0] == SelfTest.Option)
            {
                L.Init(L.Detect());   // Meldungen in der Sprache des Systems
                if (!SelfTest.TryParse(args, out selfTest, out string? error))
                {
                    Console.Error.WriteLine(error);
                    return SelfTest.ErrorExit;
                }
                if (selfTest!.Kind == SelfTest.Perf)
                    return SelfTest.RunPerf(selfTest, Startup.CreatePlatform(Startup.ResolvePlace(AppContext.BaseDirectory).Dir));
                if (selfTest.Kind == SelfTest.Search)
                    return SelfTest.RunSearch(selfTest, Startup.CreatePlatform(Startup.ResolvePlace(AppContext.BaseDirectory).Dir));
                if (selfTest.Kind == SelfTest.Zip)
                    return SelfTest.RunZip(selfTest, Startup.CreatePlatform(Startup.ResolvePlace(AppContext.BaseDirectory).Dir));
                if (selfTest.Kind == SelfTest.Overview)
                    return SelfTest.RunOverview(selfTest);
            }
            InboxStart? inbox = args.Length > 0 && args[0] == InboxOption
                ? new InboxStart(args.Length > 1 && !string.IsNullOrWhiteSpace(args[1]) ? args[1] : null)
                : null;
            bool tasks = args.Length > 0 && args[0] == TasksOption;
            // nach einem Update startet der Hilfsprozess die neue Fassung mit --update-ok <Datei>: sie legt die Datei nach dem ersten Bild an
            string? updateOk = args.Length > 1 && args[0] == Updates.UpdateNames.StartedOption ? args[1] : null;
            UiHost.UpdatesLive = selfTest == null;
            UiHost.JustUpdated = updateOk != null;
            return BuildAvaloniaApp(selfTest, inbox, tasks, updateOk).StartWithClassicDesktopLifetime(args);
        }

        /// <summary>Für den XAML-Designer.</summary>
        public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(null, null, false, null);

        static AppBuilder BuildAvaloniaApp(SelfTestRequest? selfTest, InboxStart? inbox, bool tasks, string? updateOk) =>
            AppBuilder.Configure(() => new App { SelfTest = selfTest, Inbox = inbox, OpenTasks = tasks, UpdateOk = updateOk }).UsePlatformDetect();

        /// <summary>Avalonia für den Infobereich-Prozess: ohne Hauptfenster, nur Symbol und Meldungen (<see cref="App.Tray"/>).</summary>
        internal static AppBuilder BuildTrayApp(TrayStart start) => AppBuilder.Configure(() => new App { Tray = start }).UsePlatformDetect();
    }

    /// <summary><c>--inbox</c>: nach dem Start den Belegeingang öffnen; <paramref name="Job"/> null = das Fenster lässt wählen.</summary>
    internal sealed record InboxStart(string? Job);
}
