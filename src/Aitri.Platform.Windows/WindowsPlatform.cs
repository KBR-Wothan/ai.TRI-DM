using System;
using System.Runtime.Versioning;

namespace Aitri.Platform.Windows
{
    /// <param name="settingsDir">Einstellungsort; dort liegen die geschützten Werte (<see cref="WinSecretStore.FileName"/>).</param>
    [SupportedOSPlatform("windows")]
    public sealed class WindowsPlatform(string settingsDir) : IPlatform, IDisposable
    {
        public IFileSystem Fs { get; } = new WinFileSystem();
        public IShell Shell { get; } = new WinShell();
        public ISecretStore Secrets { get; } = new WinSecretStore(settingsDir);
        public IProcessLauncher Processes { get; } = new WinProcessLauncher();
        public ISystemIntegration Integration { get; } = new WinSystemIntegration();

        /// <summary>Everything über sein IPC-Fenster (nichts von Everything ausgeliefert); der Hintergrund-Thread startet erst beim ersten Fragen.</summary>
        public IEverything? Everything { get; } = new EverythingClient();

        /// <summary>M7: beendet, was im Hintergrund läuft (den Thread der Everything-Anbindung). Beim Beenden des Programms.</summary>
        public void Dispose() => (Everything as IDisposable)?.Dispose();
    }
}
