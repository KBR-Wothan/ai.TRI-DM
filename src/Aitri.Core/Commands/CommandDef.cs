namespace Aitri
{
    /// <summary>
    /// Ein Befehl. <c>Name</c> und <c>Category</c> sind deutsche Texte (Quelltextsprache) und werden über <see cref="L.T"/> angezeigt.
    /// <c>InPalette</c> false: nur per Taste erreichbar (dann muss jede Vorlage eine Taste dafür haben).
    /// <c>KiDirect</c> true: ein reiner Lese- oder Auswahlbefehl (Markieren, Sortieren, Ansicht, Navigation in der App ohne Programmstart),
    /// den die Befehlspalette in Alltagssprache ohne Rückfrage ausführen darf. Alles andere (Standard) fragt dort vorher nach.
    /// <c>Keywords</c>: zusätzliche Suchwörter für die Befehlspalette (deutsch, durch Leerzeichen getrennt, übersetzbar). <c>Dangerous</c>:
    /// zerstört Daten oder beendet das Programm; die Palette stellt ihn bei vergleichbarem Treffer hinter harmlose Befehle.
    /// </summary>
    public sealed record CommandDef(string Id, string Name, string Category,
        bool ModifiesFiles = false, bool McpExposed = false, bool InPalette = true, bool KiDirect = false,
        string Keywords = "", bool Dangerous = false);
}
