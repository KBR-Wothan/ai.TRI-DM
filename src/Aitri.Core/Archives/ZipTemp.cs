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
        /// (im Hintergrund, abbrechbar; eine halbe Datei bleibt nicht liegen). Verschlüsselt: <see cref="FsException"/> „… verschlüsselt – mit
        /// einem anderen Programm entpacken“; nicht lesbar oder beschädigt: <see cref="FsException"/> mit dem Grund.
        /// </summary>
        public Task<string> ExtractAsync(ZipSource src, ZipNode node, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(src);
            ArgumentNullException.ThrowIfNull(node);
            if (node.IsDir || node.Index is not int index) throw new ArgumentException(L.T("Ordner lassen sich nicht einzeln entpacken."), nameof(node));
            string shown = src.PathOf(node);
            if (node.Encrypted) return Task.FromException<string>(EncryptedError(node.Name, shown));
            return Task.Run(() => Extract(src, node, index, shown, ct), ct);
        }

        /// <summary>„{Name}: verschlüsselt – mit einem anderen Programm entpacken“.</summary>
        public static FsException EncryptedError(string name, string path)
            => new(FsError.Other, path, L.F("{0}: verschlüsselt – mit einem anderen Programm entpacken", name));

        string Extract(ZipSource src, ZipNode node, int index, string shown, CancellationToken ct)
        {
            string dir;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_dir == null)
                {
                    string d = Path.Combine(_root, WorkDirs.NewName());
                    Directory.CreateDirectory(d);
                    _dir = d;
                }
                dir = Path.Combine(_dir, (++_next).ToString(CultureInfo.InvariantCulture));
            }
            string target = Path.Combine(dir, SafeName(node.Name, src.Fs));
            lock (_gate) _files.Add(target);
            bool done = false;
            try
            {
                Directory.CreateDirectory(dir);
                using (Stream s = src.Fs.OpenRead(src.ZipFile))
                using (var zip = new ZipArchive(s, ZipArchiveMode.Read, leaveOpen: false, entryNameEncoding: Cp437))
                {
                    if (index >= zip.Entries.Count) throw new InvalidDataException(L.T("Das Archiv ist beschädigt oder kein zip-Archiv"));
                    using Stream input = zip.Entries[index].Open();
                    using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    byte[] buffer = new byte[81920];
                    int n;
                    while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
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

        /// <summary>Löscht den ganzen Arbeitsordner (beim Beenden); danach entpackt diese Instanz nichts mehr.</summary>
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

        /// <summary>
        /// Der Name im Temp-Ordner: der des Eintrags, wenn das Dateisystem ihn so anlegen kann (<see cref="ZipSafety.Reject"/>), sonst mit „_“
        /// statt der Zeichen, die es nicht nimmt (die Endung bleibt, der Betrachter erkennt die Art daran).
        /// </summary>
        static string SafeName(string name, IFileSystem fs)
        {
            if (ZipSafety.Reject(name, fs) == null) return name;
            var sb = new StringBuilder(name.Length + 1);
            foreach (char ch in name) sb.Append(ch < 0x20 || ch == 0x7F || "<>:\"|?*/\\".IndexOf(ch) >= 0 ? '_' : ch);
            string safe = sb.ToString().TrimEnd('.', ' ');
            safe = "_" + safe;   // reservierte Namen (CON, NUL …) und leere
            return ZipSafety.Reject(safe, fs) == null ? safe : @"eintrag" + Path.GetExtension(safe);
        }
    }
}
