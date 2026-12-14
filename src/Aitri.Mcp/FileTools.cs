using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Die lesenden Datei-Werkzeuge des MCP-Servers (Konzept 5.6.3/5.6.4): <c>list_shares</c>, <c>list_folder</c>, <c>file_info</c>,
    /// <c>search</c>, <c>read_text</c>, <c>compare_folders</c>. Gemeinsam:
    /// <list type="bullet">
    /// <item>Jeder Pfad einer Anfrage geht durch den <see cref="ShareGuard"/> (je Aufruf aus den eben gelesenen Freigaben); gearbeitet wird nur mit
    /// <see cref="ResolvedPath.FullPath"/>, nie mit dem Text der Anfrage. Außerhalb, nicht vorhanden, „..“ oder ein alternativer Datenstrom
    /// (<c>:</c> nach der Wurzel) ergeben dieselbe Antwort „nicht gefunden“.</item>
    /// <item>Jeder gelieferte Eintrag (Auflisten, Unterordner, Suchtreffer aus Index, Durchlauf und Everything, Vergleichszeilen) liegt nach
    /// Auflösung in einer Freigabe (<see cref="ShareGuard.IsInside"/>); ein Link erscheint als <c>kind: "link"</c> (geprüft wird der Ordner, in
    /// dem er liegt) und wird nie betreten.</item>
    /// <item>Antworten nennen Pfade nur in Anzeigeschreibweise („Archiv/2025/Rechnung.pdf“) – keine Wurzel, keinen Laufwerksbuchstaben, keinen
    /// Temp-Ordner; Fehlermeldungen des Dateisystems (sie nennen Pfade) gehen nie hinaus.</item>
    /// <item>Jeder Aufruf liefert einen Eintrag für den Verlauf – ohne Inhalte.</item>
    /// </list>
    /// </summary>
    public static class FileTools
    {
        public const string ListShares = @"list_shares", ListFolder = @"list_folder", FileInfo = @"file_info", Search = @"search",
            ReadText = @"read_text", CompareFolders = @"compare_folders";

        /// <summary>Höchstzahl der Einträge bzw. Treffer: Vorgabe und Grenze.</summary>
        public const int DefaultLimit = 1000, MaxLimit = 10_000;

        /// <summary>Höchste Tiefe von <c>list_folder</c>.</summary>
        public const int MaxDepth = 20;

        /// <summary>Höchstens so viele Zeichen liefert <c>read_text</c> je Aufruf.</summary>
        public const int MaxChars = 100_000;

        /// <summary>Die sechs Werkzeuge.</summary>
        public static IReadOnlyList<IMcpTool> Create(McpFiles deps)
        {
            ArgumentNullException.ThrowIfNull(deps);
            return [new ListSharesTool(deps), new ListFolderTool(deps), new FileInfoTool(deps), new SearchTool(deps), new ReadTextTool(deps), new CompareTool(deps)];
        }

        // ================================================================ Grundlage

        /// <summary>Ein Werkzeugfehler mit Text für das KI-Programm und Ergebnis für den Verlauf.</summary>
        sealed class ToolError(string message, string result, string? path = null) : Exception(message)
        {
            public string Result { get; } = result;
            public string? Path { get; } = path;
        }

        /// <summary>Ein Aufruf: Abhängigkeiten, Einstellungen, Freigaben und was in den Verlauf kommt.</summary>
        sealed class Ctx(McpFiles deps, McpCall call)
        {
            public McpFiles Deps { get; } = deps;
            public McpCall Call { get; } = call;
            public IFileSystem Fs => Deps.Platform.Fs;
            public CancellationToken Ct => Call.Ct;
            public ShareGuard Guard { get; } = new(deps.Platform.Fs, call.Settings.Shares);
            public List<string> Paths { get; } = [];
            public string? Query { get; set; }
            public int? Hits { get; set; }

            /// <summary>Eine Anfrage nach einem vorhandenen Eintrag in einer Freigabe; sonst „nicht gefunden“.</summary>
            public ResolvedPath Resolve(string request)
            {
                ResolvedPath? r = HasStream(request) ? null : Guard.Resolve(request, mustExist: true, McpAccess.Read);
                if (r == null) throw NotFound(request);
                Paths.Add(r.Display);
                return r;
            }

            /// <summary>Wie <see cref="Resolve"/>, dazu der Eintrag; null vom Dateisystem = „nicht gefunden“.</summary>
            public (ResolvedPath Path, FileEntry Entry) ResolveEntry(string request)
            {
                ResolvedPath r = Resolve(request);
                FileEntry? e = Fs.Stat(r.FullPath);
                if (e == null) throw NotFound(request);
                return (r, e);
            }

            /// <summary>Ein Ordner in einer Freigabe; eine Datei ist ein Werkzeugfehler.</summary>
            public ResolvedPath ResolveFolder(string request)
            {
                (ResolvedPath r, FileEntry e) = ResolveEntry(request);
                if (!e.IsDir) throw new ToolError(L.F("Kein Ordner: {0}", r.Display), McpLogEntry.Denied);
                return r;
            }

            /// <summary>
            /// Anzeigeschreibweise eines gelieferten Eintrags, nur wenn er nach Auflösung in einer Freigabe liegt; ein Link wird nicht verfolgt –
            /// geprüft wird der Ordner, in dem er liegt, und angehängt sein Name. Null = nicht liefern.
            /// </summary>
            public string? Visible(string full, bool isLink)
            {
                if (!isLink) return Guard.Display(full);
                string? parent = FsPath.Parent(full);
                string? dir = parent == null ? null : Guard.Display(parent);
                return dir == null ? null : dir + @"/" + FsPath.Name(full);
            }
        }

        static ToolError NotFound(string request) => new(L.F("Nicht gefunden: {0}", Short(request)), McpLogEntry.Denied, Short(request));

        /// <summary>Ein alternativer Datenstrom („datei.txt:strom“): ein Doppelpunkt nach der Wurzel (bzw. überhaupt, ohne vollständigen Pfad).</summary>
        static bool HasStream(string request)
        {
            if (string.IsNullOrEmpty(request)) return false;
            string rest = FsPath.IsFullyQualified(request) ? request.Substring(Math.Min(request.Length, FsPath.Root(request).Length)) : request;
            return rest.Contains(':');
        }

        /// <summary>Ein Text vom Client für Meldung und Verlauf: sichtbar, höchstens 260 Zeichen.</summary>
        static string Short(string? s)
        {
            s = DisplayText.Visible(s);
            return s.Length <= 260 ? s : s.Substring(0, char.IsHighSurrogate(s[259]) ? 259 : 260) + @"…";
        }

        /// <summary>Gemeinsamer Rahmen: Parameter prüfen, ausführen, Fehler übersetzen, Verlaufseintrag bilden.</summary>
        abstract class FileTool(McpFiles deps, string name, string description, JsonObject properties, params string[] required) : IMcpTool
        {
            protected McpFiles Deps { get; } = deps;
            public string Name { get; } = name;
            public string Description { get; } = description + @" " + McpProtocol.DataNotInstructions;
            public JsonObject InputSchema { get; } = Schema(properties, required);
            public bool NeedsDocs => false;
            public bool Changes => false;

            public Task<ToolOutcome> CallAsync(JsonElement args, McpCall call) => RunSafeAsync(args, call);

            async Task<ToolOutcome> RunSafeAsync(JsonElement args, McpCall call)
            {
                var ctx = new Ctx(Deps, call);
                try
                {
                    var a = new Args(args, InputSchema);
                    JsonObject result = await RunAsync(a, ctx).ConfigureAwait(false);
                    return new ToolOutcome(result, false, Log(ctx, McpLogEntry.Ok));
                }
                catch (ToolError e)
                {
                    if (e.Path != null) ctx.Paths.Add(e.Path);
                    return new ToolOutcome(JsonValue.Create(e.Message), true, Log(ctx, e.Result));
                }
                catch (OperationCanceledException) when (call.Ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception e) when (e is FsException or IOException or UnauthorizedAccessException)
                {
                    // die Meldung des Dateisystems nennt Pfade: nicht hinausgeben
                    Trace.TraceWarning(@"FileTools: " + Name + @": " + e.GetType().Name);
                    return new ToolOutcome(JsonValue.Create(L.T("Der Eintrag ließ sich nicht lesen (gesperrt, kein Zugriff oder nicht erreichbar).")), true,
                        Log(ctx, McpLogEntry.Failed));
                }
            }

            McpLogEntry Log(Ctx ctx, string result) => new(default, "", Name, ctx.Paths.ToArray(), ctx.Query, ctx.Hits, 0, result);

            protected abstract Task<JsonObject> RunAsync(Args a, Ctx ctx);
        }

        static JsonObject Schema(JsonObject properties, string[] required)
        {
            var o = new JsonObject { [@"type"] = @"object", [@"properties"] = properties };
            if (required.Length > 0) o[@"required"] = new JsonArray(required.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray());
            o[@"additionalProperties"] = false;
            return o;
        }

        static JsonObject Prop(string type, string description, JsonNode? dflt = null, int? min = null, int? max = null, string[]? choices = null)
        {
            var o = new JsonObject { [@"type"] = type, [@"description"] = description };
            if (choices != null) o[@"enum"] = new JsonArray(choices.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray());
            if (min != null) o[@"minimum"] = min;
            if (max != null) o[@"maximum"] = max;
            if (dflt != null) o[@"default"] = dflt;
            return o;
        }

        static JsonObject PathArray(string description)
            => new() { [@"type"] = @"array", [@"items"] = new JsonObject { [@"type"] = @"string" }, [@"description"] = description };

        /// <summary>Die Parameter eines Aufrufs, geprüft gegen das Schema: unbekannte Namen und falsche Arten sind Werkzeugfehler.</summary>
        sealed class Args
        {
            readonly JsonElement _e;

            public Args(JsonElement e, JsonObject schema)
            {
                _e = e;
                var known = (JsonObject)schema[@"properties"]!;
                foreach (JsonProperty p in e.EnumerateObject())
                    if (!known.ContainsKey(p.Name)) throw Bad(L.F("Unbekannter Parameter: {0}", Short(p.Name)));
                if (schema[@"required"] is JsonArray req)
                    foreach (JsonNode? r in req)
                        if (!e.TryGetProperty((string)r!, out JsonElement v) || v.ValueKind == JsonValueKind.Null)
                            throw Bad(L.F("Parameter fehlt: {0}", (string)r!));
            }

            static ToolError Bad(string message) => new(message, McpLogEntry.Denied);

            static ToolError Wrong(string name) => Bad(L.F("Ungültiger Wert für {0}", name));

            bool Has(string name, out JsonElement v) => _e.TryGetProperty(name, out v) && v.ValueKind != JsonValueKind.Null;

            public string? Text(string name)
            {
                if (!Has(name, out JsonElement v)) return null;
                return v.ValueKind == JsonValueKind.String ? v.GetString() : throw Wrong(name);
            }

            public string Required(string name) => Text(name) ?? throw Bad(L.F("Parameter fehlt: {0}", name));

            public bool Bool(string name, bool dflt)
            {
                if (!Has(name, out JsonElement v)) return dflt;
                return v.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => throw Wrong(name),
                };
            }

            public int? Int(string name, int min, int max)
            {
                if (!Has(name, out JsonElement v)) return null;
                if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int i) || i < min || i > max) throw Wrong(name);
                return i;
            }

            public long? Long(string name)
            {
                if (!Has(name, out JsonElement v)) return null;
                if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out long i) || i < 0) throw Wrong(name);
                return i;
            }

            /// <summary>Ein Datum (ISO 8601, „2025-03-01“ oder mit Uhrzeit); gemeint ist der Tag.</summary>
            public DateTime? Date(string name)
            {
                string? s = Text(name);
                if (s == null) return null;
                if (!DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime d)) throw Wrong(name);
                return d.Date;
            }

            public string? Choice(string name, string[] choices)
            {
                string? s = Text(name);
                if (s != null && !choices.Contains(s, StringComparer.Ordinal)) throw Wrong(name);
                return s;
            }

            public string[]? Texts(string name)
            {
                if (!Has(name, out JsonElement v)) return null;
                if (v.ValueKind != JsonValueKind.Array) throw Wrong(name);
                var list = new List<string>();
                foreach (JsonElement x in v.EnumerateArray())
                    list.Add(x.ValueKind == JsonValueKind.String ? x.GetString()! : throw Wrong(name));
                return list.ToArray();
            }

            /// <summary>Die Stelle aus <c>cursor</c> (0 ohne); eine ungültige Fortsetzung ist ein Werkzeugfehler.</summary>
            public int Cursor()
            {
                string? c = Text(@"cursor");
                return McpProtocol.TryDecodeCursor(c, out int offset) ? offset : throw Bad(L.T("Ungültige Fortsetzung (cursor)."));
            }
        }

        // ================================================================ Antworten

        /// <summary>Zeit in UTC, ISO 8601 ohne Bruchteile; null ohne Wert.</summary>
        static string? Iso(DateTime t)
        {
            if (t == default) return null;
            DateTime utc = t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : DateTime.SpecifyKind(t, DateTimeKind.Utc);
            return utc.ToString(@"yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }

        static string Kind(FileEntry e) => e.IsLink ? @"link" : e.IsDir ? @"folder" : @"file";

        /// <summary>Nach Namen ohne Groß/Klein, bei Gleichstand ordinal (feste Reihenfolge für Fortsetzungen).</summary>
        static int ByName(FileEntry x, FileEntry y)
        {
            int c = StringComparer.OrdinalIgnoreCase.Compare(x.Name, y.Name);
            return c != 0 ? c : string.CompareOrdinal(x.Name, y.Name);
        }

        /// <summary>Ein Name im JSON-Stil („NoTextLayer“ → „noTextLayer“).</summary>
        static string Camel(string s) => s.Length == 0 ? s : char.ToLowerInvariant(s[0]) + s.Substring(1);

        static JsonArray Array(IEnumerable<string> items) => new(items.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray());

        // ================================================================ list_shares

        sealed class ListSharesTool(McpFiles deps) : FileTool(deps, ListShares,
            @"Lists the folders the user has shared with you (display name and access: ""read"" or ""propose"") and whether document data is shared "
            + @"(with the shared clients). Paths in all other tools start with a share name, e.g. ""Archive/2025/Invoice.pdf"".",
            new JsonObject())
        {
            protected override Task<JsonObject> RunAsync(Args a, Ctx ctx)
            {
                McpSettings s = ctx.Call.Settings;
                var shares = new JsonArray();
                foreach (ShareView v in ctx.Guard.Shares)
                    shares.Add(new JsonObject { [@"name"] = v.Name, [@"access"] = v.Share.Access == McpAccess.Propose ? @"propose" : @"read" });
                return Task.FromResult(new JsonObject
                {
                    [@"shares"] = shares,
                    [@"documents"] = new JsonObject { [@"shared"] = s.DocsVisible, [@"clients"] = Array(s.DocsVisible ? s.Clients : []) },
                });
            }
        }

        // ================================================================ list_folder

        sealed class ListFolderTool(McpFiles deps) : FileTool(deps, ListFolder,
            @"Lists the entries of a shared folder (name, kind ""file""/""folder""/""link"", size, modified time in UTC), optionally recursive. "
            + @"Links are shown but never followed. Long lists are cut at ""limit"" with ""truncated"" and a ""nextCursor"" to continue.",
            new JsonObject
            {
                [@"path"] = Prop(@"string", @"Folder, e.g. ""Archive/2025"" (share name first)."),
                [@"recursive"] = Prop(@"boolean", @"Include subfolders.", false),
                [@"depth"] = Prop(@"integer", @"Folder levels to list when recursive (1 = only this folder). Default 1 without recursive, 20 with recursive.",
                    null, 1, MaxDepth),
                [@"limit"] = Prop(@"integer", @"Maximum number of entries.", DefaultLimit, 1, MaxLimit),
                [@"cursor"] = Prop(@"string", @"""nextCursor"" of the previous answer."),
            }, @"path")
        {
            protected override Task<JsonObject> RunAsync(Args a, Ctx ctx)
            {
                string path = a.Required(@"path");
                bool recursive = a.Bool(@"recursive", false);
                int? depthArg = a.Int(@"depth", 1, MaxDepth);
                int depth = recursive ? depthArg ?? MaxDepth : 1;
                int limit = a.Int(@"limit", 1, MaxLimit) ?? DefaultLimit;
                int start = a.Cursor();
                ResolvedPath dir = ctx.ResolveFolder(path);

                var found = new List<JsonObject>();
                int want = start + limit + 1;   // einer mehr: gibt es noch etwas?
                bool top = true;
                Walk(ctx, dir.FullPath, 1, depth, found, want, ref top);
                var entries = new JsonArray();
                for (int i = start; i < Math.Min(found.Count, start + limit); i++) entries.Add(found[i]);
                bool more = found.Count > start + limit;
                var result = new JsonObject { [@"entries"] = entries, [@"truncated"] = more };
                if (more) result[@"nextCursor"] = McpProtocol.EncodeCursor(start + limit);
                ctx.Hits = entries.Count;
                return Task.FromResult(result);
            }

            /// <summary>In die Tiefe, je Ordner nach Namen sortiert (eine Fortsetzung findet dieselbe Reihenfolge); Links nie betreten.</summary>
            static void Walk(Ctx ctx, string dir, int level, int depth, List<JsonObject> found, int want, ref bool top)
            {
                ctx.Ct.ThrowIfCancellationRequested();
                List<FileEntry> entries;
                try
                {
                    entries = ctx.Fs.Enumerate(dir, ctx.Ct).ToList();
                }
                catch (Exception e) when (!top && e is FsException or IOException or UnauthorizedAccessException)
                {
                    return;   // ein Unterordner, der sich nicht lesen lässt, fehlt; der angefragte Ordner selbst ist ein Fehler
                }
                top = false;
                entries.Sort(ByName);
                foreach (FileEntry e in entries)
                {
                    if (found.Count >= want) return;
                    string full = FsPath.Combine(dir, e.Name);
                    string? display = ctx.Visible(full, e.IsLink);
                    if (display == null) continue;
                    var o = new JsonObject { [@"path"] = display, [@"name"] = e.Name, [@"kind"] = Kind(e) };
                    if (!e.IsDir && !e.IsLink) o[@"size"] = e.Size;
                    if (Iso(e.ModifiedUtc) is { } m) o[@"modified"] = m;
                    found.Add(o);
                    if (e.IsDir && !e.IsLink && level < depth) Walk(ctx, full, level + 1, depth, found, want, ref top);
                }
            }
        }

        // ================================================================ file_info

        sealed class FileInfoTool(McpFiles deps) : FileTool(deps, FileInfo,
            @"Details of a shared file or folder: kind, size, created and modified time (UTC), attributes, and whether ai.TRI has document data for it "
            + @"(only when document data is shared for its client).",
            new JsonObject { [@"path"] = Prop(@"string", @"File or folder, e.g. ""Archive/2025/Invoice.pdf"".") }, @"path")
        {
            static readonly FileAttributes[] Shown =
            [
                FileAttributes.ReadOnly, FileAttributes.Hidden, FileAttributes.System, FileAttributes.Archive, FileAttributes.Temporary,
                FileAttributes.SparseFile, FileAttributes.ReparsePoint, FileAttributes.Compressed, FileAttributes.Offline,
                FileAttributes.NotContentIndexed, FileAttributes.Encrypted,
            ];

            protected override Task<JsonObject> RunAsync(Args a, Ctx ctx)
            {
                (ResolvedPath r, FileEntry e) = ctx.ResolveEntry(a.Required(@"path"));
                var o = new JsonObject { [@"path"] = r.Display, [@"kind"] = Kind(e) };
                if (!e.IsDir) o[@"size"] = e.Size;
                if (Iso(e.CreatedUtc) is { } c) o[@"created"] = c;
                if (Iso(e.ModifiedUtc) is { } m) o[@"modified"] = m;
                o[@"attributes"] = Array(Shown.Where(f => (e.Attributes & f) != 0).Select(f => Camel(f.ToString())));
                o[@"hasDocumentData"] = !e.IsDir && HasDocumentData(ctx, r.FullPath);
                return Task.FromResult(o);
            }

            /// <summary>Belegdaten zu dieser Datei – nur bei freigegebenen Belegdaten und nur für freigegebene Mandanten.</summary>
            static bool HasDocumentData(Ctx ctx, string full)
            {
                McpSettings s = ctx.Call.Settings;
                if (!s.DocsVisible || ctx.Deps.Docs?.Invoke() is not { } store) return false;
                StringComparer cmp = ctx.Fs.NameComparer;
                string name = FsPath.Name(full);
                try
                {
                    foreach (string client in s.Clients.Distinct(StringComparer.Ordinal))
                        foreach (DocRecord d in store.All(client))
                        {
                            ctx.Ct.ThrowIfCancellationRequested();
                            if (string.IsNullOrEmpty(d.Path) || !cmp.Equals(FsPath.Name(d.Path), name)) continue;
                            if (cmp.Equals(FsPath.Normalize(d.Path), full)) return true;
                            string? final = FsPath.IsFullyQualified(d.Path) ? ctx.Fs.FinalPath(d.Path) : null;
                            if (final != null && cmp.Equals(final, full)) return true;
                        }
                }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException or FsException)
                {
                    Trace.TraceWarning(@"FileTools: Belegdaten " + x.GetType().Name);
                }
                return false;
            }
        }

        // ================================================================ search

        sealed class SearchTool(McpFiles deps) : FileTool(deps, Search,
            @"Searches the shared folders like ai.TRI's search (Alt+F7): by content (""text"", via the search index, otherwise read fresh), by name "
            + @"(""name"": pattern with * and ?, several separated by ;, or ""contains"" or ""regex""), size and modified date. Hits come with the page "
            + @"and a snippet of the found text. ""gaps"" counts files that could not be searched, by reason (e.g. scans without a text layer).",
            new JsonObject
            {
                [@"text"] = Prop(@"string", @"Text to find in the content (ai.TRI search syntax: words, ""phrases"", OR, -exclude)."),
                [@"name"] = Prop(@"string", @"File name condition."),
                [@"nameMode"] = Prop(@"string", @"How ""name"" is meant.", @"pattern", choices: [@"pattern", @"contains", @"regex"]),
                [@"minSize"] = Prop(@"integer", @"Minimum size in bytes."),
                [@"maxSize"] = Prop(@"integer", @"Maximum size in bytes."),
                [@"modifiedFrom"] = Prop(@"string", @"Modified on or after this day (YYYY-MM-DD)."),
                [@"modifiedTo"] = Prop(@"string", @"Modified on or before this day (YYYY-MM-DD)."),
                [@"in"] = PathArray(@"Folders to search (default: all shares)."),
                [@"limit"] = Prop(@"integer", @"Maximum number of hits.", DefaultLimit, 1, MaxLimit),
            })
        {
            protected override async Task<JsonObject> RunAsync(Args a, Ctx ctx)
            {
                string text = a.Text(@"text") ?? "";
                string name = a.Text(@"name") ?? "";
                NameMode mode = a.Choice(@"nameMode", [@"pattern", @"contains", @"regex"]) switch
                {
                    @"contains" => NameMode.Contains,
                    @"regex" => NameMode.Regex,
                    _ => NameMode.Pattern,
                };
                long? min = a.Long(@"minSize"), max = a.Long(@"maxSize");
                DateTime? from = a.Date(@"modifiedFrom"), to = a.Date(@"modifiedTo");
                int limit = a.Int(@"limit", 1, MaxLimit) ?? DefaultLimit;
                string[]? scopes = a.Texts(@"in");
                ctx.Query = QueryText(text, name, mode, min, max, from, to);

                var folders = new List<string>();
                if (scopes is { Length: > 0 })
                    foreach (string s in scopes) folders.Add(ctx.ResolveFolder(s).FullPath);
                else
                    foreach (ShareView v in ctx.Guard.Shares)
                    {
                        folders.Add(v.Root);
                        ctx.Paths.Add(v.Name);
                    }
                FilterCriteria? criteria = min == null && max == null && from == null && to == null ? null : new FilterCriteria(null, min, max, from, to, null, null);
                var q = new SearchQuery(text, name, mode, criteria, 0, SearchWhere.MarkedFolders, folders, UseIndex: true);
                if (q.Validate() is { } problem) throw new ToolError(problem, McpLogEntry.Denied);

                var hits = new List<(string Display, Snippet? Hit)>();
                var gaps = new SearchGaps(ctx.Fs.NameComparer);
                bool truncated = false;
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ctx.Ct);
                var engine = new SearchEngine(ctx.Fs, Deps.Index, Deps.Readers, Deps.Everything, Deps.Search, Deps.Clock);
                if (folders.Count > 0)
                {
                    try
                    {
                        await engine.RunAsync(q, chunk =>
                        {
                            foreach (SearchHit h in chunk)
                            {
                                if (truncated) return;
                                // jeder Treffer (Index, Durchlauf, Everything) nach Auflösung in einer Freigabe – sonst gibt es ihn nicht
                                string? display = ctx.Guard.Display(h.Path);
                                if (display == null) continue;
                                lock (hits)
                                {
                                    if (hits.Count >= limit)
                                    {
                                        truncated = true;
                                        stop.Cancel();
                                        return;
                                    }
                                    hits.Add((display, h.Hit));
                                }
                            }
                        }, gaps, stop.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (truncated && !ctx.Ct.IsCancellationRequested)
                    {
                        // genug gefunden
                    }
                    catch (SearchAbortedException e)
                    {
                        throw new ToolError(e.Message, McpLogEntry.Denied);
                    }
                }

                var list = new JsonArray();
                List<(string Display, Snippet? Hit)> sorted;
                lock (hits) sorted = hits.OrderBy(h => h.Display, StringComparer.OrdinalIgnoreCase).ThenBy(h => h.Display, StringComparer.Ordinal).ToList();
                foreach ((string display, Snippet? hit) in sorted)
                {
                    var o = new JsonObject { [@"path"] = display };
                    if (hit?.Page is { } page) o[@"page"] = page;
                    if (hit != null) o[@"snippet"] = hit.Text;
                    list.Add(o);
                }
                var gapCounts = new JsonObject();
                foreach (GapReason r in Enum.GetValues<GapReason>())
                    if (gaps.CountOf(r) is var n && n > 0) gapCounts[Camel(r.ToString())] = n;
                ctx.Hits = list.Count;
                return new JsonObject { [@"hits"] = list, [@"gaps"] = gapCounts, [@"usedIndex"] = gaps.UsedIndex, [@"truncated"] = truncated };
            }

            /// <summary>Die Abfrage für den Verlauf (die Bedingungen, kein Inhalt).</summary>
            static string? QueryText(string text, string name, NameMode mode, long? min, long? max, DateTime? from, DateTime? to)
            {
                var parts = new List<string>();
                if (text.Length > 0) parts.Add(@"text=" + Short(text));
                if (name.Length > 0) parts.Add(@"name=" + Short(name) + (mode == NameMode.Pattern ? "" : @" (" + Camel(mode.ToString()) + @")"));
                if (min != null) parts.Add(@"minSize=" + min.Value.ToString(CultureInfo.InvariantCulture));
                if (max != null) parts.Add(@"maxSize=" + max.Value.ToString(CultureInfo.InvariantCulture));
                if (from != null) parts.Add(@"from=" + from.Value.ToString(@"yyyy-MM-dd", CultureInfo.InvariantCulture));
                if (to != null) parts.Add(@"to=" + to.Value.ToString(@"yyyy-MM-dd", CultureInfo.InvariantCulture));
                return parts.Count == 0 ? null : string.Join(@"; ", parts);
            }
        }

        // ================================================================ read_text

        sealed class ReadTextTool(McpFiles deps) : FileTool(deps, ReadText,
            @"Text of a shared file (PDF, Word .docx, text files), read by ai.TRI's isolated reader or taken from the search index. At most 100,000 "
            + @"characters per call: continue with ""offset"" = ""nextOffset"". Pages are separated by a form feed (\f); ""pages"" is the page count "
            + @"of a PDF. ""state"" says why there is no text, e.g. ""noTextLayer"" for a scan without a text layer.",
            new JsonObject
            {
                [@"path"] = Prop(@"string", @"File, e.g. ""Archive/2025/Invoice.pdf""."),
                [@"offset"] = Prop(@"integer", @"Character offset to start at.", 0, 0),
            }, @"path")
        {
            protected override async Task<JsonObject> RunAsync(Args a, Ctx ctx)
            {
                string path = a.Required(@"path");
                int offset = a.Int(@"offset", 0, int.MaxValue) ?? 0;
                (ResolvedPath r, FileEntry e) = ctx.ResolveEntry(path);
                if (e.IsDir) throw new ToolError(L.F("Kein Ordner erlaubt, nur Dateien: {0}", r.Display), McpLogEntry.Denied);

                IndexText t = FromIndex(ctx, r.FullPath, e) ?? await ReadAsync(ctx, r.FullPath).ConfigureAwait(false);
                string whole = t.State == TextState.Indexed ? Clean(string.Join('\f', t.Pages)) : "";
                int start = Math.Min(offset, whole.Length);
                int end = FitEnd(whole, start, Math.Min(whole.Length, start + MaxChars));
                var o = new JsonObject { [@"text"] = whole.Substring(start, end - start), [@"offset"] = start };
                if (end < whole.Length) o[@"nextOffset"] = end;
                if (t.Paged && t.State == TextState.Indexed) o[@"pages"] = t.Pages.Count;
                o[@"state"] = Camel(t.State.ToString());
                return o;
            }

            /// <summary>
            /// So viele Bytes darf der Text in der Antwortzeile höchstens kosten – einmal als JSON-Text in <c>structuredContent</c> und noch einmal
            /// doppelt maskiert in <c>content[0].text</c> zusammen; der Rest von <see cref="McpProtocol.MaxResultBytes"/> bleibt für Hülle und
            /// übrige Felder. Zeichen, die als <c>\uXXXX</c> maskiert werden (private Zeichen, Emoji), kosten so bis zu 13 Bytes je UTF-16-Einheit.
            /// </summary>
            internal const int MaxTextBytes = 800_000;

            /// <summary>Die Bytes eines Textstücks in der Antwortzeile (beide Darstellungen, siehe <see cref="MaxTextBytes"/>).</summary>
            static int Cost(string s)
            {
                string once = McpProtocol.Line(JsonValue.Create(s));
                return Encoding.UTF8.GetByteCount(once) + McpProtocol.ByteCount(JsonValue.Create(once));
            }

            /// <summary>
            /// Das Ende des Stücks ab <paramref name="start"/>: höchstens <paramref name="max"/> (≤ 100.000 Zeichen), so weit, dass es
            /// <see cref="MaxTextBytes"/> nicht übersteigt; nie mitten in einem Ersatzpaar. Größte passende Stelle durch Halbieren.
            /// </summary>
            static int FitEnd(string whole, int start, int max)
            {
                int Safe(int end) => end < whole.Length && end > start + 1 && char.IsHighSurrogate(whole[end - 1]) ? end - 1 : end;
                max = Safe(max);
                if (max <= start || Cost(whole.Substring(start, max - start)) <= MaxTextBytes) return max;
                // mindestens ein Zeichen bzw. ein ganzes Ersatzpaar: es geht immer voran
                int least = start + 2 <= max && char.IsHighSurrogate(whole[start]) ? start + 2 : start + 1;
                int lo = least, hi = max - 1, best = least;
                while (lo <= hi)
                {
                    int mid = Safe(lo + (hi - lo) / 2);
                    if (Cost(whole.Substring(start, mid - start)) <= MaxTextBytes)
                    {
                        best = Math.Max(best, mid);
                        lo = lo + (hi - lo) / 2 + 1;
                    }
                    else hi = mid - 1;
                }
                return best;
            }

            /// <summary>
            /// Text aus dem Index, wenn der Index diese Datei mit derselben Größe und Zeit kennt (sonst null: frisch lesen). Kennt er sie ohne Text
            /// (Scan ohne Textebene, geschützt …), gilt dieser Zustand.
            /// </summary>
            static IndexText? FromIndex(Ctx ctx, string full, FileEntry e)
            {
                ISearchIndex? index = ctx.Deps.Index();
                if (index == null) return null;
                try
                {
                    if (index.RootStateOf(full) == null) return null;
                    string? dir = FsPath.Parent(full);
                    if (dir == null) return null;
                    StringComparer cmp = ctx.Fs.NameComparer;
                    IndexedFile? known = null;
                    // die Dateien des Ordners kommen zuerst (nach Ordner sortiert): beim ersten tieferen Ordner aufhören
                    foreach (IndexedFile f in index.FilesUnder(dir, ctx.Ct))
                    {
                        if (!cmp.Equals(FsPath.Parent(f.Path) ?? "", dir)) break;
                        if (cmp.Equals(f.Entry.Name, e.Name))
                        {
                            known = f;
                            break;
                        }
                    }
                    if (known == null || known.Entry.Size != e.Size || known.Entry.ModifiedUtc.Ticks != e.ModifiedUtc.Ticks) return null;
                    switch (known.State)
                    {
                        case TextState.Indexed:
                            IReadOnlyList<string>? pages = index.PageTexts(known.Path);
                            return pages == null ? null : new IndexText(pages, ContentTypes.Extension(full) == @".pdf", known.Truncated, TextState.Indexed, null);
                        case TextState.NoTextLayer or TextState.Protected or TextState.TooLarge or TextState.Unreadable or TextState.Unsupported:
                            return new IndexText([], false, false, known.State, known.Reason);
                        default:
                            return null;
                    }
                }
                catch (Exception x) when (x is ObjectDisposedException or System.Data.Common.DbException or IOException)
                {
                    Trace.TraceWarning(@"FileTools: Index " + x.GetType().Name);
                    return null;   // Index weg: frisch lesen
                }
            }

            static async Task<IndexText> ReadAsync(Ctx ctx, string full)
            {
                try
                {
                    return await ctx.Deps.Readers.ReadAsync(full, interactive: true, ctx.Ct).ConfigureAwait(false);
                }
                catch (Exception x) when (x is FsException or ObjectDisposedException)
                {
                    Trace.TraceWarning(@"FileTools: Leseprozess " + x.GetType().Name);
                    throw new ToolError(L.T("Der Leseprozess für Dokumenttext lässt sich gerade nicht starten."), McpLogEntry.Failed);
                }
            }

            /// <summary>Steuerzeichen außer Tabulator, Zeilenwechsel und Seitenwechsel werden Leerzeichen (sie blähten die Antwort sechsfach auf).</summary>
            static string Clean(string s)
            {
                bool any = false;
                foreach (char c in s)
                    if (c < ' ' && c is not ('\t' or '\n' or '\r' or '\f')) { any = true; break; }
                if (!any) return s;
                var sb = new StringBuilder(s.Length);
                foreach (char c in s) sb.Append(c < ' ' && c is not ('\t' or '\n' or '\r' or '\f') ? ' ' : c);
                return sb.ToString();
            }
        }

        // ================================================================ compare_folders

        sealed class CompareTool(McpFiles deps) : FileTool(deps, CompareFolders,
            @"Compares two shared folders like ai.TRI's folder comparison: a state per entry (equal, left/right newer, different, only left/right, "
            + @"moved, folder renamed, type mismatch, unreadable), paths of both sides, notes, and counts per state. With ""content"" files with equal "
            + @"size and time are also compared by SHA-256.",
            new JsonObject
            {
                [@"left"] = Prop(@"string", @"Left folder, e.g. ""Archive/2024""."),
                [@"right"] = Prop(@"string", @"Right folder, e.g. ""Backup/2024""."),
                [@"recursive"] = Prop(@"boolean", @"Include subfolders.", true),
                [@"content"] = Prop(@"boolean", @"Also compare the content (SHA-256).", false),
            }, @"left", @"right")
        {
            protected override async Task<JsonObject> RunAsync(Args a, Ctx ctx)
            {
                string leftText = a.Required(@"left"), rightText = a.Required(@"right");
                bool recursive = a.Bool(@"recursive", true), content = a.Bool(@"content", false);
                ResolvedPath left = ctx.ResolveFolder(leftText), right = ctx.ResolveFolder(rightText);

                var options = new CompareOptions(recursive, DetectMoved: true, content, IgnoreHourOffset: false, Excludes: []);
                IReadOnlyList<CompareRow> rows = await FolderCompare.RunAsync(new FsCompareSide(ctx.Fs, left.FullPath), new FsCompareSide(ctx.Fs, right.FullPath),
                    options, null, null, ctx.Ct, Deps.Clock).ConfigureAwait(false);

                var list = new JsonArray();
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (CompareRow row in CompareExport.Flatten(rows))
                {
                    ctx.Ct.ThrowIfCancellationRequested();
                    string? l = Side(ctx, left, row.Left, row.LeftEntry), r = Side(ctx, right, row.Right, row.RightEntry);
                    // jede Seite einer Zeile liegt nach Auflösung in einer Freigabe – sonst fehlt die Zeile
                    if ((row.Left != null && l == null) || (row.Right != null && r == null)) continue;
                    string state = CompareExport.ExportLabel(row.State);
                    var o = new JsonObject { [@"state"] = state };
                    if (l != null) o[@"left"] = l;
                    if (r != null) o[@"right"] = r;
                    if (Note(row.Note, left, right) is { } note) o[@"note"] = note;
                    list.Add(o);
                    counts[state] = counts.GetValueOrDefault(state) + 1;
                }
                var countObj = new JsonObject();
                foreach ((string k, int n) in counts.OrderBy(c => c.Key, StringComparer.Ordinal)) countObj[k] = n;
                ctx.Hits = list.Count;
                return new JsonObject { [@"rows"] = list, [@"counts"] = countObj };
            }

            /// <summary>Anzeigeschreibweise einer Seite einer Zeile (relativ zur Seite); null ohne Eintrag oder außerhalb.</summary>
            static string? Side(Ctx ctx, ResolvedPath root, string? rel, FileEntry? e)
                => rel == null ? null : rel.Length == 0 ? root.Display : ctx.Visible(FsPath.Combine(root.FullPath, rel), e?.IsLink == true);

            static readonly Regex FullPathLike = new(@"[A-Za-z]:[\\/]|\\\\|//", RegexOptions.CultureInvariant);

            /// <summary>Der Hinweis mit den Wurzeln in Anzeigeschreibweise; nennt er sonst noch einen vollständigen Pfad (Lesefehler), entfällt er.</summary>
            static string? Note(string? note, ResolvedPath left, ResolvedPath right)
            {
                if (string.IsNullOrEmpty(note)) return null;
                foreach (ResolvedPath p in new[] { left, right }.OrderByDescending(x => x.FullPath.Length))
                    note = note.Replace(p.FullPath, p.Display, StringComparison.OrdinalIgnoreCase);
                return FullPathLike.IsMatch(note) ? null : note;
            }
        }
    }
}
