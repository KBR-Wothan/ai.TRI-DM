using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Anzahl Dateien und Ordner und Gesamtgröße der Dateien (für die Rückfrage vor dem Löschen) sowie die Namen der ausgewählten Einträge
    /// (nicht rekursiv; aus der Auswahl, ohne Dateizugriff) – der Dialog nennt, was betroffen ist.
    /// </summary>
    public sealed record DeleteSummary(int Files, int Folders, long Bytes, IReadOnlyList<string> Names);

    /// <summary>
    /// Löscht Dateien und Ordner.
    /// <list type="bullet">
    /// <item>Ohne <c>permanent</c>: nur in den Papierkorb (<see cref="IShell.Recycle"/>, in Blöcken zu <see cref="RecycleBlock"/> Pfaden).
    /// Was nicht hineinkommt, bleibt liegen und wird je Pfad nachgefragt (Wiederholen versucht nur diesen Pfad erneut). Dieser Auftrag
    /// löscht dabei <b>nie</b> endgültig – das entscheidet allein der Befehl nach ausdrücklicher Bestätigung.</item>
    /// <item>Mit <c>permanent</c>: endgültig, zuerst alle Dateien, dann die Ordner von innen nach außen, jeder nur, wenn er leer ist.
    /// Ordnerverknüpfungen werden nie verfolgt: entfernt wird die Verknüpfung selbst, ihr Ziel bleibt unberührt. Was übersprungen wird,
    /// bleibt samt den Ordnern darüber stehen. Endgültiges Löschen wird nicht im Rückgängig-Journal aufgezeichnet.</item>
    /// </list>
    /// Laufwerkswurzeln und unvollständige Pfade werden abgelehnt, bevor irgendetwas angefasst wird.
    /// </summary>
    public sealed class DeleteJob : Job
    {
        public const int RecycleBlock = 200;

        readonly IPlatform _platform;
        readonly UndoJournal? _undo;

        public DeleteJob(IPlatform p, IReadOnlyList<string> paths, bool permanent, UndoJournal? undo = null)
        {
            _platform = p;
            _undo = undo;
            Paths = paths.ToArray();
            Permanent = permanent;
        }

        public IReadOnlyList<string> Paths { get; }
        public bool Permanent { get; }

        public override string Title
        {
            get
            {
                string what = Paths.Count == 1 ? FsPath.Name(Paths[0]) : L.F("{0} Elemente", Paths.Count);
                return Permanent ? L.F("Endgültig löschen: {0}", what) : L.F("In den Papierkorb: {0}", what);
            }
        }

        /// <summary>
        /// Zählt Dateien, Ordner (die gewählten und alle darin) und Bytes. Ordnerverknüpfungen zählen als Ordner und werden nicht durchlaufen;
        /// fehlende Pfade und nicht lesbare Ordner zählen ohne Inhalt. Greift auf das Dateisystem zu: nie auf dem UI-Thread aufrufen.
        /// </summary>
        public static DeleteSummary Measure(IFileSystem fs, IReadOnlyList<string> paths, CancellationToken ct)
        {
            int files = 0, folders = 0;
            long bytes = 0;
            var pending = new Stack<string>();
            foreach (string path in paths)
            {
                ct.ThrowIfCancellationRequested();
                FileEntry? e;
                try { e = fs.Stat(path); }
                catch (Exception ex) when (JobErrors.Classify(ex, path) != null) { continue; }   // nicht lesbar: zählt nicht
                if (e == null) continue;
                if (!e.IsDir)
                {
                    files++;
                    bytes += e.Size;
                    continue;
                }
                folders++;
                if (!e.IsLink) pending.Push(path);
                while (pending.Count > 0)
                {
                    string dir = pending.Pop();
                    try
                    {
                        foreach (FileEntry c in fs.Enumerate(dir, ct))
                        {
                            ct.ThrowIfCancellationRequested();
                            if (!c.IsDir)
                            {
                                files++;
                                bytes += c.Size;
                                continue;
                            }
                            folders++;
                            if (!c.IsLink) pending.Push(FsPath.Combine(dir, c.Name));
                        }
                    }
                    catch (Exception ex) when (JobErrors.Classify(ex, dir) != null)
                    {
                        // nicht (ganz) lesbar: zählt mit dem, was gelesen wurde – nur eine Angabe für die Rückfrage
                    }
                }
            }
            return new DeleteSummary(files, folders, bytes, paths.Select(FsPath.Name).ToList());
        }

        IReadOnlyList<PathChange> _changes = [];

        /// <summary>Nach dem Lauf (auch nach Abbruch): je gewählter Pfad, den es danach nicht mehr gibt, „entfernt“.</summary>
        public override IReadOnlyList<PathChange> PathChanges => Volatile.Read(ref _changes);

        protected internal override async Task RunAsync(JobContext ctx)
        {
            foreach (string p in Paths)
            {
                string? problem = !OpChecks.IsFull(p) ? L.T("Zu löschende Pfade müssen vollständig sein.")
                    : FsPath.Parent(p) == null ? L.T("Ein Laufwerk kann nicht als Ganzes gelöscht werden.")
                    : null;
                if (problem == null) continue;
                AddIssue(new JobIssue(p, problem));
                throw new JobAbortedException();
            }
            var errors = new JobErrors(this, ctx, _platform.Shell);
            try
            {
                if (Permanent) await new Eraser(_platform.Fs, ctx, errors).RunAsync(Paths).ConfigureAwait(false);
                else await RecycleAsync(ctx, errors).ConfigureAwait(false);
            }
            finally
            {
                // nicht lesbar zählt nicht als entfernt (Seen liefert dann null)
                Volatile.Write(ref _changes, Paths.Where(p => Seen(p) == false).Select(p => new PathChange(p, null)).ToList());
            }
        }

        // ---------- Papierkorb ----------

        /// <summary>
        /// Mit Journal eine Rückgängig-Aktion für den ganzen Auftrag (auch nach Abbruch für das bis dahin Gelöschte): je Pfad, der wirklich in
        /// den Papierkorb kam, ein Schritt <see cref="UndoStepKind.Recycled"/> mit dem Zeitpunkt unmittelbar vor dem Aufruf.
        /// </summary>
        async Task RecycleAsync(JobContext ctx, JobErrors errors)
        {
            IShell shell = _platform.Shell;
            var undo = new UndoRecorder(_undo, Title, UndoRecorder.UserOrigin);
            try
            {
                ctx.Report(p => p.FilesTotal = Paths.Count);
                for (int i = 0; i < Paths.Count; i += RecycleBlock)
                {
                    ctx.Token.ThrowIfCancellationRequested();
                    await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                    string[] block = Paths.Skip(i).Take(RecycleBlock).ToArray();
                    ctx.Report(p => p.CurrentFile = block[0]);
                    foreach (RecycleFailure f in await RecycleBlockAsync(ctx, errors, shell, block, undo).ConfigureAwait(false))
                        await RetryAsync(ctx, errors, shell, f, undo).ConfigureAwait(false);
                    ctx.Report(p => p.FilesDone += block.Length);
                }
            }
            finally
            {
                undo.Commit(this, Paths[0]);
            }
        }

        /// <summary>
        /// Ein Aufruf des Papierkorbs. Mit Journal wird je Pfad, den die Plattform wirklich in den Papierkorb gelegt hat, ein Schritt
        /// aufgezeichnet: vor dem Aufruf sicher vorhanden, nicht unter den Fehlschlägen und danach nicht mehr da. Was vorher fehlte oder nicht
        /// lesbar war, zählt nicht – die Plattform behandelt Pfade, die sie nicht sieht (auch bei verweigertem Zugriff), still als erledigt.
        /// </summary>
        IReadOnlyList<RecycleFailure> Recycle(IShell shell, IReadOnlyList<string> paths, UndoRecorder undo)
        {
            bool[]? present = _undo == null ? null : paths.Select(p => Seen(p) == true).ToArray();
            DateTime before = DateTime.UtcNow;
            IReadOnlyList<RecycleFailure> failed = shell.Recycle(paths);
            if (present == null) return failed;
            var failedPaths = new HashSet<string>(failed.Select(f => f.Path), _platform.Fs.NameComparer);
            for (int i = 0; i < paths.Count; i++)
            {
                if (present[i] && !failedPaths.Contains(paths[i]) && Seen(paths[i]) == false)
                    undo.Add(new UndoStep(UndoStepKind.Recycled, paths[i], "", null, before));
            }
            return failed;
        }

        /// <summary>Gibt es den Pfad? Null = nicht feststellbar (nicht lesbar, z. B. Zugriff verweigert).</summary>
        bool? Seen(string path)
        {
            try
            {
                return _platform.Fs.Stat(path) != null;
            }
            catch (Exception e) when (JobErrors.Classify(e, path) != null)
            {
                return null;
            }
        }

        /// <summary>Ein Block; scheitert der Aufruf als Ganzes (Shell nicht startbar), wird für den Block gefragt. Übersprungen: alle bleiben liegen.</summary>
        async Task<IReadOnlyList<RecycleFailure>> RecycleBlockAsync(JobContext ctx, JobErrors errors, IShell shell, string[] block, UndoRecorder undo)
        {
            while (true)
            {
                ctx.Token.ThrowIfCancellationRequested();
                try
                {
                    return Recycle(shell, block, undo);
                }
                catch (Exception e) when (JobErrors.Classify(e, block[0]) is { } fe)
                {
                    if (await errors.HandleAsync(block[0], fe).ConfigureAwait(false)) continue;
                    // der erste steht schon in den Issues, die übrigen des Blocks bleiben ebenso liegen
                    for (int k = 1; k < block.Length; k++) AddIssue(new JobIssue(block[k], fe.Message));
                    return Array.Empty<RecycleFailure>();
                }
            }
        }

        /// <summary>Ein Pfad kam nicht in den Papierkorb: fragen; Wiederholen versucht nur diesen Pfad, übersprungen bleibt er liegen.</summary>
        async Task RetryAsync(JobContext ctx, JobErrors errors, IShell shell, RecycleFailure failure, UndoRecorder undo)
        {
            string path = failure.Path;
            RecycleFailure? f = failure;
            while (f != null)
            {
                if (!await errors.HandleAsync(path, new FsException(f.Error, path, f.Message)).ConfigureAwait(false)) return;
                ctx.Token.ThrowIfCancellationRequested();
                try
                {
                    IReadOnlyList<RecycleFailure> again = Recycle(shell, new[] { path }, undo);
                    f = again.Count == 0 ? null : again[0];
                }
                catch (Exception e) when (JobErrors.Classify(e, path) is { } fe)
                {
                    f = new RecycleFailure(path, fe.Error, fe.Message);
                }
            }
        }

        // ---------- endgültig ----------

        /// <summary>Ein gemerkter Ordner; <c>Kept</c>: darin bleibt etwas (übersprungen), er und alle darüber werden nicht gelöscht.</summary>
        sealed class DirNode(string path, int parent)
        {
            public string Path { get; } = path;
            public int Parent { get; } = parent;
            public bool Kept;
        }

        sealed class Eraser(IFileSystem fs, JobContext ctx, JobErrors errors)
        {
            // Ordner in der Reihenfolge des Findens: jeder übergeordnete steht vor seinem Inhalt
            readonly List<DirNode> _dirs = new();

            public async Task RunAsync(IReadOnlyList<string> paths)
            {
                // 1. alle Dateien und Verknüpfungen löschen, Ordner nur merken
                foreach (string path in paths)
                {
                    await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                    var (ok, entry) = await errors.TryAsync(path, () => fs.Stat(path)).ConfigureAwait(false);
                    if (!ok || entry == null) continue;      // übersprungen (steht in den Issues) bzw. schon weg
                    ctx.Report(p =>
                    {
                        p.FilesTotal++;
                        if (!entry.IsDir) p.BytesTotal += entry.Size;
                    });
                    if (entry.IsDir && !entry.IsLink)
                    {
                        int first = _dirs.Count;
                        _dirs.Add(new DirNode(path, -1));
                        for (int i = first; i < _dirs.Count; i++) await ListAsync(i).ConfigureAwait(false);
                    }
                    else await DeleteLeafAsync(path, entry, -1).ConfigureAwait(false);
                }
                // 2. Ordner von innen nach außen, jeder nur, wenn er leer ist (nie rekursiv)
                for (int i = _dirs.Count - 1; i >= 0; i--)
                {
                    DirNode d = _dirs[i];
                    await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                    ctx.Report(p => p.CurrentFile = d.Path);
                    bool gone = !d.Kept && await DeleteAsync(d.Path, () => fs.DeleteEmptyDirectory(d.Path)).ConfigureAwait(false);
                    if (!gone && d.Parent >= 0) _dirs[d.Parent].Kept = true;
                    ctx.Report(p => p.FilesDone++);
                }
            }

            /// <summary>Liest einen Ordner: Dateien und Verknüpfungen werden sofort gelöscht, Unterordner hinten angehängt.</summary>
            async Task ListAsync(int index)
            {
                DirNode d = _dirs[index];
                await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                ctx.Report(p => p.CurrentFile = d.Path);
                var (ok, children) = await errors.TryAsync(d.Path, () => fs.Enumerate(d.Path, ctx.Token).ToList()).ConfigureAwait(false);
                if (!ok)
                {
                    d.Kept = true;              // Inhalt unbekannt: der Ordner bleibt
                    return;
                }
                ctx.Report(p =>
                {
                    p.FilesTotal += children!.Count;
                    p.BytesTotal += children.Where(c => !c.IsDir).Sum(c => c.Size);
                });
                foreach (FileEntry c in children!)
                {
                    string path = FsPath.Combine(d.Path, c.Name);
                    if (c.IsDir && !c.IsLink) _dirs.Add(new DirNode(path, index));
                    else await DeleteLeafAsync(path, c, index).ConfigureAwait(false);
                }
            }

            /// <summary>Datei oder Verknüpfung: nur sie selbst, nie ihr Ziel (eine Ordnerverknüpfung wird wie ein leerer Ordner entfernt).</summary>
            async Task DeleteLeafAsync(string path, FileEntry entry, int parent)
            {
                ctx.Token.ThrowIfCancellationRequested();
                await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                ctx.Report(p => p.CurrentFile = path);
                bool gone = await DeleteAsync(path, entry.IsDir ? () => fs.DeleteEmptyDirectory(path) : () => fs.DeleteFile(path)).ConfigureAwait(false);
                if (!gone && parent >= 0) _dirs[parent].Kept = true;
                long size = entry.IsDir ? 0 : entry.Size;
                ctx.Report(p =>
                {
                    p.FilesDone++;
                    p.BytesDone += size;
                });
            }

            /// <summary>Löscht mit Rückfrage bei Fehlern; schon weg gilt als gelöscht. False = übersprungen (steht in den Issues).</summary>
            async Task<bool> DeleteAsync(string path, Action delete)
            {
                var (ok, _) = await errors.TryAsync(path, () =>
                {
                    JobErrors.IfPresent(path, delete);
                    return true;
                }).ConfigureAwait(false);
                return ok;
            }
        }
    }
}
