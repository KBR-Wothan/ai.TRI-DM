using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Temp-Ordner für Einträge aus zip-Archiven, die angesehen werden (F3, Schnellansicht) oder selbst ein zip sind (Konzept 5.1): ein
    /// Arbeitsordner wie bei <see cref="WorkDirs"/> (<c>%TEMP%\aitri-…</c>), angelegt beim ersten Entpacken. Jeder Eintrag liegt in einem
    /// eigenen Unterordner unter seinem Namen (der Betrachter erkennt die Art an der Endung). <see cref="Release"/> löscht ihn, wenn der
    /// Betrachter geschlossen ist; <see cref="Dispose"/> (Beenden) den ganzen Ordner. Was beim Beenden liegen bleibt (Absturz), räumt
    /// <see cref="WorkDirs.RemoveStale"/> nach einem Tag ab. Entpackt wird nur im Hintergrund; Aufrufe von jedem Thread.
    /// </summary>
    public sealed class ZipTemp : IDisposable
    {
        /// <summary>Größer als das wird ein inneres zip nicht geöffnet („erst entpacken“).</summary>
        public const long MaxNested = 512L * 1024 * 1024;

        /// <summary>Größer als das zeigt die Schnellansicht einen Eintrag nicht.</summary>
        public const long MaxQuickView = 64L * 1024 * 1024;

        readonly object _gate = new();
        readonly string _root;
        readonly HashSet<string> _files = new(StringComparer.Ordinal);
        readonly Dictionary<string, int> _holds = new(StringComparer.Ordinal);   // Datei → offene Halter (Hold)
        readonly HashSet<string> _releaseLater = new(StringComparer.Ordinal);    // freigegeben, aber noch gehalten
        string? _dir;
        int _next;
        bool _disposed;
        int _active;    // laufende Entpackvorgänge (unter _gate)

        /// <param name="root">Wo der Arbeitsordner entsteht; Vorgabe: der Temp-Ordner des Benutzers.</param>
        /// <param name="nestedLimit">Grenze für innere zips (Tests: klein).</param>
        /// <param name="quickViewLimit">Grenze der Schnellansicht (Tests: klein).</param>
        public ZipTemp(string? root = null, long nestedLimit = MaxNested, long quickViewLimit = MaxQuickView)
        {
            _root = root ?? Path.GetTempPath();
            NestedLimit = nestedLimit;
            QuickViewLimit = quickViewLimit;
        }

        public long NestedLimit { get; }
        public long QuickViewLimit { get; }

        /// <summary>Nur für Tests: wie viele Entpackvorgänge gerade als laufend gezählt sind.</summary>
        internal int ActiveForTest
        {
            get { lock (_gate) return _active; }
        }

        /// <summary>Der Arbeitsordner; null, solange nichts entpackt wurde.</summary>
        public string? Folder
        {
            get { lock (_gate) return _dir; }
        }

        /// <summary>
        /// Entpackt die Datei <paramref name="node"/> des Archivs von <paramref name="src"/> in einen eigenen Unterordner und liefert ihren Pfad
        /// (im Hintergrund, abbrechbar; eine halbe Datei bleibt nicht liegen). Geschrieben wird höchstens die angegebene Größe des Eintrags: liefert
        /// er mehr (ein präpariertes Archiv), bricht das Entpacken ab. Abgelehnt mit <see cref="FsException"/> und Grund: verschlüsselt („…
        /// verschlüsselt – mit einem anderen Programm entpacken“), größer als <paramref name="limit"/> (innere zips, Schnellansicht), eine
        /// „zip-Bombe“ (<see cref="ZipSafety.IsBomb"/>), nicht lesbar oder beschädigt.
        /// </summary>
        public Task<string> ExtractAsync(ZipSource src, ZipNode node, CancellationToken ct, long? limit = null)
        {
            ArgumentNullException.ThrowIfNull(src);
            ArgumentNullException.ThrowIfNull(node);
            if (node.IsDir || node.Index is not int index) throw new ArgumentException(L.T("Ordner lassen sich nicht einzeln entpacken."), nameof(node));
            string shown = src.PathOf(node);
            if (node.Encrypted) return Task.FromException<string>(EncryptedError(node.Name, shown));
            if (limit is long max && node.Size > max)
                return Task.FromException<string>(new FsException(FsError.Other, shown,
                    L.F("{0} ist größer als {1} – erst entpacken.", node.Name, Format.Size(max, CultureInfo.CurrentCulture))));
            if (ZipSafety.IsBomb(node.Size, node.PackedSize))
                return Task.FromException<string>(new FsException(FsError.Other, shown,
                    L.F("{0} entpackt sich auf {1} – mehr als das Hundertfache; nicht entpackt.", node.Name, Format.Size(node.Size, CultureInfo.CurrentCulture))));
            return Task.Run(() => Extract(src, node, index, shown, ct), ct);
        }

        /// <summary>„{Name}: verschlüsselt – mit einem anderen Programm entpacken“.</summary>
        public static FsException EncryptedError(string name, string path)
            => new(FsError.Other, path, L.F("{0}: verschlüsselt – mit einem anderen Programm entpacken", name));

        string Extract(ZipSource src, ZipNode node, int index, string shown, CancellationToken ct)
        {
            string root, dir, target;
            lock (_gate)
            {
                // Ordner nur anlegen, solange nicht aufgeräumt ist (unter der Sperre: Dispose sieht danach dieses Entpacken als laufend)
                ObjectDisposedException.ThrowIf(_disposed, this);
                try
                {
                    if (_dir == null)
                    {
                        // liegengebliebene Arbeitsordner (Beenden, ohne zu warten; Absturz) nach einem Tag wegräumen
                        WorkDirs.RemoveStale(_root, DateTime.UtcNow);
                        string d = Path.Combine(_root, WorkDirs.NewName());
                        Directory.CreateDirectory(d);
                        _dir = d;
                    }
                    root = _dir;
                    dir = Path.Combine(root, (++_next).ToString(CultureInfo.InvariantCulture));
                    Directory.CreateDirectory(dir);
                }
                catch (Exception e) when ((e is IOException or UnauthorizedAccessException or NotSupportedException) && e is not FsException)
                {
                    // Temp voll, kein Zugriff, eine Datei trägt den Namen des Unterordners: die übliche Meldung; noch nichts gezählt (_active)
                    throw new FsException(FsError.Other, shown, L.F("{0} lässt sich nicht entpacken: {1}", node.Name, e.Message));
                }
                target = Path.Combine(dir, ZipSafety.SafeName(node.Name, src.Fs));
                _files.Add(target);
                _active++;
            }
            bool done = false;
            try
            {
                using (ZipArchive zip = ZipIo.OpenRead(src.Fs.OpenRead(src.ZipFile)))
                {
                    if (index >= zip.Entries.Count) throw new InvalidDataException(L.T("Das Archiv ist beschädigt oder kein zip-Archiv"));
                    // höchstens die angegebene Größe, am Ende Länge und Prüfsumme geprüft – sonst wird nichts gezeigt (ZipIo.OpenEntry)
                    using Stream input = ZipIo.OpenEntry(zip.Entries[index], node.Size, node.Name, shown);
                    ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);   // inzwischen beendet: nichts mehr anlegen
                    using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    byte[] buffer = new byte[81920];
                    int n;
                    while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);
                        output.Write(buffer, 0, n);
                    }
                }
                if (node.ModifiedUtc > DateTime.UnixEpoch) File.SetLastWriteTimeUtc(target, node.ModifiedUtc);
                done = true;
                return target;
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException
                && e is not FsException)
            {
                throw new FsException(FsError.Other, shown, L.F("{0} lässt sich nicht entpacken: {1}", node.Name, e.Message));
            }
            finally
            {
                if (!done) Remove(target);
                bool cleanup;
                lock (_gate)
                {
                    _active--;
                    cleanup = _disposed && _active == 0;
                }
                // inzwischen aufgeräumt (Beenden): was dieses Entpacken noch anlegte, geht mit
                if (cleanup) WorkDirs.Delete(root);
            }
        }

        /// <summary>
        /// Der Betrachter ist geschlossen: die entpackte Datei (und ihr Unterordner) wird gelöscht. Lässt sie sich noch nicht löschen (noch
        /// geöffnet), bleibt sie bis <see cref="Dispose"/>. Hält sie noch jemand (<see cref="Hold"/>, z. B. ein Auftrag, der aus einem inneren zip
        /// entpackt), wird sie erst gelöscht, wenn der letzte Halter sie loslässt. Unbekannte Pfade: nichts. Greift aufs Dateisystem zu – nicht vom
        /// UI-Thread.
        /// </summary>
        public void Release(string file)
        {
            lock (_gate)
            {
                if (_disposed || !_files.Contains(file)) return;
                if (_holds.ContainsKey(file))
                {
                    _releaseLater.Add(file);
                    return;
                }
            }
            Remove(file);
        }

        /// <summary>
        /// Hält die entpackte Datei <paramref name="file"/>, bis das Ergebnis freigegeben wird: ein <see cref="Release"/> in der Zwischenzeit
        /// (der Nutzer verlässt das innere zip) löscht sie erst danach. Null, wenn es die Datei nicht (mehr) gibt. Ohne Dateizugriff; das
        /// Freigeben des Halters kann löschen – nicht vom UI-Thread.
        /// </summary>
        public IDisposable? Hold(string file)
        {
            lock (_gate)
            {
                if (_disposed || !_files.Contains(file)) return null;
                _holds[file] = _holds.TryGetValue(file, out int n) ? n + 1 : 1;
            }
            return new Holder(this, file);
        }

        void Unhold(string file)
        {
            bool remove;
            lock (_gate)
            {
                if (!_holds.TryGetValue(file, out int n)) return;
                if (n > 1)
                {
                    _holds[file] = n - 1;
                    return;
                }
                _holds.Remove(file);
                remove = _releaseLater.Remove(file) && !_disposed;
            }
            if (remove) Remove(file);
        }

        sealed class Holder(ZipTemp temp, string file) : IDisposable
        {
            int _done;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _done, 1) == 0) temp.Unhold(file);
            }
        }

        /// <summary>Löscht die Datei samt Unterordner; gelingt es, ist sie vergessen.</summary>
        void Remove(string file)
        {
            try
            {
                if (File.Exists(file)) File.Delete(file);
                if (Path.GetDirectoryName(file) is { } dir && Directory.Exists(dir)) Directory.Delete(dir, recursive: false);
                lock (_gate) _files.Remove(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // noch offen: beim Beenden
        }

        /// <summary>Gibt es die entpackte Datei noch (nicht freigegeben)?</summary>
        public bool Holds(string file)
        {
            lock (_gate) return _files.Contains(file);
        }

        /// <summary>
        /// Löscht den ganzen Arbeitsordner (beim Beenden; greift aufs Dateisystem zu – nicht vom UI-Thread); danach entpackt diese Instanz nichts
        /// mehr. Läuft gerade ein Entpacken, bricht es ab und räumt nach seinem Ende auf – es legt nichts mehr an.
        /// </summary>
        public void Dispose()
        {
            string? dir;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                dir = _dir;
                _files.Clear();
                _holds.Clear();
                _releaseLater.Clear();
            }
            if (dir != null) WorkDirs.Delete(dir);
        }
    }
}
