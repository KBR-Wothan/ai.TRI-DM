using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Aitri.Resilienz
{
    /// <summary>Stand einer Sicherung: alle Dateien des Ziels zu einem Laufstempel (gzip-TSV).</summary>
    public sealed class StateIndex
    {
        const string Header = "#CSAM-STAND 1";

        public string Stamp;
        public Dictionary<string, IndexEntry> Files = new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase);

        internal static void CheckRel(string rel)
        {
            if (rel == null || rel.IndexOfAny(new[] { '\t', '\r', '\n' }) >= 0)
                throw new InvalidDataException(L.F("Pfad mit Tab oder Zeilenumbruch: {0}", rel));
        }

        /// <summary>Schreibt den Stand; der Stream des Aufrufers bleibt offen.</summary>
        public void Write(Stream s)
        {
            var enc = new UTF8Encoding(false);
            using (var gz = new GZipStream(s, CompressionLevel.Optimal, true))
            using (var w = new StreamWriter(gz, enc, 65536, true))
            {
                w.NewLine = "\n";
                CheckRel(Stamp);
                w.Write(Header + "\t" + Stamp + "\n");
                foreach (var e in Files.Values)
                {
                    CheckRel(e.Rel);
                    w.Write(e.Rel + "\t" + e.Size.ToString(CultureInfo.InvariantCulture) + "\t"
                        + e.WriteTime.ToString(CultureInfo.InvariantCulture) + "\t"
                        + (e.Hash ?? "") + "\t" + (e.Online ? "1" : "0") + "\n");
                }
            }
        }

        /// <summary>Liest einen Stand; der Stream des Aufrufers bleibt offen.</summary>
        public static StateIndex Read(Stream s)
        {
            using (var gz = new GZipStream(s, CompressionMode.Decompress, true))
            using (var r = new StreamReader(gz, new UTF8Encoding(false), false, 65536, true))
            {
                var first = r.ReadLine();
                if (first == null || !first.StartsWith(Header + "\t", StringComparison.Ordinal))
                    throw new InvalidDataException(L.T("Kein Stand der Sicherung (Kopfzeile fehlt)."));
                var idx = new StateIndex { Stamp = first.Substring(Header.Length + 1) };
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    if (line.Length == 0) continue;
                    var p = line.Split('\t');
                    if (p.Length != 5) throw new InvalidDataException(L.F("Ungültige Zeile im Stand: {0}", line));
                    long size, wt;
                    if (!long.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out size)
                        || !long.TryParse(p[2], NumberStyles.None, CultureInfo.InvariantCulture, out wt))
                        throw new InvalidDataException(L.F("Ungültige Zahl im Stand: {0}", line));
                    idx.Files[p[0]] = new IndexEntry { Rel = p[0], Size = size, WriteTime = wt, Hash = p[3], Online = p[4] == "1" };
                }
                return idx;
            }
        }
    }

    /// <summary>Eine Datei, die ein Lauf in einen Versionsordner verschoben hat.</summary>
    public sealed class MoveRecord
    {
        public string Stamp;      // Stempel des Laufs, der verschoben hat
        public string Rel;
        public long Size;
        public long WriteTime;
    }

    /// <summary>Verschiebe-Journal eines Laufs (TSV).</summary>
    public static class MoveJournal
    {
        const string Header = "#CSAM-VERSCHOBEN 1";

        /// <summary>Schreibt das Journal; der Stream des Aufrufers bleibt offen.</summary>
        public static void Write(Stream s, IEnumerable<MoveRecord> recs)
        {
            using (var w = new StreamWriter(s, new UTF8Encoding(false), 65536, true))
            {
                w.NewLine = "\n";
                w.Write(Header + "\n");
                foreach (var m in recs)
                {
                    StateIndex.CheckRel(m.Stamp);
                    StateIndex.CheckRel(m.Rel);
                    w.Write(m.Stamp + "\t" + m.Rel + "\t" + m.Size.ToString(CultureInfo.InvariantCulture) + "\t"
                        + m.WriteTime.ToString(CultureInfo.InvariantCulture) + "\n");
                }
            }
        }

        public static List<MoveRecord> Read(Stream s)
        {
            using (var r = new StreamReader(s, new UTF8Encoding(false), false, 65536, true))
            {
                var first = r.ReadLine();
                if (first == null || first != Header)
                    throw new InvalidDataException(L.T("Kein Verschiebe-Journal (Kopfzeile fehlt)."));
                var list = new List<MoveRecord>();
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    if (line.Length == 0) continue;
                    var p = line.Split('\t');
                    if (p.Length != 4) throw new InvalidDataException(L.F("Ungültige Zeile im Journal: {0}", line));
                    long size, wt;
                    if (!long.TryParse(p[2], NumberStyles.None, CultureInfo.InvariantCulture, out size)
                        || !long.TryParse(p[3], NumberStyles.None, CultureInfo.InvariantCulture, out wt))
                        throw new InvalidDataException(L.F("Ungültige Zahl im Journal: {0}", line));
                    list.Add(new MoveRecord { Stamp = p[0], Rel = p[1], Size = size, WriteTime = wt });
                }
                return list;
            }
        }
    }

    /// <summary>Zeitreise: wo liegt eine Datei des Stands heute im Ziel?</summary>
    public static class TimeTravel
    {
        /// <summary>null = nicht im Stand; sonst "aktuell/&lt;Rel&gt;" oder "versionen/&lt;Stempel&gt;/&lt;Rel&gt;".</summary>
        public static string Locate(StateIndex state, string rel, IEnumerable<MoveRecord> moves)
        {
            IndexEntry e;
            if (!state.Files.TryGetValue(rel, out e)) return null;
            MoveRecord best = null;
            foreach (var m in moves)
            {
                if (m.Size != e.Size || m.WriteTime != e.WriteTime) continue;
                if (!string.Equals(m.Rel, rel, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.CompareOrdinal(m.Stamp, state.Stamp) <= 0) continue;
                if (best == null || string.CompareOrdinal(m.Stamp, best.Stamp) < 0) best = m;
            }
            return best == null ? "aktuell/" + e.Rel : "versionen/" + best.Stamp + "/" + best.Rel;
        }
    }
}
