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

        /// <summary>
        /// Die Namenssuche einer laufenden Everything-Instanz (Konzept 5.3); null, wo es sie nicht gibt (andere Betriebssysteme, Tests). Ob
        /// Everything gerade läuft, sagt erst <see cref="IEverything.IsRunning"/> – nie auf dem UI-Thread fragen.
        /// </summary>
        IEverything? Everything { get; }

        /// <summary>Meldet erscheinende Laufwerke (Sichern beim Anstecken, Spec 4.11); ohne solche Meldungen: <see cref="NullVolumeWatcher"/>.</summary>
        IVolumeWatcher Volumes { get; }
    }
}
