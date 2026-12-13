using System.Collections.Generic;

namespace Aitri
{
    /// <summary>
    /// Fundstelle eines Treffers für die Spalte „Fundstelle“: ein Ausschnitt des Textes, die Stellen des Suchbegriffs darin
    /// (<paramref name="Marks"/>: Anfang und Länge im Ausschnitt, halbfett gezeigt) und die Seite (<paramref name="Page"/> null = ohne
    /// Seitenzahl, z. B. bei .docx).
    /// </summary>
    public sealed record Snippet(string Text, IReadOnlyList<(int Start, int Length)> Marks, int? Page);
}
