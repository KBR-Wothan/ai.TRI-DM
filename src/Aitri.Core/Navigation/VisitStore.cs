using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Aitri
{
    /// <summary>Ein besuchter Ordner mit Anzahl der Besuche und letztem Besuch (UTC).</summary>
    public sealed record Visit(string Path, int Count, DateTime LastUtc);

    /// <summary>Besuchsstatistik der Ordner (für den Schnellsprung), höchstens <see cref="MaxEntries"/> Einträge.</summary>
    public sealed class VisitStore
    {
        public const int MaxEntries = 2000;

        readonly StringComparer _cmp;

        public VisitStore() : this(StringComparer.OrdinalIgnoreCase) { }

        public VisitStore(StringComparer comparer) { _cmp = comparer; }

        /// <summary>Vergleich der Pfade (bei Windows ohne Groß-/Kleinschreibung); nicht Teil der gespeicherten Daten.</summary>
        [JsonIgnore] public StringComparer Comparer => _cmp;

        /// <summary>Die gespeicherten Besuche (für das Speichern und Laden als JSON).</summary>
        public List<Visit> Items { get; set; } = new();

        [JsonIgnore] public IReadOnlyList<Visit> All => Items;

        public void Record(string path, DateTime nowUtc)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string p = FsPath.Normalize(path);
            int i = IndexOf(p);
            if (i >= 0) Items[i] = Items[i] with { Count = Items[i].Count + 1, LastUtc = nowUtc };
            else Items.Add(new Visit(p, 1, nowUtc));
            while (Items.Count > MaxEntries) DropLowest(nowUtc);
        }

        public void Remove(string path)
        {
            int i = IndexOf(FsPath.Normalize(path));
            if (i >= 0) Items.RemoveAt(i);
        }

        public void Clear() => Items.Clear();

        int IndexOf(string normalized)
        {
            for (int i = 0; i < Items.Count; i++)
                if (_cmp.Equals(FsPath.Normalize(Items[i].Path), normalized)) return i;
            return -1;
        }

        void DropLowest(DateTime nowUtc)
        {
            int worst = 0;
            double worstScore = QuickJump.Base(Items[0], nowUtc);
            for (int i = 1; i < Items.Count; i++)
            {
                double s = QuickJump.Base(Items[i], nowUtc);
                // bei gleicher Wertung fällt der ältere Eintrag weg
                if (s < worstScore || (s == worstScore && Items[i].LastUtc < Items[worst].LastUtc)) { worst = i; worstScore = s; }
            }
            Items.RemoveAt(worst);
        }
    }
}
