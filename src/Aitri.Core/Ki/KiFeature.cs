using System;

namespace Aitri
{
    /// <summary>Funktionen, die die KI benutzen; je Funktion gibt es eine Route (Anbieter, Modell, Aufwand) und eine eigene Zustimmung.</summary>
    public enum KiFeature { Palette, Pattern, RenameByExample, NameFromContent }   // Stand 3 ergänzt weitere

    /// <summary>
    /// Datenarten, die eine Anfrage mitschickt. Eine Zustimmung nennt sie; eine Anfrage mit einer Datenart mehr braucht eine neue Zustimmung.
    /// </summary>
    [Flags]
    public enum KiData { None = 0, Names = 1, FileList = 2, Content = 4, Images = 8, Sentence = 16, Hints = 32 }
}
