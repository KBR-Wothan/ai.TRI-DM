using System;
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
        /// <summary>Strg+,: Einstellungsfenster; jede Änderung wirkt sofort (<see cref="ApplySetting"/>), die der KI nach dem Speichern (UiHost.Ki.cs).</summary>
        public async Task ShowSettingsAsync()
            => await _window.ShowOverlayAsync(new SettingsWindow(_rt.Services.Settings, _rt.Store.Place, SettingsWindow.InstalledFonts(), ApplySetting,
                PickProgramAsync, this, RunCommandAsync));

        /// <summary>Führt einen Befehl über den Router (und damit den CommandRunner) aus – für die Knöpfe der Einstellungen; wartet nicht auf sein Ende.</summary>
        Task RunCommandAsync(string id)
        {
            _window.Execute(id);
            return Task.CompletedTask;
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
            }
            _ = SaveSettingsAsync();
        }

        /// <summary>Tastenbelegung (Befehl app.keymap).</summary>
        public async Task ShowKeyMapAsync() => await _window.ShowOverlayAsync(new KeyMapWindow(_rt.Commands.All, this));

        /// <summary>Spaltenauswahl (Befehl view.columns): wirkt sofort in beiden Panels.</summary>
        public async Task ShowColumnsAsync()
            => await _window.ShowOverlayAsync(new ColumnsDialog(_rt.Services.Settings.Columns, columns =>
            {
                _rt.Services.Settings.Columns = columns.ToList();
                _window.ApplyListSettings();
                _ = SaveSettingsAsync();
            }));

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
                _ => "Die Einstellungen konnten nicht gespeichert werden: {0}",
            };
            Notify(L.F(message, error.Message), error: true);
        }
    }
}
