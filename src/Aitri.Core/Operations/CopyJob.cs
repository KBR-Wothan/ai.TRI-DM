using System.Collections.Generic;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Kopiert Dateien und Ordner in einen Zielordner: prüfen (<see cref="OpChecks"/>), planen, Platz prüfen, dann je Datei über
    /// <see cref="FileCopier"/> (Teildatei, Konflikte, Fehler, Prüfsumme). Ein Ordner am Ziel wird zusammengeführt, Konflikte
    /// gibt es nur je Datei. <see cref="CopyRequest.Move"/> wird hier nicht beachtet – Verschieben ist ein eigener Auftrag.
    /// Mit Journal (und <see cref="CopyRequest.RecordUndo"/>) wird der Auftrag als eine Rückgängig-Aktion aufgezeichnet.
    /// </summary>
    public sealed class CopyJob : Job
    {
        readonly IPlatform _platform;
        readonly UndoJournal? _undo;

        public CopyJob(IPlatform p, CopyRequest r, UndoJournal? undo = null)
        {
            _platform = p;
            _undo = undo;
            Request = r;
        }

        public CopyRequest Request { get; }

        public override string Title => L.F("Kopieren nach {0}", Request.TargetDir);

        protected internal override async Task RunAsync(JobContext ctx)
        {
            IFileSystem fs = _platform.Fs;
            // auch hier, nicht nur im Befehl: ein Auftrag, der in sich selbst kopieren würde, fasst nichts an
            string? invalid = OpChecks.Validate(Request.Sources, Request.TargetDir, fs.NameComparer);
            if (invalid != null)
            {
                AddIssue(new JobIssue(Request.TargetDir, invalid));
                throw new JobAbortedException();
            }
            var errors = new JobErrors(this, ctx, _platform.Shell);
            CopyPlan plan = await CopyPlan.BuildAsync(fs, ctx, errors, this, Request.Sources).ConfigureAwait(false);
            if (!await plan.ConfirmSpaceAsync(fs, ctx, this, Request.TargetDir).ConfigureAwait(false)) ctx.CancelSelf();
            var copier = new FileCopier(fs, this, ctx, errors, Request.Options);
            var undo = new UndoRecorder(Request.RecordUndo ? _undo : null, Title, UndoRecorder.UserOrigin);
            var copied = new HashSet<PlanItem>();
            try
            {
                await copier.ExecuteAsync(plan, Request.TargetDir, (it, r) =>
                {
                    if (r.Replaced) undo.NoteOverwritten();
                    else copied.Add(it);
                    return Task.CompletedTask;
                }).ConfigureAwait(false);
            }
            finally
            {
                // auch nach Abbruch oder Fehler: was bis dahin entstanden ist
                Record(undo, fs, plan, copier, copied);
            }
        }

        /// <summary>
        /// Eine Aktion für den ganzen Auftrag: je oberstem neu entstandenen Eintrag ein Schritt <see cref="UndoStepKind.Copied"/> (ein neu
        /// angelegter Ordner steht für alles darin; beim Hineinkopieren in einen vorhandenen je neue Datei bzw. neuer Unterordner). Gab es den
        /// Zielordner noch nicht, ist sein oberster neu angelegter Ordner der einzige Schritt (<see cref="UndoStepKind.Created"/>).
        /// Überschriebene Ziele werden nicht aufgezeichnet. Stempel nach dem Auftrag (Ordner ändern sich, solange hineinkopiert wird).
        /// </summary>
        void Record(UndoRecorder undo, IFileSystem fs, CopyPlan plan, FileCopier copier, HashSet<PlanItem> copied)
        {
            if (copier.CreatedTargetRoot is { } root) undo.AddAt(fs, UndoStepKind.Created, "", root);
            else
            {
                foreach (PlanItem it in plan.Topmost(x => x.TargetPath != null && (x.Entry.IsDir ? x.Created : copied.Contains(x))))
                    undo.AddAt(fs, UndoStepKind.Copied, it.SourcePath, it.TargetPath!);
            }
            undo.Commit();
            if (undo.Failure != null) AddIssue(new JobIssue(Request.TargetDir, undo.Failure));
        }
    }
}
