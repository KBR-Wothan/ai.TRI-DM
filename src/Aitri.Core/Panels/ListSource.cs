using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Ein Eintrag einer Listenquelle: Ordner und Eintrag (zusammen der volle Pfad), <paramref name="RelDir"/> der Ordner relativ zum
    /// Ausgangsordner der Liste ("" = direkt darin; null = die Ansicht rechnet ihn selbst aus bzw. zeigt den vollen Ordner),
    /// <paramref name="Hit"/> die Fundstelle (nur Suchergebnisse mit Inhaltssuche), <paramref name="Note"/> ein Hinweis zum Eintrag
    /// (z. B. „Ort nicht erreichbar“, gedämpft vor der Fundstelle).
    /// </summary>
    public sealed record ListEntry(string Dir, FileEntry Entry, string? RelDir = null, Snippet? Hit = null, string? Note = null);

    /// <summary>Art einer Liste: bestimmt Texte wie den Grund, warum ein Befehl ohne Zielordner hier nicht geht.</summary>
    public enum ListKind { Search, Flat }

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
    /// Quelle eines Listen-Tabs (Konzept 5.1): Suchergebnis oder flache Ansicht – Einträge aus vielen Ordnern, jeder mit vollem Pfad.
    /// <see cref="RunAsync"/> läuft im Hintergrund und darf mehrmals laufen (Strg+R führt die Quelle erneut aus); Abbruch über das Token
    /// (Esc) liefert eine Teilliste.
    /// </summary>
    public abstract class ListSource
    {
        /// <summary>Tab-Titel, übersetzt: „Suche: {0}“ bzw. „Flach: {0}“.</summary>
        public abstract string Title { get; }

        /// <summary>Ausgangsordner (Spalte „Ordner“ relativ dazu, Ziel von „Zurück“); null = mehrere Orte.</summary>
        public abstract string? BaseDir { get; }

        /// <summary>Suchergebnis oder flache Ansicht.</summary>
        public abstract ListKind Kind { get; }

        /// <summary>Die Einträge haben Fundstellen: die Spalte „Fundstelle“ wird gelegt.</summary>
        public virtual bool HasHits => false;

        /// <summary>Liefert die Einträge an <paramref name="sink"/>; Abbruch wirft <see cref="System.OperationCanceledException"/>.</summary>
        public abstract Task RunAsync(IListSink sink, CancellationToken ct);
    }
}
