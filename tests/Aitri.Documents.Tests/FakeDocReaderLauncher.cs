using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipelines;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Documents.Tests
{
    /// <summary>
    /// Ein nachgebauter Leseprozess im Testprozess (S13): versteht das Protokoll v3 (Anfragen aus der Eingabe, Antworten als Rahmen in die
    /// Ausgabe) und arbeitet je Datei so, wie ihr Inhalt es sagt – „warte:1000“ eine Sekunde, „haengt“ bis er beendet wird, „speicher:60“
    /// belegt 60 von <see cref="MemoryUnits"/> Einheiten, die belegt bleiben (wie Müll früherer Dateien im echten Prozess); darüber ist die
    /// Speichergrenze erreicht und er endet („speicher-antwort:60“ ebenso, schreibt vorher aber noch die Antwort <see cref="TextState.TooLarge"/>).
    /// „stirbt“ antwortet und ist danach weg (Schreiben in die Eingabe scheitert); nach „gift“ scheitert das Lesen der Ausgabe mit einer
    /// unerwarteten Ausnahme. Antwort sonst: <see cref="TextState.Indexed"/> mit dem Inhalt als einziger Seite.
    /// </summary>
    sealed class FakeDocReaderLauncher(string workRoot) : IProcessLauncher
    {
        readonly List<ProcessLimits> _starts = [];
        readonly List<FakeProcess> _processes = [];

        /// <summary>So viel „Speicher“ hat ein Prozess.</summary>
        public int MemoryUnits { get; init; } = 100;

        public IReadOnlyList<ProcessLimits> Starts
        {
            get { lock (_starts) return [.. _starts]; }
        }

        /// <summary>Läuft noch einer der gestarteten Prozesse?</summary>
        public bool AnyRunning
        {
            get { lock (_starts) return _processes.Exists(p => !p.Exited); }
        }

        public ILimitedProcess Start(string program, IReadOnlyList<string> arguments, ProcessLimits limits)
        {
            lock (_starts)
            {
                _starts.Add(limits);
                var p = new FakeProcess(_starts.Count, MemoryUnits);
                _processes.Add(p);
                return p;
            }
        }

        public string CreateWorkDir()
        {
            string dir = Path.Combine(workRoot, WorkDirs.NewName());
            Directory.CreateDirectory(dir);
            return dir;
        }

        sealed class FakeProcess : ILimitedProcess
        {
            const int ExitKilled = 0xA17E, ExitCrashed = unchecked((int)0xC0000005);

            readonly Pipe _input = new(), _output = new();
            readonly CancellationTokenSource _kill = new();
            readonly int _memoryUnits;
            readonly Task<int> _run;
            int _used, _memoryLimitHit, _dead, _poisoned;

            public FakeProcess(int id, int memoryUnits)
            {
                Id = id;
                _memoryUnits = memoryUnits;
                // tot (nach „stirbt“): Schreiben in die Eingabe scheitert wie bei einer Leitung ohne Leser
                Input = new GuardedStream(_input.Writer.AsStream(), () => Volatile.Read(ref _dead) != 0
                    ? new IOException("Die Leitung wurde beendet.") : null);
                // „gift“: das Lesen der Ausgabe scheitert mit einer unerwarteten Ausnahme
                Output = new GuardedStream(_output.Reader.AsStream(), () => Volatile.Read(ref _poisoned) != 0
                    ? new InvalidOperationException("unerwartet") : null);
                _run = Task.Run(RunAsync);
            }

            public int Id { get; }
            public Stream Input { get; }
            public Stream Output { get; }
            public bool MemoryLimitHit => Volatile.Read(ref _memoryLimitHit) != 0;
            public bool TimeLimitHit => false;
            public bool Exited => _run.IsCompleted;

            public Task<int> WaitForExitAsync(CancellationToken ct) => _run.WaitAsync(ct);

            public void Kill()
            {
                _kill.Cancel();
                _input.Reader.CancelPendingRead();   // weckt ihn auch, wenn er gerade auf die nächste Anfrage wartet
            }

            public void Dispose() => Kill();

            async Task<int> RunAsync()
            {
                Stream input = _input.Reader.AsStream(), output = _output.Writer.AsStream();
                try
                {
                    while (true)
                    {
                        _kill.Token.ThrowIfCancellationRequested();
                        DocReaderProtocol.Request? r = DocReaderProtocol.TryReadRequest(input);
                        if (r == null) return 0;
                        string work = Encoding.UTF8.GetString(r.Content);
                        if (work.StartsWith("warte:", StringComparison.Ordinal))
                            await Task.Delay(int.Parse(work[6..], CultureInfo.InvariantCulture), _kill.Token);
                        else if (work == "haengt")
                            await Task.Delay(Timeout.Infinite, _kill.Token);
                        else if (work.StartsWith("speicher:", StringComparison.Ordinal))
                        {
                            _used += int.Parse(work[9..], CultureInfo.InvariantCulture);
                            if (_used > _memoryUnits)
                            {
                                Volatile.Write(ref _memoryLimitHit, 1);
                                return ExitKilled;
                            }
                        }
                        else if (work.StartsWith("speicher-antwort:", StringComparison.Ordinal))
                        {
                            // wie der echte Leser, der sein OutOfMemory noch als „zu große Datenmengen“ meldet, bevor die Grenze ihn beendet
                            _used += int.Parse(work[17..], CultureInfo.InvariantCulture);
                            if (_used > _memoryUnits)
                            {
                                Volatile.Write(ref _memoryLimitHit, 1);
                                await DocReaderProtocol.WriteFrameAsync(output, DocReaderProtocol.IndexAnswer(new IndexText([], false, false,
                                    TextState.TooLarge, "Die Datei enthält zu große Datenmengen, um sie zu lesen.")));
                                return ExitKilled;
                            }
                        }
                        else if (work == "stirbt")
                        {
                            // antwortet noch, dann ist er weg (z. B. Absturz zwischen zwei Anfragen)
                            Volatile.Write(ref _dead, 1);
                            await DocReaderProtocol.WriteFrameAsync(output, DocReaderProtocol.IndexAnswer(new IndexText([work], false, false,
                                TextState.Indexed, null)));
                            return ExitCrashed;
                        }
                        else if (work == "gift")
                            Volatile.Write(ref _poisoned, 1);
                        byte[] answer = DocReaderProtocol.IndexAnswer(new IndexText([work], false, false, TextState.Indexed, null));
                        await DocReaderProtocol.WriteFrameAsync(output, answer);
                    }
                }
                catch (OperationCanceledException)
                {
                    return ExitKilled;
                }
                catch (Exception e) when (e is IOException or InvalidDataException)
                {
                    return DocumentReaderHost.ExitBadRequest;
                }
                finally
                {
                    await _output.Writer.CompleteAsync();   // die Ausgabe endet mit ihm
                    await _input.Reader.CompleteAsync();    // und weiteres Schreiben in die Eingabe wartet nicht auf ihn
                }
            }
        }

        /// <summary>Reicht alles weiter; liefert <c>fault</c> eine Ausnahme, wird sie beim Schreiben bzw. nach dem Lesen geworfen.</summary>
        sealed class GuardedStream(Stream inner, Func<Exception?> fault) : Stream
        {
            public override bool CanRead => inner.CanRead;
            public override bool CanSeek => false;
            public override bool CanWrite => inner.CanWrite;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Flush()
            {
                if (fault() is { } e) throw e;
                inner.Flush();
            }

            public override Task FlushAsync(CancellationToken ct)
                => fault() is { } e ? Task.FromException(e) : inner.FlushAsync(ct);

            public override int Read(byte[] buffer, int offset, int count)
            {
                int n = inner.Read(buffer, offset, count);
                if (fault() is { } e) throw e;
                return n;
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
            {
                int n = await inner.ReadAsync(buffer, ct);
                if (fault() is { } e) throw e;
                return n;
            }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
                => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

            public override void Write(byte[] buffer, int offset, int count)
            {
                if (fault() is { } e) throw e;
                inner.Write(buffer, offset, count);
            }

            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
                => fault() is { } e ? ValueTask.FromException(e) : inner.WriteAsync(buffer, ct);

            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct)
                => WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();

            protected override void Dispose(bool disposing)
            {
                if (disposing) inner.Dispose();
                base.Dispose(disposing);
            }
        }
    }
}
