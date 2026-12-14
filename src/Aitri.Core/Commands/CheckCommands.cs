using System;
using System.Collections.Generic;

namespace Aitri
{
    /// <summary>
    /// Befehle von „Resilienz › Prüfen“ (früher CSS ArchiveManager, Plan U3): Archivziele und Grenzwerte wählen, einlesen, Befunde ansehen.
    /// <c>check.audit</c> prüft die Auswahl – die markierten Ordner und Dateien bzw. die Cursorzeile (Rechtsklickmenü einer Zeile); steht der
    /// Cursor auf „..“, den Ordner des Tabs. <c>check.auditFolder</c> prüft immer den Ordner des aktiven Tabs (Rechtsklick auf freie Fläche,
    /// Funktionsleiste). Der Prüfkern ruft Windows direkt auf; auf anderen Systemen sind beide nicht verfügbar (mit Grund).
    /// </summary>
    public static class CheckCommands
    {
        const string Cat = "Resilienz";
        const string Words = "audit archiv archivtauglich prüfen onedrive sharepoint pfadlänge überlang dateiname datenmüll namen cloud nas fat32";

        public static void Register(CommandRegistry r)
        {
            r.Add(new CommandDef("check.audit", "Prüfen (Archivtauglichkeit) …", Cat, Keywords: Words), CanAudit,
                c => c.Ui.OpenCheckAsync(Targets(c)), WhyNot);
            r.Add(new CommandDef("check.auditFolder", "Ordner prüfen (Archivtauglichkeit) …", Cat, Keywords: Words), CanAuditFolder,
                c => c.Ui.OpenCheckAsync([c.Ws.Active.Active.Path]), WhyNotFolder);
        }

        /// <summary>Was <c>check.audit</c> prüft: die gewählten Einträge (<see cref="CommandSelection.Paths"/>), ohne Auswahl der Ordner des Tabs.</summary>
        public static IReadOnlyList<string> Targets(CommandContext c)
        {
            IReadOnlyList<string> paths = CommandSelection.Paths(c);
            if (paths.Count > 0) return paths;
            return c.Ws.Active.Active.IsList ? Array.Empty<string>() : [c.Ws.Active.Active.Path];
        }

        static bool CanAudit(CommandContext c) => OperatingSystem.IsWindows() && c.Ws.Active.Active.List is not ZipSource && Targets(c).Count > 0;

        static bool CanAuditFolder(CommandContext c) => OperatingSystem.IsWindows() && !c.Ws.Active.Active.IsList;

        static string? WhyNot(CommandContext c) => !OperatingSystem.IsWindows()
            ? L.T("Prüfen gibt es bisher nur unter Windows.")
            : c.Ws.Active.Active.List is ZipSource ? L.T("Einträge eines zip lassen sich erst nach dem Entpacken prüfen.")
            : L.T("Nichts gewählt, das sich prüfen ließe.");

        static string? WhyNotFolder(CommandContext c) => !OperatingSystem.IsWindows()
            ? L.T("Prüfen gibt es bisher nur unter Windows.")
            : c.Ws.Active.Active.List is ZipSource ? L.T("Einträge eines zip lassen sich erst nach dem Entpacken prüfen.")
            : L.T("Eine Liste (z. B. ein Suchergebnis) hat keinen eigenen Ordner zum Prüfen.");
    }
}
