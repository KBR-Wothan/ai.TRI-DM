using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Aufgaben und Fristen aus Belegen (Konzept „Daten aus Belegen“, Stufe B): die Regeln (deterministisch, mit Grundlage und „ohne
    /// Gewähr“), die Aufgaben in der Datenbank (kein Doppel beim erneuten Speichern, erledigt bleibt erledigt, Folgebeleg schließt, Übernahme
    /// beim Wechsel der Fassung) und der iCal-Export. Ohne Dateisystem des Betriebssystems (außer der Datenbank im Temp-Ordner).
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class TaskTests : IDisposable
    {
        const string Sha = "aa11";
        const string Sha2 = "bb22";
        readonly string _dir = Path.Combine(Path.GetTempPath(), "aitri-tasks-" + Guid.NewGuid().ToString("N"));

        public TaskTests() => L.Init("de");

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
        }

        static DocField F(string name, string value, Certainty c = Certainty.High, int page = 1, string excerpt = "")
            => new() { Name = name, Value = value, Certainty = c, Page = page, Excerpt = excerpt };

        static DocData D(string type, params DocField[] fields)
        {
            var d = new DocData { Type = type, Client = "privat", Addressee = "Max Mustermann", AddresseeKind = "person" };
            d.Fields.AddRange(fields);
            return d;
        }

        static DocData Invoice(params DocField[] extra)
            => D("rechnung", new[] { F("belegdatum", "2026-11-02"), F("rechnungsnummer", "R-4711"), F("brutto", "119.00"), F("waehrung", "EUR"),
                F("faelligAm", "2026-11-16", page: 2, excerpt: "zahlbar bis 16.11.2026") }.Concat(extra).ToArray());

        // ---------- Regeln ----------

        [Fact]
        public void Rule_InvoiceOpen_PaymentDueWithBasis()
        {
            TaskDraft t = Assert.Single(TaskRules.For(Sha, Invoice(), "Stadtwerke"));
            Assert.Equal("zahlung:" + Sha, t.Key);
            Assert.Equal("zahlung", t.Rule);
            Assert.Equal(new DateOnly(2026, 11, 16), t.Due);
            Assert.Equal(new DateOnly(2026, 11, 9), t.Remind);
            Assert.Contains("Stadtwerke", t.Title);
            Assert.Contains("R-4711", t.Title);
            Assert.Contains("Seite 2", t.Basis);
            Assert.Contains("zahlbar bis 16.11.2026", t.Basis);
            Assert.False(t.Uncertain);
        }

        [Fact]
        public void Rule_InvoicePaidOrDebit_NoTask()
        {
            Assert.Empty(TaskRules.For(Sha, Invoice(F("bezahlt", "ja")), "X"));
            Assert.Empty(TaskRules.For(Sha, Invoice(F("zahlungsart", "lastschrift")), "X"));
            Assert.Empty(TaskRules.For(Sha, D("rechnung", F("brutto", "10.00")), "X"));
        }

        [Fact]
        public void Rule_TransferWithoutDate_TaskWithoutDue()
        {
            TaskDraft t = Assert.Single(TaskRules.For(Sha, D("rechnung", F("brutto", "10.00"), F("zahlungsart", "ueberweisung")), "X"));
            Assert.Null(t.Due);
            Assert.Null(t.Remind);
            Assert.Contains("Zahlungsziel prüfen", t.Title);
        }

        [Fact]
        public void Rule_LowCertaintyOrReview_Uncertain()
        {
            DocData low = Invoice();
            low.Fields.First(f => f.Name == "faelligAm").Certainty = Certainty.Low;
            Assert.True(Assert.Single(TaskRules.For(Sha, low, "X")).Uncertain);
            DocData r = Invoice();
            r.NeedsReview = true;
            Assert.True(Assert.Single(TaskRules.For(Sha, r, "X")).Uncertain);
        }

        [Fact]
        public void Rule_UtilityWithoutBackpay_NoPayment()
        {
            Assert.Empty(TaskRules.For(Sha, D("versorgerabrechnung", F("nachzahlung", "0.00"), F("faelligAm", "2026-12-01")), "X"));
            Assert.Single(TaskRules.For(Sha, D("versorgerabrechnung", F("nachzahlung", "42.10"), F("faelligAm", "2026-12-01")), "X"));
        }

        [Fact]
        public void Rule_FeeNoticeWithRates_RatesAndComputedObjection()
        {
            // 02.11.2026 (Montag) + 4 Tage = 06.11., + 1 Monat = 06.12.2026 (Sonntag) → Montag 07.12.2026
            IReadOnlyList<TaskDraft> l = TaskRules.For(Sha, D("gebuehrenbescheid", F("belegdatum", "2026-11-02"), F("brutto", "300.00"),
                F("raten", "2027-02-15=150.00; 2027-05-15=150.00"), F("gebuehrenart", "Grundsteuer")), "Stadt");
            Assert.Equal(["rate", "rate", "rechtsbehelf"], l.Select(x => x.Rule).ToArray());
            Assert.Equal(new DateOnly(2027, 2, 15), l[0].Due);
            Assert.Equal("rate:" + Sha + ":2027-05-15", l[1].Key);
            TaskDraft o = l[2];
            Assert.Equal(new DateOnly(2026, 12, 7), o.Due);
            Assert.Equal(new DateOnly(2026, 11, 27), o.Remind);
            Assert.True(o.Uncertain);
            Assert.Contains("Ohne Gewähr", o.Basis);
            Assert.Contains("Widerspruch", o.Title);
        }

        [Fact]
        public void Rule_TaxNoticeStatedDeadline_Taken()
        {
            TaskDraft o = Assert.Single(TaskRules.For(Sha, D("steuerbescheid", F("belegdatum", "2026-11-02"), F("widerspruchBis", "2026-12-10", excerpt: "Einspruch binnen")), "Finanzamt"));
            Assert.Equal(new DateOnly(2026, 12, 10), o.Due);
            Assert.False(o.Uncertain);
            Assert.Contains("Einspruch", o.Title);
            Assert.Contains("Ohne Gewähr", o.Basis);
        }

        [Fact]
        public void Rule_Contract_NoticeEndAndRaise()
        {
            IReadOnlyList<TaskDraft> l = TaskRules.For(Sha, D("vertrag", F("belegdatum", "2026-11-02"), F("naechsterKuendigungstermin", "2027-12-31"),
                F("kuendigungsfrist", "3 Monate zum Ende der Laufzeit"), F("beitragserhoehung", "ja"), F("laufzeitBis", "2027-12-31")), "Versicherung");
            Assert.Equal(["kuendigung", "sonderkuendigung", "vertragsende"], l.Select(x => x.Rule).ToArray());
            Assert.Equal(new DateOnly(2027, 9, 30), l[0].Due);
            Assert.Equal(new DateOnly(2027, 8, 31), l[0].Remind);
            Assert.False(l[0].Uncertain);
            Assert.Equal(new DateOnly(2026, 12, 2), l[1].Due);
            Assert.True(l[1].Uncertain);
            Assert.Equal(new DateOnly(2027, 12, 31), l[2].Due);
        }

        [Fact]
        public void Rule_ContractUnreadableNotice_TermAndUncertain()
        {
            TaskDraft t = Assert.Single(TaskRules.For(Sha, D("vertrag", F("naechsterKuendigungstermin", "2027-12-31"), F("kuendigungsfrist", "siehe AGB")), "X"));
            Assert.Equal(new DateOnly(2027, 12, 31), t.Due);
            Assert.True(t.Uncertain);
        }

        [Fact]
        public void Rule_Health_PaymentAndSubmit()
        {
            IReadOnlyList<TaskDraft> l = TaskRules.For(Sha, D("gesundheitsrechnung", F("brutto", "80.00"), F("faelligAm", "2026-12-01")), "Praxis");
            Assert.Equal(["zahlung", "einreichen"], l.Select(x => x.Rule).ToArray());
            Assert.Null(l[1].Due);
        }

        [Theory]
        [InlineData("3 Monate", "2027-09-30")]
        [InlineData("6 Wochen zum Quartalsende", "2027-11-19")]
        [InlineData("30 Tage", "2027-12-01")]
        [InlineData("1 Monat", "2027-11-30")]
        public void Minus_ReadsPeriod(string notice, string expected)
            => Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), TaskRules.Minus(new DateOnly(2027, 12, 31), notice));

        [Theory]
        [InlineData("")]
        [InlineData("drei Monate")]
        [InlineData("0 Tage")]
        public void Minus_Unreadable_Null(string notice) => Assert.Null(TaskRules.Minus(new DateOnly(2027, 12, 31), notice));

        [Fact]
        public void NextWorkday_WeekendToMonday()
        {
            Assert.Equal(new DateOnly(2026, 12, 7), TaskRules.NextWorkday(new DateOnly(2026, 12, 5)));
            Assert.Equal(new DateOnly(2026, 12, 7), TaskRules.NextWorkday(new DateOnly(2026, 12, 6)));
            Assert.Equal(new DateOnly(2026, 12, 8), TaskRules.NextWorkday(new DateOnly(2026, 12, 8)));
        }

        // ---------- Datenbank ----------

        DocStore Store(DateTime? now = null) => new(_dir, () => now ?? new DateTime(2026, 11, 3, 8, 0, 0, DateTimeKind.Utc));

        [Fact]
        public void Store_SaveTwice_OneTaskWithPathAndHistory()
        {
            DocStore s = Store();
            s.Save(Sha, @"C:\Archiv\a.pdf", Invoice(), "Stadtwerke", "Belege");
            s.Save(Sha, @"C:\Archiv\a.pdf", Invoice(), "Stadtwerke", "Belege");
            TaskItem t = Assert.Single(s.Tasks());
            Assert.Equal(TaskState.Open, t.State);
            Assert.Equal("regel", t.Origin);
            Assert.Equal(@"C:\Archiv\a.pdf", t.DocPath);
            Assert.Equal(Sha, t.DocSha);
            Assert.Single(t.History);
        }

        [Fact]
        public void Store_DoneStaysDone()
        {
            DocStore s = Store();
            s.Save(Sha, "a.pdf", Invoice(), "Stadtwerke", "");
            long id = s.Tasks()[0].Id;
            Assert.True(s.SetState(id, TaskState.Done, "überwiesen"));
            Assert.False(s.SetState(id, TaskState.Done));
            s.Save(Sha, "a.pdf", Invoice(F("netto", "100.00")), "Stadtwerke", "");
            TaskItem t = s.Task(id)!;
            Assert.Equal(TaskState.Done, t.State);
            Assert.Contains(t.History, h => h.Text.Contains("überwiesen"));
        }

        [Fact]
        public void Store_ChangedDue_UpdatedWithNote()
        {
            DocStore s = Store();
            s.Save(Sha, "a.pdf", Invoice(), "Stadtwerke", "");
            DocData d = Invoice();
            d.Fields.First(f => f.Name == "faelligAm").Value = "2026-11-30";
            s.Save(Sha, "a.pdf", d, "Stadtwerke", "");
            TaskItem t = Assert.Single(s.Tasks());
            Assert.Equal(new DateOnly(2026, 11, 30), t.Due);
            Assert.Equal(2, t.History.Count);
        }

        [Fact]
        public void Store_RuleNoLongerApplies_Closed()
        {
            DocStore s = Store();
            s.Save(Sha, "a.pdf", Invoice(), "Stadtwerke", "");
            s.Save(Sha, "a.pdf", Invoice(F("bezahlt", "ja")), "Stadtwerke", "");
            TaskItem t = Assert.Single(s.Tasks());
            Assert.Equal(TaskState.Done, t.State);
            Assert.Contains("nicht mehr zu", t.History.Last().Text);
        }

        [Fact]
        public void Store_FollowUpPaid_ClosesOtherDocsPayment()
        {
            DocStore s = Store();
            s.Save(Sha, "a.pdf", Invoice(), "Stadtwerke", "");
            s.Save(Sha2, "b.pdf", D("rechnung", F("rechnungsnummer", "R-4711"), F("bezahlt", "ja")), "Stadtwerke", "");
            TaskItem t = Assert.Single(s.Tasks());
            Assert.Equal(TaskState.Done, t.State);
            Assert.Contains("Folgebeleg", t.History.Last().Text);
        }

        [Fact]
        public void Store_FollowUpOtherSender_Untouched()
        {
            DocStore s = Store();
            s.Save(Sha, "a.pdf", Invoice(), "Stadtwerke", "");
            s.Save(Sha2, "b.pdf", D("rechnung", F("rechnungsnummer", "R-4711"), F("bezahlt", "ja")), "Telekom", "");
            Assert.Equal(TaskState.Open, Assert.Single(s.Tasks()).State);
        }

        [Fact]
        public void Store_Reminder_NoteOnly()
        {
            DocStore s = Store();
            s.Save(Sha, "a.pdf", Invoice(), "Stadtwerke", "");
            s.Save(Sha2, "b.pdf", D("bestellung", F("rechnungsnummer", "R-4711")), "Stadtwerke", "");
            TaskItem t = Assert.Single(s.Tasks());
            Assert.Equal(TaskState.Open, t.State);
            Assert.Contains("Mahnung", t.History.Last().Text);
        }

        [Fact]
        public void Store_SummaryOverdueAndSoon()
        {
            DocStore s = Store();
            s.Save(Sha, "a.pdf", Invoice(), "Stadtwerke", "");               // fällig 16.11., Erinnerung 09.11.
            s.AddTask("Steuer vorbereiten", new DateOnly(2026, 11, 20));     // Erinnerung 13.11.
            s.AddTask("Ohne Datum", null);
            Assert.Equal(new TaskSummary(0, 0), s.Summary(new DateOnly(2026, 11, 3)));
            Assert.Equal(new TaskSummary(0, 1), s.Summary(new DateOnly(2026, 11, 10)));
            Assert.Equal(new TaskSummary(1, 1), s.Summary(new DateOnly(2026, 11, 17)));
            Assert.Equal(new TaskSummary(2, 0), s.Summary(new DateOnly(2026, 11, 21)));
            Assert.Equal("2 Aufgaben überfällig", s.Summary(new DateOnly(2026, 11, 21)).Text());
        }

        [Fact]
        public void Store_HandTask_EditAndOrder()
        {
            DocStore s = Store();
            Assert.Empty(s.Tasks());
            Assert.Throws<ArgumentException>(() => s.AddTask("  ", null));
            long a = s.AddTask("Ohne Datum", null, "Firma");
            long b = s.AddTask("Bald", new DateOnly(2026, 11, 5));
            Assert.Equal([b, a], s.Tasks().Select(t => t.Id).ToArray());
            Assert.Equal("Firma", s.Task(a)!.Client);
            Assert.Equal("hand", s.Task(a)!.Origin);
            Assert.True(s.SetDue(a, new DateOnly(2026, 11, 4)));
            Assert.Equal([a, b], s.Tasks().Select(t => t.Id).ToArray());
            Assert.True(s.AddNote(a, "angerufen"));
            Assert.False(s.AddNote(a, " "));
            Assert.False(s.AddNote(999, "x"));
            Assert.True(s.SetState(a, TaskState.Waiting));
            TaskItem t = s.Task(a)!;
            Assert.Equal(TaskState.Waiting, t.State);
            Assert.Equal(new DateOnly(2026, 10, 28), t.Remind);
            Assert.Equal(4, t.History.Count);
            Assert.True(s.SetState(a, TaskState.Done));
            Assert.Equal([b, a], s.Tasks().Select(x => x.Id).ToArray());   // erledigte zuletzt
            Assert.Null(s.Task(999));
        }

        [Fact]
        public void Store_OldVersion_BackfilledOnce()
        {
            Directory.CreateDirectory(_dir);
            string file = Path.Combine(_dir, DocStore.FileName);
            using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString()))
            {
                c.Open();
                using SqliteCommand cmd = c.CreateCommand();
                cmd.CommandText = @"
CREATE TABLE beleg (id INTEGER PRIMARY KEY, sha TEXT NOT NULL UNIQUE, pfad TEXT NOT NULL, mandant TEXT NOT NULL DEFAULT 'privat', typ TEXT NOT NULL,
  absender TEXT, belegdatum TEXT, adressat TEXT NOT NULL DEFAULT '', adressat_art TEXT NOT NULL DEFAULT 'unbekannt', job TEXT NOT NULL DEFAULT '',
  quelle TEXT NOT NULL DEFAULT 'ki', zu_pruefen INTEGER NOT NULL DEFAULT 0, befunde TEXT NOT NULL DEFAULT '', erfasst_utc TEXT NOT NULL, geaendert_utc TEXT NOT NULL);
CREATE TABLE feld (beleg_id INTEGER NOT NULL REFERENCES beleg(id) ON DELETE CASCADE, name TEXT NOT NULL, wert TEXT NOT NULL, sicherheit TEXT NOT NULL,
  seite INTEGER NOT NULL DEFAULT 0, fundstelle TEXT NOT NULL DEFAULT '', PRIMARY KEY (beleg_id, name));
INSERT INTO beleg (id, sha, pfad, typ, absender, erfasst_utc, geaendert_utc) VALUES (1, 'aa11', 'alt.pdf', 'rechnung', 'Stadtwerke', '2026-01-01T00:00:00.000Z', '2026-01-01T00:00:00.000Z');
INSERT INTO feld VALUES (1, 'brutto', '50.00', 'high', 1, ''), (1, 'faelligAm', '2026-11-16', 'high', 1, 'zahlbar bis');
PRAGMA user_version = 1;";
                cmd.ExecuteNonQuery();
            }
            DocStore s = Store();
            TaskItem t = Assert.Single(s.Tasks());
            Assert.Equal("zahlung", t.Rule);
            Assert.Equal("alt.pdf", t.DocPath);
            Assert.Single(s.Tasks());
            Assert.Single(s.Get("aa11")!.Fields, f => f.Name == "brutto");
        }

        // ---------- Liste ----------

        [Fact]
        public void List_FiltersClientsLines()
        {
            DocStore s = Store();
            s.Save(Sha, "a.pdf", Invoice(), "Stadtwerke", "");                      // fällig 16.11.
            long firm = s.AddTask("Umsatzsteuer", new DateOnly(2026, 11, 10), "Firma");
            long done = s.AddTask("Erledigt", null);
            s.SetState(done, TaskState.Done);
            IReadOnlyList<TaskItem> all = s.Tasks();
            var today = new DateOnly(2026, 11, 12);
            Assert.Equal(2, TaskList.Apply(all, TaskFilter.Open, null, today).Count);
            Assert.Equal(2, TaskList.Apply(all, TaskFilter.Due, null, today).Count);
            Assert.Equal(firm, Assert.Single(TaskList.Apply(all, TaskFilter.Overdue, null, today)).Id);
            Assert.Equal(done, Assert.Single(TaskList.Apply(all, TaskFilter.Done, null, today)).Id);
            Assert.Equal(3, TaskList.Apply(all, TaskFilter.All, null, today).Count);
            Assert.Equal(firm, Assert.Single(TaskList.Apply(all, TaskFilter.All, "firma", today)).Id);
            Assert.Equal(["Firma", "privat"], TaskList.Clients(all).ToArray());
            Assert.StartsWith("‼", TaskList.Line(s.Task(firm)!, today));
            string details = TaskList.Details(all.First(t => t.Origin == "regel"));
            Assert.Contains("Grundlage: Regel Zahlung", details);
            Assert.Contains("Beleg: a.pdf", details);
            Assert.Contains("Verlauf:", details);
        }

        [Theory]
        [InlineData("", true, null)]
        [InlineData("16.11.2026", true, "2026-11-16")]
        [InlineData("1.2.27", true, "2027-02-01")]
        [InlineData("2027-03-04", true, "2027-03-04")]
        [InlineData("24.12.", true, "2026-12-24")]
        [InlineData("morgen", false, null)]
        [InlineData("31.02.2026", false, null)]
        public void List_ParseDate(string text, bool ok, string? expected)
        {
            Assert.Equal(ok, TaskList.TryParseDate(text, new DateOnly(2026, 11, 3), out DateOnly? d));
            Assert.Equal(expected, d?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        }

        // ---------- iCal ----------

        [Fact]
        public void Ics_OpenDatedOnly_EscapedAlarmFolded()
        {
            DocStore s = Store();
            s.Save(Sha, @"C:\Archiv\a.pdf", Invoice(), "Stadtwerke; Netz, Wärme", "");
            long done = s.AddTask("Erledigt", new DateOnly(2026, 11, 20));
            s.SetState(done, TaskState.Done);
            s.AddTask("Ohne Datum", null);
            string ics = TaskCalendar.Ics(s.Tasks(), new DateTime(2026, 11, 3, 8, 0, 0, DateTimeKind.Utc));
            Assert.StartsWith("BEGIN:VCALENDAR\r\n", ics);
            Assert.EndsWith("END:VCALENDAR\r\n", ics);
            Assert.Equal(1, ics.Split("BEGIN:VEVENT").Length - 1);
            Assert.Contains("DTSTART;VALUE=DATE:20261116\r\n", ics);
            Assert.Contains("DTEND;VALUE=DATE:20261117\r\n", ics);
            Assert.Contains("TRIGGER:-P7D\r\n", ics);
            Assert.Contains("DTSTAMP:20261103T080000Z\r\n", ics);
            string unfolded = ics.Replace("\r\n ", "");
            Assert.Contains(@"Stadtwerke\; Netz\, Wärme", unfolded);
            Assert.Contains(@"C:\\Archiv\\a.pdf", unfolded);
            Assert.All(ics.Split("\r\n"), l => Assert.True(System.Text.Encoding.UTF8.GetByteCount(l) <= 75, l));
            Assert.DoesNotContain("Erledigt", unfolded);
        }
    }
}
