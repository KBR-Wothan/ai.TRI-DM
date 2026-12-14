using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Aitri
{
    /// <summary>
    /// Stand eines Dokuments der Bestandsauswertung (Stufe D): offen (wartet auf die KI), ohne Text (keine Textebene – nichts gesendet), schon
    /// erfasst (die Belegdaten haben es bereits), Fehler, Vorschlag (steht in der Prüfliste), übernommen, verworfen.
    /// </summary>
    public enum BestandState { Open, NoText, Known, Failed, Proposed, Taken, Rejected }

    /// <summary>
    /// Ein Dokument, wie die Suche im Archiv es findet (<see cref="BestandScan"/>): Prüfsumme, erster Pfad, weitere Pfade mit demselben Inhalt
    /// (Dubletten), Größe, Zeichen Text (gelesen bis zur Seitengrenze des Jobs), Seiten insgesamt, ob die Textebene fehlt, und eine Meldung, wenn
    /// es sich nicht lesen ließ.
    /// </summary>
    public sealed record BestandFound(string Sha, string Path, IReadOnlyList<string> Others, long Size, int Chars, int Pages, bool TextMissing, string? Problem = null);

    /// <summary>
    /// Ein Dokument der Bestandsauswertung, wie es in Belegdaten.db steht: Prüfsumme, Pfad, Dubletten, Größe, Zeichen, Seiten, Stand, Meldung
    /// (übersetzt), Absender (Kurzform), Belegdaten (bei Vorschlag und übernommen), ob es „sicher“ ist (Sammelübernahme), Kosten der Anfrage
    /// in USD (null = unbekannt oder nicht gesendet), zuletzt geändert.
    /// </summary>
    public sealed record BestandEntry(string Sha, string Path, IReadOnlyList<string> Others, long Size, int Chars, int Pages, BestandState State,
        string Message, string? Sender, DocData? Data, bool Safe, decimal? CostUsd, DateTime ChangedUtc);

    /// <summary>Ergebnis des Einlesens einer Suche: neu aufgenommen, aktualisiert, davon schon in den Belegdaten, Dubletten-Gruppen.</summary>
    public sealed record BestandMergeResult(int Added, int Updated, int Known, int DuplicateGroups);

    public sealed partial class DocStore
    {
        /// <summary>Herkunft der Belegdaten aus der Bestandsauswertung (Spalte quelle).</summary>
        public const string BestandSource = @"bestand";

        static readonly (BestandState State, string Key)[] BestandKeys =
        [
            (BestandState.Open, @"offen"), (BestandState.NoText, @"ohne_text"), (BestandState.Known, @"erfasst"), (BestandState.Failed, @"fehler"),
            (BestandState.Proposed, @"vorschlag"), (BestandState.Taken, @"uebernommen"), (BestandState.Rejected, @"verworfen"),
        ];

        static string BestandKey(BestandState s) => BestandKeys.First(k => k.State == s).Key;

        static BestandState ParseBestandState(string s) => BestandKeys.FirstOrDefault(k => k.Key == s) is { Key: not null } f ? f.State : BestandState.Open;

        /// <summary>
        /// Nimmt das Ergebnis einer Suche im Archiv auf. Neue Prüfsumme: offen, ohne Text (Textebene fehlt oder nicht lesbar – mit Meldung) oder
        /// schon erfasst (es gibt sie in den Belegdaten). Bekannte Prüfsumme: Pfad, Dubletten, Größe und Text werden nachgeführt; der Stand
        /// bleibt – außer „offen“/„ohne Text“, die sich nach dem neu gelesenen Text richten. Dokumente, die die Suche nicht mehr findet, bleiben
        /// stehen (ein Ordner kann nur gerade fehlen). Eine Transaktion.
        /// </summary>
        public BestandMergeResult BestandMerge(IReadOnlyList<BestandFound> found)
        {
            ArgumentNullException.ThrowIfNull(found);
            string now = Stamp(_utcNow());
            return Run(write: true, c =>
            {
                using SqliteTransaction tx = c.BeginTransaction();
                var known = new HashSet<string>(StringComparer.Ordinal);
                using (SqliteCommand q = Cmd(c, tx, @"SELECT sha FROM beleg;"))
                using (SqliteDataReader r = q.ExecuteReader())
                    while (r.Read()) known.Add(r.GetString(0));
                var existing = new Dictionary<string, BestandState>(StringComparer.Ordinal);
                using (SqliteCommand q = Cmd(c, tx, @"SELECT sha, status FROM bestand;"))
                using (SqliteDataReader r = q.ExecuteReader())
                    while (r.Read()) existing[r.GetString(0)] = ParseBestandState(r.GetString(1));

                int added = 0, updated = 0, inStore = 0, groups = 0;
                foreach (BestandFound f in found)
                {
                    if (f == null || string.IsNullOrEmpty(f.Sha) || string.IsNullOrEmpty(f.Path)) continue;
                    string sha = f.Sha.ToLowerInvariant();
                    if (f.Others.Count > 0) groups++;
                    BestandState fresh = known.Contains(sha) ? BestandState.Known : f.TextMissing || f.Problem != null ? BestandState.NoText : BestandState.Open;
                    if (fresh == BestandState.Known) inStore++;
                    string message = fresh == BestandState.NoText
                        ? f.Problem ?? L.T("Keine Textebene (Scan) – nichts gesendet.")
                        : "";
                    if (existing.TryGetValue(sha, out BestandState state))
                    {
                        bool reevaluate = state is BestandState.Open or BestandState.NoText || (fresh == BestandState.Known && state != BestandState.Taken);
                        Exec(c, tx, @"UPDATE bestand SET pfad = $p, weitere = $w, groesse = $g, zeichen = $z, seiten = $s, geaendert_utc = $t"
                            + (reevaluate ? @", status = $st, meldung = $m" : "") + @" WHERE sha = $sha;",
                            (@"$p", f.Path), (@"$w", string.Join("\n", f.Others)), (@"$g", f.Size), (@"$z", f.Chars), (@"$s", f.Pages), (@"$t", now),
                            (@"$st", BestandKey(fresh)), (@"$m", message), (@"$sha", sha));
                        updated++;
                    }
                    else
                    {
                        Exec(c, tx, @"INSERT INTO bestand (sha, pfad, weitere, groesse, zeichen, seiten, status, meldung, geaendert_utc)
VALUES ($sha, $p, $w, $g, $z, $s, $st, $m, $t);",
                            (@"$sha", sha), (@"$p", f.Path), (@"$w", string.Join("\n", f.Others)), (@"$g", f.Size), (@"$z", f.Chars), (@"$s", f.Pages),
                            (@"$st", BestandKey(fresh)), (@"$m", message), (@"$t", now));
                        existing[sha] = fresh;
                        added++;
                    }
                }
                tx.Commit();
                return new BestandMergeResult(added, updated, inStore, groups);
            });
        }

        /// <summary>Die Dokumente der Bestandsauswertung (ohne Datei: keine), nach Pfad; <paramref name="state"/> null = alle.</summary>
        public IReadOnlyList<BestandEntry> Bestand(BestandState? state = null)
        {
            if (!File.Exists(FilePath)) return [];
            return Run(write: Upgrade, c =>
            {
                var list = new List<BestandEntry>();
                using SqliteCommand q = state is { } s
                    ? Cmd(c, null, BestandSelect + @" WHERE status = $st ORDER BY pfad;", (@"$st", BestandKey(s)))
                    : Cmd(c, null, BestandSelect + @" ORDER BY pfad;");
                using SqliteDataReader r = q.ExecuteReader();
                while (r.Read()) list.Add(ReadBestand(r));
                return list;
            });
        }

        /// <summary>Ein Dokument der Bestandsauswertung oder null.</summary>
        public BestandEntry? BestandGet(string sha)
        {
            ArgumentException.ThrowIfNullOrEmpty(sha);
            if (!File.Exists(FilePath)) return null;
            return Run(write: Upgrade, c =>
            {
                using SqliteCommand q = Cmd(c, null, BestandSelect + @" WHERE sha = $sha;", (@"$sha", sha.ToLowerInvariant()));
                using SqliteDataReader r = q.ExecuteReader();
                return r.Read() ? ReadBestand(r) : null;
            });
        }

        const string BestandSelect = @"SELECT sha, pfad, weitere, groesse, zeichen, seiten, status, meldung, absender, daten, sicher, kosten, geaendert_utc FROM bestand";

        static BestandEntry ReadBestand(SqliteDataReader r)
        {
            string others = r.GetString(2);
            string data = r.GetString(9);
            decimal? cost = !r.IsDBNull(11) && decimal.TryParse(r.GetString(11), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal k) ? k : null;
            return new BestandEntry(r.GetString(0), r.GetString(1), others.Length == 0 ? [] : others.Split('\n'), r.GetInt64(3), (int)r.GetInt64(4),
                (int)r.GetInt64(5), ParseBestandState(r.GetString(6)), r.GetString(7), r.IsDBNull(8) ? null : r.GetString(8),
                data.Length == 0 ? null : DataFromJson(data), r.GetInt64(10) != 0, cost, ParseStamp(r.GetString(12)));
        }

        /// <summary>
        /// Speichert das Ergebnis der KI für ein Dokument: Stand (Vorschlag, Fehler, ohne Text oder wieder offen), Meldung, Absender, Belegdaten,
        /// „sicher“ und Kosten. Gibt false zurück, wenn es das Dokument nicht (mehr) gibt.
        /// </summary>
        public bool BestandResult(string sha, BestandState state, string message, string? sender, DocData? data, bool safe, decimal? costUsd)
        {
            ArgumentException.ThrowIfNullOrEmpty(sha);
            string now = Stamp(_utcNow());
            return Run(write: true, c =>
            {
                using SqliteTransaction tx = c.BeginTransaction();
                int n = Exec(c, tx, @"UPDATE bestand SET status = $st, meldung = $m, absender = $a, daten = $d, sicher = $s,
  kosten = CASE WHEN $k IS NULL THEN kosten ELSE CAST(COALESCE(CAST(kosten AS REAL), 0) + CAST($k AS REAL) AS TEXT) END, geaendert_utc = $t WHERE sha = $sha;",
                    (@"$st", BestandKey(state)), (@"$m", message ?? ""), (@"$a", (object?)sender ?? DBNull.Value), (@"$d", data == null ? "" : DataToJson(data)),
                    (@"$s", safe ? 1 : 0), (@"$k", costUsd is { } k ? (object)k.ToString(CultureInfo.InvariantCulture) : DBNull.Value), (@"$t", now),
                    (@"$sha", sha.ToLowerInvariant()));
                tx.Commit();
                return n > 0;
            });
        }

        /// <summary>
        /// Übernimmt einen Vorschlag der Prüfliste in die Belegdaten (<see cref="Save(string, string, DocData, string?, string, string)"/> mit
        /// Herkunft <see cref="BestandSource"/>; Aufgaben und Fristen leiten sich wie im Belegeingang ab, Zählerstände einer Versorgerabrechnung
        /// stehen damit in den Übersichten). Alle Pfade mit demselben Inhalt werden als Orte des einen Belegs gespeichert (Mehrfachzuordnung
        /// statt Dubletten) – keine Datei wird verschoben oder gelöscht. <paramref name="data"/>: geänderte Belegdaten, sonst die des Vorschlags.
        /// false: kein Vorschlag (mehr) da.
        /// </summary>
        public bool BestandTake(string sha, string job, DocData? data = null, string? sender = null)
        {
            ArgumentException.ThrowIfNullOrEmpty(sha);
            if (BestandGet(sha) is not { State: BestandState.Proposed } e || (data ?? e.Data) is not { } d) return false;
            DocDataCheck.Check(d);
            Save(e.Sha, e.Path, d, sender ?? e.Sender, job ?? "", BestandSource);
            string now = Stamp(_utcNow());
            Run(write: true, c =>
            {
                using SqliteTransaction tx = c.BeginTransaction();
                foreach (string p in new[] { e.Path }.Concat(e.Others))
                    Exec(c, tx, @"INSERT OR IGNORE INTO beleg_ort (sha, pfad) VALUES ($sha, $p);", (@"$sha", e.Sha), (@"$p", p));
                Exec(c, tx, @"UPDATE bestand SET status = $st, daten = $d, geaendert_utc = $t WHERE sha = $sha;",
                    (@"$st", BestandKey(BestandState.Taken)), (@"$d", DataToJson(d)), (@"$t", now), (@"$sha", e.Sha));
                tx.Commit();
                return 0;
            });
            return true;
        }

        /// <summary>Setzt den Stand eines Dokuments (verwerfen, wieder offen zum erneuten Versuch). false: unbekannt.</summary>
        public bool BestandSetState(string sha, BestandState state, string message = "")
        {
            ArgumentException.ThrowIfNullOrEmpty(sha);
            string now = Stamp(_utcNow());
            return Run(write: true, c =>
            {
                using SqliteTransaction tx = c.BeginTransaction();
                int n = Exec(c, tx, @"UPDATE bestand SET status = $st, meldung = $m, geaendert_utc = $t WHERE sha = $sha;",
                    (@"$st", BestandKey(state)), (@"$m", message ?? ""), (@"$t", now), (@"$sha", sha.ToLowerInvariant()));
                tx.Commit();
                return n > 0;
            });
        }

        /// <summary>Alle Orte eines Belegs (Mehrfachzuordnung aus der Bestandsauswertung), nach Pfad; ohne Datei: keine.</summary>
        public IReadOnlyList<string> Locations(string sha)
        {
            ArgumentException.ThrowIfNullOrEmpty(sha);
            if (!File.Exists(FilePath)) return [];
            return Run(write: Upgrade, c =>
            {
                var list = new List<string>();
                using SqliteCommand q = Cmd(c, null, @"SELECT pfad FROM beleg_ort WHERE sha = $sha ORDER BY pfad;", (@"$sha", sha.ToLowerInvariant()));
                using SqliteDataReader r = q.ExecuteReader();
                while (r.Read()) list.Add(r.GetString(0));
                return list;
            });
        }

        /// <summary>Belegdaten als JSON für die Spalte daten (eigene, feste Form – unabhängig von der Antwort der KI).</summary>
        internal static string DataToJson(DocData d)
        {
            var fields = new JsonArray();
            foreach (DocField f in d.Fields)
                fields.Add(new JsonObject
                {
                    [@"name"] = f.Name, [@"wert"] = f.Value, [@"sicherheit"] = CertaintyKey(f.Certainty), [@"seite"] = f.Page, [@"fundstelle"] = f.Excerpt,
                });
            var o = new JsonObject
            {
                [@"typ"] = d.Type, [@"mandant"] = d.Client, [@"adressat"] = d.Addressee, [@"adressatArt"] = d.AddresseeKind, [@"felder"] = fields,
                [@"hinweise"] = new JsonArray(d.Notes.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray()),
                [@"befunde"] = new JsonArray(d.Findings.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray()),
                [@"pruefen"] = d.NeedsReview,
            };
            return o.ToJsonString();
        }

        /// <summary>Gegenstück zu <see cref="DataToJson"/>; unlesbar → null.</summary>
        internal static DocData? DataFromJson(string json)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(json);
                JsonElement o = doc.RootElement;
                static string S(JsonElement e, string n) => e.TryGetProperty(n, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                static List<string> L2(JsonElement e, string n) => e.TryGetProperty(n, out JsonElement v) && v.ValueKind == JsonValueKind.Array
                    ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : [];
                var d = new DocData
                {
                    Type = S(o, @"typ"), Client = S(o, @"mandant"), Addressee = S(o, @"adressat"), AddresseeKind = S(o, @"adressatArt"),
                    Notes = L2(o, @"hinweise"), Findings = L2(o, @"befunde"),
                    NeedsReview = o.TryGetProperty(@"pruefen", out JsonElement p) && p.ValueKind == JsonValueKind.True,
                };
                if (d.Client.Length == 0) d.Client = DocTypes.DefaultClient;
                if (o.TryGetProperty(@"felder", out JsonElement fs) && fs.ValueKind == JsonValueKind.Array)
                    foreach (JsonElement f in fs.EnumerateArray())
                        d.Fields.Add(new DocField
                        {
                            Name = S(f, @"name"), Value = S(f, @"wert"), Certainty = ParseCertainty(S(f, @"sicherheit")), Excerpt = S(f, @"fundstelle"),
                            Page = f.TryGetProperty(@"seite", out JsonElement pg) && pg.TryGetInt32(out int page) ? page : 0,
                        });
                return d;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
