using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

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

    /// <summary>Gemeinsame COM-Hilfen der Shell (Elemente aus Pfaden).</summary>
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
    }
}
