using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Aitri
{
    /// <summary>
    /// Tastenbelegung: eine Vorlage (<see cref="KeyMapTemplates"/>) plus eigene Änderungen je Befehl. Gespeichert werden nur die
    /// Änderungen (keys.json: {"template":"commander","overrides":{"nav.refresh":["F9"]}}); ein leeres Feld heißt "keine Taste".
    /// </summary>
    public sealed class KeyMap
    {
        /// <summary>Für die Bereichsumschaltung reserviert (Konzept 5.2a); kein Befehl darf sie belegen.</summary>
        public static readonly KeyChord[] Reserved = { new(Mods.Ctrl, "D1"), new(Mods.Ctrl, "D2"), new(Mods.Ctrl, "D3") };

        readonly IReadOnlyDictionary<string, IReadOnlyList<KeyChord>> _template;
        readonly SortedDictionary<string, KeyChord[]> _overrides = new(StringComparer.Ordinal);
        Dictionary<KeyChord, string>? _lookup;

        KeyMap(string template)
        {
            _template = KeyMapTemplates.Get(template);
            Template = template;
            ReservedChords = Reserved.Concat(KeyMapTemplates.ExtraReserved(template)).ToArray();
        }

        /// <summary>"commander" oder "mac".</summary>
        public string Template { get; }

        /// <summary>Alle Tasten, die in dieser Belegung nicht vergeben werden dürfen (<see cref="Reserved"/>, beim Mac auch Cmd+1 … Cmd+3).</summary>
        public IReadOnlyList<KeyChord> ReservedChords { get; }

        public bool IsReserved(KeyChord k) => ReservedChords.Contains(k);

        /// <summary>Gibt es eigene Änderungen gegenüber der Vorlage?</summary>
        public bool HasOverrides => _overrides.Count > 0;

        /// <summary>Wirft <see cref="ArgumentException"/> bei unbekanntem Vorlagennamen.</summary>
        public static KeyMap FromTemplate(string name) => new(name);

        /// <summary>Die Tasten eines Befehls (leer: nur über die Befehlspalette).</summary>
        public IReadOnlyList<KeyChord> For(string commandId)
        {
            if (_overrides.TryGetValue(commandId, out var o)) return o;
            return _template.TryGetValue(commandId, out var t) ? t : Array.Empty<KeyChord>();
        }

        /// <summary>Der Befehl auf dieser Taste, sonst null. Liegt eine Taste auf mehreren Befehlen, gewinnt eine eigene Änderung vor der Vorlage.</summary>
        public string? Lookup(KeyChord k)
        {
            if (string.IsNullOrEmpty(k.Key)) return null;
            _lookup ??= BuildLookup();
            return _lookup.TryGetValue(k, out var id) ? id : null;
        }

        /// <summary>
        /// Belegt einen Befehl neu (leere Liste = keine Taste). Wirft <see cref="ArgumentException"/>, wenn eine Taste reserviert ist;
        /// dann bleibt alles unverändert. Entspricht die Liste der Vorlage, entfällt die eigene Änderung.
        /// </summary>
        public void Set(string commandId, IReadOnlyList<KeyChord> chords)
        {
            foreach (var k in chords)
            {
                if (string.IsNullOrEmpty(k.Key)) throw new ArgumentException(L.T("Leere Taste"), nameof(chords));
                if (IsReserved(k)) throw new ArgumentException(L.F("{0} ist für die Bereichsumschaltung reserviert.", k.Display(Template == KeyMapTemplates.Mac)), nameof(chords));
            }
            SetUnchecked(commandId, chords);
        }

        void SetUnchecked(string commandId, IEnumerable<KeyChord> chords)
        {
            var list = chords.Distinct().ToArray();
            var template = _template.TryGetValue(commandId, out var t) ? t : Array.Empty<KeyChord>();
            if (list.SequenceEqual(template)) _overrides.Remove(commandId);
            else _overrides[commandId] = list;
            _lookup = null;
        }

        /// <summary>Tasten, die auf mehr als einem Befehl liegen, mit den Befehlen (sortiert).</summary>
        public IReadOnlyList<(KeyChord Chord, string[] CommandIds)> Conflicts()
        {
            var byChord = new Dictionary<KeyChord, SortedSet<string>>();
            foreach (var (id, chords) in Effective())
                foreach (var k in chords)
                {
                    if (!byChord.TryGetValue(k, out var ids)) byChord[k] = ids = new SortedSet<string>(StringComparer.Ordinal);
                    ids.Add(id);
                }
            return byChord.Where(kv => kv.Value.Count > 1)
                .OrderBy(kv => kv.Key.ToString(), StringComparer.Ordinal)
                .Select(kv => (kv.Key, kv.Value.ToArray()))
                .ToList();
        }

        /// <summary>Alle Befehle mit ihren tatsächlichen Tasten; eigene Änderungen zuerst (sie gehen beim Nachschlagen vor).</summary>
        IEnumerable<(string Id, IReadOnlyList<KeyChord> Chords)> Effective()
        {
            foreach (var (id, chords) in _overrides) yield return (id, chords);
            foreach (var (id, chords) in _template)
                if (!_overrides.ContainsKey(id)) yield return (id, chords);
        }

        Dictionary<KeyChord, string> BuildLookup()
        {
            var d = new Dictionary<KeyChord, string>();
            foreach (var (id, chords) in Effective())
                foreach (var k in chords) d.TryAdd(k, id);
            return d;
        }

        // ---- Datei ----

        public string ToJson()
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("template", Template);
                w.WriteStartObject("overrides");
                foreach (var (id, chords) in _overrides)
                {
                    w.WriteStartArray(id);
                    foreach (var k in chords) w.WriteStringValue(k.ToString());
                    w.WriteEndArray();
                }
                w.WriteEndObject();
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        /// <summary>
        /// Liest keys.json. Unbekannte Vorlage → "commander"; ungültige oder reservierte Tasten werden übergangen; Befehle, die dieses
        /// Programm (noch) nicht kennt, bleiben erhalten. Wirft <see cref="JsonException"/>, wenn der Text kein JSON-Objekt ist.
        /// </summary>
        public static KeyMap FromJson(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new JsonException(L.T("Die Tastenbelegung ist kein JSON-Objekt."));

            string template = KeyMapTemplates.Commander;
            if (root.TryGetProperty("template", out var t) && t.ValueKind == JsonValueKind.String
                && Array.IndexOf(KeyMapTemplates.Names, t.GetString()) >= 0)
                template = t.GetString()!;

            var map = new KeyMap(template);
            if (root.TryGetProperty("overrides", out var o) && o.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in o.EnumerateObject())
                {
                    if (p.Value.ValueKind != JsonValueKind.Array) continue;
                    var chords = new List<KeyChord>();
                    foreach (var e in p.Value.EnumerateArray())
                        if (e.ValueKind == JsonValueKind.String && KeyChord.TryParse(e.GetString(), out var k) && !map.IsReserved(k))
                            chords.Add(k);
                    map.SetUnchecked(p.Name, chords);
                }
            }
            return map;
        }
    }
}
