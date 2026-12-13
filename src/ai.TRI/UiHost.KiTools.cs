using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Dialogs;

namespace Aitri
{
    /// <summary>
    /// Oberfläche, Teil KI-Werkzeuge von Stand 4.1 (Konzept 5.7a): Zusammenfassen, Ordner aufräumen, Fehler erklären – gestartet über die
    /// Befehle aus <see cref="KiCommands"/>. Gesendet wird nur über <see cref="KiUi.SendAsync"/> (Rückfrage, Wartehinweis, Meldungen);
    /// Dateien, Ordner und Dokumente werden nur im Hintergrund gelesen.
    /// </summary>
    public sealed partial class UiHost
    {
        bool _kiToolRunning;   // ein KI-Werkzeug läuft (UI-Thread): ein zweiter Aufruf, solange es liest oder wartet, tut nichts

        /// <summary>Führt ein KI-Werkzeug aus (UI-Thread); Datei- und Netzzugriffe nur im Hintergrund.</summary>
        public Task RunKiToolAsync(KiTool tool) => tool switch
        {
            KiTool.Summarize => SummarizeAsync(),
            KiTool.Organize => OrganizeAsync(),
            KiTool.ExplainError => ExplainLastErrorAsync(),
            _ => throw new ArgumentOutOfRangeException(nameof(tool)),
        };

        // Platzhalter: Fehler erklären (Task 6)
        Task ExplainLastErrorAsync() => throw new NotImplementedException(@"ki.explainError");

        // ---- Ordner aufräumen ----

        /// <summary>
        /// Strg+Umschalt+O: die markierten Dateien des aktiven Panels, sonst alle Dateien direkt im Ordner (<see cref="KiCommands.OrganizeItems"/>,
        /// mindestens 2, höchstens <see cref="FolderOrganizer.MaxFiles"/>). <see cref="OrganizeStartDialog"/> → im Hintergrund die Namen der
        /// Unterordner → <see cref="KiUi.SendAsync"/> (Rückfrage, Wartehinweis) → <see cref="FolderOrganizer.Parse"/> → im Hintergrund
        /// <see cref="ExistingNames.ReadAsync"/> für die genannten Zielordner und erneut <see cref="FolderOrganizer.Check"/> →
        /// <see cref="OrganizePreviewDialog"/> → ein <see cref="OrganizeJob"/> in die Warteschlange (eine Rückgängig-Aktion). Vor „Ausführen“ in der
        /// Vorschau ändert sich nichts; gesendet werden nur Namen, Größe, Datum und die Namen der Unterordner.
        /// </summary>
        async Task OrganizeAsync()
        {
            if (_kiToolRunning) return;
            _kiToolRunning = true;
            try
            {
                await OrganizeCoreAsync();
            }
            finally
            {
                _kiToolRunning = false;
            }
        }

        async Task OrganizeCoreAsync()
        {
            if (_rt.Services.Ki is null)
            {
                Notify(new KiBlockedException(KiGateResult.NotConfigured).Message, error: true);
                return;
            }
            if (_rt.Services.Queue is not { } queue) return;
            PanelTab tab = _rt.Ws.Active.Active;
            string root = tab.Path;
            IReadOnlyList<FileItem> files = KiCommands.OrganizeItems(tab.View);
            if (files.Count < 2)
            {
                Notify(L.T("Ordner aufräumen braucht mindestens zwei Dateien."), error: true);
                return;
            }
            if (files.Count > FolderOrganizer.MaxFiles)
            {
                Notify(L.T("Höchstens 300 Dateien auf einmal – bitte einen Teil markieren."), error: true);
                return;
            }
            // Größe und Zeit aus der Ansicht: der Auftrag prüft vor jeder Datei, dass sie seitdem gleich blieb
            var items = new List<OrganizeItem>(files.Count);
            foreach (FileItem f in files) items.Add(new OrganizeItem(f.Entry.Name, f.Entry.Size, f.Entry.ModifiedUtc));

            // 1. Auftrag beschreiben
            string folderName = DisplayText.Visible(FsPath.Name(root));
            if (await _window.ShowOverlayAsync(new OrganizeStartDialog(items.Count, folderName)) is not OrganizeStart start) return;

            IFileSystem fs = _rt.Platform.Fs;
            OrganizeProposal proposal;
            ExistingNames existing;
            try
            {
                // 2. Namen der vorhandenen Unterordner (eine Ebene, ohne versteckte, Systemeinträge und Verknüpfungen), im Hintergrund
                List<string> subfolders = await RunCancelableAsync(L.T("Lese den Ordner …"), ct => Task.Run(() => fs.Enumerate(root, ct)
                    .Where(e => e.IsDir && !e.IsLink && !e.IsHidden && !e.IsSystem).Select(e => e.Name).ToList(), ct));
                KiRequest request = FolderOrganizer.BuildRequest(items, subfolders, start.By, start.FreeText, start.AllowRename);

                // 3. Senden (Rückfrage und Meldungen über KiUi)
                KiResult? res = await RunCancelableAsync(L.T("Warte auf die KI …"), ct => Ki.SendAsync(request, ct));
                if (res?.Json is not { } json) return;   // Meldung kam schon von KiUi, oder abgelehnt bzw. abgebrochen

                // 4. Streng prüfen; dann lesen, was an den Zielen liegt, und mit diesem Wissen erneut prüfen
                OrganizeProposal? parsed = FolderOrganizer.Parse(json, items, start.AllowRename, fs, out string? problem, ExistingNames.Empty);
                if (parsed == null)
                {
                    Notify(problem!, error: true);
                    return;
                }
                proposal = parsed;
                List<string> targets = proposal.Rows.Select(r => r.Folder).Where(f => f.Length > 0).ToList();
                existing = await RunCancelableAsync(L.T("Lese den Ordner …"), ct => ExistingNames.ReadAsync(fs, root, targets, ct));
                FolderOrganizer.Check(proposal.Rows, start.AllowRename, fs, existing);
            }
            catch (OperationCanceledException)
            {
                return;   // selbst abgebrochen: keine Meldung
            }
            catch (ArgumentException e)
            {
                Notify(e.Message, error: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Notify(e is FsException ? DisplayText.Visible(e.Message) : L.F("Der Ordner konnte nicht gelesen werden: {0}", e.GetType().Name), error: true);
                return;
            }
            if (proposal.Rows.All(r => r.State == OrganizeState.Unchanged))
            {
                Notify(L.T("Die KI hat keine Änderung vorgeschlagen."));
                return;
            }

            // 5. Vorschau – sie ist die Bestätigung; Esc: nichts geändert
            var preview = new OrganizePreviewDialog(proposal, start.AllowRename, fs, existing,
                (folders, ct) => ExistingNames.ReadAsync(fs, root, folders, ct));
            if (await _window.ShowOverlayAsync(preview) is not IReadOnlyList<OrganizeRow> rows) return;

            // 6. Ein Auftrag, eine Rückgängig-Aktion
            OrganizeJob job;
            try
            {
                job = new OrganizeJob(_rt.Platform, root, rows, _rt.Services.Undo);
            }
            catch (ArgumentException e)
            {
                Notify(e.Message, error: true);
                return;
            }
            queue.Enqueue(job);
            Notify(KeyDisplay.First(_window.Keys, @"undo.last") is { } undoKey
                ? L.F("Ordner aufräumen läuft – {0} nimmt alles zurück.", undoKey)
                : L.T("Ordner aufräumen läuft – „Rückgängig“ nimmt alles zurück."));
        }

        // ---- Zusammenfassen ----

        /// <summary>
        /// Strg+Umschalt+Q: fasst den Eintrag unter dem Cursor des aktiven Panels zusammen (bei offener Schnellansicht ist das die gezeigte
        /// Datei). Eine Datei: Text im Hintergrund aus dem abgeschotteten Leseprozess (höchstens <see cref="Summarizer.MaxPages"/> Seiten und
        /// <see cref="IDocumentReader.DefaultMaxChars"/> Zeichen, nie Bilder); ein Ordner: die Liste aus <see cref="FolderListing"/>. Dann
        /// <see cref="KiUi.SendAsync"/> (Rückfrage, Wartehinweis, Esc bricht ab); die geprüfte Antwort steht als Text im
        /// <see cref="KiTextDialog"/>. Ändert nie etwas; ohne Text oder bei einem Fehler eine Meldung und nichts gesendet.
        /// </summary>
        async Task SummarizeAsync()
        {
            if (_kiToolRunning) return;
            _kiToolRunning = true;
            try
            {
                await SummarizeCoreAsync();
            }
            finally
            {
                _kiToolRunning = false;
            }
        }

        async Task SummarizeCoreAsync()
        {
            if (_rt.Services.Ki is not { } ki)
            {
                Notify(new KiBlockedException(KiGateResult.NotConfigured).Message, error: true);
                return;
            }
            PanelTab tab = _rt.Ws.Active.Active;
            if (tab.View.Current is not { IsParent: false } cur)
            {
                Notify(CommandRegistry.NoEntry(@"Zusammenfassen (KI)"), error: true);
                return;
            }
            string name = cur.Entry.Name;
            string path = FsPath.Combine(tab.Path, name);
            bool isDir = cur.Entry.IsDir;

            // 1. Lesen (Hintergrund, mit Wartehinweis und Abbrechen)
            KiRequest request;
            bool truncated;
            try
            {
                if (isDir)
                {
                    IFileSystem fs = _rt.Platform.Fs;
                    (IReadOnlyList<FolderListEntry> entries, bool cut) =
                        await RunCancelableAsync(L.T("Lese den Ordner …"), ct => FolderListing.CollectAsync(fs, path, ct));
                    if (entries.Count == 0)
                    {
                        Notify(L.T("Der Ordner ist leer."), error: true);
                        return;
                    }
                    request = Summarizer.BuildFolderRequest(name, entries, cut);
                    truncated = cut;
                }
                else
                {
                    if (_rt.Services.Documents is not { } documents)
                    {
                        Notify(L.T("Dokumente lassen sich hier nicht lesen."), error: true);
                        return;
                    }
                    DocumentContent doc = await RunCancelableAsync(L.T("Lese die Datei …"),
                        ct => Task.Run(() => documents.ReadAsync(path, Summarizer.MaxPages, IDocumentReader.DefaultMaxChars, false, ct), ct));
                    request = Summarizer.BuildFileRequest(name, doc);   // ohne Text (Scan) oder fast ohne: ArgumentException
                    truncated = Summarizer.IsTruncated(doc);
                }
            }
            catch (OperationCanceledException)
            {
                return;   // selbst abgebrochen: keine Meldung
            }
            catch (ArgumentException e)
            {
                Notify(e.Message, error: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // FsException trägt eine übersetzte Meldung; andere Lesefehler eines Dokuments nennen nur ihre Art
                Notify(e is FsException ? DisplayText.Visible(e.Message) : L.F("Die Datei konnte nicht gelesen werden: {0}", e.GetType().Name), error: true);
                return;
            }

            // 2. Was gesendet wird, für die Fußzeile (liest Zustimmungs- und Schlüsseldateien: im Hintergrund), dann senden
            string describe = await Task.Run(() => ki.DescribeSend(request.Feature, request.Sends));
            KiResult? res;
            try
            {
                res = await RunCancelableAsync(L.T("Warte auf die KI …"), ct => Ki.SendAsync(request, ct));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (res?.Json is not { } json) return;   // Meldung kam schon von KiUi, oder selbst abgebrochen

            // 3. Prüfen und als Text zeigen
            KiSummary? summary = Summarizer.Parse(json, truncated, out string? problem);
            if (summary == null)
            {
                Notify(problem!, error: true);
                return;
            }
            // Name und Fußzeile ohne Format- und Richtungszeichen (U+202E u. a.): nichts erscheint verdreht oder versteckt
            string shownName = DisplayText.Visible(name);
            string heading = isDir ? L.F("Überblick: {0}", shownName) : L.F("Zusammenfassung: {0}", shownName);
            string? note = !summary.Truncated ? null
                : isDir ? L.T("Gekürzt: nur ein Teil der Einträge wurde gesendet.")
                : L.T("Gekürzt: nur der Anfang wurde gesendet.");
            var dialog = new KiTextDialog(heading, summary.Text, summary.Points, note, L.F("Gesendet: {0}", DisplayText.Visible(describe)))
            {
                CopyAction = CopyKiTextAsync,
            };
            await _window.ShowOverlayAsync(dialog);
        }

        /// <summary>„Kopieren“ im <see cref="KiTextDialog"/>: Text in die Zwischenablage, dann die Meldung; ist sie nicht erreichbar, eine Fehlermeldung.</summary>
        async Task CopyKiTextAsync(string text)
        {
            try
            {
                await CopyTextAsync(text);
                Notify(L.T("In die Zwischenablage kopiert."));
            }
            catch (InvalidOperationException e)
            {
                Notify(e.Message, error: true);
            }
            catch (Exception e)
            {
                // bewusst jede Ausnahme der Zwischenablage (gesperrt, nicht erreichbar): eine Meldung, nie ein Absturz
                System.Diagnostics.Trace.TraceWarning(@"Zwischenablage: " + e.GetType().Name);
                Notify(L.T("Die Zwischenablage ist nicht erreichbar."), error: true);
            }
        }
    }
}
