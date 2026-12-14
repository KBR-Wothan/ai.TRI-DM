using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using Aitri.Reports;
using Aitri.Tasks;
using Aitri.Testing;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Controls;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Das Aufgabenfenster (Konzept „Daten aus Belegen“, Stufe B) durch das echte Hauptfenster: Liste aus der Datenbank der Belegdaten im
    /// Einstellungsort, Einzelheiten mit Grundlage, F3 öffnet den Beleg im Betrachter, Erledigt mit Notiz, neue Aufgabe von Hand, Filter –
    /// mit Ersatz-Plattform (Programme nur aufgezeichnet). Texte auf Deutsch.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class TasksWindowTests : IDisposable
    {
        readonly TestEnv _env = new();

        public TasksWindowTests() => L.Init("de");

        public void Dispose()
        {
            L.Init(L.Detect());
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            _env.Dispose();
        }

        static DocField F(string name, string value) => new() { Name = name, Value = value, Certainty = Certainty.High, Page = 1, Excerpt = "zahlbar bis" };

        (MainWindow, string) Open(FakePlatform platform, string viewer)
        {
            var s = new AppSettings { Language = "de" };
            s.Tools.Viewers.Add(new ToolRule { Extensions = "pdf", Program = viewer, Arguments = "/ansicht %1" });
            _env.Store.Save(SettingsStore.SettingsFile, s);
            AppRuntime rt = _env.Start(platform, kiProviders: (_, _) => throw new InvalidOperationException("dieser Test sendet nie"));
            MainWindow w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Until(() => w.StartJobs is { IsCompleted: true });
            return (w, rt.Services.Jobs!.SettingsDir);
        }

        static void Click(Button b)
        {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => true);
        }

        [AvaloniaFact]
        public void Tasks_ListDetailsViewDoneAndNew()
        {
            string viewer = Path.Combine(_env.Root, "Betrachter", "pdfansicht.exe");
            var platform = new FakePlatform();
            var (w, settingsDir) = Open(platform, viewer);
            string pdf = Path.Combine(_env.Root, "Archiv", "Stadtwerke Musterstadt - Rechnung - 261102.pdf");
            var store = new DocStore(settingsDir);
            var d = new DocData { Type = "rechnung", Client = "privat" };
            d.Fields.AddRange([F("rechnungsnummer", "R-4711"), F("brutto", "119.00"), F("faelligAm", DateTime.Today.AddDays(3).ToString("yyyy-MM-dd"))]);
            store.Save("aa11", pdf, d, "Stadtwerke Musterstadt", "Belege");

            _ = w.NewContext().Ui.OpenTasksAsync();
            TasksWindow? tw = null;
            Pump.Until(() => (tw = w.TasksWindow) is { Idle: true });
            TaskItem t = Assert.Single(tw!.Shown);
            Assert.Equal("zahlung", t.Rule);
            Assert.Contains("Grundlage: Regel Zahlung", tw.DetailsText);
            Assert.Contains(pdf, tw.DetailsText);

            tw.KeyPress(Key.F3, RawInputModifiers.None, PhysicalKey.F3, null);
            tw.KeyRelease(Key.F3, RawInputModifiers.None, PhysicalKey.F3, null);
            Pump.Until(() => platform.OpenWithCalls.Count == 1);
            Assert.Equal(pdf, platform.OpenWithCalls.Single().Path);

            tw.NoteBox.Text = "überwiesen";
            Click(tw.DoneButton);
            Pump.Until(() => tw.Idle && tw.Shown.Count == 0);
            Assert.Equal(TaskState.Done, store.Task(t.Id)!.State);
            Assert.Contains(store.Task(t.Id)!.History, h => h.Text.Contains("überwiesen"));

            tw.TitleBox.Text = "Steuererklärung abgeben";
            tw.DateBox.Text = "31.07.2027";
            Click(tw.AddButton);
            Pump.Until(() => tw.Idle && tw.Shown.Count == 1);
            Assert.Equal(new DateOnly(2027, 7, 31), tw.Shown[0].Due);
            Assert.Equal("hand", tw.Shown[0].Origin);

            tw.SetFilter(TaskFilter.All);
            Pump.Until(() => tw.Shown.Count == 2);

            tw.Close();
            w.Close();
        }

        /// <summary>
        /// Stand 5: eine Rechnung ohne „bezahlt“ im Beleg, aber mit bestätigtem Kontoumsatz (Stufe F) steht im Übersichtsfenster auf „bezahlt“ –
        /// wie im Kern (<c>Overviews.Data.Paid</c>), damit eigene Übersichten die gleichen Zahlen zeigen wie das Original.
        /// </summary>
        [AvaloniaFact]
        public void Overview_ConfirmedPayment_InvoiceShownPaid()
        {
            var platform = new FakePlatform();
            var (w, settingsDir) = Open(platform, Path.Combine(_env.Root, "Betrachter", "pdfansicht.exe"));
            var store = new DocStore(settingsDir);
            var bill = new DocData { Type = "rechnung", Client = "privat" };
            bill.Fields.AddRange([F("belegdatum", "2026-03-10"), F("brutto", "640.00"), F("faelligAm", "2026-03-31"), F("zahlungsart", "ueberweisung")]);
            store.Save("ee01", Path.Combine(_env.Root, "Archiv", "Dach.pdf"), bill, "Dachdecker Krause", "Belege");
            string csv = Path.Combine(_env.Root, "umsaetze.csv");
            File.WriteAllText(csv, "Buchungstag;Wertstellung;Umsatzart;Buchungstext;Betrag;Währung;IBAN Kontoinhaber\r\n"
                + "25.03.2026;25.03.2026;Überweisung;Dachdecker Krause Danke;-640,00;EUR;DE01\r\n", System.Text.Encoding.UTF8);
            store.ImportPayments(BankStatement.Read(csv), "umsaetze.csv");
            Assert.DoesNotContain("ee01", store.PaidShas());
            Assert.True(store.ConfirmPayment(store.Payments().Single().Tx.Id, "ee01"));
            Assert.Contains("ee01", store.PaidShas());

            _ = w.NewContext().Ui.OpenOverviewsAsync();
            OverviewWindow? ow = null;
            Pump.Until(() => (ow = w.OverviewWindow) is { Idle: true });
            Assert.Equal("Dachdecker Krause", ow!.Table!.Rows[0].Cells[1]);
            Assert.Equal("bezahlt", ow.Table.Rows[0].Cells[8]);

            ow.Close();
            w.Close();
        }

        /// <summary>Übersichten (Stufe C): Rechnungen aus der Datenbank, Langzeitvergleich, CSV-Export und Einlesen der Zählerliste.</summary>
        [AvaloniaFact]
        public void Overviews_InvoicesExportImport()
        {
            var platform = new FakePlatform();
            var (w, settingsDir) = Open(platform, Path.Combine(_env.Root, "Betrachter", "pdfansicht.exe"));
            var store = new DocStore(settingsDir);
            var d = new DocData { Type = "rechnung", Client = "privat" };
            d.Fields.AddRange([F("belegdatum", "2025-03-01"), F("brutto", "119.00"), F("bezahlt", "ja")]);
            store.Save("aa11", Path.Combine(_env.Root, "Archiv", "a.pdf"), d, "Stadtwerke Musterstadt", "Belege");

            _ = w.NewContext().Ui.OpenOverviewsAsync();
            OverviewWindow? ow = null;
            Pump.Until(() => (ow = w.OverviewWindow) is { Idle: true });
            Assert.Equal("Stadtwerke Musterstadt", ow!.Table!.Rows[0].Cells[1]);
            Assert.Equal("bezahlt", ow.Table.Rows[0].Cells[8]);

            ow.SetKind(OverviewKind.InvoicesBySender);
            Pump.Until(() => ow.Table!.Columns.Any(c => c.Name == "2025"));

            string csv = Path.Combine(_env.Root, "export.csv");
            string list = Path.Combine(_env.Root, "Zähler.csv");
            File.WriteAllText(list, "Zählernummer;Objekt;Ablesedatum;Zählerstand\r\nW 77;Haus A;31.12.2024;150\r\n", new System.Text.UTF8Encoding(true));
            ow.PickFile = save => System.Threading.Tasks.Task.FromResult<string?>(save ? csv : list);
            Click(FindButton(ow, "CSV exportieren"));
            Pump.Until(() => File.Exists(csv) && ow.Status.Length > 0);
            Assert.StartsWith("Absender;2025;Summe", File.ReadAllText(csv).TrimStart('\uFEFF'));

            Click(FindButton(ow, "Zählerliste einlesen"));
            Pump.Until(() => ow.Idle && ow.Status.Contains("1 Zähler"));
            Assert.Equal("W77", ow.Table!.Rows[0].Cells[0]);
            Assert.Single(store.Readings());

            ow.Close();
            w.Close();
        }

        /// <summary>Bestandsauswertung (Stufe D): Prüfliste aus der Datenbank, Sammelübernahme der sicheren, Verwerfen, Dubletten als CSV.</summary>
        [AvaloniaFact]
        public void Bestand_ProposalsTakeRejectExport()
        {
            var platform = new FakePlatform();
            var (w, settingsDir) = Open(platform, Path.Combine(_env.Root, "Betrachter", "pdfansicht.exe"));
            string archive = Directory.CreateDirectory(Path.Combine(_env.Root, "Archiv")).FullName;
            new JobStore(settingsDir).Save(new InboxJob { Name = "Belege", InputDir = Directory.CreateDirectory(Path.Combine(_env.Root, "Eingang")).FullName, ArchiveRoot = archive }, null);
            var store = new DocStore(settingsDir);
            string a = Path.Combine(archive, "Strom 2024.pdf"), b = Path.Combine(archive, "Maler.pdf");
            store.BestandMerge([
                new BestandFound("aa11", a, [Path.Combine(archive, "Kopie", "Strom 2024.pdf")], 10, 500, 1, false),
                new BestandFound("bb22", b, [], 10, 500, 1, false),
                new BestandFound("cc33", Path.Combine(archive, "Scan.pdf"), [], 10, 0, 1, true),
            ]);
            var safe = new DocData { Type = "rechnung" };
            safe.Fields.AddRange([F("belegdatum", "2025-03-01"), F("brutto", "119.00")]);
            store.BestandResult("aa11", BestandState.Proposed, "", "Stadtwerke", safe, true, 0.01m);
            store.BestandResult("bb22", BestandState.Proposed, "prüfen", "Maler", safe.Copy(), false, 0.01m);

            _ = w.NewContext().Ui.OpenBestandAsync();
            BestandWindow? bw = null;
            Pump.Until(() => (bw = w.BestandWindow) is { Idle: true } && bw.Shown.Count == 2);
            Assert.Contains("3 Dokumente im Bestand", bw!.Status);

            Click(FindButton(bw, "Alle sicheren übernehmen"));
            Pump.Until(() => bw.Idle && bw.Shown.Count == 1);
            Assert.Equal(DocStore.BestandSource, store.Get("aa11")!.Source);
            Assert.Equal(2, store.Locations("aa11").Count);

            Click(FindButton(bw, "Verwerfen"));
            Pump.Until(() => bw.Idle && bw.Shown.Count == 0);
            Assert.Equal(BestandState.Rejected, store.BestandGet("bb22")!.State);

            string csv = Path.Combine(_env.Root, "dubletten.csv");
            bw.PickFile = () => System.Threading.Tasks.Task.FromResult<string?>(csv);
            Click(FindButton(bw, "Dubletten als CSV"));
            Pump.Until(() => File.Exists(csv) && bw.Status.StartsWith("Exportiert"));
            Assert.Contains("Kopie", File.ReadAllText(csv));

            bw.SetView(BestandWindow.View.NoText);
            Pump.Until(() => bw.Shown.Count == 1);
            bw.Close();
            w.Close();
        }

        [AvaloniaFact]
        public void Payments_ImportConfirmRejectExport()
        {
            var platform = new FakePlatform();
            var (w, settingsDir) = Open(platform, Path.Combine(_env.Root, "Betrachter", "pdfansicht.exe"));
            new JobStore(settingsDir).Save(new InboxJob { Name = "Belege", InputDir = Directory.CreateDirectory(Path.Combine(_env.Root, "Eingang")).FullName,
                ArchiveRoot = Directory.CreateDirectory(Path.Combine(_env.Root, "Archiv")).FullName }, null);
            var store = new DocStore(settingsDir);
            var bill = new DocData { Type = "rechnung" };
            bill.Fields.AddRange([F("belegdatum", "2026-03-10"), F("brutto", "640.00"), F("faelligAm", "2026-03-31"), F("zahlungsart", "ueberweisung")]);
            store.Save("ee01", Path.Combine(_env.Root, "Archiv", "Dach.pdf"), bill, "Dachdecker Krause", "Belege");
            string csv = Path.Combine(_env.Root, "umsaetze.csv");
            File.WriteAllText(csv, "Buchungstag;Wertstellung;Umsatzart;Buchungstext;Betrag;Währung;IBAN Kontoinhaber\r\n"
                + "25.03.2026;25.03.2026;Überweisung;Dachdecker Krause Danke;-640,00;EUR;DE01\r\n"
                + "26.03.2026;26.03.2026;Kartenzahlung;Bäckerei;-4,20;EUR;DE01\r\n", System.Text.Encoding.UTF8);

            _ = w.NewContext().Ui.OpenPaymentsAsync();
            PaymentsWindow? pw = null;
            Pump.Until(() => (pw = w.PaymentsWindow) is { Idle: true });
            Assert.StartsWith("Noch keine Umsätze", pw!.Status);

            pw.PickImport = () => System.Threading.Tasks.Task.FromResult<System.Collections.Generic.IReadOnlyList<string>>([csv]);
            Click(FindButton(pw, "Umsätze einlesen"));
            Pump.Until(() => pw.Idle && pw.Rows.Count == 1 && pw.Status.Contains("umsaetze.csv"));
            Assert.Contains("1 Vorschläge zu prüfen", pw.Status);

            Click(FindButton(pw, "Bestätigen"));
            Pump.Until(() => pw.Idle && pw.Rows.Count == 0);
            Assert.Contains("ee01", store.PaidShas());
            Assert.Equal(TaskState.Done, store.Tasks().Single(t => t.DocSha == "ee01" && t.Rule == "zahlung").State);

            pw.SetView(PaymentView.Confirmed);
            Pump.Until(() => pw.Rows.Count == 1);
            Click(FindButton(pw, "Ablehnen"));
            Pump.Until(() => pw.Idle && pw.Rows.Count == 0);
            Assert.Empty(store.PaidShas());

            pw.SetView(PaymentView.Unmatched);
            Pump.Until(() => pw.Rows.Count == 2);
            string export = Path.Combine(_env.Root, "ohne-beleg.csv");
            pw.PickExport = () => System.Threading.Tasks.Task.FromResult<string?>(export);
            Click(FindButton(pw, "Als CSV"));
            Pump.Until(() => File.Exists(export) && pw.Status.StartsWith("Exportiert"));
            Assert.Contains("Bäckerei", File.ReadAllText(export));
            pw.Close();
            w.Close();
        }

        static Button FindButton(Window w, string text)
            => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(w).OfType<Button>()
                .First(b => (b.Content as string ?? "").Replace("_", "").StartsWith(text, StringComparison.Ordinal));
    }
}
