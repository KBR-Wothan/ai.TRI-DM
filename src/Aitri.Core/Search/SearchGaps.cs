using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Warum eine Datei bei einer Inhaltssuche nicht durchsucht wurde (Konzept 5.3, „ehrlich über Lücken“): Scan ohne Textebene, verschlüsselt,
    /// zu groß, Format nicht unterstützt, nicht lesbar, Ort nicht erreichbar, Index noch unvollständig.
    /// </summary>
    public enum GapReason { NoTextLayer, NoTextFound, Protected, TooLarge, Unsupported, Unreadable, Unreachable, IndexIncomplete }

    /// <summary>
    /// Was ein Suchlauf über sich selbst sagt: die Lücken je Grund (Pfade; ein Pfad je Grund einmal), dazu Hinweise zum ganzen Lauf
    /// (<see cref="Problems"/>, übersetzt – z. B. das Leseprogramm ließ sich nicht starten oder der Index fiel mitten im Lauf weg: das Ergebnis gilt
    /// dann nie als vollständig) und ob der Index benutzt wurde. Aus beliebigen Threads; <see cref="Changed"/> kommt aus dem Thread des Laufs.
    /// </summary>
    public sealed class SearchGaps
    {
        readonly object _lock = new();
        readonly Dictionary<GapReason, List<string>> _byReason = [];
        readonly Dictionary<GapReason, HashSet<string>> _seen = [];
        readonly List<string> _problems = [];
        readonly List<string> _everythingMismatch = [];
        int _count;
        bool _usedIndex, _usedEverything;

        readonly StringComparer _names;

        /// <param name="names">Vergleich der Pfade wie im Dateisystem (<see cref="IFileSystem.NameComparer"/>, M4); Vorgabe ordinal.</param>
        public SearchGaps(StringComparer? names = null) => _names = names ?? StringComparer.Ordinal;

        /// <summary>Lücken oder Hinweise haben sich geändert.</summary>
        public event Action? Changed;

        public void Add(GapReason r, string path)
        {
            ArgumentException.ThrowIfNullOrEmpty(path);
            path = FsPath.Normalize(path);
            lock (_lock)
            {
                if (!_seen.TryGetValue(r, out HashSet<string>? seen)) _seen[r] = seen = new HashSet<string>(_names);
                if (!seen.Add(path)) return;
                if (!_byReason.TryGetValue(r, out List<string>? list)) _byReason[r] = list = [];
                list.Add(path);
                _count++;
            }
            Changed?.Invoke();
        }

        /// <summary>So viele Dateien (bzw. Orte) wurden nicht durchsucht.</summary>
        public int Count
        {
            get { lock (_lock) return _count; }
        }

        /// <summary>So viele Lücken hat <paramref name="r"/> (ohne etwas zu kopieren).</summary>
        public int CountOf(GapReason r)
        {
            lock (_lock) return _byReason.TryGetValue(r, out List<string>? list) ? list.Count : 0;
        }

        /// <summary>
        /// Trifft <paramref name="match"/> auf einen Pfad von <paramref name="r"/> zu? Hört beim ersten Treffer auf und kopiert nichts – für Prüfungen
        /// auf dem UI-Thread. <paramref name="match"/> läuft unter der Sperre: kurz, ohne Rückgriff auf diese Lücken.
        /// </summary>
        public bool Any(GapReason r, Func<string, bool> match)
        {
            lock (_lock)
            {
                if (!_byReason.TryGetValue(r, out List<string>? list)) return false;
                foreach (string p in list)
                    if (match(p)) return true;
                return false;
            }
        }

        /// <summary>Die Lücken je Grund (eine Kopie).</summary>
        public IReadOnlyDictionary<GapReason, IReadOnlyList<string>> ByReason
        {
            get
            {
                lock (_lock) return _byReason.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value.ToArray());
            }
        }

        /// <summary>Ein Hinweis zum ganzen Lauf (übersetzt); jeder Text einmal. Mit einem Hinweis gilt das Ergebnis als unvollständig.</summary>
        public void Problem(string reason)
        {
            ArgumentException.ThrowIfNullOrEmpty(reason);
            lock (_lock)
            {
                if (_problems.Contains(reason)) return;
                _problems.Add(reason);
            }
            Changed?.Invoke();
        }

        /// <summary>Hinweise zum ganzen Lauf (eine Kopie).</summary>
        public IReadOnlyList<string> Problems
        {
            get { lock (_lock) return _problems.ToArray(); }
        }

        /// <summary>
        /// Probe (S4-R28 (3)): Everything kannte die oberste Ebene dieses Ortes anders als der Ordner selbst (dort etwas ausgeschlossen, versteckte
        /// Dateien nicht erfasst …) – der Ort wurde deshalb durchlaufen. Kein Hinweis auf ein unvollständiges Ergebnis; jeder Ort einmal.
        /// </summary>
        internal void AddEverythingMismatch(string dir)
        {
            ArgumentException.ThrowIfNullOrEmpty(dir);
            dir = FsPath.Normalize(dir);
            lock (_lock)
            {
                if (_everythingMismatch.Contains(dir, _names)) return;
                _everythingMismatch.Add(dir);
            }
            Changed?.Invoke();
        }

        /// <summary>Orte, an denen Everything wegen einer abweichenden obersten Ebene nicht benutzt wurde (eine Kopie).</summary>
        public IReadOnlyList<string> EverythingMismatch
        {
            get { lock (_lock) return _everythingMismatch.ToArray(); }
        }

        /// <summary>Der Lauf hat (zumindest für einen Ort) den Index benutzt.</summary>
        public bool UsedIndex
        {
            get { lock (_lock) return _usedIndex; }
        }

        internal void SetUsedIndex()
        {
            lock (_lock) _usedIndex = true;
        }

        /// <summary>
        /// S4-R28: Namen kamen (zumindest für einen Ort) von Everything – dort gelten dessen Ausschlüsse (was Everything nicht erfasst, fehlt). Die
        /// Oberfläche sagt das in der Kopfzeile des Suchergebnisses.
        /// </summary>
        public bool UsedEverything
        {
            get { lock (_lock) return _usedEverything; }
        }

        internal void SetUsedEverything()
        {
            lock (_lock) _usedEverything = true;
        }

        /// <summary>Alles vergessen (vor einem neuen Lauf derselben Suche).</summary>
        public void Clear()
        {
            lock (_lock)
            {
                _byReason.Clear();
                _seen.Clear();
                _problems.Clear();
                _everythingMismatch.Clear();
                _count = 0;
                _usedIndex = false;
                _usedEverything = false;
            }
            Changed?.Invoke();
        }
    }
}
