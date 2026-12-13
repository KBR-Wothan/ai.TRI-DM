using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Aitri.Resilienz
{
    public class FsEntry
    {
        public string Name;
        public uint Attr;
        public long Size;
        public uint ReparseTag;
        public long WriteTime;
        public bool IsDir { get { return (Attr & 0x10) != 0; } }
        public bool IsLink { get { return (Attr & 0x400) != 0 && (ReparseTag == 0xA000000C || ReparseTag == 0xA0000003); } }
        public bool IsCloudPlaceholder { get { return (Attr & (0x1000 | 0x40000 | 0x400000)) != 0; } }
    }

    /// <summary>Direkter Zugriff auf das Dateisystem. Alle Pfade werden mit \\?\ angesprochen,
    /// damit überlange Pfade und Namen mit Leerzeichen/Punkt am Ende funktionieren.</summary>
    public static class Native
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
        struct WIN32_FIND_DATA
        {
            public uint dwFileAttributes;
            public long ftCreationTime;
            public long ftLastAccessTime;
            public long ftLastWriteTime;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
            public uint dwReserved0;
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

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern IntPtr FindFirstFileExW(string name, int infoLevel, out WIN32_FIND_DATA data, int searchOp, IntPtr filter, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool FindNextFileW(IntPtr h, out WIN32_FIND_DATA data);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool FindClose(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr templ);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool MoveFileExW(string a, string b, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool DeleteFileW(string a);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool RemoveDirectoryW(string a);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool CreateDirectoryW(string a, IntPtr sec);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool SetFileAttributesW(string a, uint attr);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool GetFileAttributesExW(string a, int level, out WIN32_FILE_ATTRIBUTE_DATA data);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool GetDiskFreeSpaceExW(string dir, out ulong freeAvail, out ulong total, out ulong totalFree);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileTime(SafeFileHandle h, IntPtr c, IntPtr a, ref long w);
        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        static readonly IntPtr Invalid = new IntPtr(-1);

        // ---------- Pfad-Helfer ----------
        public static string Lp(string p)
        {
            if (p.StartsWith(@"\\?\")) return p;
            if (p.StartsWith(@"\\")) return @"\\?\UNC\" + p.Substring(2);
            return @"\\?\" + p;
        }

        public static string Join(string dir, string name)
        {
            if (string.IsNullOrEmpty(dir)) return name;
            if (string.IsNullOrEmpty(name)) return dir;
            return dir.EndsWith("\\") ? dir + name : dir + "\\" + name;
        }

        public static string VolumeRoot(string path)
        {
            if (path.StartsWith(@"\\"))
            {
                int i1 = path.IndexOf('\\', 2);
                if (i1 < 0) return path;
                int i2 = path.IndexOf('\\', i1 + 1);
                return i2 < 0 ? path : path.Substring(0, i2);
            }
            return path.Length >= 3 ? path.Substring(0, 3) : path;
        }

        public static string ParentOf(string path)
        {
            string root = VolumeRoot(path);
            if (path.Length <= root.Length) return null;
            int idx = path.LastIndexOf('\\');
            if (idx < root.Length) return root;
            return path.Substring(0, idx);
        }

        public static string NameOf(string path)
        {
            string root = VolumeRoot(path);
            if (path.Length <= root.Length) return path;
            int idx = path.LastIndexOf('\\');
            return path.Substring(idx + 1);
        }

        public static string ErrText(int err) { return L.T(ErrRaw(err)); }

        static string ErrRaw(int err)
        {
            switch (err)
            {
                case 2:
                case 3: return "Nicht (mehr) vorhanden";
                case 5: return "Zugriff verweigert (fehlende Berechtigung oder schreibgeschützt)";
                case 17: return "Ziel liegt auf einem anderen Laufwerk";
                case 19: return "Datenträger ist schreibgeschützt";
                case 32:
                case 33: return "Wird gerade von einem anderen Programm oder Benutzer verwendet";
                case 53:
                case 64:
                case 67: return "Netzwerkpfad nicht erreichbar";
                case 80:
                case 183: return "Am Ziel existiert bereits ein Element mit diesem Namen";
                case 112: return "Zu wenig freier Speicherplatz";
                case 123: return "Name ist auf diesem Dateisystem nicht zulässig";
                case 145: return "Ordner ist nicht leer";
                case 206: return "Pfad ist zu lang";
                case 1326: return "Anmeldung fehlgeschlagen (Benutzername/Kennwort)";
                default: return new Win32Exception(err).Message + " (Code " + err + ")";
            }
        }

        // ---------- Auflisten ----------
        public static List<FsEntry> List(string dir, out int error)
        {
            var list = new List<FsEntry>();
            error = 0;
            WIN32_FIND_DATA d;
            IntPtr h = FindFirstFileExW(Join(Lp(dir), "*"), 1, out d, 0, IntPtr.Zero, 2);
            if (h == Invalid)
            {
                int e = Marshal.GetLastWin32Error();
                if (e != 2 && e != 18) error = e;
                return list;
            }
            try
            {
                do
                {
                    string n = d.cFileName;
                    if (n == "." || n == "..") continue;
                    var fe = new FsEntry();
                    fe.Name = n;
                    fe.Attr = d.dwFileAttributes;
                    fe.Size = ((long)d.nFileSizeHigh << 32) | d.nFileSizeLow;
                    fe.ReparseTag = d.dwReserved0;
                    fe.WriteTime = d.ftLastWriteTime;
                    list.Add(fe);
                } while (FindNextFileW(h, out d));
                int e2 = Marshal.GetLastWin32Error();
                if (e2 != 18 && e2 != 0) error = e2;
            }
            finally { FindClose(h); }
            return list;
        }

        public static bool CanList(string dir, out int error)
        {
            error = 0;
            WIN32_FIND_DATA d;
            IntPtr h = FindFirstFileExW(Join(Lp(dir), "*"), 1, out d, 0, IntPtr.Zero, 0);
            if (h == Invalid)
            {
                int e = Marshal.GetLastWin32Error();
                if (e == 2 || e == 18) return true;
                error = e;
                return false;
            }
            FindClose(h);
            return true;
        }

        public static bool GetInfo(string path, out uint attr, out long size, out long writeTime, out int error)
        {
            WIN32_FILE_ATTRIBUTE_DATA d;
            attr = 0; size = 0; error = 0; writeTime = 0;
            if (!GetFileAttributesExW(Lp(path), 0, out d)) { error = Marshal.GetLastWin32Error(); return false; }
            attr = d.dwFileAttributes;
            size = ((long)d.nFileSizeHigh << 32) | d.nFileSizeLow;
            writeTime = d.ftLastWriteTime;
            return true;
        }

        public static bool Exists(string path)
        {
            uint a; long s, w; int e;
            return GetInfo(path, out a, out s, out w, out e);
        }

        // ---------- Zugriffsprüfung (ändert nichts) ----------
        /// <summary>Liefert null wenn alles in Ordnung ist, sonst eine verständliche Beschreibung.</summary>
        /// <param name="problem">Art des Problems als deutscher Schlüssel (wird erst bei der Anzeige übersetzt)</param>
        public static string CheckAccess(string path, bool isDir, uint attr, out string problem)
        {
            problem = null;
            const uint DELETE = 0x10000;
            uint flags = isDir ? 0x02000000u : 0u;
            uint full = isDir ? (0x1u | 0x2u | 0x4u | DELETE) : (0x1u | 0x2u | DELETE);
            string lp = Lp(path);
            using (var h = CreateFileW(lp, full, 7, IntPtr.Zero, 3, flags, IntPtr.Zero))
            {
                if (!h.IsInvalid) return null;
            }
            int e = Marshal.GetLastWin32Error();
            if (e == 2 || e == 3) { problem = "Nicht mehr vorhanden"; return L.T("Nicht mehr vorhanden"); }
            if (e == 32 || e == 33) { problem = "In Benutzung"; return L.T("In Benutzung – wird gerade von einem anderen Programm oder Benutzer verwendet"); }
            // genauer unterscheiden: lesen möglich?
            using (var h = CreateFileW(lp, 0x1, 7, IntPtr.Zero, 3, flags, IntPtr.Zero))
            {
                if (h.IsInvalid)
                {
                    int e2 = Marshal.GetLastWin32Error();
                    problem = "Nicht lesbar";
                    if (e2 == 5) return isDir ? L.T("Ordner nicht lesbar – Leseberechtigung fehlt") : L.T("Datei nicht lesbar – Leseberechtigung fehlt");
                    return L.T("Nicht lesbar") + " – " + ErrText(e2);
                }
            }
            if (e == 5)
            {
                if (!isDir && (attr & 0x1) != 0) { problem = "Schreibgeschützt"; return L.T("Schreibgeschützt (Attribut „Schreibgeschützt“ gesetzt)"); }
                problem = "Nicht änderbar";
                return L.T("Nicht änderbar – Berechtigung zum Ändern/Löschen fehlt");
            }
            problem = "Nicht änderbar";
            return L.T("Nicht änderbar") + " – " + ErrText(e);
        }

        /// <summary>Echter Schreibtest: legt eine Testdatei an, die sich beim Schließen selbst löscht.</summary>
        public static bool CanWriteDir(string dir, out int error)
        {
            error = 0;
            string f = Join(Lp(dir), "~toxcheck-" + Guid.NewGuid().ToString("N") + ".tmp");
            using (var h = CreateFileW(f, 0x40000000u | 0x10000u, 0, IntPtr.Zero, 1, 0x04000000u | 0x100u | 0x2u, IntPtr.Zero))
            {
                if (h.IsInvalid) { error = Marshal.GetLastWin32Error(); return false; }
            }
            return true;
        }

        // ---------- Ändernde Operationen ----------
        public static bool Move(string src, string dst, bool copyAllowed, out int error)
        {
            error = 0;
            if (MoveFileExW(Lp(src), Lp(dst), copyAllowed ? 2u : 0u)) return true;
            error = Marshal.GetLastWin32Error();
            return false;
        }

        public static bool DeleteFile(string path, out int error)
        {
            error = 0;
            string lp = Lp(path);
            if (DeleteFileW(lp)) return true;
            error = Marshal.GetLastWin32Error();
            if (error == 5)
            {
                SetFileAttributesW(lp, 0x80);
                if (DeleteFileW(lp)) { error = 0; return true; }
                error = Marshal.GetLastWin32Error();
            }
            return false;
        }

        public static bool DeleteTree(string path, out int error)
        {
            error = 0;
            int e;
            var list = List(path, out e);
            if (e != 0) { error = e; return false; }
            foreach (var fe in list)
            {
                string p = Join(path, fe.Name);
                if (fe.IsDir && !fe.IsLink)
                {
                    if (!DeleteTree(p, out error)) return false;
                }
                else if (fe.IsDir)
                {
                    if (!RemoveDirectoryW(Lp(p))) { error = Marshal.GetLastWin32Error(); return false; }
                }
                else
                {
                    if (!DeleteFile(p, out error)) return false;
                }
            }
            string lp = Lp(path);
            if (RemoveDirectoryW(lp)) return true;
            error = Marshal.GetLastWin32Error();
            if (error == 5)
            {
                SetFileAttributesW(lp, 0x10);
                if (RemoveDirectoryW(lp)) { error = 0; return true; }
                error = Marshal.GetLastWin32Error();
            }
            return false;
        }

        public static bool RemoveEmptyDir(string path)
        {
            return RemoveDirectoryW(Lp(path));
        }

        public static bool EnsureDir(string path, out int error)
        {
            error = 0;
            if (path == null) return true;
            uint a; long s, w; int e;
            if (GetInfo(path, out a, out s, out w, out e))
            {
                if ((a & 0x10) != 0) return true;
                error = 183; return false;
            }
            string parent = ParentOf(path);
            if (parent != null && !EnsureDir(parent, out error)) return false;
            if (CreateDirectoryW(Lp(path), IntPtr.Zero)) return true;
            error = Marshal.GetLastWin32Error();
            if (error == 183) { error = 0; return true; }
            return false;
        }

        public static long FreeSpace(string dir)
        {
            ulong a, t, f;
            string d = dir;
            while (d != null && !Exists(d)) d = ParentOf(d);
            if (d == null) return -1;
            if (!GetDiskFreeSpaceExW(Join(Lp(d), ""), out a, out t, out f)) return -1;
            return (long)Math.Min(a, (ulong)long.MaxValue);
        }

        public static FileStream OpenRead(string path)
        {
            var h = CreateFileW(Lp(path), 0x80000000u, 1, IntPtr.Zero, 3, 0x08000000u, IntPtr.Zero);
            if (h.IsInvalid) throw new IOException(ErrText(Marshal.GetLastWin32Error()));
            return new FileStream(h, FileAccess.Read, 1);
        }

        public static FileStream OpenCreate(string path)
        {
            var h = CreateFileW(Lp(path), 0x40000000u, 0, IntPtr.Zero, 1, 0x08000000u, IntPtr.Zero);
            if (h.IsInvalid) throw new IOException(ErrText(Marshal.GetLastWin32Error()));
            return new FileStream(h, FileAccess.Write, 1);
        }

        public static void SetWriteTime(string path, long ft)
        {
            using (var h = CreateFileW(Lp(path), 0x100, 7, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (!h.IsInvalid) SetFileTime(h, IntPtr.Zero, IntPtr.Zero, ref ft);
            }
        }
    }
}
