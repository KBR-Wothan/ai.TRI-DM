using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Aitri.Views;
using Avalonia.Controls;

namespace Aitri
{
    public sealed partial class UiHost
    {
        CheckWindow? _check;

        /// <summary>
        /// „Resilienz › Prüfen“ (Plan U3): eigenes Fenster für die gewählten Ordner und Dateien; ist es offen, übernimmt es die neue Auswahl
        /// und kommt nach vorn. Nur unter Windows (der Prüfkern ruft Windows direkt auf).
        /// </summary>
        public Task OpenCheckAsync(IReadOnlyList<string> paths)
        {
            if (!OperatingSystem.IsWindows())
            {
                Notify(L.T("Prüfen gibt es bisher nur unter Windows."), error: true);
                return Task.CompletedTask;
            }
            if (_check is { IsVisible: true } open)
            {
                if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
                open.SetPaths(paths);
                open.Activate();
                return Task.CompletedTask;
            }
            var w = new CheckWindow(paths, ShowInFilesAsync);
            w.Closed += (_, _) =>
            {
                if (ReferenceEquals(_check, w)) _check = null;
            };
            _check = w;
            w.Show();
            return Task.CompletedTask;
        }

        /// <summary>Das offene Prüffenster, sonst null (für Tests).</summary>
        internal CheckWindow? CheckWindow => _check is { IsVisible: true } w ? w : null;

        /// <summary>Befund „In Dateien zeigen“: der Ordner im aktiven Tab, der Cursor auf dem Eintrag; das Hauptfenster nach vorn.</summary>
        async Task ShowInFilesAsync(string dir, string name)
        {
            _window.BringToFront();
            await _rt.Ws.Active.Active.NavigateAsync(dir, select: name);
        }
    }
}
