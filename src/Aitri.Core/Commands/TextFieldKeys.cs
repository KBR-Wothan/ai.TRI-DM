using System;

namespace Aitri
{
    /// <summary>
    /// Welche Tasten ein Textfeld (die Befehlszeile) für sich behält. Alle übrigen gehen, wenn die Belegung ihnen einen Befehl zuordnet, an
    /// diesen Befehl – so wirken F-Tasten und Kürzel wie Strg+P auch, während die Schreibmarke im Feld steht.
    /// </summary>
    public static class TextFieldKeys
    {
        // Mit Strg bzw. Cmd: Alles markieren, Kopieren, Einfügen, Ausschneiden, Wiederholen, Rückgängig, Anfang/Ende, wortweise löschen
        // und springen. Als @"…", damit tools\lang.ps1 sie nicht als Text sammelt.
        static readonly string[] CtrlEditing = @"A C V X Y Z Home End Back Delete Left Right".Split(' ');

        /// <summary>
        /// True = das Textfeld behält die Taste: alle Tasten ohne Strg/Alt/Cmd (außer F-Tasten); Strg/Cmd + A, C, V, X, Y, Z, Pos1, Ende,
        /// Rücktaste, Entf, ←, →; Umschalt+Strg/Cmd+←/→; Alt+←/→ (Mac: Wortsprung). False für F1–F24 mit beliebigen Umschalttasten und für
        /// alle übrigen Kombinationen mit Strg, Alt oder Cmd.
        /// </summary>
        public static bool BelongsToTextField(KeyChord chord)
        {
            if (IsFunctionKey(chord.Key)) return false;
            Mods m = chord.Mods;
            bool ctrlOrMeta = (m & (Mods.Ctrl | Mods.Meta)) != 0, alt = m.HasFlag(Mods.Alt), shift = m.HasFlag(Mods.Shift);
            if (!ctrlOrMeta && !alt) return true;
            bool arrow = chord.Key is "Left" or "Right";
            if (ctrlOrMeta && !alt) return shift ? arrow : Array.IndexOf(CtrlEditing, chord.Key) >= 0;
            return alt && !ctrlOrMeta && !shift && arrow;
        }

        /// <summary>"F1" … "F24".</summary>
        static bool IsFunctionKey(string key)
        {
            if (key is not { Length: >= 2 and <= 3 } || key[0] != 'F') return false;
            for (int i = 1; i < key.Length; i++)
                if (!char.IsAsciiDigit(key[i])) return false;
            int n = int.Parse(key.AsSpan(1));
            return n is >= 1 and <= 24;
        }
    }
}
