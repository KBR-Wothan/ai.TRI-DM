using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>Wie stark gepackt wird: Normal = <see cref="CompressionLevel.Optimal"/>, Fast = Fastest, None = ungepackt (NoCompression).</summary>
    public enum ZipCompression { Normal, Fast, None }

    /// <summary>
    /// Was gepackt wird (Alt+F5): <paramref name="Sources"/> (volle Pfade, Ordner samt Inhalt) als Einträge relativ zu <paramref name="BaseDir"/>
    /// in die neue Datei <paramref name="TargetZip"/> (voller Pfad).
    /// </summary>
    public sealed record PackRequest(IReadOnlyList<string> Sources, string BaseDir, string TargetZip, ZipCompression Compression);

    /// <summary>
    /// Packt Dateien und Ordner in ein neues zip (Konzept 5.1) als Auftrag der Warteschlange: Einträge mit ihrem Pfad relativ zu
    /// <see cref="PackRequest.BaseDir"/>, Ordner rekursiv (auch leere als eigener Eintrag), Verknüpfungen werden nicht verfolgt (Issue), Namen in
    /// UTF-8, zip64 bei Bedarf (System.IO.Compression). Geschrieben wird nur in die versteckte Teildatei neben dem Ziel
    /// (<see cref="FileCopier.PartPath(string, string, Guid, int)"/>); erst das vollständige Archiv bekommt den Namen. Abbruch und Fehler löschen
    /// die Teildatei. Gibt es das Ziel schon, fragt der Konfliktdialog: Überschreiben (das alte zip in den Papierkorb, ohne Papierkorb ersetzt),
    /// Umbenennen, Überspringen (= nicht packen). Rückgängig als eine Aktion: das neue zip in den Papierkorb (<see cref="UndoStepKind.Created"/>),
    /// ein überschriebenes zurück (<see cref="UndoStepKind.Recycled"/>).
    /// </summary>
    public sealed class ZipPackJob : Job
    {
        const int BufferSize = 1024 * 1024;

        readonly IPlatform _platform;
        readonly UndoJournal? _undo;

        public ZipPackJob(IPlatform p, PackRequest r, UndoJournal? undo)
        {
            _platform = p ?? throw new ArgumentNullException(nameof(p));
            Request = r ?? throw new ArgumentNullException(nameof(r));
            _undo = undo;
        }

        public PackRequest Request { get; }

        public override string Title => L.F("Packen nach {0}", Request.TargetZip);

        /// <summary>Ein Eintrag des Archivs: Quelle, ihre Angaben und der Name im zip (mit "/").</summary>
        sealed record Item(string Path, FileEntry Entry, string Name);

        protected internal override async Task RunAsync(JobContext ctx)
        {
            IFileSystem fs = _platform.Fs;
            string target = Request.TargetZip;
            if (!OpChecks.IsFull(target) || FsPath.Parent(target) is not { } dir || FsPath.Name(target).Length == 0)
            {
                AddIssue(new JobIssue(target, L.T("Bitte einen vollständigen Pfad für das Archiv angeben.")));
                throw new JobAbortedException();
            }
            var errors = new JobErrors(this, ctx, _platform.Shell);
            List<Item> items = await PlanAsync(fs, ctx, errors).ConfigureAwait(false);

            // Ziel vorhanden: Konfliktdialog wie beim Kopieren (Überspringen heißt hier: nicht packen)
            var copier = new FileCopier(fs, this, ctx, errors, new CopyDefaults());
            var shownSource = new FileEntry { Name = FsPath.Name(target), Kind = EntryKind.File, Size = TotalSize(items), ModifiedUtc = DateTime.UtcNow, CreatedUtc = DateTime.UtcNow };
            var (chosen, overwrite) = await copier.ChooseTargetAsync(Request.BaseDir, shownSource, dir, FsPath.Name(target)).ConfigureAwait(false);
            if (chosen is null)
            {
                ctx.CancelSelf();
                return;
            }
            target = chosen;

            var undo = new UndoRecorder(_undo, Title, UndoRecorder.UserOrigin);
            var recycled = new List<UndoStep>();
            string? part = null;
            bool done = false;
            try
            {
                part = await WriteAsync(fs, ctx, errors, dir, FsPath.Name(target), items).ConfigureAwait(false);
                // das alte zip weicht erst jetzt: in den Papierkorb, ohne Papierkorb ersetzt es das Umbenennen in einem Schritt
                bool replace = false;
                if (overwrite)
                {
                    bool? gone = await ReplaceOldAsync(_platform, this, target, undo, recycled).ConfigureAwait(false);
                    if (gone == false) throw new JobAbortedException();
                    replace = gone == null;
                }
                var (renamed, _) = await errors.TryAsync(target, () =>
                {
                    fs.SetMetadata(part, DateTime.UtcNow, DateTime.UtcNow, FileAttributes.Archive);
                    fs.Rename(part, target, replace, durable: overwrite);
                    return true;
                }).ConfigureAwait(false);
                done = renamed;
            }
            finally
            {
                if (!done && part != null) RemovePart(fs, part);
                foreach (UndoStep s in recycled) undo.Add(s);
                if (done) undo.AddAt(fs, UndoStepKind.Created, "", target);
                undo.Commit(this, target);
            }
        }

        static long TotalSize(List<Item> items)
        {
            long sum = 0;
            foreach (Item it in items) sum = ZipIo.AddSaturated(sum, it.Entry.IsDir ? 0 : it.Entry.Size);
            return sum;
        }

        /// <summary>
        /// Alles, was ins Archiv kommt (übergeordnete Ordner vor ihrem Inhalt): Quellen außerhalb von <see cref="PackRequest.BaseDir"/> und
        /// Verknüpfungen (Ordner wie Dateien) werden nicht gepackt (Issue); nicht lesbare Ordner nach der üblichen Rückfrage übersprungen.
        /// </summary>
        async Task<List<Item>> PlanAsync(IFileSystem fs, JobContext ctx, JobErrors errors)
        {
            var items = new List<Item>();
            long bytes = 0;
            foreach (string src in Request.Sources)
            {
                await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                string? rel = FsPath.RelativeTo(Request.BaseDir, src, fs.NameComparer);
                if (string.IsNullOrEmpty(rel))
                {
                    AddIssue(new JobIssue(src, L.T("Liegt nicht im Ausgangsordner – nicht gepackt")));
                    continue;
                }
                var (ok, entry) = await errors.TryAsync(src, () => fs.Stat(src) ?? throw JobErrors.NotFound(src)).ConfigureAwait(false);
                if (!ok || entry is null) continue;
                var pending = new Stack<Item>();
                if (Add(items, src, entry, ZipName(rel), ref bytes)) pending.Push(items[^1]);
                while (pending.Count > 0)
                {
                    Item dir = pending.Pop();
                    ctx.Report(p => { p.CurrentFile = dir.Path; p.FilesTotal = items.Count; });
                    await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                    var (read, children) = await errors.TryAsync(dir.Path, () => new List<FileEntry>(fs.Enumerate(dir.Path, ctx.Token))).ConfigureAwait(false);
                    if (!read || children is null) continue;
                    foreach (FileEntry c in children)
                        if (Add(items, FsPath.Combine(dir.Path, c.Name), c, dir.Name + "/" + c.Name, ref bytes)) pending.Push(items[^1]);
                }
            }
            int files = 0;
            foreach (Item it in items) if (!it.Entry.IsDir) files++;
            long total = bytes;
            ctx.Report(p => { p.FilesTotal = files; p.BytesTotal = total; p.CurrentFile = ""; });
            return items;
        }

        /// <summary>Nimmt einen Eintrag auf; Verknüpfungen nicht (Issue). True = ein Ordner, dessen Inhalt noch zu lesen ist.</summary>
        bool Add(List<Item> items, string path, FileEntry e, string name, ref long bytes)
        {
            if (e.IsLink)
            {
                AddIssue(new JobIssue(path, L.T("Verknüpfung wird nicht gepackt")));
                return false;
            }
            items.Add(new Item(path, e, name));
            if (!e.IsDir) bytes = ZipIo.AddSaturated(bytes, e.Size);
            return e.IsDir;
        }

        /// <summary>Name im zip: Trennzeichen "/".</summary>
        static string ZipName(string rel) => rel.Replace(FsPath.Separator, '/');

        static CompressionLevel Level(ZipCompression c) => c switch
        {
            ZipCompression.Fast => CompressionLevel.Fastest,
            ZipCompression.None => CompressionLevel.NoCompression,
            _ => CompressionLevel.Optimal,
        };

        /// <summary>
        /// Schreibt das Archiv in eine neue, versteckte Teildatei in <paramref name="dir"/> und liefert ihren Pfad. Eine Quelldatei, die sich
        /// nicht öffnen lässt, kann übersprungen werden (Rückfrage); scheitert das Lesen mitten in einer Datei, endet der Auftrag (ein halber
        /// Eintrag lässt sich nicht zurücknehmen) – die Teildatei kommt dann weg.
        /// </summary>
        async Task<string> WriteAsync(IFileSystem fs, JobContext ctx, JobErrors errors, string dir, string name, List<Item> items)
        {
            var (made, created) = await errors.TryAsync(FsPath.Combine(dir, name), () => CreatePart(fs, dir, name)).ConfigureAwait(false);
            if (!made) throw new JobAbortedException();
            var (part, output) = created;
            try
            {
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                {
                    byte[] buffer = new byte[BufferSize];
                    CompressionLevel level = Level(Request.Compression);
                    foreach (Item it in items)
                    {
                        ctx.Token.ThrowIfCancellationRequested();
                        await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                        if (it.Entry.IsDir)
                        {
                            Stamp(zip.CreateEntry(it.Name + "/", level), it.Entry);
                            continue;
                        }
                        ctx.Report(p => p.CurrentFile = it.Path);
                        var (ok, input) = await errors.TryAsync(it.Path, () => fs.OpenRead(it.Path)).ConfigureAwait(false);
                        if (!ok || input is null)
                        {
                            ctx.Report(p => { p.FilesDone++; p.BytesDone += it.Entry.Size; });
                            continue;
                        }
                        using (input)
                        {
                            ZipArchiveEntry entry = zip.CreateEntry(it.Name, level);
                            Stamp(entry, it.Entry);
                            using Stream w = entry.Open();
                            long copied = 0;
                            try
                            {
                                int n;
                                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                                {
                                    ctx.Token.ThrowIfCancellationRequested();
                                    await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                                    w.Write(buffer, 0, n);
                                    copied += n;
                                    ctx.Report(p => p.BytesDone += n);
                                }
                            }
                            catch (Exception e) when (JobErrors.Classify(e, it.Path) is { } fe)
                            {
                                AddIssue(new JobIssue(it.Path, fe.Message));
                                throw new JobAbortedException();
                            }
                            long rest = it.Entry.Size - copied;
                            ctx.Report(p => { p.FilesDone++; p.BytesDone += rest; });   // gewachsen oder geschrumpft: am Ende stimmt die Summe
                        }
                    }
                }
                // vor dem Umbenennen auf dem Datenträger (beim Überschreiben weicht danach das alte zip)
                if (output is FileStream f) f.Flush(flushToDisk: true);
                else output.Flush();
            }
            catch
            {
                output.Dispose();
                RemovePart(fs, part);
                throw;
            }
            output.Dispose();
            return part;
        }

        /// <summary>Zeit des Eintrags = Änderungszeit der Quelle (das zip kennt nur 1980–2107).</summary>
        static void Stamp(ZipArchiveEntry entry, FileEntry e)
        {
            DateTime local = e.ModifiedUtc.ToLocalTime();
            if (local.Year < 1980) local = new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Local);
            if (local.Year > 2107) local = new DateTime(2107, 12, 31, 0, 0, 0, DateTimeKind.Local);
            entry.LastWriteTime = new DateTimeOffset(local);
        }

        /// <summary>
        /// Legt die Teildatei für <paramref name="name"/> an (versteckt, solange unvollständig): <c>.Name.1a2b3c4d.aitri-part</c>; eine fremde unter
        /// dem Namen bleibt unangetastet, dann gilt der nächste ("-2", "-3" …).
        /// </summary>
        (string Part, Stream Output) CreatePart(IFileSystem fs, string dir, string name)
        {
            for (int n = 1; ; n++)
            {
                string part = FileCopier.PartPath(dir, name, Id, n);
                Stream s;
                try { s = fs.Create(part, overwrite: false); }
                catch (FsException e) when (e.Error == FsError.AlreadyExists && n < 1000) { continue; }
                try { fs.SetMetadata(part, DateTime.UtcNow, DateTime.UtcNow, FileAttributes.Hidden); }
                catch
                {
                    s.Dispose();
                    RemovePart(fs, part);
                    throw;
                }
                return (part, s);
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

        /// <summary>
        /// Ein vorhandenes Ziel weicht seiner vollständigen neuen Fassung (der Nutzer hat Überschreiben gewählt): in den Papierkorb – mit Schritt
        /// <see cref="UndoStepKind.Recycled"/> in <paramref name="recycled"/>, damit Rückgängig es zurückholt; true = es ist weg (auch: war schon weg).
        /// Ohne Papierkorb bleibt es liegen: null – der Aufrufer ersetzt es beim Umbenennen in einem Schritt (nie erst löschen, dann umbenennen: scheitert
        /// das Umbenennen, bliebe sonst keine Fassung übrig); im Titel der Aktion vermerkt wie beim Überschreiben beim Kopieren. False: es ließ sich
        /// nicht in den Papierkorb legen (Grund als Issue). Gemeinsam für Packen und Entpacken (<see cref="FileCopier.ReplaceOld"/>).
        /// </summary>
        internal static async Task<bool?> ReplaceOldAsync(IPlatform p, Job job, string target, UndoRecorder undo, List<UndoStep> recycled)
        {
            try
            {
                if (p.Fs.Stat(target) == null) return true;
                if (!p.Shell.CanRecycle(target))
                {
                    undo.NoteOverwritten();
                    return null;
                }
                DateTime before = DateTime.UtcNow;
                IReadOnlyList<RecycleFailure> failed = await Task.Run(() => p.Shell.Recycle([target])).ConfigureAwait(false);
                if (failed.Count > 0)
                {
                    job.AddIssue(new JobIssue(target, failed[0].Message));
                    return false;
                }
                if (p.Fs.Stat(target) != null)
                {
                    job.AddIssue(new JobIssue(target, L.T("Nicht in den Papierkorb gekommen")));
                    return false;
                }
                lock (recycled) recycled.Add(new UndoStep(UndoStepKind.Recycled, target, "", null, before));
                return true;
            }
            catch (Exception e) when (JobErrors.Classify(e, target) is { } fe)
            {
                job.AddIssue(new JobIssue(target, fe.Message));
                return false;
            }
        }
    }
}
