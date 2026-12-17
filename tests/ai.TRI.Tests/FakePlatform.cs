using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using Aitri.Platform.Windows;
using Avalonia.Threading;

namespace Aitri.Tests
{
    /// <summary>
    /// Die Windows-Plattform mit Ersatzstellen: <see cref="IFileSystem.Drives"/> liefert <see cref="DriveList"/> (und wartet auf
    /// <see cref="DrivesGate"/>, wie ein getrenntes Netzlaufwerk), <see cref="IShell.RunInTerminal"/> merkt sich nur den Aufruf – Tests
    /// öffnen nie ein echtes Fenster (Eigenschaften und Windows-Menü: nur aufgezeichnet, <see cref="SystemMenuCalls"/>). <see cref="IShell.Recycle"/> merkt sich nur die Pfade (nichts landet im echten Papierkorb);
    /// <see cref="CanRecycleResult"/> und <see cref="WhoLocksResult"/> ersetzen, wenn gesetzt, die Antworten des Systems. Zurückholen
    /// aus dem Papierkorb gibt es hier nicht; externe Programme und Bearbeiten werden nur aufgezeichnet (<see cref="OpenWithCalls"/>,
    /// <see cref="Edited"/>); geschützte Werte liegen nur im Speicher.
    /// </summary>
    [SupportedOSPlatform("windows")]
    sealed class FakePlatform : IPlatform, IDisposable
    {
        public FakePlatform()
        {
            Fs = new DrivesFs(new WinFileSystem(), this);
            Shell = new RecordingShell(new WinShell(), this);
        }

        /// <summary>
        /// Der UI-Thread des Tests, beim Anlegen festgehalten. Die Prüfungen „auf dem UI-Thread?“ laufen auf Hintergrundthreads, auch noch
        /// kurz nach dem Ende eines Tests (Laden, Überwachung); Dispatcher.UIThread legte dort – zwischen zwei Tests gibt es keinen – einen neuen
        /// Dispatcher auf dem Hintergrundthread an, und das Anlegen der kopflosen Anwendung des nächsten Tests scheiterte („different thread
        /// owns it“).
        /// </summary>
        internal Dispatcher Ui { get; } = Dispatcher.UIThread;

        public IFileSystem Fs { get; }
        public IShell Shell { get; }
        public ISecretStore Secrets => Memory;
        public IProcessLauncher Processes { get; } = new WinProcessLauncher();
        public ISystemIntegration Integration { get; } = new MemorySystemIntegration();
        public IEverything? Everything => null;
        public IVolumeWatcher Volumes => NullVolumeWatcher.Instance;

        /// <summary>So oft wurde die Plattform beendet (M7: beim Beenden der Laufzeit).</summary>
        public int DisposeCount { get; private set; }
        public void Dispose() => DisposeCount++;

        /// <summary>Die geschützten Werte (nur im Speicher).</summary>
        public MemorySecretStore Memory { get; } = new();

        public IReadOnlyList<DriveEntry> DriveList { get; set; } = Array.Empty<DriveEntry>();

        /// <summary>Gesetzt: Drives() wartet darauf (höchstens 10 s, damit ein Fehler den Test nicht endlos aufhält).</summary>
        public ManualResetEventSlim? DrivesGate { get; set; }

        /// <summary>Wurde Drives() je auf dem UI-Thread gerufen?</summary>
        public bool DrivesOnUiThread { get; private set; }

        public ConcurrentQueue<(string? Command, string Dir)> TerminalRuns { get; } = new();
        /// <summary>Die Optionen je Aufruf in <see cref="TerminalRuns"/>.</summary>
        public ConcurrentQueue<TerminalOptions> TerminalOptionsSeen { get; } = new();
        /// <summary>Lässt sich das Terminal als Administrator öffnen (Windows)? Standard: nein.</summary>
        public bool TerminalAdmin { get; set; }

        /// <summary>Angeforderte Eigenschaftenfenster (Pfade; es öffnet sich nichts).</summary>
        public ConcurrentQueue<string[]> PropertiesCalls { get; } = new();

        /// <summary>Angeforderte Windows-Menüs: Pfade, Besitzerfenster, Bildschirmstelle (es öffnet sich nichts).</summary>
        public ConcurrentQueue<(string[] Paths, nint Owner, int X, int Y, SystemMenuOptions Options)> SystemMenuCalls { get; } = new();

        /// <summary>Antwort der Ersatz-Shell auf ein Windows-Menü.</summary>
        public SystemMenuResult SystemMenuAnswer { get; set; } = SystemMenuResult.Dismissed;

        /// <summary>Pfade, die in den Papierkorb sollten (sie bleiben liegen, außer mit <see cref="BinDir"/>).</summary>
        public ConcurrentQueue<string> Recycled { get; } = new();

        /// <summary>
        /// Gesetzt: ein Ersatz-Papierkorb in diesem Ordner – „in den Papierkorb“ verschiebt dorthin, Zurückholen bringt das Element an seinen
        /// Originalpfad zurück (nie überschreibend). Ohne: Recycle lässt alles liegen, Zurückholen gibt es nicht.
        /// </summary>
        public string? BinDir { get; set; }

        readonly List<(string Original, string Stored)> _bin = new();
        int _binNext;

        internal void BinRecycle(string path)
        {
            lock (_bin)
            {
                Directory.CreateDirectory(BinDir!);
                string stored = Path.Combine(BinDir!, (_binNext++).ToString(System.Globalization.CultureInfo.InvariantCulture));
                if (File.Exists(path)) File.Move(path, stored);
                else if (Directory.Exists(path)) Directory.Move(path, stored);
                else return;
                _bin.Add((path, stored));
            }
        }

        internal RecycleFailure? BinRestore(string original)
        {
            lock (_bin)
            {
                int i = _bin.FindIndex(x => string.Equals(x.Original, original, StringComparison.OrdinalIgnoreCase));
                if (i < 0) return new RecycleFailure(original, FsError.NotFound, "nicht im Papierkorb");
                if (File.Exists(original) || Directory.Exists(original)) return new RecycleFailure(original, FsError.AlreadyExists, "belegt");
                Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                string stored = _bin[i].Stored;
                if (File.Exists(stored)) File.Move(stored, original);
                else Directory.Move(stored, original);
                _bin.RemoveAt(i);
                return null;
            }
        }

        internal bool BinHas(string original)
        {
            lock (_bin) return _bin.Exists(x => string.Equals(x.Original, original, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Gesetzt: Antwort von CanRecycle für jeden Pfad.</summary>
        public bool? CanRecycleResult { get; set; }

        /// <summary>Gesetzt: Programme, die angeblich jede Datei sperren.</summary>
        public IReadOnlyList<string>? WhoLocksResult { get; set; }

        /// <summary>Gesetzt: freier Platz jedes Ordners in Byte.</summary>
        public long? FreeSpaceResult { get; set; }

        /// <summary>Aufrufe externer Programme (es startet nichts).</summary>
        public ConcurrentQueue<(string Program, string Arguments, string Path, string WorkingDir)> OpenWithCalls { get; } = new();

        /// <summary>Mit dem Standardprogramm „geöffnete“ Pfade und Adressen (es startet nichts).</summary>
        public ConcurrentQueue<string> OpenDefaultCalls { get; } = new();

        /// <summary>Zum Bearbeiten „geöffnete“ Pfade (es startet nichts).</summary>
        public ConcurrentQueue<string> Edited { get; } = new();

        /// <summary>Pfade, für die „Eigenschaften“ bzw. „Öffnen mit“ des Systems gezeigt worden wäre.</summary>
        public ConcurrentQueue<string> PropertiesShown { get; } = new();
        public ConcurrentQueue<string> OpenWithShown { get; } = new();

        /// <summary>Aufrufe von Enumerate, Stat und OpenRead auf dem UI-Thread ("Methode Pfad"); das Dateisystem gehört nie dorthin.</summary>
        public ConcurrentQueue<string> FsUiThreadCalls { get; } = new();

        void NoteUiThread(string method, string path)
        {
            if (Ui.CheckAccess()) FsUiThreadCalls.Enqueue(method + " " + path);
        }

        /// <summary>Wurde je eine Datei auf dem UI-Thread zum Lesen geöffnet?</summary>
        public bool ReadOnUiThread { get; private set; }

        /// <summary>Gesetzt: OpenRead wartet darauf (höchstens 10 s), wie eine Datei auf einem hängenden Netzlaufwerk.</summary>
        public ManualResetEventSlim? OpenGate { get; set; }

        /// <summary>Gesetzt: Pfade, für die Enumerate und Stat sofort „Netzwerkpfad nicht erreichbar“ melden (statt am echten Netz zu warten).</summary>
        public Func<string, bool>? Unreachable { get; set; }

        /// <summary>Gesetzt (mit <see cref="EnumerateGate"/>): Enumerate dieser Ordner wartet auf das Gate – abbrechbar über den Token, wie ein langsames Netzlaufwerk.</summary>
        public Func<string, bool>? EnumerateGated { get; set; }

        public ManualResetEventSlim? EnumerateGate { get; set; }

        /// <summary>So oft wurde ein Ordner aufgezählt, für den <see cref="EnumerateGated"/> gilt.</summary>
        public int EnumerateGatedCalls => Volatile.Read(ref _enumerateGatedCalls);

        int _enumerateGatedCalls;

        void ThrowIfUnreachable(string path)
        {
            if (Unreachable?.Invoke(path) == true) throw new FsException(FsError.NetworkUnreachable, path, "Netzwerkpfad nicht erreichbar (Test): " + path);
        }

        /// <summary>Ordner, deren Lesen mit „Zugriff verweigert“ scheitert (Lesefehler im Tab).</summary>
        public HashSet<string> DeniedDirs { get; } = new(StringComparer.OrdinalIgnoreCase);

        sealed class DrivesFs(IFileSystem inner, FakePlatform owner) : IFileSystem
        {
            public IReadOnlyList<DriveEntry> Drives()
            {
                if (owner.Ui.CheckAccess()) owner.DrivesOnUiThread = true;
                owner.DrivesGate?.Wait(10000);
                return owner.DriveList;
            }

            public StringComparer NameComparer => inner.NameComparer;
            public IEnumerable<FileEntry> Enumerate(string dir, CancellationToken ct)
            {
                owner.NoteUiThread("Enumerate", dir);
                owner.ThrowIfUnreachable(dir);
                if (owner.DeniedDirs.Contains(dir)) throw new FsException(FsError.AccessDenied, dir, "Zugriff verweigert");
                if (owner.EnumerateGated?.Invoke(dir) == true)
                {
                    Interlocked.Increment(ref owner._enumerateGatedCalls);
                    owner.EnumerateGate?.Wait(ct);
                }
                return Checked(inner.Enumerate(dir, ct), dir);
            }

            IEnumerable<FileEntry> Checked(IEnumerable<FileEntry> entries, string dir)
            {
                foreach (FileEntry e in entries)
                {
                    owner.NoteUiThread("Enumerate", dir);
                    yield return e;
                }
            }

            public FileEntry? Stat(string path)
            {
                owner.NoteUiThread("Stat", path);
                owner.ThrowIfUnreachable(path);
                return inner.Stat(path);
            }

            public void CreateDirectory(string path) => inner.CreateDirectory(path);
            public void CreateFile(string path) => inner.CreateFile(path);
            public void Rename(string from, string to, bool replace, bool durable = false) => inner.Rename(from, to, replace, durable);
            public bool IsSameFile(string a, string b) => inner.IsSameFile(a, b);
            public void DeleteFile(string path) => inner.DeleteFile(path);
            public void DeleteEmptyDirectory(string path) => inner.DeleteEmptyDirectory(path);
            public Stream OpenRead(string path)
            {
                if (owner.Ui.CheckAccess()) owner.ReadOnUiThread = true;
                owner.NoteUiThread("OpenRead", path);
                owner.OpenGate?.Wait(10000);
                return inner.OpenRead(path);
            }

            public Stream Create(string path, bool overwrite) => inner.Create(path, overwrite);
            public void SetMetadata(string path, DateTime modifiedUtc, DateTime createdUtc, FileAttributes? attributes)
                => inner.SetMetadata(path, modifiedUtc, createdUtc, attributes);
            public long FreeSpace(string dir) => owner.FreeSpaceResult ?? inner.FreeSpace(dir);
            public bool SameVolume(string a, string b) => inner.SameVolume(a, b);
            public bool IsInUse(string path) => inner.IsInUse(path);
            public bool IsNetwork(string path) => inner.IsNetwork(path);
            public string? ValidateName(string name) => inner.ValidateName(name);
        }

        sealed class RecordingShell(IShell inner, FakePlatform owner) : IShell
        {
            public void RunInTerminal(string? command, string workingDir) => RunInTerminal(command, workingDir, TerminalOptions.Default);

            public void RunInTerminal(string? command, string workingDir, TerminalOptions options)
            {
                owner.TerminalOptionsSeen.Enqueue(options);
                owner.TerminalRuns.Enqueue((command, workingDir));
            }

            public bool CanRunAsAdmin => owner.TerminalAdmin;

            // Eigenschaften, „Öffnen mit“ und Windows-Menü wie unter Windows vorhanden, aber nur aufgezeichnet (Eigenschaften je Aufruf und je Pfad)
            public bool CanShowProperties => true;
            public void ShowProperties(IReadOnlyList<string> paths)
            {
                owner.PropertiesCalls.Enqueue(paths.ToArray());
                foreach (string p in paths) owner.PropertiesShown.Enqueue(p);
            }
            public bool HasSystemDialogs => true;
            public void ShowOpenWith(string path) => owner.OpenWithShown.Enqueue(path);
            public bool HasSystemContextMenu => true;
            public System.Threading.Tasks.Task<SystemMenuResult> ShowSystemContextMenuAsync(IReadOnlyList<string> paths, nint ownerWindow, int screenX,
                int screenY, CancellationToken ct)
                => ShowSystemContextMenuAsync(paths, ownerWindow, screenX, screenY, SystemMenuOptions.None, ct);

            public System.Threading.Tasks.Task<SystemMenuResult> ShowSystemContextMenuAsync(IReadOnlyList<string> paths, nint ownerWindow, int screenX,
                int screenY, SystemMenuOptions options, CancellationToken ct)
            {
                owner.SystemMenuCalls.Enqueue((paths.ToArray(), ownerWindow, screenX, screenY, options));
                return System.Threading.Tasks.Task.FromResult(owner.SystemMenuAnswer);
            }

            public bool CanRecycle(string path) => owner.CanRecycleResult ?? inner.CanRecycle(path);

            public IReadOnlyList<RecycleFailure> Recycle(IReadOnlyList<string> paths)
            {
                foreach (string p in paths)
                {
                    owner.Recycled.Enqueue(p);
                    if (owner.BinDir != null) owner.BinRecycle(p);
                }
                return Array.Empty<RecycleFailure>();
            }

            public RecycleFailure? RestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc)
                => owner.BinDir != null ? owner.BinRestore(originalPath) : throw new NotSupportedException("hier landet nichts im echten Papierkorb");
            public bool CanRestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc) => owner.BinDir != null && owner.BinHas(originalPath);

            public void OpenWithDefault(string path) => owner.OpenDefaultCalls.Enqueue(path);      // es startet nichts
            public bool EditWithDefault(string path)
            {
                owner.Edited.Enqueue(path);
                return true;
            }
            public void OpenWith(string program, string arguments, string path, string workingDir) => owner.OpenWithCalls.Enqueue((program, arguments, path, workingDir));
            public bool IsDangerousType(string path) => inner.IsDangerousType(path);
            public byte[]? IconPng(string path, bool isDir, int size) => inner.IconPng(path, isDir, size);
            public IReadOnlyList<string> WhoLocks(string path) => owner.WhoLocksResult ?? inner.WhoLocks(path);
            public IDirWatcher Watch(string dir) => inner.Watch(dir);
            public IDirWatcher WatchTree(string dir) => inner.WatchTree(dir);
        }
    }

    /// <summary>
    /// Geschützte Werte nur im Speicher (Tests schreiben nie eine secrets.dat). Merkt sich, ob je auf dem UI-Thread gelesen oder geschrieben
    /// wurde – die echte Ablage liest und schreibt eine Datei, das gehört nie dorthin.
    /// </summary>
    sealed class MemorySecretStore : ISecretStore
    {
        readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
        readonly Dispatcher _ui = Dispatcher.UIThread;   // beim Anlegen festgehalten (siehe FakePlatform.Ui)

        /// <summary>Wurde Get oder Set je auf dem UI-Thread gerufen?</summary>
        public bool UsedOnUiThread { get; private set; }

        /// <summary>Für die Vorbereitung eines Tests: setzt einen Wert, ohne als Zugriff des Programms zu zählen.</summary>
        public void Seed(string name, string value)
        {
            lock (_values) _values[name] = value;
        }

        /// <summary>Für Prüfungen eines Tests: liest einen Wert, ohne als Zugriff des Programms zu zählen.</summary>
        public string? Peek(string name)
        {
            lock (_values) return _values.TryGetValue(name, out string? v) ? v : null;
        }

        public string? Get(string name)
        {
            if (_ui.CheckAccess()) UsedOnUiThread = true;
            lock (_values) return _values.TryGetValue(name, out string? v) ? v : null;
        }

        public void Set(string name, string? value)
        {
            if (_ui.CheckAccess()) UsedOnUiThread = true;
            lock (_values)
            {
                if (value == null) _values.Remove(name);
                else _values[name] = value;
            }
        }
    }
}

namespace Aitri.Tests
{
    /// <summary>
    /// Autostart nur im Speicher, Pfade unverändert, keine Konsole (Tests berühren nie die Registry); <see cref="ValueOf"/>: der gespeicherte
    /// Befehl eines Eintrags; mit <see cref="Fails"/> scheitern Lesen und Schreiben des Autostarts wie ohne Rechte.
    /// </summary>
    sealed class MemorySystemIntegration : ISystemIntegration
    {
        readonly System.Collections.Generic.Dictionary<string, string> _autostart = new(System.StringComparer.Ordinal);
        readonly Avalonia.Threading.Dispatcher _ui = Avalonia.Threading.Dispatcher.UIThread;   // beim Anlegen festgehalten (siehe FakePlatform.Ui)
        public bool Fails { get; set; }
        /// <summary>Doppelklickzeit des „Systems“ (Umbenennen per Klick wartet so lange).</summary>
        public System.TimeSpan DoubleClickTime { get; set; } = System.TimeSpan.FromMilliseconds(500);

        /// <summary>Verbundene Netzlaufwerke: Laufwerk („X:“) → Freigabe („\\nas\freigabe“); ToUncPath ersetzt das Laufwerk am Anfang eines Pfads.</summary>
        public System.Collections.Concurrent.ConcurrentDictionary<string, string> UncMap { get; } = new(System.StringComparer.OrdinalIgnoreCase);

        /// <summary>Wurde ToUncPath je auf dem UI-Thread gerufen (die Plattform fragt dafür das System)?</summary>
        public bool UncOnUiThread { get; private set; }

        public string ToUncPath(string path)
        {
            if (_ui.CheckAccess()) UncOnUiThread = true;
            if (path.Length >= 2 && UncMap.TryGetValue(path.Substring(0, 2), out string? unc)) return unc + path.Substring(2);
            return path;
        }
        public bool GetAutostart(string entryName)
        {
            if (Fails) throw new FsException(FsError.AccessDenied, "Run", "Zugriff verweigert (Test)");
            lock (_autostart) return _autostart.ContainsKey(entryName);
        }
        public void SetAutostart(string entryName, string? commandLine)
        {
            if (Fails) throw new FsException(FsError.AccessDenied, "Run", "Zugriff verweigert (Test)");
            lock (_autostart) { if (commandLine == null) _autostart.Remove(entryName); else _autostart[entryName] = commandLine; }
        }
        public string? ValueOf(string entryName) { lock (_autostart) return _autostart.GetValueOrDefault(entryName); }
        public void AttachParentConsole() { }

        /// <summary>Gestartete Programme mit Argumenten (es startet nichts).</summary>
        public System.Collections.Concurrent.ConcurrentQueue<(string Program, string[] Arguments)> Started { get; } = new();
        public void StartProgram(string program, System.Collections.Generic.IReadOnlyList<string> arguments)
            => Started.Enqueue((program, System.Linq.Enumerable.ToArray(arguments)));
    }
}
