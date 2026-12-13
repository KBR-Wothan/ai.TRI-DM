using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Aitri
{
    /// <summary>
    /// Die Ergebnisliste des Ordnervergleichs als Text (Strg+C, Tabulatoren, übersetzter Kopf) oder CSV (Strg+S, Konzept 5.5): Spalten Links ·
    /// Zustand · Rechts · Größe und Änderungszeit je Seite · Hinweis, Pfade relativ zur jeweiligen Seite, Kindzeilen (aufklappbare Ordner) unter
    /// ihrer Ordnerzeile. CSV mit „;“, Kopf fest (technisch, nicht übersetzt), Felder über <see cref="RunLog.Escape"/> (Formeln neutralisiert wie
    /// im Belegeingang). <see cref="ToCsv"/> liefert den Inhalt ohne BOM; gespeichert wird über <see cref="WriteCsv"/> als UTF-8 mit BOM (F41),
    /// damit Tabellenprogramme Umlaute richtig lesen.
    /// </summary>
    public static class CompareExport
    {
        /// <summary>Kopf der CSV-Datei (fest).</summary>
        public const string CsvHeader = @"Links;Zustand;Rechts;Größe links;Geändert links;Größe rechts;Geändert rechts;Hinweis";

        const string DateFormat = @"yyyy-MM-dd HH:mm:ss";

        /// <summary>Das Zustandssymbol (Konzept 5.5).</summary>
        public static string Symbol(CompareState s) => s switch
        {
            CompareState.Equal => @"=",
            CompareState.LeftNewer => @"◀",
            CompareState.RightNewer => @"▶",
            CompareState.Different => @"≠",
            CompareState.LeftOnly => @"←",
            CompareState.RightOnly => @"→",
            CompareState.Moved => @"⇄",
            CompareState.FolderMoved => @"⇉",
            CompareState.TypeMismatch => @"◇",
            CompareState.Unreadable => @"⚠",
            _ => @"?",
        };

        /// <summary>Der Zustand in Worten (übersetzt).</summary>
        public static string StateText(CompareState s) => s switch
        {
            CompareState.Equal => L.T("gleich"),
            CompareState.LeftNewer => L.T("links neuer"),
            CompareState.RightNewer => L.T("rechts neuer"),
            CompareState.Different => L.T("verschieden"),
            CompareState.LeftOnly => L.T("nur links"),
            CompareState.RightOnly => L.T("nur rechts"),
            CompareState.Moved => L.T("verschoben/umbenannt"),
            CompareState.FolderMoved => L.T("Ordner umbenannt/verschoben"),
            CompareState.TypeMismatch => L.T("Typ verschieden"),
            CompareState.Unreadable => L.T("nicht lesbar"),
            _ => s.ToString(),
        };

        /// <summary>Symbol und Zustand, wie die Ansicht ihn zeigt („◀ links neuer“).</summary>
        public static string StateLabel(CompareState s) => Symbol(s) + " " + StateText(s);

        /// <summary>
        /// Der Zustand in der Ausfuhr (Strg+C, CSV): erst die Worte, das Symbol dahinter („gleich (=)“, „links neuer (◀)“) – ein Tabellenprogramm
        /// läse „= gleich“ als Formel (#NAME?; Final-Review Minor 1).
        /// </summary>
        public static string ExportLabel(CompareState s) => StateText(s) + @" (" + Symbol(s) + @")";

        /// <summary>Vorgeschlagener Dateiname für Strg+S: „Vergleich-yyyyMMdd-HHmm.csv“ (Ortszeit).</summary>
        public static string ProposedFileName(DateTime local)
            => @"Vergleich-" + local.ToString(@"yyyyMMdd-HHmm", CultureInfo.InvariantCulture) + @".csv";

        /// <summary>
        /// Reine Textprüfung des Speicherorts (F16, darf bei jedem Tastendruck laufen, kein Dateisystem): null = gültig, sonst die Meldung.
        /// Verlangt einen vollständigen Pfad mit Dateinamen ohne unzulässige Zeichen; ob es die Datei schon gibt, prüft erst das Speichern.
        /// </summary>
        public static string? TargetWhyNot(string? text)
        {
            string t = (text ?? "").Trim();
            if (t.Length == 0) return L.T("Bitte einen Dateinamen angeben.");
            if (!Path.IsPathFullyQualified(t)) return L.T("Bitte den vollständigen Pfad angeben.");
            string name = FsPath.Name(t);
            if (name.Length == 0 || name.EndsWith('.') || t.EndsWith(FsPath.Separator) || t.EndsWith('/'))
                return L.T("Bitte einen Dateinamen angeben.");
            if (name.AsSpan().IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.AsSpan().IndexOfAny(@"<>:""|?*") >= 0)
                return L.T("Der Name enthält unzulässige Zeichen.");
            return null;
        }

        /// <summary>
        /// Als Text mit Tabulatoren (übersetzter Kopf, Zustand mit Symbol, <see cref="ExportLabel"/>) – zum Einfügen in eine Tabelle oder ein
        /// Dokument. Formeln neutralisiert wie in der CSV (ein Feld, das mit = + - @ anfinge, bekommt ein „'“ davor; Final-Review Minor 1).
        /// </summary>
        public static string ToText(IReadOnlyList<CompareRow> rows)
        {
            ArgumentNullException.ThrowIfNull(rows);
            var sb = new StringBuilder();
            sb.Append(string.Join('\t', L.T("Links"), L.T("Zustand"), L.T("Rechts"), L.T("Größe links"), L.T("Geändert links"),
                L.T("Größe rechts"), L.T("Geändert rechts"), L.T("Hinweis"))).Append(Environment.NewLine);
            foreach (CompareRow r in Flatten(rows))
            {
                string[] f = Fields(r, ExportLabel(r.State));
                for (int i = 0; i < f.Length; i++) f[i] = RunLog.Neutralize(Plain(f[i]));
                sb.Append(string.Join('\t', f)).Append(Environment.NewLine);
            }
            return sb.ToString();
        }

        /// <summary>Als CSV (ohne BOM; zum Speichern <see cref="WriteCsv"/>). Zeilenende CRLF (RFC 4180).</summary>
        public static string ToCsv(IReadOnlyList<CompareRow> rows)
        {
            ArgumentNullException.ThrowIfNull(rows);
            var sb = new StringBuilder();
            sb.Append(CsvHeader).Append("\r\n");
            foreach (CompareRow r in Flatten(rows))
            {
                // der Zustand beginnt nie mit einem Formelzeichen (ExportLabel); alle Felder gehen durch Escape
                string[] f = Fields(r, ExportLabel(r.State));
                for (int i = 0; i < f.Length; i++) f[i] = RunLog.Escape(f[i]);
                sb.Append(string.Join(';', f)).Append("\r\n");
            }
            return sb.ToString();
        }

        /// <summary>Schreibt <see cref="ToCsv"/> als UTF-8 mit BOM in <paramref name="target"/> (F41). Datei-Ein-/Ausgabe: nie auf dem UI-Thread.</summary>
        public static void WriteCsv(Stream target, IReadOnlyList<CompareRow> rows)
        {
            ArgumentNullException.ThrowIfNull(target);
            using var w = new StreamWriter(target, new UTF8Encoding(true), 64 * 1024, leaveOpen: true);
            w.Write(ToCsv(rows));
            w.Flush();
        }


        /// <summary>
        /// Speichert die CSV-Datei sicher (M3): erst in eine Teildatei (Name mit Punkt davor) im selben Ordner, bis auf den Datenträger geschrieben, dann per
        /// dauerhaftem Umbenennen an <paramref name="path"/>
        /// – mit <paramref name="replace"/> ersetzt das eine vorhandene Datei (nur nach Rückfrage), sonst scheitert es, wenn dort inzwischen etwas
        /// liegt. Scheitert das Schreiben, bleibt die alte Datei unverändert und die Teildatei wird entfernt. Datei-Ein-/Ausgabe: nie auf dem UI-Thread.
        /// </summary>
        public static void SaveCsv(IFileSystem fs, string path, IReadOnlyList<CompareRow> rows, bool replace)
        {
            ArgumentNullException.ThrowIfNull(fs);
            ArgumentNullException.ThrowIfNull(path);
            ArgumentNullException.ThrowIfNull(rows);
            string dir = FsPath.Parent(path) ?? throw new ArgumentException(path, nameof(path));
            string part = FsPath.Combine(dir, @"." + FsPath.Name(path) + @"." + Guid.NewGuid().ToString(@"N").Substring(0, 8) + @".aitri-part");
            try
            {
                using (Stream s = fs.Create(part, overwrite: false))
                {
                    WriteCsv(s, rows);
                    // Review M2: vollständig auf dem Datenträger, bevor die Teildatei die alte Datei ersetzt
                    if (s is FileStream file) file.Flush(flushToDisk: true);
                    else s.Flush();
                }
                fs.Rename(part, path, replace, durable: true);
            }
            catch
            {
                try { fs.DeleteFile(part); }
                catch (Exception e) when (JobErrors.Classify(e, part) != null) { }
                throw;
            }
        }
        /// <summary>Die Zeilen in Anzeigereihenfolge: jede Zeile, dann ihre Kindzeilen (rekursiv).</summary>
        public static IEnumerable<CompareRow> Flatten(IReadOnlyList<CompareRow> rows)
        {
            foreach (CompareRow r in rows)
            {
                yield return r;
                if (r.Children.Count > 0)
                    foreach (CompareRow c in Flatten(r.Children)) yield return c;
            }
        }

        static string[] Fields(CompareRow r, string state) =>
        [
            r.Left ?? "", state, r.Right ?? "",
            Size(r.LeftEntry), Date(r.LeftEntry), Size(r.RightEntry), Date(r.RightEntry), r.Note ?? "",
        ];

        static string Size(FileEntry? e) => e == null || e.IsDir ? "" : e.Size.ToString(CultureInfo.InvariantCulture);

        static string Date(FileEntry? e) => e == null || e.ModifiedUtc == default ? ""
            : e.ModifiedUtc.ToLocalTime().ToString(DateFormat, CultureInfo.InvariantCulture);

        /// <summary>Text: Tabulatoren und Zeilenumbrüche im Feld werden Leerzeichen (eine Zeile je Eintrag).</summary>
        static string Plain(string s) => s.AsSpan().IndexOfAny("\t\r\n") < 0 ? s : s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
    }
}
