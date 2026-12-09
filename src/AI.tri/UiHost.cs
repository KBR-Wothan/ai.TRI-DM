using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Avalonia.Threading;

namespace Aitri
{
    /// <summary>
    /// Was die Befehle von der Oberfläche brauchen (<see cref="IUiHost"/>). Fertig: Meldungen, Beenden mit Rückfrage, Pfadeingabe,
    /// Befehlspalette, Schnellsprung, Favoriten, Laufwerksmenü, Musterabfrage und Befehlszeile. Die Dialoge für Dateioperationen,
    /// Einstellungen, Tastenbelegung, Aufträge und Spalten kommen noch; bis dahin antworten diese Mitglieder wie ein abgebrochener Dialog
    /// (null bzw. false) – der Befehl tut dann nichts.
    /// </summary>
    public sealed class UiHost : IUiHost
    {
        const string DefaultPattern = "*.*";
        const string FavoriteCommand = "nav.favorite";

        readonly MainWindow _window;
        readonly AppRuntime _rt;
        string _lastPattern = DefaultPattern;   // nur für diese Sitzung

        public UiHost(MainWindow window, AppRuntime rt)
        {
            _window = window;
            _rt = rt;
        }

        // ---- noch ohne Dialog: wie abgebrochen ----

        public Task ShowSettingsAsync() => Task.CompletedTask;
        public Task ShowKeyMapAsync() => Task.CompletedTask;
        public Task ShowQueueAsync() => Task.CompletedTask;
        public Task ShowColumnsAsync() => Task.CompletedTask;
        public Task<CopyRequest?> AskCopyAsync(CopyRequest proposal) => Task.FromResult<CopyRequest?>(null);
        public Task<bool> ConfirmDeleteAsync(DeleteSummary s, bool permanent, bool noRecycle) => Task.FromResult(false);
        public Task<string?> AskNameAsync(string title, string initial, Func<string, string?> validate) => Task.FromResult<string?>(null);
        public Task BeginInlineRenameAsync() => Task.CompletedTask;

        // ---- fertig ----

        /// <summary>Strg+P: Palette mit den jetzt ausführbaren Befehlen; der gewählte läuft danach über die Registry.</summary>
        public async Task ShowPaletteAsync()
        {
            CommandContext c = _window.NewContext();
            KeyMap keys = _window.Keys;
            var items = _rt.Commands.All
                .Where(d => d.InPalette && _rt.Commands.CanExecute(d.Id, c))
                .Select(d => new PaletteItem(d.Id, L.T(d.Name), L.T(d.Category), KeyDisplay.Of(keys, d.Id)))
                .ToList();
            if (await _window.ShowOverlayAsync(new CommandPalette(items, _rt.Commands.Recent.ToList())) is string id) _window.Execute(id);
        }

        /// <summary>Strg+G: Ordner aus Verlauf und Favoriten; Entf im Dialog entfernt Besuche.</summary>
        public async Task<string?> PickQuickJumpAsync()
            => await _window.ShowOverlayAsync(new QuickJumpDialog(_rt.Services.Visits, _rt.Services.Favorites, () => DateTime.UtcNow)) as string;

        /// <summary>Strg+D: Favoriten bearbeiten; mit OK übernommen und gleich gespeichert (nicht auf dem UI-Thread).</summary>
        public async Task EditFavoritesAsync()
        {
            Favorites favorites = _rt.Services.Favorites;
            var dialog = new FavoritesDialog(favorites.Items, _rt.Ws.Active.Active.Path, favorites.Comparer, FavoriteKeyLabel);
            List<Favorite>? result = await dialog.ShowAsync(_window);
            if (result == null) return;
            favorites.Items = result;
            await SaveFavoritesAsync(new Favorites { Items = new List<Favorite>(result) });
        }

        async Task SaveFavoritesAsync(Favorites snapshot)
        {
            SettingsStore store = _rt.Store;
            try
            {
                await Task.Run(() => store.Save(SettingsStore.FavoritesFile, snapshot));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // beim Beenden wird noch einmal gespeichert
                Notify(L.F("Die Favoriten konnten nicht gespeichert werden: {0}", ex.Message), error: true);
            }
        }

        /// <summary>Alt+F1 / Alt+F2: Laufwerksmenü am Panel der Seite.</summary>
        public async Task<string?> PickDriveAsync(Side side)
        {
            var menu = new DriveMenu(_rt.Platform.Fs, _rt.Services.Favorites, n => KeyDisplay.First(_window.Keys, FavoriteCommand + n));
            _window.AnchorToPanel(menu, side);
            return await _window.ShowOverlayAsync(menu) as string;
        }

        /// <summary>Num+ / Num−: Muster abfragen; Vorgabe ist das zuletzt benutzte (anfangs "*.*").</summary>
        public async Task<string?> AskPatternAsync(bool mark)
        {
            string title = mark ? L.T("Markieren nach Muster") : L.T("Markierung nach Muster aufheben");
            if (await _window.ShowOverlayAsync(new PatternPrompt(title, _lastPattern)) is not string pattern || string.IsNullOrWhiteSpace(pattern))
                return null;
            _lastPattern = pattern.Trim();
            return _lastPattern;
        }

        /// <summary>Strg+K, Strg+Enter, Strg+Umschalt+Enter: Fokus in die Befehlszeile, ggf. mit Text an der Einfügemarke.</summary>
        public Task FocusCommandLineAsync(string? insert)
        {
            _window.FocusCommandLine(insert);
            return Task.CompletedTask;
        }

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

        /// <summary>Taste des Favoriten n, wie die Belegung sie vorsieht (z. B. "Alt+3"), sonst die Ziffer.</summary>
        string FavoriteKeyLabel(int n) => KeyDisplay.First(_window.Keys, FavoriteCommand + n) ?? n.ToString(CultureInfo.InvariantCulture);
    }
}
