using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;

namespace Aitri.Platform.Windows
{
    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        // Reihenfolge wie in der vtable; nur GetDisplayName wird benutzt
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IntPtr parent);
        [PreserveSig] int GetDisplayName(uint sigdn, out IntPtr name);
        [PreserveSig] int GetAttributes(uint mask, out uint attrs);
        [PreserveSig] int Compare(IntPtr other, uint hint, out int order);
    }

    /// <summary>
    /// Gemeinsame COM-Hilfen der Shell: Elemente aus Pfaden; eigene STA-Fäden mit Nachrichtenschleife für Fenster der Shell (Eigenschaften,
    /// Kontextmenü), die nie auf dem UI-Thread laufen.
    /// </summary>
    [SupportedOSPlatform("windows")]
    static class ShellNative
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr bindCtx, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? item);

        static readonly Guid IidShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
        const uint SIGDN_FILESYSPATH = 0x80058000;

        /// <summary>Shell-Element zu einem vorhandenen Pfad; HRESULT 0 = Erfolg. Der Aufrufer gibt es mit Marshal.ReleaseComObject frei.</summary>
        public static int TryCreateItem(string path, out object? item)
        {
            var iid = IidShellItem;
            return SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item);
        }

        /// <summary>Dateisystempfad eines Elements, null wenn es keinen hat.</summary>
        public static string? PathOf(IShellItem item)
        {
            if (item.GetDisplayName(SIGDN_FILESYSPATH, out IntPtr p) != 0 || p == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUni(p); }
            finally { Marshal.FreeCoTaskMem(p); }
        }

        /// <summary>Wie <see cref="PathOf(IShellItem)"/> für einen rohen IShellItem-Zeiger aus einer Rückmeldung der Shell.</summary>
        public static string? PathOf(IntPtr itemPtr)
        {
            if (itemPtr == IntPtr.Zero) return null;
            object o = Marshal.GetObjectForIUnknown(itemPtr);
            try { return o is IShellItem si ? PathOf(si) : null; }
            finally { Marshal.ReleaseComObject(o); }
        }

        /// <summary>Win32-Fehlernummer aus einem HRESULT (0, wenn es kein Win32-Fehler ist).</summary>
        public static int Win32From(int hresult) => (hresult & 0x7FFF0000) == 0x00070000 ? hresult & 0xFFFF : 0;

        // ---- eigene STA-Fäden für Fenster der Shell (Eigenschaften, Kontextmenü) ----

        [DllImport("ole32.dll")]
        static extern int OleInitialize(IntPtr reserved);
        [DllImport("ole32.dll")]
        static extern void OleUninitialize();

        /// <summary>
        /// Startet <paramref name="body"/> auf einem eigenen STA-Hintergrundfaden mit OLE (Ziehen, Zwischenablage der Erweiterungen). Ein Fehler
        /// darin beendet nur den Faden (Protokoll), nie das Programm. Der Aufrufer wartet nicht auf den Faden.
        /// </summary>
        public static void StartSta(string name, Action body)
        {
            var t = new Thread(() =>
            {
                int ole = OleInitialize(IntPtr.Zero);
                try { body(); }
                catch (Exception e) { Trace.TraceError(name + @": " + e); }
                finally
                {
                    if (ole >= 0) OleUninitialize();
                }
            })
            { IsBackground = true, Name = name };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam, lParam;
            public uint time;
            public int x, y;
        }

        const uint QS_ALLINPUT = 0x04FF, MWMO_INPUTAVAILABLE = 0x0004, PM_REMOVE = 0x0001, WM_QUIT = 0x0012, GA_ROOT = 2;

        [DllImport("user32.dll")]
        static extern uint MsgWaitForMultipleObjectsEx(uint count, IntPtr handles, uint milliseconds, uint wakeMask, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")]
        static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool IsDialogMessage(IntPtr dialog, ref MSG msg);
        [DllImport("user32.dll")]
        static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

        /// <summary>
        /// Arbeitet die Nachrichten dieses Fadens ab, bis <paramref name="done"/> wahr ist (geprüft mindestens alle 200 ms). Dialoge des Fadens
        /// (Eigenschaften, Rückfragen einer Erweiterung) bekommen ihre Tastatur (Tab, Enter, Esc). False: WM_QUIT kam.
        /// </summary>
        public static bool PumpUntil(Func<bool> done)
        {
            while (!done())
            {
                MsgWaitForMultipleObjectsEx(0, IntPtr.Zero, 200, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
                while (PeekMessage(out MSG msg, IntPtr.Zero, 0, 0, PM_REMOVE))
                {
                    if (msg.message == WM_QUIT) return false;
                    IntPtr root = msg.hwnd != IntPtr.Zero ? GetAncestor(msg.hwnd, GA_ROOT) : IntPtr.Zero;
                    if (root != IntPtr.Zero && IsDialogClass(root) && IsDialogMessage(root, ref msg)) continue;
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
            }
            return true;
        }

        /// <summary>
        /// Hält den Faden (und damit seine COM-Objekte, z. B. die Auswahl eines Eigenschaftenfensters) am Leben, solange ein Fenster der Shell
        /// offen ist, das seit <paramref name="before"/> (<see cref="ShellWindows"/>) erschienen ist – ein Dialog des Prozesses oder ein Fenster
        /// dieses Fadens –, und arbeitet dabei seine Nachrichten ab. Erscheint keins, endet er nach <paramref name="grace"/>; ist eins erschienen
        /// und wieder zu, sofort.
        /// </summary>
        public static void PumpWhileShellWindows(HashSet<IntPtr> before, TimeSpan grace)
        {
            var sw = Stopwatch.StartNew();
            bool seen = false;
            TimeSpan nextCheck = TimeSpan.Zero;
            PumpUntil(() =>
            {
                if (sw.Elapsed < nextCheck) return false;
                nextCheck = sw.Elapsed + TimeSpan.FromMilliseconds(200);
                bool open = false;
                foreach (IntPtr h in ShellWindows())
                    if (!before.Contains(h) && IsWindowVisible(h)) open = true;
                if (open) seen = true;
                return !open && (seen || sw.Elapsed >= grace);
            });
        }

        delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("kernel32.dll")]
        static extern uint GetCurrentThreadId();

        /// <summary>Fensterklasse der Dialoge (auch Eigenschaftenfenster).</summary>
        const string DialogClass = @"#32770";

        static bool IsDialogClass(IntPtr hwnd)
        {
            var sb = new StringBuilder(64);
            return GetClassName(hwnd, sb, sb.Capacity) > 0 && sb.ToString() == DialogClass;
        }

        /// <summary>Gehört das Fenster zu diesem Prozess (0: nein)?</summary>
        public static bool IsOwnProcessWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            GetWindowThreadProcessId(hwnd, out uint pid);
            return pid == (uint)Environment.ProcessId;
        }

        /// <summary>
        /// Die Fenster der obersten Ebene, die zu einem Aufruf der Shell gehören können: Dialoge dieses Prozesses (die Shell öffnet ein
        /// Eigenschaftenfenster oft auf einem eigenen Faden) und alle Fenster dieses Fadens. Fenster von Avalonia zählen nicht.
        /// </summary>
        public static HashSet<IntPtr> ShellWindows()
        {
            var found = new HashSet<IntPtr>();
            uint pid = (uint)Environment.ProcessId, thread = GetCurrentThreadId();
            EnumWindowsProc callback = (h, _) =>
            {
                uint t = GetWindowThreadProcessId(h, out uint p);
                if (p == pid && (t == thread || IsDialogClass(h))) found.Add(h);
                return true;
            };
            EnumWindows(callback, IntPtr.Zero);
            GC.KeepAlive(callback);
            return found;
        }
    }

    // Reihenfolge wie in der vtable; benutzt werden nur CreateViewObject und GetUIObjectOf
    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellFolder
    {
        [PreserveSig] int ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr eaten, out IntPtr pidl, IntPtr attributes);
        [PreserveSig] int EnumObjects(IntPtr hwnd, uint flags, out IntPtr enumIdList);
        [PreserveSig] int BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
        [PreserveSig] int CreateViewObject(IntPtr hwndOwner, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? ppv);
        [PreserveSig] int GetAttributesOf(uint count, IntPtr pidls, ref uint attributes);
        [PreserveSig] int GetUIObjectOf(IntPtr hwndOwner, uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] IntPtr[] pidls,
            ref Guid riid, IntPtr reserved, [MarshalAs(UnmanagedType.IUnknown)] out object? ppv);
        [PreserveSig] int GetDisplayNameOf(IntPtr pidl, uint flags, IntPtr name);
        [PreserveSig] int SetNameOf(IntPtr hwnd, IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string name, uint flags, out IntPtr pidlOut);
    }

    /// <summary>
    /// Einträge eines Ordners für die Shell: ihre ID-Listen, der übergeordnete Ordner und die Einträge relativ zu ihm – woraus
    /// <see cref="UiObject"/> ein Kontextmenü oder die Daten für ein gemeinsames Eigenschaftenfenster holt. Nur auf dem STA-Faden anlegen,
    /// benutzen und freigeben (<see cref="Dispose"/>), der es angelegt hat. Pfade aus einem anderen Ordner als dem des ersten bleiben weg (die
    /// Shell kennt beides nur für Einträge eines Ordners).
    /// </summary>
    [SupportedOSPlatform("windows")]
    sealed class ShellSelection : IDisposable
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHParseDisplayName(string name, IntPtr bindCtx, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);
        [DllImport("shell32.dll")]
        static extern int SHBindToParent(IntPtr pidl, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? ppv, out IntPtr last);
        [DllImport("shell32.dll")]
        static extern IntPtr ILFindLastID(IntPtr pidl);
        [DllImport("shell32.dll")]
        static extern int SHBindToObject(IntPtr shellFolder, IntPtr pidl, IntPtr bindCtx, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? ppv);

        static readonly Guid IidShellFolder = new("000214E6-0000-0000-C000-000000000046");

        readonly List<IntPtr> _pidls = new();
        IShellFolder? _parent;
        IShellFolder? _self;   // nur ForFolder
        IntPtr[] _children = [];

        ShellSelection() { }

        /// <summary>HRESULT des Fehlers, wenn <see cref="Create"/> scheiterte (z. B. Pfad fehlt, Netzlaufwerk getrennt).</summary>
        public int Error { get; private set; }

        /// <summary>Die Auswahl für <paramref name="paths"/>; scheitert das Auflösen, ist <see cref="Error"/> gesetzt und nichts weiter da.</summary>
        public static ShellSelection Create(IReadOnlyList<string> paths)
        {
            var s = new ShellSelection();
            string? folder = Path.GetDirectoryName(paths[0]);
            foreach (string p in paths)
            {
                if (!string.Equals(Path.GetDirectoryName(p), folder, StringComparison.OrdinalIgnoreCase)) continue;
                int hr = SHParseDisplayName(p, IntPtr.Zero, out IntPtr pidl, 0, out _);
                if (hr < 0)
                {
                    s.Error = hr;
                    return s;
                }
                s._pidls.Add(pidl);
            }
            var iid = IidShellFolder;
            int bound = SHBindToParent(s._pidls[0], ref iid, out object? parent, out _);
            if (bound < 0 || parent is not IShellFolder folderObject)
            {
                if (parent != null) Marshal.ReleaseComObject(parent);
                s.Error = bound < 0 ? bound : unchecked((int)0x80004002);   // E_NOINTERFACE
                return s;
            }
            s._parent = folderObject;
            s._children = s._pidls.ConvertAll(ILFindLastID).ToArray();
            return s;
        }

        /// <summary>
        /// Ein Objekt der Shell für die Einträge (<paramref name="iid"/>: IContextMenu, IDataObject …); null, wenn es keins gibt (HRESULT in
        /// <see cref="Error"/>). Der Aufrufer gibt es mit <see cref="Marshal.FinalReleaseComObject"/> auf diesem Faden frei.
        /// </summary>
        public object? UiObject(IntPtr owner, Guid iid)
        {
            if (_parent == null) return null;
            int hr = _parent.GetUIObjectOf(owner, (uint)_children.Length, _children, ref iid, IntPtr.Zero, out object? o);
            if (hr >= 0 && o != null) return o;
            if (o != null) Marshal.ReleaseComObject(o);
            Error = hr < 0 ? hr : unchecked((int)0x80004005);   // E_FAIL
            return null;
        }

        /// <summary>
        /// Der Ordner <paramref name="folder"/> selbst (nicht als Eintrag seines übergeordneten Ordners) – für das Menü seiner freien Fläche
        /// (<see cref="ViewObject"/>); scheitert das Auflösen, ist <see cref="Error"/> gesetzt.
        /// </summary>
        public static ShellSelection ForFolder(string folder)
        {
            var s = new ShellSelection();
            int hr = SHParseDisplayName(folder, IntPtr.Zero, out IntPtr pidl, 0, out _);
            if (hr < 0)
            {
                s.Error = hr;
                return s;
            }
            s._pidls.Add(pidl);
            var iid = IidShellFolder;
            hr = SHBindToObject(IntPtr.Zero, pidl, IntPtr.Zero, ref iid, out object? self);
            if (hr < 0 || self is not IShellFolder folderObject)
            {
                if (self != null) Marshal.ReleaseComObject(self);
                s.Error = hr < 0 ? hr : unchecked((int)0x80004002);   // E_NOINTERFACE
                return s;
            }
            s._self = folderObject;
            return s;
        }

        /// <summary>
        /// Ein Objekt der Ansicht des Ordners aus <see cref="ForFolder"/> (<paramref name="iid"/>: IContextMenu = das Menü der freien Fläche);
        /// null, wenn es keins gibt (HRESULT in <see cref="Error"/>). Freigabe wie bei <see cref="UiObject"/>.
        /// </summary>
        public object? ViewObject(IntPtr owner, Guid iid)
        {
            if (_self == null) return null;
            int hr = _self.CreateViewObject(owner, ref iid, out object? o);
            if (hr >= 0 && o != null) return o;
            if (o != null) Marshal.ReleaseComObject(o);
            Error = hr < 0 ? hr : unchecked((int)0x80004005);   // E_FAIL
            return null;
        }

        public void Dispose()
        {
            if (_parent != null) Marshal.FinalReleaseComObject(_parent);
            _parent = null;
            if (_self != null) Marshal.FinalReleaseComObject(_self);
            _self = null;
            foreach (IntPtr p in _pidls) Marshal.FreeCoTaskMem(p);
            _pidls.Clear();
            _children = [];
        }
    }
}
