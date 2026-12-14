using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;

namespace Aitri
{
    /// <summary>
    /// Tabellen lesen und schreiben für die Übersichten (Stufe C): Export als CSV für Excel (Semikolon, UTF-8 mit BOM, Zahlen wie angezeigt),
    /// Einlesen von .xlsx (erstes Arbeitsblatt, ohne fremde Bibliothek) und .csv (Trennzeichen und Kodierung erkannt). Zeilen als Liste von
    /// Zellen; leere Zeilen fallen weg.
    /// </summary>
    public static class TableFiles
    {
        /// <summary>Die Übersicht als CSV-Text (ohne BOM; beim Schreiben <see cref="CsvEncoding"/> benutzen). Hinweise kommen nicht mit.</summary>
        public static string Csv(ReportTable table)
        {
            ArgumentNullException.ThrowIfNull(table);
            var sb = new StringBuilder();
            sb.Append(string.Join(';', table.Columns.Select(c => Quote(c.Name)))).Append("\r\n");
            foreach (ReportRow r in table.Rows) sb.Append(string.Join(';', r.Cells.Select(Quote))).Append("\r\n");
            return sb.ToString();
        }

        /// <summary>UTF-8 mit BOM: so erkennt Excel die Umlaute.</summary>
        public static Encoding CsvEncoding { get; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

        static string Quote(string s) => s.IndexOfAny([';', '"', '\r', '\n']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

        /// <summary>Liest .xlsx oder .csv/.txt; andere Endungen (auch .xls): <see cref="InvalidDataException"/> mit Hinweis.</summary>
        public static List<string[]> Read(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            return ext switch
            {
                @".xlsx" or @".xlsm" => ReadXlsx(File.ReadAllBytes(path)),
                @".csv" or @".txt" => ReadCsv(File.ReadAllBytes(path)),
                _ => throw new InvalidDataException(L.T("Nur .xlsx und .csv lassen sich einlesen – ältere .xls bitte in Excel als .xlsx speichern.")),
            };
        }

        /// <summary>CSV: Kodierung (BOM, UTF-8, sonst Windows-1252) und Trennzeichen (; , oder Tab, das häufigste in der ersten Zeile) erkannt.</summary>
        public static List<string[]> ReadCsv(byte[] bytes)
        {
            Encoding enc = EncodingDetector.Detect(bytes.AsSpan(0, Math.Min(bytes.Length, 65536)));
            string text = enc.GetString(bytes).TrimStart('\uFEFF');
            string first = text.Split('\n')[0];
            char sep = new[] { ';', ',', '\t' }.OrderByDescending(c => first.Count(x => x == c)).First();
            var rows = new List<string[]>();
            var row = new List<string>();
            var cell = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (quoted)
                {
                    if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                    else if (ch == '"') quoted = false;
                    else cell.Append(ch);
                }
                else if (ch == '"' && cell.Length == 0) quoted = true;
                else if (ch == sep) { row.Add(cell.ToString()); cell.Clear(); }
                else if (ch == '\n' || ch == '\r')
                {
                    if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    row.Add(cell.ToString());
                    cell.Clear();
                    Add(rows, row);
                    row = [];
                }
                else cell.Append(ch);
            }
            if (cell.Length > 0 || row.Count > 0)
            {
                row.Add(cell.ToString());
                Add(rows, row);
            }
            return rows;
        }

        static void Add(List<string[]> rows, List<string> row)
        {
            if (row.Any(c => c.Trim().Length > 0)) rows.Add(row.Select(c => c.Trim()).ToArray());
        }

        /// <summary>
        /// .xlsx (Office Open XML): das erste Arbeitsblatt der Arbeitsmappe; gemeinsame und eingebettete Texte, Zahlen in invarianter
        /// Schreibweise (Datumszellen kommen als Excel-Seriennummer, siehe <see cref="ParseDate"/>), Wahrheitswerte als „1“/„0“.
        /// </summary>
        public static List<string[]> ReadXlsx(byte[] bytes)
        {
            using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            var shared = new List<string>();
            if (zip.GetEntry(@"xl/sharedStrings.xml") is { } ss)
            {
                var doc = Load(ss);
                foreach (XmlElement si in doc.GetElementsByTagName(@"si", Main))
                    shared.Add(string.Concat(si.GetElementsByTagName(@"t", Main).Cast<XmlElement>().Select(t => t.InnerText)));
            }
            string sheet = FirstSheet(zip);
            ZipArchiveEntry entry = zip.GetEntry(sheet) ?? throw new InvalidDataException(L.T("Die Arbeitsmappe hat kein lesbares Arbeitsblatt."));
            var rows = new List<string[]>();
            foreach (XmlElement r in Load(entry).GetElementsByTagName(@"row", Main))
            {
                var cells = new SortedDictionary<int, string>();
                int next = 0;
                foreach (XmlElement c in r.GetElementsByTagName(@"c", Main))
                {
                    int col = c.GetAttribute(@"r") is { Length: > 0 } a ? Column(a) : next;
                    next = col + 1;
                    string type = c.GetAttribute(@"t");
                    string v = c.GetElementsByTagName(@"v", Main).Cast<XmlElement>().FirstOrDefault()?.InnerText ?? "";
                    string value = type switch
                    {
                        @"s" => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int i) && i < shared.Count ? shared[i] : "",
                        @"inlineStr" => string.Concat(c.GetElementsByTagName(@"t", Main).Cast<XmlElement>().Select(t => t.InnerText)),
                        _ => v,
                    };
                    cells[col] = value;
                }
                if (cells.Count == 0) continue;
                var row = new string[cells.Keys.Max() + 1];
                for (int i = 0; i < row.Length; i++) row[i] = cells.TryGetValue(i, out string? s) ? s.Trim() : "";
                if (row.Any(x => x.Length > 0)) rows.Add(row);
            }
            return rows;
        }

        const string Main = @"http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string Rel = @"http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string PkgRel = @"http://schemas.openxmlformats.org/package/2006/relationships";

        static XmlDocument Load(ZipArchiveEntry e)
        {
            using Stream s = e.Open();
            var doc = new XmlDocument { XmlResolver = null };
            using var reader = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            doc.Load(reader);
            return doc;
        }

        /// <summary>Pfad des ersten Arbeitsblatts laut workbook.xml und seinen Beziehungen; sonst sheet1.xml.</summary>
        static string FirstSheet(ZipArchive zip)
        {
            const string fallback = @"xl/worksheets/sheet1.xml";
            if (zip.GetEntry(@"xl/workbook.xml") is not { } wb || zip.GetEntry(@"xl/_rels/workbook.xml.rels") is not { } rels) return fallback;
            XmlElement? first = Load(wb).GetElementsByTagName(@"sheet", Main).Cast<XmlElement>().FirstOrDefault();
            string id = first?.GetAttribute(@"id", Rel) ?? "";
            XmlElement? rel = Load(rels).GetElementsByTagName(@"Relationship", PkgRel).Cast<XmlElement>().FirstOrDefault(x => x.GetAttribute(@"Id") == id);
            string? target = rel?.GetAttribute(@"Target");
            if (string.IsNullOrEmpty(target)) return fallback;
            return target.StartsWith('/') ? target.TrimStart('/') : @"xl/" + target;
        }

        /// <summary>Spaltennummer (ab 0) aus einer Zellreferenz wie „AB12“.</summary>
        public static int Column(string reference)
        {
            int n = 0;
            foreach (char ch in reference)
            {
                if (ch is < 'A' or > 'Z') break;
                n = n * 26 + (ch - 'A' + 1);
            }
            return Math.Max(0, n - 1);
        }

        /// <summary>Datum aus einer Zelle: „TT.MM.JJJJ“, „TT.MM.JJ“, „JJJJ-MM-TT“ oder Excel-Seriennummer (1–2958465); sonst null.</summary>
        public static DateOnly? ParseDate(string? s)
        {
            string t = (s ?? "").Trim();
            if (t.Length == 0) return null;
            if (DateOnly.TryParseExact(t, [@"d.M.yyyy", @"d.M.yy", @"yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly d)) return d;
            if (DateTime.TryParseExact(t, [@"d.M.yyyy H:mm", @"d.M.yyyy H:mm:ss", @"yyyy-MM-ddTHH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dt))
                return DateOnly.FromDateTime(dt);
            if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double serial) && serial >= 1 && serial < 2958466 && t.IndexOf('.') is < 0 or > 4)
                return DateOnly.FromDateTime(DateTime.FromOADate(Math.Floor(serial)));
            return null;
        }

        /// <summary>
        /// Zahl aus einer Zelle: invariant („1234.5“ aus .xlsx) oder deutsch („1.234,50 €“, „-12,3“); Währungszeichen und Einheiten am Ende
        /// fallen weg. Sonst null.
        /// </summary>
        public static decimal? ParseNumber(string? s)
        {
            string t = new string((s ?? "").Where(ch => char.IsDigit(ch) || ch is '.' or ',' or '-' or '+').ToArray());
            if (t.Length == 0 || !t.Any(char.IsDigit)) return null;
            bool comma = t.Contains(','), dot = t.Contains('.');
            string norm = comma && dot ? (t.LastIndexOf(',') > t.LastIndexOf('.') ? t.Replace(".", "").Replace(',', '.') : t.Replace(",", ""))
                : comma ? t.Replace(',', '.')
                : dot && t.Count(c => c == '.') > 1 ? t.Replace(".", "")
                : dot && t.Length - t.IndexOf('.') == 4 && !(s ?? "").Contains('E', StringComparison.OrdinalIgnoreCase) && Grouped(s) ? t.Replace(".", "")
                : t;
            return decimal.TryParse(norm, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal v) ? v : null;
        }

        /// <summary>„1.234 €“ (Punkt als Tausendertrenner, deutsch geschrieben, mit Zeichen außer Ziffern) – nicht „1.234“ aus einer .xlsx-Zahl.</summary>
        static bool Grouped(string? s) => (s ?? "").Any(ch => !char.IsDigit(ch) && ch is not ('.' or '-' or '+'));
    }
}
