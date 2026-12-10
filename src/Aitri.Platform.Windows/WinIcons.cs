using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Aitri.Platform.Windows
{
    /// <summary>Symbole der Shell als PNG. Zwischengespeichert wird je Endung, nur .exe/.lnk/.ico haben je Datei ein eigenes Symbol.</summary>
    [SupportedOSPlatform("windows")]
    sealed class WinIcons
    {
        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbitmap);
        }

        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAP
        {
            public int bmType, bmWidth, bmHeight, bmWidthBytes;
            public ushort bmPlanes, bmBitsPixel;
            public IntPtr bmBits;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [DllImport("gdi32.dll")] static extern int GetObjectW(IntPtr h, int cb, out BITMAP bm);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bmi, uint usage);

        const int SIIGBF_ICONONLY = 0x4, MaxCache = 2000;
        readonly ConcurrentDictionary<string, byte[]> cache = new(StringComparer.Ordinal);

        public byte[]? IconPng(string path, bool isDir, int size)
        {
            if (string.IsNullOrEmpty(path) || size <= 0) return null;
            string ext = isDir ? "" : Path.GetExtension(path).ToLowerInvariant();
            bool perFile = !isDir && ext is ".exe" or ".lnk" or ".ico";
            string key = (isDir ? "d|" : perFile ? "f|" + path.ToLowerInvariant() + "|" : "e|" + ext + "|") + size;
            if (cache.TryGetValue(key, out var hit)) return hit;

            byte[]? png = Render(path, size);
            if (png == null) return null;   // Fehlschläge nicht merken: der Ordner kann später wieder da sein
            if (cache.Count >= MaxCache) cache.Clear();
            cache[key] = png;
            return png;
        }

        static byte[]? Render(string path, int size)
        {
            object? item = null;
            IntPtr hbm = IntPtr.Zero;
            try
            {
                if (ShellNative.TryCreateItem(path, out item) != 0) return null;
                if (item is not IShellItemImageFactory factory) return null;
                if (factory.GetImage(new SIZE { cx = size, cy = size }, SIIGBF_ICONONLY, out hbm) != 0 || hbm == IntPtr.Zero) return null;
                return ToPng(hbm);
            }
            finally
            {
                if (hbm != IntPtr.Zero) DeleteObject(hbm);
                if (item != null) Marshal.ReleaseComObject(item);
            }
        }

        static byte[]? ToPng(IntPtr hbm)
        {
            if (GetObjectW(hbm, Marshal.SizeOf<BITMAP>(), out BITMAP bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight <= 0) return null;
            int w = bm.bmWidth, h = bm.bmHeight;
            var hdr = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };   // negative Höhe: von oben nach unten
            var px = new byte[w * h * 4];
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return null;
            try { if (GetDIBits(dc, hbm, 0, (uint)h, px, ref hdr, 0) == 0) return null; }
            finally { DeleteDC(dc); }

            // BGRA (vormultipliziert) -> RGBA (nicht vormultipliziert); ohne jeden Alphawert ist das Bild undurchsichtig
            bool anyAlpha = false;
            for (int i = 3; i < px.Length; i += 4) if (px[i] != 0) { anyAlpha = true; break; }
            for (int i = 0; i < px.Length; i += 4)
            {
                byte b = px[i], g = px[i + 1], r = px[i + 2], a = anyAlpha ? px[i + 3] : (byte)255;
                if (a != 0 && a != 255) { r = (byte)Math.Min(255, r * 255 / a); g = (byte)Math.Min(255, g * 255 / a); b = (byte)Math.Min(255, b * 255 / a); }
                px[i] = r; px[i + 1] = g; px[i + 2] = b; px[i + 3] = a;
            }
            return PngEncoder.Encode(w, h, px);
        }
    }
}
