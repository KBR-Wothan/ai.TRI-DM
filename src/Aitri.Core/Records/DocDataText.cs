using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Aitri
{
    /// <summary>Die Belegdaten eines Vorschlags als Text für die Vorschlagsliste (unter der Begründung), in der Sprache der Oberfläche.</summary>
    public static class DocDataText
    {
        /// <summary>
        /// Zeilen: „Belegdaten: {Typ} · Mandant {m} · {Feld}: {Wert} · …“ (Felder in der Reihenfolge der Antwort; niedrige Sicherheit mit „?“),
        /// dann „Prüfen: …“ mit den Befunden der Prüfung und den Hinweisen beim Lesen. Ohne Belegdaten: nur das Problem, wenn es eins gab;
        /// sonst nichts.
        /// </summary>
        public static IReadOnlyList<string> Lines(DocData? data, string? problem)
        {
            var lines = new List<string>();
            if (data == null)
            {
                if (!string.IsNullOrEmpty(problem)) lines.Add(problem);
                return lines;
            }
            var parts = new List<string> { DocTypes.TypeName(data.Type), L.F("Mandant {0}", data.Client) };
            foreach (DocField f in data.Fields)
            {
                string value = Shown(data.Type, f);
                parts.Add(DocTypes.FieldName(f.Name) + ": " + value + (f.Certainty == Certainty.Low ? " (?)" : ""));
            }
            lines.Add(L.F("Belegdaten: {0}", string.Join(" · ", parts)));
            List<string> notes = [.. data.Findings, .. data.Notes];
            if (!string.IsNullOrEmpty(problem)) notes.Insert(0, problem);
            if (notes.Count > 0) lines.Add(L.F("Prüfen: {0}", string.Join(" · ", notes)));
            return lines;
        }

        /// <summary>Ein Wert zum Anzeigen: Datum und Beträge in der Schreibweise der Oberfläche, Auswahlwerte und Texte wie gespeichert.</summary>
        public static string Shown(string type, DocField f)
        {
            DocFieldKind kind = DocTypes.Field(type, f.Name)?.Kind ?? DocFieldKind.Text;
            switch (kind)
            {
                case DocFieldKind.Date when DateTime.TryParseExact(f.Value, @"yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d):
                    return d.ToString(@"d", CultureInfo.CurrentCulture);
                case DocFieldKind.Amount when decimal.TryParse(f.Value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal a):
                    return a.ToString(@"N2", CultureInfo.CurrentCulture);
                case DocFieldKind.Number when decimal.TryParse(f.Value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal n):
                    return n.ToString(@"#,0.######", CultureInfo.CurrentCulture);
                default:
                    return f.Value;
            }
        }
    }
}
