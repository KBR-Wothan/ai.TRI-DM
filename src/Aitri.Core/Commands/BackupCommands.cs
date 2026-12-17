using System;

namespace Aitri
{
    /// <summary>
    /// Befehle von „Resilienz › Daten sichern“ (Stand 8, Spec 4.12): <c>backup.open</c> öffnet die Liste der Sicherungs-Jobs (anlegen, bearbeiten,
    /// jetzt ausführen, Probelauf, Verlauf), <c>backup.new</c> öffnet sie und legt gleich einen neuen Job an, <c>backup.restore</c> holt einen
    /// Stand eines verschlüsselten Ziels zurück (Spec 4.9). <c>resilienz.importLegacy</c> übernimmt einmalig Abkürzungen und Ideenspeicher
    /// aus dem CSS ArchiveManager (U6, Spec 4.14; nur Palette). Der Lauf (Sicherungskern) ruft Windows direkt auf; auf anderen Systemen oder ohne
    /// Jobs sind die Befehle nicht verfügbar (mit Grund).
    /// </summary>
    public static class BackupCommands
    {
        const string Cat = "Resilienz";
        const string Words = "sichern sicherung backup zeitreise versionen verschlüsselt restic usb platte laufwerk anstecken resilienz archiv";

        public static void Register(CommandRegistry r)
        {
            r.Add(new CommandDef("backup.open", "Daten sichern …", Cat, Keywords: Words), Can, c => c.Ui.OpenBackupAsync(), WhyNot);
            r.Add(new CommandDef("backup.new", "Daten sichern: neuer Job …", Cat, Keywords: Words), Can, c => c.Ui.OpenBackupAsync(newJob: true), WhyNot);
            r.Add(new CommandDef("backup.restore", "Wiederherstellen …", Cat, Keywords: "wiederherstellen zurückholen stand sicherung verschlüsselt restic notfall"), Can,
                c => c.Ui.OpenRestoreAsync(), WhyNot);
            // U6 (Spec 4.14): nur in der Befehlspalette, nicht im Menü – einmalig gebraucht, braucht keine Jobs
            r.Add(new CommandDef("resilienz.importLegacy", "Aus dem CSS ArchiveManager übernehmen …", Cat,
                    Keywords: "archivemanager css übernehmen import abkürzungen begriffe ideenspeicher wörter alt"),
                _ => OperatingSystem.IsWindows(), c => c.Ui.ImportLegacyAsync(),
                _ => OperatingSystem.IsWindows() ? null : L.T("Die Übernahme aus dem CSS ArchiveManager gibt es nur unter Windows."));
        }

        static bool Can(CommandContext c) => OperatingSystem.IsWindows() && c.Services.Jobs != null;

        static string? WhyNot(CommandContext c) => !OperatingSystem.IsWindows()
            ? L.T("Sichern gibt es bisher nur unter Windows.")
            : L.T("Jobs lassen sich hier nicht einrichten.");
    }
}
