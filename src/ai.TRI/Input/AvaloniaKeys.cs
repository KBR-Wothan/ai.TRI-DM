using Avalonia.Input;

namespace Aitri
{
    /// <summary>Übersetzt Tastendrücke von Avalonia in <see cref="KeyChord"/> (Tastennamen aus <see cref="KeyNames"/>).</summary>
    public static class AvaloniaKeys
    {
        const KeyModifiers CtrlAlt = KeyModifiers.Control | KeyModifiers.Alt;

        /// <summary>
        /// Die Tastenkombination; null für Umschalttasten allein, Tasten ohne Namen (Ziffernblock-Ziffern, F13 …) und Zeichen, die
        /// über AltGr entstehen: Windows meldet AltGr als Strg+Alt – erzeugt die Taste damit ein druckbares Zeichen, ist das Text
        /// (kommt danach als Texteingabe) und kein Kürzel. Ziffernblock + - * heißen Add, Subtract, Multiply.
        /// </summary>
        public static KeyChord? ToChord(KeyEventArgs e)
        {
            string? name = Name(e.Key);
            if (name == null || IsAltGrText(e)) return null;
            return new KeyChord(ToMods(e.KeyModifiers), name);
        }

        public static Mods ToMods(KeyModifiers m)
        {
            Mods r = Mods.None;
            if (m.HasFlag(KeyModifiers.Control)) r |= Mods.Ctrl;
            if (m.HasFlag(KeyModifiers.Shift)) r |= Mods.Shift;
            if (m.HasFlag(KeyModifiers.Alt)) r |= Mods.Alt;
            if (m.HasFlag(KeyModifiers.Meta)) r |= Mods.Meta;
            return r;
        }

        /// <summary>
        /// Strg+Alt erzeugt hier ein druckbares Zeichen, und die Tastaturbelegung hat Strg und Alt dafür verbraucht (meldet die
        /// Plattform das nicht, genügt das Zeichen).
        /// </summary>
        static bool IsAltGrText(KeyEventArgs e)
        {
            if ((e.KeyModifiers & CtrlAlt) != CtrlAlt || !IsPrintable(e.KeyText)) return false;
            return e.ConsumedModifiers is not { } used || (used & CtrlAlt) == CtrlAlt;
        }

        static bool IsPrintable(string? text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            foreach (char c in text) if (char.IsControl(c)) return false;
            return true;
        }

        static string? Name(Key k)
        {
            if (k >= Key.A && k <= Key.Z) return ((char)('A' + (k - Key.A))).ToString();
            if (k >= Key.D0 && k <= Key.D9) return "D" + (k - Key.D0);
            if (k >= Key.F1 && k <= Key.F12) return "F" + (k - Key.F1 + 1);
            return k switch
            {
                Key.Enter => nameof(Key.Enter),
                Key.Back => nameof(Key.Back),
                Key.Tab => nameof(Key.Tab),
                Key.Space => nameof(Key.Space),
                Key.Insert => nameof(Key.Insert),
                Key.Delete => nameof(Key.Delete),
                Key.Left => nameof(Key.Left),
                Key.Right => nameof(Key.Right),
                Key.Up => nameof(Key.Up),
                Key.Down => nameof(Key.Down),
                Key.PageUp => nameof(Key.PageUp),
                Key.PageDown => nameof(Key.PageDown),
                Key.Home => nameof(Key.Home),
                Key.End => nameof(Key.End),
                Key.Add => nameof(Key.Add),
                Key.Subtract => nameof(Key.Subtract),
                Key.Multiply => nameof(Key.Multiply),
                Key.OemPipe => nameof(Key.OemPipe),
                Key.OemComma => nameof(Key.OemComma),
                Key.OemPeriod => nameof(Key.OemPeriod),
                Key.OemPlus => nameof(Key.OemPlus),
                Key.OemMinus => nameof(Key.OemMinus),
                Key.OemOpenBrackets => nameof(Key.OemOpenBrackets),
                Key.OemCloseBrackets => nameof(Key.OemCloseBrackets),
                Key.Escape => nameof(Key.Escape),
                Key.Apps => nameof(Key.Apps),
                _ => null,
            };
        }
    }
}
