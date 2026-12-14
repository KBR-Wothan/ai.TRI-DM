using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace Aitri
{
    /// <summary>
    /// Ein gespeicherter Beleg der Datenbank: Prüfsumme (SHA-256 der abgelegten Datei, Schlüssel), Pfad beim Ablegen, Mandant, Belegtyp,
    /// Absender (Kurzform der Absenderliste), Belegdatum aus dem Inhalt (yyyy-MM-dd, sonst null), Adressat und seine Art, Job, Herkunft
    /// („ki“), erfasst und zuletzt geändert (UTC), die Felder, die Befunde der Prüfung und ob er zu prüfen war.
    /// </summary>
    public sealed record DocRecord(string Sha, string Path, string Client, string Type, string? Sender, string? DocDate, string Addressee,
        string AddresseeKind, string Job, string Source, DateTime CreatedUtc, DateTime ChangedUtc, IReadOnlyList<DocField> Fields,
        IReadOnlyList<string> Findings, bool NeedsReview);

    /// <summary>
    /// Die Datenbank der Belegdaten (Konzept „Daten aus Belegen“, Stufe A; Aufgaben und Fristen ab Stufe B, DocStore.Tasks.cs): eine SQLite-Datei &lt;Einstellungsort&gt;\Belegdaten.db – nichts wird
    /// in die Dokumente geschrieben (Entscheidung 11.12.2026). Ein Beleg ist über seine Prüfsumme zugeordnet, der Pfad wird nachgeführt –
    /// so verliert Umbenennen oder Verschieben außerhalb von ai.TRI den Bezug nicht. Jeder Datensatz trägt von Anfang an einen Mandanten
    /// (Vorgabe <see cref="DocTypes.DefaultClient"/>), damit Firmenbelege später ohne Umbau dazukommen.
    /// <para>
    /// Mehrere Prozesse (Fenster, Infobereich) schreiben: jede Änderung ist eine Transaktion, wartet bis zu <see cref="BusyTimeoutSeconds"/> auf
    /// eine Sperre und hält keine Verbindung offen. Rollback-Journal statt WAL, damit die Datei auch auf einem Netzlaufwerk (portabler
    /// Einstellungsort) sicher bleibt. Eine Datei aus einer neueren Fassung (<c>user_version</c> größer als <see cref="SchemaVersion"/>) wird nie
    /// geändert. Fehler (gesperrt, kaputt, kein Zugriff) kommen als <see cref="IOException"/> mit übersetzter Meldung. Nicht auf dem UI-Thread.
    /// </para>
    /// </summary>
    public sealed partial class DocStore
    {
        public const string FileName = @"Belegdaten.db";
        public const int SchemaVersion = 5;
        public const int BusyTimeoutSeconds = 10;

        const string Schema = @"
CREATE TABLE IF NOT EXISTS beleg (
  id INTEGER PRIMARY KEY,
  sha TEXT NOT NULL UNIQUE,
  pfad TEXT NOT NULL,
  mandant TEXT NOT NULL DEFAULT 'privat',
  typ TEXT NOT NULL,
  absender TEXT,
  belegdatum TEXT,
  adressat TEXT NOT NULL DEFAULT '',
  adressat_art TEXT NOT NULL DEFAULT 'unbekannt',
  job TEXT NOT NULL DEFAULT '',
  quelle TEXT NOT NULL DEFAULT 'ki',
  zu_pruefen INTEGER NOT NULL DEFAULT 0,
  befunde TEXT NOT NULL DEFAULT '',
  erfasst_utc TEXT NOT NULL,
  geaendert_utc TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_beleg_pfad ON beleg(pfad);
CREATE INDEX IF NOT EXISTS ix_beleg_mandant_typ ON beleg(mandant, typ, belegdatum);
CREATE TABLE IF NOT EXISTS feld (
  beleg_id INTEGER NOT NULL REFERENCES beleg(id) ON DELETE CASCADE,
  name TEXT NOT NULL,
  wert TEXT NOT NULL,
  sicherheit TEXT NOT NULL,
  seite INTEGER NOT NULL DEFAULT 0,
  fundstelle TEXT NOT NULL DEFAULT '',
  PRIMARY KEY (beleg_id, name)
);
CREATE TABLE IF NOT EXISTS aufgabe (
  id INTEGER PRIMARY KEY,
  schluessel TEXT UNIQUE,
  mandant TEXT NOT NULL DEFAULT 'privat',
  titel TEXT NOT NULL,
  status TEXT NOT NULL DEFAULT 'offen',
  faellig TEXT,
  erinnern TEXT,
  herkunft TEXT NOT NULL DEFAULT 'hand',
  regel TEXT NOT NULL DEFAULT '',
  beleg_sha TEXT,
  unsicher INTEGER NOT NULL DEFAULT 0,
  grundlage TEXT NOT NULL DEFAULT '',
  erstellt_utc TEXT NOT NULL,
  geaendert_utc TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_aufgabe_status ON aufgabe(status, faellig);
CREATE INDEX IF NOT EXISTS ix_aufgabe_beleg ON aufgabe(beleg_sha);
CREATE TABLE IF NOT EXISTS aufgabe_verlauf (
  id INTEGER PRIMARY KEY,
  aufgabe_id INTEGER NOT NULL REFERENCES aufgabe(id) ON DELETE CASCADE,
  zeit_utc TEXT NOT NULL,
  text TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS zaehler (
  id INTEGER PRIMARY KEY,
  nummer TEXT NOT NULL UNIQUE,
  mandant TEXT NOT NULL DEFAULT 'privat',
  objekt TEXT NOT NULL DEFAULT '',
  medium TEXT NOT NULL DEFAULT '',
  einheit TEXT NOT NULL DEFAULT '',
  versorger TEXT NOT NULL DEFAULT '',
  vertragskonto TEXT NOT NULL DEFAULT '',
  art TEXT NOT NULL DEFAULT '',
  notiz TEXT NOT NULL DEFAULT '',
  geaendert_utc TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS ablesung (
  id INTEGER PRIMARY KEY,
  zaehler TEXT NOT NULL,
  datum TEXT NOT NULL,
  stand TEXT NOT NULL,
  quelle TEXT NOT NULL DEFAULT 'liste',
  UNIQUE (zaehler, datum)
);
CREATE TABLE IF NOT EXISTS fixkosten (
  id INTEGER PRIMARY KEY,
  mandant TEXT NOT NULL DEFAULT 'privat',
  wer TEXT NOT NULL,
  wofuer TEXT NOT NULL DEFAULT '',
  objekt TEXT NOT NULL DEFAULT '',
  kostenstelle TEXT NOT NULL DEFAULT '',
  betrag TEXT,
  rhythmus TEXT NOT NULL DEFAULT '',
  notiz TEXT NOT NULL DEFAULT '',
  geaendert_utc TEXT NOT NULL,
  UNIQUE (wer, wofuer, objekt)
);
CREATE TABLE IF NOT EXISTS bestand (
  sha TEXT PRIMARY KEY,
  pfad TEXT NOT NULL,
  weitere TEXT NOT NULL DEFAULT '',
  groesse INTEGER NOT NULL DEFAULT 0,
  zeichen INTEGER NOT NULL DEFAULT 0,
  seiten INTEGER NOT NULL DEFAULT 0,
  status TEXT NOT NULL,
  meldung TEXT NOT NULL DEFAULT '',
  absender TEXT,
  daten TEXT NOT NULL DEFAULT '',
  sicher INTEGER NOT NULL DEFAULT 0,
  kosten TEXT,
  geaendert_utc TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_bestand_status ON bestand(status, pfad);
CREATE TABLE IF NOT EXISTS beleg_ort (
  sha TEXT NOT NULL,
  pfad TEXT NOT NULL,
  UNIQUE (sha, pfad)
);
CREATE TABLE IF NOT EXISTS umsatz (
  id INTEGER PRIMARY KEY,
  schluessel TEXT NOT NULL UNIQUE,
  konto TEXT NOT NULL,
  datum TEXT NOT NULL,
  betrag TEXT NOT NULL,
  waehrung TEXT NOT NULL,
  gegenseite TEXT NOT NULL DEFAULT '',
  zweck TEXT NOT NULL DEFAULT '',
  glaeubiger_id TEXT NOT NULL DEFAULT '',
  mandat TEXT NOT NULL DEFAULT '',
  quelle TEXT NOT NULL DEFAULT '',
  importiert_utc TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_umsatz_datum ON umsatz(datum);
CREATE TABLE IF NOT EXISTS zuordnung (
  umsatz_id INTEGER NOT NULL REFERENCES umsatz(id) ON DELETE CASCADE,
  sha TEXT NOT NULL,
  sicher TEXT NOT NULL,
  status TEXT NOT NULL,
  grund TEXT NOT NULL DEFAULT '',
  geaendert_utc TEXT NOT NULL,
  UNIQUE (umsatz_id, sha)
);
CREATE INDEX IF NOT EXISTS ix_zuordnung_sha ON zuordnung(sha, status);";

        readonly string _path;
        readonly Func<DateTime> _utcNow;

        /// <param name="settingsDir">Der Einstellungsort.</param>
        /// <param name="utcNow">Uhr für erfasst/geändert (Tests); ohne: <see cref="DateTime.UtcNow"/>.</param>
        public DocStore(string settingsDir, Func<DateTime>? utcNow = null)
        {
            ArgumentException.ThrowIfNullOrEmpty(settingsDir);
            _path = System.IO.Path.Combine(settingsDir, FileName);
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        /// <summary>Die Datenbank zum Einstellungsort der Jobs; ohne Speichern (Selbsttest, schreibgeschützt): null.</summary>
        public static DocStore? For(JobStore jobs)
        {
            ArgumentNullException.ThrowIfNull(jobs);
            return jobs.CanSave ? new DocStore(jobs.SettingsDir) : null;
        }

        /// <summary>
        /// Nur lesend (MCP-Server im Infobereich): öffnet die Datei ausschließlich im Lesemodus, legt nichts an, hebt keine ältere Fassung an
        /// (fehlt dort eine Tabelle, kommt das als <see cref="IOException"/>); jede ändernde Methode wirft <see cref="InvalidOperationException"/>.
        /// </summary>
        public static DocStore ReadOnly(string settingsDir) => new(settingsDir) { IsReadOnly = true };

        /// <summary>Wie <see cref="For"/>, aber <see cref="ReadOnly"/>.</summary>
        public static DocStore? ReadOnlyFor(JobStore jobs)
        {
            ArgumentNullException.ThrowIfNull(jobs);
            return jobs.CanSave ? ReadOnly(jobs.SettingsDir) : null;
        }

        /// <summary>Nur lesend geöffnet (<see cref="ReadOnly"/>).</summary>
        public bool IsReadOnly { get; private init; }

        /// <summary>Lesende Methoden: schreibend öffnen, damit eine ältere Fassung angehoben wird – außer nur lesend.</summary>
        bool Upgrade => !IsReadOnly;

        /// <summary>Vollständiger Pfad der Datei.</summary>
        public string FilePath => _path;

        /// <summary>
        /// Speichert die Belegdaten eines abgelegten Belegs: neu, oder – gleiche Prüfsumme – ersetzt (Pfad, Typ, Felder …; „erfasst“ bleibt).
        /// In derselben Transaktion leitet es die Aufgaben und Fristen ab (<see cref="TaskRules"/>, Stufe B) und schließt offene
        /// Zahlungsaufgaben, die ein Folgebeleg als bezahlt ausweist. Legt Datei und Tabellen bei Bedarf an.
        /// </summary>
        public void Save(string sha, string path, DocData data, string? sender, string job) => Save(sha, path, data, sender, job, @"ki");

        /// <summary>
        /// Wie <see cref="Save(string, string, DocData, string?, string)"/> mit eigener Herkunft (<paramref name="source"/>: „ki“ aus dem
        /// Belegeingang, „bestand“ aus der Bestandsauswertung, Stufe D).
        /// </summary>
        public void Save(string sha, string path, DocData data, string? sender, string job, string source)
        {
            ArgumentException.ThrowIfNullOrEmpty(sha);
            ArgumentException.ThrowIfNullOrEmpty(path);
            ArgumentNullException.ThrowIfNull(data);
            string now = Stamp(_utcNow());
            Run(write: true, c =>
            {
                using SqliteTransaction tx = c.BeginTransaction();
                long id;
                using (SqliteCommand cmd = c.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"
INSERT INTO beleg (sha, pfad, mandant, typ, absender, belegdatum, adressat, adressat_art, job, quelle, zu_pruefen, befunde, erfasst_utc, geaendert_utc)
VALUES ($sha, $pfad, $mandant, $typ, $absender, $datum, $adressat, $art, $job, $quelle, $pruefen, $befunde, $jetzt, $jetzt)
ON CONFLICT(sha) DO UPDATE SET pfad = excluded.pfad, mandant = excluded.mandant, typ = excluded.typ, absender = excluded.absender,
  belegdatum = excluded.belegdatum, adressat = excluded.adressat, adressat_art = excluded.adressat_art, job = excluded.job,
  quelle = excluded.quelle, zu_pruefen = excluded.zu_pruefen, befunde = excluded.befunde, geaendert_utc = excluded.geaendert_utc
RETURNING id;";
                    cmd.Parameters.AddWithValue(@"$sha", sha.ToLowerInvariant());
                    cmd.Parameters.AddWithValue(@"$pfad", path);
                    cmd.Parameters.AddWithValue(@"$mandant", string.IsNullOrWhiteSpace(data.Client) ? DocTypes.DefaultClient : data.Client);
                    cmd.Parameters.AddWithValue(@"$typ", DocTypes.Type(data.Type)?.Key ?? DocTypes.Other);
                    cmd.Parameters.AddWithValue(@"$absender", (object?)sender ?? DBNull.Value);
                    cmd.Parameters.AddWithValue(@"$datum", (object?)data.Value(@"belegdatum") ?? DBNull.Value);
                    cmd.Parameters.AddWithValue(@"$adressat", data.Addressee ?? "");
                    cmd.Parameters.AddWithValue(@"$art", data.AddresseeKind ?? @"unbekannt");
                    cmd.Parameters.AddWithValue(@"$job", job ?? "");
                    cmd.Parameters.AddWithValue(@"$quelle", string.IsNullOrWhiteSpace(source) ? @"ki" : source);
                    cmd.Parameters.AddWithValue(@"$pruefen", data.NeedsReview ? 1 : 0);
                    cmd.Parameters.AddWithValue(@"$befunde", string.Join("\n", data.Findings ?? []));
                    cmd.Parameters.AddWithValue(@"$jetzt", now);
                    id = (long)cmd.ExecuteScalar()!;
                }
                using (SqliteCommand del = c.CreateCommand())
                {
                    del.Transaction = tx;
                    del.CommandText = @"DELETE FROM feld WHERE beleg_id = $id;";
                    del.Parameters.AddWithValue(@"$id", id);
                    del.ExecuteNonQuery();
                }
                using (SqliteCommand ins = c.CreateCommand())
                {
                    ins.Transaction = tx;
                    ins.CommandText = @"INSERT OR REPLACE INTO feld (beleg_id, name, wert, sicherheit, seite, fundstelle) VALUES ($id, $name, $wert, $sicher, $seite, $fund);";
                    SqliteParameter pName = ins.Parameters.Add(@"$name", SqliteType.Text), pValue = ins.Parameters.Add(@"$wert", SqliteType.Text),
                        pCert = ins.Parameters.Add(@"$sicher", SqliteType.Text), pPage = ins.Parameters.Add(@"$seite", SqliteType.Integer),
                        pExcerpt = ins.Parameters.Add(@"$fund", SqliteType.Text);
                    ins.Parameters.AddWithValue(@"$id", id);
                    foreach (DocField f in data.Fields ?? [])
                    {
                        if (f == null || string.IsNullOrEmpty(f.Name)) continue;
                        pName.Value = f.Name;
                        pValue.Value = f.Value ?? "";
                        pCert.Value = CertaintyKey(f.Certainty);
                        pPage.Value = Math.Max(0, f.Page);
                        pExcerpt.Value = f.Excerpt ?? "";
                        ins.ExecuteNonQuery();
                    }
                }
                ApplyRules(c, tx, sha.ToLowerInvariant(), data, sender, now);
                tx.Commit();
                return 0;
            });
        }

        /// <summary>Den Beleg mit dieser Prüfsumme oder null (auch wenn es die Datei noch nicht gibt).</summary>
        public DocRecord? Get(string sha)
        {
            ArgumentException.ThrowIfNullOrEmpty(sha);
            List<DocRecord> found = Query(@"WHERE b.sha = $sha", (@"$sha", sha.ToLowerInvariant()));
            return found.Count == 0 ? null : found[0];
        }

        /// <summary>Alle Belege eines Mandanten (null = alle), nach Belegdatum und Erfassung – Grundlage der Übersichten ab Stufe C.</summary>
        public IReadOnlyList<DocRecord> All(string? client = null)
            => client == null ? Query(@"ORDER BY b.belegdatum, b.id") : Query(@"WHERE b.mandant = $m ORDER BY b.belegdatum, b.id", (@"$m", client));

        List<DocRecord> Query(string where, params (string Name, object Value)[] args)
        {
            if (!File.Exists(_path)) return [];
            return Run(write: false, c =>
            {
                var records = new List<DocRecord>();
                var byId = new Dictionary<long, (DocRecord Rec, List<DocField> Fields)>();
                using (SqliteCommand cmd = c.CreateCommand())
                {
                    cmd.CommandText = @"SELECT b.id, b.sha, b.pfad, b.mandant, b.typ, b.absender, b.belegdatum, b.adressat, b.adressat_art, b.job, b.quelle,
  b.erfasst_utc, b.geaendert_utc, b.befunde, b.zu_pruefen FROM beleg b " + where + ";";
                    foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
                    using SqliteDataReader r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        var fields = new List<DocField>();
                        string findings = r.GetString(13);
                        var rec = new DocRecord(r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5),
                            r.IsDBNull(6) ? null : r.GetString(6), r.GetString(7), r.GetString(8), r.GetString(9), r.GetString(10),
                            ParseStamp(r.GetString(11)), ParseStamp(r.GetString(12)), fields,
                            findings.Length == 0 ? [] : findings.Split('\n'), r.GetInt64(14) != 0);
                        byId[r.GetInt64(0)] = (rec, fields);
                        records.Add(rec);
                    }
                }
                if (records.Count == 0) return records;
                using (SqliteCommand f = c.CreateCommand())
                {
                    f.CommandText = @"SELECT beleg_id, name, wert, sicherheit, seite, fundstelle FROM feld ORDER BY beleg_id, rowid;";
                    using SqliteDataReader r = f.ExecuteReader();
                    while (r.Read())
                    {
                        if (!byId.TryGetValue(r.GetInt64(0), out var entry)) continue;
                        entry.Fields.Add(new DocField
                        {
                            Name = r.GetString(1), Value = r.GetString(2), Certainty = ParseCertainty(r.GetString(3)), Page = (int)r.GetInt64(4), Excerpt = r.GetString(5),
                        });
                    }
                }
                return records;
            });
        }

        /// <summary>Öffnet die Datei, prüft bzw. legt das Schema an und führt <paramref name="work"/> aus; jeder Fehler als IOException.</summary>
        T Run<T>(bool write, Func<SqliteConnection, T> work)
        {
            if (write && IsReadOnly) throw new InvalidOperationException(@"DocStore: read-only");
            try
            {
                if (write) Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path)!);
                var cs = new SqliteConnectionStringBuilder
                {
                    DataSource = _path,
                    Mode = write ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadOnly,
                    Pooling = false,   // keine offene Datei nach dem Aufruf (Sicherung, Verschieben des Einstellungsorts, Tests)
                    DefaultTimeout = BusyTimeoutSeconds,
                    ForeignKeys = true,
                };
                using var c = new SqliteConnection(cs.ToString());
                c.Open();
                Exec(c, @"PRAGMA busy_timeout = " + (BusyTimeoutSeconds * 1000).ToString(CultureInfo.InvariantCulture) + ";");
                long version = Scalar(c, @"PRAGMA user_version;");
                if (version > SchemaVersion)
                    throw new IOException(L.F("Die Belegdaten ({0}) stammen aus einer neueren Fassung von ai.TRI und werden nicht geändert.", _path));
                if (write && version < SchemaVersion)
                {
                    using SqliteTransaction tx = c.BeginTransaction();
                    using (SqliteCommand cmd = c.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = Schema + @"
PRAGMA user_version = " + SchemaVersion.ToString(CultureInfo.InvariantCulture) + ";";
                        cmd.ExecuteNonQuery();
                    }
                    if (version == 1) Backfill(c, tx);   // Stufe B: Aufgaben ableiten; Fassung 3 (Stammdaten), 4 (Bestand) und 5 (Umsätze) brauchen nur Tabellen
                    tx.Commit();
                }
                return work(c);
            }
            catch (SqliteException x)
            {
                throw new IOException(L.F("Belegdaten ({0}): {1}", _path, x.Message), x);
            }
        }

        static void Exec(SqliteConnection c, string sql)
        {
            using SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        static long Scalar(SqliteConnection c, string sql)
        {
            using SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        static string Stamp(DateTime utc) => utc.ToUniversalTime().ToString(@"yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

        static DateTime ParseStamp(string s)
            => DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime d) ? d : DateTime.MinValue;

        static string CertaintyKey(Certainty c) => c switch { Certainty.High => @"high", Certainty.Medium => @"medium", _ => @"low" };

        static Certainty ParseCertainty(string s) => s switch { @"high" => Certainty.High, @"medium" => Certainty.Medium, _ => Certainty.Low };
    }
}
