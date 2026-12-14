using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Die eigene Named Pipe des MCP-Servers im Infobereich-Prozess (Festlegung 2 des Bauplans, <see cref="McpProtocol.PipeName"/>): nur für den
    /// angemeldeten Benutzer (<see cref="PipeOptions.CurrentUserOnly"/>), kein Netzwerkanschluss. Wie <see cref="JobChannelServer"/>: die erste
    /// Instanz mit <see cref="PipeOptions.FirstPipeInstance"/> (bedient schon ein anderer den Namen → IOException), danach steht immer eine nächste
    /// bereit, bevor die bisherige abgegeben wird. Je Verbindung eine lange Sitzung (<see cref="McpSession"/>), Zeilen bis
    /// <see cref="McpProtocol.MaxLine"/>; das Ende der Verbindung bricht alle ihre Aufrufe ab. Mehrere Verbindungen gleichzeitig.
    /// Dispose beendet das Annehmen und alle Sitzungen.
    /// </summary>
    public sealed class McpPipeServer : IDisposable
    {
        readonly string _pipeName;
        readonly Func<Func<string, Task>, McpSession> _newSession;
        readonly CancellationTokenSource _cts = new();
        readonly object _sync = new();
        bool _started, _disposed;
        NamedPipeServerStream? _listening;

        public McpPipeServer(string pipeName, Func<Func<string, Task>, McpSession> newSession)
        {
            ArgumentException.ThrowIfNullOrEmpty(pipeName);
            ArgumentNullException.ThrowIfNull(newSession);
            _pipeName = pipeName;
            _newSession = newSession;
        }

        /// <summary>Die Optionen jeder Instanz: asynchron, nur der angemeldete Benutzer, die erste mit <see cref="PipeOptions.FirstPipeInstance"/>.</summary>
        internal static PipeOptions Options(bool firstInstance)
            => PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | (firstInstance ? PipeOptions.FirstPipeInstance : PipeOptions.None);

        /// <summary>
        /// Puffer je Richtung: ohne (Vorgabe 0) wartete jedes Schreiben, bis die Gegenseite liest – ein Client, der zwei Zeilen schickt, bevor er liest,
        /// hielte die Verbindung fest, während der Server seine Fehlerantwort schreibt.
        /// </summary>
        const int BufferSize = 64 * 1024;

        /// <summary>Für Tests: jede angelegte Instanz, gleich nach dem Anlegen.</summary>
        internal Action<NamedPipeServerStream>? Created;

        /// <summary>Legt die Pipe an und beginnt anzunehmen. Bedient schon ein anderer Prozess den Namen → IOException.</summary>
        public void Start()
        {
            NamedPipeServerStream first;
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_started) throw new InvalidOperationException(@"McpPipeServer already started");
                try
                {
                    first = Create(firstInstance: true);
                }
                catch (UnauthorizedAccessException e)
                {
                    throw new IOException(L.T("Für diesen Einstellungsort bedient schon ein anderer Prozess den MCP-Server."), e);
                }
                _started = true;
                _listening = first;
            }
            _ = Task.Run(() => AcceptLoopAsync(first));
        }

        NamedPipeServerStream Create(bool firstInstance)
        {
            var s = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                Options(firstInstance), BufferSize, BufferSize);
            Created?.Invoke(s);
            return s;
        }

        /// <summary>Nimmt Verbindungen an; die nächste Instanz entsteht immer, bevor die bisherige abgegeben wird (der Name ist keinen Moment frei).</summary>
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
                    connected = false;
                }
                NamedPipeServerStream? next = TryCreateNext();
                if (connected)
                {
                    NamedPipeServerStream current = listening;
                    _ = Task.Run(() => ServeAsync(current));
                }
                else
                {
                    listening.Dispose();
                    try { await Task.Delay(50, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { next?.Dispose(); return; }
                }
                next ??= await NextAsync(ct).ConfigureAwait(false);
                if (next == null) return;
                listening = next;
            }
        }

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
                    Trace.TraceError(@"McpPipeServer: " + e.GetType().Name);
                    return null;
                }
            }
        }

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

        static readonly UTF8Encoding Strict = new(false, true);

        /// <summary>Eine Verbindung: Zeilen lesen und der Sitzung geben, bis sie endet; dann die Sitzung beenden (bricht ihre Aufrufe ab). Wirft nie.</summary>
        async Task ServeAsync(NamedPipeServerStream pipe)
        {
            CancellationToken ct = _cts.Token;
            McpSession? session = null;
            try
            {
                using (pipe)
                {
                    session = _newSession(async line =>
                    {
                        byte[] bytes = Strict.GetBytes(line + "\n");
                        await pipe.WriteAsync(bytes, ct).ConfigureAwait(false);
                        await pipe.FlushAsync(ct).ConfigureAwait(false);
                    });
                    using CancellationTokenRegistration end = ct.Register(session.Dispose);
                    var reader = new McpLineReader(pipe, McpProtocol.MaxLine);
                    while (true)
                    {
                        McpLineRead r = await reader.ReadAsync(ct).ConfigureAwait(false);
                        if (r.Kind == McpLineKind.End) return;
                        if (r.Kind == McpLineKind.Line) await session.HandleLineAsync(r.Text!).ConfigureAwait(false);
                        else await session.HandleUnreadableAsync(r.Kind).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException)
            {
                // der Server endet oder die Gegenseite ist weg
            }
            catch (Exception e)
            {
                // bewusst jede Ausnahme: eine Verbindung bringt den Server nie zu Fall
                Trace.TraceError(@"McpPipeServer: " + e.GetType().Name);
            }
            finally
            {
                session?.Dispose();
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
}
