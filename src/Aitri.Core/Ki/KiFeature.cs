using System;

namespace Aitri
{
    /// <summary>
    /// Funktionen, die die KI benutzen; je Funktion gibt es eine Route (Anbieter, Modell, Aufwand) und eine eigene Zustimmung.
    /// <see cref="Inbox"/>: Belegeingang (Stand 3) – Name und Archivordner je gescanntem Dokument, immer ohne Fenster mit der Zustimmung
    /// des Jobs; ein Job kann eine eigene Route haben (<see cref="InboxJob.Route"/>).
    /// </summary>
    public enum KiFeature { Palette, Pattern, RenameByExample, NameFromContent, Inbox }

    /// <summary>
    /// Datenarten, die eine Anfrage mitschickt. Eine Zustimmung nennt sie; eine Anfrage mit einer Datenart mehr braucht eine neue Zustimmung.
    /// </summary>
    [Flags]
    public enum KiData { None = 0, Names = 1, FileList = 2, Content = 4, Images = 8, Sentence = 16, Hints = 32 }
}
