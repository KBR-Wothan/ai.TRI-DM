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

        static Button FindButton(Window w, string text)
            => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(w).OfType<Button>()
                .First(b => (b.Content as string ?? "").Replace("_", "").StartsWith(text, StringComparison.Ordinal));
    }
}
