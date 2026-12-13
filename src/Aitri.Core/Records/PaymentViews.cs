using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Aitri
{
    /// <summary>Was das Fenster „Kontoumsätze abgleichen“ zeigt.</summary>
    public enum PaymentView { Proposals, Confirmed, Unmatched, OpenInvoices, All }

    /// <summary>Eine Zeile einer Ansicht: Umsatz (0 = keiner) und Beleg (null = keiner), dazu der Stand der Zuordnung.</summary>
    public sealed record PaymentViewRow(long TxId, string? Sha, PaymentLinkState? State);

    /// <summary>
    /// Die Ansichten des Abgleichs (Stufe F) als <see cref="ReportTable"/> – im Fenster gezeigt und als CSV exportierbar: Vorschläge zu
    /// prüfen, zugeordnete Zahlungen, Abgänge ohne Beleg, Rechnungen ohne Zahlung (offen oder unbekannt, nicht per Lastschrift/Karte/bar) und
    /// alle Umsätze. Rein, ohne Datenbank.
    /// </summary>
    public static class PaymentViews
    {
        /// <summary>Die Ansichten in der Reihenfolge der Auswahl, mit Namen.</summary>
        public static IReadOnlyList<(PaymentView View, string Name)> Kinds =>
        [
            (PaymentView.Proposals, L.T("Vorschläge prüfen")),
            (PaymentView.Confirmed, L.T("Zugeordnete Zahlungen")),
            (PaymentView.Unmatched, L.T("Abgänge ohne Beleg")),
            (PaymentView.OpenInvoices, L.T("Rechnungen ohne Zahlung")),
            (PaymentView.All, L.T("Alle Umsätze")),
        ];

        /// <summary>Die Ansicht <paramref name="view"/>: Tabelle und je Zeile Umsatz/Beleg (gleiche Reihenfolge).</summary>
        public static (ReportTable Table, IReadOnlyList<PaymentViewRow> Rows) Build(PaymentView view, IReadOnlyList<PaymentEntry> entries,
            IReadOnlyList<DocRecord> docs, IReadOnlyList<TaskItem> tasks)
        {
            ArgumentNullException.ThrowIfNull(entries);
            ArgumentNullException.ThrowIfNull(docs);
            Dictionary<string, DocRecord> bySha = docs.GroupBy(d => d.Sha, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            string title = Kinds.First(k => k.View == view).Name;
            var rows = new List<ReportRow>();
            var refs = new List<PaymentViewRow>();
            var notes = new List<string>();
            ReportColumn[] cols;
            if (view is PaymentView.Proposals or PaymentView.Confirmed)
            {
                cols =
                [
                    new(L.T("Datum")), new(L.T("Betrag"), true), new(L.T("Gegenseite")), new(L.T("Verwendungszweck")), new(L.T("Beleg")),
                    new(L.T("Belegbetrag"), true), new(L.T("Sicherheit")), new(L.T("Grund")),
                ];
                PaymentLinkState want = view == PaymentView.Proposals ? PaymentLinkState.Proposed : PaymentLinkState.Confirmed;
                foreach (PaymentEntry e in entries)
                    foreach (PaymentLink l in e.Links.Where(l => l.State == want))
                    {
                        bySha.TryGetValue(l.Sha, out DocRecord? d);
                        rows.Add(new ReportRow([Day(e.Tx.Date), Money(e.Tx.Amount, e.Tx.Currency), e.Tx.Counterparty, e.Tx.Purpose, DocName(d, l.Sha),
                            d != null && PaymentMatcher.Due(d) is { } due ? Money(due, @"EUR") : "", CertaintyName(l.Certainty), l.Reason], d?.Path));
                        refs.Add(new PaymentViewRow(e.Tx.Id, l.Sha, l.State));
                    }
                notes.Add(view == PaymentView.Proposals
                    ? L.T("Vorschläge sind nicht gespeichert: erst „Bestätigen“ ordnet zu und erledigt die Zahlungsaufgabe. Ohne Gewähr.")
                    : L.T("Bestätigt von Hand oder automatisch (Betrag gleich und Nummer bzw. Gläubiger-ID passt, eindeutig). Ohne Gewähr."));
            }
            else if (view == PaymentView.OpenInvoices)
            {
                cols = [new(L.T("Datum")), new(L.T("Absender")), new(L.T("Nummer")), new(L.T("Betrag"), true), new(L.T("Fällig")), new(L.T("Stand")), new(L.T("Vorschläge"))];
                var paid = entries.Where(e => e.Confirmed != null).Select(e => e.Confirmed!.Sha).ToHashSet(StringComparer.Ordinal);
                var proposed = entries.SelectMany(e => e.Proposals).GroupBy(l => l.Sha, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
                foreach (InvoiceRow r in Overviews.Invoices(docs, tasks, paid).Where(r => r.State != PayState.Paid && r.Amount is > 0)
                    .OrderBy(r => r.Due ?? r.Date ?? DateOnly.MaxValue))
                {
                    rows.Add(new ReportRow([Day(r.Date), r.Sender, r.Number, Money(r.Amount!.Value, r.Currency), Day(r.Due), Overviews.StateName(r.State),
                        proposed.TryGetValue(r.Sha, out int n) ? n.ToString(CultureInfo.CurrentCulture) : ""], r.Path));
                    refs.Add(new PaymentViewRow(0, r.Sha, null));
                }
                notes.Add(L.T("Rechnungen, für die weder der Beleg noch eine Zahlungsaufgabe noch ein Kontoumsatz eine Zahlung ausweist. Ohne Gewähr."));
            }
            else
            {
                cols = [new(L.T("Datum")), new(L.T("Betrag"), true), new(L.T("Gegenseite")), new(L.T("Verwendungszweck")), new(L.T("Konto")), new(L.T("Zuordnung"))];
                foreach (PaymentEntry e in entries.Where(e => view == PaymentView.All || (e.Tx.Outgoing && e.Confirmed == null && !e.Proposals.Any())))
                {
                    string state = e.Confirmed is { } c ? DocName(bySha.GetValueOrDefault(c.Sha), c.Sha)
                        : e.Proposals.Count() is > 0 and var n ? L.F("{0} Vorschläge", n) : "";
                    rows.Add(new ReportRow([Day(e.Tx.Date), Money(e.Tx.Amount, e.Tx.Currency), e.Tx.Counterparty, e.Tx.Purpose, e.Tx.Account, state],
                        e.Confirmed is { } cc ? bySha.GetValueOrDefault(cc.Sha)?.Path : null));
                    refs.Add(new PaymentViewRow(e.Tx.Id, e.Confirmed?.Sha, e.Confirmed?.State));
                }
                if (view == PaymentView.Unmatched)
                    notes.Add(L.T("Abgänge, zu denen kein Beleg gefunden wurde – fehlt ein Beleg im Archiv, oder ist es eine Zahlung ohne Rechnung?"));
            }
            decimal sum = view is PaymentView.OpenInvoices ? 0 : refs.Where(r => r.TxId != 0).Select(r => r.TxId).Distinct()
                .Sum(id => entries.First(e => e.Tx.Id == id).Tx.Amount);
            if (view != PaymentView.OpenInvoices && rows.Count > 0) notes.Add(L.F("Summe der Umsätze: {0}", sum.ToString(@"N2", CultureInfo.CurrentCulture)));
            return (new ReportTable(title, cols, rows, notes), refs);
        }

        /// <summary>„Absender, Nummer, Datum“ eines Belegs bzw. der Anfang der Prüfsumme, wenn er fehlt.</summary>
        public static string DocName(DocRecord? d, string sha)
        {
            if (d == null) return sha.Length > 8 ? sha[..8] : sha;
            string? V(string k) => d.Fields.FirstOrDefault(f => f.Name == k)?.Value;
            string?[] parts = [d.Sender, V(@"rechnungsnummer") ?? V(@"aktenzeichen") ?? V(@"vertragsnummer"), V(@"belegdatum") is { } b ? Day(b) : null];
            string s = string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
            return s.Length > 0 ? s : DocTypes.TypeName(d.Type);
        }

        /// <summary>Name einer Sicherheit: sicher, wahrscheinlich, unsicher.</summary>
        public static string CertaintyName(Certainty c) => c switch
        {
            Certainty.High => L.T("sicher"),
            Certainty.Medium => L.T("wahrscheinlich"),
            _ => L.T("unsicher"),
        };

        static string Day(DateOnly? d) => d?.ToString(@"d", CultureInfo.CurrentCulture) ?? "";

        static string Day(string iso)
            => DateOnly.TryParseExact(iso, @"yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly d) ? d.ToString(@"d", CultureInfo.CurrentCulture) : iso;

        static string Money(decimal v, string currency) => v.ToString(@"N2", CultureInfo.CurrentCulture) + (currency == @"EUR" ? "" : " " + currency);
    }
}
