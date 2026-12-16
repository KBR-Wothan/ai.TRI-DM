using System;

namespace Aitri
{
    /// <summary>
    /// Befehle von „Resilienz › Daten sichern“ (Stand 8, Spec 4.12): <c>backup.open</c> öffnet die Liste der Sicherungs-Jobs (anlegen, bearbeiten,
    /// jetzt ausführen, Probelauf, Verlauf), <c>backup.new</c> öffnet sie und legt gleich einen neuen Job an. Der Lauf (Sicherungskern) ruft
    /// Windows direkt auf; auf anderen Systemen oder ohne Jobs sind beide nicht verfügbar (mit Grund).
    /// </summary>
    public static class BackupCommands
    {
        const string Cat = "Resilienz";
        const string Words = "sichern sicherung backup zeitreise versionen verschlüsselt restic usb platte laufwerk anstecken resilienz archiv";

        public static void Register(CommandRegistry r)
        {
            r.Add(new CommandDef("backup.open", "Daten sichern …", Cat, Keywords: Words), Can, c => c.Ui.OpenBackupAsync(), WhyNot);
            r.Add(new CommandDef("backup.new", "Daten sichern: neuer Job …", Cat, Keywords: Words), Can, c => c.Ui.OpenBackupAsync(newJob: true), WhyNot);
        }

        static bool Can(CommandContext c) => OperatingSystem.IsWindows() && c.Services.Jobs != null;

        static string? WhyNot(CommandContext c) => !OperatingSystem.IsWindows()
            ? L.T("Sichern gibt es bisher nur unter Windows.")
            : L.T("Jobs lassen sich hier nicht einrichten.");
    }
}
