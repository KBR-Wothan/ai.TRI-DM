using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Ein Lauf des Belegeingangs (Konzept 5.1, 5.7–5.9) – der Kern ohne Oberfläche und ohne Prozesswahl:
    /// <list type="number">
    /// <item>Einstellungen zu Beginn kopieren (Änderungen gelten ab dem nächsten Lauf). Selbsttest (<see cref="JobStore.CanSave"/> false):
    /// kein Lauf, nichts geschrieben (<see cref="RunOutcome.Failed"/>). Falsche Art oder fehlende Pflichtangaben: <see cref="RunOutcome.InvalidJob"/>.
    /// Laufsperre belegt (<see cref="RunLock"/>): <see cref="RunOutcome.Busy"/>. Sonst ein Protokoll (<see cref="RunLog"/>) für den Lauf.</item>
    /// <item>Archivbestand (Konzept 5.3): benutzt wird der zuletzt fertige Stand (gibt es noch keinen oder gehört er zu einer anderen Wurzel,
    /// wird vor dem Benennen einmal eingelesen). Neu eingelesen wird nur nach Arbeit (I4): wenn der Lauf etwas abgelegt hat, oder wenn er
    /// benannt hat – auf einem Netzlaufwerk (dort der ganze Baum) dann höchstens stündlich. Ein Lauf ohne etwas zu benennen oder abzulegen
    /// liest das Archiv nie und wartet auf keinen Durchlauf.</item>
    /// <item>Schritt 2–3: <see cref="InboxIntake"/>. Geleerte bisherige Ordner (<see cref="InboxJob.Legacy"/>) werden in der gespeicherten Job-Datei
    /// vergessen – nur das, auf ihrem jetzigen Stand (<see cref="JobStore.Update"/>). Widersprechen sich die Ordner, endet der Lauf
    /// (<see cref="RunOutcome.Failed"/> mit dem Grund).</item>
    /// <item>Vorschläge mit anderer Fassung der Einstellungen (<see cref="InboxJob.SettingsVersion"/>) bekommen <see cref="Marks.OldSettings"/> und
    /// sind nie mehr sicher.</item>
    /// <item>Schritt 4 für Einträge <see cref="TransferState.New"/>: entfällt (<see cref="RunOutcome.KiSkipped"/>, die Dateien warten im Transfer) ohne
    /// KI-Anbieter, ohne Zustimmung (Vorautorisierung des Jobs für das Senden, Zustimmung des Jobs im Tor), bei erreichtem Monatslimit, bei
    /// beschädigter Verbrauchsdatei oder unerreichbarem Archiv. Sonst je Dokument eine Anfrage, nacheinander (<see cref="ProposeAsync"/>).</item>
    /// <item>Schritt 5 nur mit <see cref="FilingMode.AutoSafe"/> und einer Vorautorisierung mit <see cref="JobPreauth.AutoChanges"/>: alle sicheren
    /// Vorschläge der jetzigen Fassung ohne neuen Ordner über <see cref="Filer"/> (ohne Lernen), eine Rückgängig-Aktion je Lauf. Ist ein Name
    /// am Ziel inzwischen belegt, kommt der Beleg zurück in die Vorschlagsliste (nicht mehr sicher), nie „ (2)“.</item>
    /// <item>Erkannter Text ohne Eintrag in der Vorschlagsliste wird gelöscht.</item>
    /// <item>Abschluss: Protokollzeile „Lauf“ mit Zusammenfassung, Tokens und Kosten; <see cref="JobStatus"/> – war der Eingang nicht
    /// erreichbar, ohne den Zeitpunkt des Laufs (zählt nicht als Termin, <see cref="RunResult.InputUnreachable"/>).</item>
    /// </list>
    /// Fehlertexte von KI-Anbietern gehen nur über <see cref="KiSafeMessage.For"/> in Notizen und Protokoll. Alle Datei- und KI-Zugriffe auf
    /// einem Hintergrund-Thread.
    /// </summary>
    public sealed class InboxRunner : IJobRunner
    {
        /// <summary>
        /// So viele bezahlte Antworten der KI ohne brauchbaren Vorschlag (Ablehnung, unbrauchbare Antwort) bekommt ein Eintrag; danach fragt ein
        /// Lauf nicht mehr von selbst (R30) – benennen von Hand oder „Neu vorschlagen“ (ein Vorschlag setzt die Zahl zurück).
        /// </summary>
        public const int MaxKiAttempts = 3;

        /// <summary>Seitenbilder für die KI: 150 dpi, längste Seite höchstens 1.600 Bildpunkte (je Bild höchstens 3,5 MiB: <see cref="IPdfTools"/>).</summary>
        const int ImageDpi = 150, ImageMaxSide = 1600;

        /// <summary>Weniger Zeichen auf den gelesenen Seiten: keine Textebene (wie <see cref="DocumentContent.TextLayerMissing"/>).</summary>
        const int MinTextChars = 50;

        const char PageBreak = '\f';
        const string TextSuffix = @".txt", ReasonSuffix = @".txt";

        /// <summary>Marken, die ein neuer Vorschlag nicht ersetzt: die der Eingangsprüfung und „zurückgeholt“.</summary>
        internal const Marks KeptMarks = Marks.RightsRemoved | Marks.Signed | Marks.BlankPages | Marks.EInvoice | Marks.Returned;

        /// <summary>Mit einer dieser Marken ist ein Vorschlag nie sicher.</summary>
        const Marks NeverSafe = Marks.OldSettings | Marks.Returned;

        /// <summary>Mit einer dieser Marken wird nie automatisch abgelegt.</summary>
        const Marks NeverAuto = NeverSafe | Marks.Invalid | Marks.NewFolder | Marks.NewSender | Marks.AlreadyInArchive;

        readonly IPlatform _p;
        readonly IFileSystem _fs;
        readonly IPdfTools _pdf;
        readonly IDocumentReader _docs;
        readonly KiService? _ki;
        readonly KiSettings _kiSettings;
        readonly UndoJournal _undo;
        readonly JobStore _store;
        readonly IClock _clock;

        /// <param name="docs">Text der Dokumente, für die es keinen erkannten Text gibt (in der App der isolierte Leser).</param>
        /// <param name="ki">Der KI-Dienst; null = kein KI-Anbieter (Schritt 4 entfällt).</param>
        /// <param name="kiSettings">KI-Einstellungen, wenn es keinen Dienst gibt; mit Dienst gelten dessen <see cref="KiService.Settings"/>.</param>
        /// <param name="undo">Rückgängig-Verlauf für das automatische Ablegen.</param>
        /// <param name="store">Die Jobs: Ordner des Jobs, Selbsttest (<see cref="JobStore.CanSave"/>), Speichern geleerter bisheriger Ordner.</param>
        public InboxRunner(IPlatform p, IPdfTools pdf, IDocumentReader docs, KiService? ki, KiSettings kiSettings, UndoJournal undo, JobStore store, IClock clock)
        {
            ArgumentNullException.ThrowIfNull(p);
            ArgumentNullException.ThrowIfNull(pdf);
            ArgumentNullException.ThrowIfNull(docs);
            ArgumentNullException.ThrowIfNull(kiSettings);
            ArgumentNullException.ThrowIfNull(undo);
            ArgumentNullException.ThrowIfNull(store);
            ArgumentNullException.ThrowIfNull(clock);
            _p = p;
            _fs = p.Fs;
            _pdf = pdf;
            _docs = docs;
            _ki = ki;
            _kiSettings = kiSettings;
            _undo = undo;
            _store = store;
            _clock = clock;
        }

        /// <summary>Die Art „belegeingang“, wie in der Job-Datei.</summary>
        public string Kind => @"belegeingang";

        // ---------- der Lauf ----------

        /// <summary>
        /// Arbeitet den Job einmal ab (siehe Klasse). Die Einstellungen werden sofort kopiert: was danach an <paramref name="job"/> oder an der
        /// Job-Datei geändert wird, gilt erst beim nächsten Lauf. Abbruch: <see cref="OperationCanceledException"/> (was erledigt ist, bleibt; das
        /// Protokoll sagt es; der Zustand bleibt der des letzten ganzen Laufs) – außer während des Auffrischens des Archivbestands am Ende (N2):
        /// dann endet nur das Einlesen, und der Lauf schließt mit Ergebnis, Zustand und Meldung ab. Jeder andere Fehler wird zu
        /// <see cref="RunOutcome.Failed"/>.
        /// </summary>
        public Task<RunResult> RunAsync(JobDefinition job, RunReason reason, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(job);
            if (job is not InboxJob inbox)
                return Task.FromResult(NotRun(RunOutcome.InvalidJob, L.F("„{0}“ ist kein Job des Belegeingangs.", job.Name ?? "")));
            if (!_store.CanSave) return Task.FromResult(NotRun(RunOutcome.Failed, SelfTestText));
            InboxJob settings = Copy(inbox);   // zu Beginn kopiert: Änderungen gelten ab dem nächsten Lauf
            if (Invalid(settings) is { } why) return Task.FromResult(NotRun(RunOutcome.InvalidJob, why));
            return Task.Run(() => RunCoreAsync(settings, reason, ct), ct);
        }

        static string SelfTestText => L.T("Die Einstellungen werden nur gelesen (Selbsttest) – kein Lauf, nichts geschrieben.");

        static RunResult NotRun(RunOutcome o, string summary) => new(o, 0, 0, 0, 0, 0, 0, 0, 0m, summary, null);

        /// <summary>Warum der Job so nicht laufen kann (Name, Eingang, Archivwurzel als vollständige Pfade), sonst null.</summary>
        string? Invalid(InboxJob j)
        {
            try
            {
                _store.DirOf(j.Name);
            }
            catch (ArgumentException e)
            {
                return e.Message;
            }
            if (string.IsNullOrWhiteSpace(j.InputDir) || !FsPath.IsFullyQualified(j.InputDir.Trim()))
                return L.F("Der Job „{0}“ hat keinen gültigen Eingangsordner.", j.Name);
            if (string.IsNullOrWhiteSpace(j.ArchiveRoot) || !FsPath.IsFullyQualified(j.ArchiveRoot.Trim()))
                return L.F("Der Job „{0}“ hat keinen gültigen Ablageordner.", j.Name);
            return null;
        }

        /// <summary>Was ein Lauf mitzählt.</summary>
        sealed class Run(InboxJob job, string jobDir, RunLog log, DateTime startUtc)
        {
            public readonly InboxJob Job = job;
            public readonly string JobDir = jobDir;
            public readonly RunLog Log = log;
            public readonly DateTime StartUtc = startUtc;
            public readonly Usage Usage = new();
            public IntakeResult? Intake;
            public string? IntakeFailed, Aborted, Skip, Stop;
            public int Proposed, AutoFiled, Errors;
        }

        async Task<RunResult> RunCoreAsync(InboxJob j, RunReason reason, CancellationToken ct)
        {
            string jobDir = _store.DirOf(j.Name);
            IDisposable? runLock;
            RunLog log;
            DateTime start = _clock.UtcNow;
            try
            {
                runLock = RunLock.TryAcquire(jobDir);
                if (runLock == null) return NotRun(RunOutcome.Busy, L.F("Der Job „{0}“ läuft gerade – dieser Lauf entfällt.", j.Name));
                try
                {
                    log = new RunLog(jobDir, Local(start));
                }
                catch
                {
                    runLock.Dispose();
                    throw;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return NotRun(RunOutcome.Failed, L.F("Der Lauf ließ sich nicht beginnen: {0}", e.Message));
            }

            using (runLock)
            using (log)
            {
                var run = new Run(j, jobDir, log, start);
                Log(log, "", StepRun, L.T("gestartet"), ReasonText(reason));
                try
                {
                    return await RunStepsAsync(run, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    Log(log, "", StepRun, L.T("abgebrochen"), L.T("Was erledigt ist, bleibt; der nächste Lauf setzt fort."));
                    throw;
                }
                catch (Exception e)
                {
                    // bewusst jede Ausnahme: ein Lauf ohne Fenster darf seinen Prozess nie beenden; ins Protokoll nur, was sicher ist
                    Trace.TraceError(@"InboxRunner: " + e.GetType().Name);
                    string summary = L.F("Lauf gescheitert: {0}", KiSafeMessage.For(e, null));
                    return Finish(run, RunOutcome.Failed, summary);
                }
            }
        }

        /// <summary>Die Schritte des Laufs.</summary>
        async Task<RunResult> RunStepsAsync(Run run, CancellationToken ct)
        {
            InboxJob j = run.Job;
            KiSettings ks = _ki?.Settings ?? _kiSettings;   // Momentaufnahme für den ganzen Lauf
            string version = j.SettingsVersion(ks);

            // Archiv (Konzept 5.3, I4): benutzt wird der zuletzt fertige Stand; neu eingelesen wird nur, wenn der Lauf etwas benennt oder ablegt
            // (siehe RefreshIndexAsync) – ein Lauf ohne Arbeit wartet auf keinen Durchlauf des Baums
            ArchiveIndex? index = LoadIndex(j, run.JobDir);
            bool walked = false, named = false;

            // Schritt 2–3
            LegacyDirs before = CopyLegacy(j.Legacy);
            try
            {
                run.Intake = await new InboxIntake(_p, _pdf, _clock, run.JobDir, run.Log).RunAsync(j, ct).ConfigureAwait(false);
            }
            catch (FsException e)
            {
                run.IntakeFailed = e.Message;   // z. B. Eingang nicht lesbar: was schon im Transfer liegt, wird trotzdem benannt
                Log(run.Log, "", StepIntake, L.T("nicht verarbeitet"), e.Message, target: j.InputDir);
            }
            SaveLegacy(j, before, run.Log);
            if (run.Intake?.Aborted is { } aborted)
            {
                run.Aborted = aborted;
                return Finish(run, RunOutcome.Failed, null);
            }

            // Vorschläge unter anderen Einstellungen
            MarkOld(run, version);

            // Schritt 4 – ohne Einträge, für die die KI schon dreimal nichts Brauchbares lieferte (R30)
            List<TransferEntry> todo = new TransferStore(run.JobDir).Read().Where(e => e.State == TransferState.New && e.KiAttempts < MaxKiAttempts)
                .OrderBy(e => e.AddedUtc).ThenBy(e => e.File, StringComparer.OrdinalIgnoreCase).ToList();
            if (todo.Count > 0)
            {
                run.Skip = Blocked(j, ks) is { } blocked ? ShortReason(blocked) : null;
                if (run.Skip == null && index == null)
                {
                    // noch kein Bestand (oder einer anderen Wurzel): dieses Einlesen ist das eine vorher – ohne ihn gäbe es keine Beispiele
                    try
                    {
                        index = await ArchiveIndex.BuildAsync(_fs, Root(j), j.Excluded, Template(j), null, null, ct).ConfigureAwait(false);
                        walked = true;
                        SaveIndex(index, run);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        run.Skip = L.F("Archiv nicht lesbar: {0}", e.Message);
                    }
                }
                if (run.Skip == null && !Reachable(Root(j))) run.Skip = L.F("Archivwurzel nicht erreichbar: {0}", Root(j));
                if (run.Skip != null) Log(run.Log, "", StepNaming, L.T("übersprungen"), Waits(run.Skip, todo.Count));
                else
                {
                    named = true;
                    Proposing p = await ProposeCoreAsync(j, run.JobDir, ks, version, index!, todo, null, automatic: true, run.Log, run.Usage, ct).ConfigureAwait(false);
                    run.Proposed = p.Proposed;
                    run.Errors += p.Errors;
                    run.Stop = p.Stop;
                }
            }

            // Schritt 5
            if (j.Filing == FilingMode.AutoSafe && j.Preauth is { AutoChanges: true } && Covers(j, ks, auto: true))
                await AutoFileAsync(run, version, ct).ConfigureAwait(false);

            CleanTexts(run);

            // Archivbestand auffrischen (I4): nur nach Arbeit – etwas abgelegt (dann immer, der neue Beleg soll im Bestand stehen) oder benannt
            // (lokal immer, dort nur geänderte Ordner; auf einem Netzlaufwerk höchstens stündlich, Konzept 5.3: dort der ganze Baum); ein Abbruch
            // dabei beendet nur das Einlesen, Finish läuft trotzdem (N2)
            if (!walked && (run.AutoFiled > 0 || (named && WalkDue(index, j)))) await RefreshIndexAsync(run, index, ct).ConfigureAwait(false);
            return Finish(run, null, null);
        }

        /// <summary>
        /// Abschluss: Ergebnis bestimmen (wenn nicht vorgegeben), Zusammenfassung, Protokollzeile „Lauf“ mit Tokens und Kosten, Zustand. Ein
        /// Fehler beim Zählen oder beim Schreiben des Zustands steht im Protokoll; das Ergebnis bleibt.
        /// </summary>
        RunResult Finish(Run run, RunOutcome? fixedOutcome, string? fixedSummary)
        {
            InboxJob j = run.Job;
            int? pending = null, newLeft = null, errorFiles = null;
            int exhausted = 0, awaitingRelease = 0;
            try
            {
                IReadOnlyList<TransferEntry> entries = new TransferStore(run.JobDir).Read();
                pending = entries.Count(e => e.State is TransferState.New or TransferState.Proposed or TransferState.Deferred);
                newLeft = entries.Count(e => e.State == TransferState.New);
                exhausted = entries.Count(e => e.State == TransferState.New && e.KiAttempts >= MaxKiAttempts);
                awaitingRelease = entries.Count(e => e.State is TransferState.Proposed or TransferState.Deferred);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log(run.Log, "", StepRun, L.T("Vorschlagsliste nicht gelesen"), e.Message);
            }
            errorFiles = CountErrorFiles(j, run.Log);

            IntakeResult intake = run.Intake ?? new IntakeResult(0, 0, 0, 0, null);
            int errors = intake.ToError + intake.OcrFailed + run.Errors;
            RunOutcome outcome = fixedOutcome
                ?? (run.Aborted != null ? RunOutcome.Failed
                : run.Skip != null || run.Stop != null ? RunOutcome.KiSkipped
                : errors > 0 || intake.OcrUnavailable != null || run.IntakeFailed != null ? RunOutcome.DoneWithErrors
                : RunOutcome.Done);
            string summary = fixedSummary ?? Summary(run, intake, errors, pending ?? 0, (newLeft ?? 0) - exhausted, exhausted);
            Log(run.Log, "", StepRun, OutcomeText(outcome), summary + " " + run.Usage.Text());

            // Meldung (Konzept 5.1): wartet etwas, fehlt etwas, wurde automatisch abgelegt oder entfiel die Benennung. Zu melden ist sie, wenn sie
            // anders ist als die gespeicherte oder der Lauf etwas Neues brachte – dieselbe Meldung ohne Neues nicht bei jedem Lauf (Zeitplan).
            string notice = Notice(run, intake, errors, awaitingRelease, (newLeft ?? 0) - exhausted, exhausted);
            bool news = intake.ToTransfer > 0 || run.Proposed > 0 || run.AutoFiled > 0 || errors > 0;
            // Eingang nicht erreichbar (NAS noch nicht verbunden …): der Lauf zählt nicht als Termin – der Zeitpunkt des letzten Laufs bleibt,
            // der Zeitplaner versucht es bald erneut (Minor 8)
            bool unreachable = run.IntakeFailed != null;
            try
            {
                JobStatus.Update(run.JobDir, s =>
                {
                    if (!unreachable) s.LastRunUtc = run.StartUtc;
                    s.LastOutcome = outcome.ToString();
                    s.LastSummary = summary;
                    if (pending is int p) s.Pending = p;
                    if (errorFiles is int f) s.Errors = f;
                    if (notice.Length == 0) s.Notified = true;   // nichts (mehr) zu melden
                    else if (news || !string.Equals(s.Notice, notice, StringComparison.Ordinal)) s.Notified = false;
                    s.Notice = notice;
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log(run.Log, "", StepRun, L.T("Zustand nicht gespeichert"), e.Message);
            }
            return new RunResult(outcome, intake.ToTransfer, run.Proposed, run.AutoFiled, errors, intake.Waiting + (newLeft ?? 0),
                run.Usage.In, run.Usage.Out, run.Usage.CostUsd, summary, run.Log.Path, unreachable);
        }

        /// <summary>
        /// Übersetzte Zusammenfassung: zuerst, was nicht ging (Abbruch, Eingang, Texterkennung, warum die Benennung entfiel), dann die Zahlen des
        /// Laufs und was in der Vorschlagsliste offen ist. <paramref name="waitingForKi"/>: Einträge „New“, die ein Lauf noch von selbst benennt;
        /// <paramref name="exhausted"/>: solche, für die die KI dreimal nichts Brauchbares lieferte (von Hand benennen).
        /// </summary>
        static string Summary(Run run, IntakeResult intake, int errors, int pending, int waitingForKi, int exhausted)
        {
            var sentences = new List<string>();
            if (run.Aborted != null) sentences.Add(L.F("Lauf abgebrochen: {0}", run.Aborted));
            if (run.IntakeFailed != null) sentences.Add(L.F("Eingang nicht verarbeitet: {0}", run.IntakeFailed));
            if (intake.OcrUnavailable != null) sentences.Add(L.F("Texterkennung nicht verfügbar – die Scans warten im Eingang: {0}", intake.OcrUnavailable));
            if ((run.Skip ?? run.Stop) is { } stop) sentences.Add(Waits(stop, waitingForKi));
            if (exhausted > 0) sentences.Add(L.F("Ohne brauchbaren KI-Vorschlag nach drei Versuchen (bitte von Hand benennen): {0}", exhausted));
            var counts = new List<string>();
            if (intake.ToTransfer > 0) counts.Add(L.F("{0} neu im Transferordner", intake.ToTransfer));
            if (run.Proposed > 0) counts.Add(run.Proposed == 1 ? L.T("1 Vorschlag") : L.F("{0} Vorschläge", run.Proposed));
            if (run.AutoFiled > 0) counts.Add(L.F("{0} automatisch abgelegt", run.AutoFiled));
            if (intake.ToError > 0) counts.Add(L.F("{0} in den Fehlerordner", intake.ToError));
            if (errors > 0) counts.Add(errors == 1 ? L.T("1 Fehler") : L.F("{0} Fehler", errors));
            if (intake.Waiting > 0) counts.Add(L.F("im Eingang wartend: {0}", intake.Waiting));
            if (counts.Count > 0) sentences.Add(string.Join(", ", counts));
            else if (sentences.Count == 0) sentences.Add(L.T("Nichts Neues"));
            if (pending > 0) sentences.Add(L.F("Offen in der Vorschlagsliste: {0}", pending));
            return string.Join(" ", sentences.Select(s => s.EndsWith('.') ? s : s + "."));
        }

        /// <summary>
        /// Text der Meldung nach dem Lauf (<see cref="JobStatus.Notice"/>, ohne den Namen des Jobs; leer = nichts zu melden): zuerst, was nicht
        /// ging (Abbruch, Eingang, Texterkennung, warum die Benennung entfiel – „Zustimmung fehlt – Belege warten im Transferordner“,
        /// „Monatslimit erreicht – Belege warten im Transferordner“, sonst der Grund wie in der Zusammenfassung), was die KI dreimal nicht benennen
        /// konnte, dann automatisch Abgelegtes, was auf Freigabe wartet (Vorschläge, auch zurückgestellte) und die Fehler des Laufs, z. B.
        /// „3 Belege warten auf Freigabe, 1 Fehler“. Gründe von KI-Anbietern stehen hier nur, wie sie über <see cref="KiSafeMessage"/> kamen.
        /// </summary>
        static string Notice(Run run, IntakeResult intake, int errors, int awaitingRelease, int waitingForKi, int exhausted)
        {
            var parts = new List<string>();
            if (run.Aborted != null) parts.Add(L.F("Lauf abgebrochen: {0}", run.Aborted));
            if (run.IntakeFailed != null) parts.Add(L.F("Eingang nicht verarbeitet: {0}", run.IntakeFailed));
            if (intake.OcrUnavailable != null) parts.Add(L.F("Texterkennung nicht verfügbar – die Scans warten im Eingang: {0}", intake.OcrUnavailable));
            if ((run.Skip ?? run.Stop) is { } stop)
            {
                if (stop == L.T("Zustimmung fehlt")) parts.Add(L.T("Zustimmung fehlt – Belege warten im Transferordner"));
                else if (stop == AskEveryTimeShort)
                    parts.Add(L.T("„Jedes Mal fragen“: der Belegeingang sendet nicht an die KI – Belege warten im Transferordner auf Benennung von Hand"));
                else if (stop == L.T("Monatslimit erreicht")) parts.Add(L.T("Monatslimit erreicht – Belege warten im Transferordner"));
                else parts.Add(waitingForKi > 0 ? Waits(stop, waitingForKi) : stop);
            }
            if (exhausted > 0) parts.Add(L.F("Ohne brauchbaren KI-Vorschlag nach drei Versuchen (bitte von Hand benennen): {0}", exhausted));
            var counts = new List<string>();
            if (run.AutoFiled > 0) counts.Add(run.AutoFiled == 1 ? L.T("1 Beleg automatisch abgelegt") : L.F("{0} Belege automatisch abgelegt", run.AutoFiled));
            if (awaitingRelease > 0) counts.Add(awaitingRelease == 1 ? L.T("1 Beleg wartet auf Freigabe") : L.F("{0} Belege warten auf Freigabe", awaitingRelease));
            if (errors > 0) counts.Add(errors == 1 ? L.T("1 Fehler") : L.F("{0} Fehler", errors));
            if (counts.Count > 0) parts.Add(string.Join(", ", counts));
            return string.Join(". ", parts.Select(p => p.TrimEnd('.', ' ')));
        }

        /// <summary>„{Grund} – 1 Beleg wartet im Transferordner“ bzw. „… {n} Belege warten …“.</summary>
        static string Waits(string reason, int n)
            => n == 1 ? L.F("{0} – 1 Beleg wartet im Transferordner", reason) : L.F("{0} – {1} Belege warten im Transferordner", reason, n);

        static string OutcomeText(RunOutcome o) => o switch
        {
            RunOutcome.Done => L.T("erledigt"),
            RunOutcome.DoneWithErrors => L.T("erledigt, mit Fehlern"),
            RunOutcome.KiSkipped => L.T("Benennung übersprungen"),
            _ => L.T("gescheitert"),
        };

        static string ReasonText(RunReason r) => r switch
        {
            RunReason.Schedule => L.T("nach Zeitplan"),
            RunReason.AppStart => L.T("beim Programmstart"),
            RunReason.Logon => L.T("bei der Anmeldung"),
            RunReason.CommandLine => L.T("über die Kommandozeile"),
            _ => L.T("von Hand"),
        };

        // ---------- KI: darf gesendet werden? ----------

        /// <summary>
        /// „Jedes Mal fragen“ (I3): Der Belegeingang fragt nie je Senden nach (jeder Aufruf ist nicht interaktiv, Festlegung R23) – mit dieser
        /// Einstellung sendet er also nie, auch nicht aus dem Fenster („Neu vorschlagen“). Für Job-Fenster und „Neu vorschlagen“.
        /// </summary>
        public static string AskEveryTimeText => L.T("Mit ‚Jedes Mal fragen‘ sendet der Belegeingang nie an die KI – auch nicht aus dem Fenster. Belege lassen sich von Hand benennen.");

        /// <summary>Kurzer Grund für Protokoll und Zusammenfassung bei „Jedes Mal fragen“.</summary>
        static string AskEveryTimeShort => L.T("„Jedes Mal fragen“: keine Anfrage an die KI");

        /// <summary>
        /// Warum für diesen Job nichts gesendet werden darf (als <see cref="KiBlockedException"/>), sonst null: kein Dienst bzw. kein nutzbarer
        /// Anbieter, „Jedes Mal fragen“ (eigener Grund, <see cref="AskEveryTimeText"/> – keine Zustimmung, die sich erteilen ließe; I3), keine
        /// Vorautorisierung für das Senden, keine Zustimmung des Jobs im Tor, Monatslimit (bei beschädigter Verbrauchsdatei mit
        /// <see cref="KiGate.LedgerDamagedMessage"/>). Liest Schlüssel, Zustimmungen und Verbrauch.
        /// </summary>
        KiBlockedException? Blocked(InboxJob j, KiSettings ks)
        {
            if (_ki == null || !_ki.IsAvailable(KiFeature.Inbox, j.Route)) return new KiBlockedException(KiGateResult.NotConfigured);
            if (j.EffectiveRoute(ks) is { AskEveryTime: true }) return new KiBlockedException(KiGateResult.Denied, AskEveryTimeText);
            if (!Covers(j, ks, auto: false)) return new KiBlockedException(KiGateResult.Denied);
            KiGateResult g = _ki.Check(KiFeature.Inbox, j.Needs(ks).Sends, false, j.Id.ToString("N"), j.Route);
            if (g == KiGateResult.Allowed) return null;
            bool damaged = g == KiGateResult.LimitReached && _ki.Ledger.IsDamaged(_ki.Ledger.CurrentUtc);
            return new KiBlockedException(g, damaged ? KiGate.LedgerDamagedMessage : null);
        }

        /// <summary>
        /// Kurzer Grund für Protokoll und Meldung: „kein KI-Anbieter“, „„Jedes Mal fragen“: keine Anfrage an die KI“, „Zustimmung fehlt“,
        /// „Monatslimit erreicht“ oder die beschädigte Verbrauchsdatei.
        /// </summary>
        static string ShortReason(KiBlockedException e) => e.Result switch
        {
            KiGateResult.NotConfigured => L.T("kein KI-Anbieter"),
            KiGateResult.LimitReached => e.Message == KiGate.LedgerDamagedMessage ? e.Message : L.T("Monatslimit erreicht"),
            KiGateResult.Denied when e.Message == AskEveryTimeText => AskEveryTimeShort,
            _ => L.T("Zustimmung fehlt"),
        };

        /// <summary>Deckt die Vorautorisierung, was dieser Schritt braucht (<see cref="InboxJob.PreauthCovers(KiSettings, bool)"/>)?</summary>
        static bool Covers(InboxJob j, KiSettings ks, bool auto) => j.PreauthCovers(ks, auto);

        // ---------- Schritt 4: Benennung ----------

        /// <summary>Was die Benennung erreicht hat; <see cref="Stop"/>: warum der Rest übersprungen wurde (<see cref="NotTried"/> Einträge).</summary>
        sealed class Proposing
        {
            public int Proposed, Errors, NotTried;
            public string? Stop;
            public readonly List<TransferEntry> Untried = new();
        }

        /// <summary>Verbrauch der KI in einem Lauf: Tokens und geschätzte Kosten (unbekannt, sobald für ein Modell kein Preis bekannt ist).</summary>
        sealed class Usage
        {
            public long In, Out;
            decimal _cost;
            bool _unknown;

            public decimal? CostUsd => _unknown ? null : _cost;

            public void Add(KiResult r, KiSettings ks, string model)
            {
                KiUsage u = r.Usage ?? new KiUsage(0, 0, 0);
                In += u.InputTokens;
                Out += u.OutputTokens;
                string m = string.IsNullOrEmpty(r.Model) ? model : r.Model;   // wie beim Buchen (KiService)
                if (KiPrices.Cost(ks.Prices, m, u) is decimal c) _cost += c;
                else _unknown = true;
            }

            public string Text() => CostUsd is decimal c
                ? L.F("Verbrauch: {0} Tokens ein, {1} Tokens aus, geschätzt {2} USD.", In, Out, c.ToString(@"0.####", Culture()))
                : L.F("Verbrauch: {0} Tokens ein, {1} Tokens aus, Kosten unbekannt.", In, Out);
        }

        /// <summary>
        /// „Neu vorschlagen“ (Konzept 5.8): fragt die KI für die Einträge dieser Dateien im Transfer (<see cref="TransferState.New"/>,
        /// <see cref="TransferState.Proposed"/>, <see cref="TransferState.Deferred"/>) erneut – je Dokument eine Anfrage, nacheinander, ohne
        /// Fenster unter der Vorautorisierung des Jobs, auf Wunsch mit dem Hinweis <paramref name="userHint"/>. Der neue Vorschlag hat die jetzige
        /// Fassung der Einstellungen. Gibt die Einträge dieser Dateien zurück, wie sie danach gespeichert sind (Dateien ohne solchen Eintrag
        /// fehlen). Darf nichts gesendet werden: <see cref="KiBlockedException"/> mit dem Grund, nichts geändert; läuft der Job gerade:
        /// <see cref="IOException"/>; Selbsttest: <see cref="InvalidOperationException"/>. Was scheitert, steht als Notiz am Eintrag; wird
        /// unterwegs das Limit erreicht, bekommt der Rest den Grund als Notiz. Schreibt ein eigenes Protokoll.
        /// </summary>
        public Task<IReadOnlyList<TransferEntry>> ProposeAsync(InboxJob job, IReadOnlyList<string> files, string? userHint, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(job);
            ArgumentNullException.ThrowIfNull(files);
            if (!_store.CanSave) throw new InvalidOperationException(SelfTestText);
            InboxJob j = Copy(job);
            if (Invalid(j) is { } why) throw new ArgumentException(why, nameof(job));
            string[] list = files.Where(f => !string.IsNullOrWhiteSpace(f)).ToArray();
            return Task.Run(() => ProposeOnlyAsync(j, list, userHint, ct), ct);
        }

        async Task<IReadOnlyList<TransferEntry>> ProposeOnlyAsync(InboxJob j, string[] files, string? hint, CancellationToken ct)
        {
            string jobDir = _store.DirOf(j.Name);
            using IDisposable runLock = RunLock.TryAcquire(jobDir)
                ?? throw new IOException(L.F("Der Job „{0}“ läuft gerade – neu vorschlagen geht erst nach dem Lauf.", j.Name));
            KiSettings ks = _ki?.Settings ?? _kiSettings;
            if (Blocked(j, ks) is { } blocked) throw blocked;
            var transfer = new TransferStore(jobDir);
            IReadOnlyList<TransferEntry> all = transfer.Read();
            var chosen = new List<TransferEntry>();
            foreach (string f in files)
            {
                TransferEntry? e = all.FirstOrDefault(x => IsProposable(x) && SamePath(x.File, f));
                if (e != null && !chosen.Contains(e)) chosen.Add(e);
            }
            if (chosen.Count == 0) return [];
            if (!Reachable(Root(j))) throw new FsException(FsError.NotFound, Root(j), L.F("Archivwurzel nicht erreichbar: {0}", Root(j)));
            ArchiveIndex index = LoadIndex(j, jobDir) ?? await BuildIndexAsync(j, jobDir, ct).ConfigureAwait(false);

            using var log = new RunLog(jobDir, Local(_clock.UtcNow));
            Log(log, "", StepRun, L.T("Neu vorschlagen"), chosen.Count == 1 ? L.T("1 Beleg") : L.F("{0} Belege", chosen.Count));
            var usage = new Usage();
            Proposing p = await ProposeCoreAsync(j, jobDir, ks, j.SettingsVersion(ks), index, chosen, hint, automatic: false, log, usage, ct).ConfigureAwait(false);
            if (p.Stop != null)
                foreach (TransferEntry e in p.Untried) SetNote(transfer, e, p.Stop, false, log);   // ohne Zustand: der Grund steht an der Zeile
            Log(log, "", StepRun, L.T("Neu vorschlagen"), usage.Text());

            IReadOnlyList<TransferEntry> now = transfer.Read();
            return chosen.Select(c => now.FirstOrDefault(e => SamePath(e.File, c.File) && SameSha(e.Sha, c.Sha) && e.AddedUtc == c.AddedUtc) ?? c).ToList();
        }

        /// <summary>
        /// Benennung je Eintrag, nacheinander: Text (erkannter Text aus Text\&lt;sha&gt;.txt, sonst der Dokumentleser), auf Wunsch Seitenbilder,
        /// Beispiele und Ordner aus dem Archivbestand, Anfrage, Prüfung, Vorschlag. Ablehnung, unbrauchbare Antwort, nicht lesbares Dokument,
        /// Fehler der Prüfung oder eines Anbieters nur dieser Anfrage: Eintrag bleibt mit Notiz, weiter mit dem nächsten. Eine bezahlte Antwort
        /// ohne brauchbaren Vorschlag (Ablehnung, unbrauchbare Antwort) zählt als Versuch (<see cref="TransferEntry.KiAttempts"/>); beim
        /// dritten bekommt der Eintrag den Hinweis, ihn von Hand zu benennen (R30). Gesperrt (Limit, Zustimmung), Einstellungen der KI seit Beginn
        /// geändert oder ein Fehler, der jede weitere Anfrage genauso träfe (Netz, Anmeldung): der Rest wird übersprungen. Unmittelbar vor jeder
        /// Anfrage wird geprüft, ob die KI-Einstellungen noch die vom Beginn sind und die Vorautorisierung sie deckt, und ob der Eintrag noch
        /// offen ist (<paramref name="automatic"/>: noch „New“; sonst noch vorschlagbar) – was das Fenster inzwischen erledigt hat, kostet nichts.
        /// </summary>
        async Task<Proposing> ProposeCoreAsync(InboxJob j, string jobDir, KiSettings ks, string version, ArchiveIndex index,
            IReadOnlyList<TransferEntry> entries, string? hint, bool automatic, RunLog log, Usage usage, CancellationToken ct)
        {
            var result = new Proposing();
            KiService ki = _ki ?? throw new KiBlockedException(KiGateResult.NotConfigured);
            SenderList senders = JobSenders.For(j, jobDir).Load();
            IReadOnlyList<LearnedEntry> learned = new LearnedStore(jobDir).All();
            string jobId = j.Id.ToString("N");
            string model = ks.Resolve(KiFeature.Inbox, j.Route) is { } r ? KiService.ModelFor(r.Provider, r.Route) : "";
            var transfer = new TransferStore(jobDir);
            void StopRest(int from, string reason)
            {
                result.Stop = reason;
                result.Untried.AddRange(entries.Skip(from));
                result.NotTried = entries.Count - from;
                if (result.NotTried > 0) Log(log, "", StepNaming, L.T("übersprungen"), Waits(reason, result.NotTried));
            }
            for (int i = 0; i < entries.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                TransferEntry e = entries[i];
                string name = FsPath.Name(e.File);
                if (!StillOpen(transfer, e, automatic, log)) continue;   // inzwischen abgelegt, zurückgestellt, entfernt …
                string? failed = null;
                bool stops = false, attempt = false;

                // Text (und Seitenbilder): ein Dokument, das sich nicht lesen lässt, hält die anderen nicht auf
                DocumentContent? doc = null;
                try
                {
                    doc = await ReadAsync(j, jobDir, e, ct).ConfigureAwait(false);
                    if ((doc.Text ?? "").Trim().Length == 0 && doc.PageImages.Count == 0) failed = L.T("Kein lesbarer Inhalt – nichts gesendet.");
                }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException)
                {
                    failed = x.Message;   // übersetzte Meldung des Lesers bzw. der PDF-Werkzeuge (FsException)
                }

                // Anfrage
                IReadOnlyList<Example> examples = [];
                KiRequest? request = null;
                if (failed == null)
                {
                    examples = ExampleSelector.Select(index, learned, senders, doc!.Text ?? "", j.MaxExamples);
                    IReadOnlyList<string> folders = ExampleSelector.FolderList(index, examples);
                    if (j.ExcludedFolderOnly.Count > 0)   // einzeln ausgeschlossene Ordner bietet die Anfrage nicht als Ziel an (ihre Unterordner schon)
                        folders = folders.Where(f => !ArchiveFolder.IsExcluded(f.Split(Path.DirectorySeparatorChar), null, _fs.NameComparer, j.ExcludedFolderOnly)).ToList();
                    try
                    {
                        request = InboxNamer.BuildRequest(j, senders, doc, examples, folders, name, hint);
                    }
                    catch (ArgumentException x)
                    {
                        failed = x.Message;   // eigene, übersetzte Meldung (ein Seitenbild zu groß zum Senden)
                    }
                }

                // Senden – eine Anfrage je Dokument, nacheinander; unmittelbar vorher: Einstellungen der KI und Eintrag noch wie gedacht?
                KiResult? res = null;
                if (request != null)
                {
                    if (SettingsChanged(j, ki, version) is { } changed)
                    {
                        // ki.json (Route, Modell, Anbieter) hat sich während des Laufs geändert: der Lauf ändert sich nicht – der Rest wartet
                        StopRest(i, changed);
                        break;
                    }
                    if (!StillOpen(transfer, e, automatic, log)) continue;
                    try
                    {
                        res = await ki.SendJobAsync(request, jobId, j.Route, ct).ConfigureAwait(false);
                        usage.Add(res, ks, model);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (KiBlockedException x)
                    {
                        // gesperrt (Limit während des Laufs, Zustimmung zurückgenommen …): nichts gesendet, der Rest wartet
                        StopRest(i, ShortReason(x));
                        break;
                    }
                    catch (Exception x)
                    {
                        // bewusst jede Ausnahme eines Anbieters (Netz, Anmeldung, SDK): ihr Text kann Geheimes enthalten – nur über KiSafeMessage
                        failed = KiSafeMessage.For(x, null);
                        stops = KiSafeMessage.StopsRun(x);
                        Trace.TraceWarning(@"InboxRunner: Anfrage " + x.GetType().Name);
                    }
                }

                // Antwort prüfen und übernehmen
                if (res != null)
                {
                    // bezahlt, aber kein brauchbarer Vorschlag: zählt als Versuch der KI (R30). Der Text der Antwort geht nie wörtlich in Notiz und
                    // Protokoll – er kann Inhalt des Dokuments wiedergeben (Minor 15): ein fester Text, bei einer Ablehnung höchstens die Kategorie
                    if (res.Json is not { } json)
                    {
                        failed = res.IsRefusal ? KiSafeMessage.Refused(res.RefusalCategory) : L.T("Die KI hat keine gültige Antwort im verlangten Format geliefert.");
                        attempt = true;
                    }
                    else if (ContentNamer.Parse(json, out string? problem, includeFolder: true) is not { } fields)
                    {
                        failed = problem ?? L.T("Die KI hat keine gültige Antwort im verlangten Format geliefert.");
                        attempt = true;
                    }
                    else
                    {
                        try
                        {
                            CheckedProposal c = ProposalCheck.Check(fields, j, senders, index, examples, _fs, e.File);
                            if (Apply(transfer, e, c, version, automatic) is { } p)
                            {
                                result.Proposed++;
                                Log(log, name, StepNaming, p.Proposal!.Safe ? L.T("Vorschlag (sicher)") : L.T("Vorschlag (prüfen)"),
                                    MarksText(p.Marks, p.Proposal.Problem), name, p.Proposal.Name, c.TargetPath.Length > 0 ? c.TargetPath : p.Proposal.Folder);
                            }
                            else
                            {
                                // inzwischen vom Fenster erledigt (abgelegt, zurückgestellt, entfernt): kein Fehler, nichts überschrieben
                                Log(log, name, StepNaming, L.T("übersprungen"),
                                    L.T("Der Eintrag hat sich inzwischen geändert – der Vorschlag wurde nicht übernommen."), target: e.File);
                            }
                        }
                        catch (Exception x) when (x is IOException or UnauthorizedAccessException)
                        {
                            failed = x.Message;   // Ordner nicht prüfbar (FsException aus der Prüfung), Vorschlagsliste gesperrt
                        }
                    }
                }

                if (failed != null)
                {
                    result.Errors++;
                    Log(log, name, StepNaming, L.T("kein Vorschlag"), failed, target: e.File);
                    if (SetNote(transfer, e, failed, attempt, log))
                        Log(log, name, StepNaming, L.T("nicht mehr automatisch"), ExhaustedText, target: e.File);
                }
                if (stops)
                {
                    // Netz, Anmeldung, Störung: träfe jede weitere Anfrage genauso – anhalten statt denselben Fehler je Datei zu zahlen
                    StopRest(i + 1, failed!);
                    break;
                }
            }
            return result;
        }

        /// <summary>
        /// Text und Seitenbilder eines Eintrags: der erkannte Text aus &lt;Job-Ordner&gt;\Text\&lt;sha&gt;.txt (höchstens N Seiten und die
        /// Vorgabe an Zeichen), sonst über den Dokumentleser (ohne Bilder); Seitenbilder nur mit „Seitenbilder senden“. Fehler: FsException.
        /// </summary>
        async Task<DocumentContent> ReadAsync(InboxJob j, string jobDir, TransferEntry e, CancellationToken ct)
        {
            int maxPages = Math.Max(1, j.Naming?.MaxPages ?? 1);
            DocumentContent doc = CachedText(jobDir, e.Sha) is { } text
                ? FromText(text, maxPages, IDocumentReader.DefaultMaxChars)
                : await _docs.ReadAsync(e.File, maxPages, IDocumentReader.DefaultMaxChars, false, ct).ConfigureAwait(false);
            if (j.SendPageImages)
            {
                IReadOnlyList<byte[]> images = await _pdf.RenderPagesPngAsync(e.File, maxPages, ImageDpi, ImageMaxSide, ct).ConfigureAwait(false);
                doc = doc with { PageImages = images };
            }
            return doc;
        }

        /// <summary>Der erkannte Text zu dieser SHA-256 (nur ein gültiger Wert bildet einen Dateinamen); fehlt er oder ist nicht lesbar: null.</summary>
        static string? CachedText(string jobDir, string sha)
        {
            if (sha is not { Length: 64 } || !sha.All(Uri.IsHexDigit)) return null;
            string path = Path.Combine(jobDir, InboxIntake.TextFolder, sha.ToLowerInvariant() + TextSuffix);
            try
            {
                return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
                return null;   // dann liest der Dokumentleser die Datei
            }
        }

        /// <summary>Text mit Seitenwechseln („\f“) → die ersten <paramref name="maxPages"/> Seiten, höchstens <paramref name="maxChars"/> Zeichen.</summary>
        static DocumentContent FromText(string text, int maxPages, int maxChars)
        {
            List<string> pages = text.Split(PageBreak).ToList();
            while (pages.Count > 1 && pages[^1].Trim().Length == 0) pages.RemoveAt(pages.Count - 1);   // Seitenwechsel am Ende
            string taken = string.Join("\n\n", pages.Take(maxPages).Select(p => p.Trim()));
            if (taken.Length > maxChars) taken = taken.Substring(0, maxChars);
            int visible = taken.Count(c => !char.IsWhiteSpace(c));
            return new DocumentContent(taken, [], Math.Max(1, pages.Count), visible < MinTextChars);
        }

        /// <summary>
        /// Übernimmt den geprüften Vorschlag auf dem frisch gelesenen Stand – nur, wenn der Eintrag noch derselbe ist (Datei, SHA-256, aufgenommen
        /// zur selben Zeit) und noch einen Vorschlag haben darf. Marken: die der Eingangsprüfung und „zurückgeholt“ bleiben, die übrigen kommen aus
        /// der Prüfung; mit „zurückgeholt“ oder „alte Einstellungen“ nie sicher. „New“ wird „Proposed“, „Deferred“ bleibt; die Zahl der
        /// KI-Versuche beginnt neu. Gibt den gespeicherten Eintrag zurück oder null (inzwischen erledigt: im Lauf nicht mehr „New“, sonst nicht
        /// mehr vorschlagbar). Vorschlagsliste gesperrt: IOException.
        /// </summary>
        TransferEntry? Apply(TransferStore transfer, TransferEntry e, CheckedProposal c, string version, bool automatic)
        {
            TransferEntry? stored = null;
            transfer.Update(list =>
            {
                if (list.FirstOrDefault(x => Same(x, e) && IsOpen(x, automatic)) is not { } x) return;
                Marks marks = (x.Marks & KeptMarks) | c.Marks;
                Proposal p = c.Proposal;
                if ((marks & NeverSafe) != 0) p.Safe = false;
                x.Proposal = p;
                x.Marks = marks;
                x.SettingsVersion = version;
                x.KiAttempts = 0;
                if (x.State == TransferState.New) x.State = TransferState.Proposed;
                if ((marks & Marks.Returned) == 0) x.Note = null;   // „zurückgeholt – bitte prüfen“ bleibt
                stored = x;
            });
            return stored;
        }

        /// <summary>Hinweis am Eintrag, wenn die KI dreimal nichts Brauchbares lieferte (R30).</summary>
        static string ExhaustedText => L.T("Die KI lieferte dreimal keinen brauchbaren Vorschlag – bitte von Hand benennen oder ‚Neu vorschlagen‘.");

        /// <summary>
        /// Notiz am Eintrag (auf dem frisch gelesenen Stand); mit <paramref name="attempt"/> zählt sie als Versuch der KI, und ab dem dritten wird
        /// die Notiz <see cref="ExhaustedText"/> – dann true (ein Lauf fragt für ihn nicht mehr von selbst). Scheitert das Schreiben (Sperre),
        /// steht es im Protokoll.
        /// </summary>
        bool SetNote(TransferStore transfer, TransferEntry e, string note, bool attempt, RunLog log)
        {
            bool exhausted = false;
            try
            {
                transfer.Update(list =>
                {
                    exhausted = false;
                    if (list.FirstOrDefault(x => Same(x, e) && IsProposable(x)) is not { } x) return;
                    if (attempt) x.KiAttempts++;
                    exhausted = attempt && x.KiAttempts >= MaxKiAttempts;
                    x.Note = exhausted ? ExhaustedText : note;
                });
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
                Log(log, FsPath.Name(e.File), StepNaming, L.T("Notiz nicht gespeichert"), x.Message);
            }
            return exhausted;
        }

        /// <summary>
        /// Ist der Eintrag noch offen (frisch gelesen)? Im Lauf (<paramref name="automatic"/>): noch „New“ und nicht ausgeschöpft; bei „Neu
        /// vorschlagen“: noch vorschlagbar. Sonst (das Fenster hat ihn abgelegt, zurückgestellt, entfernt …) wird nichts gesendet – kein Fehler,
        /// eine Zeile im Protokoll. Lässt sich die Liste nicht lesen, wird ebenfalls nichts gesendet.
        /// </summary>
        bool StillOpen(TransferStore transfer, TransferEntry e, bool automatic, RunLog log)
        {
            string why;
            try
            {
                if (transfer.Read().Any(x => Same(x, e) && IsOpen(x, automatic) && (!automatic || x.KiAttempts < MaxKiAttempts))) return true;
                why = L.T("Inzwischen in der Vorschlagsliste bearbeitet – nichts gesendet.");
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
                why = x.Message;
            }
            Log(log, FsPath.Name(e.File), StepNaming, L.T("übersprungen"), why, target: e.File);
            return false;
        }

        /// <summary>
        /// Warum mit den jetzigen KI-Einstellungen (<see cref="KiService.Settings"/>, live) nicht mehr gesendet werden darf, sonst null: die
        /// wirksame Route (Anbieter, Ziel, Modell, Aufwand) ist nicht mehr die vom Beginn des Laufs („Einstellungen geändert“ – der Lauf ändert
        /// sich nicht), oder die Vorautorisierung deckt das Senden nicht mehr („Zustimmung fehlt“).
        /// </summary>
        static string? SettingsChanged(InboxJob j, KiService ki, string version)
        {
            KiSettings live = ki.Settings;
            if (!string.Equals(j.SettingsVersion(live), version, StringComparison.Ordinal)) return L.T("Einstellungen geändert");
            return Covers(j, live, auto: false) ? null : L.T("Zustimmung fehlt");
        }

        /// <summary>Darf der Eintrag einen (neuen) Vorschlag bekommen? Nicht, was abgelegt wird, abgelegt ist oder schon im Archiv liegt.</summary>
        static bool IsProposable(TransferEntry e) => e.State is TransferState.New or TransferState.Proposed or TransferState.Deferred;

        /// <summary>Noch offen für diese Benennung: im Lauf nur „New“, bei „Neu vorschlagen“ alles Vorschlagbare.</summary>
        static bool IsOpen(TransferEntry e, bool automatic) => automatic ? e.State == TransferState.New : IsProposable(e);

        bool Same(TransferEntry a, TransferEntry b) => SamePath(a.File, b.File) && SameSha(a.Sha, b.Sha) && a.AddedUtc == b.AddedUtc;

        static string MarksText(Marks m, string? problem)
        {
            string marks = m == Marks.None ? "" : m.ToString();
            return problem is { Length: > 0 } ? (marks.Length > 0 ? marks + "; " + problem : problem) : marks;
        }

        /// <summary>
        /// Vorschläge (auch zurückgestellte) mit einer anderen Fassung der Einstellungen bekommen <see cref="Marks.OldSettings"/> und sind nie
        /// mehr sicher – nicht mehr vorbelegt, nie automatisch abgelegt; „Neu vorschlagen“ erzeugt sie mit den neuen Einstellungen. Vorschläge
        /// ohne Fassung (nicht von der KI) bleiben, wie sie sind. Geschrieben wird nur, wenn sich etwas ändert.
        /// </summary>
        void MarkOld(Run run, string version)
        {
            static bool Old(TransferEntry x, string v) => x.State is TransferState.Proposed or TransferState.Deferred && x.Proposal != null
                && x.SettingsVersion != null && !string.Equals(x.SettingsVersion, v, StringComparison.Ordinal)
                && ((x.Marks & Marks.OldSettings) == 0 || x.Proposal.Safe);
            var transfer = new TransferStore(run.JobDir);
            if (!transfer.Read().Any(x => Old(x, version))) return;
            int n = 0;
            transfer.Update(list =>
            {
                n = 0;
                foreach (TransferEntry x in list.Where(x => Old(x, version)))
                {
                    x.Marks |= Marks.OldSettings;
                    x.Proposal!.Safe = false;
                    n++;
                }
            });
            if (n > 0) Log(run.Log, "", StepNaming, L.T("Einstellungen geändert"),
                L.F("{0} Vorschläge entstanden vor einer Änderung der Einstellungen – nicht mehr vorbelegt, nie automatisch abgelegt.", n));
        }

        // ---------- Schritt 5: automatisch ablegen ----------

        /// <summary>
        /// Legt alle sicheren Vorschläge der jetzigen Fassung ab, die in einen vorhandenen Ordner gehen – über <see cref="Filer"/> ohne Lernen
        /// (legt nie Ordner an), alles zusammen eine Rückgängig-Aktion mit dem Jobnamen als Herkunft. Nie: zurückgestellte, zurückgeholte, alte,
        /// ungültige, mit neuem Ordner oder neuem Absender.
        /// </summary>
        async Task AutoFileAsync(Run run, string version, CancellationToken ct)
        {
            InboxJob j = run.Job;
            List<FileRow> rows = new TransferStore(run.JobDir).Read()
                .Where(e => e.State == TransferState.Proposed && e.Proposal is { Safe: true, NewFolder: false } p && p.Name.Length > 0
                    && (e.Marks & NeverAuto) == 0 && string.Equals(e.SettingsVersion, version, StringComparison.Ordinal))
                .OrderBy(e => e.AddedUtc).ThenBy(e => e.File, StringComparer.OrdinalIgnoreCase)
                .Select(e => new FileRow(e, e.Proposal!.Name, e.Proposal.Folder, CreateFolder: false, NewSender: null))
                .ToList();
            if (rows.Count == 0) return;
            IReadOnlyList<FileOutcome> outcomes = await new Filer(_p, j, run.JobDir, _undo, learned: null, DocStore.For(_store))
                .FileAsync(rows, j.Name, null, ct).ConfigureAwait(false);
            foreach (FileOutcome o in outcomes)
            {
                string name = FsPath.Name(o.Entry.File);
                if (o.AlreadyInArchive) Log(run.Log, name, StepFiling, L.T("bereits im Archiv"), "", name, "", o.FinalPath ?? "");
                else if (o.FinalPath != null)
                {
                    run.AutoFiled++;
                    Log(run.Log, name, StepFiling, L.T("automatisch abgelegt"), o.Problem ?? "", name, FsPath.Name(o.FinalPath), o.FinalPath);
                }
                else if (o.ToReview)
                {
                    // Name am Ziel inzwischen belegt: zurück in die Vorschlagsliste, nicht mehr sicher – kein Fehler (Minor 13)
                    Log(run.Log, name, StepFiling, L.T("zurück in die Vorschlagsliste"), o.Problem ?? "", target: o.Entry.File);
                }
                else
                {
                    run.Errors++;
                    Log(run.Log, name, StepFiling, L.T("nicht abgelegt"), o.Problem ?? "", target: o.Entry.File);
                }
            }
        }

        // ---------- Archivbestand ----------

        static string Root(InboxJob j) => FsPath.Normalize(j.ArchiveRoot.Trim());

        static string Template(InboxJob j) => j.Naming?.Template ?? new NamingProfile().Template;

        /// <summary>Der zuletzt fertige Archivbestand des Jobs – null, wenn es keinen gibt, er nicht lesbar ist oder zu einer anderen Wurzel gehört.</summary>
        ArchiveIndex? LoadIndex(InboxJob j, string jobDir)
        {
            try
            {
                ArchiveIndex? index = ArchiveIndex.Load(jobDir);
                return index != null && SamePath(index.Root, Root(j)) ? index : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;   // dann wird er neu eingelesen
            }
        }

        /// <summary>Liest den Archivbestand einmal ganz ein und speichert ihn (für „Neu vorschlagen“ ohne Bestand).</summary>
        async Task<ArchiveIndex> BuildIndexAsync(InboxJob j, string jobDir, CancellationToken ct)
        {
            ArchiveIndex index = await ArchiveIndex.BuildAsync(_fs, Root(j), j.Excluded, Template(j), null, null, ct).ConfigureAwait(false);
            try { index.Save(jobDir); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Trace.TraceWarning(@"InboxRunner: Archivbestand nicht gespeichert: " + e.GetType().Name); }
            return index;
        }

        /// <summary>So alt darf der Archivbestand eines Netzlaufwerks werden, bevor ein Lauf, der nur benennt, ihn neu einliest (I4).</summary>
        static readonly TimeSpan NetworkRefresh = TimeSpan.FromHours(1);

        /// <summary>
        /// Darf ein Lauf, der benannt (aber nichts abgelegt) hat, den Archivbestand neu einlesen? Lokal ja – dort liest das Einlesen nur
        /// geänderte Ordner. Auf einem Netzlaufwerk durchläuft es den ganzen Baum (Konzept 5.3): dann höchstens stündlich (Bestand älter als
        /// <see cref="NetworkRefresh"/>, oder sein Zeitpunkt liegt in der Zukunft). Ohne Bestand immer.
        /// </summary>
        bool WalkDue(ArchiveIndex? index, InboxJob j)
        {
            if (index == null) return true;
            bool network;
            try { network = _fs.IsNetwork(Root(j)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { network = true; }
            if (!network) return true;
            TimeSpan age = DateTime.UtcNow - index.BuiltUtc;
            return age < TimeSpan.Zero || age >= NetworkRefresh;
        }

        /// <summary>
        /// Liest den Archivbestand nach der Arbeit des Laufs neu ein (aus dem bisherigen Stand <paramref name="previous"/>, lokal nur geänderte
        /// Ordner) und speichert ihn; scheitert es, steht das im Protokoll – der Lauf benutzt ohnehin den zuletzt fertigen Stand. Ein Abbruch
        /// hier (Infobereich beenden, Abmelden, Strg+C bei <c>--job</c>; N2) beendet nur das Einlesen: nichts wird gespeichert, der bisherige
        /// Stand bleibt, und der Lauf, der seine Arbeit schon getan hat, schließt mit Zustand und Meldung ab.
        /// </summary>
        async Task RefreshIndexAsync(Run run, ArchiveIndex? previous, CancellationToken ct)
        {
            ArchiveIndex index;
            try
            {
                index = await ArchiveIndex.BuildAsync(_fs, Root(run.Job), run.Job.Excluded, Template(run.Job), previous, null, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log(run.Log, "", StepArchive, L.T("nicht eingelesen"), e.Message, target: Root(run.Job));
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Log(run.Log, "", StepArchive, L.T("nicht eingelesen"), L.T("abgebrochen"), target: Root(run.Job));
                return;
            }
            SaveIndex(index, run);
        }

        /// <summary>Speichert den eingelesenen Stand; was nicht lesbar war oder nicht gespeichert wurde, steht im Protokoll.</summary>
        void SaveIndex(ArchiveIndex index, Run run)
        {
            try
            {
                index.Save(run.JobDir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log(run.Log, "", StepArchive, L.T("Archivbestand nicht gespeichert"), e.Message);
            }
            if (index.Skipped.Count > 0)
                Log(run.Log, "", StepArchive, L.T("Ordner nicht lesbar"), Format.Names(index.Skipped.ToList()), target: Root(run.Job));
        }

        /// <summary>
        /// Erkannter Text (&lt;Job-Ordner&gt;\Text\&lt;sha&gt;.txt), zu dem kein Eintrag der Vorschlagsliste mehr gehört – die Datei wurde von Hand
        /// entfernt, ihr Eintrag beim Abgleich entfernt –, wird am Ende des Laufs gelöscht (Konzept 5.4: der Text bleibt nur, bis die Datei
        /// abgelegt ist; Minor 20). Nur Namen aus 64 Hex-Ziffern. Ist die Vorschlagsliste beschädigt oder nicht lesbar, bleibt alles. Der Lauf
        /// hält die Laufsperre: niemand legt währenddessen Texte an.
        /// </summary>
        void CleanTexts(Run run)
        {
            string dir = Path.Combine(run.JobDir, InboxIntake.TextFolder);
            int deleted = 0;
            try
            {
                if (!Directory.Exists(dir) || new TransferStore(run.JobDir).ReadIntact() is not { } entries) return;
                var used = entries.Select(e => e.Sha).Where(s => s.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (string file in Directory.EnumerateFiles(dir))
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (!string.Equals(Path.GetExtension(file), TextSuffix, StringComparison.OrdinalIgnoreCase)
                        || name.Length != 64 || !name.All(char.IsAsciiHexDigit) || used.Contains(name)) continue;
                    File.Delete(file);
                    deleted++;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log(run.Log, "", StepRun, L.T("erkannter Text nicht aufgeräumt"), e.Message, target: dir);
            }
            if (deleted > 0) Log(run.Log, "", StepRun, L.T("aufgeräumt"), L.F("Erkannter Text ohne Eintrag in der Vorschlagsliste gelöscht: {0}", deleted), target: dir);
        }

        bool Reachable(string dir)
        {
            try { return _fs.Stat(dir) is { IsDir: true }; }
            catch (FsException) { return false; }
        }

        // ---------- Job-Datei, Fehlerordner ----------

        /// <summary>Tiefe Kopie der Einstellungen (über die Form der Job-Datei).</summary>
        static InboxJob Copy(InboxJob j)
        {
            string text = JsonSerializer.Serialize<JobDefinition>(j, JobStore.Json);
            var copy = (InboxJob)(JsonSerializer.Deserialize<JobDefinition>(text, JobStore.Json) ?? throw new JsonException(@"null"));
            copy.Normalize();
            return copy;
        }

        static LegacyDirs CopyLegacy(LegacyDirs l) => new() { Input = l.Input, Transfer = l.Transfer, Error = l.Error, Originals = l.Originals };

        /// <summary>
        /// Hat Schritt 2–3 bisherige Ordner vergessen (leer oder gleich dem jetzigen), wird nur das in der Job-Datei gespeichert – auf ihrem
        /// jetzigen Stand und nur, wo dort noch derselbe bisherige Ordner steht (<see cref="JobStore.Update"/>): was das Fenster inzwischen
        /// gespeichert hat, bleibt. Scheitert das (Sperre), steht es im Protokoll; der nächste Lauf vergisst ihn erneut.
        /// </summary>
        void SaveLegacy(InboxJob j, LegacyDirs before, RunLog log)
        {
            LegacyDirs after = j.Legacy;
            bool input = before.Input != null && after.Input == null, transfer = before.Transfer != null && after.Transfer == null,
                error = before.Error != null && after.Error == null, originals = before.Originals != null && after.Originals == null;
            if (!(input || transfer || error || originals)) return;
            try
            {
                _store.Update(j.Id, stored =>
                {
                    if (stored is not InboxJob s) return false;
                    LegacyDirs l = s.Legacy;
                    bool changed = false;
                    if (input && l.Input is { } i && SamePath(i, before.Input!)) { l.Input = null; changed = true; }
                    if (transfer && l.Transfer is { } t && SamePath(t, before.Transfer!)) { l.Transfer = null; changed = true; }
                    if (error && l.Error is { } e && SamePath(e, before.Error!)) { l.Error = null; changed = true; }
                    if (originals && l.Originals is { } o && SamePath(o, before.Originals!)) { l.Originals = null; changed = true; }
                    return changed;
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log(log, "", StepFolder, L.T("Job nicht gespeichert"), e.Message);
            }
        }

        /// <summary>
        /// Dateien im Fehlerordner (und einem bisherigen) – ohne die Begründungen „&lt;Name&gt;.txt“ neben ihrer Datei, Teil- und Zwischendateien und
        /// versteckte Systemdateien. Nicht lesbar: null (der Zustand behält die letzte Zahl), fehlt der Ordner: 0.
        /// </summary>
        int? CountErrorFiles(InboxJob j, RunLog log)
        {
            int count = 0;
            var dirs = new List<string>();
            foreach (string? d in new[] { j.ErrorPath(), j.Legacy.Error })
                if (!string.IsNullOrWhiteSpace(d) && !dirs.Any(x => SamePath(x, d))) dirs.Add(d);
            foreach (string dir in dirs)
            {
                try
                {
                    List<FileEntry> files = _fs.Enumerate(dir, CancellationToken.None)
                        .Where(e => !e.IsDir && !(e.IsHidden && e.IsSystem) && !InboxIntake.IsHelperName(e.Name)).ToList();
                    var names = files.Select(f => f.Name).ToHashSet(_fs.NameComparer);
                    count += files.Count(f => !(f.Name.EndsWith(ReasonSuffix, StringComparison.OrdinalIgnoreCase)
                        && names.Contains(f.Name[..^ReasonSuffix.Length])));
                }
                catch (FsException e) when (e.Error == FsError.NotFound) { }
                catch (FsException e)
                {
                    Log(log, "", StepRun, L.T("Fehlerordner nicht lesbar"), e.Message, target: dir);
                    return null;
                }
            }
            return count;
        }

        // ---------- Hilfen ----------

        bool SamePath(string a, string b) => _fs.NameComparer.Equals(FsPath.Normalize(a), FsPath.Normalize(b));

        static bool SameSha(string a, string b) => a.Length > 0 && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        /// <summary>Beginn des Laufs in der Zeitzone der Uhr (für den Namen des Protokolls).</summary>
        DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), _clock.Zone);

        /// <summary>Kultur für Zahlen: die des Systems, wenn sie zur Sprache des Programms passt, sonst die der Sprache.</summary>
        static CultureInfo Culture()
        {
            CultureInfo c = CultureInfo.CurrentCulture;
            if (c.TwoLetterISOLanguageName == L.Current) return c;
            try { return CultureInfo.GetCultureInfo(L.Current); }
            catch (CultureNotFoundException) { return CultureInfo.InvariantCulture; }
        }

        static string StepRun => L.T("Lauf");
        static string StepIntake => L.T("Eingang");
        static string StepNaming => L.T("Benennung");
        static string StepFiling => L.T("Ablage");
        static string StepArchive => L.T("Archiv");
        static string StepFolder => L.T("Ordner");

        static void Log(RunLog log, string file, string step, string result, string reason, string oldName = "", string newName = "", string target = "")
        {
            try { log.Add(file, step, result, reason, oldName, newName, target); }
            catch (IOException e) { Trace.TraceWarning(@"InboxRunner: Protokollzeile nicht geschrieben: " + e.GetType().Name); }
        }
    }
}
