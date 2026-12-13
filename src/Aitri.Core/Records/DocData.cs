using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static Aitri.KiAnswer;

namespace Aitri
{
    /// <summary>
    /// Ein Feld der Belegdaten, wie die KI es abliest: Schlüssel (<see cref="DocTypes"/>), Wert (normalisiert: Datum „yyyy-MM-dd“, Beträge und
    /// Zahlen mit Punkt), Sicherheit, Seite (1 …; 0 = unbekannt) und Fundstelle (kurzer Textausschnitt). In Transfer.json als Felder.
    /// </summary>
    public sealed class DocField
    {
        public string Name = "", Value = "", Excerpt = "";
        public Certainty Certainty = Certainty.Low;
        public int Page;
    }

    /// <summary>
    /// Belegdaten eines Dokuments (Konzept „Daten aus Belegen“, Stufe A): Belegtyp, Mandant (Vorgabe „privat“), Adressat und seine Art, die
    /// Felder, die Hinweise beim Lesen (<see cref="Notes"/>: weggefallene Felder) und die Befunde der Prüfung (<see cref="Findings"/>,
    /// <see cref="DocDataCheck"/>), beide übersetzt. <see cref="NeedsReview"/>: die Prüfung hat etwas gefunden,
    /// das ein Mensch ansehen muss (Rechnung geht nicht auf, Firma als Adressat …) – dann ist der Vorschlag nie „sicher“. Gespeichert wird
    /// mit der Freigabe in der Datenbank der Belegdaten (<see cref="DocStore"/>), nie im Dokument.
    /// </summary>
    public sealed class DocData
    {
        public string Type = DocTypes.Other, Client = DocTypes.DefaultClient, Addressee = "", AddresseeKind = @"unbekannt";
        public List<DocField> Fields = [];
        public List<string> Notes = [], Findings = [];
        public bool NeedsReview;

        /// <summary>Der Wert eines Felds oder null.</summary>
        public string? Value(string key) => Fields.FirstOrDefault(f => f.Name == key)?.Value;

        /// <summary>Eine unabhängige Kopie.</summary>
        public DocData Copy() => new()
        {
            Type = Type, Client = Client, Addressee = Addressee, AddresseeKind = AddresseeKind, NeedsReview = NeedsReview,
            Fields = Fields.Select(f => new DocField { Name = f.Name, Value = f.Value, Excerpt = f.Excerpt, Certainty = f.Certainty, Page = f.Page }).ToList(),
            Notes = [.. Notes], Findings = [.. Findings],
        };
    }

    /// <summary>
    /// Der Teil „beleg“ der Antwort des Belegeingangs: Schema, Anweisung und strenge Prüfung. Die KI liest nur ab; rechnen, Fristen und
    /// Vergleiche macht ai.TRI selbst (<see cref="DocDataCheck"/>). Ein kaputter Teil „beleg“ macht den Namensvorschlag nicht unbrauchbar: er
    /// kommt ohne Belegdaten und mit einem Hinweis. Einzelne unbrauchbare Felder fallen weg, jedes mit einem Hinweis.
    /// </summary>
    public static class DocDataAnswer
    {
        /// <summary>Name des Teils in der Antwort.</summary>
        public const string Key = @"beleg";

        /// <summary>Höchstzahl der Felder in einer Antwort.</summary>
        public const int MaxFields = 60;

        const int MaxPage = 10000;
        const string TypeKey = @"typ", Addressee = @"adressat", AddresseeKind = @"adressatArt", Fields = @"felder",
            Name = @"name", Value = @"wert", CertaintyKey = @"sicherheit", Page = @"seite", Excerpt = @"fundstelle";

        static readonly (string Key, Certainty Value)[] Certainties = [(@"high", Certainty.High), (@"medium", Certainty.Medium), (@"low", Certainty.Low)];
        static readonly Regex AmountRx = new(@"^-?\d{1,10}(\.\d{1,2})?$", RegexOptions.CultureInvariant);
        static readonly Regex NumberRx = new(@"^-?\d{1,12}(\.\d{1,6})?$", RegexOptions.CultureInvariant);
        static readonly Regex CurrencyRx = new(@"^[A-Z]{3}$", RegexOptions.CultureInvariant);

        /// <summary>Die Anweisung an die KI für den Teil „beleg“ (englisch wie die übrige Systemanweisung).</summary>
        public static string Prompt()
        {
            string types = string.Join(", ", DocTypes.Types.Select(t => t.Key));
            string perType = string.Join("\n", DocTypes.Types.Where(t => t.Fields.Count > 0)
                .Select(t => @"  - " + t.Key + @": " + string.Join(", ", t.Fields.Select(f => f.Key))));
            string common = string.Join(", ", DocTypes.Common.Select(f => f.Key));
            string choices = string.Join("; ", DocTypes.Common.Concat(DocTypes.Types.SelectMany(t => t.Fields)).Where(f => f.Kind == DocFieldKind.Choice)
                .GroupBy(f => f.Key).Select(g => g.Key + @" = " + string.Join(@" | ", g.First().Choices!)));
            return @"
- ""beleg"": structured data read from the document. Only read values the document states; never compute, convert or guess them.
  - ""typ"": one of " + types + @". Use ""rechnung"" for an invoice that fits no more specific type; ""sonstiges"" if nothing fits.
  - ""adressat"": the addressee (recipient) of the document as written, empty if none. ""adressatArt"": ""person"" for a private person or household, ""firma"" for a company or organisation, ""unbekannt"" otherwise.
  - ""felder"": one entry per field the document states; leave out fields the document does not state. Allowed for every type: " + common + @". Additionally per type:
" + perType + @"
  - Each entry: ""name"" (the field), ""wert"" (the value), ""sicherheit"" (""high"", ""medium"" or ""low""), ""seite"" (page number where it is stated, 0 if unknown), ""fundstelle"" (the few words of the document the value was read from, at most 100 characters).
  - Value formats: dates yyyy-MM-dd; amounts and numbers with a dot as decimal separator and no thousands separator (""1234.50""), amounts with at most two decimals; ""waehrung"" as ISO code (""EUR""); ""nachzahlung"" positive for an additional payment, negative for a credit; ""raten"" as ""yyyy-MM-dd=amount"" separated by ""; "". Allowed values: " + choices + @".";
        }

        /// <summary>Das Schema des Teils „beleg“: alle Felder Pflicht, keine weiteren; Typ, Art des Adressaten, Feldnamen und Sicherheit als Aufzählung.</summary>
        public static JsonObject Schema()
        {
            var item = Obj(new JsonObject
            {
                [Name] = new JsonObject { [@"type"] = @"string", [@"enum"] = Strings(DocTypes.AllFieldKeys) },
                [Value] = Type(@"string", @"The value as stated in the document, in the required format."),
                [CertaintyKey] = new JsonObject { [@"type"] = @"string", [@"enum"] = Strings(Certainties.Select(c => c.Key)) },
                [Page] = Type(@"integer", @"Page where the value is stated; 0 if unknown."),
                [Excerpt] = Type(@"string", @"The words of the document the value was read from."),
            });
            return Obj(new JsonObject
            {
                [TypeKey] = new JsonObject { [@"type"] = @"string", [@"enum"] = Strings(DocTypes.Types.Select(t => t.Key)) },
                [Addressee] = Type(@"string", @"Addressee as written; empty if none."),
                [AddresseeKind] = new JsonObject { [@"type"] = @"string", [@"enum"] = Strings(DocTypes.AddresseeKinds) },
                [Fields] = new JsonObject { [@"type"] = @"array", [@"items"] = item },
            });
        }

        /// <summary>
        /// Prüft den Teil „beleg“. Falsche Form (kein Objekt, unbekannte oder fehlende Angaben, unbekannter Typ, zu viele Felder) → null mit
        /// <paramref name="problem"/> (übersetzt). Sonst die Belegdaten; ein Feld mit unbekanntem Namen, das nicht zum Typ passt, doppelt
        /// vorkommt oder einen unbrauchbaren Wert hat, fällt weg – mit einem Hinweis in <see cref="DocData.Notes"/>. Leere Werte fallen still weg.
        /// Geprüft auf Plausibilität wird hier nicht (<see cref="DocDataCheck"/>).
        /// </summary>
        public static DocData? Parse(JsonElement json, out string? problem)
        {
            try
            {
                problem = null;
                return ParseCore(json);
            }
            catch (KiAnswerException e)
            {
                problem = L.F("Belegdaten unbrauchbar: {0}", e.Message);
                return null;
            }
        }

        static DocData ParseCore(JsonElement o)
        {
            CheckObject(o, [TypeKey, Addressee, AddresseeKind, Fields]);
            string type = Text(o, TypeKey);
            if (DocTypes.Type(type) == null) throw Invalid(TypeKey);
            string addressee = Clean(Text(o, Addressee), DocTypes.MaxValueLength);
            string kind = Text(o, AddresseeKind);
            if (!DocTypes.AddresseeKinds.Contains(kind)) throw Invalid(AddresseeKind);
            JsonElement list = Required(o, Fields);
            if (list.ValueKind != JsonValueKind.Array) throw Invalid(Fields);
            if (list.GetArrayLength() > MaxFields) throw TooLong(Fields);

            var data = new DocData { Type = type, Addressee = addressee, AddresseeKind = kind };
            foreach (JsonElement e in list.EnumerateArray())
            {
                CheckObject(e, [Name, Value, CertaintyKey, Page, Excerpt]);
                string name = Text(e, Name);
                string raw = Text(e, Value);
                string c = Text(e, CertaintyKey);
                Certainty certainty = Certainties.FirstOrDefault(x => x.Key == c) is { Key: not null } found ? found.Value : throw Invalid(Fields + "." + CertaintyKey);
                int page = Int(e, Page, 0, MaxPage);
                string excerpt = Clean(Text(e, Excerpt), DocTypes.MaxValueLength);
                if (raw.Trim().Length == 0) continue;
                if (DocTypes.Field(type, name) is not { } def)
                {
                    data.Notes.Add(L.F("Feld „{0}“ passt nicht zum Belegtyp – nicht übernommen.", Shown(name)));
                    continue;
                }
                if (data.Fields.Any(f => f.Name == name))
                {
                    data.Notes.Add(L.F("Feld „{0}“ doppelt – nur der erste Wert übernommen.", DocTypes.FieldName(name)));
                    continue;
                }
                if (Normalize(def, raw) is not { } value)
                {
                    data.Notes.Add(L.F("Feld „{0}“: Wert „{1}“ unbrauchbar – nicht übernommen.", DocTypes.FieldName(name), Shown(raw)));
                    continue;
                }
                data.Fields.Add(new DocField { Name = name, Value = value, Certainty = certainty, Page = page, Excerpt = excerpt });
            }
            return data;
        }

        /// <summary>Der Wert in seiner gespeicherten Form oder null, wenn er nicht zur Art des Felds passt.</summary>
        public static string? Normalize(DocFieldDef def, string raw)
        {
            string s = raw.Trim();
            switch (def.Kind)
            {
                case DocFieldKind.Date:
                    return DateTime.TryParseExact(s, @"yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d)
                        && d.Year >= 1900 && d.Year <= 2200 ? s : null;
                case DocFieldKind.Amount:
                    return AmountRx.IsMatch(s) ? decimal.Parse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture)
                        .ToString(@"0.00", CultureInfo.InvariantCulture) : null;
                case DocFieldKind.Number:
                    return NumberRx.IsMatch(s) ? s : null;
                case DocFieldKind.Choice:
                    return def.Choices!.Contains(s) ? s : null;
                default:
                    if (def.Key == @"waehrung") return CurrencyRx.IsMatch(s) ? s : null;
                    if (def.Key == @"raten") return Rates(s);
                    string t = Clean(s, DocTypes.MaxValueLength);
                    return t.Length == 0 || raw.Length > DocTypes.MaxValueLength * 2 ? null : t;
            }
        }

        /// <summary>„yyyy-MM-dd=Betrag; …“ – jede Rate mit gültigem Datum und Betrag; normalisiert mit „; “ getrennt.</summary>
        static string? Rates(string s)
        {
            var parts = new List<string>();
            foreach (string part in s.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string[] kv = part.Split('=', StringSplitOptions.TrimEntries);
                if (kv.Length != 2) return null;
                if (Normalize(new DocFieldDef(@"datum", DocFieldKind.Date), kv[0]) is not { } date) return null;
                if (Normalize(new DocFieldDef(@"betrag", DocFieldKind.Amount), kv[1]) is not { } amount) return null;
                parts.Add(date + "=" + amount);
            }
            string r = string.Join(@"; ", parts);
            return parts.Count == 0 || r.Length > DocTypes.MaxValueLength ? null : r;
        }
    }

    /// <summary>
    /// Plausibilitätsprüfung der Belegdaten durch ai.TRI selbst, deterministisch (Konzept: „Die KI liest nur ab“): Brutto = Netto + USt
    /// (± 0,02), Fälligkeit nicht vor dem Belegdatum, Leistungszeitraum und Ablesungen in der richtigen Reihenfolge, Zählerstand steigt,
    /// Verbrauch passt zur Differenz der Zählerstände (± 1), Firma als Adressat (Mandant prüfen – markiert, nie verschoben). Jeder Befund
    /// steht in <see cref="DocData.Findings"/> und setzt <see cref="DocData.NeedsReview"/>. Felder mit niedriger Sicherheit werden nur genannt (sie werden gespeichert,
    /// spätere Regeln für Fristen nutzen nur sichere Werte).
    /// </summary>
    public static class DocDataCheck
    {
        const decimal AmountTolerance = 0.02m, UsageTolerance = 1m;

        /// <summary>Prüft <paramref name="d"/> und setzt <see cref="DocData.Findings"/> und <see cref="DocData.NeedsReview"/> neu.</summary>
        public static DocData Check(DocData d)
        {
            ArgumentNullException.ThrowIfNull(d);
            var findings = new List<string>();
            decimal? net = Dec(d, @"netto"), tax = Dec(d, @"ust"), gross = Dec(d, @"brutto");
            if (net is { } n && tax is { } t && gross is { } g && Math.Abs(n + t - g) > AmountTolerance)
                findings.Add(L.F("Rechnung geht nicht auf: Netto {0} + USt {1} ≠ Brutto {2}.", Money(n), Money(t), Money(g)));
            if (Before(d, @"faelligAm", @"belegdatum")) findings.Add(L.T("Fälligkeit liegt vor dem Belegdatum."));
            if (Before(d, @"leistungBis", @"leistungVon")) findings.Add(L.T("Leistungszeitraum endet vor seinem Beginn."));
            if (Before(d, @"ablesedatumNeu", @"ablesedatumAlt")) findings.Add(L.T("Neue Ablesung liegt vor der alten."));
            decimal? oldMeter = Dec(d, @"zaehlerstandAlt"), newMeter = Dec(d, @"zaehlerstandNeu"), usage = Dec(d, @"verbrauch");
            if (oldMeter is { } a && newMeter is { } b)
            {
                if (b < a) findings.Add(L.T("Zählerstand neu ist kleiner als alt (Zählerwechsel?)."));
                else if (usage is { } u && Math.Abs(b - a - u) > UsageTolerance)
                    findings.Add(L.F("Verbrauch {0} passt nicht zur Differenz der Zählerstände ({1}).", Num(u), Num(b - a)));
            }
            if (d.AddresseeKind == @"firma")
                findings.Add(L.F("Adressat ist eine Firma ({0}) – Mandant prüfen.", d.Addressee.Length > 0 ? d.Addressee : L.T("ohne Namen")));

            string[] low = d.Fields.Where(f => f.Certainty == Certainty.Low).Select(f => DocTypes.FieldName(f.Name)).ToArray();
            d.NeedsReview = findings.Count > 0;
            if (low.Length > 0) findings.Add(L.F("Unsicher: {0}", string.Join(", ", low)));
            d.Findings = findings;
            return d;
        }

        static decimal? Dec(DocData d, string key)
            => d.Value(key) is { } v && decimal.TryParse(v, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal x) ? x : null;

        static bool Before(DocData d, string later, string earlier)
            => d.Value(later) is { } l && d.Value(earlier) is { } e && string.CompareOrdinal(l, e) < 0;   // yyyy-MM-dd vergleicht sich als Text

        static string Money(decimal v) => v.ToString(@"N2", CultureInfo.CurrentCulture);
        static string Num(decimal v) => v.ToString(@"0.######", CultureInfo.CurrentCulture);
    }
}
