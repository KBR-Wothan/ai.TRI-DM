using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Aitri.Platform.Windows
{
    /// <summary>
    /// Dateisystem unter Windows. Alle Pfade gehen mit \\?\ (bzw. \\?\UNC\) an Win32, damit überlange Pfade und
    /// Namen mit Leerzeichen oder Punkt am Ende unverändert funktionieren.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class WinFileSystem : IFileSystem
    {
        // ---------- Win32 ----------
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
        struct WIN32_FIND_DATA
        {
            public uint dwFileAttributes;
            public long ftCreationTime;
            public long ftLastAccessTime;
            public long ftLastWriteTime;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
            public uint dwReserved0;       // bei Reparse-Punkten das Tag
            public uint dwReserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string cFileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string cAlternateFileName;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct WIN32_FILE_ATTRIBUTE_DATA
        {
            public uint dwFileAttributes;
            public long ftCreationTime;
            public long ftLastAccessTime;
            public long ftLastWriteTime;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
        }

        sealed class SafeFindHandle : SafeHandleMinusOneIsInvalid
        {
            public SafeFindHandle() : base(true) { }
            protected override bool ReleaseHandle() => FindClose(handle);
        }

        const string K32 = "kernel32.dll";

        [DllImport(K32, CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern SafeFindHandle FindFirstFileExW(string name, int infoLevel, out WIN32_FIND_DATA data, int searchOp, IntPtr filter, int flags);
        [DllImport(K32, CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool FindNextFileW(SafeFindHandle h, out WIN32_FIND_DATA data);
        [DllImport(K32, SetLastError = true)]
        static extern bool FindClose(IntPtr h);
        [DllImport(K32, CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr templ);
        [DllImport(K32, CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool MoveFileExW(string a, string b, uint flags);
        [DllImport(K32, CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool DeleteFileW(string a);
        [DllImport(K32, CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool RemoveDirectoryW(string a);
        [DllImport(K32, CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool CreateDirectoryW(string a, IntPtr sec);
        [DllImport(K32, CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool SetFileAttributesW(string a, uint attr);
        [DllImport(K32, CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool GetFileAttributesExW(string a, int level, out WIN32_FILE_ATTRIBUTE_DATA data);
        [DllImport(K32, CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool GetDiskFreeSpaceExW(string dir, out ulong freeAvail, out ulong total, out ulong totalFree);
        [DllImport(K32, SetLastError = true)]
        static extern bool SetFileTime(SafeFileHandle h, ref long created, IntPtr access, ref long written);
        [DllImport(K32, CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool GetVolumePathNameW(string path, StringBuilder volume, int len);
        [DllImport(K32, CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern uint GetDriveTypeW(string root);
        [DllImport(K32)]
        static extern uint GetLogicalDrives();
        [DllImport(K32, CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool GetVolumeInformationW(string root, StringBuilder label, int labelLen, IntPtr serial, IntPtr maxComp, IntPtr flags, IntPtr fsName, int fsNameLen);
        [DllImport(K32, SetLastError = true)]
        static extern bool SetThreadErrorMode(uint mode, out uint old);
        [DllImport(K32, SetLastError = true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);
        [DllImport(K32, SetLastError = true)]
        static extern bool FlushFileBuffers(SafeFileHandle h);
        [DllImport(K32, CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, [Out] char[] buffer, uint len, uint flags);

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct BY_HANDLE_FILE_INFORMATION
        {
            public uint dwFileAttributes;
            public long ftCreationTime;
            public long ftLastAccessTime;
            public long ftLastWriteTime;
            public uint dwVolumeSerialNumber;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
            public uint nNumberOfLinks;
            public uint nFileIndexHigh;
            public uint nFileIndexLow;
        }

        const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000, DELETE = 0x10000, FILE_WRITE_ATTRIBUTES = 0x100, FILE_READ_ATTRIBUTES = 0x80;
        const uint MOVEFILE_REPLACE_EXISTING = 0x1, MOVEFILE_WRITE_THROUGH = 0x8;
        const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, FILE_SHARE_DELETE = 4;
        const uint CREATE_NEW = 1, CREATE_ALWAYS = 2, OPEN_EXISTING = 3;
        const uint FILE_FLAG_SEQUENTIAL_SCAN = 0x08000000, FILE_FLAG_BACKUP_SEMANTICS = 0x02000000, FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
        const int FIND_FIRST_EX_LARGE_FETCH = 2, FindExInfoBasic = 1, FindExSearchNameMatch = 0;
        const uint ATTR_READONLY = 0x1, ATTR_DIRECTORY = 0x10, ATTR_REPARSE = 0x400;
        const uint ATTR_OFFLINE = 0x1000, ATTR_RECALL_ON_OPEN = 0x40000, ATTR_RECALL_ON_DATA_ACCESS = 0x400000;
        const uint ATTR_SETTABLE = 0x1 | 0x2 | 0x4 | 0x20 | 0x2000;   // Schreibschutz, Versteckt, System, Archiv, nicht indiziert
        const uint IO_REPARSE_TAG_SYMLINK = 0xA000000C, IO_REPARSE_TAG_MOUNT_POINT = 0xA0000003;
        const int ERROR_NO_MORE_FILES = 18;

        public StringComparer NameComparer => StringComparer.OrdinalIgnoreCase;

        // ---------- Pfade ----------
        /// <summary>Pfad mit \\?\-Präfix; relative Pfade (auch "C:Daten", "\Daten") werden vorher vollständig gemacht.</summary>
        static string Lp(string p)
        {
            if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) return p;
            if (p.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + p.Substring(2);
            if (!FsPath.IsFullyQualified(p)) p = Path.GetFullPath(p);
            return @"\\?\" + p;
        }

        static int Err() => Marshal.GetLastWin32Error();

        static DateTime ToUtc(long fileTime)
        {
            try { return DateTime.FromFileTimeUtc(fileTime); }
            catch (ArgumentOutOfRangeException) { return DateTime.FromFileTimeUtc(0); }
        }

        static long ToFileTime(DateTime t)
        {
            t = t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : DateTime.SpecifyKind(t, DateTimeKind.Utc);
            return t.ToFileTimeUtc();
        }

        static FileEntry MakeEntry(string name, uint attr, long size, long created, long written, uint reparseTag)
        {
            var fa = (FileAttributes)attr;
            return new FileEntry
            {
                Name = name,
                Kind = (attr & ATTR_DIRECTORY) != 0 ? EntryKind.Directory : EntryKind.File,
                Size = (attr & ATTR_DIRECTORY) != 0 ? 0 : size,
                ModifiedUtc = ToUtc(written),
                CreatedUtc = ToUtc(created),
                Attributes = fa,
                IsLink = (attr & ATTR_REPARSE) != 0 && (reparseTag == IO_REPARSE_TAG_SYMLINK || reparseTag == IO_REPARSE_TAG_MOUNT_POINT),
                IsCloudPlaceholder = (attr & (ATTR_OFFLINE | ATTR_RECALL_ON_OPEN | ATTR_RECALL_ON_DATA_ACCESS)) != 0,
                IsHidden = fa.HasFlag(FileAttributes.Hidden),
                IsSystem = fa.HasFlag(FileAttributes.System),
            };
        }

        // ---------- Lesen ----------
        public IEnumerable<FileEntry> Enumerate(string dir, CancellationToken ct)
        {
            using SafeFindHandle h = FindFirstFileExW(Lp(FsPath.Combine(dir, "*")), FindExInfoBasic, out WIN32_FIND_DATA d, FindExSearchNameMatch, IntPtr.Zero, FIND_FIRST_EX_LARGE_FETCH);
            if (h.IsInvalid)
            {
                int first = Err();
                if (IsEmptyListing(first, () => GetFileAttributesExW(Lp(dir), 0, out _))) yield break;
                throw WinErrors.Make(first, dir);
            }
            do
            {
                ct.ThrowIfCancellationRequested();
                string n = d.cFileName;
                if (n == "." || n == "..") continue;
                yield return MakeEntry(n, d.dwFileAttributes, ((long)d.nFileSizeHigh << 32) | d.nFileSizeLow, d.ftCreationTime, d.ftLastWriteTime, d.dwReserved0);
            } while (FindNextFileW(h, out d));
            int e = Err();
            if (e != ERROR_NO_MORE_FILES && e != 0) throw WinErrors.Make(e, dir);
        }

        /// <summary>
        /// Fehler beim ersten Suchaufruf: 18 heißt leer; 2 (keine Datei zum Muster) heißt leer, wenn der Ordner existiert
        /// (z. B. Wurzel eines leeren Laufwerks oder einer Freigabe). Ein fehlender Ordner liefert 3 und bleibt ein Fehler.
        /// </summary>
        internal static bool IsEmptyListing(int firstError, Func<bool> dirExists)
            => firstError == ERROR_NO_MORE_FILES || (firstError == 2 && dirExists());

        public FileEntry? Stat(string path)
        {
            string lp = Lp(path);
            if (!GetFileAttributesExW(lp, 0, out WIN32_FILE_ATTRIBUTE_DATA d))
            {
                int e = Err();
                if (e == 2 || e == 3 || e == 123) return null;
                throw WinErrors.Make(e, path);
            }
            string name = FsPath.Name(path);
            uint tag = 0;
            // das Reparse-Tag (Link oder nicht) liefert nur die Suche; Platzhalterzeichen kann es im Namen nicht geben
            if ((d.dwFileAttributes & ATTR_REPARSE) != 0 && name.IndexOfAny(['*', '?']) < 0)
            {
                using SafeFindHandle h = FindFirstFileExW(lp, FindExInfoBasic, out WIN32_FIND_DATA fd, FindExSearchNameMatch, IntPtr.Zero, 0);
                if (!h.IsInvalid) { tag = fd.dwReserved0; name = fd.cFileName; }
            }
            return MakeEntry(name, d.dwFileAttributes, ((long)d.nFileSizeHigh << 32) | d.nFileSizeLow, d.ftCreationTime, d.ftLastWriteTime, tag);
        }

        public Stream OpenRead(string path)
        {
            // Lesen lässt anderen Lesen und Schreiben, damit auch Dateien kopiert werden können, die ein anderes Programm geöffnet hat
            SafeFileHandle h = CreateFileW(Lp(path), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_SEQUENTIAL_SCAN, IntPtr.Zero);
            if (h.IsInvalid) { int e = Err(); h.Dispose(); throw WinErrors.Make(e, path); }
            return new FileStream(h, FileAccess.Read, 4096);
        }

        // ---------- Ändern ----------
        public void CreateDirectory(string path)
        {
            if (!CreateDirectoryW(Lp(path), IntPtr.Zero)) throw WinErrors.Make(Err(), path);
        }

        public void CreateFile(string path)
        {
            using SafeFileHandle h = CreateFileW(Lp(path), GENERIC_WRITE, 0, IntPtr.Zero, CREATE_NEW, 0, IntPtr.Zero);
            if (h.IsInvalid) throw WinErrors.Make(Err(), path);
        }

        public Stream Create(string path, bool overwrite)
        {
            SafeFileHandle h = CreateFileW(Lp(path), GENERIC_WRITE, 0, IntPtr.Zero, overwrite ? CREATE_ALWAYS : CREATE_NEW, FILE_FLAG_SEQUENTIAL_SCAN, IntPtr.Zero);
            if (h.IsInvalid) { int e = Err(); h.Dispose(); throw WinErrors.Make(e, path); }
            return new FileStream(h, FileAccess.Write, 4096);
        }

        public void Rename(string from, string to, bool replace, bool durable = false)
        {
            // ohne MOVEFILE_COPY_ALLOWED: über Laufwerksgrenzen scheitert es (Fehler 17), kopiert wird nie heimlich
            uint flags = (replace ? MOVEFILE_REPLACE_EXISTING : 0) | (durable ? MOVEFILE_WRITE_THROUGH : 0);
            if (!MoveFileExW(Lp(from), Lp(to), flags)) throw WinErrors.Make(Err(), from);
            // MOVEFILE_WRITE_THROUGH sichert eine reine Umbenennung nicht überall zu (SMB/Samba: Sache des Servers): Ordner nachschieben
            if (durable && FsPath.Parent(to) is { } dir) FlushDirectory(dir);
        }

        /// <summary>
        /// Schreibt die Einträge eines Ordners (z. B. eine eben erfolgte Umbenennung) bestmöglich auf den Datenträger: Ordner mit
        /// Backup-Semantik öffnen, FlushFileBuffers. Scheitert das (nicht unterstützt, keine Rechte, kein Ordner), bleibt es still bei dem,
        /// was das Umbenennen schon zugesichert hat. True = geleert.
        /// </summary>
        internal static bool FlushDirectory(string dir)
        {
            using SafeFileHandle h = CreateFileW(Lp(dir), GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, IntPtr.Zero,
                OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
            if (h.IsInvalid) return false;
            if (!GetFileInformationByHandle(h, out BY_HANDLE_FILE_INFORMATION info) || (info.dwFileAttributes & ATTR_DIRECTORY) == 0) return false;
            return FlushFileBuffers(h);
        }

        public bool IsSameFile(string a, string b)
        {
            var ia = Identity(a);
            if (ia == null) return false;
            var ib = Identity(b);
            return ib != null && ia.Value == ib.Value;
        }

        /// <summary>
        /// Laufwerksnummer und Dateinummer (Verknüpfungen verfolgt; Ordner über Backup-Semantik, nur Attribute gelesen, alles geteilt).
        /// Null, wenn es den Pfad nicht gibt.
        /// </summary>
        static (uint Volume, ulong Index)? Identity(string path)
        {
            using SafeFileHandle h = CreateFileW(Lp(path), FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
            if (h.IsInvalid)
            {
                int e = Err();
                if (e == 2 || e == 3 || e == 123) return null;
                throw WinErrors.Make(e, path);
            }
            if (!GetFileInformationByHandle(h, out BY_HANDLE_FILE_INFORMATION info)) throw WinErrors.Make(Err(), path);
            return (info.dwVolumeSerialNumber, ((ulong)info.nFileIndexHigh << 32) | info.nFileIndexLow);
        }

        /// <summary>
        /// Öffnet den Pfad nur zum Abfragen (Verknüpfungen und Verzweigungen verfolgt, Ordner über Backup-Semantik, alles geteilt) und fragt
        /// den Namen auf dem Datenträger ab (FILE_NAME_NORMALIZED mit Laufwerksbuchstaben: Kurznamen, subst und Netzlaufwerke aufgelöst).
        /// \\?\ wird zum normalen Pfad, \\?\UNC\ zu \\. Nicht vorhanden oder kein Zugriff: null.
        /// </summary>
        public string? FinalPath(string path)
        {
            using SafeFileHandle h = CreateFileW(Lp(path), 0, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
            if (h.IsInvalid)
            {
                int e = Err();
                if (IsMissingOrDenied(e)) return null;
                throw WinErrors.Make(e, path);
            }
            char[] buf = new char[512];
            while (true)
            {
                uint n = GetFinalPathNameByHandleW(h, buf, (uint)buf.Length, 0);   // FILE_NAME_NORMALIZED | VOLUME_NAME_DOS
                if (n == 0)
                {
                    int e = Err();
                    if (IsMissingOrDenied(e)) return null;
                    throw WinErrors.Make(e, path);
                }
                if (n < buf.Length)
                {
                    string p = new(buf, 0, (int)n);
                    if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) p = @"\\" + p.Substring(8);
                    else if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) p = p.Substring(4);
                    return FsPath.Normalize(p);
                }
                buf = new char[n];   // zu klein: n ist die nötige Länge samt Endzeichen
            }
        }

        /// <summary>
        /// Fehler, die für <see cref="FinalPath"/> „gibt es nicht“ heißen: nicht vorhanden, kein Zugriff, ungültiger Name bzw. Pfad, Ziel einer
        /// Verknüpfung nicht zugänglich oder nicht auflösbar (Schleife).
        /// </summary>
        static bool IsMissingOrDenied(int e) => e is 2 or 3 or 5 or 123 or 161 or 1920 or 1921;

        public void DeleteFile(string path) => Delete(path, DeleteFileW);

        public void DeleteEmptyDirectory(string path) => Delete(path, RemoveDirectoryW);

        /// <summary>Löscht; ein gesetzter Schreibschutz verhindert das Löschen nicht (nur dieses Bit wird vorübergehend entfernt).</summary>
        static void Delete(string path, Func<string, bool> op)
        {
            string lp = Lp(path);
            if (op(lp)) return;
            int e = Err();
            if (e == 5 && GetFileAttributesExW(lp, 0, out WIN32_FILE_ATTRIBUTE_DATA d) && (d.dwFileAttributes & ATTR_READONLY) != 0)
            {
                SetFileAttributesW(lp, d.dwFileAttributes & ~ATTR_READONLY);
                if (op(lp)) return;
                e = Err();
                SetFileAttributesW(lp, d.dwFileAttributes);
            }
            throw WinErrors.Make(e, path);
        }

        public void SetMetadata(string path, DateTime modifiedUtc, DateTime createdUtc, FileAttributes? attributes)
        {
            string lp = Lp(path);
            // kann das Laufwerk keine Zeiten (virtuelles Dateisystem: „nicht unterstützt“), werden die Attribute trotzdem gesetzt – sonst bliebe
            // etwa eine versteckte Teildatei versteckt; gemeldet wird danach der Fehler bei den Zeiten
            FsException? timesFailed = null;
            using (SafeFileHandle h = CreateFileW(lp, FILE_WRITE_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, IntPtr.Zero, OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero))
            {
                int e = 0;
                if (h.IsInvalid) e = Err();
                else
                {
                    long c = ToFileTime(createdUtc), w = ToFileTime(modifiedUtc);
                    if (!SetFileTime(h, ref c, IntPtr.Zero, ref w)) e = Err();
                }
                if (e != 0)
                {
                    if (attributes == null || !FsErrors.IsNotSupportedCode(e)) throw WinErrors.Make(e, path);
                    timesFailed = WinErrors.Make(e, path);
                }
            }
            if (attributes == null) return;
            // geändert wird nur, was Windows setzen lässt; alles andere (Ordner, Reparse, Cloud …) bleibt wie es ist
            if (!GetFileAttributesExW(lp, 0, out WIN32_FILE_ATTRIBUTE_DATA cur)) throw WinErrors.Make(Err(), path);
            uint a = (cur.dwFileAttributes & ~ATTR_SETTABLE) | ((uint)attributes.Value & ATTR_SETTABLE);
            a &= ~0x80u;                                   // NORMAL gilt nur allein
            if (a == 0) a = 0x80;
            if (a != cur.dwFileAttributes && !SetFileAttributesW(lp, a)) throw WinErrors.Make(Err(), path);
            if (timesFailed != null) throw timesFailed;
        }

        /// <summary>
        /// Zeiten über den offenen Schreibstrom (SetFileTime auf dessen Handle, wie der Explorer): kein zweites Öffnen der Datei, das manche
        /// virtuellen Laufwerke ablehnen. Vorher wird der Puffer des Stroms ans System gegeben, damit kein späteres Schreiben die Zeit ändert.
        /// </summary>
        public bool SetTimes(Stream written, DateTime modifiedUtc, DateTime createdUtc)
        {
            if (written is not FileStream f) return false;
            f.Flush(flushToDisk: false);
            long c = ToFileTime(createdUtc), w = ToFileTime(modifiedUtc);
            if (!SetFileTime(f.SafeFileHandle, ref c, IntPtr.Zero, ref w)) throw WinErrors.Make(Err(), f.Name);
            return true;
        }

        // ---------- Datenträger ----------
        public long FreeSpace(string dir)
        {
            string? d = dir;
            while (d != null && !GetFileAttributesExW(Lp(d), 0, out _)) d = FsPath.Parent(d);
            if (d == null) return -1;
            string lp = Lp(d);
            if (!lp.EndsWith('\\')) lp += '\\';           // UNC verlangt das Trennzeichen am Ende
            if (!GetDiskFreeSpaceExW(lp, out ulong avail, out _, out _)) return -1;
            return (long)Math.Min(avail, (ulong)long.MaxValue);
        }

        public bool IsInUse(string path)
        {
            // Öffnen ohne Mitbenutzung scheitert an jedem anderen offenen Handle (Scanner, der noch schreibt); nur das heißt "in Benutzung"
            SafeFileHandle h = CreateFileW(Lp(path), GENERIC_READ, 0, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (!h.IsInvalid) { h.Dispose(); return false; }
            int e = Err();
            h.Dispose();
            if (WinErrors.ToFsError(e) == FsError.InUse) return true;
            throw WinErrors.Make(e, path);
        }

        public bool SameVolume(string a, string b)
        {
            string? va = VolumeOf(a), vb = VolumeOf(b);
            if (va == null || vb == null) return NameComparer.Equals(FsPath.Root(a), FsPath.Root(b));
            return NameComparer.Equals(va, vb);
        }

        static string? VolumeOf(string path)
        {
            var sb = new StringBuilder(1024);
            return GetVolumePathNameW(Lp(path), sb, sb.Capacity) ? sb.ToString() : null;
        }

        public bool IsNetwork(string path)
        {
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return true;
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
                path = path.Substring(4);
            else if (path.StartsWith(@"\\", StringComparison.Ordinal)) return true;
            string root = FsPath.AnchorDrive(FsPath.Root(path));        // GetDriveType verlangt "C:\", nicht "C:"
            return root.Length > 0 && GetDriveTypeW(root) == 4;     // DRIVE_REMOTE
        }

        public IReadOnlyList<DriveEntry> Drives()
        {
            var list = new List<DriveEntry>();
            // kein Systemdialog „Laufwerk nicht bereit“
            bool modeSet = SetThreadErrorMode(1, out uint oldMode);
            try
            {
                uint mask = GetLogicalDrives();
                for (int i = 0; i < 26; i++)
                {
                    if ((mask & (1u << i)) == 0) continue;
                    string root = (char)('A' + i) + @":\";
                    DriveKind kind = GetDriveTypeW(root) switch
                    {
                        2 => DriveKind.Removable,
                        3 => DriveKind.Fixed,
                        4 => DriveKind.Network,
                        5 => DriveKind.Optical,
                        _ => DriveKind.Other,
                    };
                    var label = new StringBuilder(261);
                    string lbl = GetVolumeInformationW(root, label, label.Capacity, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0) ? label.ToString() : "";
                    long free = 0, total = 0;
                    if (GetDiskFreeSpaceExW(root, out ulong fa, out ulong ta, out _))
                    {
                        free = (long)Math.Min(fa, (ulong)long.MaxValue);
                        total = (long)Math.Min(ta, (ulong)long.MaxValue);
                    }
                    list.Add(new DriveEntry(root, lbl, kind, free, total));
                }
            }
            finally { if (modeSet) SetThreadErrorMode(oldMode, out _); }
            return list;
        }

        // ---------- Namen ----------
        static readonly string[] Reserved = BuildReserved();

        static string[] BuildReserved()
        {
            var r = new List<string> { "CON", "PRN", "AUX", "NUL" };
            for (int i = 1; i <= 9; i++) { r.Add("COM" + i); r.Add("LPT" + i); }
            return r.ToArray();
        }

        public string? ValidateName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return L.T("Der Name darf nicht leer sein");
            if (name.Length > 255) return L.T("Der Name ist zu lang (höchstens 255 Zeichen)");
            foreach (char c in name)
            {
                if (c < ' ') return L.T("Der Name darf keine Steuerzeichen enthalten");
                if ("\\/:*?\"<>|".IndexOf(c) >= 0) return L.F("Der Name darf das Zeichen {0} nicht enthalten", c);
            }
            if (name[^1] == ' ' || name[^1] == '.') return L.T("Der Name darf nicht mit einem Leerzeichen oder Punkt enden");
            // Gerätenamen gelten auch mit Endung ("CON.txt", "NUL.tar.gz")
            int dot = name.IndexOf('.');
            string stem = (dot < 0 ? name : name.Substring(0, dot)).TrimEnd(' ');
            if (Array.Exists(Reserved, r => string.Equals(r, stem, StringComparison.OrdinalIgnoreCase)))
                return L.F("„{0}“ ist ein reservierter Name von Windows", stem);
            return null;
        }
    }
}
