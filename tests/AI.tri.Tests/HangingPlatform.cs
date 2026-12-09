using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using System.Threading;
using Aitri.Platform.Windows;

namespace Aitri.Tests
{
    /// <summary>
    /// Die Windows-Plattform, bei der alles unter <c>hungRoot</c> hängt wie ein nicht erreichbares Netzlaufwerk: Stat, Aufzählen und
    /// (mit <c>watchHangs</c>) Überwachen warten, bis <c>gate</c> geöffnet wird; danach antwortet das echte Dateisystem.
    /// </summary>
    [SupportedOSPlatform("windows")]
    sealed class HangingPlatform : IPlatform
    {
        public HangingPlatform(string hungRoot, ManualResetEventSlim gate, bool watchHangs = true)
        {
            var inner = new WindowsPlatform();
            Fs = new HangingFs(inner.Fs, this, hungRoot, gate);
            Shell = new HangingShell(inner.Shell, hungRoot, gate, watchHangs);
        }

        public IFileSystem Fs { get; }
        public IShell Shell { get; }

        /// <summary>Gesetzt, sobald ein Stat unter dem hängenden Pfad wartet.</summary>
        public ManualResetEventSlim StatBlocked { get; } = new(false);

        static bool Hangs(string root, string path)
            => string.Equals(path, root, StringComparison.OrdinalIgnoreCase)
               || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        sealed class HangingFs(IFileSystem inner, HangingPlatform owner, string root, ManualResetEventSlim gate) : IFileSystem
        {
            public StringComparer NameComparer => inner.NameComparer;

            public IEnumerable<FileEntry> Enumerate(string dir, CancellationToken ct)
            {
                if (Hangs(root, dir)) gate.Wait(ct);
                foreach (var e in inner.Enumerate(dir, ct)) yield return e;
            }

            public FileEntry? Stat(string path)
            {
                if (Hangs(root, path))
                {
                    owner.StatBlocked.Set();
                    gate.Wait();
                }
                return inner.Stat(path);
            }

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
            public IReadOnlyList<DriveEntry> Drives() => inner.Drives();
            public string? ValidateName(string name) => inner.ValidateName(name);
        }

        sealed class HangingShell(IShell inner, string root, ManualResetEventSlim gate, bool watchHangs) : IShell
        {
            public IDirWatcher Watch(string dir)
            {
                if (watchHangs && Hangs(root, dir)) gate.Wait();
                return inner.Watch(dir);
            }

            public bool CanRecycle(string path) => inner.CanRecycle(path);
            public IReadOnlyList<RecycleFailure> Recycle(IReadOnlyList<string> paths) => inner.Recycle(paths);
            public void OpenWithDefault(string path) => inner.OpenWithDefault(path);
            public void RunInTerminal(string? command, string workingDir) => inner.RunInTerminal(command, workingDir);
            public byte[]? IconPng(string path, bool isDir, int size) => inner.IconPng(path, isDir, size);
            public IReadOnlyList<string> WhoLocks(string path) => inner.WhoLocks(path);
        }
    }
}
