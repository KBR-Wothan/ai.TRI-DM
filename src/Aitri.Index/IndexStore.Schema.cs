using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace Aitri;

/// <summary>Schema, Öffnen und Umgang mit einer beschädigten Datei.</summary>
public sealed partial class IndexStore
{
    /// <summary>Fassung des Schemas (<c>PRAGMA user_version</c>); jede andere gilt als beschädigt.</summary>
    const long SchemaVersion = 1;

    /// <summary>Kollation der Pfadspalten: <see cref="IFileSystem.NameComparer"/> (unter Windows ohne Groß/Klein, auch für Ä/ä).</summary>
    const string Collation = @"aitri";

    /// <summary>
    /// Konzept 5.2/Task 5. <c>dir</c> ist der volle Ordnerpfad (wie <see cref="FsPath.Normalize"/>), <c>name</c> der Dateiname; beide mit
    /// der Kollation <c>aitri</c>, so gelten „ÄRGER.pdf“ und „ärger.pdf“ als dieselbe Datei. <c>state</c> ist der Name des
    /// <see cref="TextState"/>. Zusätzlich zu den vorgegebenen Indizes: <c>pages(file_id, page)</c> (Seiten einer Datei lesen und mit ihr
    /// löschen, sonst durchsucht jedes Löschen alle Seiten), <c>files(sha)</c> (erkannte Texte je Prüfsumme) und die noch zu lesenden
    /// Dateien. Die Trigger halten den FTS5-Index (Trigramme: Wortteile ab 3 Zeichen, ohne Groß/Klein, Umlaute nicht gefaltet) auf dem
    /// Stand der Seiten – auch beim Löschen über ON DELETE CASCADE.
    /// </summary>
    const string SchemaSql = @"
CREATE TABLE roots(
    id INTEGER PRIMARY KEY,
    path TEXT NOT NULL UNIQUE COLLATE aitri,
    excluded_json TEXT NOT NULL DEFAULT '[]',
    complete INTEGER NOT NULL DEFAULT 0,
    reachable INTEGER NOT NULL DEFAULT 1);
CREATE TABLE files(
    id INTEGER PRIMARY KEY,
    root_id INTEGER NOT NULL REFERENCES roots(id) ON DELETE CASCADE,
    dir TEXT NOT NULL COLLATE aitri,
    name TEXT NOT NULL COLLATE aitri,
    ext TEXT NOT NULL,
    size INTEGER NOT NULL,
    mtime_ticks INTEGER NOT NULL,
    attrs INTEGER NOT NULL,
    state TEXT NOT NULL,
    reason TEXT,
    truncated INTEGER NOT NULL DEFAULT 0,
    ocr INTEGER NOT NULL DEFAULT 0,
    sha TEXT,
    UNIQUE(root_id, dir, name));
CREATE INDEX files_root_dir ON files(root_id, dir);
CREATE INDEX files_name ON files(name);
CREATE INDEX files_ext ON files(ext);
CREATE INDEX files_size ON files(size);
CREATE INDEX files_mtime ON files(mtime_ticks);
CREATE INDEX files_sha ON files(sha) WHERE sha IS NOT NULL;
CREATE INDEX files_pending ON files(id) WHERE state = 'Pending';
CREATE INDEX files_gaps ON files(dir, name) WHERE state NOT IN ('Indexed', 'None');
CREATE TABLE pages(
    id INTEGER PRIMARY KEY,
    file_id INTEGER NOT NULL REFERENCES files(id) ON DELETE CASCADE,
    page INTEGER NOT NULL,
    text TEXT NOT NULL);
CREATE INDEX pages_file ON pages(file_id, page);
CREATE VIRTUAL TABLE pages_fts USING fts5(text, content='pages', content_rowid='id', tokenize='trigram');
CREATE TRIGGER pages_ai AFTER INSERT ON pages BEGIN
    INSERT INTO pages_fts(rowid, text) VALUES (new.id, new.text);
END;
CREATE TRIGGER pages_ad AFTER DELETE ON pages BEGIN
    INSERT INTO pages_fts(pages_fts, rowid, text) VALUES ('delete', old.id, old.text);
END;
CREATE TRIGGER pages_au AFTER UPDATE ON pages BEGIN
    INSERT INTO pages_fts(pages_fts, rowid, text) VALUES ('delete', old.id, old.text);
    INSERT INTO pages_fts(rowid, text) VALUES (new.id, new.text);
END;
PRAGMA user_version = 1;";

    /// <summary>
    /// Index für die Lücken einer Inhaltssuche (Dateien ohne lesbaren Text, wenige): bei 100.000 Dateien liest die Suche so nur diese. Für einen
    /// Index aus früherer Zeit legt ihn der Schreiber beim Öffnen nach (IF NOT EXISTS); ein Leser nutzt ihn, wenn er da ist.
    /// </summary>
    const string GapIndexSql = @"CREATE INDEX IF NOT EXISTS files_gaps ON files(dir, name) WHERE state NOT IN ('Indexed', 'None')";

    /// <summary>
    /// Legt <see cref="GapIndexSql"/> nach, wenn er fehlt – nach bestem Vermögen: er beschleunigt die Lückenabfrage, nötig ist er nicht. Scheitert
    /// es (Platte voll, Schreibschutz, belegt), öffnet der Schreiber trotzdem; die Lückenabfrage geht dann ohne ihn (langsamer).
    /// </summary>
    static void EnsureGapIndex(SqliteConnection w)
    {
        try
        {
            Exec(w, GapIndexSql);
        }
        catch (SqliteException e)
        {
            System.Diagnostics.Trace.TraceWarning(@"IndexStore: Index files_gaps nicht angelegt (Lückenabfrage ohne ihn langsamer): " + e.Message);
        }
    }

    /// <summary>Alle Tabellen weg (die Trigger gehen mit), für <see cref="Clear"/>.</summary>
    const string DropSql = @"DROP TABLE IF EXISTS pages_fts; DROP TABLE IF EXISTS pages; DROP TABLE IF EXISTS files; DROP TABLE IF EXISTS roots;";

    enum Health { Ok, Empty, Broken }

    /// <summary>
    /// Öffnet den Index. Schreibend nur, wer <see cref="IndexLock.TryAcquireWriter"/> hält; der Schreiber legt Ordner und Datenbank an.
    /// Prüft die Datei (Fehler 11/26 beim Öffnen, <c>PRAGMA quick_check</c>, unbekannte <c>user_version</c>) – das liest die ganze Datei:
    /// nicht auf dem UI-Thread aufrufen. Ist sie beschädigt, wird sie nie still verworfen: Nur der Schreiber benennt sie (samt -wal und
    /// -shm) in <c>index.defekt-&lt;yyyyMMdd-HHmmss&gt;.db</c> um, legt eine neue an (die Suchorte, soweit lesbar, unvollständig) und meldet
    /// das in <paramref name="notice"/>. Ein Leser bekommt dann null und den Hinweis, dass ohne Index gesucht wird; gibt es noch keinen
    /// Index, null ohne Hinweis. Andere Fehler (z. B. kein Zugriff, Platte voll, WAL nicht möglich) kommen als Ausnahme.
    /// <para>Vertrag für Task 6: im Hintergrund aufrufen (F10) – <c>quick_check</c> liest bei jedem Öffnen die ganze Datei, auch für Leser. Vor
    /// dem Öffnen als Schreiber (Übernahme) den Leser-Speicher dieses Prozesses entsorgen: seine ruhenden Leseverbindungen halten die Datei
    /// offen, unter Windows ließe sich eine beschädigte Datei dann nicht umbenennen. Eine <see cref="IOException"/> heißt „vorerst kein
    /// Index“; ihre (übersetzte) Meldung nennt die Datei – auch eine schon beiseitegelegte oder eine, die sich nicht zurückbenennen ließ –
    /// und gehört dem Nutzer gezeigt.</para>
    /// </summary>
    public static IndexStore? Open(IndexPlace place, IFileSystem fs, bool writer, out string? notice)
    {
        notice = null;
        StringComparer cmp = fs.NameComparer;
        if (!writer)
        {
            if (!File.Exists(place.DbFile)) return null;     // noch kein Index: den legt der Schreiber an
            try
            {
                using SqliteConnection c = Connect(place.DbFile, cmp, readOnly: true);
                switch (Inspect(c))
                {
                    case Health.Ok: return new IndexStore(place, cmp, null);
                    case Health.Empty: return null;          // der Schreiber legt das Schema gerade an
                }
            }
            catch (SqliteException e) when (IsCorrupt(e)) { }
            notice = L.T("Der Suchindex ist gerade nicht lesbar – gesucht wird ohne Index.");
            return null;
        }

        Directory.CreateDirectory(place.Dir);
        // Prüfen nur lesend: Eine schreibende Verbindung würde beim Schließen das -wal in die Datei übernehmen bzw. ein unlesbares -wal
        // samt -shm löschen – die beschädigte Datei soll aber genau so beiseitegelegt werden, wie sie war.
        List<(string Path, string Excluded)> salvaged = [];
        string? moved = null;
        if (File.Exists(place.DbFile))
        {
            Health health;
            try
            {
                using SqliteConnection check = Connect(place.DbFile, cmp, readOnly: true);
                health = Inspect(check);
                if (health == Health.Broken) salvaged = SalvageRoots(check);
            }
            catch (SqliteException e) when (IsCorrupt(e)) { health = Health.Broken; }
            if (health == Health.Broken) moved = MoveAside(place);
        }

        SqliteConnection w = OpenWriter(place, cmp, salvaged, moved);
        if (moved != null) notice = L.F("Der Suchindex war beschädigt und wird neu aufgebaut. Die alte Datei liegt unter {0}.", moved);
        return new IndexStore(place, cmp, w);
    }

    /// <summary>
    /// Die Schreibverbindung; legt bei einer neuen Datei das Schema an (samt geretteter Suchorte). Geprüft ist schon (lesend).
    /// </summary>
    internal static SqliteConnection OpenWriter(IndexPlace place, StringComparer cmp, IReadOnlyList<(string Path, string Excluded)> salvaged, string? moved)
    {
        try
        {
            SqliteConnection w = Connect(place.DbFile, cmp, readOnly: false);
            try
            {
                Health health = Inspect(w, fullCheck: false);
                if (health == Health.Empty) CreateSchema(w, salvaged);
                else if (moved != null || health != Health.Ok) throw new IOException(L.F("Der Suchindex in {0} ließ sich nicht neu anlegen.", place.Dir));
                else EnsureGapIndex(w);
            }
            catch { w.Dispose(); throw; }
            return w;
        }
        catch (Exception e) when (moved != null)
        {
            // die alte Datei ist schon beiseitegelegt: das muss der Nutzer erfahren, auch wenn die neue nicht entsteht
            throw new IOException(L.F("Der beschädigte Suchindex liegt jetzt unter {0}, ein neuer ließ sich aber nicht anlegen: {1}", moved, e.Message), e);
        }
    }

    /// <summary>
    /// Öffnet eine Verbindung und meldet gleich die Kollation <c>aitri</c> an – bei jeder Verbindung, auch lesend: ohne sie scheitert jede
    /// Abfrage über die Pfadspalten („no such collation sequence“).
    /// </summary>
    static SqliteConnection Connect(string file, StringComparer cmp, bool readOnly)
    {
        SqliteConnection c = IndexDb.Open(file, readOnly);
        try
        {
            c.CreateCollation(Collation, (a, b) => cmp.Compare(a, b));
            return c;
        }
        catch { c.Dispose(); throw; }
    }

    /// <summary>SQLITE_CORRUPT (11) oder SQLITE_NOTADB (26).</summary>
    static bool IsCorrupt(SqliteException e) => e.SqliteErrorCode is 11 or 26;

    /// <summary>
    /// Leer (neu), in Ordnung oder beschädigt (unbekannte Fassung, <c>quick_check</c> ≠ ok – das liest die ganze Datei, nur mit
    /// <paramref name="fullCheck"/>). Fehler 11/26 kommen als Ausnahme.
    /// </summary>
    static Health Inspect(SqliteConnection c, bool fullCheck = true)
    {
        long version = Convert.ToInt64(Scalar(c, @"PRAGMA user_version"), CultureInfo.InvariantCulture);
        if (version == 0 && Convert.ToInt64(Scalar(c, @"SELECT count(*) FROM sqlite_master"), CultureInfo.InvariantCulture) == 0) return Health.Empty;
        if (version != SchemaVersion) return Health.Broken;
        if (!fullCheck) return Health.Ok;
        return Convert.ToString(Scalar(c, @"PRAGMA quick_check(1)"), CultureInfo.InvariantCulture) == @"ok" ? Health.Ok : Health.Broken;
    }

    static object? Scalar(SqliteConnection c, string sql)
    {
        using SqliteCommand cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    /// <summary>Legt das Schema an und übernimmt gerettete Suchorte – unvollständig, damit der Abgleich sie neu aufbaut.</summary>
    static void CreateSchema(SqliteConnection c, IReadOnlyList<(string Path, string Excluded)> roots)
    {
        using SqliteTransaction tx = c.BeginTransaction();
        using (SqliteCommand cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = SchemaSql;
            cmd.ExecuteNonQuery();
        }
        foreach ((string path, string excluded) in roots)
        {
            using SqliteCommand cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT OR IGNORE INTO roots(path, excluded_json, complete, reachable) VALUES ($p, $e, 0, 1)";
            cmd.Parameters.AddWithValue(@"$p", FsPath.Normalize(path));
            cmd.Parameters.AddWithValue(@"$e", JsonSerializer.Serialize(ParseExcluded(excluded)));
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>Was sich aus einer beschädigten Datei an Suchorten noch lesen lässt (Pfad, Ausschlüsse); sonst nichts.</summary>
    static List<(string Path, string Excluded)> SalvageRoots(SqliteConnection c)
    {
        var list = new List<(string, string)>();
        try
        {
            using SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = @"SELECT path, excluded_json FROM roots";
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
                if (r.GetValue(0) is string p && p.Length > 0) list.Add((p, r.GetValue(1) as string ?? @"[]"));
        }
        catch (SqliteException) { }          // nicht lesbar: der Abgleich baut aus den Einstellungen neu auf
        return list;
    }

    static List<string> ParseExcluded(string json)
    {
        try { return JsonSerializer.Deserialize<List<string>>(json)?.FindAll(s => !string.IsNullOrEmpty(s)) ?? []; }
        catch (JsonException) { return []; }
    }

    /// <summary>
    /// Benennt die beschädigte Datei samt -wal und -shm um (gleicher Stamm, so gehören sie weiter zusammen) und gibt den neuen Pfad der
    /// Datenbank zurück. Erst -wal und -shm, zuletzt die Datenbank: so liegt nie ein altes -wal neben einer neuen, leeren Datenbank (SQLite
    /// löschte es). Scheitert ein Schritt (Datei von einem anderen Fenster geöffnet), wird das schon Umbenannte zurückbenannt und eine
    /// <see cref="IOException"/> nennt die Datei; lässt sich dabei etwas nicht zurückbenennen, nennt sie auch diese Dateien – nichts wird
    /// still verschluckt. <paramref name="move"/>: nur für Tests (Umbenennen und Zurückbenennen).
    /// </summary>
    internal static string MoveAside(IndexPlace place, Action<string, string>? move = null)
    {
        move ??= MoveWithRetry;
        string stamp = DateTime.Now.ToString(@"yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string target = FsPath.Combine(place.Dir, @"index.defekt-" + stamp + @".db");
        for (int n = 2; File.Exists(target) || File.Exists(target + @"-wal") || File.Exists(target + @"-shm"); n++)
            target = FsPath.Combine(place.Dir, @"index.defekt-" + stamp + @"-" + n.ToString(CultureInfo.InvariantCulture) + @".db");
        var done = new List<(string From, string To)>();
        try
        {
            foreach (string suffix in new[] { @"-wal", @"-shm", "" })
            {
                string from = place.DbFile + suffix;
                if (!File.Exists(from)) continue;
                move(from, target + suffix);
                done.Add((from, target + suffix));
            }
        }
        catch (Exception e)
        {
            var stranded = new List<string>();
            for (int i = done.Count - 1; i >= 0; i--)
            {
                try { move(done[i].To, done[i].From); }
                catch (Exception back) when (back is IOException or UnauthorizedAccessException) { stranded.Add(done[i].To); }
            }
            if (stranded.Count > 0)
                throw new IOException(L.F("Der beschädigte Suchindex {0} ließ sich nicht beiseitelegen, und diese Dateien ließen sich nicht zurückbenennen: {1}",
                    place.DbFile, string.Join(@", ", stranded)), e);
            throw new IOException(L.F("Der beschädigte Suchindex {0} ließ sich nicht umbenennen: {1}", place.DbFile, e.Message), e);
        }
        return target;
    }

    /// <summary>Ein Leser in einem anderen Fenster hält die Datei vielleicht gerade kurz offen: einige Versuche, dann die Ausnahme.</summary>
    static void MoveWithRetry(string from, string to)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(from, to);
                return;
            }
            catch (IOException) when (attempt < 20 && File.Exists(from) && !File.Exists(to))
            {
                Thread.Sleep(100);
            }
        }
    }
}
