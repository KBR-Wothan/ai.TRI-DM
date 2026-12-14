using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Die Aktionsart „eigene Übersicht“ (Konzept 5.6.5, 5.5): <c>create</c> und <c>change</c> (mit vollständiger Beschreibung
    /// <c>definition</c>, geprüft über <see cref="OverviewStore.Parse"/> und <see cref="CustomOverviews.Validate"/>), <c>rename</c>
    /// (<c>newName</c>), <c>delete</c>. Nur mit freigegebenen Belegdaten und dem Schalter „Übersichten über MCP“ – beim Vorschlag und erneut vor
    /// dem Ausführen. Beim Vorschlag wird der Stand der vorhandenen Übersicht festgehalten (Änderungszeit und SHA-256 der Datei); hat sie sich
    /// seither geändert – auch im selben Zeittakt, von Hand oder in einem Formular –, wird nichts überschrieben, sondern übersprungen
    /// (Review Focus 4). Ausgeführt über <see cref="OverviewStore.Save"/>/<see cref="OverviewStore.Delete"/> mit der Herkunft
    /// „MCP: {Programm}“ (Rückgängig im Verlauf der Übersichten, Strg+Z im Übersichtsfenster).
    /// </summary>
    public sealed class OverviewPlanKind : IPlanActionKind
    {
        public const string Name = @"overview";
        public const string Create = @"create", Change = @"change", RenameOp = @"rename", Delete = @"delete";
        public static readonly string[] Ops = [Create, Change, RenameOp, Delete];

        internal const string KOp = @"op", KName = @"name", KNewName = @"newName", KDefinition = @"definition";
        const string KChanged = @"changed", KHash = @"hash";

        public string Kind => Name;

        static string Unreadable => L.T("Die Übersicht ließ sich nicht lesen (gesperrt oder kein Zugriff).");

        public string? Check(PlanAction a, PlanContext ctx)
        {
            try
            {
                return Inspect(a, ctx).Reason;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning(@"OverviewPlanKind: " + e.GetType().Name);
                return Unreadable;
            }
        }

        public void Prepare(PlanAction a, PlanContext ctx)
        {
            (StoredOverview? existing, OverviewDef? _, string? reason) = Inspect(a, ctx);
            if (reason != null) throw new InvalidOperationException(reason);
            if (existing == null) return;
            a.Data[KName] = existing.Def!.Name.Trim();
            a.Data[KChanged] = DateTime.SpecifyKind(existing.ChangedUtc, DateTimeKind.Utc).ToString(@"O", CultureInfo.InvariantCulture);
            a.Data[KHash] = HashOf(ctx.Overviews!, existing);
        }

        public PlanActionView Describe(PlanAction a, PlanContext ctx)
        {
            string op = PlanText.Str(a.Data, KOp) ?? "";
            return new PlanActionView(Name, PlanText.Str(a.Data, KName) ?? "", op is RenameOp or Change ? PlanText.Str(a.Data, KNewName) : null, op);
        }

        public Task ExecuteAsync(Plan plan, IReadOnlyList<PlanAction> chosen, PlanContext ctx, CancellationToken ct)
        {
            string origin = PlanText.Origin(plan.Client);
            foreach (PlanAction a in chosen)
            {
                if (ct.IsCancellationRequested)
                {
                    a.Outcome = ActionOutcome.Failed;
                    a.Reason = PlanText.Cancelled;
                    continue;
                }
                try
                {
                    // unmittelbar davor neu prüfen (Schalter, Stand der Übersicht, Beschreibung)
                    (StoredOverview? existing, OverviewDef? def, string? reason) = Inspect(a, ctx);
                    if (reason != null)
                    {
                        a.Outcome = ActionOutcome.Skipped;
                        a.Reason = reason;
                        continue;
                    }
                    OverviewStore store = ctx.Overviews!;
                    DateTime? expected = existing?.ChangedUtc;
                    string? oldName = existing?.Def!.Name;
                    switch (PlanText.Str(a.Data, KOp))
                    {
                        case Create:
                            store.Save(def!, null, origin, null);
                            break;
                        case Change:
                        case RenameOp:
                            store.Save(def!, oldName, origin, expected);
                            break;
                        case Delete:
                            store.Delete(oldName!, origin, expected);
                            break;
                    }
                    a.Outcome = ActionOutcome.Done;
                    a.Reason = null;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    Trace.TraceWarning(@"OverviewPlanKind: " + e.GetType().Name);
                    bool conflict = OverviewStore.IsConflict(e);
                    a.Outcome = conflict ? ActionOutcome.Skipped : ActionOutcome.Failed;
                    a.Reason = conflict ? PlanText.Changed : L.T("Die Übersicht ließ sich nicht speichern (gesperrt oder kein Zugriff).");
                }
            }
            return Task.CompletedTask;
        }

        // ---------- Prüfen ----------

        /// <summary>
        /// Prüft eine Aktion: Schalter, Operation, Namen, Beschreibung; dazu die vorhandene Übersicht (bei change, rename, delete) und – mit
        /// festgehaltenem Stand – dass sie seit dem Vorschlag unverändert ist. Liefert die vorhandene Übersicht und die zu speichernde Beschreibung.
        /// </summary>
        static (StoredOverview? Existing, OverviewDef? Def, string? Reason) Inspect(PlanAction a, PlanContext ctx)
        {
            JsonObject d = a.Data;
            if (!ctx.Settings.DocsVisible || !ctx.Settings.OverviewsByMcp)
                return (null, null, L.T("Eigene Übersichten über MCP sind ausgeschaltet (Einstellungen → KI-Programme)."));
            OverviewStore? store = ctx.Overviews;
            if (store == null) return (null, null, L.T("Eigene Übersichten sind hier nicht verfügbar."));
            string? op = PlanText.Str(d, KOp);
            if (op == null || !Ops.Contains(op, StringComparer.Ordinal)) return (null, null, L.F("Unbekannte Aktion (möglich: {0})", string.Join(@", ", Ops)));
            string name = (PlanText.Str(d, KName) ?? "").Trim();
            if (name.Length == 0) return (null, null, L.F("Angabe fehlt: {0}", KName));
            string? newName = PlanText.Str(d, KNewName)?.Trim();
            if (op == RenameOp && string.IsNullOrEmpty(newName)) return (null, null, L.F("Angabe fehlt: {0}", KNewName));

            IReadOnlyList<StoredOverview> all = store.LoadAll();
            StoredOverview? existing = Find(all, name);
            if (op != Create)
            {
                if (existing == null) return (null, null, L.F("Übersicht nicht gefunden: {0}", McpSchema.Short(name)));
                if (PlanText.Str(d, KChanged) is { } changed)
                {
                    if (!DateTime.TryParse(changed, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime then)
                        || DateTime.SpecifyKind(then.ToUniversalTime(), DateTimeKind.Utc) != DateTime.SpecifyKind(existing.ChangedUtc, DateTimeKind.Utc)
                        || !string.Equals(PlanText.Str(d, KHash), HashOf(store, existing), StringComparison.Ordinal))
                        return (null, null, PlanText.Changed);
                }
            }

            OverviewDef? def = null;
            if (op is Create or Change)
            {
                if (d[KDefinition] is not JsonObject definition) return (null, null, L.F("Angabe fehlt: {0}", KDefinition));
                def = OverviewStore.Parse(definition.ToJsonString(), out string? error);
                if (def == null) return (null, null, error ?? L.T("Die Datei ist keine gültige Übersicht."));
                def.Name = op == Create ? name : newName is { Length: > 0 } ? newName : existing!.Def!.Name.Trim();
            }
            else if (op == RenameOp)
            {
                def = OverviewStore.Parse(OverviewStore.Serialize(existing!.Def!), out _)!;
                def.Name = newName!;
            }
            if (def != null)
            {
                IReadOnlyList<string> errors = CustomOverviews.Validate(def);
                if (errors.Count > 0) return (null, null, string.Join(@" ", errors));
                // der (neue) Name darf keiner anderen Übersicht gehören – auch nicht nach dem Dateinamen
                string leaf = OverviewStore.FileNameFor(def.Name.Trim());
                StoredOverview? self = op == Create ? null : existing;
                if (all.Any(o => !ReferenceEquals(o, self)
                        && (string.Equals(o.File, leaf, StringComparison.OrdinalIgnoreCase)
                            || (o.Def != null && string.Equals(o.Def.Name.Trim(), def.Name.Trim(), StringComparison.OrdinalIgnoreCase)))))
                    return (null, null, L.T("Ein ähnlicher Name ist schon vergeben."));
            }
            return (op == Create ? null : existing, def, null);
        }

        static StoredOverview? Find(IReadOnlyList<StoredOverview> all, string name)
            => all.FirstOrDefault(o => o.Def != null && string.Equals(o.Def.Name.Trim(), name, StringComparison.Ordinal))
               ?? all.FirstOrDefault(o => o.Def != null && string.Equals(o.Def.Name.Trim(), name, StringComparison.OrdinalIgnoreCase));

        /// <summary>SHA-256 der Datei (Hex) – erkennt eine Änderung auch bei gleicher Änderungszeit; inzwischen weg: leer (passt zu keinem Stand).</summary>
        static string HashOf(OverviewStore store, StoredOverview o)
        {
            try
            {
                using var fs = new FileStream(Path.Combine(store.Dir, o.File), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return Convert.ToHexString(SHA256.HashData(fs));
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return "";
            }
        }
    }
}
