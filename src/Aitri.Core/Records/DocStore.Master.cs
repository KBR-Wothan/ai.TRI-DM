using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace Aitri
{
    /// <summary>
    /// Ein Zähler aus der Zählerliste (Stammdaten, Konzept Stufe C): Nummer (Schlüssel, ohne Leerzeichen verglichen), Mandant, Objekt
    /// (Gebäude/Einheit), Medium (Strom, Gas, Wasser …), Einheit, Versorger, Vertragskonto, Art (Haupt- oder Unterzähler), Notiz.
    /// </summary>
    public sealed record MeterInfo(string Number, string Client, string Object, string Medium, string Unit, string Supplier, string Account, string Kind, string Note);

    /// <summary>Eine Ablesung: Zähler, Tag, Stand; <see cref="Source"/> „liste“ (eingelesen) oder „beleg“ (aus einer Versorgerabrechnung).</summary>
    public sealed record MeterReading(string Meter, DateOnly Date, decimal Value, string Source, string? DocPath = null);

    /// <summary>Ein Eintrag der Fixkostenliste: wer, wofür, Objekt, Kostenstelle, Betrag je Zahlung (null = unbekannt), Rhythmus, Notiz.</summary>
    public sealed record FixedCost(string Client, string Who, string What, string Object, string CostCenter, decimal? Amount, string Rhythm, string Note);

    public sealed partial class DocStore
    {
        /// <summary>Zählernummern vergleichbar machen: ohne Leerzeichen, Punkte und Bindestriche, Großbuchstaben.</summary>
        public static string MeterKey(string number)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char ch in number ?? "")
                if (!char.IsWhiteSpace(ch) && ch is not ('.' or '-' or '/')) sb.Append(char.ToUpperInvariant(ch));
            return sb.ToString();
        }

        /// <summary>Die eingelesenen Zähler (ohne Datei: keine), nach Objekt und Nummer.</summary>
        public IReadOnlyList<MeterInfo> Meters()
        {
            if (!File.Exists(FilePath)) return [];
            return Run(write: Upgrade, c =>
            {
                var list = new List<MeterInfo>();
                using SqliteCommand q = Cmd(c, null, @"SELECT nummer, mandant, objekt, medium, einheit, versorger, vertragskonto, art, notiz FROM zaehler ORDER BY objekt, nummer;");
                using SqliteDataReader r = q.ExecuteReader();
                while (r.Read())
                    list.Add(new MeterInfo(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8)));
                return list;
            });
        }

        /// <summary>Die eingelesenen Ablesungen (ohne Datei: keine), nach Zähler und Tag.</summary>
        public IReadOnlyList<MeterReading> Readings()
        {
            if (!File.Exists(FilePath)) return [];
            return Run(write: Upgrade, c =>
            {
                var list = new List<MeterReading>();
                using SqliteCommand q = Cmd(c, null, @"SELECT zaehler, datum, stand, quelle FROM ablesung ORDER BY zaehler, datum;");
                using SqliteDataReader r = q.ExecuteReader();
                while (r.Read())
                    if (ParseDay(r, 1) is { } d && decimal.TryParse(r.GetString(2), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal v))
                        list.Add(new MeterReading(r.GetString(0), d, v, r.GetString(3)));
                return list;
            });
        }

        /// <summary>Die eingelesenen Fixkosten (ohne Datei: keine).</summary>
        public IReadOnlyList<FixedCost> FixedCosts()
        {
            if (!File.Exists(FilePath)) return [];
            return Run(write: Upgrade, c =>
            {
                var list = new List<FixedCost>();
                using SqliteCommand q = Cmd(c, null, @"SELECT mandant, wer, wofuer, objekt, kostenstelle, betrag, rhythmus, notiz FROM fixkosten ORDER BY objekt, wer, wofuer;");
                using SqliteDataReader r = q.ExecuteReader();
                while (r.Read())
                {
                    decimal? amount = !r.IsDBNull(5) && decimal.TryParse(r.GetString(5), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal a) ? a : null;
                    list.Add(new FixedCost(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), amount, r.GetString(6), r.GetString(7)));
                }
                return list;
            });
        }

        /// <summary>
        /// Zähler und Ablesungen übernehmen (Einlesen der Zählerliste): vorhandene Zähler gleicher Nummer werden ersetzt, Ablesungen gleichen
        /// Tags ebenso. Liefert (Zähler, Ablesungen).
        /// </summary>
        public (int Meters, int Readings) SaveMeters(IEnumerable<MeterInfo> meters, IEnumerable<MeterReading> readings)
        {
            ArgumentNullException.ThrowIfNull(meters);
            ArgumentNullException.ThrowIfNull(readings);
            string now = Stamp(_utcNow());
            return Run(write: true, c =>
            {
                using SqliteTransaction tx = c.BeginTransaction();
                int m = 0, n = 0;
                foreach (MeterInfo x in meters)
                {
                    if (MeterKey(x.Number).Length == 0) continue;
                    Exec(c, tx, @"INSERT INTO zaehler (nummer, mandant, objekt, medium, einheit, versorger, vertragskonto, art, notiz, geaendert_utc)
VALUES ($n, $m, $o, $me, $e, $v, $k, $a, $no, $now)
ON CONFLICT (nummer) DO UPDATE SET mandant = $m, objekt = $o, medium = $me, einheit = $e, versorger = $v, vertragskonto = $k, art = $a, notiz = $no, geaendert_utc = $now;",
                        (@"$n", MeterKey(x.Number)), (@"$m", Or(x.Client, DocTypes.DefaultClient)), (@"$o", x.Object.Trim()), (@"$me", x.Medium.Trim()),
                        (@"$e", x.Unit.Trim()), (@"$v", x.Supplier.Trim()), (@"$k", x.Account.Trim()), (@"$a", x.Kind.Trim()), (@"$no", x.Note.Trim()), (@"$now", now));
                    m++;
                }
                foreach (MeterReading x in readings)
                {
                    if (MeterKey(x.Meter).Length == 0) continue;
                    Exec(c, tx, @"INSERT INTO ablesung (zaehler, datum, stand, quelle) VALUES ($z, $d, $s, $q)
ON CONFLICT (zaehler, datum) DO UPDATE SET stand = $s, quelle = $q;",
                        (@"$z", MeterKey(x.Meter)), (@"$d", Day(x.Date)!), (@"$s", x.Value.ToString(CultureInfo.InvariantCulture)), (@"$q", Or(x.Source, @"liste")));
                    n++;
                }
                tx.Commit();
                return (m, n);
            });
        }

        /// <summary>Fixkosten übernehmen (Einlesen der Fixkostenliste): gleiche Kombination aus wer, wofür und Objekt wird ersetzt. Liefert die Zahl.</summary>
        public int SaveFixedCosts(IEnumerable<FixedCost> costs)
        {
            ArgumentNullException.ThrowIfNull(costs);
            string now = Stamp(_utcNow());
            return Run(write: true, c =>
            {
                using SqliteTransaction tx = c.BeginTransaction();
                int n = 0;
                foreach (FixedCost x in costs)
                {
                    if (x.Who.Trim().Length == 0) continue;
                    Exec(c, tx, @"INSERT INTO fixkosten (mandant, wer, wofuer, objekt, kostenstelle, betrag, rhythmus, notiz, geaendert_utc)
VALUES ($m, $w, $f, $o, $k, $b, $r, $no, $now)
ON CONFLICT (wer, wofuer, objekt) DO UPDATE SET mandant = $m, kostenstelle = $k, betrag = $b, rhythmus = $r, notiz = $no, geaendert_utc = $now;",
                        (@"$m", Or(x.Client, DocTypes.DefaultClient)), (@"$w", x.Who.Trim()), (@"$f", x.What.Trim()), (@"$o", x.Object.Trim()), (@"$k", x.CostCenter.Trim()),
                        (@"$b", (object?)x.Amount?.ToString(CultureInfo.InvariantCulture) ?? DBNull.Value), (@"$r", x.Rhythm.Trim()), (@"$no", x.Note.Trim()), (@"$now", now));
                    n++;
                }
                tx.Commit();
                return n;
            });
        }

        static string Or(string? s, string fallback) => string.IsNullOrWhiteSpace(s) ? fallback : s.Trim();
    }
}
