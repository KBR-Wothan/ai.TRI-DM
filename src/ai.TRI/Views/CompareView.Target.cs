using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace Aitri.Views
{
    /// <summary>
    /// Zielvergleich in der Vergleichsansicht (Spec 4.10, U16): Quellen eines Jobs mit Zielen ↔ eines seiner Ziele (<see cref="ITargetCompareSource"/>),
    /// Überlagerung wie beim Ordnervergleich, aber <b>nur lesen</b>: Titel „Vergleich {Quelle} ↔ {Ziel} (nur lesen)“, kein Angleichen (Leertaste,
    /// Strg+T, Strg+Eingabe, Strg+Z sind aus), kein Betrachter (die Seiten sind keine Ordner hier). F5 (bzw. die Taste von <c>file.copy</c>) mit
    /// einer Zeile auf der Zielseite: „Kopie holen“ – <see cref="FetchDialog"/> mit Zielordner (Vorgabe: Ordner des aktiven Panels), dann ein Auftrag
    /// der Warteschlange (<see cref="FetchQueueJob"/>); danach liest das Panel mit diesem Ordner neu. Auf der Quellseite tut F5 nichts (nur ein
    /// Hinweis). Alles, was liest, läuft im Hintergrund.
    /// </summary>
    public partial class CompareView
    {
        const string CopyCommand = @"file.copy";

        ITargetCompareSource? _target;
        string _targetProgress = "";
        Func<string?> _activeFolder = () => null;
        Action<string> _fetched = _ => { };
        // nur der Dialog von „Kopie holen“ (nicht der Auftrag danach): solange er offen ist, kein zweiter
        Task _fetch = Task.CompletedTask;
        // eingereihte Aufträge, deren Ende (Meldung, Panel neu lesen) noch aussteht
        readonly List<Task> _fetchJobs = [];

        /// <summary>Für den Zielvergleich: der Ordner des aktiven Panels (Vorgabe für „Kopie holen“) und wer nach dem Holen neu liest.</summary>
        public void InitTarget(Func<string?> activeFolder, Action<string> fetched)
        {
            _activeFolder = activeFolder ?? throw new ArgumentNullException(nameof(activeFolder));
            _fetched = fetched ?? throw new ArgumentNullException(nameof(fetched));
        }

        /// <summary>Der offene Zielvergleich (für Tests); null beim Ordnervergleich oder geschlossen.</summary>
        internal ITargetCompareSource? TargetSource => _target;

        /// <summary>Nur für Tests: der Dialog des letzten „Kopie holen“ ist zu (und sein Auftrag gegebenenfalls eingereiht).</summary>
        internal Task FetchCompletion => _fetch;

        /// <summary>Nur für Tests: alle eingereihten Aufträge von „Kopie holen“ sind fertig (Meldung, Panel neu gelesen).</summary>
        internal Task FetchJobsDone => Task.WhenAll(_fetchJobs.ToArray());

        /// <summary>
        /// Zeigt die Ansicht mit dem Zielvergleich und lädt ihn im Hintergrund (ein laufender Vergleich wird abgebrochen). Nur lesen.
        /// </summary>
        public void OpenTarget(ITargetCompareSource source)
        {
            ArgumentNullException.ThrowIfNull(source);
            _run?.Cancel();
            var run = _run = new Run(_list = new CompareList(source.LeftTitle, source.RightTitle, new CompareOptions(true, false, false, false, [])));
            _target = source;
            _targetProgress = "";
            _shown = [];
            _selected = 0;
            _side = Side.Left;
            _items = [];
            _byRow.Clear();
            _template = SyncTemplate.BothComplete;
            LeftHead.Text = L.T("Quelle");
            RightHead.Text = L.T("Ziel");
            IsVisible = true;
            _ = RunTargetAsync(run, source);
            Refresh();
        }

        /// <summary>Zurück zum Ordnervergleich (Spaltenköpfe, kein Ziel).</summary>
        void LeaveTarget()
        {
            _target = null;
            _targetProgress = "";
            LeftHead.Text = L.T("Links");
            RightHead.Text = L.T("Rechts");
        }

        async Task RunTargetAsync(Run run, ITargetCompareSource source)
        {
            CompareRunState state;
            IReadOnlyList<CompareRow>? sorted = null;
            string? failure = null;
            try
            {
                IReadOnlyList<CompareRow> rows = await source.LoadAsync(new Callback<string>(text =>
                {
                    Volatile.Write(ref _targetProgress, text ?? "");
                    _dispatcher.Post(() => { if (ReferenceEquals(run, _run) && run.List.IsRunning) Refresh(); }, DispatcherPriority.Background);
                }), run.Cts.Token);
                state = CompareRunState.Done;
                sorted = await Task.Run(() => CompareList.Sort(rows));
            }
            catch (OperationCanceledException) when (run.Cts.IsCancellationRequested)
            {
                state = CompareRunState.Cancelled;
            }
            catch (Exception x)
            {
                Trace.TraceWarning(@"Zielvergleich: " + x);
                state = CompareRunState.Failed;
                failure = x.Message;
            }
            finally
            {
                run.Dispose();
            }
            run.List.Finish(state, sorted, failure, sorted: sorted != null);
            if (!ReferenceEquals(run, _run)) return;
            Refresh();
            // Hinweise des Kerns (z. B. ein Name am Ziel mehrfach – die Ansicht zeigt nur einen): als Meldung, sonst gingen sie verloren (Review T12 M1)
            if (state == CompareRunState.Done && source.Warnings is { Count: > 0 } warnings) _ui?.Notify(string.Join(Environment.NewLine, warnings));
        }

        /// <summary>„Vergleich {Quelle} ↔ {Ziel} (nur lesen)“.</summary>
        static string TargetTitle(ITargetCompareSource s) => L.F("Vergleich {0} ↔ {1} (nur lesen)", s.LeftTitle, s.RightTitle);

        /// <summary>Kopfzeile im Lauf: was die Quelle gerade tut; danach die Zähler wie beim Ordnervergleich.</summary>
        string? TargetStatus(CompareList list)
        {
            if (_target == null || !list.IsRunning) return null;
            string now = Volatile.Read(ref _targetProgress);
            return now.Length > 0 ? now : L.T("liest Quellen und Ziel …");
        }

        string TargetHint()
        {
            KeyMap k = _keys();
            Mods cmd = k.Template == KeyMapTemplates.Mac ? Mods.Meta : Mods.Ctrl;
            string fetch = KeyDisplay.First(k, CopyCommand) is { } copy && copy != @"F5" ? @"F5 / " + copy : @"F5";
            return L.F("Nur lesen · ↑ ↓ Bild↑ Bild↓ Pos1 Ende: wählen · → ← Eingabe: Ordner auf/zu · Tab: Seite wechseln · {0} auf der Zielseite: Kopie holen … · {1}: kopieren · {2}: als CSV speichern · {3} … {4}: Filter · Esc: abbrechen bzw. schließen",
                fetch, new KeyChord(cmd, @"C").Display(KeyDisplay.Mac), new KeyChord(cmd, @"S").Display(KeyDisplay.Mac),
                new KeyChord(Mods.Alt, @"D0").Display(KeyDisplay.Mac), new KeyChord(Mods.Alt, @"D9").Display(KeyDisplay.Mac));
        }

        /// <summary>
        /// Tasten, die im Zielvergleich anders sind: F5 (Kopie holen), Angleichen und Betrachter aus. True = erledigt (auch: still verschluckt);
        /// false = wie beim Ordnervergleich weiter.
        /// </summary>
        bool HandleTargetKey(KeyEventArgs e)
        {
            KeyModifiers m = e.KeyModifiers;
            bool cmd = m is KeyModifiers.Control or KeyModifiers.Meta;
            if (IsFetchKey(e))
            {
                // der Dialog ist modal – kommt die Taste trotzdem an, sagt sie, warum nichts geschieht
                if (_fetch.IsCompleted) _fetch = FetchAsync();
                else _ui?.Notify(L.T("Der Dialog „Kopie holen“ ist noch offen."));
                return true;
            }
            bool sync = (m == KeyModifiers.None && e.Key == Key.Space) || (m == KeyModifiers.Shift && e.Key == Key.Space)
                || (cmd && e.Key is Key.Enter or Key.Return or Key.T or Key.Z);
            if (sync)
            {
                _ui?.Notify(L.T("Der Zielvergleich ist nur zum Lesen – angeglichen wird mit einem Lauf des Jobs, zurückgeholt mit „Kopie holen“ (F5)."));
                return true;
            }
            if (IsViewKey(e))
            {
                _ui?.Notify(L.T("Im Zielvergleich lässt sich nichts ansehen – mit „Kopie holen“ (F5) eine Kopie in einen eigenen Ordner holen."));
                return true;
            }
            return false;
        }

        bool IsFetchKey(KeyEventArgs e)
        {
            if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.F5) return true;
            // eine Taste von file.copy, die die Ansicht selbst belegt (Strg+C kopieren, Strg+S als CSV, Alt+0 … Alt+9 Filter), bleibt bei der
            // Ansicht (Review T12 M6)
            return !IsOwnChord(e) && AvaloniaKeys.ToChord(e) is { } chord && _keys().Effective(CopyCommand).Contains(chord);
        }

        /// <summary>Tasten, die die Vergleichsansicht selbst belegt (siehe <see cref="TargetHint"/>).</summary>
        static bool IsOwnChord(KeyEventArgs e)
        {
            KeyModifiers m = e.KeyModifiers;
            if (m is KeyModifiers.Control or KeyModifiers.Meta && e.Key is Key.C or Key.S) return true;
            return m == KeyModifiers.Alt && e.Key >= Key.D0 && e.Key <= Key.D9;
        }

        /// <summary>
        /// „Kopie holen“: nur mit einer Zeile auf der Zielseite, die es dort gibt. Dialog mit Zielordner (Vorgabe: aktives Panel), dann ein Auftrag
        /// der Warteschlange; nach dem Ende Meldung und Neu lesen des Panels mit diesem Ordner.
        /// </summary>
        async Task FetchAsync()
        {
            if (_ui == null || _target is not { } source || _list == null) return;
            IUiHost ui = _ui;
            if (_side != Side.Right)
            {
                ui.Notify(L.T("„Kopie holen“ geht von der Zielseite: mit Tab dorthin wechseln und eine Zeile wählen."));
                return;
            }
            if (Current?.Row.Right is not { Length: > 0 } rel)
            {
                ui.Notify(L.T("Auf der Zielseite gibt es den Eintrag nicht – nichts zu holen."));
                return;
            }
            if (_services?.Queue is not { } queue)
            {
                ui.Notify(L.T("Aufträge lassen sich hier nicht abarbeiten."), error: true);
                return;
            }
            int cut = rel.LastIndexOf('/');
            string baseRel = cut < 0 ? "" : rel[..cut], name = cut < 0 ? rel : rel[(cut + 1)..];
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            string? dir;
            try { dir = await new FetchDialog(source, rel, _activeFolder() ?? "").ShowDialog<string?>(owner); }
            catch (Exception x)
            {
                Trace.TraceError(@"Kopie holen, Dialog: " + x);
                ui.Notify(x.Message, error: true);
                return;
            }
            finally { FocusList(); }
            if (dir == null) return;
            var job = new FetchQueueJob(source.RightTitle, rel, dir,
                (progress, ct) => source.FetchAsync(baseRel, [name], dir, progress, ct));
            queue.Enqueue(job);
            ui.Notify(L.F("„{0}“ gestartet – Fortschritt und Abbruch in der Warteschlange.", job.Title));
            // das Ende des Auftrags wird nicht abgewartet: F5 geht gleich wieder (die nächste Zeile, auch wenn das Ziel langsam ist)
            _fetchJobs.RemoveAll(t => t.IsCompleted);
            _fetchJobs.Add(FinishFetchAsync(job, dir, ui));
        }

        /// <summary>Nach dem Ende eines eingereihten Auftrags (auf dem UI-Thread): Meldung und Neu lesen des Panels mit dem Zielordner.</summary>
        async Task FinishFetchAsync(FetchQueueJob job, string dir, IUiHost ui)
        {
            try
            {
                await job.Completion;   // endet immer (der Zustand sagt, wie)
                ui.Notify(job.ResultText, error: job.State is JobState.Failed);
                // auch nach einem Fehler beim Ablegen können schon Dateien dort liegen: das Panel liest in jedem Fall neu
                _fetched(dir);
            }
            catch (Exception x)
            {
                // niemand wartet auf diese Aufgabe (F5 geht gleich wieder): ein Fehler beim Neu lesen nur protokollieren, nie unbeobachtet
                // liegen lassen (Review T12)
                Trace.TraceError(@"Kopie holen, Abschluss: " + x);
            }
        }
    }
}
