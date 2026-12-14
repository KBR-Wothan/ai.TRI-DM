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
    /// Oberfläche, MCP-Teil: die Einstellungen „KI-Programme (MCP)“ (<see cref="McpSettingsWindow"/>, Host <see cref="IMcpSettingsHost"/>) und das
    /// Fenster „MCP-Verlauf“ (<see cref="McpHistoryWindow"/>). mcp.json wird wie alle Einstellungen im Hintergrund und der Reihe nach gespeichert
    /// (<see cref="SettingsSaver"/>); der Infobereich liest sie bei der nächsten Anfrage. Alles mit Dateien, Belegdaten und der Konfiguration von
    /// Claude Desktop läuft im Hintergrund.
    /// </summary>
    public sealed partial class UiHost : IMcpSettingsHost
    {
        /// <summary>Befehl mcp.settings: die Einstellungen „KI-Programme (MCP)“.</summary>
        public async Task ShowMcpSettingsAsync() => await _window.ShowOverlayAsync(new McpSettingsWindow(this));

        /// <summary>Befehl mcp.history: das Fenster „MCP-Verlauf“ (der Verlauf im Einstellungsort).</summary>
        public async Task ShowMcpHistoryAsync()
            => await _window.ShowOverlayAsync(new McpHistoryWindow(new McpHistory(_rt.Store.Place.Dir, () => DateTime.UtcNow), () => DateTime.UtcNow, PickCsvAsync));

        /// <summary>Dateidialog zum Speichern der CSV-Datei des Verlaufs; liefert den lokalen Pfad (sonst null, mit Meldung).</summary>
        async Task<string?> PickCsvAsync(string suggested)
        {
            IStorageFile? file = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = L.T("MCP-Verlauf exportieren"),
                SuggestedFileName = suggested,
                DefaultExtension = @"csv",
                FileTypeChoices = [new FilePickerFileType(L.T("CSV-Datei")) { Patterns = [@"*.csv"] }],
                ShowOverwritePrompt = true,
            });
            if (file == null) return null;
            using (file)
            {
                string? path = file.TryGetLocalPath();
                if (path == null) Notify(L.T("Nur Dateien mit einem lokalen Pfad lassen sich verwenden."), error: true);
                return path;
            }
        }

        // ---- IMcpSettingsHost ----

        Task<McpSettings> IMcpSettingsHost.LoadAsync()
        {
            SettingsStore store = _rt.Store;
            return Task.Run(() => McpSettings.Repair(store.Load<McpSettings>(McpSettings.FileName)));
        }

        Task IMcpSettingsHost.SaveAsync(McpSettings snapshot) => SaveAsync(McpSettings.FileName, snapshot);

        bool IMcpSettingsHost.CanSave => _rt.Store.Place.CanSave;

        string IMcpSettingsHost.ExePath => _rt.ExePath;

        StringComparer IMcpSettingsHost.Names => _rt.Platform.Fs.NameComparer;

        Task<ClaudeTarget?> IMcpSettingsHost.FindClaudeAsync()
        {
            (string appData, string local) = _rt.ClaudeDirs;
            return Task.Run(() => ClaudeDesktopConfig.Target(ClaudeDesktopConfig.Candidates(appData, local)));
        }

        Task<IReadOnlyList<string>> IMcpSettingsHost.ClientsAsync()
        {
            string dir = _rt.Store.Place.Dir;
            return Task.Run<IReadOnlyList<string>>(() => DocStore.ReadOnly(dir).All().Select(d => d.Client)
                .Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        }

        Task<IReadOnlyList<string>> IMcpSettingsHost.ShareProblemsAsync(IReadOnlyList<McpShare> shares)
        {
            IFileSystem fs = _rt.Platform.Fs;
            return Task.Run(() => new ShareGuard(fs, shares).Problems);
        }

        /// <summary>Der Ordner des aktiven Panels; im Listen- oder zip-Tab keiner (mit Grund).</summary>
        string? IMcpSettingsHost.CurrentFolder(out string? whyNot)
        {
            PanelTab tab = _rt.Ws.Active.Active;
            if (tab.IsList)
            {
                whyNot = L.T("Das aktive Panel zeigt eine Liste oder ein zip – dort lässt sich kein Ordner freigeben. Erst einen Ordner öffnen.");
                return null;
            }
            whyNot = null;
            return tab.Path;
        }

        Task<string?> IMcpSettingsHost.PickFolderAsync() => ((ISearchSettingsHost)this).PickFolderAsync();

        Task<bool> IMcpSettingsHost.ConfirmAsync(string message, string yes, string no) => ConfirmAsync(message, yes, no, yesIsDefault: false);

        void IMcpSettingsHost.OpenHistory() => _window.Execute(McpCommands.HistoryId);

        Task IMcpSettingsHost.ClearHistoryAsync()
        {
            string dir = _rt.Store.Place.Dir;
            return Task.Run(() => new McpHistory(dir, () => DateTime.UtcNow).Clear());
        }
    }
}
