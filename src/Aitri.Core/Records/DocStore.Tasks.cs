using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Aitri
{
    /// <summary>Ein Eintrag im Verlauf einer Aufgabe: Zeit (UTC) und Text.</summary>
    public sealed record TaskNote(DateTime Utc, string Text);

    /// <summary>
    /// Eine Aufgabe (einfaches Ticket, Konzept „Aufgaben als einfache Tickets“): Titel, Mandant, Zustand, Fälligkeit und Erinnerung (null =
    /// ohne Datum), Herkunft („regel“ oder „hand“) mit Regel und Grundlage, der Beleg (Prüfsumme und – wenn gespeichert – Pfad), ob sie
    /// unsicher ist, und der Verlauf (älteste zuerst).
    /// </summary>
    public sealed record TaskItem(long Id, string Client, string Title, TaskState State, DateOnly? Due, DateOnly? Remind, string Origin, string Rule,
        string? DocSha, string? DocPath, bool Uncertain, string Basis, DateTime CreatedUtc, DateTime ChangedUtc, IReadOnlyList<TaskNote> History)
    {
        /// <summary>Nicht erledigt und die Fälligkeit liegt vor <paramref name="today"/>.</summary>
        public bool Overdue(DateOnly today) => State != TaskState.Done && Due is { } d && d < today;

        /// <summary>Nicht erledigt, nicht überfällig, und die Erinnerung ist erreicht (oder fällig heute).</summary>
        public bool DueSoon(DateOnly today) => State != TaskState.Done && Due is { } d && d >= today && (Remind is { } r ? r <= today : d == today);
    }

    /// <summary>Wie viele Aufgaben überfällig und bald fällig sind (für das Symbol im Infobereich und das Hauptfenster).</summary>
    public sealed record TaskSummary(int Overdue, int DueSoon)
    {
        public int Total => Overdue + DueSoon;

        /// <summary>„2 Aufgaben überfällig, 1 bald fällig“ bzw. leer.</summary>
        public string Text()
        {
            var parts = new List<string>();
            if (Overdue > 0) parts.Add(Overdue == 1 ? L.T("1 Aufgabe überfällig") : L.F("{0} Aufgaben überfällig", Overdue));
            if (DueSoon > 0) parts.Add(DueSoon == 1 ? L.T("1 Aufgabe bald fällig") : L.F("{0} Aufgaben bald fällig", DueSoon));
            return string.Join(", ", parts);
        }
    }

    public sealed partial class DocStore
    {
        const string Open = @"offen", Waiting = @"wartet", Done = @"erledigt";

        /// <summary>Alle Aufgaben (ohne Datei: keine), offene vor erledigten, dann nach Fälligkeit (ohne Datum zuletzt) und Anlage.</summary>
        public IReadOnlyList<TaskItem> Tasks()
        {
            if (!File.Exists(FilePath)) return [];
            return Run(write: Upgrade, c => LoadTasks(c, null));   // schreibend (außer nur lesend): hebt eine Datei der Fassung 1 an
        }

        /// <summary>Eine Aufgabe oder null.</summary>
        public TaskItem? Task(long id)
        {
            if (!File.Exists(FilePath)) return null;
            return Run(write: Upgrade, c => LoadTasks(c, id).FirstOrDefault());
        }

        /// <summary>Überfällige und bald fällige Aufgaben am Tag <paramref name="today"/>; ohne Datei: keine.</summary>
        public TaskSummary Summary(DateOnly today)
        {
            IReadOnlyList<TaskItem> all = Tasks();
            return new TaskSummary(all.Count(t => t.Overdue(today)), all.Count(t => t.DueSoon(today)));
        }

        /// <summary>Legt eine Aufgabe von Hand an (Mandant leer = „privat“); liefert ihre Nummer.</summary>
        public long AddTask(string title, DateOnly? due, string client = DocTypes.DefaultClient, string? docSha = null)
        {
            string t = (title ?? "").Trim();
            if (t.Length == 0) throw new ArgumentException(L.T("Die Aufgabe braucht einen Titel."), nameof(title));
            string now = Stamp(_utcNow());
            return Run(write: true, c =>
            {
                using SqliteTransaction tx = c.BeginTransaction();
                long id = Insert(c, tx, null, string.IsNullOrWhiteSpace(client) ? DocTypes.DefaultClient : client.Trim(), t, due,
                    due?.AddDays(-TaskRules.RemindDays), @"hand", "", docSha?.ToLowerInvariant(), false, "", now);
                Note(c, tx, id, L.T("Von Hand angelegt."), now);
                tx.Commit();
                return id;
            });
        }

        /// <summary>Setzt den Zustand (mit Eintrag im Verlauf, Notiz wahlweise); unbekannte Nummer: false.</summary>
        public bool SetState(long id, TaskState state, string? note = null)
        {
            string now = Stamp(_utcNow());
            return Run(write: true, c =>
            {
                using SqliteTransaction tx = c.BeginTransaction();
                int n = Exec(c, tx, @"UPDATE aufgabe SET status = $s, geaendert_utc = $now WHERE id = $id AND status <> $s;",
                    (@"$s", StateKey(state)), (@"$now", now), (@"$id", id));
                if (n > 0) Note(c, tx, id, L.F("Zustand: {0}", StateName(state)) + (string.IsNullOrWhiteSpace(note) ? "" : " – " + note.Trim()), now);
                tx.Commit();
                return n > 0;
            });
        }

        /// <summary>Notiz in den Verlauf; unbekannte Nummer oder leerer Text: false.</summary>
        public bool AddNote(long id, string text)
        {
            string t = (text ?? "").Trim();
            if (t.Length == 0) return false;
            string now = Stamp(_utcNow());
            return Run(write: true, c =>
            {
                using SqliteTransaction tx = c.BeginTransaction();
                if (Exec(c, tx, @"UPDATE aufgabe SET geaendert_utc = $now WHERE id = $id;", (@"$now", now), (@"$id", id)) == 0) return false;
                Note(c, tx, id, t, now);
                tx.Commit();
                return true;
            });
        }

        /// <summary>Ändert die Fälligkeit (Erinnerung wie bei neuen Aufgaben davor); unbekannte Nummer: false.</summary>
        public bool SetDue(long id, DateOnly? due)
        {
            string now = Stamp(_utcNow());
            return Run(write: true, c =>
            {
                using SqliteTransaction tx = c.BeginTransaction();
                int n = Exec(c, tx, @"UPDATE aufgabe SET faellig = $f, erinnern = $e, geaendert_utc = $now WHERE id = $id;",
                    (@"$f", (object?)Day(due) ?? DBNull.Value), (@"$e", (object?)Day(due?.AddDays(-TaskRules.RemindDays)) ?? DBNull.Value), (@"$now", now), (@"$id", id));
                if (n > 0) Note(c, tx, id, due is { } d ? L.F("Fällig am {0} (von Hand).", d.ToString(@"d", CultureInfo.CurrentCulture)) : L.T("Ohne Fälligkeit (von Hand)."), now);
                tx.Commit();
                return n > 0;
            });
        }

        // ---------- Regeln beim Speichern ----------

        /// <summary>
        /// Unter der Transaktion von <see cref="Save"/>: die Aufgaben der Regeln anlegen bzw. nachführen (Titel, Fälligkeit, Grundlage – nur
        /// solange nicht erledigt; erledigte bleiben erledigt), Aufgaben einer Regel, die nicht mehr zutrifft, mit Vermerk erledigen, und offene
        /// Zahlungsaufgaben anderer Belege schließen, die dieser Beleg als bezahlt ausweist (gleicher Absender und gleiche Rechnungsnummer) bzw.
        /// bei einer Mahnung vermerken.
        /// </summary>
        void ApplyRules(SqliteConnection c, SqliteTransaction tx, string sha, DocData data, string? sender, string now)
        {
            string client = string.IsNullOrWhiteSpace(data.Client) ? DocTypes.DefaultClient : data.Client;
            IReadOnlyList<TaskDraft> drafts = TaskRules.For(sha, data, sender);
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (TaskDraft t in drafts)
            {
                keys.Add(t.Key);
                long? id = null;
                string? state = null;
                using (SqliteCommand q = Cmd(c, tx, @"SELECT id, status FROM aufgabe WHERE schluessel = $k;", (@"$k", t.Key)))
                using (SqliteDataReader r = q.ExecuteReader())
                    if (r.Read()) (id, state) = (r.GetInt64(0), r.GetString(1));
                if (id == null)
                {
                    long n = Insert(c, tx, t.Key, client, t.Title, t.Due, t.Remind, @"regel", t.Rule, sha, t.Uncertain, t.Basis, now);
                    Note(c, tx, n, L.T("Aus dem Beleg abgeleitet."), now);
                }
                else if (state != Done)
                {
                    int changed = Exec(c, tx, @"UPDATE aufgabe SET mandant = $m, titel = $t, faellig = $f, erinnern = $e, unsicher = $u, grundlage = $g, geaendert_utc = $now
WHERE id = $id AND (titel <> $t OR IFNULL(faellig, '') <> IFNULL($f, '') OR grundlage <> $g OR unsicher <> $u OR mandant <> $m);",
                        (@"$m", client), (@"$t", t.Title), (@"$f", (object?)Day(t.Due) ?? DBNull.Value), (@"$e", (object?)Day(t.Remind) ?? DBNull.Value),
                        (@"$u", t.Uncertain ? 1 : 0), (@"$g", t.Basis), (@"$now", now), (@"$id", id.Value));
                    if (changed > 0) Note(c, tx, id.Value, L.T("Nach geänderten Belegdaten nachgeführt."), now);
                }
            }

            // Regeln dieses Belegs, die nicht mehr zutreffen
            var stale = new List<(long Id, string Key)>();
            using (SqliteCommand q = Cmd(c, tx, @"SELECT id, schluessel FROM aufgabe WHERE beleg_sha = $sha AND herkunft = 'regel' AND status <> 'erledigt';", (@"$sha", sha)))
            using (SqliteDataReader r = q.ExecuteReader())
                while (r.Read()) if (!keys.Contains(r.GetString(1))) stale.Add((r.GetInt64(0), r.GetString(1)));
            foreach ((long id, _) in stale)
            {
                Exec(c, tx, @"UPDATE aufgabe SET status = 'erledigt', geaendert_utc = $now WHERE id = $id;", (@"$now", now), (@"$id", id));
                Note(c, tx, id, L.T("Erledigt: die Regel trifft nach geänderten Belegdaten nicht mehr zu."), now);
            }

            // Folgebeleg: bezahlt oder Mahnung zur selben Rechnung
            string? number = data.Value(@"rechnungsnummer");
            if (number == null || string.IsNullOrEmpty(sender)) return;
            var related = new List<long>();
            using (SqliteCommand q = Cmd(c, tx, @"SELECT a.id FROM aufgabe a JOIN beleg b ON b.sha = a.beleg_sha JOIN feld f ON f.beleg_id = b.id AND f.name = 'rechnungsnummer'
WHERE a.regel = 'zahlung' AND a.status <> 'erledigt' AND a.beleg_sha <> $sha AND f.wert = $nr AND b.absender = $abs;",
                (@"$sha", sha), (@"$nr", number), (@"$abs", sender!)))
            using (SqliteDataReader r = q.ExecuteReader())
                while (r.Read()) related.Add(r.GetInt64(0));
            foreach (long id in related)
            {
                if (data.Value(@"bezahlt") == @"ja")
                {
                    Exec(c, tx, @"UPDATE aufgabe SET status = 'erledigt', geaendert_utc = $now WHERE id = $id;", (@"$now", now), (@"$id", id));
                    Note(c, tx, id, L.T("Erledigt durch einen Folgebeleg, der die Rechnung als bezahlt ausweist."), now);
                }
                else if (data.Type == @"bestellung")
                {
                    Exec(c, tx, @"UPDATE aufgabe SET geaendert_utc = $now WHERE id = $id;", (@"$now", now), (@"$id", id));
                    Note(c, tx, id, L.T("Mahnung oder Folgeschreiben zur selben Rechnung eingegangen."), now);
                }
            }
        }

        /// <summary>Beim Wechsel von Fassung 1 auf 2: Aufgaben für die schon gespeicherten Belege ableiten.</summary>
        void Backfill(SqliteConnection c, SqliteTransaction tx)
        {
            var docs = new List<(long Id, string Sha, DocData Data, string? Sender)>();
            using (SqliteCommand q = Cmd(c, tx, @"SELECT id, sha, typ, mandant, adressat, adressat_art, absender, zu_pruefen FROM beleg ORDER BY id;"))
            using (SqliteDataReader r = q.ExecuteReader())
                while (r.Read())
                    docs.Add((r.GetInt64(0), r.GetString(1), new DocData
                    {
                        Type = r.GetString(2), Client = r.GetString(3), Addressee = r.GetString(4), AddresseeKind = r.GetString(5), NeedsReview = r.GetInt64(7) != 0,
                    }, r.IsDBNull(6) ? null : r.GetString(6)));
            string now = Stamp(_utcNow());
            foreach (var (id, sha, data, sender) in docs)
            {
                using (SqliteCommand q = Cmd(c, tx, @"SELECT name, wert, sicherheit, seite, fundstelle FROM feld WHERE beleg_id = $id ORDER BY rowid;", (@"$id", id)))
                using (SqliteDataReader r = q.ExecuteReader())
                    while (r.Read())
                        data.Fields.Add(new DocField { Name = r.GetString(0), Value = r.GetString(1), Certainty = ParseCertainty(r.GetString(2)), Page = (int)r.GetInt64(3), Excerpt = r.GetString(4) });
                ApplyRules(c, tx, sha, data, sender, now);
            }
        }

        // ---------- Lesen und Helfer ----------

        List<TaskItem> LoadTasks(SqliteConnection c, long? only)
        {
            var notes = new Dictionary<long, List<TaskNote>>();
            using (SqliteCommand q = Cmd(c, null, @"SELECT aufgabe_id, zeit_utc, text FROM aufgabe_verlauf " + (only != null ? @"WHERE aufgabe_id = $id " : "") + @"ORDER BY id;",
                only != null ? [(@"$id", only.Value)] : []))
            using (SqliteDataReader r = q.ExecuteReader())
                while (r.Read())
                {
                    if (!notes.TryGetValue(r.GetInt64(0), out List<TaskNote>? l)) notes[r.GetInt64(0)] = l = [];
                    l.Add(new TaskNote(ParseStamp(r.GetString(1)), r.GetString(2)));
                }
            var list = new List<TaskItem>();
            using (SqliteCommand q = Cmd(c, null, @"SELECT a.id, a.mandant, a.titel, a.status, a.faellig, a.erinnern, a.herkunft, a.regel, a.beleg_sha, b.pfad, a.unsicher,
  a.grundlage, a.erstellt_utc, a.geaendert_utc
FROM aufgabe a LEFT JOIN beleg b ON b.sha = a.beleg_sha " + (only != null ? @"WHERE a.id = $id " : "") + @"
ORDER BY CASE a.status WHEN 'erledigt' THEN 1 ELSE 0 END, a.faellig IS NULL, a.faellig, a.id;",
                only != null ? [(@"$id", only.Value)] : []))
            using (SqliteDataReader r = q.ExecuteReader())
                while (r.Read())
                {
                    long id = r.GetInt64(0);
                    list.Add(new TaskItem(id, r.GetString(1), r.GetString(2), ParseState(r.GetString(3)), ParseDay(r, 4), ParseDay(r, 5), r.GetString(6), r.GetString(7),
                        r.IsDBNull(8) ? null : r.GetString(8), r.IsDBNull(9) ? null : r.GetString(9), r.GetInt64(10) != 0, r.GetString(11),
                        ParseStamp(r.GetString(12)), ParseStamp(r.GetString(13)), notes.TryGetValue(id, out List<TaskNote>? h) ? h : []));
                }
            return list;
        }

        static long Insert(SqliteConnection c, SqliteTransaction tx, string? key, string client, string title, DateOnly? due, DateOnly? remind, string origin,
            string rule, string? sha, bool uncertain, string basis, string now)
        {
            using SqliteCommand cmd = Cmd(c, tx, @"INSERT INTO aufgabe (schluessel, mandant, titel, status, faellig, erinnern, herkunft, regel, beleg_sha, unsicher, grundlage, erstellt_utc, geaendert_utc)
VALUES ($k, $m, $t, 'offen', $f, $e, $h, $r, $sha, $u, $g, $now, $now) RETURNING id;",
                (@"$k", (object?)key ?? DBNull.Value), (@"$m", client), (@"$t", title), (@"$f", (object?)Day(due) ?? DBNull.Value), (@"$e", (object?)Day(remind) ?? DBNull.Value),
                (@"$h", origin), (@"$r", rule), (@"$sha", (object?)sha ?? DBNull.Value), (@"$u", uncertain ? 1 : 0), (@"$g", basis), (@"$now", now));
            return (long)cmd.ExecuteScalar()!;
        }

        static void Note(SqliteConnection c, SqliteTransaction tx, long id, string text, string now)
            => Exec(c, tx, @"INSERT INTO aufgabe_verlauf (aufgabe_id, zeit_utc, text) VALUES ($id, $z, $t);", (@"$id", id), (@"$z", now), (@"$t", text));

        static SqliteCommand Cmd(SqliteConnection c, SqliteTransaction? tx, string sql, params (string Name, object Value)[] args)
        {
            SqliteCommand cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
            return cmd;
        }

        static int Exec(SqliteConnection c, SqliteTransaction tx, string sql, params (string Name, object Value)[] args)
        {
            using SqliteCommand cmd = Cmd(c, tx, sql, args);
            return cmd.ExecuteNonQuery();
        }

        static string? Day(DateOnly? d) => d?.ToString(@"yyyy-MM-dd", CultureInfo.InvariantCulture);

        static DateOnly? ParseDay(SqliteDataReader r, int i)
            => !r.IsDBNull(i) && DateOnly.TryParseExact(r.GetString(i), @"yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly d) ? d : null;

        static string StateKey(TaskState s) => s switch { TaskState.Waiting => Waiting, TaskState.Done => Done, _ => Open };

        static TaskState ParseState(string s) => s switch { Waiting => TaskState.Waiting, Done => TaskState.Done, _ => TaskState.Open };

        /// <summary>Name eines Zustands in der Sprache der Oberfläche.</summary>
        public static string StateName(TaskState s) => s switch
        {
            TaskState.Waiting => L.T("wartet"),
            TaskState.Done => L.T("erledigt"),
            _ => L.T("offen"),
        };
    }
}
