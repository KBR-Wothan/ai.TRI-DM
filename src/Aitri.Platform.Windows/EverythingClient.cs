using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Platform.Windows
{
    /// <summary>
    /// Die Win32-Grenze der Everything-Anbindung (für Tests ersetzbar): ein Befehl an das IPC-Fenster (<c>EVERYTHING_WM_IPC</c>) und eine Suche
    /// per <c>WM_COPYDATA</c>. Beide liefern null, wenn es kein Everything-Fenster gibt oder es die Anfrage ablehnt.
    /// </summary>
    internal interface IEverythingIpc
    {
        /// <summary>Ergebnis des Befehls; null: kein Fenster oder keine Antwort.</summary>
        Task<uint?> SendCommandAsync(uint command, uint param, TimeSpan timeout, CancellationToken ct);

        /// <summary>
        /// Schickt <paramref name="request"/> (EVERYTHING_IPC_QUERY2 mit Suchtext; Antwortfenster und Kennung trägt die Umsetzung ein) und liefert die
        /// Bytes der Antwort (EVERYTHING_IPC_LIST2); null: kein Fenster oder abgelehnt.
        /// </summary>
        Task<byte[]?> QueryAsync(byte[] request, TimeSpan timeout, CancellationToken ct);
    }

    /// <summary>Everything antwortet nicht, nicht rechtzeitig oder unverständlich: die Suche durchläuft den Ort dann selbst.</summary>
    internal sealed class EverythingUnavailableException(string message) : Exception(message);

    /// <summary>
    /// Namenssuche über eine laufende Everything-Instanz (voidtools) mit dem dokumentierten IPC-Protokoll (Everything SDK, <c>everything_ipc.h</c>):
    /// <c>WM_COPYDATA</c> mit EVERYTHING_IPC_QUERY2 an das Fenster <c>EVERYTHING_TASKBAR_NOTIFICATION</c>, die Antwort kommt als
    /// <c>WM_COPYDATA</c> an ein eigenes, unsichtbares Fenster auf einem eigenen Thread (<see cref="WinEverythingIpc"/>). Von Everything wird
    /// nichts ausgeliefert. Jede Anfrage hat eine Zeitgrenze (<see cref="RequestTimeout"/>); keine, eine späte oder eine kaputte Antwort heißt
    /// „nicht verfügbar“ (<see cref="IsRunning"/> und <see cref="Covers"/>: false, <see cref="FindNamesAsync"/>: Ausnahme – nie still leer).
    /// Suchen gehen nacheinander an Everything (M1: es beantwortet je Fenster nur eine; eine neue bräche die laufende ab).
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class EverythingClient : IEverything, IDisposable
    {
        /// <summary>Zeitgrenze je Anfrage an Everything.</summary>
        public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(2);

        // Werte aus dem Protokoll (everything_ipc.h)
        internal const uint GetMajorVersion = 0, IsNtfsDriveIndexed = 400, IsDbLoaded = 401;
        internal const uint RequestName = 0x1, RequestPath = 0x2, RequestFullPath = 0x4;
        internal const uint ItemFolder = 0x1;
        const uint SortNameAscending = 1;
        const int QueryHeaderSize = 28, ListHeaderSize = 20, ItemSize = 8;
        /// <summary>Längster Pfad unter Windows in Zeichen.</summary>
        const uint MaxPathChars = 32_767;
        const int DefaultPageSize = 10_000;

        readonly IEverythingIpc _ipc;
        readonly TimeSpan _timeout;
        readonly int _pageSize;
        /// <summary>M1: höchstens eine Suche zugleich bei Everything.</summary>
        readonly SemaphoreSlim _lane = new(1, 1);

        /// <summary>Die Win32-Seite (für Tests).</summary>
        internal IEverythingIpc Ipc => _ipc;

        /// <summary>Über das IPC-Fenster; der Hintergrund-Thread startet erst bei der ersten Anfrage.</summary>
        public EverythingClient() : this(new WinEverythingIpc(), RequestTimeout) { }

        internal EverythingClient(IEverythingIpc ipc, TimeSpan timeout, int pageSize = DefaultPageSize)
        {
            _ipc = ipc;
            _timeout = timeout;
            _pageSize = pageSize;
        }

        /// <summary>M7: beendet den Thread der Anbindung (beim Beenden des Programms über die Plattform).</summary>
        public void Dispose() => (_ipc as IDisposable)?.Dispose();

        /// <summary>Everything läuft, antwortet rechtzeitig und hat seine Datenbank geladen. Nie eine Ausnahme.</summary>
        public bool IsRunning()
        {
            try
            {
                return Command(IsDbLoaded, 0) is > 0;
            }
            catch (Exception x)
            {
                Trace.TraceInformation(@"Everything: nicht verfügbar: " + x.Message);
                return false;
            }
        }

        /// <summary>
        /// Nur ein Ordner auf einem Laufwerk mit Buchstaben, dessen NTFS-Datenträger Everything erfasst, und den Everything selbst kennt (in Everything
        /// ausgeschlossene Ordner fehlen in seiner Datenbank); Netzpfade nie. Die Wurzel eines Laufwerks nur, wenn Everything darunter tatsächlich
        /// etwas kennt (I1: Probe mit <c>path:</c>, nur die Zahl). Im Zweifel (keine, späte oder kaputte Antwort): false.
        /// </summary>
        public bool Covers(string dir)
        {
            try
            {
                string d = TrimDir(dir);
                if (!IsDrivePath(d)) return false;
                uint drive = (uint)(char.ToUpperInvariant(d[0]) - 'A');
                if (Command(IsNtfsDriveIndexed, drive) is not > 0) return false;
                if (d.Length == 3)
                {
                    // die Wurzel: Everything muss dort etwas kennen (eine leere Antwort wäre still falsch)
                    (uint count, _) = Query(@"path:" + Quote(d), 0, 0, CancellationToken.None).GetAwaiter().GetResult();
                    return count > 0;
                }
                int cut = d.LastIndexOf('\\');
                string parent = cut == 2 ? d[..3] : d[..cut];
                string? search = FolderSearch(parent, d[(cut + 1)..]);
                if (search == null) return false;
                uint? first = null;
                for (uint offset = 0; ;)
                {
                    (uint total, string[] paths) = Query(search, offset, (uint)_pageSize, CancellationToken.None).GetAwaiter().GetResult();
                    SameTotal(ref first, total);
                    foreach (string p in paths)
                        if (string.Equals(TrimDir(p), d, StringComparison.OrdinalIgnoreCase)) return true;
                    offset += (uint)paths.Length;
                    if (offset >= total) return false;
                }
            }
            catch (Exception x)
            {
                Trace.TraceInformation(@"Everything: Ordner nicht geprüft: " + x.Message);
                return false;
            }
        }

        /// <summary>
        /// Volle Pfade unter <paramref name="scopes"/>, deren Name <paramref name="pattern"/> ganz erfüllt (<c>wfn:</c>, ohne Groß/Klein). Muster und Ort
        /// stehen in Anführungszeichen (Leerzeichen); ein Anführungszeichen kommt in keinem Windows-Namen vor – solch ein Muster hat keine Treffer.
        /// Everything vergleicht den Ort als Teil des Pfads, deshalb gilt nur, was wirklich darunter liegt. Wirft
        /// <see cref="EverythingUnavailableException"/>, wenn Everything nicht (rechtzeitig, verständlich) antwortet.
        /// </summary>
        public async IAsyncEnumerable<string> FindNamesAsync(string pattern, IReadOnlyList<string> scopes, [EnumeratorCancellation] CancellationToken ct)
        {
            ArgumentException.ThrowIfNullOrEmpty(pattern);
            ArgumentNullException.ThrowIfNull(scopes);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in scopes)
            {
                string scope = TrimDir(raw);
                string? search = NameSearch(pattern, scope);
                if (search == null) continue;
                string prefix = scope.EndsWith('\\') ? scope : scope + @"\";
                uint? first = null;
                for (uint offset = 0; ;)
                {
                    ct.ThrowIfCancellationRequested();
                    (uint total, string[] paths) = await Query(search, offset, (uint)_pageSize, ct).ConfigureAwait(false);
                    SameTotal(ref first, total);
                    foreach (string p in paths)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (InScope(p, prefix) && seen.Add(p)) yield return p;
                    }
                    offset += (uint)paths.Length;
                    if (offset >= total) break;   // Parse prüft: jeder Teil bringt genau min(Höchstzahl, Rest) Einträge
                }
            }
        }

        /// <summary>
        /// Liegt der Antwortpfad wirklich unter dem Ort (<paramref name="prefix"/> mit <c>\</c> am Ende)? Nicht nur dem Anfang nach: ein Pfad mit
        /// „.“- oder „..“-Teil, „/“, doppeltem Trenner oder sonst etwas, das Windows beim Auflösen ändern würde („C:\Archiv\..\Windows\…“),
        /// wird verworfen (Final-Review Minor 3) – ein fremdes Fenster, das sich als Everything ausgibt, bringt so keinen Treffer außerhalb.
        /// </summary>
        internal static bool InScope(string p, string prefix)
        {
            if (p.Length <= prefix.Length || !p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || p.Contains('/')) return false;
            string rest = p[prefix.Length..];
            if (rest.EndsWith('\\')) rest = rest[..^1];   // ein Ordner mit „\“ am Ende
            foreach (string part in rest.Split('\\'))
                if (part.Length == 0 || part == @"." || part == @"..") return false;
            string full;
            try
            {
                full = Path.GetFullPath(p);
            }
            catch (Exception x) when (x is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }
            return string.Equals(full, p, StringComparison.Ordinal);
        }

        /// <summary>
        /// I2: ändert sich die Gesamtzahl zwischen zwei Teilen (Everythings Datenbank hat sich geändert), verschieben sich die Versätze – ein Eintrag
        /// könnte fehlen: nicht verfügbar.
        /// </summary>
        static void SameTotal(ref uint? first, uint total)
        {
            if (first is { } t && t != total) throw new EverythingUnavailableException(@"Everything änderte sich zwischen zwei Teilen der Antwort");
            first = total;
        }

        // ------------------------------------------------------------ Suchtext

        /// <summary>In Anführungszeichen; null, wenn der Text selbst eines enthält (kein Windows-Name kann das).</summary>
        static string? Quote(string s) => s.Contains('"') ? null : "\"" + s + "\"";

        /// <summary>
        /// Ort als Teil des Pfads (mit <c>\</c> am Ende) und Name ganz: <c>path:"C:\Archiv\" wfn:"*.pdf"</c>. <c>path:</c> erzwingt den Abgleich mit dem
        /// Pfad für diesen Begriff (I1) – sonst hinge er an Everythings Einstellung „Pfad abgleichen, wenn der Begriff \ enthält“.
        /// </summary>
        internal static string? NameSearch(string pattern, string scope)
            => Quote(scope.EndsWith('\\') ? scope : scope + @"\") is { } s && Quote(pattern) is { } p ? @"path:" + s + @" wfn:" + p : null;

        /// <summary>Ein Ordner mit genau diesem Namen unter <paramref name="parent"/>: <c>folder: path:"C:\" wfn:"Archiv"</c>.</summary>
        static string? FolderSearch(string parent, string name)
            => Quote(parent.EndsWith('\\') ? parent : parent + @"\") is { } s && Quote(name) is { } n ? @"folder: path:" + s + @" wfn:" + n : null;

        static string TrimDir(string dir)
        {
            string d = dir.Trim();
            while (d.Length > 3 && d.EndsWith('\\')) d = d[..^1];
            if (d.Length == 2 && d[1] == ':') d += @"\";
            return d;
        }

        static bool IsDrivePath(string d) => d.Length >= 3 && char.IsAsciiLetter(d[0]) && d[1] == ':' && d[2] == '\\';

        // ------------------------------------------------------------ Anfragen

        uint? Command(uint command, uint param) => Limited(t => _ipc.SendCommandAsync(command, param, _timeout, t), CancellationToken.None)
            .GetAwaiter().GetResult();

        /// <summary>
        /// Eine Suche (ein Teil der Antwort). M1: nacheinander – das Warten auf die vorige zählt mit eigener Zeitgrenze; wer zu lange wartet,
        /// bekommt „nicht verfügbar“ (die Suche durchläuft dann selbst), nie bricht eine Suche eine andere ab.
        /// </summary>
        async Task<(uint Total, string[] Paths)> Query(string search, uint offset, uint max, CancellationToken ct)
        {
            if (!await _lane.WaitAsync(_timeout, ct).ConfigureAwait(false))
                throw new EverythingUnavailableException(@"Everything ist mit einer anderen Suche beschäftigt");
            try
            {
                byte[]? reply = await Limited(t => _ipc.QueryAsync(BuildQuery(search, offset, max), _timeout, t), ct).ConfigureAwait(false);
                return Parse(reply, offset, max);
            }
            finally
            {
                _lane.Release();
            }
        }

        /// <summary>Eine Anfrage mit Zeitgrenze: zu spät oder gescheitert → <see cref="EverythingUnavailableException"/>; Abbruch bleibt Abbruch.</summary>
        async Task<T> Limited<T>(Func<CancellationToken, Task<T>> send, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task<T>? task = null;
            try
            {
                task = send(limit.Token);
                return await task.WaitAsync(_timeout, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw new EverythingUnavailableException(@"keine Antwort innerhalb der Zeitgrenze");
            }
            catch (Exception x) when (x is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                if (x is EverythingUnavailableException) throw;
                throw new EverythingUnavailableException(@"Anfrage gescheitert: " + x.Message);
            }
            finally
            {
                limit.Cancel();
                task?.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
            }
        }

        /// <summary>EVERYTHING_IPC_QUERY2 (gepackt): Antwortfenster und Kennung 0 (trägt die Win32-Seite ein), Suchtext UTF-16 mit Nullzeichen.</summary>
        internal static byte[] BuildQuery(string search, uint offset, uint max)
        {
            byte[] text = Encoding.Unicode.GetBytes(search + "\0");
            var b = new byte[QueryHeaderSize + text.Length];
            Span<byte> s = b;
            // 0: reply_hwnd, 4: reply_copydata_message – von der Win32-Seite gesetzt
            BitConverter.TryWriteBytes(s[8..], 0u);                  // search_flags: ohne Groß/Klein, ohne regulären Ausdruck
            BitConverter.TryWriteBytes(s[12..], offset);
            BitConverter.TryWriteBytes(s[16..], max);
            BitConverter.TryWriteBytes(s[20..], RequestFullPath);
            BitConverter.TryWriteBytes(s[24..], SortNameAscending);
            text.CopyTo(b, QueryHeaderSize);
            return b;
        }

        /// <summary>
        /// Liest EVERYTHING_IPC_LIST2: je Eintrag (Merkmale, Versatz) und am Versatz – nach Name und Pfad, falls mitgeliefert – der volle Pfad als
        /// Länge + UTF-16 + Nullzeichen. Alles wird gegen die Länge der Antwort geprüft, die Zahl der Einträge gegen Gesamtzahl, Beginn und
        /// Höchstzahl (I2); was nicht passt, heißt „nicht verfügbar“.
        /// </summary>
        internal static (uint Total, string[] Paths) Parse(byte[]? data, uint offset, uint max)
        {
            if (data == null) throw new EverythingUnavailableException(@"Everything antwortet nicht");
            if (data.Length < ListHeaderSize) throw Malformed(@"zu kurz");
            uint total = U32(data, 0), count = U32(data, 4), first = U32(data, 8), request = U32(data, 12);
            if (first != offset) throw Malformed(@"falscher Beginn");
            if (count > max) throw Malformed(@"mehr Einträge als verlangt");
            // I2: die Zahlen müssen aufgehen – weniger als verlangt, obwohl mehr gefunden, hieße still unvollständig
            if (offset > total || count != Math.Min(max, total - offset)) throw Malformed(@"Zahlen passen nicht zusammen");
            if ((request & RequestFullPath) == 0) throw Malformed(@"ohne vollen Pfad");
            if (ListHeaderSize + (long)count * ItemSize > data.Length) throw Malformed(@"Einträge über das Ende");
            var paths = new string[count];
            for (int i = 0; i < count; i++)
            {
                long pos = U32(data, ListHeaderSize + i * ItemSize + 4);
                if ((request & RequestName) != 0) ReadText(data, ref pos);
                if ((request & RequestPath) != 0) ReadText(data, ref pos);
                paths[i] = ReadText(data, ref pos);
            }
            return (total, paths);
        }

        static string ReadText(byte[] data, ref long pos)
        {
            if (pos < ListHeaderSize || pos + 4 > data.Length) throw Malformed(@"Versatz außerhalb");
            uint chars = U32(data, (int)pos);
            if (chars == 0 || chars > MaxPathChars) throw Malformed(@"Länge ungültig");
            long start = pos + 4, end = start + (chars + 1L) * 2;
            if (end > data.Length) throw Malformed(@"Text über das Ende");
            if (data[end - 2] != 0 || data[end - 1] != 0) throw Malformed(@"ohne Nullzeichen");
            string s = Encoding.Unicode.GetString(data, (int)start, (int)chars * 2);
            if (s.Contains('\0')) throw Malformed(@"Nullzeichen im Text");
            pos = end;
            return s;
        }

        static uint U32(byte[] b, int at) => BitConverter.ToUInt32(b, at);

        static EverythingUnavailableException Malformed(string what) => new(@"unverständliche Antwort: " + what);
    }

    /// <summary>
    /// Die Win32-Seite: ein eigener Hintergrund-Thread mit unsichtbarem Nachrichtenfenster (<c>HWND_MESSAGE</c>) und Nachrichtenschleife – nie der
    /// UI-Thread. Anfragen laufen nacheinander auf diesem Thread; die Antwort kommt als <c>WM_COPYDATA</c> mit der zufälligen Kennung der offenen
    /// Suche (M3) – jede andere Antwort (verspätet, fremd) wird verworfen. <see cref="Dispose"/> beendet Fenster und Thread (M7).
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal sealed class WinEverythingIpc : IEverythingIpc, IDisposable
    {
        /// <summary>Fensterklassen der Everything-Instanz: 1.4 und die Vorgabe-Instanz von 1.5.</summary>
        static readonly string[] EverythingClasses = [@"EVERYTHING_TASKBAR_NOTIFICATION", @"EVERYTHING_TASKBAR_NOTIFICATION_(1.5a)"];

        const uint WM_DESTROY = 0x0002, WM_CLOSE = 0x0010, WM_COPYDATA = 0x004A, WM_USER = 0x0400, WM_APP = 0x8000;
        const uint WakeMessage = WM_APP + 1;
        const uint SMTO_ABORTIFHUNG = 0x0002, MSGFLT_ALLOW = 1;
        const uint CopyDataQuery2W = 18;
        /// <summary>Größte angenommene Antwort (Minor 4); mehr gilt als unverständlich.</summary>
        const int MaxReplyBytes = 64 * 1024 * 1024;
        static readonly IntPtr HwndMessage = new(-3);

        /// <summary>Eine Arbeit für den eigenen Thread: läuft genau einmal – oder wird aufgegeben (Wecken gescheitert, beendet).</summary>
        sealed class Work(Action run, Action abandon)
        {
            int _claimed;
            bool Claim() => Interlocked.Exchange(ref _claimed, 1) == 0;
            public void Run() { if (Claim()) run(); }
            public void Abandon() { if (Claim()) abandon(); }
        }

        readonly object _lock = new();
        readonly ConcurrentQueue<Work> _work = new();
        readonly ManualResetEventSlim _ready = new(false);
        readonly WndProc _proc;   // hält den Rückruf für das Fenster am Leben
        Thread? _thread;
        IntPtr _hwnd;
        int _threadId;
        bool _disposed;

        // nur auf dem eigenen Thread
        uint _pendingId;
        TaskCompletionSource<byte[]?>? _pending;

        public WinEverythingIpc() => _proc = Proc;

        /// <summary>Der Thread der Anbindung (0, solange er nicht gestartet ist).</summary>
        internal int ThreadId => Volatile.Read(ref _threadId);

        /// <summary>Der Thread der Anbindung (null, solange er nicht gestartet ist; für Tests).</summary>
        internal Thread? IpcThread
        {
            get { lock (_lock) return _thread; }
        }

        /// <summary>Für Tests: läuft auf dem eigenen Thread, bevor das Fenster entsteht (ein langsamer Start).</summary>
        internal Action? BeforeWindow { get; init; }

        public Task<uint?> SendCommandAsync(uint command, uint param, TimeSpan timeout, CancellationToken ct) => Post<uint?>(tcs =>
        {
            IntPtr target = FindEverything();
            if (target == IntPtr.Zero)
            {
                tcs.TrySetResult(null);
                return;
            }
            IntPtr ok = SendMessageTimeoutW(target, WM_USER, (IntPtr)command, (IntPtr)param, SMTO_ABORTIFHUNG, Ms(timeout), out IntPtr result);
            tcs.TrySetResult(ok == IntPtr.Zero ? null : unchecked((uint)(long)result));
        }, timeout, ct);

        public Task<byte[]?> QueryAsync(byte[] request, TimeSpan timeout, CancellationToken ct) => Post<byte[]?>(tcs =>
        {
            IntPtr target = FindEverything();
            if (target == IntPtr.Zero)
            {
                tcs.TrySetResult(null);
                return;
            }
            uint id = NewId();
            byte[] req = (byte[])request.Clone();
            BitConverter.TryWriteBytes(req.AsSpan(0, 4), unchecked((uint)(long)_hwnd));   // Fensterkennungen passen in 32 Bit (auch x64)
            BitConverter.TryWriteBytes(req.AsSpan(4, 4), id);
            // eine frühere, noch offene Suche bricht Everything mit dieser ab (der Aufrufer schickt nacheinander – M1 –, sie ist also schon aufgegeben)
            _pending?.TrySetResult(null);
            _pending = tcs;
            _pendingId = id;
            ct.Register(() => tcs.TrySetCanceled(ct));
            GCHandle pin = GCHandle.Alloc(req, GCHandleType.Pinned);
            try
            {
                var cds = new COPYDATASTRUCT { dwData = (IntPtr)CopyDataQuery2W, cbData = (uint)req.Length, lpData = pin.AddrOfPinnedObject() };
                IntPtr ok = SendMessageTimeoutW(target, WM_COPYDATA, _hwnd, ref cds, SMTO_ABORTIFHUNG, Ms(timeout), out IntPtr result);
                if (ok == IntPtr.Zero || result == IntPtr.Zero)
                {
                    if (_pending == tcs) _pending = null;
                    tcs.TrySetResult(null);   // abgelehnt (z. B. Everything vor 1.4.1) oder hängt
                }
            }
            finally
            {
                pin.Free();
            }
        }, timeout, ct);

        /// <summary>M3: zufällige Kennung (nicht 0, nicht die vorige) – eine fremde Antwort kann sie nicht erraten.</summary>
        uint NewId()
        {
            uint id;
            do id = BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4)); while (id == 0 || id == _pendingId);
            return id;
        }

        /// <summary>M7: schließt Fenster und Thread; offene und spätere Anfragen bekommen null.</summary>
        public void Dispose()
        {
            IntPtr hwnd;
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                hwnd = _hwnd;
            }
            if (hwnd != IntPtr.Zero) PostMessageW(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            while (_work.TryDequeue(out Work? w)) w.Abandon();
        }

        static uint Ms(TimeSpan t) => (uint)Math.Clamp(t.TotalMilliseconds, 1, int.MaxValue);

        static IntPtr FindEverything()
        {
            foreach (string cls in EverythingClasses)
            {
                IntPtr h = FindWindowW(cls, null);
                if (h != IntPtr.Zero) return h;
            }
            return IntPtr.Zero;
        }

        /// <summary>
        /// Führt <paramref name="work"/> auf dem eigenen Thread aus. Ohne Fenster (Start gescheitert, noch nicht fertig innerhalb von
        /// <paramref name="timeout"/> – M5 –, beendet): null bzw. Vorgabe.
        /// </summary>
        Task<T> Post<T>(Action<TaskCompletionSource<T>> work, TimeSpan timeout, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return Task.FromCanceled<T>(ct);
            IntPtr hwnd = EnsureStarted(timeout, ct);
            if (hwnd == IntPtr.Zero) return Task.FromResult<T>(default!);
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var item = new Work(() =>
            {
                if (ct.IsCancellationRequested)
                {
                    tcs.TrySetCanceled(ct);
                    return;
                }
                try
                {
                    work(tcs);
                }
                catch (Exception x)
                {
                    tcs.TrySetException(x);
                }
            }, () => tcs.TrySetResult(default!));
            _work.Enqueue(item);
            if (!PostMessageW(hwnd, WakeMessage, IntPtr.Zero, IntPtr.Zero)) item.Abandon();   // Minor 2: läuft dann nie mehr
            return tcs.Task;
        }

        /// <summary>Startet den Thread beim ersten Mal; wartet höchstens <paramref name="timeout"/> auf das Fenster (M5: innerhalb der Zeitgrenze).</summary>
        IntPtr EnsureStarted(TimeSpan timeout, CancellationToken ct)
        {
            lock (_lock)
            {
                if (_disposed) return IntPtr.Zero;
                if (_thread == null)
                {
                    _thread = new Thread(Loop) { IsBackground = true, Name = @"aitri-everything" };
                    _thread.Start();
                }
            }
            try
            {
                if (!_ready.Wait(timeout, ct)) return IntPtr.Zero;
            }
            catch (OperationCanceledException)
            {
                return IntPtr.Zero;
            }
            lock (_lock) return _disposed ? IntPtr.Zero : _hwnd;
        }

        void Loop()
        {
            IntPtr hwnd = IntPtr.Zero;
            string cls = @"aitri-everything-" + Guid.NewGuid().ToString("N");
            IntPtr inst = GetModuleHandleW(null);
            try
            {
                Volatile.Write(ref _threadId, Environment.CurrentManagedThreadId);
                BeforeWindow?.Invoke();
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                    hInstance = inst,
                    lpszClassName = cls,
                };
                if (RegisterClassExW(ref wc) == 0)
                {
                    Trace.TraceWarning(@"Everything: Fensterklasse nicht angelegt: " + Marshal.GetLastWin32Error());
                    return;
                }
                hwnd = CreateWindowExW(0, cls, @"", 0, 0, 0, 0, 0, HwndMessage, IntPtr.Zero, inst, IntPtr.Zero);
                if (hwnd == IntPtr.Zero)
                {
                    Trace.TraceWarning(@"Everything: Fenster nicht angelegt: " + Marshal.GetLastWin32Error());
                    return;
                }
                // M3: nur nötig, wenn ai.TRI mit höheren Rechten läuft als Everything – sonst blockt Windows (UIPI) die Antwort von Everything.
                // Ohne erhöhte Rechte bleibt der Filter zu: dann kann auch kein Prozess mit niedrigeren Rechten Antworten unterschieben.
                if (Environment.IsPrivilegedProcess) ChangeWindowMessageFilterEx(hwnd, WM_COPYDATA, MSGFLT_ALLOW, IntPtr.Zero);
                lock (_lock)
                {
                    _hwnd = hwnd;
                    if (_disposed) PostMessageW(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                }
            }
            catch (Exception x)
            {
                Trace.TraceWarning(@"Everything: Start gescheitert: " + x.Message);
            }
            finally
            {
                _ready.Set();
            }
            if (hwnd != IntPtr.Zero)
                while (GetMessageW(out MSG m, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref m);
                    DispatchMessageW(ref m);
                }
            lock (_lock)
            {
                _hwnd = IntPtr.Zero;
                _disposed = true;
            }
            while (_work.TryDequeue(out Work? w)) w.Abandon();
            UnregisterClassW(cls, inst);
        }

        IntPtr Proc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                switch (msg)
                {
                    case WakeMessage:
                        while (_work.TryDequeue(out Work? w)) w.Run();
                        return IntPtr.Zero;
                    case WM_COPYDATA:
                        return OnCopyData(lParam) ? (IntPtr)1 : IntPtr.Zero;
                    case WM_CLOSE:
                        DestroyWindow(hwnd);
                        return IntPtr.Zero;
                    case WM_DESTROY:
                        _pending?.TrySetResult(null);
                        _pending = null;
                        PostQuitMessage(0);
                        return IntPtr.Zero;
                }
            }
            catch (Exception x)
            {
                Trace.TraceWarning(@"Everything: Nachricht nicht verarbeitet: " + x.Message);
                return IntPtr.Zero;
            }
            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }

        /// <summary>Die Antwort auf die offene Suche (Kennung passt) kopieren; jede andere verwerfen (M3).</summary>
        bool OnCopyData(IntPtr lParam)
        {
            if (lParam == IntPtr.Zero || _pending is not { } pending) return false;
            COPYDATASTRUCT cds = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
            if (unchecked((uint)(ulong)(long)cds.dwData) != _pendingId) return false;
            _pending = null;
            if (cds.cbData > MaxReplyBytes || (cds.cbData > 0 && cds.lpData == IntPtr.Zero))
            {
                pending.TrySetResult([]);   // unverständlich
                return true;
            }
            var bytes = new byte[cds.cbData];
            if (cds.cbData > 0) Marshal.Copy(cds.lpData, bytes, 0, (int)cds.cbData);
            pending.TrySetResult(bytes);
            return true;
        }

        // ------------------------------------------------------------ Win32

        delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        struct COPYDATASTRUCT
        {
            public IntPtr dwData;
            public uint cbData;
            public IntPtr lpData;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WNDCLASSEXW
        {
            public uint cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string? lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
            public uint lPrivate;
        }

        const string U32 = @"user32.dll";

        [DllImport(U32, CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern IntPtr FindWindowW(string lpClassName, string? lpWindowName);

        [DllImport(U32, ExactSpelling = true)]
        static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

        [DllImport(U32, ExactSpelling = true)]
        static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, ref COPYDATASTRUCT lParam, uint flags, uint timeout, out IntPtr result);

        [DllImport(U32, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport(U32, CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);

        [DllImport(U32, CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h,
            IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport(U32, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport(U32, CharSet = CharSet.Unicode, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool UnregisterClassW(string className, IntPtr instance);

        [DllImport(U32, ExactSpelling = true)]
        static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport(U32, ExactSpelling = true)]
        static extern int GetMessageW(out MSG msg, IntPtr hWnd, uint min, uint max);

        [DllImport(U32, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool TranslateMessage(ref MSG msg);

        [DllImport(U32, ExactSpelling = true)]
        static extern IntPtr DispatchMessageW(ref MSG msg);

        [DllImport(U32, ExactSpelling = true)]
        static extern void PostQuitMessage(int exitCode);

        [DllImport(U32, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool ChangeWindowMessageFilterEx(IntPtr hWnd, uint msg, uint action, IntPtr changeFilterStruct);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern IntPtr GetModuleHandleW(string? moduleName);
    }
}
