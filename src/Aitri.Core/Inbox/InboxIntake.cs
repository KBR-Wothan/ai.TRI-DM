using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Ergebnis von Schritt 2–3 eines Laufs: Dateien, die in den Transferordner bzw. in den Fehlerordner kamen; Dateien, die im Eingang
    /// geblieben sind, weil sie noch geschrieben werden, nicht lesbar waren, ein Hilfsprozess nicht startete oder die Werkzeuge fehlen
    /// (<see cref="Waiting"/>); Dateien, deren Texterkennung fehlschlug und die es beim nächsten Lauf erneut versuchen (<see cref="OcrFailed"/>;
    /// beim dritten Fehlversuch zählen sie zu <see cref="ToError"/>); <see cref="OcrUnavailable"/>: warum die Werkzeuge fehlen oder nicht
    /// starten (die übrigen Dateien des Laufs blieben dann unangetastet), sonst null; <see cref="Aborted"/>: warum der Lauf gar nicht
    /// begonnen hat (eingestellte Ordner widersprechen sich; nichts angefasst), sonst null.
    /// </summary>
    public sealed record IntakeResult(int ToTransfer, int ToError, int Waiting, int OcrFailed, string? OcrUnavailable, string? Aborted = null);

    /// <summary>
    /// Belegeingang Schritt 2–3 (Konzept 5.2–5.4): Scans aus dem Eingangsordner (und einem bisherigen, <see cref="LegacyDirs.Input"/>) prüfen,
    /// durchsuchbar machen und in den Transferordner bringen – oder mit Begründung in den Fehlerordner. Nie verloren, nie überschrieben, nie
    /// still gelöscht: Umbenennen und Verschieben immer ohne Ersetzen (belegt → „Name (2).ext“ …), über Laufwerke kopiert, geprüft und erst
    /// dann die Quelle gelöscht (<see cref="VerifiedMove"/>); das Original verlässt den Eingang erst, wenn die durchsuchbare Fassung im
    /// Transferordner liegt.
    /// <para>Widersprechen sich die eingestellten Ordner (zwei Rollen auf einem Ordner, ein Eingang in einem Transfer-, Fehler- oder
    /// Originale-Ordner), bricht der Lauf ab, bevor er etwas anfasst (<see cref="IntakeResult.Aborted"/>). Fehlen die Werkzeuge oder startet
    /// ein Hilfsprogramm nicht (<see cref="IPdfTools.Unavailable"/>, <see cref="PdfToolsUnavailableException"/>), bleiben die Dateien liegen,
    /// ohne Fehlversuch (<see cref="IntakeResult.OcrUnavailable"/>).</para>
    /// <para>Je Datei, und nach jedem Schritt so vermerkt, dass ein abgebrochener Lauf beim nächsten fortgesetzt wird:</para>
    /// <list type="number">
    /// <item>Fertig geschrieben? Nicht in Benutzung und mindestens 10 s alt; jüngere: einmal je Lauf warten, bis die jüngste 10 s alt ist
    /// (höchstens 10 s), dann neu prüfen – Größe oder Zeit geändert oder in Benutzung → bleibt („wartet“), kein Fehler.</item>
    /// <item><see cref="IPdfTools.InspectAsync"/> (startet der Hilfsprozess nicht: bleibt, kein Versuch gezählt) → SHA-256 →
    /// <see cref="ProcessedList"/>: schon verarbeitet → Fehlerordner „bereits verarbeitet am … als …“; ein abgebrochener Lauf
    /// (<see cref="ProcessedRecord.OriginalMoved"/> false) mit Datei im Transfer → nur das Original fertig wegräumen.</item>
    /// <item>Nicht Ok → Fehlerordner mit &lt;Name&gt;.txt (Grund, Zeitpunkt, Job).</item>
    /// <item>Ok → Texterkennung in die Teildatei Transfer\.&lt;Name&gt;.aitri-ocr (eine liegen gebliebene wird nie überschrieben) → Text nach
    /// &lt;Job-Ordner&gt;\Text\&lt;SHA der neuen Datei&gt;.txt → <see cref="ProcessedRecord"/> mit OriginalMoved = false → Umbenennen auf
    /// &lt;Name&gt; → <see cref="TransferEntry"/> (<see cref="TransferState.New"/>) → Original nach „Originale“ bzw. in den Papierkorb →
    /// OriginalMoved = true. Der Vermerk steht vor dem Umbenennen: so bringt ein Absturz dazwischen nie eine zweite Fassung in den Transfer.
    /// <see cref="OcrException"/>: bleibt, Fehlversuch gezählt (<c>Versuche.json</c>), beim dritten Fehlerordner.</item>
    /// </list>
    /// Danach: abgebrochene Läufe ohne Original im Eingang abschließen, Originale nach ihrer Liegezeit in „Originale“ (<c>Originale.json</c>,
    /// nicht nach der Änderungszeit; nur Originale, die der Eingang selbst dorthin gebracht und vermerkt hat – fremde Dateien laufen nie ab)
    /// in den Papierkorb (ohne Papierkorb nur vormerken, <see cref="JobStatus.OriginalsToDelete"/>),
    /// Transferordner mit <see cref="TransferStore"/> abgleichen (auch: nach Rückgängig zurückgekehrte Belege wieder in die Vorschlagsliste),
    /// leere bisherige Ordner vergessen.
    /// Nie als Eingang gelesen: Unterordner (auch die eingestellten und die Hilfsordner von Rückgängig), Teil- und Zwischendateien
    /// (<c>.aitri-part</c>, <c>.aitri-ren</c>, <c>.aitri-ocr</c>), versteckte Systemdateien (desktop.ini, Thumbs.db). Dateizugriffe laufen über <see cref="IFileSystem"/> und
    /// <see cref="IShell"/>; die Listen im Job-Ordner über <see cref="FileLock"/>. Die Prüfung, ob schon jemand anders läuft (Laufsperre), und
    /// der Selbsttest-Schutz sind Sache des Aufrufers.
    /// </summary>
    public sealed class InboxIntake
    {
        /// <summary>Unterordner des Job-Ordners für den erkannten Text (&lt;SHA-256&gt;.txt).</summary>
        public const string TextFolder = @"Text";

        /// <summary>Endung der Teildatei der Texterkennung im Transferordner.</summary>
        internal const string OcrSuffix = @".aitri-ocr";

        /// <summary>Beim dritten Fehlversuch der Texterkennung kommt die Datei in den Fehlerordner (Konzept 5.4).</summary>
        public const int MaxOcrAttempts = 3;

        const string ReasonSuffix = @".txt";
        const int MaxNames = 10_000, MaxRaces = 20;
        static readonly TimeSpan Settle = TimeSpan.FromSeconds(InboxJob.SettleSeconds);

        readonly IPlatform _p;
        readonly IFileSystem _fs;
        readonly IPdfTools _pdf;
        readonly IClock _clock;
        readonly string _jobDir;
        readonly RunLog _log;
        readonly TransferStore _transfer;
        readonly ProcessedList _processed;
        readonly OcrAttempts _attempts;
        readonly OriginalsSince _since;
        readonly LearnedStore _learned;
        readonly Guid _copyId = Guid.NewGuid();

        /// <param name="jobDir">Ordner des Jobs (Listen, Text, Zustand).</param>
        /// <param name="log">Protokoll des Laufs; jede Datei bekommt dort ihre Zeilen.</param>
        public InboxIntake(IPlatform p, IPdfTools pdf, IClock clock, string jobDir, RunLog log)
        {
            ArgumentNullException.ThrowIfNull(p);
            ArgumentNullException.ThrowIfNull(pdf);
            ArgumentNullException.ThrowIfNull(clock);
            ArgumentException.ThrowIfNullOrEmpty(jobDir);
            ArgumentNullException.ThrowIfNull(log);
            _p = p;
            _fs = p.Fs;
            _pdf = pdf;
            _clock = clock;
            _jobDir = jobDir;
            _log = log;
            _transfer = new TransferStore(jobDir);
            _processed = new ProcessedList(jobDir);
            _attempts = new OcrAttempts(jobDir);
            _since = new OriginalsSince(jobDir, _fs.NameComparer);
            _learned = new LearnedStore(jobDir);
        }

        /// <summary>
        /// Arbeitet den Eingang einmal ab (immer auf einem Hintergrund-Thread). Ist der Eingangsordner nicht lesbar: <see cref="FsException"/>.
        /// Abbruch: <see cref="OperationCanceledException"/> (was schon erledigt ist, bleibt; der nächste Lauf setzt fort). Ist ein bisheriger
        /// Ordner (<see cref="InboxJob.Legacy"/>) leer, setzt der Lauf ihn in <paramref name="job"/> auf null – speichern muss der Aufrufer.
        /// </summary>
        public Task<IntakeResult> RunAsync(InboxJob job, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(job);
            if (string.IsNullOrWhiteSpace(job.InputDir)) throw new ArgumentException(L.T("Der Job hat keinen Eingangsordner."), nameof(job));
            return Task.Run(() => RunCoreAsync(job, ct), ct);
        }

        /// <summary>Was ein Lauf mitzählt; die Ordner sind zu Beginn festgelegt.</summary>
        sealed class Run(InboxJob job)
        {
            public readonly InboxJob Job = job;
            public readonly string TransferDir = job.TransferPath(), ErrorDir = job.ErrorPath(), OriginalsDir = job.OriginalsPath();
            public readonly long MaxBytes = Math.Max(0L, job.MaxMb) * 1024L * 1024L;
            public readonly int MaxPages = Math.Max(1, job.MaxPdfPages);
            public int ToTransfer, ToError, Waiting, OcrFailed;
            public string? Unavailable;
        }

        /// <summary>Eine Datei im Eingang, wie sie zuletzt gesehen wurde.</summary>
        sealed record Candidate(string Dir, string Name, long Size, DateTime ModifiedUtc)
        {
            public string Path => FsPath.Combine(Dir, Name);
        }

        async Task<IntakeResult> RunCoreAsync(InboxJob job, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var run = new Run(job);
            ForgetLegacyEqualToCurrent(job);

            // 0. widersprechen sich die eingestellten Ordner, wird nichts angefasst (Ruling R22)
            if (FolderConflict(job) is { } conflict)
            {
                Log("", StepFolder, L.T("Lauf abgebrochen"), conflict);
                return new IntakeResult(0, 0, 0, 0, null, conflict);
            }

            // 1. Eingang (nicht rekursiv)
            List<string> inputs = InputDirs(run);
            var candidates = new List<Candidate>();
            foreach (string dir in inputs)
            {
                List<FileEntry>? entries = ListInput(dir, required: SamePath(dir, job.InputDir), ct);
                if (entries == null) continue;
                candidates.AddRange(entries.Where(IsInput).Select(e => new Candidate(dir, e.Name, e.Size, e.ModifiedUtc)));
            }
            candidates.Sort(ByName);

            // 2. fertig geschrieben?
            List<Candidate> ready = await SettledAsync(candidates, run, ct).ConfigureAwait(false);

            // 3. je Datei: prüfen, erkennen, in den Transfer bzw. in den Fehlerordner. Fehlen die Werkzeuge (vorab festgestellt oder weil ein
            // Hilfsprogramm nicht startet bzw. unvollständig ist), bleiben diese und alle weiteren Dateien des Laufs liegen – kein Fehlversuch
            if (ready.Count > 0)
            {
                run.Unavailable = _pdf.Unavailable();   // einmal je Lauf (legt kurz einen Arbeitsordner an)
                foreach (Candidate c in ready)
                {
                    ct.ThrowIfCancellationRequested();
                    if (run.Unavailable is { } missing) Wait(run, c, StepCheck, missing);
                    else await ProcessAsync(c, run, ct).ConfigureAwait(false);
                }
            }

            // 4. abgebrochene Läufe, deren Original nicht mehr im Eingang liegt
            Dictionary<string, HashSet<string>?> left = inputs.ToDictionary(d => d, d => InputNames(d, ct), StringComparer.Ordinal);
            if (left.Values.All(n => n != null))   // nur, wenn jeder Eingang gelesen ist
                await SettleRecordsAsync(run, left.Values.SelectMany(n => n!).ToHashSet(_fs.NameComparer), ct).ConfigureAwait(false);

            // 5. abgelaufene Originale, 6. Transferordner abgleichen
            ExpireOriginals(run, ct);
            await ReconcileAsync(run, ct).ConfigureAwait(false);

            // 7. bisheriger Eingang leer: vergessen
            if (job.Legacy.Input is { } legacyInput && left.TryGetValue(legacyInput, out HashSet<string>? names) && names is { Count: 0 })
                Forget(() => job.Legacy.Input = null, legacyInput);

            return new IntakeResult(run.ToTransfer, run.ToError, run.Waiting, run.OcrFailed, run.Unavailable);
        }

        // ---------- Eingang ----------

        /// <summary>Eingang und bisheriger Eingang (dass keiner zugleich ein anderer eingestellter Ordner ist, prüft <see cref="FolderConflict"/>).</summary>
        List<string> InputDirs(Run run)
        {
            InboxJob j = run.Job;
            var dirs = new List<string>();
            foreach (string? dir in new[] { j.InputDir, j.Legacy.Input })
                if (!string.IsNullOrEmpty(dir) && !dirs.Any(d => SamePath(d, dir))) dirs.Add(dir);
            return dirs;
        }

        /// <summary>
        /// Widersprechen sich die eingestellten Ordner (Ruling R22)? Zwei Rollen (Eingang, Transfer, Fehler, Originale – jeweils der jetzige und
        /// der bisherige Ordner) auf demselben Ordner, oder ein Eingang innerhalb eines Transfer-, Fehler- oder Originale-Ordners: dann würden
        /// Dateien der einen Rolle als die andere behandelt (Originale vorgeschlagen, Fehlerdateien abgelaufen, Transferdateien neu erkannt …).
        /// Der übersetzte Grund, sonst null. Die Vorgaben (Unterordner im Eingang) und eigene Ordner daneben sind in Ordnung. Dieselbe Prüfung
        /// wie im Job-Fenster (<see cref="JobFolders.Conflict"/>, dort strenger).
        /// </summary>
        string? FolderConflict(InboxJob j)
            => JobFolders.Conflict(JobFolders.Of(j, archive: false), _fs.NameComparer, strict: false) is { } conflict
                ? conflict + " " + L.T("Der Lauf hat nichts angefasst.")
                : null;

        /// <summary>Ein bisheriger Ordner, der gleich dem jetzigen ist, ist keiner.</summary>
        void ForgetLegacyEqualToCurrent(InboxJob j)
        {
            LegacyDirs l = j.Legacy;
            if (l.Input is { } i && SamePath(i, j.InputDir)) l.Input = null;
            if (l.Transfer is { } t && SamePath(t, j.TransferPath())) l.Transfer = null;
            if (l.Error is { } e && SamePath(e, j.ErrorPath())) l.Error = null;
            if (l.Originals is { } o && SamePath(o, j.OriginalsPath())) l.Originals = null;
        }

        /// <summary>Einträge eines Eingangs; ist er nicht lesbar: beim jetzigen Eingang FsException, beim bisherigen null (protokolliert).</summary>
        List<FileEntry>? ListInput(string dir, bool required, CancellationToken ct)
        {
            try
            {
                return _fs.Enumerate(dir, ct).ToList();
            }
            catch (FsException e) when (!required)
            {
                if (e.Error != FsError.NotFound) Log("", StepInput, L.T("nicht lesbar"), e.Message, target: dir);
                return e.Error == FsError.NotFound ? [] : null;
            }
        }

        /// <summary>Namen der Eingangsdateien nach der Verarbeitung; nicht lesbar → null (fehlt der Ordner: keine).</summary>
        HashSet<string>? InputNames(string dir, CancellationToken ct)
        {
            try
            {
                return _fs.Enumerate(dir, ct).Where(IsInput).Select(e => e.Name).ToHashSet(_fs.NameComparer);
            }
            catch (FsException e) when (e.Error == FsError.NotFound) { return new HashSet<string>(_fs.NameComparer); }
            catch (FsException) { return null; }
        }

        /// <summary>Gilt der Eintrag als Eingang? Keine Ordner, keine Teil- und Zwischendateien, keine versteckten Systemdateien.</summary>
        static bool IsInput(FileEntry e) => !e.IsDir && !(e.IsHidden && e.IsSystem) && !IsHelperName(e.Name);

        /// <summary>Teil- und Zwischendateien von ai.TRI (Kopieren, Umbenennen, Texterkennung) und Hilfsordner von Rückgängig.</summary>
        internal static bool IsHelperName(string name)
            => name.EndsWith(FileCopier.PartSuffix, StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(RenameBatch.TempSuffix, StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(OcrSuffix, StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(UndoJob.TempPrefix, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Fertig geschrieben (Konzept 5.2 Nr. 1): nicht in Benutzung und mindestens 10 s alt. Für jüngere einmal warten, bis die jüngste 10 s
        /// alt ist (höchstens 10 s), dann neu prüfen: unverändert und nicht in Benutzung → fertig, sonst bleibt sie bis zum nächsten Lauf.
        /// </summary>
        async Task<List<Candidate>> SettledAsync(List<Candidate> all, Run run, CancellationToken ct)
        {
            var ready = new List<Candidate>();
            var young = new List<Candidate>();
            DateTime now = _clock.UtcNow;
            foreach (Candidate c in all)
            {
                if (InUse(c, run)) continue;
                if (now - c.ModifiedUtc >= Settle) ready.Add(c);
                else young.Add(c);
            }
            if (young.Count == 0) return ready;

            TimeSpan wait = Settle - (now - young.Max(c => c.ModifiedUtc));
            if (wait > Settle) wait = Settle;   // Änderungszeit in der Zukunft (Uhr eines Netzlaufwerks): höchstens 10 s
            if (wait > TimeSpan.Zero) await _clock.Delay(wait, ct).ConfigureAwait(false);
            foreach (Candidate c in young)
            {
                FileEntry? e;
                try { e = _fs.Stat(c.Path); }
                catch (FsException ex)
                {
                    Wait(run, c, StepInput, ex.Message);
                    continue;
                }
                if (e == null || e.IsDir) continue;   // inzwischen weg (vom Scanner oder von Hand): nichts zu tun
                if (e.Size != c.Size || e.ModifiedUtc != c.ModifiedUtc)
                {
                    Wait(run, c, StepInput, L.T("Die Datei hat sich während der Wartezeit geändert (wird noch geschrieben)."));
                    continue;
                }
                if (InUse(c, run)) continue;
                ready.Add(c);
            }
            ready.Sort(ByName);
            return ready;
        }

        /// <summary>Reihenfolge der Verarbeitung: nach Namen, bei gleichem Namen nach Ordner.</summary>
        static int ByName(Candidate a, Candidate b)
        {
            int c = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            return c != 0 ? c : StringComparer.OrdinalIgnoreCase.Compare(a.Dir, b.Dir);
        }

        /// <summary>In Benutzung (oder nicht zu prüfen) → „wartet“ vermerkt, true.</summary>
        bool InUse(Candidate c, Run run)
        {
            try
            {
                if (!_fs.IsInUse(c.Path)) return false;
                Wait(run, c, StepInput, L.T("Die Datei ist noch in Benutzung (wird noch geschrieben)."));
            }
            catch (FsException e)
            {
                Wait(run, c, StepInput, e.Message);   // kein Zugriff, wird gerade gelöscht …: noch nicht bereit, kein Fehler
            }
            return true;
        }

        // ---------- je Datei ----------

        async Task ProcessAsync(Candidate c, Run run, CancellationToken ct)
        {
            try
            {
                PdfCheck check;
                try
                {
                    check = await _pdf.InspectAsync(c.Path, run.MaxBytes, run.MaxPages, ct).ConfigureAwait(false);
                }
                catch (PdfToolsUnavailableException e)
                {
                    ToolsUnavailable(run, c, StepCheck, e);   // Hilfsprozess startet nicht oder ist unvollständig: wie Unavailable()
                    return;
                }
                catch (FsException e)
                {
                    Wait(run, c, StepCheck, e.Message);   // Datei nicht lesbar: bleibt, kein Versuch gezählt
                    return;
                }
                // was größer ist als die Grenze, wurde nie verarbeitet und wird nicht gelesen
                string? sha = check.Verdict == PdfVerdict.Ok || c.Size <= run.MaxBytes ? await ShaAsync(c.Path, ct).ConfigureAwait(false) : null;
                ProcessedRecord? rec = sha == null ? null : _processed.Find(sha);
                if (rec is { OriginalMoved: true })
                {
                    await RejectAsync(c, run, Duplicate(rec), ct).ConfigureAwait(false);
                    return;
                }
                if (rec != null)
                {
                    // ein abgebrochener Lauf: liegt die Datei schon im Transfer, nur das Original fertig wegräumen
                    string? transferred = await TransferredFileAsync(run, rec, _transfer.Read(), ct).ConfigureAwait(false);
                    if (transferred != null)
                    {
                        await ResumeAsync(c, run, rec, check, transferred, ct).ConfigureAwait(false);
                        return;
                    }
                    if (check.Verdict != PdfVerdict.Ok) _processed.Remove(rec.Sha);
                }
                if (check.Verdict != PdfVerdict.Ok)
                {
                    await RejectAsync(c, run, Reason(check), ct).ConfigureAwait(false);
                    return;
                }
                await TransferAsync(c, run, check, sha!, rec?.FirstUtc, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Wait(run, c, StepFile, e.Message);   // bleibt im Eingang; der nächste Lauf setzt fort
            }
        }

        /// <summary>Texterkennung, Vermerk, Umbenennen in den Transfer, Eintrag, Original wegräumen.</summary>
        async Task TransferAsync(Candidate c, Run run, PdfCheck check, string sha, DateTime? firstUtc, CancellationToken ct)
        {
            string dir = run.TransferDir;
            EnsureDir(dir);
            string part = FreePart(dir, c.Name);
            OcrResult r;
            try
            {
                r = await _pdf.MakeSearchableAsync(c.Path, part, OcrOptionsOf(run.Job), ct).ConfigureAwait(false);
            }
            catch (OcrException e)
            {
                int n = _attempts.Add(sha);
                if (n >= MaxOcrAttempts)
                {
                    await RejectAsync(c, run, L.F("Texterkennung fehlgeschlagen: {0}", e.Message), ct).ConfigureAwait(false);
                    ForgetAttempts(sha);
                }
                else
                {
                    run.OcrFailed++;
                    Log(c.Name, StepOcr, L.T("fehlgeschlagen"), L.F("{0} (Versuch {1} von {2}; die Datei bleibt im Eingang)", e.Message, n, MaxOcrAttempts));
                }
                return;
            }
            catch (PdfToolsUnavailableException e)
            {
                ToolsUnavailable(run, c, StepOcr, e);   // Tesseract/Hilfsprogramm startet nicht, fehlt, Sprachdaten fehlen: kein Versuch gezählt
                return;
            }
            catch (FsException e)
            {
                Wait(run, c, StepOcr, e.Message);   // Lesen/Schreiben scheitert: kein Ziel, kein Versuch gezählt
                return;
            }

            bool renamed = false;
            try
            {
                string tsha = await ShaAsync(part, ct).ConfigureAwait(false);
                WriteText(tsha, r.Text);
                string name = FreeName(dir, c.Name, withReason: false);
                var rec = new ProcessedRecord(sha, firstUtc ?? _clock.UtcNow, c.Name, name, null, false, tsha);
                _processed.Upsert(rec);   // vor dem Umbenennen: ein Absturz danach bringt keine zweite Fassung in den Transfer
                for (int i = 1; ; i++)
                {
                    try
                    {
                        _fs.Rename(part, FsPath.Combine(dir, name), replace: false, durable: true);
                        break;
                    }
                    catch (FsException e) when (e.Error == FsError.AlreadyExists && i < MaxRaces)
                    {
                        // inzwischen belegt (von Hand hineingelegt): der nächste freie Name
                        name = FreeName(dir, c.Name, withReason: false);
                        rec = rec with { TransferName = name };
                        _processed.Upsert(rec);
                    }
                }
                renamed = true;
                string target = FsPath.Combine(dir, name);
                Marks marks = MarksOf(check, r);
                DateTime now = _clock.UtcNow;
                _transfer.Update(list =>
                {
                    list.RemoveAll(e => IsRemovable(e) && SamePath(e.File, target));   // veralteter Eintrag einer Datei, die es nicht mehr gab
                    list.Add(new TransferEntry
                    {
                        File = target, Sha = tsha, SourceSha = sha, OriginalName = c.Name, State = TransferState.New, AddedUtc = now, Marks = marks,
                    });
                });
                run.ToTransfer++;
                Log(c.Name, StepTransfer, L.T("in den Transferordner"), MarksText(marks), c.Name, name, target);
                ForgetAttempts(sha);
                await FinishOriginalAsync(c, run, rec, target, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (!renamed && (e is IOException or UnauthorizedAccessException or OperationCanceledException))
            {
                DeleteOwn(part);   // nur die eigene Teildatei dieses Laufs; das Original liegt unverändert im Eingang
                throw;
            }
        }

        /// <summary>
        /// Abgebrochener Lauf, die Datei liegt schon im Transfer (bzw. ist schon abgelegt): Eintrag sicherstellen (Absturz zwischen Umbenennen
        /// und Eintrag) und das Original wegräumen. <paramref name="transferred"/> leer: abgelegt oder wird gerade abgelegt.
        /// </summary>
        async Task ResumeAsync(Candidate c, Run run, ProcessedRecord rec, PdfCheck check, string transferred, CancellationToken ct)
        {
            Log(c.Name, StepOriginal, L.T("fortgesetzt"), L.T("Ein früherer Lauf wurde abgebrochen, bevor das Original weggeräumt war."));
            if (transferred.Length > 0 && !_transfer.Read().Any(e => IsLive(e) && SamePath(e.File, transferred)))
            {
                string tsha = await ShaAsync(transferred, ct).ConfigureAwait(false);
                DateTime now = _clock.UtcNow;
                Marks marks = ResumedMarks(check);
                _transfer.Update(list =>
                {
                    if (list.Any(e => IsLive(e) && SamePath(e.File, transferred))) return;
                    list.Add(new TransferEntry
                    {
                        File = transferred, Sha = tsha, SourceSha = rec.Sha, OriginalName = rec.OriginalName, State = TransferState.New, AddedUtc = now, Marks = marks,
                    });
                });
            }
            await FinishOriginalAsync(c, run, rec, transferred.Length > 0 ? transferred : null, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Wo liegt die Datei eines (abgebrochenen) Vermerks im Transfer? Pfad der Datei; "" = schon abgelegt bzw. wird gerade abgelegt; null =
        /// nicht im Transfer angekommen. Ohne Eintrag zählt eine Datei unter dem vermerkten Namen nur, wenn sie die vermerkte ist
        /// (<see cref="ProcessedRecord.TransferSha"/>; Minor 12) – ein anderer Beleg gleichen Namens (von Hand hineingelegt, ein bisheriger
        /// Eingang mit gleichem Scannernamen) nie; bei einem älteren Vermerk ohne SHA nur, wenn kein Eintrag sie einem anderen Scan zuschreibt.
        /// Ist ein Ort nicht lesbar: IOException (dann wird nichts entschieden).
        /// </summary>
        async Task<string?> TransferredFileAsync(Run run, ProcessedRecord rec, IReadOnlyList<TransferEntry> entries, CancellationToken ct)
        {
            if (!string.IsNullOrEmpty(rec.FinalPath)) return "";
            foreach (TransferEntry e in entries.Where(e => SameSha(e.SourceSha, rec.Sha)))
            {
                if (e.State is TransferState.Filed or TransferState.Filing) return "";
                if (IsFile(e.File)) return e.File;
            }
            if (rec.TransferName.Length == 0) return null;
            foreach (string dir in TransferDirs(run))
            {
                string f = FsPath.Combine(dir, rec.TransferName);
                if (!IsFile(f)) continue;
                if (rec.TransferSha is { Length: > 0 } tsha)
                {
                    if (SameSha(await ShaAsync(f, ct).ConfigureAwait(false), tsha)) return f;
                }
                else if (!entries.Any(e => SamePath(e.File, f) && e.SourceSha.Length > 0 && !SameSha(e.SourceSha, rec.Sha))) return f;
            }
            return null;
        }

        /// <summary>
        /// Original aus dem Eingang räumen: nach „Originale“ (belegt → „Name (2).ext“); ohne „Originale aufheben“ in den Papierkorb, und wo es
        /// keinen gibt (oder er scheitert), doch nach „Originale“ mit Notiz am Eintrag. Dann <see cref="ProcessedRecord.OriginalMoved"/>.
        /// </summary>
        async Task FinishOriginalAsync(Candidate c, Run run, ProcessedRecord rec, string? transferFile, CancellationToken ct)
        {
            string? note = null;
            bool recycled = false;
            if (!run.Job.KeepOriginals)
            {
                if (_p.Shell.CanRecycle(c.Path))
                {
                    IReadOnlyList<RecycleFailure> failed;
                    try { failed = _p.Shell.Recycle([c.Path]); }
                    catch (FsException e) { failed = [new RecycleFailure(c.Path, e.Error, e.Message)]; }
                    if (failed.Count == 0)
                    {
                        recycled = true;
                        Log(c.Name, StepOriginal, L.T("in den Papierkorb"), "", target: c.Path);
                    }
                    else note = L.F("Das Original kam nicht in den Papierkorb ({0}) und liegt in {1}.", failed[0].Message, run.OriginalsDir);
                }
                else note = L.F("Kein Papierkorb: Das Original liegt in {0}.", run.OriginalsDir);
            }
            if (!recycled)
            {
                EnsureDir(run.OriginalsDir);
                string moved = await MoveAsync(c.Path, run.OriginalsDir, c.Name, withReason: false, ct).ConfigureAwait(false);
                Log(c.Name, StepOriginal, L.T("aufgehoben"), note ?? "", c.Name, FsPath.Name(moved), moved);
                // die Liegezeit zählt ab jetzt (nicht nach der Änderungszeit). Nur vermerkte Originale laufen ab (I1): scheitert der Vermerk
                // (oder stürzt ai.TRI vorher ab), bleibt das Original ohne Ablauf liegen – die sichere Richtung
                try { _since.Mark(moved, _clock.UtcNow); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log(c.Name, StepOriginal, L.T("Liegezeiten nicht gespeichert"), e.Message); }
            }
            _processed.Upsert(rec with { OriginalMoved = true });
            if (note != null && transferFile != null)
            {
                _transfer.Update(list =>
                {
                    foreach (TransferEntry e in list)
                        if (IsLive(e) && SamePath(e.File, transferFile)) e.Note = note;
                });
            }
        }

        /// <summary>In den Fehlerordner (belegt → „Name (2).ext“, auch wenn nur die Begründung belegt ist), daneben &lt;Name&gt;.txt mit dem Grund.</summary>
        async Task RejectAsync(Candidate c, Run run, string reason, CancellationToken ct)
        {
            EnsureDir(run.ErrorDir);
            string target = await MoveAsync(c.Path, run.ErrorDir, c.Name, withReason: true, ct).ConfigureAwait(false);
            run.ToError++;
            Log(c.Name, StepCheck, L.T("in den Fehlerordner"), reason, c.Name, FsPath.Name(target), target);
            try
            {
                WriteReason(target + ReasonSuffix, reason, run.Job.Name);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log(c.Name, StepCheck, L.T("Begründung nicht geschrieben"), e.Message, target: target + ReasonSuffix);
            }
        }

        void WriteReason(string path, string reason, string jobName)
        {
            string nl = Environment.NewLine;
            string text = L.F("Grund: {0}", reason) + nl + L.F("Zeitpunkt: {0}", When(_clock.UtcNow)) + nl + L.F("Job: {0}", jobName) + nl;
            byte[] bytes = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text)];
            using Stream s = _fs.Create(path, overwrite: false);
            s.Write(bytes, 0, bytes.Length);
            if (s is FileStream f) f.Flush(true);
            else s.Flush();
        }

        /// <summary>Grund für den Fehlerordner (Konzept 5.2, wörtlich).</summary>
        static string Reason(PdfCheck check)
        {
            string detail = check.Detail ?? "";
            return check.Verdict switch
            {
                PdfVerdict.NotPdf => L.T("kein PDF"),
                PdfVerdict.Damaged => detail.Length > 0 ? L.F("beschädigt: {0}", detail) : L.T("beschädigt"),
                PdfVerdict.Password => L.T("kennwortgeschützt"),
                PdfVerdict.ActiveContent => detail.Length > 0 ? L.F("enthält aktive Inhalte: {0}", detail) : L.T("enthält aktive Inhalte"),
                PdfVerdict.TooLarge => L.T("zu groß für den Belegeingang"),
                _ => throw new ArgumentOutOfRangeException(nameof(check)),
            };
        }

        string Duplicate(ProcessedRecord rec)
        {
            DateTime local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(rec.FirstUtc, DateTimeKind.Utc), _clock.Zone);
            string name = !string.IsNullOrEmpty(rec.FinalPath) ? FsPath.Name(rec.FinalPath) : rec.TransferName;
            return L.F("bereits verarbeitet am {0} als {1}", Format.Day(local, Culture()), name);
        }

        static Marks MarksOf(PdfCheck check, OcrResult? r)
        {
            Marks m = Marks.None;
            if (r is { RightsRemoved: true }) m |= Marks.RightsRemoved;
            if (check.Signed) m |= Marks.Signed;
            if (r?.BlankPages is { Count: > 0 }) m |= Marks.BlankPages;
            if (check.EInvoiceXml != null) m |= Marks.EInvoice;
            return m;
        }

        /// <summary>
        /// Marken eines fortgesetzten Laufs, ohne Ergebnis der Texterkennung (Minor 4): „Rechteschutz entfernt“ aus der Prüfung abgeleitet –
        /// die Texterkennung schreibt eine PDF mit Rechteschutz immer ohne ihn neu, außer signierte und E-Rechnungen, die Byte für Byte bleiben
        /// (Konzept 5.2 Nr. 4, 5.4). Leere Seiten lassen sich so nicht wiederfinden.
        /// </summary>
        static Marks ResumedMarks(PdfCheck check)
            => MarksOf(check, null) | (check.RightsProtected && !check.Signed && check.EInvoiceXml == null ? Marks.RightsRemoved : Marks.None);

        static string MarksText(Marks m) => m == Marks.None ? "" : m.ToString();

        /// <summary>Fehlversuche vergessen – scheitert das (Sperre), zählt der nächste Fehlversuch eben weiter; der Ablauf hängt nicht daran.</summary>
        void ForgetAttempts(string sha)
        {
            try { _attempts.Remove(sha); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Trace.TraceWarning(@"InboxIntake: Versuche nicht zurückgesetzt: " + e.GetType().Name); }
        }

        static OcrOptions OcrOptionsOf(InboxJob j) => new(j.OcrLanguages, j.OcrDpi, j.OcrRotate, j.OcrSkipText, OcrOptions.DefaultPageTimeout);

        /// <summary>Erkannter Text für Schritt 4: &lt;Job-Ordner&gt;\Text\&lt;SHA&gt;.txt (atomar; gleiche SHA = gleicher Inhalt).</summary>
        void WriteText(string sha, string text)
        {
            string dir = Path.Combine(_jobDir, TextFolder);
            Directory.CreateDirectory(dir);
            JobFiles.WriteAtomic(Path.Combine(dir, sha + @".txt"), text ?? "", overwrite: true);
        }

        // ---------- nach den Dateien ----------

        /// <summary>
        /// Vermerke abgebrochener Läufe (OriginalMoved false), deren Original nicht mehr im Eingang liegt: Datei im Transfer bzw. abgelegt →
        /// abgeschlossen (sonst hielte ein später erneut eingelegter Scan sich für einen abgebrochenen Lauf); sonst kam nie etwas im Transfer an →
        /// Vermerk entfernt (sonst gälte der Scan fälschlich als „bereits verarbeitet“).
        /// </summary>
        async Task SettleRecordsAsync(Run run, HashSet<string> present, CancellationToken ct)
        {
            try
            {
                List<ProcessedRecord> open = _processed.All().Where(r => !r.OriginalMoved && !present.Contains(r.OriginalName)).ToList();
                if (open.Count == 0) return;
                IReadOnlyList<TransferEntry> entries = _transfer.Read();
                foreach (ProcessedRecord r in open)
                {
                    string? transferred;
                    try
                    {
                        transferred = await TransferredFileAsync(run, r, entries, ct).ConfigureAwait(false);
                    }
                    catch (IOException) { continue; }   // nicht zu entscheiden: beim nächsten Lauf
                    if (transferred != null) _processed.Upsert(r with { OriginalMoved = true });
                    else
                    {
                        _processed.Remove(r.Sha);
                        Log(r.OriginalName, StepInput, L.T("Vermerk entfernt"), L.T("Ein früherer Lauf wurde abgebrochen; der Scan ist weder im Eingang noch im Transfer."));
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log("", StepInput, L.T("nicht abgeschlossen"), e.Message);
            }
        }

        /// <summary>
        /// Originale, die länger als <see cref="InboxJob.KeepDays"/> in „Originale“ liegen (<see cref="OriginalsSince"/>, nicht nach ihrer
        /// Änderungszeit), in den Papierkorb; wo es keinen gibt, nur in <see cref="JobStatus.OriginalsToDelete"/> vormerken – ein Lauf löscht
        /// nie endgültig. Ablaufen kann nur, was vermerkt ist – was der Eingang selbst dorthin gebracht hat (bzw. „Verschieben“ des Ordners im
        /// Job-Fenster mitgenommen hat, I1). Eine Datei ohne Vermerk (lag schon da, von Hand hineingelegt, Vermerk verloren) bleibt, wo sie ist,
        /// und wird auch nicht vermerkt. Vermerke zu Dateien, die es nicht mehr gibt, entfallen. Ein leerer bisheriger Originale-Ordner wird
        /// vergessen. Sind die Liegezeiten nicht lesbar, läuft nichts ab.
        /// </summary>
        void ExpireOriginals(Run run, CancellationToken ct)
        {
            DateTime now = _clock.UtcNow;
            DateTime cutoff = now - TimeSpan.FromDays(Math.Max(0, run.Job.KeepDays));
            Dictionary<string, DateTime> since;
            try
            {
                since = _since.Read();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log("", StepOriginals, L.T("nicht lesbar"), e.Message);
                return;
            }
            var queue = new List<string>();
            var scanned = new List<(string Dir, HashSet<string> Names)>();
            foreach (string dir in OriginalsDirs(run))
            {
                List<FileEntry> files;
                try
                {
                    files = _fs.Enumerate(dir, ct).Where(e => !e.IsDir && !IsHelperName(e.Name)).ToList();
                }
                catch (FsException e)
                {
                    if (e.Error == FsError.NotFound)
                    {
                        scanned.Add((dir, new HashSet<string>(_fs.NameComparer)));
                        if (run.Job.Legacy.Originals is { } gone && SamePath(gone, dir)) Forget(() => run.Job.Legacy.Originals = null, dir);
                    }
                    else Log("", StepOriginals, L.T("nicht lesbar"), e.Message, target: dir);
                    continue;
                }
                var names = files.Select(f => f.Name).ToHashSet(_fs.NameComparer);
                var old = new List<string>();
                foreach (FileEntry f in files)
                {
                    // ohne Vermerk: nicht vom Eingang hierher gebracht (oder Vermerk verloren) – bleibt und läuft nie ab (I1)
                    string path = FsPath.Combine(dir, f.Name);
                    if (since.TryGetValue(path, out DateTime entered) && entered < cutoff) old.Add(path);
                }
                List<string> bin = old.Where(f => _p.Shell.CanRecycle(f)).ToList();
                if (bin.Count > 0)
                {
                    IReadOnlyList<RecycleFailure> failed;
                    try { failed = _p.Shell.Recycle(bin); }
                    catch (FsException e) { failed = bin.Select(f => new RecycleFailure(f, e.Error, e.Message)).ToList(); }
                    foreach (string f in bin)
                    {
                        RecycleFailure? fail = failed.FirstOrDefault(x => SamePath(x.Path, f));
                        if (fail == null) names.Remove(FsPath.Name(f));
                        Log(FsPath.Name(f), StepOriginals, fail == null ? L.T("in den Papierkorb") : L.T("nicht in den Papierkorb"),
                            fail?.Message ?? ExpiredOriginals.OlderThan(run.Job.KeepDays), target: f);
                    }
                }
                queue.AddRange(old.Where(f => !bin.Contains(f, StringComparer.Ordinal)));
                scanned.Add((dir, names));
                if (run.Job.Legacy.Originals is { } legacy && SamePath(legacy, dir) && names.Count == 0)
                    Forget(() => run.Job.Legacy.Originals = null, dir);
            }

            bool Gone(string p) => scanned.Any(s => FsPath.Parent(p) is { } d && SamePath(d, s.Dir) && !s.Names.Contains(FsPath.Name(p)));
            try
            {
                // Liegezeiten fortschreiben: verschwundene (Papierkorb, von Hand entfernt) vergessen
                if (since.Keys.Any(Gone))
                {
                    _since.Update(d =>
                    {
                        bool changed = false;
                        foreach (string p in d.Keys.Where(Gone).ToList()) changed |= d.Remove(p);
                        return changed;
                    });
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log("", StepOriginals, L.T("Liegezeiten nicht gespeichert"), e.Message);
            }

            try
            {
                JobStatus status = JobStatus.Load(_jobDir);
                bool Known(List<string> list, string p) => list.Any(x => SamePath(x, p));
                if (!status.OriginalsToDelete.Any(Gone) && queue.All(p => Known(status.OriginalsToDelete, p))) return;
                JobStatus.Update(_jobDir, s =>
                {
                    s.OriginalsToDelete.RemoveAll(Gone);
                    foreach (string p in queue)
                    {
                        if (Known(s.OriginalsToDelete, p)) continue;
                        s.OriginalsToDelete.Add(p);
                        Log(FsPath.Name(p), StepOriginals, L.T("vorgemerkt"), L.T("Kein Papierkorb: wird erst nach Rückfrage im Fenster gelöscht."), target: p);
                    }
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log("", StepOriginals, L.T("nicht vorgemerkt"), e.Message);
            }
        }

        /// <summary>
        /// Abgleich des Transferordners (und eines bisherigen) mit <see cref="TransferStore"/>: nur PDFs direkt darin, ohne Teildateien und
        /// Unterordner. Datei ohne Eintrag oder mit anderer SHA (von Hand hineingelegt, umbenannt oder ersetzt) → neuer Eintrag
        /// <see cref="TransferState.New"/>; Eintrag ohne Datei → entfernt (außer <see cref="TransferState.Filed"/> und
        /// <see cref="TransferState.Filing"/>, das gerade ein anderer Prozess ablegt). Ist ein Ordner nicht lesbar, bleiben seine Einträge.
        /// <para>Rückkehr nach Rückgängig (Konzept 5.8): Hat eine Datei ohne passenden Eintrag die SHA eines abgelegten Eintrags
        /// (<see cref="TransferState.Filed"/>), kam die Ablage zurück – der Eintrag wird wieder <see cref="TransferState.Proposed"/> mit dem
        /// alten Vorschlag (ohne Vorschlag <see cref="TransferState.New"/>), aber nie mehr „sicher“ (<see cref="Proposal.Safe"/> false, Marke
        /// <see cref="Marks.Returned"/> – sie bleibt auch über einen neuen Vorschlag –, Notiz „zurückgeholt – bitte prüfen“: kein automatisches
        /// Ablegen, nicht vorbelegt), das Ziel gilt nicht mehr (<see cref="TransferEntry.FiledPath"/>,
        /// <see cref="ProcessedRecord.FinalPath"/>), das Gelernte zu dieser SHA wird entfernt (<see cref="LearnedStore.Remove"/>); ein mit der
        /// Ablage übernommener Absender bleibt in der Liste.</para>
        /// Geändert wird unter der Sperre auf dem frisch gelesenen Stand: was ein anderer Prozess inzwischen geändert hat, bleibt.
        /// </summary>
        async Task ReconcileAsync(Run run, CancellationToken ct)
        {
            var scanned = new List<string>();
            var files = new List<(string Path, FileEntry Entry)>();
            List<string> dirs = TransferDirs(run);
            foreach (string dir in dirs)
            {
                try
                {
                    List<FileEntry> list = _fs.Enumerate(dir, ct).Where(e => !e.IsDir && IsPdfName(e.Name) && !IsHelperName(e.Name)).ToList();
                    files.AddRange(list.Select(e => (FsPath.Combine(dir, e.Name), e)));
                    scanned.Add(dir);
                }
                catch (FsException e) when (e.Error == FsError.NotFound) { scanned.Add(dir); }   // (noch) nicht angelegt: keine Dateien
                catch (FsException e) { Log("", StepReconcile, L.T("nicht lesbar"), e.Message, target: dir); }
            }

            IReadOnlyList<TransferEntry> entries = _transfer.Read();
            DateTime now = _clock.UtcNow;
            var adds = new List<TransferEntry>();
            var drops = new List<TransferEntry>();
            var returns = new List<(TransferEntry Filed, string Path)>();
            var listed = new HashSet<string>(files.Select(f => f.Path), _fs.NameComparer);
            foreach ((string path, FileEntry e) in files)
            {
                ct.ThrowIfCancellationRequested();
                List<TransferEntry> live = entries.Where(x => IsLive(x) && SamePath(x.File, path)).ToList();
                // ein Cloud-Platzhalter mit Eintrag wird nicht heruntergeladen; was gerade abgelegt wird, bleibt, wie es ist
                if (live.Count > 0 && (e.IsCloudPlaceholder || live.Any(x => x.State == TransferState.Filing))) continue;
                string sha;
                try { sha = await ShaAsync(path, ct).ConfigureAwait(false); }
                catch (IOException) { continue; }   // gerade weg oder nicht lesbar: beim nächsten Lauf
                if (live.Any(x => SameSha(x.Sha, sha))) continue;
                drops.AddRange(live);   // anderer Inhalt: der alte Eintrag samt Vorschlag gilt nicht mehr
                // zurück aus dem Archiv (Rückgängig): der abgelegte Eintrag gilt wieder, mit seinem Vorschlag
                TransferEntry? filed = entries.LastOrDefault(x => x.State == TransferState.Filed && SameSha(x.Sha, sha)
                    && !returns.Any(r => ReferenceEquals(r.Filed, x)));
                if (filed != null)
                {
                    returns.Add((filed, path));   // vermerkt (und protokolliert) unten unter der Sperre
                    continue;
                }
                adds.Add(new TransferEntry { File = path, Sha = sha, OriginalName = e.Name, State = TransferState.New, AddedUtc = now });
                Log(e.Name, StepReconcile, L.T("neu im Transferordner"), live.Count > 0 ? L.T("Inhalt geändert") : "", target: path);
            }
            foreach (TransferEntry x in entries)
            {
                if (!IsRemovable(x) || listed.Contains(x.File)) continue;
                string? parent = FsPath.Parent(x.File);
                if (parent != null && scanned.Any(s => SamePath(s, parent))) drops.Add(x);
                else if (parent != null && dirs.Any(d => SamePath(d, parent))) continue;   // eingestellter Ordner, aber nicht lesbar: Eintrag bleibt
                else
                {
                    // Ordner, der nicht (mehr) eingestellt ist: nur entfernen, wenn die Datei sicher fehlt
                    try { if (_fs.Stat(x.File) == null) drops.Add(x); }
                    catch (FsException) { }
                }
            }
            foreach (TransferEntry x in drops)
                Log(FsPath.Name(x.File), StepReconcile, L.T("Eintrag entfernt"), L.T("Die Datei ist nicht mehr im Transferordner."), target: x.File);

            int legacyLeft = -1;
            string? legacy = run.Job.Legacy.Transfer;
            var returned = new List<(TransferEntry Entry, string? Was)>();
            if (adds.Count > 0 || drops.Count > 0 || returns.Count > 0)
            {
                _transfer.Update(list =>
                {
                    returned.Clear();
                    list.RemoveAll(x => IsRemovable(x) && drops.Any(d => SamePath(d.File, x.File) && SameSha(d.Sha, x.Sha) && d.AddedUtc == x.AddedUtc));
                    foreach (TransferEntry a in adds)
                        if (!list.Any(x => IsLive(x) && SamePath(x.File, a.File) && SameSha(x.Sha, a.Sha))) list.Add(a);
                    foreach ((TransferEntry f, string path) in returns)
                    {
                        // auf dem frisch gelesenen Stand: noch abgelegt (kein anderer Prozess war schneller)? Und liegt die Datei unter der Sperre
                        // noch im Transfer? Ein Ablegen setzt „Filed“ erst, wenn die Datei weg ist – so wird ein eben abgelegter Beleg, der beim
                        // Auflisten noch da war, nicht für zurückgekehrt gehalten.
                        TransferEntry? x = list.FirstOrDefault(y => y.State == TransferState.Filed && SameSha(y.Sha, f.Sha) && SamePath(y.File, f.File)
                            && y.AddedUtc == f.AddedUtc);
                        if (x == null || list.Any(y => IsLive(y) && SamePath(y.File, path) && SameSha(y.Sha, x.Sha)) || !IsFileQuietly(path)) continue;
                        returned.Add((x, x.FiledPath));
                        x.State = x.Proposal != null ? TransferState.Proposed : TransferState.New;
                        x.File = path;
                        x.FiledPath = null;
                        // vom Nutzer zurückgeholt: nie wieder von selbst abgelegt, nicht vorbelegt – erst nach einem Blick darauf
                        if (x.Proposal != null) x.Proposal.Safe = false;
                        x.Marks |= Marks.Returned;   // auch ein späterer neuer Vorschlag (Lauf, „Neu vorschlagen“) ist nie „sicher“
                        x.Note = L.T("zurückgeholt – bitte prüfen");
                    }
                    if (legacy != null) legacyLeft = list.Count(x => IsLive(x) && InDir(x.File, legacy));
                });
            }
            else if (legacy != null) legacyLeft = entries.Count(x => IsLive(x) && InDir(x.File, legacy));
            foreach ((TransferEntry x, string? was) in returned)
            {
                Log(FsPath.Name(x.File), StepReconcile, L.T("zurück aus dem Archiv"), L.T("Die Ablage wurde rückgängig gemacht; der Vorschlag gilt wieder."),
                    was is { Length: > 0 } ? FsPath.Name(was) : "", FsPath.Name(x.File), x.File);
                Unfiled(x);
            }

            // bisheriger Transferordner ohne PDFs und ohne offene Einträge: vergessen
            if (legacy != null && scanned.Any(s => SamePath(s, legacy)) && legacyLeft == 0 && !files.Any(f => InDir(f.Path, legacy)))
                Forget(() => run.Job.Legacy.Transfer = null, legacy);

            // bisheriger Fehlerordner ohne Dateien: vergessen
            if (run.Job.Legacy.Error is { } legacyError && IsEmptyDir(legacyError, ct))
                Forget(() => run.Job.Legacy.Error = null, legacyError);
        }

        /// <summary>
        /// Nach der Rückkehr eines abgelegten Belegs: Gelerntes zu seiner SHA entfernen und das Ziel im Vermerk des Scans leeren. Scheitert das
        /// (Sperre), steht es im Protokoll – der Eintrag ist trotzdem wieder in der Vorschlagsliste.
        /// </summary>
        void Unfiled(TransferEntry x)
        {
            try
            {
                _learned.Remove(x.Sha);
                if (x.SourceSha.Length > 0) _processed.Change(x.SourceSha, r => r with { FinalPath = null });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log(FsPath.Name(x.File), StepReconcile, L.T("Gelerntes nicht entfernt"), e.Message, target: x.File);
            }
        }

        static bool IsPdfName(string name) => name.EndsWith(@".pdf", StringComparison.OrdinalIgnoreCase);

        bool IsEmptyDir(string dir, CancellationToken ct)
        {
            try { return !_fs.Enumerate(dir, ct).Any(e => !e.IsDir); }
            catch (FsException e) { return e.Error == FsError.NotFound; }
        }

        void Forget(Action clear, string dir)
        {
            clear();
            Log("", StepFolder, L.T("bisheriger Ordner leer – entfällt"), "", target: dir);
        }

        List<string> TransferDirs(Run run)
            => run.Job.Legacy.Transfer is { Length: > 0 } t && !SamePath(t, run.TransferDir) ? [run.TransferDir, t] : [run.TransferDir];

        List<string> OriginalsDirs(Run run)
            => run.Job.Legacy.Originals is { Length: > 0 } o && !SamePath(o, run.OriginalsDir) ? [run.OriginalsDir, o] : [run.OriginalsDir];

        /// <summary>Ein Eintrag, der für eine Datei im Transfer steht (alles außer abgelegt).</summary>
        static bool IsLive(TransferEntry e) => e.State != TransferState.Filed;

        /// <summary>Darf der Abgleich ihn entfernen, wenn die Datei fehlt? Nicht, was abgelegt ist oder gerade abgelegt wird.</summary>
        static bool IsRemovable(TransferEntry e) => e.State is not (TransferState.Filed or TransferState.Filing);

        // ---------- Dateien ----------

        /// <summary>
        /// Verschiebt ohne Ersetzen nach <paramref name="dir"/> unter dem ersten freien Namen (<see cref="FreeName"/>); entsteht der Name
        /// inzwischen, der nächste. Über <see cref="VerifiedMove"/>: gleiches Laufwerk umbenennen, sonst kopieren, prüfen, Quelle löschen.
        /// Bleiben dabei beide Exemplare (<see cref="BothCopiesKeptException"/>), steht das im Protokoll. Gibt den neuen Pfad zurück.
        /// </summary>
        async Task<string> MoveAsync(string from, string dir, string name, bool withReason, CancellationToken ct)
        {
            for (int i = 1; ; i++)
            {
                string to = FsPath.Combine(dir, FreeName(dir, name, withReason));
                try
                {
                    await VerifiedMove.MoveAsync(_fs, from, to, _copyId, ct).ConfigureAwait(false);
                    return to;
                }
                catch (BothCopiesKeptException e)
                {
                    Log(FsPath.Name(from), StepFile, L.T("beide Exemplare bleiben"), e.Message, target: e.Copy);
                    throw;
                }
                catch (FsException e) when (e.Error == FsError.AlreadyExists && i < MaxRaces) { }
            }
        }

        Task<string> ShaAsync(string path, CancellationToken ct) => VerifiedMove.ShaAsync(_fs, path, ct);

        /// <summary>Erster freier Name „Name.ext“, „Name (2).ext“ … in <paramref name="dir"/>; mit <paramref name="withReason"/> muss auch „&lt;Name&gt;.txt“ frei sein.</summary>
        string FreeName(string dir, string name, bool withReason)
        {
            foreach (string candidate in Names(name))
            {
                if (_fs.Stat(FsPath.Combine(dir, candidate)) != null) continue;
                if (withReason && _fs.Stat(FsPath.Combine(dir, candidate + ReasonSuffix)) != null) continue;
                return candidate;
            }
            throw new FsException(FsError.AlreadyExists, FsPath.Combine(dir, name), L.T("Am Ziel existiert bereits ein Element mit diesem Namen"));
        }

        static IEnumerable<string> Names(string name)
        {
            yield return name;
            string stem = name, ext = "";
            int dot = name.LastIndexOf('.');
            if (dot > 0)
            {
                stem = name.Substring(0, dot);
                ext = name.Substring(dot);
            }
            for (int i = 2; i < MaxNames; i++) yield return stem + " (" + i.ToString(CultureInfo.InvariantCulture) + ")" + ext;
        }

        /// <summary>Teildatei der Texterkennung „.&lt;Name&gt;.aitri-ocr“, ab der zweiten „.&lt;Name&gt;-2.aitri-ocr“ … – eine vorhandene wird nie überschrieben.</summary>
        string FreePart(string dir, string name)
        {
            for (int n = 1; n <= MaxNames; n++)
            {
                string p = FsPath.Combine(dir, "." + name + (n == 1 ? "" : "-" + n.ToString(CultureInfo.InvariantCulture)) + OcrSuffix);
                if (_fs.Stat(p) == null) return p;
            }
            throw new FsException(FsError.AlreadyExists, FsPath.Combine(dir, name), L.T("Am Ziel existiert bereits ein Element mit diesem Namen"));
        }

        /// <summary>Legt einen Ordner an, wenn er fehlt (eine Ebene: Transfer, Fehler, Originale „werden bei Bedarf angelegt“).</summary>
        void EnsureDir(string dir)
        {
            FileEntry? e = _fs.Stat(dir);
            if (e != null)
            {
                if (!e.IsDir) throw new FsException(FsError.AlreadyExists, dir, L.F("{0} ist kein Ordner.", dir));
                return;
            }
            try
            {
                _fs.CreateDirectory(dir);
                Log("", StepFolder, L.T("angelegt"), "", target: dir);
            }
            catch (FsException ex) when (ex.Error == FsError.AlreadyExists && _fs.Stat(dir) is { IsDir: true }) { }
        }

        bool IsFile(string path) => _fs.Stat(path) is { IsDir: false };

        /// <summary>Wie <see cref="IsFile"/>; nicht lesbar zählt als nicht da (unter einer Sperre: nichts entscheiden, was sich nicht prüfen ließ).</summary>
        bool IsFileQuietly(string path)
        {
            try { return IsFile(path); }
            catch (FsException) { return false; }
        }

        /// <summary>Löscht eine Datei, die dieser Lauf selbst angelegt hat; scheitert es, bleibt sie (unschädlich, wird nie als Eingang gelesen).</summary>
        void DeleteOwn(string path)
        {
            try { _fs.DeleteFile(path); }
            catch (FsException e) { Trace.TraceWarning(@"InboxIntake: eigene Datei nicht gelöscht: " + e.Error); }
        }

        bool SamePath(string a, string b) => _fs.NameComparer.Equals(FsPath.Normalize(a), FsPath.Normalize(b));

        bool InDir(string file, string dir) => FsPath.Parent(file) is { } p && SamePath(p, dir);

        static bool SameSha(string a, string b) => a.Length > 0 && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // ---------- Protokoll ----------

        static string StepInput => L.T("Eingang");
        static string StepCheck => L.T("Prüfung");
        static string StepOcr => L.T("Texterkennung");
        static string StepTransfer => L.T("Transfer");
        static string StepOriginal => L.T("Original");
        static string StepOriginals => L.T("Originale");
        static string StepReconcile => L.T("Abgleich");
        static string StepFolder => L.T("Ordner");
        static string StepFile => L.T("Datei");

        void Wait(Run run, Candidate c, string step, string reason)
        {
            run.Waiting++;
            Log(c.Name, step, L.T("wartet"), reason, target: c.Path);
        }

        /// <summary>Die Werkzeuge sind nicht verfügbar: die Datei wartet, und der Lauf versucht keine weitere (Ergebnis nennt den Grund).</summary>
        void ToolsUnavailable(Run run, Candidate c, string step, PdfToolsUnavailableException e)
        {
            run.Unavailable = e.Message;
            Wait(run, c, step, e.Message);
        }

        void Log(string file, string step, string result, string reason, string oldName = "", string newName = "", string target = "")
        {
            try { _log.Add(file, step, result, reason, oldName, newName, target); }
            catch (IOException e) { Trace.TraceWarning(@"InboxIntake: Protokollzeile nicht geschrieben: " + e.GetType().Name); }
        }

        /// <summary>Zeitpunkt in der Zeitzone der Uhr: „10.12.2026 14:02“ (de) bzw. „2026-12-10 14:02“.</summary>
        string When(DateTime utc)
            => Format.Date(DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), _clock.Zone), DateTimeKind.Local), Culture());

        /// <summary>Kultur für Datumsangaben: die des Systems, wenn sie zur Sprache des Programms passt, sonst die der Sprache.</summary>
        static CultureInfo Culture()
        {
            CultureInfo c = CultureInfo.CurrentCulture;
            if (c.TwoLetterISOLanguageName == L.Current) return c;
            try { return CultureInfo.GetCultureInfo(L.Current); }
            catch (CultureNotFoundException) { return CultureInfo.InvariantCulture; }
        }
    }
}
