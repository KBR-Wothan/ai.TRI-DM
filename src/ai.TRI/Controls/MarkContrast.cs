using System;
using System.Collections.Generic;
using Avalonia.Media;

namespace Aitri.Controls
{
    /// <summary>
    /// Kontrast des Häkchens in der Akzentdarstellung (R7): mindestens 3:1 (WCAG, Nicht-Text-Kontrast) gegen jeden Grund, auf dem es steht –
    /// bei jeder Akzentfarbe des Systems. Reicht die aus der Akzentfarbe abgeleitete Farbe nicht (sehr helle, sehr dunkle oder graue Akzente),
    /// wird sie in kleinen Schritten zum Schwarz (heller Grund) bzw. Weiß (dunkler Grund) hin gemischt, nur so weit wie nötig.
    /// </summary>
    internal static class MarkContrast
    {
        public const double Minimum = 3.0;

        /// <summary>Relative Leuchtdichte nach WCAG.</summary>
        static double Luminance(Color c)
        {
            static double Lin(byte v)
            {
                double s = v / 255.0;
                return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        }

        /// <summary>Kontrastverhältnis nach WCAG (1 bis 21).</summary>
        public static double Ratio(Color a, Color b)
        {
            double la = Luminance(a), lb = Luminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        /// <summary><paramref name="top"/> mit Deckkraft <paramref name="alpha"/> über dem deckenden <paramref name="bottom"/>.</summary>
        public static Color Over(Color top, double alpha, Color bottom)
        {
            byte Mix(byte t, byte b) => (byte)Math.Round(t * alpha + b * (1 - alpha));
            return Color.FromRgb(Mix(top.R, bottom.R), Mix(top.G, bottom.G), Mix(top.B, bottom.B));
        }

        /// <summary>
        /// <paramref name="check"/> selbst, wenn es gegen alle <paramref name="grounds"/> mindestens <see cref="Minimum"/> hat; sonst in Schritten
        /// von 5 % zum Schwarz bzw. Weiß hin gemischt, bis es reicht. Die Richtung bestimmt der erste Grund (der Panelgrund): hell → dunkler.
        /// </summary>
        public static Color Readable(Color check, IReadOnlyList<Color> grounds)
        {
            if (grounds.Count == 0 || Enough(check, grounds)) return check;
            // bei einer Leuchtdichte von 0,179 kontrastieren Schwarz und Weiß gleich stark
            Color target = Luminance(grounds[0]) > 0.179 ? Colors.Black : Colors.White;
            for (int step = 1; step < 20; step++)
            {
                Color c = Over(target, step / 20.0, check);
                if (Enough(c, grounds)) return c;
            }
            return target;
        }

        static bool Enough(Color c, IReadOnlyList<Color> grounds)
        {
            foreach (Color g in grounds)
                if (Ratio(c, g) < Minimum) return false;
            return true;
        }
    }
}
