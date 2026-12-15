using System;
using System.IO;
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

        /// <summary><c>--inbox</c>: nach dem ersten Bild den Belegeingang öffnen (<see cref="IUiHost.OpenInboxAsync"/>); null = normaler Start.</summary>
        internal InboxStart? Inbox { get; init; }

        /// <summary><c>--tasks</c>: nach dem ersten Bild das Aufgabenfenster öffnen (<see cref="IUiHost.OpenTasksAsync"/>).</summary>
        internal bool OpenTasks { get; init; }

        /// <summary><c>--update-ok</c>: nach dem ersten Bild diese Datei anlegen (Zeichen an den Hilfsprozess des Updates); null = normaler Start.</summary>
        internal string? UpdateOk { get; init; }

        /// <summary><c>--tray</c>: der Infobereich-Prozess – kein Hauptfenster, nur <see cref="TrayHost"/>; null = normaler Start.</summary>
        internal TrayStart? Tray { get; init; }

        public override void Initialize() => AvaloniaXamlLoader.Load(this);

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && Tray is { } tray)
            {
                // Infobereich: endet nur über „Beenden“ (oder das Abmelden), nie mit einem Fenster
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                ApplyTheme(tray.Runtime.Settings.Theme);
                TrayHost host = TrayHost.Create(tray);
                WireTray(desktop, host);
                host.Start(tray.AtLogon);
            }
            else if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime main)
            {
                AppRuntime rt = CreateRuntime(AppContext.BaseDirectory, SelfTest);
                main.ShutdownMode = ShutdownMode.OnMainWindowClose;
                MainWindow w = CreateMainWindow(rt);
                if (SelfTest is { } st)
                    w.FirstFrameRendered += () => main.TryShutdown(Aitri.SelfTest.ReportStart(st, rt.StartupTime));
                if (Inbox is { } inbox) w.FirstFrameRendered += () => _ = w.NewContext().Ui.OpenInboxAsync(inbox.Job);
                if (OpenTasks) w.FirstFrameRendered += () => _ = w.NewContext().Ui.OpenTasksAsync();
                if (UpdateOk is { } ok) w.FirstFrameRendered += () => SignalUpdateStarted(ok);
                main.MainWindow = w;
            }
            else L.Init(L.Detect());   // ohne Fenster (Tests): Sprache wie beim ersten Start
            base.OnFrameworkInitializationCompleted();
        }

        /// <summary>Legt die Datei an, auf die der Hilfsprozess des Updates wartet (nur im Arbeitsordner der Updates).</summary>
        static void SignalUpdateStarted(string path)
        {
            try
            {
                string work = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), SettingsLocation.AppFolder,
                    Updates.UpdateNames.WorkFolder);
                string full = Path.GetFullPath(path);
                if (!full.StartsWith(work + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !full.EndsWith(@".ok", StringComparison.Ordinal)) return;
                File.WriteAllText(full, AppInfo.Version);
                AppLog.Info(@"Update: neue Fassung " + AppInfo.Version + @" läuft");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                AppLog.Warn(@"Update: Startzeichen nicht geschrieben: " + e.Message);
            }
        }

        /// <summary>
        /// Bindet den Infobereich an die Lebensdauer des Prozesses: „Beenden“ beendet ihn (<see cref="TrayHost.Exited"/>); Abmelden oder
        /// Herunterfahren (<see cref="IClassicDesktopStyleApplicationLifetime.ShutdownRequested"/>) und das Ende des Prozesses brechen die Läufe
        /// sauber ab, schließen den Kanal und geben tray.lock frei (<see cref="TrayHost.Dispose"/>).
        /// </summary>
        internal static void WireTray(IClassicDesktopStyleApplicationLifetime desktop, TrayHost host)
        {
            host.Exited += () => desktop.Shutdown();
            desktop.ShutdownRequested += (_, _) => host.Dispose();
            desktop.Exit += (_, _) => host.Dispose();
        }

        /// <summary>
        /// Laufzeit für den Programmstart (<paramref name="platform"/> und <paramref name="kiProviders"/> nur für Tests). Ein Selbsttest liest
        /// die Einstellungen wie ein normaler Start, schreibt aber keine Einstellungsdatei – weder bei Änderungen noch beim Beenden: er verändert
        /// die Einstellungen des Nutzers nicht.
        /// </summary>
        public static AppRuntime CreateRuntime(string exeDir, SelfTestRequest? selfTest, IPlatform? platform = null,
            Func<KiProviderConfig, ISecretStore, IKiProvider>? kiProviders = null)
            => Startup.Create(exeDir, platform, readOnlySettings: selfTest != null, kiProviders);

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
