using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Anbindung an das System (Konzept 5.4): „Terminal hier“, „Eigenschaften“ und „Weitere Optionen (Windows)“ (das Kontextmenü des Systems,
    /// nur wenn die Shell eins hat, <see cref="IShell.HasSystemContextMenu"/>). Was Windows tut, liegt hinter <see cref="IShell"/>; nichts davon
    /// läuft auf dem UI-Thread (Terminal und Eigenschaften im Hintergrund, das Kontextmenü auf einem eigenen Faden der Plattform). Im zip-Tab
    /// gibt es keine echten Pfade der Einträge: das Terminal öffnet im Ordner, in dem das zip liegt, „Eigenschaften“ zeigt die eigene Anzeige
    /// des Eintrags, das Windows-Menü gibt es dort nicht. In einem Listen-Tab gelten die echten Pfade der Einträge.
    /// </summary>
    public static class ShellCommands
    {
        const string AppCat = "Programm";
        const string FilesCat = "Dateien";

        const string Terminal = @"shell.terminal";
        const string Properties = @"shell.properties";
        const string SystemMenu = @"shell.systemMenu";

        /// <param name="shell">Die Shell der Plattform: nur mit Kontextmenü (<see cref="IShell.HasSystemContextMenu"/>) gibt es <c>shell.systemMenu</c>.</param>
        public static void Register(CommandRegistry r, IShell shell)
        {
            r.Add(new CommandDef(Terminal, "Terminal hier", AppCat, Keywords: "terminal konsole powershell eingabeaufforderung cmd kommandozeile"),
                _ => true, TerminalAsync);
            r.Add(new CommandDef(Properties, "Eigenschaften", FilesCat, Keywords: "eigenschaften info details größe gepackt datum"),
                c => PropertiesWhyNot(c) == null, PropertiesAsync, PropertiesWhyNot);
            if (shell.HasSystemContextMenu)
                r.Add(new CommandDef(SystemMenu, "Weitere Optionen (Windows)", FilesCat,
                        Keywords: "kontextmenü windows explorer erweiterungen senden an öffnen mit weitere optionen"),
                    c => SystemMenuWhyNot(c) == null, SystemMenuAsync, SystemMenuWhyNot);
        }

        static PanelTab Tab(CommandContext c) => c.Ws.Active.Active;

        // ---- Terminal hier ----

        /// <summary>
        /// Der Ordner für „Terminal hier“: der des aktiven Tabs; in einem Listen-Tab (Suchergebnis, flache Ansicht) der Ordner, in dem die
        /// Cursorzeile liegt (ohne Eintrag: der Ordner der Liste); im zip-Tab der Ordner, in dem das zip liegt (<see cref="PanelTab.FolderPath"/>).
        /// </summary>
        internal static string TerminalDir(CommandContext c)
        {
            PanelTab tab = Tab(c);
            if (tab.IsList && tab.List is not ZipSource && CommandSelection.CurrentPath(c) is { } path && FsPath.Parent(path) is { } dir)
                return dir;
            return tab.FolderPath;
        }

        /// <summary>Startet das Terminal (ohne Befehl) im Hintergrund – ein Programmstart gehört nicht auf den UI-Thread; ein Fehler wird zur Meldung.</summary>
        static async Task TerminalAsync(CommandContext c)
        {
            string dir = TerminalDir(c);
            IShell shell = c.Platform.Shell;
            try
            {
                await Task.Run(() => shell.RunInTerminal(null, dir));
            }
            catch (Exception e) when (JobErrors.Classify(e, dir) is { } fe)
            {
                c.Ui.Notify(fe.Message, error: true);
            }
        }

        // ---- Eigenschaften ----

        static string? PropertiesWhyNot(CommandContext c)
        {
            if (Tab(c).List is ZipSource) return ZipCommands.Current(c) != null ? null : CommandRegistry.NoEntry("Eigenschaften");
            if (!c.Platform.Shell.CanShowProperties) return L.T("Eigenschaften zeigt das System hier nicht an.");
            return CommandSelection.Items(c).Count == 0 ? CommandRegistry.NoEntry("Eigenschaften") : null;
        }

        /// <summary>
        /// Im zip die eigene Anzeige des Eintrags unter dem Cursor (<see cref="IUiHost.ShowZipEntryInfoAsync"/>), sonst das Eigenschaftenfenster
        /// des Systems für die Markierten bzw. die Cursorzeile (<see cref="Targets"/>), im Hintergrund angefordert.
        /// </summary>
        static async Task PropertiesAsync(CommandContext c)
        {
            if (Tab(c).List is ZipSource)
            {
                await ZipCommands.ShowInfoAsync(c);
                return;
            }
            IReadOnlyList<string> paths = Targets(c);
            if (paths.Count == 0) return;
            IShell shell = c.Platform.Shell;
            try
            {
                await Task.Run(() => shell.ShowProperties(paths));
            }
            catch (Exception e) when (JobErrors.Classify(e, paths[0]) is { } fe)
            {
                c.Ui.Notify(fe.Message, error: true);
            }
        }

        // ---- Weitere Optionen (Windows) ----

        static string? SystemMenuWhyNot(CommandContext c)
            => Tab(c).List is ZipSource ? L.T("Im zip gibt es das Windows-Menü nicht.") : null;

        /// <summary>
        /// Das Kontextmenü des Systems für die Markierten bzw. die Cursorzeile (<see cref="Targets"/>); aus dem Menü der freien Fläche
        /// (<see cref="CommandContext.EmptyArea"/>) bzw. ohne Eintrag (Cursor auf "..", leere Liste) das Menü der freien Fläche des Ordners
        /// (Neu, Einfügen …) – nie das des Ordners als Eintrag, das „Löschen“ für den Ordner anböte, in dem man steht.
        /// </summary>
        static Task SystemMenuAsync(CommandContext c)
        {
            IReadOnlyList<string> paths = c.EmptyArea ? [] : Targets(c);
            return paths.Count > 0 ? c.Ui.ShowSystemMenuAsync(paths) : c.Ui.ShowSystemMenuAsync([Tab(c).FolderPath], background: true);
        }

        // ---- Auswahl ----

        /// <summary>
        /// Worauf Eigenschaften und das Windows-Menü wirken: die Markierten bzw. die Cursorzeile (<see cref="CommandSelection.Paths"/>, echte
        /// Pfade, auch im Listen-Tab). Das System kennt beides nur für Einträge eines Ordners: liegen sie in verschiedenen Ordnern (Listen-Tab),
        /// gilt nur die Cursorzeile (ohne Eintrag dort: der erste), mit Hinweis.
        /// </summary>
        internal static IReadOnlyList<string> Targets(CommandContext c)
        {
            IReadOnlyList<string> paths = CommandSelection.Paths(c);
            if (paths.Count < 2) return paths;
            StringComparer cmp = c.Platform.Fs.NameComparer;
            string first = FsPath.Parent(paths[0]) ?? "";
            bool oneFolder = true;
            for (int i = 1; i < paths.Count && oneFolder; i++) oneFolder = cmp.Equals(FsPath.Parent(paths[i]) ?? "", first);
            if (oneFolder) return paths;
            c.Ui.Notify(L.T("Die Einträge liegen in verschiedenen Ordnern – es gilt nur die Zeile unter dem Cursor."));
            return [CommandSelection.CurrentPath(c) ?? paths[0]];
        }
    }
}
