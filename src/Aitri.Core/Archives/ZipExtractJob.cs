using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Ein Archiv zum Entpacken: <paramref name="ZipFile"/> ist die Datei, aus der gelesen wird (beim inneren zip die Kopie im Temp-Ordner),
    /// <paramref name="DisplayName"/> wie es heißt (sein Pfad bzw. beim inneren zip der Pfad im äußeren – Meldungen, Name des Unterordners).
    /// <paramref name="Indexes"/>: die Einträge (Nummern im Zentralverzeichnis, Dateien und Ordner), null = das ganze Archiv. <paramref name="Inner"/>:
    /// der Ordner im Archiv ("/"), von dem aus die Pfade am Ziel gelten (Entpacken aus einem zip-Tab: der gezeigte Ordner); "" = oberste Ebene.
    /// </summary>
    public sealed record UnpackSource(string ZipFile, string DisplayName, IReadOnlyList<int>? Indexes, string Inner = "");

    /// <summary>
    /// Was entpackt wird (Alt+F9, F5 im zip): die Archive nach <paramref name="TargetDir"/> – direkt hinein oder mit
    /// <paramref name="IntoSubfolder"/> je Archiv in den Unterordner mit seinem Namen ohne Endung.
    /// </summary>
    public sealed record UnpackRequest(IReadOnlyList<UnpackSource> Sources, string TargetDir, bool IntoSubfolder);

    /// <summary>
    /// Entpackt zip-Archive (Konzept 5.1) als Auftrag der Warteschlange.
    /// <list type="bullet">
    /// <item>Die Namen am Ziel kommen immer aus dem Eintrag selbst (Zentralverzeichnis, <see cref="ZipCatalog"/>; "\" als "/"), nie aus den
    /// angezeigten Namen eines zip-Tabs. Jeder Name geht durch <see cref="ZipSafety.Reject"/>: ein abgelehnter wird nicht geschrieben, sondern steht
    /// in <see cref="Rejected"/> und als Issue – so entsteht nichts außerhalb des Ziels.</item>
    /// <item>Vorab: ist die Summe der Größen (gesättigt, ein präpariertes Verzeichnis läuft nicht über) größer als der freie Platz, die Rückfrage wie
    /// beim Kopieren; ist ein Archiv eine „zip-Bombe“ (<see cref="ZipSafety.IsBomb"/>), die Frage „… Trotzdem entpacken?“ mit Standard Nein.
    /// Nein heißt: nichts entpacken (abgebrochen).</item>
    /// <item>Verschlüsselte Einträge: Issue „verschlüsselt – mit einem anderen Programm entpacken“. Jede Datei über <see cref="FileCopier"/>:
    /// Teildatei, umbenannt erst vollständig und geprüft (höchstens die angegebene Größe, Länge und CRC-32, <see cref="ZipIo.OpenEntry"/>), Zeit
    /// aus dem Archiv; ein vorhandenes Ziel nur nach dem Konfliktdialog wie beim Kopieren – Überschreiben legt das alte in den Papierkorb (ohne
    /// Papierkorb ersetzt). Zwei Einträge gleichen Namens: der zweite trifft auf den ersten und kommt in den Konfliktdialog.</item>
    /// <item>Rückgängig wie Kopieren als eine Aktion: <see cref="UndoStepKind.Created"/> je angelegtem obersten Ordner,
    /// <see cref="UndoStepKind.Copied"/> je Datei außerhalb davon, <see cref="UndoStepKind.Recycled"/> für Überschriebenes.</item>
    /// </list>
    /// </summary>
    public sealed class ZipExtractJob : Job
    {
        readonly IPlatform _platform;
        readonly UndoJournal? _undo;
        readonly List<(string Entry, string Reason)> _rejected = [];

        public ZipExtractJob(IPlatform p, UnpackRequest r, UndoJournal? undo)
        {
            _platform = p ?? throw new ArgumentNullException(nameof(p));
            Request = r ?? throw new ArgumentNullException(nameof(r));
            _undo = undo;
        }

        public UnpackRequest Request { get; }

        public override string Title => L.F("Entpacken nach {0}", Request.TargetDir);

        /// <summary>Die Einträge, die <see cref="ZipSafety.Reject"/> abgelehnt hat (Name im Archiv, übersetzter Grund) – nicht geschrieben.</summary>
        public IReadOnlyList<(string Entry, string Reason)> Rejected
        {
            get { lock (_rejected) return _rejected.ToArray(); }
        }

        /// <summary>Ein Eintrag, der entpackt wird: sein Katalogeintrag und sein Pfad unter dem Ziel des Archivs (Teile, mindestens einer).</summary>
        sealed record Planned(ZipItem Item, string[] Rel);

        /// <summary>Ein Archiv mit seinem Ziel (Zielordner oder Unterordner), den Einträgen und ihren Summen.</summary>
        sealed record Plan(UnpackSource Source, string Base, int EntryCount, List<Planned> Items, long Size, long Packed);

        /// <summary>
        /// Wie viele Einträge die oberste Ebene des Archivs hat (Ordner einmal, wie im zip-Tab) – für die Vorgabe „in Unterordner“ des
        /// Dialogs. Liest das Zentralverzeichnis im Hintergrund; beschädigt: <see cref="InvalidDataException"/>, nicht lesbar: Ausnahme des Dateisystems.
        /// </summary>
        public static Task<int> TopLevelCountAsync(IFileSystem fs, string zipFile, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(fs);
            return Task.Run(async () =>
            {
                var items = new List<ZipItem>();
                using Stream s = fs.OpenRead(zipFile);
                await ZipCatalog.ReadAsync(s, items.AddRange, ct).ConfigureAwait(false);
                return ZipTree.Build(items, fs.NameComparer).TopLevelCount;
            }, ct);
        }

        protected internal override async Task RunAsync(JobContext ctx)
        {
            IFileSystem fs = _platform.Fs;
            if (!OpChecks.IsFull(Request.TargetDir))
            {
                AddIssue(new JobIssue(Request.TargetDir, L.T("Bitte einen vollständigen Zielordner angeben.")));
                throw new JobAbortedException();
            }
            var errors = new JobErrors(this, ctx, _platform.Shell);
            var plans = new List<Plan>();
            foreach (UnpackSource src in Request.Sources)
                if (await PlanAsync(fs, ctx, errors, src).ConfigureAwait(false) is { } plan) plans.Add(plan);

            long total = 0;
            int files = 0;
            foreach (Plan plan in plans)
            {
                total = ZipIo.AddSaturated(total, plan.Size);
                files += plan.Items.Count(x => !x.Item.IsDir);
            }
            ctx.Report(p => { p.FilesTotal = files; p.BytesTotal = total; p.CurrentFile = ""; });

            foreach (Plan plan in plans)
            {
                if (!ZipSafety.IsBomb(plan.Size, plan.Packed)) continue;
                var q = new JobQuestion(L.F("{0}: sehr großer Inhalt", Title),
                    L.F("Das Archiv entpackt sich auf {0} – mehr als das Hundertfache. Trotzdem entpacken?", Format.Size(plan.Size, CultureInfo.CurrentCulture)),
                    L.T("Trotzdem _entpacken"), L.T("_Nicht entpacken"));
                if (!await ctx.Prompt.AskYesNoAsync(this, q).ConfigureAwait(false)) ctx.CancelSelf();
            }
            if (!await ConfirmSpaceAsync(fs, ctx, total).ConfigureAwait(false)) ctx.CancelSelf();

            var copier = new FileCopier(fs, this, ctx, errors, new CopyDefaults { KeepTimes = true, KeepAttributes = false, Verify = false, OnlyNewer = false });
            var undo = new UndoRecorder(_undo, Title, UndoRecorder.UserOrigin);
            var recycled = new List<UndoStep>();
            var copied = new List<(string Shown, string Target)>();
            copier.ReplaceOld = target => ZipPackJob.ReplaceOldAsync(_platform, this, target, undo, recycled);
            try
            {
                foreach (Plan plan in plans) await ExtractAsync(fs, ctx, errors, copier, plan, copied).ConfigureAwait(false);
            }
            finally
            {
                // auch nach Abbruch oder Fehler: was bis dahin entstanden ist
                Record(undo, fs, copier, copied, recycled);
            }
        }

        /// <summary>
        /// Liest das Zentralverzeichnis eines Archivs und wählt die Einträge; abgelehnte Namen kommen in <see cref="Rejected"/>. Null: das Archiv ließ
        /// sich nicht lesen bzw. ist beschädigt (Issue).
        /// </summary>
        async Task<Plan?> PlanAsync(IFileSystem fs, JobContext ctx, JobErrors errors, UnpackSource src)
        {
            await ctx.WaitIfPausedAsync().ConfigureAwait(false);
            ctx.Report(p => p.CurrentFile = src.DisplayName);
            var items = new List<ZipItem>();
            while (true)
            {
                items.Clear();
                try
                {
                    using Stream s = fs.OpenRead(src.ZipFile);
                    await ZipCatalog.ReadAsync(s, items.AddRange, ctx.Token).ConfigureAwait(false);
                    break;
                }
                catch (InvalidDataException e)
                {
                    AddIssue(new JobIssue(src.DisplayName, e.Message));
                    return null;
                }
                catch (Exception e) when (JobErrors.Classify(e, src.DisplayName) is { } fe)
                {
                    if (!await errors.HandleAsync(src.DisplayName, fe).ConfigureAwait(false)) return null;
                }
            }
            HashSet<int>? chosen = src.Indexes is { } idx ? [.. idx] : null;
            string baseDir = Request.IntoSubfolder ? FsPath.Combine(Request.TargetDir, SubfolderName(src.DisplayName, fs)) : Request.TargetDir;
            string[] inner = src.Inner.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            var planned = new List<Planned>();
            long size = 0, packed = 0;
            foreach (ZipItem it in items)
            {
                if (chosen != null && !chosen.Contains(it.Index)) continue;
                if (ZipSafety.Reject(it.FullName, fs) is { } reason)
                {
                    lock (_rejected) _rejected.Add((it.FullName, reason));
                    AddIssue(new JobIssue(src.DisplayName, L.F("„{0}“ nicht entpackt: {1}", Shown(it.FullName), reason)));
                    continue;
                }
                string[] rel = Relative(it.FullName, inner, fs.NameComparer);
                if (rel.Length == 0) continue;   // der gezeigte Ordner selbst
                planned.Add(new Planned(it, rel));
                if (it.IsDir || it.Encrypted) continue;
                size = ZipIo.AddSaturated(size, it.Size);
                packed = ZipIo.AddSaturated(packed, it.PackedSize);
            }
            return new Plan(src, baseDir, items.Count, planned, size, packed);
        }

        /// <summary>Der Pfad eines Eintrags in Teilen ("\" wie "/"), ohne den Ordner <paramref name="inner"/> davor (liegt er darunter).</summary>
        static string[] Relative(string fullName, string[] inner, StringComparer cmp)
        {
            string[] parts = fullName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (inner.Length == 0 || parts.Length < inner.Length) return parts;
            for (int i = 0; i < inner.Length; i++)
                if (!cmp.Equals(parts[i], inner[i])) return parts;
            return parts[inner.Length..];
        }

        /// <summary>Name des Unterordners: der Name des Archivs ohne Endung, als Name tauglich (<see cref="ZipSafety.SafeName"/>).</summary>
        public static string SubfolderName(string displayName, IFileSystem fs)
            => ZipSafety.SafeName(Path.GetFileNameWithoutExtension(FsPath.Name(displayName)), fs);

        /// <summary>Ein Name aus dem Archiv zum Anzeigen: Steuer- und Formatzeichen als „_“ (sie könnten die Meldung verfälschen).</summary>
        static string Shown(string name)
        {
            var sb = new System.Text.StringBuilder(name.Length);
            foreach (char c in name)
                sb.Append(char.IsControl(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format ? '_' : c);
            return sb.ToString();
        }

        /// <summary>Platz wie beim Kopieren: fehlt am Ziel etwas, die Rückfrage. Unbekannter freier Platz gilt als genug. False = nicht beginnen.</summary>
        async Task<bool> ConfirmSpaceAsync(IFileSystem fs, JobContext ctx, long total)
        {
            long free;
            try { free = fs.FreeSpace(Request.TargetDir); }
            catch (Exception e) when (JobErrors.Classify(e, Request.TargetDir) != null) { free = -1; }
            if (free < 0 || free >= total) return true;
            return await ctx.Prompt.AskLowSpaceAsync(this, total - free).ConfigureAwait(false);
        }

        /// <summary>Entpackt die gewählten Einträge eines Archivs (das Archiv einmal geöffnet, jeder Eintrag über seine Nummer).</summary>
        async Task ExtractAsync(IFileSystem fs, JobContext ctx, JobErrors errors, FileCopier copier, Plan plan, List<(string Shown, string Target)> copied)
        {
            if (plan.Items.Count == 0) return;
            UnpackSource src = plan.Source;
            var (ok, zip) = await errors.TryAsync(src.DisplayName, () => Open(fs, src)).ConfigureAwait(false);
            if (!ok || zip is null)
            {
                foreach (Planned x in plan.Items) Skipped(ctx, x.Item);
                return;
            }
            using (zip)
            {
                IReadOnlyList<ZipArchiveEntry> entries = zip.Entries;
                foreach (Planned x in plan.Items)
                {
                    ctx.Token.ThrowIfCancellationRequested();
                    await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                    ZipItem it = x.Item;
                    string[] folders = it.IsDir ? x.Rel : x.Rel[..^1];
                    string dir = plan.Base;
                    foreach (string seg in folders) dir = FsPath.Combine(dir, seg);
                    string shown = FsPath.Combine(src.DisplayName, string.Join(FsPath.Separator, x.Rel));
                    if (!await copier.EnsureTargetAsync(dir).ConfigureAwait(false) || it.IsDir)
                    {
                        if (!it.IsDir) Skipped(ctx, it);
                        continue;
                    }
                    if (it.Encrypted)
                    {
                        AddIssue(new JobIssue(shown, ZipTemp.EncryptedError(x.Rel[^1], shown).Message));
                        Skipped(ctx, it);
                        continue;
                    }
                    // die Daten über die Nummer im Zentralverzeichnis – und nur, wenn dort derselbe Eintrag steht
                    if (it.Index >= entries.Count || !string.Equals(entries[it.Index].FullName, it.FullName, StringComparison.Ordinal))
                    {
                        AddIssue(new JobIssue(shown, L.T("Das Archiv ist beschädigt oder kein zip-Archiv")));
                        Skipped(ctx, it);
                        continue;
                    }
                    ZipArchiveEntry entry = entries[it.Index];
                    string name = x.Rel[^1];
                    var srcEntry = new FileEntry
                    {
                        Name = name,
                        Kind = EntryKind.File,
                        Size = it.Size,
                        ModifiedUtc = it.ModifiedUtc > DateTime.UnixEpoch ? it.ModifiedUtc : DateTime.UtcNow,
                        CreatedUtc = DateTime.UtcNow,
                        Attributes = FileAttributes.Archive,
                    };
                    FileCopyResult? r = await copier.CopyFileAsync(shown, srcEntry, dir, name, () => ZipIo.OpenEntry(entry, it.Size, name, shown))
                        .ConfigureAwait(false);
                    if (r != null) copied.Add((shown, r.TargetPath));
                }
            }
        }

        /// <summary>Öffnet das Archiv zum Lesen der Daten; beschädigt wird zum Dateifehler (Rückfrage, Überspringen).</summary>
        static ZipArchive Open(IFileSystem fs, UnpackSource src)
        {
            Stream s = fs.OpenRead(src.ZipFile);
            try { return ZipIo.OpenRead(s); }
            catch (InvalidDataException e)
            {
                s.Dispose();
                throw new FsException(FsError.Other, src.DisplayName, e.Message);
            }
            catch
            {
                s.Dispose();
                throw;
            }
        }

        /// <summary>Eine Datei, die nicht geschrieben wird: im Fortschritt erledigt.</summary>
        static void Skipped(JobContext ctx, ZipItem it)
        {
            if (it.IsDir) return;
            long size = it.Encrypted ? 0 : it.Size;
            ctx.Report(p => { p.FilesDone++; p.BytesDone += size; });
        }

        /// <summary>
        /// Eine Aktion für den ganzen Auftrag (wie <see cref="CopyJob"/>): zuerst die überschriebenen Ziele (<see cref="UndoStepKind.Recycled"/>, sie
        /// kommen bei der Rücknahme zuletzt zurück), dann je oberstem neu angelegten Ordner <see cref="UndoStepKind.Created"/>, je Datei außerhalb davon
        /// <see cref="UndoStepKind.Copied"/>; die obersten Einträge in den neuen Ordnern ebenfalls als Copied (bis
        /// <see cref="CopyJob.MaxItemsInCreated"/>), damit die Rücknahme einen Ordner mit Fremdem darin stehen lassen kann.
        /// </summary>
        void Record(UndoRecorder undo, IFileSystem fs, FileCopier copier, List<(string Shown, string Target)> copied, List<UndoStep> recycled)
        {
            StringComparer cmp = fs.NameComparer;
            lock (recycled) foreach (UndoStep s in recycled) undo.Add(s);
            IReadOnlyList<string> roots = copier.CreatedRoots;
            foreach (string root in roots) undo.AddAt(fs, UndoStepKind.Created, "", root);
            var inside = new List<(string From, string To)>();
            var seen = new HashSet<string>(cmp);
            foreach (var (shown, target) in copied)
            {
                string? root = roots.FirstOrDefault(r => FsPath.IsSameOrInside(r, target, cmp));
                if (root == null)
                {
                    undo.AddAt(fs, UndoStepKind.Copied, shown, target);
                    continue;
                }
                if (FsPath.TopBelow(root, target, cmp) is { } top && seen.Add(FsPath.Combine(root, top)))
                    inside.Add((FsPath.Combine(root, top) == FsPath.Normalize(target) ? shown : "", FsPath.Combine(root, top)));
            }
            if (inside.Count <= CopyJob.MaxItemsInCreated)
                foreach (var (from, to) in inside) undo.AddAt(fs, UndoStepKind.Copied, from, to);
            undo.Commit(this, Request.TargetDir);
        }
    }
}
