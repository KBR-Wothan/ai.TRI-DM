using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using Aitri.Resilienz;
using Aitri.Views;
using Avalonia.Controls;

namespace Aitri
{
    public sealed partial class UiHost
    {
        CheckWindow? _check;

        /// <summary>
        /// „Resilienz › Prüfen“ (Plan U3): eigenes Fenster für die gewählten Ordner und Dateien; ist es offen, übernimmt es die neue Auswahl
        /// und kommt nach vorn. <paramref name="startHints"/> (<c>check.kiHints</c>): danach die KI-Aufräum-Hinweise holen, sobald die Auswahl
        /// eingelesen ist. Nur unter Windows (der Prüfkern ruft Windows direkt auf).
        /// </summary>
        public Task OpenCheckAsync(IReadOnlyList<string> paths, bool startHints = false)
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
                if (startHints) open.StartHints();
                open.Activate();
                return Task.CompletedTask;
            }
            var w = new CheckWindow(paths, new CheckHost(this));
            w.Closed += (_, _) =>
            {
                if (ReferenceEquals(_check, w)) _check = null;
            };
            _check = w;
            if (startHints) w.StartHints();
            w.Show();
            return Task.CompletedTask;
        }

        /// <summary>Das offene Prüffenster, sonst null (für Tests).</summary>
        internal CheckWindow? CheckWindow => _check is { IsVisible: true } w ? w : null;

        /// <summary>Was das Prüffenster von ai.TRI bekommt (In Dateien zeigen, Begriffe aus Benennung, KI, Rückgängig, Änderungen).</summary>
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        sealed class CheckHost(UiHost ui) : ICheckHost
        {
            public Task ShowInFilesAsync(string dir, string name) => ui.ShowInFilesAsync(dir, name);
            public Task<IReadOnlyList<KeyValuePair<string, string>>> TermsAsync() => ui.CheckTermsAsync();
            public KiService? Ki => ui._rt.Services.Ki;
            public bool KiAvailable(KiFeature f) => ui.Ki.IsAvailable(f);
            public Task<KiResult?> SendKiAsync(KiRequest r, CancellationToken ct, Action<string>? failed = null, Window? owner = null)
                => ui.Ki.SendAsync(r, ct, failed, confirm: owner == null ? null : (f, _, description, limit, canRemember) => ConfirmKiSendAsync(owner, f, description, limit, canRemember, ct));
            public UndoJournal? Undo => ui._rt.Services.Undo;
            public IFileSystem Fs => ui._rt.Platform.Fs;
            public void Changed(IReadOnlyList<PathChange> changes)
            {
                // das Prüffenster liest danach ohnehin neu ein und speichert die Befundliste neu
                _checkReporting = true;
                try { ui._rt.Services.Changes.Report(changes); }
                finally { _checkReporting = false; }
            }
            public KeyMap Keys => ui._window.Keys;

            public Job? DeletePermanent(IReadOnlyList<string> paths)
            {
                if (ui._rt.Services.Queue is not { } queue) return null;
                var job = new DeleteJob(ui._rt.Platform, paths, permanent: true, ui._rt.Services.Undo);
                queue.Enqueue(job);
                return job;
            }
        }

        [ThreadStatic] static bool _checkReporting;

        /// <summary>
        /// Eigene Änderungen (Aufträge wie Kopieren, Verschieben, Löschen; Umbenennen in der Liste): gespeicherte Befundlisten der betroffenen Ordner verwerfen,
        /// damit „Prüfen“ dort nicht einen überholten Stand zeigt. Im Hintergrund; von jedem Thread.
        /// </summary>
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        static void DropCheckCaches(IReadOnlyList<PathChange> changes)
        {
            if (_checkReporting) return;
            var paths = changes.SelectMany(c => c.To == null ? new[] { c.From } : new[] { c.From, c.To }).ToList();
            _ = Task.Run(() => ScanCache.DropAffected(paths));
        }

        /// <summary>
        /// Begriffe aus Einstellungen → Benennung fürs Kürzen. Beim ersten Mal kommen die Abkürzungen der ArchiveManager-Werksliste dazu
        /// (Entscheidung des Urhebers 2026-12-14; eigene Einträge bleiben, vermerkt in resilienz.ini). Vom UI-Thread aufrufen.
        /// </summary>
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        async Task<IReadOnlyList<KeyValuePair<string, string>>> CheckTermsAsync()
        {
            var naming = new NamingStore(_rt.Store);
            var (_, senders) = await LoadNamingAsync(naming);
            if (!Resilienz.Settings.ReadOnly && _rt.Store.Place.CanSave && !Resilienz.Settings.GetBool(Abbr.KeyFactoryMoved, false))
            {
                SenderList before = senders.Clone();
                int added = 0;
                foreach (KeyValuePair<string, string> t in Abbr.FactoryTerms())
                    if (!senders.Contains(t.Key)) { senders.Add(t.Key, t.Value, term: true); added++; }
                if (added > 0)
                {
                    SenderList edited = senders;
                    _namingSaved = _rt.Saver.SaveAsync(NamingStore.FileName, () => naming.SaveSenders(edited, before));
                    await _namingSaved;
                }
                Resilienz.Settings.Set(Abbr.KeyFactoryMoved, true);
                // Schreiben im Hintergrund: der Einstellungsordner kann auf einem hängenden Netzlaufwerk liegen (Save sperrt selbst)
                await Task.Run(Resilienz.Settings.Save);
            }
            return senders.Terms.Select(t => new KeyValuePair<string, string>(t.Long, t.Short)).ToList();
        }

        /// <summary>Befund „In Dateien zeigen“: der Ordner im aktiven Tab, der Cursor auf dem Eintrag; das Hauptfenster nach vorn.</summary>
        async Task ShowInFilesAsync(string dir, string name)
        {
            _window.BringToFront();
            await _rt.Ws.Active.Active.NavigateAsync(dir, select: name);
        }
    }
}
