using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Aitri
{
    /// <summary>
    /// Eine Datei im Suchindex: <paramref name="Path"/> ist der volle Pfad, <paramref name="Entry"/> die gespeicherten Angaben (Name, Größe,
    /// Änderungszeit, Attribute). <paramref name="State"/>/<paramref name="Reason"/>: Zustand des Textes und, wenn es keinen gibt, der
    /// übersetzte Grund. <paramref name="Truncated"/>: Text nach den Grenzen gekürzt. <paramref name="Ocr"/>: der Text kommt aus der
    /// Texterkennung (Datei <c>Ocr\&lt;sha&gt;.txt</c>). <paramref name="Sha"/>: SHA-256 der Datei (Hex, klein), wenn bekannt.
    /// </summary>
    public sealed record IndexedFile(long Id, string Path, FileEntry Entry, TextState State, string? Reason, bool Truncated, bool Ocr, string? Sha);

    /// <summary>
    /// Ein Suchort im Index: Ordner, ausgeschlossene Ordner (volle Pfade), ob der Erstaufbau fertig ist (<paramref name="Complete"/>) und
    /// ob der Ort zuletzt erreichbar war. <paramref name="Files"/>: alle Dateien; <paramref name="Documents"/>: davon Dateien mit Text für den
    /// Index (<see cref="ContentTypes.IsIndexed"/>); <paramref name="Pending"/>: davon noch nicht gelesene.
    /// </summary>
    public sealed record IndexRoot(string Path, IReadOnlyList<string> Excluded, bool Complete, bool Reachable, long Files, long Documents, long Pending);

    /// <summary>
    /// Wo der Suchindex liegt (Konzept 5.2): im Einstellungsordner unter <c>Index</c>, wenn dieser auf einem lokalen Laufwerk liegt; sonst im
    /// lokalen Programmdatenordner des Benutzers (<paramref name="Fallback"/> = true) – SQLite ist auf Netz- und Wechsellaufwerken nicht
    /// verlässlich.
    /// </summary>
    public sealed record IndexPlace(string Dir, bool Fallback)
    {
        /// <summary>Name des Ordners, in dem der Index liegt.</summary>
        public const string FolderName = @"Index";

        /// <summary>Die Datenbank (SQLite, WAL).</summary>
        public string DbFile => FsPath.Combine(Dir, @"index.db");

        /// <summary>Erkannte Texte (Texterkennung): je Datei <c>&lt;sha256&gt;.txt</c>.</summary>
        public string OcrDir => FsPath.Combine(Dir, @"Ocr");

        /// <summary>
        /// <c>&lt;settingsDir&gt;/Index</c>, wenn der Einstellungsordner nicht auf einem Netzlaufwerk (<see cref="IFileSystem.IsNetwork"/>)
        /// und nicht auf einem Wechsel- oder Netzlaufwerk laut <see cref="IFileSystem.Drives"/> liegt; sonst
        /// <c>&lt;localAppDataDir&gt;/ai.TRI/Index</c> (unter Windows übergibt ai.TRI <c>%LOCALAPPDATA%</c>). Lässt sich die Art des Laufwerks
        /// nicht feststellen (Fehler beim Fragen), gilt der lokale Ordner – er ist immer verlässlich.
        /// <para>Vertrag für Task 6: nur im Hintergrund aufrufen (F10). <see cref="IFileSystem.Drives"/> fragt jedes Laufwerk ab – ein
        /// getrenntes Netzlaufwerk oder ein schlafendes USB-/DVD-Laufwerk kann das um Sekunden verzögern, auch wenn die Einstellungen lokal
        /// liegen. Bis der Ort feststeht, gibt es keinen Index (Suche ohne Index).</para>
        /// </summary>
        public static IndexPlace Resolve(string settingsDir, IFileSystem fs, string localAppDataDir)
        {
            bool local;
            try
            {
                local = !fs.IsNetwork(settingsDir) && DriveOf(settingsDir, fs)?.Kind is not (DriveKind.Removable or DriveKind.Network);
            }
            catch (Exception e) when (e is FsException or IOException or UnauthorizedAccessException)
            {
                local = false;
            }
            return local
                ? new IndexPlace(FsPath.Combine(FsPath.Normalize(settingsDir), FolderName), false)
                : new IndexPlace(FsPath.Combine(FsPath.Combine(FsPath.Normalize(localAppDataDir), SettingsLocation.AppFolder), FolderName), true);
        }

        /// <summary>Das Laufwerk, auf dem <paramref name="path"/> liegt (die längste passende Wurzel), oder null.</summary>
        static DriveEntry? DriveOf(string path, IFileSystem fs)
        {
            DriveEntry? best = null;
            foreach (DriveEntry d in fs.Drives())
                if (FsPath.IsSameOrInside(d.Root, path, fs.NameComparer) && (best == null || FsPath.Normalize(d.Root).Length > FsPath.Normalize(best.Root).Length))
                    best = d;
            return best;
        }
    }

    /// <summary>
    /// Der Suchindex zum Lesen (Konzept 5.2): Dateien der Suchorte mit Metadaten und, für Dokumente, Text je Seite. Lesen ist aus mehreren
    /// Threads zugleich möglich und sieht immer den zuletzt bestätigten Stand. Alle Aufrufe lesen die Datenbank: nicht auf dem UI-Thread.
    /// Pfade werden nach <see cref="IFileSystem.NameComparer"/> verglichen.
    /// </summary>
    public interface ISearchIndex : IDisposable
    {
        IndexPlace Place { get; }

        /// <summary>Hält dieser Prozess die Schreibsperre (Erstaufbau, Überwachung, Abgleich)? Sonst liest er nur.</summary>
        bool IsWriter { get; }

        /// <summary>Alle Suchorte mit Zählern, nach Pfad sortiert.</summary>
        IReadOnlyList<IndexRoot> Roots();

        /// <summary>
        /// Der Suchort, dem <paramref name="path"/> gehört: der innerste, der ihn enthält und nicht ausschließt; null, wenn keiner (auch für einen
        /// ausgeschlossenen Ordner – dort gibt es keinen Index). Zählt nur diesen Suchort.
        /// </summary>
        IndexRoot? RootOf(string path);

        /// <summary>
        /// Alle Dateien in <paramref name="dir"/> und darunter, nach Ordner und Name sortiert (träge gelesen). Zügig aufzählen: solange die
        /// Aufzählung läuft, hält sie einen Lesestand der Datenbank offen (beim SQLite-Index wächst so lange das -wal).
        /// </summary>
        IEnumerable<IndexedFile> FilesUnder(string dir, CancellationToken ct);

        /// <summary>
        /// Ids der Dateien, deren Text <paramref name="literal"/> enthält (ohne Groß-/Kleinschreibung, Umlaute nicht gefaltet), über FTS5. Der
        /// Text wird immer wörtlich gesucht – nie als Suchsyntax. Mindestens 3 Zeichen (sonst <see cref="ArgumentException"/>). Nur Dateien in
        /// einem der Ordner <paramref name="scopes"/> (samt Unterordnern); eine leere Liste heißt: alle.
        /// </summary>
        IReadOnlySet<long> FilesContaining(string literal, IReadOnlyList<string> scopes, CancellationToken ct);

        /// <summary>Ids aller Dateien mit Text (<see cref="TextState.Indexed"/>) in <paramref name="scopes"/> (leer = alle) – für Suchen nur mit kurzen Wörtern.</summary>
        IReadOnlySet<long> AllTextFiles(IReadOnlyList<string> scopes, CancellationToken ct);

        IndexedFile? Get(long id);

        /// <summary>
        /// Wie <see cref="Roots"/>, aber nur für die Suche: Zustand (vollständig, erreichbar) und Ausschlüsse; die Zähler
        /// (<see cref="IndexRoot.Files"/> …) dürfen fehlen (0) – sie zu zählen kostet bei 100.000 Dateien Hunderte Millisekunden je Suche.
        /// </summary>
        IReadOnlyList<IndexRoot> RootStates() => Roots();

        /// <summary>Wie <see cref="RootOf"/>, aber ohne Zähler (siehe <see cref="RootStates"/>).</summary>
        IndexRoot? RootStateOf(string path) => RootOf(path);

        /// <summary>
        /// Die Dateien mit diesen Ids (Kandidaten einer Inhaltssuche, ein Block), nach Ordner und Name sortiert; fehlende Ids (inzwischen
        /// entfernt) fehlen. Je Block eine Abfrage statt aller Dateien des Suchorts aufzuzählen.
        /// </summary>
        IReadOnlyList<IndexedFile> FilesByIds(IReadOnlyList<long> ids, CancellationToken ct)
        {
            var list = new List<IndexedFile>(ids.Count);
            foreach (long id in ids)
                if (Get(id) is { } f) list.Add(f);
            return list;
        }

        /// <summary>
        /// Die Dateien in <paramref name="dir"/> und darunter, für die es keinen Text im Index gibt, den die Suche läse (alle außer
        /// <see cref="TextState.Indexed"/> und <see cref="TextState.None"/>) – daraus entstehen die Lücken einer Inhaltssuche.
        /// </summary>
        IEnumerable<IndexedFile> FilesWithoutText(string dir, CancellationToken ct)
        {
            foreach (IndexedFile f in FilesUnder(dir, ct))
                if (f.State is not (TextState.Indexed or TextState.None) || (f.State == TextState.None && ContentTypes.IsUnsupportedDocument(f.Entry.Name)))
                    yield return f;
        }

        /// <summary>Text der Datei je Seite; null, wenn sie nicht im Index ist oder (noch) keinen Text hat.</summary>
        IReadOnlyList<string>? PageTexts(string path);

        /// <summary>
        /// Text mehrerer Dateien je Seite in einer Abfrage (Suche: Kandidaten blockweise statt einzeln, M1), nach Id. Fehlt eine Id, ist die Datei
        /// nicht (mehr) im Index oder hat (noch) keinen Text.
        /// </summary>
        IReadOnlyDictionary<long, IReadOnlyList<string>> PageTexts(IReadOnlyList<long> ids, CancellationToken ct);

        /// <summary>Größe des Index auf dem Datenträger in Byte (Datenbank samt WAL und erkannte Texte).</summary>
        long SizeBytes();
    }
}
