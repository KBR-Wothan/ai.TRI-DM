using System;

namespace Aitri
{
    /// <summary>
    /// Welche Tasten ein Textfeld (die Befehlszeile) für sich behält. Alle übrigen gehen, wenn die Belegung ihnen einen Befehl zuordnet, an
    /// diesen Befehl – so wirken F-Tasten und Kürzel wie Strg+P auch, während die Schreibmarke im Feld steht.
    /// </summary>
    public static class TextFieldKeys
    {
        // Als @"…", damit tools\lang.ps1 sie nicht als Text sammelt.
        // Strg bzw. Cmd allein: Alles markieren, Kopieren, Einfügen, Ausschneiden, Wiederholen, Rückgängig, Anfang/Ende, wortweise löschen,
        // wortweise springen (Mac: Cmd+←/→ Zeilenanfang/-ende, Cmd+↑/↓ Textanfang/-ende).
        static readonly string[] CtrlEditing = @"A C V X Y Z Home End Back Delete Left Right Up Down".Split(' ');
        // Strg bzw. Cmd mit Umschalt: markierend springen; Cmd+Umschalt+Z wiederholt (Mac).
        static readonly string[] CtrlShiftEditing = @"Left Right Up Down Home End Z".Split(' ');

        /// <summary>
        /// True = das Textfeld behält die Taste: alle Tasten ohne Strg/Alt/Cmd (außer F-Tasten, also auch Umschalt+Pos1/Ende); Strg/Cmd + A, C,
        /// V, X, Y, Z, Pos1, Ende, Rücktaste, Entf, ←, →, ↑, ↓; Strg/Cmd+Umschalt + ←, →, ↑, ↓, Pos1, Ende, Z; Alt(+Umschalt)+←/→ (Mac:
        /// Wortsprung). False für F1–F24 mit beliebigen Umschalttasten und für alle übrigen Kombinationen mit Strg, Alt oder Cmd
        /// (z. B. Alt+↑, Strg+Alt+←, Strg+P).
        /// </summary>
        public static bool BelongsToTextField(KeyChord chord)
        {
            if (IsFunctionKey(chord.Key)) return false;
            Mods m = chord.Mods;
            bool ctrlOrMeta = (m & (Mods.Ctrl | Mods.Meta)) != 0, alt = m.HasFlag(Mods.Alt), shift = m.HasFlag(Mods.Shift);
            if (!ctrlOrMeta && !alt) return true;
            if (ctrlOrMeta && alt) return false;
            if (ctrlOrMeta) return Array.IndexOf(shift ? CtrlShiftEditing : CtrlEditing, chord.Key) >= 0;
            return chord.Key is "Left" or "Right";   // Alt, mit oder ohne Umschalt
        }

        /// <summary>"F1" … "F24".</summary>
        public static bool IsFunctionKey(string key)
        {
            if (key is not { Length: >= 2 and <= 3 } || key[0] != 'F') return false;
            for (int i = 1; i < key.Length; i++)
                if (!char.IsAsciiDigit(key[i])) return false;
            int n = int.Parse(key.AsSpan(1));
            return n is >= 1 and <= 24;
        }
    }
}
