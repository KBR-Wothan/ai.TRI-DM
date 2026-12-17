using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Die gewählten Dateiaktionen eines bestätigten Plans als <b>ein</b> Auftrag der Warteschlange des Infobereichs (Konzept 5.6.5), aufgezeichnet als
    /// <b>eine</b> Rückgängig-Aktion mit der Herkunft „MCP: {Programm}“ im gemeinsamen Journal (Strg+Z auch im Hauptfenster). Regeln:
    /// <list type="bullet">
    /// <item>Unmittelbar vor jeder Aktion wird sie neu aufgelöst und geprüft (<see cref="FilePlanKind.Resolve"/>: Freigabe, Verknüpfungen, Stempel
    /// ± 2 s, Ziel frei) – sonst übersprungen mit Grund. Gearbeitet wird nur mit den eben aufgelösten vollständigen Pfaden.</item>
    /// <item>Nie überschreiben: Kopieren über <see cref="FileCopier"/> (Teildatei, Konflikt = überspringen über <see cref="AutoSkipPrompt"/>), ein
    /// kopierter Ordner wird selbst angelegt (ein inzwischen entstandener wird nie zusammengeführt), Verschieben und Umbenennen über
    /// <see cref="IFileSystem.Rename"/> ohne Ersetzen; ein belegtes Ziel → „Ziel ist belegt – nichts überschrieben“.</item>
    /// <item>Nie endgültig löschen: Papierkorb über <see cref="IShell.Recycle"/>; Verschieben auf ein anderes Laufwerk kopiert und legt die Quelle
    /// erst danach, nur vollständig kopiert und unverändert, in den Papierkorb.</item>
    /// <item>Gründe nennen nie Pfade: ein Dateifehler wird zu einem festen Text seiner Art (<see cref="ErrorText"/>; die Meldung des Systems
    /// nennt Pfade und bleibt in den Issues des Auftrags, die nur ai.TRI zeigt).</item>
    /// </list>
    /// </summary>
    public sealed class FilePlanJob : Job, ISkippedErrors
    {
        readonly IPlatform _platform;
        readonly Plan _plan;
        readonly IReadOnlyList<PlanAction> _chosen;
        readonly PlanContext _ctx;
        readonly UndoJournal? _undo;
        FsError? _lastError;

        public FilePlanJob(IPlatform p, Plan plan, IReadOnlyList<PlanAction> chosen, PlanContext ctx, UndoJournal? undo)
        {
            ArgumentNullException.ThrowIfNull(p);
            ArgumentNullException.ThrowIfNull(plan);
            ArgumentNullException.ThrowIfNull(chosen);
            ArgumentNullException.ThrowIfNull(ctx);
            _platform = p;
            _plan = plan;
            _chosen = chosen;
            _ctx = ctx;
            _undo = undo;
        }

        public override string Title => L.F("{0}: Plan {1} ({2} Aktionen)", _plan.Client, _plan.Id, _chosen.Count);

        /// <summary>Von <see cref="AutoSkipPrompt"/>: ein übersprungener Dateifehler der laufenden Aktion.</summary>
        public void Skipped(ErrorInfo e) => _lastError = e.Error;

        /// <summary>Fester Text je Art eines Dateifehlers – ohne Pfad, ohne Meldung des Systems.</summary>
        internal static string ErrorText(FsError? e) => e switch
        {
            FsError.NotFound => L.T("Nicht (mehr) vorhanden"),
            FsError.AccessDenied => L.T("Zugriff verweigert"),
            FsError.InUse => L.T("Von einem anderen Programm geöffnet"),
            FsError.PathTooLong => L.T("Pfad zu lang"),
            FsError.DiskFull => L.T("Kein Platz mehr auf dem Datenträger"),
            FsError.AlreadyExists => PlanText.TargetTaken,
            FsError.InvalidName => L.T("Ungültiger Name"),
            FsError.NetworkUnreachable => L.T("Netzlaufwerk nicht erreichbar"),
            FsError.ReadOnlyMedia => L.T("Datenträger ist schreibgeschützt"),
            FsError.NotSupported => L.T("Vom Laufwerk nicht unterstützt"),
            _ => L.T("Fehler beim Ausführen"),
        };

        protected internal override async Task RunAsync(JobContext jctx)
        {
            IFileSystem fs = _platform.Fs;
            var errors = new JobErrors(this, jctx, _platform.Shell);
            var copier = new FileCopier(fs, this, jctx, errors, new CopyDefaults());
            var moveCopier = new FileCopier(fs, this, jctx, errors, new CopyDefaults { Verify = true }, move: true);
            var undo = new UndoRecorder(_undo, Title, PlanText.Origin(_plan.Client));
            var run = new Run(this, fs, jctx, errors, copier, moveCopier, undo);
            try
            {
                foreach (PlanAction a in _chosen)
                {
                    await jctx.WaitIfPausedAsync().ConfigureAwait(false);
                    _lastError = null;
                    (FilePlanKind.Resolved? r, string? reason) = FilePlanKind.Resolve(a, _ctx);
                    jctx.Report(p => p.CurrentFile = r?.SourceShown ?? r?.TargetShown ?? "");
                    if (r == null)
                    {
                        Finish(a, ActionOutcome.Skipped, reason);
                        continue;
                    }
                    await run.OneAsync(a, r).ConfigureAwait(false);
                }
            }
            finally
            {
                // auch nach Abbruch oder Fehler: alles, was geschehen ist, als eine Aktion
                undo.Commit(this, _plan.Id);
            }
        }

        void Finish(PlanAction a, ActionOutcome outcome, string? reason)
        {
            a.Outcome = outcome;
            a.Reason = reason;
            if (outcome != ActionOutcome.Done) AddIssue(new JobIssue(_plan.Id, reason ?? ""));
        }

        /// <summary>Die Ausführung der Aktionen eines Laufs.</summary>
        sealed class Run(FilePlanJob job, IFileSystem fs, JobContext jctx, JobErrors errors, FileCopier copier, FileCopier moveCopier, UndoRecorder undo)
        {
            public async Task OneAsync(PlanAction a, FilePlanKind.Resolved r)
            {
                try
                {
                    switch (r.Op)
                    {
                        case FilePlanKind.Mkdir:
                            Mkdir(a, r.Target!);
                            break;
                        case FilePlanKind.Copy:
                            await CopyAsync(a, r, move: false).ConfigureAwait(false);
                            break;
                        case FilePlanKind.Move:
                            if (fs.SameVolume(r.Source!, FilePlanKind.ExistingAncestor(fs, r.Target!))) MoveWithin(a, r);
                            else await CopyAsync(a, r, move: true).ConfigureAwait(false);
                            break;
                        case FilePlanKind.RenameOp:
                            Rename(a, r.Source!, r.Target!);
                            break;
                        case FilePlanKind.Trash:
                            Trash(a, r.Source!);
                            break;
                    }
                }
                catch (Exception e) when (JobErrors.Classify(e, r.Source ?? r.Target ?? "") is { } fe)
                {
                    Trace.TraceWarning(@"FilePlanJob: " + fe.Error);
                    Fail(a, fe.Error);
                }
            }

            void Done(PlanAction a) => job.Finish(a, ActionOutcome.Done, null);

            void Skip(PlanAction a, string reason) => job.Finish(a, ActionOutcome.Skipped, reason);

            void Fail(PlanAction a, FsError? error)
            {
                if (error == FsError.AlreadyExists) Skip(a, PlanText.TargetTaken);
                else job.Finish(a, ActionOutcome.Failed, ErrorText(error));
            }

            void Fail(PlanAction a, string reason) => job.Finish(a, ActionOutcome.Failed, reason);

            /// <summary>
            /// Legt die fehlenden Ordner bis <paramref name="dir"/> an (äußere zuerst) und zeichnet den obersten neuen als „angelegt“ auf, wo es einen
            /// Papierkorb gibt (die Rücknahme löscht nie endgültig; ohne bleibt der leere Ordner nach Strg+Z stehen). Eine Datei oder Verknüpfung
            /// im Weg: <see cref="FsError.AlreadyExists"/>. Gibt die neu angelegten zurück.
            /// </summary>
            List<string> EnsureDirs(string dir)
            {
                var missing = new List<string>();
                string? p = dir;
                while (p != null)
                {
                    FileEntry? e = fs.Stat(p);
                    if (e != null)
                    {
                        if (!e.IsDir || e.IsLink) throw JobErrors.AlreadyExists(p);
                        break;
                    }
                    missing.Add(p);
                    p = FsPath.Parent(p);
                }
                missing.Reverse();
                var created = new List<string>();
                try
                {
                    foreach (string m in missing)
                    {
                        try
                        {
                            fs.CreateDirectory(m);
                            created.Add(m);
                        }
                        catch (FsException x) when (x.Error == FsError.AlreadyExists && fs.Stat(m) is { IsDir: true, IsLink: false })
                        {
                            // eben von jemand anderem angelegt: recht so, aber nicht unserer
                        }
                    }
                }
                finally
                {
                    if (created.Count > 0 && FilePlanKind.CanRecycle(job._ctx, created[0])) undo.AddAt(fs, UndoStepKind.Created, "", created[0]);
                }
                return created;
            }

            void Mkdir(PlanAction a, string target)
            {
                List<string> created = EnsureDirs(target);
                if (created.Count == 0 || !fs.NameComparer.Equals(created[^1], target)) Skip(a, PlanText.TargetTaken);
                else Done(a);
            }

            void Rename(PlanAction a, string from, string to)
            {
                fs.Rename(from, to, replace: false);
                undo.AddAt(fs, UndoStepKind.Moved, from, to);
                Done(a);
            }

            void MoveWithin(PlanAction a, FilePlanKind.Resolved r)
            {
                EnsureDirs(FsPath.Parent(r.Target!)!);
                Rename(a, r.Source!, r.Target!);
            }

            /// <summary>
            /// Kopiert Datei oder Ordner an das Ziel; mit <paramref name="move"/> danach die Quelle in den Papierkorb – nur, wenn alles kopiert ist und
            /// die Quelle sich dabei nicht geändert hat (sonst bleibt sie, die Kopie auch).
            /// </summary>
            async Task CopyAsync(PlanAction a, FilePlanKind.Resolved r, bool move)
            {
                string src = r.Source!, target = r.Target!;
                FileEntry entry = r.Entry!;
                string parent = FsPath.Parent(target)!, name = FsPath.Name(target);
                EnsureDirs(parent);
                FileCopier c = move ? moveCopier : copier;
                TreeStamp? treeBefore = move && entry.IsDir ? TreeStamp.Of(fs, src, jctx.Token) : null;
                int issues = job.Issues.Count, links = 0;
                if (!entry.IsDir)
                {
                    FileCopyResult? copied = await c.CopyFileAsync(src, entry, parent, name).ConfigureAwait(false);
                    if (copied == null)
                    {
                        if (job._lastError is { } err && err != FsError.AlreadyExists) Fail(a, err);
                        else Skip(a, PlanText.TargetTaken);
                        return;
                    }
                    undo.AddAt(fs, UndoStepKind.Copied, src, copied.TargetPath);
                }
                else
                {
                    // den obersten Ordner selbst anlegen: ein inzwischen entstandener wird nie zusammengeführt
                    try
                    {
                        fs.CreateDirectory(target);
                    }
                    catch (FsException x) when (x.Error == FsError.AlreadyExists)
                    {
                        Skip(a, PlanText.TargetTaken);
                        return;
                    }
                    // gleich aufzeichnen (der Stempel des Ordners wird beim Schreiben neu genommen): auch nach Abbruch nimmt Strg+Z ihn zurück
                    undo.AddAt(fs, UndoStepKind.Copied, src, target);
                    CopyPlan plan = await CopyPlan.BuildAsync(fs, jctx, errors, job, [src], move).ConfigureAwait(false);
                    // Dateiverknüpfungen nicht mitkopieren: Lesen folgte ihnen, ihr Ziel (womöglich außerhalb der Freigaben) käme als Datei in
                    // die Freigabe. Als „nicht lesbar“ markiert legt der Kopierer sie nicht an; der Lauf ist dann unvollständig (Verschieben: die
                    // Quelle bleibt).
                    links = 0;
                    foreach (PlanItem it in plan.Items)
                    {
                        if (it.Entry.IsDir || !it.Entry.IsLink) continue;
                        it.Unreadable = true;
                        links++;
                        job.AddIssue(new JobIssue(it.SourcePath, L.T("Verknüpfung – nicht mitkopiert")));
                    }
                    if (plan.Items.Count > 0)
                    {
                        PlanItem top = plan.Items[0];
                        plan.Items[0] = new PlanItem
                        {
                            SourcePath = top.SourcePath, Entry = top.Entry, Name = name, Parent = -1, SourceIndex = top.SourceIndex,
                            Unreadable = top.Unreadable,
                        };
                        await c.ExecuteAsync(plan, parent).ConfigureAwait(false);
                    }
                }
                if (links > 0)
                {
                    Fail(a, move ? L.T("Enthält Verknüpfungen – nicht mitkopiert, die Quelle bleibt") : L.T("Enthält Verknüpfungen – nicht mitkopiert"));
                    return;
                }
                if (job.Issues.Count > issues || job._lastError != null)
                {
                    Fail(a, move ? L.T("Nicht vollständig kopiert – die Quelle bleibt") : L.T("Nicht vollständig kopiert"));
                    return;
                }
                if (!move)
                {
                    Done(a);
                    return;
                }
                // Quelle unverändert? Erst dann in den Papierkorb
                FileEntry? now = fs.Stat(src);
                bool unchanged = now != null && FileStamp.From(now).Matches(FileStamp.From(entry))
                    && (treeBefore == null || TreeStamp.Of(fs, src, jctx.Token).Matches(treeBefore));
                if (!unchanged)
                {
                    Fail(a, L.T("Kopiert; die Quelle wurde dabei geändert und bleibt"));
                    return;
                }
                if (!Recycle(src))
                {
                    Fail(a, L.T("Kopiert; die Quelle ließ sich nicht in den Papierkorb legen und bleibt"));
                    return;
                }
                Done(a);
            }

            void Trash(PlanAction a, string path)
            {
                if (!FilePlanKind.CanRecycle(job._ctx, path))
                {
                    Skip(a, L.T("Kein Papierkorb – über MCP nicht möglich"));
                    return;
                }
                if (Recycle(path)) Done(a);
                else Fail(a, job._lastError ?? FsError.Other);
            }

            /// <summary>In den Papierkorb; aufgezeichnet nur, wenn der Pfad danach wirklich weg ist. False: liegt noch da (Grund in <c>_lastError</c>).</summary>
            bool Recycle(string path)
            {
                DateTime before = DateTime.UtcNow;
                IReadOnlyList<RecycleFailure> failed = job._platform.Shell.Recycle([path]);
                if (failed.Count > 0)
                {
                    job._lastError = failed[0].Error;
                    job.AddIssue(new JobIssue(path, failed[0].Message));
                    return false;
                }
                if (fs.Stat(path) != null)
                {
                    job._lastError = FsError.Other;
                    return false;
                }
                undo.Add(new UndoStep(UndoStepKind.Recycled, path, "", null, before));
                return true;
            }
        }
    }
}
