using System;

namespace Aitri
{
    public enum TypeAheadResult { None, FilterChanged, Jumped, GoParent }

    /// <summary>
    /// Lostippen im aktiven Panel (Konzept 5.3). Die Oberfläche fragt diese Weiche vor der Tastenbelegung; bei
    /// <see cref="TypeAheadResult.None"/> geht die Taste an die Belegung, bei <see cref="TypeAheadResult.GoParent"/> führt sie
    /// <c>nav.parent</c> aus.
    /// <list type="bullet">
    /// <item>Druckbarer Text ohne Strg/Alt/Cmd (AltGr = Strg+Alt zählt als Text) kommt in den Filter.</item>
    /// <item>Leertaste: bei leerem Filter nichts (sie gehört der Tastenbelegung: <c>sel.toggleSize</c>, markieren und eine Zeile weiter, auf einem
    /// Ordner mit Größe), sonst ein Leerzeichen in den Filter.</item>
    /// <item>Rücktaste: bei Filter ein Zeichen löschen, sonst <see cref="TypeAheadResult.GoParent"/>. Esc leert den Filter und den
    /// Kriterienfilter (<see cref="DirectoryView.Criteria"/>).</item>
    /// <item>Alt+Buchstabe springt zum nächsten Eintrag mit diesem Anfangsbuchstaben, ohne zu filtern.</item>
    /// </list>
    /// Eine Taste kann als Tastendruck (<paramref name="text"/> null) und danach noch als Text ankommen (Leertaste, Num +):
    /// die Oberfläche reicht nur eins davon weiter – den Text nicht mehr, wenn der Tastendruck schon etwas bewirkt hat.
    /// </summary>
    public static class TypeAhead
    {
        public static TypeAheadResult Handle(DirectoryView v, KeyChord k, string? text)
        {
            if (!string.IsNullOrEmpty(text)) return HandleText(v, k.Mods, text);

            switch (k.Mods, k.Key)
            {
                case (Mods.None, "Space"):
                    return HandleText(v, Mods.None, " ");   // bei leerem Filter: None
                case (Mods.None, "Back"):
                    if (v.Filter.Length == 0) return TypeAheadResult.GoParent;
                    v.SetFilter(v.Filter.Substring(0, v.Filter.Length - 1));
                    return TypeAheadResult.FilterChanged;
                case (Mods.None, "Escape"):
                    if (v.Filter.Length == 0 && v.Criteria == null) return TypeAheadResult.None;
                    v.ClearFilters();
                    return TypeAheadResult.FilterChanged;
            }

            if ((k.Mods & ~Mods.Shift) == Mods.Alt && k.Key is { Length: 1 } letter && letter[0] is >= 'A' and <= 'Z')
            {
                int i = v.FindPrefix(letter, v.Cursor + 1);
                if (i < 0) return TypeAheadResult.None;
                v.Cursor = i;
                return TypeAheadResult.Jumped;
            }
            return TypeAheadResult.None;
        }

        static TypeAheadResult HandleText(DirectoryView v, Mods mods, string text)
        {
            bool ctrl = mods.HasFlag(Mods.Ctrl), alt = mods.HasFlag(Mods.Alt);
            if (mods.HasFlag(Mods.Meta) || ctrl != alt) return TypeAheadResult.None;   // Befehlstaste, kein Text
            foreach (char c in text) if (char.IsControl(c)) return TypeAheadResult.None;

            if (text == " " && v.Filter.Length == 0) return TypeAheadResult.None;   // die Leertaste markiert über die Tastenbelegung
            v.SetFilter(v.Filter + text);
            return TypeAheadResult.FilterChanged;
        }

        /// <summary>
        /// Markiert den Eintrag unter dem Cursor (bzw. hebt die Markierung auf) und rückt eine Zeile weiter (Commander-Gewohnheit);
        /// auf ".." rückt er nur weiter. False, wenn die Ansicht keine Einträge hat.
        /// </summary>
        internal static bool ToggleMarkAndAdvance(DirectoryView v)
        {
            if (v.Current == null || !HasEntries(v)) return false;
            v.ToggleMark();
            v.Cursor++;
            return true;
        }

        internal static bool HasEntries(DirectoryView v)
        {
            foreach (var i in v.Visible) if (!i.IsParent) return true;
            return false;
        }
    }
}
