using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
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

        static readonly Encoding Cp437 = CodePagesEncodingProvider.Instance.GetEncoding(437) ?? Encoding.Latin1;

        readonly object _gate = new();
        readonly string _root;
        readonly HashSet<string> _files = new(StringComparer.Ordinal);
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

        /// <summary>Der Inhalt passt nicht zu den Angaben des Eintrags (mehr Daten oder falsche Prüfsumme).</summary>
        static FsException MoreThanDeclared(ZipNode node, string shown)
            => new(FsError.Other, shown, L.F("{0} enthält mehr Daten als angegeben – nicht entpackt.", node.Name));

        /// <summary>CRC-32 (wie im zip), ohne zusätzliches Paket.</summary>
        static class Crc32
        {
            public const uint Start = 0xFFFFFFFF;

            static readonly uint[] Table = Make();

            static uint[] Make()
            {
                var t = new uint[256];
                for (uint i = 0; i < 256; i++)
                {
                    uint c = i;
                    for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                    t[i] = c;
                }
                return t;
            }

            public static uint Append(uint crc, ReadOnlySpan<byte> data)
            {
                foreach (byte b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
                return crc;
            }

            public static uint End(uint crc) => crc ^ 0xFFFFFFFF;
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
                target = Path.Combine(dir, ZipSafety.SafeName(node.Name, src.Fs));
                _files.Add(target);
                _active++;
            }
            bool done = false;
            try
            {
                using (Stream s = src.Fs.OpenRead(src.ZipFile))
                using (var zip = new ZipArchive(s, ZipArchiveMode.Read, leaveOpen: false, entryNameEncoding: Cp437))
                {
                    if (index >= zip.Entries.Count) throw new InvalidDataException(L.T("Das Archiv ist beschädigt oder kein zip-Archiv"));
                    ZipArchiveEntry entry = zip.Entries[index];
                    using Stream input = entry.Open();
                    ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);   // inzwischen beendet: nichts mehr anlegen
                    using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    byte[] buffer = new byte[81920];
                    long written = 0;
                    uint crc = Crc32.Start;
                    int n;
                    while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);
                        written += n;
                        // nie mehr als angegeben: ein Eintrag, der sich kleiner ausgibt, als er entpackt ist, füllt nicht den Datenträger
                        if (written > node.Size) throw MoreThanDeclared(node, shown);
                        crc = Crc32.Append(crc, buffer.AsSpan(0, n));
                        output.Write(buffer, 0, n);
                    }
                    // System.IO.Compression hört bei der angegebenen Größe auf: ist der Inhalt größer (oder sonst verfälscht), stimmt die
                    // Prüfsumme nicht – dann gilt der Eintrag als nicht entpackbar, statt still eine abgeschnittene Datei zu zeigen
                    if (written != node.Size || Crc32.End(crc) != entry.Crc32) throw MoreThanDeclared(node, shown);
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
        /// geöffnet), bleibt sie bis <see cref="Dispose"/>. Unbekannte Pfade: nichts. Greift aufs Dateisystem zu – nicht vom UI-Thread.
        /// </summary>
        public void Release(string file)
        {
            lock (_gate)
            {
                if (_disposed || !_files.Contains(file)) return;
            }
            Remove(file);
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
            }
            if (dir != null) WorkDirs.Delete(dir);
        }
    }
}
