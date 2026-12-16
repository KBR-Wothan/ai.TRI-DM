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
    /// Überwachen warten, bis <c>gate</c> geöffnet wird; danach antwortet das echte Dateisystem.
    /// <para>
    /// Mit <c>stallAfter</c> &gt; 0 hängt nur das Aufzählen, und erst mitten im Ordner (wie ein NAS, das nach den ersten Einträgen nicht
    /// mehr antwortet): die ersten <c>stallAfter</c> Einträge kommen – der letzte davon nach einer Pause, damit sie als erster Block
    /// angezeigt werden –, dann wartet es (abbrechbar) auf <c>gate</c>.
    /// </para>
    /// </summary>
    [SupportedOSPlatform("windows")]
    sealed class HangingPlatform : IPlatform
    {
        public HangingPlatform(string hungRoot, ManualResetEventSlim gate, int stallAfter = 0)
        {
            // nur das Aufzählen stockt: Stat und Überwachen antworten wie gewohnt
            string hangAll = stallAfter > 0 ? "\0" : hungRoot;
            Fs = new HangingFs(new WinFileSystem(), this, hangAll, hungRoot, stallAfter, gate);
            Shell = new HangingShell(new WinShell(), hangAll, gate);
        }

        public IFileSystem Fs { get; }
        public IShell Shell { get; }
        public ISecretStore Secrets { get; } = new MemorySecretStore();
        public IProcessLauncher Processes { get; } = new WinProcessLauncher();
        public ISystemIntegration Integration { get; } = new MemorySystemIntegration();
        public IEverything? Everything => null;
        public IVolumeWatcher Volumes => NullVolumeWatcher.Instance;

        /// <summary>Gesetzt, sobald ein Stat unter dem hängenden Pfad wartet.</summary>
        public ManualResetEventSlim StatBlocked { get; } = new(false);

        static bool Hangs(string root, string path)
            => string.Equals(path, root, StringComparison.OrdinalIgnoreCase)
               || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        sealed class HangingFs(IFileSystem inner, HangingPlatform owner, string root, string stallRoot, int stallAfter, ManualResetEventSlim gate)
            : IFileSystem
        {
            public StringComparer NameComparer => inner.NameComparer;

            public IEnumerable<FileEntry> Enumerate(string dir, CancellationToken ct)
            {
                if (Hangs(root, dir)) gate.Wait(ct);
                bool stalls = stallAfter > 0 && Hangs(stallRoot, dir);
                int i = 0;
                foreach (var e in inner.Enumerate(dir, ct))
                {
                    if (stalls && i == stallAfter - 1) Thread.Sleep(80);     // erster Block nach der Zeit statt nach 500 Einträgen
                    if (stalls && i == stallAfter) gate.Wait(ct);
                    i++;
                    yield return e;
                }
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
            public bool IsInUse(string path) => inner.IsInUse(path);
            public bool IsNetwork(string path) => inner.IsNetwork(path);
            public IReadOnlyList<DriveEntry> Drives() => inner.Drives();
            public string? ValidateName(string name) => inner.ValidateName(name);
        }

        sealed class HangingShell(IShell inner, string root, ManualResetEventSlim gate) : IShell
        {
            public IDirWatcher Watch(string dir)
            {
                if (Hangs(root, dir)) gate.Wait();
                return inner.Watch(dir);
            }

            public IDirWatcher WatchTree(string dir)
            {
                if (Hangs(root, dir)) gate.Wait();
                return inner.WatchTree(dir);
            }

            public bool CanRecycle(string path) => inner.CanRecycle(path);
            public IReadOnlyList<RecycleFailure> Recycle(IReadOnlyList<string> paths) => inner.Recycle(paths);
            public RecycleFailure? RestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc) => inner.RestoreFromRecycleBin(originalPath, recycledAfterUtc);
            public bool CanRestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc) => inner.CanRestoreFromRecycleBin(originalPath, recycledAfterUtc);
            public void OpenWithDefault(string path) => inner.OpenWithDefault(path);
            public bool EditWithDefault(string path) => throw new NotSupportedException("Tests öffnen keine Programme");
            public void OpenWith(string program, string arguments, string path, string workingDir) => throw new NotSupportedException("Tests öffnen keine Programme");
            public void RunInTerminal(string? command, string workingDir) => inner.RunInTerminal(command, workingDir);
            public bool IsDangerousType(string path) => inner.IsDangerousType(path);
            public byte[]? IconPng(string path, bool isDir, int size) => inner.IconPng(path, isDir, size);
            public IReadOnlyList<string> WhoLocks(string path) => inner.WhoLocks(path);
        }
    }
}
