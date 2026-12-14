using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Befehle wie im Rechtsklickmenü des Explorers (geringe Umstiegshürde): Eigenschaften (Alt+Eingabe), Öffnen mit, In Terminal öffnen,
    /// In neuem Tab öffnen. Eigenschaften und Öffnen mit sind die Dialoge des Systems (<see cref="IShell.HasSystemDialogs"/>, nur Windows).
    /// </summary>
    public static class ShellCommands
    {
        const string FilesCat = "Dateien";
        const string Nav = "Navigation";

        public static void Register(CommandRegistry r)
        {
            r.Add(new CommandDef("file.properties", "Eigenschaften", FilesCat, Keywords: "details größe attribute sicherheit dateieigenschaften"),
                c => Dialogs(c) && PropertiesTarget(c) != null, c => PropertiesAsync(c, PropertiesTarget(c)),
                c => !Dialogs(c) ? OnlyWindows() : CommandSelection.Items(c).Count > 1
                    ? L.T("Eigenschaften zeigt das System hier nur für ein Element – nur eines wählen.") : null);
            r.Add(new CommandDef("nav.folderProperties", "Eigenschaften des Ordners", Nav, Keywords: "details größe attribute sicherheit ordnereigenschaften"),
                c => Dialogs(c) && !Tab(c).IsList, c => PropertiesAsync(c, Tab(c).Path),
                c => !Dialogs(c) ? OnlyWindows() : CommandSelection.NoFolderReason(c));
            r.Add(new CommandDef("file.openWith", "Öffnen mit …", FilesCat, Keywords: "programm auswählen andere app"),
                c => Dialogs(c) && CurrentFile(c) != null, OpenWithAsync,
                c => !Dialogs(c) ? OnlyWindows()
                    : Tab(c).View.Current is { IsParent: false, Entry.IsDir: true } ? L.T("„Öffnen mit“ gibt es für Dateien.") : CommandRegistry.NoEntry("Öffnen mit"));
            r.Add(new CommandDef("nav.terminal", "In Terminal öffnen", Nav, Keywords: "konsole eingabeaufforderung powershell cmd shell"),
                c => !Tab(c).IsList, TerminalAsync, CommandSelection.NoFolderReason);
            r.Add(new CommandDef("nav.openInNewTab", "In neuem Tab öffnen", Nav, Keywords: "registerkarte tab"),
                c => CursorFolder(c) != null, OpenInNewTabAsync, _ => L.T("„In neuem Tab öffnen“ gibt es für Ordner."));
        }

        static bool Dialogs(CommandContext c) => c.Platform.Shell.HasSystemDialogs;

        static string OnlyWindows() => L.T("Diesen Dialog gibt es nur unter Windows.");

        /// <summary>
        /// Wofür „Eigenschaften“ gilt: das eine gewählte Element (<see cref="CommandSelection.Items"/>); ohne Element (Cursor auf "..",
        /// leerer Ordner) der Ordner des Tabs – in einer Liste gibt es keinen. Mehrere: null.
        /// </summary>
        static string? PropertiesTarget(CommandContext c)
        {
            IReadOnlyList<string> paths = CommandSelection.Paths(c);
            if (paths.Count == 1) return paths[0];
            return paths.Count == 0 && !Tab(c).IsList ? Tab(c).Path : null;
        }

        static Task PropertiesAsync(CommandContext c, string? path)
            => path == null ? Task.CompletedTask : RunShellAsync(c, path, () => c.Platform.Shell.ShowProperties(path));

        static Task OpenWithAsync(CommandContext c)
        {
            string? path = CurrentFile(c);
            return path == null ? Task.CompletedTask : RunShellAsync(c, path, () => c.Platform.Shell.ShowOpenWith(path));
        }

        /// <summary>Nicht auf dem UI-Thread (ein hängendes Netzlaufwerk blockiert die Shell); ein Fehler kommt als Meldung.</summary>
        static async Task RunShellAsync(CommandContext c, string path, Action action)
        {
            try
            {
                await Task.Run(action);
            }
            catch (Exception e) when (JobErrors.Classify(e, path) is { } fe)
            {
                c.Ui.Notify(fe.Message, error: true);
            }
        }

        static Task TerminalAsync(CommandContext c)
        {
            string dir = Tab(c).Path;
            try
            {
                c.Platform.Shell.RunInTerminal(null, dir);
            }
            catch (Exception e) when (JobErrors.Classify(e, dir) is { } fe)
            {
                c.Ui.Notify(fe.Message, error: true);
            }
            return Task.CompletedTask;
        }

        /// <summary>Neuer Tab im selben Panel mit dem Ordner unter dem Cursor, gleich aktiv; versteckte Dateien wie im Tab, aus dem er kommt.</summary>
        static Task OpenInNewTabAsync(CommandContext c)
        {
            string? path = CursorFolder(c);
            if (path == null) return Task.CompletedTask;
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

        static PanelTab Tab(CommandContext c) => c.Ws.Active.Active;
    }
}
