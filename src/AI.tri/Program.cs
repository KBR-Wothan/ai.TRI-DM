using System;
using Avalonia;

namespace Aitri
{
    internal static class Program
    {
        /// <summary>
        /// Ohne Angaben: das Programm. <c>--selftest …</c>: Selbsttest (siehe <see cref="SelfTest"/>); ungültige Angaben dazu
        /// beenden mit Exit 2 und einer Meldung auf stderr, ohne ein Fenster zu öffnen.
        /// </summary>
        [STAThread]
        public static int Main(string[] args)
        {
            SelfTestRequest? selfTest = null;
            if (args.Length > 0 && args[0] == SelfTest.Option && !SelfTest.TryParse(args, out selfTest, out string? error))
            {
                Console.Error.WriteLine(error);
                return 2;
            }
            return BuildAvaloniaApp(selfTest).StartWithClassicDesktopLifetime(args);
        }

        /// <summary>Für den XAML-Designer.</summary>
        public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(null);

        static AppBuilder BuildAvaloniaApp(SelfTestRequest? selfTest) =>
            AppBuilder.Configure(() => new App { SelfTest = selfTest }).UsePlatformDetect();
    }
}
