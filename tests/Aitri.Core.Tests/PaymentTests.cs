using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Stufe F: Kontoumsätze aus CSV, Abgleich mit Rechnungen, Bestätigen/Ablehnen, Zahlungsaufgaben und Übersichten.</summary>
    [Collection(LanguageCollection.Name)]
    public class PaymentTests : IDisposable
    {
        readonly TempTree _t = new("aitri-pay-");
        readonly DocStore _store;
        readonly System.Globalization.CultureInfo _culture = System.Globalization.CultureInfo.CurrentCulture;

        public PaymentTests()
        {
            L.Init("de");
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            _store = new DocStore(_t.P("settings"), () => new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc));
        }

        public void Dispose()
        {
            System.Globalization.CultureInfo.CurrentCulture = _culture;
            _t.Dispose();
        }

        const string Commerzbank =
            "Buchungstag;Wertstellung;Umsatzart;Buchungstext;Betrag;Währung;IBAN Kontoinhaber;Kategorie\r\n"
            + "15.03.2026;15.03.2026;Überweisung;Malermeister Schulz GmbH Rechnung RE-2026-0042 End-to-End-Ref.: NOTPROVIDED;-1.190,00;EUR;DE00 1000 0000 0000 0000 01;Wohnen\r\n"
            + "20.03.2026;20.03.2026;Lastschrift;Stadtwerke Potsdam Abschlag März Kd-Nr 77881 Mandatsref: MR-55 Gläubiger-ID: DE98ZZZ09999999999;-85,00;EUR;DE00 1000 0000 0000 0000 01;Energie\r\n"
            + "22.03.2026;22.03.2026;Gutschrift;Gehalt März;3.500,00;EUR;DE00 1000 0000 0000 0000 01;Einkommen\r\n"
            + "25.03.2026;25.03.2026;Überweisung;Dachdecker Krause Danke;-640,00;EUR;DE00 1000 0000 0000 0000 01;Wohnen\r\n"
            + "26.03.2026;26.03.2026;Kartenzahlung;Bäckerei;-4,20;EUR;DE00 1000 0000 0000 0000 01;Essen\r\n";

        static List<string[]> Rows(string csv) => TableFiles.ReadCsv(System.Text.Encoding.UTF8.GetBytes(csv));

        static DocField F(string name, string value) => new() { Name = name, Value = value, Certainty = Certainty.High, Page = 1 };

        string SaveDoc(string sha, string type, string sender, params DocField[] fields)
        {
            var d = new DocData { Type = type };
            d.Fields.AddRange(fields);
            _store.Save(sha, _t.P("Archiv/" + sha + ".pdf"), d, sender, "Belege");
            return sha;
        }

        // ---------- Einlesen ----------

        [Fact]
        public void Parse_Commerzbank_ColumnsAmountsCreditor()
        {
            BankParseResult r = BankStatement.Parse(Rows(Commerzbank), "Giro");
            Assert.Equal(5, r.Transactions.Count);
            Assert.Equal(0, r.Skipped);
            BankTransaction a = r.Transactions[0];
            Assert.Equal(new DateOnly(2026, 3, 15), a.Date);
            Assert.Equal(-1190.00m, a.Amount);
            Assert.True(a.Outgoing);
            Assert.Equal("DE00100000000000000001", a.Account);
            Assert.Contains("RE-2026-0042", a.Purpose);
            BankTransaction b = r.Transactions[1];
            Assert.Equal("DE98ZZZ09999999999", b.CreditorId);
            Assert.Equal("MR-55", b.Mandate);
            Assert.Equal(3500m, r.Transactions[2].Amount);
            Assert.Equal(5, r.Transactions.Select(t => t.Key).Distinct().Count());
        }

        [Fact]
        public void Parse_SparkassePreambleAndSollHaben_GenericColumns()
        {
            string csv = "Kontoauszug;Giro\r\nZeitraum;01.03.2026 - 31.03.2026\r\n\r\n"
                + "Auftragskonto;Buchungstag;Valutadatum;Beguenstigter/Zahlungspflichtiger;Verwendungszweck;Glaeubiger ID;Mandatsreferenz;Soll;Haben;Waehrung\r\n"
                + "DE11;03.03.26;03.03.26;Versicherung AG;Beitrag 2026 VS-1234;DE12ZZZ00000000001;M-1;123,45;;EUR\r\n"
                + "DE11;04.03.26;04.03.26;Erstattung;Rueckzahlung;;;;10,00;EUR\r\n"
                + "DE11;kaputt;;;;;;;;\r\n";
            BankParseResult r = BankStatement.Parse(Rows(csv), "x");
            Assert.Equal(2, r.Transactions.Count);
            Assert.Equal(1, r.Skipped);
            Assert.Equal(-123.45m, r.Transactions[0].Amount);
            Assert.Equal("Versicherung AG", r.Transactions[0].Counterparty);
            Assert.Equal("DE12ZZZ00000000001", r.Transactions[0].CreditorId);
            Assert.Equal("M-1", r.Transactions[0].Mandate);
            Assert.Equal("DE11", r.Transactions[0].Account);
            Assert.Equal(10m, r.Transactions[1].Amount);
        }

        [Fact]
        public void Parse_NoHeader_Throws_SameRowTwice_TwoKeys()
        {
            Assert.Throws<InvalidDataException>(() => BankStatement.Parse(Rows("a;b;c\r\n1;2;3\r\n"), "x"));
            string twice = "Buchungstag;Betrag;Verwendungszweck\r\n01.03.2026;-5,00;Parken\r\n01.03.2026;-5,00;Parken\r\n";
            BankParseResult r = BankStatement.Parse(Rows(twice), "x");
            Assert.Equal(2, r.Transactions.Select(t => t.Key).Distinct().Count());
            // derselbe Export noch einmal: gleiche Schlüssel
            Assert.Equal(r.Transactions.Select(t => t.Key), BankStatement.Parse(Rows(twice), "x").Transactions.Select(t => t.Key));
        }

        // ---------- Abgleich ----------

        [Fact]
        public void Import_AutoConfirmsSure_ClosesPaymentTask_ProposesOthers_DuplicateImportKnown()
        {
            // sicher: Betrag + Rechnungsnummer → automatisch, Zahlungsaufgabe erledigt
            string maler = SaveDoc("aa01", "rechnung", "Malermeister Schulz", F("belegdatum", "2026-03-01"), F("rechnungsnummer", "RE-2026-0042"),
                F("brutto", "1190.00"), F("faelligAm", "2026-03-20"), F("zahlungsart", "ueberweisung"));
            // sicher über Gläubiger-ID (Lastschrift)
            string sw = SaveDoc("aa02", "versorgerabrechnung", "Stadtwerke Potsdam", F("belegdatum", "2026-03-05"), F("brutto", "85.00"),
                F("glaeubigerId", "DE98ZZZ09999999999"), F("zahlungsart", "lastschrift"));
            // wahrscheinlich: Betrag + Name
            string dach = SaveDoc("aa03", "rechnung", "Dachdecker Krause", F("belegdatum", "2026-03-10"), F("brutto", "640.00"), F("faelligAm", "2026-03-31"));
            // passt nicht (Betrag anders, keine Nummer)
            SaveDoc("aa04", "rechnung", "Sonstwer", F("belegdatum", "2026-03-10"), F("brutto", "999.00"));
            Assert.Contains(_store.Tasks(), t => t.DocSha == maler && t.Rule == "zahlung" && t.State == TaskState.Open);

            PaymentImportResult r = _store.ImportPayments(BankStatement.Parse(Rows(Commerzbank), "Giro"), "umsaetze.csv");
            Assert.Equal(5, r.Added);
            Assert.Equal(2, r.AutoConfirmed);
            Assert.Equal(1, r.Proposed);
            Assert.Contains("2 Zahlungen sicher zugeordnet", r.Text());

            IReadOnlyList<PaymentEntry> p = _store.Payments();
            Assert.Equal(maler, p.Single(e => e.Tx.Amount == -1190m).Confirmed!.Sha);
            Assert.Equal(sw, p.Single(e => e.Tx.Amount == -85m).Confirmed!.Sha);
            PaymentLink prop = p.Single(e => e.Tx.Amount == -640m).Proposals.Single();
            Assert.Equal(dach, prop.Sha);
            Assert.Equal(Certainty.Medium, prop.Certainty);
            Assert.Contains("Name passt", prop.Reason);
            TaskItem task = _store.Tasks().Single(t => t.DocSha == maler && t.Rule == "zahlung");
            Assert.Equal(TaskState.Done, task.State);
            Assert.Contains(task.History, h => h.Text.Contains("Erledigt durch Kontoumsatz"));
            Assert.Equal(new[] { maler, sw }.OrderBy(x => x), _store.PaidShas().OrderBy(x => x));

            // gleiche Datei noch einmal: nichts doppelt
            PaymentImportResult again = _store.ImportPayments(BankStatement.Parse(Rows(Commerzbank), "Giro"), "umsaetze.csv");
            Assert.Equal(0, again.Added);
            Assert.Equal(5, again.Known);
            Assert.Equal(5, _store.Payments().Count);
        }

        [Fact]
        public void Confirm_Reject_Rematch_ReopensTask()
        {
            string dach = SaveDoc("bb01", "rechnung", "Dachdecker Krause", F("belegdatum", "2026-03-10"), F("brutto", "640.00"), F("faelligAm", "2026-03-31"),
                F("zahlungsart", "ueberweisung"));
            _store.ImportPayments(BankStatement.Parse(Rows(Commerzbank), "Giro"), "u.csv");
            long tx = _store.Payments().Single(e => e.Tx.Amount == -640m).Tx.Id;

            Assert.True(_store.ConfirmPayment(tx, dach));
            Assert.Equal(TaskState.Done, _store.Tasks().Single(t => t.DocSha == dach && t.Rule == "zahlung").State);
            Assert.Empty(_store.Payments().SelectMany(e => e.Proposals));

            Assert.True(_store.RejectPayment(tx, dach));
            Assert.Equal(TaskState.Open, _store.Tasks().Single(t => t.DocSha == dach && t.Rule == "zahlung").State);
            Assert.Empty(_store.PaidShas());
            // abgelehnt: kommt beim nächsten Abgleich nicht wieder
            Assert.Equal((0, 0), _store.Rematch());
            Assert.False(_store.RejectPayment(tx, "unbekannt"));
            Assert.False(_store.ConfirmPayment(99999, dach));
        }

        [Fact]
        public void Matcher_AmbiguousSure_NotAutoConfirmed_LowWhenAmountDiffers()
        {
            // zwei Rechnungen mit derselben Kundennummer und demselben Betrag: sicher, aber nicht eindeutig → nur Vorschläge
            DocRecord D(string sha, string amount, string date) => new(sha, "p", "privat", "rechnung", "Telekom", null, "", "person", "j", "ki", DateTime.UtcNow, DateTime.UtcNow,
                [F("belegdatum", date), F("brutto", amount), F("kundennummer", "KD 123456")], [], false);
            var tx = new BankTransaction(1, "k", new DateOnly(2026, 4, 3), -39.99m, "EUR", "Telekom Deutschland GmbH", "Kundennr. KD123456 Rechnung 04/2026", "", "", "x");
            List<PaymentCandidate> found = PaymentMatcher.Match([tx], [D("m1", "39.99", "2026-03-20"), D("m2", "39.99", "2026-03-25")]);
            Assert.Equal(2, found.Count(c => c.Certainty == Certainty.High));
            Assert.Empty(PaymentMatcher.Unique(found));
            // Teilbetrag mit Nummer und Name: unsicher
            found = PaymentMatcher.Match([tx], [D("m3", "50.00", "2026-03-20")]);
            Assert.Equal(Certainty.Low, found.Single().Certainty);
            Assert.Contains("Betrag weicht ab", found.Single().Reason);
            // außerhalb des Zeitfensters: nichts
            Assert.Empty(PaymentMatcher.Match([tx], [D("m4", "39.99", "2025-01-01")]));
            // Gutschrift: nie
            Assert.Empty(PaymentMatcher.Match([tx with { Amount = 39.99m }], [D("m5", "39.99", "2026-03-20")]));
        }

        // ---------- Ansichten und Übersichten ----------

        [Fact]
        public void Views_And_Overview_PaidFromBank()
        {
            string dach = SaveDoc("cc01", "rechnung", "Dachdecker Krause", F("belegdatum", "2026-03-10"), F("brutto", "640.00"));
            string open = SaveDoc("cc02", "rechnung", "Gärtner Lehmann", F("belegdatum", "2026-03-12"), F("brutto", "300.00"), F("rechnungsnummer", "G-9"));
            _store.ImportPayments(BankStatement.Parse(Rows(Commerzbank), "Giro"), "u.csv");
            IReadOnlyList<PaymentEntry> p = _store.Payments();
            IReadOnlyList<DocRecord> docs = _store.All();
            IReadOnlyList<TaskItem> tasks = _store.Tasks();

            (ReportTable prop, IReadOnlyList<PaymentViewRow> rows) = PaymentViews.Build(PaymentView.Proposals, p, docs, tasks);
            Assert.Single(prop.Rows);
            Assert.Equal(dach, rows[0].Sha);
            Assert.Contains("Dachdecker Krause", prop.Rows[0].Cells[4]);
            Assert.Equal("640,00", prop.Rows[0].Cells[5]);

            (ReportTable un, _) = PaymentViews.Build(PaymentView.Unmatched, p, docs, tasks);
            Assert.Equal(3, un.Rows.Count);   // Maler, Stadtwerke, Bäckerei (ohne Beleg)
            (ReportTable all, _) = PaymentViews.Build(PaymentView.All, p, docs, tasks);
            Assert.Equal(5, all.Rows.Count);
            Assert.Contains(all.Notes, n => n.Contains("Summe der Umsätze: 1.580,80"));

            // Rechnung ohne Zahlung, bis der Vorschlag bestätigt ist
            (ReportTable inv, _) = PaymentViews.Build(PaymentView.OpenInvoices, p, docs, tasks);
            Assert.Equal(2, inv.Rows.Count);
            _store.ConfirmPayment(rows[0].TxId, dach);
            p = _store.Payments();
            (inv, IReadOnlyList<PaymentViewRow> invRows) = PaymentViews.Build(PaymentView.OpenInvoices, p, docs, tasks);
            Assert.Equal(open, invRows.Single().Sha);
            (ReportTable conf, _) = PaymentViews.Build(PaymentView.Confirmed, p, docs, tasks);
            Assert.Contains("von Hand bestätigt", conf.Rows.Single().Cells[7]);

            // Übersicht Rechnungen: bezahlt laut Kontoumsatz
            var data = new Overviews.Data(docs, tasks, [], [], [], _store.PaidShas());
            ReportTable list = Overviews.Build(OverviewKind.Invoices, data, null, PayState.Paid);
            ReportRow paidRow = Assert.Single(list.Rows, r => !r.Total);
            Assert.Contains("Dachdecker Krause", paidRow.Cells[1]);
            Assert.Contains("Dachdecker Krause", TableFiles.Csv(conf));
        }

        [Fact]
        public void Store_OldFile_UpgradesTo5_PaymentsEmpty()
        {
            Assert.Empty(_store.Payments());
            Assert.Empty(_store.PaidShas());
            Assert.Equal((0, 0), _store.Rematch());
            SaveDoc("dd01", "rechnung", "X", F("brutto", "1.00"));
            Assert.Empty(_store.Payments());
            Assert.Equal(5, DocStore.SchemaVersion);
        }
    }
}
