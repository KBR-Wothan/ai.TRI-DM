using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Ein Eintrag einer Listenquelle: Ordner und Eintrag (zusammen der volle Pfad), <paramref name="RelDir"/> der Ordner relativ zum
    /// Ausgangsordner der Liste ("" = direkt darin; null = die Ansicht rechnet ihn selbst aus bzw. zeigt den vollen Ordner),
    /// <paramref name="Hit"/> die Fundstelle (nur Suchergebnisse mit Inhaltssuche), <paramref name="Note"/> ein Hinweis zum Eintrag
    /// (z. B. „Ort nicht erreichbar“, gedämpft vor der Fundstelle). <paramref name="Encrypted"/>: ein verschlüsselter Eintrag eines Archivs
    /// (Symbol vor dem Namen, Hinweis „verschlüsselt“).
    /// </summary>
    public sealed record ListEntry(string Dir, FileEntry Entry, string? RelDir = null, Snippet? Hit = null, string? Note = null, bool Encrypted = false);

    /// <summary>
    /// Art einer Liste: bestimmt Texte wie den Grund, warum ein Befehl ohne Zielordner hier nicht geht. <see cref="Zip"/>: der Inhalt eines
    /// zip-Archivs (<see cref="ZipSource"/>), nur lesend.
    /// </summary>
    public enum ListKind { Search, Flat, Zip }

    /// <summary>
    /// Wohin eine Listenquelle ihre Einträge liefert. Alle Aufrufe kommen aus dem Lauf der Quelle (Hintergrund); wer eine Oberfläche hat,
    /// marshalt selbst (<see cref="PanelTab"/>). Eine übergebene Liste gehört danach der Senke: die Quelle verändert sie nicht mehr.
    /// </summary>
    public interface IListSink
    {
        /// <summary>Weitere Einträge (ein Block); ein Pfad, den die Liste schon hat, ersetzt dessen Eintrag.</summary>
        void Add(IReadOnlyList<ListEntry> chunk);

        /// <summary>
        /// Ersetzt die ganze bisherige Liste (z. B. erst das Ergebnis aus dem Index, dann das des Durchlaufs). Markierung und Cursor bleiben
        /// auf Einträgen, die es weiter gibt (über den vollen Pfad).
        /// </summary>
        void Replace(IReadOnlyList<ListEntry> all);

        /// <summary>
        /// Der Lauf geht zu Ende, aber der Liste fehlt etwas, das sich nicht lesen ließ (z. B. ein Ordner der flachen Ansicht): sie gilt danach
        /// als unvollständig (<see cref="PanelTab.Partial"/>), <paramref name="reason"/> (übersetzt) steht in der Statuszeile
        /// (<see cref="PanelTab.IncompleteReason"/>). Im Lauf vor dessen Ende aufzurufen; mehrmals: der letzte Grund gilt. Nie still übergehen.
        /// </summary>
        void Incomplete(string reason);
    }

    /// <summary>
    /// Quelle eines Listen-Tabs (Konzept 5.1): Suchergebnis, flache Ansicht oder der Inhalt eines zip – Einträge mit vollem Pfad (im zip ein
    /// virtueller Pfad im Archiv).
    /// <see cref="RunAsync"/> läuft im Hintergrund und darf mehrmals laufen (Strg+R führt die Quelle erneut aus); Abbruch über das Token
    /// (Esc) liefert eine Teilliste.
    /// </summary>
    public abstract class ListSource
    {
        /// <summary>Tab-Titel, übersetzt: „Suche: {0}“ bzw. „Flach: {0}“.</summary>
        public abstract string Title { get; }

        /// <summary>Ausgangsordner (Spalte „Ordner“ relativ dazu, Ziel von „Zurück“); null = mehrere Orte.</summary>
        public abstract string? BaseDir { get; }

        /// <summary>Suchergebnis, flache Ansicht oder zip-Archiv.</summary>
        public abstract ListKind Kind { get; }

        /// <summary>
        /// Der Ordner, in den das Verlassen der Liste führt (<see cref="PanelTab.LeaveListAsync"/>) und den Befehle nehmen, die einen echten
        /// Ordner brauchen (<see cref="PanelTab.FolderPath"/>). Vorgabe: <see cref="BaseDir"/>; ein zip: der Ordner, in dem es liegt (sein
        /// <see cref="BaseDir"/> ist ein Pfad im Archiv, den es auf dem Datenträger nicht gibt).
        /// </summary>
        public virtual string? HomeDir => BaseDir;

        /// <summary>Sortierung beim Öffnen der Liste: Vorgabe nach Ordner; die Ordneransicht eines zip nach Name wie ein Ordner.</summary>
        public virtual SortKey InitialSort => SortKey.Folder;

        /// <summary>Die Einträge stehen in verschiedenen Ordnern: die Spalte „Ordner“ wird gelegt (Vorgabe; die Ordneransicht eines zip nicht).</summary>
        public virtual bool HasFolders => true;

        /// <summary>Die Einträge haben Fundstellen: die Spalte „Fundstelle“ wird gelegt.</summary>
        public virtual bool HasHits => false;

        /// <summary>Liefert die Einträge an <paramref name="sink"/>; Abbruch wirft <see cref="System.OperationCanceledException"/>.</summary>
        public abstract Task RunAsync(IListSink sink, CancellationToken ct);
    }
}
