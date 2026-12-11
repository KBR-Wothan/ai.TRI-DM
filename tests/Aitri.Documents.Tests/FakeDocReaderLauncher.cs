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
    /// Speichergrenze erreicht und er endet. Antwort: <see cref="TextState.Indexed"/> mit dem Inhalt als einziger Seite.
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
            const int ExitKilled = 0xA17E;

            readonly Pipe _input = new(), _output = new();
            readonly CancellationTokenSource _kill = new();
            readonly int _memoryUnits;
            readonly Task<int> _run;
            int _used, _memoryLimitHit;

            public FakeProcess(int id, int memoryUnits)
            {
                Id = id;
                _memoryUnits = memoryUnits;
                Input = _input.Writer.AsStream();
                Output = _output.Reader.AsStream();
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
    }
}
