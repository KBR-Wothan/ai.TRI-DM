using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Führt einen bestätigten Plan des Angleichens aus (Konzept 5.6): ein Auftrag „Angleichen ({n})“, eine Rückgängig-Aktion.
    /// <list type="bullet">
    /// <item>Reihenfolge: erst Angleichen (Umbenennen/Verschieben einer Seite auf den Pfad der anderen; ein umbenannter Ordner als <b>ein</b>
    /// Ordner, danach seine Kindzeilen einzeln nach ihrer Aktion), dann Löschen (von innen nach außen), dann Kopieren (Ordner vor ihrem
    /// Inhalt).</item>
    /// <item>Vor <b>jeder</b> Aktion werden Quelle und Ziel gelesen und mit dem Vergleich verglichen (Existenz, Art, Größe, Zeit ± 2 s); weicht
    /// etwas ab, wird die Zeile übersprungen (<see cref="Skipped"/> und Issue „Seit dem Vergleich geändert“). Nie wird etwas überschrieben,
    /// das nicht im Vergleich stand: ist das Ziel inzwischen belegt oder fehlt ein Zielordner, den es beim Vergleich gab (seither gelöscht),
    /// wird übersprungen und benannt – die übrigen laufen weiter (Review Focus 5).</item>
    /// <item>Überschreiben: das alte Ziel zuerst in den Papierkorb (Schritt <see cref="UndoStepKind.Recycled"/>), dann kopieren
    /// (<see cref="UndoStepKind.Copied"/>); Löschen: in den Papierkorb. Ohne Papierkorb nur für die Einträge in <c>permanentConfirmed</c> (die Vorschau hat
    /// sie als „endgültig“ gezeigt und der Nutzer bestätigt) und dann ohne Schritt; sonst übersprungen. Beim Überschreiben entsteht die neue
    /// Fassung zuerst vollständig in der Teildatei; erst dann weicht das alte Ziel (Review M1).</item>
    /// <item>Kopieren über <see cref="FileCopier"/> (Teildatei, Prüfsumme nach <see cref="CopyDefaults.Verify"/>), Zeiten und Attribute immer
    /// mit; fehlende Zielordner werden angelegt (<see cref="UndoStepKind.Created"/> – wie S4-R13 nur, wo das Ziel einen Papierkorb hat, sonst
    /// blockierte der neue Ordner die ganze Rücknahme; aus demselben Grund dort auch kein <see cref="UndoStepKind.Copied"/>).</item>
    /// <item>Schritte in der Reihenfolge Angleichen, Löschen, Kopieren – die Rücknahme läuft rückwärts; Stempel erst am Ende (ein Ordner, in den
    /// noch kopiert wird, ändert seine Zeit).</item>
    /// </list>
    /// </summary>
    public sealed class SyncJob : Job
    {
        readonly IPlatform _platform;
        readonly UndoJournal? _undo;
        readonly CopyDefaults _options;
        readonly HashSet<SyncItem> _confirmed;   // I1: nur diese Einträge dürfen ohne Papierkorb endgültig gelöscht bzw. überschrieben werden
        readonly string[] _roots;
        readonly SyncItem[] _items;
        readonly int _count;
        readonly object _lock = new();
        readonly List<(SyncItem Item, string Result)> _skipped = [];
        IReadOnlyList<PathChange> _changes = [];

        /// <param name="options">Kopier-Einstellungen (eine eigene Kopie wird genommen; Zeiten und Attribute immer an, „nur neuere“ aus – F26).</param>
        /// <param name="permanentConfirmed">
        /// Die Einträge, die die Vorschau als „endgültig“ (kein Papierkorb) gezeigt und der Nutzer bestätigt hat (<see cref="SyncSummary.NotUndoableItems"/>,
        /// gleiche Objekte). Nur sie werden ohne Papierkorb endgültig gelöscht bzw. überschrieben; hat beim Lauf ein anderer keinen Papierkorb,
        /// wird er übersprungen und genannt (Review I1).
        /// </param>
        public SyncJob(IPlatform p, string leftRoot, string rightRoot, IReadOnlyList<SyncItem> items, UndoJournal? undo, CopyDefaults? options = null,
            IReadOnlyCollection<SyncItem>? permanentConfirmed = null)
        {
            _platform = p ?? throw new ArgumentNullException(nameof(p));
            ArgumentNullException.ThrowIfNull(items);
            _roots = [FsPath.Normalize(leftRoot ?? throw new ArgumentNullException(nameof(leftRoot))),
                FsPath.Normalize(rightRoot ?? throw new ArgumentNullException(nameof(rightRoot)))];
            _items = items.ToArray();
            _undo = undo;
            _options = options?.Clone() ?? new CopyDefaults();
            _options.KeepTimes = true;
            _options.KeepAttributes = true;
            _options.OnlyNewer = false;
            _confirmed = new HashSet<SyncItem>(permanentConfirmed ?? [], ReferenceEqualityComparer.Instance);
            _count = _items.Count(i => i.Action != SyncAction.Ignore);
        }

        public override string Title => L.F("Angleichen ({0})", _count);

        /// <summary>Übersprungene Zeilen mit Grund (übersetzt); vollständig, sobald der Auftrag fertig ist.</summary>
        public IReadOnlyList<(SyncItem Item, string Result)> Skipped
        {
            get { lock (_lock) return _skipped.ToArray(); }
        }

        /// <summary>Kennung der aufgezeichneten Rückgängig-Aktion (null: nichts aufgezeichnet).</summary>
        public Guid? UndoActionId { get; private set; }

        ((string From, string To)[] Left, (string From, string To)[] Right, StringComparison Sc)? _after;

        /// <summary>
        /// Wo die Einträge einer Zeile nach dem Lauf liegen sollten, relativ zu den Seiten: ihre Pfade nach den Umbenennungen des Laufs, für eine
        /// Seite ohne Eintrag der entsprechende Pfad (wohin kopiert wurde bzw. worden wäre). Ob dort etwas liegt, sagt erst das Dateisystem
        /// (<see cref="SyncRefresh"/>). Erst nach dem Lauf gültig.
        /// </summary>
        public (string Left, string Right) PathsAfter(SyncItem it)
        {
            ArgumentNullException.ThrowIfNull(it);
            var after = _after ?? throw new InvalidOperationException(@"SyncJob: noch nicht gelaufen");
            CompareRow r = it.Row;
            string left = r.Left ?? Counterpart(it, r.Right!, Rx, after.Sc);
            string right = r.Right ?? Counterpart(it, r.Left!, Lx, after.Sc);
            return (Cur(after.Left, left, after.Sc), Cur(after.Right, right, after.Sc));
        }

        /// <summary>Umbenanntes/Verschobenes (alt → neu) und Gelöschtes (→ null), je ursprünglichem Pfad einmal (F36).</summary>
        public override IReadOnlyList<PathChange> PathChanges => Volatile.Read(ref _changes);

        // ---- Lauf ----

        const int Lx = 0, Rx = 1;

        sealed class Run
        {
            public required IFileSystem Fs;
            public required FileCopier Copier;
            public readonly List<(string From, string To)>[] Renames = [[], []];
            public readonly HashSet<string>[] Known = new HashSet<string>[2];
            public readonly HashSet<SyncItem> Skipped = new(ReferenceEqualityComparer.Instance);
            public readonly List<(UndoStepKind Kind, string From, string To, DateTime? Recycled)> MatchSteps = [];
            public readonly List<(UndoStepKind Kind, string From, string To, DateTime? Recycled)> DeleteSteps = [];
            public readonly List<(UndoStepKind Kind, string From, string To, DateTime? Recycled)> CopySteps = [];
            public readonly List<(string Target, FileEntry Source)> CreatedFolders = [];
            public readonly Dictionary<string, string?> Changes = new(StringComparer.Ordinal);
            public IReadOnlyList<string> MatchRoots = [];
        }

        protected internal override async Task RunAsync(JobContext ctx)
        {
            IFileSystem fs = _platform.Fs;
            var errors = new JobErrors(this, ctx, _platform.Shell);
            var copier = new FileCopier(fs, this, ctx, errors, _options);
            copier.AnswerAllConflicts(new ConflictAnswer(ConflictChoice.Skip, ForAll: true));
            var run = new Run { Fs = fs, Copier = copier };
            for (int s = 0; s < 2; s++) run.Known[s] = KnownFolders(s, fs.NameComparer);
            long bytes = _items.Where(i => i.Action is SyncAction.CopyToRight or SyncAction.CopyToLeft && !i.Row.IsFolder)
                .Sum(i => (i.Action == SyncAction.CopyToRight ? i.Row.LeftEntry : i.Row.RightEntry)?.Size ?? 0);
            ctx.Report(p =>
            {
                p.FilesTotal = _count;
                p.BytesTotal = bytes;
            });
            var undo = new UndoRecorder(_undo, Title, UndoRecorder.UserOrigin);
            try
            {
                foreach (SyncItem it in PreOrder())
                    if (it.Action is SyncAction.MatchRight or SyncAction.MatchLeft) await StepAsync(ctx, run, it, () => MatchAsync(run, it)).ConfigureAwait(false);
                run.MatchRoots = copier.CreatedRoots.ToArray();
                foreach (SyncItem it in PostOrder())
                    if (it.Action is SyncAction.DeleteLeft or SyncAction.DeleteRight) await StepAsync(ctx, run, it, () => DeleteAsync(run, it)).ConfigureAwait(false);
                foreach (SyncItem it in PreOrder())
                    if (it.Action is SyncAction.CopyToRight or SyncAction.CopyToLeft) await StepAsync(ctx, run, it, () => CopyAsync(run, it), countsItself: it.Row.IsFolder).ConfigureAwait(false);
            }
            finally
            {
                // auch nach Abbruch oder Fehler: was bis dahin geschehen ist
                FolderTimes(run);
                Record(run, undo);
                undo.Commit(this, _roots[Lx]);
                UndoActionId = undo.CommittedId;
                lock (_lock) _after = (run.Renames[Lx].ToArray(), run.Renames[Rx].ToArray(), Sc(run));
                Volatile.Write(ref _changes, run.Changes.Select(c => new PathChange(c.Key, c.Value)).ToList());
            }
        }

        /// <summary>Eine Aktion mit Abbruch, Anhalten und Fortschritt; Dateifehler, die nicht über die Rückfragen gehen, werden zur übersprungenen Zeile.</summary>
        async Task StepAsync(JobContext ctx, Run run, SyncItem it, Func<Task<string?>> action, bool countsItself = true)
        {
            ctx.Token.ThrowIfCancellationRequested();
            await ctx.WaitIfPausedAsync().ConfigureAwait(false);
            string? skipped;
            try
            {
                skipped = await action().ConfigureAwait(false);
            }
            catch (Exception e) when (JobErrors.Classify(e, Display(it)) is { } fe)
            {
                skipped = fe.Message;
                run.Skipped.Add(it);   // Review M4: auch nichts in einen Ordner, dessen Schritt scheiterte
            }
            if (skipped != null) Skip(it, skipped);
            if (countsItself || skipped != null) ctx.Report(p => p.FilesDone++);
        }

        void Skip(SyncItem it, string reason)
        {
            lock (_lock) _skipped.Add((it, reason));
            AddIssue(new JobIssue(Display(it), reason));
        }

        string Display(SyncItem it)
        {
            Side? side = SyncPlanner.TargetSide(it.Action);
            CompareRow r = it.Row;
            string? rel = side == Side.Right ? r.Right ?? r.Left : r.Left ?? r.Right;
            return Full(side == Side.Right ? Rx : Lx, rel ?? "");
        }

        // ---- Reihenfolge ----

        IEnumerable<SyncItem> Roots() => _items.Where(i => i.Parent == null || Array.IndexOf(_items, i.Parent) < 0);

        IEnumerable<SyncItem> PreOrder()
        {
            var stack = new Stack<SyncItem>(Roots().Reverse());
            while (stack.Count > 0)
            {
                SyncItem it = stack.Pop();
                yield return it;
                for (int k = it.Children.Count - 1; k >= 0; k--) stack.Push(it.Children[k]);
            }
        }

        IEnumerable<SyncItem> PostOrder() => PreOrder().Reverse();

        // ---- Pfade ----

        string Full(int side, string rel) => rel.Length == 0 ? _roots[side] : FsPath.Combine(_roots[side], rel);

        /// <summary>Wo ein Pfad (wie im Vergleich) jetzt liegt – nach den Umbenennungen dieses Laufs auf der Seite.</summary>
        static string Cur(Run run, int side, string rel, StringComparison sc) => Cur(run.Renames[side], rel, sc);

        static string Cur(IEnumerable<(string From, string To)> renames, string rel, StringComparison sc)
        {
            foreach (var (from, to) in renames)
            {
                if (string.Equals(rel, from, sc)) rel = to;
                else if (RelPath.IsInside(rel, from, sc)) rel = to + rel.Substring(from.Length);
            }
            return rel;
        }

        /// <summary>
        /// Der Pfad auf der anderen Seite, der <paramref name="rel"/> (Seite <paramref name="from"/>) entspricht: gleich, außer die Zeile liegt in
        /// einem umbenannten Ordner – dann in dessen Namen auf der anderen Seite.
        /// </summary>
        static string Counterpart(SyncItem it, string rel, int from, StringComparison sc)
        {
            for (SyncItem? p = it.Parent; p != null; p = p.Parent)
            {
                if (p.Row.State != CompareState.FolderMoved || p.Row.Left == null || p.Row.Right == null) continue;
                string a = from == Lx ? p.Row.Left : p.Row.Right, b = from == Lx ? p.Row.Right : p.Row.Left;
                if (string.Equals(rel, a, sc)) return b;
                return RelPath.IsInside(rel, a, sc) ? b + rel.Substring(a.Length) : rel;
            }
            return rel;
        }

        /// <summary>Ordner, die beim Vergleich auf der Seite bestanden (jeder Ordner über einem Eintrag der Seite und jede Ordnerzeile mit Eintrag).</summary>
        HashSet<string> KnownFolders(int side, StringComparer cmp)
        {
            var known = new HashSet<string>(cmp);
            foreach (SyncItem it in _items)
            {
                CompareRow r = it.Row;
                string? rel = side == Lx ? r.Left : r.Right;
                FileEntry? e = side == Lx ? r.LeftEntry : r.RightEntry;
                if (rel == null) continue;
                if (e is { IsDir: true }) known.Add(rel);
                for (string d = RelPath.Parent(rel); d.Length > 0 && known.Add(d); d = RelPath.Parent(d)) { }
            }
            return known;
        }

        StringComparison Sc(Run run) => RelPath.Comparison(run.Fs.NameComparer);

        bool CanRecycle(string path)
        {
            try { return _platform.Shell.CanRecycle(path); }
            catch (Exception e) when (JobErrors.Classify(e, path) != null) { return false; }
        }

        // ---- Prüfen ----

        static string ChangedText() => L.T("Seit dem Vergleich geändert");

        static string OccupiedText() => L.T("Ziel ist inzwischen belegt – nichts überschrieben");

        static string FolderGoneText() => L.T("Zielordner fehlt (seit dem Vergleich gelöscht)");

        /// <summary>Null, wenn der Eintrag jetzt (<paramref name="now"/>) so ist wie beim Vergleich (<paramref name="then"/>; Ordner: nur Art).</summary>
        static string? Differs(FileEntry? now, FileEntry? then)
        {
            if (then == null) return now == null ? null : OccupiedText();
            if (now == null || now.IsDir != then.IsDir) return ChangedText();
            if (now.IsDir) return null;
            return FileStamp.From(now).Matches(FileStamp.From(then)) ? null : ChangedText();
        }

        /// <summary>
        /// Stellt sicher, dass der Zielordner <paramref name="baseDir"/> (Pfad wie im Vergleich) auf der Seite da ist: fehlt er oder einer darüber,
        /// den es beim Vergleich gab (seither gelöscht), oder liegt dort eine Datei – Grund; fehlt nur, was es nie gab, wird es angelegt.
        /// Rückgabe: voller Pfad des Ordners bzw. der Grund.
        /// </summary>
        async Task<(string? Dir, string? Skip)> EnsureDirAsync(Run run, int side, string baseDir)
        {
            StringComparison sc = Sc(run);
            for (string b = baseDir; ; b = RelPath.Parent(b))
            {
                FileEntry? e = run.Fs.Stat(Full(side, Cur(run, side, b, sc)));
                if (e != null)
                {
                    if (!e.IsDir) return (null, OccupiedText());
                    break;
                }
                if (b.Length == 0 || run.Known[side].Contains(b)) return (null, FolderGoneText());
            }
            string dir = Full(side, Cur(run, side, baseDir, sc));
            if (!await run.Copier.EnsureTargetAsync(dir).ConfigureAwait(false)) return (null, L.T("Zielordner ließ sich nicht anlegen"));
            return (dir, null);
        }

        // ---- Angleichen ----

        async Task<string?> MatchAsync(Run run, SyncItem it)
        {
            CompareRow r = it.Row;
            if (r.Left == null || r.Right == null) return ChangedText();
            int side = it.Action == SyncAction.MatchRight ? Rx : Lx, other = 1 - side;
            StringComparison sc = Sc(run);
            string srcBase = side == Lx ? r.Left : r.Right;
            string dstBase = Counterpart(it, other == Lx ? r.Left : r.Right, other, sc);
            string srcRel = Cur(run, side, srcBase, sc), dstRel = Cur(run, side, dstBase, sc);
            string src = Full(side, srcRel), dst = Full(side, dstRel);
            if (Differs(run.Fs.Stat(src), side == Lx ? r.LeftEntry : r.RightEntry) is { } changed) return changed;
            bool caseOnly = string.Equals(srcRel, dstRel, StringComparison.OrdinalIgnoreCase) && run.Fs.NameComparer.Equals(src, dst);
            if (string.Equals(srcRel, dstRel, StringComparison.Ordinal)) return null;
            if (!caseOnly && run.Fs.Stat(dst) != null) return OccupiedText();      // Review Focus 5: nie ersetzen
            var (_, skip) = await EnsureDirAsync(run, side, RelPath.Parent(dstBase)).ConfigureAwait(false);
            if (skip != null) return skip;
            run.Fs.Rename(src, dst, replace: false);
            run.Renames[side].Add((srcRel, dstRel));
            run.MatchSteps.Add((UndoStepKind.Moved, src, dst, null));
            NoteChange(run, src, dst);
            return null;
        }

        /// <summary>
        /// Pfadänderung je ursprünglichem Pfad einmal, mit dem letzten Ort (A→B, dann B→C wird A→C). Liegt <paramref name="from"/> in einem
        /// schon verschobenen Ordner (B→A, dann A\x→A\y), gilt sie vom ursprünglichen Pfad aus (B\x→A\y – Review M6).
        /// </summary>
        static void NoteChange(Run run, string from, string? to)
        {
            StringComparer cmp = run.Fs.NameComparer;
            foreach (var (k, v) in run.Changes.ToArray())
                if (v != null && cmp.Equals(v, from))
                {
                    run.Changes[k] = to;
                    return;
                }
            // der innerste schon verschobene Ordner, in dem der Pfad jetzt liegt
            (string Key, string Value)? outer = null;
            foreach (var (k, v) in run.Changes)
                if (v != null && !cmp.Equals(v, from) && FsPath.IsSameOrInside(v, from, cmp) && (outer == null || v.Length > outer.Value.Value.Length))
                    outer = (k, v);
            if (outer is { } o) from = o.Key + from.Substring(o.Value.Length);
            run.Changes[from] = to;
        }

        // ---- Löschen ----

        async Task<string?> DeleteAsync(Run run, SyncItem it)
        {
            CompareRow r = it.Row;
            int side = it.Action == SyncAction.DeleteLeft ? Lx : Rx;
            string? baseRel = side == Lx ? r.Left : r.Right;
            if (baseRel == null) return ChangedText();
            string path = Full(side, Cur(run, side, baseRel, Sc(run)));
            FileEntry? now = run.Fs.Stat(path);
            if (Differs(now, side == Lx ? r.LeftEntry : r.RightEntry) is { } changed) return changed;
            if (now!.IsDir && run.Fs.Enumerate(path, CancellationToken.None).Any()) return L.T("Ordner nicht leer – nicht gelöscht");
            return await RemoveAsync(run, it, path, now.IsDir, run.DeleteSteps, overwrite: false).ConfigureAwait(false);
        }

        /// <summary>
        /// In den Papierkorb (Schritt Recycled) bzw. ohne Papierkorb endgültig – nur, wenn der Nutzer genau diesen Eintrag als „endgültig“ bestätigt
        /// hat (I1). Null = weg. <paramref name="overwrite"/>: das alte Ziel weicht einer neuen Fassung (Grund und Pfadänderung entsprechend).
        /// </summary>
        async Task<string?> RemoveAsync(Run run, SyncItem it, string path, bool isDir, List<(UndoStepKind, string, string, DateTime?)> steps, bool overwrite)
        {
            if (CanRecycle(path))
            {
                DateTime before = DateTime.UtcNow;
                IReadOnlyList<RecycleFailure> failed = await Task.Run(() => _platform.Shell.Recycle([path])).ConfigureAwait(false);
                if (failed.Count > 0) return failed[0].Message;
                if (run.Fs.Stat(path) != null) return L.T("Nicht in den Papierkorb gekommen");
                steps.Add((UndoStepKind.Recycled, path, "", before));
            }
            else
            {
                if (!_confirmed.Contains(it))
                    return overwrite ? L.T("Kein Papierkorb – endgültiges Überschreiben nicht bestätigt") : L.T("Kein Papierkorb – endgültiges Löschen nicht bestätigt");
                if (isDir) run.Fs.DeleteEmptyDirectory(path);
                else run.Fs.DeleteFile(path);
            }
            if (!overwrite) NoteChange(run, path, null);   // überschrieben: der Pfad bleibt (neuer Inhalt)
            return null;
        }

        // ---- Kopieren ----

        async Task<string?> CopyAsync(Run run, SyncItem it)
        {
            for (SyncItem? p = it.Parent; p != null; p = p.Parent)
                if (run.Skipped.Contains(p)) return SkipTree(run, it, L.T("Ordner darüber übersprungen"));
            CompareRow r = it.Row;
            int from = it.Action == SyncAction.CopyToRight ? Lx : Rx, to = 1 - from;
            StringComparison sc = Sc(run);
            string? srcBase = from == Lx ? r.Left : r.Right;
            if (srcBase == null) return SkipTree(run, it, ChangedText());
            string? existingBase = to == Lx ? r.Left : r.Right;
            string dstBase = existingBase ?? Counterpart(it, srcBase, from, sc);
            string src = Full(from, Cur(run, from, srcBase, sc));
            FileEntry? source = run.Fs.Stat(src);
            if (Differs(source, from == Lx ? r.LeftEntry : r.RightEntry) is { } changed) return SkipTree(run, it, changed);
            string dst = Full(to, Cur(run, to, dstBase, sc));
            FileEntry? target = run.Fs.Stat(dst);
            FileEntry? targetThen = to == Lx ? r.LeftEntry : r.RightEntry;
            if (Differs(target, targetThen) is { } occupied) return SkipTree(run, it, occupied);
            var (dir, skip) = await EnsureDirAsync(run, to, RelPath.Parent(dstBase)).ConfigureAwait(false);
            if (skip != null) return SkipTree(run, it, skip);
            bool recyclable = CanRecycle(dst);
            if (source!.IsDir)
            {
                if (!await run.Copier.EnsureTargetAsync(dst).ConfigureAwait(false)) return SkipTree(run, it, L.T("Zielordner ließ sich nicht anlegen"));
                run.CreatedFolders.Add((dst, source));
                return null;
            }
            string name = FsPath.Name(dst);
            FileCopyResult? copied;
            if (target != null)
            {
                // Überschreiben (M1): die neue Fassung entsteht zuerst vollständig in der Teildatei; erst dann weicht das alte Ziel – in den
                // Papierkorb bzw. ohne Papierkorb (nur bestätigt, I1) durch Ersetzen. Scheitert das Kopieren, bleibt das alte Ziel, wo es war.
                if (recyclable)
                {
                    string? refused = null;
                    bool removed = false;
                    copied = await run.Copier.CopyReplacingAsync(src, source, dir!, name, async () =>
                    {
                        if (removed) return true;   // ein Wiederholen nach einem Fehler beim Umbenennen
                        refused = await RemoveAsync(run, it, dst, isDir: false, run.CopySteps, overwrite: true).ConfigureAwait(false);
                        removed = refused == null;
                        return removed;
                    }).ConfigureAwait(false);
                    if (refused != null) return refused;
                    // die alte Fassung ist im Papierkorb, die neue kam nicht an: der Pfad ist weg
                    if (copied == null && removed)
                    {
                        if (run.Fs.Stat(dst) == null) NoteChange(run, dst, null);
                        // Final-Review Minor 2: ehrlich sagen, wo die alte Fassung ist (der Schritt „in den Papierkorb“ ist aufgezeichnet)
                        return L.T("Alte Fassung liegt im Papierkorb, die neue wurde nicht abgelegt – Strg+Z holt die alte zurück");
                    }
                }
                else
                {
                    if (!_confirmed.Contains(it)) return L.T("Kein Papierkorb – endgültiges Überschreiben nicht bestätigt");
                    copied = await run.Copier.CopyReplacingAsync(src, source, dir!, name).ConfigureAwait(false);
                }
            }
            else copied = await run.Copier.CopyFileAsync(src, source, dir!, name).ConfigureAwait(false);
            if (copied == null)
                return Issues.Any(i => run.Fs.NameComparer.Equals(i.Path, dst) || run.Fs.NameComparer.Equals(i.Path, src)) ? L.T("Nicht kopiert") : OccupiedText();
            if (recyclable) run.CopySteps.Add((UndoStepKind.Copied, src, copied.TargetPath, null));
            return null;
        }

        static string SkipTree(Run run, SyncItem it, string reason)
        {
            run.Skipped.Add(it);
            return reason;
        }

        /// <summary>Angelegte Ordner bekommen Zeiten und Attribute ihrer Quelle – von innen nach außen, nach dem Hineinkopieren.</summary>
        static void FolderTimes(Run run)
        {
            for (int i = run.CreatedFolders.Count - 1; i >= 0; i--)
            {
                var (target, source) = run.CreatedFolders[i];
                try
                {
                    run.Fs.SetMetadata(target, source.ModifiedUtc, source.CreatedUtc, source.Attributes);
                }
                catch (Exception e) when (JobErrors.Classify(e, target) != null)
                {
                    System.Diagnostics.Trace.TraceWarning(@"SyncJob: Ordnerzeiten: " + e.Message);
                }
            }
        }

        // ---- Rückgängig ----

        /// <summary>
        /// Schritte in der Reihenfolge des Laufs (die Rücknahme geht rückwärts): angelegte Ordner des Angleichens, Umbenennungen, Gelöschtes,
        /// angelegte Ordner des Kopierens, Überschriebenes und Kopiertes (außer in einem angelegten Ordner – der steht für alles darin). Angelegtes
        /// nur, wo ein Papierkorb ist (S4-R13). Umbenennen im selben Ordner wird ein Schritt Renamed, wenn kein anderes Angleichen darin oder
        /// darüber liegt (sonst Moved, damit die Rücknahme der Reihe nach geht).
        /// </summary>
        void Record(Run run, UndoRecorder undo)
        {
            IFileSystem fs = run.Fs;
            StringComparer cmp = fs.NameComparer;
            IReadOnlyList<string> all = run.Copier.CreatedRoots;
            var matchRoots = all.Where(x => run.MatchRoots.Contains(x, cmp)).ToArray();
            var copyRoots = all.Where(x => !run.MatchRoots.Contains(x, cmp)).ToArray();
            void Created(IEnumerable<string> roots)
            {
                foreach (string root in roots)
                    if (CanRecycle(root)) undo.AddAt(fs, UndoStepKind.Created, "", root);
            }
            Created(matchRoots);
            foreach (var (kind, from, to, _) in run.MatchSteps)
            {
                bool sameDir = cmp.Equals(FsPath.Parent(from) ?? "", FsPath.Parent(to) ?? "");
                bool nested = run.MatchSteps.Any(o => !ReferenceEquals(o.To, to) && (FsPath.IsSameOrInside(to, o.To, cmp) || FsPath.IsSameOrInside(o.To, to, cmp)));
                undo.AddAt(fs, sameDir && !nested ? UndoStepKind.Renamed : kind, from, to);
            }
            foreach (var (_, from, _, at) in run.DeleteSteps) undo.Add(new UndoStep(UndoStepKind.Recycled, from, "", null, at));
            Created(copyRoots);
            foreach (var (kind, from, to, at) in run.CopySteps)
            {
                if (kind == UndoStepKind.Recycled) undo.Add(new UndoStep(UndoStepKind.Recycled, from, "", null, at));
                else if (!all.Any(root => FsPath.IsSameOrInside(root, to, cmp) && CanRecycle(root))) undo.AddAt(fs, kind, from, to);
            }
        }
    }
}
