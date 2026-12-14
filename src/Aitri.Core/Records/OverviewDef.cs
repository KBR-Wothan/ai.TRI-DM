using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Aitri
{
    /// <summary>Darstellung einer eigenen Übersicht: Liste (eine Zeile je Beleg), gruppiert (bis zwei Ebenen) oder Kreuztabelle.</summary>
    public enum OverviewLayout { List, Grouped, Crosstab }

    /// <summary>Vergleich eines Filters: gleich, ungleich, enthält, beginnt mit, größer, kleiner, zwischen, leer, nicht leer, ist einer von.</summary>
    public enum FilterOp { Eq, Ne, Contains, StartsWith, Gt, Lt, Between, Empty, NotEmpty, In }

    /// <summary>Kennzahl einer Gruppe: Anzahl, Summe, Durchschnitt, Minimum, Maximum.</summary>
    public enum MeasureFn { Count, Sum, Avg, Min, Max }

    /// <summary>Eine Bedingung: Feld (Schlüssel aus <see cref="OverviewFields"/>), Vergleich, Wert(e) in Rohform (Datum yyyy-MM-dd, Zahl mit Punkt, Auswahlschlüssel).</summary>
    public sealed class OverviewCondition
    {
        public string Field = "";
        public FilterOp Op;
        public List<string> Values = [];
    }

    /// <summary>Eine Kennzahl; <see cref="MeasureFn.Count"/> ohne Feld, die übrigen auf einem Betrags- oder Zahlenfeld.</summary>
    public sealed class OverviewMeasure
    {
        public MeasureFn Fn;
        public string? Field;
    }

    /// <summary>Eine Sortierung: nach einem Feld oder nach der (ersten) Kennzahl (<see cref="OverviewDef.ByMeasure"/>).</summary>
    public sealed class OverviewSort
    {
        public string By = "";
        public bool Desc;
    }

    /// <summary>Fester Zeitraum über <c>@datum</c>: von/bis (yyyy-MM-dd, je einschließlich) und/oder die letzten n Kalenderjahre.</summary>
    public sealed class OverviewPeriod
    {
        public string? From, To;
        public int? LastYears;
    }

    /// <summary>
    /// Eine eigene Übersicht aus Bausteinen (Konzept Stand 5, Abschnitt 5.5): gespeicherte Beschreibung, die bei jedem Öffnen aus den
    /// aktuellen Belegdaten neu gerechnet wird (<see cref="CustomOverviews.Build"/>). Als JSON mit englischen Schlüsseln in camelCase und
    /// Aufzählungen als Text (<see cref="JsonOptions"/>); fehlende Angaben → Vorgabe, unbekannte Angaben werden überlesen.
    /// </summary>
    public sealed class OverviewDef
    {
        /// <summary>Formatversion, die diese Fassung von ai.TRI schreibt und ganz versteht.</summary>
        public const int CurrentFormat = 1;

        /// <summary>Sortierung nach der ersten Kennzahl statt nach einem Feld.</summary>
        public const string ByMeasure = @"@measure";

        public int Format = CurrentFormat;
        public string Name = "", Description = "", Source = @"documents";
        public List<string> Types = [], Clients = [];
        public OverviewPeriod Period = new();
        public List<OverviewCondition> Filters = [];
        public OverviewLayout Layout;
        public List<string> Columns = [], GroupBy = [];
        public string? ColumnsBy;
        public List<OverviewMeasure> Measures = [];
        public List<OverviewSort> Sort = [];
        public bool Totals = true;

        /// <summary>
        /// Die JSON-Einstellungen für Lesen und Schreiben: Felder in camelCase, Aufzählungen als Text in camelCase (unbekannter Text wird
        /// gelesen als undefinierter Wert, den <see cref="CustomOverviews.Build"/> als Problem meldet, statt die Datei unlesbar zu machen),
        /// null-Werte werden nicht geschrieben, „columns“ und „groupBy“ nur, wenn sie etwas enthalten; null beim Lesen → Vorgabe;
        /// Kommentare und nachgestellte Kommas erlaubt (von Hand bearbeitete Dateien); Textlisten (Typen, Werte eines Filters …) dürfen
        /// auch Zahlen oder Wahrheitswerte enthalten (werden zu Text, null-Einträge fallen weg). Eingerückt und ohne Maskierung von
        /// Umlauten (menschenlesbar).
        /// </summary>
        public static readonly JsonSerializerOptions JsonOptions = CreateOptions();

        static JsonSerializerOptions CreateOptions()
        {
            var o = new JsonSerializerOptions
            {
                IncludeFields = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                PropertyNameCaseInsensitive = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { Modify } },
            };
            o.Converters.Add(new LenientEnums());
            o.MakeReadOnly();
            return o;
        }

        static readonly LenientStrings Strings = new();

        static readonly HashSet<Type> Own = [typeof(OverviewDef), typeof(OverviewCondition), typeof(OverviewMeasure), typeof(OverviewSort), typeof(OverviewPeriod)];

        static void Modify(JsonTypeInfo ti)
        {
            if (!Own.Contains(ti.Type)) return;
            foreach (JsonPropertyInfo p in ti.Properties)
            {
                // null beim Lesen: die Vorgabe bleibt (Listen nie null, Name nie null …)
                if (p.Set is { } set && !p.PropertyType.IsValueType) p.Set = (obj, value) => { if (value != null) set(obj, value); };
                if (p.PropertyType == typeof(List<string>)) p.CustomConverter = Strings;
                if (ti.Type == typeof(OverviewDef) && p.Name is @"columns" or @"groupBy")
                    p.ShouldSerialize = static (_, value) => value is List<string> { Count: > 0 };
            }
        }

        /// <summary>Liste von Texten, die auch Zahlen und Wahrheitswerte annimmt (als Text); null-Einträge fallen weg.</summary>
        internal sealed class LenientStrings : JsonConverter<List<string>>
        {
            public override List<string>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                var list = new List<string>();
                if (reader.TokenType == JsonTokenType.Null) return null;
                if (reader.TokenType != JsonTokenType.StartArray)
                {
                    if (One(ref reader) is { } single) list.Add(single);
                    return list;
                }
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    if (One(ref reader) is { } v) list.Add(v);
                return list;
            }

            static string? One(ref Utf8JsonReader reader)
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.String: return reader.GetString();
                    case JsonTokenType.Number:
                        return reader.TryGetDecimal(out decimal d) ? d.ToString(CultureInfo.InvariantCulture) : reader.GetDouble().ToString(@"R", CultureInfo.InvariantCulture);
                    case JsonTokenType.True: return @"true";
                    case JsonTokenType.False: return @"false";
                    case JsonTokenType.StartObject:
                    case JsonTokenType.StartArray:
                        reader.Skip();
                        return null;
                    default: return null;
                }
            }

            public override void Write(Utf8JsonWriter writer, List<string> value, JsonSerializerOptions options)
            {
                writer.WriteStartArray();
                foreach (string s in value) writer.WriteStringValue(s);
                writer.WriteEndArray();
            }
        }

        /// <summary>Aufzählungen als Text in camelCase; unbekannter Text und Zahlen → undefinierter Wert (-1), nie eine Ausnahme.</summary>
        sealed class LenientEnums : JsonConverterFactory
        {
            public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

            public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
                => Activator.CreateInstance(typeof(EnumText<>).MakeGenericType(typeToConvert)) as JsonConverter
                    ?? throw new InvalidOperationException(typeToConvert.Name);
        }

        sealed class EnumText<T> : JsonConverter<T> where T : struct, Enum
        {
            static readonly T Unknown = (T)Enum.ToObject(typeof(T), -1);

            public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                if (reader.TokenType != JsonTokenType.String)
                {
                    reader.Skip();
                    return Unknown;
                }
                string s = reader.GetString() ?? "";
                // nur einzelne Namen, keine Zahlen als Text („5“ wäre bei Enum.TryParse gültig) und keine Listen („eq, ne“)
                if (s.Length == 0 || !char.IsLetter(s[0]) || s.Contains(',')) return Unknown;
                return Enum.TryParse(s, ignoreCase: true, out T v) && Enum.IsDefined(v) ? v : Unknown;
            }

            public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
                => writer.WriteStringValue(Enum.IsDefined(value) ? JsonNamingPolicy.CamelCase.ConvertName(value.ToString()) : @"unknown");
        }
    }
}
