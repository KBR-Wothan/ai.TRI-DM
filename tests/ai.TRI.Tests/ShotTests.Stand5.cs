using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Aitri.Dialogs;
using Aitri.Reports;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Bildschirmfotos aus Stand 5 (hell/dunkel, deutsch/englisch): zip-Tab, Packen, Entpacken, Ergebnis der Prüfsummen, eine eigene Übersicht im
    /// Übersichtsfenster und ihr Formular, das Planfenster des Infobereichs, die Einstellungen „KI-Programme (MCP)“ und der MCP-Verlauf. Neutrale
    /// Beispielordner unter „D:\“ (<see cref="MappedPlatform"/>), Belegdaten und Verlauf in der Testumgebung; ausgeführt, gepackt, entpackt,
    /// gesendet oder gelöscht wird nichts, und kein KI-Programm ist beteiligt.
    /// </summary>
    public partial class ShotTests
    {
        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_ZipPackUnpack()
        {
            Variants("zip-tab", 20_000, (lang, theme, file) => RenderStage5(lang, theme, file, Stage5.ZipTab));
            Variants("pack-dialog", 20_000, (lang, theme, file) => RenderStage5(lang, theme, file, Stage5.Pack));
            Variants("unpack-dialog", 20_000, (lang, theme, file) => RenderStage5(lang, theme, file, Stage5.Unpack));
        }

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_ChecksumResult() => Variants("checksum-result", 20_000, (lang, theme, file) => RenderStage5(lang, theme, file, Stage5.Checksum));

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_CustomOverview()
        {
            Variants("overview-custom", 20_000, (lang, theme, file) => RenderCustomOverview(lang, theme, file, editor: false));
            Variants("overview-editor", 20_000, (lang, theme, file) => RenderCustomOverview(lang, theme, file, editor: true));
        }

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_PlanWindow() => Variants("plan-window", 20_000, RenderPlanWindow);

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_McpSettingsAndHistory()
        {
            Variants("mcp-settings", 20_000, (lang, theme, file) => RenderMcp(lang, theme, file, history: false));
            Variants("mcp-history", 20_000, (lang, theme, file) => RenderMcp(lang, theme, file, history: true));
        }

        enum Stage5 { ZipTab, Pack, Unpack, Checksum }

        /// <summary>Die Beispieldaten von Stand 5 in einer Sprache (Ordner, Archiv, Dateien darin, Belege, Übersicht, Freigaben).</summary>
        sealed record Stage5Sample(string Label, string Folder, string Target, string Zip, string[] ZipEntries, string Invoices, string[] InvoiceFiles,
            string Contracts, string Sums, string Missing, string Client, string OtherClient, string Overview, string OverviewText, string Share,
            string OtherShare)
        {
            public static readonly Stage5Sample German = new("Daten", "Archiv", "Ablage", "Archiv.zip",
                ["Notizen.txt", "Rechnungen/R-1041.pdf", "Rechnungen/R-1043.pdf", "Rechnungen/R-1050.pdf", "Verträge/Mietvertrag Musterstraße 5.pdf",
                    "Verträge/Stromvertrag 2026.docx", "Versicherung/Hausrat Police 2026.pdf", "Fotos/Haus.jpg"],
                "Rechnungen", ["R-1041.pdf", "R-1043.pdf", "R-1044.pdf"], "Verträge", "Rechnungen.sha256", "R-1050.pdf", "privat", "Beispiel GmbH",
                "Handwerker je Objekt", "Reparaturen je Objekt und Absender", "Archiv", "Belege");

            public static readonly Stage5Sample English = new("Data", "Archive", "Filed", "Archive.zip",
                ["Notes.txt", "Invoices/INV-1041.pdf", "Invoices/INV-1043.pdf", "Invoices/INV-1050.pdf", "Contracts/Tenancy 5 Example Street.pdf",
                    "Contracts/Electricity contract 2026.docx", "Insurance/Home contents policy 2026.pdf", "Photos/House.jpg"],
                "Invoices", ["INV-1041.pdf", "INV-1043.pdf", "INV-1044.pdf"], "Contracts", "Invoices.sha256", "INV-1050.pdf", "Private", "Example Ltd",
                "Repairs by property", "Repairs by property and sender", "Archive", "Receipts");
        }

        /// <summary>
        /// Ordner „D:\{Folder}“ mit dem Archiv (zip mit Unterordnern), den Ordnern <see cref="Stage5Sample.Invoices"/> und
        /// <see cref="Stage5Sample.Contracts"/> und einer Prüfsummendatei (eine Datei in Ordnung, eine abweichend, eine fehlt); daneben das leere
        /// Ziel „D:\{Target}“.
        /// </summary>
        static void CreateStage5(string data, Stage5Sample x)
        {
            string dir = Path.Combine(data, x.Folder);
            Directory.CreateDirectory(Path.Combine(data, x.Target));
            string invoices = Directory.CreateDirectory(Path.Combine(dir, x.Invoices)).FullName;
            foreach (string f in x.InvoiceFiles) File.WriteAllBytes(Path.Combine(invoices, f), ArchiveSample.Content(x.Invoices + "\\" + f));
            string contracts = Directory.CreateDirectory(Path.Combine(dir, x.Contracts)).FullName;
            foreach (string e in x.ZipEntries.Where(e => e.StartsWith(x.Contracts + "/", StringComparison.Ordinal)))
                File.WriteAllBytes(Path.Combine(contracts, e[(x.Contracts.Length + 1)..]), ArchiveSample.Content(e));

            using (var za = ZipFile.Open(Path.Combine(dir, x.Zip), ZipArchiveMode.Create))
            {
                foreach (string e in x.ZipEntries)
                {
                    ZipArchiveEntry entry = za.CreateEntry(e, CompressionLevel.Optimal);
                    entry.LastWriteTime = ShotStamp.AddDays(-3 * e.Length);
                    using Stream s = entry.Open();
                    s.Write(ArchiveSample.Content(e));
                }
            }

            static string Hex(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
            var sums = new StringBuilder();
            sums.Append(Hex(ArchiveSample.Content(x.Invoices + "\\" + x.InvoiceFiles[0]))).Append("  ").Append(x.InvoiceFiles[0]).Append('\n');
            sums.Append(Hex(ArchiveSample.Content("anders"))).Append("  ").Append(x.InvoiceFiles[1]).Append('\n');
            sums.Append(Hex(ArchiveSample.Content(x.Invoices + "\\" + x.InvoiceFiles[2]))).Append("  ").Append(x.InvoiceFiles[2]).Append('\n');
            sums.Append(Hex(ArchiveSample.Content(x.Missing))).Append("  ").Append(x.Missing).Append('\n');
            File.WriteAllText(Path.Combine(invoices, x.Sums), sums.ToString(), new UTF8Encoding(false));

            foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                File.SetLastWriteTime(f, ShotStamp.AddDays(-f.Length % 40));
                File.SetCreationTime(f, ShotStamp.AddDays(-f.Length % 40));
            }
            FixFolderTimes(dir);
        }

        /// <summary>
        /// Hauptfenster mit dem Archivordner links und dem leeren Ziel rechts. Dann: das zip geöffnet (Enter); Packen (zwei Ordner markiert,
        /// Alt+F5); Entpacken (Cursor auf dem zip, Alt+F9); das Ergebnis von „Prüfsummen prüfen“ (ein Auftrag, der nur liest). Die Dialoge werden
        /// mit Esc geschlossen – gepackt oder entpackt wird nichts.
        /// </summary>
        [SupportedOSPlatform("windows")]
        static void RenderStage5(string lang, ThemeMode theme, string? file, Stage5 kind)
        {
            using var env = new TestEnv();
            Stage5Sample x = lang == "de" ? Stage5Sample.German : Stage5Sample.English;
            CreateStage5(env.Data, x);
            var platform = new MappedPlatform(@"D:\", env.Data, x.Label);
            var (w, rt) = StartMain(env, platform, lang, theme, @"D:\" + x.Folder, @"D:\" + x.Target);
            PanelTab tab = rt.Ws.Left.Active;

            switch (kind)
            {
                case Stage5.ZipTab:
                    Assert.True(tab.View.TrySelect(x.Zip), x.Zip);
                    Press(w, Key.Enter, PhysicalKey.Enter);
                    Pump.Until(() => (tab = rt.Ws.Left.Active).List is ZipSource && tab.State == LoadState.Idle && tab.View.Visible.Count > 3);
                    Assert.True(tab.View.TrySelect(x.Invoices), x.Invoices);
                    Press(w, Key.Enter, PhysicalKey.Enter);
                    Pump.Until(() => (tab = rt.Ws.Left.Active).State == LoadState.Idle && tab.View.Visible.Any(i => i.Entry.Name == x.InvoiceFiles[0]));
                    Press(w, Key.Down, PhysicalKey.ArrowDown);
                    break;
                case Stage5.Pack:
                    Mark(w, rt, x.Contracts, x.Invoices);
                    Press(w, Key.F5, PhysicalKey.F5, RawInputModifiers.Alt);
                    { var d = WaitForOverlay<PackDialog>(w); Pump.Until(() => d.AcceptsInput && d.TargetBox.IsFocused); }
                    break;
                case Stage5.Unpack:
                    Assert.True(tab.View.TrySelect(x.Zip), x.Zip);
                    Press(w, Key.F9, PhysicalKey.F9, RawInputModifiers.Alt);
                    { var d = WaitForOverlay<UnpackDialog>(w); Pump.Until(() => d.AcceptsInput && d.TargetBox.IsFocused); }
                    break;
                case Stage5.Checksum:
                    Assert.True(tab.View.TrySelect(x.Invoices), x.Invoices);
                    Press(w, Key.Enter, PhysicalKey.Enter);
                    Pump.Until(() => (tab = rt.Ws.Left.Active).State == LoadState.Idle && tab.View.TrySelect(x.Sums));
                    w.Execute("checksum.verify");
                    {
                        var r = WaitForOverlay<ChecksumResultWindow>(w);
                        Pump.Until(() => r.ShownLines.Count == 4);
                    }
                    break;
            }
            Shoot(w, lang, file);
            if (Overlays(w).Current != null) { Press(w, Key.Escape, PhysicalKey.Escape); Pump.Until(() => Overlays(w).Current == null); }
            w.Close();
        }

        static DocField Field(string name, string value) => new() { Name = name, Value = value, Certainty = Certainty.High, Page = 1, Excerpt = value };

        /// <summary>Belegdaten im Einstellungsort: sechs Rechnungen zweier Mandanten, zwei Objekte, Reparaturen und wiederkehrende Kosten, 2025 und 2026.</summary>
        static void SeedDocs(string settingsDir, Stage5Sample x)
        {
            bool de = x == Stage5Sample.German;
            string street = de ? "Musterstraße 5" : "5 Example Street", garden = de ? "Gartenweg 2" : "2 Garden Lane";
            var docs = new DocStore(settingsDir);
            (string Sender, string Client, string Object, string Category, string Date, string Amount)[] rows =
            [
                (de ? "Malerbetrieb Beispiel" : "Example Painters", x.Client, street, "reparatur", "2025-03-14", "1240.00"),
                (de ? "Elektro Beispiel" : "Example Electrics", x.Client, street, "reparatur", "2025-09-02", "386.50"),
                (de ? "Elektro Beispiel" : "Example Electrics", x.Client, street, "reparatur", "2026-02-11", "149.90"),
                (de ? "Dachdecker Muster" : "Sample Roofing", x.OtherClient, garden, "reparatur", "2026-05-20", "2875.00"),
                (de ? "Malerbetrieb Beispiel" : "Example Painters", x.OtherClient, garden, "reparatur", "2026-06-03", "960.00"),
                (de ? "Stadtwerke Musterstadt" : "Example City Utilities", x.Client, street, "wiederkehrend", "2026-01-15", "84.00"),
            ];
            int n = 0;
            foreach (var r in rows)
            {
                var d = new DocData { Type = "rechnung", Client = r.Client };
                d.Fields.AddRange([Field("belegdatum", r.Date), Field("brutto", r.Amount), Field("objekt", r.Object), Field("kategorie", r.Category),
                    Field("rechnungsnummer", "R-" + (1041 + n))]);
                docs.Save("shot" + n.ToString("00"), @"D:\" + x.Folder + @"\" + x.Invoices + @"\R-" + (1041 + n) + ".pdf", d, r.Sender, x.Folder);
                n++;
            }
        }

        static OverviewDef ShotOverview(Stage5Sample x) => new()
        {
            Name = x.Overview,
            Description = x.OverviewText,
            Types = ["rechnung"],
            Filters = [new OverviewCondition { Field = "kategorie", Op = FilterOp.Eq, Values = ["reparatur"] }],
            Layout = OverviewLayout.Grouped,
            GroupBy = [OverviewFields.Objekt, OverviewFields.Absender],
            Measures = [new OverviewMeasure { Fn = MeasureFn.Count }, new OverviewMeasure { Fn = MeasureFn.Sum, Field = OverviewFields.Betrag }],
        };

        /// <summary>
        /// Das Übersichtsfenster mit der eigenen Übersicht „Handwerker je Objekt“ (gruppiert nach Objekt und Absender, Anzahl und Summe) bzw. –
        /// mit <paramref name="editor"/> – ihr Formular (F4) mit allen Bausteinen und der Vorschau; gespeichert wird nichts.
        /// </summary>
        [SupportedOSPlatform("windows")]
        static void RenderCustomOverview(string lang, ThemeMode theme, string? file, bool editor)
        {
            using var env = new TestEnv();
            Stage5Sample x = lang == "de" ? Stage5Sample.German : Stage5Sample.English;
            CreateStage5(env.Data, x);
            var platform = new MappedPlatform(@"D:\", env.Data, x.Label);
            var (w, rt) = StartMain(env, platform, lang, theme, @"D:\" + x.Folder, @"D:\" + x.Target);
            Pump.Until(() => w.StartJobs is { IsCompleted: true });
            string settingsDir = rt.Services.Jobs?.SettingsDir ?? throw new InvalidOperationException("Jobs");
            SeedDocs(settingsDir, x);
            new OverviewStore(settingsDir, null).Save(ShotOverview(x), null, OverviewEditorWindow.Origin, null);

            _ = w.NewContext().Ui.OpenOverviewsAsync();
            OverviewWindow? ow = null;
            Pump.Until(() => (ow = w.OverviewWindow) is { Idle: true });
            ow!.Width = 1100;
            ow.Height = 640;
            ow.SelectCustom(x.Overview);
            Pump.Until(() => ow.Idle && ow.CurrentCustomName == x.Overview && ow.Table?.Rows.Count > 0);
            if (editor)
            {
                Press(ow, Key.F4, PhysicalKey.F4);
                OverviewEditorWindow? ed = null;
                Pump.Until(() => (ed = ow.Editor) is { Idle: true } && ed.PreviewTable?.Rows.Count > 0);
                Shoot(ed!, lang, file);
                ed!.Close();
                Pump.Until(() => !ed.IsVisible);
            }
            else Shoot(ow, lang, file);
            ow.Close();
            w.Close();
        }

        /// <summary>
        /// Das Planfenster des Infobereichs mit zwei wartenden Plänen; gezeigt der von Claude Desktop (Ordner anlegen, verschieben, umbenennen, in
        /// den Papierkorb), die letzte Aktion abgewählt. Weder ausgeführt noch abgelehnt (Esc: der Plan wartet weiter).
        /// </summary>
        [SupportedOSPlatform("windows")]
        static void RenderPlanWindow(string lang, ThemeMode theme, string? file)
        {
            using var e = new PlanWinEnv();
            L.Init(lang);
            App.ApplyTheme(theme);
            bool de = lang == "de";
            e.Settings.Shares[0].Name = de ? "Archiv" : "Archive";
            e.Settings.Shares[1].Name = de ? "Ablage" : "Filed";
            e.Platform.CanRecycleResult = true;
            string root = e.Settings.Shares[0].Name, other = e.Settings.Shares[1].Name;
            string[] scans = ["Scan_0412.pdf", "Scan_0413.pdf", "Scan_0414.pdf", de ? "Scan_0412 - Kopie.pdf" : "Scan_0412 - Copy.pdf"];
            foreach (string s in scans) File.WriteAllText(Path.Combine(e.Archiv, s), s);
            string invoices = de ? "Rechnungen" : "Invoices", insurance = de ? "Versicherung" : "Insurance";
            Directory.CreateDirectory(Path.Combine(e.Archiv, invoices));
            Directory.CreateDirectory(Path.Combine(e.Archiv, insurance));

            Plan plan = e.Propose("Claude Desktop",
                PlanWinEnv.File(FilePlanKind.Mkdir, ("path", root + (de ? "/Steuer 2025" : "/Tax 2025"))),
                PlanWinEnv.File(FilePlanKind.Move, ("from", root + "/" + scans[0]), ("to", root + "/" + invoices + (de ? "/R-1043 Elektro Beispiel.pdf" : "/INV-1043 Example Electrics.pdf"))),
                PlanWinEnv.File(FilePlanKind.Move, ("from", root + "/" + scans[1]), ("to", root + "/" + insurance + (de ? "/Hausrat Police 2026.pdf" : "/Home contents policy 2026.pdf"))),
                PlanWinEnv.File(FilePlanKind.RenameOp, ("from", root + "/" + scans[2]), ("newName", de ? "Kfz Beitragsrechnung 2026.pdf" : "Car insurance premium 2026.pdf")),
                PlanWinEnv.File(FilePlanKind.Trash, ("path", root + "/" + scans[3])));
            e.Propose("Claude Code", PlanWinEnv.File(FilePlanKind.Mkdir, ("path", other + "/2026")));

            PlanWindow pw = e.Open(plan.Id);
            Pump.Until(() => pw.AcceptsInput && pw.Rows.Count == 5);
            Press(pw, Key.End, PhysicalKey.End);
            Press(pw, Key.Space, PhysicalKey.Space);
            Pump.Until(() => pw.Rows[4][0] == "☐");
            Shoot(pw, lang, file);
            pw.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump.Until(() => !pw.IsVisible);
        }

        /// <summary>
        /// „KI-Programme (MCP)“: Server erlaubt, zwei Freigaben (eine mit Plänen), Belegdaten eines Mandanten freigegeben, Claude Desktop nicht
        /// gefunden (Text zum Einfügen mit einem neutralen Programmpfad); bzw. – mit <paramref name="history"/> – der MCP-Verlauf mit Anfragen
        /// zweier Programme.
        /// </summary>
        [SupportedOSPlatform("windows")]
        static void RenderMcp(string lang, ThemeMode theme, string? file, bool history)
        {
            using var env = new TestEnv();
            Stage5Sample x = lang == "de" ? Stage5Sample.German : Stage5Sample.English;
            CreateStage5(env.Data, x);
            Directory.CreateDirectory(Path.Combine(env.Data, x.OtherShare));
            var platform = new MappedPlatform(@"D:\", env.Data, x.Label);
            env.Store.Save(McpSettings.FileName, new McpSettings
            {
                Enabled = true,
                Explained = true,
                Shares =
                [
                    new McpShare { Path = @"D:\" + x.Folder, Name = x.Share, Access = McpAccess.Propose },
                    new McpShare { Path = @"D:\" + x.OtherShare, Name = x.OtherShare, Access = McpAccess.Read },
                ],
                DocsShared = true,
                Clients = [x.Client],
            });
            DateTime now = DateTime.UtcNow;
            var log = new McpHistory(env.SettingsDir, () => now);
            string inv = x.Share + "/" + x.Invoices;
            log.Append(new McpLogEntry(now.AddMinutes(-2), "Claude Desktop", "get_plan", [], null, null, 4, McpLogEntry.Ok, "P-7KX2M9", "waiting"));
            log.Append(new McpLogEntry(now.AddMinutes(-3), "Claude Desktop", "propose_file_plan", [inv + "/" + x.InvoiceFiles[0]], null, 5, 38, McpLogEntry.Ok, "P-7KX2M9", "proposed"));
            log.Append(new McpLogEntry(now.AddMinutes(-6), "Claude Desktop", "list_documents", [], "year=2025 type=rechnung", 6, 52, McpLogEntry.Ok));
            log.Append(new McpLogEntry(now.AddMinutes(-7), "Claude Desktop", "list_folder", [inv], null, 4, 12, McpLogEntry.Ok));
            log.Append(new McpLogEntry(now.AddHours(-3), "Claude Code", "search", [x.Share], "Musterstadt", 3, 140, McpLogEntry.Ok));
            log.Append(new McpLogEntry(now.AddHours(-3).AddMinutes(-1), "Claude Code", "read_text", [], null, 0, 2, McpLogEntry.Denied));
            log.Append(new McpLogEntry(now.AddDays(-1), "Claude Code", "list_shares", [], null, 2, 3, McpLogEntry.Ok));

            var (w, rt) = StartMain(env, platform, lang, theme, @"D:\" + x.Folder, @"D:\" + x.Target, height: 860);
            rt.ExePath = @"C:\Programme\ai.TRI\ai.TRI.exe";
            Pump.Until(() => w.StartJobs is { IsCompleted: true });
            SeedDocs(rt.Services.Jobs?.SettingsDir ?? env.SettingsDir, x);

            w.Execute(McpCommands.SettingsId);
            McpSettingsWindow m = WaitForOverlay<McpSettingsWindow>(w);
            Pump.Until(() => m.IsReady && m.ClaudeLoading.IsCompleted && m.ClientsLoading.IsCompleted && m.Working.IsCompleted);
            if (history)
            {
                Click(m.OpenHistoryButton);
                McpHistoryWindow h = WaitForOverlay<McpHistoryWindow>(w);
                Pump.Until(() => h.Loading.IsCompleted && h.Shown.Count == 7);
            }
            Shoot(w, lang, file);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => Overlays(w).Current == null);
            w.Close();
        }
    }
}
