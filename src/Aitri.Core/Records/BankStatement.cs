using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Aitri
{
    /// <summary>
    /// Ein Kontoumsatz (Stufe F): Nummer in der Datenbank (0 = noch nicht gespeichert), eigenes Konto (IBAN oder Dateiname), Buchungstag,
    /// Betrag (Abgang negativ), Währung, Gegenseite (Empfänger bzw. Auftraggeber), Verwendungszweck, Gläubiger-ID und Mandatsreferenz (bei
    /// Lastschriften) und der Schlüssel, an dem ein erneut eingelesener Umsatz erkannt wird.
    /// </summary>
    public sealed record BankTransaction(long Id, string Account, DateOnly Date, decimal Amount, string Currency, string Counterparty, string Purpose,
        string CreditorId, string Mandate, string Key)
    {
        /// <summary>Abgang (Zahlung an jemanden).</summary>
        public bool Outgoing => Amount < 0;
    }

    /// <summary>Ergebnis des Einlesens einer Umsatzdatei: die Umsätze und wie viele Zeilen sich nicht lesen ließen.</summary>
    public sealed record BankParseResult(IReadOnlyList<BankTransaction> Transactions, int Skipped);

    /// <summary>
    /// Liest Kontoumsätze aus einer CSV-Datei des Online-Bankings (Konzept „Daten aus Belegen“, Stufe F: Zahlungen digital abgleichen).
    /// Erkennt die Spalten an ihren Namen – Commerzbank („Buchungstag; Wertstellung; Umsatzart; Buchungstext; Betrag; Währung; IBAN
    /// Kontoinhaber“), Sparkasse (CAMT-CSV), DKB, ING und ähnliche; Vorspannzeilen vor der Kopfzeile werden übersprungen, Soll/Haben in zwei
    /// Spalten zusammengeführt. Gläubiger-ID und Mandatsreferenz kommen aus eigenen Spalten oder aus dem Verwendungszweck. Nur lesen: kein
    /// Bankzugang, keine Buchung.
    /// </summary>
    public static class BankStatement
    {
        static readonly string[] DateCols = [@"buchungstag", @"buchungsdatum", @"buchung", @"datum"];
        static readonly string[] ValueDateCols = [@"wertstellung", @"valutadatum", @"valuta", @"wertstellungsdatum"];
        static readonly string[] CurrencyCols = [@"waehrung", @"wahrung", @"currency"];
        static readonly string[] PartyCols =
        [
            @"beguenstigterzahlungspflichtiger", @"namezahlungsbeteiligter", @"auftraggeberempfaenger", @"auftraggeberbeguenstigter",
            @"zahlungsempfaenger", @"zahlungspflichtiger", @"empfaenger", @"auftraggeber", @"beguenstigter", @"gegenseite", @"name",
        ];
        static readonly string[] PurposeCols = [@"verwendungszweck", @"buchungstext", @"vorgang", @"buchungsdetails"];
        static readonly string[] CreditorCols = [@"glaeubigerid", @"glaeubigeridentifikation", @"creditorid", @"glaeubiger"];
        static readonly string[] MandateCols = [@"mandatsreferenz", @"mandatreferenz", @"mandatsref"];
        static readonly string[] AccountCols = [@"ibankontoinhaber", @"ibanauftragskonto", @"auftragskonto", @"kontoinhaberiban", @"eigenesKonto"];

        static readonly Regex CreditorLabel = new(@"(?:CRED|Gl(?:ä|ae)ubiger-?ID)[:\s]+([A-Z]{2}\d{2}[A-Z0-9]{5,31})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        static readonly Regex MandateLabel = new(@"(?:MREF|Mandatsref(?:erenz)?|Mandat)[:\s]+([A-Za-z0-9+?/\-:().,' ]{1,35}?)(?=\s{2,}|\s+(?:CRED|EREF|SVWZ|Gl|IBAN|BIC|End)|$)",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        /// <summary>Liest die Datei <paramref name="path"/> (.csv/.txt, auch .xlsx) – Fehler als <see cref="InvalidDataException"/>.</summary>
        public static BankParseResult Read(string path)
            => Parse(TableFiles.Read(path), Path.GetFileNameWithoutExtension(path));

        /// <summary>
        /// Wandelt die Zeilen einer Tabelle in Umsätze. <paramref name="fallbackAccount"/> steht als Konto, wenn die Datei keines nennt.
        /// Ohne erkennbare Kopfzeile (Datum und Betrag): <see cref="InvalidDataException"/>.
        /// </summary>
        public static BankParseResult Parse(IReadOnlyList<string[]> rows, string fallbackAccount)
        {
            ArgumentNullException.ThrowIfNull(rows);
            int head = -1;
            Dictionary<string, int> cols = [];
            for (int i = 0; i < Math.Min(rows.Count, 40) && head < 0; i++)
            {
                Dictionary<string, int> c = Columns(rows[i]);
                bool date = Find(c, DateCols) >= 0 || Find(c, ValueDateCols) >= 0;
                bool amount = AmountColumn(c) >= 0 || (c.ContainsKey(@"soll") && c.ContainsKey(@"haben"));
                if (date && amount) (head, cols) = (i, c);
            }
            if (head < 0)
                throw new InvalidDataException(L.T("In der Datei fehlt eine Kopfzeile mit Buchungstag und Betrag – ist es ein Umsatzexport des Online-Bankings?"));

            int dateCol = Find(cols, DateCols) is >= 0 and var dc ? dc : Find(cols, ValueDateCols);
            int valueCol = Find(cols, ValueDateCols);
            int amountCol = AmountColumn(cols);
            int debitCol = cols.GetValueOrDefault(@"soll", -1), creditCol = cols.GetValueOrDefault(@"haben", -1);
            int currencyCol = Find(cols, CurrencyCols);
            int partyCol = Find(cols, PartyCols);
            int[] purposeCols = PurposeCols.Select(n => cols.GetValueOrDefault(n, -1)).Where(i => i >= 0).Distinct().ToArray();
            int creditorCol = Find(cols, CreditorCols), mandateCol = Find(cols, MandateCols), accountCol = Find(cols, AccountCols);

            var list = new List<BankTransaction>();
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            int skipped = 0;
            for (int r = head + 1; r < rows.Count; r++)
            {
                string[] row = rows[r];
                string Cell(int i) => i >= 0 && i < row.Length ? row[i].Trim() : "";
                DateOnly? date = TableFiles.ParseDate(Cell(dateCol)) ?? TableFiles.ParseDate(Cell(valueCol));
                decimal? amount = amountCol >= 0 ? TableFiles.ParseNumber(Cell(amountCol)) : null;
                if (amount == null && debitCol >= 0)
                {
                    decimal? debit = TableFiles.ParseNumber(Cell(debitCol)), credit = TableFiles.ParseNumber(Cell(creditCol));
                    amount = debit is { } d && d != 0 ? -Math.Abs(d) : credit is { } h ? Math.Abs(h) : null;
                }
                if (date == null || amount == null)
                {
                    if (row.Any(c => c.Trim().Length > 0)) skipped++;
                    continue;
                }
                string purpose = string.Join(" ", purposeCols.Select(Cell).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
                purpose = Regex.Replace(purpose, @"\s+", " ").Trim();
                string party = Regex.Replace(Cell(partyCol), @"\s+", " ").Trim();
                string creditor = Cell(creditorCol).Replace(" ", "").ToUpperInvariant();
                if (creditor.Length == 0) creditor = CreditorLabel.Match(purpose) is { Success: true } m ? m.Groups[1].Value.ToUpperInvariant() : "";
                string mandate = Cell(mandateCol);
                if (mandate.Length == 0 && MandateLabel.Match(purpose) is { Success: true } mm) mandate = mm.Groups[1].Value.Trim();
                string account = Cell(accountCol).Replace(" ", "");
                if (account.Length == 0) account = fallbackAccount;
                string currency = Cell(currencyCol) is { Length: > 0 } cur ? cur.ToUpperInvariant() : @"EUR";
                string basis = string.Join("|", account, date.Value.ToString(@"yyyy-MM-dd", CultureInfo.InvariantCulture),
                    amount.Value.ToString(@"0.00", CultureInfo.InvariantCulture), Norm(party), Norm(purpose));
                int n = seen[basis] = seen.GetValueOrDefault(basis) + 1;
                list.Add(new BankTransaction(0, account, date.Value, amount.Value, currency, party, purpose, creditor, mandate, Hash(basis + "#" + n.ToString(CultureInfo.InvariantCulture))));
            }
            return new BankParseResult(list, skipped);
        }

        /// <summary>Großbuchstaben und Ziffern eines Textes (Vergleich von Nummern im Verwendungszweck).</summary>
        public static string Norm(string? s) => new string((s ?? "").Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

        /// <summary>Kopfzeile → Spaltenname (klein, Umlaute ausgeschrieben, nur Buchstaben) zu Spalte; der erste gewinnt.</summary>
        static Dictionary<string, int> Columns(string[] row)
        {
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < row.Length; i++)
            {
                string k = Key(row[i]);
                if (k.Length > 0) map.TryAdd(k, i);
            }
            return map;
        }

        static string Key(string s)
        {
            var sb = new StringBuilder();
            foreach (char ch in s.ToLowerInvariant())
            {
                if (ch == 'ä') sb.Append(@"ae");
                else if (ch == 'ö') sb.Append(@"oe");
                else if (ch == 'ü') sb.Append(@"ue");
                else if (ch == 'ß') sb.Append(@"ss");
                else if (ch is >= 'a' and <= 'z') sb.Append(ch);
            }
            return sb.ToString();
        }

        static int Find(Dictionary<string, int> cols, string[] names)
        {
            foreach (string n in names)
                if (cols.TryGetValue(n.ToLowerInvariant(), out int i)) return i;
            return -1;
        }

        /// <summary>„Betrag“, „Betrag (EUR)“, „Betrag in EUR“, „Umsatz“ – nicht „Betrag Ursprung“ o. ä., wenn es eine bessere gibt.</summary>
        static int AmountColumn(Dictionary<string, int> cols)
        {
            foreach (string n in new[] { @"betrag", @"betrageur", @"betragineur", @"umsatz", @"umsatzineur", @"betraginuer" })
                if (cols.TryGetValue(n, out int i)) return i;
            return cols.Where(c => c.Key.StartsWith(@"betrag", StringComparison.Ordinal) && !c.Key.Contains(@"ursprung", StringComparison.Ordinal))
                .Select(c => c.Value).DefaultIfEmpty(-1).Min();
        }

        static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..32].ToLowerInvariant();
    }
}
