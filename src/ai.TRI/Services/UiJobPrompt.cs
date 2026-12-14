using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Avalonia.Threading;

namespace Aitri
{
    /// <summary>
    /// Rückfragen der Aufträge (Konflikt, Fehler, zu wenig Platz, Ja/Nein vor dem Start) als Dialoge über dem Hauptfenster. Nicht modal: eine Frage hält nur
    /// ihren Auftrag an, die Oberfläche bleibt bedienbar.
    /// <list type="bullet">
    /// <item>Fragen kommen von Hintergrundthreads und werden auf dem UI-Thread der Reihe nach gezeigt – immer nur eine, und nur, wenn
    /// gerade keine andere Überlagerung offen ist. Jeder Dialog trägt den Titel seines Auftrags und ignoriert Eingaben während der
    /// Doppelklickzeit des Systems, mindestens 300 ms (<see cref="Overlay.PromptInputGuard"/>): ein Doppelklick oder eine wiederholte
    /// Taste beantwortet nie die nächste Frage.</item>
    /// <item>Esc oder ein Klick daneben schließt den Dialog, ohne zu antworten: der Auftrag wartet weiter („wartet auf Antwort“ in der
    /// Auftragsanzeige, <see cref="Reopen"/> holt den Dialog zurück). Verdrängt eine andere Überlagerung den Dialog, kommt er danach von
    /// selbst wieder.</item>
    /// <item>Wartet ein Auftrag nicht mehr auf die Antwort (abgebrochen, beendet), schließt sein Dialog sich; die Frage ist dann im Kern
    /// schon beantwortet (Abbruch).</item>
    /// </list>
    /// Vor <see cref="Attach"/> (noch kein Fenster) bleiben Fragen liegen.
    /// </summary>
    public sealed class UiJobPrompt : IJobPrompt
    {
        sealed class Pending(Job job, Func<Overlay> create)
        {
            public Job Job { get; } = job;
            public Func<Overlay> Create { get; } = create;
            public TaskCompletionSource<object> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public Overlay? Shown;
            public bool Dismissed, Done;
        }

        readonly IFileSystem _fs;
        // beim Anlegen (UI-Thread) festgehalten: Aufträge melden sich aus dem Hintergrund, und Dispatcher.UIThread legte dort einen neuen an,
        // wenn es (in kopflosen Tests zwischen zwei Tests) gerade keinen gibt
        readonly Dispatcher _ui = Dispatcher.UIThread;
        readonly List<Pending> _pending = new();   // nur UI-Thread
        OverlayHost? _host;
        JobQueue? _queue;
        Pending? _shown;
        bool _showPosted;
        int _open;          // offene Fragen (von jedem Thread gelesen)
        int _checkPosted;   // 1 = Prüfung auf erledigte Fragen ist eingeplant

        public UiJobPrompt(IFileSystem fs) => _fs = fs;

        /// <summary>Wie viele Dialoge bisher gezeigt wurden (für Tests).</summary>
        internal int ShownCount { get; private set; }

        /// <summary>Verbindet mit der Fläche für Überlagerungen und der Warteschlange (UI-Thread).</summary>
        public void Attach(OverlayHost host, JobQueue queue)
        {
            Detach();
            _host = host;
            _queue = queue;
            host.Closed += ScheduleShow;
            queue.Changed += OnJobChanged;
            ScheduleShow();
        }

        /// <summary>Löst die Verbindung (Fenster geschlossen); offene Fragen bleiben, bis ihre Aufträge enden.</summary>
        public void Detach()
        {
            if (_host != null) _host.Closed -= ScheduleShow;
            if (_queue != null) _queue.Changed -= OnJobChanged;
            _host = null;
            _queue = null;
        }

        public Task<ConflictAnswer> AskConflictAsync(Job j, ConflictInfo c)
            => AskAsync<ConflictAnswer>(j, () => new ConflictDialog(j, c, _fs.ValidateName));

        public Task<ErrorAnswer> AskErrorAsync(Job j, ErrorInfo e) => AskAsync<ErrorAnswer>(j, () => new ErrorDialog(j, e, ExplainFor(j, e)));

        /// <summary>
        /// Erklär-Weg für den Fehlerdialog („Erklären (KI)“, Stand 4.1), gesetzt von der Oberfläche; null = kein Knopf. Gefragt wird beim Zeigen
        /// des Dialogs (UI-Thread) – liefert er für diesen Fehler null (Funktion nicht eingerichtet), fehlt der Knopf.
        /// </summary>
        internal Func<Job, ErrorInfo, Func<CancellationToken, Task<KiExplanation?>>?>? Explain { get; set; }

        Func<CancellationToken, Task<KiExplanation?>>? ExplainFor(Job j, ErrorInfo e) => Explain?.Invoke(j, e);


        public Task<bool> AskLowSpaceAsync(Job j, long missingBytes) => AskAsync<bool>(j, () => new LowSpaceDialog(j, missingBytes));

        /// <summary>Ja/Nein-Frage vor dem Start (z. B. „zip-Bombe“): dieselbe Rückfrage wie bei zu wenig Platz, Standard Nein.</summary>
        public Task<bool> AskYesNoAsync(Job j, JobQuestion q) => AskAsync<bool>(j, () => new LowSpaceDialog(j, q));

        /// <summary>Holt den Dialog der offenen Frage dieses Auftrags nach vorn (UI-Thread). Ohne offene Frage: nichts.</summary>
        public void Reopen(Job j)
        {
            DropStale();
            Pending? p = _pending.Find(x => ReferenceEquals(x.Job, j));
            if (p == null || _host == null) return;
            p.Dismissed = false;
            if (p.Shown != null)
            {
                p.Shown.FocusInitial();
                return;
            }
            // eine andere Rückfrage weicht und kommt danach wieder; eine andere Überlagerung (Nutzer) bleibt, die Frage folgt ihr
            if (_host.Current == null || _shown != null) _ = ShowAsync(p);
        }

        async Task<T> AskAsync<T>(Job j, Func<Overlay> create)
        {
            var p = new Pending(j, create);
            Interlocked.Increment(ref _open);
            _ui.Post(() =>
            {
                _pending.Add(p);
                ScheduleShow();
            });
            return (T)await p.Answer.Task.ConfigureAwait(false);
        }

        /// <summary>Hintergrund: ein Auftrag hat sich geändert. Wartet einer nicht mehr auf die Antwort, wird sein Dialog geschlossen.</summary>
        void OnJobChanged(Job j)
        {
            if (Volatile.Read(ref _open) == 0 || Interlocked.Exchange(ref _checkPosted, 1) == 1) return;
            _ui.Post(() =>
            {
                Volatile.Write(ref _checkPosted, 0);
                DropStale();
            }, DispatcherPriority.Background);
        }

        /// <summary>Nächste Frage zeigen, sobald der UI-Thread frei ist (nach dem Schließen einer Überlagerung, nach einer neuen Frage).</summary>
        void ScheduleShow()
        {
            if (_showPosted) return;
            _showPosted = true;
            _ui.Post(() =>
            {
                _showPosted = false;
                ShowNext();
            }, DispatcherPriority.Background);
        }

        void ShowNext()
        {
            DropStale();
            if (_host == null || _host.Current != null) return;   // eine andere Überlagerung ist offen: Closed meldet sich wieder
            Pending? next = _pending.Find(p => !p.Dismissed);
            if (next != null) _ = ShowAsync(next);
        }

        async Task ShowAsync(Pending p)
        {
            OverlayHost host = _host!;
            Overlay dialog;
            object? result;
            try
            {
                dialog = p.Create();
                p.Shown = dialog;
                _shown = p;
                ShownCount++;
                result = await host.ShowAsync(dialog);
            }
            catch (Exception ex)
            {
                // ein Dialog, der sich nicht zeigen lässt, darf den Auftrag nicht ewig warten lassen: wie „später antworten“
                Trace.TraceError("UiJobPrompt: " + ex);
                p.Shown = null;
                if (ReferenceEquals(_shown, p)) _shown = null;
                p.Dismissed = true;
                return;
            }
            if (ReferenceEquals(p.Shown, dialog)) p.Shown = null;
            if (ReferenceEquals(_shown, p)) _shown = null;
            if (result != null)
            {
                Resolve(p, result);
                return;
            }
            // ohne Antwort zu: verdrängt → kommt nach der anderen Überlagerung wieder; Esc/Klick daneben → später über die Auftragsanzeige
            if (!p.Done && !dialog.WasDisplaced) p.Dismissed = true;
        }

        void Resolve(Pending p, object answer)
        {
            if (p.Done) return;
            p.Done = true;
            _pending.Remove(p);
            Interlocked.Decrement(ref _open);
            p.Answer.TrySetResult(answer);
        }

        /// <summary>Fragen von Aufträgen, die nicht mehr warten (abgebrochen, beendet), entfernen und ihre Dialoge schließen.</summary>
        void DropStale()
        {
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                Pending p = _pending[i];
                if (p.Job.State == JobState.WaitingForAnswer) continue;
                p.Done = true;
                _pending.RemoveAt(i);
                Interlocked.Decrement(ref _open);
                p.Answer.TrySetCanceled();   // der Kern hat die Frage schon selbst beendet
                p.Shown?.Cancel();
            }
        }
    }
}
