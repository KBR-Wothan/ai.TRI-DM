using System;
using Avalonia;
using Avalonia.Controls;

namespace Aitri.Views
{
    /// <summary>
    /// Zeigt sein Kind in voller Breite und richtet es rechts aus, wenn es nicht passt: bei einem langen Pfad bleibt das Ende (der
    /// aktuelle Ordner) sichtbar, der Anfang wird abgeschnitten (zusammen mit ClipToBounds).
    /// </summary>
    public sealed class TailPanel : Panel
    {
        protected override Size MeasureOverride(Size availableSize)
        {
            double w = 0, h = 0;
            foreach (Control c in Children)
            {
                c.Measure(new Size(double.PositiveInfinity, availableSize.Height));
                w = Math.Max(w, c.DesiredSize.Width);
                h = Math.Max(h, c.DesiredSize.Height);
            }
            return new Size(double.IsFinite(availableSize.Width) ? Math.Min(w, availableSize.Width) : w, h);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            foreach (Control c in Children)
            {
                double w = c.DesiredSize.Width;
                c.Arrange(new Rect(Math.Min(0, finalSize.Width - w), 0, w, finalSize.Height));
            }
            return finalSize;
        }
    }
}
