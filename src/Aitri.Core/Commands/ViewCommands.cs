using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Ansehen und Bearbeiten der Datei unter dem Cursor. <c>view.file</c> (F3 / Cmd+Y): passende Betrachterregel
    /// (<see cref="ExternalTools.ViewerFor"/>) → externes Programm, sonst der eingebaute Betrachter (<see cref="IUiHost.OpenViewerAsync"/>, mit
    /// den Dateien des Panels zum Blättern). Im Suchergebnis immer der eingebaute Betrachter, mit Suchbegriff und Dokumenttext
    /// (<see cref="SearchCommands.ViewerOptionsFor"/>; S4-R31: Betrachterregeln gelten dort nicht).
    /// <c>view.fileBuiltin</c> (Umschalt+F3 / Cmd+Umschalt+Y): immer der eingebaute.
    /// <c>edit.file</c> (F4 / Cmd+E): passende Editorregel → externes Programm, sonst Bearbeiten mit dem Programm des Systems; kennt der Typ
    /// kein „Bearbeiten“, öffnet ihn sein Standardprogramm – außer bei ausführbaren und aktiven Typen (<see cref="IShell.IsDangerousType"/>:
    /// <see cref="IsActiveType"/> und was das System dafür hält), die so gestartet würden: dann nur eine Meldung.
    /// <c>view.quick</c> (Strg+Q / Cmd+Alt+Y): Schnellansicht im inaktiven Panel ein/aus. <c>view.flat</c> (Strg+B / Cmd+B): flache Ansicht
    /// ein/aus (<see cref="ToggleFlatAsync"/>).
    /// Programme starten nicht auf dem UI-Thread (ein Netzlaufwerk kann hängen); startet eins nicht, erscheint eine Fehlermeldung.
    /// Auf einem Ordner öffnet F3 nichts und sagt das.
    /// </summary>
    public static class ViewCommands
    {
        const string FilesCat = "Dateien";
        const string ViewCat = "Ansicht";

        public static void Register(CommandRegistry r)
        {
            // nur die eingebauten Ansichten sind reine Lesebefehle in der App (KiDirect); „Ansehen“ kann ein externes Programm starten
            r.Add(new CommandDef("view.file", "Ansehen", FilesCat), CanView, c => ViewAsync(c, builtin: false), NoEntry("Ansehen"));
            r.Add(new CommandDef("view.fileBuiltin", "Eingebauter Betrachter", FilesCat, KiDirect: true), CanView, c => ViewAsync(c, builtin: true),
                NoEntry("Eingebauter Betrachter"));
            r.Add(new CommandDef("view.quick", "Schnellansicht", FilesCat, KiDirect: true), _ => true, ToggleQuick);
            // auf einem Ordner: Vorgabetext; im zip lässt sich nichts ändern
            r.Add(new CommandDef("edit.file", "Bearbeiten", FilesCat), c => CurrentFile(c) != null && Tab(c).List is not ZipSource, EditAsync,
                c => CommandSelection.ZipReadOnlyReason(c) ?? NoEntry("Bearbeiten")(c));
            // flache Ansicht (Konzept 5.4): liest nur, ändert keine Datei – direkt für die KI-Palette
            r.Add(new CommandDef(@"view.flat", "Flache Ansicht", ViewCat, KiDirect: true, Keywords: "flach alle dateien unterordner rekursiv"),
                c => Tab(c).List is not { Kind: ListKind.Search }, ToggleFlatAsync,
                c => Tab(c).List is { Kind: ListKind.Search } ? L.T("Die flache Ansicht gilt für Ordner.") : null);
        }

        /// <summary>
        /// <c>view.flat</c> (Strg+B / Cmd+B): auf einem Ordner-Tab alle Dateien darunter als Listen-Tab „Flach: …“ (<see cref="FlatSource"/>,
        /// Regeln wie der Index: versteckte und Systemordner nach <see cref="SearchSettings.SkipHidden"/>, Links und Junctions nie verfolgt); auf
        /// einem flachen Listen-Tab zurück in den Ordner, der Cursor auf dem Ordner, der die aktuelle Datei enthält (bzw. auf ihr). Im
        /// Suchergebnis nicht verfügbar. Das Einlesen läuft im Hintergrund; die Aufgabe endet, wenn die Liste fertig, abgebrochen oder gescheitert
        /// ist.
        /// </summary>
        static Task ToggleFlatAsync(CommandContext c)
        {
            PanelTab tab = Tab(c);
            if (tab.List is ZipSource zip) return ZipCommands.ToggleFlatAsync(c, zip);   // im zip: alle Einträge darunter bzw. zurück
            if (tab.List is { Kind: ListKind.Flat }) return tab.LeaveListAsync(CommandSelection.CurrentPath(c));
            if (tab.IsList) return Task.CompletedTask;
            // Ausschlüsse der Suchorte gelten nur für den Index: die flache Ansicht zeigt alle Dateien unter dem Ordner
            // von Hand bearbeitete Einstellungen ohne Gruppe „Suche“ ("Search": null): es gelten die Vorgaben
            var rules = new WalkRules((c.Services.Settings.Search ?? new SearchSettings()).SkipHidden, Array.Empty<string>());
            // liegt der Ordner in einem vollständigen Suchort, kommt die Liste zuerst aus dem Index (F1: der Index, wie er beim Lauf gerade ist)
            return tab.ShowListAsync(new FlatSource(c.Platform.Fs, tab.Path, rules, () => c.Services.Index));
        }

        /// <summary>
        /// Grund ohne Eintrag unter dem Cursor (leere Liste oder ".."); sonst null (Vorgabetext). Ansehen und Bearbeiten wirken nur auf die
        /// Cursorzeile, darum ohne Hinweis aufs Markieren (<see cref="CommandRegistry.NoEntry"/>).
        /// </summary>
        static Func<CommandContext, string?> NoEntry(string name)
            => c => Tab(c).View.Current is null or { IsParent: true } ? CommandRegistry.NoEntry(name) : null;

        /// <summary>Schaltet die Schnellansicht ein oder aus; gezeigt wird sie von der Oberfläche (<see cref="Workspace.QuickView"/>).</summary>
        static Task ToggleQuick(CommandContext c)
        {
            c.Ws.QuickView = !c.Ws.QuickView;
            return Task.CompletedTask;
        }

        /// <summary>Ein Eintrag unter dem Cursor, nicht "..". Auch ein Ordner: dann gibt es einen Hinweis statt nichts.</summary>
        static bool CanView(CommandContext c) => Tab(c).View.Current is { IsParent: false };

        static async Task ViewAsync(CommandContext c, bool builtin)
        {
            PanelTab tab = Tab(c);
            if (tab.View.Current is not { IsParent: false } current) return;
            if (current.Entry.IsDir)
            {
                c.Ui.Notify(L.T("Ordner lassen sich nicht ansehen."));
                return;
            }
            // im zip: entpackt in den Temp-Ordner, immer der eingebaute Betrachter (nichts startet aus dem Temp-Ordner, Festlegung 4)
            if (tab.List is ZipSource zip)
            {
                string virtualPath = tab.PathOf(current);
                if (zip.NodeOf(virtualPath) is { } node) await ZipCommands.ViewAsync(c, zip, node, virtualPath);
                return;
            }
            // in einer Liste: jeder Eintrag mit seinem eigenen Ordner (auch als Arbeitsordner des externen Programms)
            string path = tab.PathOf(current), dir = FsPath.Parent(path) ?? tab.Path;
            // S4-R31: im Suchergebnis immer der eingebaute Betrachter (mit Suchbegriff und Dokumenttext) – Betrachterregeln gelten nur außerhalb
            if (!builtin && tab.List is not SearchSource && c.Services.Settings.Tools.ViewerFor(current.Entry.Name) is { } rule)
            {
                await StartAsync(c, rule, path, dir);
                return;
            }
            var files = new List<string>();
            int index = 0;
            foreach (FileItem item in tab.View.Visible)
            {
                if (item.IsParent || item.Entry.IsDir) continue;
                if (ReferenceEquals(item, current)) index = files.Count;
                files.Add(tab.PathOf(item));
            }
            // im Suchergebnis (Konzept 5.3): mit dem Suchbegriff und dem Dokumenttext aus Index bzw. Leseprozess
            ViewerOptions? options = tab.List is SearchSource search ? SearchCommands.ViewerOptionsFor(c, search) : null;
            await c.Ui.OpenViewerAsync(files, index, options);
        }

        static async Task EditAsync(CommandContext c)
        {
            if (CurrentFile(c) is not { } path) return;
            string name = FsPath.Name(path);
            if (c.Services.Settings.Tools.EditorFor(name) is { } rule)
            {
                await StartAsync(c, rule, path, FsPath.Parent(path) ?? Tab(c).Path);
                return;
            }
            IShell shell = c.Platform.Shell;
            try
            {
                if (await Task.Run(() => shell.EditWithDefault(path))) return;
                // der Typ kennt kein „Bearbeiten“: eine ausführbare Datei zu „öffnen“ hieße, sie zu starten (R40) – was gefährlich ist, sagt die
                // Shell (Liste des Kerns und des Systems; das System fragt die Registry, daher nicht auf dem UI-Thread)
                if (await Task.Run(() => shell.IsDangerousType(path)))
                {
                    c.Ui.Notify(L.T("Für diesen Dateityp ist kein Bearbeiten-Programm eingerichtet."));
                    return;
                }
                await Task.Run(() => shell.OpenWithDefault(path));   // z. B. PDF: mit dem Standardprogramm statt einer Fehlermeldung
            }
            catch (Exception e) when (JobErrors.Classify(e, path) is { } fe)
            {
                c.Ui.Notify(L.F("{0} lässt sich nicht bearbeiten: {1}", name, fe.Message), error: true);
            }
        }

        /// <summary>
        /// Ausführbare oder aktive Dateitypen (Ruling R40, gehärtet in Task 6a): „Öffnen“ startet sie (Programme, Installationspakete,
        /// Skripte, Verknüpfungen, Registrierungsdateien, Konsolen …), auch die Typen von macOS (Programmpakete, Installer, Abbilder, Skripte,
        /// Automator-Abläufe). Für sie fällt F4 nie auf „Öffnen“ zurück. Groß-/Kleinschreibung zählt nicht. Die Shell der Plattform ergänzt,
        /// was das System selbst für gefährlich hält (<see cref="IShell.IsDangerousType"/>).
        /// </summary>
        static readonly HashSet<string> ActiveTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            @"exe", @"msi", @"msp", @"com", @"scr", @"pif", @"bat", @"cmd", @"ps1", @"psm1", @"vbs", @"vbe", @"js", @"jse", @"wsf", @"wsh",
            @"ws", @"hta", @"cpl", @"msc", @"lnk", @"url", @"appref-ms", @"application", @"reg", @"jar", @"gadget", @"chm", @"diagcab",
            @"settingcontent-ms", @"appx", @"appxbundle", @"msix", @"msixbundle", @"py", @"pyw", @"pyz", @"pyzw", @"pyc", @"sh",
            // macOS
            @"app", @"command", @"pkg", @"dmg", @"tool", @"workflow",
        };

        /// <summary>Gehört der Name zu einem ausführbaren bzw. aktiven Typ der Liste? Es zählt die Endung nach <see cref="TypeExtension"/>.</summary>
        public static bool IsActiveType(string name)
        {
            string extension = TypeExtension(name);
            return extension.Length > 1 && ActiveTypes.Contains(extension.Substring(1));
        }

        /// <summary>
        /// Die Endung, nach der das System den Typ wählt (mit Punkt, sonst leer): der Teil ab dem letzten Punkt – auch bei einem Namen, der
        /// mit dem Punkt beginnt („.bat“) –, Punkte und Leerzeichen am Ende zählen nicht („a.exe.“ ist .exe).
        /// </summary>
        public static string TypeExtension(string name)
        {
            string n = FsPath.Name(name).TrimEnd('.', ' ');
            int dot = n.LastIndexOf('.');
            return dot >= 0 ? n.Substring(dot) : "";
        }

        /// <summary>Externes Programm der Regel für <paramref name="path"/>, im Ordner des Panels; scheitert der Start, eine Fehlermeldung.</summary>
        static async Task StartAsync(CommandContext c, ToolRule rule, string path, string dir)
        {
            IShell shell = c.Platform.Shell;
            string program = rule.Program, arguments = rule.Arguments;
            try
            {
                await Task.Run(() => shell.OpenWith(program, arguments, path, dir));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // bewusst jede Ausnahme: fehlendes Programm, falscher Pfad, kein Zugriff – der Nutzer soll den Grund lesen
                c.Ui.Notify(L.F("{0} ließ sich nicht starten: {1}", program, e.Message), error: true);
            }
        }

        /// <summary>Vollständiger Pfad der Datei unter dem Cursor (in einer Liste in ihrem eigenen Ordner); null bei Ordner, "..", leerer Liste.</summary>
        static string? CurrentFile(CommandContext c)
            => Tab(c).View.Current is { IsParent: false, Entry.IsDir: false } ? CommandSelection.CurrentPath(c) : null;

        static PanelTab Tab(CommandContext c) => c.Ws.Active.Active;
    }
}
