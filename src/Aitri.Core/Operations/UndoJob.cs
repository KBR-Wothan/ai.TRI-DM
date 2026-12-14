using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Nimmt eine aufgezeichnete <see cref="UndoAction"/> zurück, Schritt für Schritt in umgekehrter Reihenfolge. Vorher prüft er noch einmal
    /// (<see cref="UndoPlanner"/>, alles oder nichts – zwischen Rückfrage und Start kann Zeit vergangen sein): findet die Prüfung etwas, wird
    /// nichts angefasst, die Probleme stehen in den Issues, der Auftrag endet als <see cref="JobState.Failed"/>.
    /// <list type="bullet">
    /// <item>Renamed: alle Umbenennungen der Aktion gemeinsam zurück (<see cref="RenameBatch"/> – auch Tausch und Ringe über Zwischennamen),
    /// an der Stelle des letzten Renamed-Schritts. Scheitert dabei ein Schritt, kommen alle auf den Stand davor zurück, dann die übliche
    /// Rückfrage (Wiederholen beginnt neu).</item>
    /// <item>Moved: zurück genau an <c>From</c> (der Name kann von <c>To</c> abweichen, z. B. „x (2).txt“); ein inzwischen fehlender
    /// Elternordner wird angelegt. Selbes Laufwerk: umbenennen. Über Laufwerke: ein interner Verschiebe-Lauf (<see cref="MoveJob"/>, nicht
    /// aufgezeichnet) in einen frisch angelegten, leeren Hilfsordner neben <c>From</c>, dann auf <c>From</c> umbenennen und den Hilfsordner
    /// entfernen – so trifft der Lauf nie auf ein vorhandenes Element (kein Konflikt, kein Zusammenführen, nichts wird ersetzt).</item>
    /// <item>Copied/Created: in den Papierkorb, nie endgültig.</item>
    /// <item>Recycled: aus dem Papierkorb zurück an den Originalpfad (<see cref="IShell.RestoreFromRecycleBin"/>).</item>
    /// </list>
    /// Fehler einzelner Schritte gehen über die üblichen Rückfragen (Wiederholen, Überspringen …). Als rückgängig gemacht vermerkt
    /// (<see cref="UndoJournal.MarkUndone"/>) wird die Aktion nur, wenn alle Schritte erledigt sind; sonst bleibt sie offen, die Issues
    /// nennen, was nicht zurückgenommen ist, und das Journal vermerkt die erledigten Schritte
    /// (<see cref="UndoJournal.MarkStepsUndone(Guid, IEnumerable{int}, IReadOnlyList{UndoStepStamp})"/>, auch nach Abbruch): ein neuer Versuch übergeht sie (<see cref="UndoAction.UndoneSteps"/>) und nimmt genau den Rest zurück. Damit das
    /// auch bei zusammengesetzten Aktionen geht (Ordner angelegt, Belege hinein verschoben): ein Ordner, in dem noch ein nicht
    /// zurückgenommener Eintrag liegt, bleibt stehen (er nähme ihn sonst mit), und offene Ordner-Schritte, aus denen schon etwas
    /// zurückgeholt wurde, bekommen in derselben Zeile neue Stempel (<see cref="UndoStepStamp"/>) – geprüft wird beim nächsten Versuch gegen
    /// diese. Die Rücknahme selbst wird nicht als neue Aktion aufgezeichnet.
    /// </summary>
    public sealed class UndoJob : Job
    {
        /// <summary>Anfang des Namens des Hilfsordners beim Zurückverschieben über Laufwerke (technisch, nicht übersetzt).</summary>
        internal const string TempPrefix = @".aitri-undo-";

        readonly IPlatform _platform;
        readonly UndoJournal _journal;

        public UndoJob(IPlatform p, UndoJournal j, UndoAction a)
        {
            _platform = p;
            _journal = j;
            Action = a;
        }

        public UndoAction Action { get; }

        public override string Title => L.F("Rückgängig: {0}", Action.Title);

        protected internal override async Task RunAsync(JobContext ctx)
        {
            var kept = new HashSet<int>();      // angelegte Ordner, in denen seither anderes liegt: bleiben stehen (UndoPlanner.Inspect)
            IReadOnlyList<UndoProblem> problems = UndoPlanner.Inspect(_platform, Action, null, default, kept);
            if (problems.Count > 0)
            {
                foreach (UndoProblem p in problems) AddIssue(new JobIssue(p.Path, p.Reason));
                throw new JobAbortedException();
            }
            var errors = new JobErrors(this, ctx, _platform.Shell);
            IReadOnlyList<UndoStep> steps = Action.Steps;
            // von einer früheren Teilrücknahme schon erledigt (siehe UndoJournal.MarkStepsUndone): bleiben, wie sie sind
            var before = new HashSet<int>(Action.UndoneSteps.Where(i => i >= 0 && i < steps.Count));
            var done = new bool[steps.Count];
            foreach (int i in before) done[i] = true;
            int[] renamed = Enumerable.Range(0, steps.Count).Where(i => steps[i].Kind == UndoStepKind.Renamed && !before.Contains(i)).ToArray();
            int finished = before.Count;
            ctx.Report(p =>
            {
                p.FilesTotal = steps.Count;
                p.FilesDone = finished;
            });
            try
            {
                for (int i = steps.Count - 1; i >= 0; i--)
                {
                    UndoStep s = steps[i];
                    if (before.Contains(i)) continue;
                    if (s.Kind == UndoStepKind.Renamed && i != renamed[^1]) continue;      // schon mit dem letzten zurückbenannt
                    await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                    ctx.Report(p => p.CurrentFile = Where(s));
                    if (s.Kind == UndoStepKind.Renamed)
                    {
                        var batch = new RenameBatch(_platform.Fs, renamed.Select(r => (steps[r].To, steps[r].From)).ToArray());
                        bool back = await batch.RunAsync(this, ctx, errors).ConfigureAwait(false);
                        foreach (int r in renamed) done[r] = back;
                        finished += renamed.Length;
                    }
                    else if (kept.Contains(i))
                    {
                        // der Ordner bleibt (nur angelegt, Verschobenes ist zurück): Hinweis, der Schritt gilt als erledigt
                        AddIssue(new JobIssue(s.To, UndoPlanner.KeptNote(s.To)));
                        done[i] = true;
                        finished++;
                    }
                    else if (HoldsOpenStep(steps, done, i))
                    {
                        // ein Ordner, in dem noch liegt, was sich nicht zurücknehmen ließ: er bliebe sonst nicht leer zurück, sondern nähme es mit
                        AddIssue(new JobIssue(s.To, L.T("Nicht zurückgenommen – darin liegt noch, was sich nicht zurücknehmen ließ")));
                        finished++;
                    }
                    else
                    {
                        done[i] = await UndoStepAsync(ctx, errors, s).ConfigureAwait(false);
                        finished++;
                    }
                    int count = finished;
                    ctx.Report(p =>
                    {
                        p.FilesTotal = steps.Count;      // ein Verschiebe-Lauf über Laufwerke zählt seine eigenen Dateien
                        p.FilesDone = count;
                    });
                }
            }
            finally
            {
                // auch nach Abbruch: was zurückgenommen ist, steht im Journal – der nächste Versuch nimmt genau den Rest
                NameTheRest(steps, done);
                Record(done, before);
                Volatile.Write(ref _changes, Reversed(steps, done, before, kept));
            }
        }

        IReadOnlyList<PathChange> _changes = [];

        /// <summary>
        /// Nach dem Lauf (auch nach Abbruch): die Umkehrung der in diesem Lauf zurückgenommenen Schritte – Verschobenes und Umbenanntes zurück
        /// (To → From), Kopiertes und Angelegtes entfernt. Aus dem Papierkorb Zurückgeholtes ist neu und fehlt.
        /// </summary>
        public override IReadOnlyList<PathChange> PathChanges => Volatile.Read(ref _changes);

        static List<PathChange> Reversed(IReadOnlyList<UndoStep> steps, bool[] done, HashSet<int> before, HashSet<int> kept)
        {
            var list = new List<PathChange>();
            for (int i = steps.Count - 1; i >= 0; i--)
            {
                if (!done[i] || before.Contains(i) || kept.Contains(i)) continue;
                UndoStep s = steps[i];
                switch (s.Kind)
                {
                    case UndoStepKind.Moved or UndoStepKind.Renamed: list.Add(new PathChange(s.To, s.From)); break;
                    case UndoStepKind.Copied or UndoStepKind.Created: list.Add(new PathChange(s.To, null)); break;
                }
            }
            return list;
        }

        /// <summary>Wo der Eintrag eines Schritts jetzt liegt (für Fortschritt und Issues).</summary>
        static string Where(UndoStep s) => s.Kind == UndoStepKind.Recycled ? s.From : s.To;

        /// <summary>Was nicht zurückgenommen ist und noch kein Issue hat, bekommt eines (auch nach Abbruch).</summary>
        void NameTheRest(IReadOnlyList<UndoStep> steps, bool[] done)
        {
            var named = new HashSet<string>(Issues.Select(i => i.Path), _platform.Fs.NameComparer);
            for (int i = steps.Count - 1; i >= 0; i--)
            {
                if (done[i] || !named.Add(Where(steps[i]))) continue;
                AddIssue(new JobIssue(Where(steps[i]), L.T("Nicht zurückgenommen")));
            }
        }

        /// <summary>
        /// Ein Ordner-Schritt (Copied, Created, Moved), in dessen Ordner ein späterer Schritt liegt, der (noch) nicht zurückgenommen ist? Den
        /// Ordner jetzt in den Papierkorb zu legen bzw. zurückzuverschieben, nähme diesen Eintrag mit – er bleibt bis zum nächsten Versuch.
        /// </summary>
        bool HoldsOpenStep(IReadOnlyList<UndoStep> steps, bool[] done, int i)
        {
            UndoStep s = steps[i];
            if (s.Stamp is not { IsDir: true } || s.Kind is not (UndoStepKind.Copied or UndoStepKind.Created or UndoStepKind.Moved)) return false;
            for (int j = i + 1; j < steps.Count; j++)
                if (!done[j] && FsPath.IsSameOrInside(s.To, Where(steps[j]), _platform.Fs.NameComparer)) return true;
            return false;
        }

        /// <summary>
        /// Alle Schritte erledigt: die Aktion als zurückgenommen vermerken. Sonst die in diesem Lauf erledigten Schritte, damit die Aktion offen
        /// bleibt, ein neuer Versuch sie aber nicht als „verändert“ ablehnt – in derselben Zeile mit neuen Stempeln der offenen Ordner-Schritte,
        /// in denen dieser Lauf etwas zurückgenommen hat (<see cref="Restamp"/>). Scheitert das Schreiben (Sperre), wird es ein Issue.
        /// </summary>
        void Record(bool[] done, HashSet<int> before)
        {
            int[] now = Enumerable.Range(0, done.Length).Where(i => done[i] && !before.Contains(i)).ToArray();
            try
            {
                if (done.All(d => d)) _journal.MarkUndone(Action.Id);
                else if (now.Length > 0) _journal.MarkStepsUndone(Action.Id, now, Restamp(done, now));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                AddIssue(new JobIssue(Where(Action.Steps[0]), L.F("Zurückgenommen, aber im Verlauf nicht vermerkt: {0}", e.Message)));
            }
        }

        /// <summary>
        /// Nach einer Teilrücknahme: offene Ordner-Schritte, in deren Ordner (oder an deren Ort) ein in diesem Lauf zurückgenommener Schritt
        /// lag, passen nicht mehr zu ihrem Stempel und ihrer Zusammenfassung – der Rest ließe sich sonst nie zurücknehmen. Sie bekommen beides
        /// neu, so wie der Ordner jetzt ist (<see cref="UndoRecorder.StampFolder"/>); was sich nicht lesen lässt, bleibt beim alten (der nächste
        /// Versuch lehnt dann ab, statt etwas Unbekanntes anzufassen). Andere Ordner bleiben unberührt: eine Änderung dort bemerkt die
        /// Vorprüfung weiter.
        /// </summary>
        IReadOnlyList<UndoStepStamp> Restamp(bool[] done, int[] now)
        {
            IReadOnlyList<UndoStep> steps = Action.Steps;
            IFileSystem fs = _platform.Fs;
            string[] touched = now.SelectMany(i => new[] { steps[i].From, steps[i].To }).Where(p => !string.IsNullOrEmpty(p)).ToArray();
            var list = new List<UndoStepStamp>();
            for (int i = 0; i < steps.Count; i++)
            {
                UndoStep s = steps[i];
                if (done[i] || s.Stamp is not { IsDir: true } || s.Kind is not (UndoStepKind.Copied or UndoStepKind.Created or UndoStepKind.Moved)) continue;
                if (!touched.Any(p => FsPath.IsSameOrInside(s.To, p, fs.NameComparer))) continue;
                var (stamp, tree) = UndoRecorder.StampFolder(fs, s.To);
                if (stamp != null || tree != null) list.Add(new UndoStepStamp(i, stamp, tree));
            }
            return list;
        }

        Task<bool> UndoStepAsync(JobContext ctx, JobErrors errors, UndoStep s) => s.Kind switch
        {
            UndoStepKind.Moved => MoveBackAsync(ctx, errors, s),            // Renamed: gemeinsam über RenameBatch (RunAsync)
            UndoStepKind.Copied or UndoStepKind.Created => RecycleAsync(ctx, errors, s.To),
            UndoStepKind.Recycled => RestoreAsync(ctx, errors, s.From, s.RecycledUtc ?? DateTime.MinValue),
            _ => throw new ArgumentOutOfRangeException(nameof(s), s.Kind, null),
        };

        // ---------- Moved ----------

        async Task<bool> MoveBackAsync(JobContext ctx, JobErrors errors, UndoStep s)
        {
            IFileSystem fs = _platform.Fs;
            string? parent = FsPath.Parent(s.From);
            if (parent == null)
            {
                AddIssue(new JobIssue(s.To, L.T("Ein Laufwerk kann nicht als Ganzes verschoben werden.")));
                return false;
            }
            var (made, _) = await errors.TryAsync(parent, () => EnsureDir(fs, parent)).ConfigureAwait(false);
            if (!made) return false;
            var (known, same) = await errors.TryAsync(s.To, () => fs.SameVolume(s.To, parent)).ConfigureAwait(false);
            if (!known) return false;
            if (!same) return await MoveAcrossAsync(ctx, errors, s, parent).ConfigureAwait(false);
            var (renamed, _) = await errors.TryAsync(s.To, () =>
            {
                fs.Rename(s.To, s.From, replace: false);
                return true;
            }).ConfigureAwait(false);
            return renamed;
        }

        /// <summary>
        /// Über Laufwerke: Verschiebe-Lauf in einen neuen, leeren Hilfsordner im Elternordner von <c>From</c>, dann auf <c>From</c> umbenennen.
        /// Der Hilfsordner wird entfernt, wenn er leer ist; bleibt darin etwas (Abbruch, übersprungene Dateien), steht er in den Issues.
        /// </summary>
        async Task<bool> MoveAcrossAsync(JobContext ctx, JobErrors errors, UndoStep s, string parent)
        {
            IFileSystem fs = _platform.Fs;
            string temp = FsPath.Combine(parent, TempPrefix + Guid.NewGuid().ToString("N").Substring(0, 8));
            var (made, _) = await errors.TryAsync(parent, () =>
            {
                fs.CreateDirectory(temp);
                return true;
            }).ConfigureAwait(false);
            if (!made) return false;
            try
            {
                var move = new MoveJob(_platform, new CopyRequest(new[] { s.To }, temp, new CopyDefaults(), Move: true, StartNow: false, RecordUndo: false));
                try
                {
                    await move.RunAsync(ctx).ConfigureAwait(false);
                }
                finally
                {
                    foreach (JobIssue issue in move.Issues) AddIssue(issue);
                }
                // ganz oder teilweise angekommen: unter dem Namen von From an seinen Platz
                string arrived = FsPath.Combine(temp, FsPath.Name(s.To));
                var (seen, entry) = await errors.TryAsync(arrived, () => fs.Stat(arrived)).ConfigureAwait(false);
                if (!seen || entry == null) return false;
                var (placed, _) = await errors.TryAsync(s.From, () =>
                {
                    fs.Rename(arrived, s.From, replace: false);
                    return true;
                }).ConfigureAwait(false);
                return placed && move.Issues.Count == 0;
            }
            finally
            {
                RemoveTemp(fs, temp);
            }
        }

        void RemoveTemp(IFileSystem fs, string temp)
        {
            try
            {
                fs.DeleteEmptyDirectory(temp);
            }
            catch (Exception e) when (JobErrors.Classify(e, temp) is { } fe)
            {
                if (fe.Error != FsError.NotFound)
                    AddIssue(new JobIssue(temp, L.T("Hilfsordner der Rücknahme bleibt stehen – darin liegt, was nicht an seinen Platz kam.")));
            }
        }

        /// <summary>Legt einen Ordner samt fehlender übergeordneter an; ein vorhandener ist recht, eine Datei an seiner Stelle nicht.</summary>
        static bool EnsureDir(IFileSystem fs, string dir)
        {
            var missing = new Stack<string>();
            for (string? d = dir; d != null; d = FsPath.Parent(d))
            {
                FileEntry? e = fs.Stat(d);
                if (e != null)
                {
                    if (!e.IsDir) throw JobErrors.AlreadyExists(d);
                    break;
                }
                missing.Push(d);
            }
            while (missing.Count > 0)
            {
                string d = missing.Pop();
                try
                {
                    fs.CreateDirectory(d);
                }
                catch (Exception e) when (JobErrors.Classify(e, d)?.Error == FsError.AlreadyExists && fs.Stat(d) is { IsDir: true })
                {
                    // eben entstanden: recht so
                }
            }
            return true;
        }

        // ---------- Copied/Created ----------

        /// <summary>In den Papierkorb (nie endgültig). Erledigt erst, wenn der Eintrag wirklich weg ist.</summary>
        async Task<bool> RecycleAsync(JobContext ctx, JobErrors errors, string path)
        {
            IShell shell = _platform.Shell;
            while (true)
            {
                ctx.Token.ThrowIfCancellationRequested();
                FsException? failure;
                try
                {
                    IReadOnlyList<RecycleFailure> failed = shell.Recycle(new[] { path });
                    // die Plattform behandelt Pfade, die sie nicht sieht, still als erledigt: nachsehen
                    failure = failed.Count > 0 ? new FsException(failed[0].Error, path, failed[0].Message)
                        : _platform.Fs.Stat(path) != null ? new FsException(FsError.Other, path, L.T("Konnte nicht in den Papierkorb verschoben werden"))
                        : null;
                }
                catch (Exception e) when (JobErrors.Classify(e, path) is { } fe)
                {
                    failure = fe;
                }
                if (failure == null) return true;
                if (!await errors.HandleAsync(path, failure).ConfigureAwait(false)) return false;
            }
        }

        // ---------- Recycled ----------

        async Task<bool> RestoreAsync(JobContext ctx, JobErrors errors, string path, DateTime recycledAfterUtc)
        {
            IShell shell = _platform.Shell;
            while (true)
            {
                ctx.Token.ThrowIfCancellationRequested();
                FsException? failure;
                try
                {
                    RecycleFailure? f = shell.RestoreFromRecycleBin(path, recycledAfterUtc);
                    failure = f == null ? null : new FsException(f.Error, path, f.Message);
                }
                catch (Exception e) when (JobErrors.Classify(e, path) is { } fe)
                {
                    failure = fe;
                }
                if (failure == null) return true;
                if (!await errors.HandleAsync(path, failure).ConfigureAwait(false)) return false;
            }
        }
    }
}
