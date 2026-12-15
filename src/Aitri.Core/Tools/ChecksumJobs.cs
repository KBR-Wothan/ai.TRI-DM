using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Was berechnet wird (Prüfsummen erstellen): <paramref name="Sources"/> (volle Pfade; Ordner samt Inhalt) als Pfade relativ zu
    /// <paramref name="BaseDir"/> (dem Ordner des Tabs, in einer Liste dem gemeinsamen Ordner), die Art, und ob eine gemeinsame Datei
    /// (<paramref name="PerFile"/> false: <c>&lt;Ordnername&gt;.sha256</c> in <paramref name="BaseDir"/>) oder je Datei eine daneben entsteht.
    /// </summary>
    public sealed record ChecksumRequest(string BaseDir, IReadOnlyList<string> Sources, HashKind Kind, bool PerFile);

    /// <summary>
    /// Erstellt Prüfsummendateien (Konzept 5.3) als Auftrag der Warteschlange: liest jede Datei in Stücken (Fortschritt in Bytes, abbrechbar,
    /// Anhalten zwischen den Stücken), schreibt UTF-8 ohne BOM mit LF, Zeilen nach Pfad sortiert (Ordinal). Die Prüfsummendatei selbst wird nie
    /// mitgerechnet; Verknüpfungen werden nicht verfolgt (Issue). Geschrieben wird erst am Ende und nur in versteckte Teildateien neben dem Ziel
    /// (<see cref="FileCopier.PartPath(string, string, Guid, int)"/>), die dann ihren Namen bekommen – Abbruch und Fehler hinterlassen nichts. Gibt
    /// es ein Ziel schon, fragt der Auftrag einmal vorab „ersetzen?“ (Nein = abbrechen, nichts ändert sich); die alte Datei kommt in den
    /// Papierkorb (<see cref="UndoStepKind.Recycled"/>), ohne Papierkorb ersetzt das Umbenennen sie in einem Schritt (nie erst löschen). Rückgängig
    /// als eine Aktion: die neuen Dateien in den Papierkorb (<see cref="UndoStepKind.Created"/>), eine ersetzte zurück.
    /// </summary>
    public sealed class ChecksumCreateJob : Job
    {
        readonly IPlatform _platform;
        readonly UndoJournal? _undo;
        volatile int _files = -1;

        public ChecksumCreateJob(IPlatform p, ChecksumRequest r, UndoJournal? undo)
        {
            _platform = p ?? throw new ArgumentNullException(nameof(p));
            Request = r ?? throw new ArgumentNullException(nameof(r));
            _undo = undo;
        }

        public ChecksumRequest Request { get; }

        /// <summary>Die Zahl der Dateien; bis der Auftrag gelesen hat, was zu berechnen ist, die der gewählten Einträge.</summary>
        public override string Title => L.F("Prüfsummen erstellen ({0} Dateien)", _files >= 0 ? _files : Request.Sources.Count);

        /// <summary>Eine Datei, die berechnet wird: voller Pfad, Pfad relativ zum Ausgangsordner (mit "/"), ihre Angaben.</summary>
        sealed record Item(string Path, string Rel, FileEntry Entry);

        /// <summary>Eine zu schreibende Datei: Ziel, Inhalt, ob sie schon da ist (und ersetzt werden soll).</summary>
        sealed record Output(string Target, byte[] Content, bool Replace);

        protected internal override async Task RunAsync(JobContext ctx)
        {
            IFileSystem fs = _platform.Fs;
            string baseDir = Request.BaseDir;
            if (!OpChecks.IsFull(baseDir) || Request.Sources.Count == 0)
            {
                AddIssue(new JobIssue(baseDir, L.T("Bitte einen vollständigen Pfad angeben.")));
                throw new JobAbortedException();
            }
            var errors = new JobErrors(this, ctx, _platform.Shell);
            string ext = ChecksumFormat.Extension(Request.Kind);
            string commonTarget = FsPath.Combine(baseDir, ChecksumFormat.CommonFileName(baseDir, Request.Kind));
            List<Item> items = await PlanAsync(fs, ctx, errors, commonTarget, ext).ConfigureAwait(false);
            _files = items.Count;
            if (items.Count == 0)
            {
                AddIssue(new JobIssue(baseDir, L.T("Keine Dateien zum Berechnen")));
                throw new JobAbortedException();
            }
            long total = 0;
            foreach (Item it in items) total = ZipIo.AddSaturated(total, it.Entry.Size);
            ctx.Report(p => { p.FilesTotal = items.Count; p.BytesTotal = total; p.CurrentFile = ""; });

            // vorab, ehe lange gerechnet wird: gibt es ein Ziel schon, fragt der Auftrag einmal, ob es ersetzt werden soll
            List<string> targets = Request.PerFile ? items.Select(i => i.Path + ext).ToList() : [commonTarget];
            var existing = new HashSet<string>(fs.NameComparer);
            foreach (string target in targets)
            {
                var (ok, found) = await errors.TryAsync(target, () => fs.Stat(target)).ConfigureAwait(false);
                if (!ok) throw new JobAbortedException();
                if (found != null) existing.Add(target);
            }
            if (existing.Count > 0 && !await AskReplaceAsync(ctx, existing).ConfigureAwait(false))
            {
                ctx.CancelSelf();
                return;
            }

            var hashes = new List<(Item Item, string Hex)>();
            foreach (Item it in items)
            {
                await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                ctx.Report(p => p.CurrentFile = it.Path);
                long reported = 0;
                var (ok, hex) = await errors.TryAsync(it.Path, () =>
                {
                    long mine = 0;
                    try
                    {
                        using Stream s = fs.OpenRead(it.Path);
                        return ChecksumFormat.Hash(s, Request.Kind, n =>
                        {
                            mine += n;
                            ctx.Report(p => p.BytesDone += n);
                            // angehalten wird zwischen zwei Stücken (diese Funktion läuft im Auftrag, nie auf dem UI-Thread)
                            ctx.WaitIfPausedAsync().GetAwaiter().GetResult();
                        }, ctx.Token);
                    }
                    catch
                    {
                        long undone = mine;   // ein neuer Versuch zählt von vorn
                        ctx.Report(p => p.BytesDone -= undone);
                        throw;
                    }
                    finally
                    {
                        reported = mine;
                    }
                }).ConfigureAwait(false);
                long rest = it.Entry.Size - (ok ? reported : 0);   // gewachsen, geschrumpft oder übersprungen: am Ende stimmt die Summe
                ctx.Report(p => { p.FilesDone++; p.BytesDone += rest; });
                if (ok && hex != null) hashes.Add((it, hex));
            }
            if (hashes.Count == 0) return;   // nichts zu schreiben (die Gründe stehen in den Issues)

            ctx.Token.ThrowIfCancellationRequested();
            List<Output> outputs = Request.PerFile
                ? hashes.Select(h => new Output(h.Item.Path + ext, Encode(ChecksumFormat.Line(h.Hex, FsPath.Name(h.Item.Path))), existing.Contains(h.Item.Path + ext))).ToList()
                : [new Output(commonTarget, Encode(string.Concat(hashes.OrderBy(h => h.Item.Rel, StringComparer.Ordinal)
                    .Select(h => ChecksumFormat.Line(h.Hex, h.Item.Rel) + "\n"))), existing.Contains(commonTarget))];
            await WriteAsync(fs, ctx, errors, outputs).ConfigureAwait(false);
        }

        /// <summary>UTF-8 ohne BOM; die Zeilen der gemeinsamen Datei bringen ihr LF selbst mit, die einer Einzeldatei bekommt es hier.</summary>
        static byte[] Encode(string text) => new UTF8Encoding(false).GetBytes(text.EndsWith('\n') ? text : text + "\n");

        /// <summary>
        /// Alle Dateien, die berechnet werden (jede einmal): Quellen außerhalb des Ausgangsordners und Verknüpfungen nicht (Issue), nicht lesbare
        /// Ordner nach der üblichen Rückfrage übersprungen. Die eigene Prüfsummendatei kommt nie hinein: bei einer gemeinsamen Datei genau das
        /// Ziel, bei einer je Datei jede Datei mit der Endung der Art.
        /// </summary>
        async Task<List<Item>> PlanAsync(IFileSystem fs, JobContext ctx, JobErrors errors, string commonTarget, string ext)
        {
            var items = new List<Item>();
            var seen = new HashSet<string>(fs.NameComparer);
            bool IsOwn(string path) => Request.PerFile
                ? path.EndsWith(ext, StringComparison.OrdinalIgnoreCase)
                : fs.NameComparer.Equals(FsPath.Normalize(path), FsPath.Normalize(commonTarget));
            foreach (string src in Request.Sources)
            {
                await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                string? rel = FsPath.RelativeTo(Request.BaseDir, src, fs.NameComparer);
                if (string.IsNullOrEmpty(rel))
                {
                    AddIssue(new JobIssue(src, L.T("Liegt nicht im Ausgangsordner – nicht berechnet")));
                    continue;
                }
                var (ok, entry) = await errors.TryAsync(src, () => fs.Stat(src) ?? throw JobErrors.NotFound(src)).ConfigureAwait(false);
                if (!ok || entry is null) continue;
                var pending = new Stack<(string Path, string Rel)>();
                if (Take(src, rel.Replace(FsPath.Separator, '/'), entry)) pending.Push((src, rel.Replace(FsPath.Separator, '/')));
                while (pending.Count > 0)
                {
                    var (dir, dirRel) = pending.Pop();
                    ctx.Report(p => { p.CurrentFile = dir; p.FilesTotal = items.Count; });
                    await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                    var (read, children) = await errors.TryAsync(dir, () => new List<FileEntry>(fs.Enumerate(dir, ctx.Token))).ConfigureAwait(false);
                    if (!read || children is null) continue;
                    foreach (FileEntry c in children)
                        if (Take(FsPath.Combine(dir, c.Name), dirRel + "/" + c.Name, c)) pending.Push((FsPath.Combine(dir, c.Name), dirRel + "/" + c.Name));
                }
            }
            return items;

            // true = ein Ordner, dessen Inhalt noch zu lesen ist
            bool Take(string path, string relPath, FileEntry e)
            {
                if (e.IsLink)
                {
                    AddIssue(new JobIssue(path, L.T("Verknüpfung wird nicht verfolgt")));
                    return false;
                }
                if (e.IsDir) return true;
                if (IsOwn(path) || !seen.Add(FsPath.Normalize(path))) return false;
                items.Add(new Item(path, relPath, e));
                return false;
            }
        }

        /// <summary>Fragt einmal, ob die vorhandenen Prüfsummendateien ersetzt werden sollen (die alten kommen in den Papierkorb).</summary>
        async Task<bool> AskReplaceAsync(JobContext ctx, HashSet<string> existing)
        {
            string first = FsPath.Name(existing.OrderBy(e => e, StringComparer.Ordinal).First());
            string message = existing.Count == 1
                ? L.F("„{0}“ gibt es schon. Soll die Datei ersetzt werden? Die alte Datei kommt in den Papierkorb.", first)
                : L.F("{0} Prüfsummendateien gibt es schon, z. B. „{1}“. Sollen sie ersetzt werden? Die alten Dateien kommen in den Papierkorb.", existing.Count, first);
            return await ctx.Prompt.AskYesNoAsync(this, new JobQuestion(L.T("Prüfsummendatei ersetzen?"), message, L.T("_Ersetzen"), L.T("_Abbrechen")))
                .ConfigureAwait(false);
        }

        /// <summary>
        /// Schreibt alle Dateien erst in Teildateien und gibt ihnen dann ihre Namen; scheitert vorher etwas, ändert sich nichts. Eine vorhandene
        /// Datei weicht erst, wenn die neue vollständig da ist (<see cref="ZipPackJob.ReplaceOldAsync"/>).
        /// </summary>
        async Task WriteAsync(IFileSystem fs, JobContext ctx, JobErrors errors, List<Output> outputs)
        {
            var undo = new UndoRecorder(_undo, Title, UndoRecorder.UserOrigin);
            var recycled = new List<UndoStep>();
            var parts = new List<(Output Output, string Part)>();
            var created = new List<string>();
            var createdSet = new HashSet<string>(fs.NameComparer);
            try
            {
                foreach (Output o in outputs)
                {
                    string dir = FsPath.Parent(o.Target) ?? Request.BaseDir;
                    var (made, part) = await errors.TryAsync(o.Target, () => WritePart(fs, dir, FsPath.Name(o.Target), o.Content)).ConfigureAwait(false);
                    if (!made || part == null) throw new JobAbortedException();
                    parts.Add((o, part));
                }
                foreach (var (o, part) in parts)
                {
                    bool replace = false;
                    if (o.Replace)
                    {
                        bool? gone = await ZipPackJob.ReplaceOldAsync(_platform, this, o.Target, undo, recycled).ConfigureAwait(false);
                        if (gone == false) continue;   // ließ sich nicht in den Papierkorb legen (Grund in den Issues): diese Datei bleibt, wie sie war
                        replace = gone == null;
                    }
                    var (renamed, _) = await errors.TryAsync(o.Target, () =>
                    {
                        fs.SetMetadata(part, DateTime.UtcNow, DateTime.UtcNow, FileAttributes.Archive);
                        fs.Rename(part, o.Target, replace, durable: o.Replace);
                        return true;
                    }).ConfigureAwait(false);
                    if (renamed)
                    {
                        created.Add(o.Target);
                        createdSet.Add(o.Target);
                    }
                }
            }
            finally
            {
                foreach (var (o, part) in parts)
                    if (!createdSet.Contains(o.Target)) RemovePart(fs, part);
                foreach (UndoStep s in recycled) undo.Add(s);
                foreach (string target in created) undo.AddAt(fs, UndoStepKind.Created, "", target);
                undo.Commit(this, Request.BaseDir);
            }
        }

        /// <summary>Legt die Teildatei an (versteckt, solange unvollständig), schreibt den Inhalt bis auf den Datenträger und liefert ihren Pfad.</summary>
        string WritePart(IFileSystem fs, string dir, string name, byte[] content)
        {
            for (int n = 1; ; n++)
            {
                string part = FileCopier.PartPath(dir, name, Id, n);
                Stream s;
                try { s = fs.Create(part, overwrite: false); }
                catch (FsException e) when (e.Error == FsError.AlreadyExists && n < 1000) { continue; }
                try
                {
                    using (s)
                    {
                        s.Write(content, 0, content.Length);
                        if (s is FileStream f) f.Flush(flushToDisk: true);
                        else s.Flush();
                    }
                    fs.SetMetadata(part, DateTime.UtcNow, DateTime.UtcNow, FileAttributes.Hidden);
                }
                catch
                {
                    RemovePart(fs, part);
                    throw;
                }
                return part;
            }
        }

        void RemovePart(IFileSystem fs, string part)
        {
            try { JobErrors.IfPresent(part, () => fs.DeleteFile(part)); }
            catch (Exception e) when (JobErrors.Classify(e, part) is { } fe)
            {
                AddIssue(new JobIssue(part, L.F("Unvollständige Kopie konnte nicht entfernt werden: {0}", fe.Message)));
            }
        }
    }

    public enum ChecksumState { Ok, Mismatch, Missing, Unreadable }

    /// <summary>
    /// Das Ergebnis einer Zeile: <paramref name="Path"/> wie in der Prüfsummendatei ("/"), <paramref name="Detail"/> (übersetzt) nur bei Problemen.
    /// <paramref name="Count"/>: für wie viele Zeilen es steht – mehr als 1 nur bei der Sammelzeile „… und N weitere unlesbare Zeilen“ (N);
    /// so zählen Zähler und Export jede Zeile.
    /// </summary>
    public sealed record ChecksumResult(string Path, ChecksumState State, string? Detail, int Count = 1);

    /// <summary>
    /// Prüft eine Prüfsummendatei (Konzept 5.3) als Auftrag der Warteschlange: liest sie (<see cref="ChecksumFormat.Decode"/>,
    /// <see cref="ChecksumFormat.Parse"/>), prüft jede Datei relativ zum Ordner der Prüfsummendatei und sammelt die Ergebnisse
    /// (<see cref="Results"/>; gültig, sobald der Auftrag fertig ist – auch nach Abbruch für das bis dahin Geprüfte). Die Art folgt der Endung,
    /// sonst der Länge des ersten Hex-Texts. Geändert wird nichts.
    /// <para>
    /// <b>Nie außerhalb lesen:</b> Pfade mit „..“, absolute Pfade (auch Laufwerk, UNC) und Pfade, die nach dem Zerlegen nicht unter dem Ordner
    /// der Prüfsummendatei liegen, ergeben „Pfad außerhalb“, ohne dass das Dateisystem sie sieht. <see cref="IFileSystem"/> kann keine Verknüpfung
    /// auflösen; darum wird ein Pfad, der über eine Verknüpfung oder Verzweigung (Ordner oder Datei) führt, nicht gelesen – ob sie im Ordner bleibt,
    /// ließe sich nicht sagen. Unlesbare Zeilen zählen als „nicht lesbar“ („Zeile n“).
    /// </para>
    /// </summary>
    public sealed class ChecksumVerifyJob : Job
    {
        /// <summary>Größer ist keine Prüfsummendatei mehr (rund 200.000 Zeilen; sie wird ganz in den Speicher gelesen).</summary>
        const long MaxFileBytes = 16L * 1024 * 1024;

        readonly IPlatform _platform;
        readonly object _lock = new();
        readonly List<ChecksumResult> _results = new();

        public ChecksumVerifyJob(IPlatform p, string checksumFile)
        {
            _platform = p ?? throw new ArgumentNullException(nameof(p));
            ChecksumFile = checksumFile ?? throw new ArgumentNullException(nameof(checksumFile));
        }

        public string ChecksumFile { get; }

        public override string Title => L.F("Prüfsummen prüfen: {0}", FsPath.Name(ChecksumFile));

        /// <summary>Die Ergebnisse in der Reihenfolge der Datei (unlesbare Zeilen am Ende); eine Momentaufnahme.</summary>
        public IReadOnlyList<ChecksumResult> Results
        {
            get
            {
                lock (_lock) return _results.ToArray();
            }
        }

        void Add(ChecksumResult r)
        {
            lock (_lock) _results.Add(r);
        }

        /// <summary>Die Ergebnisse mit den Problemen oben (abweichend, fehlt, nicht lesbar), dann die in Ordnung; sonst in der Reihenfolge der Datei.</summary>
        public static IReadOnlyList<ChecksumResult> ProblemsFirst(IEnumerable<ChecksumResult> results)
            => results.OrderBy(r => r.State switch { ChecksumState.Mismatch => 0, ChecksumState.Missing => 1, ChecksumState.Unreadable => 2, _ => 3 }).ToList();

        public static string StateText(ChecksumState s) => s switch
        {
            ChecksumState.Ok => L.T("OK"),
            ChecksumState.Mismatch => L.T("Abweichend"),
            ChecksumState.Missing => L.T("Fehlt"),
            _ => L.T("Nicht lesbar"),
        };

        /// <summary>Die Zähler als eine Zeile („OK: 3 · Abweichend: 1 · Fehlt: 0 · Nicht lesbar: 0“).</summary>
        public static string CountsText(IReadOnlyCollection<ChecksumResult> results)
            => string.Join(" · ", Enum.GetValues<ChecksumState>().Select(s => StateText(s) + ": " + results.Where(r => r.State == s).Sum(r => r.Count).ToString(System.Globalization.CultureInfo.InvariantCulture)));

        /// <summary>
        /// Das Ergebnis als Text zum Speichern: Titel, Zähler, eine Leerzeile, dann je Ergebnis eine Zeile „Zustand⇥Pfad[⇥Einzelheit]“, Probleme
        /// zuerst; Zeilenende LF.
        /// </summary>
        public string ToText()
        {
            IReadOnlyList<ChecksumResult> all = Results;
            var sb = new StringBuilder();
            sb.Append(Title).Append('\n').Append(CountsText(all)).Append('\n').Append('\n');
            foreach (ChecksumResult r in ProblemsFirst(all))
            {
                sb.Append(StateText(r.State)).Append('\t').Append(r.Path);
                if (!string.IsNullOrEmpty(r.Detail)) sb.Append('\t').Append(r.Detail);
                sb.Append('\n');
            }
            return sb.ToString();
        }

        /// <summary>Eine zu prüfende Datei mit dem, was die Vorprüfung ergab.</summary>
        sealed record Work(ChecksumLine Line, string Path, long Size);

        protected internal override async Task RunAsync(JobContext ctx)
        {
            IFileSystem fs = _platform.Fs;
            if (FsPath.Parent(ChecksumFile) is not { } dir || !OpChecks.IsFull(ChecksumFile)) throw Fail(ChecksumFile, L.T("Bitte einen vollständigen Pfad angeben."));
            (IReadOnlyList<ChecksumLine> lines, IReadOnlyList<int> bad, int badTotal) = ReadFile(fs, ChecksumFile, ctx);
            if (lines.Count == 0) throw Fail(ChecksumFile, L.T("Die Datei enthält keine Prüfsummen."));
            HashKind kind = ChecksumFormat.KindOf(FsPath.Name(ChecksumFile), lines[0].Hex)
                ?? throw Fail(ChecksumFile, L.T("Die Art der Prüfsumme ist nicht erkennbar (Endung .sha256, .md5 oder .sha1, oder ein Hex-Text mit 64, 32 bzw. 40 Zeichen)."));
            ctx.Report(p => p.FilesTotal = lines.Count + badTotal);

            // erst klären, was gelesen wird (nur Stat, nie außerhalb), dann lesen
            var work = new List<Work>();
            var folders = new Dictionary<string, FileEntry?>(fs.NameComparer);
            long total = 0;
            foreach (ChecksumLine line in lines)
            {
                await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                if (line.Hex.Length != ChecksumFormat.HexLength(kind))
                {
                    Add(new ChecksumResult(line.Path, ChecksumState.Unreadable, L.T("Länge der Prüfsumme passt nicht zur Art")));
                    continue;
                }
                Work? w = Prepare(fs, dir, line, folders);
                if (w == null) continue;
                work.Add(w);
                total = ZipIo.AddSaturated(total, w.Size);
            }
            ctx.Report(p => p.BytesTotal = total);

            int handled = Results.Count;   // schon entschieden, ohne zu lesen
            ctx.Report(p => p.FilesDone = handled);
            foreach (Work w in work)
            {
                await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                ctx.Report(p => p.CurrentFile = w.Path);
                long mine = 0;
                try
                {
                    string hex;
                    using (Stream s = fs.OpenRead(w.Path))
                        hex = ChecksumFormat.Hash(s, kind, n =>
                        {
                            mine += n;
                            ctx.Report(p => p.BytesDone += n);
                            ctx.WaitIfPausedAsync().GetAwaiter().GetResult();   // angehalten wird zwischen zwei Stücken (im Auftrag, nie auf dem UI-Thread)
                        }, ctx.Token);
                    Add(string.Equals(hex, w.Line.Hex, StringComparison.Ordinal)
                        ? new ChecksumResult(w.Line.Path, ChecksumState.Ok, null)
                        : new ChecksumResult(w.Line.Path, ChecksumState.Mismatch, L.F("berechnet: {0}", hex)));
                }
                catch (Exception e) when (JobErrors.Classify(e, w.Path) is { } fe)
                {
                    Add(new ChecksumResult(w.Line.Path, ChecksumState.Unreadable, fe.Message));
                }
                long rest = w.Size - mine;
                ctx.Report(p => { p.FilesDone++; p.BytesDone += rest; });
            }
            foreach (int n in bad)
                Add(new ChecksumResult(L.F("Zeile {0}", n), ChecksumState.Unreadable, L.T("Zeile nicht lesbar")));
            if (badTotal > bad.Count)
                Add(new ChecksumResult("…", ChecksumState.Unreadable, L.F("… und {0} weitere unlesbare Zeilen", badTotal - bad.Count), badTotal - bad.Count));
        }

        /// <summary>Meldet den Grund; wer sie wirft (<c>throw Fail(…)</c>), beendet den Auftrag als gescheitert.</summary>
        JobAbortedException Fail(string path, string reason)
        {
            AddIssue(new JobIssue(path, reason));
            return new JobAbortedException();
        }

        (IReadOnlyList<ChecksumLine> Lines, IReadOnlyList<int> Bad, int BadTotal) ReadFile(IFileSystem fs, string path, JobContext ctx)
        {
            try
            {
                FileEntry? entry = fs.Stat(path) ?? throw JobErrors.NotFound(path);
                if (entry.IsDir) throw Fail(path, L.T("Das ist ein Ordner."));
                if (entry.Size > MaxFileBytes) throw Fail(path, L.T("Die Datei ist zu groß für eine Prüfsummendatei."));
                using Stream s = fs.OpenRead(path);
                using var ms = new MemoryStream();
                byte[] buffer = new byte[81920];
                int n;
                long read = 0;
                while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ctx.Token.ThrowIfCancellationRequested();
                    if ((read += n) > MaxFileBytes) throw Fail(path, L.T("Die Datei ist zu groß für eine Prüfsummendatei."));
                    ms.Write(buffer, 0, n);
                }
                IReadOnlyList<ChecksumLine> lines = ChecksumFormat.Parse(ChecksumFormat.Decode(ms.ToArray()), out IReadOnlyList<int> bad, out int badTotal);
                return (lines, bad, badTotal);
            }
            catch (Exception e) when (JobErrors.Classify(e, path) is { } fe)
            {
                throw Fail(path, fe.Message);
            }
        }

        /// <summary>
        /// Prüft, ob der Pfad der Zeile unter <paramref name="dir"/> bleibt, und sieht nach, ob es die Datei gibt – nur dann (und nur über
        /// Pfade unter <paramref name="dir"/>) wird sie später gelesen. Alles andere ist hier schon ein Ergebnis (null).
        /// </summary>
        Work? Prepare(IFileSystem fs, string dir, ChecksumLine line, Dictionary<string, FileEntry?> known)
        {
            string? why = SplitInside(line.Path, fs, out List<string> parts);
            if (why != null)
            {
                Add(new ChecksumResult(line.Path, ChecksumState.Unreadable, why));
                return null;
            }
            string current = dir;
            try
            {
                for (int i = 0; i < parts.Count; i++)
                {
                    current = FsPath.Combine(current, parts[i]);
                    if (!FsPath.IsSameOrInside(dir, current, fs.NameComparer))
                    {
                        Add(new ChecksumResult(line.Path, ChecksumState.Unreadable, OutsideText()));
                        return null;
                    }
                    if (!known.TryGetValue(current, out FileEntry? entry)) known[current] = entry = fs.Stat(current);
                    if (entry == null)
                    {
                        Add(new ChecksumResult(line.Path, ChecksumState.Missing, null));
                        return null;
                    }
                    if (entry.IsLink)
                    {
                        Add(new ChecksumResult(line.Path, ChecksumState.Unreadable, L.T("Verknüpfung im Pfad – nicht gelesen")));
                        return null;
                    }
                    bool last = i == parts.Count - 1;
                    if (!last && !entry.IsDir)
                    {
                        Add(new ChecksumResult(line.Path, ChecksumState.Missing, null));
                        return null;
                    }
                    if (last)
                    {
                        if (entry.IsDir)
                        {
                            Add(new ChecksumResult(line.Path, ChecksumState.Unreadable, L.T("Ist ein Ordner")));
                            return null;
                        }
                        return new Work(line, current, entry.Size);
                    }
                }
            }
            catch (Exception e) when (JobErrors.Classify(e, current) is { } fe)
            {
                Add(new ChecksumResult(line.Path, ChecksumState.Unreadable, fe.Message));
                return null;
            }
            return null;
        }

        /// <summary>
        /// Zerlegt den Pfad einer Zeile in seine Namen; null = er bleibt unter dem Ordner der Prüfsummendatei. Sonst der übersetzte Grund: „Pfad
        /// außerhalb“ für absolute Pfade (auch „\foo“, „C:foo“, UNC), „..“ und Namen, die Windows zu „..“ macht („...“, „.. “), sonst die Regel, gegen
        /// die ein Name verstößt (<see cref="ZipSafety.Reject"/>: Steuerzeichen, „:“, reservierte Namen …). „.“ und leere Teile fallen weg.
        /// </summary>
        static string OutsideText() => L.T("Pfad außerhalb");

        internal static string? SplitInside(string path, IFileSystem fs, out List<string> parts)
        {
            parts = new List<string>();
            string p = path.Replace('\\', '/');
            if (p.Length == 0 || p[0] == '/' || (p.Length >= 2 && p[1] == ':')) return OutsideText();
            foreach (string seg in p.Split('/'))
            {
                if (seg.Length == 0 || seg == ".") continue;
                if (seg.Trim(' ', '.').Length == 0) return OutsideText();
                if (ZipSafety.Reject(seg, fs) is { } why) return why;
                parts.Add(seg);
            }
            return parts.Count == 0 ? OutsideText() : null;
        }
    }
}
