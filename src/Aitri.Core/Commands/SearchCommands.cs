using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Die Suche (Konzept 5.3) als Befehle. <c>search.open</c> „Suchen“ (Alt+F7 / Cmd+F): Suchdialog mit dem aktuellen Ordner als Vorschlag
    /// (<see cref="IUiHost.AskSearchAsync"/>), das Ergebnis als <b>neuer</b> Listen-Tab im aktiven Panel (<see cref="SearchSource"/>, Treffer
    /// laufend, Esc bricht ab und Gefundenes bleibt); die Suche kommt an die Spitze der zuletzt benutzten (<see cref="AppServices.Searches"/>).
    /// <c>search.gaps</c> „Nicht durchsuchte Dateien“: die Lücken des Suchergebnisses je Grund (wie ein Klick auf die Lückenzeile). F3 im
    /// Suchergebnis öffnet den Betrachter mit <see cref="ViewerOptionsFor"/> (<see cref="ViewCommands"/>).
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
