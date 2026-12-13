using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Core.Tests;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Aitri;

/// <summary>
/// Der Suchlauf gegen einen echten SQLite-Index (FTS5-Trigramme) und – über dieselben Dateien – ohne Index: gleiches Ergebnis auch bei Zeichen der
/// FTS5-Syntax (Review Focus 4), Phrasen über Zeilenwechsel (F3), weichen Trennstrichen und zerlegten Umlauten (F4) und auf 1 000 erzeugten
/// Dokumenten. Die Texte kommen wie vom Leseprozess (<see cref="IndexText.Clean"/>); die Zeitgrenzen prüft der Selbsttest.
/// </summary>
public sealed class IndexSearchTests : IAsyncLifetime
{
    static readonly DateTime March = new(2026, 3, 1, 8, 0, 0, DateTimeKind.Utc);
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    readonly TempTree _t = new("aitri-indexsearch-");
    readonly FakeFileSystem _fs = new();
    readonly MemReader _reader = new();
    readonly SearchSettings _settings = new();
    readonly string _root = Path.Combine(Path.GetTempPath(), "aitri-fake-indexsearch", "Archiv");
    readonly Dictionary<string, List<FileEntry>> _dirs = new(StringComparer.OrdinalIgnoreCase);
    ReaderPool _pool = null!;
    IndexStore _store = null!;

    public ValueTask InitializeAsync()
    {
        L.Init("de");
        _pool = new ReaderPool(_ => _reader);
        _store = IndexStore.Open(new IndexPlace(_t.P("Index"), false), _fs, writer: true, out _)!;
        _store.AddRoot(_root, []);
        _settings.Locations.Add(new SearchLocation { Path = _root });
        _dirs[_root] = [];
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _pool.DisposeAsync();
        _store.Dispose();
        SqliteConnection.ClearAllPools();
        _t.Dispose();
    }

    sealed class MemReader : IIndexTextReader
    {
        public ConcurrentDictionary<string, IndexText> Texts { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<IndexText> ReadAsync(string path, CancellationToken ct)
            => Task.FromResult(Texts.TryGetValue(path, out IndexText? t) ? t : new IndexText([], true, false, TextState.Unreadable, "fehlt"));
    }

    /// <summary>Ein Dokument (Seiten wie vom Leseprozess bereinigt) im Index und im Dateisystem; Ordner mit '/' getrennt.</summary>
    string Doc(string rel, params string[] rawPages)
    {
        string[] parts = rel.Split('/');
        string dir = _root;
        foreach (string sub in parts[..^1])
        {
            string child = FsPath.Combine(dir, sub);
            if (!_dirs.ContainsKey(child))
            {
                _dirs[child] = [];
                _dirs[dir].Add(FakeFileSystem.Dir(sub));
            }
            dir = child;
        }
        string path = FsPath.Combine(dir, parts[^1]);
        var e = new FileEntry { Name = parts[^1], Kind = EntryKind.File, Size = 100, ModifiedUtc = March, Attributes = FileAttributes.Archive };
        _dirs[dir].Add(e);
        var text = new IndexText(rawPages.Select(IndexText.Clean).ToArray(), ContentTypes.Extension(path) == ".pdf", false, TextState.Indexed, null);
        _reader.Texts[path] = text;
        _store.UpsertMeta(path, e);
        _store.SetText(path, text, null, false, e);
        return path;
    }

    /// <summary>Alles angelegt: das Dateisystem aus den Ordnern, der Suchort vollständig.</summary>
    void Ready()
    {
        foreach ((string dir, List<FileEntry> entries) in _dirs) _fs.AddDir(dir, [.. entries]);
        _store.SetRootState(_root, complete: true, reachable: true);
    }

    SearchEngine Engine() => new(_fs, () => _store, _pool, null, () => _settings);

    SearchQuery Q(string text, bool useIndex)
        => new(text, "", NameMode.Pattern, null, 0, SearchWhere.CurrentFolder, [_root], useIndex);

    async Task<(string[] Rows, SearchGaps Gaps)> Run(string text, bool useIndex)
    {
        var hits = new ConcurrentBag<SearchHit>();
        var gaps = new SearchGaps();
        await Engine().RunAsync(Q(text, useIndex), chunk => { foreach (SearchHit h in chunk) hits.Add(h); }, gaps, Ct)
            .WaitAsync(TimeSpan.FromSeconds(60), Ct);
        return (hits.OrderBy(h => h.Path, StringComparer.OrdinalIgnoreCase)
            .Select(h => h.Path + " | " + h.Hit?.Page + " | " + h.Hit?.Text + " | " + string.Join(",", h.Hit?.Marks.Select(m => m.Start + "+" + m.Length) ?? []))
            .ToArray(), gaps);
    }

    /// <summary>Mit und ohne Index dieselben Treffer (samt Fundstelle); mit Index nie ein Fehler. Gibt die Pfade zurück.</summary>
    async Task<string[]> Same(string text)
    {
        (string[] withIndex, SearchGaps g1) = await Run(text, useIndex: true);
        (string[] without, SearchGaps g2) = await Run(text, useIndex: false);
        Assert.True(g1.UsedIndex, text);
        Assert.Empty(g1.Problems);
        Assert.Equal(without, withIndex);
        Assert.Empty(g2.Problems);
        return withIndex.Select(r => FsPath.Name(r[..r.IndexOf(" | ", StringComparison.Ordinal)])).ToArray();
    }

    /// <summary>
    /// Review Focus 4: Suchbegriffe mit Zeichen der FTS5-Syntax – nie ein Syntaxfehler, immer wörtlich gesucht, mit und ohne Index dasselbe.
    /// </summary>
    [Fact]
    public async Task Query_FtsSyntaxCharacters_Literal()
    {
        Doc("Rechnungen/R-1043.pdf", "Rechnung R-1043 für Musterstadt");
        Doc("R1043.pdf", "Rechnung R 1043 und R1043");
        Doc("Logik.txt", "Tom AND Jerry");
        Doc("Near.txt", "Funktion NEAR(a b) im Handbuch");
        Doc("Spalte.txt", "Feld col:wert gesetzt");
        Doc("Zitat.txt", "Er sagte \"a\"b und ging");
        Doc("Stern.txt", "Preis * Menge");
        Doc("Andere.txt", "andere Leute, Klammer ( und Doppelpunkt :");
        Ready();

        Assert.Equal(new[] { "R-1043.pdf" }, await Same("R-1043"));
        Assert.Equal(new[] { "Andere.txt", "Logik.txt", "Near.txt" }, await Same("AND"));   // Wortteil ab 3 Zeichen (auch „Handbuch“), kein Operator
        Assert.Equal(new[] { "Near.txt" }, await Same("NEAR("));
        Assert.Equal(new[] { "Near.txt" }, await Same("\"NEAR(a b)\""));
        Assert.Equal(new[] { "Spalte.txt" }, await Same("col:wert"));
        Assert.Empty(await Same("wert:col"));
        Assert.Equal(new[] { "Near.txt", "Zitat.txt" }, await Same("\"a\"b"));        // Phrase „a“ und Wort „b“, je als ganzes Wort
        Assert.Equal(new[] { "Stern.txt" }, await Same("*"));
        Assert.Empty(await Same("Pre*"));                                               // * ist kein Platzhalter
        Assert.Empty(await Same("Rech*"));
        Assert.Equal(new[] { "R1043.pdf" }, await Same("R1043"));
        foreach (string odd in new[] { "\"", "\"\"", "-", "--", "OR", "NOT", "^R", "R-1043*", "{col}", "a:b:c", "(", ")", "\"NEAR(\"", "'", "\\", "a\"b\"c" })
            await Same(odd);
    }

    /// <summary>
    /// I1: ein Scan, dessen Prüfsumme einen Vermerk „kein Text erkannt“ hat, steht in den Lücken als „Text erkannt – keiner gefunden“, die
    /// übrigen Scans weiter als „ohne Textebene“.
    /// </summary>
    [Fact]
    public async Task Gaps_ScanWithBlankMarker_NoTextFound()
    {
        var ocr = new OcrStore(_t.P("Index/Ocr"));
        string a = Doc("Leer.pdf"), b = Doc("Neu.pdf");
        foreach ((string path, string sha) in new[] { (a, new string('a', 64)), (b, new string('b', 64)) })
        {
            var e = new FileEntry { Name = FsPath.Name(path), Kind = EntryKind.File, Size = 100, ModifiedUtc = March, Attributes = FileAttributes.Archive };
            _store.SetText(path, new IndexText([], true, false, TextState.NoTextLayer, "Scan"), sha, false, e);
        }
        ocr.WriteBlank(new string('a', 64), "deu+eng");
        Ready();
        var gaps = new SearchGaps();
        var engine = new SearchEngine(_fs, () => _store, _pool, null, () => _settings, ocr: () => ocr);

        await engine.RunAsync(Q("Rechnung", useIndex: true), _ => { }, gaps, Ct).WaitAsync(TimeSpan.FromSeconds(60), Ct);

        Assert.Equal(new[] { a }, gaps.ByReason[GapReason.NoTextFound]);
        Assert.Equal(new[] { b }, gaps.ByReason[GapReason.NoTextLayer]);
    }
    /// <summary>F3: eine Phrase über einen Zeilenwechsel (PDF-Text) findet der Index genauso wie die Suche ohne Index.</summary>
    [Fact]
    public async Task Phrase_AcrossLineBreak_SameWithAndWithoutIndex()
    {
        Doc("Vertrag.pdf", "Die Kündigungsfrist beträgt\ndrei Monate zum Quartalsende");
        Doc("Andere.pdf", "Die Kündigungsfrist beträgt sechs Wochen; drei Monate Probezeit");
        Doc("Kurz.pdf", "gilt ab\r\n  2024");
        Ready();

        Assert.Equal(new[] { "Vertrag.pdf" }, await Same("\"beträgt drei Monate\""));
        Assert.Equal(new[] { "Andere.pdf", "Vertrag.pdf" }, await Same("beträgt drei Monate"));
        Assert.Equal(new[] { "Kurz.pdf" }, await Same("\"ab 2024\""));
        Assert.Equal(new[] { "Kurz.pdf" }, await Same("\"gilt ab\""));
    }

    /// <summary>F4: weicher Trennstrich und zerlegter Umlaut – im Text wie in der Anfrage – finden mit und ohne Index dasselbe.</summary>
    [Fact]
    public async Task Match_SoftHyphenAndDecomposedUmlaut_SameWithAndWithoutIndex()
    {
        Doc("Trenn.pdf", "Die Kün\u00ADdigungs\u00ADfrist läuft");
        Doc("Zerlegt.pdf", "Zahlung an Müller und Kündigung");
        Doc("Ae.pdf", "Kuendigung bei Mueller");
        Ready();

        Assert.Equal(new[] { "Trenn.pdf", "Zerlegt.pdf" }, await Same("Kündigung"));
        Assert.Equal(new[] { "Trenn.pdf", "Zerlegt.pdf" }, await Same("Kündigung"));
        Assert.Equal(new[] { "Trenn.pdf" }, await Same("Kün\u00ADdigungs\u00ADfrist"));
        Assert.Equal(new[] { "Zerlegt.pdf" }, await Same("MÜLLER"));
        Assert.Equal(new[] { "Ae.pdf" }, await Same("Mueller"));                       // ä ≠ ae
    }

    /// <summary>
    /// 1 000 erzeugte Dokumente direkt im Index: der Suchlauf mit Index liefert für viele Anfragen genau die Dokumente, die der Matcher über
    /// alle Texte findet – und dieselben wie ohne Index.
    /// </summary>
    [Fact]
    public async Task IndexSearch_SameResultsAsMatcher_OnGeneratedData()
    {
        string[] words = ["Rechnung", "Vertrag", "Kündigung", "Musterstadt", "Änderung", "Miete", "ab", "zu", "R-1043", "Frist", "Angebot",
            "Mahnung", "Zahlung", "Konto", "an", "im", "Quartal", "Steuer", "Beleg", "Lieferung"];
        var rnd = new Random(4711);
        var docs = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        _store.Batch(() =>
        {
            for (int i = 0; i < 1000; i++)
            {
                int pages = 1 + rnd.Next(3);
                var text = new string[pages];
                for (int p = 0; p < pages; p++)
                    text[p] = string.Join("", Enumerable.Range(0, 5 + rnd.Next(30)).Select(_ => words[rnd.Next(words.Length)] + (rnd.Next(6) == 0 ? "\n" : " ")));
                string rel = "Ordner" + (i % 7) + "/Dok" + i.ToString("D4") + (i % 3 == 0 ? ".docx" : ".pdf");
                docs[Doc(rel, text)] = text.Select(IndexText.Clean).ToArray();
            }
        });
        Ready();

        string[] queries = ["Rechnung", "rechnung vertrag", "\"Vertrag Kündigung\"", "ab", "\"ab zu\"", "Miete oder Konto", "-Rechnung",
            "Musterstadt -Mahnung", "R-1043", "ünd", "\"Frist Angebot\" Steuer", "an im", "kündigung oder \"zu ab\"", "Lieferung Beleg Zahlung Quartal"];
        foreach (string text in queries)
        {
            TextQuery q = TextQuery.Parse(text, "de");
            string[] expected = docs.Where(d => TextMatcher.Matches(q, d.Value)).Select(d => d.Key).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            (string[] rows, SearchGaps gaps) = await Run(text, useIndex: true);
            string[] found = rows.Select(r => r[..r.IndexOf(" | ", StringComparison.Ordinal)]).ToArray();
            Assert.Equal(expected, found);
            Assert.Equal(0, gaps.Count);
            Assert.True(gaps.UsedIndex);
        }
        foreach (string text in queries.Take(4))
        {
            (string[] a, _) = await Run(text, useIndex: true);
            (string[] b, _) = await Run(text, useIndex: false);
            Assert.Equal(a, b);
        }
    }
}
