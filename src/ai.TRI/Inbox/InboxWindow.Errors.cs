using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Input;

namespace Aitri.Inbox
{
    /// <summary>
    /// Belegeingang-Fenster, Teil Bereich „Fehler“ (Strg+E, Konzept 5.2, 5.8): die abgewiesenen Dateien mit Grund (<see cref="InboxErrors"/>);
    /// „Erneut versuchen“ (Strg+Eingabe) legt die gewählte in den Eingang zurück – bei „bereits verarbeitet“ erst nach Rückfrage (Standard Nein),
    /// dann ohne den Vermerk –, „Ansehen“ (F3) und „In den Papierkorb“ (Entf; ohne Papierkorb „Endgültig löschen“, Standard Nein, über die
    /// Warteschlange und mit Rückgängig, wo es einen Papierkorb gibt).
    /// </summary>
    public partial class InboxWindow
    {
        /// <summary>Zwischen Vorschlagsliste und Bereich „Fehler“ wechseln; der Fokus geht in die gezeigte Liste.</summary>
        void ShowErrors(bool on)
        {
            _errorsMode = on;
            ErrorsButton.IsChecked = on;
            EntryList.IsVisible = !on;
            ErrorList.IsVisible = on;
            ShowKeyHelp();
            ShowCounts();
            UpdateButtons();
            if (!on)
            {
                UpdateLayout();
                FocusList();
                return;
            }
            if (ErrorList.SelectedIndex < 0 && _errors.Count > 0) ErrorList.SelectedIndex = 0;
            UpdateLayout();   // die eben sichtbar gewordene Liste hat ihre Zeilen erst nach dem Anordnen
            if (ErrorList.SelectedIndex >= 0 && ErrorList.ContainerFromIndex(ErrorList.SelectedIndex) is { } row) row.Focus(NavigationMethod.Tab);
            else ErrorList.Focus(NavigationMethod.Tab);
        }

        ErrorFile? CurrentError => ErrorList.SelectedIndex is int i && i >= 0 && i < _errors.Count ? _errors[i] : null;

        /// <summary>„Erneut versuchen“: zurück in den Eingang; „bereits verarbeitet“ nur nach Rückfrage und ohne den Vermerk.</summary>
        async Task RetryAsync()
        {
            if (_host is not { } host || _job == null || CurrentError is not { } f) return;
            // zurück in den Eingang, wie er jetzt gespeichert ist (der Job kann anderswo geändert sein)
            if (await SyncJobAsync() == null || _job == null || !_errors.Contains(f)) return;
            IFileSystem fs = host.Platform.Fs;
            InboxJob job = _job.Clone();
            string dir = _jobDir;
            _busy++;
            try
            {
                string? sha = await Task.Run(() => InboxErrors.ProcessedShaAsync(fs, dir, f.Path, _closing.Token));
                if (sha != null && !await AskAsync(
                        L.F("„{0}“ wurde schon verarbeitet ({1}). Trotzdem erneut verarbeiten? Dafür wird der Vermerk entfernt, dass dieser Inhalt verarbeitet ist.",
                            FsPath.Name(f.Path), f.Reason.Length > 0 ? f.Reason : L.T("bereits verarbeitet")),
                        L.T("_Erneut verarbeiten"), L.T("_Nein"), yesIsDefault: false))
                    return;
                if (_closed) return;
                string back = await Task.Run(() => InboxErrors.RetryAsync(fs, job, dir, f.Path, sha, _closing.Token));
                ShowStatus(L.F("„{0}“ liegt wieder im Eingang – „Jetzt abarbeiten“ (F9) verarbeitet sie.", FsPath.Name(back)), error: false);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (!_closed) ShowStatus(L.F("„{0}“ ließ sich nicht zurücklegen: {1}", FsPath.Name(f.Path), e.Message), error: true);
            }
            finally
            {
                _busy--;
            }
            await LoadAsync();
        }

        /// <summary>
        /// „In den Papierkorb“ im Bereich „Fehler“: die Datei samt Begründung über die Warteschlange (<see cref="DeleteJob"/>, rückgängig machbar);
        /// ohne Papierkorb nur nach „Endgültig löschen“ (Standard Nein).
        /// </summary>
        async Task DeleteErrorAsync()
        {
            if (_host is not { } host || CurrentError is not { } f) return;
            if (host.Services.Queue is not { } queue)
            {
                ShowStatus(L.T("Dateien lassen sich hier nicht löschen."), error: true);
                return;
            }
            IPlatform p = host.Platform;
            string reasonFile = f.Path + @".txt";
            (bool bin, bool hasReason) = await Task.Run(() => (CanRecycle(p.Shell, f.Path), Exists(p.Fs, reasonFile)));
            string name = FsPath.Name(f.Path);
            bool ok = bin
                ? await AskAsync(L.F("„{0}“ in den Papierkorb?", name), L.T("In den _Papierkorb"), L.T("_Nein"), yesIsDefault: true)
                : await AskAsync(L.F("Kein Papierkorb: „{0}“ würde endgültig gelöscht – das lässt sich nicht rückgängig machen. Endgültig löschen?", name),
                    L.T("Endgültig _löschen"), L.T("_Nein"), yesIsDefault: false);
            if (!ok || _closed) return;
            string[] paths = hasReason ? [f.Path, reasonFile] : [f.Path];
            var job = new DeleteJob(p, paths, permanent: !bin, host.Services.Undo);
            queue.Enqueue(job);
            await job.Completion;
            if (_closed) return;
            ShowStatus(job.State is JobState.Done ? L.F("„{0}“ gelöscht.", name) : L.F("„{0}“: nicht gelöscht – siehe Aufträge.", name),
                error: job.State is not JobState.Done);
            await LoadAsync();
        }

        static bool Exists(IFileSystem fs, string path)
        {
            try { return fs.Stat(path) != null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
    }
}
