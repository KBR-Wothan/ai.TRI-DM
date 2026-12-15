using System;
using System.Collections.Generic;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Shell für Lösch- und Befehlstests: reicht an eine echte Shell durch, aber Papierkorb-Fähigkeit, Papierkorb und Zurückholen lassen
    /// sich festlegen, der Papierkorb wird aufgezeichnet (so landet in Tests nichts im echten Papierkorb); Terminal und Standardprogramm
    /// werden nur aufgezeichnet, nie gestartet – ebenso Bearbeiten und externe Programme.
    /// </summary>
    public sealed class StubShell(IShell inner) : IShell
    {
        readonly object _lock = new();
        readonly List<string[]> _recycleCalls = new();

        /// <summary>Hat der Ort einen Papierkorb? Standard: ja.</summary>
        public Func<string, bool> CanRecycleFunc { get; set; } = _ => true;

        /// <summary>Ersatz für den Papierkorb; Standard: an die echte Shell durchreichen.</summary>
        public Func<IReadOnlyList<string>, IReadOnlyList<RecycleFailure>>? RecycleFunc { get; set; }

        public List<(string? Command, string WorkingDir)> Terminals { get; } = new();
        /// <summary>Die Optionen je Aufruf in <see cref="Terminals"/> (über die Fassung ohne Optionen: <see cref="TerminalOptions.Default"/>).</summary>
        public List<TerminalOptions> TerminalOptionsSeen { get; } = new();
        public bool CanRunAsAdmin => true;
        public Exception? TerminalThrows { get; set; }

        /// <summary>Alle Aufrufe von <see cref="Recycle"/> mit ihren Pfaden.</summary>
        public IReadOnlyList<string[]> RecycleCalls { get { lock (_lock) return _recycleCalls.ToArray(); } }

        public bool CanRecycle(string path) => CanRecycleFunc(path);

        public IReadOnlyList<RecycleFailure> Recycle(IReadOnlyList<string> paths)
        {
            lock (_lock) _recycleCalls.Add(new List<string>(paths).ToArray());
            return RecycleFunc != null ? RecycleFunc(paths) : inner.Recycle(paths);
        }

        /// <summary>Ersatz für das Zurückholen aus dem Papierkorb; Standard: an die echte Shell durchreichen.</summary>
        public Func<string, DateTime, RecycleFailure?>? RestoreFunc { get; set; }

        /// <summary>Ersatz für die Prüfung, ob sich etwas zurückholen ließe; Standard: an die echte Shell durchreichen.</summary>
        public Func<string, DateTime, bool>? CanRestoreFunc { get; set; }

        public RecycleFailure? RestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc)
            => RestoreFunc != null ? RestoreFunc(originalPath, recycledAfterUtc) : inner.RestoreFromRecycleBin(originalPath, recycledAfterUtc);

        public bool CanRestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc)
            => CanRestoreFunc != null ? CanRestoreFunc(originalPath, recycledAfterUtc) : inner.CanRestoreFromRecycleBin(originalPath, recycledAfterUtc);

        /// <summary>Mit dem Standardprogramm „geöffnete“ Pfade (nur aufgezeichnet, es startet nichts).</summary>
        public List<string> Opened { get; } = new();

        /// <summary>Gesetzt: das Öffnen wartet darauf (höchstens 5 s) – wie ShellExecute bei einer Datei auf einem hängenden Netzlaufwerk.</summary>
        public System.Threading.ManualResetEventSlim? OpenGate { get; set; }
        /// <summary>Gesetzt: das Öffnen scheitert mit diesem Fehler (nach dem Warten).</summary>
        public Exception? OpenThrows { get; set; }

        public void OpenWithDefault(string path)
        {
            OpenGate?.Wait(TimeSpan.FromSeconds(5));
            if (OpenThrows != null) throw OpenThrows;
            lock (_lock) Opened.Add(path);
        }

        /// <summary>Zum Bearbeiten „geöffnete“ Pfade (nur aufgezeichnet, es startet nichts).</summary>
        public List<string> Edited { get; } = new();

        /// <summary>Aufrufe externer Programme (nur aufgezeichnet, es startet nichts).</summary>
        public List<(string Program, string Arguments, string Path, string WorkingDir)> OpenWithCalls { get; } = new();

        /// <summary>Gesetzt: Bearbeiten und externe Programme scheitern mit diesem Fehler (Programm fehlt o. Ä.).</summary>
        public Exception? StartThrows { get; set; }

        /// <summary>Kennt der Typ der Datei „Bearbeiten“? Standard: ja. Nein: <see cref="EditWithDefault"/> startet nichts und liefert false.</summary>
        public Func<string, bool> HasEditVerb { get; set; } = _ => true;

        public bool EditWithDefault(string path)
        {
            if (StartThrows != null) throw StartThrows;
            if (!HasEditVerb(path)) return false;
            lock (_lock) Edited.Add(path);
            return true;
        }

        public void OpenWith(string program, string arguments, string path, string workingDir)
        {
            if (StartThrows != null) throw StartThrows;
            lock (_lock) OpenWithCalls.Add((program, arguments, path, workingDir));
        }

        public void RunInTerminal(string? command, string workingDir) => RunInTerminal(command, workingDir, TerminalOptions.Default);

        public void RunInTerminal(string? command, string workingDir, TerminalOptions options)
        {
            if (TerminalThrows != null) throw TerminalThrows;
            Terminals.Add((command, workingDir));
            TerminalOptionsSeen.Add(options);
        }

        /// <summary>Ersatz für die Frage nach gefährlichen Typen; Standard: an die echte Shell durchreichen (Liste des Kerns und des Systems).</summary>
        public Func<string, bool>? IsDangerous { get; set; }

        /// <summary>Pfade, für die nach einem gefährlichen Typ gefragt wurde.</summary>
        public List<string> DangerousAsked { get; } = new();

        public bool IsDangerousType(string path)
        {
            lock (_lock) DangerousAsked.Add(path);
            return IsDangerous != null ? IsDangerous(path) : inner.IsDangerousType(path);
        }

        public byte[]? IconPng(string path, bool isDir, int size) => inner.IconPng(path, isDir, size);
        public IReadOnlyList<string> WhoLocks(string path) => inner.WhoLocks(path);
        public IDirWatcher Watch(string dir) => inner.Watch(dir);
        public IDirWatcher WatchTree(string dir) => inner.WatchTree(dir);
    }
}
