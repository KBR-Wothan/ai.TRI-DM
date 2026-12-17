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
    /// Zurückholen (<see cref="Restore"/>) überschreibt nie etwas.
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
            FsError err = w != 0 ? Kind(w) : FsError.Other;
            if (err == FsError.Other)
            {
                (FsError e, int win)? probe = Probe(p);
                if (probe != null) return new RecycleFailure(p, probe.Value.e, WinErrors.Message(probe.Value.win));
            }
            string msg = w != 0 ? WinErrors.Message(w) : L.T("Konnte nicht in den Papierkorb verschoben werden");
            return new RecycleFailure(p, err, msg);
        }

        /// <summary>
        /// Art eines Win32-Fehlers beim Papierkorb wie bis 0.7.3: „nicht unterstützt“ (1/50/120) zählt als allgemeiner Fehler, damit der
        /// Öffnen-Versuch weiter klärt, ob die Datei belegt oder gesperrt ist.
        /// </summary>
        internal static FsError Kind(int w) => WinErrors.ToFsError(w) is var e && e == FsError.NotSupported ? FsError.Other : e;

        static (FsError, int)? Probe(string p)
        {
            if (!File.Exists(p)) return null;
            try { using var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.None); return null; }
            catch (UnauthorizedAccessException) { return (FsError.AccessDenied, 5); }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33) { return (FsError.InUse, 32); }
            catch (IOException) { return null; }
        }

        // ---------- Zurückholen ----------
        // Jedes Element im Papierkorb besteht aus zwei Einträgen in <Laufwerk>\$Recycle.Bin\<SID des Benutzers>: "$R<Kennung><Endung>" ist
        // das Element selbst (Datei oder Ordner), "$I<Kennung><Endung>" beschreibt es (Originalpfad, Löschzeit). Zurückgeholt wird direkt
        // über diese Einträge statt über IFileOperation, weil die Shell beim Verschieben keinen Modus "bei Namensgleichheit scheitern" hat:
        // ohne Rückfragen würde sie ein inzwischen entstandenes Element am Originalort ersetzen. Ein Umbenennen ohne Ersetzen
        // (MoveFileEx ohne MOVEFILE_REPLACE_EXISTING) scheitert dagegen atomar, wenn der Platz belegt ist.

        /// <summary>Spielraum für die Löschzeit: Uhr des Aufrufers und Zeitstempel der Shell weichen leicht voneinander ab.</summary>
        static readonly TimeSpan TimeSlack = TimeSpan.FromSeconds(5);
        /// <summary>Größer ist keine $I-Datei (Fassung 2 mit dem längsten Pfad, 32767 Zeichen).</summary>
        const int MaxInfoBytes = 28 + 32768 * 2;
        static readonly WinFileSystem Files = new();

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern void SHChangeNotify(int eventId, uint flags, string? item1, string? item2);
        const int SHCNE_RENAMEITEM = 0x1, SHCNE_RENAMEFOLDER = 0x20000;
        const uint SHCNF_PATHW = 0x5;

        /// <summary>Fände <see cref="Restore"/> ein Element (dieselbe Suche, nichts wird verschoben)? Nicht lesbarer Papierkorb: false.</summary>
        public static bool CanRestore(string originalPath, DateTime recycledAfterUtc)
        {
            try { return Find(originalPath, recycledAfterUtc) != null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }

        public static RecycleFailure? Restore(string originalPath, DateTime recycledAfterUtc)
        {
            (string Info, string Data, string Original)? found;
            try { found = Find(originalPath, recycledAfterUtc); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Failure(originalPath, ex); }
            if (found == null) return new RecycleFailure(originalPath, FsError.NotFound, L.T("Nicht (mehr) im Papierkorb"));
            string wanted = found.Value.Original;   // in der Schreibweise, mit der es gelöscht wurde

            // nie ersetzen: belegt = nichts tun (das Umbenennen unten scheitert zusätzlich atomar, falls der Platz eben erst belegt wurde)
            var occupied = new RecycleFailure(originalPath, FsError.AlreadyExists, WinErrors.Message(183));
            if (Exists(wanted)) return occupied;
            bool isDir = Directory.Exists(found.Value.Data);
            // wie "Wiederherstellen" im Explorer: ein inzwischen fehlender Ordner auf dem Weg wird wieder angelegt
            string? parent = Path.GetDirectoryName(wanted);
            List<string> created = parent != null ? MissingDirs(parent) : new List<string>();
            try
            {
                if (parent != null) Directory.CreateDirectory(parent);
                Files.Rename(found.Value.Data, wanted, replace: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                RemoveIfEmpty(created);
                return Exists(wanted) ? occupied : Failure(originalPath, ex);
            }

            try { File.Delete(found.Value.Info); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // ohne Element zeigt die Shell den Rest nicht mehr an
            SHChangeNotify(isDir ? SHCNE_RENAMEFOLDER : SHCNE_RENAMEITEM, SHCNF_PATHW, found.Value.Data, wanted);   // Explorer-Fenster und Papierkorb auffrischen
            return null;
        }

        /// <summary>
        /// Das Element im Papierkorb, das zurückgeholt würde: unter denen mit diesem Originalpfad und einer Löschzeit ab
        /// <see cref="Threshold"/> das <b>älteste</b> – also das, was der Aufrufer selbst gelöscht hat, nicht eine später am selben Ort
        /// entstandene und anderswo gelöschte Fassung. <c>Original</c> ist der Originalpfad in der gespeicherten Schreibweise.
        /// Null = keines. Nicht lesbarer Papierkorb-Ordner: Ausnahme.
        /// </summary>
        internal static (string Info, string Data, string Original)? Find(string originalPath, DateTime recycledAfterUtc)
        {
            string? wanted = Normalize(originalPath);
            string? bin = wanted != null ? BinDir(wanted) : null;
            if (wanted == null || bin == null || !Directory.Exists(bin)) return null;
            DateTime after = Threshold(recycledAfterUtc);
            bool withoutExtension = Path.GetExtension(wanted).Length == 0;

            (string Info, string Data, string Original, DateTime Deleted)? oldest = null;
            var opt = new EnumerationOptions { AttributesToSkip = 0, MatchType = MatchType.Simple, IgnoreInaccessible = true };
            foreach (string info in Directory.EnumerateFiles(bin, InfoPattern(wanted), opt))
            {
                if (withoutExtension && Path.GetExtension(info).Length != 0) continue;   // gesucht ist ein Name ohne Endung
                var parsed = ReadInfo(info);
                if (parsed == null || parsed.Value.DeletedUtc < after) continue;
                string? stored = Normalize(parsed.Value.Path);
                if (stored == null || !string.Equals(stored, wanted, StringComparison.OrdinalIgnoreCase)) continue;
                string data = Path.Combine(bin, "$R" + Path.GetFileName(info).Substring(2));
                if (!Exists(data)) continue;
                if (oldest == null || parsed.Value.DeletedUtc < oldest.Value.Deleted) oldest = (info, data, stored, parsed.Value.DeletedUtc);
            }
            return oldest == null ? null : (oldest.Value.Info, oldest.Value.Data, oldest.Value.Original);
        }

        /// <summary>
        /// Früheste Löschzeit, die zählt: <paramref name="recycledAfter"/> (Ortszeit wird nach UTC umgerechnet) minus 5 s Spielraum,
        /// nie vor <see cref="DateTime.MinValue"/>.
        /// </summary>
        internal static DateTime Threshold(DateTime recycledAfter)
        {
            DateTime utc = recycledAfter.Kind == DateTimeKind.Local ? recycledAfter.ToUniversalTime() : recycledAfter;
            return utc > DateTime.MinValue + TimeSlack ? utc - TimeSlack : DateTime.MinValue;
        }

        /// <summary>
        /// Suchmuster für die $I-Dateien: Die Shell hängt die Endung des Originalnamens an die Kennung an, also müssen nur die mit
        /// derselben Endung gelesen werden (ohne Endung: alle "$I*", gelesen werden dann nur die ohne Endung).
        /// </summary>
        internal static string InfoPattern(string originalPath) => "$I*" + Path.GetExtension(originalPath);

        /// <summary>Ordner auf dem Weg zu <paramref name="dir"/>, die es noch nicht gibt – der tiefste zuerst.</summary>
        static List<string> MissingDirs(string dir)
        {
            var missing = new List<string>();
            for (string? d = dir; !string.IsNullOrEmpty(d) && !Directory.Exists(d); d = Path.GetDirectoryName(d)) missing.Add(d);
            return missing;
        }

        /// <summary>Entfernt selbst angelegte Ordner wieder (der tiefste zuerst), aber nur, solange sie leer sind.</summary>
        static void RemoveIfEmpty(List<string> created)
        {
            foreach (string d in created)
            {
                try { Directory.Delete(d, recursive: false); }
                catch (DirectoryNotFoundException) { }   // gar nicht erst entstanden
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }   // nicht leer: darüber erst recht nicht
            }
        }

        /// <summary>Ursache aus einer Ausnahme beim Zurückholen.</summary>
        static RecycleFailure Failure(string originalPath, Exception ex)
        {
            if (ex is FsException fe) return new RecycleFailure(originalPath, fe.Error, fe.Message);
            if (ex is UnauthorizedAccessException) return new RecycleFailure(originalPath, FsError.AccessDenied, WinErrors.Message(5));
            int w = ShellNative.Win32From(ex.HResult);
            return w != 0
                ? new RecycleFailure(originalPath, Kind(w), WinErrors.Message(w))
                : new RecycleFailure(originalPath, FsError.Other, L.T("Konnte nicht aus dem Papierkorb zurückgeholt werden"));
        }

        /// <summary>Voller Pfad ohne abschließenden Trenner; null, wenn er sich nicht bilden lässt.</summary>
        static string? Normalize(string path)
        {
            try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        }

        /// <summary>Papierkorb-Ordner des angemeldeten Benutzers auf dem Laufwerk des Pfads; null ohne Laufwerksbuchstaben (UNC).</summary>
        static string? BinDir(string path)
        {
            string? root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
            string? sid = me.User?.Value;
            return sid == null ? null : Path.Combine(root, "$Recycle.Bin", sid);
        }

        static (string Path, DateTime DeletedUtc)? ReadInfo(string infoFile)
        {
            try
            {
                using var fs = new FileStream(infoFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length > MaxInfoBytes) return null;
                var data = new byte[fs.Length];
                fs.ReadExactly(data);
                return ParseInfo(data);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }

        /// <summary>
        /// Liest eine $I-Datei. Fassung 1 (bis Windows 8.1): Kennung 1, Größe, Löschzeit (FILETIME, UTC), Pfad mit fester Länge von
        /// 260 Zeichen. Fassung 2 (ab Windows 10): Kennung 2, Größe, Löschzeit, Länge des Pfads in Zeichen samt Endnull, Pfad.
        /// Null bei unbekannter Fassung oder kaputtem Inhalt.
        /// </summary>
        internal static (string Path, DateTime DeletedUtc)? ParseInfo(byte[] data)
        {
            if (data.Length < 24) return null;
            long version = BitConverter.ToInt64(data, 0);
            long fileTime = BitConverter.ToInt64(data, 16);
            string raw;
            if (version == 1)
            {
                if (data.Length < 24 + 520) return null;
                raw = Encoding.Unicode.GetString(data, 24, 520);
            }
            else if (version == 2)
            {
                if (data.Length < 28) return null;
                int chars = BitConverter.ToInt32(data, 24);
                if (chars <= 0 || chars > (data.Length - 28) / 2) return null;
                raw = Encoding.Unicode.GetString(data, 28, chars * 2);
            }
            else return null;
            int end = raw.IndexOf('\0');
            string path = end >= 0 ? raw.Substring(0, end) : raw;
            if (path.Length == 0 || fileTime < 0) return null;
            try { return (path, DateTime.FromFileTimeUtc(fileTime)); }
            catch (ArgumentOutOfRangeException) { return null; }
        }
    }
}
