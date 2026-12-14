using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Ergebnis einer kopierten Datei: endgültiger Zielpfad, tatsächlich geschriebene Byte und ob dabei ein vorhandenes Ziel ersetzt wurde
    /// (nach der Antwort Überschreiben bzw. „nur wenn neuer“).
    /// </summary>
    internal sealed record FileCopyResult(string TargetPath, long BytesWritten, bool Replaced);

    internal enum ConflictAction { Skip, Overwrite, UseName }

    /// <summary>Entscheidung zu einem Konflikt; <c>Name</c> nur bei UseName (neuer Name im selben Zielordner).</summary>
    internal readonly record struct ConflictDecision(ConflictAction Action, string Name = "");

    /// <summary>
    /// Kopiert Dateien und Ordnerbäume eines <see cref="CopyPlan"/> für einen Auftrag – gemeinsam für Kopieren und Verschieben
    /// über Laufwerke. Regeln, die die Daten des Nutzers schützen:
    /// <list type="bullet">
    /// <item>Geschrieben wird nur in die versteckte Teildatei <c>.&lt;Name&gt;.&lt;Auftrag&gt;.aitri-part</c> neben dem Ziel (Auftrag: die
    /// ersten 8 Hex-Ziffern von <see cref="Job.Id"/>); erst nach Prüfsumme und Zeiten/Attributen wird sie umbenannt. Bei Fehler oder
    /// Abbruch wird sie gelöscht, nie bleibt sie unter dem endgültigen Namen.</item>
    /// <item>Eine Teildatei, die dieser Auftrag nicht selbst angelegt hat (Rest eines anderen Auftrags oder eines Absturzes – nach einem
    /// Stromausfall beim Verschieben womöglich das einzige Exemplar), wird nie gelöscht oder überschrieben: liegt unter dem Namen schon
    /// eine, nimmt der Auftrag <c>….&lt;Auftrag&gt;-2.aitri-part</c> usw. Nur seine eigene aus einem gescheiterten Versuch (die sich nicht
    /// entfernen ließ) ersetzt er beim Wiederholen.</item>
    /// <item>Ein vorhandenes Ziel wird nur nach der Antwort Überschreiben bzw. „nur wenn neuer“ ersetzt; sonst benennt der Auftrag mit
    /// <c>replace: false</c> um – entsteht das Ziel währenddessen, wird nichts überschrieben, sondern neu gefragt.</item>
    /// <item>Quelle und Ziel sind nie dieselbe geöffnete Datei: bei gleichem Pfad wird Überschreiben zu Umbenennen.</item>
    /// <item>Mit <c>move</c> (Verschieben – die Quelle verschwindet danach): die Teildatei wird vor dem Umbenennen auf den Datenträger
    /// geschrieben (nicht nur in den Zwischenspeicher des Systems), die Umbenennung bestmöglich ebenso (<c>durable</c>; auf einem
    /// Netzlaufwerk entscheidet der Server, siehe <see cref="IFileSystem.Rename"/>); und „dieselbe Datei“
    /// heißt auch: über einen anderen Weg (<see cref="IFileSystem.IsSameFile"/> – Netzlaufwerk/UNC, Verzweigung, subst), damit nie die
    /// Quelle selbst überschrieben und danach gelöscht wird.</item>
    /// </list>
    /// </summary>
    internal sealed class FileCopier
    {
        internal const int BufferSize = 1024 * 1024;
        internal const string PartSuffix = ".aitri-part";
        /// <summary>So viele Namen je Datei werden versucht, wenn fremde Teildateien die vorigen belegen.</summary>
        const int MaxPartNames = 1000;
        static readonly TimeSpan NewerTolerance = TimeSpan.FromSeconds(2);

        readonly IFileSystem _fs;
        readonly Job _job;
        readonly JobContext _ctx;
        readonly JobErrors _errors;
        readonly CopyDefaults _opt;
        readonly bool _move;
        readonly byte[] _buffer = new byte[BufferSize];
        readonly string _partTag;
        readonly HashSet<string> _ownParts;      // von diesem Auftrag angelegte Teildateien, die (noch) liegen
        ConflictAnswer? _forAll;

        public FileCopier(IFileSystem fs, Job job, JobContext ctx, JobErrors errors, CopyDefaults options, bool move = false)
        {
            _fs = fs;
            _job = job;
            _ctx = ctx;
            _errors = errors;
            _opt = options;
            _move = move;
            _partTag = PartTag(job.Id);
            _ownParts = new HashSet<string>(fs.NameComparer);
            _targets = new Dictionary<string, bool>(fs.NameComparer);
            // Option „nur neuere überschreiben“ beantwortet alle Konflikte im Voraus
            if (options.OnlyNewer) _forAll = new ConflictAnswer(ConflictChoice.OverwriteIfNewer, true);
        }

        /// <summary>
        /// Beantwortet alle künftigen Konflikte im Voraus (Angleichen: <see cref="ConflictChoice.Skip"/> – ein Ziel, das inzwischen entstanden
        /// ist, wird nie ersetzt, sondern ohne Rückfrage übersprungen).
        /// </summary>
        internal void AnswerAllConflicts(ConflictAnswer answer) => _forAll = answer ?? throw new ArgumentNullException(nameof(answer));

        /// <summary>
        /// Gesetzt: ein Ziel, das der Nutzer im Konflikt überschreiben lässt (<see cref="CopyFileAsync"/>), wird nicht ersetzt, sondern bekommt
        /// diesen Rückruf mit seinem Pfad, sobald die neue Fassung vollständig in der Teildatei liegt (z. B. Entpacken: das alte in den
        /// Papierkorb). True = das alte Ziel ist weg, die Teildatei bekommt den Namen; false = nichts ersetzen (übersprungen, der Grund steht in
        /// den Issues); null = das alte Ziel bleibt liegen und wird beim Umbenennen in einem Schritt ersetzt (kein Papierkorb – nie erst löschen,
        /// dann umbenennen). Wiederholen nach einem Fehler beim Umbenennen ruft ihn erneut – dann ist das Ziel womöglich schon weg.
        /// </summary>
        internal Func<string, Task<bool?>>? ReplaceOld { get; set; }

        /// <summary>Kennung des Auftrags im Namen seiner Teildateien: die ersten 8 Hex-Ziffern von <see cref="Job.Id"/>.</summary>
        internal static string PartTag(Guid jobId) => jobId.ToString("N").Substring(0, 8);

        /// <summary>Teildatei des Auftrags für <paramref name="name"/>: ".Name.1a2b3c4d.aitri-part", ab <paramref name="n"/> = 2 ".Name.1a2b3c4d-2.aitri-part".</summary>
        public static string PartPath(string targetDir, string name, Guid jobId, int n = 1) => PartPath(targetDir, name, PartTag(jobId), n);

        static string PartPath(string targetDir, string name, string tag, int n)
            => FsPath.Combine(targetDir, "." + name + "." + tag + (n > 1 ? "-" + n.ToString(CultureInfo.InvariantCulture) : "") + PartSuffix);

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

        readonly List<string> _createdRoots = new();
        readonly Dictionary<string, bool> _targets;   // Zielordner (einheitlich geschrieben, verglichen nach NameComparer) → bereit

        /// <summary>
        /// Die obersten Ordner, die das Anlegen der Zielordner (<see cref="EnsureTargetAsync"/>, auch aus <see cref="ExecuteAsync"/>) neu
        /// angelegt hat, in der Reihenfolge des Anlegens; keiner liegt in einem anderen. Leer: es gab alle schon. Ein Ordner, in den nur
        /// hineinkopiert wurde, steht nie hier.
        /// </summary>
        public IReadOnlyList<string> CreatedRoots => _createdRoots;

        /// <summary>
        /// Legt einen Zielordner samt fehlender übergeordneter an – je Ordner einmal im Auftrag (danach gilt die erste Antwort); scheitert es,
        /// die übliche Rückfrage. Was dabei neu entstanden ist, kommt zu <see cref="CreatedRoots"/> (nur der oberste) – auch, wenn danach ein
        /// tieferer Ordner scheitert und übersprungen wird, und über „Wiederholen“ hinweg: sonst blieben bei der Rücknahme leere Ordner stehen
        /// (M1). False: übersprungen, die Ursache steht in den Issues.
        /// </summary>
        internal async Task<bool> EnsureTargetAsync(string dir)
        {
            string key = FsPath.Normalize(dir);
            if (_targets.TryGetValue(key, out bool ready)) return ready;
            var created = new List<string>();
            try
            {
                var (ok, _) = await _errors.TryAsync(dir, () =>
                {
                    EnsureTree(dir, created);
                    return true;
                }).ConfigureAwait(false);
                _targets[key] = ok;
                return ok;
            }
            finally
            {
                // auch nach „Abbrechen“ in der Rückfrage: was schon angelegt ist, gehört zur Aktion
                foreach (string c in created) AddRoot(c);
            }
        }

        /// <summary>Ein neu angelegter Ordner: Wurzel, außer er liegt in einer; Wurzeln, die in ihm liegen, gehen in ihm auf.</summary>
        void AddRoot(string dir)
        {
            StringComparer cmp = _fs.NameComparer;
            if (_createdRoots.Exists(r => FsPath.IsSameOrInside(r, dir, cmp))) return;
            _createdRoots.RemoveAll(r => FsPath.IsSameOrInside(dir, r, cmp));
            _createdRoots.Add(dir);
        }

        /// <summary>
        /// Führt den Plan aus: Zielordner (samt fehlender übergeordneter) anlegen, Ordner vor ihrem Inhalt anlegen oder in vorhandene
        /// hineinkopieren, Dateien kopieren; zuletzt Zeiten/Attribute der selbst angelegten Ordner (von innen nach außen).
        /// <paramref name="onFileCopied"/> läuft nach jeder erfolgreich kopierten Datei (Verschieben löscht dort die Quelle).
        /// <paramref name="targetFor"/>: Ziel je Quelle (<see cref="PlanItem.SourceIndex"/>, ein Unterordner von <paramref name="targetDir"/>,
        /// <see cref="CopyRequest.TargetFor"/>) – jedes wird angelegt, wenn sein erster Eintrag dran ist; null = alles direkt in
        /// <paramref name="targetDir"/>. Rückmeldung der Ziele: <see cref="PlanItem.TargetPath"/> und <see cref="PlanItem.Created"/>,
        /// <see cref="CreatedRoots"/>.
        /// </summary>
        public async Task ExecuteAsync(CopyPlan plan, string targetDir, Func<PlanItem, FileCopyResult, Task>? onFileCopied = null,
            Func<int, string>? targetFor = null)
        {
            bool ok = await EnsureTargetAsync(targetDir).ConfigureAwait(false);
            foreach (PlanItem it in plan.Items)
            {
                _ctx.Token.ThrowIfCancellationRequested();
                await _ctx.WaitIfPausedAsync().ConfigureAwait(false);
                string? parent;
                if (!ok || it.Unreadable) parent = null;
                else if (it.Parent >= 0) parent = plan.Items[it.Parent].TargetPath;
                else if (targetFor == null) parent = targetDir;
                else
                {
                    // Ziel der Quelle (Ordnerstruktur): angelegt, wenn ihr erster Eintrag dran ist
                    string dir = targetFor(it.SourceIndex);
                    parent = await EnsureTargetAsync(dir).ConfigureAwait(false) ? dir : null;
                }
                if (parent == null)
                {
                    // Zielordner fehlt (übersprungen) bzw. Ordner nicht lesbar: Inhalt gilt als erledigt, die Ursache steht schon in den Issues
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

        /// <summary>
        /// Legt einen Ordner samt fehlender übergeordneter an; ein vorhandener Ordner ist in Ordnung, eine Datei gleichen Namens nicht.
        /// Jeder neu angelegte Ordner kommt sofort (von außen nach innen) in <paramref name="created"/> – auch wenn danach ein tieferer
        /// scheitert (die Ausnahme geht weiter).
        /// </summary>
        internal void EnsureTree(string dir, List<string> created)
        {
            FileEntry? e = _fs.Stat(dir);
            if (e != null)
            {
                if (e.IsDir) return;
                throw JobErrors.AlreadyExists(dir);
            }
            if (FsPath.Parent(dir) is { } parent) EnsureTree(parent, created);
            if (CreateOrMerge(dir)) created.Add(dir);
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
            /// <summary>Teildatei dieses Versuchs (auch wenn das Anlegen scheiterte; dann ist <see cref="PartCreated"/> false).</summary>
            public string? Part;
            public bool PartCreated, Renaming;
            public long Reported;
        }

        /// <summary>
        /// Kopiert eine Datei als <paramref name="name"/> nach <paramref name="targetDir"/> (Konflikte, Fehler und Wiederholen eingeschlossen)
        /// und zählt sie im Fortschritt als erledigt. Null = übersprungen. <paramref name="open"/>: woher die Daten kommen (Entpacken: ein
        /// Eintrag eines zip, bei jedem Versuch neu geöffnet); null = <paramref name="src"/> lesen. Mit <see cref="ReplaceOld"/> weicht ein
        /// Ziel, das der Nutzer überschreiben lässt, erst nach dem Kopieren über diesen Rückruf (statt ersetzt zu werden).
        /// </summary>
        internal async Task<FileCopyResult?> CopyFileAsync(string src, FileEntry srcEntry, string targetDir, string name, Func<Stream>? open = null)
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
                Func<Task<bool?>>? beforeReplace = overwrite && ReplaceOld is { } replace ? () => replace(target) : null;
                var (outcome, result) = await CopyWithRetryAsync(src, srcEntry, targetDir, target, overwrite && beforeReplace == null, beforeReplace, open)
                    .ConfigureAwait(false);
                if (outcome != Outcome.TargetAppeared) return result;
                // das Ziel ist während des Kopierens entstanden: nichts ersetzen, sondern neu entscheiden
            }
        }

        /// <summary>
        /// Ersetzt das vorhandene Ziel <paramref name="name"/> in <paramref name="targetDir"/> ohne Rückfrage – nur für Ziele, deren Ersetzen der
        /// Nutzer schon bestätigt hat (Angleichen). Geschrieben wird wie immer in die Teildatei; erst wenn sie vollständig (und geprüft) ist,
        /// ersetzt sie das Ziel – scheitert das Kopieren, bleibt das alte Ziel, wie es war. Mit <paramref name="beforeReplace"/> (z. B. das alte
        /// Ziel in den Papierkorb) wird das erst dann gerufen; false = nichts ersetzen (Teildatei weg, übersprungen), true = das alte Ziel ist weg,
        /// die Teildatei bekommt den Namen ohne zu überschreiben. Null = übersprungen (nach Fehler, steht in den Issues).
        /// </summary>
        internal async Task<FileCopyResult?> CopyReplacingAsync(string src, FileEntry srcEntry, string targetDir, string name,
            Func<Task<bool>>? beforeReplace = null)
        {
            _ctx.Report(p => p.CurrentFile = src);
            var (_, result) = await CopyWithRetryAsync(src, srcEntry, targetDir, FsPath.Combine(targetDir, name), overwrite: beforeReplace == null,
                beforeReplace == null ? null : async () => await beforeReplace().ConfigureAwait(false)).ConfigureAwait(false);
            return result;
        }

        /// <summary><see cref="CopyReplacingAsync"/>: der Aufrufer will das Ziel doch nicht ersetzen.</summary>
        sealed class ReplaceRefusedException : Exception { }

        /// <summary>Freier Zielpfad (overwrite false) oder vom Nutzer zum Überschreiben freigegebener (true); null = überspringen.</summary>
        internal async Task<(string? Target, bool Overwrite)> ChooseTargetAsync(string src, FileEntry srcEntry, string targetDir, string name)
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

        async Task<(Outcome, FileCopyResult?)> CopyWithRetryAsync(string src, FileEntry srcEntry, string targetDir, string target, bool overwrite,
            Func<Task<bool?>>? beforeReplace = null, Func<Stream>? open = null)
        {
            while (true)
            {
                var a = new Attempt();
                try
                {
                    long written = await CopyOnceAsync(src, srcEntry, targetDir, target, overwrite, a, beforeReplace, open).ConfigureAwait(false);
                    FileFinished(srcEntry.Size, a.Reported);
                    return (Outcome.Copied, new FileCopyResult(target, written, overwrite || beforeReplace != null));
                }
                catch (ReplaceRefusedException)
                {
                    RemovePart(a);
                    UndoProgress(a);
                    FileFinished(srcEntry.Size, 0);
                    return (Outcome.Skipped, null);
                }
                catch (Exception e) when (JobErrors.Classify(e, target) is { } fe)
                {
                    RemovePart(a);
                    UndoProgress(a);
                    if (a.Renaming && !overwrite && fe.Error == FsError.AlreadyExists) return (Outcome.TargetAppeared, null);
                    string shown = a.Part != null && SamePath(fe.Path, a.Part) ? target : fe.Path;
                    if (await _errors.HandleAsync(shown, fe).ConfigureAwait(false)) continue;
                    FileFinished(srcEntry.Size, 0);
                    return (Outcome.Skipped, null);
                }
                catch
                {
                    // Abbruch, „Abbrechen“ oder Programmfehler: die Teildatei kommt trotzdem weg
                    RemovePart(a);
                    throw;
                }
            }
        }

        async Task<long> CopyOnceAsync(string src, FileEntry srcEntry, string targetDir, string target, bool overwrite, Attempt a,
            Func<Task<bool?>>? beforeReplace = null, Func<Stream>? open = null)
        {
            DateTime startedUtc = DateTime.UtcNow;
            byte[]? sourceHash = null;
            long written = 0;
            string part;
            // Quelle zuerst öffnen: lässt sie sich nicht lesen, entsteht gar keine Teildatei
            using (Stream input = open?.Invoke() ?? _fs.OpenRead(src))
            {
                using Stream output = CreatePart(targetDir, FsPath.Name(target), a);
                part = a.Part!;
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
                // vor dem Löschen der Quelle bzw. dem Weichen des alten Ziels (Papierkorb oder endgültiges Ersetzen, Final-Review I2) auf dem Datenträger
                if (_move || overwrite || beforeReplace != null) FlushToDisk(output);
            }
            if (sourceHash != null)
            {
                byte[] targetHash = await HashAsync(part).ConfigureAwait(false);
                if (!sourceHash.AsSpan().SequenceEqual(targetHash)) throw new FsException(FsError.Other, target, L.T("Prüfsumme stimmt nicht"));
            }
            // erst jetzt, mit der vollständigen neuen Fassung, darf das alte Ziel weichen (keine Lücke, wenn das Kopieren scheitert)
            // null: das alte Ziel bleibt bis zum Umbenennen, das es in einem Schritt ersetzt (ohne Papierkorb)
            bool replace = overwrite;
            if (beforeReplace != null)
            {
                bool? gone = await beforeReplace().ConfigureAwait(false);
                if (gone == false) throw new ReplaceRefusedException();
                replace = gone == null;
            }
            // vor dem Umbenennen, damit der endgültige Name nur vollständig erscheint (das Archiv-Bit setzt das Umbenennen ohnehin)
            _fs.SetMetadata(part,
                _opt.KeepTimes ? srcEntry.ModifiedUtc : DateTime.UtcNow,
                _opt.KeepTimes ? srcEntry.CreatedUtc : startedUtc,
                _opt.KeepAttributes ? srcEntry.Attributes : FileAttributes.Archive);
            a.Renaming = true;
            // beim Verschieben und Ersetzen auch die Umbenennung bis auf den Datenträger (so weit das Dateisystem es zusichert): danach wird die
            // Quelle gelöscht bzw. ist die alte Fassung weg
            _fs.Rename(part, target, replace, durable: _move || overwrite || beforeReplace != null);
            a.PartCreated = false;
            _ownParts.Remove(part);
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

        /// <summary>
        /// Legt die Teildatei dieses Auftrags für <paramref name="name"/> an (Pfad in <see cref="Attempt.Part"/>). Eine vorhandene wird nur
        /// ersetzt, wenn dieser Auftrag sie selbst angelegt hat (Rest eines gescheiterten Versuchs, der sich nicht entfernen ließ); eine
        /// fremde bleibt unangetastet – dann gilt der nächste Name ("-2", "-3" …).
        /// </summary>
        Stream CreatePart(string targetDir, string name, Attempt a)
        {
            for (int n = 1; ; n++)
            {
                string part = PartPath(targetDir, name, _partTag, n);
                a.Part = part;
                if (_ownParts.Contains(part))
                {
                    try { _fs.DeleteFile(part); }
                    catch (FsException e) when (e.Error == FsError.NotFound) { }
                    _ownParts.Remove(part);
                }
                try
                {
                    Stream s = _fs.Create(part, overwrite: false);
                    _ownParts.Add(part);
                    a.PartCreated = true;
                    return s;
                }
                catch (FsException e) when (e.Error == FsError.AlreadyExists && n < MaxPartNames)
                {
                    // fremde Teildatei: nie anfassen, nächster Name
                }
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

        /// <summary>Löscht die eigene Teildatei des Versuchs; scheitert das, bleibt sie als eigene vermerkt (ein Wiederholen ersetzt sie).</summary>
        void RemovePart(Attempt a)
        {
            if (!a.PartCreated || a.Part is not { } part) return;
            a.PartCreated = false;
            try
            {
                _fs.DeleteFile(part);
                _ownParts.Remove(part);
            }
            catch (Exception e) when (JobErrors.Classify(e, part) is { } fe)
            {
                if (fe.Error == FsError.NotFound) _ownParts.Remove(part);
                else _job.AddIssue(new JobIssue(part, L.F("Unvollständige Kopie konnte nicht entfernt werden: {0}", fe.Message)));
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
