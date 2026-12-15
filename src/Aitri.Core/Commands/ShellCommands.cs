using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Anbindung an das System wie im Rechtsklickmenü des Explorers (Konzept 5.4, geringe Umstiegshürde): Eigenschaften (Alt+Eingabe, auch
    /// für mehrere Einträge eines Ordners), Eigenschaften des Ordners, Öffnen mit, In Terminal öffnen, In neuem Tab öffnen und „Weitere
    /// Optionen (Windows)“ (das Kontextmenü des Systems, nur wenn die Shell eins hat, <see cref="IShell.HasSystemContextMenu"/>). Was Windows
    /// tut, liegt hinter <see cref="IShell"/>; nichts davon läuft auf dem UI-Thread (Terminal, Eigenschaften und „Öffnen mit“ im Hintergrund,
    /// das Kontextmenü auf einem eigenen Faden der Plattform). Im zip-Tab gibt es keine echten Pfade der Einträge: das Terminal öffnet im
    /// Ordner, in dem das zip liegt, „Eigenschaften“ zeigt die eigene Anzeige des Eintrags; „Öffnen mit“, „In neuem Tab öffnen“ und das
    /// Windows-Menü gibt es dort nicht. In einem Listen-Tab gelten die echten Pfade der Einträge.
    /// </summary>
    public static class ShellCommands
    {
        const string FilesCat = "Dateien";
        const string Nav = "Navigation";

        const string Properties = @"file.properties";
        const string SystemMenu = @"shell.systemMenu";

        /// <param name="shell">Die Shell der Plattform: nur mit Kontextmenü (<see cref="IShell.HasSystemContextMenu"/>) gibt es <c>shell.systemMenu</c>.</param>
        public static void Register(CommandRegistry r, IShell shell)
        {
            r.Add(new CommandDef(Properties, "Eigenschaften", FilesCat,
                    Keywords: "details größe attribute sicherheit dateieigenschaften info gepackt"),
                c => PropertiesWhyNot(c) == null, PropertiesAsync, PropertiesWhyNot);
            r.Add(new CommandDef("nav.folderProperties", "Eigenschaften des Ordners", Nav, Keywords: "details größe attribute sicherheit ordnereigenschaften"),
                c => c.Platform.Shell.CanShowProperties && !Tab(c).IsList, c => ShowPropertiesAsync(c, [Tab(c).Path]),
                c => !c.Platform.Shell.CanShowProperties ? NoSystemProperties()
                    : InZip(c) ? L.T("Ordner im zip haben keine Eigenschaften des Systems – erst entpacken.") : CommandSelection.NoFolderReason(c));
            r.Add(new CommandDef("file.openWith", "Öffnen mit …", FilesCat, Keywords: "programm auswählen andere app"),
                c => Dialogs(c) && !InZip(c) && CurrentFile(c) != null, OpenWithAsync,
                c => !Dialogs(c) ? OnlyWindows()
                    : InZip(c) ? L.T("Im zip lässt sich eine Datei erst nach dem Entpacken mit einem anderen Programm öffnen.")
                    : Tab(c).View.Current is { IsParent: false, Entry.IsDir: true } ? L.T("„Öffnen mit“ gibt es für Dateien.") : CommandRegistry.NoEntry("Öffnen mit"));
            r.Add(new CommandDef("nav.terminal", "In Terminal öffnen", Nav,
                    Keywords: "terminal konsole powershell pwsh eingabeaufforderung cmd bash kommandozeile shell terminal hier"),
                _ => true, c => TerminalAsync(c, TerminalDir(c), admin: false));
            // auf einem Ordner (Rechtsklickmenü wie im Explorer, auch per Taste belegbar): in diesem Ordner
            r.Add(new CommandDef(@"nav.terminalFolder", "Ordner im Terminal öffnen", Nav,
                    Keywords: "terminal konsole powershell pwsh eingabeaufforderung cmd bash kommandozeile shell ordner"),
                c => !InZip(c) && CursorFolder(c) != null, c => CursorFolder(c) is { } dir ? TerminalAsync(c, dir, admin: false) : Task.CompletedTask,
                TerminalFolderWhyNot);
            // als Administrator nur auf ausdrücklichen Befehl (eigener Eintrag, nie als Vorgabe); Windows fragt per Benutzerkontensteuerung
            if (shell.CanRunAsAdmin)
            {
                r.Add(new CommandDef(@"nav.terminalAdmin", "In Terminal öffnen (Administrator)", Nav,
                        Keywords: "terminal konsole powershell pwsh cmd administrator admin uac erhöht als administrator ausführen"),
                    _ => true, c => TerminalAsync(c, TerminalDir(c), admin: true));
                r.Add(new CommandDef(@"nav.terminalFolderAdmin", "Ordner im Terminal öffnen (Administrator)", Nav,
                        Keywords: "terminal konsole powershell pwsh cmd administrator admin uac erhöht ordner"),
                    c => !InZip(c) && CursorFolder(c) != null, c => CursorFolder(c) is { } dir ? TerminalAsync(c, dir, admin: true) : Task.CompletedTask,
                    TerminalFolderWhyNot);
            }
            r.Add(new CommandDef("nav.openInNewTab", "In neuem Tab öffnen", Nav, Keywords: "registerkarte tab"),
                c => !InZip(c) && CursorFolder(c) != null, OpenInNewTabAsync,
                c => InZip(c) ? L.T("Ein Ordner im zip lässt sich nicht in einem neuen Tab öffnen.") : L.T("„In neuem Tab öffnen“ gibt es für Ordner."));
            if (shell.HasSystemContextMenu)
                r.Add(new CommandDef(SystemMenu, "Weitere Optionen (Windows)", FilesCat,
                        Keywords: "kontextmenü windows explorer erweiterungen senden an öffnen mit weitere optionen"),
                    c => SystemMenuWhyNot(c) == null, SystemMenuAsync, SystemMenuWhyNot);
        }

        static PanelTab Tab(CommandContext c) => c.Ws.Active.Active;

        static bool InZip(CommandContext c) => Tab(c).List is ZipSource;

        static bool Dialogs(CommandContext c) => c.Platform.Shell.HasSystemDialogs;

        static string OnlyWindows() => L.T("Diesen Dialog gibt es nur unter Windows.");

        static string NoSystemProperties() => L.T("Eigenschaften zeigt das System hier nicht an.");

        // ---- In Terminal öffnen ----

        /// <summary>
        /// Der Ordner für „In Terminal öffnen“: der des aktiven Tabs; in einem Listen-Tab (Suchergebnis, flache Ansicht) der Ordner, in dem die
        /// Cursorzeile liegt (ohne Eintrag: der Ordner der Liste); im zip-Tab der Ordner, in dem das zip liegt (<see cref="PanelTab.FolderPath"/>).
        /// </summary>
        internal static string TerminalDir(CommandContext c)
        {
            PanelTab tab = Tab(c);
            if (tab.IsList && tab.List is not ZipSource && CommandSelection.CurrentPath(c) is { } path && FsPath.Parent(path) is { } dir)
                return dir;
            return tab.FolderPath;
        }

        static string TerminalFolderWhyNot(CommandContext c)
            => InZip(c) ? L.T("Ein Ordner im zip lässt sich nicht im Terminal öffnen – „In Terminal öffnen“ nimmt den Ordner des zip.")
                : L.T("„Ordner im Terminal öffnen“ gibt es für Ordner.");

        /// <summary>
        /// Wie das Terminal startet: die Wahl der Einstellungen, als Administrator nur mit <paramref name="admin"/>, dazu der Ordner des anderen
        /// Panels (in der Shell <c>AITRI_OTHER</c>).
        /// </summary>
        internal static TerminalOptions TerminalOptionsOf(CommandContext c, bool admin)
            => (c.Services.Settings.Terminal ?? new TerminalSettings()).Options(admin, c.Ws.Inactive.Active.FolderPath);

        /// <summary>Startet das Terminal (ohne Befehl) im Hintergrund – ein Programmstart gehört nicht auf den UI-Thread; ein Fehler wird zur Meldung.</summary>
        static async Task TerminalAsync(CommandContext c, string dir, bool admin)
        {
            IShell shell = c.Platform.Shell;
            TerminalOptions options = TerminalOptionsOf(c, admin);
            try
            {
                await Task.Run(() => shell.RunInTerminal(null, dir, options));
            }
            catch (Exception e) when (JobErrors.Classify(e, dir) is { } fe)
            {
                c.Ui.Notify(fe.Message, error: true);
            }
        }

        // ---- Eigenschaften ----

        static string? PropertiesWhyNot(CommandContext c)
        {
            if (InZip(c)) return ZipCommands.Current(c) != null ? null : CommandRegistry.NoEntry("Eigenschaften");
            if (!c.Platform.Shell.CanShowProperties) return NoSystemProperties();
            return Targets(c, notify: false).Count == 0 ? CommandRegistry.NoEntry("Eigenschaften") : null;
        }

        /// <summary>
        /// Im zip die eigene Anzeige des Eintrags unter dem Cursor (<see cref="IUiHost.ShowZipEntryInfoAsync"/>), sonst das Eigenschaftenfenster
        /// des Systems für die Markierten bzw. die Cursorzeile (<see cref="Targets"/>; ohne Eintrag – Cursor auf "..", leerer Ordner – der Ordner
        /// des Tabs), im Hintergrund angefordert.
        /// </summary>
        static async Task PropertiesAsync(CommandContext c)
        {
            if (InZip(c))
            {
                await ZipCommands.ShowInfoAsync(c);
                return;
            }
            IReadOnlyList<string> paths = Targets(c);
            if (paths.Count > 0) await ShowPropertiesAsync(c, paths);
        }

        static async Task ShowPropertiesAsync(CommandContext c, IReadOnlyList<string> paths)
        {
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

        // ---- Öffnen mit, In neuem Tab öffnen ----

        /// <summary>„Öffnen mit“ des Systems im Hintergrund (der Dialog blockiert, bis er zu ist); ein Fehler kommt als Meldung.</summary>
        static async Task OpenWithAsync(CommandContext c)
        {
            if (CurrentFile(c) is not { } path) return;
            IShell shell = c.Platform.Shell;
            try
            {
                await Task.Run(() => shell.ShowOpenWith(path));
            }
            catch (Exception e) when (JobErrors.Classify(e, path) is { } fe)
            {
                c.Ui.Notify(fe.Message, error: true);
            }
        }

        /// <summary>Neuer Tab im selben Panel mit dem Ordner unter dem Cursor, gleich aktiv; versteckte Dateien wie im Tab, aus dem er kommt.</summary>
        static Task OpenInNewTabAsync(CommandContext c)
        {
            if (InZip(c) || CursorFolder(c) is not { } path) return Task.CompletedTask;
            bool hidden = Tab(c).View.ShowHidden;
            PanelTab tab = c.Ws.Active.NewTab(path);
            if (hidden) tab.View.ShowHidden = true;
            return Task.CompletedTask;
        }

        /// <summary>Der Ordner unter dem Cursor (nicht ".."), sonst null.</summary>
        static string? CursorFolder(CommandContext c)
            => Tab(c).View.Current is { IsParent: false, Entry.IsDir: true } cur ? Tab(c).PathOf(cur) : null;

        /// <summary>Vollständiger Pfad der Datei unter dem Cursor; null bei Ordner, "..", leerer Liste.</summary>
        static string? CurrentFile(CommandContext c)
            => Tab(c).View.Current is { IsParent: false, Entry.IsDir: false } ? CommandSelection.CurrentPath(c) : null;

        // ---- Weitere Optionen (Windows) ----

        static string? SystemMenuWhyNot(CommandContext c)
            => InZip(c) ? L.T("Im zip gibt es das Windows-Menü nicht.") : null;

        /// <summary>
        /// Das Kontextmenü des Systems für die Markierten bzw. die Cursorzeile (<see cref="Targets"/>); aus dem Menü der freien Fläche
        /// (<see cref="CommandContext.EmptyArea"/>) bzw. ohne Eintrag (Cursor auf "..", leere Liste) das Menü der freien Fläche des Ordners
        /// (Neu, Einfügen …) – nie das des Ordners als Eintrag, das „Löschen“ für den Ordner anböte, in dem man steht.
        /// </summary>
        static Task SystemMenuAsync(CommandContext c)
        {
            IReadOnlyList<string> paths = c.EmptyArea ? [] : Targets(c, folderIfNone: false);
            return paths.Count > 0 ? c.Ui.ShowSystemMenuAsync(paths) : c.Ui.ShowSystemMenuAsync([Tab(c).FolderPath], background: true);
        }

        // ---- Auswahl ----

        /// <summary>
        /// Worauf Eigenschaften und das Windows-Menü wirken: die Markierten bzw. die Cursorzeile (<see cref="CommandSelection.Paths"/>, echte
        /// Pfade, auch im Listen-Tab). Das System kennt beides nur für Einträge eines Ordners: liegen sie in verschiedenen Ordnern (Listen-Tab),
        /// gilt nur die Cursorzeile (ohne Eintrag dort: der erste), mit Hinweis (<paramref name="notify"/>). Ohne Eintrag (Cursor auf "..",
        /// leerer Ordner) mit <paramref name="folderIfNone"/> der Ordner des Tabs – in einer Liste gibt es keinen.
        /// </summary>
        internal static IReadOnlyList<string> Targets(CommandContext c, bool folderIfNone = true, bool notify = true)
        {
            IReadOnlyList<string> paths = CommandSelection.Paths(c);
            if (paths.Count == 0) return folderIfNone && !Tab(c).IsList ? [Tab(c).Path] : paths;
            if (paths.Count < 2) return paths;
            StringComparer cmp = c.Platform.Fs.NameComparer;
            string first = FsPath.Parent(paths[0]) ?? "";
            bool oneFolder = true;
            for (int i = 1; i < paths.Count && oneFolder; i++) oneFolder = cmp.Equals(FsPath.Parent(paths[i]) ?? "", first);
            if (oneFolder) return paths;
            if (notify) c.Ui.Notify(L.T("Die Einträge liegen in verschiedenen Ordnern – es gilt nur die Zeile unter dem Cursor."));
            return [CommandSelection.CurrentPath(c) ?? paths[0]];
        }
    }
}
