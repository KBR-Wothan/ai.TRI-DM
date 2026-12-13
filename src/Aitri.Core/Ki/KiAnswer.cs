using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aitri
{
    /// <summary>Eine Antwort der KI taugt nicht; die Meldung ist übersetzt und für den Nutzer bestimmt.</summary>
    internal sealed class KiAnswerException(string message) : Exception(message);

    /// <summary>
    /// Gemeinsame Hilfen der KI-Funktionen für die strenge Prüfung einer Antwort (jedes Feld nur einmal und nur bekannte, Pflichtangaben mit
    /// dem richtigen Typ) und für feste Schemas (überall <c>additionalProperties: false</c> und <c>required</c>). Was nicht passt, wird zur
    /// <see cref="KiAnswerException"/> mit übersetzter Meldung.
    /// </summary>
    internal static class KiAnswer
    {
        const int MaxShownLength = 60;

        static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        /// <summary>JSON-Text für eine Anfrage (Namen als Liste): Umlaute und Sonderzeichen bleiben lesbar, maskiert werden nur Anführungszeichen,
        /// Rückstrich und Steuerzeichen.</summary>
        public static string ToJson(JsonNode node) => node.ToJsonString(Readable);

        public static KiAnswerException Malformed() => new(L.T("Die Antwort der KI hat nicht das erwartete Format."));

        public static KiAnswerException Missing(string field) => new(L.F("In der Antwort der KI fehlt die Angabe „{0}“.", field));

        public static KiAnswerException Invalid(string field) => new(L.F("Die Angabe „{0}“ in der Antwort der KI ist ungültig.", field));

        public static KiAnswerException TooLong(string field) => new(L.F("Die Angabe „{0}“ in der Antwort der KI ist zu lang.", field));

        public static KiAnswerException Implausible(string why) => new(L.F("Die Antwort der KI ist unplausibel: {0}", why));

        /// <summary>Ein Objekt (sonst <see cref="Malformed"/>) mit jedem Feld nur einmal und nur aus <paramref name="allowed"/>.</summary>
        public static void CheckObject(JsonElement o, string[] allowed)
        {
            if (o.ValueKind != JsonValueKind.Object) throw Malformed();
            CheckFields(o, allowed);
        }

        /// <summary>Jedes Feld nur einmal und nur aus <paramref name="allowed"/>.</summary>
        public static void CheckFields(JsonElement o, string[] allowed)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty p in o.EnumerateObject())
            {
                if (!allowed.Contains(p.Name)) throw new KiAnswerException(L.F("Die Antwort der KI enthält ein unbekanntes Feld: {0}", Shown(p.Name)));
                if (!seen.Add(p.Name)) throw Invalid(p.Name);
            }
        }

        public static JsonElement Required(JsonElement o, string name)
            => o.TryGetProperty(name, out JsonElement v) && v.ValueKind != JsonValueKind.Null ? v : throw Missing(name);

        /// <summary>Pflichttext, auch leer.</summary>
        public static string Text(JsonElement o, string name)
        {
            JsonElement v = Required(o, name);
            return v.ValueKind == JsonValueKind.String ? v.GetString()! : throw Invalid(name);
        }

        /// <summary>Pflichttext, nicht leer.</summary>
        public static string RequiredString(JsonElement o, string name)
        {
            string s = Text(o, name);
            return s.Length == 0 ? throw Missing(name) : s;
        }

        public static bool Bool(JsonElement o, string name) => Required(o, name).ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Invalid(name),
        };

        /// <summary>Ganze Zahl in <paramref name="min"/>..<paramref name="max"/>.</summary>
        public static int Int(JsonElement o, string name, int min, int max)
        {
            JsonElement v = Required(o, name);
            if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int n) || n < min || n > max) throw Invalid(name);
            return n;
        }

        public static string? OptionalString(JsonElement o, string name)
        {
            if (!o.TryGetProperty(name, out JsonElement v) || v.ValueKind == JsonValueKind.Null) return null;
            return v.ValueKind == JsonValueKind.String ? v.GetString() : throw Invalid(name);
        }

        public static bool? OptionalBool(JsonElement o, string name)
        {
            if (!o.TryGetProperty(name, out JsonElement v) || v.ValueKind == JsonValueKind.Null) return null;
            return v.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw Invalid(name),
            };
        }

        /// <summary>Text aus der Antwort für eine Meldung: einzeilig, ohne Steuer-, Format- und Richtungszeichen (<see cref="DisplayText"/>), gekürzt.</summary>
        public static string Shown(string? s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder((int)Math.Min(s.Length, MaxShownLength + 1L));
            for (int i = 0; i < s.Length; i++)
            {
                DisplayText.Kind kind = DisplayText.Classify(s, i);
                if (kind == DisplayText.Kind.Drop) continue;
                if (kind == DisplayText.Kind.DropPair) { i++; continue; }
                int width = DisplayText.Width(kind);
                if (sb.Length + width > MaxShownLength) return sb.ToString().TrimEnd() + @"…";
                if (kind == DisplayText.Kind.Pair) sb.Append(s[i]).Append(s[++i]);
                else sb.Append(kind == DisplayText.Kind.Space ? ' ' : s[i]);
            }
            return sb.ToString().Trim();
        }

        /// <summary>Text aus der Antwort zum Anzeigen: Steuerzeichen, einzelne Ersatzzeichen und Zeilenumbrüche als Leerzeichen, Format- und
        /// Richtungszeichen entfernt (<see cref="DisplayText"/>), Leerraum zusammengefasst, außen ohne, höchstens <paramref name="max"/> Zeichen
        /// (dann mit „…“; ein Ersatzpaar wird nie getrennt).</summary>
        public static string Clean(string? s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder((int)Math.Min(s.Length, max + 1L));
            for (int i = 0; i < s.Length; i++)
            {
                DisplayText.Kind kind = DisplayText.Classify(s, i);
                if (kind == DisplayText.Kind.Drop) continue;
                if (kind == DisplayText.Kind.DropPair) { i++; continue; }
                bool space = kind == DisplayText.Kind.Space || (kind == DisplayText.Kind.Keep && char.IsWhiteSpace(s[i]));
                if (space && (sb.Length == 0 || sb[^1] == ' ')) continue;
                int width = DisplayText.Width(kind);
                if (sb.Length + width > max) return sb.ToString().TrimEnd() + @"…";
                if (kind == DisplayText.Kind.Pair) sb.Append(s[i]).Append(s[++i]);
                else sb.Append(space ? ' ' : s[i]);
            }
            return sb.ToString().TrimEnd();
        }

        // ---- Schema ----

        /// <summary>Objekt: alle Felder Pflicht, keine weiteren.</summary>
        public static JsonObject Obj(JsonObject properties) => new()
        {
            [@"type"] = @"object",
            [@"additionalProperties"] = false,
            [@"required"] = new JsonArray(properties.Select(p => (JsonNode?)JsonValue.Create(p.Key)).ToArray()),
            [@"properties"] = properties,
        };

        public static JsonObject Type(string type, string? description = null)
        {
            var o = new JsonObject { [@"type"] = type };
            if (description != null) o[@"description"] = description;
            return o;
        }

        public static JsonArray Strings(IEnumerable<string> values) => new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());

        /// <summary>Das fertige Schema als unveränderliches JSON.</summary>
        public static JsonElement Freeze(JsonObject schema)
        {
            using var doc = JsonDocument.Parse(schema.ToJsonString());
            return doc.RootElement.Clone();
        }
    }
}
