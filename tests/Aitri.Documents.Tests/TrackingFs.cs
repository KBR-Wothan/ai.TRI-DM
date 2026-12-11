using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using System.Threading;
using Aitri.Platform.Windows;

namespace Aitri.Documents.Tests
{
    /// <summary>
    /// Echtes Dateisystem nur zum Lesen: OpenRead geht an <see cref="WinFileSystem"/> (lange Pfade, Fehlerzuordnung), jeder geöffnete Strom
    /// wird gezählt und sein Schließen vermerkt. Alles, was ändern würde, wirft – so fällt jeder Schreibversuch des Lesers auf.
    /// </summary>
    [SupportedOSPlatform("windows")]
    sealed class TrackingFs : IFileSystem
    {
        readonly WinFileSystem _inner = new();
        readonly List<TrackedStream> _opened = new();

        public int Opened { get { lock (_opened) return _opened.Count; } }

        public bool AllClosed { get { lock (_opened) return _opened.TrueForAll(s => s.Closed); } }

        public Stream OpenRead(string path)
        {
            var s = new TrackedStream(_inner.OpenRead(path));
            lock (_opened) _opened.Add(s);
            return s;
        }

        public StringComparer NameComparer => _inner.NameComparer;
        public IEnumerable<FileEntry> Enumerate(string dir, CancellationToken ct) => _inner.Enumerate(dir, ct);
        public FileEntry? Stat(string path) => _inner.Stat(path);
        public bool IsSameFile(string a, string b) => _inner.IsSameFile(a, b);
        public long FreeSpace(string dir) => _inner.FreeSpace(dir);
        public bool SameVolume(string a, string b) => _inner.SameVolume(a, b);
        public bool IsInUse(string path) => _inner.IsInUse(path);
        public bool IsNetwork(string path) => _inner.IsNetwork(path);
        public IReadOnlyList<DriveEntry> Drives() => _inner.Drives();
        public string? ValidateName(string name) => _inner.ValidateName(name);

        public void CreateDirectory(string path) => throw new InvalidOperationException("Leser darf nichts anlegen");
        public void CreateFile(string path) => throw new InvalidOperationException("Leser darf nichts anlegen");
        public void Rename(string from, string to, bool replace, bool durable = false) => throw new InvalidOperationException("Leser darf nichts umbenennen");
        public void DeleteFile(string path) => throw new InvalidOperationException("Leser darf nichts löschen");
        public void DeleteEmptyDirectory(string path) => throw new InvalidOperationException("Leser darf nichts löschen");
        public Stream Create(string path, bool overwrite) => throw new InvalidOperationException("Leser darf nichts schreiben");
        public void SetMetadata(string path, DateTime modifiedUtc, DateTime createdUtc, FileAttributes? attributes)
            => throw new InvalidOperationException("Leser darf nichts ändern");

        sealed class TrackedStream(Stream inner) : Stream
        {
            public bool Closed { get; private set; }
            public override bool CanRead => inner.CanRead;
            public override bool CanSeek => inner.CanSeek;
            public override bool CanWrite => false;
            public override long Length => inner.Length;
            public override long Position { get => inner.Position; set => inner.Position = value; }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
            public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if (disposing) { inner.Dispose(); Closed = true; }
                base.Dispose(disposing);
            }
        }
    }
}
