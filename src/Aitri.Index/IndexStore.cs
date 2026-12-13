using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Aitri;

/// <summary>
/// Der Suchindex in einer SQLite-Datei (Konzept 5.2): alle Dateien der Suchorte mit Metadaten, für Dokumente der Text je Seite mit einem
/// FTS5-Trigramm-Index. Pfade werden nach <see cref="IFileSystem.NameComparer"/> verglichen (Kollation <c>aitri</c>).
/// <para>Ausschlüsse gelten überall: Eine Datei gehört dem innersten Suchort, der sie enthält und nicht ausschließt; schließen alle sie aus,
/// steht sie nicht im Index. Jede Datei steht höchstens einmal darin.</para>
/// <para>Threads (ein Speicher wird vom Indexer und zugleich von Suche, flacher Ansicht und Einstellungen benutzt): Geschrieben wird über die
/// eine Schreibverbindung unter einer Sperre; mehrere Schreibaufrufe in einer Transaktion über <see cref="Batch"/>. Jeder Leseaufruf hat
/// für seine Dauer eine eigene Verbindung nur zum Lesen, die er mit keinem anderen Thread teilt (ruhende werden wiederverwendet) – er wartet
/// nicht auf einen laufenden Stapel und sieht den zuletzt bestätigten Stand (WAL).</para>
/// <para>Alle Aufrufe lesen oder schreiben die Datenbank: nicht auf dem UI-Thread.</para>
/// </summary>
public sealed partial class IndexStore : ISearchIndex
{
    const string FileColumns = @"id, dir, name, size, mtime_ticks, attrs, state, reason, truncated, ocr, sha";

    /// <summary>SQLITE_INTERRUPT: eine Abfrage wurde über das Abbruch-Token unterbrochen.</summary>
    const int Interrupted = 9;

    readonly StringComparer _cmp;
    /// <summary>Schreibverbindung (nur beim Schreiber); alles daran nur unter <see cref="_write"/>.</summary>
    readonly SqliteConnection? _w;
    readonly object _write = new();
    /// <summary>Vorbereitete Befehle der Schreibverbindung, je SQL einer.</summary>
    readonly Dictionary<string, SqliteCommand> _cmds = new(StringComparer.Ordinal);
    SqliteTransaction? _tx;
    /// <summary>Tiefe der verschachtelten Schreibaufrufe in einer Transaktion (je einer ein SAVEPOINT).</summary>
    int _depth;
    /// <summary>Ein verschachtelter Schreibaufruf ließ sich nicht zurücknehmen: die ganze Transaktion darf nicht bestätigt werden.</summary>
    bool _doomed;
    /// <summary>Suchorte der Schreibverbindung; null = neu lesen.</summary>
    List<RootRow>? _roots;
    /// <summary>Erkannte Texte, die erst nach dem Bestätigen der laufenden Transaktion gelöscht werden.</summary>
    List<string>? _ocrAfterCommit;
    /// <summary>Ruhende Leseverbindungen (siehe <see cref="Read"/>).</summary>
    readonly Stack<SqliteConnection> _idle = new();
    const int MaxIdle = 4;
    volatile bool _disposed;
    /// <summary>Die erkannten Texte (<c>Ocr\&lt;sha&gt;.txt</c>): gelöscht wird nur über sie (F13, die eine Stelle für diese Dateien).</summary>
    readonly OcrStore _ocr;

    /// <summary>Ein Suchort: Id, Pfad, ausgeschlossene Ordner (beim Lesen auch die Zustände).</summary>
    sealed record RootRow(long Id, string Path, IReadOnlyList<string> Excluded, bool Complete = false, bool Reachable = true);

    IndexStore(IndexPlace place, StringComparer cmp, SqliteConnection? writer)
    {
        Place = place;
        _cmp = cmp;
        _w = writer;
        _ocr = new OcrStore(place.OcrDir);
    }

    public IndexPlace Place { get; }

    public bool IsWriter => _w != null;

    // ================================================================ Schreiben

    /// <summary>
    /// Führt <paramref name="write"/> als eine Transaktion aus: alles oder nichts – eine Ausnahme nimmt alles darin zurück und wird
    /// weitergegeben –, und 100.000 Zeilen kosten eine Bestätigung statt 100.000. Nur synchron (kein await darin) und nur mit Aufrufen dieses
    /// Speichers. Jeder Schreibaufruf darin – auch ein innerer <see cref="Batch"/> – ist ein eigener SAVEPOINT: scheitert er, wird nur sein
    /// Teil zurückgenommen, auch wenn der Aufrufer die Ausnahme abfängt und weitermacht. Leser sehen den Stapel erst nach dem Bestätigen;
    /// erkannte Texte, die dabei verwaisen, werden erst danach gelöscht.
    /// </summary>
    public void Batch(Action write)
    {
        ArgumentNullException.ThrowIfNull(write);
        Write(write);
    }

    /// <summary>
    /// Legt einen Suchort an (unvollständig, erreichbar) bzw. ändert seine Ausschlüsse; geänderte Ausschlüsse machen ihn unvollständig (der
    /// Abgleich holt nach). Danach gehört jede Datei darunter wieder ihrem Suchort (innerster, der sie nicht ausschließt): Einträge wechseln
    /// den Suchort (der empfangende wird unvollständig) oder fallen heraus, wenn alle sie ausschließen – samt erkannter Texte, die sonst
    /// niemand benutzt.
    /// </summary>
    public void AddRoot(string path, IReadOnlyList<string> excluded)
    {
        ArgumentNullException.ThrowIfNull(excluded);
        string p = N(path);
        List<string> ex = excluded.Select(N).Distinct(_cmp).ToList();
        string json = JsonSerializer.Serialize(ex);
        Write(() =>
        {
            RootRow? root = RootRows().Find(r => _cmp.Equals(r.Path, p));
            if (root != null)
            {
                if (root.Excluded.Count == ex.Count && root.Excluded.All(b => ex.Contains(b, _cmp))) return;
                Cmd(@"UPDATE roots SET excluded_json = $e, complete = 0 WHERE id = $r", (@"$e", json), (@"$r", root.Id)).ExecuteNonQuery();
            }
            else
                Cmd(@"INSERT INTO roots(path, excluded_json, complete, reachable) VALUES ($p, $e, 0, 1)", (@"$p", p), (@"$e", json)).ExecuteNonQuery();
            _roots = null;
            Rehome(SubtreeRows(p), without: 0);
        });
    }

    /// <summary>
    /// Entfernt einen Suchort (Konzept 5.2: er verliert seine Einträge). Liegt er in einem anderen, bekommt der nur die Einträge, die er nicht
    /// ausschließt (und wird unvollständig); alle übrigen werden gelöscht. Erkannte Texte (<c>Ocr\&lt;sha&gt;.txt</c>) werden nur gelöscht,
    /// wenn ihre Prüfsumme in einem gelöschten Eintrag vorkam und in keinem verbleibenden (F13) – einen anderswo benutzten oder fremden
    /// Text nie. Nichts hier entfernt einen Suchort von selbst (F21: die Einstellungen sind maßgeblich).
    /// </summary>
    public void RemoveRoot(string path)
    {
        string p = N(path);
        Write(() =>
        {
            RootRow? root = RootRows().Find(r => _cmp.Equals(r.Path, p));
            if (root == null) return;
            bool nested = RootRows().Exists(r => r.Id != root.Id && FsPath.IsSameOrInside(r.Path, root.Path, _cmp));
            if (nested)
                Rehome(RowsOfRoot(root.Id), without: root.Id);
            else
            {
                var orphans = new List<string>();
                using (SqliteDataReader r = Cmd(@"SELECT DISTINCT f.sha FROM files f WHERE f.root_id = $r AND f.sha IS NOT NULL
                    AND NOT EXISTS (SELECT 1 FROM files o WHERE o.sha = f.sha AND o.root_id <> $r)", (@"$r", root.Id)).ExecuteReader())
                    while (r.Read()) orphans.Add(r.GetString(0));
                (_ocrAfterCommit ??= []).AddRange(orphans);
            }
            Cmd(@"DELETE FROM roots WHERE id = $r", (@"$r", root.Id)).ExecuteNonQuery();   // ON DELETE CASCADE: Dateien, Seiten, FTS
            _roots = null;
        });
    }

    /// <summary>Setzt „vollständig“ und/oder „erreichbar“ eines Suchorts (null = unverändert).</summary>
    public void SetRootState(string path, bool? complete, bool? reachable)
    {
        string p = N(path);
        Write(() => Cmd(@"UPDATE roots SET complete = coalesce($c, complete), reachable = coalesce($re, reachable) WHERE path = $p",
            (@"$c", Bit(complete)), (@"$re", Bit(reachable)), (@"$p", p)).ExecuteNonQuery());
    }

    /// <summary>
    /// Trägt eine Datei mit ihren Metadaten ein oder führt sie nach. true = ihr Text muss (neu) gelesen werden: ein Dokument
    /// (<see cref="ContentTypes.IsIndexed"/>), das neu ist oder dessen Größe oder Änderungszeit sich geändert hat – sein alter Text gilt
    /// dann nicht mehr (Zustand <see cref="TextState.Pending"/>). Gehört die Datei keinem Suchort (keiner enthält sie oder alle, die sie
    /// enthalten, schließen sie aus): kein Eintrag (ein vorhandener entfällt), false.
    /// </summary>
    public bool UpsertMeta(string path, FileEntry e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.IsDir) throw new ArgumentException(@"The search index holds files only, not folders.", nameof(e));
        (string dir, string name) = Split(path);
        bool doc = ContentTypes.IsIndexed(name);
        long size = e.Size, ticks = e.ModifiedUtc.Ticks, attrs = AttrsOf(e);
        bool needsText = false;
        Write(() =>
        {
            RootRow? owner = Owner(FsPath.Combine(dir, name));
            List<MetaRow> rows = MetaAt(dir, name);
            if (owner == null)
            {
                foreach (MetaRow row in rows) Delete(row.Id);
                return;
            }
            if (rows.Count == 0)
            {
                Cmd(@"INSERT INTO files(root_id, dir, name, ext, size, mtime_ticks, attrs, state) VALUES ($r, $d, $n, $x, $s, $m, $a, $st)",
                    (@"$r", owner.Id), (@"$d", dir), (@"$n", name), (@"$x", ContentTypes.Extension(name)), (@"$s", size), (@"$m", ticks),
                    (@"$a", attrs), (@"$st", InitialState(name).ToString())).ExecuteNonQuery();
                needsText = doc;
                return;
            }
            MetaRow old = rows[0];
            foreach (MetaRow extra in rows.Skip(1)) Delete(extra.Id);      // nur zur Sicherheit: jede Datei steht höchstens einmal im Index
            if (old.RootId != owner.Id) Cmd(@"UPDATE files SET root_id = $r WHERE id = $id", (@"$r", owner.Id), (@"$id", old.Id)).ExecuteNonQuery();
            bool changed = old.Size != size || old.Ticks != ticks;
            if (changed && doc)
            {
                Cmd(@"DELETE FROM pages WHERE file_id = $id", (@"$id", old.Id)).ExecuteNonQuery();
                Cmd(@"UPDATE files SET name = $n, size = $s, mtime_ticks = $m, attrs = $a, state = 'Pending', reason = NULL, truncated = 0, ocr = 0, sha = NULL
                    WHERE id = $id", (@"$n", name), (@"$s", size), (@"$m", ticks), (@"$a", attrs), (@"$id", old.Id)).ExecuteNonQuery();
                needsText = true;
            }
            else if (changed || old.Attrs != attrs || !string.Equals(old.Name, name, StringComparison.Ordinal))
                Cmd(@"UPDATE files SET name = $n, size = $s, mtime_ticks = $m, attrs = $a WHERE id = $id",
                    (@"$n", name), (@"$s", size), (@"$m", ticks), (@"$a", attrs), (@"$id", old.Id)).ExecuteNonQuery();
        });
        return needsText;
    }

    /// <summary>
    /// Speichert das Ergebnis des Lesens: der Text je Seite (nur bei <see cref="TextState.Indexed"/>; ersetzt den bisherigen vollständig),
    /// Zustand, Grund, „gekürzt“, ob er aus der Texterkennung kommt, und die Prüfsumme (64 Hex-Zeichen, sonst
    /// <see cref="ArgumentException"/>).
    /// <para>Vertrag für den Indexer (Task 6): <paramref name="readFrom"/> sind die Angaben, mit denen die Datei gelesen wurde (z. B.
    /// <see cref="IndexedFile.Entry"/> aus <see cref="PendingTexts"/>). Stimmen Größe und Änderungszeit im Index nicht mehr damit überein –
    /// die Datei wurde inzwischen geändert und mit <see cref="UpsertMeta"/> nachgeführt –, wird nichts gespeichert: sie bleibt zu lesen
    /// (<see cref="TextState.Pending"/>), der veraltete Text kommt nie als „indiziert“ in den Index. false = nichts gespeichert (veraltet oder
    /// nicht mehr im Index).</para>
    /// </summary>
    public bool SetText(string path, IndexText t, string? sha, bool ocr, FileEntry readFrom)
    {
        ArgumentNullException.ThrowIfNull(t);
        ArgumentNullException.ThrowIfNull(readFrom);
        (string dir, string name) = Split(path);
        string? hash = sha == null ? null : NormalizeSha(sha);
        long size = readFrom.Size, ticks = readFrom.ModifiedUtc.Ticks;
        bool stored = false;
        Write(() =>
        {
            foreach (MetaRow row in MetaAt(dir, name))
            {
                if (row.Size != size || row.Ticks != ticks) continue;      // inzwischen geändert: bleibt zu lesen
                Cmd(@"DELETE FROM pages WHERE file_id = $id", (@"$id", row.Id)).ExecuteNonQuery();
                if (t.State == TextState.Indexed)
                    for (int i = 0; i < t.Pages.Count; i++)
                        Cmd(@"INSERT INTO pages(file_id, page, text) VALUES ($id, $p, $t)", (@"$id", row.Id), (@"$p", i + 1), (@"$t", t.Pages[i] ?? ""))
                            .ExecuteNonQuery();
                Cmd(@"UPDATE files SET state = $st, reason = $re, truncated = $tr, ocr = $o, sha = $sha WHERE id = $id",
                    (@"$st", t.State.ToString()), (@"$re", t.Reason), (@"$tr", t.Truncated ? 1 : 0), (@"$o", ocr ? 1 : 0), (@"$sha", hash),
                    (@"$id", row.Id)).ExecuteNonQuery();
                stored = true;
            }
        });
        return stored;
    }

    /// <summary>Entfernt eine Datei oder einen ganzen Ordner samt Unterordnern ('_' und '%' im Namen sind gewöhnliche Zeichen).</summary>
    public void Remove(string path)
    {
        string p = N(path);
        Write(() =>
        {
            var ids = new HashSet<long>(SubtreeRows(p).Select(x => x.Id));
            if (FsPath.Parent(p) is { } dir) ids.UnionWith(MetaAt(dir, FsPath.Name(p)).Select(x => x.Id));
            foreach (long id in ids) Delete(id);
        });
    }

    /// <summary>
    /// Führt eine umbenannte oder verschobene Datei bzw. einen ganzen Ordner nach: dieselben Einträge mit neuem Pfad, ihr Text bleibt. Am
    /// Ziel entfällt nur, was dort unter demselben Pfad stand (das Dateisystem hat es ersetzt); alle übrigen Einträge eines vorhandenen
    /// Zielordners bleiben. Was dabei keinem Suchort mehr gehört (aus allen hinaus oder in einen ausgeschlossenen Ordner), entfällt. Wechselt
    /// eine Datei durch den neuen Namen zwischen Dokument und Nicht-Dokument, gilt ihr Text nicht mehr (Dokument: neu lesen).
    /// </summary>
    public void Move(string from, string to)
    {
        string f = N(from), t = N(to);
        Write(() =>
        {
            List<MetaRow> file = FsPath.Parent(f) is { } fromDir ? MetaAt(fromDir, FsPath.Name(f)) : [];
            List<SubRow> subtree = SubtreeRows(f);
            if (file.Count == 0 && subtree.Count == 0) return;
            string? toDir = FsPath.Parent(t);
            var moving = new HashSet<long>(file.Select(x => x.Id).Concat(subtree.Select(x => x.Id)));
            var targets = new List<(long Id, string? Dir, string Name, string? OldName)>();
            foreach (MetaRow row in file) targets.Add((row.Id, toDir, FsPath.Name(t), row.Name));
            foreach (SubRow row in subtree)
            {
                string rel = FsPath.RelativeTo(f, row.Dir, _cmp) ?? "";
                targets.Add((row.Id, rel.Length == 0 ? t : FsPath.Combine(t, rel), row.Name, null));
            }
            // was am Ziel unter demselben Pfad stand, ist überholt – sonst nichts
            foreach ((_, string? dir, string name, _) in targets)
                if (dir != null)
                    foreach (MetaRow hit in MetaAt(dir, name))
                        if (!moving.Contains(hit.Id)) Delete(hit.Id);
            foreach ((long id, string? dir, string name, string? oldName) in targets)
            {
                if (dir == null)
                {
                    Delete(id);                                          // Ziel ohne Ordner (eine Wurzel): kein Dateipfad
                    continue;
                }
                if (!MoveRow(id, dir, name) || oldName == null) continue;  // keinem Suchort mehr / im Teilbaum bleibt der Name
                if (ContentTypes.IsIndexed(oldName) == ContentTypes.IsIndexed(name) && InitialState(oldName) == InitialState(name)) continue;
                Cmd(@"DELETE FROM pages WHERE file_id = $id", (@"$id", id)).ExecuteNonQuery();
                Cmd(@"UPDATE files SET state = $st, reason = NULL, truncated = 0, ocr = 0 WHERE id = $id",
                    (@"$st", InitialState(name).ToString()), (@"$id", id)).ExecuteNonQuery();
            }
        });
    }

    /// <summary>
    /// Dokumente, deren Text noch zu lesen ist (<see cref="TextState.Pending"/>), höchstens <paramref name="max"/>, älteste zuerst – mit
    /// <paramref name="afterId"/> nur die danach (zum Weiterblättern, wenn der Aufrufer manche auslässt, z. B. eines nicht erreichbaren
    /// Suchorts).
    /// </summary>
    public IReadOnlyList<IndexedFile> PendingTexts(int max, long afterId = 0)
    {
        var list = new List<IndexedFile>();
        Write(() =>
        {
            if (max <= 0) return;
            using SqliteDataReader r = Cmd(@"SELECT " + FileColumns + @" FROM files WHERE state = 'Pending' AND id > $after ORDER BY id LIMIT $max",
                (@"$after", afterId), (@"$max", max)).ExecuteReader();
            while (r.Read()) list.Add(ReadFile(r));
        });
        return list;
    }

    /// <summary>Alle Einträge mit dieser Prüfsumme (z. B. Kopien desselben Scans), älteste zuerst – für einen neu erkannten Text.</summary>
    public IReadOnlyList<IndexedFile> FilesWithSha(string sha)
    {
        string s = NormalizeSha(sha);
        using Lease lease = Read();
        using SqliteCommand cmd = lease.Connection.CreateCommand();
        cmd.CommandText = @"SELECT " + FileColumns + @" FROM files WHERE sha = $s ORDER BY id";
        cmd.Parameters.AddWithValue(@"$s", s);
        var list = new List<IndexedFile>();
        using SqliteDataReader r = cmd.ExecuteReader();
        while (r.Read()) list.Add(ReadFile(r));
        return list;
    }

    /// <summary>
    /// Leert den ganzen Index und gibt den Platz frei; erkannte Texte (<c>Ocr\&lt;sha&gt;.txt</c>) werden gelöscht, andere Dateien im Ordner
    /// bleiben. Auch die Suchorte sind danach weg: Soll neu aufgebaut werden („Jetzt neu aufbauen?“), legt der Aufrufer sie aus den
    /// Einstellungen wieder an (F21: die Einstellungen sind maßgeblich). Nicht innerhalb eines <see cref="Batch"/>.
    /// </summary>
    public void Clear()
    {
        lock (_write)
        {
            SqliteConnection w = Writable();
            if (_tx != null) throw new InvalidOperationException(@"Clear() is not allowed inside a Batch.");
            DisposeCommands();
            Exec(w, @"PRAGMA foreign_keys=OFF");                 // DROP ohne Löschen Zeile für Zeile; geht nur außerhalb einer Transaktion
            try
            {
                using SqliteTransaction tx = w.BeginTransaction();
                using (SqliteCommand cmd = w.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = DropSql + SchemaSql;
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            finally
            {
                _roots = null;
                Exec(w, @"PRAGMA foreign_keys=ON");
            }
            try
            {
                Exec(w, @"VACUUM");
                Exec(w, @"PRAGMA wal_checkpoint(TRUNCATE)");
            }
            catch (SqliteException) { }      // gibt nur Platz frei; liest gerade ein anderes Fenster, bleibt die Datei vorerst groß
        }
        DeleteAllOcr();
    }

    // ================================================================ Lesen

    public IReadOnlyList<IndexRoot> Roots()
    {
        using Lease lease = Read();
        using SqliteCommand cmd = lease.Connection.CreateCommand();
        cmd.CommandText = @"SELECT r.path, r.excluded_json, r.complete, r.reachable, count(f.id),
            coalesce(sum(f.state NOT IN ('None', 'Unsupported')), 0), coalesce(sum(f.state = 'Pending'), 0)
            FROM roots r LEFT JOIN files f ON f.root_id = r.id GROUP BY r.id ORDER BY r.path";
        var list = new List<IndexRoot>();
        using SqliteDataReader r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new IndexRoot(r.GetString(0), ParseExcluded(r.GetString(1)), r.GetInt64(2) != 0, r.GetInt64(3) != 0, r.GetInt64(4), r.GetInt64(5),
                r.GetInt64(6)));
        return list;
    }

    /// <summary>
    /// Der Suchort, dem <paramref name="path"/> gehört: der innerste, der ihn enthält und nicht ausschließt – ein ausgeschlossener Ordner hat
    /// keinen Index. Gezählt wird nur in diesem Suchort.
    /// </summary>
    public IndexRoot? RootOf(string path)
    {
        string p = N(path);
        using Lease lease = Read();
        SqliteConnection c = lease.Connection;
        var roots = new List<RootRow>();
        using (SqliteCommand cmd = c.CreateCommand())
        {
            cmd.CommandText = @"SELECT id, path, excluded_json, complete, reachable FROM roots";
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
                roots.Add(new RootRow(r.GetInt64(0), r.GetString(1), ParseExcluded(r.GetString(2)), r.GetInt64(3) != 0, r.GetInt64(4) != 0));
        }
        RootRow? owner = OwnerOf(roots, p);
        if (owner == null) return null;
        using (SqliteCommand cmd = c.CreateCommand())
        {
            cmd.CommandText = @"SELECT count(*), coalesce(sum(state NOT IN ('None', 'Unsupported')), 0), coalesce(sum(state = 'Pending'), 0)
                FROM files WHERE root_id = $r";
            cmd.Parameters.AddWithValue(@"$r", owner.Id);
            using SqliteDataReader r = cmd.ExecuteReader();
            r.Read();
            return new IndexRoot(owner.Path, owner.Excluded, owner.Complete, owner.Reachable, r.GetInt64(0), r.GetInt64(1), r.GetInt64(2));
        }
    }

    /// <summary>
    /// Wie <see cref="ISearchIndex.FilesUnder"/>. Zügig aufzählen: Solange die Aufzählung läuft, hält sie einen Lesestand offen – so lange
    /// kann kein WAL-Checkpoint zu Ende laufen, und das -wal wächst.
    /// </summary>
    public IEnumerable<IndexedFile> FilesUnder(string dir, CancellationToken ct)
    {
        string d = N(dir);
        ObjectDisposedException.ThrowIf(_disposed, this);
        return Walk(d, ct);
    }

    IEnumerable<IndexedFile> Walk(string dir, CancellationToken ct, string extraWhere = @"")
    {
        ct.ThrowIfCancellationRequested();
        using Lease lease = Read();
        SqliteConnection c = lease.Connection;
        using CancellationTokenRegistration reg = Interruptible(c, ct);
        var rootIds = new List<long>();
        using (SqliteCommand rc = c.CreateCommand())
        {
            rc.CommandText = @"SELECT id, path FROM roots";
            using SqliteDataReader rr = Run(rc, ct);
            while (Next(rr, ct))
                if (Touches(rr.GetString(1), dir)) rootIds.Add(rr.GetInt64(0));
        }
        if (rootIds.Count == 0) yield break;
        (string lo, string hi) = Below(dir);
        using SqliteCommand cmd = c.CreateCommand();
        // mit extraWhere (nur die Lücken): ohne Suchort-Bedingung, damit der Teilindex files_gaps (dir, name) allein die Abfrage beantwortet
        string byRoot = extraWhere.Length == 0 ? @"root_id IN (" + IdList(rootIds) + @") AND " : @"";
        cmd.CommandText = @"SELECT " + FileColumns + @" FROM files WHERE " + byRoot
            + @"(dir = $d OR (dir >= $lo AND dir < $hi))" + extraWhere + @" ORDER BY dir, name";
        cmd.Parameters.AddWithValue(@"$d", dir);
        cmd.Parameters.AddWithValue(@"$lo", lo);
        cmd.Parameters.AddWithValue(@"$hi", hi);
        using SqliteDataReader r = Run(cmd, ct);
        string? last = null;
        while (Next(r, ct))
        {
            if (!FsPath.IsSameOrInside(dir, r.GetString(1), _cmp)) continue;
            IndexedFile f = ReadFile(r);
            if (last != null && _cmp.Equals(last, f.Path)) continue;   // nur zur Sicherheit: jede Datei steht höchstens einmal im Index
            last = f.Path;
            yield return f;
        }
    }


    /// <summary>Die Suchorte ohne Zähler (ein Blick in die kleine Tabelle <c>roots</c>, unabhängig von der Zahl der Dateien).</summary>
    public IReadOnlyList<IndexRoot> RootStates()
    {
        using Lease lease = Read();
        using SqliteCommand cmd = lease.Connection.CreateCommand();
        cmd.CommandText = @"SELECT path, excluded_json, complete, reachable FROM roots ORDER BY path";
        var list = new List<IndexRoot>();
        using SqliteDataReader r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new IndexRoot(r.GetString(0), ParseExcluded(r.GetString(1)), r.GetInt64(2) != 0, r.GetInt64(3) != 0, 0, 0, 0));
        return list;
    }

    public IndexRoot? RootStateOf(string path)
    {
        string p = N(path);
        using Lease lease = Read();
        var roots = new List<RootRow>();
        using SqliteCommand cmd = lease.Connection.CreateCommand();
        cmd.CommandText = @"SELECT id, path, excluded_json, complete, reachable FROM roots";
        using SqliteDataReader r = cmd.ExecuteReader();
        while (r.Read())
            roots.Add(new RootRow(r.GetInt64(0), r.GetString(1), ParseExcluded(r.GetString(2)), r.GetInt64(3) != 0, r.GetInt64(4) != 0));
        return OwnerOf(roots, p) is { } o ? new IndexRoot(o.Path, o.Excluded, o.Complete, o.Reachable, 0, 0, 0) : null;
    }

    public IReadOnlyList<IndexedFile> FilesByIds(IReadOnlyList<long> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var list = new List<IndexedFile>(ids.Count);
        if (ids.Count == 0) return list;
        using Lease lease = Read();
        SqliteConnection c = lease.Connection;
        using CancellationTokenRegistration reg = Interruptible(c, ct);
        for (int i = 0; i < ids.Count; i += TextBatch)
        {
            using SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = @"SELECT " + FileColumns + @" FROM files WHERE id IN (" + IdList(ids.Skip(i).Take(TextBatch)) + @")";
            using SqliteDataReader r = Run(cmd, ct);
            while (Next(r, ct)) list.Add(ReadFile(r));
        }
        list.Sort((a, b) =>
        {
            int d = _cmp.Compare(FsPath.Parent(a.Path), FsPath.Parent(b.Path));
            return d != 0 ? d : _cmp.Compare(a.Entry.Name, b.Entry.Name);
        });
        return list;
    }

    public IEnumerable<IndexedFile> FilesWithoutText(string dir, CancellationToken ct)
    {
        string d = N(dir);
        ObjectDisposedException.ThrowIf(_disposed, this);
        return Walk(d, ct, @" AND state NOT IN ('Indexed', 'None')");
    }
    public IReadOnlySet<long> FilesContaining(string literal, IReadOnlyList<string> scopes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(literal);
        if (literal.EnumerateRunes().Count() < 3) throw new ArgumentException(@"Full-text search needs at least 3 characters.", nameof(literal));
        // immer ein in Anführungszeichen gesetztes Literal (darin " verdoppelt): Nutzertext ist nie FTS5-Syntax
        string match = '"' + literal.Replace(@"""", @"""""", StringComparison.Ordinal) + '"';
        return Ids(@"SELECT DISTINCT f.id, f.dir FROM pages_fts JOIN pages p ON p.id = pages_fts.rowid JOIN files f ON f.id = p.file_id
            WHERE pages_fts MATCH $q", @"f.dir", scopes, ct, (@"$q", match));
    }

    public IReadOnlySet<long> AllTextFiles(IReadOnlyList<string> scopes, CancellationToken ct)
        => Ids(@"SELECT id, dir FROM files WHERE state = 'Indexed'", @"dir", scopes, ct);

    public IndexedFile? Get(long id)
    {
        using Lease lease = Read();
        using SqliteCommand cmd = lease.Connection.CreateCommand();
        cmd.CommandText = @"SELECT " + FileColumns + @" FROM files WHERE id = $id";
        cmd.Parameters.AddWithValue(@"$id", id);
        using SqliteDataReader r = cmd.ExecuteReader();
        return r.Read() ? ReadFile(r) : null;
    }

    public IReadOnlyList<string>? PageTexts(string path)
    {
        (string dir, string name) = Split(path);
        using Lease lease = Read();
        using SqliteCommand cmd = lease.Connection.CreateCommand();
        // eine Abfrage: ein Stand, auch wenn der Schreiber den Text gerade ersetzt
        cmd.CommandText = @"SELECT f.id, p.text FROM files f LEFT JOIN pages p ON p.file_id = f.id
            WHERE f.name = $n AND f.dir = $d AND f.state = 'Indexed' ORDER BY f.id, p.page";
        cmd.Parameters.AddWithValue(@"$n", name);
        cmd.Parameters.AddWithValue(@"$d", dir);
        using SqliteDataReader r = cmd.ExecuteReader();
        List<string>? pages = null;
        long first = 0;
        while (r.Read())
        {
            if (pages == null) { pages = []; first = r.GetInt64(0); }
            else if (r.GetInt64(0) != first) break;
            if (!r.IsDBNull(1)) pages.Add(r.GetString(1));
        }
        return pages;
    }

    /// <summary>So viele Ids fragt <see cref="PageTexts(IReadOnlyList{long}, CancellationToken)"/> je Abfrage.</summary>
    const int TextBatch = 500;

    public IReadOnlyDictionary<long, IReadOnlyList<string>> PageTexts(IReadOnlyList<long> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var result = new Dictionary<long, IReadOnlyList<string>>();
        if (ids.Count == 0) return result;
        using Lease lease = Read();
        SqliteConnection c = lease.Connection;
        using CancellationTokenRegistration reg = Interruptible(c, ct);
        for (int i = 0; i < ids.Count; i += TextBatch)
        {
            using SqliteCommand cmd = c.CreateCommand();
            // eine Abfrage je Teil: Text und Zustand aus einem Stand, auch wenn der Schreiber den Text gerade ersetzt
            cmd.CommandText = @"SELECT f.id, p.text FROM files f LEFT JOIN pages p ON p.file_id = f.id WHERE f.id IN ("
                + IdList(ids.Skip(i).Take(TextBatch)) + @") AND f.state = 'Indexed' ORDER BY f.id, p.page";
            using SqliteDataReader r = Run(cmd, ct);
            List<string>? pages = null;
            long current = 0;
            while (Next(r, ct))
            {
                long id = r.GetInt64(0);
                if (pages == null || id != current)
                {
                    pages = [];
                    current = id;
                    result[id] = pages;
                }
                if (!r.IsDBNull(1)) pages.Add(r.GetString(1));
            }
        }
        return result;
    }

    public long SizeBytes()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long sum = 0;
        foreach (string f in new[] { Place.DbFile, Place.DbFile + @"-wal", Place.DbFile + @"-shm" })
        {
            var fi = new FileInfo(f);
            if (fi.Exists) sum += fi.Length;
        }
        if (Directory.Exists(Place.OcrDir))
        {
            try { sum += new DirectoryInfo(Place.OcrDir).EnumerateFiles().Sum(fi => fi.Length); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return sum;
    }

    /// <summary>
    /// Schließt alle Verbindungen, auch die ruhenden Leseverbindungen. Vor dem Öffnen als Schreiber (Übernahme) einen Leser-Speicher dieses
    /// Prozesses entsorgen: seine ruhenden Leseverbindungen halten die Datei offen, und eine beschädigte Datei ließe sich dann nicht umbenennen.
    /// </summary>
    public void Dispose()
    {
        lock (_write)
        {
            if (_disposed) return;
            _disposed = true;
            DisposeCommands();
            _w?.Dispose();
        }
        lock (_idle)
            while (_idle.Count > 0) _idle.Pop().Dispose();
    }

    // ================================================================ Hilfen: Schreiben (nur unter _write)

    /// <summary>
    /// Eine Transaktion um <paramref name="work"/>; läuft schon eine, ein SAVEPOINT darin: scheitert <paramref name="work"/>, wird nur sein Teil
    /// zurückgenommen, und die Ausnahme geht weiter.
    /// </summary>
    void Write(Action work)
    {
        lock (_write)
        {
            SqliteConnection w = Writable();
            if (_tx != null)
            {
                Nested(work);
                return;
            }
            SqliteTransaction tx = w.BeginTransaction();
            _tx = tx;
            _doomed = false;
            bool committed = false;
            List<string>? orphans;
            try
            {
                work();
                if (_doomed) throw new InvalidOperationException(@"A nested write could not be rolled back; the whole batch was rolled back.");
                tx.Commit();
                committed = true;
            }
            finally
            {
                _tx = null;
                orphans = _ocrAfterCommit;
                _ocrAfterCommit = null;
                if (!committed)
                {
                    _roots = null;                                 // ein zurückgenommenes AddRoot/RemoveRoot gilt nicht
                    try { tx.Rollback(); }
                    catch (Exception e) when (e is SqliteException or InvalidOperationException) { }
                }
                tx.Dispose();
            }
            if (orphans != null) DeleteOcr(orphans);
        }
    }

    void Nested(Action work)
    {
        string sp = @"aitri_sp" + (++_depth).ToString(CultureInfo.InvariantCulture);
        int ocrMark = _ocrAfterCommit?.Count ?? 0;
        try
        {
            Cmd(@"SAVEPOINT " + sp).ExecuteNonQuery();
            work();
            Cmd(@"RELEASE " + sp).ExecuteNonQuery();
        }
        catch
        {
            _roots = null;
            if (_ocrAfterCommit != null && _ocrAfterCommit.Count > ocrMark) _ocrAfterCommit.RemoveRange(ocrMark, _ocrAfterCommit.Count - ocrMark);
            try
            {
                Cmd(@"ROLLBACK TO " + sp).ExecuteNonQuery();
                Cmd(@"RELEASE " + sp).ExecuteNonQuery();
            }
            catch (SqliteException) { _doomed = true; }    // halb geschrieben: die ganze Transaktion wird nicht bestätigt
            throw;
        }
        finally { _depth--; }
    }

    SqliteConnection Writable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _w ?? throw new InvalidOperationException(L.T("Der Index wird von einem anderen ai.TRI-Fenster gepflegt."));
    }

    /// <summary>Ein vorbereiteter, wiederverwendeter Befehl der Schreibverbindung mit diesen Parametern.</summary>
    SqliteCommand Cmd(string sql, params (string Name, object? Value)[] args)
    {
        if (!_cmds.TryGetValue(sql, out SqliteCommand? c))
        {
            c = _w!.CreateCommand();
            c.CommandText = sql;
            _cmds[sql] = c;
        }
        c.Transaction = _tx;
        c.Parameters.Clear();
        foreach ((string name, object? value) in args) c.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return c;
    }

    void DisposeCommands()
    {
        foreach (SqliteCommand c in _cmds.Values) c.Dispose();
        _cmds.Clear();
    }

    List<RootRow> RootRows()
    {
        if (_roots != null) return _roots;
        var list = new List<RootRow>();
        using (SqliteDataReader r = Cmd(@"SELECT id, path, excluded_json FROM roots").ExecuteReader())
            while (r.Read()) list.Add(new RootRow(r.GetInt64(0), r.GetString(1), ParseExcluded(r.GetString(2))));
        return _roots = list;
    }

    /// <summary>Der Suchort, dem <paramref name="path"/> gehört (ohne den mit der Id <paramref name="without"/>); null = keiner.</summary>
    RootRow? Owner(string path, long without = 0) => OwnerOf(RootRows().Where(r => r.Id != without), path);

    /// <summary>Der innerste Suchort, der <paramref name="path"/> enthält und nicht ausschließt; null = keiner.</summary>
    RootRow? OwnerOf(IEnumerable<RootRow> roots, string path)
    {
        RootRow? best = null;
        foreach (RootRow r in roots)
        {
            if (!FsPath.IsSameOrInside(r.Path, path, _cmp)) continue;
            if (r.Excluded.Any(x => FsPath.IsSameOrInside(x, path, _cmp))) continue;
            if (best == null || r.Path.Length > best.Path.Length) best = r;
        }
        return best;
    }

    sealed record MetaRow(long Id, long RootId, long Size, long Ticks, long Attrs, string Name);

    sealed record SubRow(long Id, long RootId, string Dir, string Name);

    /// <summary>Einträge mit genau diesem Ordner und Namen (in jedem Suchort, der den Pfad enthält – nur dort kann einer stehen).</summary>
    List<MetaRow> MetaAt(string dir, string name)
    {
        string file = FsPath.Combine(dir, name);
        List<long> roots = RootRows().Where(r => FsPath.IsSameOrInside(r.Path, file, _cmp)).Select(r => r.Id).ToList();
        var rows = new List<MetaRow>();
        if (roots.Count == 0) return rows;
        using SqliteDataReader r = Cmd(@"SELECT id, root_id, size, mtime_ticks, attrs, name FROM files WHERE root_id IN (" + IdList(roots)
            + @") AND dir = $d AND name = $n", (@"$d", dir), (@"$n", name)).ExecuteReader();
        while (r.Read()) rows.Add(new MetaRow(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetString(5)));
        return rows;
    }

    /// <summary>Einträge in <paramref name="dir"/> und darunter, über alle Suchorte, die den Ordner berühren.</summary>
    List<SubRow> SubtreeRows(string dir)
    {
        var rows = new List<SubRow>();
        (string lo, string hi) = Below(dir);
        foreach (RootRow root in RootRows().Where(r => Touches(r.Path, dir)).ToList())
        {
            using SqliteDataReader r = Cmd(@"SELECT id, dir, name FROM files WHERE root_id = $r AND (dir = $d OR (dir >= $lo AND dir < $hi))",
                (@"$r", root.Id), (@"$d", dir), (@"$lo", lo), (@"$hi", hi)).ExecuteReader();
            while (r.Read())
                if (FsPath.IsSameOrInside(dir, r.GetString(1), _cmp)) rows.Add(new SubRow(r.GetInt64(0), root.Id, r.GetString(1), r.GetString(2)));
        }
        return rows;
    }

    List<SubRow> RowsOfRoot(long rootId)
    {
        var rows = new List<SubRow>();
        using SqliteDataReader r = Cmd(@"SELECT id, dir, name FROM files WHERE root_id = $r", (@"$r", rootId)).ExecuteReader();
        while (r.Read()) rows.Add(new SubRow(r.GetInt64(0), rootId, r.GetString(1), r.GetString(2)));
        return rows;
    }

    /// <summary>
    /// Ordnet Einträge wieder ihrem Suchort zu (<see cref="Owner"/>, ohne den mit der Id <paramref name="without"/>). Ein Suchort, der dabei
    /// Einträge bekommt, wird unvollständig. Wer keinem mehr gehört, wird gelöscht – samt erkannter Texte, deren Prüfsumme danach kein
    /// Eintrag mehr hat (F13).
    /// </summary>
    void Rehome(IEnumerable<SubRow> rows, long without)
    {
        var receivers = new HashSet<long>();
        var drop = new List<long>();
        var seen = new HashSet<string>(_cmp);
        foreach (SubRow row in rows)
        {
            string file = FsPath.Combine(row.Dir, row.Name);
            RootRow? owner = Owner(file, without);
            if (owner == null || !seen.Add(file))
            {
                drop.Add(row.Id);
                continue;
            }
            if (owner.Id == row.RootId) continue;
            Cmd(@"UPDATE files SET root_id = $r WHERE id = $id", (@"$r", owner.Id), (@"$id", row.Id)).ExecuteNonQuery();
            receivers.Add(owner.Id);
        }
        foreach (long id in receivers) Cmd(@"UPDATE roots SET complete = 0 WHERE id = $r", (@"$r", id)).ExecuteNonQuery();
        if (drop.Count == 0) return;
        var shas = new HashSet<string>(StringComparer.Ordinal);
        foreach (long id in drop)
        {
            if (Cmd(@"SELECT sha FROM files WHERE id = $id", (@"$id", id)).ExecuteScalar() is string sha) shas.Add(sha);
            Delete(id);
        }
        foreach (string sha in shas)
            if (Cmd(@"SELECT 1 FROM files WHERE sha = $s LIMIT 1", (@"$s", sha)).ExecuteScalar() == null) (_ocrAfterCommit ??= []).Add(sha);
    }

    /// <summary>Setzt Ordner und Namen eines Eintrags und ordnet ihn seinem Suchort zu; false = gehört keinem mehr, entfernt.</summary>
    bool MoveRow(long id, string dir, string name)
    {
        RootRow? owner = Owner(FsPath.Combine(dir, name));
        if (owner == null)
        {
            Delete(id);
            return false;
        }
        Cmd(@"UPDATE files SET root_id = $r, dir = $d, name = $n, ext = $x WHERE id = $id",
            (@"$r", owner.Id), (@"$d", dir), (@"$n", name), (@"$x", ContentTypes.Extension(name)), (@"$id", id)).ExecuteNonQuery();
        return true;
    }

    void Delete(long id) => Cmd(@"DELETE FROM files WHERE id = $id", (@"$id", id)).ExecuteNonQuery();   // Seiten und FTS über CASCADE/Trigger

    /// <summary>Löscht erkannte Texte über <see cref="OcrStore"/>: scheitert es, bleibt die Datei liegen (verwaist, aber nichts geht verloren).</summary>
    void DeleteOcr(IEnumerable<string> shas)
    {
        foreach (string sha in shas)
            if (OcrStore.IsSha(sha)) _ocr.Delete(sha);
    }

    void DeleteAllOcr() => DeleteOcr(_ocr.AllShas().Concat(_ocr.AllBlankShas()).Distinct());

    static void Exec(SqliteConnection c, string sql)
    {
        using SqliteCommand cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    // ================================================================ Hilfen: Lesen

    /// <summary>
    /// Eine Verbindung nur zum Lesen (mit Kollation), die dieser Aufruf allein benutzt – kein Thread teilt sie mit einem anderen. Ruhende
    /// Verbindungen werden wiederverwendet (höchstens <see cref="MaxIdle"/>): eine neue zu öffnen (Schema lesen, Kollation anmelden) kostet
    /// etwa eine Millisekunde, und die Suche fragt den Text jeder Kandidatendatei einzeln ab. Sie halten die Datei offen, bis der Speicher
    /// entsorgt wird (siehe <see cref="Dispose"/>).
    /// </summary>
    Lease Read()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        SqliteConnection? c = null;
        lock (_idle)
            if (_idle.Count > 0) c = _idle.Pop();
        return new Lease(this, c ?? Connect(Place.DbFile, _cmp, readOnly: true));
    }

    void Return(SqliteConnection c)
    {
        lock (_idle)
        {
            if (!_disposed && _idle.Count < MaxIdle)
            {
                _idle.Push(c);
                return;
            }
        }
        c.Dispose();
    }

    /// <summary>Eine geliehene Leseverbindung; Dispose gibt sie zurück.</summary>
    sealed class Lease(IndexStore store, SqliteConnection c) : IDisposable
    {
        SqliteConnection? _c = c;

        public SqliteConnection Connection => _c ?? throw new ObjectDisposedException(nameof(Lease));

        public void Dispose()
        {
            SqliteConnection? c = Interlocked.Exchange(ref _c, null);
            if (c != null) store.Return(c);
        }
    }

    /// <summary>Ein Abbruch über <paramref name="ct"/> unterbricht auch eine lange laufende Abfrage (sqlite3_interrupt).</summary>
    static CancellationTokenRegistration Interruptible(SqliteConnection c, CancellationToken ct)
        => ct.CanBeCanceled ? ct.Register(static s => raw.sqlite3_interrupt(((SqliteConnection)s!).Handle), c) : default;

    static SqliteDataReader Run(SqliteCommand cmd, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try { return cmd.ExecuteReader(); }
        catch (SqliteException e) when (e.SqliteErrorCode == Interrupted && ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
    }

    static bool Next(SqliteDataReader r, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try { return r.Read(); }
        catch (SqliteException e) when (e.SqliteErrorCode == Interrupted && ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
    }

    /// <summary>Ids (Spalte 0) aus <paramref name="sql"/>, eingegrenzt auf Dateien in <paramref name="scopes"/> (Ordnerspalte 1; leer = alle).</summary>
    HashSet<long> Ids(string sql, string dirColumn, IReadOnlyList<string> scopes, CancellationToken ct, params (string Name, object? Value)[] args)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ct.ThrowIfCancellationRequested();
        List<string> sc = scopes.Select(N).ToList();
        using Lease lease = Read();
        SqliteConnection c = lease.Connection;
        using CancellationTokenRegistration reg = Interruptible(c, ct);
        using SqliteCommand cmd = c.CreateCommand();
        var sb = new StringBuilder(sql);
        for (int i = 0; i < sc.Count; i++)
        {
            (string lo, string hi) = Below(sc[i]);
            string n = i.ToString(CultureInfo.InvariantCulture);
            sb.Append(i == 0 ? @" AND (" : @" OR ").Append($@"({dirColumn} = $s{n} OR ({dirColumn} >= $l{n} AND {dirColumn} < $h{n}))");
            cmd.Parameters.AddWithValue(@"$s" + n, sc[i]);
            cmd.Parameters.AddWithValue(@"$l" + n, lo);
            cmd.Parameters.AddWithValue(@"$h" + n, hi);
        }
        if (sc.Count > 0) sb.Append(')');
        cmd.CommandText = sb.ToString();
        foreach ((string name, object? value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        var ids = new HashSet<long>();
        using SqliteDataReader r = Run(cmd, ct);
        while (Next(r, ct))
            if (sc.Count == 0 || sc.Exists(s => FsPath.IsSameOrInside(s, r.GetString(1), _cmp))) ids.Add(r.GetInt64(0));
        return ids;
    }

    static IndexedFile ReadFile(SqliteDataReader r)
    {
        string dir = r.GetString(1), name = r.GetString(2);
        var attrs = (FileAttributes)r.GetInt64(5);
        var e = new FileEntry
        {
            Name = name,
            Kind = EntryKind.File,
            Size = r.GetInt64(3),
            ModifiedUtc = new DateTime(r.GetInt64(4), DateTimeKind.Utc),
            Attributes = attrs,
            IsHidden = (attrs & FileAttributes.Hidden) != 0,
            IsSystem = (attrs & FileAttributes.System) != 0,
        };
        return new IndexedFile(r.GetInt64(0), FsPath.Combine(dir, name), e, ParseState(r.GetString(6)), r.IsDBNull(7) ? null : r.GetString(7),
            r.GetInt64(8) != 0, r.GetInt64(9) != 0, r.IsDBNull(10) ? null : r.GetString(10));
    }

    // ================================================================ Hilfen: Pfade und Werte

    static string N(string path)
    {
        if (string.IsNullOrEmpty(path)) throw new ArgumentException(@"Empty path.", nameof(path));
        return FsPath.Normalize(path);
    }

    static (string Dir, string Name) Split(string path)
    {
        string p = N(path);
        string? dir = FsPath.Parent(p);
        if (dir == null) throw new ArgumentException(@"Not a file path: " + path, nameof(path));
        return (dir, FsPath.Name(p));
    }

    /// <summary>Liegt der Suchort <paramref name="root"/> über, in oder auf <paramref name="dir"/>?</summary>
    bool Touches(string root, string dir) => FsPath.IsSameOrInside(root, dir, _cmp) || FsPath.IsSameOrInside(dir, root, _cmp);

    /// <summary>Ids aus der Datenbank (Zahlen) für „IN (…)“.</summary>
    static string IdList(IEnumerable<long> ids) => string.Join(@",", ids.Select(i => i.ToString(CultureInfo.InvariantCulture)));

    /// <summary>
    /// Grenzen für „liegt unter <paramref name="dir"/>“: Pfade, die mit dem Ordner und einem Trennzeichen beginnen, liegen nach der Kollation
    /// in [lo, hi) – hi ist das Zeichen nach dem Trennzeichen. Statt LIKE, bei dem '_' und '%' im Ordnernamen Platzhalter wären und das Ä/ä
    /// nicht gleich behandelt. Das Ergebnis wird zusätzlich mit <see cref="FsPath.IsSameOrInside"/> geprüft.
    /// </summary>
    static (string Lo, string Hi) Below(string dir)
    {
        char sep = FsPath.Separator;
        string prefix = dir.Length > 0 && dir[^1] == sep ? dir : dir + sep;
        return (prefix, prefix[..^1] + (char)(sep + 1));
    }

    static TextState InitialState(string name)
        => ContentTypes.IsIndexed(name) ? TextState.Pending : ContentTypes.IsUnsupportedDocument(name) ? TextState.Unsupported : TextState.None;

    static TextState ParseState(string s) => Enum.TryParse(s, out TextState st) && Enum.IsDefined(st) ? st : TextState.Pending;

    /// <summary>Attribute samt „versteckt“/„System“ der Plattform (unter macOS etwa ein Punkt am Namensanfang) – so kommen sie zurück.</summary>
    static long AttrsOf(FileEntry e)
        => (long)(e.Attributes | (e.IsHidden ? FileAttributes.Hidden : 0) | (e.IsSystem ? FileAttributes.System : 0));

    static object? Bit(bool? b) => b is null ? null : b.Value ? 1 : 0;

    static string NormalizeSha(string sha)
    {
        string s = sha.ToLowerInvariant();
        if (!OcrStore.IsSha(s)) throw new ArgumentException(@"Not a SHA-256 checksum (64 hex characters): " + sha, nameof(sha));
        return s;
    }
}
