using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Aitri.Core.Tests
{
    /// <summary>Dateisystem im Speicher: Ordner mit Einträgen, einstellbarer Verzögerung je Eintrag, Fehlern und Sperre (Gate) je Pfad.</summary>
    public sealed class FakeFileSystem : IFileSystem
    {
        readonly object _lock = new();
        readonly Dictionary<string, List<FileEntry>> _dirs = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, int> _delayMs = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, FsException> _errors = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, ManualResetEventSlim> _gates = new(StringComparer.OrdinalIgnoreCase);

        public StringComparer NameComparer => StringComparer.OrdinalIgnoreCase;

        public static FileEntry File(string name, long size = 1) => new() { Name = name, Kind = EntryKind.File, Size = size };
        public static FileEntry Dir(string name) => new() { Name = name, Kind = EntryKind.Directory };

        public FakeFileSystem AddDir(string path, params FileEntry[] entries)
        {
            lock (_lock) _dirs[path] = entries.ToList();
            return this;
        }

        public FakeFileSystem AddMany(string path, int count)
        {
            lock (_lock) _dirs[path] = Enumerable.Range(0, count).Select(i => File("datei" + i.ToString("D6") + ".txt")).ToList();
            return this;
        }

        public void RemoveDir(string path) { lock (_lock) _dirs.Remove(path); }

        public void Add(string dir, FileEntry e) { lock (_lock) _dirs[dir].Add(e); }

        public void Delay(string path, int msPerEntry) { lock (_lock) _delayMs[path] = msPerEntry; }

        public void Fail(string path, FsError error = FsError.AccessDenied) { lock (_lock) _errors[path] = new FsException(error, path, "Fehler " + error); }

        /// <summary>Das Lesen dieses Ordners wartet (abbrechbar), bis das Gate geöffnet wird.</summary>
        public ManualResetEventSlim Block(string path)
        {
            var g = new ManualResetEventSlim(false);
            lock (_lock) _gates[path] = g;
            return g;
        }

        readonly Dictionary<string, (int After, ManualResetEventSlim Gate, FsException? Error)> _interrupts = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Das Lesen dieses Ordners liefert die ersten <paramref name="after"/> Einträge und stockt dann: mit <paramref name="error"/> scheitert
        /// es dort (Netzwerk weg), sonst wartet es (abbrechbar), bis das Gate geöffnet wird. Gilt nur für den nächsten Lesevorgang.
        /// </summary>
        public ManualResetEventSlim InterruptAfter(string path, int after, FsException? error = null)
        {
            var g = new ManualResetEventSlim(false);
            lock (_lock) _interrupts[path] = (after, g, error);
            return g;
        }

        /// <summary>Wird zu Beginn jedes Lesens eines Ordners aufgerufen, auf dem lesenden Thread, mit dem Pfad des Ordners.</summary>
        public Action<string>? Reading { get; set; }

        public IEnumerable<FileEntry> Enumerate(string dir, CancellationToken ct)
        {
            EnumerateThreads.Add(Environment.CurrentManagedThreadId);
            Reading?.Invoke(dir);
            List<FileEntry> snapshot;
            int delay;
            FsException? error;
            ManualResetEventSlim? gate;
            (int After, ManualResetEventSlim Gate, FsException? Error)? interrupt = null;
            lock (_lock)
            {
                _errors.TryGetValue(dir, out error);
                _gates.TryGetValue(dir, out gate);
                _delayMs.TryGetValue(dir, out delay);
                if (_interrupts.Remove(dir, out var it)) interrupt = it;
                if (error == null && !_dirs.TryGetValue(dir, out _)) error = new FsException(FsError.NotFound, dir, "Nicht gefunden: " + dir);
                snapshot = error != null ? new List<FileEntry>() : _dirs[dir].ToList();
            }
            if (error != null) throw error;
            if (gate != null) gate.Wait(ct);
            int n = 0;
            foreach (var e in snapshot)
            {
                ct.ThrowIfCancellationRequested();
                if (interrupt is { } stop && n++ == stop.After)
                {
                    if (stop.Error != null) throw stop.Error;
                    stop.Gate.Wait(ct);
                }
                if (delay > 0) ct.WaitHandle.WaitOne(delay);
                ct.ThrowIfCancellationRequested();
                yield return e;
            }
        }

        public System.Collections.Concurrent.ConcurrentBag<int> StatThreads { get; } = new();
        public System.Collections.Concurrent.ConcurrentBag<int> EnumerateThreads { get; } = new();
        /// <summary>Stat dieses Namens (letzter Pfadteil) wirft AccessDenied.</summary>
        public string? StatThrowsFor { get; set; }
        /// <summary>Stat wartet, bis das Gate geöffnet wird.</summary>
        public ManualResetEventSlim? StatGate { get; set; }

        readonly Dictionary<string, StatBlock> _statBlocks = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Stat genau dieses Pfads hängt (wie ein getrenntes Netzlaufwerk), bis der Block freigegeben wird – Dispose, z. B. im finally: nie
        /// bleibt ein Thread stecken. <see cref="StatBlock.Entered"/>: ein Stat wartet gerade. Anders als <see cref="StatGate"/> nur für einen Pfad.
        /// </summary>
        public StatBlock BlockStat(string path)
        {
            var b = new StatBlock(() => { lock (_lock) _statBlocks.Remove(path); });
            lock (_lock) _statBlocks[path] = b;
            return b;
        }

        public sealed class StatBlock(Action remove) : IDisposable
        {
            internal readonly ManualResetEventSlim Gate = new(false);

            /// <summary>Gesetzt, sobald ein Stat an diesem Block wartet.</summary>
            public ManualResetEventSlim Entered { get; } = new(false);

            /// <summary>Gibt frei: wartende und spätere Stat-Aufrufe laufen weiter.</summary>
            public void Dispose()
            {
                remove();
                Gate.Set();
            }
        }

        readonly Dictionary<string, byte[]> _content = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Inhalt einer Datei für <see cref="OpenRead"/> (der Eintrag im Ordner kommt weiter über <see cref="AddDir"/>).</summary>
        public void SetContent(string path, byte[] content) { lock (_lock) _content[path] = content; }

        public FileEntry? Stat(string path)
        {
            StatThreads.Add(Environment.CurrentManagedThreadId);
            StatGate?.Wait();
            StatBlock? block;
            lock (_lock) _statBlocks.TryGetValue(path, out block);
            if (block != null)
            {
                block.Entered.Set();
                block.Gate.Wait();
            }
            if (StatThrowsFor != null && NameComparer.Equals(FsPath.Name(path), StatThrowsFor)) throw new FsException(FsError.AccessDenied, path, "Zugriff verweigert");
            lock (_lock)
            {
                // der Eintrag im übergeordneten Ordner (mit seinen Merkmalen: versteckt, Link …), sonst ein schlichter Ordner
                string? parent = FsPath.Parent(path);
                FileEntry? inParent = parent != null && _dirs.TryGetValue(parent, out var list)
                    ? list.FirstOrDefault(e => NameComparer.Equals(e.Name, FsPath.Name(path)))
                    : null;
                if (inParent != null) return inParent;
                return _dirs.ContainsKey(path) ? Dir(FsPath.Name(path)) : null;
            }
        }

        public void CreateDirectory(string path) => throw new NotSupportedException();
        public void CreateFile(string path) => throw new NotSupportedException();
        public void Rename(string from, string to, bool replace, bool durable = false) => throw new NotSupportedException();
        public bool IsSameFile(string a, string b) => Stat(a) != null && NameComparer.Equals(FsPath.Normalize(a), FsPath.Normalize(b));
        public void DeleteFile(string path) => throw new NotSupportedException();
        public void DeleteEmptyDirectory(string path) => throw new NotSupportedException();
        /// <summary>Nur Dateien mit Inhalt aus <see cref="SetContent"/>; sonst nicht unterstützt.</summary>
        public Stream OpenRead(string path)
        {
            lock (_lock)
                if (_content.TryGetValue(path, out byte[]? content)) return new MemoryStream(content, writable: false);
            throw new NotSupportedException();
        }
        public Stream Create(string path, bool overwrite) => throw new NotSupportedException();
        public void SetMetadata(string path, DateTime modifiedUtc, DateTime createdUtc, FileAttributes? attributes) => throw new NotSupportedException();
        public long FreeSpace(string dir) => -1;
        public bool SameVolume(string a, string b) => true;
        public bool IsInUse(string path) => false;
        /// <summary>Gesetzt: entscheidet <see cref="IsNetwork"/> (sonst nie Netz).</summary>
        public Func<string, bool>? NetworkTest { get; set; }

        /// <summary>Die Laufwerke für <see cref="Drives"/> (sonst keine).</summary>
        public IReadOnlyList<DriveEntry> DriveList { get; set; } = Array.Empty<DriveEntry>();

        public bool IsNetwork(string path) => NetworkTest?.Invoke(path) ?? false;
        public IReadOnlyList<DriveEntry> Drives() => DriveList;
        public string? ValidateName(string name) => null;
    }

    /// <summary>Ordnerüberwachung zum Auslösen von Hand; merkt sich, ob sie freigegeben wurde.</summary>
    public sealed class FakeDirWatcher(string dir) : IDirWatcher
    {
        public string Dir { get; } = dir;
        public bool Disposed { get; private set; }
        public event Action<IReadOnlyList<DirChange>>? Changed;
        public void Raise(params DirChange[] changes) => Changed?.Invoke(changes);
        public void Dispose() => Disposed = true;
    }

    public sealed class FakeShell : IShell
    {
        public List<FakeDirWatcher> Watchers { get; } = new();
        public FakeDirWatcher? Last => Watchers.Count == 0 ? null : Watchers[^1];
        public FakeDirWatcher[] For(string dir) => Watchers.Where(w => w.Dir == dir).ToArray();

        public System.Collections.Concurrent.ConcurrentBag<int> WatchThreads { get; } = new();
        public ManualResetEventSlim? WatchGate { get; set; }

        public IDirWatcher Watch(string dir)
        {
            WatchThreads.Add(Environment.CurrentManagedThreadId);
            WatchGate?.Wait();
            var w = new FakeDirWatcher(dir);
            lock (Watchers) Watchers.Add(w);
            return w;
        }

        readonly List<FakeDirWatcher> _treeWatchers = new();

        /// <summary>Überwachungen samt Unterordnern (<see cref="WatchTree"/>), in der Reihenfolge des Anlegens.</summary>
        public FakeDirWatcher[] TreeWatchers { get { lock (_treeWatchers) return _treeWatchers.ToArray(); } }

        public IDirWatcher WatchTree(string dir)
        {
            WatchThreads.Add(Environment.CurrentManagedThreadId);
            var w = new FakeDirWatcher(dir);
            lock (_treeWatchers) _treeWatchers.Add(w);
            return w;
        }

        public bool CanRecycle(string path) => false;
        public IReadOnlyList<RecycleFailure> Recycle(IReadOnlyList<string> paths) => throw new NotSupportedException();
        public RecycleFailure? RestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc) => throw new NotSupportedException();
        public bool CanRestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc) => false;
        /// <summary>Mit dem Standardprogramm geöffnete Pfade.</summary>
        public List<string> Opened { get; } = new();
        /// <summary>Gesetzt: das Öffnen wartet darauf (höchstens 5 s) – wie ShellExecute bei einer Datei auf einem hängenden Netzlaufwerk.</summary>
        public ManualResetEventSlim? OpenGate { get; set; }
        /// <summary>Gesetzt: das Öffnen scheitert mit diesem Fehler (nach dem Warten).</summary>
        public Exception? OpenThrows { get; set; }

        public void OpenWithDefault(string path)
        {
            OpenGate?.Wait(TimeSpan.FromSeconds(5));
            if (OpenThrows != null) throw OpenThrows;
            lock (Opened) Opened.Add(path);
        }
        public bool EditWithDefault(string path) => throw new NotSupportedException();
        public void OpenWith(string program, string arguments, string path, string workingDir) => throw new NotSupportedException();
        public void RunInTerminal(string? command, string workingDir) => throw new NotSupportedException();
        /// <summary>Nur die Liste des Kerns (kein System, das mehr Typen kennt).</summary>
        public bool IsDangerousType(string path) => ViewCommands.IsActiveType(path);
        public byte[]? IconPng(string path, bool isDir, int size) => null;
        public IReadOnlyList<string> WhoLocks(string path) => Array.Empty<string>();
    }

    public sealed class FakePlatform(FakeFileSystem fs, FakeShell? shell = null) : IPlatform
    {
        readonly FakeShell _shell = shell ?? new FakeShell();
        public FakeFileSystem Files { get; } = fs;
        public FakeShell FakeShellImpl => _shell;
        public IFileSystem Fs => Files;
        public IShell Shell => _shell;
        public ISecretStore Secrets { get; } = new MemorySecretStore();
        public IProcessLauncher Processes { get; } = new NoProcessLauncher();
        public ISystemIntegration Integration { get; } = new MemorySystemIntegration();
        public IEverything? Everything => null;
        public IVolumeWatcher Volumes => NullVolumeWatcher.Instance;
    }

    /// <summary>
    /// Autostart nur im Speicher, Pfade unverändert, keine Konsole (Tests berühren nie die Registry). <see cref="ValueOf"/>: der gespeicherte
    /// Befehl eines Eintrags; <see cref="Writes"/>: wie oft <see cref="SetAutostart"/> gerufen wurde.
    /// </summary>
    public sealed class MemorySystemIntegration : ISystemIntegration
    {
        readonly Dictionary<string, string> _autostart = new(StringComparer.Ordinal);
        int _writes;
        public string ToUncPath(string path) => path;
        public bool GetAutostart(string entryName) { lock (_autostart) return _autostart.ContainsKey(entryName); }
        public void SetAutostart(string entryName, string? commandLine)
        {
            lock (_autostart)
            {
                _writes++;
                if (commandLine == null) _autostart.Remove(entryName); else _autostart[entryName] = commandLine;
            }
        }
        public string? ValueOf(string entryName) { lock (_autostart) return _autostart.GetValueOrDefault(entryName); }
        public int Writes { get { lock (_autostart) return _writes; } }
        public void AttachParentConsole() { }

        /// <summary>Gestartete Programme mit Argumenten (es startet nichts).</summary>
        public List<(string Program, IReadOnlyList<string> Arguments)> Started { get; } = new();
        public void StartProgram(string program, IReadOnlyList<string> arguments) { lock (Started) Started.Add((program, arguments.ToList())); }
    }

    /// <summary>Kerntests starten keine Hilfsprogramme.</summary>
    public sealed class NoProcessLauncher : IProcessLauncher
    {
        public ILimitedProcess Start(string program, IReadOnlyList<string> arguments, ProcessLimits limits)
            => throw new NotSupportedException("Kerntests starten keine Hilfsprogramme.");

        public string CreateWorkDir() => throw new NotSupportedException("Kerntests legen keine Arbeitsordner für Hilfsprogramme an.");
    }

    /// <summary>Geschützte Werte nur im Speicher (Tests schreiben nie eine secrets.dat).</summary>
    public sealed class MemorySecretStore : ISecretStore
    {
        readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

        public string? Get(string name)
        {
            lock (_values) return _values.TryGetValue(name, out string? v) ? v : null;
        }

        public void Set(string name, string? value)
        {
            lock (_values)
            {
                if (value == null) _values.Remove(name);
                else _values[name] = value;
            }
        }
    }

    /// <summary>Dispatcher, der Aktionen sammelt und erst beim Aufruf von <see cref="Pump"/> ausführt (wie eine Oberfläche, die gerade beschäftigt ist).</summary>
    public sealed class ManualDispatcher
    {
        readonly Queue<Action> _q = new();
        public void Post(Action a) { lock (_q) _q.Enqueue(a); }
        public int Pending { get { lock (_q) return _q.Count; } }

        public int Pump()
        {
            int n = 0;
            while (true)
            {
                Action a;
                lock (_q) { if (_q.Count == 0) return n; a = _q.Dequeue(); }
                a();
                n++;
            }
        }

        /// <summary>Pumpt, bis die Aufgabe fertig ist.</summary>
        public void PumpUntil(System.Threading.Tasks.Task t, int timeoutMs = 10000)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!t.IsCompleted)
            {
                Pump();
                if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("Aufgabe wurde nicht fertig");
                Thread.Sleep(1);
            }
        }
    }

    /// <summary>Dispatcher mit eigenem Thread; Lesen von Ansicht und Zustand geschieht über <see cref="Invoke{T}"/>.</summary>
    public sealed class ThreadDispatcher : IDisposable
    {
        readonly System.Collections.Concurrent.BlockingCollection<Action> _q = new();
        readonly Thread _thread;

        public ThreadDispatcher()
        {
            _thread = new Thread(() => { foreach (var a in _q.GetConsumingEnumerable()) a(); }) { IsBackground = true, Name = "TestDispatcher" };
            _thread.Start();
        }

        public int ThreadId => _thread.ManagedThreadId;

        public void Post(Action a) => _q.Add(a);

        public T Invoke<T>(Func<T> f)
        {
            T r = default!;
            using var done = new ManualResetEventSlim();
            Exception? ex = null;
            _q.Add(() => { try { r = f(); } catch (Exception e) { ex = e; } finally { done.Set(); } });
            done.Wait();
            if (ex != null) throw ex;
            return r;
        }

        public void Dispose() => _q.CompleteAdding();
    }
}
