using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Kopiert Dateien und Ordner in einen Zielordner: prüfen (<see cref="OpChecks"/>), planen, Platz prüfen, dann je Datei über
    /// <see cref="FileCopier"/> (Teildatei, Konflikte, Fehler, Prüfsumme). Ein Ordner am Ziel wird zusammengeführt, Konflikte
    /// gibt es nur je Datei. <see cref="CopyRequest.Move"/> wird hier nicht beachtet – Verschieben ist ein eigener Auftrag.
    /// Mit Unterordnern (<see cref="CopyRequest.TargetSubdirs"/>, „Ordnerstruktur beibehalten“ aus einem Listen-Tab) kommt jede Quelle in
    /// ihren eigenen Zielordner (<see cref="CopyRequest.TargetFor"/>); fehlende werden angelegt.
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
            string? invalid = OpChecks.Validate(Request, fs);
            if (invalid != null)
            {
                AddIssue(new JobIssue(Request.TargetDir, invalid));
                throw new JobAbortedException();
            }
            var errors = new JobErrors(this, ctx, _platform.Shell);
            CopyPlan plan = await CopyPlan.BuildAsync(fs, ctx, errors, this, Request.Sources).ConfigureAwait(false);
            Func<int, string>? targetFor = Request.TargetSubdirs != null ? Request.TargetFor : null;
            if (!await plan.ConfirmSpaceAsync(fs, ctx, this, Request.TargetDir, targetFor).ConfigureAwait(false)) ctx.CancelSelf();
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
                }, targetFor).ConfigureAwait(false);
            }
            finally
            {
                // auch nach Abbruch oder Fehler: was bis dahin entstanden ist
                Record(undo, fs, plan, copier, copied);
            }
        }

        /// <summary>So viele oberste Einträge in neu angelegten Zielordnern zeichnet <see cref="Record"/> einzeln auf; mehr: nur den Ordner.</summary>
        internal const int MaxItemsInCreated = 200;

        /// <summary>
        /// Eine Aktion für den ganzen Auftrag. Zuerst je oberstem Ordner, den das Anlegen der Zielordner neu angelegt hat, ein Schritt
        /// <see cref="UndoStepKind.Created"/> (<see cref="FileCopier.CreatedRoots"/>: der Zielordner selbst, wenn es ihn noch nicht gab, sonst
        /// mit Ordnerstruktur jeder neue Unterordner – er steht für alles darin; ein vorhandener, in den nur hineinkopiert wurde, nicht). Dann
        /// für alles außerhalb davon je oberstem neu entstandenen Eintrag ein Schritt <see cref="UndoStepKind.Copied"/> (ein neu angelegter
        /// Ordner steht für alles darin; beim Hineinkopieren in einen vorhandenen je neue Datei bzw. neuer Unterordner). Die obersten Einträge in den neu angelegten
        /// Ordnern kommen ebenfalls als <see cref="UndoStepKind.Copied"/> dazu (bis <see cref="MaxItemsInCreated"/>), damit die Rücknahme sie
        /// einzeln entfernen und einen Ordner mit Fremdem darin stehen lassen kann. Überschriebene Ziele werden nicht aufgezeichnet. Stempel nach dem Auftrag (Ordner ändern sich, solange hineinkopiert wird).
        /// </summary>
        void Record(UndoRecorder undo, IFileSystem fs, CopyPlan plan, FileCopier copier, HashSet<PlanItem> copied)
        {
            IReadOnlyList<string> roots = copier.CreatedRoots;
            foreach (string root in roots) undo.AddAt(fs, UndoStepKind.Created, "", root);
            bool InRoot(string path)
            {
                foreach (string root in roots)
                    if (FsPath.IsSameOrInside(root, path, fs.NameComparer)) return true;
                return false;
            }
            bool IsNew(PlanItem x) => x.TargetPath != null && (x.Entry.IsDir ? x.Created : copied.Contains(x));
            foreach (PlanItem it in plan.Topmost(x => IsNew(x) && !InRoot(x.TargetPath!)))
                undo.AddAt(fs, UndoStepKind.Copied, it.SourcePath, it.TargetPath!);
            // auch die obersten Einträge in den neu angelegten Ordnern (bis MaxItemsInCreated): so kann die Rücknahme sie einzeln entfernen und
            // einen Ordner, in dem seither Fremdes liegt, mit diesem stehen lassen (UndoPlanner, Created); darüber steht nur der Ordner
            if (roots.Count > 0)
            {
                List<PlanItem> inside = plan.Topmost(x => IsNew(x) && InRoot(x.TargetPath!)).ToList();
                if (inside.Count <= MaxItemsInCreated)
                    foreach (PlanItem it in inside) undo.AddAt(fs, UndoStepKind.Copied, it.SourcePath, it.TargetPath!);
            }
            undo.Commit(this, Request.TargetDir);
        }
    }
}
