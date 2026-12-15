using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace Aitri.Resilienz
{
    public class Rec
    {
        public string Cat = "", Problem = "", Dir = "", Name = "", Detail = "", Action = "", NewPath = "", Status = "";
        public bool IsDir;
        public long Size;
        /// <summary>
        /// Änderungszeit (FILETIME, UTC), wie sie beim Befund galt; 0 = nicht festgehalten. Gesetzt für KI-Hinweise (Stand 6):
        /// <see cref="Engine.ExecDelete"/> überspringt sie, wenn die Datei sich seither geändert hat.
        /// </summary>
        public long WriteTime;
        string typ;
        public string FullPath { get { return Native.Join(Dir, Name); } }
        public string Typ { get { if (typ == null) typ = Rules.TypeOf(Name, IsDir); return typ; } }
    }

    /// <summary>Woher ein neuer Name stammt (Spalte „Herkunft“ im Vorschlagsfenster).</summary>
    public enum Origin { None, Rules, Cut, Ai, Manual }

    public class RenameProposal
    {
        public string Dir, OldName, NewName, Reason;
        public bool IsDir, Checked = true, Manual;
        public long Size;
        /// <summary>Zusatzdaten (z. B. der Verweis, zu dem der Vorschlag gehört).</summary>
        public object Tag;
        public Origin Origin;
        /// <summary>Was die Regeln dabei getan haben (übersetzt), z. B. „Abkürzung: Zusammenfassung → Zsfg“.</summary>
        public readonly List<string> Steps = new List<string>();
        /// <summary>Begründung der KI, wenn ihr Vorschlag verwendet wurde.</summary>
        public string AiNote;
        /// <summary>Ursprünglicher Vorschlag und seine Herkunft, sobald der Name von Hand geändert wurde.</summary>
        public string Suggested;
        public Origin SuggestedOrigin;

        public static string OriginText(Origin o)
        {
            switch (o)
            {
                case Origin.Ai: return L.T("KI");
                case Origin.Rules: return L.T("Regeln");
                case Origin.Cut: return L.T("Abgeschnitten");
                case Origin.Manual: return L.T("Von Hand");
                default: return "";
            }
        }

        public string OriginText() { return OriginText(Origin); }

        /// <summary>Einzelheiten zur Herkunft für Tooltip und Ergebnisdatei.</summary>
        public string OriginDetail()
        {
            string main;
            switch (Origin)
            {
                case Origin.Ai: main = AiNames.Tag(AiNote) + " " + L.T("– bitte besonders genau prüfen."); break;
                case Origin.Rules: main = L.T("Nach festen Regeln, ohne KI."); break;
                case Origin.Cut: main = L.T("Nach den Regeln noch zu lang – am Ende abgeschnitten. Bitte prüfen, ob der Name noch verständlich ist."); break;
                case Origin.Manual:
                    return Suggested == null || SuggestedOrigin == Origin.None ? L.T("Von Hand eingetragen.")
                        : L.F("Von Hand geändert. Ursprünglicher Vorschlag ({0}): {1}", OriginText(SuggestedOrigin), Suggested);
                default: return "";
            }
            return Steps.Count == 0 ? main : main + "\n" + string.Join("\n", Steps.Select(s => "• " + s));
        }

        /// <summary>Herkunft in einer Zeile für die Ergebnisdatei.</summary>
        public string OriginShort()
        {
            if (Origin == Origin.None) return "";
            string s = L.T("Herkunft") + ": " + OriginText();
            if (Origin == Origin.Ai && !string.IsNullOrEmpty(AiNote)) s += " – " + AiNote;
            if (Origin == Origin.Manual && Suggested != null && SuggestedOrigin != Origin.None) s += " (" + L.F("statt Vorschlag „{0}“", OriginText(SuggestedOrigin)) + ")";
            return s;
        }
    }

    public class BigItem
    {
        public Rec R;
        public bool Delete, Move, KeepPath;
        public string Target = "";
    }

    /// <summary>
    /// Fortschritt eines Vorgangs, von jedem Thread aus nutzbar: Text für die Statuszeile, Abbruchwunsch und – bei den
    /// Übertragungen eines Sicherungslaufs – die Mengen (übertragen, gesamt, Prozent, Restzeit). Ohne Oberfläche (WinForms),
    /// damit es beim Umzug auf macOS so bleiben kann.
    ///
    /// Mengen: Der Lauf legt die Gesamtmenge vor der ersten Übertragung fest (BeginAmounts) und meldet jeden rclone-Aufruf
    /// mit seinem Anteil daran an (BeginCall … EndCall). rclones Statistikzeilen (Stats) zählen nur im angemeldeten Aufruf;
    /// über alle Aufrufe eines Laufs (mehrere Quellen, Teilgruppen) wird zusammengezählt, die Zahlen springen nie auf 0
    /// zurück. Ein abgeschlossener Aufruf zählt mit seinem ganzen Anteil – übersprungene oder gescheiterte Dateien lassen
    /// den Balken nicht unter 100 % stehen. Ein Aufruf mit --check-first prüft erst das Ziel: Bis er überträgt, gibt es keine
    /// Mengenangabe („Prüfe das Ziel …“); dann ersetzt rclones nun feste Summe seinen geschätzten Anteil.
    /// </summary>
    public class Progress
    {
        public volatile string Text = "";
        public volatile bool Cancel;

        /// <summary>true: Die Mengen plant der Aufrufer (Sicherungslauf; BeginAmounts setzt es ebenfalls). Statistikzeilen
        /// von rclone zählen dann nur in einem angemeldeten Aufruf und ändern sonst den Text nicht. false (Vorgabe): Jede
        /// Statistikzeile zeigt rclones eigene Zahlen im Text (z. B. beim Holen von Dateien vom Ziel).</summary>
        public volatile bool Planned;

        /// <summary>Restzeit erst nach so langer Übertragung – vorher schwankt die Rate zu stark.</summary>
        internal static readonly TimeSpan EtaAfter = TimeSpan.FromSeconds(10);

        /// <summary>Nur für Tests: Uhr für die Restzeit.</summary>
        internal Func<DateTime> Clock = () => DateTime.UtcNow;

        readonly object gate = new object();
        bool active;                    // Abschnitt mit Mengen (BeginAmounts … EndAmounts)
        long total;                     // Gesamtmenge: Summe der Anteile aller Aufrufe
        long doneBefore, sentBefore;    // abgeschlossene Aufrufe: ganzer Anteil bzw. wirklich übertragen (für die Rate)
        bool inCall, checking, checksDone;
        long share, callBytes;          // laufender Aufruf: Anteil an total, davon übertragen (höchstens share)
        // Uhr der Restzeit: läuft nur, während ein Aufruf wirklich überträgt – nicht in den Prüfphasen späterer Quellen und
        // nicht zwischen den Aufrufen (Prüfsummen, Verwaltungsdateien); sonst wäre die Rate bei mehreren Quellen zu klein
        TimeSpan sending;               // Übertragungszeit abgeschlossener Abschnitte
        DateTime? start;                // Beginn des laufenden Übertragungsabschnitts; null = Uhr steht

        void StopClock()
        {
            if (start == null) return;
            sending += Clock() - start.Value;
            start = null;
        }

        /// <summary>Beginnt den Abschnitt der Übertragungen. total: Gesamtmenge in Bytes, festgelegt vor der ersten
        /// Übertragung – die Summe der Anteile aller folgenden Aufrufe (BeginCall).</summary>
        public void BeginAmounts(long total)
        {
            lock (gate)
            {
                Planned = true;
                active = true;
                this.total = Math.Max(0, total);
                doneBefore = sentBefore = share = callBytes = 0;
                inCall = checking = checksDone = false;
                start = null;
                sending = TimeSpan.Zero;
            }
        }

        /// <summary>Beendet den Abschnitt: wieder ohne Mengenangabe (Laufanimation). text: Text des nächsten Schritts – sonst
        /// stünde bis dahin weiter „… übertragen (100 %)“ bzw. „Prüfe das Ziel …“ da; null lässt den Text, wie er ist.</summary>
        public void EndAmounts(string text = null)
        {
            lock (gate)
            {
                StopClock();
                active = inCall = checking = false;
                if (text != null) Text = text;
            }
        }

        /// <summary>Meldet einen rclone-Aufruf an. planned: sein Anteil an der Gesamtmenge (genau bei einer Dateiliste,
        /// geschätzt beim Abgleich). checkFirst: rclone läuft mit --check-first – bis die Übertragung beginnt, gilt
        /// „Prüfe das Ziel …“ ohne Mengenangabe, danach rclones feste Summe statt planned.</summary>
        public void BeginCall(long planned, bool checkFirst)
        {
            lock (gate)
            {
                if (!active) return;
                if (inCall) EndCallLocked();
                inCall = true;
                share = Math.Max(0, planned);
                if (total < doneBefore + share) total = doneBefore + share;    // Anteil, der nicht in der Gesamtmenge stand
                callBytes = 0;
                checking = checkFirst;
                checksDone = false;
                if (checking) Text = L.T("Prüfe das Ziel …");
                else Update(true);
            }
        }

        /// <summary>Der angemeldete Aufruf ist zu Ende: Er zählt mit seinem ganzen Anteil als erledigt.</summary>
        public void EndCall()
        {
            lock (gate)
            {
                if (!active || !inCall) return;
                EndCallLocked();
                Update(false);
            }
        }

        void EndCallLocked()
        {
            StopClock();
            doneBefore += share;
            sentBefore += callBytes;
            inCall = checking = checksDone = false;
            share = callBytes = 0;
        }

        /// <summary>Statistikzeile von rclone: Zahlen des laufenden Aufrufs (übertragen, rclones Summe, fertige Dateien).
        /// Ohne Planned wie bisher nur der Text mit rclones Zahlen.</summary>
        public void Stats(long bytes, long totalBytes, long transfers)
        {
            if (!Planned)
            {
                Text = L.F("{0} von {1} übertragen", Fmt.Size(bytes), Fmt.Size(Math.Max(totalBytes, bytes)));
                return;
            }
            lock (gate)
            {
                if (!active || !inCall) return;
                if (checking)
                {
                    // --check-first: Die Übertragung beginnt nach der Meldung „Checks finished …“ bzw. mit den ersten Bytes;
                    // rclones Summe steht dann fest und ersetzt den geschätzten Anteil
                    if (!checksDone && bytes <= 0 && transfers <= 0) return;
                    checking = false;
                    long exact = Math.Max(Math.Max(totalBytes, bytes), 0);
                    total += exact - share;
                    share = exact;
                    if (total < doneBefore + share) total = doneBefore + share;
                }
                callBytes = Math.Max(callBytes, Math.Min(Math.Max(bytes, 0), share));
                Update(true);
            }
        }

        /// <summary>rclone meldet das Ende der Prüfungen (--check-first, „Checks finished, now starting transfers“).</summary>
        public void ChecksFinished()
        {
            lock (gate) { if (inCall && checking) checksDone = true; }
        }

        /// <summary>Momentaufnahme der Mengen (für Balken und Tests).</summary>
        public ProgressAmounts Amounts()
        {
            lock (gate)
            {
                var a = new ProgressAmounts { Percent = -1 };
                if (!Known()) return a;
                a.Known = true;
                a.Total = total;
                a.Done = Math.Min(doneBefore + callBytes, total);
                a.Percent = Fmt.Percent(a.Done, total);
                a.Remaining = Remaining(Clock());
                return a;
            }
        }

        /// <summary>Prozent 0–100, solange eine Gesamtmenge bekannt ist und übertragen wird; sonst -1 (Laufanimation).</summary>
        public int Percent { get { return Amounts().Percent; } }

        bool Known() { return active && !checking && total > 0; }

        // Text aus den Mengen (nur mit bekannter Gesamtmenge, nicht beim Prüfen); transfer: es wird gerade übertragen – die
        // Uhr der Restzeit läuft (wieder) an
        void Update(bool transfer)
        {
            if (!Known()) return;
            DateTime now = Clock();
            if (transfer && inCall && start == null) start = now;
            long done = Math.Min(doneBefore + callBytes, total);
            Text = Fmt.Transferred(done, total, Remaining(now));
        }

        // Geschätzte Restzeit aus der mittleren Rate über die reine Übertragungszeit; null, solange sie nicht sinnvoll ist
        TimeSpan? Remaining(DateTime now)
        {
            TimeSpan elapsed = sending + (start != null ? now - start.Value : TimeSpan.Zero);
            if (elapsed <= TimeSpan.Zero) return null;
            long sent = sentBefore + callBytes, done = Math.Min(doneBefore + callBytes, total);
            if (elapsed < EtaAfter || sent <= 0 || done >= total) return null;
            double secs = (total - done) / (sent / elapsed.TotalSeconds);
            if (double.IsNaN(secs) || double.IsInfinity(secs) || secs > 365 * 24 * 3600.0) return null;
            return TimeSpan.FromSeconds(secs);
        }
    }

    /// <summary>Mengen eines Fortschritts (Progress.Amounts).</summary>
    public struct ProgressAmounts
    {
        /// <summary>Gesamtmenge bekannt und es wird übertragen (sonst Laufanimation ohne Zahlen).</summary>
        public bool Known;
        public long Done, Total;
        /// <summary>0–100; -1 = keine Mengenangabe.</summary>
        public int Percent;
        /// <summary>Geschätzte Restzeit; null = (noch) nicht sinnvoll.</summary>
        public TimeSpan? Remaining;
    }

    public class Options
    {
        public string Root;
        public int MaxPath = 400, MaxName = 50, MaxItems = 9999, PrefixLen;
        /// <summary>Höchste erlaubte Ordnertiefe unterhalb des geprüften Ordners; 0 = nicht prüfen.</summary>
        public int MaxDepth = 100;
        public long MaxSize = 250L << 30;
        public bool Deep, ICloud;
        /// <summary>Ziel macOS oder Linux: Namen dürfen höchstens 255 Bytes (UTF-8) lang sein.</summary>
        public bool ByteNames;
        /// <summary>Zentraler Quarantäne-Ordner; wird beim Durchsuchen übersprungen, falls er im geprüften Ordner liegt.</summary>
        public string Exclude;
        public int RootLen { get { return Root.EndsWith("\\") ? Root.Length : Root.Length + 1; } }
        public string Key() { return Root + "|" + MaxPath + "|" + MaxName + "|" + MaxItems + "|" + PrefixLen + "|" + MaxSize + "|" + ICloud + "|" + ByteNames + "|" + Exclude + "|" + MaxDepth; }
    }

    /// <summary>
    /// Kompaktes Verzeichnis aller eingelesenen Einträge. Damit lassen sich die Befunde, die von Grenzwerten und Archivzielen abhängen,
    /// nach einer Änderung der Einstellungen ohne neues Einlesen neu berechnen (Scanner.Reevaluate).
    /// </summary>
    public sealed class MetaIndex
    {
        public struct Entry
        {
            public string Dir, Name;
            public long Size;
            public bool IsDir, Junk;
        }
        public List<Entry> Entries = new List<Entry>();
        /// <summary>Anzahl der Elemente je gelesenem Ordner (für „Überkomplexer Ordner“).</summary>
        public Dictionary<string, int> Counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Eine Datei des geprüften Ordners (für Inhaltsprüfungen, Duplikate, Verweise und Prüfsummen).</summary>
    public class ScanItem
    {
        public string Path;
        public long Size, WriteTime;
        public uint Attr;
        /// <summary>Nur in der Cloud vorhanden (OneDrive-Platzhalter u. Ä.): Lesen würde einen Download auslösen.</summary>
        public bool Online { get { return (Attr & (0x1000 | 0x40000 | 0x400000)) != 0; } }
        public string Dir { get { return Native.ParentOf(Path) ?? ""; } }
        public string Name { get { return Native.NameOf(Path); } }
    }

    public class PathCheck
    {
        public string Path;
        public bool Empty, CanScan, CanModify;
        public List<string> Issues = new List<string>();

        public static PathCheck Validate(string raw)
        {
            var r = new PathCheck();
            string s = (raw ?? "").Trim().Trim('"').Trim();
            if (s.Length == 0) { r.Empty = true; return r; }
            if (s.IndexOfAny(new[] { '<', '>', '|', '?', '*', '"' }) >= 0)
            {
                r.Issues.Add("Der Pfad enthält Zeichen, die in Ordnerpfaden nicht erlaubt sind (< > | ? * \").");
                return r;
            }
            s = s.Replace('/', '\\');
            bool unc = s.StartsWith(@"\\");
            bool drive = s.Length >= 2 && char.IsLetter(s[0]) && s[1] == ':';
            if (drive && s.Length == 2) s += "\\";
            if (!unc && !(drive && s[2] == '\\'))
            {
                r.Issues.Add("Der Pfad ist nicht vollständig. Er muss mit einem Laufwerksbuchstaben (z. B. D:\\Daten) oder einem Netzwerkpfad (z. B. \\\\<Server>\\<Freigabe>) beginnen.");
                return r;
            }
            try { s = System.IO.Path.GetFullPath(s); }
            catch (Exception) { r.Issues.Add("Der Pfad ist nicht korrekt geschrieben und kann nicht ausgewertet werden."); return r; }
            while (s.Length > 3 && s.EndsWith("\\")) s = s.Substring(0, s.Length - 1);
            if (unc && s.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries).Length < 2)
            {
                r.Issues.Add("Beim Netzwerkpfad fehlt die Freigabe. Bitte Server und Freigabe angeben, z. B. \\\\<Server>\\<Freigabe>.");
                return r;
            }

            uint attr; long size, wt; int err;
            if (!Native.GetInfo(s, out attr, out size, out wt, out err))
            {
                if (err == 2 || err == 3) r.Issues.Add("Der Ordner wurde nicht gefunden. Bitte Schreibweise prüfen – oder das Laufwerk/NAS ist nicht verbunden.");
                else if (err == 53 || err == 64 || err == 67 || err == 1231) r.Issues.Add("Der Netzwerkpfad ist nicht erreichbar. Ist das NAS eingeschaltet und im Netzwerk verbunden? Stimmt der Freigabename?");
                else if (err == 5) r.Issues.Add("Der Zugriff auf diesen Ordner wurde verweigert. Ihr Benutzerkonto hat dort keine Berechtigung.");
                else if (err == 1326 || err == 86) r.Issues.Add("Die Anmeldung am Netzwerkspeicher ist fehlgeschlagen. Bitte die Freigabe einmal im Explorer öffnen und anmelden.");
                else if (err == 21) r.Issues.Add("Das Laufwerk ist nicht bereit (kein Datenträger eingelegt oder nicht verbunden).");
                else r.Issues.Add(L.F("Der Ordner kann nicht geöffnet werden: {0}", Native.ErrText(err)));
                return r;
            }
            if ((attr & 0x10) == 0)
            {
                r.Issues.Add("Der Pfad zeigt auf eine Datei, nicht auf einen Ordner. Bitte den Ordner angeben, der geprüft werden soll.");
                return r;
            }
            r.Path = s;
            if (!Native.CanList(s, out err))
            {
                r.Issues.Add(L.F("Der Inhalt des Ordners kann nicht gelesen werden (Leserecht fehlt): {0}", Native.ErrText(err)));
                return r;
            }
            r.CanScan = true;
            r.CanModify = true;
            if (!Native.CanWriteDir(s, out err))
            {
                r.CanModify = false;
                string why = err == 5 ? L.T("Ihr Benutzerkonto hat hier kein Schreibrecht.") : err == 19 ? L.T("Der Datenträger ist schreibgeschützt.") : Native.ErrText(err) + ".";
                r.Issues.Add(L.T("In diesem Ordner können keine Dateien angelegt oder geändert werden.") + " " + why + " " +
                    L.T("Prüfen und Anzeigen ist möglich – Löschen, Umbenennen und Verschieben nicht."));
            }
            string sys = SystemFolderHit(s);
            if (sys != null)
            {
                r.CanModify = false;
                r.Issues.Add(L.F("Dies ist ein Systembereich von Windows ({0}). Zum Schutz des Rechners sind hier nur Prüfen und Anzeigen erlaubt.", sys));
            }
            return r;
        }

        static string SystemFolderHit(string s)
        {
            try
            {
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                string sysRoot = System.IO.Path.GetPathRoot(win);
                if (string.Equals(s, sysRoot, StringComparison.OrdinalIgnoreCase)) return L.F("Systemlaufwerk {0}", sysRoot);
                string[] dirs = { win, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) };
                foreach (string d in dirs)
                {
                    if (string.IsNullOrEmpty(d)) continue;
                    if (string.Equals(s, d, StringComparison.OrdinalIgnoreCase) || s.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase)) return d;
                }
            }
            catch (Exception) { }
            return null;
        }
    }

    public static class Fmt
    {
        public static string Size(long b)
        {
            if (b < 1024) return b + " B";
            double v = b; string[] u = { "KB", "MB", "GB", "TB", "PB" }; int i = -1;
            do { v /= 1024; i++; } while (v >= 1024 && i < u.Length - 1);
            return v.ToString(v >= 100 ? "N0" : "N1") + " " + u[i];
        }

        /// <summary>Ganze Prozent, gerundet – 100 aber erst, wenn alles erledigt ist; 0 bei total ≤ 0.</summary>
        public static int Percent(long done, long total)
        {
            if (total <= 0) return 0;
            if (done >= total) return 100;
            return Math.Max(0, Math.Min(99, (int)Math.Round(done * 100.0 / total, MidpointRounding.AwayFromZero)));
        }

        /// <summary>„4,1 GB von 24,7 GB übertragen (17 %) – noch etwa 1 h 20 min“; rest = null: ohne Restzeit.</summary>
        public static string Transferred(long done, long total, TimeSpan? rest)
        {
            string s = L.F("{0} von {1} übertragen ({2} %)", Size(done), Size(total), Percent(done, total));
            return rest == null ? s : s + " – " + Remaining(rest.Value);
        }

        /// <summary>Restzeit grob, damit sie nicht springt: unter 1 min; bis 10 min auf die Minute (aufgerundet); bis 1 h
        /// auf 5 min; bis 10 h auf 10 min („noch etwa 1 h 20 min“); darüber auf die Stunde.</summary>
        public static string Remaining(TimeSpan rest)
        {
            double s = rest.TotalSeconds;
            if (s < 60) return L.T("noch weniger als 1 min");
            string d;
            if (s <= 10 * 60) d = L.F("{0} min", (int)Math.Ceiling(s / 60));
            else if (s < 3600)
            {
                int m = (int)Math.Round(s / 300, MidpointRounding.AwayFromZero) * 5;
                d = m >= 60 ? L.F("{0} h", 1) : L.F("{0} min", m);
            }
            else if (s < 10 * 3600)
            {
                int tens = (int)Math.Round(s / 600, MidpointRounding.AwayFromZero);
                int h = tens / 6, m = tens % 6 * 10;
                d = m == 0 ? L.F("{0} h", h) : L.F("{0} h {1} min", h, m);
            }
            else d = L.F("{0} h", (int)Math.Round(s / 3600, MidpointRounding.AwayFromZero));
            return L.F("noch etwa {0}", d);
        }
    }

    public static class Csv
    {
        public static readonly string[] Header = { "Zeit", "Funktion", "Kategorie", "Problem", "Alter Pfad", "Ordner", "Name", "Typ", "Größe (Bytes)", "Detail", "Aktion", "Neuer Pfad", "Status" };

        static string Q(string s, bool guard)
        {
            if (s == null) s = "";
            if (guard && s.Length > 0 && "=+-@\t\r".IndexOf(s[0]) >= 0) s = "'" + s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        public static string Write(string function, List<Rec> recs, string exeDir, string overridePath)
        {
            DateTime now = DateTime.Now;
            string file = overridePath;
            if (file == null)
            {
                string name = "ArchiveManager-Ergebnis-" + now.ToString("yyMMdd-HH-mm");
                string dir = exeDir;
                try
                {
                    string probe = Path.Combine(dir, "~w" + Guid.NewGuid().ToString("N") + ".tmp");
                    File.WriteAllText(probe, "");
                    File.Delete(probe);
                }
                catch (Exception) { dir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments); }
                file = Path.Combine(dir, name + ".csv");
                if (File.Exists(file)) file = Path.Combine(dir, name + "-" + now.ToString("ss") + ".csv");
                int k = 2;
                while (File.Exists(file)) file = Path.Combine(dir, name + "-" + now.ToString("ss") + "-" + (k++) + ".csv");
            }
            string time = now.ToString("yyyy-MM-dd HH:mm:ss");
            using (var w = new StreamWriter(file, false, new UTF8Encoding(true)))
            {
                // Spaltenreihenfolge ist fest; „Rückgängig“ liest nach Position und erkennt die Werte in jeder Sprache
                var head = new string[Header.Length];
                for (int i = 0; i < Header.Length; i++) head[i] = L.T(Header[i]);
                w.WriteLine(string.Join(";", head));
                var sb = new StringBuilder();
                foreach (Rec r in recs)
                {
                    sb.Length = 0;
                    sb.Append(Q(time, false)).Append(';').Append(Q(function, false)).Append(';')
                      .Append(Q(L.T(r.Cat), false)).Append(';').Append(Q(L.T(r.Problem), false)).Append(';')
                      .Append(Q(r.FullPath, false)).Append(';').Append(Q(r.Dir, false)).Append(';')
                      .Append(Q(r.Name, true)).Append(';').Append(Q(L.T(r.Typ), false)).Append(';')
                      .Append(r.Size).Append(';').Append(Q(r.Detail, true)).Append(';')
                      .Append(Q(L.T(r.Action), false)).Append(';').Append(Q(r.NewPath, false)).Append(';').Append(Q(r.Status, true));
                    w.WriteLine(sb.ToString());
                }
            }
            return file;
        }

        public static List<string[]> Read(string file)
        {
            string text = File.ReadAllText(file, Encoding.UTF8);
            var rows = new List<string[]>();
            var row = new List<string>();
            var cell = new StringBuilder();
            bool inQ = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inQ)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                        else inQ = false;
                    }
                    else cell.Append(c);
                }
                else if (c == '"') inQ = true;
                else if (c == ';') { row.Add(cell.ToString()); cell.Length = 0; }
                else if (c == '\n')
                {
                    row.Add(cell.ToString()); cell.Length = 0;
                    rows.Add(row.ToArray()); row.Clear();
                }
                else if (c != '\r') cell.Append(c);
            }
            if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add(row.ToArray()); }
            return rows;
        }
    }

    public class Scanner
    {
        readonly Options o;
        readonly Progress p;
        public List<Rec> Recs = new List<Rec>();
        public long Files, Dirs, Bytes;
        public TimeSpan Duration;
        /// <summary>Anzahl gleichzeitig lesender Stränge; 0 = selbst wählen (Netzlaufwerk 8, lokale Platte 4).</summary>
        public int Threads;
        /// <summary>true = zusätzlich alle Dateien in AllFiles sammeln (für die Prüfungen des Dateiinhalts).</summary>
        public bool Collect;
        public List<ScanItem> AllFiles = new List<ScanItem>();
        /// <summary>Verzeichnis aller Einträge für die Neubewertung nach geänderten Grenzwerten; null = nicht vorhanden (alte gespeicherte Liste).</summary>
        public MetaIndex Index;
        public Scanner(Options o, Progress p) { this.o = o; this.p = p; }

        /// <summary>Ergebnis eines einzelnen Ordners; wird von einem Strang allein gefüllt und danach gesammelt übergeben.</summary>
        class Chunk
        {
            public string Dir;
            public List<Rec> Recs;
            public List<string> Sub;
            public List<ScanItem> All;
            public List<MetaIndex.Entry> Meta;
            public int Count = -1;
            public long Files, Dirs, Bytes;

            public void Add(string cat, string problem, string dir, string name, bool isDir, long size, string detail)
            {
                var r = new Rec();
                r.Cat = cat; r.Problem = problem; r.Dir = dir; r.Name = name; r.IsDir = isDir; r.Size = size; r.Detail = detail ?? "";
                if (Recs == null) Recs = new List<Rec>();
                Recs.Add(r);
            }
        }

        readonly object gate = new object();
        readonly Stack<string> todo = new Stack<string>();
        readonly List<Chunk> chunks = new List<Chunk>();
        int active;
        bool stop;
        Exception error;

        static bool IsRemote(string root)
        {
            if (root.StartsWith(@"\\")) return true;
            try { return new DriveInfo(root.Substring(0, 1)).DriveType == DriveType.Network; }
            catch (Exception) { return false; }
        }

        /// <summary>Reihenfolge wie beim Durchwandern des Baums: ein Ordner steht vor allem, was darunter liegt.</summary>
        static int TreeOrder(string a, string b)
        {
            int n = Math.Min(a.Length, b.Length);
            for (int i = 0; i < n; i++)
            {
                char x = a[i], y = b[i];
                if (x == y) continue;
                if (x == '\\') return -1;
                if (y == '\\') return 1;
                return x < y ? -1 : 1;
            }
            return a.Length - b.Length;
        }

        bool recurse = true;

        public void Run() { RunRoots(new[] { o.Root }, true); }

        /// <summary>Liest nur die Ebene von Root ohne Unterordner (Prüfen einzeln gewählter Dateien).</summary>
        public void RunLevel() { RunRoots(new[] { o.Root }, false); }

        /// <summary>Liest die angegebenen Ordner ein – mit allem darunter oder (recurse = false) nur die Ebene selbst.</summary>
        void RunRoots(IEnumerable<string> roots, bool recurse)
        {
            var sw = Stopwatch.StartNew();
            this.recurse = recurse;
            foreach (string r in roots) todo.Push(r);
            if (todo.Count == 0) return;
            // Auf Netzlaufwerken besteht die Zeit fast nur aus Warten auf Antworten: mehrere Ordner gleichzeitig abfragen
            int n = Threads > 0 ? Threads : IsRemote(o.Root) ? 8 : 4;
            var ts = new System.Threading.Thread[n];
            for (int i = 0; i < n; i++)
            {
                ts[i] = new System.Threading.Thread(Worker);
                ts[i].IsBackground = true;
                ts[i].Start();
            }
            foreach (var t in ts) t.Join();
            if (error != null) throw new Exception(error.Message, error);
            if (p.Cancel) return;
            chunks.Sort(delegate (Chunk a, Chunk b) { return TreeOrder(a.Dir, b.Dir); });
            int total = 0;
            foreach (Chunk c in chunks) if (c.Recs != null) total += c.Recs.Count;
            Recs = new List<Rec>(total);
            foreach (Chunk c in chunks) if (c.Recs != null) Recs.AddRange(c.Recs);
            if (Collect) { AllFiles = new List<ScanItem>(); foreach (Chunk c in chunks) if (c.All != null) AllFiles.AddRange(c.All); }
            int entries = 0;
            foreach (Chunk c in chunks) if (c.Meta != null) entries += c.Meta.Count;
            Index = new MetaIndex();
            Index.Entries = new List<MetaIndex.Entry>(entries);
            foreach (Chunk c in chunks)
            {
                if (c.Meta != null) Index.Entries.AddRange(c.Meta);
                if (c.Count > 0) Index.Counts[c.Dir] = c.Count;
            }
            chunks.Clear();
            Duration = sw.Elapsed;
        }

        // ---------- Fortschreiben nach einer Aktion ----------
        const string Unreadable = "Ordner nicht lesbar";

        /// <summary>Befund über den Ordner selbst (entsteht beim Lesen des Ordners, nicht beim Lesen des Ordners darüber).</summary>
        static bool IsSelf(Rec r) { return r.IsDir && (r.Problem == P.Many || r.Problem == Unreadable || r.Problem == P.EmptyDir); }

        static bool IsRealDir(string path)
        {
            uint attr; long size, wt; int err;
            return Native.GetInfo(path, out attr, out size, out wt, out err) && (attr & 0x10) != 0 && (attr & 0x400) == 0;
        }

        class TreeComparer : IComparer<string> { public int Compare(string a, string b) { return TreeOrder(a, b); } }

        static bool HasAncestorIn(string path, HashSet<string> set, int from)
        {
            for (int i = path.IndexOf('\\', Math.Min(from, path.Length)); i >= 0; i = path.IndexOf('\\', i + 1))
                if (set.Contains(path.Substring(0, i))) return true;
            return false;
        }

        /// <summary>
        /// Schreibt eine Befundliste nach einer Aktion fort, ohne alles neu einzulesen: Befunde der geänderten Elemente fallen weg,
        /// die betroffenen Ordner-Ebenen und umbenannte Ordner samt Inhalt werden neu gelesen.
        /// changed = Ergebniszeilen der Aktion ohne die übersprungenen. null = nicht sicher möglich oder abgebrochen (dann neu einlesen).
        /// </summary>
        public static List<Rec> Merge(List<Rec> old, List<Rec> changed, Options o, Progress p)
        {
            MetaIndex unused;
            return Merge(old, null, changed, o, p, out unused);
        }

        /// <summary>Wie Merge, schreibt zusätzlich das Verzeichnis aller Einträge fort (oldIdx = null: newIdx bleibt null).</summary>
        public static List<Rec> Merge(List<Rec> old, MetaIndex oldIdx, List<Rec> changed, Options o, Progress p, out MetaIndex newIdx)
        {
            newIdx = null;
            var ci = StringComparer.OrdinalIgnoreCase;
            const StringComparison ic = StringComparison.OrdinalIgnoreCase;
            string root = o.Root, rootPrefix = root.EndsWith("\\") ? root : root + "\\";
            string excl = string.IsNullOrEmpty(o.Exclude) ? null : o.Exclude.TrimEnd('\\') + "\\";
            var gone = new HashSet<string>(ci);      // Pfade, deren Befunde entfallen (samt allem darunter)
            var levels = new HashSet<string>(ci);    // Ordner, deren Inhalt (eine Ebene) neu gelesen wird
            var trees = new HashSet<string>(ci);     // Ordner, die samt Inhalt neu gelesen werden
            bool goneDirs = false;
            foreach (Rec x in changed)
            {
                string dir = x.Dir, fp = x.FullPath;
                if (!string.Equals(dir, root, ic) && !dir.StartsWith(rootPrefix, ic)) return null;
                gone.Add(fp); levels.Add(dir);
                if (x.IsDir) goneDirs = true;
                if (x.IsDir && IsRealDir(fp)) trees.Add(fp);   // nicht oder nur teilweise ausgeführt
                string np = x.NewPath;
                if (string.IsNullOrEmpty(np) || !np.StartsWith(rootPrefix, ic)) continue;
                if (excl != null && (np + "\\").StartsWith(excl, ic)) continue;
                // innerhalb des geprüften Ordners an eine andere Stelle verschoben: dort können neue Ordner entstanden sein
                if (!string.Equals((Native.ParentOf(np) ?? "").TrimEnd('\\'), dir.TrimEnd('\\'), ic)) return null;
                gone.Add(np);
                if (x.IsDir) { goneDirs = true; if (IsRealDir(np)) trees.Add(np); }
            }

            var selfKeys = new HashSet<string>(ci);
            foreach (string l in levels) selfKeys.Add((Native.ParentOf(l) ?? "") + "\n" + Native.NameOf(l));
            var keep = new List<Rec>(old.Count);
            foreach (Rec r in old)
            {
                bool self = IsSelf(r);
                if (self ? selfKeys.Contains(r.Dir + "\n" + r.Name) : levels.Contains(r.Dir)) continue;
                string fp = r.FullPath;
                if (gone.Contains(fp)) continue;
                if (goneDirs && HasAncestorIn(fp, gone, rootPrefix.Length)) continue;
                keep.Add(r);
            }

            // Teilbäume, die in einem anderen Teilbaum liegen, und Ebenen innerhalb eines Teilbaums nicht doppelt lesen
            var treeList = trees.Where(t => !HasAncestorIn(t, trees, rootPrefix.Length)).ToList();
            var treeSet = new HashSet<string>(treeList, ci);
            var levelList = levels.Where(l => !treeSet.Contains(l) && !HasAncestorIn(l, treeSet, rootPrefix.Length) && IsRealDir(l)).ToList();

            var s1 = new Scanner(o, p); s1.RunRoots(treeList, true);
            if (p.Cancel) return null;
            var s2 = new Scanner(o, p); s2.RunRoots(levelList, false);
            if (p.Cancel) return null;
            keep.AddRange(s1.Recs); keep.AddRange(s2.Recs);

            if (oldIdx != null)
            {
                // Verzeichnis nach denselben Regeln fortschreiben: neu gelesene Ebenen und entfallene Teilbäume ersetzen
                var dirGone = new Dictionary<string, bool>(ci);
                Func<string, bool> under = delegate (string d)
                {
                    bool v;
                    if (!dirGone.TryGetValue(d, out v))
                    {
                        string t = d.TrimEnd('\\');
                        v = gone.Contains(t) || (goneDirs && HasAncestorIn(t, gone, rootPrefix.Length));
                        dirGone[d] = v;
                    }
                    return v;
                };
                var idx = new MetaIndex();
                idx.Entries = new List<MetaIndex.Entry>(oldIdx.Entries.Count);
                string lastDir = null; bool lastDrop = false;
                foreach (MetaIndex.Entry e in oldIdx.Entries)
                {
                    if (!ReferenceEquals(e.Dir, lastDir)) { lastDir = e.Dir; lastDrop = levels.Contains(e.Dir) || under(e.Dir); }
                    if (lastDrop || gone.Contains(Native.Join(e.Dir, e.Name))) continue;
                    idx.Entries.Add(e);
                }
                foreach (var kv in oldIdx.Counts)
                    if (!levels.Contains(kv.Key) && !under(kv.Key)) idx.Counts[kv.Key] = kv.Value;
                foreach (Scanner s in new[] { s1, s2 })
                {
                    if (s.Index == null) continue;
                    idx.Entries.AddRange(s.Index.Entries);
                    foreach (var kv in s.Index.Counts) idx.Counts[kv.Key] = kv.Value;
                }
                newIdx = idx;
            }
            // wieder in die Reihenfolge des Baums bringen (stabil: Befunde eines Ordners bleiben zusammen)
            return keep.OrderBy(r => IsSelf(r) ? r.FullPath : r.Dir, new TreeComparer()).ToList();
        }

        void Worker()
        {
            var probs = new List<KeyValuePair<string, string>>();
            while (true)
            {
                string dir;
                lock (gate)
                {
                    while (todo.Count == 0 && active > 0 && !stop) System.Threading.Monitor.Wait(gate);
                    if (p.Cancel) stop = true;
                    if (stop || todo.Count == 0) { System.Threading.Monitor.PulseAll(gate); return; }
                    dir = todo.Pop();
                    active++;
                }
                var c = new Chunk();
                c.Dir = dir;
                Exception ex = null;
                try { ScanDir(dir, c, probs); }
                catch (Exception e) { ex = e; }
                lock (gate)
                {
                    active--;
                    if (ex != null) { if (error == null) error = ex; stop = true; }
                    else
                    {
                        Files += c.Files; Dirs += c.Dirs; Bytes += c.Bytes;
                        if (c.Recs != null || c.All != null || c.Meta != null || c.Count > 0) chunks.Add(c);
                        if (recurse && c.Sub != null) foreach (string s in c.Sub) todo.Push(s);
                        p.Text = L.F("{0} Dateien, {1} Ordner geprüft – {2}", Files.ToString("N0"), Dirs.ToString("N0"), dir);
                    }
                    System.Threading.Monitor.PulseAll(gate);
                }
            }
        }

        // ---------- Befunde, die von Grenzwerten und Archivzielen abhängen ----------
        public delegate void Adder(string cat, string problem, string dir, string name, bool isDir, long size, string detail);
        public const string ByteName = "Name über 255 Bytes (macOS/Linux)";
        public const string DotName = "Beginnt mit Punkt (iCloud)";
        static readonly HashSet<string> LimitProblems = new HashSet<string>(StringComparer.Ordinal) { P.Many, P.Deep, P.Big, P.LongName, P.LongPath, ByteName, DotName };

        /// <summary>true, wenn der Befund nur von Grenzwerten oder Archivzielen abhängt (und deshalb ohne neues Einlesen neu berechnet werden kann).</summary>
        public static bool IsLimitProblem(string problem) { return LimitProblems.Contains(problem); }

        static void CheckCount(Options o, string dir, int count, Adder add)
        {
            if (count > o.MaxItems)
                add(C.Struct, P.Many, Native.ParentOf(dir) ?? "", Native.NameOf(dir), true, 0, L.F("{0} Elemente (Grenze {1})", count.ToString("N0"), o.MaxItems.ToString("N0")));
        }

        static void CheckDepth(Options o, string dir, bool dirIsRoot, string name, Adder add)
        {
            if (o.MaxDepth <= 0) return;
            // Ebene des Ordners unterhalb des geprüften Ordners; gemeldet wird nur der erste Ordner jenseits der Grenze
            int depth = 1;
            if (!dirIsRoot) { depth++; for (int k = o.RootLen; k < dir.Length; k++) if (dir[k] == '\\') depth++; }
            if (depth == o.MaxDepth + 1)
                add(C.Struct, P.Deep, dir, name, true, 0, L.F("Ebene {0} (Grenze {1}) – alles darunter liegt ebenfalls zu tief", depth, o.MaxDepth));
        }

        static void CheckLimits(Options o, string dir, string name, bool isDir, long size, Adder add)
        {
            if (!isDir)
            {
                if (size > o.MaxSize) add(C.Struct, P.Big, dir, name, false, size, L.F("{0} (Grenze {1})", Fmt.Size(size), Fmt.Size(o.MaxSize)));
                string stem, ext;
                Rules.SplitExt(name, false, out stem, out ext);
                if (stem.Length > o.MaxName) add(C.Struct, P.LongName, dir, name, false, size, L.F("{0} Zeichen ohne Endung (Grenze {1})", stem.Length, o.MaxName));
            }
            int plen = o.PrefixLen + (dir.Length + 1 + name.Length - o.RootLen);
            if (dir.EndsWith("\\")) plen--;
            if (plen > o.MaxPath) add(C.Struct, P.LongPath, dir, name, isDir, size, L.F("{0} Zeichen (Grenze {1})", plen, o.MaxPath));
            if (o.ByteNames && name.Length > 85)
            {
                int bytes = Encoding.UTF8.GetByteCount(name);
                if (bytes > 255) add(C.Struct, ByteName, dir, name, isDir, size, L.F("{0} Bytes – Umlaute und Sonderzeichen zählen mehrfach; bitte Namen kürzen", bytes));
            }
            if (o.ICloud && name.StartsWith(".")) add(C.Hint, DotName, dir, name, isDir, size, L.T("iCloud Drive synchronisiert solche Elemente nicht"));
        }

        /// <summary>
        /// Berechnet die von Grenzwerten und Archivzielen abhängigen Befunde mit neuen Einstellungen neu – ohne den Ordner neu zu lesen.
        /// Alle übrigen Befunde bleiben unverändert. o muss denselben Ordner (Root) und dieselbe Quarantäne (Exclude) haben wie beim Einlesen.
        /// </summary>
        public static List<Rec> Reevaluate(List<Rec> recs, MetaIndex idx, Options o)
        {
            var res = new List<Rec>(recs.Count);
            foreach (Rec r in recs) if (!IsLimitProblem(r.Problem)) res.Add(r);
            Adder add = delegate (string cat, string problem, string dir, string name, bool isDir, long size, string detail)
            {
                res.Add(new Rec { Cat = cat, Problem = problem, Dir = dir, Name = name, IsDir = isDir, Size = size, Detail = detail ?? "" });
            };
            foreach (var kv in idx.Counts) CheckCount(o, kv.Key, kv.Value, add);
            string root = o.Root.TrimEnd('\\'), lastDir = null;
            bool lastRoot = false;
            foreach (MetaIndex.Entry e in idx.Entries)
            {
                if (!ReferenceEquals(e.Dir, lastDir)) { lastDir = e.Dir; lastRoot = string.Equals(e.Dir.TrimEnd('\\'), root, StringComparison.OrdinalIgnoreCase); }
                if (e.IsDir) CheckDepth(o, e.Dir, lastRoot, e.Name, add);
                if (!e.Junk) CheckLimits(o, e.Dir, e.Name, e.IsDir, e.Size, add);
            }
            return res.OrderBy(r => IsSelf(r) ? r.FullPath : r.Dir, new TreeComparer()).ToList();
        }

        void ScanDir(string dir, Chunk c, List<KeyValuePair<string, string>> probs)
        {
            int err;
            List<FsEntry> list = Native.List(dir, out err);
            if (err != 0)
            {
                c.Add(C.Access, Unreadable, Native.ParentOf(dir) ?? "", Native.NameOf(dir), true, 0, Native.ErrText(err));
                if (list.Count == 0) return;
            }
            Adder add = c.Add;
            if (list.Count > 0) c.Count = list.Count;
            CheckCount(o, dir, list.Count, add);
            bool isRoot = string.Equals(dir.TrimEnd('\\'), o.Root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            // leerer Ordner (der geprüfte Ordner selbst zählt nicht)
            if (err == 0 && list.Count == 0 && !isRoot)
                c.Add(C.Hint, P.EmptyDir, Native.ParentOf(dir) ?? "", Native.NameOf(dir), true, 0, L.T("Enthält weder Dateien noch Unterordner"));

            // doppelte Namen (Groß-/Kleinschreibung, Umlaut-Kodierung)
            Dictionary<string, List<string>> dups = null;
            if (list.Count > 1)
            {
                var first = new Dictionary<string, string>(list.Count);
                foreach (FsEntry e in list)
                {
                    string k = Rules.Key(e.Name), f;
                    if (first.TryGetValue(k, out f))
                    {
                        if (dups == null) dups = new Dictionary<string, List<string>>();
                        List<string> g;
                        if (!dups.TryGetValue(k, out g)) { g = new List<string>(); g.Add(f); dups[k] = g; }
                        g.Add(e.Name);
                    }
                    else first[k] = e.Name;
                }
            }

            foreach (FsEntry e in list)
            {
                if (p.Cancel) return;
                bool isDir = e.IsDir;
                string name = e.Name;
                if (isDir && Rules.IsExcludedDir(name)) continue;
                if (isDir && o.Exclude != null && string.Equals(Native.Join(dir, name), o.Exclude, StringComparison.OrdinalIgnoreCase)) continue;
                if (isDir) c.Dirs++; else { c.Files++; c.Bytes += e.Size; }
                long size = isDir ? 0 : e.Size;

                if (e.IsLink)
                {
                    c.Add(C.Hint, "Verknüpfung (Symlink/Junction)", dir, name, isDir, size, L.T("Wird nicht verfolgt und nicht verändert"));
                    continue;
                }
                if (Collect && !isDir)
                {
                    if (c.All == null) c.All = new List<ScanItem>();
                    c.All.Add(new ScanItem { Path = Native.Join(dir, name), Size = e.Size, WriteTime = e.WriteTime, Attr = e.Attr });
                }
                if (isDir) CheckDepth(o, dir, isRoot, name, add);
                string junk = Rules.JunkReason(name, isDir);
                if (c.Meta == null) c.Meta = new List<MetaIndex.Entry>();
                c.Meta.Add(new MetaIndex.Entry { Dir = dir, Name = name, Size = size, IsDir = isDir, Junk = junk != null });
                if (junk != null)
                {
                    c.Add(C.Junk, junk, dir, name, isDir, size, isDir ? L.T("Ordner samt Inhalt") : "");
                    continue;
                }

                probs.Clear();
                Rules.NameProblems(name, isDir, probs);
                foreach (var kv in probs) c.Add(C.Name, kv.Key, dir, name, isDir, size, L.T(kv.Value));

                if (dups != null)
                {
                    List<string> g;
                    if (dups.TryGetValue(Rules.Key(name), out g))
                    {
                        string other = null;
                        foreach (string n in g) if (!string.Equals(n, name, StringComparison.Ordinal)) { other = n; break; }
                        if (other != null)
                        {
                            string kind = string.Equals(Rules.Nfc(other), Rules.Nfc(name), StringComparison.Ordinal) ? "unterschiedliche Umlaut-Kodierung" : "nur Groß-/Kleinschreibung verschieden";
                            c.Add(C.Name, P.Dup, dir, name, isDir, size, L.F("Kollidiert mit „{0}“ ({1})", other, L.T(kind)));
                        }
                    }
                }

                if (!isDir && e.Size == 0) c.Add(C.Hint, P.Zero, dir, name, false, 0, L.T("Bitte prüfen – manche leeren Dateien sind Absicht"));
                CheckLimits(o, dir, name, isDir, size, add);

                if (!isDir && e.IsCloudPlaceholder)
                    c.Add(C.Hint, P.Online, dir, name, false, size, L.T("Nur online vorhanden – Prüfungen des Inhalts überspringen diese Datei, um keinen Download auszulösen"));
                else if (o.Deep)
                {
                    {
                        string prob;
                        string a = Native.CheckAccess(Native.Join(dir, name), isDir, e.Attr, out prob);
                        if (a != null) c.Add(C.Access, prob, dir, name, isDir, size, a);
                    }
                }
                if (isDir)
                {
                    if (c.Sub == null) c.Sub = new List<string>();
                    c.Sub.Add(Native.Join(dir, name));
                }
            }
        }
    }
}
