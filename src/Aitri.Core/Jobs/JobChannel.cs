using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Der Kanal zwischen den Prozessen eines Einstellungsorts (Konzept 5.1 „Laufsperre“): Der Infobereich-Prozess bedient ihn
    /// (<see cref="JobChannelServer"/>) und führt alle Läufe aus; Fenster und <c>--job</c> beauftragen ihn (<see cref="JobChannelClient"/>).
    /// Named Pipe nur für den angemeldeten Benutzer (<see cref="PipeOptions.CurrentUserOnly"/>), Name aus Benutzer und Einstellungsort
    /// (<see cref="JobChannelClient.PipeName"/>). Je Verbindung genau eine Anfrage und eine Antwort, je eine Zeile JSON (UTF-8, „\n“):
    /// <list type="bullet">
    /// <item><c>{"cmd":"run","job":"…","reason":"Manual","wait":true}</c> → <c>{"ok":true,"result":{…}}</c> nach dem Lauf; mit
    /// <c>"wait":false</c> → <c>{"ok":true}</c>, sobald der Lauf angestellt ist. Nur für <see cref="JobRunOptions.Default"/>.</item>
    /// <item><c>{"cmd":"runWith","job":"…","reason":"…","wait":…,"options":{"dryRun":…,"full":…,"target":"…"|null}}</c> (E13): wie „run“ mit
    /// Laufoptionen. Ungültige Optionen → Fehler, kein Lauf. Ein älterer Infobereich kennt den Befehl nicht („Unbekannter Befehl.“) – so wird
    /// ein Probelauf dort nie zum echten Lauf.</item>
    /// <item><c>{"cmd":"cancel","job":"…"}</c> → <c>{"ok":true,"cancelled":true|false}</c>: bricht laufende und wartende Läufe des Jobs ab.</item>
    /// <item><c>{"cmd":"ping"}</c> → <c>{"ok":true}</c>.</item>
    /// <item><c>{"cmd":"quit"}</c> → <c>{"ok":true}</c>, danach beendet sich der Infobereich wie mit „Beenden“ (vor einem Update aus dem
    /// Programm, <see cref="JobChannelServer.QuitRequested"/>); ohne Empfänger ein Fehler.</item>
    /// <item>Alles andere (kein JSON, unbekannter Befehl, falsche Werte, Zeile über 64 KB, kein UTF-8) → <c>{"ok":false,"error":"…"}</c>; danach
    /// ist die Verbindung zu.</item>
    /// </list>
    /// Über den Kanal gehen nur Jobname, Auslöser, Laufoptionen und das Ergebnis eines Laufs (Zahlen, Zusammenfassung, Protokollpfad im eigenen
    /// Einstellungsort, je Ziel <c>"targets":[{"id","name","outcome","new","changed","deleted","corrected","bytes","detail","logPath"}]</c> – ohne
    /// geplante Löschungen und Fingerabdruck) – keine Schlüssel, und andere Benutzer können sich nicht verbinden. Fehlt „targets“, ist
    /// <see cref="RunResult.Targets"/> null; ein fehlerhafter Eintrag macht das ganze Ergebnis ungültig.
    /// </summary>
    internal static class JobChannelProtocol
    {
        /// <summary>Höchstlänge einer Zeile in Bytes (ohne Zeilenende).</summary>
        public const int MaxLine = 64 * 1024;

        /// <summary>Höchstlänge der Zusammenfassung im Ergebnis (Zeichen) – die Antwort bleibt sicher unter <see cref="MaxLine"/>.</summary>
        const int MaxSummary = 8 * 1024;

        /// <summary>Höchstlänge der Einzelheiten eines Ziels im Ergebnis (Zeichen).</summary>
        const int MaxDetail = 1024;

        public const string Cmd = @"cmd", Run = @"run", RunWith = @"runWith", Cancel = @"cancel", Ping = @"ping", Quit = @"quit", Job = @"job", Reason = @"reason",
            Wait = @"wait", Options = @"options", DryRun = @"dryRun", Full = @"full", Target = @"target", Ok = @"ok", Error = @"error",
            Result = @"result", Cancelled = @"cancelled";

        const string Outcome = @"outcome", ToTransfer = @"toTransfer", Proposed = @"proposed", AutoFiled = @"autoFiled", Errors = @"errors",
            Waiting = @"waiting", InputTokens = @"inputTokens", OutputTokens = @"outputTokens", CostUsd = @"costUsd", Summary = @"summary",
            LogPath = @"logPath", Targets = @"targets", Id = @"id", Name = @"name", New = @"new", Changed = @"changed", Deleted = @"deleted",
            Corrected = @"corrected", Bytes = @"bytes", Detail = @"detail";

        static readonly UTF8Encoding Strict = new(false, true);

        /// <summary>Eine Zeile: nicht eingerückt; Zeilenumbrüche in Texten werden maskiert.</summary>
        static readonly JsonWriterOptions WriterOptions = new() { Indented = false };

        /// <summary>Eine Zeile war länger als <see cref="MaxLine"/>.</summary>
        public sealed class TooLongException() : IOException(@"line too long");

        /// <summary>
        /// Liest eine Zeile (bis „\n“, ein „\r“ davor fällt weg) als strenges UTF-8. Null: Verbindung zu, bevor etwas kam. Länger als
        /// <see cref="MaxLine"/> → <see cref="TooLongException"/>; kein gültiges UTF-8 → <see cref="DecoderFallbackException"/>; Verbindung zu
        /// mitten in der Zeile → IOException.
        /// </summary>
        public static async Task<string?> ReadLineAsync(Stream s, CancellationToken ct)
        {
            byte[] buffer = new byte[MaxLine + 1];
            int length = 0;
            while (true)
            {
                int read = await s.ReadAsync(buffer.AsMemory(length, Math.Min(4096, buffer.Length - length)), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    if (length == 0) return null;
                    throw new IOException(@"connection closed within a line");
                }
                int newline = Array.IndexOf(buffer, (byte)'\n', length, read);
                length += read;
                if (newline >= 0)
                {
                    int end = newline > 0 && buffer[newline - 1] == (byte)'\r' ? newline - 1 : newline;
                    if (end > MaxLine) throw new TooLongException();
                    return Strict.GetString(buffer, 0, end);
                }
                if (length > MaxLine) throw new TooLongException();
            }
        }

        /// <summary>Schreibt eine Zeile (UTF-8 mit „\n“) und leert den Puffer.</summary>
        public static async Task WriteLineAsync(Stream s, string line, CancellationToken ct)
        {
            byte[] bytes = Strict.GetBytes(line + "\n");
            await s.WriteAsync(bytes, ct).ConfigureAwait(false);
            await s.FlushAsync(ct).ConfigureAwait(false);
        }

        /// <summary>Ein JSON-Objekt in einer Zeile.</summary>
        public static string Json(Action<Utf8JsonWriter> body)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, WriterOptions))
            {
                w.WriteStartObject();
                body(w);
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        public static string OkLine(RunResult? r) => Json(w =>
        {
            w.WriteBoolean(Ok, true);
            if (r == null) return;
            w.WritePropertyName(Result);
            w.WriteStartObject();
            w.WriteString(Outcome, r.Outcome.ToString());
            w.WriteNumber(ToTransfer, r.ToTransfer);
            w.WriteNumber(Proposed, r.Proposed);
            w.WriteNumber(AutoFiled, r.AutoFiled);
            w.WriteNumber(Errors, r.Errors);
            w.WriteNumber(Waiting, r.Waiting);
            w.WriteNumber(InputTokens, r.InputTokens);
            w.WriteNumber(OutputTokens, r.OutputTokens);
            if (r.CostUsd is decimal cost) w.WriteNumber(CostUsd, cost);
            else w.WriteNull(CostUsd);
            string summary = r.Summary ?? "";
            w.WriteString(Summary, summary.Length > MaxSummary ? summary.Substring(0, MaxSummary) + "…" : summary);
            if (r.LogPath != null) w.WriteString(LogPath, r.LogPath);
            else w.WriteNull(LogPath);
            if (r.Targets != null)
            {
                w.WritePropertyName(Targets);
                w.WriteStartArray();
                foreach (TargetResult t in r.Targets) WriteTarget(w, t);
                w.WriteEndArray();
            }
            w.WriteEndObject();
        });

        /// <summary>Ein Ziel im Ergebnis – ohne geplante Löschungen und Fingerabdruck (die bleiben im Prozess des Laufs).</summary>
        static void WriteTarget(Utf8JsonWriter w, TargetResult t)
        {
            w.WriteStartObject();
            w.WriteString(Id, t.TargetId ?? "");
            w.WriteString(Name, t.TargetName ?? "");
            w.WriteString(Outcome, t.Outcome.ToString());
            w.WriteNumber(New, t.New);
            w.WriteNumber(Changed, t.Changed);
            w.WriteNumber(Deleted, t.Deleted);
            w.WriteNumber(Corrected, t.Corrected);
            w.WriteNumber(Bytes, t.Bytes);
            string detail = t.Detail ?? "";
            w.WriteString(Detail, detail.Length > MaxDetail ? detail.Substring(0, MaxDetail) + "…" : detail);
            if (t.LogPath != null) w.WriteString(LogPath, t.LogPath);
            else w.WriteNull(LogPath);
            w.WriteEndObject();
        }

        /// <summary>Eine Anfrage „ok“ mit „cancelled“.</summary>
        public static string CancelledLine(bool cancelled) => Json(w =>
        {
            w.WriteBoolean(Ok, true);
            w.WriteBoolean(Cancelled, cancelled);
        });

        /// <summary>Die Laufoptionen einer Anfrage „runWith“.</summary>
        public static void WriteOptions(Utf8JsonWriter w, JobRunOptions o)
        {
            w.WritePropertyName(Options);
            w.WriteStartObject();
            w.WriteBoolean(DryRun, o.DryRun);
            w.WriteBoolean(Full, o.Full);
            if (string.IsNullOrEmpty(o.TargetId)) w.WriteNull(Target);
            else w.WriteString(Target, o.TargetId);
            w.WriteEndObject();
        }

        /// <summary>Die Laufoptionen aus „options“ einer Anfrage; null, wenn sie fehlen oder nicht stimmen (Werte prüft erst <see cref="JobRunOptions.Problem"/>).</summary>
        public static JobRunOptions? ReadOptions(JsonElement root)
        {
            if (!root.TryGetProperty(Options, out JsonElement o) || o.ValueKind != JsonValueKind.Object) return null;
            if (!Bool(o, DryRun, out bool dryRun) || !Bool(o, Full, out bool full)) return null;
            string? target = null;
            if (o.TryGetProperty(Target, out JsonElement t))
            {
                if (t.ValueKind == JsonValueKind.String) target = t.GetString();
                else if (t.ValueKind != JsonValueKind.Null) return null;
            }
            return new JobRunOptions(dryRun, full, string.IsNullOrEmpty(target) ? null : target);
        }

        public static string ErrorLine(string message) => Json(w =>
        {
            w.WriteBoolean(Ok, false);
            w.WriteString(Error, message);
        });

        /// <summary>Das Ergebnis aus einer Antwort; null, wenn es fehlt oder nicht vollständig und richtig ist.</summary>
        public static RunResult? ReadResult(JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Object) return null;
            if (!e.TryGetProperty(Outcome, out JsonElement o) || o.ValueKind != JsonValueKind.String
                || !Enum.TryParse(o.GetString(), false, out RunOutcome outcome) || !Enum.IsDefined(outcome)
                || !Int(e, ToTransfer, out int toTransfer) || !Int(e, Proposed, out int proposed) || !Int(e, AutoFiled, out int autoFiled)
                || !Int(e, Errors, out int errors) || !Int(e, Waiting, out int waiting)
                || !Long(e, InputTokens, out long input) || !Long(e, OutputTokens, out long output)
                || !e.TryGetProperty(CostUsd, out JsonElement c) || !e.TryGetProperty(Summary, out JsonElement s) || s.ValueKind != JsonValueKind.String
                || !e.TryGetProperty(LogPath, out JsonElement l) || (l.ValueKind != JsonValueKind.String && l.ValueKind != JsonValueKind.Null))
                return null;
            decimal? cost = null;
            if (c.ValueKind == JsonValueKind.Number && c.TryGetDecimal(out decimal d)) cost = d;
            else if (c.ValueKind != JsonValueKind.Null) return null;
            List<TargetResult>? targets = null;
            if (e.TryGetProperty(Targets, out JsonElement ts))
            {
                if (ts.ValueKind != JsonValueKind.Array) return null;
                targets = new List<TargetResult>(ts.GetArrayLength());
                foreach (JsonElement item in ts.EnumerateArray())
                {
                    if (ReadTarget(item) is not { } t) return null;   // ein fehlerhafter Eintrag: das ganze Ergebnis gilt nicht
                    targets.Add(t);
                }
            }
            return new RunResult(outcome, toTransfer, proposed, autoFiled, errors, waiting, input, output, cost, s.GetString()!,
                l.ValueKind == JsonValueKind.String ? l.GetString() : null, Targets: targets);
        }

        /// <summary>Ein Ziel aus „targets“; null, wenn es nicht vollständig und richtig ist.</summary>
        static TargetResult? ReadTarget(JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Object
                || !Str(e, Id, out string id) || !Str(e, Name, out string name)
                || !Str(e, Outcome, out string o) || !Enum.TryParse(o, false, out TargetOutcome outcome) || !Enum.IsDefined(outcome)
                || outcome.ToString() != o   // nur der Name selbst (keine Zahl, keine Liste)
                || !Int(e, New, out int n) || !Int(e, Changed, out int changed) || !Int(e, Deleted, out int deleted)
                || !Int(e, Corrected, out int corrected) || !Long(e, Bytes, out long bytes) || !Str(e, Detail, out string detail)
                || !e.TryGetProperty(LogPath, out JsonElement l) || (l.ValueKind != JsonValueKind.String && l.ValueKind != JsonValueKind.Null))
                return null;
            return new TargetResult(id, name, outcome, n, changed, deleted, corrected, bytes, detail, l.ValueKind == JsonValueKind.String ? l.GetString() : null);
        }

        static bool Str(JsonElement e, string name, out string v)
        {
            v = "";
            if (!e.TryGetProperty(name, out JsonElement x) || x.ValueKind != JsonValueKind.String) return false;
            v = x.GetString()!;
            return true;
        }

        static bool Bool(JsonElement e, string name, out bool v)
        {
            v = false;
            if (!e.TryGetProperty(name, out JsonElement x) || x.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
            v = x.GetBoolean();
            return true;
        }

        static bool Int(JsonElement e, string name, out int v)
        {
            v = 0;
            return e.TryGetProperty(name, out JsonElement x) && x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out v);
        }

        static bool Long(JsonElement e, string name, out long v)
        {
            v = 0;
            return e.TryGetProperty(name, out JsonElement x) && x.ValueKind == JsonValueKind.Number && x.TryGetInt64(out v);
        }

        public static readonly JsonDocumentOptions ParseOptions = new() { MaxDepth = 8 };
    }

    /// <summary>
    /// Bedient den Kanal (<see cref="JobChannelProtocol"/>) für einen <see cref="JobHost"/> – im Infobereich-Prozess. Nimmt Verbindungen auf
    /// einem Thread des Pools an, jede für sich (ein wartender Lauf hält keine andere Anfrage auf); eine Anfrage muss innerhalb von 10 s
    /// vollständig da sein. Unsinn beantwortet er mit einem Fehler und schließt die Verbindung – er selbst läuft weiter. Läufe ohne Warten
    /// (<c>"wait":false</c>) stellt er an und antwortet sofort. Dispose beendet das Annehmen und bricht das Warten der offenen Anfragen ab
    /// (Läufe, auf die sonst niemand wartet, enden damit).
    /// </summary>
    public sealed class JobChannelServer : IDisposable
    {
        static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

        readonly string _pipeName;
        readonly JobHost _host;
        readonly CancellationTokenSource _cts = new();
        readonly object _sync = new();
        bool _started, _disposed;
        NamedPipeServerStream? _listening;

        /// <summary>
        /// „quit“: der Infobereich soll sich beenden (vor einem Update). Wird nach der Antwort aufgerufen (Thread des Pools); null = „quit“ wird
        /// abgelehnt.
        /// </summary>
        public Action? QuitRequested { get; set; }

        public JobChannelServer(string pipeName, JobHost host)
        {
            ArgumentException.ThrowIfNullOrEmpty(pipeName);
            ArgumentNullException.ThrowIfNull(host);
            _pipeName = pipeName;
            _host = host;
        }

        /// <summary>
        /// Legt die Pipe an und beginnt anzunehmen. Bedient schon ein anderer Prozess (oder Server) diesen Namen → IOException: es gibt je
        /// Einstellungsort höchstens einen, sonst teilten sich zwei die Aufträge.
        /// </summary>
        public void Start()
        {
            NamedPipeServerStream first;
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_started) throw new InvalidOperationException(@"JobChannelServer already started");
                try
                {
                    first = Create(firstInstance: true);
                }
                catch (UnauthorizedAccessException e)
                {
                    // die Pipe gibt es schon (eigener anderer Prozess) oder sie gehört einem anderen Benutzer
                    throw new IOException(L.T("Für diesen Einstellungsort nimmt schon ein anderer Prozess Läufe an."), e);
                }
                _started = true;
                _listening = first;
            }
            _ = Task.Run(() => AcceptLoopAsync(first));
        }

        /// <summary>
        /// Nur für Tests: wird nach dem Übergeben einer Verbindung (mit deren Bearbeitung) bzw. nach dem Verwerfen einer beim Aufbau abgebrochenen
        /// (mit einer erledigten Aufgabe) aufgerufen und abgewartet.
        /// </summary>
        internal Func<Task, Task>? AfterHandOff;

        NamedPipeServerStream Create(bool firstInstance)
            => new(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | (firstInstance ? PipeOptions.FirstPipeInstance : PipeOptions.None));

        /// <summary>
        /// Nimmt Verbindungen an. Die nächste eigene Instanz entsteht immer, bevor die bisherige abgegeben (Verbindung) oder verworfen (Fehler beim
        /// Aufbau) wird: so ist der Name der Pipe keinen Moment frei – sonst könnte ein anderer (auch ein anderer Benutzer) ihn anlegen, Aufrufer
        /// sprächen mit ihm, und dieser Server bekäme keine Instanz mehr. Nur wenn das Anlegen scheitert, wird nach einer Pause erneut versucht.
        /// </summary>
        async Task AcceptLoopAsync(NamedPipeServerStream listening)
        {
            CancellationToken ct = _cts.Token;
            while (true)
            {
                bool connected;
                try
                {
                    await listening.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    connected = true;
                }
                catch (OperationCanceledException)
                {
                    listening.Dispose();
                    return;
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException)
                {
                    connected = false;   // die Verbindung brach schon beim Aufbau ab (oder der Server endet)
                }
                NamedPipeServerStream? next = TryCreateNext();   // zuerst: der Name bleibt belegt
                if (connected)
                {
                    NamedPipeServerStream current = listening;
                    Task handled = Task.Run(() => HandleAsync(current));
                    if (AfterHandOff is { } hook) await hook(handled).ConfigureAwait(false);
                }
                else
                {
                    listening.Dispose();
                    if (AfterHandOff is { } hook) await hook(Task.CompletedTask).ConfigureAwait(false);
                    // kein schneller Kreislauf, falls der Aufbau immer wieder scheitert (die neue Instanz nimmt schon an)
                    try { await Task.Delay(50, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { next?.Dispose(); return; }
                }
                next ??= await NextAsync(ct).ConfigureAwait(false);
                if (next == null) return;
                listening = next;
            }
        }

        /// <summary>Legt die nächste Instanz an; null, wenn der Server endet oder das Anlegen scheitert.</summary>
        NamedPipeServerStream? TryCreateNext()
        {
            lock (_sync)
            {
                if (_disposed) return null;
                try
                {
                    _listening = Create(firstInstance: false);
                    return _listening;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceError(@"JobChannelServer: " + e.GetType().Name);
                    return null;
                }
            }
        }

        /// <summary>Die nächste Instanz zum Annehmen; scheitert das Anlegen, nach einer Pause erneut. Null, wenn der Server endet.</summary>
        async Task<NamedPipeServerStream?> NextAsync(CancellationToken ct)
        {
            while (true)
            {
                lock (_sync)
                {
                    if (_disposed) return null;
                }
                if (TryCreateNext() is { } next) return next;
                try { await Task.Delay(500, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return null; }
            }
        }

        /// <summary>Eine Verbindung: Anfrage lesen, beantworten, schließen. Wirft nie.</summary>
        async Task HandleAsync(NamedPipeServerStream pipe)
        {
            try
            {
                using (pipe)
                {
                    string? answer;
                    try
                    {
                        string? line;
                        using (var read = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
                        {
                            read.CancelAfter(RequestTimeout);
                            line = await JobChannelProtocol.ReadLineAsync(pipe, read.Token).ConfigureAwait(false);
                        }
                        if (line == null) return;   // verbunden und wieder getrennt, ohne etwas zu schicken
                        answer = await AnswerAsync(line).ConfigureAwait(false);
                    }
                    catch (JobChannelProtocol.TooLongException)
                    {
                        answer = JobChannelProtocol.ErrorLine(L.F("Anfrage zu lang (höchstens {0} Bytes).", JobChannelProtocol.MaxLine));
                    }
                    catch (DecoderFallbackException)
                    {
                        answer = JobChannelProtocol.ErrorLine(L.T("Anfrage ist kein gültiges UTF-8."));
                    }
                    if (answer == null) return;
                    await JobChannelProtocol.WriteLineAsync(pipe, answer, _cts.Token).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException)
            {
                // Zeitgrenze, Server endet oder die Gegenseite ist weg: nichts zu antworten
            }
            catch (Exception e)
            {
                Trace.TraceError(@"JobChannelServer: " + e.GetType().Name);
            }
        }

        /// <summary>Die Antwort auf eine Anfragezeile; null = keine (der Server endet, während ein Lauf lief).</summary>
        async Task<string?> AnswerAsync(string line)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(line, JobChannelProtocol.ParseOptions);
            }
            catch (JsonException)
            {
                return JobChannelProtocol.ErrorLine(L.T("Anfrage ist kein JSON."));
            }
            using (doc)
            {
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(JobChannelProtocol.Cmd, out JsonElement cmd)
                    || cmd.ValueKind != JsonValueKind.String)
                    return JobChannelProtocol.ErrorLine(L.T("Anfrage ohne Befehl."));
                switch (cmd.GetString())
                {
                    case JobChannelProtocol.Ping:
                        return JobChannelProtocol.OkLine(null);
                    case JobChannelProtocol.Quit:
                        if (QuitRequested is not { } quit) return JobChannelProtocol.ErrorLine(L.T("Beenden über den Kanal ist hier nicht möglich."));
                        // erst antworten, dann beenden (die Antwort geht vor dem Schließen des Kanals hinaus)
                        _ = Task.Run(async () =>
                        {
                            await Task.Delay(200).ConfigureAwait(false);
                            quit();
                        });
                        return JobChannelProtocol.OkLine(null);
                    case JobChannelProtocol.Run:
                        return await RunAnswerAsync(root, JobRunOptions.Default).ConfigureAwait(false);
                    case JobChannelProtocol.RunWith:
                        if (JobChannelProtocol.ReadOptions(root) is not { } options)
                            return JobChannelProtocol.ErrorLine(L.T("Anfrage ohne gültige Laufoptionen."));
                        if (options.Problem() is { } problem) return JobChannelProtocol.ErrorLine(problem);   // nie ein Lauf
                        return await RunAnswerAsync(root, options).ConfigureAwait(false);
                    case JobChannelProtocol.Cancel:
                        if (JobName(root) is not { } cancelName) return JobChannelProtocol.ErrorLine(L.T("Anfrage ohne Job."));
                        return JobChannelProtocol.CancelledLine(_host.Cancel(cancelName));
                    default:
                        return JobChannelProtocol.ErrorLine(L.T("Unbekannter Befehl."));
                }
            }
        }

        /// <summary>Der Jobname einer Anfrage; null, wenn er fehlt oder leer ist.</summary>
        static string? JobName(JsonElement root)
            => root.TryGetProperty(JobChannelProtocol.Job, out JsonElement job) && job.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(job.GetString()) ? job.GetString() : null;

        /// <summary>
        /// „run“ bzw. „runWith“ (Optionen schon gelesen und gültig): Job, Auslöser und „wait“ prüfen, den Lauf anstellen. Ohne Warten sofort
        /// „ok“; mit Warten das Ergebnis. Wird der Lauf abgebrochen (<see cref="JobHost.Cancel"/>), „abgebrochen“; endet der Server, null.
        /// </summary>
        async Task<string?> RunAnswerAsync(JsonElement root, JobRunOptions options)
        {
            if (JobName(root) is not { } name) return JobChannelProtocol.ErrorLine(L.T("Anfrage ohne Job."));
            // Ein Lauf über den Kanal läuft im Infobereich, ohne Fenster mit Rückfrage: auch „von Hand“ übernimmt er nie einen Zielordner, der noch
            // nicht für den Job eingerichtet ist (Ruling T3, Schlussprüfung B-M5). Darum gilt hier immer NoClaim – das Feld geht nicht über den
            // Kanal, kein Aufrufer kann es vergessen. Nur Jobs mit Zielen werten es aus.
            options = options with { NoClaim = true };
            if (!root.TryGetProperty(JobChannelProtocol.Reason, out JsonElement r) || r.ValueKind != JsonValueKind.String
                || !Enum.TryParse(r.GetString(), false, out RunReason reason) || !Enum.IsDefined(reason))
                return JobChannelProtocol.ErrorLine(L.T("Anfrage ohne gültigen Auslöser."));
            bool wait = false;
            if (root.TryGetProperty(JobChannelProtocol.Wait, out JsonElement w))
            {
                if (w.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return JobChannelProtocol.ErrorLine(L.T("„wait“ muss true oder false sein."));
                wait = w.GetBoolean();
            }
            if (!wait)
            {
                Task<RunResult> run = _host.RunAsync(name, reason, options, null, _cts.Token);
                _ = run.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                return JobChannelProtocol.OkLine(null);
            }
            try
            {
                return JobChannelProtocol.OkLine(await _host.RunAsync(name, reason, options, null, _cts.Token).ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                if (_cts.IsCancellationRequested) return null;
                return JobChannelProtocol.OkLine(new RunResult(RunOutcome.Failed, 0, 0, 0, 0, 0, 0, 0, 0m, L.T("Lauf abgebrochen."), null, Targets: []));
            }
        }

        public void Dispose()
        {
            NamedPipeServerStream? listening;
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                listening = _listening;
                _listening = null;
            }
            _cts.Cancel();
            try { listening?.Dispose(); }
            catch (IOException) { }
        }
    }

    /// <summary>
    /// Beauftragt den Infobereich-Prozess über den Kanal (<see cref="JobChannelProtocol"/>). Verbindungsaufbau höchstens 1 s; antwortet niemand
    /// (kein Infobereich-Prozess für diesen Einstellungsort), ist das Ergebnis null bzw. false – dann führt der Aufrufer selbst aus. Auf die
    /// Antwort von „ping“ und „run“ ohne Warten wartet er höchstens <see cref="ResponseTimeout"/>; „run“ mit Warten wartet bis zum Laufende.
    /// </summary>
    public static class JobChannelClient
    {
        /// <summary>So lange wartet der Verbindungsaufbau höchstens.</summary>
        public const int ConnectTimeoutMs = 1000;

        /// <summary>
        /// Name der Pipe für einen Einstellungsort: „ai.TRI-“ und 16 Hex-Ziffern aus SHA-256 über den angemeldeten Benutzer (mit Domäne) und den
        /// Einstellungsort (vollständiger Pfad ohne Trennzeichen am Ende; unter Windows und macOS ohne Groß-/Kleinschreibung). Derselbe Ort ergibt
        /// immer denselben Namen, ein anderer Ort oder Benutzer einen anderen; der Pfad selbst steht nicht darin.
        /// </summary>
        public static string PipeName(string settingsDir)
        {
            ArgumentException.ThrowIfNullOrEmpty(settingsDir);
            string place = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settingsDir));
            if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) place = place.ToUpperInvariant();
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserDomainName + "\0" + Environment.UserName + "\0" + place));
            return @"ai.TRI-" + Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
        }

        /// <summary>
        /// So lange wartet „ping“ bzw. „run“ ohne Warten nach dem Verbindungsaufbau höchstens auf die Antwort: ein Infobereich-Prozess, der
        /// annimmt, aber hängt, hält den Aufrufer nicht fest. „run“ mit Warten hat keine Grenze (ein Lauf darf lange dauern).
        /// </summary>
        public static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Stellt einen Lauf im Infobereich-Prozess an. Null: es antwortet keiner (nach höchstens 1 s) – dann selbst ausführen.
        /// <paramref name="wait"/> true: das Ergebnis des Laufs (dort ausgeführt), ohne Zeitgrenze. False: sobald der Lauf dort angestellt ist, ein
        /// Ergebnis ohne Zahlen und ohne Protokoll (<see cref="RunOutcome.Done"/>, Zusammenfassung „übergeben“); das eigentliche Ergebnis meldet
        /// der Infobereich; kommt die Bestätigung nicht innerhalb von <see cref="ResponseTimeout"/>, <see cref="RunOutcome.Failed"/>. Verbunden,
        /// aber keine brauchbare Antwort (Abbruch der Verbindung, Fehler des Servers) → <see cref="RunOutcome.Failed"/> mit dem Grund – nicht
        /// null, denn der Infobereich-Prozess könnte den Lauf schon begonnen haben.
        /// </summary>
        public static Task<RunResult?> TryRunAsync(string pipeName, string jobName, RunReason reason, bool wait, CancellationToken ct)
            => TryRunAsync(pipeName, jobName, reason, wait, ResponseTimeout, ct);

        /// <summary>Wie oben, mit eigener Zeitgrenze für die Antwort ohne Warten (Tests).</summary>
        internal static Task<RunResult?> TryRunAsync(string pipeName, string jobName, RunReason reason, bool wait, TimeSpan responseTimeout,
            CancellationToken ct)
            => RunCoreAsync(pipeName, jobName, reason, null, wait, responseTimeout, ct);

        /// <summary>
        /// Stellt einen Lauf mit Optionen im Infobereich-Prozess an (Befehl „runWith“, auch für <see cref="JobRunOptions.Default"/>; E13). Wie
        /// <see cref="TryRunAsync(string, string, RunReason, bool, CancellationToken)"/>, aber eine Ablehnung (<c>"ok":false</c>) gilt als „nicht
        /// übergeben“ → null: ein älterer Infobereich kennt „runWith“ nicht, und bei einer Ablehnung startet der Server nie einen Lauf. Das Ergebnis
        /// trägt die Ziele, wenn der Infobereich sie liefert (sonst <see cref="RunResult.Targets"/> null).
        /// </summary>
        public static Task<RunResult?> TryRunAsync(string pipeName, string jobName, RunReason reason, JobRunOptions options, bool wait,
            CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(options);
            return RunCoreAsync(pipeName, jobName, reason, options, wait, ResponseTimeout, ct);
        }

        /// <summary>„run“ (<paramref name="options"/> null) bzw. „runWith“.</summary>
        static async Task<RunResult?> RunCoreAsync(string pipeName, string jobName, RunReason reason, JobRunOptions? options, bool wait,
            TimeSpan responseTimeout, CancellationToken ct)
        {
            ArgumentException.ThrowIfNullOrEmpty(pipeName);
            ArgumentNullException.ThrowIfNull(jobName);
            string request = JobChannelProtocol.Json(w =>
            {
                w.WriteString(JobChannelProtocol.Cmd, options == null ? JobChannelProtocol.Run : JobChannelProtocol.RunWith);
                w.WriteString(JobChannelProtocol.Job, jobName);
                w.WriteString(JobChannelProtocol.Reason, reason.ToString());
                w.WriteBoolean(JobChannelProtocol.Wait, wait);
                if (options != null) JobChannelProtocol.WriteOptions(w, options);
            });
            using NamedPipeClientStream? pipe = await ConnectAsync(pipeName, ct).ConfigureAwait(false);
            if (pipe == null) return null;
            string? line;
            using (var answer = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                if (!wait) answer.CancelAfter(responseTimeout);
                try
                {
                    await JobChannelProtocol.WriteLineAsync(pipe, request, answer.Token).ConfigureAwait(false);
                    line = await JobChannelProtocol.ReadLineAsync(pipe, answer.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    return NotRun(L.T("Der Infobereich antwortet nicht – ob der Lauf dort angestellt wurde, ist unbekannt."));
                }
                catch (Exception e) when (e is IOException or DecoderFallbackException)
                {
                    return Broken();
                }
            }
            if (line == null) return Broken();
            try
            {
                using JsonDocument doc = JsonDocument.Parse(line, JobChannelProtocol.ParseOptions);
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(JobChannelProtocol.Ok, out JsonElement ok)) return Broken();
                if (ok.ValueKind == JsonValueKind.False)
                {
                    if (options != null) return null;   // runWith: abgelehnt oder unbekannt – nicht übergeben, kein Lauf dort
                    string why = root.TryGetProperty(JobChannelProtocol.Error, out JsonElement e) && e.ValueKind == JsonValueKind.String ? e.GetString()! : "";
                    return NotRun(L.F("Der Infobereich hat den Lauf abgelehnt: {0}", why));
                }
                if (ok.ValueKind != JsonValueKind.True) return Broken();
                if (!wait) return new RunResult(RunOutcome.Done, 0, 0, 0, 0, 0, 0, 0, 0m, L.T("An den Infobereich übergeben – der Lauf folgt dort."), null);
                return root.TryGetProperty(JobChannelProtocol.Result, out JsonElement r) && JobChannelProtocol.ReadResult(r) is { } result ? result : Broken();
            }
            catch (JsonException)
            {
                return Broken();
            }
        }

        /// <summary>
        /// Bricht im Infobereich-Prozess die laufenden und wartenden Läufe des Jobs ab (Befehl „cancel“). True: es gab einen; false: keiner lief
        /// oder wartete; null: kein Infobereich (nach höchstens 1 s), er kennt „cancel“ nicht, oder keine brauchbare Antwort innerhalb von
        /// <see cref="ResponseTimeout"/>.
        /// </summary>
        public static async Task<bool?> TryCancelAsync(string pipeName, string jobName, CancellationToken ct)
        {
            ArgumentException.ThrowIfNullOrEmpty(pipeName);
            ArgumentException.ThrowIfNullOrEmpty(jobName);
            using NamedPipeClientStream? pipe = await ConnectAsync(pipeName, ct).ConfigureAwait(false);
            if (pipe == null) return null;
            using var answer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            answer.CancelAfter(ResponseTimeout);
            try
            {
                string request = JobChannelProtocol.Json(w =>
                {
                    w.WriteString(JobChannelProtocol.Cmd, JobChannelProtocol.Cancel);
                    w.WriteString(JobChannelProtocol.Job, jobName);
                });
                await JobChannelProtocol.WriteLineAsync(pipe, request, answer.Token).ConfigureAwait(false);
                string? line = await JobChannelProtocol.ReadLineAsync(pipe, answer.Token).ConfigureAwait(false);
                if (line == null) return null;
                using JsonDocument doc = JsonDocument.Parse(line, JobChannelProtocol.ParseOptions);
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(JobChannelProtocol.Ok, out JsonElement ok)
                    || ok.ValueKind != JsonValueKind.True || !root.TryGetProperty(JobChannelProtocol.Cancelled, out JsonElement c)
                    || c.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return null;
                return c.GetBoolean();
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception e) when (e is IOException or DecoderFallbackException or JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// Antwortet ein Infobereich-Prozess? False nach höchstens 1 s, wenn keiner da ist, und nach höchstens <see cref="ResponseTimeout"/>, wenn
        /// er annimmt, aber nicht antwortet (gilt als nicht da).
        /// </summary>
        public static Task<bool> TryPingAsync(string pipeName, CancellationToken ct) => TryPingAsync(pipeName, ResponseTimeout, ct);

        /// <summary>Wie oben, mit eigener Zeitgrenze für die Antwort (Tests).</summary>
        internal static async Task<bool> TryPingAsync(string pipeName, TimeSpan responseTimeout, CancellationToken ct)
        {
            ArgumentException.ThrowIfNullOrEmpty(pipeName);
            using NamedPipeClientStream? pipe = await ConnectAsync(pipeName, ct).ConfigureAwait(false);
            if (pipe == null) return false;
            using var answer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            answer.CancelAfter(responseTimeout);
            try
            {
                await JobChannelProtocol.WriteLineAsync(pipe, JobChannelProtocol.Json(w => w.WriteString(JobChannelProtocol.Cmd, JobChannelProtocol.Ping)),
                    answer.Token).ConfigureAwait(false);
                string? line = await JobChannelProtocol.ReadLineAsync(pipe, answer.Token).ConfigureAwait(false);
                if (line == null) return false;
                using JsonDocument doc = JsonDocument.Parse(line, JobChannelProtocol.ParseOptions);
                return doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty(JobChannelProtocol.Ok, out JsonElement ok) && ok.ValueKind == JsonValueKind.True;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return false;   // nimmt an, antwortet aber nicht: wie kein Infobereich
            }
            catch (Exception e) when (e is IOException or DecoderFallbackException or JsonException)
            {
                return false;
            }
        }

        /// <summary>
        /// Bittet den Infobereich-Prozess, sich zu beenden (vor einem Update). True, wenn er zugesagt hat oder keiner läuft; false, wenn einer
        /// läuft und ablehnt oder nicht antwortet.
        /// </summary>
        public static async Task<bool> TryQuitAsync(string pipeName, CancellationToken ct)
        {
            ArgumentException.ThrowIfNullOrEmpty(pipeName);
            using NamedPipeClientStream? pipe = await ConnectAsync(pipeName, ct).ConfigureAwait(false);
            if (pipe == null) return true;
            using var answer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            answer.CancelAfter(ResponseTimeout);
            try
            {
                await JobChannelProtocol.WriteLineAsync(pipe, JobChannelProtocol.Json(w => w.WriteString(JobChannelProtocol.Cmd, JobChannelProtocol.Quit)),
                    answer.Token).ConfigureAwait(false);
                string? line = await JobChannelProtocol.ReadLineAsync(pipe, answer.Token).ConfigureAwait(false);
                if (line == null) return false;
                using JsonDocument doc = JsonDocument.Parse(line, JobChannelProtocol.ParseOptions);
                return doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty(JobChannelProtocol.Ok, out JsonElement ok) && ok.ValueKind == JsonValueKind.True;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception e) when (e is IOException or DecoderFallbackException or JsonException)
            {
                return false;
            }
        }

        /// <summary>Verbindet sich (höchstens <see cref="ConnectTimeoutMs"/>); null, wenn niemand antwortet oder die Pipe einem anderen Benutzer gehört.</summary>
        static async Task<NamedPipeClientStream?> ConnectAsync(string pipeName, CancellationToken ct)
        {
            var pipe = new NamedPipeClientStream(@".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.ConnectAsync(ConnectTimeoutMs, ct).ConfigureAwait(false);
                return pipe;
            }
            catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
            {
                pipe.Dispose();
                return null;
            }
            catch
            {
                pipe.Dispose();
                throw;
            }
        }

        static RunResult Broken() => NotRun(L.T("Die Verbindung zum Infobereich brach ab – Ergebnis unbekannt, siehe Protokoll des Jobs."));

        static RunResult NotRun(string summary) => new(RunOutcome.Failed, 0, 0, 0, 0, 0, 0, 0, 0m, summary, null);
    }
}
