using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Aitri.Platform.Windows
{
    /// <summary>
    /// Papierkorb über IFileOperation (FOFX_RECYCLEONDELETE), ohne Rückfragen und Fortschrittsfenster der Shell.
    /// Endgültig gelöscht wird nie: Was die Shell nicht in den Papierkorb legen würde (Papierkorb für das Laufwerk
    /// abgeschaltet, Element größer als der Papierkorb, kein Papierkorb am Ort, Pfad zu lang), wird vorab erkannt und gar
    /// nicht erst an die Shell gegeben, weil diese es mit FOF_NOCONFIRMATION sonst ohne Rückfrage löschen würde.
    /// </summary>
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
        const string BitBucketKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket";
        const string PolicyKey = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern uint GetDriveTypeW(string root);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetVolumeNameForVolumeMountPointW(string root, StringBuilder name, int len);

        public static bool CanRecycle(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length > 260) return false;
            string? root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return false;   // UNC: kein Papierkorb
            return GetDriveTypeW(root) == 3;   // DRIVE_FIXED; Netz-, Wechsel-, optische und RAM-Laufwerke haben keinen
        }

        /// <summary>Papierkorb des Laufwerks abgeschaltet ("Dateien sofort löschen") oder per Richtlinie verboten.</summary>
        internal static bool IsDisabled(uint? nukeOnDelete, bool policyForbids) => policyForbids || nukeOnDelete == 1;

        /// <summary>
        /// Fassungsvermögen des Papierkorbs in Byte: der eingestellte Wert (MB), sonst vorsichtig 5 % des Laufwerks (weniger als
        /// der Windows-Vorgabewert, es wird also höchstens zu viel verweigert). Null = unbekannt, dann wird verweigert.
        /// </summary>
        internal static long? CapacityBytes(uint? maxCapacityMb, long? volumeTotalBytes)
            => maxCapacityMb is not null ? (long)maxCapacityMb.Value * 1024 * 1024
             : volumeTotalBytes is > 0 ? volumeTotalBytes.Value / 20
             : null;

        /// <summary>Passt ein Element dieser Größe in den Papierkorb? Ohne bekanntes Fassungsvermögen: nein.</summary>
        internal static bool FitsBin(long size, long? capacityBytes) => capacityBytes is not null && size <= capacityBytes.Value;

        /// <summary>"{GUID}" aus \?\Volume{GUID}\; null, wenn der Name nicht so aussieht.</summary>
        internal static string? ParseVolumeGuid(string? volumeName)
        {
            if (volumeName == null) return null;
            int a = volumeName.IndexOf('{'), b = volumeName.IndexOf('}');
            return a >= 0 && b > a + 1 ? volumeName.Substring(a, b - a + 1) : null;
        }

        public static IReadOnlyList<RecycleFailure> Recycle(IReadOnlyList<string> paths)
        {
            var failures = new List<RecycleFailure>();
            var todo = new List<string>();
            foreach (string p in paths)
            {
                if (string.IsNullOrEmpty(p) || !Exists(p)) continue;   // schon weg = erledigt (so ist eine Wiederholung ungefährlich)
                RecycleFailure? veto = Veto(p);
                if (veto != null) failures.Add(veto); else todo.Add(p);
            }
            if (todo.Count == 0) return failures;

            Dictionary<string, int> hrs = new(StringComparer.OrdinalIgnoreCase);
            
            Exception? fatal = null;
            // IFileOperation und die Rückmeldungen gehören in ein Einzelthread-Apartment
            var t = new Thread(() =>
            {
                try { RunShell(todo, hrs); }
                catch (Exception ex) { fatal = ex; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            if (fatal is FsException) throw fatal;
            if (fatal != null) throw new FsException(FsError.Other, todo[0], L.T("Konnte nicht in den Papierkorb verschoben werden"));

            // Was noch da ist, kam nicht in den Papierkorb; Ursache je Element aus der Rückmeldung der Shell.
            foreach (string p in todo)
                if (Exists(p))
                {
                    hrs.TryGetValue(p, out int hr);
                    failures.Add(Classify(p, hr));
                }
            return failures;
        }

        static bool Exists(string p) => File.Exists(p) || Directory.Exists(p);

        /// <summary>Gründe, das Element gar nicht erst der Shell zu geben. Null = darf in den Papierkorb.</summary>
        static RecycleFailure? Veto(string p)
        {
            if (p.Length > 260) return new RecycleFailure(p, FsError.PathTooLong, WinErrors.Message(206));
            if (!CanRecycle(p)) return new RecycleFailure(p, FsError.Other, L.T("Für diesen Ort gibt es keinen Papierkorb"));
            string tooBig = L.T("Passt nicht in den Papierkorb – bitte endgültig löschen, wenn gewollt.");
            try
            {
                string root = Path.GetPathRoot(p)!;
                var vol = new StringBuilder(64);
                // Ohne Laufwerkskennung sind die Einstellungen des Papierkorbs unbekannt: nicht riskieren
                string? guid = GetVolumeNameForVolumeMountPointW(root, vol, vol.Capacity) ? ParseVolumeGuid(vol.ToString()) : null;
                if (guid == null) return new RecycleFailure(p, FsError.Other, tooBig);
                uint? nuke = null, max = null;
                using (var k = Registry.CurrentUser.OpenSubKey(BitBucketKey + @"\Volume\" + guid))
                {
                    nuke = (k?.GetValue("NukeOnDelete") as int?) is int n ? (uint)n : null;
                    max = (k?.GetValue("MaxCapacity") as int?) is int m && m > 0 ? (uint)m : null;
                }
                if (IsDisabled(nuke, PolicyForbidsRecycling())) return new RecycleFailure(p, FsError.Other, tooBig);
                long? capacity = CapacityBytes(max, new DriveInfo(root).TotalSize);
                if (capacity == null || !FitsBin(SizeUpTo(p, capacity.Value + 1), capacity)) return new RecycleFailure(p, FsError.Other, tooBig);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Einstellungen oder Größe nicht lesbar: lieber liegen lassen als riskieren, dass ohne Rückfrage gelöscht wird
                return new RecycleFailure(p, FsError.Other, tooBig);
            }
            return null;
        }

        static bool PolicyForbidsRecycling()
        {
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var k = hive.OpenSubKey(PolicyKey);
                if (k?.GetValue("NoRecycleFiles") is int v && v != 0) return true;
            }
            return false;
        }

        /// <summary>Größe eines Elements, aber höchstens bis <paramref name="limit"/> gezählt (große Ordner nicht ganz durchlaufen).</summary>
        static long SizeUpTo(string p, long limit)
        {
            if (File.Exists(p)) return new FileInfo(p).Length;
            long sum = 0;
            var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (string f in Directory.EnumerateFiles(p, "*", opt))
            {
                try { sum += new FileInfo(f).Length; } catch (IOException) { }
                if (sum >= limit) break;
            }
            return sum;
        }

        /// <summary>
        /// Je Pfad ein eigener Aufruf: So gehört ein Fehler (HRESULT von PerformOperations) genau einem Pfad, und ein
        /// gescheiterter Pfad hält die übrigen nicht auf. Ob etwas im Papierkorb gelandet ist, entscheidet am Ende, ob es noch da ist.
        /// </summary>
        static void RunShell(List<string> todo, Dictionary<string, int> hrs)
        {
            IFileOperation op;
            try { op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidFileOperation)!)!; }
            catch (Exception ex) when (ex is COMException or InvalidCastException or TypeLoadException)
            {
                throw new FsException(FsError.Other, todo[0], L.T("Konnte nicht in den Papierkorb verschoben werden"));
            }
            try
            {
                op.SetOperationFlags(FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_ALLOWUNDO | FOFX_RECYCLEONDELETE);
                foreach (string p in todo)
                {
                    int hr = ShellNative.TryCreateItem(p, out object? item);
                    if (hr != 0 || item == null) { hrs[p] = hr; continue; }
                    try
                    {
                        op.DeleteItem((IShellItem)item, null);
                        op.PerformOperations();
                    }
                    catch (COMException ex) { hrs[p] = ex.HResult; }
                    finally { Marshal.ReleaseComObject(item); }
                }
            }
            finally { Marshal.ReleaseComObject(op); }
        }

        /// <summary>Ordnet das HRESULT einer Ursache zu; ist es nicht eindeutig, entscheidet ein Öffnen-Versuch (belegt/Zugriff verweigert).</summary>
        static RecycleFailure Classify(string p, int hr)
        {
            int w = ShellNative.Win32From(hr);
            FsError err = w != 0 ? WinErrors.ToFsError(w) : FsError.Other;
            if (err == FsError.Other)
            {
                (FsError e, int win)? probe = Probe(p);
                if (probe != null) return new RecycleFailure(p, probe.Value.e, WinErrors.Message(probe.Value.win));
            }
            string msg = w != 0 ? WinErrors.Message(w) : L.T("Konnte nicht in den Papierkorb verschoben werden");
            return new RecycleFailure(p, err, msg);
        }

        static (FsError, int)? Probe(string p)
        {
            if (!File.Exists(p)) return null;
            try { using var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.None); return null; }
            catch (UnauthorizedAccessException) { return (FsError.AccessDenied, 5); }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33) { return (FsError.InUse, 32); }
            catch (IOException) { return null; }
        }
    }
}
