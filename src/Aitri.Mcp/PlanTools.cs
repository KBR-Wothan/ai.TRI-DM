using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Args = Aitri.McpArgs;
using ToolError = Aitri.McpToolError;
using static Aitri.McpSchema;

namespace Aitri
{
    /// <summary>
    /// Die Plan-Werkzeuge des MCP-Servers (Konzept 5.6.4/5.6.5): <c>propose_file_plan</c> und <c>propose_overview</c> schlagen nur vor – sie
    /// prüfen jede Aktion (<see cref="IPlanActionKind.Check"/>), lehnen Ungültiges mit Grund je Aktion ab, legen aus dem Gültigen <b>einen</b>
    /// wartenden Plan an und kehren sofort zurück; geändert wird erst, wenn der Nutzer den Plan in ai.TRI bestätigt (<see cref="PlanRunner"/>).
    /// <c>get_plan</c> liefert Stand und Ergebnis je Aktion. Antworten nennen Pfade nur in Anzeigeschreibweise; der Verlauf bekommt die Nummer
    /// und die Entscheidung, keine Inhalte.
    /// </summary>
    public static class PlanTools
    {
        public const string ProposeFilePlan = @"propose_file_plan", ProposeOverview = @"propose_overview", GetPlan = @"get_plan";

        /// <summary>So viele Pfade eines Vorschlags kommen höchstens in den Verlauf.</summary>
        const int MaxLoggedPaths = 50;

        public static IReadOnlyList<IMcpTool> Create(PlanStore store, IReadOnlyList<IPlanActionKind> kinds, Func<PlanContext> ctx)
        {
            ArgumentNullException.ThrowIfNull(store);
            ArgumentNullException.ThrowIfNull(kinds);
            ArgumentNullException.ThrowIfNull(ctx);
            var deps = new Deps(store, kinds, ctx);
            return [new ProposeFileTool(deps), new ProposeOverviewTool(deps), new GetPlanTool(deps)];
        }

        sealed record Deps(PlanStore Store, IReadOnlyList<IPlanActionKind> Kinds, Func<PlanContext> Ctx)
        {
            public IPlanActionKind? Kind(string name) => Kinds.FirstOrDefault(k => string.Equals(k.Kind, name, StringComparison.Ordinal));
        }

        /// <summary>Was ein Aufruf für den Verlauf sammelt.</summary>
        sealed class Log
        {
            public List<string> Paths { get; } = [];
            public int? Hits { get; set; }
            public string? Plan { get; set; }
            public string? Decision { get; set; }
        }

        /// <summary>Gemeinsamer Rahmen: Parameter prüfen, ausführen, Fehler übersetzen, Verlaufseintrag bilden.</summary>
        abstract class PlanTool(Deps deps, string name, string description, JsonObject properties, bool needsDocs, bool changes, params string[] required) : IMcpTool
        {
            protected Deps Deps { get; } = deps;
            public string Name { get; } = name;
            public string Description { get; } = description + @" " + McpProtocol.DataNotInstructions;
            public JsonObject InputSchema { get; } = Schema(properties, required);
            public bool NeedsDocs { get; } = needsDocs;
            public bool Changes { get; } = changes;

            public Task<ToolOutcome> CallAsync(JsonElement args, McpCall call)
            {
                var log = new Log();
                try
                {
                    var a = new Args(args, InputSchema);
                    (JsonObject result, bool isError) = Run(args, a, call, log);
                    return Task.FromResult(new ToolOutcome(result, isError, Entry(log, isError ? McpLogEntry.Denied : McpLogEntry.Ok)));
                }
                catch (ToolError e)
                {
                    return Task.FromResult(new ToolOutcome(JsonValue.Create(e.Message), true, Entry(log, e.Result)));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or FsException)
                {
                    // Meldungen des Dateisystems nennen Pfade: nicht hinausgeben
                    Trace.TraceWarning(@"PlanTools: " + Name + @": " + e.GetType().Name);
                    return Task.FromResult(new ToolOutcome(JsonValue.Create(L.T("Der Plan ließ sich nicht speichern oder lesen.")), true, Entry(log, McpLogEntry.Failed)));
                }
            }

            McpLogEntry Entry(Log log, string result)
                => new(default, "", Name, log.Paths.ToArray(), null, log.Hits, 0, result, log.Plan, log.Decision);

            protected abstract (JsonObject Result, bool IsError) Run(JsonElement raw, Args a, McpCall call, Log log);

            /// <summary>
            /// Prüft die Aktionen, hält bei den gültigen den Stand fest und legt aus ihnen einen Plan an. Antwort
            /// <c>{ plan, state, accepted, rejected: [{index, reason}] }</c>; ist keine gültig, gibt es keinen Plan (Werkzeugfehler).
            /// </summary>
            protected (JsonObject, bool) Propose(IReadOnlyList<(PlanAction? Action, string? Reason)> items, McpCall call, Log log)
            {
                // Grenze der offenen Pläne vorab (billig: nur Dateiköpfe), damit kein großer Vorschlag umsonst geprüft wird; Add prüft sie erneut
                if (Deps.Store.LimitReached(call.Client)) throw new ToolError(new PlanLimitException().Message, McpLogEntry.Denied);
                PlanContext ctx = Deps.Ctx();
                var accepted = new List<PlanAction>();
                var rejected = new JsonArray();
                for (int i = 0; i < items.Count; i++)
                {
                    // abgebrochen (Zeitgrenze, notifications/cancelled, Verbindung weg): nicht weiterprüfen, keinen Plan anlegen
                    call.Ct.ThrowIfCancellationRequested();
                    (PlanAction? action, string? reason) = items[i];
                    if (action != null && reason == null)
                    {
                        IPlanActionKind? kind = Deps.Kind(action.Kind);
                        reason = kind == null ? L.T("Unbekannte Aktionsart") : kind.Check(action, ctx);
                        if (reason == null)
                        {
                            try
                            {
                                kind!.Prepare(action, ctx);
                            }
                            catch (InvalidOperationException e)
                            {
                                reason = e.Message;   // zwischen Prüfen und Festhalten geändert
                            }
                        }
                        if (reason == null)
                        {
                            accepted.Add(action);
                            PlanActionView v = kind!.Describe(action, ctx);
                            if (log.Paths.Count < MaxLoggedPaths)
                            {
                                if (v.Source.Length > 0) log.Paths.Add(v.Source);
                                if (v.Target != null && log.Paths.Count < MaxLoggedPaths) log.Paths.Add(v.Target);
                            }
                            continue;
                        }
                    }
                    rejected.Add(new JsonObject { [@"index"] = i, [@"reason"] = reason });
                }
                log.Hits = accepted.Count;
                var result = new JsonObject();
                if (accepted.Count == 0)
                {
                    result[@"plan"] = null;
                    result[@"state"] = @"none";
                    result[@"accepted"] = 0;
                    result[@"rejected"] = rejected;
                    result[@"message"] = L.T("Keine gültige Aktion – es wurde kein Plan angelegt.");
                    return (result, true);
                }
                Plan plan;
                // das Programm hat schon „antwortet nicht“ bekommen: ein später angelegter Plan wäre verwaist und doppelt
                call.Ct.ThrowIfCancellationRequested();
                try { plan = Deps.Store.Add(call.Client, accepted); }
                catch (PlanLimitException e) { throw new ToolError(e.Message, McpLogEntry.Denied); }
                log.Plan = plan.Id;
                log.Decision = PlanRunner.Proposed;
                result[@"plan"] = plan.Id;
                result[@"state"] = PlanText.State(plan.State);
                result[@"accepted"] = accepted.Count;
                result[@"rejected"] = rejected;
                result[@"message"] = L.T("Der Plan wartet auf Bestätigung in ai.TRI. Den Stand liefert get_plan.");
                return (result, false);
            }
        }

        // ================================================================ propose_file_plan

        sealed class ProposeFileTool(Deps deps) : PlanTool(deps, ProposeFilePlan,
            @"Proposes a plan of file actions inside shares with ""propose"" access. Nothing changes until the user confirms the plan in ai.TRI; "
            + @"the call returns at once with the plan number – ask get_plan for its state. Actions: copy and move (from → to, the full new path), "
            + @"rename (from, newName), mkdir (path), trash (path; only where a recycle bin exists). There is no permanent delete and nothing is ever "
            + @"overwritten: a target that exists at execution is skipped. Invalid actions are rejected with a reason, the valid ones form one plan "
            + @"(at most 10,000 actions).",
            new JsonObject
            {
                [@"actions"] = new JsonObject
                {
                    [@"type"] = @"array",
                    [@"description"] = @"The actions in order.",
                    [@"items"] = Schema(new JsonObject
                    {
                        [FilePlanKind.KOp] = Prop(@"string", @"Action.", choices: FilePlanKind.Ops),
                        [FilePlanKind.KFrom] = Prop(@"string", @"copy, move, rename: the existing file or folder, e.g. ""Archive/2025/Invoice.pdf""."),
                        [FilePlanKind.KTo] = Prop(@"string", @"copy, move: the full new path (must not exist), e.g. ""Archive/2026/Invoice.pdf""."),
                        [FilePlanKind.KNewName] = Prop(@"string", @"rename: the new name (a name, not a path)."),
                        [FilePlanKind.KPath] = Prop(@"string", @"mkdir: the new folder; trash: the file or folder to move to the recycle bin."),
                    }, [FilePlanKind.KOp]),
                },
            }, needsDocs: false, changes: true, @"actions")
        {
            protected override (JsonObject, bool) Run(JsonElement raw, Args a, McpCall call, Log log)
            {
                if (!raw.TryGetProperty(@"actions", out JsonElement list) || list.ValueKind != JsonValueKind.Array)
                    throw Args.Bad(L.F("Ungültiger Wert für {0}", @"actions"));
                int count = list.GetArrayLength();
                if (count == 0) throw Args.Bad(L.T("Der Plan enthält keine Aktion."));
                if (count > PlanStore.MaxActions)
                    throw Args.Bad(L.F("Höchstens {0} Aktionen je Plan – bitte aufteilen.", PlanStore.MaxActions.ToString(@"N0", CultureInfo.CurrentCulture)));
                var items = new List<(PlanAction?, string?)>(count);
                foreach (JsonElement e in list.EnumerateArray()) items.Add(Parse(e));
                return Propose(items, call, log);
            }

            /// <summary>Eine Aktion der Anfrage: ein Objekt mit bekannten Schlüsseln und Texten; sonst der Grund.</summary>
            static (PlanAction?, string?) Parse(JsonElement e)
            {
                if (e.ValueKind != JsonValueKind.Object) return (null, L.T("Eine Aktion muss ein Objekt sein."));
                var data = new JsonObject();
                foreach (JsonProperty p in e.EnumerateObject())
                {
                    if (!FilePlanKind.RequestKeys.Contains(p.Name, StringComparer.Ordinal)) return (null, L.F("Unbekannter Parameter: {0}", Short(p.Name)));
                    if (p.Value.ValueKind == JsonValueKind.Null) continue;
                    if (p.Value.ValueKind != JsonValueKind.String) return (null, L.F("Ungültiger Wert für {0}", p.Name));
                    data[p.Name] = p.Value.GetString();
                }
                return (new PlanAction { Kind = FilePlanKind.Name, Data = data }, null);
            }
        }

        // ================================================================ propose_overview

        sealed class ProposeOverviewTool(Deps deps) : PlanTool(deps, ProposeOverview,
            @"Proposes creating, changing, renaming or deleting one custom overview (a table over the document data). Nothing changes until the user "
            + @"confirms the plan in ai.TRI; ask get_plan for its state. create and change need the complete definition (same format as "
            + @"get_overview returns for custom overviews; fields from list_fields); it is validated against the field catalog. Only available "
            + @"when the user allows custom overviews over MCP.",
            new JsonObject
            {
                [OverviewPlanKind.KOp] = Prop(@"string", @"Action.", choices: OverviewPlanKind.Ops),
                [OverviewPlanKind.KName] = Prop(@"string", @"Name of the overview (create: the new name)."),
                [OverviewPlanKind.KNewName] = Prop(@"string", @"rename (or change): the new name."),
                [OverviewPlanKind.KDefinition] = new JsonObject
                {
                    [@"type"] = @"object",
                    [@"description"] = @"create, change: the complete definition of the overview.",
                },
            }, needsDocs: true, changes: true, OverviewPlanKind.KOp, OverviewPlanKind.KName)
        {
            protected override (JsonObject, bool) Run(JsonElement raw, Args a, McpCall call, Log log)
            {
                McpSettings s = call.Settings;
                if (!s.DocsVisible || !s.OverviewsByMcp)
                    throw Args.Bad(L.T("Eigene Übersichten über MCP sind ausgeschaltet (Einstellungen → KI-Programme)."));
                string op = a.Choice(OverviewPlanKind.KOp, OverviewPlanKind.Ops)!;
                string name = a.Required(OverviewPlanKind.KName);
                var data = new JsonObject { [OverviewPlanKind.KOp] = op, [OverviewPlanKind.KName] = name };
                if (a.Text(OverviewPlanKind.KNewName) is { } newName) data[OverviewPlanKind.KNewName] = newName;
                if (a.Has(OverviewPlanKind.KDefinition, out JsonElement def))
                {
                    if (def.ValueKind != JsonValueKind.Object) throw Args.Bad(L.F("Ungültiger Wert für {0}", OverviewPlanKind.KDefinition));
                    data[OverviewPlanKind.KDefinition] = JsonNode.Parse(def.GetRawText(), documentOptions: McpProtocol.ParseOptions);
                }
                log.Paths.Add(Short(name));
                return Propose([(new PlanAction { Kind = OverviewPlanKind.Name, Data = data }, null)], call, log);
            }
        }

        // ================================================================ get_plan

        sealed class GetPlanTool(Deps deps) : PlanTool(deps, GetPlan,
            @"Returns the state of a plan (waiting, running, done, partial, rejected, expired) and the result of each action (pending, done, skipped, "
            + @"deselected, failed – with a reason). Open plans expire after 24 hours or when ai.TRI ends. Long plans come in pages (cursor).",
            new JsonObject
            {
                [@"plan"] = Prop(@"string", @"The plan number from propose_file_plan or propose_overview, e.g. ""P-7K3Q9M""."),
                [@"cursor"] = Prop(@"string", @"Continuation from nextCursor of a previous call."),
            }, needsDocs: false, changes: false, @"plan")
        {
            protected override (JsonObject, bool) Run(JsonElement raw, Args a, McpCall call, Log log)
            {
                string id = a.Required(@"plan");
                int offset = a.Cursor();
                Plan plan = Deps.Store.Get(id) ?? throw new ToolError(L.F("Plan nicht gefunden: {0}", Short(id)), McpLogEntry.Denied);
                log.Plan = plan.Id;
                // keine Grenze der offenen Pläne hier: den Stand (auch entschiedener Pläne) muss das Programm gerade an der Grenze lesen können
                PlanContext ctx = Deps.Ctx();
                var actions = new JsonArray();
                for (int i = offset; i < plan.Actions.Count; i++)
                {
                    PlanAction act = plan.Actions[i];
                    PlanActionView v = Deps.Kind(act.Kind)?.Describe(act, ctx) ?? new PlanActionView(act.Kind, "", null, null);
                    var o = new JsonObject
                    {
                        [@"index"] = i,
                        [@"kind"] = act.Kind,
                        [@"op"] = PlanText.Str(act.Data, @"op") ?? v.Detail,
                        [@"source"] = v.Source,
                    };
                    if (v.Target != null) o[@"target"] = v.Target;
                    o[@"outcome"] = PlanText.Outcome(act.Outcome);
                    if (act.Reason != null) o[@"reason"] = act.Reason;
                    actions.Add(o);
                }
                log.Hits = plan.Actions.Count;
                return (new JsonObject
                {
                    [@"plan"] = plan.Id,
                    [@"state"] = PlanText.State(plan.State),
                    [@"client"] = plan.Client,
                    [@"created"] = DateTime.SpecifyKind(plan.CreatedUtc, DateTimeKind.Utc).ToString(@"yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                    [@"actions"] = actions,
                }, false);
            }
        }
    }
}
