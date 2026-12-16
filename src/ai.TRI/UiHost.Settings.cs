using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Avalonia.Platform.Storage;

namespace Aitri
{
    /// <summary>
    /// Oberfläche, zweiter Teil: Einstellungen (Strg+,), Tastenbelegung (<see cref="IKeyMapHost"/>) und Spaltenauswahl. Jede Änderung wirkt
    /// sofort und wird gleich gespeichert – im Hintergrund und der Reihe nach (<see cref="SettingsSaver"/>); scheitert das Speichern, erscheint
    /// eine Meldung (beim Beenden wird ohnehin noch einmal gespeichert).
    /// </summary>
    public sealed partial class UiHost : IKeyMapHost
    {
        /// <summary>
        /// Strg+,: Einstellungsfenster; jede Änderung wirkt sofort (<see cref="ApplySetting"/>), die der KI nach dem Speichern (UiHost.Ki.cs),
        /// die der Suche über <see cref="ISearchSettingsHost"/> (UiHost.Search.cs). Mit <paramref name="group"/> an dieser Gruppe (F19).
        /// </summary>
        public async Task ShowSettingsAsync(string? group = null)
        {
            bool search = _rt.Services.Search != null;
            // die Gruppe „Suche“ ist eine eigene Überlagerung (eigene Zugriffstasten)
            if (search && group == SearchCommands.SettingsGroup)
            {
                await _window.ShowOverlayAsync(new SearchSettingsWindow(this));
                return;
            }
            // ebenso „KI-Programme (MCP)“
            if (group == McpCommands.SettingsGroup)
            {
                await ShowMcpSettingsAsync();
                return;
            }
            // welche Shells installiert sind: Dateizugriffe, also nicht auf dem UI-Thread
            IShell shell = _rt.Platform.Shell;
            TerminalInfo terminals = await Task.Run(shell.DetectTerminals);
            await _window.ShowOverlayAsync(new SettingsWindow(_rt.Services.Settings, _rt.Store.Place, SettingsWindow.InstalledFonts(), ApplySetting,
                PickProgramAsync, this, AutostartHintsAsync, RunCommandAsync, search, group, keys: this,
                terminals: terminals.Shells.Count > 0 ? terminals : null));
        }

        /// <summary>Führt einen Befehl über den Router (und damit den CommandRunner) aus – für die Knöpfe der Einstellungen; wartet nicht auf sein Ende.</summary>
        Task RunCommandAsync(string id)
        {
            _window.Execute(id);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Hinweise beim Einschalten von „Infobereich beim Anmelden starten“ (im Hintergrund): die exe liegt auf einem Netzlaufwerk oder
        /// Wechseldatenträger (<see cref="AutostartPolicy.LocationHint"/>), kein Job hat einen Zeitplan (dann gibt es den Eintrag noch nicht).
        /// </summary>
        Task<IReadOnlyList<string>> AutostartHintsAsync()
        {
            IFileSystem fs = _rt.Platform.Fs;
            string exe = _rt.ExePath;
            JobStore? jobs = _rt.Services.Jobs;
            return Task.Run<IReadOnlyList<string>>(() =>
            {
                var hints = new List<string>();
                if (AutostartPolicy.LocationHint(fs, exe) is { } where) hints.Add(where);
                bool scheduled;
                try
                {
                    scheduled = jobs != null && AutostartPolicy.ShouldExist(true, jobs.All());
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    scheduled = true;   // nicht zu sagen: kein Hinweis
                }
                if (!scheduled) hints.Add(L.T("Noch hat kein Job einen Zeitplan – der Eintrag entsteht, sobald einer einen bekommt."));
                return hints;
            });
        }

        Task _autostartApplied = Task.CompletedTask;   // das zuletzt angestoßene Prüfen des Autostarts (UI-Thread; wirft nie)

        /// <summary>
        /// Autostart-Eintrag nach der Regel (<see cref="AutostartPolicy"/>: nur, wenn der Nutzer ihn will und ein Job einen Zeitplan hat; sonst
        /// entfernt) – nach dem Umschalten in den Einstellungen und nach dem Speichern jedes Jobs (Job-Fenster, Task 14). Im Hintergrund, der
        /// Reihe nach (der zuletzt angestoßene Stand gilt); scheitert es, steht der Grund in der Meldungszeile. Ohne beschreibbaren
        /// Einstellungsort (Selbsttest) geschieht nichts. Vom UI-Thread aufrufen.
        /// </summary>
        internal async Task ApplyAutostartAsync()
        {
            if (!_rt.Store.Place.CanSave || _rt.Services.Jobs is not { } jobs) return;
            bool wants = _rt.Services.Settings.TrayAtLogon;
            string dir = _rt.Store.Place.Dir, exe = _rt.ExePath;
            ISystemIntegration system = _rt.Platform.Integration;
            Task previous = _autostartApplied;
            var mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _autostartApplied = mine.Task;
            try
            {
                await previous;
                string? error = await Task.Run(() =>
                {
                    try
                    {
                        AutostartPolicy.Apply(system, dir, exe, AutostartPolicy.ShouldExist(wants, jobs.All()));
                        return null;
                    }
                    catch (Exception e) when (e is FsException or IOException or UnauthorizedAccessException)
                    {
                        return e.Message;
                    }
                });
                if (error != null) Notify(L.F("Der Autostart-Eintrag ließ sich nicht ändern: {0}", error), error: true);
            }
            finally
            {
                mine.TrySetResult();
            }
        }

        /// <summary>Dateiauswahl des Systems für ein externes Programm (Gruppe „Programme“); liefert seinen lokalen Pfad (sonst null, mit Meldung).</summary>
        async Task<string?> PickProgramAsync()
        {
            var options = new FilePickerOpenOptions { Title = L.T("Programm wählen"), AllowMultiple = false };
            if (OperatingSystem.IsWindows())
                options.FileTypeFilter = [new FilePickerFileType(L.T("Programme")) { Patterns = ["*.exe", "*.com", "*.bat", "*.cmd"] }, FilePickerFileTypes.All];
            IStorageFile? file = (await _window.StorageProvider.OpenFilePickerAsync(options)).FirstOrDefault();
            if (file == null) return null;
            using (file)
            {
                string? path = file.TryGetLocalPath();
                if (path == null) Notify(L.T("Nur Dateien mit einem lokalen Pfad lassen sich verwenden."), error: true);
                return path;
            }
        }

        /// <summary>Wendet eine Änderung aus dem Einstellungsfenster an (die Einstellungen sind schon geändert) und speichert.</summary>
        void ApplySetting(SettingsEffect effect)
        {
            AppSettings s = _rt.Services.Settings;
            switch (effect)
            {
                case SettingsEffect.Theme:
                    App.ApplyTheme(s.Theme);
                    break;
                case SettingsEffect.List:
                    _window.ApplyListSettings();
                    break;
                case SettingsEffect.Language:
                    L.Init(s.Language);   // "" (wie das System): nach dem System, wie beim Start
                    _window.Retranslate();
                    break;
                case SettingsEffect.Hidden:
                    _window.ApplyShowHidden(s.ShowHidden);
                    break;
                case SettingsEffect.Autostart:
                    _ = ApplyAutostartAsync();
                    break;
            }
            _ = SaveSettingsAsync();
        }

        /// <summary>Tastenbelegung (Befehl app.keymap).</summary>
        public async Task ShowKeyMapAsync() => await _window.ShowOverlayAsync(new KeyMapWindow(_rt.Commands.All, this));

        /// <summary>
        /// Spaltenauswahl (Befehl view.columns): wirkt sofort in beiden Panels. Zeigt der aktive Tab eine Liste, gilt sie den Spalten der
        /// Listen-Tabs (mit „Ordner“ und „Fundstelle“), sonst denen der Ordner-Tabs.
        /// </summary>
        public async Task ShowColumnsAsync()
        {
            AppSettings s = _rt.Services.Settings;
            bool list = _rt.Ws.Active.Active.IsList;
            await _window.ShowOverlayAsync(new ColumnsDialog(list ? s.ListColumns : s.Columns, columns =>
            {
                if (list) s.ListColumns = columns.ToList();
                else s.Columns = columns.ToList();
                _window.ApplyListSettings();
                _ = SaveSettingsAsync();
            }, list));
        }

        // ---- Tastenbelegung ----

        KeyMap IKeyMapHost.Keys => _window.Keys;

        void IKeyMapHost.KeysEdited()
        {
            _window.KeysEdited();
            _ = SaveKeysAsync();
        }

        void IKeyMapHost.ReplaceKeys(KeyMap keys)
        {
            _window.SetKeys(keys);
            _ = SaveKeysAsync();
        }

        Task<bool> IKeyMapHost.ConfirmAsync(string message, string yes, string no) => ConfirmAsync(message, yes, no, yesIsDefault: false);

        /// <summary>Dateidialog des Systems für eine .json-Datei; liefert ihren lokalen Pfad (sonst null, mit Meldung).</summary>
        async Task<string?> IKeyMapHost.PickFileAsync(bool save)
        {
            IStorageProvider storage = _window.StorageProvider;
            var json = new FilePickerFileType(L.T("Tastenbelegung (JSON)")) { Patterns = ["*.json"], MimeTypes = ["application/json"] };
            IStorageFile? file = save
                ? await storage.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = L.T("Tastenbelegung exportieren"),
                    SuggestedFileName = SettingsStore.KeysFile,
                    DefaultExtension = "json",
                    FileTypeChoices = [json],
                    ShowOverwritePrompt = true,
                })
                : (await storage.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = L.T("Tastenbelegung importieren"),
                    AllowMultiple = false,
                    FileTypeFilter = [json],
                })).FirstOrDefault();
            if (file == null) return null;
            using (file)
            {
                string? path = file.TryGetLocalPath();
                if (path == null) Notify(L.T("Nur Dateien mit einem lokalen Pfad lassen sich verwenden."), error: true);
                return path;
            }
        }

        // ---- Speichern ----

        /// <summary>settings.json im Hintergrund (Schnappschuss: die Oberfläche ändert weiter).</summary>
        Task SaveSettingsAsync() => SaveAsync(SettingsStore.SettingsFile, _rt.Services.Settings.Clone());

        /// <summary>keys.json im Hintergrund (Schnappschuss der geltenden Belegung).</summary>
        Task SaveKeysAsync()
        {
            SettingsStore store = _rt.Store;
            KeyMap snapshot = KeyMap.FromJson(_window.Keys.ToJson());
            return _rt.Saver.SaveAsync(SettingsStore.KeysFile, () => store.SaveKeys(snapshot));
        }

        /// <summary>Eine Einstellungsdatei im Hintergrund; <paramref name="snapshot"/> darf danach niemand mehr ändern.</summary>
        Task SaveAsync<T>(string file, T snapshot)
        {
            SettingsStore store = _rt.Store;
            return _rt.Saver.SaveAsync(file, () => store.Save(file, snapshot));
        }

        void OnSaveFailed(string file, Exception error)
        {
            string message = file switch
            {
                SettingsStore.FavoritesFile => "Die Favoriten konnten nicht gespeichert werden: {0}",
                SettingsStore.KeysFile => "Die Tastenbelegung konnte nicht gespeichert werden: {0}",
                KiSettings.FileName => "Die KI-Einstellungen konnten nicht gespeichert werden: {0} – was einschränkt (Funktion aus, jedes Mal fragen, Limit, Anbieter entfernt), gilt trotzdem; alles andere erst nach dem Speichern.",
                NamingStore.FileName => "Die Benennung (Vorlage, Hinweise, Absenderliste) konnte nicht gespeichert werden: {0}",
                SettingsStore.SearchesFile => "Die zuletzt benutzten Suchen konnten nicht gespeichert werden: {0}",
                McpSettings.FileName => "Die Einstellungen der KI-Programme (MCP) konnten nicht gespeichert werden: {0}",
                _ => "Die Einstellungen konnten nicht gespeichert werden: {0}",
            };
            Notify(L.F(message, error.Message), error: true);
        }
    }
}
