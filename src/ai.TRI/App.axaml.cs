using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace Aitri
{
    public class App : Application
    {
        /// <summary>Selbsttest aus der Kommandozeile (siehe <see cref="Aitri.SelfTest"/>); null = normaler Start.</summary>
        public SelfTestRequest? SelfTest { get; init; }

        public override void Initialize() => AvaloniaXamlLoader.Load(this);

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                AppRuntime rt = Startup.Create(AppContext.BaseDirectory);
                desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
                MainWindow w = CreateMainWindow(rt);
                if (SelfTest is { } st)
                    w.FirstFrameRendered += () => desktop.TryShutdown(Aitri.SelfTest.ReportStart(st, rt.StartupTime));
                desktop.MainWindow = w;
            }
            else L.Init(L.Detect());   // ohne Fenster (Tests): Sprache wie beim ersten Start
            base.OnFrameworkInitializationCompleted();
        }

        /// <summary>Hauptfenster zur Laufzeit, im Thema aus den Einstellungen.</summary>
        public static MainWindow CreateMainWindow(AppRuntime rt)
        {
            ApplyTheme(rt.Services.Settings.Theme);
            return new MainWindow(rt);
        }

        /// <summary>Hell, dunkel oder wie das Betriebssystem (folgt dann auch Änderungen zur Laufzeit). Wirkt auf alle Fenster.</summary>
        public static void ApplyTheme(ThemeMode mode)
        {
            if (Current is not { } app) return;
            app.RequestedThemeVariant = mode switch
            {
                ThemeMode.Light => ThemeVariant.Light,
                ThemeMode.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
        }
    }
}
