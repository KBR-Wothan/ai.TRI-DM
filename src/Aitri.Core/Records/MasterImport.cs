using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Aitri
{
    /// <summary>Ergebnis des Einlesens: was übernommen wird und was nicht (mit Zeile und Grund).</summary>
    public sealed record ImportResult<T>(IReadOnlyList<T> Items, IReadOnlyList<MeterReading> Readings, IReadOnlyList<string> Skipped, string? Problem);

    /// <summary>
    /// Die beiden Excel-Listen einmal einlesen (Konzept Stufe C: „Die beiden Excel-Listen werden beim Einrichten einmal eingelesen
    /// (Zählerstammdaten, Fixkosten) und danach aus den Belegen fortgeschrieben“). Die Spalten werden an der Kopfzeile erkannt (eine der
    /// ersten zehn Zeilen mit mindestens zwei bekannten Überschriften; Groß-/Kleinschreibung, Umlaute, Leer- und Satzzeichen egal):
    /// <list type="bullet">
    /// <item><b>Zählerliste:</b> Zählernummer (Pflicht), Objekt/Gebäude, Medium/Sparte, Einheit, Versorger, Vertragskonto, Art (Haupt-/
    /// Unterzähler), Notiz. Ablesungen: Spalten, deren Überschrift ein Datum oder ein Jahr ist (Jahr = 31.12.), oder ein Spaltenpaar
    /// Ablesedatum + Zählerstand.</item>
    /// <item><b>Fixkostenliste:</b> Wer/Empfänger (Pflicht), Wofür/Bezeichnung, Objekt, Kostenstelle, Betrag, Rhythmus/Zahlweise, Notiz.</item>
    /// </list>
    /// </summary>
    public static class MasterImport
    {
        static readonly Dictionary<string, string[]> MeterHeads = new()
        {
            [@"nummer"] = [@"zaehlernummer", @"zaehlernr", @"zaehler", @"nummer", @"zaehlerid", @"messstelle", @"zaehlpunkt"],
            [@"objekt"] = [@"objekt", @"gebaeude", @"haus", @"einheit/wohnung", @"wohnung", @"standort", @"ort", @"liegenschaft"],
            [@"medium"] = [@"medium", @"sparte", @"energieart", @"energie", @"versorgung"],
            [@"einheit"] = [@"einheit", @"masseinheit"],
            [@"versorger"] = [@"versorger", @"lieferant", @"anbieter", @"netzbetreiber"],
            [@"konto"] = [@"vertragskonto", @"vertragsnummer", @"kundennummer", @"konto", @"vertrag"],
            [@"art"] = [@"art", @"typ", @"zaehlertyp", @"hauptunter", @"zaehlerart"],
            [@"notiz"] = [@"notiz", @"bemerkung", @"kommentar", @"hinweis"],
            [@"datum"] = [@"ablesedatum", @"datum", @"ablesung"],
            [@"stand"] = [@"zaehlerstand", @"stand"],
        };

        static readonly Dictionary<string, string[]> CostHeads = new()
        {
            [@"wer"] = [@"wer", @"empfaenger", @"zahlungsempfaenger", @"absender", @"firma", @"anbieter", @"lieferant", @"glaeubiger", @"an"],
            [@"wofuer"] = [@"wofuer", @"bezeichnung", @"zweck", @"leistung", @"beschreibung", @"position", @"kostenart", @"was"],
            [@"objekt"] = [@"objekt", @"gebaeude", @"haus", @"wohnung", @"liegenschaft"],
            [@"kostenstelle"] = [@"kostenstelle", @"bereich"],
            [@"betrag"] = [@"betrag", @"kosten", @"summe", @"eur", @"euro", @"betrageur", @"preis", @"rate"],
            [@"rhythmus"] = [@"rhythmus", @"intervall", @"zahlweise", @"turnus", @"haeufigkeit", @"faelligkeit", @"periode"],
            [@"notiz"] = [@"notiz", @"bemerkung", @"kommentar", @"hinweis"],
        };

        /// <summary>Die Zählerliste (Zeilen aus <see cref="TableFiles.Read"/>).</summary>
        public static ImportResult<MeterInfo> Meters(IReadOnlyList<string[]> rows, string client = DocTypes.DefaultClient)
        {
            ArgumentNullException.ThrowIfNull(rows);
            if (Header(rows, MeterHeads, @"nummer") is not var (at, map))
                return new([], [], [], L.T("Keine Kopfzeile mit „Zählernummer“ gefunden (in den ersten zehn Zeilen)."));
            string[] head = rows[at];
            var dateCols = new List<(int Col, DateOnly Date)>();
            for (int i = 0; i < head.Length; i++)
            {
                if (map.ContainsValue(i)) continue;
                if (TableFiles.ParseDate(head[i]) is { } d && d.Year > 1950) dateCols.Add((i, d));
                else if (int.TryParse(head[i].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int y) && y is > 1950 and < 2200)
                    dateCols.Add((i, new DateOnly(y, 12, 31)));
            }
            var meters = new List<MeterInfo>();
            var readings = new List<MeterReading>();
            var skipped = new List<string>();
            string current = "";
            for (int r = at + 1; r < rows.Count; r++)
            {
                string[] row = rows[r];
                if (row.All(x => string.IsNullOrWhiteSpace(x))) continue;
                string Cell(string key) => map.TryGetValue(key, out int c) && c < row.Length ? row[c].Trim() : "";
                string number = Cell(@"nummer");
                // ohne Nummer, aber mit Ablesung: gehört zum Zähler der Zeile darüber (Liste mit einer Zeile je Ablesung)
                if (number.Length == 0 && current.Length > 0 && Cell(@"stand").Length > 0) number = current;
                if (DocStore.MeterKey(number).Length == 0)
                {
                    skipped.Add(L.F("Zeile {0}: keine Zählernummer.", r + 1));
                    continue;
                }
                current = number;
                if (!meters.Any(m => DocStore.MeterKey(m.Number) == DocStore.MeterKey(number)))
                    meters.Add(new MeterInfo(number, client, Cell(@"objekt"), Cell(@"medium"), Cell(@"einheit"), Cell(@"versorger"), Cell(@"konto"), Cell(@"art"), Cell(@"notiz")));
                foreach (var (col, date) in dateCols)
                    if (col < row.Length && TableFiles.ParseNumber(row[col]) is { } v) readings.Add(new MeterReading(number, date, v, @"liste"));
                if (Cell(@"stand").Length > 0)
                {
                    if (TableFiles.ParseDate(Cell(@"datum")) is { } d && TableFiles.ParseNumber(Cell(@"stand")) is { } v) readings.Add(new MeterReading(number, d, v, @"liste"));
                    else skipped.Add(L.F("Zeile {0}: Ablesung ohne lesbares Datum oder Stand.", r + 1));
                }
            }
            return new(meters, readings, skipped, meters.Count == 0 ? L.T("Keine Zähler gefunden.") : null);
        }

        /// <summary>Die Fixkostenliste (Zeilen aus <see cref="TableFiles.Read"/>).</summary>
        public static ImportResult<FixedCost> FixedCosts(IReadOnlyList<string[]> rows, string client = DocTypes.DefaultClient)
        {
            ArgumentNullException.ThrowIfNull(rows);
            if (Header(rows, CostHeads, @"wer") is not var (at, map))
                return new([], [], [], L.T("Keine Kopfzeile mit „Wer“ bzw. „Empfänger“ gefunden (in den ersten zehn Zeilen)."));
            var costs = new List<FixedCost>();
            var skipped = new List<string>();
            for (int r = at + 1; r < rows.Count; r++)
            {
                string[] row = rows[r];
                if (row.All(x => string.IsNullOrWhiteSpace(x))) continue;
                string Cell(string key) => map.TryGetValue(key, out int c) && c < row.Length ? row[c].Trim() : "";
                string who = Cell(@"wer");
                if (who.Length == 0)
                {
                    skipped.Add(L.F("Zeile {0}: kein Empfänger.", r + 1));
                    continue;
                }
                if (Norm(who) is @"summe" or @"gesamt" or @"total")
                {
                    skipped.Add(L.F("Zeile {0}: Summenzeile.", r + 1));
                    continue;
                }
                string amount = Cell(@"betrag");
                decimal? a = TableFiles.ParseNumber(amount);
                if (amount.Length > 0 && a == null) skipped.Add(L.F("Zeile {0}: Betrag „{1}“ nicht lesbar – ohne Betrag übernommen.", r + 1, amount));
                costs.Add(new FixedCost(client, who, Cell(@"wofuer"), Cell(@"objekt"), Cell(@"kostenstelle"), a, Cell(@"rhythmus"), Cell(@"notiz")));
            }
            return new(costs, [], skipped, costs.Count == 0 ? L.T("Keine Fixkosten gefunden.") : null);
        }

        /// <summary>Kopfzeile: die erste der ersten zehn Zeilen mit dem Pflichtfeld und mindestens zwei bekannten Überschriften.</summary>
        static (int Row, Dictionary<string, int> Map)? Header(IReadOnlyList<string[]> rows, Dictionary<string, string[]> heads, string required)
        {
            for (int r = 0; r < Math.Min(10, rows.Count); r++)
            {
                var map = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int c = 0; c < rows[r].Length; c++)
                {
                    string h = Norm(rows[r][c]);
                    if (h.Length == 0) continue;
                    // exakte Treffer zuerst, dann „beginnt mit“ (z. B. „Betrag in €“, „Zählernummer Strom“)
                    string? key = heads.FirstOrDefault(kv => !map.ContainsKey(kv.Key) && kv.Value.Any(v => Norm(v) == h)).Key
                        ?? heads.FirstOrDefault(kv => !map.ContainsKey(kv.Key) && kv.Value.Any(v => Norm(v).Length >= 4 && h.StartsWith(Norm(v), StringComparison.Ordinal))).Key;
                    if (key != null) map[key] = c;
                }
                if (map.ContainsKey(required) && map.Count >= 2) return (r, map);
            }
            return null;
        }

        /// <summary>Überschrift vergleichbar: klein, Umlaute als ae/oe/ue/ss, nur Buchstaben und Ziffern.</summary>
        static string Norm(string s)
        {
            var sb = new StringBuilder();
            foreach (char ch in (s ?? "").ToLowerInvariant())
            {
                switch (ch)
                {
                    case 'ä': sb.Append(@"ae"); break;
                    case 'ö': sb.Append(@"oe"); break;
                    case 'ü': sb.Append(@"ue"); break;
                    case 'ß': sb.Append(@"ss"); break;
                    default:
                        if (char.IsLetterOrDigit(ch)) sb.Append(ch);
                        break;
                }
            }
            return sb.ToString();
        }
    }
}
