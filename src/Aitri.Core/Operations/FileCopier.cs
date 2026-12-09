using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>Ergebnis einer kopierten Datei: endgültiger Zielpfad und tatsächlich geschriebene Byte.</summary>
    internal sealed record FileCopyResult(string TargetPath, long BytesWritten);

    internal enum ConflictAction { Skip, Overwrite, UseName }

    /// <summary>Entscheidung zu einem Konflikt; <c>Name</c> nur bei UseName (neuer Name im selben Zielordner).</summary>
    internal readonly record struct ConflictDecision(ConflictAction Action, string Name = "");

    /// <summary>
    /// Kopiert Dateien und Ordnerbäume eines <see cref="CopyPlan"/> für einen Auftrag – gemeinsam für Kopieren und Verschieben
    /// über Laufwerke. Regeln, die die Daten des Nutzers schützen:
    /// <list type="bullet">
    /// <item>Geschrieben wird nur in die versteckte Teildatei <c>.&lt;Name&gt;.aitri-part</c> neben dem Ziel; erst nach Prüfsumme und
    /// Zeiten/Attributen wird sie umbenannt. Bei Fehler oder Abbruch wird sie gelöscht, nie bleibt sie unter dem endgültigen Namen.</item>
    /// <item>Ein vorhandenes Ziel wird nur nach der Antwort Überschreiben bzw. „nur wenn neuer“ ersetzt; sonst benennt der Auftrag mit
    /// <c>replace: false</c> um – entsteht das Ziel währenddessen, wird nichts überschrieben, sondern neu gefragt.</item>
    /// <item>Quelle und Ziel sind nie dieselbe geöffnete Datei: bei gleichem Pfad wird Überschreiben zu Umbenennen.</item>
    /// <item>Mit <c>move</c> (Verschieben – die Quelle verschwindet danach): die Teildatei wird vor dem Umbenennen auf den Datenträger
    /// geschrieben (nicht nur in den Zwischenspeicher des Systems), die Umbenennung selbst ebenso (<c>durable</c>); und „dieselbe Datei“
    /// heißt auch: über einen anderen Weg (<see cref="IFileSystem.IsSameFile"/> – Netzlaufwerk/UNC, Verzweigung, subst), damit nie die
    /// Quelle selbst überschrieben und danach gelöscht wird.</item>
    /// </list>
    /// </summary>
    internal sealed class FileCopier
    {
        internal const int BufferSize = 1024 * 1024;
        internal const string PartSuffix = ".aitri-part";
        static readonly TimeSpan NewerTolerance = TimeSpan.FromSeconds(2);

        readonly IFileSystem _fs;
        readonly Job _job;
        readonly JobContext _ctx;
        readonly JobErrors _errors;
        readonly CopyDefaults _opt;
        readonly bool _move;
        readonly byte[] _buffer = new byte[BufferSize];
        ConflictAnswer? _forAll;

        public FileCopier(IFileSystem fs, Job job, JobContext ctx, JobErrors errors, CopyDefaults options, bool move = false)
        {
            _fs = fs;
            _job = job;
            _ctx = ctx;
            _errors = errors;
            _opt = options;
            _move = move;
            // Option „nur neuere überschreiben“ beantwortet alle Konflikte im Voraus
            if (options.OnlyNewer) _forAll = new ConflictAnswer(ConflictChoice.OverwriteIfNewer, true);
        }

        public static string PartPath(string targetDir, string name) => FsPath.Combine(targetDir, "." + name + PartSuffix);

        bool SamePath(string a, string b) => _fs.NameComparer.Equals(FsPath.Normalize(a), FsPath.Normalize(b));

        /// <summary>
        /// Ist <paramref name="target"/> die Quelle selbst? Gleicher Pfad, beim Verschieben auch dieselbe Datei bzw. derselbe Ordner über einen
        /// anderen Weg. Fehler beim Nachsehen: Rückfrage; null = übersprungen (steht in den Issues).
        /// </summary>
        internal async Task<bool?> IsSameAsync(string src, string target)
        {
            if (SamePath(target, src)) return true;
            if (!_move) return false;
            var (ok, same) = await _errors.TryAsync(target, () => _fs.IsSameFile(src, target)).ConfigureAwait(false);
            return ok ? same : null;
        }

        // ---------- ganzer Plan ----------

        /// <summary>
        /// Führt den Plan aus: Zielordner (samt fehlender übergeordneter) anlegen, Ordner vor ihrem Inhalt anlegen oder in vorhandene
        /// hineinkopieren, Dateien kopieren; zuletzt Zeiten/Attribute der selbst angelegten Ordner (von innen nach außen).
        /// <paramref name="onFileCopied"/> läuft nach jeder erfolgreich kopierten Datei (Verschieben löscht dort die Quelle).
        /// </summary>
        public async Task ExecuteAsync(CopyPlan plan, string targetDir, Func<PlanItem, FileCopyResult, Task>? onFileCopied = null)
        {
            var (ok, _) = await _errors.TryAsync(targetDir, () => { EnsureTree(targetDir); return true; }).ConfigureAwait(false);
            foreach (PlanItem it in plan.Items)
            {
                _ctx.Token.ThrowIfCancellationRequested();
                await _ctx.WaitIfPausedAsync().ConfigureAwait(false);
                string? parent = !ok ? null : it.Parent < 0 ? targetDir : plan.Items[it.Parent].TargetPath;
                if (parent == null || it.Unreadable)
                {
                    // Zielordner fehlt (übersprungen): Inhalt gilt als erledigt, die Ursache steht schon in den Issues
                    if (!it.Entry.IsDir) FileFinished(it.Entry.Size, 0);
                    continue;
                }
                if (it.Entry.IsDir)
                {
                    await CreateDirAsync(it, parent).ConfigureAwait(false);
                    continue;
                }
                FileCopyResult? r = await CopyFileAsync(it.SourcePath, it.Entry, parent, it.Name).ConfigureAwait(false);
                it.TargetPath = r?.TargetPath;
                if (r != null && onFileCopied != null) await onFileCopied(it, r).ConfigureAwait(false);
            }
            if (!_opt.KeepTimes && !_opt.KeepAttributes) return;
            for (int i = plan.Items.Count - 1; i >= 0; i--)
            {
                PlanItem it = plan.Items[i];
                if (it.Created) await ApplyDirMetadataAsync(it).ConfigureAwait(false);
            }
        }

        /// <summary>Legt einen Ordner samt fehlender übergeordneter an; ein vorhandener Ordner ist in Ordnung, eine Datei gleichen Namens nicht.</summary>
        internal void EnsureTree(string dir)
        {
            FileEntry? e = _fs.Stat(dir);
            if (e != null)
            {
                if (e.IsDir) return;
                throw JobErrors.AlreadyExists(dir);
            }
            string? parent = FsPath.Parent(dir);
            if (parent != null) EnsureTree(parent);
            CreateOrMerge(dir);
        }

        /// <summary>True = neu angelegt, false = Ordner war schon da (hineinkopieren).</summary>
        bool CreateOrMerge(string dir)
        {
            try
            {
                _fs.CreateDirectory(dir);
                return true;
            }
            catch (FsException ex) when (ex.Error == FsError.AlreadyExists)
            {
                if (_fs.Stat(dir)?.IsDir == true) return false;
                throw JobErrors.AlreadyExists(dir);
            }
        }

        async Task CreateDirAsync(PlanItem it, string parent)
        {
            string name = it.Name;
            // Ordner in seinen eigenen übergeordneten Ordner (beim Verschieben auch über einen anderen Weg): nie mit sich selbst
            // zusammenführen, sondern wie eine Datei neu benennen (so lange, bis der Name nicht mehr die Quelle selbst ist)
            while (true)
            {
                bool? same = await IsSameAsync(it.SourcePath, FsPath.Combine(parent, name)).ConfigureAwait(false);
                if (same == null) return;
                if (same == false) break;
                ConflictDecision d = await ResolveConflictAsync(it.SourcePath, it.Entry, parent, name, it.Entry, isDir: true).ConfigureAwait(false);
                if (d.Action != ConflictAction.UseName) return;
                name = d.Name;
            }
            string target = FsPath.Combine(parent, name);
            var (ok, created) = await _errors.TryAsync(target, () => CreateOrMerge(target)).ConfigureAwait(false);
            if (!ok) return;
            it.TargetPath = target;
            it.Created = created;
        }

        async Task ApplyDirMetadataAsync(PlanItem it)
        {
            string target = it.TargetPath!;
            await _errors.TryAsync(target, () =>
            {
                DateTime modified = it.Entry.ModifiedUtc, created = it.Entry.CreatedUtc;
                if (!_opt.KeepTimes)
                {
                    FileEntry now = _fs.Stat(target) ?? throw JobErrors.NotFound(target);
                    modified = now.ModifiedUtc;
                    created = now.CreatedUtc;
                }
                _fs.SetMetadata(target, modified, created, _opt.KeepAttributes ? it.Entry.Attributes : null);
                return true;
            }).ConfigureAwait(false);
        }

        // ---------- Konflikte ----------

        /// <summary>
        /// Ziel <paramref name="name"/> in <paramref name="targetDir"/> existiert (<paramref name="existing"/>): fragt, sofern keine Antwort
        /// „für alle“ gilt. Ist das Ziel die Quelle selbst (<see cref="IsSameAsync"/>), wird Überschreiben zu Umbenennen. Ein neuer Name
        /// ist gültig, aber noch nicht auf Freiheit geprüft (außer beim Vorschlag).
        /// </summary>
        internal async Task<ConflictDecision> ResolveConflictAsync(string src, FileEntry srcEntry, string targetDir, string name, FileEntry existing, bool isDir)
        {
            string target = FsPath.Combine(targetDir, name);
            bool? isSame = await IsSameAsync(src, target).ConfigureAwait(false);
            if (isSame == null) return new ConflictDecision(ConflictAction.Skip);
            bool same = isSame.Value;
            while (true)
            {
                ConflictAnswer answer;
                bool fromForAll = _forAll != null;
                if (_forAll != null) answer = _forAll;
                else
                {
                    answer = await _ctx.Prompt.AskConflictAsync(_job, new ConflictInfo(src, target, srcEntry, existing, same)).ConfigureAwait(false);
                    if (answer.ForAll) _forAll = answer with { NewName = null };
                }
                ConflictChoice choice = answer.Choice;
                if (same && choice == ConflictChoice.Overwrite) choice = ConflictChoice.Rename;
                switch (choice)
                {
                    case ConflictChoice.Skip:
                        return new ConflictDecision(ConflictAction.Skip);
                    case ConflictChoice.Overwrite:
                        return new ConflictDecision(ConflictAction.Overwrite);
                    case ConflictChoice.OverwriteIfNewer:
                        return !same && srcEntry.ModifiedUtc - existing.ModifiedUtc > NewerTolerance
                            ? new ConflictDecision(ConflictAction.Overwrite)
                            : new ConflictDecision(ConflictAction.Skip);
                }
                // Umbenennen: angegebener Name oder Vorschlag „Name (2).ext“
                string? given = fromForAll ? null : answer.NewName;
                if (string.IsNullOrEmpty(given))
                {
                    var (ok, free) = await _errors.TryAsync(target, () => OpChecks.FreeName(_fs, targetDir, name, isDir)).ConfigureAwait(false);
                    return ok ? new ConflictDecision(ConflictAction.UseName, free!) : new ConflictDecision(ConflictAction.Skip);
                }
                string? invalid = _fs.ValidateName(given);
                if (invalid == null) return new ConflictDecision(ConflictAction.UseName, given);
                // ungültiger Name: melden; Wiederholen fragt erneut nach dem Konflikt
                if (!await _errors.HandleAsync(target, new FsException(FsError.InvalidName, FsPath.Combine(targetDir, given), invalid)).ConfigureAwait(false))
                    return new ConflictDecision(ConflictAction.Skip);
            }
        }

        // ---------- eine Datei ----------

        enum Outcome { Copied, Skipped, TargetAppeared }

        /// <summary>Zustand eines Kopierversuchs, damit Aufräumen und Fortschritt auch nach einer Ausnahme stimmen.</summary>
        sealed class Attempt
        {
            public bool PartCreated, Renaming;
            public long Reported;
        }

        /// <summary>
        /// Kopiert eine Datei als <paramref name="name"/> nach <paramref name="targetDir"/> (Konflikte, Fehler und Wiederholen eingeschlossen)
        /// und zählt sie im Fortschritt als erledigt. Null = übersprungen.
        /// </summary>
        internal async Task<FileCopyResult?> CopyFileAsync(string src, FileEntry srcEntry, string targetDir, string name)
        {
            _ctx.Report(p => p.CurrentFile = src);
            while (true)
            {
                _ctx.Token.ThrowIfCancellationRequested();
                var (target, overwrite) = await ChooseTargetAsync(src, srcEntry, targetDir, name).ConfigureAwait(false);
                if (target == null)
                {
                    FileFinished(srcEntry.Size, 0);
                    return null;
                }
                var (outcome, result) = await CopyWithRetryAsync(src, srcEntry, targetDir, target, overwrite).ConfigureAwait(false);
                if (outcome != Outcome.TargetAppeared) return result;
                // das Ziel ist während des Kopierens entstanden: nichts ersetzen, sondern neu entscheiden
            }
        }

        /// <summary>Freier Zielpfad (overwrite false) oder vom Nutzer zum Überschreiben freigegebener (true); null = überspringen.</summary>
        async Task<(string? Target, bool Overwrite)> ChooseTargetAsync(string src, FileEntry srcEntry, string targetDir, string name)
        {
            while (true)
            {
                string target = FsPath.Combine(targetDir, name);
                var (ok, existing) = await _errors.TryAsync(target, () => _fs.Stat(target)).ConfigureAwait(false);
                if (!ok) return (null, false);
                if (existing == null) return (target, false);
                ConflictDecision d = await ResolveConflictAsync(src, srcEntry, targetDir, name, existing, isDir: false).ConfigureAwait(false);
                if (d.Action == ConflictAction.Skip) return (null, false);
                if (d.Action == ConflictAction.UseName)
                {
                    name = d.Name;
                    continue;
                }
                if (!existing.IsDir) return (target, true);
                // eine Datei kann keinen Ordner ersetzen
                if (!await _errors.HandleAsync(target, JobErrors.AlreadyExists(target)).ConfigureAwait(false)) return (null, false);
            }
        }

        async Task<(Outcome, FileCopyResult?)> CopyWithRetryAsync(string src, FileEntry srcEntry, string targetDir, string target, bool overwrite)
        {
            string part = PartPath(targetDir, FsPath.Name(target));
            while (true)
            {
                var a = new Attempt();
                try
                {
                    long written = await CopyOnceAsync(src, srcEntry, target, part, overwrite, a).ConfigureAwait(false);
                    FileFinished(srcEntry.Size, a.Reported);
                    return (Outcome.Copied, new FileCopyResult(target, written));
                }
                catch (Exception e) when (JobErrors.Classify(e, target) is { } fe)
                {
                    RemovePart(part, a);
                    UndoProgress(a);
                    if (a.Renaming && !overwrite && fe.Error == FsError.AlreadyExists) return (Outcome.TargetAppeared, null);
                    string shown = SamePath(fe.Path, part) ? target : fe.Path;
                    if (await _errors.HandleAsync(shown, fe).ConfigureAwait(false)) continue;
                    FileFinished(srcEntry.Size, 0);
                    return (Outcome.Skipped, null);
                }
                catch
                {
                    // Abbruch, „Abbrechen“ oder Programmfehler: die Teildatei kommt trotzdem weg
                    RemovePart(part, a);
                    throw;
                }
            }
        }

        async Task<long> CopyOnceAsync(string src, FileEntry srcEntry, string target, string part, bool overwrite, Attempt a)
        {
            DateTime startedUtc = DateTime.UtcNow;
            byte[]? sourceHash = null;
            long written = 0;
            // Quelle zuerst öffnen: lässt sie sich nicht lesen, entsteht gar keine Teildatei
            using (Stream input = _fs.OpenRead(src))
            {
                using Stream output = CreatePart(part);
                a.PartCreated = true;
                // versteckt, solange sie unvollständig ist (Attribute einer geöffneten Datei dürfen geändert werden)
                _fs.SetMetadata(part, startedUtc, startedUtc, FileAttributes.Hidden);
                using IncrementalHash? hash = _opt.Verify ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
                while (true)
                {
                    _ctx.Token.ThrowIfCancellationRequested();
                    await _ctx.WaitIfPausedAsync().ConfigureAwait(false);
                    int n = input.Read(_buffer, 0, _buffer.Length);
                    if (n == 0) break;
                    hash?.AppendData(_buffer, 0, n);
                    output.Write(_buffer, 0, n);
                    written += n;
                    a.Reported += n;
                    _ctx.Report(p => p.BytesDone += n);
                }
                sourceHash = hash?.GetHashAndReset();
                if (_move) FlushToDisk(output);
            }
            if (sourceHash != null)
            {
                byte[] targetHash = await HashAsync(part).ConfigureAwait(false);
                if (!sourceHash.AsSpan().SequenceEqual(targetHash)) throw new FsException(FsError.Other, target, L.T("Prüfsumme stimmt nicht"));
            }
            // vor dem Umbenennen, damit der endgültige Name nur vollständig erscheint (das Archiv-Bit setzt das Umbenennen ohnehin)
            _fs.SetMetadata(part,
                _opt.KeepTimes ? srcEntry.ModifiedUtc : DateTime.UtcNow,
                _opt.KeepTimes ? srcEntry.CreatedUtc : startedUtc,
                _opt.KeepAttributes ? srcEntry.Attributes : FileAttributes.Archive);
            a.Renaming = true;
            // beim Verschieben auch die Umbenennung bis auf den Datenträger: danach wird die Quelle gelöscht
            _fs.Rename(part, target, overwrite, durable: _move);
            return written;
        }

        /// <summary>
        /// Schreibt die Daten bis auf den Datenträger (FlushFileBuffers bzw. fsync), nicht nur in den Zwischenspeicher des Systems.
        /// <see cref="IFileSystem.Create"/> liefert dafür einen FileStream; ein anderer Strom muss mit Flush() selbst bis auf den
        /// Datenträger schreiben (siehe dort).
        /// </summary>
        static void FlushToDisk(Stream s)
        {
            if (s is FileStream f) f.Flush(flushToDisk: true);
            else s.Flush();
        }

        /// <summary>Neue Teildatei; eine vorhandene ist der Rest eines früheren Abbruchs und wird ersetzt.</summary>
        Stream CreatePart(string part)
        {
            try
            {
                return _fs.Create(part, overwrite: false);
            }
            catch (FsException e) when (e.Error == FsError.AlreadyExists)
            {
                _fs.DeleteFile(part);
                return _fs.Create(part, overwrite: false);
            }
        }

        async Task<byte[]> HashAsync(string path)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (Stream s = _fs.OpenRead(path))
            {
                int n;
                while ((n = s.Read(_buffer, 0, _buffer.Length)) > 0)
                {
                    _ctx.Token.ThrowIfCancellationRequested();
                    await _ctx.WaitIfPausedAsync().ConfigureAwait(false);
                    hash.AppendData(_buffer, 0, n);
                }
            }
            return hash.GetHashAndReset();
        }

        void RemovePart(string part, Attempt a)
        {
            if (!a.PartCreated) return;
            a.PartCreated = false;
            try
            {
                _fs.DeleteFile(part);
            }
            catch (Exception e) when (JobErrors.Classify(e, part) is { } fe)
            {
                if (fe.Error != FsError.NotFound)
                    _job.AddIssue(new JobIssue(part, L.F("Unvollständige Kopie konnte nicht entfernt werden: {0}", fe.Message)));
            }
        }

        void UndoProgress(Attempt a)
        {
            if (a.Reported == 0) return;
            long n = a.Reported;
            a.Reported = 0;
            _ctx.Report(p => p.BytesDone -= n);
        }

        /// <summary>Datei erledigt (kopiert oder übersprungen): Fortschritt um ihre geplante Größe, damit BytesDone am Ende BytesTotal erreicht.</summary>
        void FileFinished(long plannedSize, long alreadyReported)
            => _ctx.Report(p =>
            {
                p.FilesDone++;
                p.BytesDone += plannedSize - alreadyReported;
            });
    }
}
