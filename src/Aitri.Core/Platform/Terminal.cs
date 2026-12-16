using System.Collections.Generic;

namespace Aitri
{
    /// <summary>
    /// Die Shell für „In Terminal öffnen“ und die Befehlszeile. <see cref="Auto"/>: wie bisher – mit Windows Terminal dessen Standardprofil,
    /// sonst Windows PowerShell; ein Befehl der Befehlszeile läuft dann in cmd.
    /// </summary>
    public enum TerminalShell { Auto, WindowsPowerShell, PowerShell, Cmd, GitBash }

    /// <summary>Einstellungen des Terminals (Teil von settings.json; fehlt in einer alten Datei: Vorgaben).</summary>
    public sealed class TerminalSettings
    {
        public TerminalShell Shell = TerminalShell.Auto;
        /// <summary>Im Windows Terminal öffnen, wenn es installiert ist; aus: eigenes Konsolenfenster.</summary>
        public bool UseWindowsTerminal = true;
        /// <summary>Profil des Windows Terminals (Name wie dort angezeigt); leer: sein Standardprofil. Darstellung bleibt Sache des Profils.</summary>
        public string WtProfile = "";
        /// <summary>Zusätzliche Parameter für die gewählte Shell (etwa <c>-NoLogo -NoProfile</c>); bei „Automatisch“ mit Windows Terminal ohne Wirkung.</summary>
        public string ExtraArgs = "";

        public TerminalSettings Clone() => (TerminalSettings)MemberwiseClone();

        /// <summary>Die Wahl als Aufrufoptionen; <paramref name="admin"/>: als Administrator (nur auf ausdrücklichen Befehl, nie als Vorgabe).</summary>
        /// <param name="otherDir">Der Ordner des anderen Panels (in der Shell <c>AITRI_OTHER</c>), null: keiner.</param>
        public TerminalOptions Options(bool admin = false, string? otherDir = null)
            => new(Shell, UseWindowsTerminal, admin) { Profile = WtProfile ?? "", ExtraArgs = ExtraArgs ?? "", OtherDir = otherDir };
    }

    /// <summary>Wie <see cref="IShell.RunInTerminal(string?, string, TerminalOptions)"/> startet.</summary>
    public sealed record TerminalOptions(TerminalShell Shell = TerminalShell.Auto, bool WindowsTerminal = true, bool Admin = false)
    {
        /// <summary>Profil des Windows Terminals, leer: Standardprofil.</summary>
        public string Profile { get; init; } = "";
        /// <summary>Zusätzliche Parameter der Shell.</summary>
        public string ExtraArgs { get; init; } = "";
        /// <summary>
        /// Ordner des anderen Panels, in der Shell als Umgebungsvariable <c>AITRI_OTHER</c> (als Administrator nicht bei „Automatisch“ mit
        /// Windows Terminal).
        /// </summary>
        public string? OtherDir { get; init; }

        public static readonly TerminalOptions Default = new();
    }

    /// <summary>Eine installierte Shell; <see cref="Version"/>: soweit bekannt (etwa „7.5.4“ bei PowerShell 7), sonst null.</summary>
    public sealed record TerminalChoice(TerminalShell Shell, string? Version = null);

    /// <summary>Was auf diesem Rechner da ist: die Shells (ohne <see cref="TerminalShell.Auto"/>) und ob es Windows Terminal gibt.</summary>
    public sealed record TerminalInfo(IReadOnlyList<TerminalChoice> Shells, bool WindowsTerminal)
    {
        public static readonly TerminalInfo None = new([], false);
    }
}
