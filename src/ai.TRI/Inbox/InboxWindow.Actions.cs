using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Avalonia.Input;

namespace Aitri.Inbox
{
    /// <summary>
    /// Belegeingang-Fenster, Teil Tasten und Aktionen der Vorschlagsliste: Tasten, Ankreuzen, PDF ansehen, Freigeben, Neu vorschlagen, Im Transfer
    /// lassen, Papierkorb, Jetzt abarbeiten, Job-Fenster (Name und Ziel von Hand: InboxWindow.Edit.cs). Wo nichts angekreuzt ist, wirken
    /// Freigeben, Neu vorschlagen, Im Transfer lassen und Papierkorb auf die gewählte Zeile.
    /// </summary>
    public partial class InboxWindow
    {
        const int MaxNamesInQuestion = 5;

        bool _approving;   // eine Freigabe wird gerade zusammengestellt (bis sie in der Warteschlange steht)
        HashSet<string> _inFlight = new(StringComparer.OrdinalIgnoreCase);   // Zeilen (Key), deren Ablage in der Warteschlange wartet oder läuft

        // ---- Tasten ----

        void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Handled) return;
            KeyModifiers m = e.KeyModifiers;
            bool none = m == KeyModifiers.None, ctrl = m == KeyModifiers.Control;
            if (NameBox.IsKeyboardFocusWithin)
            {
                // im Namensfeld: Eingabe übernimmt, Esc verwirft – solange keine Vorschlagsliste aufgeklappt ist (die gehört dem Feld)
                if (none && e.Key == Key.Enter && !NameBox.IsDropDownOpen) Handle(e, CommitNameAsync);
                else if (none && e.Key == Key.Escape && !NameBox.IsDropDownOpen) Handle(e, CancelEdit);
                else if (ctrl && e.Key == Key.O) Handle(e, () => PickFolderAsync(fromNameBox: true));
                return;
            }
            if (none && e.Key == Key.Escape)
            {
                if (JobBox.IsDropDownOpen) return;   // die aufgeklappte Job-Auswahl schließt Esc selbst, nicht das Fenster
                e.Handled = true;
                Close();
                return;
            }
            if (none && e.Key == Key.F9) Handle(e, RunNowAsync);
            else if (ctrl && e.Key == Key.E) Handle(e, () => ShowErrors(!_errorsMode));
            else if (none && e.Key == Key.F3) Handle(e, ViewAsync);
            else if (_errorsMode)
            {
                if (none && e.Key == Key.Delete && ErrorList.IsKeyboardFocusWithin) Handle(e, DeleteErrorAsync);
                else if (ctrl && e.Key == Key.Enter) Handle(e, RetryAsync);
            }
            else if (none && e.Key == Key.Space && EntryList.IsKeyboardFocusWithin) Handle(e, Toggle);
            else if (ctrl && e.Key == Key.A) Handle(e, SelectSafe);
            else if (none && e.Key == Key.F2) Handle(e, BeginEdit);
            else if (ctrl && e.Key == Key.O) Handle(e, () => PickFolderAsync(fromNameBox: false));
            else if (ctrl && e.Key == Key.Enter) Handle(e, ApproveAsync);
            else if (ctrl && e.Key == Key.R) Handle(e, ProposeAgainAsync);
            else if (ctrl && e.Key == Key.L) Handle(e, DeferAsync);
            else if (none && e.Key == Key.Delete && EntryList.IsKeyboardFocusWithin) Handle(e, DeleteAsync);
        }

        void Handle(KeyEventArgs e, Action action)
        {
            e.Handled = true;
            action();
        }

        void Handle(KeyEventArgs e, Func<Task> action)
        {
            e.Handled = true;
            Run(action);
        }

        /// <summary>
        /// Eine Aktion (Taste oder Knopf): läuft, während das Fenster als beschäftigt gilt; eine unerwartete Ausnahme kommt in die Meldungszeile –
        /// das Fenster bleibt bedienbar.
        /// </summary>
        void Run(Func<Task> action) => _ = RunCoreAsync(action);

        async Task RunCoreAsync(Func<Task> action)
        {
            _busy++;
            try
            {
                await action();
            }
            catch (Exception e)
            {
                // bewusst jede Ausnahme: eine Aktion darf das Fenster nie mitreißen
                System.Diagnostics.Trace.TraceError(@"InboxWindow: " + e);
                if (!_closed) ShowStatus(e.Message, error: true);
            }
            finally
            {
                _busy--;
            }
        }

        // ---- Ankreuzen ----

        /// <summary>Zeilen, auf die eine Aktion wirkt: die angekreuzten offenen, sonst die gewählte (wenn offen).</summary>
        List<InboxRow> Targets()
        {
            List<InboxRow> t = _rows.Where(r => r.Checked && r.IsOpen).ToList();
            if (t.Count == 0 && Current is { IsOpen: true } c) t.Add(c);
            return t;
        }

        void Toggle()
        {
            if (Current is not { IsOpen: true } row) return;
            row.Checked = !row.Checked;
            UpdateButtons();
        }

        /// <summary>
        /// Strg+A: alle sicheren ankreuzen – sicher ohne „alte Einstellungen“, nicht ungültig, nicht zurückgestellt (<see cref="InboxList.Preselected"/>)
        /// –, dazu von Hand geprüfte, gültige (<see cref="InboxList.CheckedByHand"/>: nicht zurückgeholt, nicht alt). Die übrigen Kreuze bleiben.
        /// </summary>
        void SelectSafe()
        {
            int n = 0;
            foreach (InboxRow r in _rows.Where(r => r.IsOpen && r.Draft == null))
            {
                if (!InboxList.Preselected(r.Entry, _version) && !InboxList.CheckedByHand(r.Entry)) continue;
                r.Checked = true;
                n++;
            }
            ShowStatus(n == 1 ? L.T("1 sicherer Beleg angekreuzt.") : L.F("{0} sichere Belege angekreuzt.", n), error: false);
            UpdateButtons();
        }

        // ---- Ansehen ----

        /// <summary>F3: PDF im eingestellten Betrachter (Betrachterregel), sonst mit dem Standardprogramm – gestartet im Hintergrund.</summary>
        async Task ViewAsync()
        {
            if (_host is not { } host) return;
            string? path = _errorsMode
                ? (ErrorList.SelectedIndex is int i && i >= 0 && i < _errors.Count ? _errors[i].Path : null)
                : Current?.Entry.File;
            if (path == null) return;
            IShell shell = host.Platform.Shell;
            ToolRule? rule = host.Services.Settings.Tools.ViewerFor(FsPath.Name(path));
            string dir = FsPath.Parent(path) ?? path;
            try
            {
                if (rule != null) await Task.Run(() => shell.OpenWith(rule.Program, rule.Arguments, path, dir));
                else await Task.Run(() => shell.OpenWithDefault(path));
            }
            catch (Exception e)
            {
                // bewusst jede Ausnahme: ein Programm, das nicht startet, darf das Fenster nicht mitreißen
                ShowStatus(L.F("{0} lässt sich nicht ansehen: {1}", FsPath.Name(path), e.Message), error: true);
            }
        }

        // ---- Freigeben, Im Transfer lassen, Papierkorb ----

        /// <summary>
        /// Strg+Eingabe: die Zeilen als ein <see cref="FilingJob"/> (mit Lernen) in die Warteschlange; eine Rückgängig-Aktion, Strg+Z im
        /// Hauptfenster. Vorher wird der Job frisch gelesen (<see cref="SyncJobAsync"/>): abgelegt wird immer mit den gespeicherten Einstellungen
        /// (Archivwurzel …); haben sie sich seit der Anzeige geändert, gehen Vorschläge, die dadurch „vor Änderung der Einstellungen erstellt“
        /// wurden, nicht mit – die Liste zeigt sie dann so. Zeilen ohne Name oder Ziel, ungültige, nur im Fenster geänderte und solche, die
        /// schon abgelegt werden, gehen ebenfalls nicht mit (die Meldung nennt sie). Eine zweite Freigabe, solange die erste noch zusammengestellt
        /// wird, startet nichts.
        /// </summary>
        async Task ApproveAsync()
        {
            if (_host is not { } host || _job == null) return;
            if (_approving)
            {
                ShowStatus(L.T("Die Freigabe läuft schon – bitte einen Moment."), error: false);
                return;
            }
            _approving = true;
            try
            {
                await ApproveCoreAsync(host);
            }
            finally
            {
                _approving = false;
            }
        }

        async Task ApproveCoreAsync(IInboxWindowHost host)
        {
            string shownVersion = _version;
            bool? synced = await SyncJobAsync();
            if (synced == null || _job == null) return;
            bool current = synced.Value;
            List<InboxRow> targets = Targets();
            if (targets.Count == 0)
            {
                ShowStatus(L.T("Nichts zum Freigeben – mit der Leertaste ankreuzen."), error: true);
                return;
            }
            var rows = new List<FileRow>();
            var chosen = new List<InboxRow>();
            var skipped = new List<string>();
            foreach (InboxRow t in targets)
            {
                if (_inFlight.Contains(t.Key)) skipped.Add(L.F("{0}: {1}", t.Scan, L.T("wird schon abgelegt")));
                else if (!current && InboxList.IsOld(t.Entry, _version) && !InboxList.IsOld(t.Entry, shownVersion))
                {
                    // eben noch aktuell, jetzt (nach geänderten Einstellungen) nicht mehr: nicht ungesehen ablegen
                    t.Checked = false;
                    skipped.Add(L.F("{0}: {1}", t.Scan, L.T("vor Änderung der Einstellungen erstellt – bitte prüfen oder neu vorschlagen")));
                }
                else if (t.Draft != null) skipped.Add(L.F("{0}: {1}", t.Scan, t.DraftProblem ?? L.T("ungültig")));
                else if (InboxList.RowFor(t.Entry, out string? why) is { } r)
                {
                    rows.Add(r);
                    chosen.Add(t);
                }
                else skipped.Add(L.F("{0}: {1}", t.Scan, why ?? ""));
            }
            string skippedText = skipped.Count == 0 ? "" : " " + L.F("Nicht freigegeben: {0}", string.Join("; ", skipped));
            if (!current) skippedText = " " + L.T("Die Einstellungen des Jobs haben sich geändert – die Liste ist neu geladen.") + skippedText;
            if (rows.Count == 0)
            {
                ShowStatus(L.T("Nichts freigegeben.") + skippedText, error: true);
                return;
            }
            if (host.Services.Queue is not { } queue)
            {
                ShowStatus(L.T("Belege lassen sich hier nicht ablegen."), error: true);
                return;
            }
            InboxJob job = _job.Clone();
            string dir = _jobDir;
            IPlatform p = host.Platform;
            UndoJournal? undo = host.Services.Undo;
            DocStore? docs = host.Services.Jobs is { } jobs ? DocStore.For(jobs) : null;
            Filer filer = await Task.Run(() => new Filer(p, job, dir, undo, new LearnedStore(dir), docs));
            var filing = new FilingJob(filer, rows, job.Name);
            queue.Enqueue(filing);
            var keys = chosen.Select(t => t.Key).ToList();
            foreach (string k in keys) _inFlight.Add(k);
            foreach (InboxRow t in targets) t.Checked = false;
            UpdateButtons();
            ShowStatus(L.F("{0}: {1} in der Warteschlange – Rückgängig mit Strg+Z im Hauptfenster.", job.Name, Count(rows.Count)) + skippedText,
                error: skipped.Count > 0);
            _ = ReportFilingAsync(filing, keys);
        }

        static string Count(int n) => n == 1 ? L.T("1 Beleg") : L.F("{0} Belege", n);

        /// <summary>Nach dem Ablegen: Ergebnis in die Meldungszeile, die Zeilen wieder frei, Archivbestand auffrischen (neue Ordner), neu laden.</summary>
        async Task ReportFilingAsync(FilingJob filing, IReadOnlyList<string> keys)
        {
            await filing.Completion;
            foreach (string k in keys) _inFlight.Remove(k);
            if (_closed) return;
            IReadOnlyList<FileOutcome> outcomes = filing.Outcomes;
            int filed = outcomes.Count(o => o.FinalPath != null && !o.AlreadyInArchive);
            var problems = outcomes.Where(o => o.Problem != null || o.AlreadyInArchive)
                .Select(o => o.AlreadyInArchive ? L.F("{0}: schon im Archiv", FsPath.Name(o.Entry.File)) : L.F("{0}: {1}", FsPath.Name(o.Entry.File), o.Problem!))
                .ToList();
            string text = L.F("Abgelegt: {0} – Rückgängig mit Strg+Z im Hauptfenster.", Count(filed));
            if (filing.State == JobState.Cancelled) text = L.T("Ablegen abgebrochen.");
            ShowStatus(problems.Count == 0 ? text : text + " " + string.Join("; ", problems), error: problems.Count > 0);
            if (filed > 0) RefreshIndexLater();
            await LoadAsync();
        }

        /// <summary>Strg+L: „Im Transfer lassen“ – nicht vorbelegt, nie automatisch abgelegt.</summary>
        async Task DeferAsync()
        {
            if (_host is not { } host || _job == null) return;
            List<InboxRow> targets = Targets();
            if (targets.Count == 0) return;
            string dir = _jobDir;
            StringComparer names = host.Platform.Fs.NameComparer;
            TransferEntry[] entries = targets.Select(t => t.Entry).ToArray();
            try
            {
                int n = await Task.Run(() => InboxList.Defer(dir, entries, names));
                foreach (InboxRow t in targets) t.Checked = false;
                ShowStatus(L.F("{0} im Transfer gelassen – nicht vorbelegt, nie automatisch abgelegt.", Count(n)), error: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ShowStatus(L.F("Die Vorschlagsliste ließ sich nicht ändern: {0}", e.Message), error: true);
            }
            await LoadAsync();
        }

        /// <summary>
        /// Entf: Belege aus dem Transfer in den Papierkorb (rückgängig machbar, Rückfrage); wo es keinen gibt, fragt das Fenster „Endgültig löschen“
        /// mit Standard Nein. Der Vermerk „verarbeitet“ bleibt (Duplikatschutz).
        /// </summary>
        async Task DeleteAsync()
        {
            if (_host is not { } host || _job == null) return;
            if (await SyncJobAsync() == null || _job == null) return;   // Transfer- und Job-Ordner wie gespeichert
            List<InboxRow> targets = Targets();
            if (targets.Count == 0) return;
            IShell shell = host.Platform.Shell;
            string[] paths = targets.Select(t => t.Entry.File).ToArray();
            int withoutBin = await Task.Run(() => paths.Count(path => !CanRecycle(shell, path)));
            string list = NameList(targets.Select(t => t.Scan).ToList());
            bool ok = withoutBin == 0
                ? await AskAsync(L.F("{0} in den Papierkorb?", Count(targets.Count)) + "\n" + list, L.T("In den _Papierkorb"), L.T("_Nein"), yesIsDefault: true)
                : await AskAsync(L.F("Kein Papierkorb: {0} würden endgültig gelöscht – das lässt sich nicht rückgängig machen. Endgültig löschen?", Count(withoutBin))
                    + "\n" + list, L.T("Endgültig _löschen"), L.T("_Nein"), yesIsDefault: false);
            if (!ok || _closed) return;
            InboxJob job = _job.Clone();
            string dir = _jobDir;
            IPlatform p = host.Platform;
            UndoJournal? undo = host.Services.Undo;
            TransferEntry[] entries = targets.Select(t => t.Entry).ToArray();
            IReadOnlyList<string> problems = await Task.Run(() => new Filer(p, job, dir, undo, null).DiscardAsync(entries, withoutBin > 0, _closing.Token));
            int done = entries.Length - problems.Count;
            ShowStatus(problems.Count == 0 ? L.F("{0} verworfen.", Count(done)) : L.F("{0} verworfen. {1}", Count(done), string.Join("; ", problems)),
                error: problems.Count > 0);
            await LoadAsync();
        }

        static bool CanRecycle(IShell shell, string path)
        {
            try { return shell.CanRecycle(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }

        static string NameList(IReadOnlyList<string> names)
            => string.Join("\n", names.Take(MaxNamesInQuestion))
               + (names.Count > MaxNamesInQuestion ? "\n" + L.F("… und {0} weitere", names.Count - MaxNamesInQuestion) : "");

        Task<bool> AskAsync(string message, string yes, string no, bool yesIsDefault) => ConfirmDialog.AskAsync(this, message, yes, no, yesIsDefault);

        // ---- Neu vorschlagen ----

        /// <summary>
        /// Strg+R: die KI für die Zeilen erneut fragen – auf Wunsch mit einem Hinweis („ist eine Mahnung, kein Bescheid“). Ohne KI-Anbieter nur eine
        /// Meldung (alles andere geht ohne KI). Ohne Zustimmung erst die Vorautorisierung nur fürs Senden. Gesendet wird im Hintergrund, nicht
        /// interaktiv, unter der Vorautorisierung des Jobs (<see cref="InboxRunner.ProposeAsync"/>).
        /// </summary>
        async Task ProposeAgainAsync()
        {
            if (_host is not { } host || _job == null) return;
            List<InboxRow> targets = Targets().Where(t => t.Entry.State is TransferState.New or TransferState.Proposed or TransferState.Deferred).ToList();
            if (targets.Count == 0) return;
            KiService? ki = host.Services.Ki;
            if (ki == null || _job.Needs(ki.Settings).ProviderId.Length == 0)
            {
                ShowStatus(L.T("„Neu vorschlagen“ braucht einen KI-Anbieter – ohne KI lassen sich die Belege von Hand benennen (F2) und ablegen."), error: true);
                return;
            }
            // „Jedes Mal fragen“: der Belegeingang sendet nie, auch nicht aus dem Fenster (I3) – gleich sagen, statt nach einem Hinweis zu fragen
            if (_job.EffectiveRoute(ki.Settings) is { AskEveryTime: true })
            {
                ShowStatus(InboxRunner.AskEveryTimeText, error: true);
                return;
            }
            if (host.Proposer is not { } runner)
            {
                ShowStatus(L.T("„Neu vorschlagen“ ist hier nicht möglich."), error: true);
                return;
            }
            // die Zahl steht im Titel: angekreuzt sind womöglich auch die vorbelegten sicheren Zeilen – jede ist eine bezahlte Anfrage
            var ask = new NameDialog(L.F("Neu vorschlagen für {0} – Hinweis für die KI (optional), z. B. „ist eine Mahnung, kein Bescheid“",
                Count(targets.Count)), "", _ => null);
            if (await OverlayWindow.ShowAsync(this, ask) is not string hint || _closed) return;
            if (await SyncJobAsync() == null || _job == null) return;
            InboxJob job = _job.Clone();
            if (await Task.Run(() => InboxCommands.NeedsSendAuthorization(ki, job))
                && !await host.AuthorizeSendAsync(this, job, m => ShowStatus(m, error: true)))
            {
                ShowStatus(L.T("Ohne Zustimmung wird nichts an die KI gesendet."), error: true);
                return;
            }
            string[] files = targets.Select(t => t.Entry.File).ToArray();
            _busy++;
            ShowStatus(L.F("Neu vorschlagen: {0} …", Count(files.Length)), error: false);
            try
            {
                IReadOnlyList<TransferEntry> now = await runner.ProposeAsync(job, files, hint.Trim().Length > 0 ? hint.Trim() : null, _closing.Token);
                if (_closed) return;
                var notes = now.Where(e => e.Note is { Length: > 0 }).Select(e => L.F("{0}: {1}", FsPath.Name(e.File), e.Note!)).ToList();
                string text = L.F("Neu vorgeschlagen: {0}.", Count(now.Count(e => e.Proposal != null && e.Note == null)));
                ShowStatus(notes.Count == 0 ? text : text + " " + string.Join("; ", notes), error: notes.Count > 0);
                await LoadAsync();
                foreach (InboxRow row in _rows.Where(r => now.Any(e => _names.Equals(InboxRow.Of(e), r.Key)))) row.Checked = InboxList.Preselected(row.Entry, _version);
                UpdateButtons();
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is KiBlockedException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                if (!_closed) ShowStatus(e.Message, error: true);   // eigene, übersetzte Meldungen (Fehler der Anbieter nur über KiSafeMessage im Lauf)
            }
            finally
            {
                _busy--;
            }
        }

        // ---- Jetzt abarbeiten, Job ----

        /// <summary>F9: an den Infobereich-Prozess oder als Lauf in die Warteschlange (<see cref="InboxCommands.RunNowAsync"/>).</summary>
        async Task RunNowAsync()
        {
            if (_host is not { } host) return;
            if (_job == null)
            {
                // wie der Befehl der Palette: ein Hinweis, kein Fehler – außer eine Job-Datei ließ sich nicht laden (I2)
                ShowStatus(InboxCommands.NoJobMessage(_jobProblems), error: _jobProblems.Count > 0);
                return;
            }
            if (await SyncJobAsync() == null || _job == null) return;
            await InboxCommands.RunNowAsync(host.Services, _job.Clone(), j => host.AuthorizeSendAsync(this, j, m => ShowStatus(m, error: true)),
                (m, error) => ShowStatus(m, error));
            await LoadAsync();   // eine eben erteilte Erlaubnis steht jetzt in der Job-Datei
        }

        /// <summary>
        /// Vor einer Aktion mit Folgen (Freigeben, Papierkorb, Prüfen von Hand, Ordnerauswahl, Erneut versuchen, Neu vorschlagen, Jetzt abarbeiten):
        /// den gezeigten Job und die Fassung seiner Einstellungen frisch lesen (im Hintergrund). Das Job-Fenster des Hauptfensters oder ein anderer
        /// Prozess kann ihn geändert haben, und weder die Job-Datei noch ki.json werden überwacht. Weicht etwas vom gezeigten Stand ab, wird neu
        /// geladen (Liste, Fassung, Archivbestand); gibt es ihn nicht mehr, sagt die Meldungszeile es, und das Fenster zeigt danach einen anderen
        /// bzw. keinen. True: der gezeigte Stand galt noch; false: neu geladen (derselbe Job); null: den Job gibt es nicht mehr bzw. das Fenster ist
        /// zu – dann darf die Aktion nichts tun (sie wirkte sonst auf einen anderen Job).
        /// </summary>
        async Task<bool?> SyncJobAsync()
        {
            if (_host is not { } host || host.Services.Jobs is not { } store || _job is not { } shown) return null;
            KiSettings ki = host.Services.Ki?.Settings ?? new KiSettings();
            Guid id = shown.Id;
            var (fresh, version) = await Task.Run(() =>
            {
                InboxJob? j = store.All().OfType<InboxJob>().FirstOrDefault(x => x.Id == id);
                return (j, j?.SettingsVersion(ki));
            });
            if (_closed) return null;
            if (fresh != null && version == _version && fresh.SameSettings(shown)) return true;
            await LoadAsync();
            if (fresh == null)
            {
                ShowStatus(L.F("Den Job „{0}“ gibt es nicht mehr.", shown.Name), error: true);
                return null;
            }
            return _closed || _job?.Id != id ? null : false;
        }

        /// <summary>„Job …“: das Job-Fenster über dem Belegeingang (ohne Job: einen neuen einrichten); danach neu laden.</summary>
        async Task EditJobAsync()
        {
            if (_host is not { } host) return;
            InboxJob? saved = await host.EditJobAsync(this, _job?.Clone());
            if (_closed) return;
            if (saved != null) _wanted = saved.Name;
            await LoadAsync();
        }
    }
}
