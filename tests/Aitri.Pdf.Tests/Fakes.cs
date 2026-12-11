using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Pdf.Tests
{
    /// <summary>Startet keine Programme, sondern liefert vorbereitete Prozesse und merkt sich, womit gestartet wurde.</summary>
    sealed class FakeLauncher(Func<FakeProcess> next) : IProcessLauncher
    {
        public List<(string Program, IReadOnlyList<string> Arguments, ProcessLimits Limits)> Starts { get; } = [];

        public List<FakeProcess> Processes { get; } = [];

        public ILimitedProcess Start(string program, IReadOnlyList<string> arguments, ProcessLimits limits)
        {
            Starts.Add((program, arguments, limits));
            FakeProcess p = next();
            Processes.Add(p);
            return p;
        }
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

        public MemoryStream Received { get; } = new();

        public bool Killed { get; private set; }

        public int Id => 4711;

        public Stream Input => Received;

        Stream? _output;

        public Stream Output => _output ??= new OutputStream(this);

        public bool MemoryLimitHit => memoryLimitHit;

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

        public void Dispose() => _exited.TrySetResult();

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
