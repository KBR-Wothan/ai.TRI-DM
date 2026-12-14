using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Core.Tests;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Aitri;

/// <summary>
/// Die MCP-Werkzeuge <c>search</c> und <c>read_text</c> gegen einen echten SQLite-Index, den sie – wie der Infobereich – nur lesend öffnen,
/// während ein anderer (das Hauptfenster) ihn schreibt: dieselben Treffer wie die Suche des Hauptfensters (Alt+F7), Text aus dem Index nur, wenn
/// Größe und Zeit noch passen.
/// </summary>
public sealed class McpIndexSearchTests : IAsyncLifetime
{
    static readonly DateTime March = new(2026, 3, 1, 8, 0, 0, DateTimeKind.Utc);
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    readonly TempTree _t = new("aitri-mcpindex-");
    readonly FakeFileSystem _fs = new();
    readonly MemReader _reader = new();
    readonly SearchSettings _settings = new();
    readonly string _root = Path.Combine(Path.GetTempPath(), "aitri-fake-mcpindex", "Archiv");
    readonly Dictionary<string, List<FileEntry>> _dirs = new(StringComparer.OrdinalIgnoreCase);
    ReaderPool _pool = null!;
    IndexStore _writer = null!;
    IndexStore? _reader2;

    public ValueTask InitializeAsync()
    {
        L.Init("de");
        _pool = new ReaderPool(_ => _reader);
        _writer = IndexStore.Open(new IndexPlace(_t.P("Index"), false), _fs, writer: true, out _)!;
        _writer.AddRoot(_root, []);
        _settings.Locations.Add(new SearchLocation { Path = _root });
        _dirs[_root] = [];
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _pool.DisposeAsync();
        _reader2?.Dispose();
        _writer.Dispose();
        SqliteConnection.ClearAllPools();
        _t.Dispose();
    }

    sealed class MemReader : IIndexTextReader
    {
        public ConcurrentDictionary<string, IndexText> Texts { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<IndexText> ReadAsync(string path, CancellationToken ct)
            => Task.FromResult(Texts.TryGetValue(path, out IndexText? t) ? t : new IndexText([], true, false, TextState.Unreadable, "fehlt"));
    }

    FileEntry Doc(string rel, params string[] pages)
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
        var text = new IndexText(pages.Select(IndexText.Clean).ToArray(), ContentTypes.Extension(path) == ".pdf", false, TextState.Indexed, null);
        _reader.Texts[path] = text;
        _writer.UpsertMeta(path, e);
        _writer.SetText(path, text, null, false, e);
        return e;
    }

    /// <summary>Dateisystem fertig, Suchort vollständig; dann öffnet „der Infobereich“ den Index nur lesend.</summary>
    void Ready()
    {
        foreach ((string dir, List<FileEntry> entries) in _dirs) _fs.AddDir(dir, [.. entries]);
        _writer.SetRootState(_root, complete: true, reachable: true);
        _reader2 = IndexStore.Open(new IndexPlace(_t.P("Index"), false), _fs, writer: false, out string? notice);
        Assert.Null(notice);
        Assert.NotNull(_reader2);
        Assert.False(_reader2!.IsWriter);
    }

    IMcpTool Tool(string name)
        => FileTools.Create(new McpFiles(new FakePlatform(_fs), () => _reader2, _pool, () => _settings, null, SystemClock.Instance)).Single(t => t.Name == name);

    async Task<JsonObject> Call(string tool, object args)
    {
        var mcp = new McpSettings { Enabled = true, Shares = [new McpShare { Path = _root, Name = "Archiv" }] };
        using JsonDocument d = JsonDocument.Parse(JsonSerializer.Serialize(args));
        ToolOutcome o = await Tool(tool).CallAsync(d.RootElement.Clone(), new McpCall("Test", mcp, Ct));
        Assert.False(o.IsError, o.Result.ToJsonString());
        return Assert.IsType<JsonObject>(o.Result);
    }

    async Task<string[]> AltF7(string text, string name)
    {
        var hits = new ConcurrentBag<string>();
        var gaps = new SearchGaps();
        await new SearchEngine(_fs, () => _writer, _pool, null, () => _settings)
            .RunAsync(new SearchQuery(text, name, NameMode.Pattern, null, 0, SearchWhere.CurrentFolder, [_root], true),
                chunk => { foreach (SearchHit h in chunk) hits.Add("Archiv/" + FsPath.RelativeTo(_root, h.Path, _fs.NameComparer)!.Replace('\\', '/') + " | " + h.Hit?.Page + " | " + h.Hit?.Text); },
                gaps, Ct).WaitAsync(TimeSpan.FromSeconds(60), Ct);
        Assert.True(gaps.UsedIndex);
        return hits.OrderBy(h => h, StringComparer.Ordinal).ToArray();
    }

    static string[] Rows(JsonObject r)
        => r["hits"]!.AsArray().Select(h => (string)h!["path"]! + " | " + (int?)h["page"] + " | " + (string?)h["snippet"]).OrderBy(h => h, StringComparer.Ordinal).ToArray();

    [Fact]
    public async Task McpSearch_ReadOnlyIndex_SameHitsAsAltF7()
    {
        Doc("2025/R-1043.pdf", "Rechnung Nr. 1043", "Musterstadt, Betrag 120,00 EUR");
        Doc("2025/R-1044.pdf", "Rechnung Nr. 1044 aus Musterstadt");
        Doc("2024/Brief.txt", "Gruss aus Musterdorf");
        Doc("Notiz.md", "Musterstadt (Notiz)");
        Ready();

        foreach ((string text, string name) in new[] { ("Musterstadt", ""), ("Rechnung", "R-1043*"), ("", "*.pdf"), ("\"Nr. 1044\"", "") })
        {
            JsonObject r = await Call("search", new { text, name });
            Assert.True((bool)r["usedIndex"]!, text + name);
            string[] expected = await AltF7(text, name);
            Assert.NotEmpty(expected);
            Assert.Equal(expected, Rows(r));
        }
        Assert.Equal(3, (await Call("search", new { text = "Musterstadt" }))["hits"]!.AsArray().Count);
    }

    [Fact]
    public async Task McpReadText_FromIndexOnlyWhenSizeAndTimeMatch()
    {
        FileEntry e = Doc("2025/R-1043.pdf", "Seite eins", "Seite zwei");
        Ready();
        string path = FsPath.Combine(FsPath.Combine(_root, "2025"), "R-1043.pdf");
        _reader.Texts[path] = new IndexText(["frisch gelesen"], true, false, TextState.Indexed, null);

        JsonObject fromIndex = await Call("read_text", new { path = "Archiv/2025/R-1043.pdf" });
        Assert.Equal("Seite eins\fSeite zwei", (string)fromIndex["text"]!);
        Assert.Equal(2, (int)fromIndex["pages"]!);

        e.ModifiedUtc = March.AddMinutes(1);   // geändert seit dem Index: frisch lesen
        Assert.Equal("frisch gelesen", (string)(await Call("read_text", new { path = "Archiv/2025/R-1043.pdf" }))["text"]!);
    }
}
