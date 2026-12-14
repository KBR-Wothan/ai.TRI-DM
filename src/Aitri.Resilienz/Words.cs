using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Aitri.Resilienz
{
    /// <summary>
    /// Ablageorte des Resilienz-Kerns, alle im Einstellungsordner von ai.TRI (portabel neben der exe oder %APPDATA%\ai.TRI):
    /// <c>Pruefen\</c> (Befundlisten, Ideenspeicher), <c>Sicherung\</c> (Jobs, Stand je Ziel, rclone-Konfiguration) und
    /// <c>resilienz.ini</c> (Einstellungen des Kerns). Die Anwendung setzt <see cref="SettingsDir"/> beim Start auf
    /// <see cref="SettingsPlace.Dir"/> (Plan U3); Tests lenken über <see cref="CheckEnv"/> bzw. <see cref="BackupPaths.DataDirOverride"/> um.
    /// </summary>
    public static class ResilienzPaths
    {
        /// <summary>Umgebungsvariable, die den Datenordner von „Prüfen“ umlenkt (Tests).</summary>
        public const string CheckEnv = "AITRI_PRUEFEN_DATA";

        /// <summary>Einstellungsordner von ai.TRI; null = %APPDATA%\ai.TRI.</summary>
        public static string SettingsDir;

        public static string Root
        {
            get
            {
                string d = SettingsDir;
                return string.IsNullOrEmpty(d)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), SettingsLocation.AppFolder) : d;
            }
        }

        /// <summary>Datenordner von „Prüfen“ (Befundlisten, Ideenspeicher).</summary>
        public static string Check
        {
            get
            {
                string env = Environment.GetEnvironmentVariable(CheckEnv);
                if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
                return Path.Combine(Root, "Pruefen");
            }
        }

        /// <summary>Datenordner der Sicherung, solange <see cref="BackupPaths.DataDirOverride"/> nichts anderes sagt.</summary>
        public static string Backup { get { return Path.Combine(Root, "Sicherung"); } }

        /// <summary>Quarantäne für „Bereinigen“ (Prüfen, U3): Root\Quarantaene, darunter der Ursprungspfad nachgebildet.</summary>
        public static string Quarantine { get { return Path.Combine(Root, "Quarantaene"); } }
    }

    /// <summary>Herkunft eines Vorschlags im Ideenspeicher.</summary>
    public enum IdeaOrigin { None, Manual, Ai }

    /// <summary>Ein langes Wort aus den eingelesenen Ordnern: in wie vielen Namen es vorkommt, davon wie viele zu lang sind.</summary>
    public sealed class Idea
    {
        public string Word = "";
        public int Names, TooLong;
        public string Draft = "";
        public IdeaOrigin Origin;
        public bool Rejected;
    }

    /// <summary>Ein gezählter Ordner.</summary>
    public sealed class FolderInfo
    {
        public string Root = "";
        public DateTime Time;
        public int Names;
    }

    /// <summary>
    /// Ideenspeicher: zählt die langen Wörter aller eingelesenen Ordner (je Ordner eine Datei unter ResilienzPaths.Check\Woerter)
    /// und merkt sich die Entscheidungen dazu (verworfen, Entwurf). Liegt ein Ordner in einem schon gezählten, zählt nur der größere.
    /// </summary>
    public static class WordStats
    {
        public const int MinLetters = 8;
        static readonly Regex Split = new Regex(@"[^\p{L}\p{N}]+", RegexOptions.Compiled);
        static readonly object sync = new object();
        const string DecisionsFile = "entscheidungen.txt";

        sealed class Folder
        {
            public FolderInfo Info;
            public string File;
            public List<Idea> Words;
        }

        sealed class Decision
        {
            public bool Rejected;
            public string Draft = "";
            public IdeaOrigin Origin;
        }

        static List<Folder> folders;
        static Dictionary<string, Decision> decisions;
        /// <summary>Anzahl gelesener Wortdateien (für den Selbsttest „nur Geänderte neu lesen“).</summary>
        internal static int FilesRead;
        /// <summary>Laufwerksbuchstabe („V:“) → Netzwerkpfad der Freigabe oder null (nur verbundene Laufwerke, je Programmlauf
        /// einmal nachgesehen, siehe NetPath); für Tests austauschbar.</summary>
        internal static Func<string, string> DriveToUnc = NetPath.CachedDrive;

        // ein Ordner hat genau eine Schreibweise: Netzlaufwerk als \\Server\Freigabe\…, ohne \ am Ende
        static string Canon(string root)
        {
            string r = Norm(root);
            if (r.Length >= 2 && r[1] == ':' && char.IsLetter(r[0]) && (r.Length == 2 || r[2] == '\\'))
            {
                string unc = null;
                try { unc = DriveToUnc(r.Substring(0, 2)); } catch (Exception) { }
                if (!string.IsNullOrEmpty(unc)) r = Norm(unc) + r.Substring(2);
            }
            return r;
        }
        /// <summary>Meldung des letzten fehlgeschlagenen Schreibens in den Datenordner, null = zuletzt erfolgreich.</summary>
        public static string LastWriteError { get; private set; }

        static string Dir() { return Path.Combine(ResilienzPaths.Check, "Woerter"); }

        static string Norm(string root)
        {
            string r = (root ?? "").Trim();
            while (r.Length > 0 && r.EndsWith("\\")) r = r.Substring(0, r.Length - 1);
            return r;
        }

        static bool Same(string a, string b) { return string.Equals(Canon(a), Canon(b), StringComparison.OrdinalIgnoreCase); }

        // child liegt in parent (Vergleich immer mit abschließendem \, damit „Kunde“ nicht „Kunden“ enthält)
        static bool IsUnder(string child, string parent)
        {
            return Canon(child).StartsWith(Canon(parent) + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Lange Wörter eines Namens: ab 8 Buchstaben, ohne reine Zahlen und Datumsangaben, je Name jedes Wort einmal.</summary>
        public static List<string> Tokens(string name, bool isDir)
        {
            string stem = isDir ? name : Path.GetFileNameWithoutExtension(name);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var r = new List<string>();
            foreach (string w in Split.Split(stem ?? ""))
            {
                if (w.Length < MinLetters) continue;
                int letters = 0;
                foreach (char ch in w) if (char.IsLetter(ch)) letters++;
                if (letters >= MinLetters && seen.Add(w)) r.Add(w);
            }
            return r;
        }

        /// <summary>Zählt die Wörter aller Namen. Zu lang = Name eines Eintrags, der als „Überlanger Dateiname“ oder „Überlanger Pfad“ gemeldet ist.</summary>
        public static Dictionary<string, Idea> Count(IEnumerable<MetaIndex.Entry> entries, IEnumerable<Rec> recs)
        {
            var tooLong = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Rec r in recs)
                if (r.Problem == P.LongName || r.Problem == P.LongPath) tooLong.Add(r.Dir + "\u0001" + r.Name);
            var result = new Dictionary<string, Idea>(StringComparer.OrdinalIgnoreCase);
            var spell = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
            foreach (MetaIndex.Entry e in entries)
            {
                if (e.Junk) continue;
                List<string> words = Tokens(e.Name, e.IsDir);
                if (words.Count == 0) continue;
                bool tl = tooLong.Count > 0 && tooLong.Contains(e.Dir + "\u0001" + e.Name);
                foreach (string w in words)
                {
                    Idea i;
                    if (!result.TryGetValue(w, out i)) { result[w] = i = new Idea { Word = w }; spell[w] = new Dictionary<string, int>(StringComparer.Ordinal); }
                    i.Names++;
                    if (tl) i.TooLong++;
                    Dictionary<string, int> s = spell[w];
                    int n;
                    s.TryGetValue(w, out n);
                    s[w] = n + 1;
                }
            }
            // angezeigt wird die häufigste Schreibweise
            foreach (Idea i in result.Values)
            {
                Dictionary<string, int> s = spell[i.Word];
                if (s.Count > 1) i.Word = s.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).First().Key;
            }
            return result;
        }

        // ---------- Ablage ----------
        /// <summary>Stand jeder gelesenen Wortdatei (Änderungszeit und Größe) – neu gelesen wird nur, was sich geändert hat.</summary>
        static readonly Dictionary<string, string> stamps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static string Stamp(string file)
        {
            var fi = new FileInfo(file);
            return fi.Exists ? fi.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) + "|" + fi.Length.ToString(CultureInfo.InvariantCulture) : "";
        }

        static string[] WordFiles() { return Directory.Exists(Dir()) ? Directory.GetFiles(Dir(), "*.words") : new string[0]; }

        static void EnsureLoaded()
        {
            if (folders != null) return;
            folders = new List<Folder>();
            stamps.Clear();
            try
            {
                foreach (string f in WordFiles())
                {
                    string st = Stamp(f);
                    Folder fo = ReadFolder(f);
                    if (fo != null) { folders.Add(fo); stamps[f] = st; }
                }
            }
            catch (Exception) { }
            DropNested();
        }

        // ein Ordner, der in einem anderen gezählten liegt, zählt nicht (z. B. Datei eines anderen Programmfensters oder fehlgeschlagenes Löschen)
        static void DropNested()
        {
            foreach (Folder f in folders.Where(f => folders.Any(g => g != f && IsUnder(f.Info.Root, g.Info.Root))).ToList()) DeleteFolder(f);
        }

        // Stand der Platte nachziehen (andere Programmfenster schreiben in denselben Ordner): nur neue, geänderte und gelöschte Dateien.
        // Im Testlauf ohne Schreiben gilt der Speicher.
        static void Fresh()
        {
            if (Settings.ReadOnly || folders == null) { EnsureLoaded(); return; }
            try
            {
                string[] files = WordFiles();
                var present = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
                foreach (Folder f in folders.Where(f => !present.Contains(f.File)).ToList()) { folders.Remove(f); stamps.Remove(f.File); }
                var byFile = folders.ToDictionary(f => f.File, StringComparer.OrdinalIgnoreCase);
                foreach (string file in files)
                {
                    string st = Stamp(file), old;
                    Folder cur;
                    byFile.TryGetValue(file, out cur);
                    if (cur != null && stamps.TryGetValue(file, out old) && old == st) continue;
                    Folder fo = ReadFolder(file);
                    if (cur != null) folders.Remove(cur);
                    if (fo != null) { folders.Add(fo); stamps[file] = st; } else stamps.Remove(file);
                }
            }
            catch (Exception) { folders = null; EnsureLoaded(); return; }
            DropNested();
        }

        // herausgenommene Ordner: Wurzel TAB Zeitpunkt (Ticks); sie kommen erst durch neues Einlesen zurück
        const string RemovedFile = "herausgenommen.txt";

        static Dictionary<string, DateTime> ReadRemoved()
        {
            var r = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string f = Path.Combine(Dir(), RemovedFile);
                if (File.Exists(f))
                    foreach (string line in File.ReadAllLines(f, Encoding.UTF8))
                    {
                        string[] p = line.Split('\t');
                        long t;
                        if (p.Length >= 2 && long.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out t)) r[Canon(p[0])] = new DateTime(t);
                    }
            }
            catch (Exception) { }
            return r;
        }

        static void WriteRemoved(Dictionary<string, DateTime> r)
        {
            if (Settings.ReadOnly) return;
            try
            {
                Directory.CreateDirectory(Dir());
                var sb = new StringBuilder();
                foreach (var kv in r) sb.Append(kv.Key).Append('\t').Append(kv.Value.Ticks.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                WriteAtomic(Path.Combine(Dir(), RemovedFile), sb.ToString());
                LastWriteError = null;
            }
            catch (Exception ex) { LastWriteError = ex.Message; }
        }

        static void WriteAtomic(string file, string text)
        {
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(file)) File.Delete(file);
            File.Move(tmp, file);
        }

        // Kopfzeile: Wurzel TAB Zeit (Ticks) TAB Anzahl Namen; danach je Wort: Wort TAB Namen TAB davon zu lang
        static Folder ReadFolder(string file)
        {
            try
            {
                FilesRead++;
                string[] lines = File.ReadAllLines(file, Encoding.UTF8);
                if (lines.Length == 0) return null;
                string[] h = lines[0].Split('\t');
                if (h.Length < 3) return null;
                var fo = new Folder { File = file, Words = new List<Idea>() };
                fo.Info = new FolderInfo { Root = h[0], Time = new DateTime(long.Parse(h[1], CultureInfo.InvariantCulture)), Names = int.Parse(h[2], CultureInfo.InvariantCulture) };
                for (int i = 1; i < lines.Length; i++)
                {
                    string[] p = lines[i].Split('\t');
                    if (p.Length < 3) continue;
                    fo.Words.Add(new Idea { Word = p[0], Names = int.Parse(p[1], CultureInfo.InvariantCulture), TooLong = int.Parse(p[2], CultureInfo.InvariantCulture) });
                }
                return fo;
            }
            catch (Exception) { return null; }
        }

        static void WriteFolder(Folder fo)
        {
            if (Settings.ReadOnly) return;
            try
            {
                Directory.CreateDirectory(Dir());
                var sb = new StringBuilder();
                sb.Append(fo.Info.Root).Append('\t').Append(fo.Info.Time.Ticks.ToString(CultureInfo.InvariantCulture)).Append('\t')
                  .Append(fo.Info.Names.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                foreach (Idea i in fo.Words)
                    sb.Append(i.Word).Append('\t').Append(i.Names.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(i.TooLong.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                WriteAtomic(fo.File, sb.ToString());
                stamps[fo.File] = Stamp(fo.File);   // die eigene Datei muss nicht neu gelesen werden
                LastWriteError = null;
            }
            catch (Exception ex) { LastWriteError = ex.Message; }
        }

        static void DeleteFolder(Folder fo)
        {
            folders.Remove(fo);
            stamps.Remove(fo.File);
            if (Settings.ReadOnly) return;
            try { if (File.Exists(fo.File)) File.Delete(fo.File); }
            catch (Exception ex) { LastWriteError = ex.Message; }
        }

        /// <summary>In diesem Programm geänderte, noch nicht gespeicherte Entscheidungen (Wörter).</summary>
        static readonly HashSet<string> pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // ok = false: Datei vorhanden, aber nicht lesbar – dann darf sie auch nicht überschrieben werden
        static Dictionary<string, Decision> ReadDecisions(out bool ok)
        {
            var r = new Dictionary<string, Decision>(StringComparer.OrdinalIgnoreCase);
            ok = true;
            try
            {
                string f = Path.Combine(Dir(), DecisionsFile);
                if (File.Exists(f))
                    foreach (string line in File.ReadAllLines(f, Encoding.UTF8))
                    {
                        string[] p = line.Split('\t');
                        if (p.Length < 4 || p[0].Length == 0) continue;
                        int o;
                        int.TryParse(p[3], out o);
                        r[p[0]] = new Decision { Rejected = p[1] == "1", Draft = p[2], Origin = (IdeaOrigin)o };
                    }
            }
            catch (Exception) { ok = false; }
            return r;
        }

        // Stand der Platte plus die eigenen, noch nicht gespeicherten Entscheidungen
        static Dictionary<string, Decision> Decisions()
        {
            if (decisions != null && Settings.ReadOnly) return decisions;
            bool ok;
            Dictionary<string, Decision> disk = ReadDecisions(out ok);
            if (!ok && decisions != null) return decisions;
            if (decisions != null)
                foreach (string w in pending) { Decision d; if (decisions.TryGetValue(w, out d)) disk[w] = d; }
            decisions = disk;
            return decisions;
        }

        static void SaveDecisions()
        {
            if (Settings.ReadOnly) return;
            try
            {
                bool ok;
                Dictionary<string, Decision> disk = ReadDecisions(out ok);
                if (!ok) return;   // nicht lesbar (z. B. gerade von einem anderen Fenster geöffnet): beim nächsten Speichern erneut
                foreach (string w in pending) { Decision d; if (decisions.TryGetValue(w, out d)) disk[w] = d; }
                Directory.CreateDirectory(Dir());
                var sb = new StringBuilder();
                foreach (var kv in disk)
                    if (kv.Value.Rejected || kv.Value.Draft.Length > 0)
                        sb.Append(kv.Key).Append('\t').Append(kv.Value.Rejected ? "1" : "0").Append('\t').Append(kv.Value.Draft.Replace("\t", " "))
                          .Append('\t').Append(((int)kv.Value.Origin).ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                WriteAtomic(Path.Combine(Dir(), DecisionsFile), sb.ToString());
                decisions = disk;
                pending.Clear();
                LastWriteError = null;
            }
            catch (Exception ex) { LastWriteError = ex.Message; }
        }

        // ---------- öffentliche Schnittstelle ----------

        /// <summary>Zählt die Wörter eines eingelesenen Ordners und ersetzt dessen bisherige Zahlen (aufgerufen nach jedem Speichern einer Befundliste).</summary>
        public static void Update(string root, Scanner sc)
        {
            if (string.IsNullOrEmpty(root) || sc == null) return;
            bool indexed = sc.Index != null && sc.Index.Entries.Count > 0;
            // ohne Verzeichnis ersatzweise die Befunde – je Name einmal, auch wenn er mehrere Befunde hat
            List<MetaIndex.Entry> entries = indexed ? sc.Index.Entries
                : sc.Recs.GroupBy(r => r.Dir + "\u0001" + r.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(g => new MetaIndex.Entry { Dir = g.First().Dir, Name = g.First().Name, IsDir = g.First().IsDir }).ToList();
            Dictionary<string, Idea> counted = Count(entries, sc.Recs);
            int names = entries.Count(e => !e.Junk);
            lock (sync)
            {
                Fresh();
                // liegt der Ordner in einem schon gezählten, bleibt es bei dessen Zahlen
                if (folders.Any(f => IsUnder(root, f.Info.Root))) return;
                foreach (Folder f in folders.Where(f => IsUnder(f.Info.Root, root) || Same(f.Info.Root, root)).ToList()) DeleteFolder(f);
                // neu eingelesen: ein früheres „Herausnehmen“ dieses Ordners (und der Ordner darin) gilt nicht mehr
                Dictionary<string, DateTime> removed = ReadRemoved();
                if (removed.Keys.Any(k => Same(k, root) || IsUnder(k, root)))
                {
                    foreach (string k in removed.Keys.Where(k => Same(k, root) || IsUnder(k, root)).ToList()) removed.Remove(k);
                    WriteRemoved(removed);
                }
                var fo = new Folder
                {
                    Info = new FolderInfo { Root = Canon(root), Time = DateTime.Now, Names = names },
                    File = Path.Combine(Dir(), ScanCache.Hash(Canon(root)) + ".words"),
                    Words = counted.Values.OrderBy(i => i.Word, StringComparer.Ordinal).ToList(),
                };
                folders.Add(fo);
                WriteFolder(fo);
            }
        }

        /// <summary>Nimmt einen Ordner aus der Zählung heraus – bis er neu eingelesen wird.</summary>
        public static void Remove(string root)
        {
            lock (sync)
            {
                Fresh();
                foreach (Folder f in folders.Where(f => Same(f.Info.Root, root)).ToList()) DeleteFolder(f);
                Dictionary<string, DateTime> removed = ReadRemoved();
                removed[Canon(root)] = DateTime.Now;
                WriteRemoved(removed);
            }
        }

        public static List<FolderInfo> Folders()
        {
            lock (sync)
            {
                Fresh();
                return folders.Select(f => f.Info).OrderBy(i => i.Root, StringComparer.CurrentCultureIgnoreCase).ToList();
            }
        }

        /// <summary>
        /// Wertet gespeicherte Befundlisten aus, für deren Ordner es noch keine Zählung gibt (z. B. aus der Zeit vor dem Ideenspeicher).
        /// Herausgenommene Ordner bleiben draußen, solange ihre Befundliste nicht neuer ist als das Herausnehmen.
        /// </summary>
        public static void FillFromCaches()
        {
            List<KeyValuePair<string, DateTime>> roots = ScanCache.RootTimes();
            Dictionary<string, DateTime> removed;
            lock (sync) removed = ReadRemoved();
            foreach (var rt in roots)
            {
                string root = rt.Key;
                DateTime when;
                if (removed.TryGetValue(Canon(root), out when) && rt.Value <= when) continue;
                lock (sync)
                {
                    Fresh();
                    if (folders.Any(f => Same(f.Info.Root, root) || IsUnder(root, f.Info.Root))) continue;
                }
                CachedScan cs = ScanCache.Load(root, true);
                if (cs != null && cs.Scan != null) Update(root, cs.Scan);
            }
        }

        /// <summary>Alle Ideen über alle gezählten Ordner; ohne Wörter, die schon als Langform in der Liste stehen.</summary>
        public static List<Idea> Ideas(List<AbbrEntry> list, bool showRejected)
        {
            var known = new HashSet<string>((list ?? new List<AbbrEntry>()).Select(e => (e.Long ?? "").Trim()), StringComparer.OrdinalIgnoreCase);
            var sum = new Dictionary<string, Idea>(StringComparer.OrdinalIgnoreCase);
            var best = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            lock (sync)
            {
                Fresh();
                Dictionary<string, Decision> dec = Decisions();
                foreach (Folder f in folders)
                    foreach (Idea w in f.Words)
                    {
                        if (known.Contains(w.Word)) continue;
                        Idea i;
                        if (!sum.TryGetValue(w.Word, out i)) { sum[w.Word] = i = new Idea { Word = w.Word }; best[w.Word] = -1; }
                        i.Names += w.Names;
                        i.TooLong += w.TooLong;
                        // Schreibweise aus dem Ordner, in dem das Wort am häufigsten vorkommt
                        if (w.Names > best[w.Word]) { best[w.Word] = w.Names; i.Word = w.Word; }
                    }
                foreach (Idea i in sum.Values)
                {
                    Decision d;
                    if (dec.TryGetValue(i.Word, out d)) { i.Rejected = d.Rejected; i.Draft = d.Draft; i.Origin = d.Origin; }
                }
            }
            return sum.Values.Where(i => showRejected || !i.Rejected)
                .OrderByDescending(i => i.TooLong).ThenByDescending(i => i.Names).ThenBy(i => i.Word, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Wort verwerfen (z. B. Kunden- und Firmennamen) oder wieder zulassen.</summary>
        public static void Reject(string word, bool on)
        {
            lock (sync)
            {
                Decision d;
                if (!Decisions().TryGetValue(word, out d)) decisions[word] = d = new Decision();
                d.Rejected = on;
                pending.Add(word);
                SaveDecisions();
            }
        }

        /// <summary>Vorschlag (Entwurf) für ein Wort merken – von Hand oder von der KI.</summary>
        public static void SetDraft(string word, string draft, IdeaOrigin origin)
        {
            lock (sync)
            {
                Decision d;
                if (!Decisions().TryGetValue(word, out d)) decisions[word] = d = new Decision();
                d.Draft = (draft ?? "").Trim();
                d.Origin = d.Draft.Length == 0 ? IdeaOrigin.None : origin;
                pending.Add(word);
                SaveDecisions();
            }
        }

        /// <summary>Verwirft die zwischengespeicherten Daten; beim nächsten Zugriff wird neu gelesen.</summary>
        public static void Reload()
        {
            lock (sync) { folders = null; decisions = null; pending.Clear(); }
        }
    }
}
