using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Eine MCP-Sitzung (eine Verbindung eines KI-Programms, Konzept 5.6.2/5.6.8): nimmt Zeilen an (<see cref="HandleLineAsync"/>), beantwortet
    /// <c>initialize</c>, <c>ping</c>, <c>tools/list</c> und <c>tools/call</c> und schickt Antworten über <c>sendLine</c> – nie zwei zugleich.
    /// <list type="bullet">
    /// <item>Jede Anfrage läuft für sich auf einem Thread des Pools; <c>tools/call</c> höchstens <see cref="McpProtocol.MaxConcurrent"/> zugleich,
    /// weitere warten (ohne das Lesen aufzuhalten: ein <c>notifications/cancelled</c> kommt immer an).</item>
    /// <item>Vor jeder Anfrage liest sie die Einstellungen (<see cref="IMcpHost.LoadSettings"/>); ändert sich die sichtbare Werkzeugliste gegenüber
    /// der zuletzt gemeldeten, folgt <c>notifications/tools/list_changed</c>. Server aus → <c>tools/list</c> und <c>tools/call</c> mit Fehler
    /// <see cref="McpProtocol.ServerOff"/>; Belegdaten-Werkzeuge nur mit freigegebenen Belegdaten und mindestens einem Mandanten.</item>
    /// <item>Lesende Werkzeuge höchstens <see cref="McpProtocol.ReadTimeout"/> (danach Werkzeugfehler, der Platz ist frei); ein Ergebnis über
    /// <see cref="McpProtocol.MaxResultBytes"/> wird an seiner größten Liste gekürzt (<c>truncated</c>, <c>nextCursor</c>), sonst Fehler.</item>
    /// <item>Jeder <c>tools/call</c> steht im Verlauf (auch abgelehnte, abgebrochene und gescheiterte) – ohne Inhalte.</item>
    /// <item>Unsinn (kein JSON, zu lang, falsche Felder) → JSON-RPC-Fehler, die Sitzung bleibt; Benachrichtigungen und Antworten des Clients
    /// ohne Bedeutung werden still übergangen.</item>
    /// </list>
    /// <see cref="Dispose"/> (Ende der Verbindung) bricht alle Aufrufe ab; danach wird nichts mehr geschickt.
    /// </summary>
    public sealed class McpSession : IDisposable
    {
        readonly IMcpHost _host;
        readonly Func<string, Task> _sendLine;
        readonly IClock _clock;
        readonly CancellationTokenSource _end = new();
        readonly SemaphoreSlim _slots = new(McpProtocol.MaxConcurrent, McpProtocol.MaxConcurrent);
        readonly SemaphoreSlim _send = new(1, 1);
        readonly object _sync = new();
        readonly Dictionary<string, CancellationTokenSource> _requests = new(StringComparer.Ordinal);
        readonly HashSet<Task> _inFlight = [];
        string? _clientName;
        string _version = McpProtocol.Fallback;
        string[]? _reported;   // die zuletzt mit tools/list gemeldeten Werkzeuge; null = noch nie gemeldet
        volatile bool _disposed;

        public McpSession(IMcpHost host, Func<string, Task> sendLine) : this(host, sendLine, SystemClock.Instance) { }

        /// <summary>Mit eigener Uhr für die Zeitgrenze lesender Werkzeuge (Tests).</summary>
        internal McpSession(IMcpHost host, Func<string, Task> sendLine, IClock clock)
        {
            ArgumentNullException.ThrowIfNull(host);
            ArgumentNullException.ThrowIfNull(sendLine);
            ArgumentNullException.ThrowIfNull(clock);
            _host = host;
            _sendLine = sendLine;
            _clock = clock;
        }

        /// <summary>Name des Programms aus <c>initialize</c> (bereinigt); null vor der Anmeldung.</summary>
        public string? ClientName => _clientName;

        string Client => _clientName ?? McpProtocol.UnknownClient;

        /// <summary>Für Tests: erledigt, wenn alle angenommenen Anfragen beantwortet oder abgebrochen sind.</summary>
        internal Task WhenIdleAsync()
        {
            lock (_sync) return Task.WhenAll(_inFlight.ToArray());
        }

        // ---------- Zeilen ----------

        /// <summary>
        /// Eine Zeile vom Client. Kehrt zurück, sobald sie angenommen ist: Fehler und Benachrichtigungen sind dann erledigt, Anfragen laufen im
        /// Hintergrund weiter. Wirft nie.
        /// </summary>
        public async Task HandleLineAsync(string line)
        {
            ArgumentNullException.ThrowIfNull(line);
            if (_disposed || line.Trim().Length == 0) return;
            if (line.Length > McpProtocol.MaxLine || (line.Length > McpProtocol.MaxLine / 3 && Encoding.UTF8.GetByteCount(line) > McpProtocol.MaxLine))
            {
                await HandleUnreadableAsync(McpLineKind.TooLong).ConfigureAwait(false);
                return;
            }
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(line, McpProtocol.ParseOptions);
            }
            catch (JsonException)
            {
                await SendAsync(McpProtocol.ErrorResponse(null, McpProtocol.ParseError, L.T("Die Nachricht ist kein JSON."))).ConfigureAwait(false);
                return;
            }
            string? reply;
            using (doc)
            {
                reply = Accept(doc.RootElement);
            }
            if (reply != null) await SendAsync(reply).ConfigureAwait(false);
        }

        /// <summary>Eine Zeile, die sich nicht lesen ließ (zu lang, kein UTF-8): Fehler ohne id, die Sitzung bleibt.</summary>
        public Task HandleUnreadableAsync(McpLineKind kind) => kind switch
        {
            McpLineKind.TooLong => SendAsync(McpProtocol.ErrorResponse(null, McpProtocol.InvalidRequest,
                L.F("Die Nachricht ist zu lang (höchstens {0} Bytes).", McpProtocol.MaxLine))),
            McpLineKind.BadUtf8 => SendAsync(McpProtocol.ErrorResponse(null, McpProtocol.ParseError, L.T("Die Nachricht ist kein gültiges UTF-8."))),
            _ => Task.CompletedTask,
        };

        /// <summary>Prüft eine Nachricht; Benachrichtigungen erledigt sie sofort, Anfragen startet sie. Rückgabe: eine sofortige Fehlerantwort oder null.</summary>
        string? Accept(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object)
                return McpProtocol.ErrorResponse(null, McpProtocol.InvalidRequest, L.T("Ungültige Anfrage."));   // auch [] (keine Stapel)
            bool hasId = root.TryGetProperty(McpProtocol.Id, out JsonElement idElement);
            JsonNode? id = null;
            if (hasId)
            {
                if (idElement.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
                    return McpProtocol.ErrorResponse(null, McpProtocol.InvalidRequest, L.T("Ungültige Anfrage: die id muss Text oder Zahl sein."));
                id = JsonNode.Parse(idElement.GetRawText());
            }
            bool hasMethod = root.TryGetProperty(McpProtocol.Method, out JsonElement m) && m.ValueKind == JsonValueKind.String;
            bool v2 = root.TryGetProperty(McpProtocol.JsonRpc, out JsonElement v) && v.ValueKind == JsonValueKind.String && v.GetString() == McpProtocol.Version2;
            if (!hasId)
            {
                if (hasMethod && v2) Notify(m.GetString()!, root);   // unbekannte Benachrichtigungen: still übergangen
                return null;
            }
            if (!hasMethod)
            {
                // eine Antwort des Clients (dieser Server fragt nichts) wird übergangen, alles andere ist ungültig
                if (root.TryGetProperty(McpProtocol.Result, out _) || root.TryGetProperty(McpProtocol.Error, out _)) return null;
                return McpProtocol.ErrorResponse(id, McpProtocol.InvalidRequest, L.T("Ungültige Anfrage."));
            }
            if (!v2) return McpProtocol.ErrorResponse(id, McpProtocol.InvalidRequest, L.T("Ungültige Anfrage: „jsonrpc“ muss „2.0“ sein."));
            JsonElement parameters = default;
            if (root.TryGetProperty(McpProtocol.Params, out JsonElement p))
            {
                if (p.ValueKind != JsonValueKind.Object) return McpProtocol.ErrorResponse(id, McpProtocol.InvalidParams, L.T("Ungültige Parameter."));
                parameters = p.Clone();
            }
            string key = Key(idElement);
            var cts = CancellationTokenSource.CreateLinkedTokenSource(_end.Token);
            lock (_sync)
            {
                if (_disposed)
                {
                    cts.Dispose();
                    return null;
                }
                if (!_requests.TryAdd(key, cts))
                {
                    cts.Dispose();
                    return McpProtocol.ErrorResponse(id, McpProtocol.InvalidRequest, L.T("Ungültige Anfrage: diese id ist schon in Bearbeitung."));
                }
                string method = m.GetString()!;
                Task t = Task.Run(() => RunAsync(id, key, method, parameters, cts));
                _inFlight.Add(t);
                _ = t.ContinueWith(done =>
                {
                    lock (_sync) _inFlight.Remove(done);
                }, TaskScheduler.Default);
            }
            return null;
        }

        /// <summary>Schlüssel einer id: Text und Zahl getrennt (die Zahl 1 ist nicht der Text „1“).</summary>
        static string Key(JsonElement id) => id.ValueKind == JsonValueKind.String ? @"s:" + id.GetString() : @"n:" + id.GetRawText();

        /// <summary>Benachrichtigungen: <c>notifications/cancelled</c> bricht die genannte Anfrage ab; der Rest hat für diesen Server keine Folgen.</summary>
        void Notify(string method, JsonElement root)
        {
            if (method != McpProtocol.Cancelled) return;
            if (!root.TryGetProperty(McpProtocol.Params, out JsonElement p) || p.ValueKind != JsonValueKind.Object
                || !p.TryGetProperty(@"requestId", out JsonElement rid) || rid.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
                return;
            CancellationTokenSource? cts;
            lock (_sync) _requests.TryGetValue(Key(rid), out cts);
            try { cts?.Cancel(); }
            catch (ObjectDisposedException) { }   // eben fertig geworden
        }

        // ---------- Anfragen ----------

        /// <summary>Eine Anfrage im Hintergrund. Wirft nie; nach einem Abbruch (<c>notifications/cancelled</c>, Ende) kommt keine Antwort.</summary>
        async Task RunAsync(JsonNode? id, string key, string method, JsonElement parameters, CancellationTokenSource cts)
        {
            try
            {
                string? reply = await AnswerAsync(id, method, parameters, cts.Token).ConfigureAwait(false);
                if (reply != null && !cts.IsCancellationRequested) await SendAsync(reply).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                // abgebrochen: keine Antwort (MCP: der Empfänger antwortet auf eine abgebrochene Anfrage nicht)
            }
            catch (Exception e)
            {
                // bewusst jede Ausnahme: ein Fehler einer Anfrage beendet nie die Sitzung
                Trace.TraceError(@"McpSession: " + e.GetType().Name);
                if (!cts.IsCancellationRequested)
                    await SendAsync(McpProtocol.ErrorResponse(id, McpProtocol.InternalError, L.T("Interner Fehler."))).ConfigureAwait(false);
            }
            finally
            {
                lock (_sync) _requests.Remove(key);
                cts.Dispose();
            }
        }

        async Task<string?> AnswerAsync(JsonNode? id, string method, JsonElement parameters, CancellationToken ct)
        {
            switch (method)
            {
                case McpProtocol.Initialize:
                    _version = McpProtocol.Negotiate(McpProtocol.RequestedVersion(parameters));
                    _clientName = McpProtocol.ClientName(parameters);
                    return McpProtocol.Response(id, McpProtocol.InitializeResult(_version));
                case McpProtocol.Ping:
                    await CheckToolListAsync(_host.LoadSettings()).ConfigureAwait(false);
                    return McpProtocol.Response(id, new JsonObject());
                case McpProtocol.ToolsList:
                {
                    McpSettings s = _host.LoadSettings();
                    if (!s.Enabled)
                    {
                        lock (_sync) _reported = [];
                        return McpProtocol.ErrorResponse(id, McpProtocol.ServerOff, McpProtocol.ServerOffMessage);
                    }
                    IReadOnlyList<IMcpTool> tools = Visible(s);
                    lock (_sync) _reported = tools.Select(t => t.Name).ToArray();
                    var list = new JsonArray();
                    foreach (IMcpTool t in tools)
                        list.Add(new JsonObject { [@"name"] = t.Name, [@"description"] = t.Description, [@"inputSchema"] = t.InputSchema.DeepClone() });
                    return McpProtocol.Response(id, new JsonObject { [@"tools"] = list });
                }
                case McpProtocol.ToolsCall:
                {
                    McpSettings s = _host.LoadSettings();
                    await CheckToolListAsync(s).ConfigureAwait(false);
                    return await CallAsync(id, parameters, s, ct).ConfigureAwait(false);
                }
                default:
                    return McpProtocol.ErrorResponse(id, McpProtocol.MethodNotFound, L.F("Unbekannte Methode: {0}", Short(method)));
            }
        }

        /// <summary>Die Werkzeuge, die das KI-Programm mit diesen Einstellungen sieht.</summary>
        IReadOnlyList<IMcpTool> Visible(McpSettings s)
            => s.Enabled ? _host.Tools(s).Where(t => !t.NeedsDocs || s.DocsVisible).ToList() : [];

        /// <summary>Hat sich die sichtbare Werkzeugliste gegenüber der zuletzt gemeldeten geändert: <c>notifications/tools/list_changed</c>.</summary>
        async Task CheckToolListAsync(McpSettings s)
        {
            string[] now = Visible(s).Select(t => t.Name).ToArray();
            lock (_sync)
            {
                if (_reported == null || _reported.SequenceEqual(now, StringComparer.Ordinal)) return;
                _reported = now;
            }
            await SendAsync(McpProtocol.Notification(McpProtocol.ListChanged)).ConfigureAwait(false);
        }

        /// <summary><c>tools/call</c>: Werkzeug suchen, Platz abwarten, aufrufen (lesend mit Zeitgrenze), Ergebnis begrenzen, im Verlauf vermerken.</summary>
        async Task<string?> CallAsync(JsonNode? id, JsonElement parameters, McpSettings s, CancellationToken ct)
        {
            DateTime started = _clock.UtcNow;
            var sw = Stopwatch.StartNew();
            string? name = parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty(@"name", out JsonElement n)
                && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            JsonElement args = default;
            bool argsOk = true;
            if (parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty(@"arguments", out JsonElement a))
            {
                if (a.ValueKind == JsonValueKind.Object) args = a;
                else argsOk = a.ValueKind == JsonValueKind.Null;
            }
            if (args.ValueKind != JsonValueKind.Object) args = EmptyObject;
            string logName = Short(name ?? "");
            if (name == null || !argsOk)
            {
                Log(new McpLogEntry(started, Client, logName, [], null, null, sw.ElapsedMilliseconds, McpLogEntry.Denied));
                return McpProtocol.ErrorResponse(id, McpProtocol.InvalidParams, L.T("Ungültige Parameter."));
            }
            if (!s.Enabled)
            {
                Log(new McpLogEntry(started, Client, logName, [], null, null, sw.ElapsedMilliseconds, McpLogEntry.Denied));
                return McpProtocol.ErrorResponse(id, McpProtocol.ServerOff, McpProtocol.ServerOffMessage);
            }
            IMcpTool? tool = Visible(s).FirstOrDefault(t => t.Name == name);
            if (tool == null)
            {
                Log(new McpLogEntry(started, Client, logName, [], null, null, sw.ElapsedMilliseconds, McpLogEntry.Denied));
                return McpProtocol.ErrorResponse(id, McpProtocol.InvalidParams, L.F("Unbekanntes Werkzeug: {0}", logName));
            }

            try
            {
                await _slots.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Log(new McpLogEntry(started, Client, tool.Name, [], null, null, sw.ElapsedMilliseconds, McpLogEntry.Failed));
                throw;
            }
            int released = 0;
            void Release()
            {
                if (Interlocked.Exchange(ref released, 1) == 0) _slots.Release();
            }
            try
            {
                // nicht freigegeben: ein Werkzeug, das nach der Zeitgrenze weiterläuft, hält seinen Abbruch noch (ohne Zeitgeber, nichts bleibt hängen)
                var call = CancellationTokenSource.CreateLinkedTokenSource(ct);
                // lesende Werkzeuge 30 s, vorschlagende 120 s (sie prüfen bis zu 10.000 Aktionen, auch auf einer hängenden Netzfreigabe)
                TimeSpan limit = tool.Changes ? McpProtocol.ProposeTimeout : McpProtocol.ReadTimeout;
                Task<ToolOutcome> running = Task.Run(() => tool.CallAsync(args, new McpCall(Client, s, call.Token)), CancellationToken.None);
                ToolOutcome? outcome = null;
                string? failure = null;
                bool cancelled = false;
                using (var stopWaiting = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    var gave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    using CancellationTokenRegistration reg = stopWaiting.Token.Register(() => gave.TrySetResult());
                    Task timeout = _clock.Delay(limit, stopWaiting.Token);
                    Task first = await Task.WhenAny(running, timeout, gave.Task).ConfigureAwait(false);
                    stopWaiting.Cancel();   // beendet die Zeitgrenze
                    _ = timeout.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                    if (first == running)
                    {
                        try
                        {
                            outcome = await running.ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            cancelled = true;
                        }
                        catch (Exception e)
                        {
                            // bewusst jede Ausnahme des Werkzeugs: Werkzeugfehler ohne Einzelheiten (die könnten Pfade nennen)
                            Trace.TraceError(@"McpSession: tool " + e.GetType().Name);
                            failure = L.T("Das Werkzeug ist mit einem Fehler abgebrochen.");
                        }
                    }
                    else
                    {
                        call.Cancel();   // abgebrochen oder Zeitgrenze: das Werkzeug soll aufhören; sein Platz ist frei
                        _ = running.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                        if (ct.IsCancellationRequested) cancelled = true;
                        else failure = L.F("Das Werkzeug „{0}“ antwortet nicht (über {1} s).", tool.Name, (int)limit.TotalSeconds);
                    }
                }
                Release();
                if (cancelled)
                {
                    Log(new McpLogEntry(started, Client, tool.Name, [], null, null, sw.ElapsedMilliseconds, McpLogEntry.Failed));
                    ct.ThrowIfCancellationRequested();
                }
                if (outcome == null)
                {
                    Log(new McpLogEntry(started, Client, tool.Name, [], null, null, sw.ElapsedMilliseconds, McpLogEntry.Failed));
                    return McpProtocol.Response(id, McpProtocol.ToolError(failure ?? L.T("Interner Fehler."), _version));
                }
                string version = _version;
                string? line = Fit(outcome.Result, args, r => McpProtocol.Response(id, McpProtocol.ToolResult(r, outcome.IsError, version)),
                    pageable: tool.InputSchema[@"properties"] is JsonObject props && props.ContainsKey(@"cursor"));
                McpLogEntry log = outcome.Log with { Utc = started, Client = Client, Tool = tool.Name, Ms = sw.ElapsedMilliseconds };
                if (line == null)
                {
                    Log(log with { Result = McpLogEntry.Failed });
                    return McpProtocol.Response(id, McpProtocol.ToolError(L.F("Die Antwort ist zu groß (über {0} Bytes).", McpProtocol.MaxResultBytes), version));
                }
                Log(log);
                return line;
            }
            finally
            {
                Release();
            }
        }

        static readonly JsonElement EmptyObject = JsonDocument.Parse(@"{}").RootElement.Clone();

        /// <summary>
        /// Begrenzt die ganze Antwortzeile (JSON-RPC-Hülle, Text samt Maskierung und – ab 2025-06-18 – <c>structuredContent</c>) auf
        /// <see cref="McpProtocol.MaxResultBytes"/> Bytes UTF-8 (Konzept 5.6.8). <paramref name="render"/> macht aus einem Ergebnis die fertige Zeile.
        /// Passt sie nicht, wird die größte Liste (oberste Ebene) des Ergebnisses von hinten gekürzt, bis sie passt, mit <c>truncated: true</c> und
        /// <c>nextCursor</c> (Stelle nach dem letzten gelieferten Eintrag, gezählt ab dem <c>cursor</c> der Anfrage) – <c>nextCursor</c> nur, wenn das
        /// Werkzeug einen <c>cursor</c> annimmt (<paramref name="pageable"/>); sonst <c>truncated</c> mit dem Hinweis, die Anfrage einzugrenzen
        /// (eine Fortsetzung, die das Werkzeug ablehnt, lädt nur zu Wiederholungen ein). Ohne Liste oder wenn auch ein
        /// Eintrag zu groß ist: nicht passend (null).
        /// </summary>
        internal static string? Fit(JsonNode result, JsonElement args, Func<JsonNode, string> render, bool pageable = true)
        {
            string full = render(result);
            if (Fits(full)) return full;
            if (result is not JsonObject o) return null;
            string? listName = null;
            int listBytes = -1;
            foreach (KeyValuePair<string, JsonNode?> kv in o)
            {
                if (kv.Value is not JsonArray arr || arr.Count == 0) continue;
                int bytes = McpProtocol.ByteCount(arr);
                if (bytes > listBytes)
                {
                    listName = kv.Key;
                    listBytes = bytes;
                }
            }
            if (listName == null) return null;
            string? cursorText = args.ValueKind == JsonValueKind.Object && args.TryGetProperty(@"cursor", out JsonElement c) && c.ValueKind == JsonValueKind.String
                ? c.GetString() : null;
            if (!McpProtocol.TryDecodeCursor(cursorText, out int start)) start = 0;
            int count = ((JsonArray)o[listName]!).Count;

            // die Zeile wächst mit jedem Eintrag: größte passende Zahl durch Halbieren
            string? best = null;
            int lo = 1, hi = count;
            while (lo <= hi)
            {
                int keep = lo + (hi - lo) / 2;
                string line = render(Cut(o, listName, keep, pageable ? start + keep : null));
                if (Fits(line))
                {
                    best = line;
                    lo = keep + 1;
                }
                else hi = keep - 1;
            }
            return best;

            static bool Fits(string line) => Encoding.UTF8.GetByteCount(line) <= McpProtocol.MaxResultBytes;
        }

        /// <summary>Kopie des Ergebnisses mit den ersten <paramref name="keep"/> Einträgen der Liste, <c>truncated</c> und <c>nextCursor</c> (ohne <paramref name="next"/>: Hinweis statt Fortsetzung).</summary>
        static JsonObject Cut(JsonObject o, string listName, int keep, int? next)
        {
            var copy = new JsonObject();
            foreach (KeyValuePair<string, JsonNode?> kv in o)
            {
                if (kv.Key == listName)
                {
                    var list = new JsonArray();
                    var source = (JsonArray)kv.Value!;
                    for (int i = 0; i < keep; i++) list.Add(source[i]?.DeepClone());
                    copy[kv.Key] = list;
                }
                else if (kv.Key is not (@"truncated" or @"nextCursor")) copy[kv.Key] = kv.Value?.DeepClone();
            }
            copy[@"truncated"] = true;
            if (next is int n) copy[@"nextCursor"] = McpProtocol.EncodeCursor(n);
            else copy[@"hint"] = L.T("Die Antwort wurde gekürzt – bitte die Anfrage eingrenzen.");
            return copy;
        }

        void Log(McpLogEntry e)
        {
            try
            {
                _host.History.Append(e);
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning(@"McpSession: history " + x.GetType().Name);
            }
        }

        /// <summary>Ein Name vom Client für Meldung und Verlauf: sichtbar, höchstens 100 Zeichen.</summary>
        static string Short(string s)
        {
            s = DisplayText.Visible(s.Length > 400 ? s.Substring(0, 400) : s);
            if (s.Length <= McpProtocol.MaxClientName) return s;
            int cut = McpProtocol.MaxClientName;
            if (char.IsHighSurrogate(s[cut - 1])) cut--;
            return s.Substring(0, cut) + @"…";
        }

        async Task SendAsync(string line)
        {
            await _send.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!_disposed) await _sendLine(line).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
            {
                // die Gegenseite ist weg: die Verbindung endet ohnehin
            }
            finally
            {
                _send.Release();
            }
        }

        /// <summary>Ende der Verbindung: alle Aufrufe abgebrochen, keine Antworten mehr.</summary>
        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
            }
            _end.Cancel();
        }
    }
}
