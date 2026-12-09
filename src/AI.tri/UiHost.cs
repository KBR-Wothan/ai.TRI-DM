using System;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Avalonia.Threading;

namespace Aitri
{
    /// <summary>
    /// Was die Befehle von der Oberfläche brauchen (<see cref="IUiHost"/>). Meldungen, Beenden, die Rückfrage beim Beenden und die
    /// Pfadeingabe sind fertig; die Dialoge für Palette, Schnellsprung, Favoriten, Laufwerke, Muster, Dateioperationen, Einstellungen,
    /// Tastenbelegung, Aufträge und Spalten sowie die Befehlszeile kommen nach und nach dazu. Bis dahin antworten diese Mitglieder
    /// wie ein abgebrochener Dialog (null bzw. false) – der Befehl tut dann nichts.
    /// </summary>
    public sealed class UiHost : IUiHost
    {
        readonly MainWindow _window;

        public UiHost(MainWindow window) { _window = window; }

        // ---- noch ohne Dialog: wie abgebrochen ----

        public Task ShowPaletteAsync() => Task.CompletedTask;
        public Task<string?> PickQuickJumpAsync() => Task.FromResult<string?>(null);
        public Task EditFavoritesAsync() => Task.CompletedTask;
        public Task<string?> PickDriveAsync(Side side) => Task.FromResult<string?>(null);
        public Task<string?> AskPatternAsync(bool mark) => Task.FromResult<string?>(null);
        public Task FocusCommandLineAsync(string? insert) => Task.CompletedTask;
        public Task ShowSettingsAsync() => Task.CompletedTask;
        public Task ShowKeyMapAsync() => Task.CompletedTask;
        public Task ShowQueueAsync() => Task.CompletedTask;
        public Task ShowColumnsAsync() => Task.CompletedTask;
        public Task<CopyRequest?> AskCopyAsync(CopyRequest proposal) => Task.FromResult<CopyRequest?>(null);
        public Task<bool> ConfirmDeleteAsync(DeleteSummary s, bool permanent, bool noRecycle) => Task.FromResult(false);
        public Task<string?> AskNameAsync(string title, string initial, Func<string, string?> validate) => Task.FromResult<string?>(null);
        public Task BeginInlineRenameAsync() => Task.CompletedTask;

        // ---- fertig ----

        /// <summary>Strg+L: Pfadleiste des aktiven Panels als Texteingabe (Enter wechselt, Esc bricht ab); wartet nicht auf die Eingabe.</summary>
        public Task FocusPathEditAsync()
        {
            _window.EditPath();
            return Task.CompletedTask;
        }

        /// <summary>Schließt das Hauptfenster; laufen noch Aufträge, fragt das Fenster vorher nach.</summary>
        public Task QuitAsync()
        {
            _window.Close();
            return Task.CompletedTask;
        }

        public void Notify(string message, bool error = false)
        {
            if (Dispatcher.UIThread.CheckAccess()) _window.ShowMessage(message, error);
            else Dispatcher.UIThread.Post(() => _window.ShowMessage(message, error));
        }

        /// <summary>Ja/Nein-Frage als Dialog über dem Hauptfenster; true = <paramref name="yes"/> gewählt.</summary>
        public Task<bool> ConfirmAsync(string message, string yes, string no, bool yesIsDefault)
            => ConfirmDialog.AskAsync(_window, message, yes, no, yesIsDefault);
    }
}
