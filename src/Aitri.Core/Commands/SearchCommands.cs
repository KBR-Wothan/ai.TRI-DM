using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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

        /// <summary>Kennung der Einstellungsgruppe „Suche“ (<see cref="IUiHost.ShowSettingsAsync"/>).</summary>
        public const string SettingsGroup = @"search";

        public static void Register(CommandRegistry r)
        {
            // F19: Palette, keine Taste; auch im Leser-Fenster (dort zeigt die Gruppe, warum Ändern gesperrt ist)
            r.Add(new CommandDef(@"search.locations", "Suchorte verwalten", SearchCat,
                    Keywords: "suchorte suche index orte ordner ausschlüsse verwalten hinzufügen entfernen löschen größe everything"),
                _ => true, c => c.Ui.ShowSettingsAsync(SettingsGroup));
            // Index für den aktuellen Ordner (in einem Suchergebnis: dessen Ausgangsordner) – auch aus der Kopfzeile „ohne Index“ und den Einstellungen
            r.Add(new CommandDef(@"index.create", "Index für diesen Ordner anlegen", SearchCat,
                    Keywords: "index anlegen erstellen erzeugen aufbauen suchort hinzufügen ordner inhalt volltext schneller suchen"),
                c => CreateIndexWhyNot(c) == null, c => c.Ui.CreateIndexAsync(Tab(c).Path), CreateIndexWhyNot);
            // im zip: nur nach Namen, im Archiv selbst (ZipCommands.SearchAsync) – dafür braucht es keine Suche des Fensters
            r.Add(new CommandDef(@"search.open", "Suchen", SearchCat, Keywords: "suche finden inhalt volltext text dateien"),
                c => c.Services.Search != null || c.Ws.Active.Active.List is ZipSource, OpenAsync,
                c => c.Services.Search == null ? L.T("In diesem Fenster gibt es keine Suche.") : null);
            // Suchfeld oben rechts wie im Explorer: im aktuellen Ordner samt Unterordnern, nach Namen bzw. Inhalt (QuickSearch)
            r.Add(new CommandDef(@"search.box", "Im Ordner suchen (Suchfeld)", SearchCat, KiDirect: false,
                    Keywords: "suchfeld suche finden ordner unterordner name explorer"),
                c => c.Services.Search != null || c.Ws.Active.Active.List is ZipSource, c => c.Ui.FocusSearchBoxAsync(),
                c => c.Services.Search == null ? L.T("In diesem Fenster gibt es keine Suche.") : null);
            r.Add(new CommandDef(@"search.gaps", "Nicht durchsuchte Dateien", SearchCat,
                    Keywords: "suche lücken nicht durchsucht gründe scan verschlüsselt fehlt unvollständig"),
                c => Source(c) != null, c => c.Ui.ShowGapsAsync(Source(c)!),
                c => Source(c) == null ? L.T("Die Liste der nicht durchsuchten Dateien gibt es nur in einem Suchergebnis.") : null);
            r.Add(new CommandDef(@"search.recognize", "Text erkennen (Scans im Suchergebnis)", SearchCat,
                    Keywords: "suche text erkennen ocr texterkennung scan lücken index tesseract"),
                c => RecognizeWhyNot(c) == null, c => RecognizeAsync(c, GapReason.NoTextLayer), c => RecognizeWhyNot(c));
            r.Add(new CommandDef(@"search.recognizeAgain", "Erneut erkennen (Scans ohne erkannten Text)", SearchCat,
                    Keywords: "suche text erneut nochmal erkennen ocr texterkennung scan leer ohne ergebnis wiederholen"),
                c => RecognizeWhyNot(c, GapReason.NoTextFound) == null, c => RecognizeAsync(c, GapReason.NoTextFound),
                c => RecognizeWhyNot(c, GapReason.NoTextFound));
        }

        /// <summary>Die Scans eines Suchergebnisses, deren Text erkannt werden kann, oder der Grund, warum nichts geht (<see cref="RecognizeFiles"/>).</summary>
        public sealed record RecognizeOffer(IReadOnlyList<string> Files, int Outside, string? Reason);

        /// <summary>
        /// Warum <c>search.recognize</c> (<paramref name="reason"/> = <see cref="GapReason.NoTextLayer"/>) bzw. <c>search.recognizeAgain</c>
        /// (<see cref="GapReason.NoTextFound"/>) jetzt nicht geht; null = geht. Die billige Prüfung für Palette und Menüs (UI-Thread, I2): nur
        /// Speicher, nie Dateien oder Werkzeuge (F15), keine Kopie der Lücken, und beim ersten Scan in einem Suchort ist Schluss. F13: nur Scans
        /// in einem Suchort (nicht in einem seiner Ausschlüsse) – der Text geht nur in den Speicher des Index, und ohne Suchort holte ihn niemand
        /// ab. F20: nur das Fenster, das den Index pflegt.
        /// </summary>
        public static string? RecognizeWhyNot(CommandContext c, GapReason reason = GapReason.NoTextLayer)
        {
            bool again = reason == GapReason.NoTextFound;
            if (Source(c) is not { } source) return L.T("Text erkennen gibt es nur in einem Suchergebnis.");
            if (source.Gaps.CountOf(reason) == 0)
                return again ? L.T("Das Suchergebnis hat keine Scans, bei denen kein Text erkannt wurde.") : L.T("Das Suchergebnis hat keine Scans ohne Textebene.");
            AppServices s = c.Services;
            if (s.Queue == null || s.Pdf == null) return L.T("In diesem Fenster gibt es keine Texterkennung.");
            if (SearchForm.IndexWhyNot(s.IndexControl) is { } noIndex) return noIndex;
            if (s.IndexControl!.Place == null) return L.T("Der Suchindex wird gerade geöffnet.");
            StringComparer names = c.Platform.Fs.NameComparer;
            SearchSettings? search = s.Settings.Search;
            if (!source.Gaps.Any(reason, p => Offered(p, search, names)))
                return L.T("Die Scans liegen in keinem Suchort – zuerst einen Index anlegen.");
            return s.PdfStatus == null ? L.T("In diesem Fenster gibt es keine Texterkennung.") : s.PdfStatus.WhyNot();
        }

        /// <summary>Ein PDF in einem Suchort (nicht in einem seiner Ausschlüsse)? Nur Speicher.</summary>
        static bool Offered(string path, SearchSettings? search, StringComparer names)
            => string.Equals(Path.GetExtension(FsPath.Name(path)), @".pdf", StringComparison.OrdinalIgnoreCase)
                && FsPath.Parent(path) is { } folder && SearchForm.HasIndex(search, folder, names);

        /// <summary>
        /// Was die Befehle jetzt anbieten, mit der vollen Liste: die Scans im Suchort und wie viele draußen bleiben. Nur für den Klick und die
        /// Lückenliste – nicht für die Verfügbarkeit (<see cref="RecognizeWhyNot"/>, billig). Nur Speicher.
        /// </summary>
        public static RecognizeOffer RecognizeFiles(CommandContext c, GapReason reason = GapReason.NoTextLayer)
        {
            if (RecognizeWhyNot(c, reason) is { } why) return new RecognizeOffer([], 0, why);
            IReadOnlyList<string> scans = Source(c)!.Gaps.ByReason[reason];
            StringComparer names = c.Platform.Fs.NameComparer;
            SearchSettings? search = c.Services.Settings.Search;
            List<string> inside = scans.Where(p => Offered(p, search, names)).ToList();
            return new RecognizeOffer(inside, scans.Count - inside.Count, null);
        }

        /// <summary>
        /// „Text erkennen“ bzw. „Erneut erkennen“: reiht einen <see cref="OcrIndexJob"/> für die Scans im Suchort ein. Den Text schreibt der
        /// Auftrag nur in den Speicher der erkannten Texte; die Datei bleibt, wie sie ist, der Index übernimmt den Text (auch für Kopien) und die
        /// Suche findet ihn bei der nächsten Suche.
        /// </summary>
        static Task RecognizeAsync(CommandContext c, GapReason reason)
        {
            RecognizeOffer offer = RecognizeFiles(c, reason);
            if (offer.Reason != null || offer.Files.Count == 0) return Task.CompletedTask;
            AppServices s = c.Services;
            var job = new OcrIndexJob(c.Platform.Fs, s.Pdf!, new OcrStore(s.IndexControl!.Place!.OcrDir), offer.Files, OcrOptions.Default,
                retryBlank: reason == GapReason.NoTextFound);
            s.Queue!.Enqueue(job);
            c.Ui.Notify(offer.Outside > 0
                ? L.F("Text erkennen: {0} Dateien eingereiht, {1} liegen in keinem Suchort und bleiben aus.", offer.Files.Count, offer.Outside)
                : L.F("Text erkennen: {0} Dateien eingereiht.", offer.Files.Count));
            return Task.CompletedTask;
        }

        static PanelTab Tab(CommandContext c) => c.Ws.Active.Active;

        /// <summary><see cref="CreateIndexWhyNot(AppServices, string, StringComparer)"/> für den aktiven Tab; ein zip-Tab hat keinen Ordner dafür.</summary>
        static string? CreateIndexWhyNot(CommandContext c) => Tab(c).List is ZipSource
            ? L.T("Hier gibt es keinen Ordner, für den ein Index angelegt werden kann.")
            : CreateIndexWhyNot(c.Services, Tab(c).Path, c.Platform.Fs.NameComparer);

        /// <summary>
        /// Warum „Index für diesen Ordner anlegen“ für <paramref name="folder"/> nicht geht; null = geht. Nur Speicher (UI-Thread, billig): der
        /// Grund des Fensters und der Ausschlüsse (<see cref="SearchForm.CreateIndexWhyNot"/>), dazu: der Ordner liegt schon in einem Suchort.
        /// </summary>
        public static string? CreateIndexWhyNot(AppServices s, string folder, StringComparer names)
        {
            ArgumentNullException.ThrowIfNull(s);
            if (SearchForm.IndexWhyNot(s.IndexControl) is { } window) return window;
            if (string.IsNullOrWhiteSpace(folder) || !FsPath.IsFullyQualified(folder)) return L.T("Hier gibt es keinen Ordner, für den ein Index angelegt werden kann.");
            if (SearchForm.CreateIndexWhyNot(s.IndexControl, s.Settings.Search, folder, names) is { } why) return why;
            return SearchForm.HasIndex(s.Settings.Search, folder, names) ? L.T("Dieser Ordner liegt schon in einem Suchort – er hat einen Index.") : null;
        }

        /// <summary>Die Suche des aktiven Tabs, wenn er ein Suchergebnis zeigt.</summary>
        static SearchSource? Source(CommandContext c) => c.Ws.Active.Active.List as SearchSource;

        /// <summary>
        /// Alt+F7: Vorschlag aktueller Ordner (in einer Liste deren Ausgangsordner) samt Unterordnern, „Index verwenden“ an. Bestätigt: neuer Tab
        /// im aktiven Panel, der die Suche zeigt; der Befehl wartet nicht auf ihr Ende (die Oberfläche zeigt den neuen Tab gleich, die Treffer
        /// kommen laufend). In einem zip nur ein Namensfeld (<see cref="ZipCommands.SearchAsync"/>): Index und Suche gehen nie in zips.
        /// </summary>
        static async Task OpenAsync(CommandContext c)
        {
            if (c.Ws.Active.Active.List is ZipSource zip)
            {
                await ZipCommands.SearchAsync(c, zip);
                return;
            }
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

        /// <summary>
        /// Suchfeld oben rechts (wie im Explorer): sucht im Ordner des aktiven Tabs samt Unterordnern nach Namen, die
        /// <paramref name="text"/> enthalten – mit <paramref name="content"/> stattdessen im Inhalt (Suchsprache, Index wo vorhanden). Das
        /// Ergebnis erscheint als Liste in einem neuen Tab; steht der aktive Tab schon auf einem Ergebnis des Suchfelds, ersetzt es dieses
        /// (Weitertippen und Enter sucht neu, ohne Tabs anzuhäufen). Ausgangsordner ist dann derselbe. False: nichts gesucht (leerer Text,
        /// keine Suche, ungültig – der Grund ist gemeldet).
        /// Im zip wie Alt+F7 dort nur nach Namen, im Archiv selbst (<see cref="ZipCommands.QuickSearch"/>): Index und Suche gehen nie in zips.
        /// </summary>
        public static bool QuickSearch(CommandContext c, string text, bool content)
        {
            text = text.Trim();
            if (c.Ws.Active.Active.List is ZipSource zip) return ZipCommands.QuickSearch(c, zip, text, content);
            if (text.Length == 0 || c.Services.Search is not { } engine) return false;
            PanelTab active = c.Ws.Active.Active;
            bool replace = active.List is SearchSource { FromBox: true };
            string folder = replace && active.List?.BaseDir is { } baseDir ? baseDir : active.Path;
            var q = content
                ? new SearchQuery(text, "", NameMode.Contains, null, 0, SearchWhere.CurrentFolder, [folder], UseIndex: true)
                : new SearchQuery("", text, NameMode.Contains, null, 0, SearchWhere.CurrentFolder, [folder], UseIndex: true);
            if (q.Validate() is { } problem)
            {
                c.Ui.Notify(problem, error: true);
                return false;
            }
            c.Services.Searches?.Add(q);
            PanelTab tab = replace ? active : c.Ws.Active.NewTab(folder, countVisit: false);
            Task shown = tab.ShowListAsync(new SearchSource(engine, q, text) { FromBox = true });
            _ = shown.ContinueWith(t => Trace.TraceError(@"search.box: " + t.Exception?.GetBaseException()), CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return true;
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
