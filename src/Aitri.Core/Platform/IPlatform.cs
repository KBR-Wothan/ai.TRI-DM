namespace Aitri
{
    /// <summary>Alles Plattformabhängige, das die Oberfläche braucht. Die Fassung für ein Betriebssystem liegt in einem eigenen Projekt.</summary>
    public interface IPlatform
    {
        IFileSystem Fs { get; }
        IShell Shell { get; }
        ISecretStore Secrets { get; }

        /// <summary>Hilfsprogramme mit Grenzen starten (Lesen von Dokumenten in einem eigenen Prozess).</summary>
        IProcessLauncher Processes { get; }

        /// <summary>Autostart, Netzpfade, Konsole (nicht „System“ genannt: das verdeckt den Namensraum System).</summary>
        ISystemIntegration Integration { get; }
    }
}
