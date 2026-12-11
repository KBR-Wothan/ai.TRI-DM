using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;

namespace Aitri
{
    /// <summary>Was die Anwendung braucht, um den Infobereich auf dem UI-Thread zu bauen: Laufzeit ohne Fenster, „beim Anmelden“, die Sperre der Instanz.</summary>
    internal sealed record TrayStart(HeadlessRuntime Runtime, bool AtLogon, IDisposable Instance);

    /// <summary>
    /// <c>ai.TRI.exe --tray [--autostart]</c> (Konzept 5.1): der Infobereich-Prozess, aus <c>Program.Main</c> vor dem normalen Start. Eine Instanz
    /// je Einstellungsort über tray.lock (<see cref="TrayHost.TryAcquireInstance"/>): hält sie schon ein anderer Prozess, endet dieser sofort mit 0 –
    /// ohne Laufzeit, ohne Oberfläche. Sonst die Laufzeit ohne Fenster (<see cref="HeadlessRuntime"/>, ki.json je Lauf frisch) und Avalonia
    /// ohne Hauptfenster (<see cref="ShutdownMode.OnExplicitShutdown"/>, <see cref="App.Tray"/>); die Sperre gilt bis zum Ende des Prozesses.
    /// Falscher Aufruf → 2; scheitert der Aufbau → 1 (ohne Konsole: nur im Trace).
    /// </summary>
    internal static class TrayMode
    {
        /// <summary>Der Schalter auf der Kommandozeile.</summary>
        public const string Option = AutostartPolicy.TrayOption;

        const int UsageExit = 2, FailedExit = 1;

        /// <summary>Einstieg aus <c>Program.Main</c>: wie <see cref="Run"/> mit dem Programmordner und Avalonia ohne Hauptfenster.</summary>
        internal static int RunFromArgs(string[] args)
            => Run(AppContext.BaseDirectory, args, start => Program.BuildTrayApp(start).StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown));

        /// <summary>
        /// Prüft den Aufruf, nimmt die Sperre des Einstellungsorts von <paramref name="exeDir"/> (belegt → 0), baut die Laufzeit und übergibt an
        /// <paramref name="runUi"/> (sein Rückgabewert ist der des Prozesses). Danach ist die Sperre frei.
        /// </summary>
        internal static int Run(string exeDir, string[] args, Func<TrayStart, int> runUi)
        {
            ArgumentNullException.ThrowIfNull(exeDir);
            ArgumentNullException.ThrowIfNull(args);
            ArgumentNullException.ThrowIfNull(runUi);
            if (!TryParse(args, out bool atLogon))
            {
                Trace.TraceError(@"TrayMode: usage");
                return UsageExit;
            }
            IDisposable? instance;
            try
            {
                SettingsPlace place = Startup.ResolvePlace(exeDir);
                instance = TrayHost.TryAcquireInstance(place.Dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceError(@"TrayMode: " + e.GetType().Name);
                return FailedExit;
            }
            if (instance == null) return 0;   // es läuft schon ein Infobereich für diesen Einstellungsort
            using (instance)
            {
                HeadlessRuntime rt;
                try
                {
                    rt = HeadlessRuntime.Create(exeDir);
                }
                catch (Exception e)
                {
                    // bewusst jede Ausnahme: ohne Fenster nie ein Absturzdialog
                    Trace.TraceError(@"TrayMode: " + e.GetType().Name);
                    return FailedExit;
                }
                return runUi(new TrayStart(rt, atLogon, instance));
            }
        }

        /// <summary><c>--tray</c>, danach höchstens <c>--autostart</c>.</summary>
        static bool TryParse(string[] args, out bool atLogon)
        {
            atLogon = false;
            if (args.Length == 0 || args[0] != Option) return false;
            foreach (string a in args.Skip(1))
            {
                if (a != AutostartPolicy.AutostartOption) return false;
                atLogon = true;
            }
            return true;
        }
    }
}
