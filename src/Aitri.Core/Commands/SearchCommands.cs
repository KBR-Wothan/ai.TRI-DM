using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Die Suche (Konzept 5.3) als Befehle. <c>search.open</c> „Suchen“ (Alt+F7 / Cmd+F): Suchdialog mit dem aktuellen Ordner als Vorschlag
    /// (<see cref="IUiHost.AskSearchAsync"/>), das Ergebnis als <b>neuer</b> Listen-Tab im aktiven Panel (<see cref="SearchSource"/>, Treffer
    /// laufend, Esc bricht ab und Gefundenes bleibt); die Suche kommt an die Spitze der zuletzt benutzten (<see cref="AppServices.Searches"/>).
    /// <c>search.gaps</c> „Nicht durchsuchte Dateien“: die Lücken des Suchergebnisses je Grund (wie ein Klick auf die Lückenzeile). F3 im
    /// Suchergebnis öffnet den Betrachter mit <see cref="ViewerOptionsFor"/> (<see cref="ViewCommands"/>). <c>search.recognize</c> „Text erkennen
    /// (Scans im Suchergebnis)“: erkennt den Text der Scans ohne Textebene, die in einem Suchort liegen, nur für den Index (<see cref="OcrIndexJob"/>).
    /// </summary>
    public static class SearchCommands
    {
        const string SearchCat = "Suche";

        public static void Register(CommandRegistry r)
        {
            r.Add(new CommandDef(@"search.open", "Suchen", SearchCat, Keywords: "suche finden inhalt volltext text dateien"),
                c => c.Services.Search != null, OpenAsync,
                c => c.Services.Search == null ? L.T("In diesem Fenster gibt es keine Suche.") : null);
            r.Add(new CommandDef(@"search.gaps", "Nicht durchsuchte Dateien", SearchCat,
                    Keywords: "suche lücken nicht durchsucht gründe scan verschlüsselt fehlt unvollständig"),
                c => Source(c) != null, c => c.Ui.ShowGapsAsync(Source(c)!),
                c => Source(c) == null ? L.T("Die Liste der nicht durchsuchten Dateien gibt es nur in einem Suchergebnis.") : null);
            r.Add(new CommandDef(@"search.recognize", "Text erkennen (Scans im Suchergebnis)", SearchCat,
                    Keywords: "suche text erkennen ocr texterkennung scan lücken index tesseract"),
                c => RecognizeFiles(c).Reason == null, RecognizeAsync, c => RecognizeFiles(c).Reason);
        }

        /// <summary>Die Scans eines Suchergebnisses, deren Text erkannt werden kann, oder der Grund, warum nichts geht (<see cref="RecognizeFiles"/>).</summary>
        public sealed record RecognizeOffer(IReadOnlyList<string> Files, int Outside, string? Reason);

        /// <summary>
        /// Was <c>search.recognize</c> jetzt anbietet – nur aus dem Speicher (Lücken, Einstellungen, Zwischenspeicher der Werkzeuge), nie Dateien
        /// oder Werkzeuge (F15, die Prüfung läuft auch im Palettenfilter auf dem UI-Thread). F13: nur Scans in einem Suchort (nicht in einem seiner
        /// Ausschlüsse); der erkannte Text geht nur in den Speicher des Index, und ohne Suchort holte ihn niemand ab. F20: nur das Fenster, das den
        /// Index pflegt.
        /// </summary>
        public static RecognizeOffer RecognizeFiles(CommandContext c)
        {
            if (Source(c) is not { } source) return Without(L.T("Text erkennen gibt es nur in einem Suchergebnis."));
            if (!source.Gaps.ByReason.TryGetValue(GapReason.NoTextLayer, out IReadOnlyList<string>? scans) || scans.Count == 0)
                return Without(L.T("Das Suchergebnis hat keine Scans ohne Textebene."));
            AppServices s = c.Services;
            if (s.Queue == null || s.Pdf == null) return Without(L.T("In diesem Fenster gibt es keine Texterkennung."));
            if (SearchForm.IndexWhyNot(s.IndexControl) is { } noIndex) return Without(noIndex);
            if (s.IndexControl!.Place == null) return Without(L.T("Der Suchindex wird gerade geöffnet."));
            StringComparer names = c.Platform.Fs.NameComparer;
            var inside = new List<string>();
            foreach (string path in scans)
                if (string.Equals(Path.GetExtension(FsPath.Name(path)), @".pdf", StringComparison.OrdinalIgnoreCase)
                    && FsPath.Parent(path) is { } folder && SearchForm.HasIndex(s.Settings.Search, folder, names))
                    inside.Add(path);
            int outside = scans.Count - inside.Count;
            if (inside.Count == 0) return new RecognizeOffer([], outside, L.T("Die Scans liegen in keinem Suchort – zuerst einen Index anlegen."));
            string? tools = s.PdfStatus == null ? L.T("In diesem Fenster gibt es keine Texterkennung.") : s.PdfStatus.WhyNot();
            return new RecognizeOffer(inside, outside, tools);

            static RecognizeOffer Without(string reason) => new([], 0, reason);
        }

        /// <summary>
        /// „Text erkennen“: reiht einen <see cref="OcrIndexJob"/> für die Scans im Suchort ein. Den Text schreibt der Auftrag nur in den Speicher
        /// der erkannten Texte; die Datei bleibt, wie sie ist, der Index übernimmt den Text (auch für Kopien) und die Suche findet ihn bei der
        /// nächsten Suche.
        /// </summary>
        static Task RecognizeAsync(CommandContext c)
        {
            RecognizeOffer offer = RecognizeFiles(c);
            AppServices s = c.Services;
            var job = new OcrIndexJob(c.Platform.Fs, s.Pdf!, new OcrStore(s.IndexControl!.Place!.OcrDir), offer.Files, OcrOptions.Default);
            s.Queue!.Enqueue(job);
            c.Ui.Notify(offer.Outside > 0
                ? L.F("Text erkennen: {0} Dateien eingereiht, {1} liegen in keinem Suchort und bleiben aus.", offer.Files.Count, offer.Outside)
                : L.F("Text erkennen: {0} Dateien eingereiht.", offer.Files.Count));
            return Task.CompletedTask;
        }


        /// <summary>Die Suche des aktiven Tabs, wenn er ein Suchergebnis zeigt.</summary>
        static SearchSource? Source(CommandContext c) => c.Ws.Active.Active.List as SearchSource;

        /// <summary>
        /// Alt+F7: Vorschlag aktueller Ordner (in einer Liste deren Ausgangsordner) samt Unterordnern, „Index verwenden“ an. Bestätigt: neuer Tab
        /// im aktiven Panel, der die Suche zeigt; der Befehl wartet nicht auf ihr Ende (die Oberfläche zeigt den neuen Tab gleich, die Treffer
        /// kommen laufend).
        /// </summary>
        static async Task OpenAsync(CommandContext c)
        {
            string folder = c.Ws.Active.Active.Path;
            var proposal = new SearchQuery("", "", NameMode.Pattern, null, 0, SearchWhere.CurrentFolder, [folder], UseIndex: true);
            if (await c.Ui.AskSearchAsync(proposal) is not { } q) return;
            if (c.Services.Search is not { } engine) return;
            c.Services.Searches?.Add(q);
            string start = q.Where == SearchWhere.CurrentFolder && q.Folders is { Count: > 0 } f && !string.IsNullOrWhiteSpace(f[0]) ? f[0] : folder;
            PanelTab tab = c.Ws.Active.NewTab(start, countVisit: false);
            Task shown = tab.ShowListAsync(new SearchSource(engine, q, ""));
            // ShowListAsync meldet Scheitern im Tab (Statuszeile); was trotzdem wirft, darf nicht unbeobachtet bleiben
            _ = shown.ContinueWith(t => Trace.TraceError(@"search.open: " + t.Exception?.GetBaseException()), CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }

        /// <summary>F3 auf einem Treffer: der erste gesuchte Begriff (F25) und der Dokumenttext aus Index bzw. Leseprozess.</summary>
        public static ViewerOptions ViewerOptionsFor(CommandContext c, SearchSource s)
        {
            AppServices services = c.Services;
            return new ViewerOptions(s.FindText, DocumentPages(() => services.Index, services.Readers));
        }

        /// <summary>
        /// Text einer PDF/.docx je Seite für den Betrachter: aus dem Index (wie er beim Aufruf gerade ist, F1; gelesen auf dem Thread-Pool, F16),
        /// hat er keinen, über den Leseprozess (<see cref="ReaderPool"/>, wie die Suche ohne Index). Kein Text (Scan, verschlüsselt, nicht lesbar,
        /// kein Leser): null. Abbruch über ct wirft.
        /// </summary>
        public static Func<string, CancellationToken, Task<IReadOnlyList<string>?>> DocumentPages(Func<ISearchIndex?> index, ReaderPool? readers)
        {
            ArgumentNullException.ThrowIfNull(index);
            return async (path, ct) =>
            {
                if (index() is { } ix)
                {
                    try
                    {
                        IReadOnlyList<string>? pages = await Task.Run(() => ix.PageTexts(path), ct).ConfigureAwait(false);
                        if (pages is { Count: > 0 }) return pages;
                    }
                    catch (Exception x) when (x is not OperationCanceledException)
                    {
                        // Index weg oder nicht lesbar (Übernahme, Beschädigung): dann wie ohne Index
                        Trace.TraceWarning(@"DocumentPages: Index: " + x.Message);
                    }
                }
                if (readers == null) return null;
                try
                {
                    IndexText text = await readers.ReadAsync(path, interactive: true, ct).ConfigureAwait(false);
                    return text.State == TextState.Indexed && text.Pages.Count > 0 ? text.Pages : null;
                }
                catch (FsException x)
                {
                    Trace.TraceWarning(@"DocumentPages: Leseprozess: " + x.Message);
                    return null;
                }
            };
        }
    }
}
