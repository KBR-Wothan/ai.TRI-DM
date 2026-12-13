using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Führt die gewählten Zeilen eines Aufräum-Vorschlags aus (Konzept 5.7a „Ordner aufräumen“). Zeilen mit Konflikt (Invalid, Duplicate,
    /// Exists) lehnt der Konstruktor ab (<see cref="ArgumentException"/>), ebenso eine als Ok ausgegebene Zeile, deren Ordner
    /// <see cref="FolderOrganizer.NormalizeFolder"/> nicht unverändert besteht oder deren Namen keine einfachen Namen sind; Unchanged und nicht
    /// gewählte werden übergangen.
    /// <para>
    /// Vor jeder Datei wird neu geprüft (der Vorschlag ist alt, <see cref="ExistingNames"/> kennt keine Datei-ID): Quelle da, eine Datei und mit
    /// Größe und Änderungszeit (± 2 s) wie beim Vorschlag; jede Ordnerebene bis zum Ziel ein echter Ordner (keine Datei, keine Verknüpfung –
    /// nie hinein oder hindurch; eine Ebene mit Datei oder Verknüpfung sperrt alle Zeilen darunter); Ziel frei (nach
    /// <see cref="IFileSystem.NameComparer"/>; nur dieselbe Datei bei reiner Schreibweisen-Änderung). Sonst wird die Zeile übersprungen und mit
    /// Grund genannt (<see cref="Skipped"/> und Issues), die anderen laufen weiter. Fehlende Ordner entstehen erst, wenn die erste Datei
    /// hineingeht (kein leerer Ordner für lauter übersprungene Zeilen). Verschoben wird mit <see cref="IFileSystem.Rename"/> ohne Ersetzen –
    /// das Ziel liegt immer unter dem Ordner, also auf demselben Laufwerk; reine Groß-/Kleinschreibung kann <see cref="IFileSystem.Rename"/>
    /// selbst. Nie wird ersetzt oder gelöscht. Dateifehler über <see cref="JobErrors"/>.
    /// </para>
    /// Eine Rückgängig-Aktion mit dem Titel des Auftrags, auch nach Fehler oder Abbruch mit allem, was geschehen ist: <see cref="UndoStepKind.Created"/>
    /// je angelegtem Ordner gleich nach dem Anlegen (nur wo es einen Papierkorb gibt – die Rücknahme löscht nie endgültig; ohne bleibt der leere
    /// Ordner nach Strg+Z stehen), <see cref="UndoStepKind.Moved"/> je Datei gleich nach dem Verschieben. Die Rücknahme holt so erst die Dateien
    /// zurück und legt dann die Ordner in den Papierkorb. Greift auf das Dateisystem zu – läuft nur in der Warteschlange.
    /// </summary>
    public sealed class OrganizeJob : Job
    {
        static readonly TimeSpan TimeTolerance = TimeSpan.FromSeconds(2);

        readonly IPlatform _platform;
        readonly string _root;
        readonly UndoJournal? _journal;
        readonly OrganizeRow[] _rows;
        readonly List<(OrganizeRow Row, string Reason)> _skipped = new();
        readonly Dictionary<string, string> _blocked;      // Ordnerebene (relativ) → Grund, warum nichts darunter geht
        int _moved;
        readonly List<PathChange> _moves = new();         // je verschobener Datei alt → neu (nur der Lauf schreibt, eine Zeile nach der anderen)
        IReadOnlyList<PathChange> _changes = [];

        public OrganizeJob(IPlatform p, string root, IReadOnlyList<OrganizeRow> rows, UndoJournal? journal)
        {
            ArgumentNullException.ThrowIfNull(p);
            ArgumentNullException.ThrowIfNull(root);
            ArgumentNullException.ThrowIfNull(rows);
            if (!FsPath.IsFullyQualified(root)) throw new ArgumentException(null, nameof(root));
            _platform = p;
            _root = FsPath.Normalize(root);
            _journal = journal;
            IFileSystem fs = p.Fs;
            _blocked = new Dictionary<string, string>(fs.NameComparer);
            var list = new List<OrganizeRow>();
            foreach (OrganizeRow r in rows)
            {
                if (!r.Selected || r.State == OrganizeState.Unchanged) continue;
                if (r.State != OrganizeState.Ok)
                    throw new ArgumentException(L.F("Die Vorschau hat Konflikte: {0} – {1}", DisplayText.Visible(r.Item.Name), r.Message ?? r.State.ToString()), nameof(rows));
                // noch einmal ohne Vertrauen in die Zeile: nur relative Ordner unter der Wurzel, nur einfache Namen
                string? folder = FolderOrganizer.NormalizeFolder(r.Folder, fs, out string? why);
                if (folder == null || !string.Equals(folder, r.Folder, StringComparison.Ordinal))
                    throw new ArgumentException(L.F("Die Vorschau hat Konflikte: {0} – {1}", DisplayText.Visible(r.Item.Name),
                        why ?? L.T("Der Zielordner muss innerhalb des Ordners liegen.")), nameof(rows));
                // Namensregeln nur für einen neuen Namen; der Quellname ist, wie er auf dem Datenträger liegt (kann Format- oder Sonderzeichen haben)
                string? invalid = null;
                if (r.NewName.Length > 0)
                {
                    invalid = FileOps.CheckName(fs, r.NewName);
                    if (invalid == null && r.NewName.Contains(':')) invalid = L.T("Bitte nur einen Namen angeben, keinen Pfad.");
                    // wie die Prüfung: nichts Unsichtbares (Format-, Richtungs-, Tag-Zeichen) im neuen Namen, auch wenn die Zeile als Ok kommt
                    if (invalid == null && DisplayText.HasInvisible(r.NewName)) invalid = L.T("Der Name enthält unsichtbare Steuer- oder Formatzeichen.");
                }
                if (invalid != null) throw new ArgumentException(L.F("Die Vorschau hat Konflikte: {0} – {1}", DisplayText.Visible(r.Item.Name), invalid), nameof(rows));
                if (folder.Length == 0 && string.Equals(r.TargetName, r.Item.Name, StringComparison.Ordinal)) continue;
                list.Add(r);
            }
            // doppelte Quellen oder Ziele unter den gewählten Zeilen (Check markiert sie; hier nur die Absicherung)
            StringComparer keys = FolderOrganizer.Keys(fs);      // wie die Prüfung: auch NFC/NFD-Doppelgänger
            OrganizeRow? twice = list.GroupBy(r => r.Item.Name, keys).Concat(list.GroupBy(r => r.RelativeTarget, keys))
                .FirstOrDefault(g => g.Count() > 1)?.First();
            if (twice != null)
                throw new ArgumentException(L.F("Die Vorschau hat Konflikte: {0} – {1}", DisplayText.Visible(twice.Item.Name), L.T("Mehrere Dateien haben dasselbe Ziel.")), nameof(rows));
            _rows = list.ToArray();
        }

        public override string Title => L.F("Ordner aufräumen ({0})", _rows.Length);

        /// <summary>Nach dem Lauf: übersprungene Zeilen mit Grund (übersetzt) – auch als Issues des Auftrags.</summary>
        public IReadOnlyList<(OrganizeRow Row, string Reason)> Skipped
        {
            get { lock (_skipped) return _skipped.ToArray(); }
        }

        /// <summary>So viele Dateien sind an ihrem Ziel.</summary>
        public int Moved => System.Threading.Volatile.Read(ref _moved);

        /// <summary>
        /// Nach dem Lauf (auch nach Fehler oder Abbruch): je Datei, die an ihrem Ziel steht, alt → neu, damit offene Listen-Tabs folgen; neu
        /// angelegte Ordner fehlen (<see cref="Job.PathChanges"/>).
        /// </summary>
        public override IReadOnlyList<PathChange> PathChanges => System.Threading.Volatile.Read(ref _changes);

        protected internal override async Task RunAsync(JobContext ctx)
        {
            if (_rows.Length == 0) return;
            IFileSystem fs = _platform.Fs;
            var errors = new JobErrors(this, ctx, _platform.Shell);
            var undo = new UndoRecorder(_journal, Title, UndoRecorder.UserOrigin);
            ctx.Report(p => p.FilesTotal = _rows.Length);
            int done = 0;
            try
            {
                foreach (OrganizeRow row in _rows)
                {
                    await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                    ctx.Report(p => p.CurrentFile = row.Item.Name);
                    await OneAsync(fs, errors, undo, row).ConfigureAwait(false);
                    int n = ++done;
                    ctx.Report(p => p.FilesDone = n);
                }
            }
            finally
            {
                // auch nach Fehler oder Abbruch: alles, was geschehen ist, als eine Aktion; die Listen-Tabs folgen den Verschiebungen
                System.Threading.Volatile.Write(ref _changes, _moves.ToArray());
                undo.Commit(this, _root);
            }
        }

        /// <summary>Eine Zeile: prüfen, Zielordner sicherstellen, verschieben, aufzeichnen – oder übersprungen mit Grund.</summary>
        async Task OneAsync(IFileSystem fs, JobErrors errors, UndoRecorder undo, OrganizeRow row)
        {
            string from = FsPath.Combine(_root, row.Item.Name);

            var (read, source) = await errors.TryAsync(from, () => fs.Stat(from)).ConfigureAwait(false);
            if (!read) { SkippedByError(row, from); return; }
            if (source == null) { Skip(row, from, L.T("Nicht (mehr) vorhanden")); return; }
            if (source.IsDir || source.IsLink || source.Size != row.Item.Size
                || (source.ModifiedUtc - row.Item.ModifiedUtc).Duration() > TimeTolerance)
            {
                Skip(row, from, L.T("Seit dem Vorschlag geändert"));
                return;
            }

            // Ordnerebenen vorher nur prüfen (nichts anlegen, solange das Ziel nicht frei ist)
            var (folderOk, dir, missing) = await WalkAsync(fs, errors, row, from).ConfigureAwait(false);
            if (!folderOk) return;
            string to = FsPath.Combine(dir, row.TargetName);
            if (!FsPath.IsSameOrInside(_root, to, fs.NameComparer)) { Skip(row, from, L.T("Der Zielordner muss innerhalb des Ordners liegen.")); return; }

            if (missing == 0)
            {
                var (seen, target) = await errors.TryAsync(to, () => fs.Stat(to)).ConfigureAwait(false);
                if (!seen) { SkippedByError(row, from); return; }
                if (target != null)
                {
                    bool caseOnly = row.Folder.Length == 0 && fs.NameComparer.Equals(row.TargetName, row.Item.Name);
                    var (asked, same) = caseOnly
                        ? await errors.TryAsync(to, () => fs.IsSameFile(from, to)).ConfigureAwait(false)
                        : (true, false);
                    if (!asked) { SkippedByError(row, from); return; }
                    if (!same) { Skip(row, from, L.T("Am Ziel existiert bereits ein Element mit diesem Namen")); return; }
                }
            }
            else if (!await CreateMissingAsync(fs, errors, undo, row, from).ConfigureAwait(false)) return;

            var (renamed, _) = await errors.TryAsync(from, () =>
            {
                fs.Rename(from, to, replace: false);
                return true;
            }).ConfigureAwait(false);
            if (!renamed) { SkippedByError(row, from); return; }
            undo.AddAt(fs, UndoStepKind.Moved, from, to);
            _moves.Add(new PathChange(from, to));
            System.Threading.Interlocked.Increment(ref _moved);
        }

        /// <summary>
        /// Geht die Ebenen des Zielordners durch: jede vorhandene muss ein echter Ordner sein (sonst ist die Ebene gesperrt und die Zeile
        /// übersprungen). Liefert den vollen Ordnerpfad und wie viele Ebenen (von unten) noch fehlen.
        /// </summary>
        async Task<(bool Ok, string Dir, int Missing)> WalkAsync(IFileSystem fs, JobErrors errors, OrganizeRow row, string from)
        {
            string dir = _root, rel = "";
            int missing = 0;
            foreach (string seg in row.Folder.Length == 0 ? [] : row.Folder.Split('/'))
            {
                rel = rel.Length == 0 ? seg : rel + "/" + seg;
                dir = FsPath.Combine(dir, seg);
                if (_blocked.TryGetValue(rel, out string? why)) { Skip(row, from, why); return (false, dir, 0); }
                if (missing > 0) { missing++; continue; }
                string at = dir;
                var (read, e) = await errors.TryAsync(at, () => fs.Stat(at)).ConfigureAwait(false);
                if (!read) { SkippedByError(row, at); return (false, dir, 0); }
                if (e == null) { missing = 1; continue; }
                string? block = !e.IsDir ? L.T("Dort liegt eine Datei.") : e.IsLink ? L.T("Dort liegt eine Verknüpfung.") : null;
                if (block != null)
                {
                    _blocked[rel] = block;
                    Skip(row, from, block);
                    return (false, dir, 0);
                }
            }
            return (true, dir, missing);
        }

        /// <summary>Legt die fehlenden Ebenen an (flache zuerst) und zeichnet jede gleich danach auf. False: Zeile übersprungen.</summary>
        async Task<bool> CreateMissingAsync(IFileSystem fs, JobErrors errors, UndoRecorder undo, OrganizeRow row, string from)
        {
            string dir = _root;
            foreach (string seg in row.Folder.Split('/'))
            {
                dir = FsPath.Combine(dir, seg);
                string at = dir;
                var (ok, created) = await errors.TryAsync(at, () =>
                {
                    FileEntry? e = fs.Stat(at);
                    if (e != null)
                    {
                        if (!e.IsDir) throw JobErrors.AlreadyExists(at);
                        if (e.IsLink) throw new FsException(FsError.Other, at, L.T("Dort liegt eine Verknüpfung."));
                        return false;
                    }
                    try
                    {
                        fs.CreateDirectory(at);
                        return true;
                    }
                    catch (FsException x) when (x.Error == FsError.AlreadyExists && fs.Stat(at) is { IsDir: true, IsLink: false })
                    {
                        return false;      // eben von jemand anderem angelegt: recht so, aber nicht unserer
                    }
                }).ConfigureAwait(false);
                if (!ok) { SkippedByError(row, from); return false; }
                if (created && CanRecycle(at)) undo.AddAt(fs, UndoStepKind.Created, "", at);
            }
            return true;
        }

        bool CanRecycle(string path)
        {
            try { return _platform.Shell.CanRecycle(path); }
            catch (Exception e) when (JobErrors.Classify(e, path) != null) { return false; }
        }

        void Skip(OrganizeRow row, string path, string reason)
        {
            lock (_skipped) _skipped.Add((row, reason));
            AddIssue(new JobIssue(path, reason));
        }

        /// <summary>Nach „Überspringen“ in der Fehlerrückfrage: die Issue hat <see cref="JobErrors"/> schon eingetragen – ihr Text wird der Grund.</summary>
        void SkippedByError(OrganizeRow row, string path)
        {
            string reason = Issues.LastOrDefault()?.Message ?? L.T("Nicht (mehr) vorhanden");
            lock (_skipped) _skipped.Add((row, reason));
        }
    }
}
