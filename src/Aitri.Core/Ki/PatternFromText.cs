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
    /// Ein Muster aus Sprache: Platzhalter (<paramref name="IsRegex"/> false: <c>*</c> und <c>?</c>, mehrere mit <c>;</c>, wie
    /// <see cref="WildcardPattern"/>) oder regulärer Ausdruck (.NET); dazu die Erklärung der KI, bereinigt zum Anzeigen.
    /// </summary>
    public sealed record PatternResult(string Pattern, bool IsRegex, string Explanation);

    /// <summary>
    /// Muster aus Sprache („alle Rechnungen von 2024“ → <c>*Rechnung*2024*.pdf</c>) für die Musterabfrage (Num+/Num−) und das Suchfeld des
    /// Mehrfach-Umbenennens: baut die Anfrage an die KI und prüft deren Antwort.
    /// <para>
    /// Gesendet werden nur der Satz und höchstens <see cref="MaxSamples"/> Dateinamen als Beispiele (über die Liste verteilt, nur Namen, nie
    /// Pfade) – <see cref="KiData.Sentence"/> | <see cref="KiData.Names"/>. Die Antwort folgt einem festen JSON-Schema; <see cref="Parse"/>
    /// prüft sie trotzdem vollständig: Platzhalter nur mit <c>*</c>, <c>?</c> und <c>;</c> (keine Pfadtrenner, kein „..“, keine im Namen
    /// unzulässigen Zeichen), ein regulärer Ausdruck nur, wo erlaubt, und nur, wenn er sich (mit Zeitlimit) kompilieren lässt. Ausgeführt wird
    /// nichts: das Muster kommt bearbeitbar ins Feld.
    /// </para>
    /// </summary>
    public static class PatternFromText
    {
        /// <summary>Höchstens so viele Beispielnamen gehen mit.</summary>
        public const int MaxSamples = 20;

        /// <summary>Höchstlänge eines Musters.</summary>
        public const int MaxPatternLength = 500;

        /// <summary>Höchstlänge der angezeigten Erklärung (danach „…“).</summary>
        public const int MaxExplanationLength = 300;

        /// <summary>Zeitlimit eines regulären Ausdrucks (wie in der Vorschau des Mehrfach-Umbenennens).</summary>
        public static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

        static readonly string[] Fields = [@"pattern", @"isRegex", @"explanation"];

        const string Common = @"The user of a two-panel file manager describes in their own words which file names they mean. Turn the description into a pattern. Reply only with JSON that matches the schema.

Wildcard pattern (""isRegex"" false): matched against the whole file name including the extension, case-insensitive. * = any number of characters, ? = exactly one character, several patterns separated by ; (a name matches if one of them matches). *.* matches every name. No other special characters, no paths, no folder names, no "".."".
";

        const string WildcardOnly = Common + @"
Only wildcard patterns are possible here: ""isRegex"" is always false. The pattern selects files in the current folder.
If the description cannot be expressed as such a pattern, return an empty ""pattern"" and explain why in ""explanation"".
""explanation"": one short sentence, in the language of the description, that says which names the pattern matches.";

        const string RegexAllowed = Common + @"
Regular expression (""isRegex"" true): a .NET regular expression, case-insensitive. Here the pattern is the search expression of a search-and-replace over each new file name (name with extension): prefer a regular expression that matches exactly the part of the name the description means; use a wildcard pattern only if it should match whole names.
If the description cannot be expressed as such a pattern, return an empty ""pattern"" and explain why in ""explanation"".
""explanation"": one short sentence, in the language of the description, that says what the pattern matches.";

        static readonly JsonElement Schema = Freeze(Obj(new JsonObject
        {
            [@"pattern"] = Type(@"string", @"The pattern; empty if the description cannot be expressed."),
            [@"isRegex"] = Type(@"boolean", @"true = .NET regular expression, false = wildcard pattern."),
            [@"explanation"] = Type(@"string", @"One short sentence: what the pattern matches (or why there is none)."),
        }));

        /// <summary>
        /// Die Anfrage: Systemanweisung (mit regulärem Ausdruck nur bei <paramref name="allowRegex"/>), ein Teil mit den Beispielnamen (JSON-Liste,
        /// höchstens <see cref="MaxSamples"/>, über die Liste verteilt; von einem Pfad nur der Name), danach die Beschreibung als eigener Teil.
        /// </summary>
        public static KiRequest BuildRequest(string description, IReadOnlyList<string> sampleNames, bool allowRegex)
        {
            ArgumentNullException.ThrowIfNull(sampleNames);
            string[] samples = Spread(sampleNames, MaxSamples).Select(NameOnly).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
            string names = samples.Length == 0
                ? @"There are no example names."
                : @"Some file names from the list (JSON array): " + ToJson(Strings(samples));
            return new KiRequest(KiFeature.Pattern, allowRegex ? RegexAllowed : WildcardOnly,
                [new KiText(names + "\n" + @"The user's description follows as the next part."), new KiText((description ?? "").Trim())],
                Schema, KiData.Sentence | KiData.Names);
        }

        /// <summary>Höchstens <paramref name="max"/> Einträge, gleichmäßig über die Liste verteilt (der erste immer dabei).</summary>
        internal static IEnumerable<string> Spread(IReadOnlyList<string> all, int max)
        {
            if (all.Count <= max)
            {
                foreach (string s in all) yield return s;
                yield break;
            }
            for (int i = 0; i < max; i++) yield return all[(int)((long)i * all.Count / max)];
        }

        /// <summary>Nur der Name: was hinter dem letzten Pfadtrenner steht (falls ein Aufrufer doch einen Pfad übergibt).</summary>
        internal static string NameOnly(string s)
        {
            string t = s ?? "";
            return t.Substring(t.LastIndexOfAny(['/', '\\']) + 1);
        }

        /// <summary>
        /// Prüft die Antwort der KI. Liefert das Muster oder null mit <paramref name="problem"/> (übersetzte Meldung): bei falscher Form,
        /// unbekannten oder doppelten Feldern, fehlenden Angaben, keinem Muster (dann mit der Erklärung der KI), zu langem Muster, Platzhaltern
        /// mit anderen Sonderzeichen als <c>* ? ;</c> (Pfadtrenner, „..“, im Namen unzulässige Zeichen, Steuerzeichen), einem regulären
        /// Ausdruck, wo er nicht erlaubt ist (<paramref name="allowRegex"/>), oder einem, der sich nicht kompilieren lässt.
        /// Platzhalter kommen getrimmt zurück (<c>" *.pdf ; *.doc "</c> → <c>*.pdf;*.doc</c>), die Erklärung bereinigt.
        /// </summary>
        public static PatternResult? Parse(JsonElement json, out string? problem, bool allowRegex = true)
        {
            try
            {
                PatternResult r = ParseResult(json, allowRegex);
                problem = null;
                return r;
            }
            catch (KiAnswerException e)
            {
                problem = e.Message;
                return null;
            }
        }

        static PatternResult ParseResult(JsonElement json, bool allowRegex)
        {
            CheckObject(json, Fields);
            string pattern = Text(json, @"pattern");
            bool isRegex = Bool(json, @"isRegex");
            string explanation = Clean(Text(json, @"explanation"), MaxExplanationLength);
            if (pattern.Length > MaxPatternLength) throw new KiAnswerException(L.T("Das Muster der KI ist zu lang."));
            if (isRegex && pattern.Trim().Length > 0)
            {
                if (!allowRegex) throw new KiAnswerException(L.T("Die KI schlägt einen regulären Ausdruck vor – hier gehen nur Platzhalter (* ? ;)."));
                if (pattern.Any(char.IsControl)) throw Invalid(@"pattern");
                CheckRegex(pattern);
                return new PatternResult(pattern, true, explanation);
            }
            string[] parts = pattern.Split(';').Select(p => p.Trim()).Where(p => p.Length > 0).ToArray();
            if (parts.Length == 0)
                throw new KiAnswerException(explanation.Length > 0
                    ? L.F("Die KI hat kein passendes Muster gefunden: {0}", explanation)
                    : L.T("Die KI hat kein Muster vorgeschlagen."));
            if (!parts.All(IsWildcard))
                throw new KiAnswerException(L.T("Das Muster der KI ist ungültig: nur Namen mit * und ?, mehrere mit ; getrennt – keine Pfade."));
            return new PatternResult(string.Join(@";", parts), false, explanation);
        }

        /// <summary>Ein Platzhaltermuster für Namen: keine Pfadtrenner, kein „..“, keine im Namen unzulässigen Zeichen (außer * und ?).</summary>
        static bool IsWildcard(string p)
            => !p.Contains(@"..", StringComparison.Ordinal)
               && !p.Any(ch => char.IsControl(ch) || ch is '/' or '\\' or ':' or '<' or '>' or '|' or '"');

        /// <summary>Kompiliert den Ausdruck mit Zeitlimit; ungültig → Meldung.</summary>
        static void CheckRegex(string pattern)
        {
            try
            {
                _ = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
            }
            catch (ArgumentException e)
            {
                throw new KiAnswerException(L.F("Ungültiger regulärer Ausdruck: {0}", e.Message));
            }
        }
    }
}
