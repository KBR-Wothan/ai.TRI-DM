using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using static Aitri.McpSchema;

namespace Aitri
{
    /// <summary>
    /// Die lesenden Belegdaten-Werkzeuge des MCP-Servers (Konzept 5.6.3/5.6.4): <c>list_documents</c>, <c>get_document</c>, <c>list_fields</c>,
    /// <c>list_tasks</c>, <c>list_overviews</c>, <c>get_overview</c> – alle nur mit freigegebenen Belegdaten sichtbar (<see cref="IMcpTool.NeedsDocs"/>).
    /// Gemeinsam:
    /// <list type="bullet">
    /// <item>Die Daten werden <b>vor</b> jedem Rechnen auf die freigegebenen Mandanten gefiltert (Belege, Aufgaben, Zähler und Ablesungen,
    /// Fixkosten, bezahlte Belege); ein Mandant oder Beleg außerhalb ist ununterscheidbar „nicht gefunden“.</item>
    /// <item>Ein Belegpfad erscheint nur in Anzeigeschreibweise (<see cref="ShareGuard.Display"/>), wenn er in einer Freigabe liegt; sonst nur der
    /// Dateiname mit <c>fileShared: false</c> – auch in den Zeilen der Übersichten.</item>
    /// <item>Nur lesend: die Datenbank wird nur lesend geöffnet (<see cref="DocStore.ReadOnly"/> im Infobereich), keine Methode schreibt.</item>
    /// <item>Gerechnet wird in ai.TRI (<see cref="Overviews.Build"/>, <see cref="CustomOverviews.Build"/>); Bedingungen werten aus wie die Filter
    /// eigener Übersichten (<see cref="CustomOverviews.Where"/>).</item>
    /// <item>Jede Antwort bleibt unter <see cref="McpProtocol.MaxResultBytes"/>: Listen sind seitenweise (<c>cursor</c>), lange Texte gekürzt, ein
    /// zu großer einzelner Beleg ist ein Werkzeugfehler. Der Verlauf bekommt keine Inhalte (nur Werkzeug, Kennung, Zahl der Treffer).</item>
    /// </list>
    /// </summary>
    public static class DocTools
    {
        public const string ListDocuments = @"list_documents", GetDocument = @"get_document", ListFields = @"list_fields", ListTasks = @"list_tasks",
            ListOverviews = @"list_overviews", GetOverview = @"get_overview";

        /// <summary>Belege bzw. Aufgaben je Seite: Vorgabe und Grenze.</summary>
        public const int DefaultLimit = 500, MaxLimit = 500;

        /// <summary>Zeilen einer Übersicht je Seite: Vorgabe und Grenze.</summary>
        public const int DefaultRows = 1000, MaxRows = 1000;

        /// <summary>Höchstlänge eines gelieferten Texts (Feldwert, Zelle, Titel …) bzw. einer Fundstelle; länger wird mit „…“ gekürzt.</summary>
        public const int MaxText = 2000, MaxExcerpt = 1000;

        const int MaxConditions = 100;

        /// <summary>Spielraum für die JSON-RPC-Hülle (Kennung der Anfrage) bei der Größenprüfung eines einzelnen Ergebnisses.</summary>
        const int EnvelopeReserve = 16 * 1024;

        const string BuiltinPrefix = @"builtin/", CustomPrefix = @"custom/";

        /// <summary>
        /// Die sechs Werkzeuge. <paramref name="docs"/>: die Belegdaten je Aufruf (null = keine; im Infobereich nur lesend);
        /// <paramref name="overviews"/>: die eigenen Übersichten (null = keine); <paramref name="guard"/>: die Freigaben zu den eben gelesenen
        /// Einstellungen; <paramref name="clock"/>: „heute“ für fällige Aufgaben und „letzte n Jahre“.
        /// </summary>
        public static IReadOnlyList<IMcpTool> Create(Func<DocStore?> docs, Func<OverviewStore?> overviews, Func<McpSettings, ShareGuard> guard, IClock clock)
        {
            ArgumentNullException.ThrowIfNull(docs);
            ArgumentNullException.ThrowIfNull(overviews);
            ArgumentNullException.ThrowIfNull(guard);
            ArgumentNullException.ThrowIfNull(clock);
            var deps = new Deps(docs, overviews, guard, clock);
            return [new ListDocumentsTool(deps), new GetDocumentTool(deps), new ListFieldsTool(deps), new ListTasksTool(deps), new ListOverviewsTool(deps),
                new GetOverviewTool(deps)];
        }

        /// <summary>
        /// Ist der Mandant für KI-Programme freigegeben? Belegdaten freigegeben, mindestens ein Mandant, und dieser steht in der Liste (ohne
        /// Groß/Klein, ohne Leerzeichen am Rand) – die eine Regel für alle MCP-Werkzeuge.
        /// </summary>
        public static bool ClientShared(McpSettings s, string? client)
        {
            ArgumentNullException.ThrowIfNull(s);
            if (!s.DocsVisible || string.IsNullOrWhiteSpace(client)) return false;
            string c = client.Trim();
            foreach (string shared in s.Clients)
                if (shared != null && string.Equals(shared.Trim(), c, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>
        /// Die Belegdaten aus <paramref name="store"/>, gefiltert auf die freigegebenen Mandanten – dieselbe Regel wie für alle Werkzeuge, auch
        /// für die Vorschau im Planfenster. <paramref name="master"/>: auch Zähler, Ablesungen, Fixkosten. Liest die Datenbank – nie auf dem
        /// UI-Thread.
        /// </summary>
        public static Overviews.Data SharedData(DocStore store, McpSettings s, bool master = false, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(store);
            return SharedData(ReadAll(store, tasks: true, master, ct), s, ct);
        }

        /// <summary>
        /// Filtert Belegdaten auf die freigegebenen Mandanten (<see cref="ClientShared"/>): Belege, Aufgaben (ein Verweis auf einen nicht
        /// freigegebenen Beleg fällt weg), bestätigt bezahlte Belege (nur freigegebene), Zähler mit ihren Ablesungen, Fixkosten.
        /// </summary>
        public static Overviews.Data SharedData(Overviews.Data all, McpSettings s, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(all);
            ArgumentNullException.ThrowIfNull(s);
            var docs = new List<DocRecord>();
            var shas = new HashSet<string>(StringComparer.Ordinal);
            foreach (DocRecord d in all.Docs)
            {
                if (!ClientShared(s, d.Client)) continue;
                docs.Add(d);
                shas.Add(d.Sha);
            }
            ct.ThrowIfCancellationRequested();
            var tasks = new List<TaskItem>();
            foreach (TaskItem t in all.Tasks)
            {
                if (!ClientShared(s, t.Client)) continue;
                tasks.Add(t.DocSha != null && !shas.Contains(t.DocSha) ? t with { DocSha = null, DocPath = null } : t);
            }
            var paid = new HashSet<string>(StringComparer.Ordinal);
            if (all.Paid != null)
                foreach (string sha in all.Paid)
                    if (shas.Contains(sha)) paid.Add(sha);
            List<MeterInfo> meters = all.Meters.Where(m => ClientShared(s, m.Client)).ToList();
            var keys = meters.Select(m => DocStore.MeterKey(m.Number)).ToHashSet(StringComparer.Ordinal);
            List<MeterReading> readings = all.Readings.Where(r => keys.Contains(DocStore.MeterKey(r.Meter))).ToList();
            List<FixedCost> fixedCosts = all.FixedCosts.Where(f => ClientShared(s, f.Client)).ToList();
            ct.ThrowIfCancellationRequested();
            return new Overviews.Data(docs, tasks, meters, readings, fixedCosts, paid);
        }

        /// <summary>Was <see cref="SharedData(Overviews.Data, McpSettings, CancellationToken)"/> filtert, aus der Datenbank (ohne <paramref name="tasks"/> bzw. <paramref name="master"/>: leer).</summary>
        static Overviews.Data ReadAll(DocStore store, bool tasks, bool master, CancellationToken ct)
        {
            IReadOnlyList<DocRecord> docs = store.All();
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<TaskItem> taskList = tasks ? store.Tasks() : [];
            IReadOnlyCollection<string> paid = tasks ? store.PaidShas() : [];
            IReadOnlyList<MeterInfo> meters = master ? store.Meters() : [];
            IReadOnlyList<MeterReading> readings = master ? store.Readings() : [];
            IReadOnlyList<FixedCost> fixedCosts = master ? store.FixedCosts() : [];
            ct.ThrowIfCancellationRequested();
            return new Overviews.Data(docs, taskList, meters, readings, fixedCosts, paid);
        }

        // ================================================================ Grundlage

        sealed record Deps(Func<DocStore?> Docs, Func<OverviewStore?> Overviews, Func<McpSettings, ShareGuard> Guard, IClock Clock);

        /// <summary>
        /// Die Belegdaten eines Aufrufs, schon auf die freigegebenen Mandanten gefiltert: Belege, Aufgaben (ein Verweis auf einen nicht
        /// freigegebenen Beleg fällt weg), Zähler mit ihren Ablesungen, Fixkosten, bestätigt bezahlte Belege.
        /// </summary>
        sealed class Shared
        {
            public List<DocRecord> Docs = [];
            public List<TaskItem> Tasks = [];
            public List<MeterInfo> Meters = [];
            public List<MeterReading> Readings = [];
            public List<FixedCost> FixedCosts = [];
            public HashSet<string> Paid = new(StringComparer.Ordinal);
            public Dictionary<string, DocRecord> BySha = new(StringComparer.Ordinal);

            OverviewContext? _ctx;

            public OverviewContext Context => _ctx ??= OverviewContext.Of(Tasks, Paid);

            public Overviews.Data Data => new(Docs, Tasks, Meters, Readings, FixedCosts, Paid);

            /// <summary>Aus schon gefilterten Daten (<see cref="SharedData(Overviews.Data, McpSettings, CancellationToken)"/>).</summary>
            public static Shared Of(Overviews.Data d)
            {
                var sh = new Shared();
                sh.Docs.AddRange(d.Docs);
                foreach (DocRecord r in d.Docs) sh.BySha[r.Sha] = r;
                sh.Tasks.AddRange(d.Tasks);
                sh.Meters.AddRange(d.Meters);
                sh.Readings.AddRange(d.Readings);
                sh.FixedCosts.AddRange(d.FixedCosts);
                if (d.Paid != null) sh.Paid.UnionWith(d.Paid);
                return sh;
            }
        }

        /// <summary>Ein Aufruf: Abhängigkeiten, Einstellungen, Freigaben (beim ersten Bedarf) und was in den Verlauf kommt.</summary>
        sealed class Ctx(Deps deps, McpCall call)
        {
            ShareGuard? _guard;

            public Deps Deps { get; } = deps;
            public McpSettings Settings => Call.Settings;
            public McpCall Call { get; } = call;
            public CancellationToken Ct => Call.Ct;
            public string? Query { get; set; }
            public int? Hits { get; set; }
            public ShareGuard Guard => _guard ??= Deps.Guard(Settings);

            public DateOnly Today
            {
                get
                {
                    DateTime utc = DateTime.SpecifyKind(Deps.Clock.UtcNow, DateTimeKind.Utc);
                    return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, Deps.Clock.Zone));
                }
            }

            /// <summary>Ein Mandant aus der Anfrage: freigegeben → er selbst; sonst „nicht gefunden“ (gleich, ob es ihn gibt).</summary>
            public string Client(string requested)
            {
                if (!ClientShared(Settings, requested)) throw new McpToolError(L.F("Mandant nicht gefunden: {0}", Short(requested)), McpLogEntry.Denied);
                return requested.Trim();
            }

            /// <summary>Die Belegdaten, gefiltert auf die freigegebenen Mandanten (<paramref name="master"/>: auch Zähler, Ablesungen, Fixkosten).</summary>
            public Shared Load(bool tasks = true, bool master = false)
            {
                if (Deps.Docs() is not { } store) return new Shared();
                return Shared.Of(SharedData(ReadAll(store, tasks, master, Ct), Settings, Ct));
            }

            /// <summary>Wo die Datei eines Belegs liegt: <c>file</c> und – nur in einer Freigabe – <c>path</c>, sonst <c>fileShared: false</c>.</summary>
            public void AddFile(JsonObject o, string? path)
            {
                string full = path ?? "";
                o[@"file"] = Clip(FsPath.Name(full), MaxText);
                string? shown = null;
                try
                {
                    if (FsPath.IsFullyQualified(full)) shown = Guard.Display(full);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or FsException or ArgumentException)
                {
                    shown = null;   // nicht prüfbar = nicht freigegeben
                }
                if (shown != null) o[@"path"] = shown;
                else o[@"fileShared"] = false;
            }
        }

        /// <summary>Gemeinsamer Rahmen: Parameter prüfen, ausführen, Fehler übersetzen (nie mit Pfaden), Verlaufseintrag bilden.</summary>
        abstract class DocTool(Deps deps, string name, string description, JsonObject properties, params string[] required) : IMcpTool
        {
            protected Deps Deps { get; } = deps;
            public string Name { get; } = name;
            public string Description { get; } = description + @" " + McpProtocol.DataNotInstructions;
            public JsonObject InputSchema { get; } = Schema(properties, required);
            public bool NeedsDocs => true;
            public bool Changes => false;

            public Task<ToolOutcome> CallAsync(JsonElement args, McpCall call)
            {
                var ctx = new Ctx(Deps, call);
                try
                {
                    // nie ohne freigegebene Belegdaten (die Sitzung blendet aus; doppelt hält besser)
                    if (!call.Settings.DocsVisible) throw new McpToolError(L.T("Belegdaten sind nicht freigegeben."), McpLogEntry.Denied);
                    var a = new McpArgs(args, InputSchema);
                    JsonObject result = Run(a, ctx);
                    return Task.FromResult(new ToolOutcome(result, false, Log(ctx, McpLogEntry.Ok)));
                }
                catch (McpToolError e)
                {
                    return Task.FromResult(new ToolOutcome(JsonValue.Create(e.Message), true, Log(ctx, e.Result)));
                }
                catch (OperationCanceledException) when (call.Ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or DbException)
                {
                    // die Meldung der Datenbank nennt den Pfad: nicht hinausgeben
                    Trace.TraceWarning(@"DocTools: " + Name + @": " + e.GetType().Name);
                    return Task.FromResult(new ToolOutcome(JsonValue.Create(L.T("Die Belegdaten lassen sich gerade nicht lesen (gesperrt, kein Zugriff oder beschädigt).")),
                        true, Log(ctx, McpLogEntry.Failed)));
                }
            }

            McpLogEntry Log(Ctx ctx, string result) => new(default, "", Name, [], ctx.Query, ctx.Hits, 0, result);

            protected abstract JsonObject Run(McpArgs a, Ctx ctx);
        }

        // ================================================================ Helfer

        /// <summary>Ein Text, höchstens <paramref name="max"/> Zeichen (kein halbes Zeichen), sonst gekürzt mit „…“.</summary>
        static string Clip(string? s, int max)
        {
            s ??= "";
            if (s.Length <= max) return s;
            int cut = char.IsHighSurrogate(s[max - 1]) ? max - 1 : max;
            return s.Substring(0, cut) + @"…";
        }

        static JsonNode? Text(string? s, int max = MaxText) => s == null ? null : JsonValue.Create(Clip(s, max));

        static JsonArray Array(IEnumerable<string> items) => new(items.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray());

        static string Camel(string s) => s.Length == 0 ? s : char.ToLowerInvariant(s[0]) + s.Substring(1);

        static string Day(DateOnly d) => d.ToString(@"yyyy-MM-dd", CultureInfo.InvariantCulture);

        static string? Iso(DateTime t)
        {
            if (t == default || t == DateTime.MinValue) return null;
            return DateTime.SpecifyKind(t, DateTimeKind.Utc).ToString(@"yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }

        static JsonNode? Amount(string? raw)
            => raw != null && decimal.TryParse(raw.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal v)
                ? JsonValue.Create(v) : null;

        static string PayKey(string? raw) => raw switch
        {
            OverviewFields.StateOpen => @"open",
            OverviewFields.StatePaid => @"paid",
            _ => @"unknown",
        };

        static string CertaintyKey(Certainty c) => c switch { Certainty.High => @"high", Certainty.Medium => @"medium", _ => @"low" };

        static string StateKey(TaskState s) => s switch { TaskState.Waiting => @"waiting", TaskState.Done => @"done", _ => @"open" };

        /// <summary>Anzeigename eines Auswahlwerts des Felds <paramref name="key"/>.</summary>
        static string ChoiceName(string key, string value) => key switch
        {
            OverviewFields.Typ => DocTypes.TypeName(value),
            OverviewFields.Zahlungsstand => Overviews.StateName(value switch
            {
                OverviewFields.StateOpen => PayState.Open,
                OverviewFields.StatePaid => PayState.Paid,
                _ => PayState.Unknown,
            }),
            _ => Overviews.Choice(value),
        };

        /// <summary>Seite einer Liste: Anfang aus <c>cursor</c> (nie über das Ende hinaus, ohne Überlauf) und Zahl der Einträge.</summary>
        static (int Start, int End, bool More) Page(int start, int limit, int count)
        {
            int s = Math.Min(start, count);
            int end = (int)Math.Min((long)s + limit, count);
            return (s, end, end < count);
        }

        /// <summary>Passt das einzelne Ergebnis (zweimal, als Text und als <c>structuredContent</c>) sicher in eine Antwortzeile?</summary>
        static bool Fits(JsonObject result)
            => McpProtocol.ByteCount(McpProtocol.ToolResult(result, false, McpProtocol.Versions[0])) + EnvelopeReserve <= McpProtocol.MaxResultBytes;

        static McpToolError Denied(string message) => new(message, McpLogEntry.Denied);

        // ================================================================ list_documents

        sealed class ListDocumentsTool(Deps deps) : DocTool(deps, ListDocuments,
            @"Lists documents of the shared clients with their key data (id, type, client, sender, date, amount, currency, number, object, payment state, "
            + @"file). Filters: period (""from""/""to"" on the document date), types, clients, sender (part of the name), payment state and "
            + @"""conditions"" on any field from list_fields (the same evaluation as custom overviews). Long lists are cut at ""limit"" with a "
            + @"""nextCursor"" to continue. ""path"" is given only when the file lies in a shared folder, otherwise ""fileShared"" is false.",
            new JsonObject
            {
                [@"from"] = Prop(@"string", @"First document date, yyyy-MM-dd (inclusive)."),
                [@"to"] = Prop(@"string", @"Last document date, yyyy-MM-dd (inclusive)."),
                [@"types"] = new JsonObject { [@"type"] = @"array", [@"items"] = new JsonObject { [@"type"] = @"string" }, [@"description"] = @"Document type keys (see list_fields)." },
                [@"clients"] = new JsonObject { [@"type"] = @"array", [@"items"] = new JsonObject { [@"type"] = @"string" }, [@"description"] = @"Shared clients; default all shared clients." },
                [@"sender"] = Prop(@"string", @"Part of the sender name (case-insensitive)."),
                [@"payState"] = Prop(@"string", @"Payment state.", null, null, null, [@"open", @"paid", @"unknown"]),
                [@"conditions"] = new JsonObject
                {
                    [@"type"] = @"array",
                    [@"description"] = @"All must hold. ""field"": key from list_fields; ""op"": comparison; ""values"": raw values (dates yyyy-MM-dd, numbers with a dot, choice keys).",
                    [@"items"] = new JsonObject
                    {
                        [@"type"] = @"object",
                        [@"properties"] = new JsonObject
                        {
                            [@"field"] = new JsonObject { [@"type"] = @"string" },
                            [@"op"] = new JsonObject { [@"type"] = @"string", [@"enum"] = Array(Ops.Keys) },
                            [@"values"] = new JsonObject { [@"type"] = @"array", [@"items"] = new JsonObject { [@"type"] = @"string" } },
                        },
                        [@"required"] = Array([@"field", @"op"]),
                        [@"additionalProperties"] = false,
                    },
                },
                [@"limit"] = Prop(@"integer", @"Maximum number of documents.", DefaultLimit, 1, MaxLimit),
                [@"cursor"] = Prop(@"string", @"""nextCursor"" of the previous answer."),
            })
        {
            protected override JsonObject Run(McpArgs a, Ctx ctx)
            {
                DateOnly? from = DateArg(a, @"from"), to = DateArg(a, @"to");
                string[]? types = a.Texts(@"types");
                string[]? clients = a.Texts(@"clients");
                string? sender = a.Text(@"sender");
                string? pay = a.Choice(@"payState", [@"open", @"paid", @"unknown"]);
                List<OverviewCondition> conds = Conditions(a);
                int limit = a.Int(@"limit", 1, MaxLimit) ?? DefaultLimit;
                int start = a.Cursor();

                HashSet<string>? typeSet = null;
                if (types != null)
                {
                    typeSet = new HashSet<string>(StringComparer.Ordinal);
                    foreach (string t in types)
                    {
                        if (DocTypes.Type(t) == null)
                            throw new McpToolError(L.F("Unbekannter Belegtyp: {0}. Gültige Typen: {1}", Short(t), string.Join(@", ", DocTypes.Types.Select(x => x.Key))),
                                McpLogEntry.Denied);
                        typeSet.Add(t);
                    }
                }
                HashSet<string>? clientSet = clients == null ? null : clients.Select(ctx.Client).ToHashSet(StringComparer.OrdinalIgnoreCase);
                ctx.Query = string.Join(@",", new[] { (@"from", from != null), (@"to", to != null), (@"types", types != null), (@"clients", clients != null),
                    (@"sender", sender != null), (@"payState", pay != null), (@"conditions", conds.Count > 0) }.Where(x => x.Item2).Select(x => x.Item1));

                Shared sh = ctx.Load();
                OverviewContext oc = sh.Context;
                IEnumerable<DocRecord> docs = sh.Docs.Where(d =>
                {
                    if (typeSet != null && !typeSet.Contains(d.Type)) return false;
                    if (clientSet != null && !clientSet.Contains(d.Client.Trim())) return false;
                    if (sender != null && (d.Sender == null || !d.Sender.Contains(sender, StringComparison.CurrentCultureIgnoreCase))) return false;
                    if (from != null || to != null)
                    {
                        if (OverviewFields.Value(d, OverviewFields.Datum, oc) is not { } ds
                            || !DateOnly.TryParseExact(ds, @"yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day)) return false;
                        if ((from is { } f && day < f) || (to is { } t && day > t)) return false;
                    }
                    if (pay != null && PayKey(OverviewFields.Value(d, OverviewFields.Zahlungsstand, oc)) != pay) return false;
                    return true;
                });
                List<DocRecord> found = conds.Count > 0 ? [.. CustomOverviews.Where(docs, conds, oc)] : [.. docs];
                ctx.Ct.ThrowIfCancellationRequested();

                (int s, int end, bool more) = Page(start, limit, found.Count);
                var list = new JsonArray();
                for (int i = s; i < end; i++)
                {
                    ctx.Ct.ThrowIfCancellationRequested();
                    list.Add(Summary(found[i], oc, ctx));
                }
                ctx.Hits = list.Count;
                var result = new JsonObject { [@"documents"] = list, [@"total"] = found.Count, [@"truncated"] = more };
                if (more) result[@"nextCursor"] = McpProtocol.EncodeCursor(end);
                return result;
            }

            static DateOnly? DateArg(McpArgs a, string name)
            {
                string? s = a.Text(name);
                if (s == null) return null;
                return DateOnly.TryParseExact(s.Trim(), @"yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly d) ? d
                    : throw McpArgs.Bad(L.F("Ungültiger Wert für {0}", name));
            }

            /// <summary>Die Bedingungen der Anfrage; ein unbekanntes Feld oder eine fehlerhafte Bedingung ist ein Werkzeugfehler (nie still übergangen).</summary>
            static List<OverviewCondition> Conditions(McpArgs a)
            {
                var list = new List<OverviewCondition>();
                if (!a.Has(@"conditions", out JsonElement arr)) return list;
                if (arr.ValueKind != JsonValueKind.Array) throw McpArgs.Bad(L.F("Ungültiger Wert für {0}", @"conditions"));
                if (arr.GetArrayLength() > MaxConditions) throw McpArgs.Bad(L.F("Zu viele Filter (höchstens {0}).", MaxConditions));
                foreach (JsonElement c in arr.EnumerateArray())
                {
                    if (c.ValueKind != JsonValueKind.Object) throw McpArgs.Bad(L.F("Ungültiger Wert für {0}", @"conditions"));
                    string? field = null, op = null;
                    var values = new List<string>();
                    foreach (JsonProperty p in c.EnumerateObject())
                    {
                        switch (p.Name)
                        {
                            case @"field" when p.Value.ValueKind == JsonValueKind.String: field = p.Value.GetString(); break;
                            case @"op" when p.Value.ValueKind == JsonValueKind.String: op = p.Value.GetString(); break;
                            case @"values" when p.Value.ValueKind == JsonValueKind.Array:
                                foreach (JsonElement v in p.Value.EnumerateArray())
                                    values.Add(v.ValueKind switch
                                    {
                                        JsonValueKind.String => v.GetString()!,
                                        JsonValueKind.Number => v.GetRawText(),
                                        JsonValueKind.True => @"true",
                                        JsonValueKind.False => @"false",
                                        _ => throw McpArgs.Bad(L.F("Ungültiger Wert für {0}", @"conditions.values")),
                                    });
                                break;
                            case @"values" when p.Value.ValueKind == JsonValueKind.Null: break;
                            default: throw McpArgs.Bad(L.F("Ungültiger Wert für {0}", @"conditions." + Short(p.Name)));
                        }
                    }
                    if (field == null) throw McpArgs.Bad(L.F("Parameter fehlt: {0}", @"conditions.field"));
                    if (op == null) throw McpArgs.Bad(L.F("Parameter fehlt: {0}", @"conditions.op"));
                    if (OverviewFields.Get(field.Trim()) == null)
                        throw McpArgs.Bad(L.F("Unbekanntes Feld: {0}. Gültige Felder: {1}", Short(field), string.Join(@", ", OverviewFields.All.Select(f => f.Key))));
                    if (!Ops.TryGetValue(op, out FilterOp fop))
                        throw McpArgs.Bad(L.F("Unbekannter Vergleich: {0}. Gültig: {1}", Short(op), string.Join(@", ", Ops.Keys)));
                    list.Add(new OverviewCondition { Field = field.Trim(), Op = fop, Values = values });
                }
                IReadOnlyList<string> errors = CustomOverviews.ConditionErrors(list);
                if (errors.Count > 0) throw McpArgs.Bad(string.Join(@" ", errors));
                return list;
            }
        }

        /// <summary>Die Vergleiche mit ihrem Namen im Schema (camelCase wie in den Übersichtsdateien).</summary>
        static readonly IReadOnlyDictionary<string, FilterOp> Ops = Enum.GetValues<FilterOp>().ToDictionary(o => Camel(o.ToString()), o => o, StringComparer.Ordinal);

        /// <summary>Die Kerndaten eines Belegs für Listen.</summary>
        static JsonObject Summary(DocRecord d, OverviewContext oc, Ctx ctx)
        {
            var o = new JsonObject
            {
                [@"id"] = d.Sha,
                [@"type"] = d.Type,
                [@"client"] = Text(d.Client),
                [@"sender"] = Text(d.Sender),
                [@"date"] = OverviewFields.Value(d, OverviewFields.Datum, oc),
                [@"amount"] = Amount(OverviewFields.Value(d, OverviewFields.Betrag, oc)),
                [@"currency"] = Text(OverviewFields.Value(d, OverviewFields.Waehrung, oc)),
                [@"number"] = Text(OverviewFields.Value(d, OverviewFields.Nummer, oc)),
                [@"object"] = Text(OverviewFields.Value(d, OverviewFields.Objekt, oc)),
                [@"payState"] = PayKey(OverviewFields.Value(d, OverviewFields.Zahlungsstand, oc)),
            };
            ctx.AddFile(o, d.Path);
            o[@"needsReview"] = d.NeedsReview;
            return o;
        }

        // ================================================================ get_document

        sealed class GetDocumentTool(Deps deps) : DocTool(deps, GetDocument,
            @"Returns one document of a shared client by its id (from list_documents): all fields with certainty (""high""/""medium""/""low""), page "
            + @"and excerpt where they were found, the review findings, its tasks and the assigned bank transactions (account, counterparty and purpose "
            + @"only for confirmed ones).",
            new JsonObject { [@"id"] = Prop(@"string", @"Document id (from list_documents).") }, @"id")
        {
            protected override JsonObject Run(McpArgs a, Ctx ctx)
            {
                string id = a.Required(@"id").Trim();
                ctx.Query = Short(id);
                if (id.Length != 64 || !id.All(Uri.IsHexDigit)) throw Denied(L.F("Beleg nicht gefunden: {0}", Short(id)));
                string sha = id.ToLowerInvariant();
                if (Deps.Docs() is not { } store || store.Get(sha) is not { } d || !ClientShared(ctx.Settings, d.Client))
                    throw Denied(L.F("Beleg nicht gefunden: {0}", Short(id)));

                Shared sh = ctx.Load();
                OverviewContext oc = sh.Context;
                JsonObject o = Summary(d, oc, ctx);
                o[@"typeName"] = DocTypes.TypeName(d.Type);
                o[@"docDate"] = d.DocDate;
                o[@"addressee"] = Text(d.Addressee);
                o[@"addresseeKind"] = d.AddresseeKind;
                o[@"source"] = d.Source;
                o[@"created"] = Iso(d.CreatedUtc);
                o[@"changed"] = Iso(d.ChangedUtc);

                var fields = new JsonArray();
                foreach (DocField f in d.Fields)
                {
                    ctx.Ct.ThrowIfCancellationRequested();
                    DocFieldKind kind = DocTypes.Field(d.Type, f.Name)?.Kind ?? OverviewFields.Get(f.Name)?.Kind ?? DocFieldKind.Text;
                    var fo = new JsonObject
                    {
                        [@"key"] = Text(f.Name, 100),
                        [@"name"] = Text(DocTypes.FieldName(f.Name), 100),
                        [@"kind"] = Camel(kind.ToString()),
                        [@"value"] = Text(f.Value ?? ""),
                    };
                    if (kind == DocFieldKind.Choice && !string.IsNullOrEmpty(f.Value)) fo[@"valueName"] = Text(ChoiceName(f.Name, f.Value));
                    fo[@"certainty"] = CertaintyKey(f.Certainty);
                    if (f.Page > 0) fo[@"page"] = f.Page;
                    if (!string.IsNullOrEmpty(f.Excerpt)) fo[@"excerpt"] = Text(f.Excerpt, MaxExcerpt);
                    fields.Add(fo);
                }
                o[@"fields"] = fields;
                o[@"findings"] = new JsonArray(d.Findings.Select(x => Text(x)).ToArray());
                o[@"tasks"] = new JsonArray(sh.Tasks.Where(t => t.DocSha == d.Sha).Select(t => (JsonNode)TaskJson(t, ctx, withDoc: false)).ToArray());

                var payments = new JsonArray();
                if (store.Payments() is { } entries)
                    foreach (PaymentEntry p in entries)
                        foreach (PaymentLink l in p.Links)
                        {
                            if (l.Sha != d.Sha || l.State == PaymentLinkState.Rejected) continue;
                            bool confirmed = l.State == PaymentLinkState.Confirmed;
                            var po = new JsonObject
                            {
                                [@"id"] = p.Tx.Id,
                                [@"state"] = confirmed ? @"confirmed" : @"proposed",
                                [@"certainty"] = CertaintyKey(l.Certainty),
                                [@"reason"] = Text(l.Reason),
                                [@"date"] = Day(p.Tx.Date),
                                [@"amount"] = p.Tx.Amount,
                                [@"currency"] = Text(p.Tx.Currency, 20),
                            };
                            // Konto, Gegenseite und Verwendungszweck nur bei bestätigter Zuordnung: ein bloßer Vorschlag kann von einem Konto
                            // eines nicht freigegebenen Mandanten stammen
                            if (confirmed)
                            {
                                po[@"account"] = Text(p.Tx.Account);
                                po[@"counterparty"] = Text(p.Tx.Counterparty);
                                po[@"purpose"] = Text(p.Tx.Purpose);
                            }
                            payments.Add(po);
                        }
                o[@"payments"] = payments;
                ctx.Hits = 1;
                if (!Fits(o)) throw new McpToolError(L.T("Der Beleg ist zu groß für eine Antwort."), McpLogEntry.Failed);
                return o;
            }
        }

        // ================================================================ list_fields

        sealed class ListFieldsTool(Deps deps) : DocTool(deps, ListFields,
            @"Lists the document types and all fields usable in ""conditions"" and custom overviews: key, name, kind (text, date, amount, number, "
            + @"choice), the choice values (key and name), the types that have the field (empty = all) and whether it is derived (key starts "
            + @"with ""@"", computed by ai.TRI like the built-in overviews).",
            new JsonObject())
        {
            protected override JsonObject Run(McpArgs a, Ctx ctx)
            {
                var types = new JsonArray(DocTypes.Types.Select(t => (JsonNode)new JsonObject { [@"key"] = t.Key, [@"name"] = DocTypes.TypeName(t.Key) }).ToArray());
                var fields = new JsonArray();
                foreach (OverviewField f in OverviewFields.All)
                {
                    var o = new JsonObject { [@"key"] = f.Key, [@"name"] = f.Name, [@"kind"] = Camel(f.Kind.ToString()) };
                    if (f.Choices != null)
                        o[@"choices"] = new JsonArray(f.Choices.Select(c => (JsonNode)new JsonObject { [@"key"] = c, [@"name"] = ChoiceName(f.Key, c) }).ToArray());
                    o[@"types"] = Array(f.Types);
                    o[@"derived"] = f.Derived;
                    fields.Add(o);
                }
                ctx.Hits = fields.Count;
                return new JsonObject { [@"types"] = types, [@"fields"] = fields };
            }
        }

        // ================================================================ list_tasks

        static readonly string[] TaskStates = [@"open", @"due", @"overdue", @"done", @"all"];

        /// <summary>Eine Aufgabe; <paramref name="withDoc"/>: mit dem Beleg (Kennung und Datei), wenn er freigegeben ist.</summary>
        static JsonObject TaskJson(TaskItem t, Ctx ctx, bool withDoc)
        {
            DateOnly today = ctx.Today;
            var o = new JsonObject
            {
                [@"id"] = t.Id,
                [@"client"] = Text(t.Client),
                [@"title"] = Text(t.Title),
                [@"state"] = StateKey(t.State),
                [@"due"] = t.Due is { } due ? Day(due) : null,
                [@"remind"] = t.Remind is { } r ? Day(r) : null,
                [@"overdue"] = t.Overdue(today),
                [@"dueSoon"] = t.DueSoon(today),
                [@"origin"] = Text(t.Origin, 50),
                [@"rule"] = Text(t.Rule, 50),
                [@"uncertain"] = t.Uncertain,
                [@"basis"] = Text(t.Basis),
            };
            if (withDoc && t.DocSha != null)
            {
                var doc = new JsonObject { [@"id"] = t.DocSha };
                ctx.AddFile(doc, t.DocPath);
                o[@"document"] = doc;
            }
            return o;
        }

        sealed class ListTasksTool(Deps deps) : DocTool(deps, ListTasks,
            @"Lists the tasks and deadlines of the shared clients (derived from documents or added by hand): ""open"" (not done), ""due"" (reminder "
            + @"reached or due today), ""overdue"", ""done"" or ""all"". Long lists are cut at ""limit"" with a ""nextCursor"" to continue.",
            new JsonObject
            {
                [@"state"] = Prop(@"string", @"Which tasks.", @"open", null, null, TaskStates),
                [@"client"] = Prop(@"string", @"Only this shared client."),
                [@"limit"] = Prop(@"integer", @"Maximum number of tasks.", DefaultLimit, 1, MaxLimit),
                [@"cursor"] = Prop(@"string", @"""nextCursor"" of the previous answer."),
            })
        {
            protected override JsonObject Run(McpArgs a, Ctx ctx)
            {
                string state = a.Choice(@"state", TaskStates) ?? @"open";
                string? client = a.Text(@"client") is { } c ? ctx.Client(c) : null;
                int limit = a.Int(@"limit", 1, MaxLimit) ?? DefaultLimit;
                int start = a.Cursor();
                ctx.Query = @"state=" + state + (client != null ? @",client" : "");
                DateOnly today = ctx.Today;
                Shared sh = ctx.Load();
                List<TaskItem> found = sh.Tasks.Where(t => (client == null || string.Equals(t.Client.Trim(), client, StringComparison.OrdinalIgnoreCase)) && state switch
                {
                    @"open" => t.State != TaskState.Done,
                    @"due" => t.DueSoon(today),
                    @"overdue" => t.Overdue(today),
                    @"done" => t.State == TaskState.Done,
                    _ => true,
                }).ToList();
                (int s, int end, bool more) = Page(start, limit, found.Count);
                var list = new JsonArray();
                for (int i = s; i < end; i++) list.Add(TaskJson(found[i], ctx, withDoc: true));
                ctx.Hits = list.Count;
                var result = new JsonObject { [@"tasks"] = list, [@"total"] = found.Count, [@"truncated"] = more };
                if (more) result[@"nextCursor"] = McpProtocol.EncodeCursor(end);
                return result;
            }
        }

        // ================================================================ list_overviews / get_overview

        /// <summary>Die lesbaren eigenen Übersichten (unlesbare Dateien fehlen).</summary>
        static List<OverviewDef> Customs(Deps deps)
        {
            if (deps.Overviews() is not { } store) return [];
            return [.. store.LoadAll().Where(o => o.Def != null && o.Def.Name.Trim().Length > 0).Select(o => o.Def!)];
        }

        sealed class ListOverviewsTool(Deps deps) : DocTool(deps, ListOverviews,
            @"Lists the overviews ai.TRI computes from the document data: the built-in ones (""builtin/..."") and the user's custom overviews "
            + @"(""custom/<name>""). Get one with get_overview.",
            new JsonObject())
        {
            protected override JsonObject Run(McpArgs a, Ctx ctx)
            {
                var list = new JsonArray();
                foreach ((OverviewKind kind, string name) in Overviews.Kinds)
                    list.Add(new JsonObject { [@"id"] = BuiltinPrefix + kind, [@"name"] = name, [@"kind"] = @"builtin" });
                foreach (OverviewDef d in Customs(Deps))
                {
                    var o = new JsonObject { [@"id"] = Text(CustomPrefix + d.Name.Trim(), 200), [@"name"] = Text(d.Name.Trim(), 200), [@"kind"] = @"custom" };
                    if (!string.IsNullOrWhiteSpace(d.Description)) o[@"description"] = Text(d.Description.Trim());
                    list.Add(o);
                }
                ctx.Hits = list.Count;
                return new JsonObject { [@"overviews"] = list };
            }
        }

        sealed class GetOverviewTool(Deps deps) : DocTool(deps, GetOverview,
            @"Computes an overview (id from list_overviews) from the document data of the shared clients, optionally for one client: title, columns, "
            + @"rows (cells as shown in ai.TRI; ""document"" where a row belongs to a document) and notes on what was not counted and why. Custom "
            + @"overviews also return their ""definition"" and ""problems"" of the definition. Long tables are cut at ""limit"" rows with a ""nextCursor"".",
            new JsonObject
            {
                [@"id"] = Prop(@"string", @"Overview id, e.g. ""builtin/Invoices"" or ""custom/<name>""."),
                [@"client"] = Prop(@"string", @"Only this shared client."),
                [@"limit"] = Prop(@"integer", @"Maximum number of rows.", DefaultRows, 1, MaxRows),
                [@"cursor"] = Prop(@"string", @"""nextCursor"" of the previous answer."),
            }, @"id")
        {
            protected override JsonObject Run(McpArgs a, Ctx ctx)
            {
                string id = a.Required(@"id").Trim();
                string? client = a.Text(@"client") is { } c ? ctx.Client(c) : null;
                int limit = a.Int(@"limit", 1, MaxRows) ?? DefaultRows;
                int start = a.Cursor();
                ctx.Query = Short(id) + (client != null ? @",client" : "");

                OverviewKind? kind = null;
                OverviewDef? def = null;
                if (id.StartsWith(BuiltinPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    string k = id.Substring(BuiltinPrefix.Length);
                    if (k.Length > 0 && char.IsLetter(k[0]) && !k.Contains(',') && Enum.TryParse(k, ignoreCase: true, out OverviewKind parsed) && Enum.IsDefined(parsed))
                        kind = parsed;
                }
                else if (id.StartsWith(CustomPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    string n = id.Substring(CustomPrefix.Length).Trim();
                    def = Customs(Deps).FirstOrDefault(d => string.Equals(d.Name.Trim(), n, StringComparison.OrdinalIgnoreCase));
                }
                if (kind == null && def == null) throw Denied(L.F("Übersicht nicht gefunden: {0}", Short(id)));

                Shared sh = ctx.Load(master: kind != null);
                ctx.Ct.ThrowIfCancellationRequested();
                ReportTable table;
                IReadOnlyList<string>? problems = null;
                if (kind is { } bk) table = Overviews.Build(bk, sh.Data, client, null);
                else
                {
                    OverviewResult r = CustomOverviews.Build(def!, sh.Data, client, ctx.Today);
                    table = r.Table;
                    problems = r.Problems;
                }
                ctx.Ct.ThrowIfCancellationRequested();

                // Belegpfade der Zeilen → Beleg (nur freigegebene); ein Pfad außerhalb der Freigaben nur als Dateiname
                var byPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (DocRecord d in sh.Docs)
                    if (!string.IsNullOrEmpty(d.Path)) byPath.TryAdd(d.Path, d.Sha);

                (int s, int end, bool more) = Page(start, limit, table.Rows.Count);
                var rows = new JsonArray();
                for (int i = s; i < end; i++)
                {
                    ctx.Ct.ThrowIfCancellationRequested();
                    ReportRow row = table.Rows[i];
                    var ro = new JsonObject { [@"cells"] = new JsonArray(row.Cells.Select(x => Text(x ?? "")).ToArray()) };
                    if (row.Total) ro[@"total"] = true;
                    if (row.Warning) ro[@"warning"] = true;
                    if (!string.IsNullOrEmpty(row.DocPath))
                    {
                        var doc = new JsonObject();
                        if (byPath.TryGetValue(row.DocPath, out string? sha)) doc[@"id"] = sha;
                        ctx.AddFile(doc, row.DocPath);
                        ro[@"document"] = doc;
                    }
                    rows.Add(ro);
                }
                var result = new JsonObject
                {
                    [@"title"] = Text(table.Title),
                    [@"columns"] = new JsonArray(table.Columns.Select(col => (JsonNode)new JsonObject { [@"name"] = Text(col.Name), [@"numeric"] = col.Numeric }).ToArray()),
                    [@"rows"] = rows,
                    [@"totalRows"] = table.Rows.Count,
                    [@"notes"] = new JsonArray(table.Notes.Take(100).Select(n => Text(n)).ToArray()),
                };
                if (problems != null) result[@"problems"] = new JsonArray(problems.Select(p => Text(p)).ToArray());
                if (def != null)
                {
                    JsonNode? definition = JsonNode.Parse(OverviewStore.Serialize(def));
                    result[@"definition"] = definition;
                }
                result[@"truncated"] = more;
                if (more) result[@"nextCursor"] = McpProtocol.EncodeCursor(end);
                ctx.Hits = rows.Count;
                if (!Fits(Without(result, @"rows")))
                    throw new McpToolError(L.T("Die Übersicht ist zu groß für eine Antwort."), McpLogEntry.Failed);
                return result;
            }

            /// <summary>Das Ergebnis ohne die Zeilen: passt schon das nicht, hilft auch Kürzen der Zeilen (durch die Sitzung) nicht.</summary>
            static JsonObject Without(JsonObject o, string list)
            {
                var copy = new JsonObject();
                foreach (KeyValuePair<string, JsonNode?> kv in o)
                    copy[kv.Key] = kv.Key == list ? new JsonArray() : kv.Value?.DeepClone();
                return copy;
            }
        }
    }
}
