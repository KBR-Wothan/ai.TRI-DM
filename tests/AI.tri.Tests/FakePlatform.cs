using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using System.Threading;
using Aitri.Platform.Windows;
using Avalonia.Threading;

namespace Aitri.Tests
{
    /// <summary>
    /// Die Windows-Plattform mit zwei Ersatzstellen: <see cref="IFileSystem.Drives"/> liefert <see cref="DriveList"/> (und wartet auf
    /// <see cref="DrivesGate"/>, wie ein getrenntes Netzlaufwerk), <see cref="IShell.RunInTerminal"/> merkt sich nur den Aufruf – Tests
    /// öffnen nie ein echtes Fenster.
    /// </summary>
    [SupportedOSPlatform("windows")]
    sealed class FakePlatform : IPlatform
    {
        public FakePlatform()
        {
            var inner = new WindowsPlatform();
            Fs = new DrivesFs(inner.Fs, this);
            Shell = new RecordingShell(inner.Shell, this);
        }

        public IFileSystem Fs { get; }
        public IShell Shell { get; }

        public IReadOnlyList<DriveEntry> DriveList { get; set; } = Array.Empty<DriveEntry>();

        /// <summary>Gesetzt: Drives() wartet darauf (höchstens 10 s, damit ein Fehler den Test nicht endlos aufhält).</summary>
        public ManualResetEventSlim? DrivesGate { get; set; }

        /// <summary>Wurde Drives() je auf dem UI-Thread gerufen?</summary>
        public bool DrivesOnUiThread { get; private set; }

        public ConcurrentQueue<(string? Command, string Dir)> TerminalRuns { get; } = new();

        sealed class DrivesFs(IFileSystem inner, FakePlatform owner) : IFileSystem
        {
            public IReadOnlyList<DriveEntry> Drives()
            {
                if (Dispatcher.UIThread.CheckAccess()) owner.DrivesOnUiThread = true;
                owner.DrivesGate?.Wait(10000);
                return owner.DriveList;
            }

            public StringComparer NameComparer => inner.NameComparer;
            public IEnumerable<FileEntry> Enumerate(string dir, CancellationToken ct) => inner.Enumerate(dir, ct);
            public FileEntry? Stat(string path) => inner.Stat(path);
            public void CreateDirectory(string path) => inner.CreateDirectory(path);
            public void CreateFile(string path) => inner.CreateFile(path);
            public void Rename(string from, string to, bool replace, bool durable = false) => inner.Rename(from, to, replace, durable);
            public bool IsSameFile(string a, string b) => inner.IsSameFile(a, b);
            public void DeleteFile(string path) => inner.DeleteFile(path);
            public void DeleteEmptyDirectory(string path) => inner.DeleteEmptyDirectory(path);
            public Stream OpenRead(string path) => inner.OpenRead(path);
            public Stream Create(string path, bool overwrite) => inner.Create(path, overwrite);
            public void SetMetadata(string path, DateTime modifiedUtc, DateTime createdUtc, FileAttributes? attributes)
                => inner.SetMetadata(path, modifiedUtc, createdUtc, attributes);
            public long FreeSpace(string dir) => inner.FreeSpace(dir);
            public bool SameVolume(string a, string b) => inner.SameVolume(a, b);
            public bool IsNetwork(string path) => inner.IsNetwork(path);
            public string? ValidateName(string name) => inner.ValidateName(name);
        }

        sealed class RecordingShell(IShell inner, FakePlatform owner) : IShell
        {
            public void RunInTerminal(string? command, string workingDir) => owner.TerminalRuns.Enqueue((command, workingDir));

            public bool CanRecycle(string path) => inner.CanRecycle(path);
            public IReadOnlyList<RecycleFailure> Recycle(IReadOnlyList<string> paths) => inner.Recycle(paths);
            public void OpenWithDefault(string path) => throw new NotSupportedException("Tests öffnen keine Programme");
            public byte[]? IconPng(string path, bool isDir, int size) => inner.IconPng(path, isDir, size);
            public IReadOnlyList<string> WhoLocks(string path) => inner.WhoLocks(path);
            public IDirWatcher Watch(string dir) => inner.Watch(dir);
        }
    }
}
