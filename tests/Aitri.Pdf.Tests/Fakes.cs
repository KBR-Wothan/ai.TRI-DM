using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Pdf.Tests
{
    /// <summary>
    /// Startet die Programme über einen anderen Launcher (in den Tests den echten) und merkt sich jeden Start mit dem Prozess und jeden
    /// angelegten Arbeitsordner. <paramref name="wrap"/> kann einen Prozess austauschen (Programm, Prozess → Ersatz), etwa um einen Absturz
    /// nachzubauen; <paramref name="limits"/> die Grenzen eines Starts (Programm, Grenzen → Ersatz).
    /// </summary>
    sealed class RecordingLauncher(IProcessLauncher inner, Func<string, ILimitedProcess, ILimitedProcess>? wrap = null,
        Func<string, ProcessLimits, ProcessLimits>? limits = null) : IProcessLauncher
    {
        public sealed record Start(string Program, IReadOnlyList<string> Arguments, ProcessLimits Limits, WatchedProcess Process);

        readonly List<Start> _starts = [];
        readonly List<string> _workDirs = [];

        public IReadOnlyList<Start> Starts
        {
            get { lock (_starts) return [.. _starts]; }
        }

        public IReadOnlyList<string> WorkDirs
        {
            get { lock (_workDirs) return [.. _workDirs]; }
        }

        ILimitedProcess IProcessLauncher.Start(string program, IReadOnlyList<string> arguments, ProcessLimits given)
        {
            ProcessLimits used = limits?.Invoke(program, given) ?? given;
            ILimitedProcess p = inner.Start(program, arguments, used);
            var watched = new WatchedProcess(wrap?.Invoke(program, p) ?? p);
            lock (_starts) _starts.Add(new Start(program, [.. arguments], used, watched));
            return watched;
        }

        public string CreateWorkDir()
        {
            string dir = inner.CreateWorkDir();
            lock (_workDirs) _workDirs.Add(dir);
            return dir;
        }
    }

    /// <summary>Reicht alles an den Prozess weiter und merkt sich, ob die Eingabe geschlossen war, bevor auf sein Ende gewartet wurde.</summary>
    sealed class WatchedProcess(ILimitedProcess inner) : ILimitedProcess
    {
        WatchedInput? _input;
        int _waited;

        public bool InputClosedBeforeWait { get; private set; }

        public int Id => inner.Id;
        public Stream Input => _input ??= new WatchedInput(inner.Input);
        public Stream Output => inner.Output;
        public bool MemoryLimitHit => inner.MemoryLimitHit;
        public bool TimeLimitHit => inner.TimeLimitHit;

        public Task<int> WaitForExitAsync(CancellationToken ct)
        {
            if (Interlocked.Exchange(ref _waited, 1) == 0) InputClosedBeforeWait = _input?.Closed ?? false;
            return inner.WaitForExitAsync(ct);
        }

        public void Kill() => inner.Kill();
        public void Dispose() => inner.Dispose();

        sealed class WatchedInput(Stream s) : Stream
        {
            public bool Closed { get; private set; }
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => !Closed;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() => s.Flush();
            public override Task FlushAsync(CancellationToken ct) => s.FlushAsync(ct);
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => s.Write(buffer, offset, count);
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => s.WriteAsync(buffer, ct);

            protected override void Dispose(bool disposing)
            {
                if (disposing && !Closed)
                {
                    Closed = true;
                    s.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }

    /// <summary>
    /// Der echte Prozess arbeitet, aber von seiner Ausgabe kommen nur die ersten <paramref name="keep"/> Bytes an – wie bei einem Absturz
    /// mitten im Schreiben der Antwort.
    /// </summary>
    sealed class TruncatedOutputProcess(ILimitedProcess inner, int keep) : ILimitedProcess
    {
        Stream? _output;

        public int Id => inner.Id;
        public Stream Input => inner.Input;
        public Stream Output => _output ??= new Cut(inner.Output, keep);
        public bool MemoryLimitHit => inner.MemoryLimitHit;
        public bool TimeLimitHit => inner.TimeLimitHit;
        public Task<int> WaitForExitAsync(CancellationToken ct) => inner.WaitForExitAsync(ct);
        public void Kill() => inner.Kill();
        public void Dispose() => inner.Dispose();

        sealed class Cut(Stream s, int keep) : Stream
        {
            int _left = keep;

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
            {
                if (_left <= 0)
                {
                    // den Rest lesen und verwerfen, damit der Prozess fertig schreiben kann
                    await s.CopyToAsync(Stream.Null, ct).ConfigureAwait(false);
                    return 0;
                }
                int n = await s.ReadAsync(buffer[..Math.Min(buffer.Length, _left)], ct).ConfigureAwait(false);
                _left -= n;
                return n;
            }
        }
    }

    /// <summary>
    /// Wie <paramref name="inner"/> (z. B. der echte Launcher), aber statt <paramref name="program"/> startet <paramref name="replacement"/>
    /// (ein vorbereiteter Prozess oder eine Ausnahme). Mit <see cref="WorkDirFails"/> scheitert das Anlegen des Arbeitsordners.
    /// </summary>
    sealed class ReplacingLauncher(IProcessLauncher inner, string program, Func<ILimitedProcess> replacement) : IProcessLauncher
    {
        public Exception? WorkDirFails { get; init; }

        public ILimitedProcess Start(string p, IReadOnlyList<string> arguments, ProcessLimits limits)
            => string.Equals(p, program, StringComparison.OrdinalIgnoreCase) ? replacement() : inner.Start(p, arguments, limits);

        public string CreateWorkDir() => WorkDirFails != null ? throw WorkDirFails : inner.CreateWorkDir();
    }

    /// <summary>
    /// Startet keine Programme, sondern liefert vorbereitete Prozesse und merkt sich, womit gestartet wurde. Die Zeitgrenze
    /// (<see cref="ProcessLimits.MaxRunTime"/>) wirkt wie beim echten Launcher: danach wird der Prozess beendet.
    /// </summary>
    sealed class FakeLauncher(Func<FakeProcess> next) : IProcessLauncher
    {
        public List<(string Program, IReadOnlyList<string> Arguments, ProcessLimits Limits)> Starts { get; } = [];

        public List<FakeProcess> Processes { get; } = [];

        public ILimitedProcess Start(string program, IReadOnlyList<string> arguments, ProcessLimits limits)
        {
            Starts.Add((program, arguments, limits));
            FakeProcess p = next();
            Processes.Add(p);
            if (limits.MaxRunTime is { } time) p.LimitTime(time);
            return p;
        }

        public string CreateWorkDir() => throw new NotSupportedException("der nachgebaute Launcher legt keine Ordner an");
    }

    /// <summary>
    /// Ein nachgebauter Hilfsprozess: nimmt die Eingabe auf (<see cref="Received"/>) und gibt <paramref name="answer"/> aus, danach ist er
    /// beendet. Mit null hängt er, bis er beendet wird (Zeitgrenze, Abbruch). <paramref name="memoryLimitHit"/>: wie an der Speichergrenze
    /// beendet.
    /// </summary>
    sealed class FakeProcess(byte[]? answer, bool memoryLimitHit = false) : ILimitedProcess
    {
        readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly byte[]? _answer = answer;
        Timer? _timer;
        int _timeLimitHit;

        public MemoryStream Received { get; } = new();

        public bool Killed { get; private set; }

        public int Id => 4711;

        public Stream Input => Received;

        Stream? _output;

        public Stream Output => _output ??= new OutputStream(this);

        public bool MemoryLimitHit => memoryLimitHit;

        public bool TimeLimitHit => Volatile.Read(ref _timeLimitHit) != 0;

        /// <summary>Wie der Launcher: nach <paramref name="time"/> beendet, falls er dann noch läuft.</summary>
        public void LimitTime(TimeSpan time)
            => _timer = new Timer(_ =>
            {
                if (_exited.Task.IsCompleted) return;
                Volatile.Write(ref _timeLimitHit, 1);
                Kill();
            }, null, time, Timeout.InfiniteTimeSpan);

        public async Task<int> WaitForExitAsync(CancellationToken ct)
        {
            await _exited.Task.WaitAsync(ct).ConfigureAwait(false);
            return Killed ? -1 : 0;
        }

        public void Kill()
        {
            Killed = true;
            _exited.TrySetResult();
        }

        public void Dispose()
        {
            _timer?.Dispose();
            _exited.TrySetResult();
        }

        sealed class OutputStream(FakeProcess p) : Stream
        {
            int _pos;

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count).GetAwaiter().GetResult();

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
            {
                if (p._answer == null)
                {
                    await p._exited.Task.WaitAsync(ct).ConfigureAwait(false);   // hängt, bis er beendet wird
                    return 0;
                }
                int n = Math.Min(buffer.Length, p._answer.Length - _pos);
                p._answer.AsMemory(_pos, n).CopyTo(buffer);
                _pos += n;
                if (n == 0) p._exited.TrySetResult();   // Ausgabe zu Ende: Prozess fertig
                return n;
            }
        }
    }

    /// <summary>
    /// Dateisystem im Speicher, nur zum Lesen: Pfade beliebiger Länge, gezählte Zugriffe. <see cref="Add(string, long)"/> legt eine Datei an,
    /// die nur eine Größe hat – sie zu lesen, wäre ein Fehler.
    /// </summary>
    sealed class MemoryFs : IFileSystem
    {
        readonly Dictionary<string, (long Size, byte[]? Content)> _files = new(StringComparer.OrdinalIgnoreCase);

        public int Reads { get; private set; }

        public void Add(string path, byte[] content) => _files[path] = (content.Length, content);

        public void Add(string path, long size) => _files[path] = (size, null);

        public StringComparer NameComparer => StringComparer.OrdinalIgnoreCase;

        public FileEntry? Stat(string path)
            => _files.TryGetValue(path, out var f) ? new FileEntry { Name = FsPath.Name(path), Kind = EntryKind.File, Size = f.Size } : null;

        public Stream OpenRead(string path)
        {
            Reads++;
            if (!_files.TryGetValue(path, out var f)) throw new FsException(FsError.NotFound, path, "fehlt");
            return new MemoryStream(f.Content ?? throw new InvalidOperationException("diese Datei darf nicht gelesen werden"), false);
        }

        public IEnumerable<FileEntry> Enumerate(string dir, CancellationToken ct) => throw new NotSupportedException();
        public void CreateDirectory(string path) => throw new NotSupportedException();
        public void CreateFile(string path) => throw new NotSupportedException();
        public void Rename(string from, string to, bool replace, bool durable = false) => throw new NotSupportedException();
        public bool IsSameFile(string a, string b) => throw new NotSupportedException();
        public void DeleteFile(string path) => throw new NotSupportedException();
        public void DeleteEmptyDirectory(string path) => throw new NotSupportedException();
        public Stream Create(string path, bool overwrite) => throw new NotSupportedException();
        public void SetMetadata(string path, DateTime modifiedUtc, DateTime createdUtc, FileAttributes? attributes) => throw new NotSupportedException();
        public long FreeSpace(string dir) => throw new NotSupportedException();
        public bool IsInUse(string path) => throw new NotSupportedException();
        public bool SameVolume(string a, string b) => throw new NotSupportedException();
        public bool IsNetwork(string path) => throw new NotSupportedException();
        public IReadOnlyList<DriveEntry> Drives() => throw new NotSupportedException();
        public string? ValidateName(string name) => throw new NotSupportedException();
    }
}
