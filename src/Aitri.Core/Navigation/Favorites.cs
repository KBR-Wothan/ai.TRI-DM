using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Aitri
{
    /// <summary>Ein Favorit; Key 1..9 bedeutet Alt+Key, null keine Taste.</summary>
    public sealed record Favorite(string Name, string Path, int? Key);

    public sealed class Favorites
    {
        readonly StringComparer _cmp;

        public Favorites() : this(StringComparer.OrdinalIgnoreCase) { }

        public Favorites(StringComparer comparer) { _cmp = comparer; }

        /// <summary>Vergleich der Pfade; nicht Teil der gespeicherten Daten.</summary>
        [JsonIgnore] public StringComparer Comparer => _cmp;

        /// <summary>Die Favoriten in der Reihenfolge der Anzeige (für das Speichern und Laden als JSON).</summary>
        public List<Favorite> Items { get; set; } = new();

        public Favorite? ByKey(int key) => Items.FirstOrDefault(f => f.Key == key);

        /// <summary>Der Favorit zu diesem Ordner (Trennzeichen am Ende zählen nicht), sonst null.</summary>
        public Favorite? ByPath(string path)
        {
            string p = FsPath.Normalize(path);
            return Items.FirstOrDefault(f => _cmp.Equals(FsPath.Normalize(f.Path), p));
        }
    }
}
