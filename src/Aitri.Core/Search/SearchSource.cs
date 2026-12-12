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
    /// fiel weg, ungültiger Ausdruck) melden die Liste als unvollständig. Abbruch: bisher Gefundenes bleibt. Ein neuer Lauf (Strg+R) beginnt mit
    /// leeren Lücken und Zählern.
    /// </summary>
    public sealed class SearchSource : ListSource
    {
        readonly SearchEngine _engine;
        readonly string _term;
        readonly bool _content;
        readonly Stopwatch _watch = new();
        int _hits;

        /// <param name="termForTitle">Begriff für den Titel; leer: der Text, sonst der Name der Suche.</param>
        public SearchSource(SearchEngine engine, SearchQuery q, string termForTitle)
        {
            ArgumentNullException.ThrowIfNull(engine);
            ArgumentNullException.ThrowIfNull(q);
            _engine = engine;
            Gaps = new SearchGaps(engine.NameComparer);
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

        /// <summary>Lücken und Hinweise des letzten bzw. laufenden Laufs.</summary>
        public SearchGaps Gaps { get; }

        /// <summary>Dauer des letzten bzw. laufenden Laufs.</summary>
        public TimeSpan Elapsed => _watch.Elapsed;

        /// <summary>Läuft gerade ein Lauf?</summary>
        public bool Running => _watch.IsRunning;

        /// <summary>So viele Treffer hat der Lauf bisher geliefert.</summary>
        public int HitCount => Volatile.Read(ref _hits);

        /// <summary>Der Lauf hat (zumindest für einen Ort) den Index benutzt.</summary>
        public bool UsedIndex => Gaps.UsedIndex;

        public override string Title => L.F("Suche: {0}", _term);

        public override string? BaseDir { get; }

        public override ListKind Kind => ListKind.Search;

        /// <summary>Mit Inhaltssuche haben die Treffer eine Fundstelle.</summary>
        public override bool HasHits => _content;

        public override async Task RunAsync(IListSink sink, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(sink);
            Gaps.Clear();
            Interlocked.Exchange(ref _hits, 0);
            _watch.Restart();
            try
            {
                await _engine.RunAsync(Query, hits =>
                {
                    Interlocked.Add(ref _hits, hits.Count);
                    sink.Add(Entries(hits));
                }, Gaps, ct).ConfigureAwait(false);
                IReadOnlyList<string> problems = Gaps.Problems;
                if (problems.Count > 0) sink.Incomplete(string.Join(@" · ", problems));
            }
            catch (SearchAbortedException e)
            {
                sink.Incomplete(e.Message);
            }
            finally
            {
                _watch.Stop();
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
