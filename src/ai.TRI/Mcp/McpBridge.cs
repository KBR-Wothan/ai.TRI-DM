using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// <c>ai.TRI.exe --mcp</c> (Konzept 5.6.2, Festlegung 2 des Bauplans): eine reine Brücke zwischen stdio (MCP über JSON-RPC, eine Nachricht je
    /// Zeile) und der MCP-Pipe des Infobereich-Prozesses (<see cref="McpProtocol.PipeName"/>). Aus <c>Program.Main</c> vor allem anderen: kein
    /// Avalonia, kein Fenster; Sprache des Systems. Die Brücke liest keine Nutzdateien und keine Datenbank – nur den Schalter „MCP-Server
    /// erlauben“ aus mcp.json, bevor sie einen Infobereich startet.
    /// <list type="bullet">
    /// <item>Verbinden höchstens 1 s; antwortet keiner, <c>startTray()</c>: liest den Schalter – aus → false, kein Infobereich, die Brücke
    /// beantwortet alles selbst (<c>initialize</c> und <c>ping</c> normal, alles andere mit dem Fehler „ausgeschaltet“); an → startet
    /// <c>ai.TRI.exe --tray</c> (ohne Hauptfenster, erbt keine Leitungen) und wartet bis <c>wait</c> (10 s) auf die Pipe.</item>
    /// <item>Zeilen gehen unverändert durch; gemerkt werden nur id und Methode offener Anfragen (für Fehlerantworten) und die Anmeldung
    /// (<c>initialize</c>, <c>notifications/initialized</c>) für eine neue Verbindung.</item>
    /// <item>Infobereich nicht erreichbar → jede Anfrage bekommt „ai.TRI antwortet nicht – läuft ai.TRI? (Infobereich)“ (neuer Versuch frühestens
    /// nach <c>wait</c>). Bricht die Pipe ab → offene Anfragen mit „ai.TRI wurde beendet“; die nächste Anfrage verbindet neu und spielt
    /// <c>initialize</c> (Antwort verschluckt) und <c>notifications/initialized</c> vorher ein; das KI-Programm erhält
    /// <c>notifications/tools/list_changed</c>.</item>
    /// <item>stdin zu → Pipe zu, Rückgabe 0 (der Infobereich bricht die offenen Aufrufe ab).</item>
    /// </list>
    /// </summary>
    internal static class McpBridge
    {
        public const string Option = @"--mcp";

        /// <summary>So lange wartet die Brücke nach dem Start des Infobereichs auf seine Pipe.</summary>
        public static readonly TimeSpan TrayWait = TimeSpan.FromSeconds(10);

        /// <summary>Verbindungsaufbau zu einem laufenden Infobereich (ms).</summary>
        const int ConnectTimeoutMs = 1000;

        /// <summary>Höchstlänge einer Zeile vom Infobereich: Antworten sind auf 1 MB Ergebnis begrenzt, als Text und strukturiert reichlich darunter.</summary>
        const int MaxServerLine = 4 * McpProtocol.MaxLine;

        const int UsageExit = 2;

        /// <summary>
        /// Einstieg aus <c>Program.Main</c>: stdin/stdout des Prozesses, die Pipe des Einstellungsorts neben der exe, der Infobereich über die
        /// Plattform (<see cref="ISystemIntegration.StartProgram"/>) – nur, wenn der Schalter an ist.
        /// </summary>
        internal static int RunFromArgs(string[] args)
        {
            L.Init(L.Detect());
            if (args.Length != 1 || args[0] != Option)
            {
                Console.Error.WriteLine(L.T("Aufruf: ai.TRI.exe --mcp"));
                return UsageExit;
            }
            try
            {
                string settingsDir = Startup.ResolvePlace(AppContext.BaseDirectory).Dir;
                using Stream stdin = Console.OpenStandardInput();
                using Stream stdout = Console.OpenStandardOutput();
                return RunAsync(stdin, stdout, McpProtocol.PipeName(settingsDir), () => StartTray(settingsDir, () => StartTrayProcess(settingsDir)),
                    TrayWait, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception e)
            {
                // ohne Fenster nie ein Absturzdialog
                Trace.TraceError(@"McpBridge: " + e.GetType().Name);
                return 1;
            }
        }

        /// <summary>
        /// Liest nur den Schalter „MCP-Server erlauben“ aus mcp.json: aus (auch: fehlt, kaputt) → false, nichts gestartet; an →
        /// <paramref name="start"/> und true.
        /// </summary>
        internal static bool StartTray(string settingsDir, Action start)
        {
            if (!McpSettings.Load(settingsDir).Enabled) return false;
            start();
            return true;
        }

        /// <summary><c>ai.TRI.exe --tray</c> über die Plattform (ohne Hauptfenster; läuft schon einer, endet der neue sofort).</summary>
        static void StartTrayProcess(string settingsDir)
        {
            IPlatform platform = Startup.CreatePlatform(settingsDir);
            try
            {
                platform.Integration.StartProgram(AppInfo.ExePath, [TrayMode.Option]);
            }
            finally
            {
                (platform as IDisposable)?.Dispose();
            }
        }

        /// <summary>
        /// Die Brücke (siehe Klasse). <paramref name="startTray"/>: false = der Server ist ausgeschaltet (nichts gestartet), true = Infobereich
        /// gestartet; eine Ausnahme gilt als „nicht erreichbar“. Rückgabe 0, wenn stdin endet, stdout nicht mehr schreibbar ist oder
        /// <paramref name="ct"/> abbricht.
        /// </summary>
        internal static async Task<int> RunAsync(Stream stdin, Stream stdout, string pipeName, Func<bool> startTray, TimeSpan wait, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(stdin);
            ArgumentNullException.ThrowIfNull(stdout);
            ArgumentException.ThrowIfNullOrEmpty(pipeName);
            ArgumentNullException.ThrowIfNull(startTray);
            using var bridge = new Bridge(stdout, pipeName, startTray, wait, ct);
            await bridge.RunAsync(stdin).ConfigureAwait(false);
            return 0;
        }

        enum Mode { None, Connected, Off, Unreachable }

        sealed class Bridge(Stream stdout, string pipeName, Func<bool> startTray, TimeSpan wait, CancellationToken outer) : IDisposable
        {
            static readonly UTF8Encoding Strict = new(false, true);

            readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(outer);
            readonly SemaphoreSlim _out = new(1, 1);
            readonly object _sync = new();
            readonly Dictionary<string, JsonNode> _pending = new(StringComparer.Ordinal);   // weitergereichte Anfragen ohne Antwort
            NamedPipeClientStream? _pipe;
            Task _reading = Task.CompletedTask;
            Mode _mode;
            long _failedAt;          // Zeitpunkt (Stopwatch) des letzten vergeblichen Versuchs, den Infobereich zu erreichen
            string? _initLine;       // die Anmeldung des Clients (für eine neue Verbindung)
            string? _initVersion;    // die erbetene Protokollversion (für die eigene Antwort bei ausgeschaltetem Server)
            bool _initialized;       // der Client hat notifications/initialized geschickt
            string? _replayKey;      // id der wieder eingespielten Anmeldung: deren Antwort wird verschluckt
            int _replays;
            volatile bool _closing;

            public async Task RunAsync(Stream stdin)
            {
                var reader = new McpLineReader(stdin, McpProtocol.MaxLine);
                try
                {
                    while (!_stop.IsCancellationRequested)
                    {
                        McpLineRead r = await reader.ReadAsync(_stop.Token).ConfigureAwait(false);
                        switch (r.Kind)
                        {
                            case McpLineKind.End:
                                return;
                            case McpLineKind.TooLong:
                                await WriteOutAsync(McpProtocol.ErrorResponse(null, McpProtocol.InvalidRequest,
                                    L.F("Die Nachricht ist zu lang (höchstens {0} Bytes).", McpProtocol.MaxLine))).ConfigureAwait(false);
                                break;
                            case McpLineKind.BadUtf8:
                                await WriteOutAsync(McpProtocol.ErrorResponse(null, McpProtocol.ParseError, L.T("Die Nachricht ist kein gültiges UTF-8.")))
                                    .ConfigureAwait(false);
                                break;
                            default:
                                if (r.Text!.Trim().Length > 0) await FromClientAsync(r.Text).ConfigureAwait(false);
                                break;
                        }
                    }
                }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested)
                {
                    // abgebrochen oder stdout nicht mehr schreibbar
                }
                catch (IOException)
                {
                    // stdin ist weg
                }
            }

            /// <summary>Eine Nachricht des Clients: merken, was nötig ist, und weiterreichen – oder selbst beantworten, wenn es keinen Infobereich gibt.</summary>
            async Task FromClientAsync(string line)
            {
                (bool json, JsonNode? id, string? key, string? method) = Peek(line);
                bool request = key != null && method != null;
                if (request && method == McpProtocol.Initialize)
                {
                    _initLine = line;
                    _initVersion = RequestedVersion(line);
                }
                if (!request && method == McpProtocol.Initialized) _initialized = true;

                NamedPipeClientStream? pipe;
                lock (_sync) pipe = _pipe;
                if (pipe == null)
                {
                    // Benachrichtigungen ohne Verbindung haben keine Folgen (die Anmeldung ist gemerkt); Unsinn bekommt den Fehler wie vom Server
                    if (!request)
                    {
                        if (!json) await WriteOutAsync(McpProtocol.ErrorResponse(null, McpProtocol.ParseError, L.T("Die Nachricht ist kein JSON.")))
                            .ConfigureAwait(false);
                        return;
                    }
                    pipe = await ConnectAsync(replay: method != McpProtocol.Initialize).ConfigureAwait(false);
                    if (pipe == null)
                    {
                        await AnswerLocallyAsync(id, method!).ConfigureAwait(false);
                        return;
                    }
                }
                if (request)
                    lock (_sync) _pending[key!] = id!;
                if (!await WritePipeAsync(pipe, line).ConfigureAwait(false) && request)
                {
                    JsonNode? lost;
                    lock (_sync) _pending.Remove(key!, out lost);
                    if (lost != null) await WriteOutAsync(McpProtocol.ErrorResponse(lost, McpProtocol.Unavailable, Ended)).ConfigureAwait(false);
                }
            }

            static string Ended => L.T("ai.TRI wurde beendet.");

            static string NotAnswering => L.T("ai.TRI antwortet nicht – läuft ai.TRI? (Infobereich)");

            /// <summary>Ohne Infobereich: ausgeschaltet → Anmeldung und ping selbst, sonst „ausgeschaltet“; nicht erreichbar → „antwortet nicht“.</summary>
            Task AnswerLocallyAsync(JsonNode? id, string method)
            {
                if (_mode == Mode.Off)
                {
                    if (method == McpProtocol.Initialize)
                        return WriteOutAsync(McpProtocol.Response(id, McpProtocol.InitializeResult(McpProtocol.Negotiate(_initVersion))));
                    if (method == McpProtocol.Ping) return WriteOutAsync(McpProtocol.Response(id, new JsonObject()));
                    return WriteOutAsync(McpProtocol.ErrorResponse(id, McpProtocol.ServerOff, McpProtocol.ServerOffMessage));
                }
                return WriteOutAsync(McpProtocol.ErrorResponse(id, McpProtocol.Unavailable, NotAnswering));
            }

            /// <summary>
            /// Verbindet mit dem Infobereich (siehe Klasse) und setzt <see cref="_mode"/>. Mit <paramref name="replay"/> (der Client hat sich schon
            /// angemeldet): Anmeldung neu einspielen und dem Client eine geänderte Werkzeugliste melden. Null: keine Verbindung.
            /// </summary>
            async Task<NamedPipeClientStream?> ConnectAsync(bool replay)
            {
                CancellationToken ct = _stop.Token;
                if (_mode == Mode.Unreachable && Stopwatch.GetElapsedTime(_failedAt) < wait) return null;   // eben erst vergeblich versucht
                NamedPipeClientStream? pipe = null;
                if (_mode != Mode.Off) pipe = await TryConnectAsync(ConnectTimeoutMs, ct).ConfigureAwait(false);
                if (pipe == null)
                {
                    bool started;
                    try
                    {
                        started = startTray();
                    }
                    catch (Exception e)
                    {
                        // bewusst jede Ausnahme: der Start scheiterte (Datei weg, keine Rechte) – wie nicht erreichbar
                        Trace.TraceError(@"McpBridge: start " + e.GetType().Name);
                        return Failed();
                    }
                    if (!started)
                    {
                        _mode = Mode.Off;
                        return null;
                    }
                    var sw = Stopwatch.StartNew();
                    while (pipe == null && sw.Elapsed < wait)
                    {
                        int left = (int)Math.Max(1, (wait - sw.Elapsed).TotalMilliseconds);
                        pipe = await TryConnectAsync(Math.Min(left, ConnectTimeoutMs), ct).ConfigureAwait(false);
                    }
                    if (pipe == null) return Failed();
                }
                lock (_sync)
                {
                    _pipe = pipe;
                    _replayKey = null;
                    _mode = Mode.Connected;
                }
                _reading = Task.Run(() => FromServerAsync(pipe));
                if (replay && _initLine != null)
                {
                    string replayId = @"ai.TRI-bridge-replay-" + (++_replays).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    var init = JsonNode.Parse(_initLine)!.AsObject();
                    init[McpProtocol.Id] = replayId;
                    lock (_sync) _replayKey = @"s:" + replayId;
                    if (!await WritePipeAsync(pipe, McpProtocol.Line(init)).ConfigureAwait(false)) return null;
                    if (_initialized && !await WritePipeAsync(pipe, McpProtocol.Notification(McpProtocol.Initialized)).ConfigureAwait(false)) return null;
                    // die Werkzeuge können jetzt andere sein (vorher ausgeschaltet oder ein anderer Infobereich): das KI-Programm fragt neu
                    await WriteOutAsync(McpProtocol.Notification(McpProtocol.ListChanged)).ConfigureAwait(false);
                }
                return pipe;

                NamedPipeClientStream? Failed()
                {
                    _mode = Mode.Unreachable;
                    _failedAt = Stopwatch.GetTimestamp();
                    return null;
                }
            }

            async Task<NamedPipeClientStream?> TryConnectAsync(int timeoutMs, CancellationToken ct)
            {
                var p = new NamedPipeClientStream(@".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try
                {
                    await p.ConnectAsync(timeoutMs, ct).ConfigureAwait(false);
                    return p;
                }
                catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
                {
                    p.Dispose();
                    return null;
                }
                catch
                {
                    p.Dispose();
                    throw;
                }
            }

            /// <summary>Liest die Antworten des Infobereichs und reicht sie unverändert weiter; die der eingespielten Anmeldung wird verschluckt.</summary>
            async Task FromServerAsync(NamedPipeClientStream pipe)
            {
                var reader = new McpLineReader(pipe, MaxServerLine);
                try
                {
                    while (true)
                    {
                        McpLineRead r = await reader.ReadAsync(_stop.Token).ConfigureAwait(false);
                        if (r.Kind == McpLineKind.End) break;
                        if (r.Kind != McpLineKind.Line) continue;   // vom eigenen Server nicht zu erwarten
                        (_, _, string? key, string? method) = Peek(r.Text!);
                        if (key != null && method == null)
                        {
                            bool swallow;
                            lock (_sync)
                            {
                                swallow = key == _replayKey;
                                if (swallow) _replayKey = null;
                                else _pending.Remove(key);
                            }
                            if (swallow) continue;
                        }
                        await WriteOutAsync(r.Text!).ConfigureAwait(false);
                    }
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
                {
                    // Verbindung weg
                }
                await LostAsync(pipe).ConfigureAwait(false);
            }

            /// <summary>Die Pipe brach ab: offene Anfragen bekommen „ai.TRI wurde beendet“; die nächste Anfrage verbindet neu.</summary>
            async Task LostAsync(NamedPipeClientStream pipe)
            {
                List<JsonNode> open;
                lock (_sync)
                {
                    if (_pipe != pipe) return;
                    _pipe = null;
                    _replayKey = null;
                    open = [.. _pending.Values];
                    _pending.Clear();
                    _mode = Mode.None;
                }
                pipe.Dispose();
                if (_closing) return;
                foreach (JsonNode id in open) await WriteOutAsync(McpProtocol.ErrorResponse(id, McpProtocol.Unavailable, Ended)).ConfigureAwait(false);
            }

            async Task<bool> WritePipeAsync(NamedPipeClientStream pipe, string line)
            {
                try
                {
                    byte[] bytes = Strict.GetBytes(line + "\n");
                    await pipe.WriteAsync(bytes, _stop.Token).ConfigureAwait(false);
                    await pipe.FlushAsync(_stop.Token).ConfigureAwait(false);
                    return true;
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
                {
                    await LostAsync(pipe).ConfigureAwait(false);
                    return false;
                }
            }

            /// <summary>Eine Zeile an den Client; ist stdout nicht mehr schreibbar, endet die Brücke.</summary>
            async Task WriteOutAsync(string line)
            {
                await _out.WaitAsync().ConfigureAwait(false);
                try
                {
                    byte[] bytes = Strict.GetBytes(line + "\n");
                    await stdout.WriteAsync(bytes, _stop.Token).ConfigureAwait(false);
                    await stdout.FlushAsync(_stop.Token).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
                {
                    _stop.Cancel();
                }
                finally
                {
                    _out.Release();
                }
            }

            /// <summary>id (als Knoten und Schlüssel) und Methode einer Nachricht; was fehlt oder ungültig ist, ist null.</summary>
            static (bool Json, JsonNode? Id, string? Key, string? Method) Peek(string line)
            {
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(line, McpProtocol.ParseOptions);
                    JsonElement root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) return (true, null, null, null);
                    string? method = root.TryGetProperty(McpProtocol.Method, out JsonElement m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
                    if (!root.TryGetProperty(McpProtocol.Id, out JsonElement id) || id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
                        return (true, null, null, method);
                    string key = id.ValueKind == JsonValueKind.String ? @"s:" + id.GetString() : @"n:" + id.GetRawText();
                    return (true, JsonNode.Parse(id.GetRawText()), key, method);
                }
                catch (JsonException)
                {
                    return (false, null, null, null);
                }
            }

            static string? RequestedVersion(string line)
            {
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(line, McpProtocol.ParseOptions);
                    return doc.RootElement.TryGetProperty(McpProtocol.Params, out JsonElement p) ? McpProtocol.RequestedVersion(p) : null;
                }
                catch (JsonException)
                {
                    return null;
                }
            }

            /// <summary>stdin zu: Pipe zu (der Infobereich bricht die offenen Aufrufe ab), ohne noch etwas zu schreiben.</summary>
            public void Dispose()
            {
                _closing = true;
                NamedPipeClientStream? pipe;
                lock (_sync)
                {
                    pipe = _pipe;
                    _pipe = null;
                }
                pipe?.Dispose();
                _stop.Cancel();
                try { _reading.Wait(TimeSpan.FromSeconds(5)); }
                catch (AggregateException) { }
            }
        }
    }
}
