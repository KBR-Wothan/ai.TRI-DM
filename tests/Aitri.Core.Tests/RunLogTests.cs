using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Protokoll eines Laufs: Jobs\&lt;Name&gt;\Protokolle\JJJJMMTT-hhmmss.csv, „;“-getrennt, UTF-8 mit BOM, Felder nach RFC 4180.</summary>
    public class RunLogTests : IDisposable
    {
        const string Header = "Zeit;Datei;Schritt;Ergebnis;Grund;Alter Name;Neuer Name;Ziel";
        readonly TempTree _t = new("aitri-runlog-");

        public void Dispose() => _t.Dispose();

        /// <summary>Liest CSV nach RFC 4180 (Trenner „;“, Felder in Anführungszeichen mit verdoppelten Anführungszeichen, Zeilenumbrüche darin).</summary>
        static List<List<string>> ParseCsv(string text)
        {
            var rows = new List<List<string>>();
            var row = new List<string>();
            var field = new StringBuilder();
            bool quoted = false, any = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted)
                {
                    if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else if (c == '"') quoted = false;
                    else field.Append(c);
                    continue;
                }
                any = true;
                if (c == '"') quoted = true;
                else if (c == ';') { row.Add(field.ToString()); field.Clear(); }
                else if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    row.Add(field.ToString());
                    field.Clear();
                    rows.Add(row);
                    row = [];
                    i++;
                    any = false;
                }
                else field.Append(c);
            }
            if (any) { row.Add(field.ToString()); rows.Add(row); }
            return rows;
        }

        [Fact]
        public void RunLog_Header_Bom_Escaping()
        {
            string jobDir = _t.P("Jobs/Belege");
            var start = new DateTime(2026, 12, 10, 14, 5, 9);
            string path;
            using (var log = new RunLog(jobDir, start))
            {
                path = log.Path;
                Assert.Equal(Path.Combine(jobDir, "Protokolle", "20261210-140509.csv"), path);
                log.Add("Scan 0001.pdf", "Prüfung", "Fehler", "kein PDF");
                log.Add("a;b \"c\".pdf", "Benennung", "Vorschlag", "Zeile 1\r\nZeile 2", "a;b \"c\".pdf", "Neu; \"x\"", @"Rechnungen\2026");
                log.Add("", "Lauf", "fertig", "");
            }

            byte[] bytes = File.ReadAllBytes(path);
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
            string text = new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3);
            Assert.StartsWith(Header + "\r\n", text);
            Assert.EndsWith("\r\n", text);
            Assert.Contains("\"a;b \"\"c\"\".pdf\"", text);   // RFC 4180: in Anführungszeichen, innere verdoppelt
            Assert.Contains(";Scan 0001.pdf;Prüfung;Fehler;kein PDF;;;\r\n", text);   // ohne Sonderzeichen: unverändert

            List<List<string>> rows = ParseCsv(text);
            Assert.Equal(4, rows.Count);
            Assert.All(rows, r => Assert.Equal(8, r.Count));
            Assert.Equal(Header.Split(';'), rows[0]);
            Assert.Equal(new[] { "Scan 0001.pdf", "Prüfung", "Fehler", "kein PDF", "", "", "" }, rows[1].Skip(1));
            Assert.Equal(new[] { "a;b \"c\".pdf", "Benennung", "Vorschlag", "Zeile 1\r\nZeile 2", "a;b \"c\".pdf", "Neu; \"x\"", @"Rechnungen\2026" }, rows[2].Skip(1));
            Assert.Equal(new[] { "", "Lauf", "fertig", "", "", "", "" }, rows[3].Skip(1));
            // Zeit je Zeile, ab dem Start des Laufs
            Assert.All(rows.Skip(1), r => Assert.StartsWith("2026-12-10 14:05:", r[0]));
        }

        /// <summary>
        /// Minor 14: Ein Feld, das mit = + - @ (oder Tabulator, Wagenrücklauf) beginnt, nähme ein Tabellenprogramm als Formel – Namen und Gründe
        /// können von der KI oder aus dem Dokument kommen. Mit einem ' davor bleibt es Text; alles andere bleibt unverändert.
        /// </summary>
        [Fact]
        public void RunLog_FormulaFields_PrefixedWithApostrophe()
        {
            string jobDir = _t.P("Jobs/Belege");
            string path;
            using (var log = new RunLog(jobDir, new DateTime(2026, 12, 10, 14, 5, 9)))
            {
                path = log.Path;
                log.Add("=HYPERLINK(\"http://x\")", "+SUMME(A1)", "-2+3", "@heute", "\tTab", "\rRücklauf", "normal - mit Strich");
            }

            List<List<string>> rows = ParseCsv(File.ReadAllText(path, Encoding.UTF8));
            Assert.Equal(new[] { "'=HYPERLINK(\"http://x\")", "'+SUMME(A1)", "'-2+3", "'@heute", "'\tTab", "'\rRücklauf", "normal - mit Strich" },
                rows[1].Skip(1));
            Assert.Equal("'=x", RunLog.Escape("=x"));
            Assert.Equal("\"'=a;b\"", RunLog.Escape("=a;b"));   // erst der Schutz, dann RFC 4180
            Assert.Equal("Scan.pdf", RunLog.Escape("Scan.pdf"));
        }

        [Fact]
        public void RunLog_SameSecond_NewFile_NeverOverwrites()
        {
            string jobDir = _t.P("Jobs/Belege");
            var start = new DateTime(2026, 12, 10, 14, 5, 9);
            using var first = new RunLog(jobDir, start);
            first.Add("a.pdf", "Prüfung", "ok", "");
            using var second = new RunLog(jobDir, start);   // z. B. ein abgewiesener zweiter Lauf in derselben Sekunde
            Assert.NotEqual(first.Path, second.Path);
            Assert.Equal(Path.Combine(jobDir, "Protokolle"), Path.GetDirectoryName(second.Path));
            second.Add("b.pdf", "Lauf", "belegt", "");
            first.Dispose();
            second.Dispose();
            Assert.Contains("a.pdf", File.ReadAllText(first.Path));
            Assert.DoesNotContain("b.pdf", File.ReadAllText(first.Path));
            Assert.Contains("b.pdf", File.ReadAllText(second.Path));
            Assert.Throws<ObjectDisposedException>(() => first.Add("c.pdf", "x", "y", "z"));
        }
    }
}
