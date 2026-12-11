using System;
using System.Text;

namespace Aitri
{
    [Flags] public enum Mods { None = 0, Ctrl = 1, Shift = 2, Alt = 4, Meta = 8 }

    /// <summary>
    /// Eine Tastenkombination. <c>Key</c> ist ein kanonischer Tastenname ("A".."Z", "D0".."D9", "F1".."F12", "Enter", "Back", "OemPipe" …,
    /// siehe <see cref="KeyNames"/>). Im Dateiformat (keys.json) steht sie als "Ctrl+Shift+P", Reihenfolge Ctrl+Alt+Shift+Meta.
    /// </summary>
    public readonly record struct KeyChord(Mods Mods, string Key)
    {
        static readonly (Mods Mod, string Name)[] ModOrder = { (Mods.Ctrl, "Ctrl"), (Mods.Alt, "Alt"), (Mods.Shift, "Shift"), (Mods.Meta, "Meta") };

        // Tasten, die ohne Strg/Alt/Cmd belegbar bleiben (dazu die F-Tasten): sie tippen nichts, bzw. die Ziffernblock-Tasten + - * gehen
        // als benannte Tasten an die Belegung (Muster markieren). Als @"…", damit tools\lang.ps1 sie nicht als Text sammelt.
        static readonly string[] NonTyping = @"Enter Tab Left Right Up Down Insert Delete Home End PageUp PageDown Add Subtract Multiply Apps".Split(' ');

        /// <summary>Liest "Ctrl+Shift+P" (Groß-/Kleinschreibung egal, "Cmd" gilt als Meta); wirft <see cref="FormatException"/> bei ungültiger Angabe.</summary>
        public static KeyChord Parse(string s)
            => TryParse(s, out var k) ? k : throw new FormatException(L.F("Ungültige Tastenangabe: {0}", s ?? ""));

        public static bool TryParse(string? s, out KeyChord chord)
        {
            chord = default;
            if (string.IsNullOrWhiteSpace(s)) return false;
            string[] parts = s.Split('+');
            Mods mods = Mods.None;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                Mods m = ParseMod(parts[i].Trim());
                if (m == Mods.None) return false;
                mods |= m;
            }
            string? key = KeyNames.Canonical(parts[^1].Trim());
            if (key == null) return false;
            chord = new KeyChord(mods, key);
            return true;
        }

        static Mods ParseMod(string t)
        {
            foreach (var (mod, name) in ModOrder)
                if (string.Equals(t, name, StringComparison.OrdinalIgnoreCase)) return mod;
            return string.Equals(t, "Cmd", StringComparison.OrdinalIgnoreCase) ? Mods.Meta : Mods.None;
        }

        /// <summary>Kanonische Schreibweise für das Dateiformat; "" für den leeren Wert.</summary>
        public override string ToString()
        {
            if (string.IsNullOrEmpty(Key)) return "";
            var sb = new StringBuilder();
            foreach (var (mod, name) in ModOrder)
                if (Mods.HasFlag(mod)) sb.Append(name).Append('+');
            return sb.Append(Key).ToString();
        }

        /// <summary>
        /// Gehört die Taste dem Lostippen im Panel (Ruling R30)? Ohne Strg, Alt und Cmd: Buchstaben, Ziffern, Satzzeichen der Haupttastatur,
        /// Leertaste, Rücktaste und Esc – solche Tasten nimmt das Tastenbelegungsfenster nicht auf (die Vorlagen dürfen sie belegen).
        /// Eingabe, Tab, F-Tasten, Pfeile, Einfg/Entf, Pos1/Ende, Bild↑/↓, Ziffernblock + - * und jede Kombination mit Strg, Alt oder Cmd
        /// bleiben belegbar; Umschalt allein ändert daran nichts.
        /// </summary>
        public bool IsTyping
            => (Mods & (Mods.Ctrl | Mods.Alt | Mods.Meta)) == 0 && !string.IsNullOrEmpty(Key)
               && !(Key.Length >= 2 && Key[0] == 'F' && char.IsDigit(Key[1])) && Array.IndexOf(NonTyping, Key) < 0;

        /// <summary>
        /// Anzeige für den Menschen in der eingestellten Sprache: "Strg+Umschalt+P" bzw. "Ctrl+Shift+P".
        /// <paramref name="mac"/>: Symbole ohne Trennzeichen, Cmd zuerst (wie Strg unter Windows), z. B. "⌘⇧P".
        /// </summary>
        public string Display(bool mac)
        {
            if (string.IsNullOrEmpty(Key)) return "";
            var sb = new StringBuilder();
            if (mac)
            {
                if (Mods.HasFlag(Mods.Meta)) sb.Append('⌘');
                if (Mods.HasFlag(Mods.Ctrl)) sb.Append('⌃');
                if (Mods.HasFlag(Mods.Alt)) sb.Append('⌥');
                if (Mods.HasFlag(Mods.Shift)) sb.Append('⇧');
                return sb.Append(KeyNames.Display(Key, true)).ToString();
            }
            if (Mods.HasFlag(Mods.Ctrl)) sb.Append(L.T("Strg")).Append('+');
            if (Mods.HasFlag(Mods.Alt)) sb.Append(L.T("Alt")).Append('+');
            if (Mods.HasFlag(Mods.Shift)) sb.Append(L.T("Umschalt")).Append('+');
            if (Mods.HasFlag(Mods.Meta)) sb.Append(L.T("Win")).Append('+');
            return sb.Append(KeyNames.Display(Key, false)).ToString();
        }
    }
}
