using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>Ein Eintrag des Kopierplans. Übergeordnete Ordner stehen im Plan immer vor ihrem Inhalt.</summary>
    internal sealed class PlanItem
    {
        public required string SourcePath { get; init; }
        public required FileEntry Entry { get; init; }
        /// <summary>Name am Ziel (wie an der Quelle).</summary>
        public required string Name { get; init; }
        /// <summary>Index des Ordners im Plan, in dem der Eintrag liegt; -1 = direkt im Zielordner (bzw. im Ziel seiner Quelle).</summary>
        public int Parent { get; init; } = -1;
        /// <summary>
        /// Nummer der Quelle im Auftrag, aus der der Eintrag stammt (auch alles in einem Quellordner hat ihre): ein oberster Eintrag kommt in
        /// deren Ziel (<see cref="CopyRequest.TargetFor"/>).
        /// </summary>
        public int SourceIndex { get; init; }
        /// <summary>Ordner, dessen Inhalt nicht gelesen werden konnte (übersprungen): wird nicht angelegt.</summary>
        public bool Unreadable;
        /// <summary>Beim Ausführen: tatsächlicher Zielpfad; null = nicht kopiert bzw. Ordner nicht angelegt.</summary>
        public string? TargetPath;
        /// <summary>Ordner wurde von diesem Auftrag angelegt (nicht nur hineinkopiert): bekommt am Ende Zeiten und Attribute.</summary>
        public bool Created;
    }

    /// <summary>
    /// Alles, was ein Kopier- oder Verschiebeauftrag anfassen wird: rekursiv aufgelöste Quellen mit Gesamtgröße und -anzahl.
    /// Ordnerverknüpfungen innerhalb der Quellen werden nicht verfolgt (keine Endlosschleifen), sondern als Issue vermerkt.
    /// Beim Verschieben (<c>move</c>) kommt auch eine ausgewählte Ordnerverknüpfung nicht in den Plan: sonst würde der Inhalt ihres
    /// Ziels kopiert und danach an seinem eigentlichen Ort gelöscht.
    /// </summary>
    internal sealed class CopyPlan
    {
        bool _move;

        public List<PlanItem> Items { get; } = new();
        public long BytesTotal { get; private set; }
        public int FilesTotal { get; private set; }

        /// <summary>
        /// Plant <paramref name="sources"/>; <paramref name="sourceIndices"/> (gleiche Länge): ihre Nummern im Auftrag, wenn es nur ein Teil
        /// seiner Quellen ist (Verschieben über Laufwerke) – sonst gilt die Stelle in <paramref name="sources"/>.
        /// </summary>
        public static async Task<CopyPlan> BuildAsync(IFileSystem fs, JobContext ctx, JobErrors errors, Job job, IReadOnlyList<string> sources, bool move = false,
            IReadOnlyList<int>? sourceIndices = null)
        {
            var plan = new CopyPlan { _move = move };
            var pending = new Stack<int>();
            for (int k = 0; k < sources.Count; k++)
            {
                string src = sources[k];
                await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                var (ok, entry) = await errors.TryAsync(src, () => fs.Stat(src) ?? throw JobErrors.NotFound(src)).ConfigureAwait(false);
                if (!ok) continue;
                if (move && entry!.IsDir && entry.IsLink)
                {
                    job.AddIssue(new JobIssue(src, L.T("Ordnerverknüpfung wird über Laufwerke nicht verschoben")));
                    continue;
                }
                int idx = plan.Add(new PlanItem { SourcePath = src, Entry = entry!, Name = FsPath.Name(src), SourceIndex = sourceIndices?[k] ?? k });
                if (entry!.IsDir) pending.Push(idx);
                while (pending.Count > 0) await plan.ListAsync(fs, ctx, errors, job, pending.Pop(), pending).ConfigureAwait(false);
            }
            ctx.Report(p => { p.FilesTotal = plan.FilesTotal; p.BytesTotal = plan.BytesTotal; p.CurrentFile = ""; });
            return plan;
        }

        /// <summary>
        /// Die obersten Einträge, für die <paramref name="isNew"/> gilt: keiner der Ordner, in denen sie liegen, erfüllt es selbst
        /// (für das Rückgängig-Journal – ein neuer Ordner steht für alles darin). Reihenfolge wie im Plan.
        /// </summary>
        public IEnumerable<PlanItem> Topmost(Func<PlanItem, bool> isNew)
        {
            foreach (PlanItem it in Items)
            {
                if (!isNew(it)) continue;
                bool covered = false;
                for (int p = it.Parent; p >= 0 && !covered; p = Items[p].Parent) covered = isNew(Items[p]);
                if (!covered) yield return it;
            }
        }

        int Add(PlanItem item)
        {
            Items.Add(item);
            if (!item.Entry.IsDir)
            {
                FilesTotal++;
                BytesTotal += item.Entry.Size;
            }
            return Items.Count - 1;
        }

        async Task ListAsync(IFileSystem fs, JobContext ctx, JobErrors errors, Job job, int dirIndex, Stack<int> pending)
        {
            await ctx.WaitIfPausedAsync().ConfigureAwait(false);
            PlanItem dir = Items[dirIndex];
            ctx.Report(p => { p.CurrentFile = dir.SourcePath; p.FilesTotal = FilesTotal; p.BytesTotal = BytesTotal; });
            // erst vollständig lesen: nach einem Fehler mitten im Ordner steht nichts Halbes im Plan
            var (ok, children) = await errors.TryAsync(dir.SourcePath, () => fs.Enumerate(dir.SourcePath, ctx.Token).ToList()).ConfigureAwait(false);
            if (!ok)
            {
                dir.Unreadable = true;
                return;
            }
            foreach (FileEntry c in children!)
            {
                string path = FsPath.Combine(dir.SourcePath, c.Name);
                if (c.IsDir && c.IsLink)
                {
                    job.AddIssue(new JobIssue(path, _move ? L.T("Ordnerverknüpfung wird nicht mitverschoben") : L.T("Ordnerverknüpfung wird nicht mitkopiert")));
                    continue;
                }
                int i = Add(new PlanItem { SourcePath = path, Entry = c, Name = c.Name, Parent = dirIndex, SourceIndex = dir.SourceIndex });
                if (c.IsDir) pending.Push(i);
            }
        }

        /// <summary>
        /// Platzprüfung: fehlen am Ziel Byte (Gesamtgröße − dort schon vorhandene gleichnamige Dateien − freier Platz), wird gefragt.
        /// False = Nutzer will nicht beginnen. Unbekannter freier Platz gilt als genug. <paramref name="targetFor"/>: Ziel je Quelle (Unterordner
        /// von <paramref name="targetDir"/>, <see cref="CopyRequest.TargetFor"/>); null = alles direkt in <paramref name="targetDir"/>.
        /// </summary>
        public async Task<bool> ConfirmSpaceAsync(IFileSystem fs, JobContext ctx, Job job, string targetDir, Func<int, string>? targetFor = null)
        {
            long free = fs.FreeSpace(targetDir);
            if (free < 0 || free >= BytesTotal) return true;
            long missing = BytesTotal - ExistingTargetBytes(fs, targetDir, targetFor, ctx.Token) - free;
            return missing <= 0 || await ctx.Prompt.AskLowSpaceAsync(job, missing).ConfigureAwait(false);
        }

        /// <summary>
        /// Größe der Dateien, die am Ziel unter gleichem Namen schon liegen und ersetzt würden. Nur eine Schätzung für die
        /// Platzprüfung: fehlende oder nicht lesbare Zielordner zählen als leer (dann wird eher zu früh gefragt als zu spät).
        /// </summary>
        long ExistingTargetBytes(IFileSystem fs, string targetDir, Func<int, string>? targetFor, CancellationToken ct)
        {
            var listings = new Dictionary<string, Dictionary<string, FileEntry>?>(fs.NameComparer);
            var targets = new string?[Items.Count];
            long sum = 0;
            for (int i = 0; i < Items.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                PlanItem it = Items[i];
                string? parent = it.Parent >= 0 ? targets[it.Parent] : targetFor?.Invoke(it.SourceIndex) ?? targetDir;
                if (parent == null) continue;
                if (Listing(fs, parent, listings, ct) is not { } listing || !listing.TryGetValue(it.Name, out FileEntry? existing)) continue;
                string target = FsPath.Combine(parent, it.Name);
                // Kopie in den eigenen Ordner ersetzt nichts (wird umbenannt)
                if (fs.NameComparer.Equals(FsPath.Normalize(target), FsPath.Normalize(it.SourcePath))) continue;
                if (it.Entry.IsDir)
                {
                    if (existing.IsDir) targets[i] = target;
                }
                else if (!existing.IsDir) sum += existing.Size;
            }
            return sum;
        }

        static Dictionary<string, FileEntry>? Listing(IFileSystem fs, string dir, Dictionary<string, Dictionary<string, FileEntry>?> cache, CancellationToken ct)
        {
            if (cache.TryGetValue(dir, out var listing)) return listing;
            try
            {
                listing = new Dictionary<string, FileEntry>(fs.NameComparer);
                foreach (FileEntry e in fs.Enumerate(dir, ct)) listing[e.Name] = e;
            }
            catch (Exception e) when (JobErrors.Classify(e, dir) != null)
            {
                listing = null;
            }
            cache[dir] = listing;
            return listing;
        }
    }
}
