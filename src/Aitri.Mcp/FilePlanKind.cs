using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Die Aktionsart „Datei“ (Konzept 5.6.5): <c>copy</c> und <c>move</c> (<c>from</c> → <c>to</c>, der vollständige neue Pfad), <c>rename</c>
    /// (<c>from</c>, <c>newName</c>), <c>mkdir</c> (<c>path</c>), <c>trash</c> (<c>path</c>, nur mit Papierkorb). Kein endgültiges Löschen, kein
    /// Überschreiben. Prüfung (<see cref="Check"/>, beim Vorschlag und vor jeder Aktion erneut): jeder Pfad wird über den <see cref="ShareGuard"/>
    /// aufgelöst (Freigabe mit „lesen und Pläne vorschlagen“; außerhalb, „..“, Datenstrom, nicht vorhanden = „nicht gefunden“), die Quelle ist
    /// da, das Ziel frei, ein neuer Name nur ein Name, die Freigabe selbst bleibt, wo sie ist. <see cref="Prepare"/> hält aufgelöste Pfade und den
    /// Stempel der Quelle fest; vor dem Ausführen muss beides noch stimmen (± 2 s) – sonst „Seit dem Vorschlag geändert“ (auch, wenn ein Pfad
    /// inzwischen über eine Verknüpfung woanders hin führt). Gründe nennen nie vollständige Pfade. Ausgeführt wird als ein
    /// <see cref="FilePlanJob"/> in der Warteschlange <paramref name="queue"/>, aufgezeichnet in <paramref name="undo"/> (eine Aktion).
    /// </summary>
    public sealed class FilePlanKind(JobQueue queue, UndoJournal? undo) : IPlanActionKind
    {
        public const string Name = @"file";
        public const string Copy = @"copy", Move = @"move", RenameOp = @"rename", Mkdir = @"mkdir", Trash = @"trash";
        public static readonly string[] Ops = [Copy, Move, RenameOp, Mkdir, Trash];

        internal const string KOp = @"op", KFrom = @"from", KTo = @"to", KNewName = @"newName", KPath = @"path";
        const string KFromFull = @"fromFull", KToFull = @"toFull", KStamp = @"stamp", KSize = @"size", KModified = @"modified", KDir = @"dir";

        /// <summary>Die Schlüssel, die eine Aktion in einer Anfrage haben darf.</summary>
        internal static readonly string[] RequestKeys = [KOp, KFrom, KTo, KNewName, KPath];

        public string Kind => Name;

        /// <summary>Eine aufgelöste Aktion: Operation, Quelle (vollständig, mit Eintrag) und Ziel (vollständig), dazu ihre Anzeigeschreibweisen.</summary>
        internal sealed record Resolved(string Op, string? Source, FileEntry? Entry, string? SourceShown, string? Target, string? TargetShown, string? ShareRoot);

        static string NotFound => L.T("Nicht gefunden oder nicht freigegeben");

        static string ReadOnlyShare => L.T("Freigabe nur lesen – Pläne sind dort nicht erlaubt.");

        static string NoBin => L.T("Kein Papierkorb – über MCP nicht möglich");

        static string Unreadable => L.T("Nicht lesbar (gesperrt, kein Zugriff oder nicht erreichbar)");

        public string? Check(PlanAction a, PlanContext ctx) => Resolve(a, ctx).Reason;

        public void Prepare(PlanAction a, PlanContext ctx)
        {
            (Resolved? r, string? reason) = Resolve(a, ctx);
            if (r == null) throw new InvalidOperationException(reason);
            JsonObject d = a.Data;
            string sourceKey = r.Op == Trash ? KPath : KFrom;
            if (r.Source != null)
            {
                d[sourceKey] = r.SourceShown;
                d[KFromFull] = r.Source;
                d[KStamp] = new JsonObject
                {
                    [KSize] = r.Entry!.Size,
                    [KModified] = DateTime.SpecifyKind(r.Entry.ModifiedUtc, DateTimeKind.Utc).ToString(@"O", CultureInfo.InvariantCulture),
                    [KDir] = r.Entry.IsDir,
                };
            }
            if (r.Target != null)
            {
                d[r.Op == Mkdir ? KPath : KTo] = r.TargetShown;
                d[KToFull] = r.Target;
            }
        }

        public PlanActionView Describe(PlanAction a, PlanContext ctx)
        {
            string op = PlanText.Str(a.Data, KOp) ?? "";
            string source = PlanText.Str(a.Data, op is Mkdir or Trash ? KPath : KFrom) ?? "";
            string? target = op is Copy or Move or RenameOp ? PlanText.Str(a.Data, KTo) ?? PlanText.Str(a.Data, KNewName) : null;
            return new PlanActionView(Name, source, target, op);
        }

        public async Task ExecuteAsync(Plan plan, IReadOnlyList<PlanAction> chosen, PlanContext ctx, CancellationToken ct)
        {
            if (chosen.Count == 0) return;
            var job = new FilePlanJob(ctx.Platform, plan, chosen, ctx, undo);
            queue.Enqueue(job);
            using (ct.Register(() => queue.Cancel(job)))
                await job.Completion.ConfigureAwait(false);
            foreach (PlanAction a in chosen)
            {
                if (a.Outcome != ActionOutcome.Pending) continue;
                a.Outcome = ActionOutcome.Failed;
                a.Reason = PlanText.Cancelled;
            }
        }

        // ---------- Prüfen ----------

        /// <summary>
        /// Löst eine Aktion auf und prüft sie; mit festgehaltenem Stand (<see cref="Prepare"/>) auch, dass Pfade und Stempel noch stimmen.
        /// Wirft nicht: Fehler des Dateisystems werden zum Grund.
        /// </summary>
        internal static (Resolved? R, string? Reason) Resolve(PlanAction a, PlanContext ctx)
        {
            try
            {
                return ResolveCore(a, ctx);
            }
            catch (Exception e) when (e is FsException or IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning(@"FilePlanKind: " + e.GetType().Name);
                return (null, Unreadable);
            }
        }

        static (Resolved? R, string? Reason) ResolveCore(PlanAction a, PlanContext ctx)
        {
            JsonObject d = a.Data;
            IFileSystem fs = ctx.Platform.Fs;
            StringComparer cmp = fs.NameComparer;
            string? op = PlanText.Str(d, KOp);
            if (op == null || !Ops.Contains(op, StringComparer.Ordinal))
                return (null, L.F("Unbekannte Aktion (möglich: {0})", string.Join(@", ", Ops)));
            string sourceKey = op == Trash ? KPath : KFrom;
            string[] required = op switch
            {
                Copy or Move => [KFrom, KTo],
                RenameOp => [KFrom, KNewName],
                Mkdir => [KPath],
                _ => [KPath],
            };
            foreach (string key in required)
                if (string.IsNullOrEmpty(PlanText.Str(d, key))) return (null, L.F("Angabe fehlt: {0}", key));

            // Quelle
            ResolvedPath? src = null;
            FileEntry? entry = null;
            if (op != Mkdir)
            {
                (src, string? why) = Existing(ctx, PlanText.Str(d, sourceKey)!);
                if (src == null) return (null, why);
                entry = fs.Stat(src.FullPath);
                if (entry == null) return (null, NotFound);
                if (op != Copy && cmp.Equals(FsPath.Normalize(src.FullPath), FsPath.Normalize(src.Share.Root)))
                    return (null, L.T("Die Freigabe selbst lässt sich nicht ändern."));
                // ein Ordner, in dem eine andere Freigabe liegt (nur lesen oder eine eigene Wurzel): Verschieben, Umbenennen und Papierkorb
                // änderten diese Freigabe mit – verglichen werden aufgelöste Pfade
                if (op != Copy && ctx.Guard.Shares.Any(s => !ReferenceEquals(s, src.Share) && FsPath.IsSameOrInside(src.FullPath, s.Root, cmp)))
                    return (null, L.T("Darin liegt eine andere Freigabe – über MCP nicht änderbar."));
                // seit dem Vorschlag: derselbe aufgelöste Pfad (keine neue Verknüpfung dazwischen) und derselbe Stempel
                if (PlanText.Str(d, KFromFull) is { } fromFull && !cmp.Equals(FsPath.Normalize(fromFull), FsPath.Normalize(src.FullPath)))
                    return (null, PlanText.Changed);
                if (d[KStamp] is JsonObject st && (StampOf(st) is not { } stamp || !stamp.Matches(FileStamp.From(entry))))
                    return (null, PlanText.Changed);
            }

            // Ziel
            ResolvedPath? target = null;
            string? targetFull = null;
            switch (op)
            {
                case Copy:
                case Move:
                case Mkdir:
                {
                    (target, string? why) = Free(ctx, PlanText.Str(d, op == Mkdir ? KPath : KTo)!);
                    if (target == null) return (null, why);
                    targetFull = target.FullPath;
                    break;
                }
                case RenameOp:
                {
                    string newName = PlanText.Str(d, KNewName)!;
                    string? invalid = FileOps.CheckName(fs, newName);
                    if (invalid == null && newName.Contains(':')) invalid = L.T("Bitte nur einen Namen angeben, keinen Pfad.");
                    if (invalid == null && DisplayText.HasInvisible(newName)) invalid = L.T("Der Name enthält unsichtbare Steuer- oder Formatzeichen.");
                    if (invalid != null) return (null, invalid);
                    string oldName = FsPath.Name(src!.FullPath);
                    if (string.Equals(oldName, newName, StringComparison.Ordinal)) return (null, L.T("Der Name ist unverändert."));
                    string? parent = FsPath.Parent(src.FullPath);
                    if (parent == null) return (null, NotFound);
                    targetFull = FsPath.Combine(parent, newName);
                    (target, string? why) = Inside(ctx, targetFull, mustExist: false);
                    if (target == null) return (null, why);
                    // nur Groß-/Kleinschreibung: das „vorhandene“ Ziel ist die Quelle selbst
                    if (target.Exists && !(cmp.Equals(oldName, newName) && fs.IsSameFile(src.FullPath, targetFull))) return (null, PlanText.TargetTaken);
                    break;
                }
            }
            if (target != null && PlanText.Str(d, KToFull) is { } toFull && !cmp.Equals(FsPath.Normalize(toFull), FsPath.Normalize(targetFull!)))
                return (null, PlanText.Changed);

            if (op is Copy or Move && FsPath.IsSameOrInside(src!.FullPath, targetFull!, cmp))
                return (null, L.T("Das Ziel liegt in der Quelle."));
            if (op == Trash && !CanRecycle(ctx, src!.FullPath)) return (null, NoBin);
            if (op == Move && !fs.SameVolume(src!.FullPath, ExistingAncestor(fs, targetFull!)) && !CanRecycle(ctx, src.FullPath)) return (null, NoBin);

            return (new Resolved(op, src?.FullPath, entry, src?.Display, targetFull, target?.Display, src?.Share.Root ?? target?.Share.Root), null);
        }

        /// <summary>
        /// Ein Pfad in einer Freigabe, in der Pläne erlaubt sind: entscheidend ist die <b>tiefste</b> Freigabe, in der er liegt – ein „nur lesen“
        /// freigegebener Ordner innerhalb einer Freigabe mit „Pläne vorschlagen“ bleibt unverändert. Sonst der Grund (nur lesen bzw.
        /// ununterscheidbar „nicht gefunden“ für außerhalb, „..“, Datenstrom, nicht vorhanden).
        /// </summary>
        static (ResolvedPath? Path, string? Reason) Inside(PlanContext ctx, string request, bool mustExist)
        {
            if (McpSchema.HasStream(request)) return (null, NotFound);
            ResolvedPath? r = ctx.Guard.Resolve(request, mustExist, McpAccess.Read);
            if (r == null) return (null, NotFound);
            return r.Share.Share.Access == McpAccess.Propose ? (r, null) : (null, ReadOnlyShare);
        }

        /// <summary>Ein vorhandener Eintrag, den ein Plan ändern darf (<see cref="Inside"/>).</summary>
        static (ResolvedPath? Path, string? Reason) Existing(PlanContext ctx, string request) => Inside(ctx, request, mustExist: true);

        /// <summary>Ein noch freies Ziel, das ein Plan anlegen darf (fehlende Ordner davor sind erlaubt; <see cref="Inside"/>).</summary>
        static (ResolvedPath? Path, string? Reason) Free(PlanContext ctx, string request)
        {
            (ResolvedPath? r, string? why) = Inside(ctx, request, mustExist: false);
            if (r == null) return (null, why);
            return r.Exists ? (null, PlanText.TargetTaken) : (r, null);
        }

        internal static bool CanRecycle(PlanContext ctx, string path)
        {
            try { return ctx.Platform.Shell.CanRecycle(path); }
            catch (Exception e) when (JobErrors.Classify(e, path) != null) { return false; }
        }

        /// <summary>Der tiefste vorhandene Ordner über (bzw. an) <paramref name="path"/> – für den Vergleich der Laufwerke.</summary>
        internal static string ExistingAncestor(IFileSystem fs, string path)
        {
            string p = path;
            while (fs.Stat(p) == null && FsPath.Parent(p) is { } parent) p = parent;
            return p;
        }

        static FileStamp? StampOf(JsonObject st)
        {
            if (st[KSize] is not JsonValue size || !size.TryGetValue(out long bytes)) return null;
            if (PlanText.Str(st, KModified) is not { } m
                || !DateTime.TryParse(m, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime modified)) return null;
            if (st[KDir] is not JsonValue dir || !dir.TryGetValue(out bool isDir)) return null;
            return new FileStamp(bytes, DateTime.SpecifyKind(modified.ToUniversalTime(), DateTimeKind.Utc), isDir);
        }
    }
}
