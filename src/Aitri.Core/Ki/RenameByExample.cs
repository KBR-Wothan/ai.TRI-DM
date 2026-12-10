using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static Aitri.KiAnswer;

namespace Aitri
{
    /// <summary>
    /// Umbenennen nach Beispiel: Aus 2–3 im Mehrfach-Umbenennen von Hand umbenannten Zeilen leitet die KI die Regel ab (Vorlagen, Zähler,
    /// Suchen/Ersetzen, Schreibweise – die Felder von <see cref="RenameOptions"/>).
    /// <para>
    /// Gesendet werden nur Namen (<see cref="KiData.Names"/>): die Paare alt → neu (mit ihrer Stelle in der Liste, für den Zähler) und höchstens
    /// <see cref="MaxOtherNames"/> weitere Namen der Liste – nie Pfade, nie Inhalte, nie Datum oder Größe. Die Antwort folgt einem festen
    /// JSON-Schema; <see cref="Parse"/> prüft sie vollständig (Vorlagen gültig und ohne Pfadtrenner, ohne Datum/Zeit, Zähler in den Grenzen des
    /// Dialogs, regulärer Ausdruck kompilierbar) und rechnet sie mit <see cref="RenamePreview.Build"/> über alle Einträge nach: Nur eine Regel,
    /// die jedes Beispiel exakt nachbildet, wird zurückgegeben – sonst die Abweichungen als Meldung.
    /// </para>
    /// </summary>
    public static class RenameByExample
    {
        /// <summary>Höchstens so viele weitere Namen gehen mit.</summary>
        public const int MaxOtherNames = 20;

        /// <summary>Höchstens so viele Beispiele gehen mit (geprüft wird gegen alle).</summary>
        public const int MaxExamples = 20;

        // Grenzen wie im Dialog des Mehrfach-Umbenennens
        const int MaxStart = 999_999_999, MaxStep = 9_999_999, MaxDigits = 20, MaxTextLength = 255, MaxMismatchesShown = 5;

        static readonly string[] Fields =
            [@"nameTemplate", @"extTemplate", @"counterStart", @"counterStep", @"counterDigits", @"search", @"replace", @"useRegex", @"matchCase", @"case"];

        static readonly (string Key, CaseMode Mode)[] Cases =
            [(@"keep", CaseMode.Keep), (@"upper", CaseMode.Upper), (@"lower", CaseMode.Lower), (@"firstUpper", CaseMode.FirstUpper)];

        const string SystemPrompt = @"The user of a file manager renamed some entries by hand in its multi-rename tool. Derive the renaming rule from these examples: it must reproduce every example exactly and should fit the other names as well. Reply only with JSON that matches the schema.

How the tool computes the new name of each entry (positions count from 1 in list order):
1. The old name is split at its last dot into name (before) and extension (after, without the dot). Without a dot, or with only a leading dot ("".gitignore""), the whole old name is the name and the extension is empty.
2. ""nameTemplate"" and ""extTemplate"" are text with tokens: [N] = the name; [Nx-y] = characters x to y of the name (1-based, inclusive; [N3-] = from character 3 to the end, [N-4] = the first 4 characters); [E] = the extension; [C] = the counter: counterStart + (position - 1) * counterStep, with leading zeros to at least counterDigits digits. [[ and ]] stand for literal [ and ]. Tokens only in capitals. Dates and times are not available.
3. New name = expanded nameTemplate + ""."" + expanded extTemplate (without the dot if the extension expands to an empty text).
4. Search and replace over the whole new name: if ""search"" is not empty, every occurrence is replaced by ""replace"" - with ""useRegex"" true as a .NET regular expression (the replacement may use $1, $2 ...), otherwise as plain text; ""matchCase"" false ignores case.
5. ""case"": ""keep"" leaves the result as it is, ""upper"" / ""lower"" convert all of it, ""firstUpper"" makes the first character upper case and the rest of the name and the whole extension lower case.

Keep the rule as simple as possible. Never use path separators. To keep a part, use [N] and [E]; without search and replace, ""search"" and ""replace"" are empty.";

        static readonly JsonElement Schema = Freeze(Obj(new JsonObject
        {
            [@"nameTemplate"] = Type(@"string", @"Template of the name with tokens [N], [Nx-y], [E], [C]."),
            [@"extTemplate"] = Type(@"string", @"Template of the extension (without dot), same tokens."),
            [@"counterStart"] = Type(@"integer", @"Value of [C] at position 1 (0 or more)."),
            [@"counterStep"] = Type(@"integer", @"Step of [C] per position (0 or more)."),
            [@"counterDigits"] = Type(@"integer", @"Minimum digits of [C], with leading zeros (1 to 20)."),
            [@"search"] = Type(@"string", @"Text or regular expression to replace in the whole new name; empty = none."),
            [@"replace"] = Type(@"string", @"Replacement; with a regular expression $1, $2 ... are groups."),
            [@"useRegex"] = Type(@"boolean", @"true = search is a .NET regular expression."),
            [@"matchCase"] = Type(@"boolean", @"true = search is case-sensitive."),
            [@"case"] = new JsonObject { [@"type"] = @"string", [@"enum"] = Strings(Cases.Select(c => c.Key)) },
        }));

        /// <summary>
        /// Die Anfrage: Systemanweisung und ein Teil mit den Beispielen (JSON: Stelle, alt, neu; höchstens <see cref="MaxExamples"/>) und
        /// höchstens <see cref="MaxOtherNames"/> weiteren Namen (über die Liste verteilt) – von einem Pfad jeweils nur der Name.
        /// <paramref name="positions"/>: Stelle jedes Beispiels in der Liste (ab 1, für den Zähler); null = unbekannt.
        /// </summary>
        public static KiRequest BuildRequest(IReadOnlyList<(string Old, string New)> examples, IReadOnlyList<string> otherNames,
            IReadOnlyList<int>? positions = null)
        {
            ArgumentNullException.ThrowIfNull(examples);
            ArgumentNullException.ThrowIfNull(otherNames);
            if (positions != null && positions.Count != examples.Count) throw new ArgumentException(@"one position per example", nameof(positions));
            var list = new JsonArray();
            for (int i = 0; i < examples.Count && i < MaxExamples; i++)
            {
                var e = new JsonObject();
                if (positions != null) e[@"position"] = positions[i];
                e[@"old"] = PatternFromText.NameOnly(examples[i].Old);
                e[@"new"] = PatternFromText.NameOnly(examples[i].New);
                list.Add(e);
            }
            string[] others = PatternFromText.Spread(otherNames, MaxOtherNames).Select(PatternFromText.NameOnly).Where(n => n.Length > 0).ToArray();
            string text = @"Examples (JSON array; position = place in the list, old = old name, new = name typed by the user):" + "\n" + ToJson(list) + "\n"
                + (others.Length == 0 ? @"There are no other names." : @"Other names in the list, not renamed by hand (JSON array): " + ToJson(Strings(others)));
            return new KiRequest(KiFeature.RenameByExample, SystemPrompt, [new KiText(text)], Schema, KiData.Names);
        }

        /// <summary>
        /// Prüft die Antwort der KI und rechnet sie nach. Liefert die Regel oder null mit <paramref name="problem"/> (übersetzte Meldung): bei
        /// falscher Form, unbekannten oder doppelten Feldern, fehlenden Angaben, Vorlagen mit Pfadtrenner, unbekanntem Baustein, Datum oder
        /// Zeit, zu langen Texten, Steuerzeichen, Zählerwerten außerhalb der Grenzen des Dialogs, unbekannter Schreibweise, einem ungültigen
        /// regulären Ausdruck – und wenn die Regel nicht jedes Beispiel exakt (Groß/Klein zählt) nachbildet; dann nennt die Meldung je
        /// Abweichung alten Namen, erwarteten und erzielten Namen.
        /// </summary>
        /// <param name="items">Alle Einträge des Dialogs in seiner Reihenfolge (der Zähler folgt ihr).</param>
        /// <param name="examples">Pfad → von Hand gesetzter Name (die Beispiele).</param>
        /// <param name="fs">Für die Namensprüfung der Vorschau (nur Text, kein Zugriff auf den Datenträger).</param>
        public static RenameOptions? Parse(JsonElement json, IReadOnlyList<RenameItem> items, IReadOnlyDictionary<string, string> examples, IFileSystem fs,
            out string? problem)
        {
            ArgumentNullException.ThrowIfNull(items);
            ArgumentNullException.ThrowIfNull(examples);
            ArgumentNullException.ThrowIfNull(fs);
            try
            {
                if (examples.Count == 0) throw NoExamples();
                RenameOptions o = ParseOptions(json);
                CheckReproduces(o, items, examples, fs);
                problem = null;
                return o;
            }
            catch (KiAnswerException e)
            {
                problem = e.Message;
                return null;
            }
        }

        static KiAnswerException NoExamples() => new(L.T("Ohne Beispiele lässt sich die Regel nicht prüfen."));

        static RenameOptions ParseOptions(JsonElement json)
        {
            CheckObject(json, Fields);
            string name = Template(json, @"nameTemplate");
            string ext = Template(json, @"extTemplate");
            int start = Int(json, @"counterStart", 0, MaxStart);
            int step = Int(json, @"counterStep", 0, MaxStep);
            int digits = Int(json, @"counterDigits", 1, MaxDigits);
            string search = Limited(json, @"search");
            string replace = WithoutSeparator(json, @"replace");
            bool regex = Bool(json, @"useRegex");
            bool matchCase = Bool(json, @"matchCase");
            string caseKey = Text(json, @"case");
            CaseMode mode = Cases.FirstOrDefault(c => c.Key == caseKey) is { Key: not null } found ? found.Mode : throw Invalid(@"case");
            if (regex && search.Length > 0)
            {
                try
                {
                    _ = new Regex(search, RegexOptions.CultureInvariant, PatternFromText.RegexTimeout);
                }
                catch (ArgumentException e)
                {
                    throw new KiAnswerException(L.F("Ungültiger regulärer Ausdruck: {0}", e.Message));
                }
            }
            return new RenameOptions
            {
                NameTemplate = name,
                ExtTemplate = ext,
                CounterStart = start,
                CounterStep = step,
                CounterDigits = digits,
                Search = search,
                Replace = replace,
                UseRegex = regex,
                MatchCase = matchCase,
                Case = mode,
            };
        }

        /// <summary>Text bis <see cref="MaxTextLength"/> Zeichen, ohne Steuerzeichen.</summary>
        static string Limited(JsonElement o, string field)
        {
            string s = Text(o, field);
            if (s.Length > MaxTextLength) throw TooLong(field);
            if (s.Any(char.IsControl)) throw Invalid(field);
            return s;
        }

        /// <summary>Wie <see cref="Limited"/>, dazu ohne Pfadtrenner: was im neuen Namen landet, darf keinen Pfad bilden.</summary>
        static string WithoutSeparator(JsonElement o, string field)
        {
            string s = Limited(o, field);
            if (s.IndexOfAny(['/', '\\']) >= 0)
                throw new KiAnswerException(L.F("Die Regel der KI ist unbrauchbar: „{0}“ enthält einen Pfadtrenner.", field));
            return s;
        }

        /// <summary>Eine gültige Vorlage ohne Pfadtrenner und ohne Datum/Zeit (die kennt die KI nicht).</summary>
        static string Template(JsonElement o, string field)
        {
            string s = WithoutSeparator(o, field);
            RenameTemplate t;
            try
            {
                t = RenameTemplate.Parse(s);
            }
            catch (FormatException e)
            {
                throw new KiAnswerException(L.F("Die Vorlage der KI ist ungültig: {0}", e.Message));
            }
            if (t.UsesDateOrTime) throw new KiAnswerException(L.T("Die Regel der KI ist unbrauchbar: Datum und Zeit ([D], [T]) kann sie nicht kennen."));
            return s;
        }

        /// <summary>Rechnet die Regel über alle Einträge (ohne die Namen von Hand) und vergleicht jedes Beispiel exakt.</summary>
        static void CheckReproduces(RenameOptions o, IReadOnlyList<RenameItem> items, IReadOnlyDictionary<string, string> examples, IFileSystem fs)
        {
            IReadOnlyList<RenameRow> rows = RenamePreview.Build(items, o, fs, _ => false);
            var wrong = new List<string>();
            int checkedCount = 0;
            foreach (RenameRow r in rows)
            {
                if (!examples.TryGetValue(r.Item.Path, out string? expected)) continue;
                checkedCount++;
                if (!string.Equals(r.NewName, expected, StringComparison.Ordinal))
                    wrong.Add(L.F("„{0}“ → erwartet „{1}“, ergab „{2}“", FsPath.Name(r.Item.Path), expected, r.NewName));
            }
            if (checkedCount == 0) throw NoExamples();
            if (wrong.Count == 0) return;
            var lines = new List<string> { L.T("Die Regel der KI bildet nicht alle Beispiele nach – nicht übernommen:") };
            lines.AddRange(wrong.Take(MaxMismatchesShown));
            if (wrong.Count > MaxMismatchesShown) lines.Add(L.F("… und {0} weitere", wrong.Count - MaxMismatchesShown));
            throw new KiAnswerException(string.Join("\n", lines));
        }
    }
}
