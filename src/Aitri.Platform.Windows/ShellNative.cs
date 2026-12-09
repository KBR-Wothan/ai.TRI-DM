using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Aitri.Platform.Windows
{
    /// <summary>Gemeinsame COM-Hilfen der Shell (Elemente aus Pfaden).</summary>
    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem { }

    [SupportedOSPlatform("windows")]
    static class ShellNative
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr bindCtx, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? item);

        static readonly Guid IidShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

        /// <summary>Shell-Element zu einem vorhandenen Pfad; HRESULT 0 = Erfolg. Der Aufrufer gibt es mit Marshal.ReleaseComObject frei.</summary>
        public static int TryCreateItem(string path, out object? item)
        {
            var iid = IidShellItem;
            return SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item);
        }

        /// <summary>Win32-Fehlernummer aus einem HRESULT (0, wenn es kein Win32-Fehler ist).</summary>
        public static int Win32From(int hresult) => (hresult & 0x7FFF0000) == 0x00070000 ? hresult & 0xFFFF : 0;
    }
}
