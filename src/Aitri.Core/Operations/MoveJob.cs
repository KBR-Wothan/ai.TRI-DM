using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Verschiebt Dateien und Ordner in einen Zielordner (<see cref="CopyRequest.Move"/> wird nicht ausgewertet – dieser Auftrag verschiebt immer).
    /// <list type="bullet">
    /// <item><b>Selbes Laufwerk</b> (<see cref="IFileSystem.SameVolume"/>): Umbenennen je oberstem Eintrag, sofort, nichts wird kopiert.
    /// Konflikte wie beim Kopieren; ein Ordner, den es am Ziel schon gibt, wird zusammengeführt (sein Inhalt nach denselben Regeln
    /// verschoben, der geleerte Quellordner entfernt), nie ersetzt.</item>
    /// <item><b>Über Laufwerke</b>: je Datei kopieren wie <see cref="CopyJob"/> (Teildatei, Konflikte, Prüfsumme), die Kopie auf den
    /// Datenträger schreiben und unter dem endgültigen Namen ablegen, Größe prüfen – <b>erst dann</b> die Quelle löschen. Hat sich die
    /// Quelle seit dem Planen geändert, bleibt sie. Am Ende werden geleerte Quellordner entfernt, nur wenn sie leer sind (nie rekursiv).
    /// Ausgewählte Ordnerverknüpfungen werden über Laufwerke nicht verschoben.</item>
    /// </list>
    /// Ist das Ziel über einen anderen Weg die Quelle selbst (<see cref="IFileSystem.IsSameFile"/>: Netzlaufwerk und UNC-Pfad,
    /// Verzweigung, subst), gilt es wie „Kopie in den eigenen Ordner“: nie überschreiben, nie mit sich selbst zusammenführen, und die
    /// Quelle wird nicht gelöscht.
    /// Was nicht verschoben wurde (übersprungen, Fehler, Abbruch), bleibt an der Quelle unberührt.
    /// Mit Unterordnern (<see cref="CopyRequest.TargetSubdirs"/>, „Ordnerstruktur beibehalten“ aus einem Listen-Tab) kommt jede Quelle in
    /// ihren eigenen Zielordner (<see cref="CopyRequest.TargetFor"/>), auf demselben Laufwerk wie über Laufwerke; fehlende werden angelegt.
    /// Mit Journal (und <see cref="CopyRequest.RecordUndo"/>) wird der Lauf als eine Rückgängig-Aktion aufgezeichnet (je oberstem
    /// vollständig verschobenen Eintrag ein Schritt, auch nach Abbruch für das bis dahin Verschobene; mit Ordnerstruktur davor die angelegten
    /// Ordner, wo es einen Papierkorb gibt – Einzelheiten bei Mover.Record).
    /// </summary>
    public sealed class MoveJob : Job
    {
        readonly IPlatform _platform;
        readonly UndoJournal? _undo;

        public MoveJob(IPlatform p, CopyRequest r, UndoJournal? undo = null)
        {
            _platform = p;
            _undo = undo;
            Request = r;
        }

        public CopyRequest Request { get; }

        public override string Title => L.F("Verschieben nach {0}", Request.TargetDir);

        IReadOnlyList<(string From, string To)> _moved = [];

        /// <summary>
        /// Nach dem Lauf (<see cref="Job.Completion"/>, auch nach Abbruch oder Fehler): was ganz verschoben wurde – je Datei (und je auf demselben
        /// Laufwerk umbenanntem Eintrag) Quelle → neuer Pfad, auch unter einem neuen Namen nach einer Kollision. Überschriebene Ziele und
        /// Übersprungenes fehlen. Für das Job-Fenster, das verschobene Originale am neuen Ort vermerkt (I1).
        /// </summary>
        public IReadOnlyList<(string From, string To)> MovedFiles => Volatile.Read(ref _moved);

        IReadOnlyList<PathChange> _changes = [];

        /// <summary>
        /// Nach dem Lauf: <see cref="MovedFiles"/>, die obersten ganz verschobenen Ordner (über Laufwerke: Quellordner danach entfernt; beim
        /// Zusammenführen auf demselben Laufwerk der geleerte Quellordner) – ein Listen-Tab gibt allem darunter den neuen Ort – und die
        /// Verschiebungen, die ein vorhandenes Ziel ersetzt haben (Überschreiben; in <see cref="MovedFiles"/> fehlen sie bewusst).
        /// </summary>
        public override IReadOnlyList<PathChange> PathChanges => Volatile.Read(ref _changes);

        protected internal override async Task RunAsync(JobContext ctx)
        {
            IFileSystem fs = _platform.Fs;
            // auch hier, nicht nur im Befehl: ein ungültiger Auftrag fasst nichts an
            // Verschieben ist es immer (auch wenn Move im Auftrag fehlt): die Prüfung für Verschieben
            string? invalid = OpChecks.Validate(Request with { Move = true }, fs);
            if (invalid != null)
            {
                AddIssue(new JobIssue(Request.TargetDir, invalid));
                throw new JobAbortedException();
            }
            var errors = new JobErrors(this, ctx, _platform.Shell);
            var copier = new FileCopier(fs, this, ctx, errors, Request.Options, move: true);
            var undo = new UndoRecorder(Request.RecordUndo ? _undo : null, Title, UndoRecorder.UserOrigin);
            var mover = new Mover(this, fs, _platform.Shell, ctx, errors, copier, Request, undo);
            try
            {
                await mover.RunAsync().ConfigureAwait(false);
            }
            finally
            {
                // auch nach Abbruch oder Fehler: was bis dahin verschoben ist
                mover.Record();
                IReadOnlyList<(string From, string To)> moved = mover.Moved();
                Volatile.Write(ref _moved, moved);
                Volatile.Write(ref _changes, mover.MovedFolders().Concat(moved.Select(m => new PathChange(m.From, m.To)))
                    .Concat(mover.OtherChanges()).ToList());
                undo.Commit(this, Request.TargetDir);
            }
        }

        /// <summary>Der eigentliche Ablauf eines Laufs.</summary>
        sealed class Mover(MoveJob job, IFileSystem fs, IShell shell, JobContext ctx, JobErrors errors, FileCopier copier, CopyRequest request,
            UndoRecorder undo)
        {
            enum RenameOutcome { Moved, Skipped, TargetAppeared }

            string Target => request.TargetDir;

            /// <summary>Ziel je Quelle (Ordnerstruktur, <see cref="CopyRequest.TargetFor"/>); null = alles direkt in den Zielordner.</summary>
            Func<int, string>? PerSource => request.TargetSubdirs != null ? request.TargetFor : null;

            // für das Rückgängig-Journal: über Laufwerke der Plan, die verschobenen Dateien (Quelle gelöscht) und die danach entfernten
            // Quellordner; auf demselben Laufwerk die Umbenennungen
            CopyPlan? _plan;
            readonly HashSet<PlanItem> _movedFiles = new();
            readonly HashSet<PlanItem> _emptied = new();
            readonly List<(string From, string To)> _renamed = new();
            // nur für die Listen-Tabs (PathChanges), nicht für Journal und MovedFiles: Verschiebungen, die ein Ziel ersetzt haben, und
            // Quellordner, die nach dem Zusammenführen auf demselben Laufwerk entfernt wurden
            readonly List<PathChange> _other = new();

            /// <summary>Ersetzte Ziele und zusammengeführte (danach entfernte) Quellordner, Quelle → Ziel.</summary>
            public IReadOnlyList<PathChange> OtherChanges() => _other;

            /// <summary>
            /// Schritte <see cref="UndoStepKind.Moved"/> je oberstem vollständig verschobenen Eintrag: über Laufwerke ein neu angelegter Zielordner,
            /// dessen Quellordner danach entfernt wurde, für alles darin, sonst je verschobene Datei bzw. vollständig verschobener Unterordner;
            /// auf demselben Laufwerk je Umbenennung (beim Zusammenführen je Eintrag darin). Ersetzte Ziele bekommen keinen Schritt, nur den
            /// Hinweis im Titel. Ein neu angelegter Zielordner selbst wird ohne Ordnerstruktur nicht aufgezeichnet (wie bisher: er bleibt nach
            /// der Rücknahme stehen). Mit Ordnerstruktur (Konzept 5.1: die angelegten Ordner gehören zur selben Aktion) kommt davor je oberstem
            /// angelegten Ordner (<see cref="FileCopier.CreatedRoots"/>) ein Schritt <see cref="UndoStepKind.Created"/> – die Rücknahme geht
            /// rückwärts: erst die Einträge zurück, dann die geleerten Ordner in den Papierkorb; ein Ordner, in dem noch liegt, was nicht zurück
            /// konnte, bleibt stehen (<see cref="UndoJob"/>). Nur wenn es dort einen Papierkorb gibt: sonst ließe sich die ganze Aktion nicht
            /// zurücknehmen (alles oder nichts), die verschobenen Einträge also auch nicht – dann bleiben die leeren Ordner eben stehen.
            /// Stempel nach dem Lauf.
            /// </summary>
            public void Record()
            {
                if (request.TargetSubdirs != null)
                {
                    foreach (string root in copier.CreatedRoots)
                        if (CanRecycle(root)) undo.AddAt(fs, UndoStepKind.Created, "", root);
                }
                if (_plan != null)
                {
                    foreach (PlanItem it in _plan.Topmost(x => x.TargetPath != null
                        && (x.Entry.IsDir ? x.Created && _emptied.Contains(x) : _movedFiles.Contains(x))))
                        undo.AddAt(fs, UndoStepKind.Moved, it.SourcePath, it.TargetPath!);
                }
                foreach (var (from, to) in _renamed) undo.AddAt(fs, UndoStepKind.Moved, from, to);
            }

            /// <summary>Gibt es für den Ordner einen Papierkorb? Scheitert die Frage mit einem Dateifehler, gilt nein.</summary>
            bool CanRecycle(string dir)
            {
                try { return shell.CanRecycle(dir); }
                catch (Exception e) when (JobErrors.Classify(e, dir) != null) { return false; }
            }

            /// <summary>Ganz verschoben: über Laufwerke je Datei (Quelle gelöscht, Ziel nicht ersetzt), auf demselben Laufwerk je Umbenennung.</summary>
            public IReadOnlyList<(string From, string To)> Moved()
            {
                var list = new List<(string From, string To)>();
                if (_plan != null)
                {
                    foreach (PlanItem it in _plan.Items)
                        if (!it.Entry.IsDir && it.TargetPath != null && _movedFiles.Contains(it)) list.Add((it.SourcePath, it.TargetPath));
                }
                list.AddRange(_renamed);
                return list;
            }

            /// <summary>Über Laufwerke: die obersten Ordner, deren Inhalt ganz am Ziel ist (Quellordner danach entfernt), Quelle → Ziel.</summary>
            public IEnumerable<PathChange> MovedFolders()
            {
                if (_plan == null) yield break;
                foreach (PlanItem it in _plan.Topmost(x => x.Entry.IsDir && x.TargetPath != null && _emptied.Contains(x)))
                    yield return new PathChange(it.SourcePath, it.TargetPath);
            }

            public async Task RunAsync()
            {
                // ohne Zielordner wird nichts verschoben; die Ursache steht in den Issues
                if (!await copier.EnsureTargetAsync(Target).ConfigureAwait(false)) return;
                IReadOnlyList<string> sources = request.Sources;
                var across = new List<int>();
                var within = new List<int>();
                for (int i = 0; i < sources.Count; i++)
                {
                    string s = sources[i];
                    var (known, same) = await errors.TryAsync(s, () => fs.SameVolume(s, Target)).ConfigureAwait(false);
                    if (known) (same ? within : across).Add(i);
                }
                // über Laufwerke zuerst: der Plan setzt den Fortschritt, das Umbenennen zählt danach nur noch dazu
                if (across.Count > 0) await MoveAcrossAsync(across).ConfigureAwait(false);
                if (within.Count > 0) await MoveWithinAsync(within).ConfigureAwait(false);
            }

            // ---------- über Laufwerke: kopieren, prüfen, dann Quelle löschen ----------

            /// <summary>Die Quellen mit diesen Nummern (im Auftrag) über Laufwerke.</summary>
            async Task MoveAcrossAsync(List<int> indices)
            {
                var sources = indices.ConvertAll(i => request.Sources[i]);
                CopyPlan plan = await CopyPlan.BuildAsync(fs, ctx, errors, job, sources, move: true, sourceIndices: indices).ConfigureAwait(false);
                _plan = plan;
                if (!await plan.ConfirmSpaceAsync(fs, ctx, job, Target, PerSource).ConfigureAwait(false)) ctx.CancelSelf();
                await copier.ExecuteAsync(plan, Target, DeleteSourceAsync, PerSource).ConfigureAwait(false);
                // geleerte Quellordner von innen nach außen (im Plan stehen übergeordnete vor ihrem Inhalt)
                for (int i = plan.Items.Count - 1; i >= 0; i--)
                {
                    PlanItem it = plan.Items[i];
                    // nicht gelesen oder am Ziel nicht angelegt: der Inhalt ist nicht verschoben, der Ordner bleibt
                    if (!it.Entry.IsDir || it.Unreadable || it.TargetPath == null) continue;
                    await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                    if (await RemoveIfEmptyAsync(it.SourcePath).ConfigureAwait(false)) _emptied.Add(it);
                }
            }

            /// <summary>
            /// Läuft nach jeder fertig kopierten Datei: die Kopie liegt unter ihrem endgültigen Namen, Daten und Umbenennung stehen auf dem
            /// Datenträger (FileCopier mit move). Gelöscht wird die Quelle nur, wenn die Kopie eine andere Datei ist als die Quelle, vollständig
            /// ist und die Quelle seit dem Planen unverändert.
            /// </summary>
            async Task DeleteSourceAsync(PlanItem item, FileCopyResult copy)
            {
                // ein ersetztes Ziel lässt sich nicht zurücknehmen: kein Schritt, nur der Hinweis im Titel
                if (copy.Replaced) undo.NoteOverwritten();
                string src = item.SourcePath;
                var (ok, check) = await errors.TryAsync(src, () => Check(item, copy)).ConfigureAwait(false);
                if (!ok) return;                           // Prüfung übersprungen (steht in den Issues): Quelle bleibt
                if (check.Keep)
                {
                    if (check.Issue != null) job.AddIssue(new JobIssue(src, check.Issue));
                    else Arrived(item, copy);     // Quelle schon weg: die Kopie am Ziel ist jetzt der Eintrag
                    return;
                }
                // scheitert das Löschen, bleiben Kopie und Quelle (Rückfrage; übersprungen steht in den Issues)
                var (deleted, _) = await errors.TryAsync(src, () => { JobErrors.IfPresent(src, () => fs.DeleteFile(src)); return true; }).ConfigureAwait(false);
                if (deleted) Arrived(item, copy);
            }

            /// <summary>Die Datei ist ganz am Ziel, die Quelle weg: verschoben (MovedFiles, Journal) – oder, hat sie ein Ziel ersetzt, nur für die Listen.</summary>
            void Arrived(PlanItem item, FileCopyResult copy)
            {
                if (!copy.Replaced) _movedFiles.Add(item);
                else _other.Add(new PathChange(item.SourcePath, copy.TargetPath));
            }

            /// <summary>Keep: Quelle nicht löschen (mit Grund als Issue; ohne Grund, wenn sie schon weg ist).</summary>
            (bool Keep, string? Issue) Check(PlanItem item, FileCopyResult copy)
            {
                // über einen anderen Weg dieselbe Datei (Netzlaufwerk/UNC, Verzweigung …): die „Kopie“ ist die Quelle selbst
                if (fs.IsSameFile(item.SourcePath, copy.TargetPath))
                    return (true, L.T("Ziel und Quelle sind dieselbe Datei – die Quelle bleibt erhalten."));
                FileEntry? done = fs.Stat(copy.TargetPath);
                if (done == null || done.IsDir || done.Size != copy.BytesWritten)
                    return (true, L.T("Die Kopie am Ziel ist nicht vollständig – die Quelle bleibt erhalten."));
                FileEntry? now = fs.Stat(item.SourcePath);
                if (now == null) return (true, null);
                if (now.IsDir || now.Size != copy.BytesWritten || now.ModifiedUtc != item.Entry.ModifiedUtc)
                    return (true, L.T("Die Quelle hat sich während des Verschiebens geändert – sie bleibt erhalten."));
                return (false, null);
            }

            /// <summary>
            /// Entfernt einen Quellordner, wenn er leer ist. Nicht leer (Übersprungenes, neu Hinzugekommenes) oder schon weg: bleibt still.
            /// True = der Quellordner ist nicht mehr da (entfernt oder schon vorher weg).
            /// </summary>
            async Task<bool> RemoveIfEmptyAsync(string dir)
            {
                while (true)
                {
                    ctx.Token.ThrowIfCancellationRequested();
                    try
                    {
                        fs.DeleteEmptyDirectory(dir);
                        return true;
                    }
                    catch (Exception e) when (JobErrors.Classify(e, dir) is { } fe)
                    {
                        if (fe.Error == FsError.NotFound) return true;
                        if (fe.Error == FsError.NotEmpty) return false;
                        if (!await errors.HandleAsync(dir, fe).ConfigureAwait(false)) return false;
                    }
                }
            }

            // ---------- selbes Laufwerk: umbenennen ----------

            /// <summary>Die Quellen mit diesen Nummern (im Auftrag) per Umbenennen, jede in ihr Ziel (mit Ordnerstruktur dort angelegt).</summary>
            async Task MoveWithinAsync(List<int> indices)
            {
                ctx.Report(p => p.FilesTotal += indices.Count);
                foreach (int i in indices)
                {
                    string src = request.Sources[i];
                    await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                    var (ok, entry) = await errors.TryAsync(src, () => fs.Stat(src) ?? throw JobErrors.NotFound(src)).ConfigureAwait(false);
                    string dir = request.TargetFor(i);
                    if (ok && await copier.EnsureTargetAsync(dir).ConfigureAwait(false)) await MoveItemAsync(src, entry!, dir).ConfigureAwait(false);
                    ctx.Report(p => p.FilesDone++);
                }
            }

            /// <summary>Verschiebt einen Eintrag per Umbenennen nach <paramref name="targetDir"/> (Konflikte, Zusammenführen, Fehler eingeschlossen).</summary>
            async Task MoveItemAsync(string src, FileEntry entry, string targetDir)
            {
                ctx.Report(p => p.CurrentFile = src);
                string name = FsPath.Name(src);
                bool appeared = false;
                while (true)
                {
                    ctx.Token.ThrowIfCancellationRequested();
                    string dest = FsPath.Combine(targetDir, name);
                    var (ok, existing) = await errors.TryAsync(dest, () => fs.Stat(dest)).ConfigureAwait(false);
                    if (!ok) return;
                    if (existing == null)
                    {
                        // das Umbenennen meldete eben „existiert“, Stat sieht nichts: als Fehler fragen statt endlos zu wiederholen
                        if (appeared && !await errors.HandleAsync(dest, JobErrors.AlreadyExists(dest)).ConfigureAwait(false)) return;
                        RenameOutcome r = await RenameAsync(src, dest, replace: false).ConfigureAwait(false);
                        if (r == RenameOutcome.Moved) _renamed.Add((src, dest));
                        if (r != RenameOutcome.TargetAppeared) return;
                        appeared = true;            // Ziel ist eben entstanden: nichts ersetzen, neu entscheiden
                        continue;
                    }
                    appeared = false;
                    if (entry.IsDir && !entry.IsLink && existing.IsDir)
                    {
                        // nie mit sich selbst zusammenführen (derselbe Ordner über einen anderen Weg): dann wie ein Konflikt mit sich selbst
                        bool? same = await copier.IsSameAsync(src, dest).ConfigureAwait(false);
                        if (same == null) return;
                        if (same == false)
                        {
                            await MergeAsync(src, dest).ConfigureAwait(false);
                            return;
                        }
                    }
                    ConflictDecision d = await copier.ResolveConflictAsync(src, entry, targetDir, name, existing, entry.IsDir).ConfigureAwait(false);
                    if (d.Action == ConflictAction.Skip) return;
                    if (d.Action == ConflictAction.UseName)
                    {
                        name = d.Name;
                        continue;
                    }
                    // Überschreiben: nur eine Datei durch eine Datei; einen Ordner ersetzt Verschieben nie
                    if (!entry.IsDir && !existing.IsDir)
                    {
                        // ersetzt: lässt sich nicht zurücknehmen – kein Schritt, nur der Hinweis im Titel; die Listen führen den Eintrag nach
                        if (await RenameAsync(src, dest, replace: true).ConfigureAwait(false) == RenameOutcome.Moved)
                        {
                            undo.NoteOverwritten();
                            _other.Add(new PathChange(src, dest));
                        }
                        return;
                    }
                    if (!await errors.HandleAsync(dest, JobErrors.AlreadyExists(dest)).ConfigureAwait(false)) return;
                }
            }

            /// <summary>Ordner gibt es am Ziel schon: seinen Inhalt hinein verschieben, danach den geleerten Quellordner entfernen.</summary>
            async Task MergeAsync(string srcDir, string destDir)
            {
                var (ok, children) = await errors.TryAsync(srcDir, () => fs.Enumerate(srcDir, ctx.Token).ToList()).ConfigureAwait(false);
                if (!ok) return;
                ctx.Report(p => p.FilesTotal += children!.Count);
                foreach (FileEntry c in children!)
                {
                    await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                    await MoveItemAsync(FsPath.Combine(srcDir, c.Name), c, destDir).ConfigureAwait(false);
                    ctx.Report(p => p.FilesDone++);
                }
                // geleert und entfernt: ein Listen-Tab, der den Quellordner selbst zeigt, bekommt den Zielordner (der Inhalt ist schon gemeldet)
                if (await RemoveIfEmptyAsync(srcDir).ConfigureAwait(false)) _other.Add(new PathChange(srcDir, destDir));
            }

            async Task<RenameOutcome> RenameAsync(string src, string dest, bool replace)
            {
                while (true)
                {
                    ctx.Token.ThrowIfCancellationRequested();
                    try
                    {
                        fs.Rename(src, dest, replace);
                        return RenameOutcome.Moved;
                    }
                    catch (Exception e) when (JobErrors.Classify(e, src) is { } fe)
                    {
                        if (!replace && fe.Error == FsError.AlreadyExists) return RenameOutcome.TargetAppeared;
                        if (!await errors.HandleAsync(src, fe).ConfigureAwait(false)) return RenameOutcome.Skipped;
                    }
                }
            }
        }
    }
}
