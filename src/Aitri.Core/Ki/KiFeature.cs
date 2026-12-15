using System;

namespace Aitri
{
    /// <summary>
    /// Funktionen, die die KI benutzen; je Funktion gibt es eine Route (Anbieter, Modell, Aufwand) und eine eigene Zustimmung.
    /// <see cref="Inbox"/>: Belegeingang (Stand 3) – Name und Archivordner je gescanntem Dokument, immer ohne Fenster mit der Zustimmung
    /// des Jobs; ein Job kann eine eigene Route haben (<see cref="InboxJob.Route"/>).
    /// <see cref="Summarize"/>, <see cref="Organize"/>, <see cref="ExplainError"/>: KI-Werkzeuge von Stand 4.1 (Zusammenfassen, Ordner aufräumen,
    /// Fehler erklären), nur im Fenster mit Rückfrage.
    /// <see cref="ShortenNames"/>: Namen kürzen und Abkürzungen vorschlagen (Resilienz/Prüfen, aus dem früheren ArchiveManager; Plan U1).
    /// <see cref="CleanupHints"/>: KI-Aufräum-Hinweise im Prüffenster (Stand 6) – nur Namen und Merkmale (Pfad relativ zum Prüfordner, Größe, Datum, Endung).
    /// </summary>
    public enum KiFeature { Palette, Pattern, RenameByExample, NameFromContent, Inbox, Summarize, Organize, ExplainError, ShortenNames, CleanupHints }

    /// <summary>
    /// Datenarten, die eine Anfrage mitschickt. Eine Zustimmung nennt sie; eine Anfrage mit einer Datenart mehr braucht eine neue Zustimmung.
    /// <see cref="Error"/>: Fehlermeldung und Pfad eines Auftrags, Benutzerordner durch „~“ ersetzt (Fehler erklären).
    /// </summary>
    [Flags]
    public enum KiData { None = 0, Names = 1, FileList = 2, Content = 4, Images = 8, Sentence = 16, Hints = 32, Error = 64 }
}
