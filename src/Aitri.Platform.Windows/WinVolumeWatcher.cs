using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;

namespace Aitri.Platform.Windows
{
    /// <summary>
    /// Laufwerksmeldungen unter Windows (Spec 4.11, U20): ein unsichtbares Fenster auf einem eigenen Hintergrund-Thread empfängt
    /// <c>WM_DEVICECHANGE</c>; bei <c>DBT_DEVICEARRIVAL</c> eines Datenträgers (<c>DBT_DEVTYP_VOLUME</c>) kommt je Buchstabe der Maske ein
    /// <see cref="Arrived"/> (auf diesem Thread). Netzlaufwerke (<c>DBTF_NET</c>) nicht.
    /// <para>Das Fenster ist ein verborgenes Fenster oberster Ebene, kein reines Nachrichtenfenster (<c>HWND_MESSAGE</c>): Windows schickt
    /// <c>DBT_DEVTYP_VOLUME</c> nur als Rundsendung an Fenster oberster Ebene, und Rundsendungen erreichen reine Nachrichtenfenster nicht. Es wird
    /// nie gezeigt (kein <c>WS_VISIBLE</c>, Werkzeugfenster ohne Eintrag in der Taskleiste).</para>
    /// <see cref="Stop"/> schließt Fenster und Thread; <see cref="Start"/> danach beginnt neu.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class WinVolumeWatcher : IVolumeWatcher, IDisposable
    {
        const uint WM_DESTROY = 0x0002, WM_CLOSE = 0x0010, WM_DEVICECHANGE = 0x0219;
        const int DBT_DEVICEARRIVAL = 0x8000;
        const uint DBT_DEVTYP_VOLUME = 0x00000002;
        const ushort DBTF_NET = 0x0002;
        const uint WS_EX_TOOLWINDOW = 0x00000080, WS_POPUP = 0x80000000;

        readonly object _lock = new();
        readonly WndProc _proc;   // hält den Rückruf für das Fenster am Leben
        Thread? _thread;
        IntPtr _hwnd;
        bool _stopping;

        public WinVolumeWatcher() => _proc = Proc;

        public event Action<string>? Arrived;

        /// <summary>Läuft der Thread mit dem Fenster (für Tests)?</summary>
        internal bool IsRunning
        {
            get { lock (_lock) return _thread is { IsAlive: true }; }
        }

        /// <summary>Die Wurzeln der Laufwerke einer Maske (<c>dbcv_unitmask</c>): Bit 0 = <c>A:\</c>, Bit 25 = <c>Z:\</c>.</summary>
        internal static IReadOnlyList<string> Roots(uint unitMask)
        {
            var list = new List<string>();
            for (int i = 0; i < 26; i++)
                if ((unitMask & (1u << i)) != 0) list.Add((char)('A' + i) + @":\");
            return list;
        }

        public void Start()
        {
            Thread? old;
            lock (_lock)
            {
                if (_thread is { IsAlive: true } && !_stopping) return;
                old = _thread;
            }
            old?.Join(TimeSpan.FromSeconds(5));   // ein eben gestoppter Thread räumt erst auf
            var ready = new ManualResetEventSlim(false);
            lock (_lock)
            {
                if (_thread != old && _thread is { IsAlive: true }) return;   // inzwischen von einem anderen Aufruf gestartet
                _stopping = false;
                _thread = new Thread(() => Loop(ready)) { IsBackground = true, Name = @"aitri-volumes" };
                _thread.Start();
            }
            // kurz warten, bis das Fenster steht: ein Stop gleich danach findet es dann sicher
            ready.Wait(TimeSpan.FromSeconds(5));
        }

        public void Stop()
        {
            Thread? t;
            lock (_lock)
            {
                _stopping = true;
                t = _thread;
                if (_hwnd != IntPtr.Zero) PostMessageW(_hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            }
            if (t != null && t != Thread.CurrentThread) t.Join(TimeSpan.FromSeconds(5));
        }

        public void Dispose() => Stop();

        void Loop(ManualResetEventSlim ready)
        {
            IntPtr hwnd = IntPtr.Zero;
            string cls = @"aitri-volumes-" + Guid.NewGuid().ToString("N");
            IntPtr inst = GetModuleHandleW(null);
            bool registered = false;
            try
            {
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                    hInstance = inst,
                    lpszClassName = cls,
                };
                if (RegisterClassExW(ref wc) == 0)
                {
                    Trace.TraceWarning(@"WinVolumeWatcher: Fensterklasse nicht angelegt: " + Marshal.GetLastWin32Error());
                    return;
                }
                registered = true;
                hwnd = CreateWindowExW(WS_EX_TOOLWINDOW, cls, @"", WS_POPUP, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
                if (hwnd == IntPtr.Zero)
                {
                    Trace.TraceWarning(@"WinVolumeWatcher: Fenster nicht angelegt: " + Marshal.GetLastWin32Error());
                    return;
                }
                lock (_lock)
                {
                    _hwnd = hwnd;
                    if (_stopping) PostMessageW(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                }
            }
            catch (Exception x)
            {
                // bewusst jede Ausnahme: ohne Laufwerksmeldungen läuft der Rest weiter
                Trace.TraceWarning(@"WinVolumeWatcher: Start gescheitert: " + x.GetType().Name);
            }
            finally
            {
                ready.Set();
                if (hwnd == IntPtr.Zero && registered) UnregisterClassW(cls, inst);
            }
            if (hwnd == IntPtr.Zero) return;
            while (GetMessageW(out MSG m, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref m);
                DispatchMessageW(ref m);
            }
            lock (_lock)
                if (_hwnd == hwnd) _hwnd = IntPtr.Zero;
            UnregisterClassW(cls, inst);
        }

        IntPtr Proc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                switch (msg)
                {
                    case WM_DEVICECHANGE:
                        if ((int)(long)wParam == DBT_DEVICEARRIVAL && lParam != IntPtr.Zero) OnArrival(lParam);
                        return (IntPtr)1;   // TRUE: Meldung angenommen
                    case WM_CLOSE:
                        DestroyWindow(hwnd);
                        return IntPtr.Zero;
                    case WM_DESTROY:
                        PostQuitMessage(0);
                        return IntPtr.Zero;
                }
            }
            catch (Exception x)
            {
                // bewusst jede Ausnahme: eine Ausnahme darf nie über die Grenze zu Windows gehen
                Trace.TraceWarning(@"WinVolumeWatcher: Nachricht nicht verarbeitet: " + x.GetType().Name);
                return IntPtr.Zero;
            }
            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }

        void OnArrival(IntPtr lParam)
        {
            DEV_BROADCAST_HDR hdr = Marshal.PtrToStructure<DEV_BROADCAST_HDR>(lParam);
            if (hdr.dbch_devicetype != DBT_DEVTYP_VOLUME) return;
            DEV_BROADCAST_VOLUME vol = Marshal.PtrToStructure<DEV_BROADCAST_VOLUME>(lParam);
            if ((vol.dbcv_flags & DBTF_NET) != 0) return;   // Netzlaufwerk: nie
            lock (_lock)
                if (_stopping) return;
            foreach (string root in Roots(vol.dbcv_unitmask))
            {
                try { Arrived?.Invoke(root); }
                catch (Exception x)
                {
                    // bewusst jede Ausnahme: der Empfänger darf den Thread nicht beenden
                    Trace.TraceWarning(@"WinVolumeWatcher: Empfänger gescheitert: " + x.GetType().Name);
                }
            }
        }

        // ------------------------------------------------------------ Win32

        delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        struct DEV_BROADCAST_HDR
        {
            public uint dbch_size;
            public uint dbch_devicetype;
            public uint dbch_reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct DEV_BROADCAST_VOLUME
        {
            public uint dbcv_size;
            public uint dbcv_devicetype;
            public uint dbcv_reserved;
            public uint dbcv_unitmask;
            public ushort dbcv_flags;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WNDCLASSEXW
        {
            public uint cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string? lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
            public uint lPrivate;
        }

        const string U32 = @"user32.dll";

        [DllImport(U32, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport(U32, CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);

        [DllImport(U32, CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h,
            IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport(U32, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport(U32, CharSet = CharSet.Unicode, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool UnregisterClassW(string className, IntPtr instance);

        [DllImport(U32, ExactSpelling = true)]
        static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport(U32, ExactSpelling = true)]
        static extern int GetMessageW(out MSG msg, IntPtr hWnd, uint min, uint max);

        [DllImport(U32, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool TranslateMessage(ref MSG msg);

        [DllImport(U32, ExactSpelling = true)]
        static extern IntPtr DispatchMessageW(ref MSG msg);

        [DllImport(U32, ExactSpelling = true)]
        static extern void PostQuitMessage(int exitCode);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern IntPtr GetModuleHandleW(string? moduleName);
    }
}
