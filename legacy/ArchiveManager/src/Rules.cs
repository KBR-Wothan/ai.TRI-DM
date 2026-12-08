using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ToxArchiv
{
    public static class C
    {
        public const string Junk = "Datenmüll";
        public const string Name = "Namensproblem";
        public const string Struct = "Struktur";
        public const string Access = "Zugriff";
        public const string Hint = "Hinweis";
        public const string Content = "Dateiinhalt";
        public const string Dup = "Duplikat";
        public const string Ref = "Verweis";
        public const string Sum = "Prüfsumme";
        public const string ResOk = "Ergebnis: OK";
        public const string ResErr = "Ergebnis: Fehler";
        public const string ResSkip = "Ergebnis: Übersprungen";
    }

    public static class P
    {
        public const string LongPath = "Überlanger Pfad";
        public const string LongName = "Überlanger Dateiname";
        public const string Big = "Übergroße Datei";
        public const string Many = "Überkomplexer Ordner";
        public const string Zero = "Leere Datei (0 Byte)";
        public const string Dup = "Doppelter Name";
        public const string EmptyDir = "Leerer Ordner";
        public const string Deep = "Zu tief verschachtelt";
        public const string Online = "Cloud-Platzhalter";
        // Inhaltsprüfung
        public const string Protected = "Kennwortgeschützt oder verschlüsselt";
        public const string PdfLocked = "PDF mit Kennwort- oder Rechteschutz";
        public const string Damaged = "Beschädigt";
        public const string WrongType = "Inhalt passt nicht zur Endung";
        public const string Zeros = "Inhalt besteht nur aus Nullbytes";
        public const string Unreadable = "Nicht lesbar";
        public const string NotChecked = "Nicht geprüft (nur online)";
        // Duplikate
        public const string Same = "Inhaltlich gleiche Datei";
        // Verweise
        public const string RefBroken = "Verweis ins Leere";
        public const string RefInside = "Verweis auf Datei im Ordner";
        public const string RefOutside = "Verweis außerhalb des Ordners";
        public const string RefOld = "Altes Format – Verweise nicht prüfbar";
        public const string RefLocked = "Dokument nicht prüfbar";
        // Prüfsummenliste
        public const string SumMissing = "Fehlt";
        public const string SumChanged = "Inhalt abweichend";
        public const string SumExtra = "Nicht in der Prüfsummenliste";
    }

    public static class Rules
    {
        static readonly HashSet<string> Reserved = MakeReserved();
        static readonly HashSet<string> ExcludedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "@eaDir", "#recycle", "#snapshot", ".@__thumb", "@Recycle", "@Recently-Snapshot", ".snapshot", ".snapshots",
            "$RECYCLE.BIN", "System Volume Information", ".Trash-1000", "lost+found"
        };
        static readonly HashSet<string> MacDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".AppleDouble", ".Spotlight-V100", ".Trashes", ".fseventsd", ".TemporaryItems", ".DocumentRevisions-V100"
        };
        public const string QuarantinePrefix = "_Quarantaene-";

        static HashSet<string> MakeReserved()
        {
            var h = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CON", "PRN", "AUX", "NUL" };
            for (int i = 0; i <= 9; i++) { h.Add("COM" + i); h.Add("LPT" + i); }
            return h;
        }

        public static bool IsExcludedDir(string name)
        {
            return ExcludedDirs.Contains(name) || name.StartsWith(QuarantinePrefix, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsReserved(string name)
        {
            int i = name.IndexOf('.');
            string b = (i < 0 ? name : name.Substring(0, i)).TrimEnd(' ');
            return Reserved.Contains(b);
        }

        public static string Key(string name)
        {
            string n = name;
            try { n = name.Normalize(NormalizationForm.FormC); } catch (ArgumentException) { }
            return n.ToUpperInvariant();
        }

        public static string Nfc(string name)
        {
            try { return name.Normalize(NormalizationForm.FormC); } catch (ArgumentException) { return name; }
        }

        public static void SplitExt(string name, bool isDir, out string stem, out string ext)
        {
            stem = name; ext = "";
            if (isDir) return;
            int i = name.LastIndexOf('.');
            if (i <= 0 || i == name.Length - 1) return;
            string e = name.Substring(i);
            if (e.Length > 11 || e.IndexOf(' ') >= 0) return;
            stem = name.Substring(0, i);
            ext = e;
        }

        public static string TypeOf(string name, bool isDir)
        {
            if (isDir) return "(Ordner)";
            string s, e;
            SplitExt(name, false, out s, out e);
            return e.Length == 0 ? "(ohne)" : e.ToLowerInvariant();
        }

        // ---------- Datenmüll ----------
        public static string JunkReason(string name, bool isDir)
        {
            if (name.StartsWith("_vti_", StringComparison.OrdinalIgnoreCase)) return "_vti_ (FrontPage-/SharePoint-Rest)";
            if (isDir)
            {
                if (MacDirs.Contains(name)) return "Mac-Systemordner";
                return null;
            }
            if (name.StartsWith("~$")) return "Sperrdatei (~$)";
            string lower = name.ToLowerInvariant();
            if (lower == ".ds_store") return ".DS_Store";
            if (lower == "desktop.ini") return "desktop.ini";
            if (lower == "thumbs.db" || lower == "ehthumbs.db") return "Thumbs.db";
            if (lower == ".lock" || lower.EndsWith(".lock")) return "Sperrdatei (.lock)";
            if (lower.EndsWith(".temp") || lower.EndsWith(".tmp")) return "Temporäre Datei (.temp/.tmp)";
            if (lower.EndsWith(".part") || lower.EndsWith(".crdownload")) return "Unvollständiger Download";
            if (name.StartsWith("._")) return "Mac-Begleitdatei (._)";
            if (name == "Icon\r" || name == "Icon") return "Mac-Ordnersymbol (Icon)";
            return null;
        }

        // ---------- Namensprobleme ----------
        const string Illegal = "\"*:<>?/\\|";

        static char MapPua(char c)
        {
            switch ((int)c)
            {
                case 0xF020: return '"';
                case 0xF021: return '*';
                case 0xF022: return ':';
                case 0xF023: return '<';
                case 0xF024: return '>';
                case 0xF025: return '?';
                case 0xF026: return '\\';
                case 0xF027: return '|';
                case 0xF028: return ' ';
                case 0xF029: return '.';
            }
            int a = c - 0xF000;
            if (a < 0x20) return '\0';
            if (a <= 0x7E) return (char)a;
            return '_';
        }

        static string Show(char c)
        {
            if (c == '\0') return L.T("Steuerzeichen");
            if (c == ' ') return L.T("Leerzeichen");
            return c.ToString();
        }

        public static void NameProblems(string name, bool isDir, List<KeyValuePair<string, string>> res)
        {
            var bad = new List<string>();
            var pua = new List<string>();
            bool ctrl = false;
            foreach (char c in name)
            {
                if (c >= 0xF000 && c <= 0xF0FF)
                {
                    string s = "U+" + ((int)c).ToString("X4") + " = " + Show(MapPua(c));
                    if (!pua.Contains(s)) pua.Add(s);
                }
                else if (c < 0x20 || c == 0x7F) ctrl = true;
                else if (Illegal.IndexOf(c) >= 0)
                {
                    if (!bad.Contains(c.ToString())) bad.Add(c.ToString());
                }
            }
            if (ctrl) bad.Add(L.T("Steuerzeichen"));
            if (bad.Count > 0) res.Add(new KeyValuePair<string, string>("Unzulässige Zeichen", L.F("Enthält: {0}", string.Join(" ", bad))));
            if (pua.Count > 0) res.Add(new KeyValuePair<string, string>("Verstecktes Mac-Ersatzzeichen", L.F("Enthält: {0}", string.Join(", ", pua))));
            if (name.EndsWith(" ")) res.Add(new KeyValuePair<string, string>("Endet mit Leerzeichen/Punkt", "Endet mit Leerzeichen"));
            else if (name.EndsWith(".")) res.Add(new KeyValuePair<string, string>("Endet mit Leerzeichen/Punkt", "Endet mit Punkt"));
            if (name.StartsWith(" ")) res.Add(new KeyValuePair<string, string>("Beginnt mit Leerzeichen", ""));
            if (IsReserved(name)) res.Add(new KeyValuePair<string, string>("Reservierter Name", "Von Windows reserviert"));
            if (name.IndexOf("_vti_", StringComparison.OrdinalIgnoreCase) >= 0)
                res.Add(new KeyValuePair<string, string>("Von OneDrive blockierter Name", "Enthält _vti_"));
            else if (isDir && name.StartsWith("~$"))
                res.Add(new KeyValuePair<string, string>("Von OneDrive blockierter Name", "Ordnername beginnt mit ~$"));
            bool nfc = true;
            try { nfc = name.IsNormalized(NormalizationForm.FormC); } catch (ArgumentException) { }
            if (!nfc) res.Add(new KeyValuePair<string, string>("Umlaut-Kodierung (Mac/NFD)", "Umlaute/Akzente sind zerlegt gespeichert"));
        }

        public static bool IsValidName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            var l = new List<KeyValuePair<string, string>>();
            NameProblems(name, false, l);
            return l.Count == 0 && name != "." && name != "..";
        }

        public static string RepairName(string name, bool isDir)
        {
            var sb = new StringBuilder();
            foreach (char c0 in name)
            {
                char c = c0;
                if (c >= 0xF000 && c <= 0xF0FF) { c = MapPua(c); if (c == '\0') continue; }
                if (c < 0x20 || c == 0x7F) continue;
                switch (c)
                {
                    case ':': case '|': case '/': case '\\': sb.Append('-'); break;
                    case '"': sb.Append('\''); break;
                    case '*': case '?': sb.Append('_'); break;
                    case '<': sb.Append('('); break;
                    case '>': sb.Append(')'); break;
                    default: sb.Append(c); break;
                }
            }
            string s = Nfc(sb.ToString());
            s = s.TrimStart(' ').TrimEnd(' ', '.');
            if (isDir && s.StartsWith("~$")) s = s.Substring(2);
            s = Regex.Replace(s, "_vti_", "-vti-", RegexOptions.IgnoreCase);
            if (s.Length == 0) s = "unbenannt";
            if (IsReserved(s))
            {
                int i = s.IndexOf('.');
                s = i < 0 ? s + "_" : s.Substring(0, i).TrimEnd(' ') + "_" + s.Substring(i);
            }
            return s;
        }

        // ---------- Kürzen ----------
        static readonly string[] Fillers = { "der", "die", "das", "den", "dem", "des", "und", "für", "von", "vom", "zur", "zum", "mit", "bei", "the", "of", "and", "for" };

        static string W(string word)
        {
            return @"(?<![\p{L}\p{N}])" + Regex.Escape(word) + @"(?![\p{L}\p{N}])";
        }

        static string Collapse(string s)
        {
            s = Regex.Replace(s, @"\s+", " ");
            s = Regex.Replace(s, @"\(\s*\)|\[\s*\]", "");
            s = Regex.Replace(s, @"([_\-\.,])(\s*\1)+", "$1");
            s = Regex.Replace(s, @"\s+([_\.,])", "$1");
            s = Regex.Replace(s, @"\s+", " ");
            return s.Trim(' ', '_', '-', '.', ',');
        }

        static string Dates(string s)
        {
            s = Regex.Replace(s, @"(?<!\d)(\d{1,2})\.(\d{1,2})\.((?:19|20)\d{2})(?!\d)", delegate (Match m)
            {
                int d = int.Parse(m.Groups[1].Value), mo = int.Parse(m.Groups[2].Value);
                if (d < 1 || d > 31 || mo < 1 || mo > 12) return m.Value;
                return m.Groups[3].Value.Substring(2) + mo.ToString("00") + d.ToString("00");
            });
            s = Regex.Replace(s, @"(?<!\d)((?:19|20)\d{2})-(\d{2})-(\d{2})(?!\d)", delegate (Match m)
            {
                int mo = int.Parse(m.Groups[2].Value), d = int.Parse(m.Groups[3].Value);
                if (d < 1 || d > 31 || mo < 1 || mo > 12) return m.Value;
                return m.Groups[1].Value.Substring(2) + m.Groups[2].Value + m.Groups[3].Value;
            });
            return s;
        }

        static string Truncate(string s, int max)
        {
            if (s.Length <= max) return s;
            string t = s.Substring(0, max);
            if (char.IsHighSurrogate(t[t.Length - 1])) t = t.Substring(0, t.Length - 1);
            int cut = t.LastIndexOfAny(new[] { ' ', '_', '-', '.' });
            if (cut >= max * 2 / 3) t = t.Substring(0, cut);
            t = t.TrimEnd(' ', '_', '-', '.', ',');
            return t.Length == 0 ? s.Substring(0, max) : t;
        }

        /// <summary>Kürzt einen Namen (ohne Endung) stufenweise, bis er höchstens max Zeichen lang ist.</summary>
        public static string Shorten(string stem, int max, string parent, List<KeyValuePair<string, string>> abbr)
        {
            return Shorten(stem, max, parent, abbr, true);
        }

        /// <param name="hard">false = nur sinnerhaltende Schritte (Abkürzungen, Datum, Füllwörter), nicht abschneiden</param>
        public static string Shorten(string stem, int max, string parent, List<KeyValuePair<string, string>> abbr, bool hard)
        {
            return Shorten(stem, max, parent, abbr, hard, null);
        }

        /// <summary>Protokoll des Kürzens: welche Regeln gegriffen haben (übersetzt) und ob am Ende abgeschnitten wurde.</summary>
        public sealed class ShortenLog
        {
            public readonly List<string> Steps = new List<string>();
            public bool Cut;
            internal void Add(string step) { if (!Steps.Contains(step)) Steps.Add(step); }
        }

        /// <param name="ai">Optional: KI-Vorschläge – gefragt nur, wenn die Regeln den Namen sonst abschneiden müssten.</param>
        public static string Shorten(string stem, int max, string parent, List<KeyValuePair<string, string>> abbr, bool hard, AiNames ai)
        {
            return Shorten(stem, max, parent, abbr, hard, ai, null);
        }

        /// <param name="log">Optional: hält fest, welche Schritte gegriffen haben (für die Spalte „Herkunft“).</param>
        public static string Shorten(string stem, int max, string parent, List<KeyValuePair<string, string>> abbr, bool hard, AiNames ai, ShortenLog log)
        {
            var lg = new ShortenLog();
            string r = ShortenCore(stem, max, parent, abbr, hard, ai, lg);
            if (log != null)
            {
                foreach (string s in lg.Steps) log.Add(s);
                if (lg.Cut) log.Cut = true;
            }
            return r;
        }

        static string ShortenCore(string stem, int max, string parent, List<KeyValuePair<string, string>> abbr, bool hard, AiNames ai, ShortenLog log)
        {
            if (max < 1) max = 1;
            string s = Collapse(stem);
            if (s.Length == 0) s = stem;
            if (s.Length < stem.Length) log.Add(L.T("Doppelte Leer- und Satzzeichen entfernt"));
            if (s.Length <= max) return s;
            string start = s;

            string t = Collapse(Dates(s));
            if (t != s) log.Add(L.T("Datum verkürzt (z. B. 21.02.2024 → 240221)"));
            s = t;
            if (s.Length <= max) return s;

            t = Regex.Replace(s, @"^(Kopie von|Copy of)\s+|\s*-\s*(Kopie|Copy)(\s*\(\d+\))?", "", RegexOptions.IgnoreCase);
            t = Collapse(t);
            if (t.Length >= 3 && t != s) { s = t; log.Add(L.T("„Kopie“ entfernt")); }
            if (s.Length <= max) return s;

            if (abbr != null)
            {
                foreach (var kv in abbr)
                {
                    t = Regex.Replace(s, W(kv.Key), kv.Value.Replace("$", "$$"), RegexOptions.IgnoreCase);
                    if (t != s) log.Add(L.F("Abkürzung: {0} → {1}", kv.Key, kv.Value));
                    s = t;
                    if (s.Length <= max) return Collapse(s);
                }
                s = Collapse(s);
            }

            if (!string.IsNullOrEmpty(parent))
            {
                foreach (string tok in Regex.Split(parent, @"[^\p{L}\p{N}]+").Where(x => x.Length >= 4).Distinct())
                {
                    if (s.Length <= max) break;
                    t = Collapse(Regex.Replace(s, W(tok), "", RegexOptions.IgnoreCase));
                    if (t.Length >= 6 && t != s) { s = t; log.Add(L.F("Wort aus dem Ordnernamen weggelassen: {0}", tok)); }
                }
                if (s.Length <= max) return s;
            }

            foreach (string f in Fillers)
            {
                t = Collapse(Regex.Replace(s, W(f), "", RegexOptions.IgnoreCase));
                if (t.Length >= 6 && t != s) { s = t; log.Add(L.F("Füllwort weggelassen: {0}", f)); }
                if (s.Length <= max) return s;
            }

            if (s.Length == 0) s = start;
            if (hard && s.Length > max && ai != null)
            {
                string a = ai.Get(stem, max, parent);
                // die KI bekommt den ursprünglichen Namen – die Regelschritte oben gelten für ihren Vorschlag nicht
                if (a != null) { log.Steps.Clear(); return a; }
            }
            if (hard && s.Length > max) { log.Cut = true; return Truncate(s, max); }
            return s;
        }

        // ---------- Abkürzungstabelle ----------
        const string DefaultAbbr =
@"# Abkürzungstabelle für das intelligente Kürzen.
# Format: Langform=Kurzform   (eine Zeile pro Eintrag, Groß-/Kleinschreibung egal)
Auftragsbestätigung=AB
Zusammenfassung=Zsfg
Geschäftsführung=GF
Jahresabschluss=JA
Dokumentation=Doku
Korrespondenz=Korr
Informationen=Infos
Vereinbarung=Vereinb
Lieferschein=LS
Präsentation=Präs
Besprechung=Bespr
Information=Info
Kalkulation=Kalk
Mitarbeiter=MA
Bestellung=Best
Unterlagen=Unterl
Protokoll=Prot
Abteilung=Abt
Übersicht=Übers
Rechnung=Rg
Dokument=Dok
Angebot=Ang
Vertrag=Vtr
Entwurf=Entw
Projekt=Proj
Bericht=Ber
Anlage=Anl
Version=V
Presentation=Pres
Management=Mgmt
Agreement=Agmt
Document=Doc
Meeting=Mtg
Invoice=Inv
Report=Rpt
";

        public static List<KeyValuePair<string, string>> LoadAbbr(string exeDir)
        {
            string text = DefaultAbbr;
            try
            {
                string f = Path.Combine(exeDir, "abkuerzungen.txt");
                if (File.Exists(f)) text = File.ReadAllText(f, Encoding.UTF8);
                else File.WriteAllText(f, DefaultAbbr, new UTF8Encoding(true));
            }
            catch (Exception) { }
            var list = new List<KeyValuePair<string, string>>();
            foreach (string line0 in text.Split('\n'))
            {
                string line = line0.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int i = line.IndexOf('=');
                if (i <= 0) continue;
                string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                if (k.Length > 0 && v.Length < k.Length) list.Add(new KeyValuePair<string, string>(k, v));
            }
            return list.OrderByDescending(x => x.Key.Length).ToList();
        }
    }
}
