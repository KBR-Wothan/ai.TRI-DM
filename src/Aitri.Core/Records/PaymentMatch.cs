using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Aitri
{
    /// <summary>Stand einer Zuordnung Kontoumsatz ↔ Beleg: Vorschlag, bestätigt (von Hand oder automatisch), abgelehnt.</summary>
    public enum PaymentLinkState { Proposed, Confirmed, Rejected }

    /// <summary>Eine Zuordnung eines Kontoumsatzes zu einem Beleg mit Sicherheit, Stand und Grund (lesbar).</summary>
    public sealed record PaymentLink(long TxId, string Sha, Certainty Certainty, PaymentLinkState State, string Reason);

    /// <summary>Ein gespeicherter Kontoumsatz mit seinen Zuordnungen.</summary>
    public sealed record PaymentEntry(BankTransaction Tx, IReadOnlyList<PaymentLink> Links)
    {
        public PaymentLink? Confirmed => Links.FirstOrDefault(l => l.State == PaymentLinkState.Confirmed);
        public IEnumerable<PaymentLink> Proposals => Links.Where(l => l.State == PaymentLinkState.Proposed);
    }

    /// <summary>Ein Treffer des Abgleichs: Umsatz, Beleg, Sicherheit, Grund.</summary>
    public sealed record PaymentCandidate(long TxId, string Sha, Certainty Certainty, string Reason);

    /// <summary>
    /// Abgleich Kontoumsatz ↔ Beleg (Konzept „Daten aus Belegen“, Stufe F). Ein Abgang passt zu einem Beleg mit Betrag (brutto, bei
    /// Abrechnung und Steuerbescheid die Nachzahlung), wenn das Datum im Fenster liegt (Belegdatum − 7 Tage bis Fälligkeit bzw. Belegdatum +
    /// 30, jeweils + 60 Tage) und
    /// <list type="bullet">
    /// <item>sicher (<see cref="Certainty.High"/>): der Betrag gleich ist (± 1 Cent) und eine Nummer des Belegs (Rechnungs-, Kunden-,
    /// Vertragsnummer, Aktenzeichen, Mandatsreferenz) im Verwendungszweck steht oder die Gläubiger-ID gleich ist;</item>
    /// <item>wahrscheinlich (<see cref="Certainty.Medium"/>): der Betrag gleich ist und der Absender in der Gegenseite steht;</item>
    /// <item>unsicher (<see cref="Certainty.Low"/>): Nummer und Absender passen, der Betrag nicht (Teilzahlung, Skonto, Gebühr).</item>
    /// </list>
    /// Nur sichere Treffer, die in beide Richtungen eindeutig sind, bestätigt <see cref="DocStore"/> von selbst; alles andere ist ein Vorschlag.
    /// Rein, ohne Datenbank: ai.TRI rechnet, die KI ist nicht beteiligt.
    /// </summary>
    public static class PaymentMatcher
    {
        static readonly string[] NumberFields = [@"rechnungsnummer", @"kundennummer", @"vertragsnummer", @"aktenzeichen", @"mandatsreferenz", @"steuernummer", @"bestellnummer"];
        static readonly string[] StopWords = [@"GMBH", @"MBH", @"GBR", @"KG", @"AG", @"OHG", @"EV", @"CO", @"UND", @"DER", @"DIE", @"DAS", @"STADT", @"BANK"];

        /// <summary>Der Betrag, den ein Beleg zu zahlen verlangt (positiv), sonst null.</summary>
        public static decimal? Due(DocRecord d)
        {
            decimal? v = Dec(V(d, @"brutto")) ?? (d.Type is @"versorgerabrechnung" or @"steuerbescheid" ? Dec(V(d, @"nachzahlung")) : null);
            return v is { } x && x > 0 ? x : null;
        }

        /// <summary>
        /// Treffer für die Umsätze <paramref name="txs"/> (nur Abgänge) und die Belege <paramref name="docs"/>; <paramref name="skip"/> sagt,
        /// welche Paare nicht mehr vorgeschlagen werden (abgelehnt). Je Umsatz nach Sicherheit sortiert.
        /// </summary>
        public static List<PaymentCandidate> Match(IEnumerable<BankTransaction> txs, IEnumerable<DocRecord> docs, Func<long, string, bool>? skip = null)
        {
            var bills = docs.Select(d => (Doc: d, Amount: Due(d))).Where(b => b.Amount != null).ToList();
            var list = new List<PaymentCandidate>();
            foreach (BankTransaction t in txs.Where(t => t.Outgoing))
            {
                string purpose = BankStatement.Norm(t.Purpose + " " + t.Mandate);
                string party = BankStatement.Norm(t.Counterparty);
                foreach ((DocRecord d, decimal? amt) in bills)
                {
                    if (skip?.Invoke(t.Id, d.Sha) == true || !InWindow(d, t.Date)) continue;
                    bool amount = Math.Abs(-t.Amount - amt!.Value) <= 0.01m;
                    string? number = NumberFields.Select(f => V(d, f)).Where(v => v != null).Select(v => BankStatement.Norm(v))
                        .FirstOrDefault(n => n.Length >= 4 && purpose.Contains(n, StringComparison.Ordinal));
                    string creditor = BankStatement.Norm(V(d, @"glaeubigerId"));
                    bool sameCreditor = creditor.Length >= 8 && creditor == BankStatement.Norm(t.CreditorId);
                    bool sender = SenderIn(d.Sender, party) || SenderIn(d.Sender, purpose);
                    var why = new List<string>();
                    if (amount) why.Add(L.T("Betrag gleich"));
                    else why.Add(L.F("Betrag weicht ab ({0} statt {1})", (-t.Amount).ToString(@"N2", CultureInfo.CurrentCulture), amt.Value.ToString(@"N2", CultureInfo.CurrentCulture)));
                    if (number != null) why.Add(L.F("Nummer {0} im Verwendungszweck", number));
                    if (sameCreditor) why.Add(L.T("Gläubiger-ID gleich"));
                    if (sender) why.Add(L.T("Name passt"));
                    Certainty? c = amount && (number != null || sameCreditor) ? Certainty.High
                        : amount && sender ? Certainty.Medium
                        : number != null && (sender || sameCreditor) ? Certainty.Low
                        : null;
                    if (c != null) list.Add(new PaymentCandidate(t.Id, d.Sha, c.Value, string.Join(", ", why)));
                }
            }
            return list.OrderBy(c => c.TxId).ThenBy(c => c.Certainty).ToList();
        }

        /// <summary>Die sicheren Treffer, die in beide Richtungen eindeutig sind (ein Umsatz – ein Beleg).</summary>
        public static List<PaymentCandidate> Unique(IReadOnlyList<PaymentCandidate> found)
        {
            var high = found.Where(c => c.Certainty == Certainty.High).ToList();
            return high.Where(c => high.Count(x => x.TxId == c.TxId) == 1 && high.Count(x => x.Sha == c.Sha) == 1).ToList();
        }

        static bool InWindow(DocRecord d, DateOnly paid)
        {
            DateOnly? doc = Date(V(d, @"belegdatum")) ?? Date(d.DocDate);
            DateOnly? due = Date(V(d, @"faelligAm"));
            if (doc == null && due == null) return true;
            DateOnly from = (doc ?? due!.Value).AddDays(-7);
            DateOnly to = (due ?? doc!.Value.AddDays(30)).AddDays(60);
            return paid >= from && paid <= to;
        }

        /// <summary>Ein Wort des Absenders (ab 4 Zeichen, ohne Rechtsform) steht im Text.</summary>
        static bool SenderIn(string? sender, string normText)
        {
            if (string.IsNullOrWhiteSpace(sender) || normText.Length == 0) return false;
            return sender.Split([' ', '-', '.', ',', '&', '/', '(', ')'], StringSplitOptions.RemoveEmptyEntries)
                .Select(BankStatement.Norm).Where(w => w.Length >= 4 && !StopWords.Contains(w))
                .Any(w => normText.Contains(w, StringComparison.Ordinal));
        }

        static string? V(DocRecord d, string key) => d.Fields.FirstOrDefault(f => f.Name == key)?.Value;

        static DateOnly? Date(string? s)
            => s != null && DateOnly.TryParseExact(s, @"yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly d) ? d : null;

        static decimal? Dec(string? s)
            => s != null && decimal.TryParse(s.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal v) ? v : null;
    }
}
