using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aitri
{
    /// <summary>Eine Aktion der Befehlspalette in Alltagssprache – eine geschlossene Menge: Filtern, Markieren, Sortieren, Befehl.</summary>
    public abstract record PaletteAction
    {
        private protected PaletteAction() { }
    }

    /// <summary>Kriterienfilter im aktiven Panel setzen (<see cref="DirectoryView.SetCriteria"/>; der Textfilter bleibt).</summary>
    public sealed record FilterAction(FilterCriteria Criteria) : PaletteAction;

    /// <summary>Sichtbare Einträge nach Kriterien markieren (<paramref name="Mark"/> true) bzw. entmarkieren (<see cref="DirectoryView.MarkCriteria"/>).</summary>
    public sealed record MarkAction(FilterCriteria Criteria, bool Mark) : PaletteAction;

    /// <summary>Sortieren in der angegebenen Richtung (<see cref="DirectoryView.SetSort(SortKey, bool)"/>).</summary>
    public sealed record SortAction(SortKey Key, bool Descending) : PaletteAction;

    /// <summary>Einen Befehl der Registry ausführen – nur Befehle der Palette, keine KI-Befehle (<see cref="PaletteTranslator.IsOffered"/>).</summary>
    public sealed record CommandAction(string CommandId) : PaletteAction;

    /// <summary>
    /// Geprüfter Plan: die Aktionen der Reihe nach (ein Befehl höchstens einmal und nur am Ende), die Zusammenfassung für die Vorschau
    /// (aus den geprüften Aktionen gebildet – sie zeigt, was wirklich geschieht), ob der Befehl Dateien ändert und ob er erst nach einer
    /// Rückfrage laufen darf (<see cref="NeedsConfirm"/>: jeder Befehl außer reinen Lese- und Auswahlbefehlen, <see cref="CommandDef.KiDirect"/>).
    /// Filtern, Markieren und Sortieren laufen immer direkt.
    /// </summary>
    public sealed record PalettePlan(IReadOnlyList<PaletteAction> Actions, string Summary, bool ModifiesFiles, bool NeedsConfirm);

    /// <summary>
    /// Befehlspalette in Alltagssprache („alle PDFs größer 5 MB von letzter Woche“): baut die Anfrage an die KI und prüft deren Antwort.
    /// <para>
    /// Gesendet wird nur der Satz (<see cref="KiData.Sentence"/>), dazu die Sortierschlüssel mit ihren Spaltennamen, die Befehle der Palette
    /// (Id und Name, ohne KI-Befehle) und das heutige Datum ohne Uhrzeit – keine Datei- oder Ordnernamen, keine Pfade. Die Antwort folgt
    /// einem festen JSON-Schema (überall <c>additionalProperties: false</c> und <c>required</c>); <see cref="Parse"/> prüft sie trotzdem
    /// vollständig und lehnt alles ab, was nicht eindeutig passt (unbekannte Typen, Felder, Befehle und Sortierschlüssel, fehlende
    /// Pflichtangaben, unplausible Werte). Eine abgelehnte Antwort wird nie ausgeführt.
    /// </para>
    /// </summary>
    public static class PaletteTranslator
    {
        /// <summary>Höchstens so viele Aktionen in einem Plan.</summary>
        public const int MaxActions = 10;

        const int MaxExtensionLength = 32, MaxNameLength = 255, MaxShownLength = 60;

        const string Filter = @"filter", Mark = @"mark", Unmark = @"unmark", Sort = @"sort", Command = @"command";

        /// <summary>Sortierschlüssel der Antwort, mit dem Spaltennamen (deutsch, übersetzt über <see cref="L.T"/>).</summary>
        static readonly (string Key, SortKey Sort, string Title)[] SortKeys =
        [
            (@"name", SortKey.Name, "Name"),
            (@"ext", SortKey.Ext, "Endung"),
            (@"size", SortKey.Size, "Größe"),
            (@"modified", SortKey.Modified, "Geändert"),
            (@"created", SortKey.Created, "Erstellt"),
        ];

        static readonly string[] RootFields = [@"summary", @"actions"];
        static readonly string[] ActionFields = [@"type", @"criteria", @"sortKey", @"descending", @"commandId"];
        static readonly string[] CriteriaFields =
            [@"extensions", @"minBytes", @"maxBytes", @"modifiedFrom", @"modifiedTo", @"nameContains", @"foldersOnly"];

        const string SystemPrompt = @"You translate one sentence, typed into the command palette of a two-panel file manager, into a plan of actions on the active panel. Reply only with JSON that matches the schema.

Actions (field ""type""):
- ""filter"": show only the entries that match ""criteria"" (replaces an earlier criteria filter; the panel's text filter stays).
- ""mark"" / ""unmark"": mark or unmark the visible entries that match ""criteria"".
- ""sort"": sort by ""sortKey"" (one of the sort keys listed in the request); ""descending"" true sorts descending.
- ""command"": run the command ""commandId"" - only an id from the command list in the request, at most one command, and only as the last action.
Fields that do not belong to the action's type are null.

Criteria (all fields that are set must hold at once; null = no condition):
- ""extensions"": file extensions without dot, e.g. [""pdf"", ""docx""].
- ""minBytes"" / ""maxBytes"": inclusive size limits in bytes; 1 KB = 1024, 1 MB = 1048576, 1 GB = 1073741824 bytes (""larger than 5 MB"" means minBytes 5242880).
- ""modifiedFrom"" / ""modifiedTo"": inclusive dates of the last change as YYYY-MM-DD (local dates). Compute relative dates (""yesterday"", ""last week"", ""this year"") from today's date given in the request.
- ""nameContains"": text that the name contains (case-insensitive).
- ""foldersOnly"": true = folders only, false = files only, null = the criteria concern files and folders stay visible. Size and extension apply to files only.

If the sentence cannot be expressed with these actions, return an empty ""actions"" list and explain why in ""summary"".
""summary"": one short sentence, in the language of the user's sentence, that describes the plan.";

        static readonly JsonElement Schema = BuildSchema();

        /// <summary>Gehört der Befehl in die Liste für die KI (und darf eine Antwort ihn nennen)? Nur Palettenbefehle, keine KI-Befehle.</summary>
        public static bool IsOffered(CommandDef d)
            => d.InPalette && !d.Id.StartsWith(@"ki.", StringComparison.Ordinal) && !string.Equals(d.Category, @"KI", StringComparison.Ordinal);

        /// <summary>Der Satz für die KI: ohne Leerraum außen und ohne das „?“ am Anfang (damit erzwingt man in der Palette die KI).</summary>
        public static string Sentence(string text)
        {
            string t = (text ?? "").Trim();
            return t.StartsWith('?') ? t.Substring(1).Trim() : t;
        }

        /// <summary>
        /// Die Anfrage: Systemanweisung, ein Teil mit Datum (ohne Uhrzeit), Sortierschlüsseln samt Spaltennamen und den Befehlen der Palette
        /// (Id: Name), danach der Satz als eigener Teil. Schema fest; <see cref="KiRequest.Sends"/> = <see cref="KiData.Sentence"/>.
        /// </summary>
        public static KiRequest BuildRequest(string sentence, IReadOnlyList<CommandDef> commands, DateTime nowLocal)
        {
            ArgumentNullException.ThrowIfNull(commands);
            var sb = new StringBuilder();
            sb.Append(@"Today: ").Append(nowLocal.ToString(@"yyyy-MM-dd (dddd)", CultureInfo.InvariantCulture)).Append('\n');
            sb.Append(@"Sort keys (key = column name): ")
                .Append(string.Join(@", ", SortKeys.Select(k => k.Key + @" = " + OneLine(L.T(k.Title))))).Append('\n');
            sb.Append(@"Commands (id: name):").Append('\n');
            foreach (CommandDef d in commands)
                if (IsOffered(d)) sb.Append(d.Id).Append(@": ").Append(OneLine(L.T(d.Name))).Append('\n');
            sb.Append(@"The user's sentence follows as the next part.");
            return new KiRequest(KiFeature.Palette, SystemPrompt, [new KiText(sb.ToString()), new KiText(Sentence(sentence))], Schema, KiData.Sentence);
        }

        static string OneLine(string s) => s.Replace('\r', ' ').Replace('\n', ' ');

        /// <summary>
        /// Prüft die Antwort der KI. Liefert den Plan oder null mit <paramref name="problem"/> (übersetzte Meldung für den Nutzer): bei
        /// falscher Form, unbekannten oder doppelten Feldern, Feldern, die nicht zum Aktionstyp passen (widersprüchlich, z. B. „sort“ mit
        /// „commandId“), unbekanntem Aktionstyp, Befehl (nicht in der Palette, KI-Befehl, falsche
        /// Schreibweise) oder Sortierschlüssel, fehlenden Pflichtangaben, unplausiblen Werten (negative Größen, Von nach Bis, Endungen mit
        /// Pfadtrennern, Kriterien ohne Bedingung, Ordner mit Größe oder Endung), keiner oder zu vielen Aktionen und einem Befehl, der nicht
        /// allein am Ende steht. <paramref name="culture"/>: für Größen und Datumsangaben der Zusammenfassung (Standard: die aktuelle Kultur).
        /// </summary>
        public static PalettePlan? Parse(JsonElement json, CommandRegistry registry, out string? problem, CultureInfo? culture = null)
        {
            ArgumentNullException.ThrowIfNull(registry);
            try
            {
                PalettePlan plan = ParsePlan(json, registry, culture ?? CultureInfo.CurrentCulture);
                problem = null;
                return plan;
            }
            catch (BadAnswerException e)
            {
                problem = e.Message;
                return null;
            }
        }

        /// <summary>Die Antwort taugt nicht; die Meldung ist übersetzt und für den Nutzer bestimmt.</summary>
        sealed class BadAnswerException(string message) : Exception(message);

        static BadAnswerException Malformed() => new(L.T("Die Antwort der KI hat nicht das erwartete Format."));

        static BadAnswerException Missing(string field) => new(L.F("In der Antwort der KI fehlt die Angabe „{0}“.", field));

        static BadAnswerException Invalid(string field) => new(L.F("Die Angabe „{0}“ in der Antwort der KI ist ungültig.", field));

        static BadAnswerException Implausible(string why) => new(L.F("Die Antwort der KI ist unplausibel: {0}", why));

        static PalettePlan ParsePlan(JsonElement json, CommandRegistry registry, CultureInfo c)
        {
            if (json.ValueKind != JsonValueKind.Object) throw Malformed();
            CheckFields(json, RootFields);
            if (!json.TryGetProperty(@"summary", out JsonElement summaryValue) || summaryValue.ValueKind == JsonValueKind.Null) throw Missing(@"summary");
            if (summaryValue.ValueKind != JsonValueKind.String) throw Invalid(@"summary");
            string summary = Shown(summaryValue.GetString());
            if (!json.TryGetProperty(@"actions", out JsonElement list) || list.ValueKind == JsonValueKind.Null) throw Missing(@"actions");
            if (list.ValueKind != JsonValueKind.Array) throw Invalid(@"actions");
            int count = list.GetArrayLength();
            if (count == 0)
                throw new BadAnswerException(summary.Length > 0
                    ? L.F("Die KI hat keine passende Aktion gefunden: {0}", summary)
                    : L.T("Die KI hat keine Aktion vorgeschlagen."));
            if (count > MaxActions) throw Implausible(L.F("{0} Aktionen (höchstens {1}).", count, MaxActions));

            var actions = new List<PaletteAction>(count);
            foreach (JsonElement a in list.EnumerateArray()) actions.Add(ParseAction(a, registry));
            int commands = actions.Count(a => a is CommandAction);
            if (commands > 1 || (commands == 1 && actions[^1] is not CommandAction))
                throw Implausible(L.T("höchstens ein Befehl, und nur als letzte Aktion."));

            CommandDef? def = actions[^1] is CommandAction last ? Find(registry, last.CommandId) : null;
            return new PalettePlan(actions, Describe(actions, registry, c), def?.ModifiesFiles == true, def != null && !def.KiDirect);
        }

        static PaletteAction ParseAction(JsonElement a, CommandRegistry registry)
        {
            if (a.ValueKind != JsonValueKind.Object) throw Malformed();
            CheckFields(a, ActionFields);
            string type = RequiredString(a, @"type");
            // Felder, die nicht zum Typ gehören, müssen fehlen oder null sein – sonst ist die Antwort widersprüchlich
            // (z. B. „sort“ mit einem Befehl): nichts davon wird stillschweigend übergangen
            string[] own = type switch
            {
                Filter or Mark or Unmark => [@"criteria"],
                Sort => [@"sortKey", @"descending"],
                Command => [@"commandId"],
                _ => throw new BadAnswerException(L.F("Die KI schlägt eine unbekannte Aktion vor: {0}", Shown(type))),
            };
            foreach (JsonProperty p in a.EnumerateObject())
                if (p.Name != @"type" && !own.Contains(p.Name) && p.Value.ValueKind != JsonValueKind.Null)
                    throw new BadAnswerException(L.F("Die Antwort der KI ist widersprüchlich: „{0}“ passt nicht zur Aktion „{1}“.", p.Name, type));
            switch (type)
            {
                case Filter:
                    return new FilterAction(ParseCriteria(Required(a, @"criteria")));
                case Mark or Unmark:
                    return new MarkAction(ParseCriteria(Required(a, @"criteria")), type == Mark);
                case Sort:
                    string key = RequiredString(a, @"sortKey");
                    foreach (var k in SortKeys)
                        if (k.Key == key) return new SortAction(k.Sort, OptionalBool(a, @"descending") ?? false);
                    throw new BadAnswerException(L.F("Die KI schlägt eine unbekannte Sortierung vor: {0}", Shown(key)));
                case Command:
                    string id = RequiredString(a, @"commandId");
                    if (Find(registry, id) == null) throw new BadAnswerException(L.F("Die KI schlägt einen unbekannten Befehl vor: {0}", Shown(id)));
                    return new CommandAction(id);
                default:
                    throw new BadAnswerException(L.F("Die KI schlägt eine unbekannte Aktion vor: {0}", Shown(type)));
            }
        }

        /// <summary>Ein Befehl, den die Palette der KI anbietet – genau diese Id (Groß/Klein zählt).</summary>
        static CommandDef? Find(CommandRegistry registry, string id)
            => registry.All.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.Ordinal) && IsOffered(d));

        static FilterCriteria ParseCriteria(JsonElement c)
        {
            if (c.ValueKind != JsonValueKind.Object) throw Invalid(@"criteria");
            CheckFields(c, CriteriaFields);
            IReadOnlyList<string>? extensions = ParseExtensions(c);
            long? min = OptionalSize(c, @"minBytes"), max = OptionalSize(c, @"maxBytes");
            DateTime? from = OptionalDate(c, @"modifiedFrom"), to = OptionalDate(c, @"modifiedTo");
            string? name = OptionalString(c, @"nameContains")?.Trim();
            if (name is { Length: 0 }) name = null;
            if (name != null && (name.Length > MaxNameLength || name.Any(ch => ch is '/' or '\\' || char.IsControl(ch)))) throw Invalid(@"nameContains");
            bool? folders = OptionalBool(c, @"foldersOnly");

            if (min > max) throw Implausible(L.T("die Mindestgröße liegt über der Höchstgröße."));
            if (from > to) throw Implausible(L.T("das Von-Datum liegt nach dem Bis-Datum."));
            if (folders == true && (extensions != null || min != null || max != null))
                throw Implausible(L.T("Ordner haben weder Größe noch Endung."));
            var criteria = new FilterCriteria(extensions, min, max, from, to, name, folders);
            if (criteria.IsEmpty) throw Implausible(L.T("Kriterien ohne jede Bedingung."));
            return criteria;
        }

        /// <summary>Endungen ohne „*.“ und Punkt, klein, ohne Doppelte; leere Liste = keine Bedingung. Pfadtrenner, Platzhalter, „..“: ungültig.</summary>
        static IReadOnlyList<string>? ParseExtensions(JsonElement c)
        {
            if (!c.TryGetProperty(@"extensions", out JsonElement v) || v.ValueKind == JsonValueKind.Null) return null;
            if (v.ValueKind != JsonValueKind.Array) throw Invalid(@"extensions");
            var list = new List<string>();
            foreach (JsonElement e in v.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.String) throw Invalid(@"extensions");
                string x = e.GetString()!.Trim();
                if (x.StartsWith('*')) x = x.Substring(1);
                if (x.StartsWith('.')) x = x.Substring(1);
                if (x.Length == 0 || x.Length > MaxExtensionLength || x.EndsWith('.') || x.Contains(@"..", StringComparison.Ordinal)
                    || x.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch) || ch is '/' or '\\' or '*' or '?' or ':' or ';' or '<' or '>' or '|' or '"'))
                    throw Invalid(@"extensions");
                x = x.ToLowerInvariant();
                if (!list.Contains(x)) list.Add(x);
            }
            return list.Count == 0 ? null : list;
        }

        /// <summary>Jedes Feld nur einmal und nur aus <paramref name="allowed"/>.</summary>
        static void CheckFields(JsonElement o, string[] allowed)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty p in o.EnumerateObject())
            {
                if (!allowed.Contains(p.Name)) throw new BadAnswerException(L.F("Die Antwort der KI enthält ein unbekanntes Feld: {0}", Shown(p.Name)));
                if (!seen.Add(p.Name)) throw Invalid(p.Name);
            }
        }

        static JsonElement Required(JsonElement o, string name)
            => o.TryGetProperty(name, out JsonElement v) && v.ValueKind != JsonValueKind.Null ? v : throw Missing(name);

        static string RequiredString(JsonElement o, string name)
        {
            JsonElement v = Required(o, name);
            if (v.ValueKind != JsonValueKind.String) throw Invalid(name);
            string s = v.GetString()!;
            return s.Length == 0 ? throw Missing(name) : s;
        }

        static string? OptionalString(JsonElement o, string name)
        {
            if (!o.TryGetProperty(name, out JsonElement v) || v.ValueKind == JsonValueKind.Null) return null;
            return v.ValueKind == JsonValueKind.String ? v.GetString() : throw Invalid(name);
        }

        static bool? OptionalBool(JsonElement o, string name)
        {
            if (!o.TryGetProperty(name, out JsonElement v) || v.ValueKind == JsonValueKind.Null) return null;
            return v.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw Invalid(name),
            };
        }

        /// <summary>Ganze Zahl ≥ 0 (Byte).</summary>
        static long? OptionalSize(JsonElement o, string name)
        {
            if (!o.TryGetProperty(name, out JsonElement v) || v.ValueKind == JsonValueKind.Null) return null;
            if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out long n)) throw Invalid(name);
            return n < 0 ? throw Implausible(L.F("negative Größe in „{0}“.", name)) : n;
        }

        /// <summary>Genau JJJJ-MM-TT, ein gültiger Tag.</summary>
        static DateTime? OptionalDate(JsonElement o, string name)
        {
            string? s = OptionalString(o, name);
            if (s == null) return null;
            return DateTime.TryParseExact(s, @"yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d) ? d : throw Invalid(name);
        }

        /// <summary>Text aus der Antwort für eine Meldung: einzeilig, ohne Steuerzeichen, gekürzt.</summary>
        static string Shown(string? s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(Math.Min(s.Length, MaxShownLength + 1));
            foreach (char ch in s)
            {
                if (sb.Length == MaxShownLength) return sb.ToString().TrimEnd() + @"…";
                sb.Append(char.IsControl(ch) ? ' ' : ch);
            }
            return sb.ToString().Trim();
        }

        // ---- Zusammenfassung ----

        /// <summary>Was der Plan tut, aus den geprüften Aktionen (nicht der Text der KI), z. B. „Filter: *.pdf, ≥ 5 MB · Befehl: Kopieren“.</summary>
        static string Describe(IReadOnlyList<PaletteAction> actions, CommandRegistry registry, CultureInfo c)
            => string.Join(@" · ", actions.Select(a => a switch
            {
                FilterAction f => L.F("Filter: {0}", f.Criteria.Describe(c)),
                MarkAction { Mark: true } m => L.F("Markieren: {0}", m.Criteria.Describe(c)),
                MarkAction m => L.F("Markierung aufheben: {0}", m.Criteria.Describe(c)),
                SortAction s => s.Descending ? L.F("Sortieren: {0} absteigend", SortTitle(s.Key)) : L.F("Sortieren: {0} aufsteigend", SortTitle(s.Key)),
                CommandAction x => L.F("Befehl: {0}", L.T(Find(registry, x.CommandId)?.Name ?? x.CommandId)),
                _ => throw new InvalidOperationException(),
            }));

        static string SortTitle(SortKey k)
        {
            foreach (var s in SortKeys)
                if (s.Sort == k) return L.T(s.Title);
            return k.ToString();
        }

        // ---- Schema ----

        /// <summary>
        /// Das feste Schema: Objekt mit „summary“ und „actions“; jede Aktion mit „type“ (filter, mark, unmark, sort, command) und allen übrigen
        /// Feldern (nicht zutreffende null); Kriterien mit allen Feldern (null = keine Bedingung). Überall additionalProperties false und
        /// required – so verlangen es die strukturierten Antworten der Anbieter.
        /// </summary>
        static JsonElement BuildSchema()
        {
            static JsonObject Obj(JsonObject properties) => new()
            {
                [@"type"] = @"object",
                [@"additionalProperties"] = false,
                [@"required"] = new JsonArray(properties.Select(p => (JsonNode?)JsonValue.Create(p.Key)).ToArray()),
                [@"properties"] = properties,
            };
            static JsonObject OrNull(JsonObject schema, string description) => new()
            {
                [@"anyOf"] = new JsonArray(schema, new JsonObject { [@"type"] = @"null" }),
                [@"description"] = description,
            };
            static JsonObject Type(string type) => new() { [@"type"] = type };
            static JsonArray Strings(IEnumerable<string> values) => new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());

            JsonObject criteria = Obj(new JsonObject
            {
                [@"extensions"] = OrNull(new JsonObject { [@"type"] = @"array", [@"items"] = Type(@"string") }, @"File extensions without dot."),
                [@"minBytes"] = OrNull(Type(@"integer"), @"Inclusive minimum size in bytes."),
                [@"maxBytes"] = OrNull(Type(@"integer"), @"Inclusive maximum size in bytes."),
                [@"modifiedFrom"] = OrNull(new JsonObject { [@"type"] = @"string", [@"format"] = @"date" }, @"First day (inclusive), YYYY-MM-DD."),
                [@"modifiedTo"] = OrNull(new JsonObject { [@"type"] = @"string", [@"format"] = @"date" }, @"Last day (inclusive), YYYY-MM-DD."),
                [@"nameContains"] = OrNull(Type(@"string"), @"Text the name contains, case-insensitive."),
                [@"foldersOnly"] = OrNull(Type(@"boolean"), @"true = folders only, false = files only, null = files (folders stay visible)."),
            });
            JsonObject action = Obj(new JsonObject
            {
                [@"type"] = new JsonObject { [@"type"] = @"string", [@"enum"] = Strings([Filter, Mark, Unmark, Sort, Command]) },
                [@"criteria"] = OrNull(criteria, @"For filter, mark and unmark."),
                [@"sortKey"] = OrNull(new JsonObject { [@"type"] = @"string", [@"enum"] = Strings(SortKeys.Select(k => k.Key)) }, @"For sort."),
                [@"descending"] = OrNull(Type(@"boolean"), @"For sort."),
                [@"commandId"] = OrNull(Type(@"string"), @"For command: an id from the command list."),
            });
            JsonObject root = Obj(new JsonObject
            {
                [@"summary"] = new JsonObject { [@"type"] = @"string", [@"description"] = @"One short sentence describing the plan." },
                [@"actions"] = new JsonObject { [@"type"] = @"array", [@"items"] = action },
            });
            using var doc = JsonDocument.Parse(root.ToJsonString());
            return doc.RootElement.Clone();
        }
    }
}
