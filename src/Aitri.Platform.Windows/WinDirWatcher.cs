using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using System.Threading;

namespace Aitri.Platform.Windows
{
    /// <summary>Überwacht einen Ordner mit FileSystemWatcher und bündelt die Meldungen im 200-ms-Takt.</summary>
    [SupportedOSPlatform("windows")]
    sealed class WinDirWatcher : IDirWatcher
    {
        const int BatchMs = 200;
        readonly FileSystemWatcher watcher;
        readonly object gate = new();
        readonly List<DirChange> pending = new();
        readonly Timer timer;
        bool timerArmed, disposed;

        public event Action<IReadOnlyList<DirChange>> Changed = delegate { };

        public WinDirWatcher(string dir)
        {
            timer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
            try
            {
                watcher = new FileSystemWatcher(dir)
                {
                    InternalBufferSize = 64 * 1024,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes,
                    IncludeSubdirectories = false,
                };
            }
            catch (Exception ex) when (ex is ArgumentException or IOException)
            {
                timer.Dispose();
                throw WinErrors.Make(2, dir);
            }
            watcher.Created += (_, e) => Add(new DirChange(DirChangeKind.Created, e.Name ?? "", null));
            watcher.Deleted += (_, e) => Add(new DirChange(DirChangeKind.Deleted, e.Name ?? "", null));
            watcher.Changed += (_, e) => Add(new DirChange(DirChangeKind.Changed, e.Name ?? "", null));
            watcher.Renamed += (_, e) => Add(new DirChange(DirChangeKind.Renamed, e.Name ?? "", e.OldName));
            watcher.Error += (_, _) => Add(new DirChange(DirChangeKind.Overflow, "", null));   // Puffer übergelaufen oder Ordner nicht mehr erreichbar
            try { watcher.EnableRaisingEvents = true; }
            catch (Exception ex) when (ex is ArgumentException or IOException)
            {
                watcher.Dispose(); timer.Dispose();
                throw WinErrors.Make(2, dir);
            }
        }

        void Add(DirChange c)
        {
            lock (gate)
            {
                if (disposed) return;
                pending.Add(c);
                if (!timerArmed) { timerArmed = true; timer.Change(BatchMs, Timeout.Infinite); }
            }
        }

        void Flush()
        {
            DirChange[] batch;
            lock (gate)
            {
                if (disposed) return;
                batch = pending.ToArray();
                pending.Clear();
                timerArmed = false;
            }
            if (batch.Length > 0) Changed(batch);
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                pending.Clear();
            }
            watcher.Dispose();
            timer.Dispose();
        }
    }
}
