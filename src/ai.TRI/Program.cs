using System;
using Avalonia;

namespace Aitri
{
    internal static class Program
    {
        /// <summary>
        /// Ohne Angaben: das Programm. <c>--selftest …</c>: Selbsttest (siehe <see cref="SelfTest"/>) – <c>perf</c> ohne Fenster,
        /// <c>start</c> mit dem normalen Fenster. Ungültige Angaben dazu beenden mit Exit <see cref="SelfTest.ErrorExit"/> und einer
        /// Meldung auf stderr, ohne ein Fenster zu öffnen. <c>--job "&lt;Name&gt;"</c>: den Job einmal abarbeiten, ohne Fenster und bevor
        /// Avalonia startet (<see cref="CommandLineJob"/>); Rückgabewert nach dem Ergebnis des Laufs.
        /// </summary>
        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == CommandLineJob.Option) return CommandLineJob.RunFromArgs(args);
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
            }
            return BuildAvaloniaApp(selfTest).StartWithClassicDesktopLifetime(args);
        }

        /// <summary>Für den XAML-Designer.</summary>
        public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(null);

        static AppBuilder BuildAvaloniaApp(SelfTestRequest? selfTest) =>
            AppBuilder.Configure(() => new App { SelfTest = selfTest }).UsePlatformDetect();
    }
}
