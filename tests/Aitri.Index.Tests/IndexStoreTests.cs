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
        if (pages.Length > 0) s.SetText(path, Pages(pages), null, false);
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
        s.SetText(pdf, Pages("Rechnung"), null, false);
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
        s.SetText(pdf, new IndexText([], false, false, TextState.Protected, "kennwortgeschützt"), null, false);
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
            Sha('a'), false);
        Doc(s, rechnung, "Rechnung R-1043 über 120 Euro");
        s.UpsertMeta(scan, F("Scan.pdf"));
        s.SetText(scan, new IndexText([], true, false, TextState.NoTextLayer, "keine Textebene"), Sha('b'), false);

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
        s.SetText(vertrag, Pages("Nachtrag"), Sha('a'), false);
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
        s.SetText(lower, Pages("Beschwerde"), null, false);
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
        s.SetText(P("scan1.pdf"), ocrText("nur hier erkannt"), Sha('1'), ocr: true);
        s.UpsertMeta(P("scan2.pdf"), F("scan2.pdf"));
        s.SetText(P("scan2.pdf"), ocrText("geteilt erkannt"), Sha('2'), ocr: true);
        s.UpsertMeta(FsPath.Combine(belege, "kopie.pdf"), F("kopie.pdf"));
        s.SetText(FsPath.Combine(belege, "kopie.pdf"), ocrText("geteilt erkannt"), Sha('2'), ocr: true);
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
        s.SetText(P("scan.pdf"), Pages("erkannt"), Sha('1'), ocr: true);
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
        s.SetText(P("0.pdf"), Pages("erkannt"), Sha('1'), ocr: true);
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
}
