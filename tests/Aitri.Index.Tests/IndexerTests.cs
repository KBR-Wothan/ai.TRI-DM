using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Core.Tests;
using Aitri.Platform.Windows;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Aitri;

/// <summary>
/// Der Indexer (Konzept 5.2) gegen einen echten SQLite-Index und ein Dateisystem im Speicher: Erstaufbau mit Fortschritt und Anhalten,
/// Überwachung, Abgleich beim Start und alle 15 Minuten (die Uhr treibt der Test, nie wird echt gewartet), nicht erreichbare Suchorte,
/// erkannte Texte. Dokumenttext liest ein Leser im Speicher über den <see cref="ReaderPool"/>.
/// </summary>
public sealed class IndexerTests : IAsyncLifetime
{
    static readonly DateTime March = new(2026, 3, 1, 8, 0, 0, DateTimeKind.Utc);
    static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    readonly TempTree _t = new("aitri-indexer-");
    readonly FakeFileSystem _fs = new();
    readonly FakeShell _shell = new();
    readonly FakeClock _clock = new(new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc)) { HoldDelays = true };
    readonly FakeTextReader _reader = new();
    readonly ConcurrentQueue<bool> _lowPriority = new();
    readonly SearchSettings _settings = new();
    readonly List<Indexer> _indexers = [];
    readonly string _root = Path.Combine(Path.GetTempPath(), "aitri-fake-index", "Archiv");
    readonly string _root2 = Path.Combine(Path.GetTempPath(), "aitri-fake-index", "Lokal");
    IPlatform _platform;
    ReaderPool _pool = null!;
    IndexPlace _place = null!;
    IndexStore _store = null!;
    OcrStore _ocr = null!;

    public IndexerTests() => _platform = new FakePlatform(_fs, _shell);

    public ValueTask InitializeAsync()
    {
        _pool = new ReaderPool(low =>
        {
            _lowPriority.Enqueue(low);
            return _reader;
        });
        _place = new IndexPlace(_t.P("Index"), false);
        _store = IndexStore.Open(_place, _fs, writer: true, out _)!;
        _ocr = new OcrStore(_place.OcrDir);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (Indexer ix in _indexers) await ix.DisposeAsync();
        await _pool.DisposeAsync();
        _store.Dispose();
        SqliteConnection.ClearAllPools();
        _t.Dispose();
    }

    // ---- Hilfen ----

    string P(params string[] parts) => parts.Aggregate(_root, FsPath.Combine);

    static FileEntry F(string name, long size = 100, DateTime? modified = null)
        => new() { Name = name, Kind = EntryKind.File, Size = size, ModifiedUtc = modified ?? March, Attributes = FileAttributes.Archive };

    static FileEntry D(string name) => FakeFileSystem.Dir(name);

    /// <summary>Der Suchort steht in den Einstellungen (sie sind maßgeblich).</summary>
    SearchLocation Locate(string root, params string[] excluded)
    {
        var l = new SearchLocation { Path = root, Excluded = [.. excluded] };
        _settings.Locations.Add(l);
        return l;
    }

    Indexer NewIndexer(IndexStore? store = null)
    {
        var ix = new Indexer(store ?? _store, _platform, _pool, _ocr, _clock, () => _settings);
        _indexers.Add(ix);
        return ix;
    }

    async Task Stop(Indexer ix)
    {
        await ix.DisposeAsync();
        _indexers.Remove(ix);
    }

    static async Task Until(Func<bool> done, string what)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            if (sw.Elapsed > Wait) throw new TimeoutException("Nicht erreicht: " + what);
            await Task.Delay(5, Ct);
        }
    }

    /// <summary>Sobald jemand diese Zeit wartet, stellt der Test die Uhr vor (nie echtes Warten).</summary>
    async Task AdvanceWhenWaiting(TimeSpan t)
    {
        await Until(() => _clock.Waiting(t) > 0, "Wartezeit " + t);
        _clock.Advance(t);
    }

    IndexedFile? Entry(string path) => EntryUnder(_root, path);

    IndexedFile? EntryUnder(string root, string path) => _store.FilesUnder(root, Ct).FirstOrDefault(f => _fs.NameComparer.Equals(f.Path, path));

    /// <summary>Ids der gespeicherten Seiten einer Datei – neu geschrieben, wenn sie sich ändern.</summary>
    long[] PageIds(string path)
    {
        long id = Entry(path)!.Id;
        using SqliteConnection c = IndexDb.Open(_place.DbFile, readOnly: true);
        c.CreateCollation(@"aitri", (a, b) => _fs.NameComparer.Compare(a, b));
        using SqliteCommand cmd = c.CreateCommand();
        cmd.CommandText = @"SELECT id FROM pages WHERE file_id = $f ORDER BY id";
        cmd.Parameters.AddWithValue(@"$f", id);
        var ids = new List<long>();
        using SqliteDataReader r = cmd.ExecuteReader();
        while (r.Read()) ids.Add(r.GetInt64(0));
        return [.. ids];
    }

    string[] Paths() => _store.FilesUnder(_root, Ct).Select(f => f.Path).ToArray();

    static IndexText Text(params string[] pages) => new(pages, Paged: true, Truncated: false, TextState.Indexed, null);

    static string Sha(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    /// <summary>Liest „Text“ aus einer Tabelle (Vorgabe: „Text von {Name}“); einzelne Dateien warten auf ein Tor.</summary>
    sealed class FakeTextReader : IIndexTextReader
    {
        readonly ConcurrentDictionary<string, IndexText> _texts = new(StringComparer.OrdinalIgnoreCase);
        readonly ConcurrentDictionary<string, ManualResetEventSlim> _gates = new(StringComparer.OrdinalIgnoreCase);
        int _active, _max;

        public ConcurrentQueue<string> Calls { get; } = new();
        public int Active => Volatile.Read(ref _active);
        public int MaxActive => Volatile.Read(ref _max);
        public Func<string, IndexText>? Read { get; set; }

        public void Set(string path, IndexText t) => _texts[path] = t;

        public void Block(params string[] paths)
        {
            foreach (string p in paths) _gates[p] = new ManualResetEventSlim(false);
        }

        public void Release(string path)
        {
            if (_gates.TryGetValue(path, out ManualResetEventSlim? g)) g.Set();
        }

        public void ReleaseAll()
        {
            foreach (ManualResetEventSlim g in _gates.Values) g.Set();
        }

        public int CallsFor(string path) => Calls.Count(c => string.Equals(c, path, StringComparison.OrdinalIgnoreCase));

        public async Task<IndexText> ReadAsync(string path, CancellationToken ct)
        {
            int now = Interlocked.Increment(ref _active);
            int seen;
            while (now > (seen = Volatile.Read(ref _max)) && Interlocked.CompareExchange(ref _max, now, seen) != seen) { }
            Calls.Enqueue(path);
            try
            {
                if (_gates.TryGetValue(path, out ManualResetEventSlim? g)) await Task.Run(() => g.Wait(ct), ct);
                if (Read != null) return Read(path);
                return _texts.TryGetValue(path, out IndexText? t) ? t : Text("Text von " + FsPath.Name(path));
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }
    }

    /// <summary>Plattform mit echtem Dateisystem und Überwachung von Hand.</summary>
    sealed class RealFsPlatform(IFileSystem fs, IShell shell) : IPlatform
    {
        public IFileSystem Fs => fs;
        public IShell Shell => shell;
        public ISecretStore Secrets { get; } = new MemorySecretStore();
        public IProcessLauncher Processes { get; } = new NoProcessLauncher();
        public ISystemIntegration Integration { get; } = new MemorySystemIntegration();
        public IEverything? Everything => null;
        public IVolumeWatcher Volumes => NullVolumeWatcher.Instance;
    }

    // ---- Erstaufbau ----

    /// <summary>
    /// Erstaufbau nach dem Hinzufügen: alle Dateien mit Metadaten (versteckte Ordner übersprungen), Text für PDF, docx und Textdateien – über
    /// den Pool mit niedriger Priorität –, Formate ohne Leser als „nicht unterstützt“, alles übrige ohne Text. Vollständig erst nach dem letzten
    /// Text; danach wird der Suchort überwacht.
    /// </summary>
    [Fact]
    public async Task FirstBuild_MetadataAllFiles_TextForPdfDocx_UnsupportedMarked()
    {
        _fs.AddDir(_root, F("R-1043.pdf"), F("Brief.docx"), F("Beleg.jpg"), F("Alt.doc"), F("Notiz.txt"), D("Sub"),
            new FileEntry { Name = ".intern", Kind = EntryKind.Directory, IsHidden = true });
        _fs.AddDir(P("Sub"), F("R-2000.pdf"));
        _fs.AddDir(P(".intern"), F("geheim.pdf"));
        SearchLocation loc = Locate(_root);
        Indexer ix = NewIndexer();

        await ix.AddLocationAsync(loc);
        await Until(() => _store.RootOf(_root) is { Complete: true }, "Erstaufbau");

        Assert.Equal(new[] { P("Alt.doc"), P("Beleg.jpg"), P("Brief.docx"), P("Notiz.txt"), P("R-1043.pdf"), P("Sub", "R-2000.pdf") }.Order(),
            Paths().Order());
        Assert.Equal(TextState.Indexed, Entry(P("R-1043.pdf"))!.State);
        Assert.Equal(TextState.Indexed, Entry(P("Brief.docx"))!.State);
        Assert.Equal(TextState.Indexed, Entry(P("Notiz.txt"))!.State);
        Assert.Equal(TextState.Indexed, Entry(P("Sub", "R-2000.pdf"))!.State);
        Assert.Equal(TextState.None, Entry(P("Beleg.jpg"))!.State);
        Assert.Equal(TextState.Unsupported, Entry(P("Alt.doc"))!.State);
        Assert.Equal(new[] { "Text von R-1043.pdf" }, _store.PageTexts(P("R-1043.pdf")));
        // gelesen nur Dokumente mit Text für den Index, jedes einmal, mit niedriger Priorität
        Assert.Equal(new[] { P("Brief.docx"), P("Notiz.txt"), P("R-1043.pdf"), P("Sub", "R-2000.pdf") }.Order(), _reader.Calls.Order());
        Assert.NotEmpty(_lowPriority);
        Assert.All(_lowPriority, Assert.True);
        IndexRoot root = _store.RootOf(_root)!;
        Assert.True(root.Reachable);
        Assert.Equal(6, root.Files);
        Assert.Equal(4, root.Documents);                            // mit Text für den Index (Alt.doc: nicht unterstützt)
        Assert.Equal(0, root.Pending);
        Assert.Single(_shell.TreeWatchers, w => w.Dir == _root && !w.Disposed);
        Assert.False(ix.Progress.Running);
    }

    /// <summary>
    /// „Index: n von m“: gezählt werden die Dokumente; Anhalten lässt laufende Dateien fertig lesen und beginnt keine neue, Fortsetzen macht
    /// weiter. Höchstens zwei Dateien zugleich.
    /// </summary>
    [Fact]
    public async Task FirstBuild_ProgressCounts_PauseResume()
    {
        _fs.AddDir(_root, F("a.pdf"), F("b.pdf"), F("c.pdf"), F("d.pdf"));
        string[] docs = [P("a.pdf"), P("b.pdf"), P("c.pdf"), P("d.pdf")];
        _reader.Block(docs);
        Locate(_root);
        Indexer ix = NewIndexer();
        int changed = 0;
        ix.Changed += () => Interlocked.Increment(ref changed);

        Task run = ix.ReconcileAsync(null, Ct);
        await Until(() => _reader.Active == 2, "zwei Dateien in Arbeit");
        IndexProgress p = ix.Progress;
        Assert.True(p.Running);
        Assert.False(p.Paused);
        Assert.Equal(0, p.Done);
        Assert.Equal(4, p.Total);
        Assert.Equal(_root, p.Root);

        ix.Pause();
        Assert.True(ix.Progress.Paused);
        string[] first = [.. _reader.Calls];
        Assert.Equal(2, first.Length);
        _reader.Release(first[0]);
        await Until(() => ix.Progress.Done == 1, "erste Datei fertig");
        _reader.Release(first[1]);
        await Until(() => ix.Progress.Done == 2, "zweite Datei fertig");
        await Task.Delay(100, Ct);
        Assert.Equal(2, _reader.Calls.Count);                   // angehalten: keine neue Datei
        Assert.True(ix.Progress.Running);
        Assert.False(run.IsCompleted);
        Assert.False(_store.RootOf(_root)!.Complete);

        ix.Resume();
        Assert.False(ix.Progress.Paused);
        await Until(() => _reader.Calls.Count == 4, "weiter nach dem Fortsetzen");
        _reader.ReleaseAll();
        await run.WaitAsync(Wait, Ct);

        p = ix.Progress;
        Assert.False(p.Running);
        Assert.Equal(4, p.Done);
        Assert.Equal(4, p.Total);
        Assert.True(_store.RootOf(_root)!.Complete);
        Assert.InRange(_reader.MaxActive, 1, 2);
        Assert.True(changed > 0);
    }

    /// <summary>Während des Erstaufbaus ist schon gelesener Text findbar – auch für ein anderes Fenster –, der Suchort aber unvollständig.</summary>
    [Fact]
    public async Task FirstBuild_SearchPossibleWhileIncomplete()
    {
        _fs.AddDir(_root, F("R-1.pdf"), F("R-2.pdf"), F("Z.pdf"));
        _reader.Set(P("R-1.pdf"), Text("Rechnung aus Musterstadt"));
        _reader.Block(P("Z.pdf"));
        Locate(_root);
        Indexer ix = NewIndexer();

        Task run = ix.ReconcileAsync(null, Ct);
        await Until(() => _store.PageTexts(P("R-1.pdf")) != null && _store.PageTexts(P("R-2.pdf")) != null, "zwei Texte gelesen");
        IndexRoot root = _store.RootOf(_root)!;
        Assert.False(root.Complete);
        Assert.Equal(1, root.Pending);
        using (IndexStore other = IndexStore.Open(_place, _fs, writer: false, out _)!)
        {
            IndexedFile r1 = other.FilesUnder(_root, Ct).Single(f => f.Path == P("R-1.pdf"));
            Assert.Equal(new[] { r1.Id }, other.FilesContaining("Musterstadt", [], Ct));
            Assert.False(other.RootOf(_root)!.Complete);
        }
        Assert.False(run.IsCompleted);

        _reader.Release(P("Z.pdf"));
        await run.WaitAsync(Wait, Ct);
        Assert.True(_store.RootOf(_root)!.Complete);
    }

    // ---- Überwachung ----

    /// <summary>Geändert → neu gelesen, gelöscht → entfernt, umbenannt und verschoben → nachgeführt (Text bleibt, nicht neu gelesen); gebündelt nach 2 s.</summary>
    [Fact]
    public async Task Watch_Changed_Reread_Deleted_Removed_Renamed_Moved()
    {
        _fs.AddDir(_root, F("a.pdf"), F("b.pdf"), F("x.pdf"), F("z.pdf"), D("Sub"));
        _fs.AddDir(P("Sub"));
        Locate(_root);
        Indexer ix = NewIndexer();
        await ix.ReconcileAsync(null, Ct);
        FakeDirWatcher w = _shell.TreeWatchers.Single(x => x.Dir == _root);
        Assert.Equal(new[] { "Text von x.pdf" }, _store.PageTexts(P("x.pdf")));

        _reader.Set(P("a.pdf"), Text("neu"));
        _fs.AddDir(_root, F("a.pdf", 200), F("y.pdf"), D("Sub"));
        _fs.AddDir(P("Sub"), F("z.pdf"));
        w.Raise(new DirChange(DirChangeKind.Changed, "a.pdf", null));
        w.Raise(new DirChange(DirChangeKind.Deleted, "b.pdf", null),
            new DirChange(DirChangeKind.Renamed, "y.pdf", "x.pdf"),
            new DirChange(DirChangeKind.Renamed, Path.Combine("Sub", "z.pdf"), "z.pdf"));
        await Task.Delay(50, Ct);
        Assert.Equal(new[] { "Text von a.pdf" }, _store.PageTexts(P("a.pdf")));   // gebündelt: erst nach 2 s
        await AdvanceWhenWaiting(Indexer.WatchDelay);

        await Until(() => _store.PageTexts(P("a.pdf")) is ["neu"], "geänderte Datei neu gelesen");
        await Until(() => Paths().Order().SequenceEqual(new[] { P("a.pdf"), P("Sub", "z.pdf"), P("y.pdf") }.Order()), "nachgeführt");
        Assert.Equal(200, Entry(P("a.pdf"))!.Entry.Size);
        Assert.Equal(new[] { "Text von x.pdf" }, _store.PageTexts(P("y.pdf")));   // Text mitgenommen …
        Assert.Equal(new[] { "Text von z.pdf" }, _store.PageTexts(P("Sub", "z.pdf")));
        Assert.Equal(0, _reader.CallsFor(P("y.pdf")));                                // … nicht neu gelesen
        Assert.Equal(0, _reader.CallsFor(P("Sub", "z.pdf")));
        Assert.Equal(2, _reader.CallsFor(P("a.pdf")));
    }

    /// <summary>Überlauf der Überwachung: der Suchort wird abgeglichen (neue Dateien aufgenommen, verschwundene entfernt).</summary>
    [Fact]
    public async Task Watch_Overflow_ReconcilesRoot()
    {
        _fs.AddDir(_root, F("a.pdf"), F("b.pdf"));
        Locate(_root);
        Indexer ix = NewIndexer();
        await ix.ReconcileAsync(null, Ct);
        FakeDirWatcher w = _shell.TreeWatchers.Single(x => x.Dir == _root);

        _fs.AddDir(_root, F("b.pdf"), F("n.pdf"));                 // ohne einzelne Meldungen
        w.Raise(new DirChange(DirChangeKind.Overflow, "", null));
        await AdvanceWhenWaiting(Indexer.WatchDelay);

        await Until(() => _store.PageTexts(P("n.pdf")) != null && Entry(P("a.pdf")) == null, "Abgleich nach Überlauf");
        Assert.Equal(new[] { P("b.pdf"), P("n.pdf") }, Paths().Order());
    }

    /// <summary>
    /// I2: lässt sich ein gemeldeter Ordner gerade nicht fragen (Netz weg, Zugriff verweigert), ist er nicht „gelöscht“: nichts darunter wird
    /// entfernt, die Texte bleiben – der Suchort wird abgeglichen (dort gelten die Regeln für nicht erreichbare Orte). Nur „nicht gefunden“
    /// entfernt.
    /// </summary>
    [Fact]
    public async Task Watch_StatFails_NothingRemoved()
    {
        _fs.AddDir(_root, D("Sub"), F("weg.pdf"));
        _fs.AddDir(P("Sub"), F("a.pdf"), F("b.pdf"));
        Locate(_root);
        Indexer ix = NewIndexer();
        await ix.ReconcileAsync(null, Ct);
        FakeDirWatcher w = _shell.TreeWatchers.Single(x => x.Dir == _root);
        var walks = 0;
        _fs.Reading = dir => { if (dir == _root) Interlocked.Increment(ref walks); };

        _fs.StatThrowsFor = "Sub";                                   // Ordner gerade nicht abfragbar (Zugriff verweigert)
        _fs.AddDir(_root, D("Sub"), F("neu.pdf"));                   // weg.pdf wirklich gelöscht, neu.pdf dazu
        _fs.AddDir(P("Sub"), F("a.pdf"), F("c.pdf"));                // b.pdf heißt jetzt c.pdf
        w.Raise(new DirChange(DirChangeKind.Changed, "Sub", null),
            new DirChange(DirChangeKind.Renamed, Path.Combine("Sub", "c.pdf"), Path.Combine("Sub", "b.pdf")),
            new DirChange(DirChangeKind.Changed, "weg.pdf", null),
            new DirChange(DirChangeKind.Created, "neu.pdf", null));
        await AdvanceWhenWaiting(Indexer.WatchDelay);

        await Until(() => Entry(P("neu.pdf")) != null, "Bündel übernommen");
        Assert.NotNull(Entry(P("Sub", "a.pdf")));                   // nichts unter dem Ordner entfernt
        Assert.Equal(new[] { "Text von a.pdf" }, _store.PageTexts(P("Sub", "a.pdf")));
        Assert.Equal(new[] { "Text von b.pdf" }, _store.PageTexts(P("Sub", "c.pdf")));   // umbenannt: nachgeführt, Text behalten
        Assert.Null(Entry(P("weg.pdf")));                           // „nicht gefunden“: entfernt
        await Until(() => Volatile.Read(ref walks) > 0, "Abgleich des Suchorts nach dem Fehler");
        await Until(() => !ix.Progress.Running, "Abgleich fertig");
        Assert.Equal(new[] { P("neu.pdf"), P("Sub", "a.pdf"), P("Sub", "c.pdf") }, Paths().Order());
        Assert.Equal(1, _reader.CallsFor(P("Sub", "a.pdf")));        // Texte behalten, nicht neu gelesen
        _fs.StatThrowsFor = null;
    }

    /// <summary>
    /// M2: meldet die Überwachung einen Fehler (Überlauf oder Ordner nicht mehr erreichbar – danach meldet FileSystemWatcher nichts mehr), wird
    /// sie neu angelegt, solange der Suchort erreichbar ist, und der Suchort abgeglichen.
    /// </summary>
    [Fact]
    public async Task Watch_Error_WatcherRecreatedAndReconciled()
    {
        _fs.AddDir(_root, F("a.pdf"));
        Locate(_root);
        Indexer ix = NewIndexer();
        await ix.ReconcileAsync(null, Ct);
        FakeDirWatcher first = _shell.TreeWatchers.Single(x => x.Dir == _root);

        _fs.AddDir(_root, F("a.pdf"), F("n.pdf"));
        first.Raise(new DirChange(DirChangeKind.Overflow, "", null));
        await AdvanceWhenWaiting(Indexer.WatchDelay);

        await Until(() => _shell.TreeWatchers.Length == 2 && Entry(P("n.pdf")) != null, "neue Überwachung und Abgleich");
        Assert.True(first.Disposed);
        FakeDirWatcher second = _shell.TreeWatchers[^1];
        Assert.False(second.Disposed);
        Assert.Equal(_root, second.Dir);

        // die neue Überwachung wirkt
        _fs.AddDir(_root, F("a.pdf"), F("n.pdf"), F("m.pdf"));
        second.Raise(new DirChange(DirChangeKind.Created, "m.pdf", null));
        await AdvanceWhenWaiting(Indexer.WatchDelay);
        await Until(() => Entry(P("m.pdf")) != null, "Meldung der neuen Überwachung");
    }

    /// <summary>
    /// Verschwindet die Wurzel selbst (Laufwerksbuchstabe eines Netzlaufwerks weg – Windows meldet dann „nicht gefunden“ statt „Netz weg“), ist
    /// eine gemeldete Datei nicht „gelöscht“: nichts wird entfernt, der Suchort wird abgeglichen und gilt als nicht erreichbar.
    /// </summary>
    [Fact]
    public async Task Watch_RootVanished_FileNotFound_NothingRemoved()
    {
        _fs.AddDir(_root, F("a.pdf"), F("b.pdf"), D("Sub"));
        _fs.AddDir(P("Sub"), F("c.pdf"));
        Locate(_root);
        Indexer ix = NewIndexer();
        await ix.ReconcileAsync(null, Ct);
        FakeDirWatcher w = _shell.TreeWatchers.Single(x => x.Dir == _root);

        _fs.RemoveDir(_root);                                        // Wurzel weg: jeder Stat darunter sagt „nicht gefunden“
        _fs.RemoveDir(P("Sub"));
        w.Raise(new DirChange(DirChangeKind.Changed, "a.pdf", null),
            new DirChange(DirChangeKind.Created, Path.Combine("Sub", "c.pdf"), null));
        await AdvanceWhenWaiting(Indexer.WatchDelay);

        await Until(() => _store.RootOf(_root) is { Reachable: false }, "Suchort nicht erreichbar");
        await Until(() => !ix.Progress.Running, "Abgleich fertig");
        Assert.Equal(new[] { P("a.pdf"), P("b.pdf"), P("Sub", "c.pdf") }, Paths().Order());   // nichts entfernt
        Assert.Equal(new[] { "Text von a.pdf" }, _store.PageTexts(P("a.pdf")));
    }

    /// <summary>M4: hängt ein Netzlaufwerk beim Übernehmen einer Änderung, werden Änderungen anderer (lokaler) Suchorte trotzdem übernommen.</summary>
    [Fact]
    public async Task Watch_HangingRoot_OtherRootStillApplied()
    {
        _fs.AddDir(_root, F("x.pdf"));
        _fs.AddDir(_root2, F("lokal.pdf"));
        Locate(_root);
        Locate(_root2);
        Indexer ix = NewIndexer();
        await ix.ReconcileAsync(null, Ct);
        FakeDirWatcher net = _shell.TreeWatchers.Single(x => x.Dir == _root), local = _shell.TreeWatchers.Single(x => x.Dir == _root2);

        _fs.AddDir(_root, F("x.pdf", 300));
        _fs.AddDir(_root2, F("lokal.pdf"), F("neu.pdf"));
        using FakeFileSystem.StatBlock hang = _fs.BlockStat(P("x.pdf"));
        net.Raise(new DirChange(DirChangeKind.Changed, "x.pdf", null));
        local.Raise(new DirChange(DirChangeKind.Created, "neu.pdf", null));
        await AdvanceWhenWaiting(Indexer.WatchDelay);

        await Until(() => hang.Entered.IsSet, "Netzlaufwerk hängt");
        await Until(() => EntryUnder(_root2, FsPath.Combine(_root2, "neu.pdf")) != null, "lokale Änderung trotz hängendem Netzlaufwerk");
        hang.Dispose();
        await Until(() => Entry(P("x.pdf"))?.Entry.Size == 300, "hängende Änderung danach übernommen");
    }

    // ---- Abgleich ----

    /// <summary>
    /// Review Focus 1: eine Datei, die an Ort und Stelle geändert wurde, während ai.TRI geschlossen war (gleiche Größe, neue Zeit, die Zeit des
    /// Ordners zurückgesetzt – wie auf NTFS), findet der Abgleich über Größe/Änderungszeit und liest sie neu. Echtes Dateisystem.
    /// </summary>
    [Fact]
    public async Task Reconcile_FileChangedInPlaceWhileClosed_Reread()
    {
        string root = Directory.CreateDirectory(_t.P("Echt/Archiv")).FullName;
        string dir = Directory.CreateDirectory(Path.Combine(root, "Rechnungen")).FullName;
        string file = Path.Combine(dir, "R-1043.pdf");
        File.WriteAllText(file, "alt");
        var fs = new WinFileSystem();
        _platform = new RealFsPlatform(fs, _shell);
        _reader.Read = path => Text(File.ReadAllText(path));
        Locate(root);

        Indexer first = NewIndexer();
        await first.ReconcileAsync(null, Ct);
        Assert.Equal(new[] { "alt" }, _store.PageTexts(file));
        await Stop(first);                                          // ai.TRI geschlossen

        DateTime dirTime = Directory.GetLastWriteTimeUtc(dir);
        DateTime fileTime = File.GetLastWriteTimeUtc(file);
        File.WriteAllText(file, "neu");                             // gleiche Größe
        File.SetLastWriteTimeUtc(file, fileTime.AddHours(1));
        Directory.SetLastWriteTimeUtc(dir, dirTime);                // der Ordner sieht unverändert aus
        Assert.Equal(dirTime, Directory.GetLastWriteTimeUtc(dir));

        Indexer second = NewIndexer();                              // neu gestartet
        await second.ReconcileAsync(null, Ct);
        Assert.Equal(new[] { "neu" }, _store.PageTexts(file));
        Assert.Equal(2, _reader.CallsFor(file));
    }

    /// <summary>Abgleich beim Start und dann alle 15 Minuten über die Uhr: was dazwischen dazukommt, wird aufgenommen.</summary>
    [Fact]
    public async Task Reconcile_EveryFifteenMinutes_FakeClock()
    {
        _fs.AddDir(_root, F("a.pdf"));
        Locate(_root);
        Indexer ix = NewIndexer();
        ix.Start();
        await Until(() => _store.RootOf(_root) is { Complete: true } && _clock.Waiting(Indexer.ReconcileEvery) == 1, "Abgleich beim Start");
        Assert.Equal(TimeSpan.FromMinutes(15), Indexer.ReconcileEvery);

        _fs.AddDir(_root, F("a.pdf"), F("b.pdf"));                 // ohne Überwachungsmeldung (z. B. Netzlaufwerk)
        await Task.Delay(50, Ct);
        Assert.Null(Entry(P("b.pdf")));
        _clock.Advance(Indexer.ReconcileEvery);

        await Until(() => _store.PageTexts(P("b.pdf")) != null, "Abgleich nach 15 Minuten");
        await Until(() => _clock.Waiting(Indexer.ReconcileEvery) == 1, "nächster Abgleich geplant");
    }

    /// <summary>
    /// I1: „Anhalten“ hält nur das Lesen von Dokumenttext an – der Abgleich alle 15 Minuten läuft weiter (neue Dateien, nicht erreichbare
    /// Suchorte, verpasste Änderungen); fortgesetzt, kommen die Texte nach und der Suchort wird vollständig.
    /// </summary>
    [Fact]
    public async Task Reconcile_WhilePaused_StillEveryFifteenMinutes()
    {
        _fs.AddDir(_root, F("a.pdf"));
        Locate(_root);
        Indexer ix = NewIndexer();
        ix.Start();
        await Until(() => _store.RootOf(_root) is { Complete: true } && _clock.Waiting(Indexer.ReconcileEvery) == 1, "Erstaufbau");

        ix.Pause();
        _fs.AddDir(_root, F("a.pdf"), F("b.pdf"));
        _clock.Advance(Indexer.ReconcileEvery);
        await Until(() => Entry(P("b.pdf")) != null && _clock.Waiting(Indexer.ReconcileEvery) == 1, "Abgleich trotz Anhalten, nächster geplant");
        Assert.Equal(TextState.Pending, Entry(P("b.pdf"))!.State);   // Text erst nach dem Fortsetzen
        Assert.Equal(0, _reader.CallsFor(P("b.pdf")));

        _fs.AddDir(_root, F("a.pdf"), F("b.pdf"), F("c.pdf"));
        _clock.Advance(Indexer.ReconcileEvery);
        await Until(() => Entry(P("c.pdf")) != null && _clock.Waiting(Indexer.ReconcileEvery) == 1, "wieder 15 Minuten später");
        Assert.True(ix.Progress.Paused);

        ix.Resume();
        await Until(() => _store.PageTexts(P("b.pdf")) != null && _store.PageTexts(P("c.pdf")) != null, "Texte nach dem Fortsetzen");
        await Until(() => _store.RootOf(_root) is { Complete: true, Pending: 0 }, "vollständig");
    }

    /// <summary>I1: ein langer Rückstau an Dokumenttext (z. B. Dateien, die bis zur Zeitgrenze brauchen) hält den Abgleich alle 15 Minuten nicht auf.</summary>
    [Fact]
    public async Task Reconcile_LongTextBacklog_StillEveryFifteenMinutes()
    {
        _fs.AddDir(_root, F("a.pdf"), F("b.pdf"));
        _reader.Block(P("a.pdf"), P("b.pdf"));                       // das Lesen dauert
        Locate(_root);
        Indexer ix = NewIndexer();
        ix.Start();
        await Until(() => _reader.Active == 2 && _clock.Waiting(Indexer.ReconcileEvery) == 1, "nächster Abgleich geplant, obwohl Texte fehlen");
        Assert.False(_store.RootOf(_root)!.Complete);

        _fs.AddDir(_root, F("a.pdf"), F("b.pdf"), F("c.pdf"));
        _clock.Advance(Indexer.ReconcileEvery);
        await Until(() => Entry(P("c.pdf")) != null && _clock.Waiting(Indexer.ReconcileEvery) == 1, "Abgleich während des Rückstaus");

        _reader.ReleaseAll();
        await Until(() => _store.PageTexts(P("c.pdf")) != null && _store.RootOf(_root) is { Complete: true }, "Rückstau abgearbeitet, vollständig");
    }

    /// <summary>
    /// M3: wartet der Durchlauf auf die Datenbank (Schreibsperre, langsame Platte), ist das kein Stocken des Suchorts – er bleibt erreichbar.
    /// </summary>
    [Fact]
    public async Task Reconcile_SlowStoreWrite_NotUnreachable()
    {
        _fs.AddDir(_root, F("a.pdf"));
        Locate(_root);
        Indexer ix = NewIndexer();
        using var holding = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Thread? blocker = null;
        _fs.Reading = dir =>
        {
            if (dir != _root || blocker != null) return;
            // ein anderer Schreiber hält die Datenbank, während der Durchlauf schreiben will
            blocker = new Thread(() => _store.Batch(() =>
            {
                holding.Set();
                release.Wait(TimeSpan.FromSeconds(30));
            })) { IsBackground = true };
            blocker.Start();
            holding.Wait(TimeSpan.FromSeconds(10));
        };
        try
        {
            Task run = ix.ReconcileAsync(null, Ct);
            await Until(() => holding.IsSet && _clock.Waiting(Indexer.RootTimeout) == 1, "Durchlauf wartet auf die Datenbank");
            for (int i = 0; i < 3; i++)
            {
                await Until(() => _clock.Waiting(Indexer.RootTimeout) == 1, "Wächter wartet");
                _clock.Advance(Indexer.RootTimeout);
                await Task.Delay(30, Ct);
            }
            Assert.False(run.IsCompleted);
            Assert.True(_store.RootOf(_root)!.Reachable);
            release.Set();
            await run.WaitAsync(Wait, Ct);
        }
        finally
        {
            release.Set();
        }
        IndexRoot root = _store.RootOf(_root)!;
        Assert.True(root.Reachable);
        Assert.True(root.Complete);
        Assert.Equal(new[] { "Text von a.pdf" }, _store.PageTexts(P("a.pdf")));
    }

    /// <summary>
    /// Was gelöscht wurde, während ai.TRI geschlossen war, entfernt der Abgleich – nur nicht unter einem Ordner, der sich nicht (ganz) lesen
    /// ließ: dort bleibt alles, und der Suchort gilt als unvollständig.
    /// </summary>
    [Fact]
    public async Task Reconcile_DeletedWhileClosed_Removed()
    {
        _fs.AddDir(_root, F("a.pdf"), F("b.pdf"), D("Sub"), D("Kaputt"), D("Halb"));
        _fs.AddDir(P("Sub"), F("c.pdf"));
        _fs.AddDir(P("Kaputt"), F("d.pdf"));
        _fs.AddDir(P("Halb"), F("e1.pdf"), F("e2.pdf"));
        Locate(_root);
        Indexer first = NewIndexer();
        await first.ReconcileAsync(null, Ct);
        Assert.Equal(6, Paths().Length);
        await Stop(first);

        _fs.AddDir(_root, F("b.pdf"), D("Sub"), D("Kaputt"), D("Halb"));
        _fs.AddDir(P("Sub"));
        _fs.Fail(P("Kaputt"));                                       // nicht lesbar
        _fs.InterruptAfter(P("Halb"), 1, new FsException(FsError.NetworkUnreachable, P("Halb"), "Netz weg"));   // bricht nach e1 ab: e2 ungelesen

        Indexer second = NewIndexer();
        await second.ReconcileAsync(null, Ct);
        Assert.Equal(new[] { P("b.pdf"), P("Halb", "e1.pdf"), P("Halb", "e2.pdf"), P("Kaputt", "d.pdf") }, Paths().Order());
        Assert.False(_store.RootOf(_root)!.Complete);
        Assert.True(_store.RootOf(_root)!.Reachable);
    }

    /// <summary>
    /// Review Focus 2: hängt der Suchort (Stat oder Lesen des Ordners blockiert), gilt er nach 10 s – über die Uhr, nie echt gewartet – als
    /// nicht erreichbar; nichts wird entfernt, die Überwachung endet.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reconcile_HangingRoot_UnreachableAfter10s_NothingDeleted(bool statHangs)
    {
        _fs.AddDir(_root, F("a.pdf"), F("b.pdf"));
        Locate(_root);
        Indexer ix = NewIndexer();
        await ix.ReconcileAsync(null, Ct);
        FakeDirWatcher w = _shell.TreeWatchers.Single(x => x.Dir == _root);
        _fs.AddDir(_root, F("a.pdf"));                               // b.pdf ist weg – ein Durchlauf würde ihn entfernen

        var reading = new ManualResetEventSlim();
        _fs.Reading = dir => { if (dir == _root) reading.Set(); };
        FakeFileSystem.StatBlock? stat = statHangs ? _fs.BlockStat(_root) : null;
        ManualResetEventSlim? listing = statHangs ? null : _fs.Block(_root);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            Task run = ix.ReconcileAsync(null, Ct);
            if (statHangs) await Until(() => stat!.Entered.IsSet, "Stat hängt");
            else await Until(() => reading.IsSet, "Lesen hängt");
            await Until(() => _clock.Waiting(Indexer.RootTimeout) == 1, "Wartezeit 10 s");
            await Task.Delay(50, Ct);
            Assert.False(run.IsCompleted);
            _clock.Advance(Indexer.RootTimeout);
            await run.WaitAsync(Wait, Ct);
        }
        finally
        {
            stat?.Dispose();
            listing?.Set();
        }
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(9), "echt gewartet: " + sw.Elapsed);
        Assert.Equal(TimeSpan.FromSeconds(10), Indexer.RootTimeout);
        IndexRoot root = _store.RootOf(_root)!;
        Assert.False(root.Reachable);
        Assert.Equal(new[] { P("a.pdf"), P("b.pdf") }, Paths().Order());   // nichts entfernt
        Assert.True(w.Disposed);
    }

    /// <summary>Nicht erreichbar (USB abgezogen): Index bleibt; wieder da: abgeglichen und wieder überwacht.</summary>
    [Fact]
    public async Task Reconcile_RootBack_Reconciled()
    {
        _fs.AddDir(_root, F("a.pdf"), F("b.pdf"));
        Locate(_root);
        Indexer ix = NewIndexer();
        await ix.ReconcileAsync(null, Ct);

        _fs.RemoveDir(_root);
        await ix.ReconcileAsync(null, Ct);
        Assert.False(_store.RootOf(_root)!.Reachable);
        Assert.Equal(new[] { P("a.pdf"), P("b.pdf") }, Paths().Order());
        Assert.All(_shell.TreeWatchers, x => Assert.True(x.Disposed));

        _fs.AddDir(_root, F("a.pdf"), F("c.pdf"));
        await ix.ReconcileAsync(null, Ct);
        Assert.True(_store.RootOf(_root)!.Reachable);
        Assert.Equal(new[] { P("a.pdf"), P("c.pdf") }, Paths().Order());
        Assert.Equal(new[] { "Text von c.pdf" }, _store.PageTexts(P("c.pdf")));
        Assert.Single(_shell.TreeWatchers, x => x.Dir == _root && !x.Disposed);
    }

    // ---- Erkannte Texte ----

    /// <summary>Ein Scan ohne Textebene, dessen Prüfsumme schon einen erkannten Text hat, bekommt diesen Text (statt „ohne Textebene“).</summary>
    [Fact]
    public async Task Ocr_KnownSha_UsedInsteadOfNoTextLayer()
    {
        byte[] scan = Encoding.UTF8.GetBytes("scan-inhalt"), other = Encoding.UTF8.GetBytes("anderer scan");
        _fs.AddDir(_root, F("Scan.pdf", scan.Length), F("Neu.pdf", other.Length));
        _fs.SetContent(P("Scan.pdf"), scan);
        _fs.SetContent(P("Neu.pdf"), other);
        _reader.Read = _ => new IndexText([], Paged: true, Truncated: false, TextState.NoTextLayer, "ohne Textebene");
        _ocr.Write(Sha(scan), ["Seite eins aus Musterstadt", "Seite zwei"]);
        Locate(_root);

        await NewIndexer().ReconcileAsync(null, Ct);

        IndexedFile s = Entry(P("Scan.pdf"))!;
        Assert.Equal(TextState.Indexed, s.State);
        Assert.True(s.Ocr);
        Assert.Equal(Sha(scan), s.Sha);
        Assert.Equal(new[] { "Seite eins aus Musterstadt", "Seite zwei" }, _store.PageTexts(P("Scan.pdf")));
        Assert.Equal(new[] { s.Id }, _store.FilesContaining("Musterstadt", [], Ct));
        IndexedFile n = Entry(P("Neu.pdf"))!;
        Assert.Equal(TextState.NoTextLayer, n.State);
        Assert.Equal(Sha(other), n.Sha);                            // gespeichert: ein später erkannter Text findet ihn
        Assert.True(_store.RootOf(_root)!.Complete);
    }

    /// <summary>Ein neuer erkannter Text (von irgendeinem Fenster abgelegt) gilt für alle Kopien mit dieser Prüfsumme – über die Überwachung des Ordners.</summary>
    [Fact]
    public async Task Ocr_NewFile_IngestedForAllCopies()
    {
        byte[] scan = Encoding.UTF8.GetBytes("scan-inhalt"), other = Encoding.UTF8.GetBytes("anderer scan");
        _fs.AddDir(_root, D("A"), D("B"), D("C"));
        _fs.AddDir(P("A"), F("Scan.pdf", scan.Length));
        _fs.AddDir(P("B"), F("Kopie.pdf", scan.Length));
        _fs.AddDir(P("C"), F("Anders.pdf", other.Length));
        _fs.SetContent(P("A", "Scan.pdf"), scan);
        _fs.SetContent(P("B", "Kopie.pdf"), scan);
        _fs.SetContent(P("C", "Anders.pdf"), other);
        _reader.Read = _ => new IndexText([], Paged: true, Truncated: false, TextState.NoTextLayer, "ohne Textebene");
        Locate(_root);
        Indexer ix = NewIndexer();
        ix.Start();
        await Until(() => _store.RootOf(_root) is { Complete: true }, "Erstaufbau");
        Assert.Equal(TextState.NoTextLayer, Entry(P("A", "Scan.pdf"))!.State);
        FakeDirWatcher w = _shell.For(_ocr.Dir).Single();

        string sha = Sha(scan);
        _ocr.Write(sha, ["erkannt in Musterstadt"]);
        w.Raise(new DirChange(DirChangeKind.Renamed, sha + ".txt", sha + ".txt.tmp"));
        await AdvanceWhenWaiting(Indexer.WatchDelay);

        await Until(() => Entry(P("A", "Scan.pdf"))!.State == TextState.Indexed && Entry(P("B", "Kopie.pdf"))!.State == TextState.Indexed, "übernommen");
        Assert.True(Entry(P("B", "Kopie.pdf"))!.Ocr);
        Assert.Equal(new[] { "erkannt in Musterstadt" }, _store.PageTexts(P("B", "Kopie.pdf")));
        Assert.Equal(TextState.NoTextLayer, Entry(P("C", "Anders.pdf"))!.State);
        Assert.Equal(2, _store.FilesContaining("Musterstadt", [], Ct).Count);
    }

    /// <summary>
    /// M1: beim Start werden erkannte Texte nur dort übernommen, wo noch keiner im Index steht (z. B. in einem anderen Fenster erkannt,
    /// während niemand schrieb) – schon übernommene werden nicht bei jedem Start neu geschrieben.
    /// </summary>
    [Fact]
    public async Task Ocr_Start_OnlyMissingTextsIngested()
    {
        byte[] scan = Encoding.UTF8.GetBytes("scan-inhalt"), other = Encoding.UTF8.GetBytes("anderer scan");
        _fs.AddDir(_root, F("Scan.pdf", scan.Length), F("Neu.pdf", other.Length));
        _fs.SetContent(P("Scan.pdf"), scan);
        _fs.SetContent(P("Neu.pdf"), other);
        _reader.Read = _ => new IndexText([], Paged: true, Truncated: false, TextState.NoTextLayer, "ohne Textebene");
        _ocr.Write(Sha(scan), ["schon erkannt"]);
        Locate(_root);
        Indexer first = NewIndexer();
        await first.ReconcileAsync(null, Ct);
        Assert.True(Entry(P("Scan.pdf"))!.Ocr);
        Assert.Equal(TextState.NoTextLayer, Entry(P("Neu.pdf"))!.State);
        await Stop(first);
        long[] before = PageIds(P("Scan.pdf"));
        _ocr.Write(Sha(other), ["inzwischen erkannt"]);            // in einem anderen Fenster erkannt, während niemand schrieb

        Indexer second = NewIndexer();
        second.Start();
        await Until(() => Entry(P("Neu.pdf"))!.State == TextState.Indexed && _clock.Waiting(Indexer.ReconcileEvery) == 1, "Start fertig");
        Assert.Equal(new[] { "inzwischen erkannt" }, _store.PageTexts(P("Neu.pdf")));
        Assert.Equal(before, PageIds(P("Scan.pdf")));                // nicht neu geschrieben
        Assert.Equal(new[] { "schon erkannt" }, _store.PageTexts(P("Scan.pdf")));
    }

    /// <summary>Läuft der Auftrag „Text erkennen“ für <paramref name="files"/> (echter Auftrag der Warteschlange, Werkzeuge nachgemacht).</summary>
    async Task<OcrIndexJob> RecognizeAsync(FakePdfTools pdf, params string[] files)
    {
        var job = new OcrIndexJob(_fs, pdf, _ocr, files, OcrOptions.Default);
        new JobQueue(new ScriptedPrompt(), TimeSpan.FromMilliseconds(100)).Enqueue(job);
        await job.Completion.WaitAsync(Wait, Ct);
        Assert.Equal(JobState.Done, job.State);
        return job;
    }

    /// <summary>
    /// „Text erkennen“ und dann umbenennen/kopieren: die Kopie unter neuem Namen nutzt den Text über die Prüfsumme – der Indexer nimmt ihn, und
    /// ein zweiter Auftrag erkennt nicht noch einmal (kein zweiter Tesseract-Lauf).
    /// </summary>
    [Fact]
    public async Task Ocr_RenameAfterRecognition_NotRepeated()
    {
        byte[] scan = Encoding.UTF8.GetBytes("scan-inhalt");
        _fs.AddDir(_root, F("Scan.pdf", scan.Length));
        _fs.SetContent(P("Scan.pdf"), scan);
        _reader.Read = _ => new IndexText([], Paged: true, Truncated: false, TextState.NoTextLayer, "ohne Textebene");
        Locate(_root);
        Indexer ix = NewIndexer();
        await ix.ReconcileAsync(null, Ct);
        Assert.Equal(TextState.NoTextLayer, Entry(P("Scan.pdf"))!.State);
        var pdf = new FakePdfTools();
        pdf.Pages("Scan.pdf", "Rechnung aus Musterstadt");
        await RecognizeAsync(pdf, P("Scan.pdf"));
        Assert.Equal(1, pdf.Recognized.Count);

        // die Datei bekommt einen neuen Namen (und eine Kopie liegt woanders): gleiche Bytes, gleiche Prüfsumme
        _fs.AddDir(_root, F("Neuer Name.pdf", scan.Length), F("Kopie.pdf", scan.Length));
        _fs.SetContent(P("Neuer Name.pdf"), scan);
        _fs.SetContent(P("Kopie.pdf"), scan);
        await ix.ReconcileAsync(null, Ct);

        IndexedFile renamed = Entry(P("Neuer Name.pdf"))!;
        Assert.Equal(TextState.Indexed, renamed.State);
        Assert.True(renamed.Ocr);
        Assert.Equal(new[] { "Rechnung aus Musterstadt" }, _store.PageTexts(P("Neuer Name.pdf")));
        Assert.Equal(new[] { "Rechnung aus Musterstadt" }, _store.PageTexts(P("Kopie.pdf")));
        // ein zweiter Auftrag über die umbenannten Dateien: nichts mehr zu tun
        OcrIndexJob again = await RecognizeAsync(pdf, P("Neuer Name.pdf"), P("Kopie.pdf"));
        Assert.Equal(1, pdf.Recognized.Count);
        Assert.Equal(2, again.Skipped);
    }

    /// <summary>Scan mit „Musterstadt“: nach dem Auftrag und der Übernahme durch den Indexer findet die Volltextsuche ihn.</summary>
    [Fact]
    public async Task Ocr_SearchFindsRecognizedText()
    {
        byte[] scan = Encoding.UTF8.GetBytes("scan-inhalt");
        _fs.AddDir(_root, F("Scan.pdf", scan.Length));
        _fs.SetContent(P("Scan.pdf"), scan);
        _reader.Read = _ => new IndexText([], Paged: true, Truncated: false, TextState.NoTextLayer, "ohne Textebene");
        Locate(_root);
        Indexer ix = NewIndexer();
        ix.Start();
        await Until(() => _store.RootOf(_root) is { Complete: true }, "Erstaufbau");
        Assert.Empty(_store.FilesContaining("Musterstadt", [], Ct));          // vorher: eine Lücke, nichts zu finden
        FakeDirWatcher w = _shell.For(_ocr.Dir).Single();
        var pdf = new FakePdfTools();
        pdf.Pages("Scan.pdf", "Deckblatt", "Rechnung R-1043 aus Musterstadt");

        await RecognizeAsync(pdf, P("Scan.pdf"));
        // der Schreiber sieht die neue Datei im Ordner der erkannten Texte und übernimmt sie
        string sha = Sha(scan);
        w.Raise(new DirChange(DirChangeKind.Renamed, sha + ".txt", sha + ".txt.tmp"));
        await AdvanceWhenWaiting(Indexer.WatchDelay);
        await Until(() => Entry(P("Scan.pdf"))!.State == TextState.Indexed, "übernommen");

        IndexedFile s = Entry(P("Scan.pdf"))!;
        Assert.Equal(new[] { s.Id }, _store.FilesContaining("Musterstadt", [], Ct));
        Assert.True(s.Ocr);
        Assert.Equal(new[] { "Deckblatt", "Rechnung R-1043 aus Musterstadt" }, _store.PageTexts(P("Scan.pdf")));
    }

    /// <summary>
    /// I1: der Vermerk „kein Text erkannt“ (<c>&lt;sha&gt;.none</c>) bleibt dem Index unsichtbar: die Datei bleibt ein Scan ohne Textebene, nie
    /// „gelesen“ – weder beim Abgleich noch über die Überwachung.
    /// </summary>
    [Fact]
    public async Task Ocr_BlankMarker_IgnoredByIndexer_StaysNoTextLayer()
    {
        byte[] scan = Encoding.UTF8.GetBytes("scan-inhalt");
        _fs.AddDir(_root, F("Scan.pdf", scan.Length));
        _fs.SetContent(P("Scan.pdf"), scan);
        _reader.Read = _ => new IndexText([], Paged: true, Truncated: false, TextState.NoTextLayer, "ohne Textebene");
        _ocr.WriteBlank(Sha(scan), "deu+eng");
        Locate(_root);
        Indexer ix = NewIndexer();
        ix.Start();
        await Until(() => _store.RootOf(_root) is { Complete: true }, "Erstaufbau");
        FakeDirWatcher w = _shell.For(_ocr.Dir).Single();
        w.Raise(new DirChange(DirChangeKind.Created, Sha(scan) + ".none", null));
        await AdvanceWhenWaiting(Indexer.WatchDelay);

        IndexedFile s = Entry(P("Scan.pdf"))!;
        Assert.Equal(TextState.NoTextLayer, s.State);
        Assert.False(s.Ocr);
        Assert.Equal(Sha(scan), s.Sha);
        Assert.Empty(_store.FilesContaining("Musterstadt", [], Ct));
    }
    // ---- Suchort aufnehmen ----

    /// <summary>
    /// M6: ein Suchort wird nur aufgenommen, wenn er vorher in den Einstellungen steht (sie sind maßgeblich, F21) – sonst eine Ausnahme mit
    /// Grund, und nichts ändert sich. Leere Ausschlüsse (von Hand bearbeitete Einstellungen) fallen weg; es gelten die der Einstellungen.
    /// </summary>
    [Fact]
    public async Task AddLocation_MustBeInSettings_BlankExclusionsIgnored()
    {
        _fs.AddDir(_root, F("a.pdf"), D("Privat"));
        _fs.AddDir(P("Privat"), F("geheim.pdf"));
        Indexer ix = NewIndexer();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => ix.AddLocationAsync(new SearchLocation { Path = _root }));
        Assert.Equal("Der Suchort " + _root + " steht nicht in den Einstellungen.", ex.Message);
        Assert.Empty(_store.Roots());

        _settings.Locations.Add(new SearchLocation { Path = _root, Excluded = ["", "  ", P("Privat")] });
        await ix.AddLocationAsync(new SearchLocation { Path = _root + Path.DirectorySeparatorChar, Excluded = ["  "] });
        Assert.Equal(new[] { P("Privat") }, _store.Roots().Single().Excluded);
        await Until(() => _store.RootOf(_root) is { Complete: true }, "Erstaufbau");
        Assert.Equal(new[] { P("a.pdf") }, Paths());
    }
}
