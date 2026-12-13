using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Avalonia.Platform.Storage;

namespace Aitri
{
    /// <summary>
    /// Oberfläche: die Gruppe „Suche“ der Einstellungen (<see cref="ISearchSettingsHost"/>) und der einmalige Hinweis auf Belegarchive beim Start.
    /// Die Sucheinstellungen werden ersetzt, nie verändert (F9); sie stehen in den Einstellungen und sind gespeichert, bevor der Index folgt
    /// (F21: sie sind maßgeblich). Datenbank, Größe und Jobs nur im Hintergrund (F16). Nur das Fenster, das den Index pflegt, ändert ihn (F20).
    /// </summary>
    public sealed partial class UiHost : ISearchSettingsHost
    {
        SearchSettings ISearchSettingsHost.Search => _rt.Services.Settings.Search ?? new SearchSettings();

        StringComparer ISearchSettingsHost.Names => _rt.Platform.Fs.NameComparer;

        string? ISearchSettingsHost.LockedReason => SearchForm.IndexWhyNot(_rt.Services.IndexControl);

        IndexPlace? ISearchSettingsHost.Place => _rt.Services.IndexControl?.Place;

        event Action? ISearchSettingsHost.IndexChanged
        {
            add
            {
                if (_rt.Services.IndexControl is { } c) c.Changed += value;
            }
            remove
            {
                if (_rt.Services.IndexControl is { } c) c.Changed -= value;
            }
        }

        int ISearchSettingsHost.RecentCount => _rt.Services.Searches?.All.Count ?? 0;

        void ISearchSettingsHost.ClearRecent() => _rt.Services.Searches?.Clear();   // speichert über Changed

        /// <summary>Suchorte und Größe aus dem Index, wie er gerade ist (F1), auf dem Thread-Pool (F16); was scheitert, ist unbekannt.</summary>
        Task<SearchIndexInfo> ISearchSettingsHost.InfoAsync()
        {
            ISearchIndex? index = _rt.Services.IndexControl?.Index;
            return Task.Run(() =>
            {
                if (index == null) return new SearchIndexInfo(null, null);
                IReadOnlyList<IndexRoot>? roots = null;
                long? size = null;
                try { roots = index.Roots(); }
                catch (Exception e) when (e is ObjectDisposedException or IOException or InvalidOperationException or System.Data.Common.DbException)
                {
                    Trace.TraceWarning(@"UiHost: index roots " + e.Message);
                }
                try { size = index.SizeBytes(); }
                catch (Exception e) when (e is ObjectDisposedException or IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning(@"UiHost: index size " + e.Message);
                }
                return new SearchIndexInfo(roots, size);
            });
        }

        /// <summary>Ordnerauswahl des Systems; liefert den lokalen Pfad (sonst null, mit Meldung).</summary>
        async Task<string?> ISearchSettingsHost.PickFolderAsync()
        {
            IStorageFolder? folder = (await _window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = L.T("Ordner wählen"),
                AllowMultiple = false,
            })).FirstOrDefault();
            if (folder == null) return null;
            using (folder)
            {
                string? path = folder.TryGetLocalPath();
                if (path == null) Notify(L.T("Nur Ordner mit einem lokalen Pfad lassen sich verwenden."), error: true);
                return path;
            }
        }

        Task<bool> ISearchSettingsHost.ConfirmAsync(string message, string yes, string no) => ConfirmAsync(message, yes, no, yesIsDefault: false);

        /// <summary>
        /// Ersetzt die Sucheinstellungen, speichert und lässt den Index folgen: neuer Suchort oder neue Ausschlüsse → aufnehmen (Erstaufbau bzw.
        /// Abgleich), entfernter Suchort → seine Einträge löschen (der Nutzer hat bestätigt, F21), „Versteckte überspringen“ → Abgleich. Ändert
        /// sich der Index, nur im Fenster, das ihn pflegt (sonst Meldung, nichts geändert).
        /// </summary>
        async Task ISearchSettingsHost.ReplaceAsync(SearchSettings next, SearchEdit edit)
        {
            ArgumentNullException.ThrowIfNull(next);
            IIndexControl? control = _rt.Services.IndexControl;
            bool touchesIndex = edit.Kind != SearchEditKind.UseEverything;
            if (touchesIndex && SearchForm.IndexWhyNot(control) is { } why)
            {
                Notify(why, error: true);
                return;
            }
            _rt.Services.Settings.Search = next;
            Task saved = SaveSettingsAsync();
            if (!touchesIndex || control == null)
            {
                await saved;
                return;
            }
            SearchLocation? location = edit.Path == null ? null
                : next.Locations.FirstOrDefault(l => l != null && _rt.Platform.Fs.NameComparer.Equals(FsPath.Normalize(l.Path), FsPath.Normalize(edit.Path)))?.Clone();
            try
            {
                switch (edit.Kind)
                {
                    case SearchEditKind.Added or SearchEditKind.Excluded when location != null:
                        await Task.Run(() => control.AddLocationAsync(location));
                        break;
                    case SearchEditKind.Removed when edit.Path != null:
                        await Task.Run(() => control.RemoveLocationAsync(edit.Path));
                        break;
                    case SearchEditKind.SkipHidden:
                        _ = Task.Run(() => control.UpdateNowAsync()).ContinueWith(t => Trace.TraceWarning(@"UiHost: index update " + t.Exception?.GetBaseException().Message),
                            System.Threading.CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                        break;
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // bewusst jede Ausnahme: der Nutzer soll den Grund lesen (z. B. ein anderes Fenster hat das Schreiben übernommen)
                Notify(L.F("Der Index ließ sich nicht anpassen: {0}", e.Message), error: true);
            }
            await saved;
        }

        /// <summary>Index eines Suchorts bzw. ganz löschen; ohne <paramref name="readTexts"/> bleibt das Lesen der Dokumenttexte angehalten.</summary>
        async Task ISearchSettingsHost.DeleteIndexAsync(string? location, bool readTexts)
        {
            IIndexControl? control = _rt.Services.IndexControl;
            string? why = SearchForm.IndexWhyNot(control);
            if (control == null || why != null)
            {
                Notify(why ?? L.T("In diesem Fenster gibt es keinen Suchindex."), error: true);
                return;
            }
            if (location == null)
            {
                if (readTexts) control.Resume();
                else control.Pause();
            }
            try
            {
                await Task.Run(() => control.DeleteIndexAsync(location));
                Notify(location == null
                    ? readTexts ? L.T("Der Index ist gelöscht und wird neu aufgebaut.") : L.T("Der Index ist gelöscht; das Lesen der Dokumenttexte ist angehalten.")
                    : L.F("Der Index von „{0}“ ist gelöscht.", location));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // bewusst jede Ausnahme: der Nutzer soll den Grund lesen
                Notify(L.F("Der Index ließ sich nicht löschen: {0}", e.Message), error: true);
            }
        }

        // ---- Einmaliger Hinweis ----

        /// <summary>
        /// Einmal beim Start (nur im Fenster, das den Index pflegt, und solange <see cref="SearchSettings.ArchiveHintShown"/> aus ist): gibt es
        /// Belegeingang-Jobs, deren Archiv noch kein Suchort ist, fragt ai.TRI, ob sie Suchorte werden sollen (Nein ist Standard). Ja fügt sie
        /// hinzu (Einstellungen zuerst, dann der Index), Nein nicht; gefragt wird danach nie wieder. Ohne solche Archive wird nichts gemerkt. Nie
        /// automatisch. Die Jobs werden im Hintergrund gelesen (F16).
        /// </summary>
        internal async Task ArchiveHintAsync()
        {
            if (_rt.Services.IndexControl is not { } control || _rt.Services.Jobs is not { } jobs) return;
            if (!control.Ready)
            {
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Action changed = () =>
                {
                    if (control.Ready) ready.TrySetResult();
                };
                control.Changed += changed;
                try
                {
                    if (!control.Ready) await ready.Task;
                }
                finally { control.Changed -= changed; }
            }
            if (SearchForm.IndexWhyNot(control) != null || _rt.Services.Settings.Search is not { ArchiveHintShown: false }) return;
            IReadOnlyList<JobDefinition> all;
            try { all = await Task.Run(jobs.All); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning(@"UiHost: archive hint jobs " + e.Message);
                return;
            }
            StringComparer names = _rt.Platform.Fs.NameComparer;
            IReadOnlyList<string> archives = SearchForm.UnsearchedArchives(_rt.Services.Settings.Search, all, names);
            if (archives.Count == 0) return;
            bool add = await ConfirmAsync(L.F("Ihre Belegarchive ({0}) sind noch nicht durchsuchbar. Als Suchorte hinzufügen?", string.Join(@", ", archives)),
                L.T("Hinzufügen"), L.T("Nein"), yesIsDefault: false);
            SearchSettings next = (_rt.Services.Settings.Search ?? new SearchSettings()).Clone();
            next.ArchiveHintShown = true;
            // was inzwischen (während der Frage) schon Suchort geworden ist, nicht doppelt
            List<string> added = add ? SearchForm.UnsearchedArchives(next, all, names).Where(a => archives.Contains(a, names)).ToList() : [];
            foreach (string a in added) next.Locations.Add(new SearchLocation { Path = a });
            _rt.Services.Settings.Search = next;
            await SaveSettingsAsync();
            if (added.Count == 0) return;
            if (SearchForm.IndexWhyNot(control) is { } why)
            {
                Notify(why, error: true);   // inzwischen kein Schreiber mehr: die Suchorte stehen in den Einstellungen, der nächste Schreiber nimmt sie auf
                return;
            }
            try
            {
                foreach (string a in added)
                {
                    SearchLocation l = new() { Path = a };
                    await Task.Run(() => control.AddLocationAsync(l));
                }
                Notify(L.F("Der Index für {0} wird im Hintergrund aufgebaut.", string.Join(@", ", added)));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // bewusst jede Ausnahme: der Nutzer soll den Grund lesen
                Notify(L.F("Der Index ließ sich nicht anlegen: {0}", e.Message), error: true);
            }
        }
    }
}
