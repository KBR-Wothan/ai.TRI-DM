using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Aitri
{
    /// <summary>Wie sicher sich die KI bei einem Feld der Benennung ist.</summary>
    public enum Certainty { High, Medium, Low }

    /// <summary>
    /// Die Felder der Benennung, wie die KI sie aus einem Dokument liest (<see cref="ContentNamer.Parse"/>); null = unbekannt bzw. nicht
    /// vorhanden. <see cref="Sender"/>: Kurzform (aus der Liste oder neu vorgeschlagen), <see cref="NewSenderLong"/>: Langform eines neuen
    /// Absenders. <see cref="Date"/>: „yyyy-MM-dd“ bei <see cref="DatePrecision"/> „full“, „yyyy“ bei „year“, null bei „unknown“.
    /// <see cref="Certainty"/>: Sicherheit je Feld, Schlüssel wie in der Antwort (absender, betreff, datum, person, objekt, nummer; mit Ordner
    /// auch ordner). <see cref="Reason"/>: Begründung der KI, bereinigt. <see cref="Folder"/>: nur mit Ordner (Belegeingang), relativer Pfad;
    /// ebenso <see cref="Data"/> und <see cref="DataProblem"/>.
    /// </summary>
    public sealed record NamingFields(string? Sender, string? NewSenderLong, string? Subject, string? Date, string DatePrecision,
        string? Person, string? Object, string? Number, IReadOnlyDictionary<string, Certainty> Certainty, string Reason)
    {
        public string? Folder { get; init; }

        /// <summary>Nur im Belegeingang: die Belegdaten der Antwort (Stufe A), ungeprüft auf Plausibilität; null = keine oder unbrauchbar.</summary>
        public DocData? Data { get; init; }

        /// <summary>Warum die Belegdaten unbrauchbar waren (übersetzt), sonst null.</summary>
        public string? DataProblem { get; init; }
    }

    /// <summary>
    /// Vorlage der Benennung (Belegeingang-Konzept 5.5): Text mit den Bausteinen <c>{Absender}</c>, <c>{Betreff}</c>, <c>{Datum:Format}</c>
    /// (.NET-Datumsformat, ohne Format <c>yyMMdd</c>), <c>{Person}</c>, <c>{Objekt}</c>, <c>{Nummer}</c> – Namen ohne Beachtung der
    /// Groß-/Kleinschreibung; <c>{{</c> und <c>}}</c> stehen für geschweifte Klammern. Ein Baustein ohne Wert fällt samt dem Trennzeichen vor
    /// ihm weg (beim ersten: samt dem danach); steht er in Klammern („({Nummer})“), fallen die Klammern mit. Ist vom Datum nur das Jahr bekannt,
    /// steht nur das Jahr. Das Ergebnis ist außen ohne Leerraum; ungültige Zeichen bleiben stehen (die Prüfung markiert sie).
    /// </summary>
    public static class NamingTemplate
    {
        /// <summary>Datumsformat ohne Angabe in der Vorlage.</summary>
        public const string DefaultDateFormat = "yyMMdd";

        /// <summary>Die Bausteine: Name in der Vorlage und Feld der Antwort der KI.</summary>
        internal static readonly (string Token, string Field)[] Tokens =
        [
            (@"Absender", @"absender"), (@"Betreff", @"betreff"), (@"Datum", @"datum"), (@"Person", @"person"), (@"Objekt", @"objekt"), (@"Nummer", @"nummer"),
        ];

        /// <summary>Ein Stück der Vorlage: Text oder Baustein (Index in <see cref="Tokens"/>, beim Datum mit Format).</summary>
        readonly record struct Part(string Text, int Token = -1, string? Format = null)
        {
            public bool IsToken => Token >= 0;
        }

        /// <summary>
        /// Setzt die Felder ein. <paramref name="missing"/> nennt die Bausteine ohne Wert (Namen wie in <see cref="Tokens"/>, in der Reihenfolge
        /// der Vorlage, jeden einmal). Eine fehlerhafte Vorlage wirft <see cref="FormatException"/> mit übersetzter Meldung (siehe <see cref="Check"/>).
        /// </summary>
        public static string Render(string template, NamingFields f, out IReadOnlyList<string> missing)
        {
            ArgumentNullException.ThrowIfNull(f);
            List<Part> parts = Parse(template ?? "");
            var gone = new List<string>();

            // Folge: Text, Baustein, Text, …, Baustein, Text (Texte auch leer)
            var texts = new List<string> { "" };
            var tokens = new List<(int Token, string? Value, string Open, string Close)>();
            foreach (Part p in parts)
            {
                if (!p.IsToken)
                {
                    texts[^1] += p.Text;
                    continue;
                }
                string? value = Value(p, f);
                if (value == null && !gone.Contains(Tokens[p.Token].Token)) gone.Add(Tokens[p.Token].Token);
                tokens.Add((p.Token, value, "", ""));
                texts.Add("");
            }

            // Klammern um einen Baustein gehören zu ihm
            for (int i = 0; i < tokens.Count; i++)
            {
                string before = texts[i], after = texts[i + 1];
                if (before.Length == 0 || after.Length == 0) continue;
                char open = before[^1];
                char close = open switch { '(' => ')', '[' => ']', _ => '\0' };
                if (close == '\0' || after[0] != close) continue;
                texts[i] = before[..^1];
                texts[i + 1] = after[1..];
                tokens[i] = (tokens[i].Token, tokens[i].Value, open.ToString(), close.ToString());
            }

            // ohne Wert: weg samt Trennzeichen davor (beim ersten verbliebenen samt dem danach)
            var items = new List<(bool IsToken, string Text)> { (false, texts[0]) };
            for (int i = 0; i < tokens.Count; i++)
            {
                items.Add((true, tokens[i].Value == null ? "" : tokens[i].Open + tokens[i].Value + tokens[i].Close));
                items.Add((false, texts[i + 1]));
            }
            var keep = new bool[items.Count];
            Array.Fill(keep, true);
            for (int i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].Value != null) continue;
                int at = 1 + 2 * i;
                keep[at] = false;
                bool tokenBefore = false;
                for (int k = at - 2; k >= 1; k -= 2)
                {
                    if (keep[k])
                    {
                        tokenBefore = true;
                        break;
                    }
                }
                if (tokenBefore) keep[at - 1] = false;                 // Trennzeichen davor
                else if (at + 2 < items.Count) keep[at + 1] = false;  // erster: Trennzeichen danach (nicht den Schluss der Vorlage)
            }
            var sb = new StringBuilder();
            for (int i = 0; i < items.Count; i++)
                if (keep[i]) sb.Append(items[i].Text);
            missing = gone;
            return sb.ToString().Trim();
        }

        /// <summary>Prüft die Vorlage: null = in Ordnung, sonst die übersetzte Meldung (unbekannter Baustein, „{“ ohne „}“, ungültiges Datumsformat).</summary>
        public static string? Check(string template)
        {
            try
            {
                Parse(template ?? "");
                return null;
            }
            catch (FormatException e)
            {
                return e.Message;
            }
        }

        /// <summary>Die Felder der Antwort (Schlüssel wie in <see cref="NamingFields.Certainty"/>), die die Vorlage benutzt – jedes einmal.</summary>
        internal static IReadOnlyList<string> UsedFields(string template)
            => Parse(template ?? "").Where(p => p.IsToken).Select(p => Tokens[p.Token].Field).Distinct().ToArray();

        static string? Value(Part p, NamingFields f)
        {
            string? v = Tokens[p.Token].Field switch
            {
                @"absender" => f.Sender,
                @"betreff" => f.Subject,
                @"person" => f.Person,
                @"objekt" => f.Object,
                @"nummer" => f.Number,
                _ => DateValue(f, p.Format ?? DefaultDateFormat),
            };
            return string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        }

        /// <summary>Das Datum im Format; nur das Jahr bekannt: das Jahr; unbekannt oder nicht lesbar: null.</summary>
        static string? DateValue(NamingFields f, string format)
        {
            if (string.IsNullOrWhiteSpace(f.Date)) return null;
            switch (f.DatePrecision)
            {
                case @"full":
                    return DateTime.TryParseExact(f.Date, @"yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d)
                        ? d.ToString(format, CultureInfo.InvariantCulture)
                        : null;
                case @"year":
                    return f.Date.Trim();
                default:
                    return null;
            }
        }

        static List<Part> Parse(string template)
        {
            var parts = new List<Part>();
            var text = new StringBuilder();
            for (int i = 0; i < template.Length; i++)
            {
                char c = template[i];
                bool doubled = i + 1 < template.Length && template[i + 1] == c;
                if (c == '}' && doubled)
                {
                    text.Append('}');
                    i++;
                    continue;
                }
                if (c != '{')
                {
                    text.Append(c);
                    continue;
                }
                if (doubled)
                {
                    text.Append('{');
                    i++;
                    continue;
                }
                int end = template.IndexOf('}', i + 1);
                if (end < 0) throw new FormatException(L.F("Baustein ohne „}}“: {0}", template.Substring(i)));
                Part token = Token(template.Substring(i + 1, end - i - 1));
                if (text.Length > 0)
                {
                    parts.Add(new Part(text.ToString()));
                    text.Clear();
                }
                parts.Add(token);
                i = end;
            }
            if (text.Length > 0) parts.Add(new Part(text.ToString()));
            return parts;
        }

        static Part Token(string inner)
        {
            int colon = inner.IndexOf(':');
            string name = colon < 0 ? inner : inner.Substring(0, colon);
            int index = Array.FindIndex(Tokens, t => string.Equals(t.Token, name, StringComparison.OrdinalIgnoreCase));
            bool isDate = index >= 0 && Tokens[index].Field == @"datum";
            if (index < 0 || (colon >= 0 && !isDate)) throw new FormatException(L.F("Unbekannter Baustein: {0}", "{" + inner + "}"));
            if (!isDate) return new Part("", index);
            string format = colon < 0 ? DefaultDateFormat : inner.Substring(colon + 1);
            try
            {
                if (format.Length == 0) throw new FormatException();
                _ = new DateTime(2000, 1, 2, 3, 4, 5, DateTimeKind.Unspecified).ToString(format, CultureInfo.InvariantCulture);
            }
            catch (FormatException)
            {
                throw new FormatException(L.F("Ungültiges Datumsformat: {0}", format));
            }
            return new Part("", index, format);
        }
    }
}
