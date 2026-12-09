using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;

namespace Aitri.Platform.Windows
{
    /// <summary>Papierkorb über IFileOperation (FOFX_RECYCLEONDELETE), ohne Rückfragen und Fortschrittsfenster der Shell.</summary>
    [SupportedOSPlatform("windows")]
    static class WinRecycleBin
    {
        // Reihenfolge der Methoden entspricht der vtable von IFileOperation; nicht benutzte Methoden stehen nur als Platzhalter da.
        [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileOperation
        {
            uint Advise([MarshalAs(UnmanagedType.IUnknown)] object? sink);
            void Unadvise(uint cookie);
            void SetOperationFlags(uint flags);
            void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
            void SetProgressDialog([MarshalAs(UnmanagedType.IUnknown)] object? dialog);
            void SetProperties([MarshalAs(UnmanagedType.IUnknown)] object? props);
            void SetOwnerWindow(IntPtr owner);
            void ApplyPropertiesToItem(IShellItem item);
            void ApplyPropertiesToItems([MarshalAs(UnmanagedType.IUnknown)] object? items);
            void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName, [MarshalAs(UnmanagedType.IUnknown)] object? sink);
            void RenameItems([MarshalAs(UnmanagedType.IUnknown)] object? items, [MarshalAs(UnmanagedType.LPWStr)] string newName);
            void MoveItem(IShellItem item, IShellItem dest, [MarshalAs(UnmanagedType.LPWStr)] string newName, [MarshalAs(UnmanagedType.IUnknown)] object? sink);
            void MoveItems([MarshalAs(UnmanagedType.IUnknown)] object? items, IShellItem dest);
            void CopyItem(IShellItem item, IShellItem dest, [MarshalAs(UnmanagedType.LPWStr)] string newName, [MarshalAs(UnmanagedType.IUnknown)] object? sink);
            void CopyItems([MarshalAs(UnmanagedType.IUnknown)] object? items, IShellItem dest);
            void DeleteItem(IShellItem item, [MarshalAs(UnmanagedType.IUnknown)] object? sink);
            void DeleteItems([MarshalAs(UnmanagedType.IUnknown)] object? items);
            uint NewItem(IShellItem dest, uint attrs, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string template, [MarshalAs(UnmanagedType.IUnknown)] object? sink);
            void PerformOperations();
            [return: MarshalAs(UnmanagedType.Bool)] bool GetAnyOperationsAborted();
        }

        const uint FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOFX_RECYCLEONDELETE = 0x00080000;
        static readonly Guid ClsidFileOperation = new("3AD05575-8857-4850-9277-11B85BDB8E09");

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern uint GetDriveTypeW(string root);

        public static bool CanRecycle(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length > 260) return false;
            string? root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return false;   // UNC: kein Papierkorb
            return GetDriveTypeW(root) == 3;   // DRIVE_FIXED; Netz-, Wechsel-, optische und RAM-Laufwerke haben keinen
        }

        public static void Recycle(IReadOnlyList<string> paths)
        {
            // Ohne diese Prüfung würde die Shell bei fehlendem Papierkorb ohne Rückfrage endgültig löschen.
            foreach (string p in paths)
                if (!CanRecycle(p)) throw new FsException(FsError.Other, p, L.T("Für diesen Ort gibt es keinen Papierkorb"));

            Exception? failure = null;
            // IFileOperation gehört in ein Einzelthread-Apartment
            var t = new Thread(() =>
            {
                try { RecycleCore(paths); }
                catch (Exception ex) { failure = ex; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            if (failure is FsException) throw failure;
            if (failure != null) throw new FsException(FsError.Other, paths.Count > 0 ? paths[0] : "", L.T("Konnte nicht in den Papierkorb verschoben werden"));
        }

        static void RecycleCore(IReadOnlyList<string> paths)
        {
            var op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidFileOperation)!)!;
            try
            {
                op.SetOperationFlags(FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_ALLOWUNDO | FOFX_RECYCLEONDELETE);
                foreach (string p in paths)
                {
                    int hr = ShellNative.TryCreateItem(p, out object? item);
                    if (hr != 0 || item == null)
                    {
                        int w = ShellNative.Win32From(hr);
                        throw WinErrors.Make(w != 0 ? w : 2, p);
                    }
                    try { op.DeleteItem((IShellItem)item, null); }
                    finally { Marshal.ReleaseComObject(item); }
                }
                op.PerformOperations();
            }
            finally { Marshal.ReleaseComObject(op); }

            // Die Shell meldet Einzelfehler nur über die Fortschrittsmeldung; was noch da ist, wurde nicht entfernt.
            foreach (string p in paths)
                if (File.Exists(p) || Directory.Exists(p))
                    throw new FsException(FsError.Other, p, L.T("Konnte nicht in den Papierkorb verschoben werden"));
        }
    }
}
