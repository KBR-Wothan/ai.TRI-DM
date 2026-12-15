using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Ein Suchergebnis als Listen-Tab (Konzept 5.1, 5.3): Titel „Suche: {Begriff}“, Treffer laufend aus dem <see cref="SearchEngine"/>.
    /// <see cref="BaseDir"/> ist bei „aktueller Ordner“ dieser Ordner (Spalte „Ordner“ relativ dazu), sonst null – dann beginnt
    /// <see cref="ListEntry.RelDir"/> mit dem Namen des Ortes, unter dem der Treffer liegt (für „Ordnerstruktur beibehalten“ beim Kopieren).
    /// Treffer aus einem nicht erreichbaren Suchort tragen den Hinweis „Ort nicht erreichbar“. Hinweise zum ganzen Lauf (Leseprozess fehlt, Index
    /// fiel weg, ungültiger Ausdruck) melden die Liste als unvollständig. Abbruch: bisher Gefundenes bleibt.
    /// <para>
    /// Zahlen (I1): jeder Lauf hat eigene Lücken und Zähler. <see cref="Gaps"/>, <see cref="HitCount"/>, <see cref="Elapsed"/>,
    /// <see cref="UsedIndex"/> und <see cref="LastRunCancelled"/> beschreiben die <b>gezeigte</b> Liste: die des letzten zu Ende gelaufenen Laufs;
    /// vor dem ersten Ende die des laufenden; ein abgebrochener erster Lauf zählt mit seiner Teilliste (als abgebrochen). Ein erneuter Lauf
    /// (Strg+R), der abgebrochen wird oder scheitert, ändert sie nicht – die Liste bleibt die alte.
    /// </para>
    /// </summary>
    public sealed class SearchSource : ListSource
    {
        /// <summary>Zustand eines Laufs: Lücken, Treffer, Dauer, abgebrochen.</summary>
        sealed class RunStats(SearchGaps gaps)
        {
            public readonly SearchGaps Gaps = gaps;
            public readonly Stopwatch Watch = new();
            public int Hits;
            public volatile bool Cancelled;
        }

        readonly SearchEngine _engine;
        readonly string _term;
        readonly bool _content;
        volatile RunStats _live;
        volatile RunStats? _shown;

        /// <param name="termForTitle">Begriff für den Titel; leer: der Text, sonst der Name der Suche.</param>
        /// <summary>Kommt aus dem Suchfeld oben rechts (<see cref="SearchCommands.QuickSearch"/>): eine neue Suche dort ersetzt diese Liste.</summary>
        public bool FromBox { get; init; }

        public SearchSource(SearchEngine engine, SearchQuery q, string termForTitle)
        {
            ArgumentNullException.ThrowIfNull(engine);
            ArgumentNullException.ThrowIfNull(q);
            _engine = engine;
            _live = new RunStats(new SearchGaps(engine.NameComparer));
            Query = q;
            _term = !string.IsNullOrWhiteSpace(termForTitle) ? termForTitle : !string.IsNullOrWhiteSpace(q.Text) ? q.Text : q.Name ?? "";
            TextQuery text = TextQuery.Parse(q.Text ?? "", L.Current);
            _content = !text.IsEmpty;
            FindText = text.FirstPositive;
            BaseDir = q.Where == SearchWhere.CurrentFolder && q.Folders is { Count: 1 } f && !string.IsNullOrWhiteSpace(f[0]) ? FsPath.Normalize(f[0]) : null;
        }

        /// <summary>Die Suche (Kopfzeile, zuletzt benutzte Suchen, erneut ausführen).</summary>
        public SearchQuery Query { get; }

        /// <summary>Der Begriff des Titels (Kopfzeile): der Text, sonst der Name der Suche.</summary>
        public string Term => _term;

        /// <summary>F25: Suchtext für den Betrachter (F3) – der erste Begriff, der vorkommen soll; null ohne Inhaltssuche.</summary>
        public string? FindText { get; }

        /// <summary>Lücken und Hinweise des Laufs, dessen Liste gezeigt wird (siehe oben).</summary>
        public SearchGaps Gaps => Shown.Gaps;

        /// <summary>Dauer des Laufs, dessen Liste gezeigt wird.</summary>
        public TimeSpan Elapsed => Shown.Watch.Elapsed;

        /// <summary>Die gezeigte Liste stammt aus einem abgebrochenen Lauf (Teilliste) – nie vollständig.</summary>
        public bool LastRunCancelled => Shown.Cancelled;

        /// <summary>Läuft gerade ein Lauf?</summary>
        public bool Running => _live.Watch.IsRunning;

        /// <summary>So viele Treffer hat der Lauf geliefert, dessen Liste gezeigt wird.</summary>
        public int HitCount => Volatile.Read(ref Shown.Hits);

        /// <summary>Der Lauf der gezeigten Liste hat (zumindest für einen Ort) den Index benutzt.</summary>
        public bool UsedIndex => Gaps.UsedIndex;

        /// <summary>Der Lauf, dessen Liste gezeigt wird: der letzte zu Ende gelaufene, vorher der laufende.</summary>
        RunStats Shown => _shown ?? _live;

        public override string Title => L.F("Suche: {0}", _term);

        public override string? BaseDir { get; }

        public override ListKind Kind => ListKind.Search;

        /// <summary>Mit Inhaltssuche haben die Treffer eine Fundstelle.</summary>
        public override bool HasHits => _content;

        public override async Task RunAsync(IListSink sink, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(sink);
            var run = new RunStats(new SearchGaps(_engine.NameComparer));
            _live = run;
            run.Watch.Start();
            bool finished = false;
            string? outcome = null;   // fürs Programmprotokoll; null = gescheitert (Ausnahme geht weiter)
            try
            {
                await _engine.RunAsync(Query, hits =>
                {
                    Interlocked.Add(ref run.Hits, hits.Count);
                    sink.Add(Entries(hits));
                }, run.Gaps, ct).ConfigureAwait(false);
                IReadOnlyList<string> problems = run.Gaps.Problems;
                if (problems.Count > 0) sink.Incomplete(string.Join(@" · ", problems));
                outcome = problems.Count > 0 ? @"unvollständig: " + string.Join(@" · ", problems) : @"fertig";
                finished = true;
            }
            catch (SearchAbortedException e)
            {
                sink.Incomplete(e.Message);
                outcome = @"abgebrochen: " + e.Message;
                finished = true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                outcome = @"vom Nutzer abgebrochen";
                throw;
            }
            finally
            {
                run.Watch.Stop();
                // ohne den Suchbegriff (Eingabe des Nutzers), nur Art, Ergebnis, Zahlen
                string line = @"Suche " + (_content ? @"mit Inhalt " : "") + (outcome ?? @"gescheitert") + @", " + run.Hits + @" Treffer in "
                    + run.Watch.ElapsedMilliseconds + @" ms";
                if (outcome is null || outcome.StartsWith(@"abgebrochen:", StringComparison.Ordinal)) AppLog.Warn(line);
                else AppLog.Info(line);
                if (finished) _shown = run;   // die Liste wird durch diese ersetzt
                else if (_shown == null)
                {
                    // abgebrochener (oder gescheiterter) erster Lauf: seine Teilliste bleibt stehen
                    run.Cancelled = true;
                    _shown = run;
                }
                // sonst: ein erneuter Lauf brach ab – die Liste bleibt die des letzten fertigen Laufs, ihre Zahlen auch
            }
        }

        List<ListEntry> Entries(IReadOnlyList<SearchHit> hits)
        {
            var list = new List<ListEntry>(hits.Count);
            string? note = null;
            foreach (SearchHit h in hits)
            {
                string dir = FsPath.Parent(h.Path) ?? h.Path;
                list.Add(new ListEntry(dir, h.Entry, RelDir(dir, h.Scope), h.Hit, h.Unreachable ? (note ??= L.T("Ort nicht erreichbar")) : null));
            }
            return list;
        }

        /// <summary>Der Ordner relativ zum Ausgangsordner; bei mehreren Orten: Name des Ortes + relativer Pfad (Task 4).</summary>
        string? RelDir(string dir, string? scope)
        {
            StringComparer cmp = _engine.NameComparer;
            if (BaseDir != null) return FsPath.RelativeTo(BaseDir, dir, cmp);
            if (scope == null || FsPath.RelativeTo(scope, dir, cmp) is not { } rel) return null;
            string name = ScopeName(scope);
            return rel.Length == 0 ? name : FsPath.Combine(name, rel);
        }

        /// <summary>Name des Ortes als Ordnername: der letzte Teil, bei einer Wurzel ohne Trennzeichen und Doppelpunkt („C:\“ → „C“).</summary>
        static string ScopeName(string scope)
        {
            string name = FsPath.Name(scope);
            int end = name.Length;
            while (end > 0 && (FsPath.IsSeparator(name[end - 1]) || name[end - 1] == ':')) end--;
            int start = end;
            while (start > 0 && !FsPath.IsSeparator(name[start - 1]) && name[start - 1] != ':') start--;
            return end > start ? name[start..end] : @"_";
        }
    }
}
