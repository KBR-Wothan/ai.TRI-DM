using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;

namespace Aitri.Platform.Windows
{
    /// <summary>
    /// Die Dialoge „Eigenschaften“ und „Öffnen mit“ des Explorers. Beide brauchen einen STA-Thread: der Aufruf läuft auf einem eigenen,
    /// damit weder der UI-Thread noch ein Thread des Pools (MTA) blockiert bzw. falsch eingerichtet ist.
    /// </summary>
    [SupportedOSPlatform("windows")]
    static class WinSystemDialogs
    {
        const uint SHOP_FILEPATH = 0x2;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern bool SHObjectProperties(IntPtr hwnd, uint shopObjectType, string pszObjectName, string? pszPropertyPage);

        [Flags]
        enum OpenAsFlags : uint
        {
            AllowRegistration = 0x1,
            RegisterExt = 0x2,
            Exec = 0x4,
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct OpenAsInfo
        {
            public string pcszFile;
            public string? pcszClass;
            public OpenAsFlags oaifInFlags;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int SHOpenWithDialog(IntPtr hwndParent, ref OpenAsInfo poainfo);

        const int ErrorCancelled = unchecked((int)0x800704C7);

        /// <summary>Eigenschaften-Dialog; er läuft in einem Thread der Shell weiter, dieser Aufruf kehrt sofort zurück.</summary>
        public static void Properties(string path)
            => OnSta(() =>
            {
                if (!SHObjectProperties(IntPtr.Zero, SHOP_FILEPATH, path, null)) throw WinErrors.Make(Marshal.GetLastPInvokeError() is var e and not 0 ? e : 2, path);
            });

        /// <summary>„Öffnen mit“: wartet, bis der Dialog zu ist; das gewählte Programm öffnet die Datei. Abbrechen ist kein Fehler.</summary>
        public static void OpenWith(string path)
            => OnSta(() =>
            {
                var info = new OpenAsInfo { pcszFile = path, oaifInFlags = OpenAsFlags.AllowRegistration | OpenAsFlags.RegisterExt | OpenAsFlags.Exec };
                int hr = SHOpenWithDialog(IntPtr.Zero, ref info);
                if (hr < 0 && hr != ErrorCancelled) throw WinErrors.Make((hr & 0xFFFF0000) == 0x80070000 ? hr & 0xFFFF : hr, path);
            });

        static void OnSta(Action action)
        {
            Exception? error = null;
            var t = new Thread(() =>
            {
                try { action(); }
                catch (Exception e) { error = e; }
            }) { IsBackground = true, Name = @"Shell-Dialog" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            if (error != null) throw error;
        }
    }
}
