using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aitri
{
    /// <summary>Inhalt von searches.json: die zuletzt benutzten Suchen, die neueste zuerst.</summary>
    public sealed class RecentSearchesFile
    {
        public List<SearchQuery> Items = [];
    }

    /// <summary>
    /// „Zuletzt benutzte Suchen“ (Konzept 5.3): höchstens <see cref="Max"/>, die neueste zuerst, jede (gleiche Felder) einmal. Liegt nur lokal in
    /// searches.json (<see cref="SettingsStore.SearchesFile"/>); die Oberfläche speichert bei <see cref="Changed"/> im Hintergrund und lädt die
    /// Datei beim Start im Hintergrund (<see cref="Load"/>). Löschbar (<see cref="Clear"/>). Aus beliebigen Threads; <see cref="Changed"/> kommt im
    /// Thread des Aufrufers.
    /// </summary>
    public sealed class RecentSearches
    {
        public const int Max = 20;

        static readonly JsonSerializerOptions KeyOptions = new() { IncludeFields = true, Converters = { new JsonStringEnumConverter() } };

        readonly object _lock = new();
        List<SearchQuery> _all = [];
        bool _loaded;

        /// <summary>Die Liste hat sich geändert (Hinzufügen, Laden mit neuen Einträgen, Löschen).</summary>
        public event Action? Changed;

        /// <summary>Die Suchen, die neueste zuerst (eine Kopie).</summary>
        public IReadOnlyList<SearchQuery> All
        {
            get { lock (_lock) return _all.ToArray(); }
        }

        /// <summary>searches.json ist gelesen (<see cref="Load"/>); vorher gespeichert verlöre die Datei ältere Einträge.</summary>
        public bool Loaded
        {
            get { lock (_lock) return _loaded; }
        }

        /// <summary>Vergleichswert einer Suche: alle Felder (Listen nach Inhalt).</summary>
        public static string Key(SearchQuery q) => JsonSerializer.Serialize(q, KeyOptions);

        /// <summary>Setzt <paramref name="q"/> an die Spitze (eine gleiche wandert nach vorn); mehr als <see cref="Max"/>: die älteste fällt weg.</summary>
        public void Add(SearchQuery q)
        {
            ArgumentNullException.ThrowIfNull(q);
            string key = Key(q);
            lock (_lock)
            {
                _all.RemoveAll(x => Key(x) == key);
                _all.Insert(0, q);
                if (_all.Count > Max) _all.RemoveRange(Max, _all.Count - Max);
            }
            Changed?.Invoke();
        }

        /// <summary>
        /// Übernimmt die gespeicherten Suchen (beim Start, aus dem Hintergrund): sie kommen <b>hinter</b> die schon in dieser Sitzung benutzten,
        /// Doppelte zählen einmal, höchstens <see cref="Max"/>. Danach gilt die Liste als geladen.
        /// </summary>
        public void Load(IReadOnlyList<SearchQuery>? stored)
        {
            bool changed;
            lock (_lock)
            {
                var keys = new HashSet<string>(_all.Select(Key));
                var merged = new List<SearchQuery>(_all);
                foreach (SearchQuery q in stored ?? [])
                    if (q != null && keys.Add(Key(Repair(q)))) merged.Add(Repair(q));
                if (merged.Count > Max) merged.RemoveRange(Max, merged.Count - Max);
                // M2: auch wenn die Datei nichts Neues brachte – in dieser Sitzung schon Gesuchtes muss jetzt gespeichert werden
                changed = merged.Count > 0;
                _all = merged;
                _loaded = true;
            }
            if (changed) Changed?.Invoke();
        }

        /// <summary>Vergisst alle Suchen.</summary>
        public void Clear()
        {
            lock (_lock) _all.Clear();
            Changed?.Invoke();
        }

        /// <summary>Schnappschuss für searches.json.</summary>
        public RecentSearchesFile ToFile() => new() { Items = All.ToList() };

        /// <summary>Werte, die in einer von Hand bearbeiteten Datei null sein können, auf die Vorgaben setzen.</summary>
        static SearchQuery Repair(SearchQuery q) => q.Text != null && q.Name != null && q.Folders != null ? q
            : q with { Text = q.Text ?? "", Name = q.Name ?? "", Folders = q.Folders ?? [] };
    }
}
