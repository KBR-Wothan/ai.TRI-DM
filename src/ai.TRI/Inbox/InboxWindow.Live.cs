using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace Aitri.Inbox
{
    /// <summary>
    /// Belegeingang-Fenster, Teil Live-Aktualisierung (Konzept 5.8): überwacht Transfer- und Fehlerordner des gezeigten Jobs (auch die bisherigen,
    /// solange vermerkt) und den Job-Ordner mit Transfer.json (<see cref="IShell.Watch"/>). Gibt es einen Ordner noch nicht, wird der übergeordnete
    /// überwacht – entsteht er, wird neu geladen und er selbst überwacht. Eine Änderung – auch aus einem Lauf im Infobereich-Prozess oder einem
    /// anderen Fenster – lädt die Liste neu, gedrosselt: höchstens alle 300 ms, über genau einen wartenden Auftrag auf dem UI-Thread. Welche
    /// Ordner es gibt, prüft das Laden im Hintergrund; die Überwachung entsteht ebenfalls im Hintergrund (ein Netzlaufwerk kann hängen).
    /// </summary>
    public partial class InboxWindow
    {
        /// <summary>So lange sammelt das Fenster Änderungen, bevor es neu lädt.</summary>
        internal static readonly TimeSpan ReloadDelay = TimeSpan.FromMilliseconds(300);

        readonly object _watchLock = new();
        readonly Dispatcher _ui = Dispatcher.UIThread;
        List<IDirWatcher> _watchers = new();
        int _watchGen;
        string? _watchKey;
        bool _reloadPending;

        /// <summary>
        /// Die zu überwachenden Ordner des Jobs: Transfer, Fehler, Job-Ordner und bisherige Ordner – fehlt einer, sein übergeordneter (falls es den
        /// gibt). Liest das Dateisystem – im Hintergrund.
        /// </summary>
        static IReadOnlyList<string> WatchedDirs(IFileSystem fs, InboxJob job, string jobDir)
        {
            var wanted = new List<string> { job.TransferPath(), job.ErrorPath(), jobDir };
            if (job.Legacy?.Transfer is { Length: > 0 } t) wanted.Add(t);
            if (job.Legacy?.Error is { Length: > 0 } e) wanted.Add(e);
            var result = new List<string>();
            foreach (string dir in wanted)
            {
                string? use = Exists(fs, dir) ? dir : FsPath.Parent(dir) is { } parent && Exists(fs, parent) ? parent : null;
                if (use != null && !result.Contains(FsPath.Normalize(use), fs.NameComparer)) result.Add(FsPath.Normalize(use));
            }
            return result;

            static bool Exists(IFileSystem fs, string dir)
            {
                try { return fs.Stat(dir) is { IsDir: true }; }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { return false; }
            }
        }

        /// <summary>Überwachung auf diese Ordner umstellen (im Hintergrund).</summary>
        void Watch(IReadOnlyList<string> dirs)
        {
            StopWatching();
            if (_host is not { } host || dirs.Count == 0) return;
            int gen;
            lock (_watchLock) gen = _watchGen;
            IShell shell = host.Platform.Shell;
            _ = Task.Run(() =>
            {
                var started = new List<IDirWatcher>();
                foreach (string dir in dirs)
                {
                    try
                    {
                        IDirWatcher w = shell.Watch(dir);
                        w.Changed += _ => ScheduleReload();
                        started.Add(w);
                    }
                    catch (Exception ex)
                    {
                        // bewusst jede Ausnahme: ohne Überwachung bleibt die Liste nur ohne Live-Aktualisierung (Neuladen mit jeder Aktion)
                        Trace.TraceWarning(@"InboxWindow: Ordner nicht überwacht: " + ex.GetType().Name);
                    }
                }
                lock (_watchLock)
                {
                    if (gen == _watchGen && !_closed)
                    {
                        _watchers = started;
                        return;
                    }
                }
                foreach (IDirWatcher w in started) w.Dispose();   // inzwischen ein anderer Job oder geschlossen
            });
        }

        void StopWatching()
        {
            List<IDirWatcher> old;
            lock (_watchLock)
            {
                _watchGen++;
                old = _watchers;
                _watchers = new List<IDirWatcher>();
            }
            foreach (IDirWatcher w in old) w.Dispose();
        }

        /// <summary>Eine Änderung (beliebiger Thread): neu laden in höchstens <see cref="ReloadDelay"/>; mehrere zählen einmal.</summary>
        void ScheduleReload()
        {
            _ui.Post(() =>
            {
                if (_reloadPending || _closed) return;
                _reloadPending = true;
                _ = ReloadLaterAsync();
            });
        }

        async Task ReloadLaterAsync()
        {
            try
            {
                await Task.Delay(ReloadDelay);
            }
            finally
            {
                _reloadPending = false;
            }
            if (!_closed) await LoadAsync();
        }
    }
}
