using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>Gewicht einer Zeile im Programmprotokoll.</summary>
    public enum LogLevel { Info, Warning, Error }

    /// <summary>
    /// Das Programmprotokoll: eine Textdatei <c>&lt;Einstellungsordner&gt;\Protokolle\ai.TRI.log</c> für alle Prozesse eines Einstellungsorts
    /// (Hauptfenster, Infobereich, <c>--job</c>). Darin stehen Start und Ende, Warnungen und Fehler (auch alles, was das Programm über
    /// <see cref="Trace"/> meldet), unbehandelte Ausnahmen, Abbrüche, Durchgänge des Suchindex, KI-Aufrufe und Job-Läufe – nie Dateiinhalte,
    /// Antworten der KI oder Schlüssel. Ohne <see cref="Start"/> (Tests, Selbsttest, nicht beschreibbarer Einstellungsort) schreibt nichts in eine
    /// Datei; jeder Aufruf ist dann wirkungslos. Ein Fehler beim Schreiben erreicht nie den Aufrufer.
    /// </summary>
    public static class AppLog
    {
        /// <summary>Unterordner des Einstellungsordners.</summary>
        public const string FolderName = @"Protokolle";

        /// <summary>Die laufende Datei; ältere heißen ai.TRI.1.log (die jüngste) bis ai.TRI.4.log.</summary>
        public const string FileName = @"ai.TRI.log";

        static FileLog? _log;
        static AppLogListener? _listener;
        static int _hooked;

        /// <summary>Der Ordner des Protokolls; null, solange keines geschrieben wird.</summary>
        public static string? Folder => _log?.Folder;

        /// <summary>Die laufende Datei des Protokolls; null, solange keines geschrieben wird.</summary>
        public static string? FilePath => _log?.FilePath;

        /// <summary>
        /// Beginnt das Protokoll in <c>&lt;settingsDir&gt;\Protokolle</c> für den Prozess <paramref name="process"/> (z. B. „Fenster“), schreibt
        /// die Startzeile <paramref name="startLine"/>, hängt sich an <see cref="Trace"/> (Warnungen und Fehler) und an unbehandelte Ausnahmen.
        /// Nur der erste Aufruf wirkt; scheitert das Anlegen des Ordners, bleibt es ohne Protokoll (false).
        /// </summary>
        public static bool Start(string settingsDir, string process, string startLine)
        {
            ArgumentException.ThrowIfNullOrEmpty(settingsDir);
            ArgumentException.ThrowIfNullOrEmpty(process);
            if (_log != null) return true;
            FileLog log;
            try
            {
                log = new FileLog(Path.Combine(settingsDir, FolderName), process);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return false;
            }
            if (Interlocked.CompareExchange(ref _log, log, null) != null)
            {
                log.Dispose();
                return true;
            }
            log.Write(LogLevel.Info, startLine);
            _listener = new AppLogListener();
            Trace.Listeners.Add(_listener);
            HookUnhandled();
            return true;
        }

        /// <summary>Schreibt die Endzeile, leert den Puffer und schließt das Protokoll (danach wirkungslos).</summary>
        public static void Stop(string endLine)
        {
            FileLog? log = Interlocked.Exchange(ref _log, null);
            if (log == null) return;
            if (_listener is { } l)
            {
                Trace.Listeners.Remove(l);
                _listener = null;
            }
            log.Write(LogLevel.Info, endLine);
            log.Dispose();
        }

        public static void Info(string message) => _log?.Write(LogLevel.Info, message);

        public static void Warn(string message) => _log?.Write(LogLevel.Warning, message);

        /// <summary>Fehler, mit Ausnahme samt Aufrufliste; wird sofort geschrieben.</summary>
        public static void Error(string message, Exception? e = null)
            => _log?.Write(LogLevel.Error, e == null ? message : message + ": " + e);

        /// <summary>Schreibt, was noch im Puffer steht (vor einem Absturz, beim Beenden).</summary>
        public static void Flush() => _log?.Flush();

        /// <summary>Nur für Tests: ein eigenes Protokoll setzen bzw. (null) entfernen, ohne Trace und Ausnahmen.</summary>
        internal static void Use(FileLog? log) => _log = log;

        static void HookUnhandled()
        {
            if (Interlocked.Exchange(ref _hooked, 1) != 0) return;
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                Error(e.IsTerminating ? @"Unbehandelte Ausnahme, das Programm endet" : @"Unbehandelte Ausnahme", e.ExceptionObject as Exception);
                Flush();
            };
            TaskScheduler.UnobservedTaskException += (_, e) => Warn(@"Unbeobachtete Ausnahme einer Aufgabe: " + e.Exception.GetBaseException());
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush();
        }
    }

    /// <summary>
    /// Leitet <see cref="Trace"/> ins Programmprotokoll: Warnungen und Fehler (auch <see cref="Trace.WriteLine(string)"/>, als Warnung).
    /// Informationen und Ausführliches nicht – die fallen bei einer Suche über viele Ordner zu Tausenden an und verdrängten die Fehler.
    /// </summary>
    internal sealed class AppLogListener : TraceListener
    {
        public AppLogListener() : base(@"ai.TRI-Protokoll") { }

        public override void Write(string? message) { }   // Teilstücke (z. B. der Kopf von TraceEvent) – die Zeile kommt mit WriteLine bzw. TraceEvent

        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrEmpty(message)) AppLog.Warn(message);
        }

        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? message)
        {
            if (string.IsNullOrEmpty(message)) return;
            if (eventType <= TraceEventType.Error) AppLog.Error(message);
            else if (eventType == TraceEventType.Warning) AppLog.Warn(message);
        }

        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? format, params object?[]? args)
            => TraceEvent(eventCache, source, eventType, id, args is { Length: > 0 } && format != null
                ? string.Format(CultureInfo.InvariantCulture, format, args) : format);
    }

    /// <summary>
    /// Die Datei des Programmprotokolls. Zeilen sammeln sich im Speicher und werden spätestens nach <see cref="FlushEvery"/> angehängt, Fehler
    /// sofort. Mehrere Prozesse schreiben in dieselbe Datei: jedes Anhängen (und das Weiterreichen der Dateien bei <see cref="MaxBytes"/>) läuft
    /// unter einem systemweiten Mutex je Datei, die Datei ist nur so lange offen. Mehr als <see cref="Burst"/> Zeilen je Minute werden nicht
    /// geschrieben, nur gezählt (eine Flut gleicher Fehler verdrängte sonst alles andere). Schreibfehler werden geschluckt.
    /// </summary>
    public sealed class FileLog : IDisposable
    {
        public static readonly TimeSpan FlushEvery = TimeSpan.FromSeconds(1);
        public const long MaxBytes = 1024 * 1024;
        public const int Keep = 5;
        public const int Burst = 300;
        static readonly TimeSpan MutexWait = TimeSpan.FromSeconds(2);
        static readonly UTF8Encoding Utf8 = new(false);

        readonly string _process;
        readonly int _pid = Environment.ProcessId;
        readonly Func<DateTimeOffset> _now;
        readonly long _maxBytes;
        readonly int _keep;
        readonly int _burst;
        readonly object _sync = new();
        readonly List<string> _pending = new();
        readonly Mutex? _mutex;
        readonly Timer? _timer;
        DateTimeOffset _windowStart;
        int _inWindow;
        int _dropped;
        bool _disposed;

        public FileLog(string folder, string process, Func<DateTimeOffset>? now = null, long maxBytes = MaxBytes, int keep = Keep, int burst = Burst,
            bool timer = true)
        {
            Directory.CreateDirectory(folder);
            Folder = folder;
            FilePath = Path.Combine(folder, AppLog.FileName);
            _process = process;
            _now = now ?? (() => DateTimeOffset.Now);
            _maxBytes = Math.Max(1024, maxBytes);
            _keep = Math.Max(1, keep);
            _burst = Math.Max(1, burst);
            _windowStart = _now();
            try
            {
                _mutex = new Mutex(false, MutexName(FilePath));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException or ArgumentException or PlatformNotSupportedException)
            {
                _mutex = null;   // dann nur innerhalb des Prozesses geordnet
            }
            if (timer) _timer = new Timer(_ => Flush(), null, FlushEvery, FlushEvery);
        }

        public string Folder { get; }

        public string FilePath { get; }

        /// <summary>Systemweiter Name je Datei (Groß-/Kleinschreibung egal): Local\aitri-log-&lt;Hash&gt;.</summary>
        internal static string MutexName(string path)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant()));
            return @"Local\aitri-log-" + Convert.ToHexString(hash, 0, 12);
        }

        public void Write(LogLevel level, string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            bool now = level == LogLevel.Error;
            lock (_sync)
            {
                if (_disposed) return;
                DateTimeOffset t = _now();
                if (t - _windowStart >= TimeSpan.FromMinutes(1) || t < _windowStart)
                {
                    if (_dropped > 0) _pending.Add(Line(t, LogLevel.Warning, @"… " + _dropped + @" Zeilen in der Minute davor nicht protokolliert (zu viele)"));
                    _windowStart = t;
                    _inWindow = 0;
                    _dropped = 0;
                }
                if (++_inWindow > _burst)
                {
                    _dropped++;
                    return;
                }
                _pending.Add(Line(t, level, message));
            }
            if (now) Flush();
        }

        string Line(DateTimeOffset t, LogLevel level, string message)
        {
            string tag = level switch { LogLevel.Error => @"FEHLER ", LogLevel.Warning => @"WARNUNG", _ => @"INFO   " };
            // Folgezeilen (Aufrufliste) eingerückt: jede Zeile, die nicht mit einem Zeitstempel beginnt, gehört zur vorigen
            string body = message.Replace("\r\n", "\n").TrimEnd('\n').Replace("\n", Environment.NewLine + "\t");
            return t.ToString(@"yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture) + " " + tag + " " + _process + "[" + _pid + "] " + body;
        }

        /// <summary>Hängt die gesammelten Zeilen an (unter dem Mutex); scheitert das, bleiben sie für den nächsten Versuch – höchstens 2000.</summary>
        public void Flush()
        {
            string text;
            lock (_sync)
            {
                if (_pending.Count == 0) return;
                var sb = new StringBuilder();
                foreach (string l in _pending) sb.Append(l).Append(Environment.NewLine);
                text = sb.ToString();
                _pending.Clear();
            }
            if (!TryAppend(text))
            {
                lock (_sync)
                {
                    if (_disposed) return;
                    if (_pending.Count < 2000) _pending.Insert(0, text.TrimEnd('\r', '\n'));
                }
            }
        }

        bool TryAppend(string text)
        {
            bool owned = false;
            try
            {
                if (_mutex != null)
                {
                    try { owned = _mutex.WaitOne(MutexWait); }
                    catch (AbandonedMutexException) { owned = true; }   // ein Prozess endete mittendrin: wir haben ihn jetzt
                    if (!owned) return false;
                }
                lock (_sync)   // ohne Mutex wenigstens innerhalb des Prozesses der Reihe nach
                {
                    Rotate();
                    using var fs = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    byte[] bytes = Utf8.GetBytes(text);
                    fs.Write(bytes, 0, bytes.Length);
                }
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
            finally
            {
                if (owned) _mutex!.ReleaseMutex();
            }
        }

        /// <summary>Ist die Datei über der Grenze: .3 → .4 usw., die Datei selbst wird .1; die älteste fällt weg.</summary>
        void Rotate()
        {
            var info = new FileInfo(FilePath);
            if (!info.Exists || info.Length < _maxBytes) return;
            string Older(int n) => Path.Combine(Folder, Path.GetFileNameWithoutExtension(AppLog.FileName) + "." + n + Path.GetExtension(AppLog.FileName));
            if (_keep == 1)
            {
                File.Delete(FilePath);
                return;
            }
            File.Delete(Older(_keep - 1));
            for (int n = _keep - 2; n >= 1; n--)
                if (File.Exists(Older(n))) File.Move(Older(n), Older(n + 1));
            File.Move(FilePath, Older(1));
        }

        public void Dispose()
        {
            _timer?.Dispose();
            Flush();
            lock (_sync) _disposed = true;
            _mutex?.Dispose();
        }
    }
}
