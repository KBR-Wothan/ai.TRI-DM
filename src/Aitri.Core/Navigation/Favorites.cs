using System.Collections.Generic;
using System.Linq;

namespace Aitri
{
    /// <summary>Ein Favorit; Key 1..9 bedeutet Alt+Key, null keine Taste.</summary>
    public sealed record Favorite(string Name, string Path, int? Key);

    public sealed class Favorites
    {
        /// <summary>Die Favoriten in der Reihenfolge der Anzeige (für das Speichern und Laden als JSON).</summary>
        public List<Favorite> Items { get; set; } = new();

        public Favorite? ByKey(int key) => Items.FirstOrDefault(f => f.Key == key);
    }
}
