using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Prüfsummen erstellen und prüfen (Konzept 5.3) – nur über die Befehlspalette und das Rechtsklickmenü, ohne Taste. Die Dialoge sammeln nur
    /// Eingaben; gerechnet wird als Auftrag der Warteschlange (<see cref="ChecksumCreateJob"/>, <see cref="ChecksumVerifyJob"/>), nie auf dem
    /// UI-Thread. Das Ergebnisfenster bekommt seine Daten vom fertigen Auftrag. Im zip-Tab gibt es beide nicht (nur Dateien auf dem Datenträger;
    /// „erstellen“ wäre eine Änderung des zip). Enter auf einer Prüfsummendatei fragt: prüfen (Vorgabe) oder öffnen (<see cref="OpenFileAsync"/>).
    /// </summary>
    public static class ChecksumCommands
    {
        const string ToolsCat = "Werkzeuge";
        const string Keywords = "prüfsumme hash sha256 md5 sha1 integrität vergleichen";

        public static void Register(CommandRegistry r)
        {
            r.Add(new CommandDef(@"checksum.create", "Prüfsummen erstellen", ToolsCat, ModifiesFiles: true, Keywords: Keywords),
                c => c.Services.Queue != null && CreateWhyNot(c) == null, CreateAsync, CreateWhyNot);
            r.Add(new CommandDef(@"checksum.verify", "Prüfsummen prüfen", ToolsCat, Keywords: Keywords),
                c => c.Services.Queue != null && VerifyWhyNot(c) == null, c => VerifyAsync(c, CommandSelection.CurrentPath(c)), VerifyWhyNot);
        }

        static PanelTab Tab(CommandContext c) => c.Ws.Active.Active;

        // ---- erstellen ----

        static string? CreateWhyNot(CommandContext c)
        {
            if (CommandSelection.ZipReadOnlyReason(c) is { } zip) return zip;
            return CommandSelection.Items(c).Count == 0 ? CommandRegistry.NothingSelected("Prüfsummen erstellen", c.Services.Keys) : null;
        }

        /// <summary>
        /// Die Markierten (bzw. die Cursorzeile) berechnen; Vorschlag: SHA-256, eine gemeinsame Datei im Ordner des Tabs (in einer Liste im
        /// gemeinsamen Ordner der Einträge – ihre Pfade sind die echten, auch im Suchergebnis und in der flachen Ansicht).
        /// </summary>
        static async Task CreateAsync(CommandContext c)
        {
            JobQueue? queue = c.Services.Queue;
            PanelTab tab = Tab(c);
            IReadOnlyList<FileItem> items = CommandSelection.Items(c);
            if (queue == null || items.Count == 0) return;
            var sources = items.Select(tab.PathOf).ToList();
            string? baseDir = tab.IsList ? ArchiveCommands.CommonFolder(sources, c.Platform.Fs.NameComparer) : tab.Path;
            if (baseDir == null)
            {
                c.Ui.Notify(L.T("Die Einträge liegen auf verschiedenen Laufwerken – so lassen sie sich nicht gemeinsam berechnen."), error: true);
                return;
            }
            ChecksumRequest? req = await c.Ui.AskChecksumAsync(new ChecksumRequest(baseDir, sources, HashKind.Sha256, PerFile: false));
            if (req == null) return;
            queue.Enqueue(new ChecksumCreateJob(c.Platform, req, c.Services.Undo));
        }

        // ---- prüfen ----

        static string? VerifyWhyNot(CommandContext c)
        {
            if (Tab(c).List is ZipSource) return L.T("Im zip lassen sich nur Dateien auf dem Datenträger prüfen – die Prüfsummendatei erst entpacken.");
            FileItem? cur = Tab(c).View.Current;
            if (cur is not { IsParent: false }) return CommandRegistry.NoEntry("Prüfsummen prüfen");
            return cur.Entry.IsDir ? L.T("Prüfsummen prüfen geht mit einer Datei – der Prüfsummendatei.") : null;
        }

        /// <summary>Enter auf einer Prüfsummendatei: prüfen (Vorgabe) oder mit dem Standardprogramm öffnen; Esc tut nichts. Ohne Warteschlange: öffnen.</summary>
        internal static async Task OpenFileAsync(CommandContext c, string path)
        {
            if (c.Services.Queue == null)
            {
                await FileCommands.OpenWithDefaultAsync(c, path);
                return;
            }
            ChecksumOpen? choice = await c.Ui.AskChecksumOpenAsync(FsPath.Name(path));
            if (choice == ChecksumOpen.Verify) await VerifyAsync(c, path);
            else if (choice == ChecksumOpen.Open) await FileCommands.OpenWithDefaultAsync(c, path);
        }

        /// <summary>
        /// Reiht die Prüfung ein und zeigt das Ergebnis, sobald der Auftrag fertig ist. Das Fenster bekommt die Daten vom fertigen Auftrag (kein
        /// Dateizugriff beim Zeigen); scheitert der Auftrag (nicht lesbar, keine Prüfsummen), nennt eine Meldung den Grund, bei Abbruch nichts.
        /// </summary>
        static async Task VerifyAsync(CommandContext c, string? path)
        {
            JobQueue? queue = c.Services.Queue;
            if (queue == null || path == null) return;
            var job = new ChecksumVerifyJob(c.Platform, path);
            queue.Enqueue(job);
            await job.Completion;
            if (job.State is JobState.Done or JobState.DoneWithIssues)
                await c.Ui.ShowChecksumResultAsync(job);
            else if (job.State == JobState.Failed)
                c.Ui.Notify(job.Issues.Count > 0 ? job.Issues[0].Message : L.T("Die Prüfung ist fehlgeschlagen."), error: true);
        }
    }
}
