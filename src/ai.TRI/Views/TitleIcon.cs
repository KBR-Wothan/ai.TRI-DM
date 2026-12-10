using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Aitri.Views
{
    /// <summary>
    /// Das Programmzeichen links in der Titelleiste, 16 × 16. Bei 125–200 % Anzeigegröße kommt die Datei mit den passenden Pixeln
    /// (aitri-symbol-16/20/24/32.png aus assets/logo), damit es scharf bleibt; ändert sich die Skalierung (anderer Bildschirm), wird neu
    /// gewählt. Gehört zur Zieh-Fläche (nimmt keine Klicks an).
    /// </summary>
    public sealed class TitleIcon : Image
    {
        const double Size = 16;
        static readonly int[] Pixels = { 16, 20, 24, 32 };
        static readonly Dictionary<int, Bitmap> Bitmaps = new();   // nur UI-Thread
        TopLevel? _top;

        public TitleIcon()
        {
            Width = Size;
            Height = Size;
            IsHitTestVisible = false;
            RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
            Source = Load(PixelsFor(1));
        }

        /// <summary>Kleinste vorhandene Datei, die 16 Punkte bei dieser Skalierung deckt; darüber die größte (32 px).</summary>
        public static int PixelsFor(double scaling)
        {
            double need = Size * scaling;
            foreach (int p in Pixels)
                if (p >= need - 0.01) return p;
            return Pixels[^1];
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _top = TopLevel.GetTopLevel(this);
            if (_top != null) _top.ScalingChanged += OnScalingChanged;
            OnScalingChanged(null, EventArgs.Empty);
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            if (_top != null) _top.ScalingChanged -= OnScalingChanged;
            _top = null;
        }

        void OnScalingChanged(object? sender, EventArgs e) => Source = Load(PixelsFor(_top?.RenderScaling ?? 1));

        /// <summary>Eingebettete Datei (AvaloniaResource, im csproj aus assets/logo verlinkt); einmal geladen, dann behalten (wenige KB).</summary>
        static Bitmap Load(int pixels)
        {
            if (!Bitmaps.TryGetValue(pixels, out Bitmap? b))
            {
                using var s = AssetLoader.Open(new Uri(@"avares://ai.TRI/Assets/aitri-symbol-" + pixels + @".png"));
                Bitmaps[pixels] = b = new Bitmap(s);
            }
            return b;
        }
    }
}
