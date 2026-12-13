using System;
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
/// Speicher des Suchindex (Konzept 5.2) gegen eine echte SQLite-Datei: Metadaten, Text je Seite mit FTS5-Trigrammen, Teilbäume verschieben
/// und entfernen, Suchorte samt verwaister erkannter Texte, gleichzeitiges Lesen und Schreiben, Schreibsperre und beschädigte Dateien. Die
/// Pfade der Suchorte sind nur Zeichenketten – der Speicher liest keine Datei des Nutzers.
/// </summary>
public sealed class IndexStoreTests : IDisposable
{
    readonly TempTree _t = new("aitri-index-");
    readonly FakeFileSystem _fs = new();
    readonly IndexPlace _place;
    readonly string _root;

    public IndexStoreTests()
    {
        _place = new IndexPlace(_t.P("Index"), false);
        _root = _t.P("Archiv");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _t.Dispose();
    }

    static CancellationToken Ct => TestContext.Current.CancellationToken;

    static readonly DateTime March = new(2026, 3, 1, 8, 0, 0, DateTimeKind.Utc);

    /// <summary>Pfad unter dem Suchort (Teile mit '/').</summary>
    string P(string rel) => _t.P("Archiv/" + rel);

    static FileEntry F(string name, long size = 100, DateTime? modified = null, FileAttributes attrs = FileAttributes.Archive)
        => new() { Name = name, Kind = EntryKind.File, Size = size, ModifiedUtc = modified ?? March, Attributes = attrs };

    static IndexText Pages(params string[] pages) => new(pages, Paged: true, Truncated: false, TextState.Indexed, null);

    static string Sha(char c) => new(c, 64);

    IndexStore Writer()
    {
        IndexStore? s = IndexStore.Open(_place, _fs, writer: true, out string? notice);
        Assert.Null(notice);
        Assert.NotNull(s);
        Assert.True(s.IsWriter);
        return s;
    }

    IndexStore Reader()
    {
        IndexStore? s = IndexStore.Open(_place, _fs, writer: false, out string? notice);
        Assert.Null(notice);
        Assert.NotNull(s);
        Assert.False(s.IsWriter);
        return s;
    }

    /// <summary>Legt eine Datei samt Text an (Dokument) bzw. nur die Metadaten.</summary>
    static void Doc(IndexStore s, string path, params string[] pages)
    {
        s.UpsertMeta(path, F(FsPath.Name(path)));
        if (pages.Length > 0) s.SetText(path, Pages(pages), null, false, F(FsPath.Name(path)));
    }

    static string[] PathsUnder(ISearchIndex s, string dir) => s.FilesUnder(dir, Ct).Select(f => f.Path).ToArray();

    long IdOf(ISearchIndex s, string path) => s.FilesUnder(_root, Ct).Single(f => _fs.NameComparer.Equals(f.Path, path)).Id;

    /// <summary>Der FTS5-Index passt zur Tabelle der Seiten (auch nach Löschen über ON DELETE CASCADE).</summary>
    void AssertFtsConsistent()
    {
        using SqliteConnection c = IndexDb.Open(_place.DbFile, readOnly: false);
        c.CreateCollation(@"aitri", (a, b) => _fs.NameComparer.Compare(a, b));
        using SqliteCommand cmd = c.CreateCommand();
        cmd.CommandText = @"INSERT INTO pages_fts(pages_fts) VALUES('integrity-check')";
        cmd.ExecuteNonQuery();
    }

    static long Scalar(SqliteConnection c, string sql)
    {
        using SqliteCommand cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    // ---- Suche: Zustände ohne Zähler, Kandidaten nach Id, Lücken (Konzept 5.8) ----

    [Fact]
    public void Store_SearchHelpers_RootStatesByIdsAndGaps_MatchFullListing()
    {
        using IndexStore s = Writer();
        s.AddRoot(_root, []);
        string a = P("A/a.pdf"), b = P("B/b.pdf"), pending = P("B/neu.pdf"), xlsx = P("A/Tabelle.xlsx"), jpg = P("A/Foto.jpg");
        Doc(s, a, "Musterstadt eins");
        Doc(s, b, "Musterstadt zwei");
        s.UpsertMeta(pending, F("neu.pdf"));                                      // Text noch zu lesen
        s.UpsertMeta(xlsx, F("Tabelle.xlsx"));                                    // nicht unterstützt
        s.UpsertMeta(jpg, F("Foto.jpg"));                                         // kein Dokument: keine Lücke
        s.SetRootState(_root, complete: true, reachable: false);

        // die Zustände ohne Zähler: wie Roots(), nur 0 gezählt
        IndexRoot state = Assert.Single(s.RootStates());
        Assert.Equal(_root, state.Path);
        Assert.True(state.Complete);
        Assert.False(state.Reachable);
        Assert.Equal(0, state.Files);
        Assert.Equal(5, Assert.Single(s.Roots()).Files);
        IndexRoot? of = s.RootStateOf(P("A"));
        Assert.NotNull(of);
        Assert.Equal(_root, of.Path);
        Assert.Null(s.RootStateOf(_t.P("Anderswo")));

        // Kandidaten nach Id, nach Ordner und Name sortiert
        long[] ids = s.FilesUnder(_root, Ct).Select(f => f.Id).ToArray();
        Assert.Equal(PathsUnder(s, _root), s.FilesByIds(ids.Reverse().ToArray(), Ct).Select(f => f.Path));
        Assert.Empty(s.FilesByIds([], Ct));
        Assert.Empty(s.FilesByIds([long.MaxValue], Ct));

        // Lücken: alles außer Text und „kein Dokument“, im Suchort und darunter
        Assert.Equal(new[] { xlsx, pending }, s.FilesWithoutText(_root, Ct).Select(f => f.Path));
        Assert.Equal(new[] { xlsx }, s.FilesWithoutText(P("A"), Ct).Select(f => f.Path));
        Assert.Empty(s.FilesWithoutText(_t.P("Anderswo"), Ct));
    }

    // ---- Metadaten und Text ----

    [Fact]
    public void Store_UpsertMeta_NewDocument_NeedsText_SameAgain_False_ChangedSize_True()
    {
        using IndexStore s = Writer();
        s.AddRoot(_root, []);
        string pdf = P("Rechnungen/R-1043.pdf");

        Assert.True(s.UpsertMeta(pdf, F("R-1043.pdf", 100)));                      // neues Dokument: Text lesen
        Assert.False(s.UpsertMeta(pdf, F("R-1043.pdf", 100)));                     // unverändert
        Assert.True(s.UpsertMeta(pdf, F("R-1043.pdf", 120)));                      // Größe geändert
        s.SetText(pdf, Pages("Rechnung"), null, false, F("R-1043.pdf", 120));
        Assert.False(s.UpsertMeta(pdf, F("R-1043.pdf", 120)));
        Assert.True(s.UpsertMeta(pdf, F("R-1043.pdf", 120, March.AddSeconds(1))));   // Zeit geändert
        Assert.Null(s.PageTexts(pdf));                                              // alter Text gilt nicht mehr

        // keine Dokumente: nie Text; Attribute werden trotzdem nachgeführt
        string jpg = P("Rechnungen/Beleg.jpg"), doc = P("Rechnungen/Brief.doc");
        Assert.False(s.UpsertMeta(jpg, F("Beleg.jpg")));
        Assert.False(s.UpsertMeta(jpg, F("Beleg.jpg", 999, attrs: FileAttributes.ReadOnly)));
        Assert.False(s.UpsertMeta(doc, F("Brief.doc")));
        // ein Ordner ist keine Datei des Index
        Assert.Throws<ArgumentException>(() => s.UpsertMeta(P("Rechnungen"), new FileEntry { Name = "Rechnungen", Kind = EntryKind.Directory }));
        // außerhalb jedes Suchorts: nichts
        Assert.False(s.UpsertMeta(_t.P("Anderswo/x.pdf"), F("x.pdf")));

        IndexedFile[] files = s.FilesUnder(_root, Ct).ToArray();
        Assert.Equal(new[] { pdf, jpg, doc }.OrderBy(x => x, _fs.NameComparer), files.Select(f => f.Path));
        IndexedFile p = files.Single(f => f.Path == pdf), j = files.Single(f => f.Path == jpg), d = files.Single(f => f.Path == doc);
        Assert.Equal((TextState.Pending, 120L, March.AddSeconds(1)), (p.State, p.Entry.Size, p.Entry.ModifiedUtc));
        Assert.Equal(DateTimeKind.Utc, p.Entry.ModifiedUtc.Kind);
        Assert.Equal("R-1043.pdf", p.Entry.Name);
        Assert.Equal(EntryKind.File, p.Entry.Kind);
        Assert.Equal((TextState.None, 999L, FileAttributes.ReadOnly), (j.State, j.Entry.Size, j.Entry.Attributes));
        Assert.Equal(TextState.Unsupported, d.State);
        IndexedFile byId = s.Get(p.Id)!;
        Assert.Equal((p.Path, p.State, p.Entry.Size, p.Entry.ModifiedUtc), (byId.Path, byId.State, byId.Entry.Size, byId.Entry.ModifiedUtc));
        Assert.Null(s.Get(p.Id + 1000));

        IndexRoot r = Assert.Single(s.Roots());
        Assert.Equal((3L, 1L, 1L), (r.Files, r.Documents, r.Pending));
        Assert.Equal(p.Id, Assert.Single(s.PendingTexts(10)).Id);
        s.SetText(pdf, new IndexText([], false, false, TextState.Protected, "kennwortgeschützt"), null, false, F("R-1043.pdf", 120, March.AddSeconds(1)));
        Assert.Empty(s.PendingTexts(10));
        IndexedFile prot = s.Get(p.Id)!;
        Assert.Equal((TextState.Protected, "kennwortgeschützt"), (prot.State, prot.Reason));
        Assert.Equal(0L, s.Roots()[0].Pending);
    }

    [Fact]
    public void Store_SetText_PagesSearchable_ByWordPart()
    {
        using IndexStore s = Writer();
        s.AddRoot(_root, []);
        string vertrag = P("Verträge/Mietvertrag.pdf"), rechnung = P("Rechnungen/R-1043.pdf"), scan = P("Rechnungen/Scan.pdf");
        s.UpsertMeta(vertrag, F("Mietvertrag.pdf"));
        s.SetText(vertrag, new IndexText(["Mietvertrag Musterstadt", "Die Kündigungsfrist beträgt drei Monate."], true, true, TextState.Indexed, null),
            Sha('a'), false, F("Mietvertrag.pdf"));
        Doc(s, rechnung, "Rechnung R-1043 über 120 Euro");
        s.UpsertMeta(scan, F("Scan.pdf"));
        s.SetText(scan, new IndexText([], true, false, TextState.NoTextLayer, "keine Textebene"), Sha('b'), false, F("Scan.pdf"));

        long id = IdOf(s, vertrag);
        Assert.Equal(new[] { id }, s.FilesContaining("kündig", [_root], Ct));
        Assert.Equal(new[] { "Mietvertrag Musterstadt", "Die Kündigungsfrist beträgt drei Monate." }, s.PageTexts(vertrag));
        IndexedFile f = s.Get(id)!;
        Assert.Equal((TextState.Indexed, true, false, Sha('a')), (f.State, f.Truncated, f.Ocr, f.Sha));
        Assert.Equal(new[] { IdOf(s, rechnung) }, s.FilesContaining("R-1043", [], Ct));   // Bindestrich wörtlich, leere Liste = alle
        Assert.Empty(s.FilesContaining("kündig", [_t.P("Anderswo")], Ct));
        Assert.Equal(new[] { id }, s.FilesContaining("kündig", [P("Verträge")], Ct));
        Assert.Empty(s.FilesContaining("kündig", [P("Rechnungen")], Ct));
        // Zeichen mit Bedeutung in FTS5 sind wörtlich gemeint – kein Fehler, kein Treffer
        foreach (string odd in new[] { "NEAR(", "col:wert", "\"a\"b", "R-1043 OR x", "*ab" })
            Assert.Empty(s.FilesContaining(odd, [], Ct));
        Assert.Throws<ArgumentException>(() => s.FilesContaining("ab", [], Ct));
        Assert.Null(s.PageTexts(scan));
        Assert.Equal(Sha('b'), s.Get(IdOf(s, scan))!.Sha);
        Assert.Equal(new[] { id, IdOf(s, rechnung) }.Order(), s.AllTextFiles([], Ct).Order());
        Assert.Equal(new[] { IdOf(s, rechnung) }, s.AllTextFiles([P("Rechnungen")], Ct));

        // neuer Text ersetzt den alten vollständig
        s.SetText(vertrag, Pages("Nachtrag"), Sha('a'), false, F("Mietvertrag.pdf"));
        Assert.Empty(s.FilesContaining("kündig", [], Ct));
        Assert.Equal(new[] { "Nachtrag" }, s.PageTexts(vertrag));
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            Assert.Throws<OperationCanceledException>(() => s.FilesContaining("Nachtrag", [], cts.Token));
            Assert.Throws<OperationCanceledException>(() => s.FilesUnder(_root, cts.Token).ToList());
        }
        s.Dispose();
        AssertFtsConsistent();
    }

    /// <summary>M1 (Suche): Text mehrerer Dateien in einer Abfrage – wie einzeln gefragt; ohne Text, unbekannt: fehlt; leerer Text: keine Seite.</summary>
    [Fact]
    public void Store_PageTexts_Batch_SameAsSingle()
    {
        using IndexStore s = Writer();
        s.AddRoot(_root, []);
        string a = P("a.pdf"), b = P("b.pdf"), scan = P("Scan.pdf"), leer = P("Leer.pdf");
        Doc(s, a, "eins", "zwei");
        Doc(s, b, "drei");
        s.UpsertMeta(scan, F("Scan.pdf"));
        s.SetText(scan, new IndexText([], true, false, TextState.NoTextLayer, "keine Textebene"), null, false, F("Scan.pdf"));
        s.UpsertMeta(leer, F("Leer.pdf"));
        s.SetText(leer, new IndexText([], true, false, TextState.Indexed, null), null, false, F("Leer.pdf"));

        IReadOnlyDictionary<long, IReadOnlyList<string>> texts = s.PageTexts([IdOf(s, a), IdOf(s, b), IdOf(s, scan), IdOf(s, leer), 999_999], Ct);
        Assert.Equal(new[] { IdOf(s, a), IdOf(s, b), IdOf(s, leer) }.Order(), texts.Keys.Order());
        Assert.Equal(s.PageTexts(a), texts[IdOf(s, a)]);
        Assert.Equal(new[] { "drei" }, texts[IdOf(s, b)]);
        Assert.Empty(texts[IdOf(s, leer)]);
        Assert.Empty(s.PageTexts([], Ct));
        var many = Enumerable.Range(0, 1500).Select(i => (long)i + 1_000_000).Append(IdOf(s, b)).ToList();   // viele Ids: in Teilen gefragt
        Assert.Equal(new[] { IdOf(s, b) }, s.PageTexts(many, Ct).Keys);
    }

    [Fact]
    public void Store_CaseInsensitive_UmlautsNotFolded()
    {
        using IndexStore s = Writer();
        s.AddRoot(_root, []);
        string pdf = P("Änderung.pdf");
        Doc(s, pdf, "Änderung des Mietvertrags zum 1. März");
        long id = IdOf(s, pdf);
        Assert.Equal(new[] { id }, s.FilesContaining("ÄNDERUNG", [], Ct));
        Assert.Equal(new[] { id }, s.FilesContaining("änderung", [], Ct));
        Assert.Equal(new[] { id }, s.FilesContaining("MIETVERTRAG", [], Ct));
        Assert.Empty(s.FilesContaining("Aenderung", [], Ct));
        Assert.Empty(s.FilesContaining("anderung", [], Ct));
        Assert.Empty(s.FilesContaining("Marz", [], Ct));
    }

    [Fact]
    public void Store_NonAsciiCaseInsensitivePaths()
    {
        using IndexStore s = Writer();
        s.AddRoot(_root, []);
        s.AddRoot(_root.ToUpperInvariant(), []);                   // derselbe Suchort
        Assert.Single(s.Roots());

        string upper = P("Ärger/ÄRGER.pdf"), lower = P("ärger/ärger.pdf");
        Assert.True(s.UpsertMeta(upper, F("ÄRGER.pdf")));
        Assert.False(s.UpsertMeta(lower, F("ärger.pdf")));         // dieselbe Datei
        Assert.Single(s.FilesUnder(_root, Ct));
        s.SetText(lower, Pages("Beschwerde"), null, false, F("ärger.pdf"));
        Assert.Equal(new[] { "Beschwerde" }, s.PageTexts(upper));
        Assert.Single(s.FilesUnder(P("ÄRGER"), Ct));
        Assert.Single(s.FilesContaining("beschwerde", [P("ärger")], Ct));
        Assert.Equal(_root, s.RootOf(P("ÄRGER/ärger.pdf"))?.Path);
        Assert.Null(s.RootOf(_t.P("Anderswo/x.pdf")));

        s.Move(P("ÄRGER"), P("Öl"));
        Assert.Equal(new[] { P("Öl/ärger.pdf") }, PathsUnder(s, P("öl")));
        Assert.Empty(s.FilesUnder(P("Ärger"), Ct));
        s.Remove(P("ÖL/ÄRGER.PDF"));
        Assert.Empty(s.FilesUnder(_root, Ct));
    }

    // ---- Teilbäume (Kollation, '_' und '%' wörtlich) ----

    [Fact]
    public void Store_Move_Subtree_PathsUpdated_TextKept()
    {
        using IndexStore s = Writer();
        s.AddRoot(_root, []);
        Doc(s, P("Alt/2024/R-1.pdf"), "Kündigung zum Jahresende");
        Doc(s, P("Alt/R-2.pdf"), "Mahnung");
        Doc(s, P("Alter/R-3.pdf"), "Angebot");          // gleicher Anfang, anderer Ordner
        Doc(s, P("a_b%c/x.pdf"), "Lieferschein");
        Doc(s, P("aXbYYc/y.pdf"), "Lieferschein");      // passte auf LIKE 'a_b%c'
        Doc(s, P("a_b%c2/z.pdf"), "Lieferschein");
        long kuendigung = IdOf(s, P("Alt/2024/R-1.pdf"));

        s.Move(P("Alt"), P("Neu"));
        Assert.Equal(new[] { P("Neu/R-2.pdf"), P("Neu/2024/R-1.pdf") }.Order(), PathsUnder(s, P("Neu")).Order());
        Assert.Empty(s.FilesUnder(P("Alt"), Ct));
        Assert.Equal(new[] { P("Alter/R-3.pdf") }, PathsUnder(s, P("Alter")));
        Assert.Equal(new[] { kuendigung }, s.FilesContaining("kündig", [P("Neu")], Ct));   // Text bleibt, dieselbe Datei
        Assert.Equal(new[] { "Kündigung zum Jahresende" }, s.PageTexts(P("Neu/2024/R-1.pdf")));
        Assert.Null(s.PageTexts(P("Alt/2024/R-1.pdf")));

        s.Move(P("a_b%c"), P("Ziel"));
        Assert.Equal(new[] { P("Ziel/x.pdf") }, PathsUnder(s, P("Ziel")));
        Assert.Equal(new[] { P("aXbYYc/y.pdf") }, PathsUnder(s, P("aXbYYc")));
        Assert.Equal(new[] { P("a_b%c2/z.pdf") }, PathsUnder(s, P("a_b%c2")));

        // eine Datei, auch nur in anderer Schreibweise; das Ziel wird ersetzt
        s.Move(P("neu/r-2.pdf"), P("Neu/R-2 Mahnung.pdf"));
        Assert.Contains(P("Neu/R-2 Mahnung.pdf"), PathsUnder(s, P("Neu")));
        Doc(s, P("Ziel/alt.pdf"), "überholt");
        s.Move(P("Ziel/x.pdf"), P("Ziel/alt.pdf"));
        Assert.Equal(new[] { P("Ziel/alt.pdf") }, PathsUnder(s, P("Ziel")));
        Assert.Equal(new[] { "Lieferschein" }, s.PageTexts(P("Ziel/alt.pdf")));

        // aus dem Suchort hinaus: nicht mehr im Index
        s.Move(P("Ziel"), _t.P("Anderswo/Ziel"));
        Assert.Empty(s.FilesUnder(_t.P("Anderswo"), Ct));
        Assert.Empty(s.FilesContaining("überholt", [], Ct));
        s.Dispose();
        AssertFtsConsistent();
    }

    [Fact]
    public void Store_Remove_Subtree()
    {
        using IndexStore s = Writer();
        s.AddRoot(_root, []);
        Doc(s, P("a_b%c/x.pdf"), "Lieferschein eins");
        Doc(s, P("a_b%c/tief/y.pdf"), "Lieferschein zwei");
        Doc(s, P("aXbYYc/y.pdf"), "Lieferschein drei");
        Doc(s, P("a_b%c2/z.pdf"), "Lieferschein vier");
        Doc(s, P("A_B%C3.pdf"), "Lieferschein fünf");

        s.Remove(P("A_B%C"));
        Assert.Equal(new[] { P("A_B%C3.pdf"), P("a_b%c2/z.pdf"), P("aXbYYc/y.pdf") }.Order(), PathsUnder(s, _root).Order());
        Assert.Equal(3, s.FilesContaining("lieferschein", [], Ct).Count);
        s.Remove(P("a_b%c2/z.pdf"));                       // eine Datei
        Assert.Equal(2, s.FilesUnder(_root, Ct).Count());
        s.Remove(P("gibt-es-nicht"));                      // nichts zu tun
        s.Remove(_root);                                    // alles im Suchort, der Suchort bleibt
        Assert.Empty(s.FilesUnder(_root, Ct));
        Assert.Single(s.Roots());
        s.Dispose();
        AssertFtsConsistent();
    }

    // ---- Suchorte ----

    [Fact]
    public void Store_RemoveRoot_DeletesRowsAndOrphanOcr()
    {
        string belege = _t.P("Belege");
        using IndexStore s = Writer();
        s.AddRoot(_root, [P("Privat")]);
        s.AddRoot(belege, []);
        Assert.Equal(new[] { P("Privat") }, s.Roots().Single(r => r.Path == _root).Excluded);

        IndexText ocrText(string t) => new([t], true, false, TextState.Indexed, null);
        s.UpsertMeta(P("scan1.pdf"), F("scan1.pdf"));
        s.SetText(P("scan1.pdf"), ocrText("nur hier erkannt"), Sha('1'), ocr: true, F("scan1.pdf"));
        s.UpsertMeta(P("scan2.pdf"), F("scan2.pdf"));
        s.SetText(P("scan2.pdf"), ocrText("geteilt erkannt"), Sha('2'), ocr: true, F("scan2.pdf"));
        s.UpsertMeta(FsPath.Combine(belege, "kopie.pdf"), F("kopie.pdf"));
        s.SetText(FsPath.Combine(belege, "kopie.pdf"), ocrText("geteilt erkannt"), Sha('2'), ocr: true, F("kopie.pdf"));
        Directory.CreateDirectory(_place.OcrDir);
        string only = FsPath.Combine(_place.OcrDir, Sha('1') + ".txt"), shared = FsPath.Combine(_place.OcrDir, Sha('2') + ".txt");
        string foreign = FsPath.Combine(_place.OcrDir, Sha('3') + ".txt");    // gehört keinem Eintrag dieses Suchorts
        foreach (string f in new[] { only, shared, foreign }) File.WriteAllText(f, "Text");

        s.RemoveRoot(_root.ToUpperInvariant());
        Assert.False(File.Exists(only));
        Assert.True(File.Exists(shared));
        Assert.True(File.Exists(foreign));
        IndexRoot left = Assert.Single(s.Roots());
        Assert.Equal((belege, 1L), (left.Path, left.Files));
        Assert.Empty(s.FilesUnder(_root, Ct));
        Assert.Empty(s.FilesContaining("nur hier", [], Ct));
        Assert.Single(s.FilesContaining("geteilt", [], Ct));
        Assert.Null(s.RootOf(P("scan1.pdf")));
        s.UpsertMeta(P("neu.pdf"), F("neu.pdf"));         // der Suchort ist weg: nichts
        Assert.Empty(s.FilesUnder(_root, Ct));
        s.RemoveRoot(_t.P("gibt-es-nicht"));
        s.Dispose();
        AssertFtsConsistent();
    }

    [Fact]
    public void Store_RootState_And_AddRoot_ExclusionsChanged_Incomplete()
    {
        using IndexStore s = Writer();
        s.AddRoot(_root, []);
        IndexRoot r = Assert.Single(s.Roots());
        Assert.Equal((false, true), (r.Complete, r.Reachable));
        s.SetRootState(_root, complete: true, reachable: null);
        Assert.Equal((true, true), (s.Roots()[0].Complete, s.Roots()[0].Reachable));
        s.SetRootState(_root, complete: null, reachable: false);
        Assert.Equal((true, false), (s.Roots()[0].Complete, s.Roots()[0].Reachable));
        s.AddRoot(_root, []);                                           // unverändert: Zustand bleibt
        Assert.True(s.Roots()[0].Complete);
        s.AddRoot(_root, [P("Alt")]);                                   // andere Ausschlüsse: neu abgleichen
        Assert.False(s.Roots()[0].Complete);
        Assert.Equal(new[] { P("Alt") }, s.Roots()[0].Excluded);
        Assert.Equal(_root, s.RootOf(P("x/y.pdf"))?.Path);

        // verschachtelt: jede Datei gehört ihrem innersten Suchort, keine doppelt
        Doc(s, P("Innen/y.pdf"), "innen");
        Doc(s, P("aussen.pdf"), "außen");
        s.AddRoot(P("Innen"), []);                                      // übernimmt, was darunter schon im Index steht
        Assert.Equal(P("Innen"), s.RootOf(P("Innen/y.pdf"))?.Path);
        long Files(string root) => s.Roots().Single(x => x.Path == root).Files;
        Assert.Equal((1L, 1L), (Files(_root), Files(P("Innen"))));
        Doc(s, P("Innen/z.pdf"), "innen");
        Assert.Equal((1L, 2L), (Files(_root), Files(P("Innen"))));
        Assert.Equal(new[] { P("aussen.pdf"), P("Innen/y.pdf"), P("Innen/z.pdf") }, PathsUnder(s, _root));
        Assert.Equal(2, s.FilesContaining("innen", [], Ct).Count);
        s.AddRoot(_t.Root, []);                                         // ein noch äußerer übernimmt nichts von den inneren
        Assert.Equal((0L, 1L, 2L), (Files(_t.Root), Files(_root), Files(P("Innen"))));
        Assert.Equal(3, s.FilesUnder(_t.Root, Ct).Count());
        s.RemoveRoot(_t.Root);
        Assert.Equal((1L, 2L), (Files(_root), Files(P("Innen"))));
        s.RemoveRoot(P("Innen"));                                       // liegt im äußeren: die Einträge bleiben dort
        Assert.Equal(3L, Files(_root));
        Assert.Equal(2, s.FilesContaining("innen", [], Ct).Count);
        s.AddRoot(P("Alt/Innen"), []);
        Doc(s, P("Alt/Innen/q.pdf"), "ausgeschlossen");
        Assert.Equal(1L, Files(P("Alt/Innen")));
        s.RemoveRoot(P("Alt/Innen"));                                   // im äußeren ausgeschlossen: nichts geht dorthin
        Assert.Equal(3L, Files(_root));
        Assert.Empty(s.FilesUnder(P("Alt"), Ct));
    }

    // ---- Stapel (eine Transaktion) ----

    [Fact]
    public void Store_Batch_CommitsAtomically_FailureRollsBack()
    {
        string belege = _t.P("Belege");
        using IndexStore s = Writer();
        s.AddRoot(_root, []);
        Doc(s, P("scan.pdf"));
        s.SetText(P("scan.pdf"), Pages("erkannt"), Sha('1'), ocr: true, F("scan.pdf"));
        Directory.CreateDirectory(_place.OcrDir);
        string ocr = FsPath.Combine(_place.OcrDir, Sha('1') + ".txt");
        File.WriteAllText(ocr, "erkannt");

        var boom = new InvalidOperationException("Absicht");
        Assert.Same(boom, Assert.Throws<InvalidOperationException>(() => s.Batch(() =>
        {
            for (int i = 0; i < 50; i++) Doc(s, P($"Stapel/{i}.pdf"), "Stapeltext");
            s.AddRoot(belege, []);
            Doc(s, FsPath.Combine(belege, "b.pdf"));
            s.RemoveRoot(_root);
            throw boom;
        })));
        // nichts davon ist geschehen – auch die erkannte Datei des Suchorts ist noch da
        Assert.Equal(new[] { P("scan.pdf") }, PathsUnder(s, _root));
        Assert.Equal(_root, Assert.Single(s.Roots()).Path);
        Assert.True(File.Exists(ocr));
        Assert.False(s.UpsertMeta(FsPath.Combine(belege, "b.pdf"), F("b.pdf")));   // der Suchort entstand nie
        Assert.Empty(s.FilesContaining("Stapeltext", [], Ct));

        s.Batch(() =>
        {
            for (int i = 0; i < 50; i++) Doc(s, P($"Stapel/{i}.pdf"), "Stapeltext");
            s.Batch(() => Doc(s, P("Stapel/innen.pdf"), "Stapeltext"));          // verschachtelt: derselbe Stapel
        });
        Assert.Equal(51, s.FilesContaining("Stapeltext", [], Ct).Count);
        s.Batch(() => s.RemoveRoot(_root));
        Assert.False(File.Exists(ocr));                                          // erst nach dem Bestätigen gelöscht
        Assert.Throws<InvalidOperationException>(() => s.Batch(() => s.Clear()));
    }

    [Fact]
    public void Store_Clear_EverythingGone_OcrDeleted()
    {
        using IndexStore s = Writer();
        s.AddRoot(_root, []);
        for (int i = 0; i < 20; i++) Doc(s, P($"{i}.pdf"), "Text " + new string('x', 2000));
        s.SetText(P("0.pdf"), Pages("erkannt"), Sha('1'), ocr: true, F("0.pdf"));
        Directory.CreateDirectory(_place.OcrDir);
        File.WriteAllText(FsPath.Combine(_place.OcrDir, Sha('1') + ".txt"), "erkannt");
        File.WriteAllText(FsPath.Combine(_place.OcrDir, "notiz.md"), "keine erkannte Datei");
        long before = s.SizeBytes();
        Assert.True(before > 0);

        s.Clear();
        Assert.Empty(s.Roots());
        Assert.Empty(s.FilesContaining("Text", [], Ct));
        Assert.False(File.Exists(FsPath.Combine(_place.OcrDir, Sha('1') + ".txt")));
        Assert.True(File.Exists(FsPath.Combine(_place.OcrDir, "notiz.md")));     // nur erkannte Texte
        Assert.True(s.SizeBytes() < before);
        s.AddRoot(_root, []);                                                     // weiter benutzbar
        Doc(s, P("neu.pdf"), "neu");
        Assert.Single(s.FilesContaining("neu", [], Ct));
    }

    // ---- gleichzeitig lesen und schreiben ----

    [Fact]
    public async Task Store_ReadDuringWrite_SameInstance()
    {
        using IndexStore s = Writer();
        s.AddRoot(_root, []);
        Doc(s, P("vorher.pdf"), "Vertrag vorher");
        using var inside = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Task batch = Task.Run(() => s.Batch(() =>
        {
            for (int i = 0; i < 300; i++) Doc(s, P($"Neu/{i}.pdf"), "Vertrag neu");
            inside.Set();
            release.Wait(TimeSpan.FromSeconds(30), Ct);
        }), Ct);
        try
        {
            Assert.True(inside.Wait(TimeSpan.FromSeconds(30), Ct));
            // Lesen wartet nicht auf den Stapel und sieht den bestätigten Stand
            (int files, int hits, long pending, IndexedFile? one) = await Task.Run(() =>
                    (s.FilesUnder(_root, Ct).Count(), s.FilesContaining("vertrag", [], Ct).Count, s.Roots()[0].Pending, s.Get(IdOf(s, P("vorher.pdf")))), Ct)
                .WaitAsync(TimeSpan.FromSeconds(10), Ct);                   // hinge das Lesen am Schreiben: TimeoutException
            Assert.Equal((1, 1, 0L), (files, hits, pending));
            Assert.NotNull(one);
            Assert.False(batch.IsCompleted);
        }
        finally { release.Set(); }
        await batch;
        Assert.Equal(301, s.FilesUnder(_root, Ct).Count());
        Assert.Equal(301, s.FilesContaining("vertrag", [], Ct).Count);
    }

    [Fact]
    public async Task Store_TwoReaders_OneWriter_Concurrent()
    {
        using IndexStore w = Writer();
        w.AddRoot(_root, []);
        using IndexStore r1 = Reader(), r2 = Reader();
        Assert.Throws<InvalidOperationException>(() => r1.UpsertMeta(P("x.pdf"), F("x.pdf")));
        Assert.Throws<InvalidOperationException>(() => r1.Batch(() => { }));

        const int N = 200;
        using var done = new CancellationTokenSource();
        Task writer = Task.Run(() =>
        {
            try
            {
                for (int i = 0; i < N; i += 10)
                    w.Batch(() => { for (int k = i; k < i + 10; k++) Doc(w, P($"Teil{k % 7}/{k}.pdf"), $"Kündigung Nummer {k}"); });
            }
            finally { done.Cancel(); }
        }, Ct);
        int Loop(ISearchIndex r)
        {
            int rounds = 0;
            while (!done.IsCancellationRequested || rounds == 0)
            {
                int under = r.FilesUnder(_root, Ct).Count(), hits = r.FilesContaining("kündig", [_root], Ct).Count;
                Assert.True(hits <= N && under <= N);
                Assert.Equal(_root, Assert.Single(r.Roots()).Path);
                rounds++;
            }
            return rounds;
        }
        Task<int> a = Task.Run(() => Loop(r1), Ct), b = Task.Run(() => Loop(r2), Ct), c = Task.Run(() => Loop(w), Ct);
        await Task.WhenAll(writer, a, b, c);
        foreach (ISearchIndex r in new ISearchIndex[] { r1, r2, w })
        {
            Assert.Equal(N, r.FilesUnder(_root, Ct).Count());
            Assert.Equal(N, r.FilesContaining("kündig", [], Ct).Count);
            Assert.Equal(N, r.Roots()[0].Documents);
        }
    }

    // ---- Schreibsperre ----

    [Fact]
    public void Lock_SecondWriter_Null_FreeAfterDispose()
    {
        Assert.False(Directory.Exists(_place.Dir));
        using (IDisposable? first = IndexLock.TryAcquireWriter(_place))
        {
            Assert.NotNull(first);
            Assert.True(File.Exists(FsPath.Combine(_place.Dir, "writer.lock")));
            Assert.Null(IndexLock.TryAcquireWriter(_place));
            Assert.Null(IndexLock.TryAcquireWriter(_place));
        }
        using IDisposable? again = IndexLock.TryAcquireWriter(_place);
        Assert.NotNull(again);
    }

    // ---- beschädigt ----

    /// <summary>Überschreibt die erste Seite der Tabelle files mit Unsinn: die Datei öffnet, <c>quick_check</c> meldet den Schaden.</summary>
    void CorruptFilesTable()
    {
        long page, size;
        using (SqliteConnection c = IndexDb.Open(_place.DbFile, readOnly: true))
        {
            page = Scalar(c, @"SELECT rootpage FROM sqlite_master WHERE name = 'files'");
            size = Scalar(c, @"PRAGMA page_size");
        }
        using FileStream f = new(_place.DbFile, FileMode.Open, FileAccess.Write);
        f.Position = (page - 1) * size;
        f.Write(Enumerable.Repeat((byte)0xEE, (int)size).ToArray());
    }

    string[] Defekt() => Directory.GetFiles(_place.Dir, "index.defekt-*").Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;

    /// <summary>
    /// Die beiseitegelegte Datenbank; daneben höchstens ihr -wal und -shm mit demselben Stamm (die lesende Prüfung einer Datei im WAL-Modus
    /// legt beide an, wenn sie fehlen).
    /// </summary>
    string MovedDb()
    {
        string[] moved = Defekt();
        Assert.NotEmpty(moved);
        Assert.All(moved.Skip(1), m => Assert.Contains(m, new[] { moved[0] + "-shm", moved[0] + "-wal" }));
        return moved[0];
    }

    [Fact]
    public void Store_Corrupt_RenamedNotDiscarded_NoticeShown_RootsIncomplete()
    {
        using (IndexStore w = Writer())
        {
            w.AddRoot(_root, [P("Privat")]);
            for (int i = 0; i < 30; i++) Doc(w, P($"{i}.pdf"), "Kündigung");
            w.SetRootState(_root, complete: true, reachable: true);
        }
        CorruptFilesTable();
        byte[] before = File.ReadAllBytes(_place.DbFile);

        using (IndexStore? r = IndexStore.Open(_place, _fs, writer: false, out string? readerNotice))
        {
            Assert.Null(r);
            Assert.Equal(L.T("Der Suchindex ist gerade nicht lesbar – gesucht wird ohne Index."), readerNotice);
        }
        Assert.Empty(Defekt());                                       // ein Leser benennt nichts um

        IndexStore? s = IndexStore.Open(_place, _fs, writer: true, out string? notice);
        Assert.NotNull(s);
        using (s)
        {
            string renamed = FsPath.Combine(_place.Dir, MovedDb());
            Assert.Matches(@"^index\.defekt-\d{8}-\d{6}\.db$", FsPath.Name(renamed));
            Assert.Equal(before, File.ReadAllBytes(renamed));         // nicht verworfen, unverändert
            Assert.Equal(L.F("Der Suchindex war beschädigt und wird neu aufgebaut. Die alte Datei liegt unter {0}.", renamed), notice);
            IndexRoot root = Assert.Single(s.Roots());
            Assert.Equal((_root, false, 0L), (root.Path, root.Complete, root.Files));
            Assert.Equal(new[] { P("Privat") }, root.Excluded);
            Doc(s, P("neu.pdf"), "Kündigung");                         // die neue Datei funktioniert
            Assert.Single(s.FilesContaining("kündig", [], Ct));
        }
        using IndexStore again = Writer();                             // beim nächsten Öffnen kein Hinweis mehr
        Assert.Single(again.FilesUnder(_root, Ct));
    }

    [Fact]
    public void Store_Corrupt_ReaderGetsNull_WithNotice()
    {
        // noch kein Index: kein Index, kein Hinweis
        Assert.Null(IndexStore.Open(_place, _fs, writer: false, out string? none));
        Assert.Null(none);

        Directory.CreateDirectory(_place.Dir);
        byte[] junk = System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Das ist keine Datenbank. ", 400)));
        File.WriteAllBytes(_place.DbFile, junk);
        File.WriteAllBytes(_place.DbFile + "-wal", [1, 2, 3]);
        File.WriteAllBytes(_place.DbFile + "-shm", [4, 5, 6]);

        IndexStore? r = IndexStore.Open(_place, _fs, writer: false, out string? notice);
        Assert.Null(r);
        Assert.Equal(L.T("Der Suchindex ist gerade nicht lesbar – gesucht wird ohne Index."), notice);
        Assert.Equal(junk, File.ReadAllBytes(_place.DbFile));
        Assert.Empty(Defekt());

        // der Schreiber benennt alle drei Dateien um und legt eine neue an
        IndexStore? w = IndexStore.Open(_place, _fs, writer: true, out string? writerNotice);
        Assert.NotNull(w);
        using (w)
        {
            string[] moved = Defekt();
            Assert.Equal(3, moved.Length);
            string db = moved[0];
            Assert.Equal(new[] { db, db + "-shm", db + "-wal" }, moved);
            Assert.Equal(junk, File.ReadAllBytes(FsPath.Combine(_place.Dir, db)));
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(FsPath.Combine(_place.Dir, db + "-wal")));
            Assert.Contains(FsPath.Combine(_place.Dir, db), writerNotice);
            Assert.Empty(w.Roots());
        }
        using IndexStore reader = Reader();                           // die neue Datei ist lesbar
        Assert.Empty(reader.Roots());
    }

    [Fact]
    public void Store_UnknownUserVersion_TreatedAsCorrupt()
    {
        using (IndexStore w = Writer())
        {
            w.AddRoot(_root, []);
            Doc(w, P("a.pdf"), "Kündigung");
            w.SetRootState(_root, complete: true, reachable: true);
        }
        using (SqliteConnection c = IndexDb.Open(_place.DbFile, readOnly: false))
            Scalar(c, @"PRAGMA user_version = 99");

        Assert.Null(IndexStore.Open(_place, _fs, writer: false, out string? readerNotice));
        Assert.Equal(L.T("Der Suchindex ist gerade nicht lesbar – gesucht wird ohne Index."), readerNotice);
        Assert.Empty(Defekt());

        IndexStore? s = IndexStore.Open(_place, _fs, writer: true, out string? notice);
        Assert.NotNull(s);
        using (s)
        {
            string renamed = FsPath.Combine(_place.Dir, MovedDb());
            Assert.Equal(L.F("Der Suchindex war beschädigt und wird neu aufgebaut. Die alte Datei liegt unter {0}.", renamed), notice);
            IndexRoot root = Assert.Single(s.Roots());
            Assert.Equal((_root, false, 0L), (root.Path, root.Complete, root.Files));
        }
        using (SqliteConnection c = IndexDb.Open(_place.DbFile, readOnly: true))
            Assert.Equal(1L, Scalar(c, @"PRAGMA user_version"));
        using (SqliteConnection c = IndexDb.Open(FsPath.Combine(_place.Dir, Defekt()[0]), readOnly: true))
            Assert.Equal(99L, Scalar(c, @"PRAGMA user_version"));
    }

    [Fact]
    public void Store_Disposed_Throws()
    {
        IndexStore s = Writer();
        s.AddRoot(_root, []);
        s.Dispose();
        s.Dispose();
        Assert.Throws<ObjectDisposedException>(() => s.Roots());
        Assert.Throws<ObjectDisposedException>(() => s.UpsertMeta(P("a.pdf"), F("a.pdf")));
    }

    // ---- Fix-Runde 1 ----

    /// <summary>
    /// I1: Ausschlüsse gelten überall. Eine Datei gehört dem innersten Suchort, der sie nicht ausschließt; schließen alle sie aus, hat sie
    /// keine Zeile. Wird ein innerer Suchort entfernt, bekommt der äußere nur, was er nicht ausschließt (und wird unvollständig); der Rest
    /// wird gelöscht, samt der erkannten Texte, die sonst niemand benutzt.
    /// </summary>
    [Fact]
    public void Store_Exclusions_NestedRoots_HonouredEverywhere()
    {
        string inner = P("Belege");
        using IndexStore s = Writer();
        s.AddRoot(_root, [P("Belege/Privat")]);
        Doc(s, P("Belege/y.pdf"), "geteilt");
        Assert.False(s.UpsertMeta(P("Belege/Privat/vorher.pdf"), F("vorher.pdf")));   // nur der äußere Suchort, und der schließt aus
        Assert.Empty(s.FilesUnder(P("Belege/Privat"), Ct));

        s.AddRoot(inner, [P("Belege/Intern")]);
        long Files(string root) => s.Roots().Single(x => x.Path == root).Files;
        Assert.Equal((0L, 1L), (Files(_root), Files(inner)));                          // y geht an den inneren
        Doc(s, P("Belege/Privat/x.pdf"));
        s.SetText(P("Belege/Privat/x.pdf"), Pages("privat"), Sha('1'), ocr: true, F("x.pdf"));
        Doc(s, P("Belege/Intern/z.pdf"), "intern");                                       // den schließt der innere aus: der äußere
        Assert.Equal(inner, s.RootOf(P("Belege/Privat/x.pdf"))?.Path);
        Assert.Equal(_root, s.RootOf(P("Belege/Intern/z.pdf"))?.Path);
        Assert.Equal((1L, 2L), (Files(_root), Files(inner)));
        Directory.CreateDirectory(_place.OcrDir);
        string ocr = FsPath.Combine(_place.OcrDir, Sha('1') + ".txt");
        File.WriteAllText(ocr, "privat");
        s.SetRootState(_root, complete: true, reachable: null);

        s.RemoveRoot(inner);
        Assert.Equal(new[] { P("Belege/Intern/z.pdf"), P("Belege/y.pdf") }.Order(), PathsUnder(s, _root).Order());   // y zurück, x nicht
        Assert.Empty(s.FilesUnder(P("Belege/Privat"), Ct));
        Assert.Empty(s.FilesContaining("privat", [], Ct));
        Assert.False(File.Exists(ocr));
        Assert.False(Assert.Single(s.Roots()).Complete);                                  // hat Einträge bekommen: neu abgleichen

        // geänderte Ausschlüsse: was jetzt ausgeschlossen ist, fällt heraus
        s.AddRoot(_root, [P("Belege/Privat"), P("Belege/Intern")]);
        Assert.Equal(new[] { P("Belege/y.pdf") }, PathsUnder(s, _root));
        // in einen ausgeschlossenen Ordner verschoben: nicht mehr im Index
        s.Move(P("Belege/y.pdf"), P("Belege/Privat/y.pdf"));
        Assert.Empty(s.FilesUnder(_root, Ct));
        s.Dispose();
        AssertFtsConsistent();
    }

    /// <summary>M1 (Review Focus 4): Zeichen mit Bedeutung in FTS5 werden wörtlich gesucht – und auch gefunden.</summary>
    [Fact]
    public void Store_FtsSyntaxCharacters_FoundLiterally()
    {
        using IndexStore s = Writer();
        s.AddRoot(_root, []);
        string odd = P("Sonderzeichen.pdf");
        Doc(s, odd, "Vermerk R-1043 AND x; Abstand NEAR(x, y); Zitat \"a\"b; Muster *ab*; Feld col:wert");
        Doc(s, P("Brief.pdf"), "Rechnung Musterstadt");
        long id = IdOf(s, odd);
        foreach (string literal in new[] { "AND", "R-1043 AND x", "NEAR(", "NEAR(x, y)", "\"a\"b", "\"a\"", "*ab*", "*ab", "col:wert", "col:" })
            Assert.Equal(new[] { id }, s.FilesContaining(literal, [], Ct));
        Assert.Empty(s.FilesContaining("NEAR(y", [], Ct));
        Assert.Empty(s.FilesContaining("col:feld", [], Ct));
        Assert.Empty(s.FilesContaining("\"x\"", [], Ct));
    }

    /// <summary>M4: Verschieben in einen vorhandenen Ordner ersetzt nur gleichnamige Einträge; die übrigen dort bleiben.</summary>
    [Fact]
    public void Store_Move_IntoExistingFolder_OnlyCollisionsReplaced()
    {
        using IndexStore s = Writer();
        s.AddRoot(_root, []);
        Doc(s, P("Neu/x.pdf"), "neues x");
        Doc(s, P("Neu/sub/y.pdf"), "neues y");
        Doc(s, P("Ziel/x.pdf"), "altes x");
        Doc(s, P("Ziel/behalten.pdf"), "bleibt");
        Doc(s, P("Ziel/sub/z.pdf"), "bleibt auch");
        long x = IdOf(s, P("Neu/x.pdf"));

        s.Move(P("Neu"), P("Ziel"));
        Assert.Equal(new[] { P("Ziel/behalten.pdf"), P("Ziel/x.pdf"), P("Ziel/sub/y.pdf"), P("Ziel/sub/z.pdf") }.Order(),
            PathsUnder(s, P("Ziel")).Order());
        Assert.Equal(x, IdOf(s, P("Ziel/x.pdf")));
        Assert.Equal(new[] { "neues x" }, s.PageTexts(P("Ziel/x.pdf")));
        Assert.Empty(s.FilesContaining("altes x", [], Ct));
        Assert.Empty(s.FilesUnder(P("Neu"), Ct));
        s.Dispose();
        AssertFtsConsistent();
    }

    /// <summary>
    /// M5 (Vertrag für Task 6): SetText bekommt die Angaben, mit denen die Datei gelesen wurde. Hat sie sich seitdem geändert (UpsertMeta mit
    /// neuer Größe oder Zeit), wird der alte Text nicht als „indiziert“ gespeichert, die Datei bleibt zu lesen.
    /// </summary>
    [Fact]
    public void Store_SetText_StaleMeta_NotIndexed_StaysPending()
    {
        using IndexStore s = Writer();
        s.AddRoot(_root, []);
        string pdf = P("Scan-1.pdf");
        Assert.True(s.UpsertMeta(pdf, F("Scan-1.pdf", 100)));
        FileEntry read = Assert.Single(s.PendingTexts(10)).Entry;           // so hat der Indexer sie gelesen
        Assert.True(s.UpsertMeta(pdf, F("Scan-1.pdf", 120)));               // inzwischen neu geschrieben

        Assert.False(s.SetText(pdf, Pages("alter Inhalt"), Sha('1'), false, read));
        IndexedFile f = Assert.Single(s.PendingTexts(10));
        Assert.Equal((TextState.Pending, (string?)null), (f.State, f.Sha));
        Assert.Null(s.PageTexts(pdf));
        Assert.Empty(s.FilesContaining("alter Inhalt", [], Ct));
        Assert.False(s.SetText(pdf, Pages("alter Inhalt"), null, false, F("Scan-1.pdf", 120, March.AddMinutes(-1))));   // nur die Zeit anders

        Assert.True(s.SetText(pdf, Pages("neuer Inhalt"), null, false, f.Entry));
        Assert.Equal(new[] { "neuer Inhalt" }, s.PageTexts(pdf));
        Assert.Empty(s.PendingTexts(10));
        Assert.False(s.SetText(P("weg.pdf"), Pages("x"), null, false, F("weg.pdf")));   // nicht (mehr) im Index
    }

    /// <summary>Seiten, deren Lesen an einer Stelle scheitert – eine Schreibmethode bricht mittendrin ab.</summary>
    sealed class FailingPages(int failAt, params string[] pages) : IReadOnlyList<string>
    {
        public string this[int index] => index == failAt ? throw new InvalidOperationException("Lesefehler") : pages[index];
        public int Count => pages.Length;
        public IEnumerator<string> GetEnumerator() { for (int i = 0; i < Count; i++) yield return this[i]; }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>
    /// M6: In einem Stapel nimmt ein Fehler nur seinen Teil zurück (SAVEPOINT): eine Schreibmethode, die mittendrin scheitert, hinterlässt
    /// nichts, ein gescheiterter innerer Stapel ebenso – der Rest des äußeren Stapels gilt.
    /// </summary>
    [Fact]
    public void Store_Batch_NestedFailure_OnlyItsPartRolledBack()
    {
        string ocr = FsPath.Combine(_place.OcrDir, Sha('1') + ".txt");
        using IndexStore s = Writer();
        s.AddRoot(_root, []);
        Doc(s, P("alt.pdf"));
        s.SetText(P("alt.pdf"), Pages("alter Text"), Sha('1'), ocr: true, F("alt.pdf"));
        Directory.CreateDirectory(_place.OcrDir);
        File.WriteAllText(ocr, "alter Text");

        s.Batch(() =>
        {
            Doc(s, P("eins.pdf"), "Stapel eins");
            Assert.Throws<InvalidOperationException>(() => s.SetText(P("alt.pdf"),
                new IndexText(new FailingPages(1, "neu 1", "neu 2"), true, false, TextState.Indexed, null), null, false, F("alt.pdf")));
            Assert.Throws<InvalidOperationException>(() => s.Batch(() =>
            {
                Doc(s, P("zwei.pdf"), "Stapel zwei");
                s.RemoveRoot(_root);
                throw new InvalidOperationException("Absicht");
            }));
            Doc(s, P("drei.pdf"), "Stapel drei");
        });
        Assert.Equal(new[] { P("alt.pdf"), P("drei.pdf"), P("eins.pdf") }, PathsUnder(s, _root));
        Assert.Equal(new[] { "alter Text" }, s.PageTexts(P("alt.pdf")));
        IndexedFile alt = s.Get(IdOf(s, P("alt.pdf")))!;
        Assert.Equal((TextState.Indexed, Sha('1'), true), (alt.State, alt.Sha, alt.Ocr));
        Assert.Empty(s.FilesContaining("neu 1", [], Ct));
        Assert.Single(s.Roots());
        Assert.True(File.Exists(ocr));                                    // das zurückgenommene RemoveRoot löscht nichts
        s.Dispose();
        AssertFtsConsistent();
    }

    /// <summary>M9: RootOf achtet auf Ausschlüsse (ausgeschlossener Ordner = kein Index) und zählt nur den gefundenen Suchort.</summary>
    [Fact]
    public void Store_RootOf_HonoursExclusions_CountsThatRoot()
    {
        using IndexStore s = Writer();
        s.AddRoot(_root, [P("Privat")]);
        s.AddRoot(_t.P("Belege"), []);
        Doc(s, P("a.pdf"), "Text");
        Doc(s, P("b.jpg"));
        Doc(s, P("c.pdf"));
        Doc(s, _t.P("Belege/d.pdf"), "Beleg");
        IndexRoot? r = s.RootOf(P("x/y.pdf"));
        Assert.NotNull(r);
        Assert.Equal((_root, 3L, 2L, 1L, false, true), (r.Path, r.Files, r.Documents, r.Pending, r.Complete, r.Reachable));
        Assert.Equal(new[] { P("Privat") }, r.Excluded);
        Assert.Null(s.RootOf(P("Privat")));
        Assert.Null(s.RootOf(P("Privat/z.pdf")));
        Assert.Equal(1L, s.RootOf(_t.P("Belege"))?.Files);
    }

    /// <summary>M3: Ist die beschädigte Datei offen (ein anderes Programm), scheitert das Umbenennen; -wal und -shm kommen zurück.</summary>
    [Fact]
    public void Store_Corrupt_RenameBlocked_RolledBack()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Nur unter Windows sperrt eine offene Datei das Umbenennen.");
        using (IndexStore w = Writer())
        {
            w.AddRoot(_root, []);
            for (int i = 0; i < 30; i++) Doc(w, P($"{i}.pdf"), "Kündigung");
        }
        CorruptFilesTable();
        byte[] before = File.ReadAllBytes(_place.DbFile);

        IOException e;
        using (new FileStream(_place.DbFile, FileMode.Open, FileAccess.Read, FileShare.Read))    // ohne FileShare.Delete
            e = Assert.Throws<IOException>(() => IndexStore.Open(_place, _fs, writer: true, out _));
        Assert.Contains(_place.DbFile, e.Message);
        Assert.Empty(Defekt());                                                                 // alles zurückbenannt
        Assert.Equal(before, File.ReadAllBytes(_place.DbFile));
        Assert.True(File.Exists(_place.DbFile + "-wal"));
        Assert.True(File.Exists(_place.DbFile + "-shm"));

        IndexStore? s = IndexStore.Open(_place, _fs, writer: true, out string? notice);         // nicht mehr offen: jetzt klappt es
        Assert.NotNull(s);
        using (s) Assert.Contains(FsPath.Combine(_place.Dir, MovedDb()), notice);
    }

    /// <summary>M3: Lässt sich beim Zurücknehmen eine Datei nicht zurückbenennen, nennt die Ausnahme sie – nichts wird still verschluckt.</summary>
    [Fact]
    public void MoveAside_RenameBackFails_NamesStrandedFiles()
    {
        Directory.CreateDirectory(_place.Dir);
        foreach (string suffix in new[] { "", "-wal", "-shm" }) File.WriteAllText(_place.DbFile + suffix, "Inhalt" + suffix);
        void Move(string from, string to)
        {
            if (from == _place.DbFile) throw new IOException("gesperrt");
            if (to == _place.DbFile + "-wal") throw new IOException("zurück gesperrt");
            File.Move(from, to);
        }
        IOException e = Assert.Throws<IOException>(() => IndexStore.MoveAside(_place, Move));
        string stranded = FsPath.Combine(_place.Dir, Assert.Single(Defekt()));
        Assert.EndsWith(".db-wal", stranded);
        Assert.Contains(stranded, e.Message);
        Assert.Equal("Inhalt-wal", File.ReadAllText(stranded));
        Assert.Equal("Inhalt-shm", File.ReadAllText(_place.DbFile + "-shm"));                 // zurückbenannt
        Assert.Equal("Inhalt", File.ReadAllText(_place.DbFile));

        // gelingt das Zurückbenennen: alles wieder am Platz, die Meldung nennt die Datei
        File.Move(stranded, _place.DbFile + "-wal");
        IOException e2 = Assert.Throws<IOException>(() => IndexStore.MoveAside(_place, (from, to) =>
        {
            if (from == _place.DbFile) throw new IOException("gesperrt");
            File.Move(from, to);
        }));
        Assert.Empty(Defekt());
        Assert.Contains(_place.DbFile, e2.Message);
        Assert.Equal("Inhalt-wal", File.ReadAllText(_place.DbFile + "-wal"));
    }

    /// <summary>M3: Scheitert das Anlegen der neuen Datei, nachdem die alte beiseitegelegt ist, nennt die Ausnahme die beiseitegelegte.</summary>
    [Fact]
    public void OpenWriter_FailsAfterMoveAside_NamesMovedFile()
    {
        Directory.CreateDirectory(_place.DbFile);                    // an der Stelle der neuen Datei liegt ein Ordner: Anlegen scheitert
        string moved = FsPath.Combine(_place.Dir, "index.defekt-20260101-000000.db");
        IOException e = Assert.Throws<IOException>(() => IndexStore.OpenWriter(_place, _fs.NameComparer, [], moved).Dispose());
        Assert.Contains(moved, e.Message);
    }
}

/// <summary>Allein (nie parallel zu anderen Tests): schaltet die Sprache um.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class IndexLanguageCollection
{
    public const string Name = "Suchindex: Sprache";
}

/// <summary>M8: Meldungen, die bis zur Oberfläche kommen können, sind übersetzt.</summary>
[Collection(IndexLanguageCollection.Name)]
public sealed class IndexLanguageTests : IDisposable
{
    readonly TempTree _t = new("aitri-index-lang-");

    public void Dispose()
    {
        L.Init("de");
        SqliteConnection.ClearAllPools();
        _t.Dispose();
    }

    [Fact]
    public void Messages_ReachingTheUser_Translated()
    {
        var fs = new FakeFileSystem();
        var place = new IndexPlace(_t.P("Index"), false);
        using (IndexStore? w = IndexStore.Open(place, fs, writer: true, out _)) Assert.NotNull(w);
        L.Init("en");
        IndexStore? r = IndexStore.Open(place, fs, writer: false, out _);
        Assert.NotNull(r);
        using (r)
        {
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => r.AddRoot(_t.P("Archiv"), []));
            Assert.Equal("The index is maintained by another ai.TRI window.", e.Message);
        }
        IOException wal = Assert.Throws<IOException>(() => IndexDb.Open(@":memory:", readOnly: false).Dispose());
        Assert.StartsWith("The search index cannot be created in :memory:", wal.Message);
    }
}
