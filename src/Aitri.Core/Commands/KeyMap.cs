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
        /// <summary>Zahl der Bereichsmenüs der Menüleiste mit Taste (Strg+1 … Strg+6, Mac Cmd+1 … Cmd+6).</summary>
        public const int AreaKeys = 6;

        /// <summary>
        /// Für die Bereichsmenüs reserviert (Konzept 5.2a; Strg+1 … Strg+6 in der Reihenfolge der Menüleiste); kein Befehl darf sie belegen.
        /// </summary>
        public static readonly KeyChord[] Reserved = Enumerable.Range(1, AreaKeys).Select(n => new KeyChord(Mods.Ctrl, "D" + n)).ToArray();

        /// <summary>Der Bereich (0 = erster), den diese Taste öffnet – Strg+Ziffer, beim Mac auch Cmd+Ziffer; sonst -1.</summary>
        public int AreaOf(KeyChord k)
        {
            if (!IsReserved(k) || k.Key.Length != 2 || k.Key[0] != 'D' || k.Key[1] is < '1' or > '9') return -1;
            return k.Key[1] - '1';
        }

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

        /// <summary>Alle Tasten, die in dieser Belegung nicht vergeben werden dürfen (<see cref="Reserved"/>, beim Mac auch Cmd+1 … Cmd+6).</summary>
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

        /// <summary>
        /// Die Tasten des Befehls, die beim Drücken auch zu ihm führen (<see cref="Lookup"/> liefert ihn), in der Reihenfolge von
        /// <see cref="For"/>. Eine Taste, die eine eigene Änderung eines anderen Befehls verdeckt, fehlt. Grundlage jeder Tastenanzeige
        /// (F-Tasten-Leiste, Rechtsklickmenü, Palette, Titelleiste, Gründe); nur die Tastenbelegung selbst zeigt <see cref="For"/>.
        /// </summary>
        public IReadOnlyList<KeyChord> Effective(string commandId)
        {
            IReadOnlyList<KeyChord> all = For(commandId);
            return all.All(k => Lookup(k) == commandId) ? all : all.Where(k => Lookup(k) == commandId).ToArray();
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
            foreach (var (id, chords) in AllEffective())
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

        /// <summary>Führt mindestens eine Taste des Befehls beim Drücken auch zu ihm (keine verdeckt ihn eine eigene Änderung eines anderen)?</summary>
        public bool IsReachable(string commandId) => Effective(commandId).Count > 0;

        /// <summary>
        /// Sorgt dafür, dass die Befehle, die nur per Taste erreichbar sind (<paramref name="keyOnly"/>: nicht in der Befehlspalette), eine
        /// wirksame Taste behalten: hat einer keine, gilt für ihn wieder die Vorlage (seine eigene Änderung entfällt), und eigene Änderungen
        /// anderer Befehle, die diese Tasten verdecken, verlieren sie. Befehle, die auch in der Vorlage keine Taste haben (cmdline.run),
        /// bleiben, wie sie sind. Liefert die Befehle, die so ihre Taste zurückbekommen haben.
        /// </summary>
        public IReadOnlyList<string> EnsureReachable(IEnumerable<string> keyOnly)
        {
            var restored = new List<string>();
            foreach (string id in keyOnly)
            {
                if (IsReachable(id) || !_template.TryGetValue(id, out IReadOnlyList<KeyChord>? template) || template.Count == 0) continue;
                _overrides.Remove(id);
                foreach ((string other, KeyChord[] chords) in _overrides.ToList())
                    if (chords.Any(template.Contains)) SetUnchecked(other, chords.Where(k => !template.Contains(k)));
                _lookup = null;
                restored.Add(id);
            }
            return restored;
        }

        /// <summary>Alle Befehle mit ihren tatsächlichen Tasten; eigene Änderungen zuerst (sie gehen beim Nachschlagen vor).</summary>
        IEnumerable<(string Id, IReadOnlyList<KeyChord> Chords)> AllEffective()
        {
            foreach (var (id, chords) in _overrides) yield return (id, chords);
            foreach (var (id, chords) in _template)
                if (!_overrides.ContainsKey(id)) yield return (id, chords);
        }

        Dictionary<KeyChord, string> BuildLookup()
        {
            var d = new Dictionary<KeyChord, string>();
            foreach (var (id, chords) in AllEffective())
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

        /// <summary>
        /// Liest eine Tastenbelegung aus einer Datei, die der Nutzer importiert. Strenger als <see cref="FromJson"/>: verlangt ein JSON-Objekt
        /// mit bekannter Vorlage ("template") oder eigenen Änderungen ("overrides" als Objekt) – ein leeres Objekt, eine settings.json o. Ä.
        /// ist keine Tastenbelegung. False ohne Ausnahme, wenn nicht.
        /// </summary>
        public static bool TryImport(string json, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out KeyMap? map)
        {
            map = null;
            try
            {
                using (var doc = JsonDocument.Parse(json))
                {
                    JsonElement root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) return false;
                    bool template = root.TryGetProperty("template", out var t) && t.ValueKind == JsonValueKind.String
                        && Array.IndexOf(KeyMapTemplates.Names, t.GetString()) >= 0;
                    bool overrides = root.TryGetProperty("overrides", out var o) && o.ValueKind == JsonValueKind.Object;
                    if (!template && !overrides) return false;
                }
                map = FromJson(json);
                return true;
            }
            catch (JsonException) { return false; }
        }
    }
}
