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
    /// Belegeingang-Fenster, Teil Name und Ziel von Hand (Konzept 5.8): F2 bearbeitet den Namen der gewählten Zeile (Kurzformen der Absenderliste
    /// als Vorschläge beim Tippen), Strg+O wählt das Ziel (<see cref="FolderPickDialog"/>); beides wird lokal geprüft (<see cref="ProposalCheck.Recheck"/>,
    /// ohne KI) und, wenn nicht ungültig, gespeichert und angekreuzt. Dazu der Archivbestand des Jobs, den Ordnerauswahl und Prüfung brauchen.
    /// </summary>
    public partial class InboxWindow
    {
        // ---- Name und Ziel ----

        void BeginEdit()
        {
            if (Current is not { IsOpen: true } row) return;
            NameBox.Text = row.NameStem;
            NameBox.Focus(NavigationMethod.Tab);
            NameBox.CaretIndex = NameBox.Text?.Length ?? 0;
        }

        void CancelEdit()
        {
            NameBox.Text = Current?.NameStem ?? "";
            FocusList();
        }

        void FocusList()
        {
            int i = EntryList.SelectedIndex;
            if (i >= 0 && EntryList.ContainerFromIndex(i) is { } c) c.Focus(NavigationMethod.Tab);
            else EntryList.Focus(NavigationMethod.Tab);
        }

        /// <summary>Eingabe im Namensfeld: der Name (ohne Endung) gilt für die gewählte Zeile – lokal geprüft, dann gespeichert.</summary>
        async Task CommitNameAsync()
        {
            if (Current is not { IsOpen: true } row)
            {
                FocusList();
                return;
            }
            string name = (NameBox.Text ?? "").Trim();
            FocusList();
            if (name == row.NameStem && row.Proposal != null) return;
            await RecheckAsync(row, Edited(row, name, row.Folder));
        }

        /// <summary>Strg+O: Zielordner wählen (Archivbestand, ohne ausgeschlossene; ★ neuer Ordner), dann lokal prüfen.</summary>
        async Task PickFolderAsync(bool fromNameBox)
        {
            if (_host is not { } host || _job == null || Current is not { IsOpen: true } row) return;
            string name = fromNameBox ? (NameBox.Text ?? "").Trim() : row.NameStem;
            if (await SyncJobAsync() == null || _job == null || !_rows.Contains(row) || !row.IsOpen) return;   // Wurzel und Ausschlüsse wie gespeichert
            ArchiveIndex? index = await IndexAsync();
            if (index == null || _closed || !ReferenceEquals(Current, row)) return;
            StringComparer names = host.Platform.Fs.NameComparer;
            IReadOnlyList<string> folders = index.TargetFolders(_job.Excluded, names, _job.ExcludedFolderOnly);
            if (await OverlayWindow.ShowAsync(this, new FolderPickDialog(folders, row.Folder, names)) is not FolderChoice choice || _closed) return;
            FocusList();
            await RecheckAsync(row, Edited(row, name, choice.Folder));
        }

        /// <summary>Der geänderte Vorschlag: Name und Ordner neu, ursprünglicher Vorschlag der KI, Begründung und neuer Absender wie bisher.</summary>
        static Proposal Edited(InboxRow row, string name, string folder)
        {
            Proposal? p = row.Proposal;
            return new Proposal
            {
                Name = name, Folder = folder, KiName = p?.KiName ?? "", KiFolder = p?.KiFolder ?? "", Reason = p?.Reason ?? "",
                NewSenderLong = p?.NewSenderLong, NewSenderShort = p?.NewSenderShort,
            };
        }

        /// <summary>
        /// Prüft eine von Hand geänderte Zeile lokal (<see cref="ProposalCheck.Recheck"/>, ohne KI, im Hintergrund) und speichert sie, wenn sie
        /// nicht ungültig ist (<see cref="InboxList.ApplyManual"/>) – dann ist sie angekreuzt. Ungültig oder nicht prüfbar (z. B. Zielordner nicht
        /// lesbar): ⚠ mit Grund an der Zeile, nur im Fenster, nicht angekreuzt; nie ein Absturz.
        /// </summary>
        async Task RecheckAsync(InboxRow row, Proposal edited)
        {
            if (_host is not { } host || _job == null) return;
            _busy++;
            try
            {
                // geprüft wird mit den gespeicherten Einstellungen (Wurzel, Vorlage, Längen) – der Job kann inzwischen anderswo geändert sein
                if (await SyncJobAsync() == null || _job == null || !_rows.Contains(row) || !row.IsOpen) return;
                ArchiveIndex? index = await IndexAsync();
                if (_closed) return;
                if (index == null)
                {
                    row.SetDraft(edited, Marks.None, L.T("nicht geprüft – der Archivbestand ist nicht lesbar"));
                    row.Checked = false;
                    return;
                }
                InboxJob job = _job.Clone();
                SenderList senders = _senders;
                IFileSystem fs = host.Platform.Fs;
                string dir = _jobDir;
                TransferEntry entry = row.Entry;
                var (check, failed, stored) = await Task.Run<(CheckedProposal?, string?, TransferEntry?)>(() =>
                {
                    try
                    {
                        CheckedProposal c = ProposalCheck.Recheck(edited, job, senders, index, fs, entry.File);
                        if ((c.Marks & Marks.Invalid) != 0) return (c, null, null);
                        return (c, null, InboxList.ApplyManual(dir, entry, c, fs.NameComparer));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        return (null, e.Message, null);   // FsException der Prüfung (Ordner nicht lesbar) oder Vorschlagsliste gesperrt
                    }
                });
                if (_closed) return;
                if (check == null)
                {
                    row.SetDraft(edited, Marks.None, L.F("nicht prüfbar: {0}", failed ?? ""));
                    row.Checked = false;
                    ShowStatus(L.F("{0}: nicht prüfbar – {1}", row.Scan, failed ?? ""), error: true);
                }
                else if ((check.Marks & Marks.Invalid) != 0)
                {
                    row.SetDraft(check.Proposal, check.Marks, check.Proposal.Problem ?? L.T("ungültig"));
                    row.Checked = false;
                    ShowStatus(L.F("{0}: {1}", row.Scan, check.Proposal.Problem ?? L.T("ungültig")), error: true);
                }
                else if (stored == null)
                {
                    ShowStatus(L.F("{0}: der Beleg hat sich inzwischen geändert – nichts übernommen.", row.Scan), error: true);
                }
                else
                {
                    row.ClearDraft();
                    row.Update(stored, _version);
                    row.Checked = true;
                    IReadOnlyList<string> marks = InboxMarks.Texts(stored.Marks);
                    ShowStatus(marks.Count == 0 ? L.F("{0}: geprüft.", row.Scan) : L.F("{0}: geprüft – {1}", row.Scan, string.Join(" · ", marks)), error: false);
                }
                ShowCurrent();
            }
            finally
            {
                _busy--;
            }
        }


        // ---- Archivbestand ----

        ArchiveIndex? _index;
        Task<ArchiveIndex?>? _indexTask;
        ArchiveIndex? _refreshFrom;   // nach dem Ablegen: der bisherige Bestand, aus dem der nächste schnell aufgefrischt wird

        void ForgetIndex()
        {
            _index = null;
            _indexTask = null;
            _refreshFrom = null;
        }

        /// <summary>Nach dem Ablegen (womöglich in einen neuen ★-Ordner): beim nächsten Bedarf den Bestand auffrischen (nur geänderte Ordner).</summary>
        void RefreshIndexLater()
        {
            _refreshFrom = _index ?? _refreshFrom;
            _index = null;
            _indexTask = null;
        }

        /// <summary>
        /// Der Archivbestand des Jobs (Ordnerauswahl, lokale Prüfung): der gespeicherte, wenn er zur Wurzel passt, sonst einmal eingelesen und
        /// gespeichert – im Hintergrund, abbrechbar mit dem Schließen. Nicht lesbar: null (mit Meldung).
        /// </summary>
        async Task<ArchiveIndex?> IndexAsync()
        {
            if (_index != null) return _index;
            if (_host is not { } host || _job == null) return null;
            Task<ArchiveIndex?> task = _indexTask ??= LoadIndexAsync(host.Platform.Fs, _job.Clone(), _jobDir, _refreshFrom);
            ArchiveIndex? index = await task;
            if (ReferenceEquals(task, _indexTask))
            {
                _index = index;
                if (index != null) _refreshFrom = null;
            }
            if (index == null) _indexTask = null;   // beim nächsten Mal erneut versuchen
            return index;
        }

        /// <summary>
        /// Lädt den gespeicherten Bestand bzw. liest ihn ein. Mit <paramref name="previous"/> derselben Wurzel (nach dem Ablegen) wird er aus diesem
        /// schnell aufgefrischt (nur geänderte Ordner) und gespeichert. Der Hinweis „Archiv wird eingelesen …“ verschwindet danach nur, wenn die
        /// Meldungszeile ihn noch zeigt.
        /// </summary>
        async Task<ArchiveIndex?> LoadIndexAsync(IFileSystem fs, InboxJob job, string dir, ArchiveIndex? previous)
        {
            _busy++;
            string reading = L.T("Archiv wird eingelesen …");
            try
            {
                string root = FsPath.Normalize(job.ArchiveRoot.Trim());
                if (previous != null && !fs.NameComparer.Equals(FsPath.Normalize(previous.Root), root)) previous = null;
                ArchiveIndex? saved = previous != null ? null : await Task.Run(() =>
                {
                    try { return ArchiveIndex.Load(dir); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
                });
                if (saved != null && fs.NameComparer.Equals(FsPath.Normalize(saved.Root), root)) return saved;
                if (previous == null) ShowStatus(reading, error: false);
                ArchiveIndex built = await ArchiveIndex.BuildAsync(fs, root, job.Excluded, job.Naming.Template, previous, null, _closing.Token);
                await Task.Run(() =>
                {
                    try { built.Save(dir); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning(@"InboxWindow: Archivbestand nicht gespeichert: " + e.GetType().Name); }
                });
                if (Status == reading) ShowStatus("", error: false);
                return built;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (!_closed) ShowStatus(L.F("Archiv nicht lesbar: {0}", e.Message), error: true);
                return null;
            }
            finally
            {
                _busy--;
            }
        }
    }
}
