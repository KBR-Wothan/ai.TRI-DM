using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Aitri
{
    /// <summary>Ergebnis eines Einlesens: neue und schon bekannte Umsätze, nicht lesbare Zeilen, automatisch bestätigte Zuordnungen und Vorschläge.</summary>
    public sealed record PaymentImportResult(int Added, int Known, int Skipped, int AutoConfirmed, int Proposed)
    {
        public string Text()
            => L.F("{0} neue Umsätze, {1} schon bekannt, {2} Zeilen nicht lesbar · {3} Zahlungen sicher zugeordnet, {4} Vorschläge zu prüfen",
                Added, Known, Skipped, AutoConfirmed, Proposed);
    }

    public sealed partial class DocStore
    {
        const string LinkProposed = @"vorschlag", LinkConfirmed = @"bestaetigt", LinkRejected = @"abgelehnt";

        /// <summary>
        /// Speichert die Umsätze (ein schon bekannter Schlüssel wird übersprungen – dieselbe Datei zweimal oder überlappende Zeiträume schaden
        /// nicht) und gleicht danach ab (<see cref="Rematch"/>). <paramref name="source"/>: Dateiname, für die Nachvollziehbarkeit.
        /// </summary>
        public PaymentImportResult ImportPayments(BankParseResult parsed, string source)
        {
            ArgumentNullException.ThrowIfNull(parsed);
            string now = Stamp(_utcNow());
            (int added, int known) = Run(write: true, c =>
            {
                using SqliteTransaction tx = c.BeginTransaction();
                int a = 0, k = 0;
                foreach (BankTransaction t in parsed.Transactions)
                {
                    int n = Exec(c, tx, @"INSERT OR IGNORE INTO umsatz (schluessel, konto, datum, betrag, waehrung, gegenseite, zweck, glaeubiger_id, mandat, quelle, importiert_utc)
VALUES ($k, $konto, $d, $b, $w, $g, $z, $gid, $m, $q, $now);",
                        (@"$k", t.Key), (@"$konto", t.Account), (@"$d", Day(t.Date)!), (@"$b", t.Amount.ToString(CultureInfo.InvariantCulture)), (@"$w", t.Currency),
                        (@"$g", t.Counterparty), (@"$z", t.Purpose), (@"$gid", t.CreditorId), (@"$m", t.Mandate), (@"$q", source ?? ""), (@"$now", now));
                    if (n > 0) a++; else k++;
                }
                tx.Commit();
                return (a, k);
            });
            (int auto, int proposed) = Rematch();
            return new PaymentImportResult(added, known, parsed.Skipped, auto, proposed);
        }

        /// <summary>
        /// Gleicht alle noch nicht zugeordneten Umsätze mit den Belegen ab, deren Zahlung noch nicht bestätigt ist: alte Vorschläge fallen weg,
        /// neue kommen dazu (abgelehnte Paare nie wieder), eindeutige sichere Treffer werden bestätigt und schließen die Zahlungsaufgabe.
        /// Gibt (automatisch bestätigt, Vorschläge) zurück. Auch nach neuen Belegen sinnvoll.
        /// </summary>
        public (int AutoConfirmed, int Proposed) Rematch()
        {
            if (!File.Exists(FilePath)) return (0, 0);
            IReadOnlyList<DocRecord> docs = All();
            string now = Stamp(_utcNow());
            return Run(write: true, c =>
            {
                using SqliteTransaction tx = c.BeginTransaction();
                Exec(c, tx, @"DELETE FROM zuordnung WHERE status = $s;", (@"$s", LinkProposed));
                var rejected = new HashSet<(long, string)>();
                var paidSha = new HashSet<string>(StringComparer.Ordinal);
                var linkedTx = new HashSet<long>();
                using (SqliteCommand q = Cmd(c, tx, @"SELECT umsatz_id, sha, status FROM zuordnung;"))
                using (SqliteDataReader r = q.ExecuteReader())
                    while (r.Read())
                    {
                        if (r.GetString(2) == LinkRejected) rejected.Add((r.GetInt64(0), r.GetString(1)));
                        else { linkedTx.Add(r.GetInt64(0)); paidSha.Add(r.GetString(1)); }
                    }
                List<BankTransaction> open = LoadTransactions(c, tx).Where(t => !linkedTx.Contains(t.Id)).ToList();
                List<PaymentCandidate> found = PaymentMatcher.Match(open, docs.Where(d => !paidSha.Contains(d.Sha)), (id, sha) => rejected.Contains((id, sha)));
                List<PaymentCandidate> sure = PaymentMatcher.Unique(found);
                foreach (PaymentCandidate p in sure)
                {
                    InsertLink(c, tx, p, LinkConfirmed, L.T("automatisch") + ": " + p.Reason, now);
                    CloseTasks(c, tx, p.Sha, p.TxId, now);
                }
                var sureTx = sure.Select(s => s.TxId).ToHashSet();
                var sureSha = sure.Select(s => s.Sha).ToHashSet(StringComparer.Ordinal);
                int proposed = 0;
                foreach (PaymentCandidate p in found.Where(f => !sureTx.Contains(f.TxId) && !sureSha.Contains(f.Sha)))
                {
                    InsertLink(c, tx, p, LinkProposed, p.Reason, now);
                    proposed++;
                }
                tx.Commit();
                return (sure.Count, proposed);
            });
        }

        /// <summary>Alle Umsätze (neueste zuerst) mit ihren Zuordnungen.</summary>
        public IReadOnlyList<PaymentEntry> Payments()
        {
            if (!File.Exists(FilePath)) return [];
            return Run(write: Upgrade, c =>   // schreibend (außer nur lesend): hebt eine ältere Fassung an
            {
                var links = new Dictionary<long, List<PaymentLink>>();
                using (SqliteCommand q = Cmd(c, null, @"SELECT umsatz_id, sha, sicher, status, grund FROM zuordnung ORDER BY rowid;"))
                using (SqliteDataReader r = q.ExecuteReader())
                    while (r.Read())
                    {
                        long id = r.GetInt64(0);
                        if (!links.TryGetValue(id, out List<PaymentLink>? l)) links[id] = l = [];
                        l.Add(new PaymentLink(id, r.GetString(1), ParseCertainty(r.GetString(2)), ParseLink(r.GetString(3)), r.GetString(4)));
                    }
                return LoadTransactions(c, null).OrderByDescending(t => t.Date).ThenByDescending(t => t.Id)
                    .Select(t => new PaymentEntry(t, links.TryGetValue(t.Id, out List<PaymentLink>? l) ? l.OrderBy(x => x.Certainty).ToList() : []))
                    .ToList();
            });
        }

        /// <summary>Die Belege, denen ein Umsatz bestätigt zugeordnet ist (gelten in den Übersichten als bezahlt).</summary>
        public IReadOnlyCollection<string> PaidShas()
        {
            if (!File.Exists(FilePath)) return [];
            return Run(write: Upgrade, c =>
            {
                var set = new HashSet<string>(StringComparer.Ordinal);
                using SqliteCommand q = Cmd(c, null, @"SELECT sha FROM zuordnung WHERE status = $s;", (@"$s", LinkConfirmed));
                using SqliteDataReader r = q.ExecuteReader();
                while (r.Read()) set.Add(r.GetString(0));
                return set;
            });
        }

        /// <summary>
        /// Bestätigt die Zuordnung Umsatz ↔ Beleg (auch ohne Vorschlag, von Hand): andere Vorschläge für diesen Umsatz und diesen Beleg fallen
        /// weg, offene Zahlungsaufgaben des Belegs werden mit Vermerk erledigt. Unbekannter Umsatz: false.
        /// </summary>
        public bool ConfirmPayment(long txId, string sha, string? reason = null)
        {
            ArgumentException.ThrowIfNullOrEmpty(sha);
            string now = Stamp(_utcNow());
            return Run(write: true, c =>
            {
                using SqliteTransaction tx = c.BeginTransaction();
                using (SqliteCommand q = Cmd(c, tx, @"SELECT COUNT(*) FROM umsatz WHERE id = $id;", (@"$id", txId)))
                    if (Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture) == 0) return false;
                Exec(c, tx, @"DELETE FROM zuordnung WHERE status = $p AND (umsatz_id = $id OR sha = $sha);", (@"$p", LinkProposed), (@"$id", txId), (@"$sha", sha));
                Exec(c, tx, @"INSERT INTO zuordnung (umsatz_id, sha, sicher, status, grund, geaendert_utc) VALUES ($id, $sha, $c, $s, $g, $now)
ON CONFLICT (umsatz_id, sha) DO UPDATE SET status = excluded.status, grund = excluded.grund, geaendert_utc = excluded.geaendert_utc;",
                    (@"$id", txId), (@"$sha", sha), (@"$c", CertaintyKey(Certainty.High)), (@"$s", LinkConfirmed),
                    (@"$g", string.IsNullOrWhiteSpace(reason) ? L.T("von Hand bestätigt") : L.T("von Hand bestätigt") + ": " + reason.Trim()), (@"$now", now));
                CloseTasks(c, tx, sha, txId, now);
                tx.Commit();
                return true;
            });
        }

        /// <summary>
        /// Lehnt die Zuordnung ab (Vorschlag oder bestätigt): das Paar wird nie wieder vorgeschlagen. Eine von dieser Zahlung erledigte
        /// Zahlungsaufgabe wird wieder geöffnet. Unbekanntes Paar: false.
        /// </summary>
        public bool RejectPayment(long txId, string sha)
        {
            ArgumentException.ThrowIfNullOrEmpty(sha);
            string now = Stamp(_utcNow());
            return Run(write: true, c =>
            {
                using SqliteTransaction tx = c.BeginTransaction();
                string? old = null;
                using (SqliteCommand q = Cmd(c, tx, @"SELECT status FROM zuordnung WHERE umsatz_id = $id AND sha = $sha;", (@"$id", txId), (@"$sha", sha)))
                    old = q.ExecuteScalar() as string;
                if (old == null) return false;
                Exec(c, tx, @"UPDATE zuordnung SET status = $s, geaendert_utc = $now WHERE umsatz_id = $id AND sha = $sha;",
                    (@"$s", LinkRejected), (@"$now", now), (@"$id", txId), (@"$sha", sha));
                if (old == LinkConfirmed)
                {
                    string mark = PaidMark(txId);
                    var reopen = new List<long>();
                    using (SqliteCommand q = Cmd(c, tx, @"SELECT DISTINCT a.id FROM aufgabe a JOIN aufgabe_verlauf v ON v.aufgabe_id = a.id
WHERE a.beleg_sha = $sha AND a.regel = 'zahlung' AND a.status = 'erledigt' AND v.text LIKE $m;", (@"$sha", sha), (@"$m", "%" + mark + "%")))
                    using (SqliteDataReader r = q.ExecuteReader())
                        while (r.Read()) reopen.Add(r.GetInt64(0));
                    foreach (long id in reopen)
                    {
                        Exec(c, tx, @"UPDATE aufgabe SET status = 'offen', geaendert_utc = $now WHERE id = $id;", (@"$now", now), (@"$id", id));
                        Note(c, tx, id, L.T("Wieder offen: die Zuordnung des Kontoumsatzes wurde abgelehnt."), now);
                    }
                }
                tx.Commit();
                return true;
            });
        }

        void CloseTasks(SqliteConnection c, SqliteTransaction tx, string sha, long txId, string now)
        {
            string what = "";
            using (SqliteCommand q = Cmd(c, tx, @"SELECT datum, betrag, gegenseite FROM umsatz WHERE id = $id;", (@"$id", txId)))
            using (SqliteDataReader r = q.ExecuteReader())
                if (r.Read())
                {
                    DateOnly? d = ParseDay(r, 0);
                    decimal amount = decimal.TryParse(r.GetString(1), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal a) ? a : 0;
                    what = L.F("Zahlung vom {0} über {1} an {2}", d?.ToString(@"d", CultureInfo.CurrentCulture) ?? "", (-amount).ToString(@"N2", CultureInfo.CurrentCulture), r.GetString(2));
                }
            var ids = new List<long>();
            using (SqliteCommand q = Cmd(c, tx, @"SELECT id FROM aufgabe WHERE beleg_sha = $sha AND regel = 'zahlung' AND status <> 'erledigt';", (@"$sha", sha)))
            using (SqliteDataReader r = q.ExecuteReader())
                while (r.Read()) ids.Add(r.GetInt64(0));
            foreach (long id in ids)
            {
                Exec(c, tx, @"UPDATE aufgabe SET status = 'erledigt', geaendert_utc = $now WHERE id = $id;", (@"$now", now), (@"$id", id));
                Note(c, tx, id, L.F("Erledigt durch Kontoumsatz: {0}.", what) + " " + PaidMark(txId), now);
            }
        }

        /// <summary>Vermerk im Verlauf, an dem <see cref="RejectPayment"/> die von diesem Umsatz erledigten Aufgaben wiederfindet.</summary>
        static string PaidMark(long txId) => @"[U" + txId.ToString(CultureInfo.InvariantCulture) + @"]";

        static void InsertLink(SqliteConnection c, SqliteTransaction tx, PaymentCandidate p, string state, string reason, string now)
            => Exec(c, tx, @"INSERT OR IGNORE INTO zuordnung (umsatz_id, sha, sicher, status, grund, geaendert_utc) VALUES ($id, $sha, $c, $s, $g, $now);",
                (@"$id", p.TxId), (@"$sha", p.Sha), (@"$c", CertaintyKey(p.Certainty)), (@"$s", state), (@"$g", reason), (@"$now", now));

        static List<BankTransaction> LoadTransactions(SqliteConnection c, SqliteTransaction? tx)
        {
            var list = new List<BankTransaction>();
            using SqliteCommand q = Cmd(c, tx, @"SELECT id, konto, datum, betrag, waehrung, gegenseite, zweck, glaeubiger_id, mandat, schluessel FROM umsatz ORDER BY datum, id;");
            using SqliteDataReader r = q.ExecuteReader();
            while (r.Read())
            {
                if (ParseDay(r, 2) is not { } d) continue;
                decimal amount = decimal.TryParse(r.GetString(3), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal a) ? a : 0;
                list.Add(new BankTransaction(r.GetInt64(0), r.GetString(1), d, amount, r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8), r.GetString(9)));
            }
            return list;
        }

        static PaymentLinkState ParseLink(string s) => s switch
        {
            LinkConfirmed => PaymentLinkState.Confirmed,
            LinkRejected => PaymentLinkState.Rejected,
            _ => PaymentLinkState.Proposed,
        };
    }
}
