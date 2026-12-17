using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Reicht alles an ein echtes Dateisystem durch und baut gezielt Fehler ein: eine <see cref="FsException"/> beim n-ten Aufruf
    /// einer Methode (auf Wunsch auch bei allen folgenden), einen verfälschten Schreibpuffer, einen Haken vor jedem Schreiben,
    /// und feste Antworten für <see cref="SameVolume"/> und <see cref="FreeSpace"/>.
    /// </summary>
    public sealed class FaultyFileSystem(IFileSystem inner) : IFileSystem
    {
        sealed record Fault(string Method, int From, bool Persistent, FsError Error);

        readonly object _lock = new();
        readonly Dictionary<string, int> _calls = new();
        readonly List<Fault> _faults = new();
        int _writes;

        /// <summary>Nummer (ab 1, über alle Zieldateien gezählt) des Schreibaufrufs, dessen erstes Byte verfälscht wird; 0 = keiner.</summary>
        public int CorruptWriteNo { get; set; }

        /// <summary>Wird vor jedem Schreibaufruf mit dessen Nummer (ab 1) aufgerufen – auf dem Thread des Auftrags.</summary>
        public Action<int>? OnWrite { get; set; }

        /// <summary>Wird vor jedem durchgereichten Aufruf mit Methodenname und Pfad aufgerufen – auf dem aufrufenden Thread.</summary>
        public Action<string, string>? BeforeCall { get; set; }

        public bool? SameVolumeResult { get; set; }
        public long? FreeSpaceResult { get; set; }

        /// <summary>Der <paramref name="n"/>-te Aufruf (ab 1) von <paramref name="method"/> wirft; mit persistent auch alle folgenden.</summary>
        public FaultyFileSystem FailAt(string method, int n, FsError error, bool persistent = false)
        {
            lock (_lock) _faults.Add(new Fault(method, n, persistent, error));
            return this;
        }

        public int Calls(string method)
        {
            lock (_lock) return _calls.TryGetValue(method, out int n) ? n : 0;
        }

        void Hit(string method, string path)
        {
            BeforeCall?.Invoke(method, path);
            FsError? error = null;
            lock (_lock)
            {
                _calls.TryGetValue(method, out int n);
                _calls[method] = ++n;
                foreach (var f in _faults)
                {
                    if (f.Method == method && (n == f.From || (f.Persistent && n > f.From))) error = f.Error;
                }
            }
            // „nicht unterstützt“ wie von Windows: Code 1 („Unzulässige Funktion“) mit der neutralen Meldung
            if (error == FsError.NotSupported) throw FsErrors.NotSupported(path, 1);
            if (error != null) throw new FsException(error.Value, path, "Testfehler " + error);
        }

        /// <summary>Ersetzt, wenn gesetzt, den Namensvergleich (z. B. ein Dateisystem mit Groß-/Kleinschreibung).</summary>
        public StringComparer? Comparer { get; set; }

        public StringComparer NameComparer => Comparer ?? inner.NameComparer;

        /// <summary>Ersetzt, wenn gesetzt, die Einträge von Enumerate: bekommt Ordner und die echten Einträge (z. B. um mittendrin abzubrechen).</summary>
        public Func<string, IEnumerable<FileEntry>, IEnumerable<FileEntry>>? EnumerateHook { get; set; }

        public IEnumerable<FileEntry> Enumerate(string dir, CancellationToken ct)
        {
            Hit(nameof(Enumerate), dir);
            var entries = inner.Enumerate(dir, ct);
            return EnumerateHook is { } hook ? hook(dir, entries) : entries;
        }
        public FileEntry? Stat(string path) { Hit(nameof(Stat), path); return inner.Stat(path); }
        public void CreateDirectory(string path) { Hit(nameof(CreateDirectory), path); inner.CreateDirectory(path); }
        public void CreateFile(string path) { Hit(nameof(CreateFile), path); inner.CreateFile(path); }
        public void Rename(string from, string to, bool replace, bool durable = false)
        {
            lock (_lock) _renames.Add((from, to, replace, durable));
            Hit(nameof(Rename), from);
            inner.Rename(from, to, replace, durable);
        }

        /// <summary>Alle Umbenennungen (auch gescheiterte) mit ihren Schaltern.</summary>
        public IReadOnlyList<(string From, string To, bool Replace, bool Durable)> Renames { get { lock (_lock) return _renames.ToArray(); } }
        readonly List<(string From, string To, bool Replace, bool Durable)> _renames = new();

        /// <summary>Ersetzt die Antwort von <see cref="IsSameFile"/>: bekommt beide Pfade und die echte Antwort.</summary>
        public Func<string, string, bool, bool>? IsSameFileHook { get; set; }

        public bool IsSameFile(string a, string b)
        {
            Hit(nameof(IsSameFile), a);
            bool real = inner.IsSameFile(a, b);
            return IsSameFileHook != null ? IsSameFileHook(a, b, real) : real;
        }
        public void DeleteFile(string path) { Hit(nameof(DeleteFile), path); inner.DeleteFile(path); }
        public void DeleteEmptyDirectory(string path) { Hit(nameof(DeleteEmptyDirectory), path); inner.DeleteEmptyDirectory(path); }
        public Stream OpenRead(string path) { Hit(nameof(OpenRead), path); return inner.OpenRead(path); }

        public Stream Create(string path, bool overwrite)
        {
            Hit(nameof(Create), path);
            return new WriteTap(this, path, inner.Create(path, overwrite));
        }

        public void SetMetadata(string path, DateTime modifiedUtc, DateTime createdUtc, FileAttributes? attributes)
        {
            Hit(nameof(SetMetadata), path);
            inner.SetMetadata(path, modifiedUtc, createdUtc, attributes);
        }

        /// <summary>Zählt als Aufruf „SetTimes“; reicht den echten Strom unter dem Schreibhaken an das echte Dateisystem.</summary>
        public bool SetTimes(Stream written, DateTime modifiedUtc, DateTime createdUtc)
        {
            if (written is not WriteTap tap) return false;
            Hit(nameof(SetTimes), tap.TargetPath);
            return inner.SetTimes(tap.InnerStream, modifiedUtc, createdUtc);
        }

        public long FreeSpace(string dir) { Hit(nameof(FreeSpace), dir); return FreeSpaceResult ?? inner.FreeSpace(dir); }
        public bool SameVolume(string a, string b) { Hit(nameof(SameVolume), a); return SameVolumeResult ?? inner.SameVolume(a, b); }
        public bool IsInUse(string path) { Hit(nameof(IsInUse), path); return inner.IsInUse(path); }
        /// <summary>Gesetzt: Antwort von <see cref="IsNetwork"/> (z. B. eine Archivwurzel „auf dem NAS“); sonst die des echten Dateisystems.</summary>
        public Func<string, bool>? IsNetworkFunc { get; set; }

        public bool IsNetwork(string path) => IsNetworkFunc?.Invoke(path) ?? inner.IsNetwork(path);
        public IReadOnlyList<DriveEntry> Drives() => inner.Drives();
        public string? ValidateName(string name) => inner.ValidateName(name);

        /// <summary>Liefert den zu schreibenden Puffer – bei <see cref="CorruptWriteNo"/> eine verfälschte Kopie (der des Aufrufers bleibt unberührt).</summary>
        ReadOnlySpan<byte> BeforeWrite(ReadOnlySpan<byte> data)
        {
            int n = Interlocked.Increment(ref _writes);
            OnWrite?.Invoke(n);
            if (n != CorruptWriteNo || data.Length == 0) return data;
            byte[] copy = data.ToArray();
            copy[0] ^= 0xFF;
            return copy;
        }

        /// <summary>Schreibstrom mit Haken; <see cref="Flush"/> zählt als Aufruf „Flush“ und schreibt wie ein FileStream bis auf den Datenträger.</summary>
        sealed class WriteTap(FaultyFileSystem owner, string path, Stream inner) : Stream
        {
            public string TargetPath => path;
            public Stream InnerStream => inner;

            public override bool CanRead => false;
            public override bool CanSeek => inner.CanSeek;
            public override bool CanWrite => true;
            public override long Length => inner.Length;
            public override long Position { get => inner.Position; set => inner.Position = value; }

            public override void Flush()
            {
                owner.Hit("Flush", path);
                if (inner is FileStream f) f.Flush(flushToDisk: true);
                else inner.Flush();
            }

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
            public override void SetLength(long value) => inner.SetLength(value);
            public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
            public override void Write(ReadOnlySpan<byte> buffer) => inner.Write(owner.BeforeWrite(buffer));

            protected override void Dispose(bool disposing)
            {
                if (disposing) inner.Dispose();
                base.Dispose(disposing);
            }
        }
    }

    /// <summary>Plattform aus einem beliebigen Dateisystem (z. B. <see cref="FaultyFileSystem"/>) und einer Shell; geschützte Werte nur im Speicher.</summary>
    public sealed class TestPlatform(IFileSystem fs, IShell shell) : IPlatform
    {
        public IFileSystem Fs => fs;
        public IShell Shell => shell;
        public ISecretStore Secrets { get; } = new MemorySecretStore();
        public IProcessLauncher Processes { get; } = new NoProcessLauncher();
        public ISystemIntegration Integration { get; } = new MemorySystemIntegration();
        public IEverything? Everything => null;
        public IVolumeWatcher Volumes => NullVolumeWatcher.Instance;

        /// <summary>Dateisystem und Shell von Windows, geschützte Werte nur im Speicher.</summary>
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        public static IPlatform Windows() => new TestPlatform(new Aitri.Platform.Windows.WinFileSystem(), new Aitri.Platform.Windows.WinShell());
    }
}
