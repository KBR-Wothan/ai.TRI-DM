using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Die Dateibefehle des Stands 1 (Kopieren, Verschieben, Löschen, Anlegen, Umbenennen, Öffnen), die Befehle der Warteschlange und
    /// das Ausführen der Befehlszeile. Tasten: <see cref="KeyMapTemplates"/>. Befehle laufen auf dem UI-Thread; was das Dateisystem anfasst
    /// (Anlegen, Zählen vor dem Löschen, Papierkorb-Prüfung, Öffnen mit dem Standardprogramm), läuft über Task.Run, Kopieren/Verschieben/Löschen
    /// als Auftrag der Warteschlange.
    /// </summary>
    public static class FileCommands
    {
        const string FilesCat = "Dateien";
        const string QueueCat = "Aufträge";
        const string CmdLineCat = "Befehlszeile";

        public static void Register(CommandRegistry r)
        {
            // Kopieren und Verschieben brauchen einen Ordner im anderen Panel: zeigt es eine Liste, nennt der Grund das (vor „nichts gewählt“);
            // ein zip ist nur lesbar – weder Ziel noch (beim Verschieben) Quelle, und Kopieren aus ihm ist Entpacken
            Add(r, "file.copy", "Kopieren", FilesCat, c => CanQueueSelection(c) && TransferWhyNot(c, move: false) == null, c => TransferAsync(c, move: false),
                modifies: true, nothingSelected: NoSelection, keywords: "duplizieren kopie", whyNot: c => TransferWhyNot(c, move: false), mcp: true);
            Add(r, "file.move", "Verschieben", FilesCat, c => CanQueueSelection(c) && TransferWhyNot(c, move: true) == null, c => TransferAsync(c, move: true),
                modifies: true, nothingSelected: NoSelection, keywords: "ausschneiden bewegen", whyNot: c => TransferWhyNot(c, move: true), mcp: true);
            Add(r, "file.delete", "In den Papierkorb", FilesCat, c => CanQueueSelection(c) && NotInZip(c), c => DeleteAsync(c, permanent: false), modifies: true,
                nothingSelected: NoSelection, keywords: "löschen entfernen wegwerfen papierkorb", whyNot: ZipReadOnly, mcp: true);
            Add(r, "file.deletePermanent", "Endgültig löschen", FilesCat, c => CanQueueSelection(c) && NotInZip(c), c => DeleteAsync(c, permanent: true),
                modifies: true, nothingSelected: NoSelection, keywords: "löschen entfernen endgültig vernichten", dangerous: true, whyNot: ZipReadOnly);
            // Zwischenablage wie im Explorer (Strg+X/C/V): mit dem Explorer austauschbar, Einfügen in den Ordner des aktiven Tabs. Ein zip ist nur
            // lesbar: nichts ausschneiden, nichts hineinfügen; aus ihm kopiert man durch Entpacken (der Grund nennt die Taste)
            Add(r, "clip.cut", "Ausschneiden", FilesCat, c => CanClip(c) && NotInZip(c), c => ToClipboardAsync(c, cut: true), nothingSelected: NoSelection,
                keywords: "zwischenablage verschieben", whyNot: ZipReadOnly);
            Add(r, "clip.copy", "In die Zwischenablage kopieren", FilesCat, c => CanClip(c) && NotInZip(c), c => ToClipboardAsync(c, cut: false),
                nothingSelected: NoSelection, keywords: "zwischenablage kopieren", whyNot: CommandSelection.ZipCopyOutReason);
            Add(r, "clip.paste", "Einfügen", FilesCat, c => HasFolder(c) && c.Services.Queue != null, PasteAsync, modifies: true,
                keywords: "zwischenablage einfügen", whyNot: c => ZipReadOnly(c) ?? CommandSelection.NoFolderReason(c));
            // in einer Liste (Suchergebnis, flache Ansicht, zip) gibt es keinen Ordner, in dem etwas entstehen könnte
            Add(r, "file.mkdir", "Neuer Ordner", FilesCat, HasFolder, c => CreateAsync(c, L.T("Neuer Ordner"), FileOps.CreateFolder), modifies: true,
                keywords: "ordner anlegen erstellen verzeichnis", whyNot: c => ZipReadOnly(c) ?? CommandSelection.NoFolderReason(c), mcp: true);
            Add(r, "file.newFile", "Neue Datei", FilesCat, HasFolder, c => CreateAsync(c, L.T("Neue Datei"), FileOps.CreateFile), modifies: true,
                keywords: "datei anlegen erstellen", whyNot: c => ZipReadOnly(c) ?? CommandSelection.NoFolderReason(c));
            // Umbenennen und Öffnen nehmen nur die Zeile unter dem Cursor: der Grund verweist nicht aufs Markieren (CommandRegistry.NoEntry)
            // wie im Explorer: sind mehrere markiert, benennt F2 sie gemeinsam um (Mehrfach-Umbenennen)
            r.Add(new CommandDef("file.rename", "Umbenennen", FilesCat, ModifiesFiles: true, McpExposed: true, Keywords: "name ändern"),
                c => CommandSelection.CurrentPath(c) != null && NotInZip(c),
                c => SeveralMarked(c) ? MultiRenameAsync(c) : c.Ui.BeginInlineRenameAsync(CommandSelection.CurrentPath(c)!), c => ZipReadOnly(c) ?? CommandRegistry.NoEntry("Umbenennen"));
            Add(r, "file.multiRename", "Mehrfach-Umbenennen", FilesCat, c => c.Services.Queue != null && NotInZip(c), MultiRenameAsync, modifies: true,
                whyNot: ZipReadOnly);
            // im zip startet nichts aus dem Temp-Ordner (Festlegung 4): Ansehen ja, Öffnen erst nach dem Entpacken
            r.Add(new CommandDef("file.openDefault", "Mit Standardprogramm öffnen", FilesCat), c => CurrentFile(c) != null && NotInZip(c), OpenDefaultAsync,
                c => !NotInZip(c) ? L.T("Dateien im zip lassen sich nur ansehen – zum Öffnen erst entpacken.")
                    : NoEntry(c) ? CommandRegistry.NoEntry("Mit Standardprogramm öffnen") : null);
            Add(r, "queue.pauseAll", "Alle anhalten", QueueCat, c => AnyJob(c, j => !j.PauseRequested), c => Sync(() => c.Services.Queue!.Pause(null)));
            Add(r, "queue.resumeAll", "Alle fortsetzen", QueueCat, c => AnyJob(c, j => j.PauseRequested), c => Sync(() => c.Services.Queue!.Resume(null)));
            Add(r, "queue.cancelAll", "Alle abbrechen", QueueCat, c => AnyJob(c, _ => true), c => Sync(() => c.Services.Queue!.Cancel(null)));
            // Nur für die Oberfläche: Enter in der Befehlszeile ruft RunCommandLine mit deren Text auf. Ohne Text (eigene Taste) nur Fokus dorthin.
            Add(r, "cmdline.run", "Befehl ausführen", CmdLineCat, Always, c => c.Ui.FocusCommandLineAsync(null), inPalette: false);
        }

        /// <summary>
        /// Enter in der Befehlszeile: führt den Text in einem Terminal im Ordner des aktiven Panels aus (<see cref="IShell.RunInTerminal"/>).
        /// False = nichts gestartet (leerer Text, oder Fehler – der ist dann über <see cref="IUiHost.Notify"/> gemeldet).
        /// </summary>
        public static bool RunCommandLine(CommandContext c, string text)
        {
            string command = text.Trim();
            if (command.Length == 0) return false;
            try
            {
                c.Platform.Shell.RunInTerminal(command, Tab(c).FolderPath, ShellCommands.TerminalOptionsOf(c, admin: false));   // im zip: der Ordner, in dem es liegt
                return true;
            }
            catch (Exception e) when (JobErrors.Classify(e, Tab(c).FolderPath) is { } fe)
            {
                c.Ui.Notify(fe.Message, error: true);
                return false;
            }
        }

        // ---- Zwischenablage ----

        /// <summary>Markierte (sonst der Eintrag unter dem Cursor) in die Zwischenablage; <paramref name="cut"/>: Einfügen verschiebt sie.</summary>
        static async Task ToClipboardAsync(CommandContext c, bool cut)
        {
            IReadOnlyList<string> paths = CommandSelection.Paths(c);
            if (paths.Count == 0) return;
            await c.Ui.SetFileClipboardAsync(paths, cut);
            c.Ui.Notify(cut
                ? (paths.Count == 1 ? L.T("1 Eintrag ausgeschnitten.") : L.F("{0} Einträge ausgeschnitten.", paths.Count))
                : (paths.Count == 1 ? L.T("1 Eintrag in die Zwischenablage kopiert.") : L.F("{0} Einträge in die Zwischenablage kopiert.", paths.Count)));
        }

        /// <summary>
        /// Strg+V: Dateien aus der Zwischenablage (auch aus dem Explorer) in den Ordner des aktiven Tabs – ohne Dialog, wie im Explorer, als
        /// Auftrag der Warteschlange mit den Vorgaben der Einstellungen. Ausgeschnittene werden verschoben, danach ist die Zwischenablage leer;
        /// liegen sie schon in diesem Ordner, bleibt alles, wie es ist. Kopien in den eigenen Ordner heißen „Name (2)“.
        /// </summary>
        static async Task PasteAsync(CommandContext c)
        {
            JobQueue? queue = c.Services.Queue;
            if (queue == null) return;
            FileClipboard? clip = await c.Ui.GetFileClipboardAsync();
            if (clip is not { Paths.Count: > 0 })
            {
                c.Ui.Notify(L.T("Die Zwischenablage enthält keine Dateien."));
                return;
            }
            var req = new CopyRequest(clip.Paths.ToList(), Tab(c).Path, c.Services.Settings.Copy.Clone(), clip.Cut, StartNow: false);
            if (req.Move && OpChecks.AlreadyInTarget(req, c.Platform.Fs.NameComparer) is { Count: > 0 } inPlace)
            {
                if (inPlace.Count == req.Sources.Count)
                {
                    c.Ui.Notify(L.T("Die ausgeschnittenen Einträge liegen schon in diesem Ordner."));
                    return;
                }
                req = req.Without(inPlace);
            }
            if (OpChecks.Validate(req, c.Platform.Fs) is { } invalid)
            {
                c.Ui.Notify(invalid, error: true);
                return;
            }
            queue.Enqueue(req.Move ? new MoveJob(c.Platform, req, c.Services.Undo) : new CopyJob(c.Platform, req, c.Services.Undo));
            if (req.Move) await c.Ui.ClearClipboardAsync();
        }

        static bool CanClip(CommandContext c) => CommandSelection.Items(c).Count > 0;

        /// <summary>Mehr als ein Eintrag markiert (nicht im Rechtsklickmenü, das nur die Zeile meint).</summary>
        static bool SeveralMarked(CommandContext c) => !c.CurrentOnly && c.Services.Queue != null && View(c).MarkedOrCurrent().Count > 1;

        // ---- Kopieren und Verschieben ----

        /// <summary>
        /// Markierte (sonst der Eintrag unter dem Cursor) in den Ordner des inaktiven Panels: Dialog mit Vorschlag, prüfen, dann als Auftrag
        /// hinten in die Warteschlange oder – wenn im Dialog gewählt – sofort parallel. Aus einem Listen-Tab (Konzept 5.1) bringt der Vorschlag
        /// je Quelle ihren Ordner relativ zum Ausgangsordner der Liste mit (<see cref="CopyRequest.TargetSubdirs"/>, ohne einen: direkt ins
        /// Ziel) und <see cref="CopyRequest.FromList"/>: der Dialog zeigt den Schalter „Ordnerstruktur beibehalten“ und gibt die Unterordner
        /// nur zurück, wenn er an ist – sonst flach, alles direkt in den Zielordner. Ebenso den Ausgangsordner der Liste
        /// (<see cref="CopyRequest.ListBaseDir"/>: Herkunft und Bezug relativer Ziele im Dialog).
        /// <para>
        /// Aus einer Liste fällt weg, was schon in seinem Zielordner liegt (<see cref="OpChecks.AlreadyInTarget"/>, S4-R14): Verschieben hätte
        /// nichts zu tun, Kopieren legte nur „Name (2)“ an. Die übrigen laufen wie gewohnt, eine Meldung nennt die Zahl der ausgelassenen.
        /// Liegen alle schon dort, kommt kein Auftrag, sondern „Quelle und Ziel sind derselbe Ordner“ mit dem (ersten) Eintrag. Aus einem
        /// Ordner-Tab bleibt alles wie bisher (Kopie in den eigenen Ordner: „Name (2)“).
        /// </para>
        /// <para>Kopieren aus einem zip-Tab ist Entpacken der markierten Einträge (<see cref="ArchiveCommands.ExtractFromZipAsync"/>).</para>
        /// </summary>
        static async Task TransferAsync(CommandContext c, bool move)
        {
            if (!move && Tab(c).List is ZipSource)
            {
                await ArchiveCommands.ExtractFromZipAsync(c);
                return;
            }
            JobQueue? queue = c.Services.Queue;
            PanelTab tab = Tab(c);
            IReadOnlyList<FileItem> items = CommandSelection.Items(c);
            var sources = items.Select(tab.PathOf).ToList();   // in einer Liste jeder mit seinem eigenen Ordner
            if (queue == null || sources.Count == 0) return;
            if (!await ConfirmPartialAsync(c)) return;
            List<string>? subdirs = tab.IsList ? items.Select(i => i.RelDir ?? "").ToList() : null;
            // eigene Kopie der Optionen: der Dialog darf sie ändern, ohne die Einstellungen zu ändern
            var proposal = new CopyRequest(sources, c.Ws.Inactive.Active.Path, c.Services.Settings.Copy.Clone(), move, StartNow: false,
                TargetSubdirs: subdirs, FromList: tab.IsList) { ListBaseDir = tab.List?.BaseDir, FromListKind = tab.List?.Kind };
            CopyRequest? req = await c.Ui.AskCopyAsync(proposal);
            if (req == null) return;
            int skipped = 0;
            if (req.FromList && OpChecks.AlreadyInTarget(req, c.Platform.Fs.NameComparer) is { Count: > 0 } inPlace)
            {
                if (inPlace.Count == req.Sources.Count)
                {
                    // nichts zu tun: welcher Eintrag (bei gleichen Namen in der Liste mit seinem Ordner)
                    string first = ShownName(tab, items, req.Sources[0], c.Platform.Fs.NameComparer);
                    c.Ui.Notify(inPlace.Count == 1
                        ? L.F("Quelle und Ziel sind derselbe Ordner: {0}", first)
                        : L.F("Quelle und Ziel sind derselbe Ordner: {0} und {1} weitere", first, inPlace.Count - 1), error: true);
                    return;
                }
                req = req.Without(inPlace);
                skipped = inPlace.Count;
            }
            string? invalid = OpChecks.Validate(req, c.Platform.Fs);
            if (invalid != null)
            {
                c.Ui.Notify(invalid, error: true);
                return;
            }
            Job job = req.Move ? new MoveJob(c.Platform, req, c.Services.Undo) : new CopyJob(c.Platform, req, c.Services.Undo);
            if (req.StartNow) queue.StartNow(job);
            else queue.Enqueue(job);
            if (skipped > 0)
                c.Ui.Notify(skipped == 1
                    ? L.T("1 Eintrag lag schon in seinem Zielordner und wurde ausgelassen.")
                    : L.F("{0} Einträge lagen schon in ihrem Zielordner und wurden ausgelassen.", skipped));
        }

        /// <summary>Wie die Rückfragen einen Eintrag nennen (<see cref="CommandSelection.DisplayNames"/>); ist der Pfad nicht unter den Einträgen, sein Name.</summary>
        static string ShownName(PanelTab tab, IReadOnlyList<FileItem> items, string path, StringComparer cmp)
        {
            IReadOnlyList<string> shown = CommandSelection.DisplayNames(tab, items);
            for (int i = 0; i < items.Count; i++)
                if (cmp.Equals(FsPath.Normalize(tab.PathOf(items[i])), FsPath.Normalize(path))) return shown[i];
            return FsPath.Name(path);
        }

        /// <summary>
        /// Ist die Liste des aktiven Panels unvollständig (<see cref="PanelTab.Partial"/>: Lesen abgebrochen oder gescheitert, nachdem schon
        /// Einträge angezeigt wurden), erfasst „alles markieren“ nicht alles: vor Kopieren, Verschieben und Löschen fragen, Standard ist
        /// Abbrechen. True = weitermachen (vollständige Liste oder „Trotzdem“).
        /// </summary>
        static Task<bool> ConfirmPartialAsync(CommandContext c)
        {
            if (!Tab(c).Partial) return Task.FromResult(true);
            return c.Ui.ConfirmAsync(Tab(c).IsList
                    ? L.T("Die Liste ist unvollständig – nicht alle Einträge wurden eingelesen. Trotzdem nur mit den angezeigten Einträgen fortfahren?")
                    : L.T("Die Liste ist unvollständig – nicht alle Einträge dieses Ordners wurden gelesen. Trotzdem nur mit den angezeigten Einträgen fortfahren?"),
                L.T("_Trotzdem"), L.T("Abbrechen"), yesIsDefault: false);
        }

        // ---- Löschen ----

        /// <summary>
        /// Papierkorb: Rückfrage nach <see cref="AppSettings.ConfirmRecycle"/>. Gibt es für Einträge keinen Papierkorb, wird immer gefragt
        /// (noRecycle, mit vollständiger Zählung genau dieser Einträge); nur nach Ja werden sie endgültig gelöscht, die übrigen kommen in den
        /// Papierkorb. Nein = gar nichts löschen. Endgültig: Rückfrage immer, mit vollständiger Zählung. Gezählt wird nie auf dem UI-Thread.
        /// </summary>
        static async Task DeleteAsync(CommandContext c, bool permanent)
        {
            JobQueue? queue = c.Services.Queue;
            IReadOnlyList<FileItem> items = CommandSelection.Items(c);
            if (queue == null || items.Count == 0) return;
            PanelTab tab = Tab(c);
            var paths = items.Select(tab.PathOf).ToList();   // in einer Liste jeder mit seinem eigenen Ordner
            // die Namen in der Rückfrage: bei gleichen Namen aus verschiedenen Ordnern mit dem Ordner (welche „Rechnung.pdf“?)
            IReadOnlyList<string> shown = CommandSelection.DisplayNames(tab, items);
            var shownOf = new Dictionary<string, string>(c.Platform.Fs.NameComparer);
            for (int i = 0; i < paths.Count; i++) shownOf.TryAdd(paths[i], shown[i]);
            DeleteSummary Named(DeleteSummary s, IReadOnlyList<string> of) => s with { Names = of.Select(p => shownOf[p]).ToList() };
            if (!await ConfirmPartialAsync(c)) return;
            IPlatform platform = c.Platform;
            if (permanent)
            {
                DeleteSummary all = await Task.Run(() => DeleteJob.Measure(platform.Fs, paths, CancellationToken.None));
                if (!await c.Ui.ConfirmDeleteAsync(Named(all, paths), permanent: true, noRecycle: false)) return;
                queue.Enqueue(new DeleteJob(platform, paths, permanent: true, c.Services.Undo));
                return;
            }
            bool[] canRecycle = await Task.Run(() => paths.Select(platform.Shell.CanRecycle).ToArray());
            var bin = paths.Where((_, i) => canRecycle[i]).ToList();
            var noBin = paths.Where((_, i) => !canRecycle[i]).ToList();
            if (noBin.Count > 0)
            {
                // ohne Papierkorb würde endgültig gelöscht: das nur nach ausdrücklicher Bestätigung
                DeleteSummary s = await Task.Run(() => DeleteJob.Measure(platform.Fs, noBin, CancellationToken.None));
                if (!await c.Ui.ConfirmDeleteAsync(Named(s, noBin), permanent: false, noRecycle: true)) return;
            }
            else if (c.Services.Settings.ConfirmRecycle && !await c.Ui.ConfirmDeleteAsync(Shallow(items, shown), permanent: false, noRecycle: false)) return;
            if (bin.Count > 0) queue.Enqueue(new DeleteJob(platform, bin, permanent: false, c.Services.Undo));
            if (noBin.Count > 0) queue.Enqueue(new DeleteJob(platform, noBin, permanent: true, c.Services.Undo));
        }

        /// <summary>
        /// Zusammenfassung nur der gewählten Einträge (aus der Ansicht, ohne Dateisystem): Ordner werden nicht durchgezählt; die Namen wie
        /// angezeigt (<see cref="CommandSelection.DisplayNames"/>).
        /// </summary>
        static DeleteSummary Shallow(IReadOnlyList<FileItem> items, IReadOnlyList<string> names)
            => new(items.Count(i => !i.Entry.IsDir), items.Count(i => i.Entry.IsDir), items.Where(i => !i.Entry.IsDir).Sum(i => i.Entry.Size),
                names.ToList());

        // ---- Anlegen ----

        /// <summary>
        /// Name abfragen, anlegen (nicht auf dem UI-Thread, aufgezeichnet im Rückgängig-Journal der Dienste), Fehler melden; sonst neu laden
        /// und den Cursor auf den neuen Eintrag setzen. Ließ sich das Journal nicht schreiben, ist der Eintrag trotzdem angelegt (Meldung).
        /// </summary>
        static async Task CreateAsync(CommandContext c, string title, Func<IFileSystem, string, string, UndoJournal?, Action<string>?, string?> create)
        {
            PanelTab tab = Tab(c);
            string dir = tab.Path;
            IFileSystem fs = c.Platform.Fs;
            UndoJournal? undo = c.Services.Undo;
            string? name = await c.Ui.AskNameAsync(title, "", n => FileOps.CheckName(fs, n));
            if (string.IsNullOrEmpty(name)) return;
            string? undoFailed = null;
            string? error = await Task.Run(() => create(fs, dir, name, undo, m => undoFailed = m));
            if (error != null)
            {
                c.Ui.Notify(error, error: true);
                return;
            }
            if (undoFailed != null) c.Ui.Notify(undoFailed, error: true);
            // die Ordnerüberwachung brächte den Eintrag eventuell erst etwas später: neu laden, dann auswählen
            if (tab.IsList || !fs.NameComparer.Equals(FsPath.Normalize(tab.Path), FsPath.Normalize(dir))) return;
            await tab.RefreshAsync();
            tab.View.TrySelect(name);
        }

        // ---- Mehrfach-Umbenennen ----

        /// <summary>
        /// Markierte (sonst der Eintrag unter dem Cursor, nie „..“) in Panelreihenfolge: Dialog mit Vorschau, danach ein
        /// <see cref="RenameJob"/> hinten in die Warteschlange (eine Rückgängig-Aktion für den ganzen Lauf). Ohne Einträge nur ein Hinweis.
        /// </summary>
        static async Task MultiRenameAsync(CommandContext c)
        {
            JobQueue? queue = c.Services.Queue;
            if (queue == null) return;
            IReadOnlyList<FileItem> items = CommandSelection.Items(c);
            if (items.Count == 0)
            {
                c.Ui.Notify(L.T("Nichts zum Umbenennen – erst Einträge markieren."));
                return;
            }
            PanelTab tab = Tab(c);
            // voller Pfad je Eintrag: in einer Liste kann jeder in einem anderen Ordner liegen (die Vorschau prüft je Ordner)
            var renameItems = items.Select(i => new RenameItem(tab.PathOf(i), i.Entry)).ToList();
            IReadOnlyList<RenameRow>? rows = await c.Ui.AskMultiRenameAsync(renameItems);
            if (rows == null) return;
            RenameJob job;
            try
            {
                job = new RenameJob(c.Platform, rows, c.Services.Undo);
            }
            catch (ArgumentException e)
            {
                c.Ui.Notify(e.Message, error: true);
                return;
            }
            queue.Enqueue(job);
        }

        // ---- Öffnen ----

        static Task OpenDefaultAsync(CommandContext c)
        {
            string? path = CurrentFile(c);
            return path != null ? OpenWithDefaultAsync(c, path) : Task.CompletedTask;
        }

        /// <summary>
        /// Datei mit dem Standardprogramm öffnen, nicht auf dem UI-Thread: ShellExecute kann bei einer Datei auf einem hängenden
        /// Netzlaufwerk bis zum Zeitlimit des Netzwerks blockieren, ebenso ein langsames Programm (DDE). Ein Fehler kommt als Meldung.
        /// </summary>
        internal static async Task OpenWithDefaultAsync(CommandContext c, string path)
        {
            IShell shell = c.Platform.Shell;
            try
            {
                await Task.Run(() => shell.OpenWithDefault(path));
            }
            catch (Exception e) when (JobErrors.Classify(e, path) is { } fe)
            {
                c.Ui.Notify(fe.Message, error: true);
            }
        }

        /// <summary>Vollständiger Pfad der Datei unter dem Cursor; null bei Ordner, "..", leerer Liste.</summary>
        static string? CurrentFile(CommandContext c)
            => View(c).Current is { IsParent: false, Entry.IsDir: false } ? CommandSelection.CurrentPath(c) : null;

        // ---- Hilfen ----

        /// <param name="nothingSelected">
        /// Für Auswahlbefehle: true = nicht verfügbar, weil nichts gewählt ist; dann nennt der Grund das
        /// (<see cref="CommandRegistry.NothingSelected"/>), sonst gilt der Vorgabetext.
        /// </param>
        /// <param name="whyNot">Eigener Grund (übersetzt; null = keiner); er kommt vor dem Grund „nichts gewählt“.</param>
        /// <param name="mcp">Für KI-Programme als Aktion eines Plans freigegeben (<see cref="CommandDef.McpExposed"/>; Konzept 5.6.5).</param>
        static void Add(CommandRegistry r, string id, string name, string category, Func<CommandContext, bool> canExecute,
            Func<CommandContext, Task> execute, bool modifies = false, bool inPalette = true, Func<CommandContext, bool>? nothingSelected = null,
            string keywords = "", bool dangerous = false, Func<CommandContext, string?>? whyNot = null, bool mcp = false)
        {
            var def = new CommandDef(id, name, category, ModifiesFiles: modifies, McpExposed: mcp, InPalette: inPalette, Keywords: keywords, Dangerous: dangerous);
            if (nothingSelected == null && whyNot == null) r.Add(def, canExecute, execute);
            else
                r.Add(def, canExecute, execute, c => whyNot?.Invoke(c)
                    ?? (nothingSelected != null && nothingSelected(c) ? CommandRegistry.NothingSelected(name, c.Services.Keys) : null));
        }

        static bool Always(CommandContext c) => true;

        /// <summary>Der aktive Tab zeigt einen Ordner (keine Liste): Neues kann darin entstehen.</summary>
        static bool HasFolder(CommandContext c) => !Tab(c).IsList;

        /// <summary>Es gibt eine Warteschlange und etwas zu tun (<see cref="CommandSelection"/>: Markierte oder die Cursorzeile, nicht "..").</summary>
        static bool CanQueueSelection(CommandContext c) => c.Services.Queue != null && CommandSelection.Items(c).Count > 0;

        /// <summary>
        /// Warum Kopieren bzw. Verschieben hier nicht gehen (null = gehen): ein zip ist weder Ziel noch beim Verschieben Quelle
        /// (<see cref="CommandSelection.ZipReadOnlyReason"/>), und das andere Panel braucht einen Ordner (<see cref="CommandSelection.NoTargetReason"/>).
        /// Kopieren aus einem zip ist Entpacken: dafür zählt nur das Ziel (<see cref="ArchiveCommands.TargetWhyNot"/>).
        /// </summary>
        static string? TransferWhyNot(CommandContext c, bool move)
            => !move && Tab(c).List is ZipSource ? ArchiveCommands.TargetWhyNot(c)
                : CommandSelection.ZipReadOnlyReason(c, target: true) ?? CommandSelection.NoTargetReason(c);

        /// <summary>Der aktive Tab zeigt kein zip-Archiv (das nur lesbar ist).</summary>
        static bool NotInZip(CommandContext c) => Tab(c).List is not ZipSource;

        /// <summary>Grund der ändernden Befehle im zip (<see cref="CommandSelection.ZipReadOnlyReason"/>).</summary>
        static string? ZipReadOnly(CommandContext c) => CommandSelection.ZipReadOnlyReason(c);

        /// <summary>Nichts gewählt (<see cref="CommandSelection"/>): weder Markierte noch ein Eintrag unter dem Cursor (leere Liste oder "..").</summary>
        static bool NoSelection(CommandContext c) => CommandSelection.Items(c).Count == 0;

        /// <summary>Kein Eintrag unter dem Cursor (leere Liste oder "..").</summary>
        static bool NoEntry(CommandContext c) => View(c).Current is null or { IsParent: true };

        static bool AnyJob(CommandContext c, Func<Job, bool> match)
            => c.Services.Queue is { } q && q.Jobs.Any(j => !j.IsFinished && match(j));

        static Task Sync(Action a)
        {
            a();
            return Task.CompletedTask;
        }

        static PanelTab Tab(CommandContext c) => c.Ws.Active.Active;

        static DirectoryView View(CommandContext c) => Tab(c).View;
    }
}
