using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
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
        bool _kiToolRunning;   // ein KI-Werkzeug läuft (UI-Thread): ein zweiter Aufruf, solange es liest oder wartet, meldet das (KiToolBusy)

        /// <summary>Führt ein KI-Werkzeug aus (UI-Thread); Datei- und Netzzugriffe nur im Hintergrund.</summary>
        public Task RunKiToolAsync(KiTool tool) => tool switch
        {
            KiTool.Summarize => SummarizeAsync(),
            KiTool.Organize => OrganizeAsync(),
            KiTool.ExplainError => ExplainLastErrorAsync(),
            _ => throw new ArgumentOutOfRangeException(nameof(tool)),
        };

        // ---- Fehler erklären ----

        /// <summary>
        /// Benutzerordner, der in jeder Anfrage von „Fehler erklären“ durch „~“ ersetzt wird (<see cref="ErrorExplainer.Anonymize"/>); Tests setzen
        /// einen erfundenen Pfad.
        /// </summary>
        internal string KiHome { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        /// <summary>
        /// Verdrahtet „Erklären (KI)“ (Fenster, UI-Thread): der Knopf an beendeten Auftragszeilen mit Problemen und im Fehlerdialog erscheint nur
        /// mit eingerichteter Funktion (<see cref="KiUi.IsAvailable"/>, aus dem Zwischenspeicher) und folgt deren Änderungen.
        /// </summary>
        internal void AttachExplain(Views.QueueBar bar, UiJobPrompt prompt)
        {
            bar.ExplainAvailable = () => Ki.IsAvailable(KiFeature.ExplainError);
            bar.ExplainRequested += job => _ = ExplainJobAsync(job);
            Ki.AvailabilityChanged += bar.RefreshExplain;
            prompt.Explain = (job, e) => Ki.IsAvailable(KiFeature.ExplainError) ? ct => ExplainErrorAsync(job, e, ct) : null;
        }

        /// <summary>Läuft schon eine KI-Funktion? Dann kommt die Meldung (nie ein stilles Nichtstun) und der Aufrufer bricht ab.</summary>
        bool KiToolBusy()
        {
            if (!_kiToolRunning) return false;
            Notify(L.T("Eine andere KI-Funktion läuft gerade."), error: true);
            return true;
        }

        /// <summary>Strg+Umschalt+E: erklärt die Fehler des jüngsten beendeten Auftrags mit Problemen (<see cref="KiCommands.LastJobWithIssues"/>).</summary>
        Task ExplainLastErrorAsync()
        {
            if (KiCommands.LastJobWithIssues(_rt.Services) is { } job) return ExplainJobAsync(job);
            Notify(L.T("Kein Auftrag mit Fehlern in der Warteschlange."), error: true);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Knopf „Erklären (KI)“ an einer Auftragszeile und <c>ki.explainError</c>: höchstens <see cref="ErrorExplainer.MaxItems"/> Probleme des
        /// Auftrags, anonymisiert (Benutzerordner → „~“), dazu im Hintergrund „Netzlaufwerk ja/nein“; <see cref="KiUi.SendAsync"/> (Rückfrage,
        /// Wartehinweis, Esc bricht ab); die geprüfte Antwort im <see cref="KiTextDialog"/> „Fehler erklärt: {Titel}“. Ändert nie etwas.
        /// </summary>
        async Task ExplainJobAsync(Job job)
        {
            if (KiToolBusy()) return;
            _kiToolRunning = true;
            try
            {
                await ExplainJobCoreAsync(job);
            }
            catch (Exception e)
            {
                // bewusst jede Ausnahme: der Knopf startet ohne Aufrufer, ein Fehler wird zur Meldung, nie zum Absturz
                System.Diagnostics.Trace.TraceError(@"Fehler erklären: " + e.GetType().Name);
                Notify(L.F("Die Erklärung ist fehlgeschlagen: {0}", e.GetType().Name), error: true);
            }
            finally
            {
                _kiToolRunning = false;
            }
        }

        async Task ExplainJobCoreAsync(Job job)
        {
            if (_rt.Services.Ki is not { } ki)
            {
                Notify(new KiBlockedException(KiGateResult.NotConfigured).Message, error: true);
                return;
            }
            List<ErrorReportItem> items = job.Issues.Select(i => new ErrorReportItem(i.Path, i.Message, null)).ToList();
            if (items.Count == 0)
            {
                Notify(L.T("Kein Auftrag mit Fehlern in der Warteschlange."), error: true);
                return;
            }
            string describe = await Task.Run(() => ki.DescribeSend(KiFeature.ExplainError, KiData.Error));
            KiResult? res;
            try
            {
                res = await RunCancelableAsync(L.T("Warte auf die KI …"), async ct =>
                {
                    KiRequest request = await BuildExplainRequestAsync(job.Title, items, ct);
                    return await Ki.SendAsync(request, ct);
                });
            }
            catch (OperationCanceledException)
            {
                return;   // selbst abgebrochen: keine Meldung
            }
            if (res?.Json is not { } json) return;   // Meldung kam schon von KiUi, oder abgelehnt bzw. abgebrochen

            KiExplanation? explanation = ErrorExplainer.Parse(json, out string? problem);
            if (explanation == null)
            {
                Notify(problem!, error: true);
                return;
            }
            var dialog = new KiTextDialog(L.F("Fehler erklärt: {0}", DisplayText.Visible(job.Title)),
                L.F("Ursache: {0}", explanation.Cause), [L.F("Lösung: {0}", explanation.Solution)], null,
                L.F("Gesendet: {0}", DisplayText.Visible(describe)))
            {
                CopyAction = CopyKiTextAsync,
            };
            await _window.ShowOverlayAsync(dialog);
        }

        /// <summary>
        /// Fehlerdialog eines Auftrags, „Erklären (KI)“: sendet diesen einen Fehler (anonymisiert) über <see cref="KiUi.SendAsync"/> und liefert
        /// die geprüfte Erklärung – oder null (abgelehnt, abgebrochen, Fehler; die Meldung kam dann schon). Der Auftrag wartet weiter; ohne eigenen
        /// Wartehinweis (den zeigt der Knopf im Dialog), <paramref name="ct"/> bricht ab.
        /// </summary>
        internal async Task<KiExplanation?> ExplainErrorAsync(Job job, ErrorInfo e, CancellationToken ct)
        {
            if (_rt.Services.Ki is null)
            {
                Notify(new KiBlockedException(KiGateResult.NotConfigured).Message, error: true);
                return null;
            }
            if (KiToolBusy()) return null;
            _kiToolRunning = true;
            try
            {
                KiRequest request = await BuildExplainRequestAsync(job.Title, [new ErrorReportItem(e.Path, e.Message, e.Error)], ct);
                KiResult? res = await Ki.SendAsync(request, ct);
                if (res?.Json is not { } json) return null;
                KiExplanation? explanation = ErrorExplainer.Parse(json, out string? problem);
                if (explanation == null) Notify(problem!, error: true);
                return explanation;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            finally
            {
                _kiToolRunning = false;
            }
        }

        /// <summary>Die Anfrage; ob ein Pfad auf einem Netzlaufwerk liegt, wird im Hintergrund ermittelt (im Zweifel: nein).</summary>
        async Task<KiRequest> BuildExplainRequestAsync(string title, IReadOnlyList<ErrorReportItem> items, CancellationToken ct)
        {
            IFileSystem fs = _rt.Platform.Fs;
            List<string> paths = items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).Take(ErrorExplainer.MaxItems).ToList();
            bool onNetwork = await Task.Run(() => paths.Any(p => IsNetworkSafe(fs, p)), ct);
            return ErrorExplainer.BuildRequest(title, items, onNetwork, KiHome);
        }

        static bool IsNetworkSafe(IFileSystem fs, string path)
        {
            try { return fs.IsNetwork(path); }
            catch (Exception e)
            {
                // bewusst jede Ausnahme (Pfad ungültig, Laufwerk weg): dann gilt er nicht als Netzlaufwerk
                System.Diagnostics.Trace.TraceWarning(@"IsNetwork: " + e.GetType().Name);
                return false;
            }
        }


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
            if (KiToolBusy()) return;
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
            if (tab.IsList)
            {
                // ein Listen-Tab hat keinen Ordner, seine Zeilen liegen in verschiedenen Ordnern (der Befehl ist dort nicht verfügbar)
                Notify(L.T("Ordner aufräumen geht nur in einem Ordner."), error: true);
                return;
            }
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
            if (KiToolBusy()) return;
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
            if (tab.List is ZipSource)
            {
                // virtuelle Pfade im zip gibt es auf dem Datenträger nicht – nie mit ihnen lesen
                Notify(KiCommands.ZipReason, error: true);
                return;
            }
            if (tab.View.Current is not { IsParent: false } cur)
            {
                Notify(CommandRegistry.NoEntry(@"Zusammenfassen (KI)"), error: true);
                return;
            }
            string name = cur.Entry.Name;
            // der Pfad kommt vom Eintrag: in einem Listen-Tab (Suchergebnis, flache Ansicht) hat jede Zeile ihren eigenen Ordner
            string path = tab.PathOf(cur);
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
