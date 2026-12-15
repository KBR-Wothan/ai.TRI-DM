using System;

namespace Aitri
{
    /// <summary>
    /// Befehle von „Daten verteilen › Spiegeln“ (Plan U4): <c>mirror.open</c> öffnet die Liste der Spiegel-Jobs (anlegen, bearbeiten, jetzt
    /// ausführen, Probelauf, Verlauf), <c>mirror.new</c> öffnet sie und legt gleich einen neuen Job an. Der Spiegel-Lauf (übernommener
    /// Sicherungskern) ruft Windows direkt auf; auf anderen Systemen sind beide nicht verfügbar (mit Grund).
    /// </summary>
    public static class MirrorCommands
    {
        const string Cat = "Daten verteilen";
        const string Words = "spiegel spiegeln mirror kopie nas netz cloud dropbox onedrive google drive verteilen rclone synchronisieren";

        public static void Register(CommandRegistry r)
        {
            r.Add(new CommandDef("mirror.open", "Spiegeln …", Cat, Keywords: Words), Can, c => c.Ui.OpenMirrorAsync(), WhyNot);
            r.Add(new CommandDef("mirror.new", "Spiegeln: neuer Job …", Cat, Keywords: Words), Can, c => c.Ui.OpenMirrorAsync(newJob: true), WhyNot);
        }

        static bool Can(CommandContext c) => OperatingSystem.IsWindows() && c.Services.Jobs != null;

        static string? WhyNot(CommandContext c) => !OperatingSystem.IsWindows()
            ? L.T("Spiegeln gibt es bisher nur unter Windows.")
            : L.T("Jobs lassen sich hier nicht einrichten.");
    }
}
