using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Aitri
{
    /// <summary>
    /// Eine geprüfte Vorlage des Mehrfach-Umbenennens aus Text und Bausteinen:
    /// <c>[N]</c> Name ohne Endung; <c>[N2-5]</c> Zeichen 2 bis 5 (1-basiert, Ende einschließlich), <c>[N3-]</c> ab 3, <c>[N-4]</c> bis 4 –
    /// was hinter dem Namen läge, entfällt; <c>[E]</c> Endung ohne Punkt; <c>[C]</c> Zähler; <c>[D]</c>/<c>[T]</c> Datum/Zeit der Änderung;
    /// <c>[[</c> und <c>]]</c> für eckige Klammern (eine einzelne <c>]</c> ist ein Zeichen). Bausteine nur in Großbuchstaben.
    /// Zeichen zählen wie der Nutzer sie sieht (Textelemente, z. B. Buchstabe mit Akzent als eins).
    /// </summary>
    internal sealed class RenameTemplate
    {
        /// <summary>Was die Bausteine einer Zeile einsetzen. Modified ist lokal; Counter schon formatiert.</summary>
        internal readonly record struct Values(string Name, string Ext, string Counter, DateTime Modified, string DateFormat, string TimeFormat);

        enum Kind { Text, Name, Ext, Counter, Date, Time }

        /// <summary>Ein Stück der Vorlage; bei Name die Zeichen From..To (1-basiert, einschließlich; null = Anfang bzw. Ende).</summary>
        readonly record struct Part(Kind Kind, string Text = "", int? From = null, int? To = null);

        static readonly Regex NameRange = new(@"^N([0-9]*)-([0-9]*)$", RegexOptions.CultureInvariant);

        readonly Part[] _parts;

        RenameTemplate(Part[] parts) => _parts = parts;

        /// <summary>Enthält die Vorlage Datum oder Zeit (<c>[D]</c>, <c>[T]</c>)?</summary>
        public bool UsesDateOrTime => Array.Exists(_parts, p => p.Kind is Kind.Date or Kind.Time);

        /// <summary>Zerlegt die Vorlage; unbekannter Baustein oder „[“ ohne „]“ → <see cref="FormatException"/> mit übersetzter Meldung.</summary>
        public static RenameTemplate Parse(string template)
        {
            var parts = new List<Part>();
            var text = new StringBuilder();
            for (int i = 0; i < template.Length; i++)
            {
                char c = template[i];
                bool doubled = i + 1 < template.Length && template[i + 1] == c;
                if (c == ']' && doubled)
                {
                    text.Append(']');
                    i++;
                    continue;
                }
                if (c != '[')
                {
                    text.Append(c);
                    continue;
                }
                if (doubled)
                {
                    text.Append('[');
                    i++;
                    continue;
                }
                int end = template.IndexOf(']', i + 1);
                if (end < 0) throw new FormatException(L.F("Baustein ohne „]“: {0}", template.Substring(i)));
                string token = template.Substring(i + 1, end - i - 1);
                Part part = Token(token) ?? throw new FormatException(L.F("Unbekannter Baustein: {0}", "[" + token + "]"));
                if (text.Length > 0)
                {
                    parts.Add(new Part(Kind.Text, text.ToString()));
                    text.Clear();
                }
                parts.Add(part);
                i = end;
            }
            if (text.Length > 0) parts.Add(new Part(Kind.Text, text.ToString()));
            return new RenameTemplate(parts.ToArray());
        }

        static Part? Token(string token)
        {
            switch (token)
            {
                case "N": return new Part(Kind.Name);
                case "E": return new Part(Kind.Ext);
                case "C": return new Part(Kind.Counter);
                case "D": return new Part(Kind.Date);
                case "T": return new Part(Kind.Time);
            }
            Match m = NameRange.Match(token);
            if (!m.Success) return null;
            int? from = Number(m.Groups[1].Value), to = Number(m.Groups[2].Value);
            bool bad = (from == null && m.Groups[1].Length > 0) || (to == null && m.Groups[2].Length > 0) || (from == null && to == null);
            return bad ? null : new Part(Kind.Name, From: from, To: to);
        }

        /// <summary>Zahl ab 1; null bei leer, 0 oder zu groß.</summary>
        static int? Number(string digits)
            => int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= 1 ? n : null;

        /// <summary>Setzt die Werte einer Zeile ein. Ein ungültiges Datums-/Zeitformat wirft <see cref="FormatException"/>.</summary>
        public string Expand(in Values v)
        {
            var sb = new StringBuilder();
            foreach (Part p in _parts)
            {
                sb.Append(p.Kind switch
                {
                    Kind.Text => p.Text,
                    Kind.Name => p.From == null && p.To == null ? v.Name : Slice(v.Name, p.From, p.To),
                    Kind.Ext => v.Ext,
                    Kind.Counter => v.Counter,
                    Kind.Date => v.Modified.ToString(v.DateFormat, CultureInfo.CurrentCulture),
                    Kind.Time => v.Modified.ToString(v.TimeFormat, CultureInfo.CurrentCulture),
                    _ => throw new ArgumentOutOfRangeException(nameof(v)),
                });
            }
            return sb.ToString();
        }

        /// <summary>Zeichen from..to (1-basiert, einschließlich) in Textelementen; Grenzen außerhalb werden abgeschnitten.</summary>
        static string Slice(string s, int? from, int? to)
        {
            var info = new StringInfo(s);
            int length = info.LengthInTextElements;
            int start = (from ?? 1) - 1, end = Math.Min(to ?? length, length);
            return start >= end ? "" : info.SubstringByTextElements(start, end - start);
        }
    }
}
