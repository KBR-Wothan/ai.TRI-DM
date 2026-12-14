using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Aitri.Inbox
{
    /// <summary>
    /// Job-Fenster, Speichern und was danach kommt (Konzept 5.1, 5.3, 5.6): Prüfung, UNC-Pfade, Vorautorisierung, Folgen mit „verschieben /
    /// liegen lassen“, Speichern, Verschieben über die Warteschlange, Autostart, Neu-Einlesen des Archivs mit Fortschritt (abbrechbar),
    /// Absender-Erstbefüllung; dazu Absenderliste und Gelerntes. Datei-, Netz- und Systemzugriffe nur im Hintergrund.
    /// </summary>
    public partial class JobWindow
    {

        CancellationTokenSource? _reading;
        Task? _readTask;

        /// <summary>
        /// Speichern: Felder prüfen (Pflicht, Ordner, Vorlage, Uhrzeit), Vorautorisierung sicherstellen, im Hintergrund Netzlaufwerke in
        /// UNC-Pfade auflösen und Ordner und Namen prüfen sowie die Folgen ermitteln; bei Ordnern mit Dateien „verschieben“ oder „liegen lassen“
        /// fragen; bei einem bestehenden Job die Folgen zeigen (Speichern / Zurück); dann speichern und das Weitere anstoßen.
        /// </summary>
        async Task SaveAsync()
        {
            if (_readOnly || _host is not { } host) return;
            await _preauthChain;   // eine Rückfrage zur Erlaubnis (samt Speichern der Zustimmung) zuerst zu Ende
            if (_busy > 0 || IsClosed) return;
            PullTexts();
            SetBusy(true);
            try
            {
                await SaveCoreAsync(host);
            }
            finally { SetBusy(false); }
        }

        async Task SaveCoreAsync(IJobWindowHost host)
        {
            IPlatform platform = host.Platform;
            StringComparer names = platform.Fs.NameComparer;
            if (LocalProblem(Prepared(), names) is { } local)
            {
                ShowStatus(local, error: true);
                return;
            }

            // Erlaubnis: Zeitplan oder Automatik an, aber nicht (mehr) gedeckt – jetzt fragen; abgelehnt: Schalter aus, gespeichert wird trotzdem
            var notes = new List<string>();
            if (!await EnsurePreauthAsync()) notes.Add(L.T("Zeitplan, „Beim Öffnen prüfen“ und automatisches Ablegen sind aus – ohne Erlaubnis läuft der Job nicht ohne Fenster."));

            InboxJob job = Prepared();
            InboxJob? before = _baseline?.Clone();
            string? oldName = _oldName;
            JobStore store = host.Jobs;
            KiSettings ki = host.KiSettings;
            ShowStatus(L.T("Wird geprüft …"), error: false);
            (string? Problem, IReadOnlyList<JobChange> Changes, IReadOnlyList<string> Occupied) check;
            try
            {
                check = await Task.Run<(string? Problem, IReadOnlyList<JobChange> Changes, IReadOnlyList<string> Occupied)>(() =>
                {
                    ToUnc(job, platform.Integration);
                    string? problem = JobChanges.Validate(job, names) ?? store.Validate(job, oldName);
                    if (problem != null) return (problem, Array.Empty<JobChange>(), Array.Empty<string>());
                    return (null, JobChanges.Describe(before, job, platform.Fs, ki), JobChanges.Occupied(before, job, platform.Fs));
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ShowStatus(L.F("Der Job ließ sich nicht prüfen: {0}", e.Message), error: true);
                return;
            }
            ShowPaths(job);
            if (check.Problem != null)
            {
                ShowStatus(check.Problem, error: true);
                return;
            }

            // I1: neue Ordner, in denen schon Dateien liegen (z. B. der Desktop als Eingang) – vorher fragen, mit Zahl und Folge; Standard „Zurück“
            if (check.Occupied.Count > 0)
            {
                string question = string.Join("\n", check.Occupied) + "\n" + L.T("Trotzdem speichern?");
                bool go = await AskAsync(question, L.T("_Speichern"), L.T("_Zurück"), yesIsDefault: false);
                if (IsClosed) return;
                if (!go)
                {
                    ShowStatus(L.T("Nicht gespeichert."), error: false);
                    return;
                }
            }

            // Ordner mit Dateien: verschieben (Warteschlange) oder liegen lassen; beide vermerken den bisherigen Ordner, wenn das geht (R37: was der
            // Auftrag nicht verschiebt, arbeitet der Job dort weiter ab). Angeboten wird nur, was den Job gültig lässt – vor der Frage geprüft (M6):
            // ginge „liegen lassen“ nicht (schon ein anderer vermerkt, oder ungültig), gibt es nur „verschieben“ (ohne Vermerk), mit dem Grund
            var moves = new List<JobChange>();
            foreach (JobChange c in check.Changes)
            {
                if (c.OldDir == null || c.NewDir == null || before == null)
                {
                    notes.Add(c.Message);
                    continue;
                }
                string? keepProblem = JobChanges.KeepProblem(before, job, c, names);
                bool canKeep = keepProblem == null;
                string question = c.Message + "\n" + (canKeep
                    ? L.F("In den neuen Ordner „{0}“ verschieben oder im bisherigen liegen lassen? Liegen gelassene Dateien arbeitet der Job dort weiter ab, bis der Ordner leer ist.", c.NewDir)
                    : L.F("Liegen lassen geht hier nicht: {0} Die Dateien lassen sich deshalb nur nach „{1}“ verschieben.", keepProblem!, c.NewDir));
                if (names.Equals(FsPath.Normalize(c.OldDir), FsPath.Normalize(before.TransferPath())))
                    question += "\n" + L.T("Verschobene Belege werden neu vorgeschlagen.");
                bool move = await AskAsync(question, L.T("_Verschieben"), canKeep ? L.T("_Liegen lassen") : L.T("_Zurück"), yesIsDefault: false);
                if (IsClosed) return;
                if (!move && !canKeep)
                {
                    ShowStatus(L.T("Nicht gespeichert."), error: false);
                    return;
                }
                if (move) moves.Add(c);
                notes.Add(JobChanges.Decide(before, job, c, move, names) ?? c.Message);
            }
            // nur noch zur Sicherheit: die Vermerke sind vorab geprüft (KeepProblem), der Job bleibt gültig
            if (JobChanges.Validate(job, names) is { } legacyProblem)
            {
                ShowStatus(legacyProblem, error: true);
                return;
            }

            // Meldung mit den Folgen (bestehender Job)
            if (before != null && notes.Count > 0)
            {
                string text = L.T("Speichern hat diese Folgen:") + "\n" + string.Join("\n", notes.Select(n => @"• " + n));
                if (!await AskAsync(text, L.T("_Speichern"), L.T("_Zurück"), yesIsDefault: true) || IsClosed)
                {
                    ShowStatus(L.T("Nicht gespeichert."), error: false);
                    return;
                }
            }

            ShowStatus(L.T("Wird gespeichert …"), error: false);
            try
            {
                await Task.Run(() => store.Save(job, oldName));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                ShowStatus(L.F("Der Job wurde nicht gespeichert: {0}", e.Message), error: true);
                return;
            }
            Saved = job.Clone();
            _baseline = job.Clone();
            _oldName = job.Name;
            _consentForNewJob = false;
            _draft = job.Clone();
            Fill();
            MarkClean();
            // ein neuer Job hatte keine Meldung „Speichern / Zurück“: seine Folgen stehen in der Statuszeile (M2) – auch eine eben abgelehnte Erlaubnis
            ShowStatus(before == null && notes.Count > 0 ? L.T("Gespeichert.") + " " + string.Join(" ", notes) : L.T("Gespeichert."), error: false);

            foreach (JobChange m in moves) await EnqueueMoveAsync(host, m, job, before);
            _ = host.ApplyAutostartAsync();
            if (JobChanges.NeedsReindex(before, job, names)) StartReading(job, offerSeeding: before == null && job.SendersOf == null);
        }

        /// <summary>Kopie des Entwurfs zum Speichern: Name und Pfade ohne Leerraum außen, Pfade einheitlich geschrieben.</summary>
        InboxJob Prepared()
        {
            InboxJob j = _draft.Clone();
            j.Name = (j.Name ?? "").Trim();
            static string P(string? path)
            {
                string p = (path ?? "").Trim();
                return p.Length == 0 ? "" : FsPath.Normalize(FsPath.AnchorDrive(p));
            }
            j.InputDir = P(j.InputDir);
            j.ArchiveRoot = P(j.ArchiveRoot);
            j.TransferDir = P(j.TransferDir);
            j.ErrorDir = P(j.ErrorDir);
            j.OriginalsDir = P(j.OriginalsDir);
            j.OcrLanguages = (j.OcrLanguages ?? "").Trim();
            return j;
        }

        /// <summary>Was sich ohne Dateizugriff prüfen lässt: Ordner (<see cref="JobChanges.Validate"/>), Vorlage, Uhrzeit, Sprachen.</summary>
        string? LocalProblem(InboxJob j, StringComparer names)
        {
            if (JobChanges.Validate(j, names) is { } folders) return folders;
            if (NamingTemplate.Check(j.Naming.Template) is { } template) return L.F("Die Vorlage ist fehlerhaft: {0}", template);
            if (j.Schedule.Kind == ScheduleKind.DailyAt && _atInvalid) return L.T("Bitte die Uhrzeit als hh:mm eingeben, z. B. 07:30.");
            if (j.OcrLanguages.Length == 0) return L.T("Bitte mindestens eine Sprache der Texterkennung angeben, z. B. deu+eng.");
            return null;
        }

        /// <summary>Laufwerksbuchstaben verbundener Netzlaufwerke als UNC-Pfade (der Zeitplan-Lauf hängt so nicht an verbundenen Laufwerken). Hintergrund.</summary>
        static void ToUnc(InboxJob j, ISystemIntegration system)
        {
            static string U(ISystemIntegration s, string p) => p.Length == 0 ? p : FsPath.Normalize(s.ToUncPath(p));
            j.InputDir = U(system, j.InputDir);
            j.ArchiveRoot = U(system, j.ArchiveRoot);
            j.TransferDir = U(system, j.TransferDir);
            j.ErrorDir = U(system, j.ErrorDir);
            j.OriginalsDir = U(system, j.OriginalsDir);
        }

        /// <summary>Die geprüften (ggf. UNC-)Pfade in Entwurf und Felder – das Fenster zeigt, was gespeichert wird.</summary>
        void ShowPaths(InboxJob j)
        {
            _draft.InputDir = j.InputDir;
            _draft.ArchiveRoot = j.ArchiveRoot;
            _draft.TransferDir = j.TransferDir;
            _draft.ErrorDir = j.ErrorDir;
            _draft.OriginalsDir = j.OriginalsDir;
            _updating = true;
            try
            {
                InputBox.Text = j.InputDir;
                ArchiveBox.Text = j.ArchiveRoot;
                TransferBox.Text = j.TransferDir;
                ErrorBox.Text = j.ErrorDir;
                OriginalsBox.Text = j.OriginalsDir;
            }
            finally { _updating = false; }
        }

        /// <summary>
        /// „Verschieben“: die Dateien des bisherigen Ordners als Auftrag in die Warteschlange (den neuen Ordner legt das Fenster bei Bedarf an).
        /// Beim Ordner der Originale nehmen die verschobenen Originale ihren Vermerk (Originale.json) mit an den neuen Ort – nur die, die vorher
        /// vermerkt waren (I1: nur sie laufen ab); gilt ab dem Verschieben.
        /// </summary>
        async Task EnqueueMoveAsync(IJobWindowHost host, JobChange m, InboxJob job, InboxJob? before)
        {
            IFileSystem fs = host.Platform.Fs;
            string from = m.OldDir!, to = m.NewDir!;
            bool originals = before != null && fs.NameComparer.Equals(FsPath.Normalize(from), FsPath.Normalize(before.OriginalsPath()));
            try
            {
                string jobDir = host.Jobs.DirOf(job.Name);
                (IReadOnlyList<string> files, IReadOnlyCollection<string> recorded) = await Task.Run(() =>
                {
                    EnsureDir(fs, to);
                    IReadOnlyList<string> list = JobChanges.FilesIn(fs, from);
                    return (list, originals ? ExpiredOriginals.Recorded(fs, jobDir, list) : (IReadOnlyCollection<string>)[]);
                });
                if (files.Count == 0) return;
                Action<IReadOnlyList<(string From, string To)>>? moved = recorded.Count == 0 ? null : pairs =>
                {
                    try { ExpiredOriginals.RecordMoved(fs, jobDir, recorded, pairs, DateTime.UtcNow); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        // ohne Vermerk laufen die verschobenen Originale nicht ab – die sichere Richtung
                        System.Diagnostics.Trace.TraceWarning(@"JobWindow: Originale nicht vermerkt: " + e.GetType().Name);
                    }
                };
                host.EnqueueMove(files, to, moved);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                ShowStatus(L.F("Die Dateien aus „{0}“ ließen sich nicht verschieben: {1} – sie liegen noch dort.", from, e.Message), error: true);
            }
        }

        /// <summary>Legt den Ordner samt fehlender übergeordneter an (Hintergrund).</summary>
        static void EnsureDir(IFileSystem fs, string dir)
        {
            if (fs.Stat(dir) is { IsDir: true }) return;
            if (FsPath.Parent(dir) is { } parent) EnsureDir(fs, parent);
            fs.CreateDirectory(dir);
        }

        // ---------- Archiv einlesen, Erstbefüllung ----------

        /// <summary>
        /// Liest den Archivbestand im Hintergrund neu ein (Fortschritt, „Einlesen abbrechen“); danach bei einem neuen Job die Erstbefüllung. Ein
        /// noch laufendes Einlesen wird abgebrochen und endet still: Fortschritt, Statuszeile und gespeicherter Bestand gehören nur dem jeweils
        /// letzten (M4). Das Ergebnis kommt hinter den Text vom Speichern in die Statuszeile.
        /// </summary>
        void StartReading(InboxJob job, bool offerSeeding)
        {
            _reading?.Cancel();
            var cts = new CancellationTokenSource();
            _reading = cts;
            _readTask = ReadArchiveAsync(job, offerSeeding, cts);
        }

        async Task ReadArchiveAsync(InboxJob job, bool offerSeeding, CancellationTokenSource cts)
        {
            if (_host is not { } host) return;
            bool Current() => ReferenceEquals(_reading, cts);
            IFileSystem fs = host.Platform.Fs;
            string jobDir = host.Jobs.DirOf(job.Name);
            CancellationToken ct = cts.Token;
            var progress = new LatestCount(Dispatcher.UIThread, n =>
            {
                if (Current()) ReadText.Text = L.F("Archiv wird eingelesen … {0} Dateien", n);
            });
            ReadText.Text = L.T("Archiv wird eingelesen …");
            ReadPanel.IsVisible = true;
            ArchiveIndex? index = null;
            try
            {
                index = await ArchiveIndex.BuildAsync(fs, FsPath.Normalize(job.ArchiveRoot), job.Excluded, job.Naming.Template, null, progress, ct);
                ct.ThrowIfCancellationRequested();   // abgelöst, abgebrochen oder Fenster zu: nichts mehr speichern
                ArchiveIndex built = index;
                await Task.Run(() => built.Save(jobDir));
                if (Current())
                {
                    AppendStatus(L.F("Archiv eingelesen: {0} in {1} Ordnern.", index.Files.Count == 1 ? L.T("1 Datei") : L.F("{0} Dateien", index.Files.Count), index.Folders.Count)
                        + (index.Skipped.Count > 0 ? " " + L.F("Nicht lesbar: {0}", Format.Names(index.Skipped.ToList())) : ""), error: index.Skipped.Count > 0);
                    _examples = index.Files.Where(f => !string.IsNullOrWhiteSpace(f.Sender)).Take(2).ToList();
                    if (!IsClosed) ShowTemplate();
                }
            }
            catch (OperationCanceledException)
            {
                index = null;
                if (Current()) AppendStatus(L.T("Einlesen abgebrochen – der nächste Lauf liest das Archiv ein."), error: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                index = null;
                if (Current()) AppendStatus(L.F("Das Archiv ließ sich nicht einlesen: {0}", e.Message), error: true);
            }
            finally
            {
                if (Current())
                {
                    ReadPanel.IsVisible = false;
                    _reading = null;
                }
                cts.Dispose();
            }
            if (offerSeeding && index != null && !IsClosed) await SeedSendersAsync(job, jobDir, index);
        }

        /// <summary>Hängt an die Statuszeile an (Ergebnis des Einlesens hinter dem Text vom Speichern); ein Fehler färbt sie.</summary>
        void AppendStatus(string text, bool error)
        {
            string now = StatusMessage;
            ShowStatus(now.Length == 0 ? text : now + " " + text, error || StatusIsError);
        }

        /// <summary>
        /// Fortschritt des Einlesens aus dem Hintergrund: merkt nur die letzte Zahl und hat höchstens eine Anzeige auf dem UI-Thread ausstehend –
        /// die zeigt dann die neueste. So geht keine letzte Zahl verloren, und viele Meldungen fluten die Oberfläche nicht.
        /// </summary>
        sealed class LatestCount(Dispatcher ui, Action<int> show) : IProgress<int>
        {
            int _value, _queued;

            public void Report(int value)
            {
                Volatile.Write(ref _value, value);
                if (Interlocked.Exchange(ref _queued, 1) == 1) return;
                ui.Post(() =>
                {
                    Volatile.Write(ref _queued, 0);
                    show(Volatile.Read(ref _value));
                }, DispatcherPriority.Background);
            }
        }

        /// <summary>Absender-Erstbefüllung (Konzept 5.6): Gruppen aus dem Archiv zur Auswahl; die gewählten kommen in die eigene Liste des Jobs.</summary>
        async Task SeedSendersAsync(InboxJob job, string jobDir, ArchiveIndex index)
        {
            IReadOnlyList<SenderGroup> groups = await Task.Run(() => SenderSeeding.Groups(index));
            if (IsClosed) return;
            if (groups.Count == 0)
            {
                AppendStatus(L.T("Im Archiv wurden keine Absender gefunden."), error: false);
                return;
            }
            if (Owner() is not { } owner) return;
            if (await OverlayWindow.ShowAsync(owner, new SenderSeedDialog(groups)) is not IReadOnlyList<(string Long, string Short)> chosen) return;
            JobSenders senders = JobSenders.For(job, jobDir);
            SetBusy(true);
            try
            {
                var (added, kept, skipped) = await Task.Run(() =>
                {
                    SenderList baseline = senders.Load();
                    SenderList edited = baseline.Clone();
                    var counts = SenderSeedDialog.AddNew(edited, chosen);
                    senders.Save(edited, baseline);
                    return counts;
                });
                AppendStatus(SenderSeedDialog.Summary(added, kept, skipped), error: skipped > 0);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                AppendStatus(L.F("Die Absenderliste ließ sich nicht speichern: {0}", e.Message), error: true);
            }
            finally { SetBusy(false); }
        }

        // ---------- Absenderliste, Gelerntes ----------

        /// <summary>
        /// Absenderliste des Jobs (die eigene oder, mit „Welche Absenderliste“, die eines anderen Jobs) im <see cref="SenderListDialog"/> –
        /// mit „Aus dem Archiv …“ aus dem Archivbestand dieses Jobs; gespeichert dreifach zusammengeführt (<see cref="JobSenders.Save"/>).
        /// </summary>
        async Task EditSendersAsync()
        {
            if (_busy > 0 || _oldName == null || _readOnly || _host is not { } host || Owner() is not { } owner) return;
            string dir = host.Jobs.DirOf(_oldName);
            JobSenders senders = JobSenders.For(_draft, dir);
            SenderList baseline;
            SetBusy(true);
            try
            {
                baseline = await Task.Run(senders.Load);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ShowStatus(L.F("Die Absenderliste ließ sich nicht lesen: {0}", e.Message), error: true);
                return;
            }
            finally { SetBusy(false); }
            var dialog = new SenderListDialog(baseline,
                () => Task.Run<IReadOnlyList<SenderGroup>?>(() => ArchiveIndex.Load(dir) is { } index ? SenderSeeding.Groups(index) : null));
            if (await OverlayWindow.ShowAsync(owner, dialog) is not SenderList edited || IsClosed) return;
            SetBusy(true);
            try
            {
                await Task.Run(() => senders.Save(edited, baseline));
                ShowStatus(L.T("Absenderliste gespeichert."), error: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                ShowStatus(L.F("Die Absenderliste ließ sich nicht speichern: {0}", e.Message), error: true);
            }
            finally { SetBusy(false); }
        }

        /// <summary>„Benennung für alle Jobs …“: eigenes Fenster (<see cref="NamingSettingsDialog"/>); gespeichert gilt sie sofort auch hier.</summary>
        async Task EditNamingAsync()
        {
            if (_busy > 0 || _host is not { } host || Owner() is not { } owner) return;
            NamingProfile? saved = await NamingSettingsDialog.EditAsync(owner, new NamingStore(new SettingsStore(host.Jobs.Place)), ShowStatus);
            if (saved != null && !IsClosed) TakeNaming(saved);
        }

        /// <summary>Die Benennung für alle Jobs in den Entwurf (sie gehört nicht zum Job: zählt nicht als ungespeicherte Änderung).</summary>
        void TakeNaming(NamingProfile naming)
        {
            bool clean = !Dirty;
            _draft.Naming = naming.Clone();
            if (_baseline != null) _baseline.Naming = naming.Clone();
            if (clean) MarkClean();
            ShowTemplate();
            ShowKi();
        }

        /// <summary>Fenster „Gelernt“ des gespeicherten Jobs.</summary>
        async Task ShowLearnedAsync()
        {
            if (_busy > 0 || _oldName == null || _baseline == null || _host is not { } host || Owner() is not { } owner) return;
            var window = new LearnedWindow(_oldName, new LearnedStore(host.Jobs.DirOf(_oldName)), _baseline.ArchiveRoot, host.Platform.Fs.NameComparer);
            await OverlayWindow.ShowAsync(owner, window);
        }
    }
}
