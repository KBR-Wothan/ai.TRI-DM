using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aitri
{
    /// <summary>Ein Werkzeugfehler mit Text für das KI-Programm und Ergebnis für den Verlauf (gemeinsam für alle lesenden Werkzeuge).</summary>
    internal sealed class McpToolError(string message, string result, string? path = null) : Exception(message)
    {
        public string Result { get; } = result;
        public string? Path { get; } = path;
    }

    /// <summary>Bausteine der Eingabeschemata und Texte vom Client – gemeinsam für <see cref="FileTools"/> und <see cref="DocTools"/>.</summary>
    internal static class McpSchema
    {
        /// <summary>Ein Text vom Client für Meldung und Verlauf: sichtbar, höchstens 260 Zeichen.</summary>
        public static string Short(string? s)
        {
            s = DisplayText.Visible(s);
            return s.Length <= 260 ? s : s.Substring(0, char.IsHighSurrogate(s[259]) ? 259 : 260) + @"…";
        }

        /// <summary>
        /// Ein alternativer Datenstrom („datei.txt:strom“): ein Doppelpunkt nach der Wurzel (bzw. überhaupt, ohne vollständigen Pfad). Für alle
        /// Pfade aus Anfragen (lesende Werkzeuge und Pläne): so eine Anfrage ist „nicht gefunden“.
        /// </summary>
        public static bool HasStream(string request)
        {
            if (string.IsNullOrEmpty(request)) return false;
            string rest = FsPath.IsFullyQualified(request) ? request.Substring(Math.Min(request.Length, FsPath.Root(request).Length)) : request;
            return rest.Contains(':');
        }

        public static JsonObject Schema(JsonObject properties, string[] required)
        {
            var o = new JsonObject { [@"type"] = @"object", [@"properties"] = properties };
            if (required.Length > 0) o[@"required"] = new JsonArray(required.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray());
            o[@"additionalProperties"] = false;
            return o;
        }

        public static JsonObject Prop(string type, string description, JsonNode? dflt = null, int? min = null, int? max = null, string[]? choices = null)
        {
            var o = new JsonObject { [@"type"] = type, [@"description"] = description };
            if (choices != null) o[@"enum"] = new JsonArray(choices.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray());
            if (min != null) o[@"minimum"] = min;
            if (max != null) o[@"maximum"] = max;
            if (dflt != null) o[@"default"] = dflt;
            return o;
        }

        public static JsonObject PathArray(string description)
            => new() { [@"type"] = @"array", [@"items"] = new JsonObject { [@"type"] = @"string" }, [@"description"] = description };
    }

    /// <summary>Die Parameter eines Aufrufs, geprüft gegen das Schema: unbekannte Namen und falsche Arten sind Werkzeugfehler.</summary>
    internal sealed class McpArgs
    {
        readonly JsonElement _e;

        public McpArgs(JsonElement e, JsonObject schema)
        {
            _e = e;
            var known = (JsonObject)schema[@"properties"]!;
            foreach (JsonProperty p in e.EnumerateObject())
                if (!known.ContainsKey(p.Name)) throw Bad(L.F("Unbekannter Parameter: {0}", McpSchema.Short(p.Name)));
            if (schema[@"required"] is JsonArray req)
                foreach (JsonNode? r in req)
                    if (!e.TryGetProperty((string)r!, out JsonElement v) || v.ValueKind == JsonValueKind.Null)
                        throw Bad(L.F("Parameter fehlt: {0}", (string)r!));
        }

        public static McpToolError Bad(string message) => new McpToolError(message, McpLogEntry.Denied);

        static McpToolError Wrong(string name) => Bad(L.F("Ungültiger Wert für {0}", name));

        public bool Has(string name, out JsonElement v) => _e.TryGetProperty(name, out v) && v.ValueKind != JsonValueKind.Null;

        public string? Text(string name)
        {
            if (!Has(name, out JsonElement v)) return null;
            return v.ValueKind == JsonValueKind.String ? v.GetString() : throw Wrong(name);
        }

        public string Required(string name) => Text(name) ?? throw Bad(L.F("Parameter fehlt: {0}", name));

        public bool Bool(string name, bool dflt)
        {
            if (!Has(name, out JsonElement v)) return dflt;
            return v.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw Wrong(name),
            };
        }

        public int? Int(string name, int min, int max)
        {
            if (!Has(name, out JsonElement v)) return null;
            if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int i) || i < min || i > max) throw Wrong(name);
            return i;
        }

        public long? Long(string name)
        {
            if (!Has(name, out JsonElement v)) return null;
            if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out long i) || i < 0) throw Wrong(name);
            return i;
        }

        /// <summary>Ein Datum (ISO 8601, „2025-03-01“ oder mit Uhrzeit); gemeint ist der Tag.</summary>
        public DateTime? Date(string name)
        {
            string? s = Text(name);
            if (s == null) return null;
            if (!DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime d)) throw Wrong(name);
            return d.Date;
        }

        public string? Choice(string name, string[] choices)
        {
            string? s = Text(name);
            if (s != null && !choices.Contains(s, StringComparer.Ordinal)) throw Wrong(name);
            return s;
        }

        public string[]? Texts(string name)
        {
            if (!Has(name, out JsonElement v)) return null;
            if (v.ValueKind != JsonValueKind.Array) throw Wrong(name);
            var list = new List<string>();
            foreach (JsonElement x in v.EnumerateArray())
                list.Add(x.ValueKind == JsonValueKind.String ? x.GetString()! : throw Wrong(name));
            return list.ToArray();
        }

        /// <summary>Die Stelle aus <c>cursor</c> (0 ohne); eine ungültige Fortsetzung ist ein Werkzeugfehler.</summary>
        public int Cursor()
        {
            string? c = Text(@"cursor");
            return McpProtocol.TryDecodeCursor(c, out int offset) ? offset : throw Bad(L.T("Ungültige Fortsetzung (cursor)."));
        }
    }
}
