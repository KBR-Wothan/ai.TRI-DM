using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Packen (Alt+F5) und Entpacken (Alt+F9) – Konzept 5.1. Beide nehmen die Markierten (sonst die Cursorzeile) des aktiven Panels und haben ihr
    /// Ziel im anderen Panel (das einen Ordner zeigen muss – eine Liste oder ein zip ist kein Ziel, Gründe wie bei F5). Die Dialoge sammeln nur
    /// die Angaben; gepackt und entpackt wird als Auftrag der Warteschlange (<see cref="ZipPackJob"/>, <see cref="ZipExtractJob"/>), nie auf dem
    /// UI-Thread. Im zip-Tab entpackt „Entpacken“ wie F5 die markierten Einträge (<see cref="ExtractFromZipAsync"/>); ein zip lässt sich nicht
    /// packen (seine Einträge erst entpacken).
    /// </summary>
    public static class ArchiveCommands
    {
        const string FilesCat = "Dateien";

        public static void Register(CommandRegistry r)
        {
            r.Add(new CommandDef(@"zip.pack", "Packen", FilesCat, ModifiesFiles: true, Keywords: "zip packen komprimieren archiv erstellen"),
                c => c.Services.Queue != null && PackWhyNot(c) == null, PackAsync, PackWhyNot);
            r.Add(new CommandDef(@"zip.unpack", "Entpacken", FilesCat, ModifiesFiles: true, Keywords: "zip entpacken extrahieren auspacken archiv"),
                c => c.Services.Queue != null && UnpackWhyNot(c) == null, UnpackAsync, UnpackWhyNot);
        }

        static PanelTab Tab(CommandContext c) => c.Ws.Active.Active;

        /// <summary>Das andere Panel als Ziel: kein zip (nur lesbar), keine Liste. Null = es taugt.</summary>
        internal static string? TargetWhyNot(CommandContext c)
            => c.Ws.Inactive.Active.List is ZipSource ? CommandSelection.ZipReadOnlyText(c.Services.Keys) : CommandSelection.NoTargetReason(c);

        // ---- Packen ----

        static string? PackWhyNot(CommandContext c)
        {
            if (Tab(c).List is ZipSource) return L.T("Einträge eines zip lassen sich nicht packen – erst entpacken.");
            if (TargetWhyNot(c) is { } target) return target;
            return CommandSelection.Items(c).Count == 0 ? CommandRegistry.NothingSelected("Packen", c.Services.Keys) : null;
        }

        /// <summary>
        /// Markierte bzw. Cursorzeile in ein neues zip im Ordner des anderen Panels: Vorschlag Name des Eintrags (eine Datei ohne ihre Endung) bzw. des
        /// Ordners + „.zip“, Pfade im Archiv relativ zum Ordner des Tabs (in einer Liste: zum gemeinsamen Ordner der Einträge).
        /// </summary>
        static async Task PackAsync(CommandContext c)
        {
            JobQueue? queue = c.Services.Queue;
            PanelTab tab = Tab(c);
            IReadOnlyList<FileItem> items = CommandSelection.Items(c);
            if (queue == null || items.Count == 0) return;
            StringComparer cmp = c.Platform.Fs.NameComparer;
            var sources = items.Select(tab.PathOf).ToList();
            string? baseDir = tab.IsList ? CommonFolder(sources, cmp) : tab.Path;
            if (baseDir == null)
            {
                c.Ui.Notify(L.T("Die Einträge liegen auf verschiedenen Laufwerken – so lassen sie sich nicht gemeinsam packen."), error: true);
                return;
            }
            string name = items.Count == 1
                ? items[0].Entry.IsDir ? items[0].Entry.Name : Path.GetFileNameWithoutExtension(items[0].Entry.Name)
                : FsPath.Name(baseDir);
            if (string.IsNullOrWhiteSpace(name)) name = L.T("Archiv");
            var proposal = new PackRequest(sources, baseDir, FsPath.Combine(c.Ws.Inactive.Active.Path, name + @".zip"), ZipCompression.Normal);
            PackRequest? req = await c.Ui.AskPackAsync(proposal);
            if (req == null) return;
            if (!OpChecks.IsFull(req.TargetZip) || FsPath.Name(req.TargetZip).Length == 0)
            {
                c.Ui.Notify(L.T("Bitte einen vollständigen Pfad für das Archiv angeben."), error: true);
                return;
            }
            queue.Enqueue(new ZipPackJob(c.Platform, req, c.Services.Undo));
        }

        /// <summary>Der tiefste Ordner, in dem alle <paramref name="paths"/> liegen; null, wenn es keinen gibt (verschiedene Laufwerke).</summary>
        internal static string? CommonFolder(IReadOnlyList<string> paths, StringComparer cmp)
        {
            string? common = FsPath.Parent(paths[0]);
            while (common != null && !paths.All(p => FsPath.RelativeTo(common, p, cmp) is { Length: > 0 })) common = FsPath.Parent(common);
            return common;
        }

        // ---- Entpacken ----

        static string? UnpackWhyNot(CommandContext c)
        {
            if (TargetWhyNot(c) is { } target) return target;
            IReadOnlyList<FileItem> items = CommandSelection.Items(c);
            if (items.Count == 0) return CommandRegistry.NothingSelected("Entpacken", c.Services.Keys);
            if (Tab(c).List is ZipSource) return null;
            return items.All(i => !i.Entry.IsDir && ZipCatalog.IsZipName(i.Entry.Name)) ? null
                : L.T("Nur zip-Dateien lassen sich entpacken – zip-Dateien markieren.");
        }

        /// <summary>
        /// Markierte zip-Dateien bzw. die Cursorzeile ganz entpacken, ins andere Panel. Vorgabe des Dialogs „in Unterordner“, wenn ein Archiv oben
        /// mehr als einen Eintrag hat – dafür wird vorher (im Hintergrund, mit Wartehinweis) sein Zentralverzeichnis gelesen. Im zip-Tab: die
        /// markierten Einträge (<see cref="ExtractFromZipAsync"/>).
        /// </summary>
        static async Task UnpackAsync(CommandContext c)
        {
            if (Tab(c).List is ZipSource)
            {
                await ExtractFromZipAsync(c);
                return;
            }
            JobQueue? queue = c.Services.Queue;
            PanelTab tab = Tab(c);
            IReadOnlyList<FileItem> items = CommandSelection.Items(c);
            if (queue == null || items.Count == 0) return;
            var zips = items.Select(tab.PathOf).ToList();
            IFileSystem fs = c.Platform.Fs;
            bool many;
            try
            {
                many = await c.Ui.RunCancelableAsync(L.T("Das Archiv wird geprüft …"), async ct =>
                {
                    foreach (string zip in zips)
                    {
                        try
                        {
                            if (await ZipExtractJob.TopLevelCountAsync(fs, zip, ct) > 1) return true;
                        }
                        catch (Exception e) when (e is InvalidDataException || JobErrors.Classify(e, zip) != null)
                        {
                            // nicht lesbar oder kein zip: das sagt der Auftrag; hier nur keine Vorgabe
                        }
                    }
                    return false;
                });
            }
            catch (OperationCanceledException)
            {
                return;
            }
            var proposal = new UnpackRequest(zips.Select(z => new UnpackSource(z, z, null)).ToList(), c.Ws.Inactive.Active.Path, IntoSubfolder: many);
            await AskAndEnqueueAsync(c, proposal, from: null);
        }

        /// <summary>
        /// F5 bzw. „Entpacken“ im zip-Tab: die markierten Einträge (bzw. die Cursorzeile; Ordner samt Inhalt) in den Ordner des anderen Panels, mit
        /// ihren Pfaden ab dem gezeigten Ordner des Archivs; Vorgabe „direkt hinein“.
        /// </summary>
        public static async Task ExtractFromZipAsync(CommandContext c)
        {
            JobQueue? queue = c.Services.Queue;
            PanelTab tab = Tab(c);
            if (queue == null || tab.List is not ZipSource zip) return;
            UnpackSource src = SelectionSource(zip, tab, CommandSelection.Items(c));
            if (src.Indexes is not { Count: > 0 })
            {
                c.Ui.Notify(L.T("Nichts zu entpacken – erst Einträge markieren."));
                return;
            }
            await AskAndEnqueueAsync(c, new UnpackRequest([src], c.Ws.Inactive.Active.Path, IntoSubfolder: false), from: zip);
        }

        static async Task AskAndEnqueueAsync(CommandContext c, UnpackRequest proposal, ZipSource? from)
        {
            UnpackRequest? req = await c.Ui.AskUnpackAsync(proposal);
            if (req == null) return;
            if (!OpChecks.IsFull(req.TargetDir))
            {
                c.Ui.Notify(L.T("Bitte einen vollständigen Zielordner angeben."), error: true);
                return;
            }
            EnqueueExtract(c.Services, c.Platform, req, from);
        }

        /// <summary>
        /// Reiht einen <see cref="ZipExtractJob"/> ein (Warteschlange der Dienste). Stammt die Quelle aus einem inneren zip (<paramref name="from"/> mit
        /// <see cref="ZipSource.Outer"/>: seine Kopie im Temp-Ordner), hält der Auftrag diese Kopie (<see cref="ZipTemp.Hold"/>), bis er endet – verlässt
        /// der Nutzer das innere zip, während der Auftrag noch wartet, wird sie erst danach gelöscht. Ohne Dateizugriff.
        /// </summary>
        public static ZipExtractJob EnqueueExtract(AppServices s, IPlatform p, UnpackRequest req, ZipSource? from)
        {
            ArgumentNullException.ThrowIfNull(s);
            JobQueue queue = s.Queue ?? throw new InvalidOperationException(@"queue");
            var job = new ZipExtractJob(p, req, s.Undo);
            IDisposable? hold = from is { Outer: not null } ? ZipCommands.Temp(s).Hold(from.ZipFile) : null;
            queue.Enqueue(job);
            // auch bei Abbruch oder Fehler: die Kopie wird wieder freigegeben (Löschen im Hintergrund)
            if (hold != null) _ = job.Completion.ContinueWith(_ => hold.Dispose(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            return job;
        }

        /// <summary>
        /// Die Einträge eines zip-Tabs als Quelle zum Entpacken (F5, „Entpacken“, Ziehen ins andere Panel): je Datei ihre Nummer im Archiv, je
        /// Ordner alle Einträge darunter (auch eigene Ordnereinträge, damit leere Ordner entstehen); die Pfade gelten ab dem gezeigten Ordner
        /// (<see cref="ZipSource.Inner"/>). Die Namen am Ziel nimmt der Auftrag aus den Einträgen selbst, nicht aus den angezeigten Namen.
        /// Liest nur den Baum im Speicher; ist das Archiv noch nicht gelesen, ist die Liste leer.
        /// </summary>
        public static UnpackSource SelectionSource(ZipSource zip, PanelTab tab, IReadOnlyList<FileItem> items)
        {
            ArgumentNullException.ThrowIfNull(zip);
            ArgumentNullException.ThrowIfNull(tab);
            ArgumentNullException.ThrowIfNull(items);
            var indexes = new List<int>();
            var seen = new HashSet<int>();
            void Take(int? index)
            {
                if (index is int i && seen.Add(i)) indexes.Add(i);
            }
            ZipTree? tree = zip.Tree;
            foreach (FileItem item in items)
            {
                if (item.IsParent || zip.NodeOf(tab.PathOf(item)) is not { } node) continue;
                Take(node.Index);
                if (!node.IsDir || tree == null) continue;
                var pending = new Stack<string>();
                pending.Push(node.Inner);
                while (pending.Count > 0)
                    foreach (ZipNode child in tree.Children(pending.Pop()))
                    {
                        Take(child.Index);
                        if (child.IsDir) pending.Push(child.Inner);
                    }
            }
            return new UnpackSource(zip.ZipFile, zip.DisplayPath, indexes, zip.Inner);
        }
    }
}
