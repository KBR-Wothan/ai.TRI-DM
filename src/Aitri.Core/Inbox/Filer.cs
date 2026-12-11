using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Eine Zeile zum Ablegen (Konzept 5.8): der Eintrag im Transfer, der endgültige Name (mit Endung) und der Ordner relativ zur Archivwurzel,
    /// so wie sie freigegeben sind (Trenner „\“ oder „/“). <see cref="CreateFolder"/>: die letzte Ebene des Ordners ist als neu freigegeben
    /// (<see cref="Marks.NewFolder"/>). <see cref="NewSender"/>: ein neuer Absender (Lang-, Kurzform), der mit der Ablage in die Absenderliste
    /// des Jobs kommt (Konzept 5.6, R27).
    /// </summary>
    public sealed record FileRow(TransferEntry Entry, string Name, string Folder, bool CreateFolder, (string Long, string Short)? NewSender);

    /// <summary>
    /// Ergebnis einer Zeile. <see cref="FinalPath"/> gesetzt: der Beleg liegt dort (bei <see cref="AlreadyInArchive"/> die inhaltsgleiche Datei am
    /// Ziel – nichts verschoben, die Datei bleibt im Transfer). <see cref="Problem"/> (übersetzt): ohne <see cref="FinalPath"/> nicht abgelegt
    /// (der Eintrag ist wie vorher); mit <see cref="FinalPath"/> abgelegt, aber etwas danach gelang nicht (z. B. Rückgängig nicht aufgezeichnet).
    /// </summary>
    public sealed record FileOutcome(TransferEntry Entry, string? FinalPath, string? Problem, bool AlreadyInArchive);

    /// <summary>
    /// Belegeingang Schritt 5 (Konzept 5.3, 5.7, 5.8): legt freigegebene bzw. sicher erkannte Belege aus dem Transferordner im Archiv ab –
    /// umbenennen und verschieben ist je Beleg <b>ein</b> Vorgang (<see cref="VerifiedMove"/>, auch auf ein NAS), nie ersetzt, nie still
    /// gelöscht. Je Zeile, so vermerkt, dass ein Absturz nichts verliert und der nächste Aufruf aufräumt:
    /// <list type="number">
    /// <item>Eintrag → <see cref="TransferState.Filing"/> (nur, was nicht schon abgelegt wird oder ist).</item>
    /// <item>Die Datei im Transfer ist noch die vorgeschlagene (SHA-256 = <see cref="TransferEntry.Sha"/>), Name gültig, Ordner unter der
    /// Wurzel (nie über eine Verknüpfung, nicht ausgeschlossen oder versteckt).</item>
    /// <item>Fehlt genau die letzte Ebene und ist sie als neu freigegeben: anlegen – nur bei der Freigabe (<c>learned</c> nicht null); ein
    /// automatischer Lauf legt nie einen Ordner an. Sonst fehlt der Zielordner: Problem, nichts angelegt.</item>
    /// <item>Ziel jetzt neu prüfen: belegt → „ (2)“, „ (3)“ …; eine inhaltsgleiche Datei → <see cref="TransferState.AlreadyInArchive"/>,
    /// nichts verschoben.</item>
    /// <item>Vorgesehenes Ziel am Eintrag (<see cref="TransferEntry.FiledPath"/>), dann <see cref="VerifiedMove"/>; entsteht das Ziel
    /// inzwischen, der nächste freie Name.</item>
    /// <item>Eintrag <see cref="TransferState.Filed"/>, <see cref="ProcessedRecord.FinalPath"/>, erkannter Text (Text\&lt;sha&gt;.txt)
    /// gelöscht, neuer Absender in die Absenderliste (<see cref="JobSenders.For"/>), bei der Freigabe <see cref="LearnedStore.Add"/>
    /// (Korrektur = Name oder Ordner weicht vom Vorschlag der KI ab).</item>
    /// </list>
    /// Scheitert eine Zeile vor dem Verschieben, kommt ihr Eintrag auf den vorigen Zustand zurück, das Problem steht im Ergebnis, die anderen
    /// laufen weiter. Rückgängig: eine Aktion je Aufruf („{Job}: {n} Belege abgelegt“, Herkunft wie übergeben), Schritt für Schritt
    /// aufgezeichnet, wie es geschieht – <see cref="UndoStepKind.Created"/> gleich nach dem Anlegen eines Ordners, je Beleg genau ein
    /// <see cref="UndoStepKind.Moved"/> vom Transfer- zum endgültigen Namen gleich nach dem Verschieben (keine Ketten); die Rücknahme holt so
    /// erst die Belege zurück und legt dann die leeren Ordner in den Papierkorb. Ein neuer Ordner auf einem Laufwerk ohne Papierkorb kommt in
    /// eine eigene Aktion „{Job}: {n} Ordner angelegt“ vor der Ablage (die Ablage bleibt so rücknehmbar, der leere Ordner bleibt stehen).
    /// <para>Je Job legt immer nur ein Vorgang ab (Sperre &lt;Job-Ordner&gt;\filing über Prozesse, wartet höchstens 2 min). Wer sie hat, räumt
    /// zuerst auf, was ein Absturz als <see cref="TransferState.Filing"/> hinterließ: Datei noch im Transfer → zurück auf den Vorschlag; am
    /// vorgesehenen Ziel mit gleicher SHA-256 → abgelegt (ohne Rückgängig – die Aufzeichnung ging mit dem Absturz verloren).</para>
    /// Dateizugriffe über <see cref="IFileSystem"/> und <see cref="IShell"/>, immer auf einem Hintergrund-Thread.
    /// </summary>
    public sealed class Filer
    {
        const int MaxSuffix = 999, MaxRaces = 20;
        const string GateName = @"filing";
        static readonly TimeSpan GateTimeout = TimeSpan.FromMinutes(2);
        static readonly TimeSpan GatePoll = TimeSpan.FromMilliseconds(100);
        static readonly char Sep = Path.DirectorySeparatorChar;

        readonly IPlatform _p;
        readonly IFileSystem _fs;
        readonly InboxJob _job;
        readonly string _jobDir;
        readonly UndoJournal? _undo;
        readonly LearnedStore? _learned;
        readonly TransferStore _transfer;
        readonly ProcessedList _processed;
        readonly JobSenders _senders;
        readonly Guid _copyId = Guid.NewGuid();

        /// <param name="jobDir">Ordner des Jobs (Transfer.json, Verarbeitet.json, Gelernt.json, Text).</param>
        /// <param name="undo">Rückgängig-Verlauf; null = nichts aufzeichnen.</param>
        /// <param name="learned">Gelerntes des Jobs bei der Freigabe; null = automatischer Lauf (lernt nichts, legt keine Ordner an).</param>
        public Filer(IPlatform p, InboxJob job, string jobDir, UndoJournal? undo, LearnedStore? learned)
        {
            ArgumentNullException.ThrowIfNull(p);
            ArgumentNullException.ThrowIfNull(job);
            ArgumentException.ThrowIfNullOrEmpty(jobDir);
            _p = p;
            _fs = p.Fs;
            _job = job;
            _jobDir = jobDir;
            _undo = undo;
            _learned = learned;
            _transfer = new TransferStore(jobDir);
            _processed = new ProcessedList(jobDir);
            _senders = JobSenders.For(job, jobDir);
        }

        /// <summary>
        /// Legt die Zeilen der Reihe nach ab (immer auf einem Hintergrund-Thread); ein Ergebnis je Zeile, in derselben Reihenfolge.
        /// <paramref name="origin"/>: Herkunft der Rückgängig-Aktion (der Jobname). <paramref name="ctx"/>: Fortschritt und Anhalten eines
        /// Auftrags (<see cref="FilingJob"/>), sonst null. Abbruch: <see cref="OperationCanceledException"/> – was bis dahin abgelegt ist, bleibt
        /// abgelegt und aufgezeichnet, der Eintrag der laufenden Zeile kommt zurück.
        /// </summary>
        public Task<IReadOnlyList<FileOutcome>> FileAsync(IReadOnlyList<FileRow> rows, string origin, JobContext? ctx, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(rows);
            ArgumentNullException.ThrowIfNull(origin);
            FileRow[] list = rows.ToArray();
            if (list.Any(r => r?.Entry == null)) throw new ArgumentException(L.T("Eine Zeile ohne Eintrag."), nameof(rows));
            return Task.Run(() => FileCoreAsync(list, origin, ctx, ct), ct);
        }

        /// <summary>
        /// Verwirft Belege aus dem Transfer: in den Papierkorb (eine Rückgängig-Aktion „{Job}: {n} Belege in den Papierkorb“); wo es keinen
        /// gibt, nur mit <paramref name="permanentAllowed"/> endgültig (die Oberfläche fragt vorher; ein Lauf ohne Fenster nie). Der Eintrag
        /// verschwindet, der Vermerk in Verarbeitet.json bleibt (Duplikatschutz). Was gerade abgelegt wird oder abgelegt ist, bleibt. Rückgabe:
        /// je nicht verworfener Datei ein übersetztes Problem (mit Pfad).
        /// </summary>
        public Task<IReadOnlyList<string>> DiscardAsync(IReadOnlyList<TransferEntry> entries, bool permanentAllowed, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(entries);
            TransferEntry[] list = entries.Where(e => e != null).ToArray();
            return Task.Run(() => DiscardCoreAsync(list, permanentAllowed, ct), ct);
        }

        // ---------- Ablegen ----------

        /// <summary>Was ein Aufruf aufzeichnet: die Ablage-Aktion, die Aktion für neue Ordner ohne Papierkorb, und wie viele es wurden.</summary>
        sealed class Run(UndoRecorder filing, UndoRecorder folders)
        {
            public readonly UndoRecorder Filing = filing, Folders = folders;
            public int Filed, FoldersCreated;
        }

        async Task<IReadOnlyList<FileOutcome>> FileCoreAsync(FileRow[] rows, string origin, JobContext? ctx, CancellationToken ct)
        {
            using IDisposable? gate = await EnterAsync(ct).ConfigureAwait(false);
            if (gate == null) return rows.Select(r => new FileOutcome(r.Entry, null, Busy, false)).ToArray();
            await RecoverAsync(ct).ConfigureAwait(false);
            var run = new Run(new UndoRecorder(_undo, "", origin), new UndoRecorder(_undo, "", origin));
            var outcomes = new List<FileOutcome>(rows.Length);
            try
            {
                for (int i = 0; i < rows.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (ctx != null)
                    {
                        await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                        int done = i;
                        string file = rows[i].Entry.File;
                        ctx.Report(p =>
                        {
                            p.FilesTotal = rows.Length;
                            p.FilesDone = done;
                            p.CurrentFile = file;
                        });
                    }
                    outcomes.Add(await FileRowAsync(rows[i], run, ct).ConfigureAwait(false));
                }
                ctx?.Report(p => p.FilesDone = rows.Length);
            }
            finally
            {
                // auch nach Abbruch: was abgelegt ist, ist aufgezeichnet – erst die neuen Ordner ohne Papierkorb, dann die Ablage
                string? failed = null;
                run.Folders.Retitle(L.F("{0}: {1} Ordner angelegt", _job.Name, run.FoldersCreated));
                run.Folders.Commit(m => failed = m);
                run.Filing.Retitle(L.F("{0}: {1} Belege abgelegt", _job.Name, run.Filed));
                run.Filing.Commit(m => failed = m);
                if (failed != null)
                {
                    for (int i = 0; i < outcomes.Count; i++)
                        if (outcomes[i] is { FinalPath: not null, AlreadyInArchive: false } o) outcomes[i] = o with { Problem = Join(o.Problem, failed) };
                }
            }
            return outcomes;
        }

        async Task<FileOutcome> FileRowAsync(FileRow row, Run run, CancellationToken ct)
        {
            TransferEntry e = row.Entry;
            TransferState? claimed = Claim(e, out string? refused);
            if (claimed is not TransferState before) return new FileOutcome(e, null, refused, false);
            string target = "";
            bool moved = false;
            try
            {
                // die Datei im Transfer ist noch die vorgeschlagene
                FileEntry src = _fs.Stat(e.File) ?? throw new FsException(FsError.NotFound, e.File, L.T("Die Datei ist nicht mehr im Transferordner."));
                string sha = await VerifiedMove.ShaAsync(_fs, e.File, ct).ConfigureAwait(false);
                if (!SameSha(sha, e.Sha)) return Restore(e, before, L.T("Die Datei im Transferordner hat sich seit dem Vorschlag geändert."));
                if (FileOps.CheckName(_fs, row.Name ?? "") is { } badName) return Restore(e, before, badName);
                var (dir, problem) = PrepareFolder(row, run);
                if (dir == null) return Restore(e, before, problem!);

                // Ziel jetzt neu prüfen und verschieben; entsteht das Ziel inzwischen, der nächste freie Name
                for (int attempt = 1; ; attempt++)
                {
                    var (free, same) = FreeTarget(dir, row.Name!, sha, src.Size);
                    if (same != null) return AlreadyInArchive(e, before, same);
                    if (free == null) return Restore(e, before, L.T("Kein freier Name im Zielordner"));
                    target = free;
                    Intend(e, target);   // nach einem Absturz findet der nächste Aufruf die Datei dort
                    try
                    {
                        await VerifiedMove.MoveAsync(_fs, e.File, target, _copyId, ct).ConfigureAwait(false);
                        break;
                    }
                    catch (FsException x) when (x.Error == FsError.AlreadyExists && x is not BothCopiesKeptException && attempt < MaxRaces) { }
                }
                moved = true;
                run.Filing.AddAt(_fs, UndoStepKind.Moved, e.File, target);
                run.Filed++;
            }
            catch (OperationCanceledException) when (!moved)
            {
                Restore(e, before, "");
                throw;
            }
            catch (Exception x) when (!moved && x is IOException or UnauthorizedAccessException)
            {
                return Restore(e, before, x.Message);
            }
            return new FileOutcome(e, target, Bookkeep(row, target), false);
        }

        /// <summary>Eintrag → Filing; null (mit Grund), wenn er fehlt, schon abgelegt wird oder abgelegt ist.</summary>
        TransferState? Claim(TransferEntry e, out string? refused)
        {
            TransferState? before = null;
            string? why = null;
            try
            {
                _transfer.Update(list =>
                {
                    TransferEntry? x = list.FirstOrDefault(y => y.State != TransferState.Filed && Same(y, e)) ?? list.FirstOrDefault(y => Same(y, e));
                    if (x == null) why = L.T("Der Eintrag ist nicht mehr in der Vorschlagsliste.");
                    else if (x.State is TransferState.Filing or TransferState.Filed) why = L.T("Der Beleg wird schon abgelegt oder ist abgelegt.");
                    else
                    {
                        before = x.State;
                        x.State = TransferState.Filing;
                        x.FiledPath = null;
                    }
                });
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
                before = null;
                why = x.Message;   // Sperre nicht erhalten: nichts geändert
            }
            refused = why;
            return before;
        }

        /// <summary>Eintrag zurück auf den vorigen Zustand; bleibt er „Filing“ (Sperre), räumt der nächste Aufruf auf.</summary>
        FileOutcome Restore(TransferEntry e, TransferState before, string problem)
        {
            try
            {
                _transfer.Update(list =>
                {
                    if (list.FirstOrDefault(y => y.State == TransferState.Filing && Same(y, e)) is not { } x) return;
                    x.State = before;
                    x.FiledPath = null;
                });
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning(@"Filer: Eintrag nicht zurückgesetzt: " + x.GetType().Name);
            }
            return new FileOutcome(e, null, problem, false);
        }

        /// <summary>Vorgesehenes Ziel am Eintrag, bevor verschoben wird. Scheitert das (Sperre), wird nicht verschoben.</summary>
        void Intend(TransferEntry e, string target) => _transfer.Update(list =>
        {
            if (list.FirstOrDefault(y => y.State == TransferState.Filing && Same(y, e)) is { } x) x.FiledPath = target;
        });

        /// <summary>Inhaltsgleich schon am Ziel: nichts verschoben, Eintrag „bereits im Archiv“.</summary>
        FileOutcome AlreadyInArchive(TransferEntry e, TransferState before, string same)
        {
            try
            {
                _transfer.Update(list =>
                {
                    if (list.FirstOrDefault(y => y.State == TransferState.Filing && Same(y, e)) is not { } x) return;
                    x.State = TransferState.AlreadyInArchive;
                    x.Marks |= Marks.AlreadyInArchive;
                    x.FiledPath = null;
                });
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
                return Restore(e, before, x.Message);
            }
            return new FileOutcome(e, same, null, true);
        }

        /// <summary>
        /// Der Zielordner (voller Pfad) oder das Problem. Vorhandene Ebenen müssen Ordner sein, keine Verknüpfungen, nicht versteckt oder
        /// ausgeschlossen; fehlt genau die letzte und ist sie freigegeben (<see cref="FileRow.CreateFolder"/>, nicht automatisch), wird sie
        /// angelegt und aufgezeichnet – auf einem Laufwerk mit Papierkorb in der Ablage-Aktion, sonst in der eigenen Ordner-Aktion.
        /// </summary>
        (string? Dir, string? Problem) PrepareFolder(FileRow row, Run run)
        {
            string root = (_job.ArchiveRoot ?? "").Trim();
            if (root.Length == 0 || !FsPath.IsFullyQualified(root)) return (null, L.T("Keine Archivwurzel eingestellt."));
            root = FsPath.Normalize(root);
            string[] names = (row.Folder ?? "").Split('/', '\\').Select(n => n.Trim()).ToArray();
            if (names.Any(n => n.TrimEnd('.').Length == 0)) return (null, L.T("Ordner außerhalb des Archivs"));   // leer, „.“, „..“
            foreach (string n in names)
                if (FileOps.CheckName(_fs, n) is { } invalid) return (null, invalid);
            if (IsExcluded(names)) return (null, L.T("Ordner ist vom Archiv ausgeschlossen"));
            string dir = FsPath.Combine(root, string.Join(Sep, names));
            if (_fs.Stat(root) is not { IsDir: true }) return (null, L.F("Archivwurzel nicht erreichbar: {0}", root));

            string cur = root;
            int existing = 0;
            for (; existing < names.Length; existing++)
            {
                string next = FsPath.Combine(cur, names[existing]);
                FileEntry? st = _fs.Stat(next);
                if (st == null) break;
                if (st.IsLink) return (null, L.T("Ordner außerhalb des Archivs"));
                if (!st.IsDir) return (null, L.T("Im Ordnerpfad liegt eine Datei statt eines Ordners"));
                if (ArchiveIndex.IsHiddenFolder(names[existing], st)) return (null, L.T("Ordner ist vom Archiv ausgeschlossen"));
                cur = next;
            }
            int missing = names.Length - existing;
            if (missing == 0) return (dir, null);
            if (missing > 1 || !row.CreateFolder) return (null, L.F("Zielordner fehlt: {0}", dir));
            if (_learned == null) return (null, L.T("Neue Ordner legt nur die Freigabe an, nie ein automatischer Lauf."));
            if (ArchiveIndex.IsHiddenFolder(names[^1], null)) return (null, L.T("Ordner ist vom Archiv ausgeschlossen"));
            try
            {
                _fs.CreateDirectory(dir);
            }
            catch (FsException x) when (x.Error == FsError.AlreadyExists && _fs.Stat(dir) is { IsDir: true, IsLink: false })
            {
                return (dir, null);   // eben von jemand anderem angelegt: recht so, aber nicht unserer
            }
            bool recyclable = CanRecycle(dir);
            (recyclable ? run.Filing : run.Folders).AddAt(_fs, UndoStepKind.Created, "", dir);
            if (!recyclable) run.FoldersCreated++;
            return (dir, null);
        }

        /// <summary>In einem ausgeschlossenen Teilbaum (<see cref="InboxJob.Excluded"/>, ohne Groß-/Kleinschreibung)?</summary>
        bool IsExcluded(string[] names)
        {
            foreach (string ex in _job.Excluded ?? [])
            {
                if (ex == null) continue;
                string[] parts = ex.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
                if (parts.Length == 0 || parts.Length > names.Length) continue;
                bool inside = true;
                for (int i = 0; i < parts.Length && inside; i++) inside = string.Equals(parts[i], names[i], StringComparison.OrdinalIgnoreCase);
                if (inside) return true;
            }
            return false;
        }

        /// <summary>
        /// Erster freier Name „Name.ext“, „Name (2).ext“ … in <paramref name="dir"/> (Free); liegt vorher eine inhaltsgleiche Datei da, deren Pfad
        /// (Same). Belegt ist alles, was da ist – auch ein Cloud-Platzhalter (wird nie heruntergeladen), eine Verknüpfung, ein Ordner.
        /// </summary>
        (string? Free, string? Same) FreeTarget(string dir, string name, string sha, long size)
        {
            string ext = Path.GetExtension(name);
            string stem = name[..^ext.Length];
            for (int n = 1; n <= MaxSuffix; n++)
            {
                string candidate = n == 1 ? name : stem + " (" + n.ToString(CultureInfo.InvariantCulture) + ")" + ext;
                string path = FsPath.Combine(dir, candidate);
                FileEntry? st = _fs.Stat(path);
                if (st == null) return (path, null);
                if (!st.IsDir && !st.IsLink && !st.IsCloudPlaceholder && st.Size == size && SameSha(ShaOrNull(path), sha)) return (null, path);
            }
            return (null, null);
        }

        string? ShaOrNull(string path)
        {
            try
            {
                using Stream s = _fs.OpenRead(path);
                return Convert.ToHexStringLower(SHA256.HashData(s));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }   // nicht lesbar: gilt als verschieden
        }

        /// <summary>
        /// Nach dem Verschieben: Eintrag „Filed“, Vermerk des Scans, erkannter Text, neuer Absender, Gelerntes. Was davon scheitert, wird zum
        /// Hinweis (der Beleg ist abgelegt; ein Eintrag, der „Filing“ blieb, wird beim nächsten Aufruf „Filed“).
        /// </summary>
        string? Bookkeep(FileRow row, string target)
        {
            TransferEntry e = row.Entry;
            var problems = new List<string>();
            void Try(Action a)
            {
                try { a(); }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException or ArgumentException) { problems.Add(x.Message); }
            }
            Try(() => _transfer.Update(list =>
            {
                if (list.FirstOrDefault(y => y.State == TransferState.Filing && Same(y, e)) is not { } x) return;
                x.State = TransferState.Filed;
                x.FiledPath = target;
            }));
            if (!string.IsNullOrEmpty(e.SourceSha)) Try(() => _processed.Change(e.SourceSha, r => r with { FinalPath = target }));
            Try(() => DeleteText(e.Sha));
            if (row.NewSender is { } s) Try(() => _senders.Add(s.Long, s.Short));
            if (_learned != null) Try(() => _learned.Add(Learned(row, target)));
            return problems.Count == 0 ? null : L.F("Abgelegt, aber nicht alles vermerkt: {0}", string.Join("; ", problems));
        }

        /// <summary>Die Freigabe zum Lernen; Korrektur, wenn Name oder Ordner vom Vorschlag der KI abweichen.</summary>
        LearnedEntry Learned(FileRow row, string target)
        {
            Proposal? p = row.Entry.Proposal;
            string kiName = p?.KiName ?? "", kiFolder = p?.KiFolder ?? "";
            string folder = Folder(row.Folder);
            bool corrected = !string.Equals(row.Name, kiName, StringComparison.Ordinal) || !_fs.NameComparer.Equals(folder, Folder(kiFolder));
            string finalName = FsPath.Name(target);
            string template = _job.Naming?.Template ?? new NamingProfile().Template;
            string sender = row.NewSender?.Short ?? SchemaNameParser.Parse(SchemaNameParser.StripExtension(finalName), template).Sender ?? "";
            return new LearnedEntry(row.Entry.Sha, _job.ArchiveRoot ?? "", kiName, kiFolder, finalName, folder, sender, corrected, DateTime.UtcNow);
        }

        /// <summary>Ordner relativ zur Wurzel mit dem Trennzeichen des Systems.</summary>
        static string Folder(string? rel) => string.Join(Sep, (rel ?? "").Split(['/', '\\']).Select(s => s.Trim()).Where(s => s.Length > 0));

        // ---------- Aufräumen nach einem Absturz ----------

        /// <summary>
        /// Unter der Sperre: Einträge, die ein abgestürzter Vorgang als „Filing“ hinterließ. Datei noch im Transfer (auch: über Laufwerke
        /// kopiert, aber die Quelle nicht mehr gelöscht) → zurück auf den Vorschlag; am vorgesehenen Ziel mit gleicher SHA-256 → abgelegt;
        /// weder noch → zurück (der Abgleich entfernt den Eintrag ohne Datei). Was sich nicht klären lässt (Netz), bleibt bis zum nächsten Mal.
        /// </summary>
        async Task RecoverAsync(CancellationToken ct)
        {
            List<TransferEntry> stale;
            try { stale = _transfer.Read().Where(x => x.State == TransferState.Filing).ToList(); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return; }
            if (stale.Count == 0) return;
            var filed = new List<TransferEntry>();
            var back = new List<TransferEntry>();
            foreach (TransferEntry x in stale)
            {
                try
                {
                    if (_fs.Stat(x.File) != null) back.Add(x);
                    else if (x.FiledPath is { Length: > 0 } t && _fs.Stat(t) is { IsDir: false }
                        && SameSha(await VerifiedMove.ShaAsync(_fs, t, ct).ConfigureAwait(false), x.Sha)) filed.Add(x);
                    else back.Add(x);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            try
            {
                _transfer.Update(list =>
                {
                    foreach (TransferEntry y in list.Where(y => y.State == TransferState.Filing))
                    {
                        if (filed.Any(f => Same(f, y) && f.FiledPath == y.FiledPath)) y.State = TransferState.Filed;
                        else if (back.Any(b => Same(b, y)))
                        {
                            y.State = y.Proposal != null ? TransferState.Proposed : TransferState.New;
                            y.FiledPath = null;
                        }
                    }
                });
                foreach (TransferEntry x in filed)
                {
                    if (!string.IsNullOrEmpty(x.SourceSha)) _processed.Change(x.SourceSha, r => r with { FinalPath = x.FiledPath });
                    DeleteText(x.Sha);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning(@"Filer: Aufräumen nach Absturz unvollständig: " + e.GetType().Name);
            }
        }

        // ---------- Verwerfen ----------

        async Task<IReadOnlyList<string>> DiscardCoreAsync(TransferEntry[] entries, bool permanentAllowed, CancellationToken ct)
        {
            using IDisposable? gate = await EnterAsync(ct).ConfigureAwait(false);
            if (gate == null) return entries.Select(e => e.File + ": " + Busy).ToArray();
            await RecoverAsync(ct).ConfigureAwait(false);
            var problems = new List<string>();
            var undo = new UndoRecorder(_undo, "", _job.Name);
            int recycled = 0;
            try
            {
                foreach (TransferEntry e in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    string? problem = Discard(e, permanentAllowed, undo, out bool toBin);
                    if (problem != null) problems.Add(problem);
                    if (toBin) recycled++;
                }
            }
            finally
            {
                undo.Retitle(L.F("{0}: {1} Belege in den Papierkorb", _job.Name, recycled));
                undo.Commit(m => problems.Add(m));
            }
            return problems;
        }

        /// <summary>Eine Datei verwerfen; null = erledigt, sonst das Problem (mit Pfad). <paramref name="toBin"/>: kam in den Papierkorb.</summary>
        string? Discard(TransferEntry e, bool permanentAllowed, UndoRecorder undo, out bool toBin)
        {
            toBin = false;
            string path = e.File;
            try
            {
                TransferEntry? x = _transfer.Read().FirstOrDefault(y => y.State != TransferState.Filed && Same(y, e));
                if (x == null) return path + ": " + L.T("Der Eintrag ist nicht mehr in der Vorschlagsliste.");
                if (x.State == TransferState.Filing) return path + ": " + L.T("Der Beleg wird schon abgelegt oder ist abgelegt.");
                if (_fs.Stat(path) != null)
                {
                    if (CanRecycle(path))
                    {
                        DateTime before = DateTime.UtcNow;
                        IReadOnlyList<RecycleFailure> failed;
                        try { failed = _p.Shell.Recycle([path]); }
                        catch (FsException f) { failed = [new RecycleFailure(path, f.Error, f.Message)]; }
                        if (failed.Count > 0) return path + ": " + failed[0].Message;
                        if (_fs.Stat(path) != null) return path + ": " + L.T("Konnte nicht in den Papierkorb verschoben werden");
                        undo.Add(new UndoStep(UndoStepKind.Recycled, path, "", null, before));
                        toBin = true;
                    }
                    else if (!permanentAllowed) return L.F("Kein Papierkorb – „{0}“ lässt sich nur endgültig löschen.", path);
                    else JobErrors.IfPresent(path, () => _fs.DeleteFile(path));
                }
                // der Eintrag geht, der Vermerk in Verarbeitet.json bleibt (Duplikatschutz)
                _transfer.Update(list => list.RemoveAll(y => y.State is not (TransferState.Filed or TransferState.Filing) && Same(y, e)));
                DeleteText(e.Sha);
                return null;
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
                return path + ": " + x.Message;
            }
        }

        // ---------- gemeinsam ----------

        /// <summary>
        /// Die Ablage des Jobs für sich (&lt;Job-Ordner&gt;\filing.lock, über Prozesse): wartet, bis ein anderer Vorgang fertig ist, höchstens
        /// <see cref="GateTimeout"/>; null = nicht erhalten.
        /// </summary>
        async Task<IDisposable?> EnterAsync(CancellationToken ct)
        {
            Directory.CreateDirectory(_jobDir);
            string path = Path.Combine(_jobDir, GateName);
            var sw = Stopwatch.StartNew();
            while (true)
            {
                if (FileLock.TryAcquire(path) is { } gate) return gate;
                if (sw.Elapsed >= GateTimeout) return null;
                await Task.Delay(GatePoll, ct).ConfigureAwait(false);
            }
        }

        static string Busy => L.T("Gerade legt ein anderer Vorgang Belege dieses Jobs ab – bitte später noch einmal.");

        /// <summary>Erkannter Text der Datei (&lt;Job-Ordner&gt;\Text\&lt;sha&gt;.txt) – nach dem Ablegen bzw. Verwerfen nicht mehr gebraucht.</summary>
        void DeleteText(string sha)
        {
            if (string.IsNullOrEmpty(sha) || sha.Any(c => !char.IsAsciiHexDigit(c))) return;
            string path = Path.Combine(_jobDir, InboxIntake.TextFolder, sha + @".txt");
            if (File.Exists(path)) File.Delete(path);
        }

        bool CanRecycle(string path)
        {
            try { return _p.Shell.CanRecycle(path); }
            catch (Exception e) when (JobErrors.Classify(e, path) != null) { return false; }
        }

        /// <summary>Derselbe Eintrag: gleicher Pfad im Transfer und gleiche SHA-256.</summary>
        bool Same(TransferEntry a, TransferEntry b)
            => _fs.NameComparer.Equals(FsPath.Normalize(a.File ?? ""), FsPath.Normalize(b.File ?? "")) && SameSha(a.Sha, b.Sha);

        static bool SameSha(string? a, string? b) => !string.IsNullOrEmpty(a) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        static string Join(string? a, string b) => string.IsNullOrEmpty(a) ? b : a + "; " + b;
    }
}
