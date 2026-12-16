using System;
using System.Collections.Generic;
using System.IO;

namespace Aitri.Resilienz
{
    /// <summary>Zustand eines Eintrags der Vergleichsansicht (Spec 5.7). Als Unterschied zählen nur OnlySource, OnlyTarget
    /// und Different; Excluded, OnlineOnly und Unread werden gezeigt, aber nicht gezählt.</summary>
    public enum TargetCompareState
    {
        Same,
        OnlySource,
        OnlyTarget,
        Different,
        /// <summary>Nur am Ziel und von einer Regel des Auftrags ausgeschlossen (Muster, Systemmüll, beim Einlesen übersprungene
        /// Verknüpfung) – bleibt nach AN-06 dort.</summary>
        Excluded,
        /// <summary>Nur-online-Platzhalter der Quelle, nicht gelesen.</summary>
        OnlineOnly,
        /// <summary>Am Ziel in einem Ordner, der sich in der Quelle nicht lesen ließ – gilt nicht als „nur am Ziel“.</summary>
        Unread,
    }

    /// <summary>Ein Eintrag (eine Zeile beider Panels) der Vergleichsansicht.</summary>
    public sealed class CompareEntry
    {
        /// <summary>Name (Schreibweise der Quelle, wenn es den Eintrag dort gibt).</summary>
        public string Name;
        /// <summary>Pfad in der Ansicht: "&lt;Quellname&gt;/…" mit '/'.</summary>
        public string Rel;
        public bool IsDir;
        /// <summary>Gibt es den Eintrag in der Quelle bzw. am Ziel? Ordner: Dateien darunter (die Quellen der Wurzel immer,
        /// sofern lesbar).</summary>
        public bool InSource, InTarget;
        public TargetCompareState State;
        /// <summary>Größe und Änderungszeit (FILETIME UTC) in der Quelle bzw. am Ziel; nur bei Dateien.</summary>
        public long SrcSize, SrcTime, DstSize, DstTime;
        /// <summary>Ordner: Zahl der Unterschiede (Dateien nur Quelle, nur Ziel, verschieden) darunter; Dateien: 0.</summary>
        public int Diffs;
    }

    /// <summary>„Kopie holen“: rclone ist fertig, aber das lokale Ablegen ist gescheitert, nachdem schon Placed Dateien abgelegt
    /// waren – jede vollständig (M1: die Meldung darf dann nicht „nichts abgelegt“ sagen).</summary>
    public sealed class FetchIncompleteException : IOException
    {
        public int Placed { get; }
        public FetchIncompleteException(string message, int placed, Exception inner) : base(message, inner) { Placed = placed; }
    }

    /// <summary>Ergebnis eines Vergleichs: eine Momentaufnahme. Zähler zählen Dateien.</summary>
    public sealed class CompareResult
    {
        /// <summary>Beginn des Einlesens.</summary>
        public DateTime Taken;
        public int Same, OnlySource, OnlyTarget, Different;
        /// <summary>Nicht als Unterschied gezählt.</summary>
        public int Excluded, OnlineOnly, Unread;
        /// <summary>Nicht lesbare Ordner der Quelle, doppelte Namen am Ziel.</summary>
        public List<string> Warnings = new List<string>();

        // Ordner ("" = Wurzel mit den Quellordnern) → seine Einträge, sortiert
        internal readonly Dictionary<string, List<CompareEntry>> Dirs = new Dictionary<string, List<CompareEntry>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Zahl der Unterschiede insgesamt.</summary>
        public int Diffs { get { return OnlySource + OnlyTarget + Different; } }

        /// <summary>Einträge eines Ordners (rel mit '/', "" = Wurzel mit den Quellordnern in der Reihenfolge des Auftrags),
        /// Ordner zuerst; ohne Groß-/Kleinschreibung. Unbekannter Ordner: leer.</summary>
        public List<CompareEntry> Dir(string rel)
        {
            List<CompareEntry> l;
            return Dirs.TryGetValue(TargetCompare.Norm(rel), out l) ? new List<CompareEntry>(l) : new List<CompareEntry>();
        }

        /// <summary>Gibt es diesen Ordner im Ergebnis?</summary>
        public bool HasDir(string rel) { return Dirs.ContainsKey(TargetCompare.Norm(rel)); }

        /// <summary>Eintrag unter rel oder null.</summary>
        public CompareEntry Find(string rel)
        {
            rel = TargetCompare.Norm(rel);
            int i = rel.LastIndexOf('/');
            List<CompareEntry> l;
            if (rel.Length == 0 || !Dirs.TryGetValue(i < 0 ? "" : rel.Substring(0, i), out l)) return null;
            string name = rel.Substring(i + 1);
            foreach (var e in l) if (string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)) return e;
            return null;
        }

        /// <summary>Wie viele Dateien (und Bytes) „Kopie holen“ für diese Einträge des Ordners baseRel vom Ziel holen würde.</summary>
        public void Fetchable(string baseRel, IEnumerable<string> names, out int files, out long bytes)
        {
            files = 0; bytes = 0;
            baseRel = TargetCompare.Norm(baseRel);
            foreach (var n in names)
            {
                var e = Find(baseRel.Length == 0 ? n : baseRel + "/" + n);
                if (e != null) Count(e, ref files, ref bytes);
            }
        }

        void Count(CompareEntry e, ref int files, ref long bytes)
        {
            if (!e.InTarget) return;
            if (!e.IsDir) { files++; bytes += e.DstSize; return; }
            List<CompareEntry> l;
            if (Dirs.TryGetValue(e.Rel, out l)) foreach (var k in l) Count(k, ref files, ref bytes);
        }
    }

    /// <summary>
    /// Vergleichsansicht Quelle ↔ Ziel (Spec 5.7), ohne Oberfläche: liest die Quellen wie der Lauf (SourceScan, Ausschlüsse,
    /// Platzhalter, nicht lesbare Ordner) und je Quelle ihren Teil am Ziel mit genau einer rekursiven Auflistung (TargetFs) –
    /// bei Zeitreise "aktuell/&lt;Quellname&gt;", beim Spiegel "&lt;Quellname&gt;"; versionen, _archivemanager, LIESMICH.txt und
    /// die Verwaltungsdatei des Spiegels liegen außerhalb und kommen nie vor. Verglichen wird nach Größe und Änderungszeit
    /// mit der Toleranz des Laufs (BackupRunner.SameVersion), ohne Inhaltsvergleich.
    ///
    /// Liest nur: Am Ziel und in den Quellen wird nichts geschrieben. „Kopie holen“ (Fetch) schreibt ausschließlich in einen
    /// gewählten lokalen Ordner außerhalb der Quellen und des Ziels (CheckFetchDir) und überschreibt dort nie etwas.
    /// Run und Fetch halten die Benutzersperre (BackupRunLock) vom Anfang bis zum Ende; hält sie ein Lauf, scheitern sie sofort
    /// (TargetException mit BackupStatus.BackupRunningText), ohne rclone aufzurufen.
    /// </summary>
    public static class TargetCompare
    {
        /// <summary>Anfang des Namens des temporären Ordners, den Fetch im gewählten Ordner anlegt und am Ende wieder entfernt.</summary>
        internal const string TempPrefix = @".ArchiveManager-holen-";

        /// <summary>Teil des Ziels, der zu einer Quelle gehört (relativ zur Zielwurzel, '/'): Zeitreise "aktuell/&lt;Name&gt;",
        /// Spiegel "&lt;Name&gt;". Verschlüsselte Ziele haben nichts Lesbares am Ziel: NotSupportedException.</summary>
        public static string TargetDir(BackupTarget t, BackupSource s)
        {
            switch (t.Mode)
            {
                case StoreMode.Mirror: return s.Name;
                case StoreMode.TimeTravel: return TargetLayout.Current + "/" + s.Name;
                default: throw new NotSupportedException(@"Kein Vergleich für StoreMode " + t.Mode);
            }
        }

        // ---------- Einlesen ----------

        /// <summary>Liest Quellen und Ziel und vergleicht sie. Hält die Benutzersperre bis zum Ende. Abbrechen über p.Cancel
        /// (OperationCanceledException). Fehler am Ziel: TargetException mit der erkannten Fehlerart (Anmeldung …).</summary>
        public static CompareResult Run(BackupJob job, BackupTarget t, Progress p)
        {
            if (t.Mode == StoreMode.Encrypted) throw new NotSupportedException(@"Kein Vergleich für StoreMode " + t.Mode);
            if (p == null) p = new Progress();
            DateTime taken = DateTime.Now;
            job = Prepared(job);
            // Jeder Quellname muss ein einzelner Ordnername sein (R26) – sonst läge sein Teil am Ziel woanders
            string bad = BackupRunner.InvalidSourceName(job);
            if (bad != null) throw new TargetException(bad, RcloneProblem.None);

            using (Lock())
            {
                var fs = Open(t, p);
                p.Text = L.T("Prüfe das Ziel …");
                var check = fs.Check();
                if (!check.Ok) throw new TargetException(check.Message, check.Problem);

                // Quellen wie BackupRunner.ScanSources: gleiche Regeln, gleicher Testhaken; nicht lesbare Quellen und Ordner
                // werden genannt, ihre Einträge am Ziel gelten nicht als „nur am Ziel“
                var warnings = new List<string>();
                var sc = BackupRunner.ScanSources(job, new Dictionary<string, IndexEntry>(), p, warnings, false);
                var rules = sc.Rules;
                var src = sc.Now;
                var unreadable = new List<string>();
                var skipped = new List<string>();
                foreach (var s in sc.Sources)
                {
                    if (!s.Readable) { unreadable.Add(s.Name + "/"); continue; }
                    foreach (var u in s.Unreadable) unreadable.Add(s.Name + "/" + u);
                    foreach (var x in s.Skipped) skipped.Add(s.Name + "/" + x);
                }
                var online = new List<string>();
                foreach (var n in src) if (n.Online) online.Add(n.Rel);

                // Ziel: je Quelle genau eine rekursive Auflistung ihres Teils. Halbe Dateien eines abgebrochenen Laufs
                // (*.csam-partial, I5) sind kein Inhalt des Ziels; der nächste Lauf räumt sie weg.
                var dst = new Dictionary<string, TargetEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var s in job.Sources)
                {
                    string dir = TargetDir(t, s);
                    p.Text = L.F("Lese Ziel: {0} …", fs.Display(dir));
                    foreach (var kv in fs.List(dir, true))
                        if (kv.Value.IsDir || !kv.Key.EndsWith(BackupRunner.PartialSuffix, StringComparison.OrdinalIgnoreCase))
                            dst[s.Name + "/" + kv.Key] = kv.Value;
                    foreach (var d in fs.Duplicates) warnings.Add(L.F("Am Ziel gibt es diesen Namen mehrfach: {0}", dir + "/" + d));
                }

                var names = new List<string>();
                foreach (var s in job.Sources) names.Add(s.Name);
                var r = Build(src, online, unreadable, dst, rules, names, skipped);
                r.Taken = taken;
                r.Warnings = warnings;
                return r;
            }
        }

        // Benutzersperre für Einlesen und Kopie holen; hält sie ein Lauf: Meldung, kein rclone-Aufruf
        static IDisposable Lock()
        {
            var l = BackupRunLock.TryAcquire();
            if (l == null) throw new TargetException(BackupStatus.BackupRunningText, RcloneProblem.None);
            return l;
        }

        // Zugriff aufs Ziel wie im Lauf: Cloud-Ziel ohne nutzbare Anmeldung (Kennwort nicht lesbar, Konto fehlt in der
        // Konfiguration) → „Anmeldung fehlt“; rclone mit der Konfiguration des Ziels und dem Testhaken des Laufs.
        static TargetFs Open(BackupTarget t, Progress p)
        {
            Rclone rc;
            var fs = BackupRunner.OpenTarget(t, p, out rc);
            if (fs == null) throw new TargetException(RcloneErrors.MissingText(t.Kind), RcloneProblem.AuthExpired);
            return fs;
        }

        /// <summary>I3: Auftrag und Ziel, wie sie jetzt gespeichert sind, per Id – nachgeschlagen über <paramref name="lookup"/> (Id des
        /// Auftrags → der gespeicherte Auftrag im Kern oder null; ai.TRI: aus dem JobStore, nie aus jobs.json). Die Vergleichsansicht ist
        /// nicht modal – der Auftrag kann inzwischen bearbeitet oder gelöscht sein; sie schlägt ihn deshalb vor jedem Einlesen, Holen und
        /// Einreihen hier neu nach. null (und target null), wenn es den Auftrag oder das Ziel nicht mehr gibt; sind die Aufträge nicht
        /// lesbar, die Ausnahme des Nachschlagens.</summary>
        public static BackupJob Stored(Func<string, BackupJob> lookup, string jobId, string targetId, out BackupTarget target)
        {
            if (lookup == null) throw new ArgumentNullException(nameof(lookup));
            target = null;
            var j = lookup(jobId);
            if (j == null || !string.Equals(j.Id, jobId, StringComparison.OrdinalIgnoreCase)) return null;
            target = j.Targets.Find(x => string.Equals(x.Id, targetId, StringComparison.OrdinalIgnoreCase));
            return target == null ? null : j;
        }

        // Quelle ohne Namen (von Hand angelegter Auftrag): Namen wie beim Laden vergeben, an einer Kopie
        static BackupJob Prepared(BackupJob job)
        {
            if (!job.Sources.Exists(s => string.IsNullOrEmpty(s.Name))) return job;
            var c = job.Clone();
            BackupJobStore.Normalize(c);
            return c;
        }

        // ---------- Einteilen ----------

        sealed class Node
        {
            public readonly CompareEntry E = new CompareEntry();
            public Dictionary<string, Node> Kids;   // null: Datei
            public bool SrcFile, DstFile, Online, JobSource;
            public int Order = int.MaxValue;       // Wurzel: Reihenfolge der Quellen im Auftrag
        }

        internal static CompareResult Build(List<IndexEntry> src, List<string> online, List<string> unreadable,
            Dictionary<string, TargetEntry> dst, ExcludeRules rules)
        {
            return Build(src, online, unreadable, dst, rules, null, null);
        }

        /// <summary>
        /// Teilt ein. src: Dateien der Quellen (Rel "&lt;Quellname&gt;/…"; Online = Platzhalter); online: weitere Platzhalter
        /// (Rel); unreadable: nicht lesbare Ordner ("&lt;Quellname&gt;/…/", "&lt;Quellname&gt;/" = die ganze Quelle); dst: Dateien
        /// am Ziel, Schlüssel "&lt;Quellname&gt;/…" (Ordner werden übergangen – Ordner ergeben sich aus ihren Dateien, leere
        /// Ordner zählen nicht); rules: Ausschlüsse des Auftrags; sources: Namen der Quellen in der Reihenfolge des Auftrags
        /// (sie stehen immer in der Wurzel); skipped: beim Einlesen übersprungene Pfade ("&lt;Quellname&gt;/…", Ordner mit '/').
        /// </summary>
        internal static CompareResult Build(List<IndexEntry> src, List<string> online, List<string> unreadable,
            Dictionary<string, TargetEntry> dst, ExcludeRules rules, IEnumerable<string> sources, IEnumerable<string> skipped)
        {
            var r = new CompareResult();
            var root = new Node { Kids = Kids() };
            int order = 0;
            if (sources != null)
                foreach (var n in sources)
                {
                    var q = Child(root, n);
                    if (q.Kids == null) q.Kids = Kids();
                    q.JobSource = true;
                    q.Order = order++;
                }
            if (src != null)
                foreach (var e in src)
                {
                    var n = Get(root, e.Rel);
                    if (n == null) continue;
                    n.SrcFile = true;
                    n.E.SrcSize = e.Size;
                    n.E.SrcTime = e.WriteTime;
                    if (e.Online) n.Online = true;
                }
            if (online != null)
                foreach (var rel in online)
                {
                    var n = Get(root, rel);
                    if (n == null) continue;
                    n.SrcFile = true;
                    n.Online = true;
                }
            if (dst != null)
                foreach (var kv in dst)
                {
                    if (kv.Value == null || kv.Value.IsDir) continue;
                    var n = Get(root, kv.Key);
                    if (n == null) continue;
                    n.DstFile = true;
                    n.E.DstSize = kv.Value.Size;
                    n.E.DstTime = kv.Value.WriteTime;
                }

            var ctx = new Ctx(unreadable, skipped, rules ?? new ExcludeRules(null, false, null));
            foreach (var k in root.Kids.Values) Visit(k, r, ctx);
            Flatten(root, "", r);
            return r;
        }

        static Dictionary<string, Node> Kids() { return new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase); }

        static Node Child(Node parent, string name)
        {
            Node n;
            if (parent.Kids.TryGetValue(name, out n)) return n;
            n = new Node();
            n.E.Name = name;
            n.E.Rel = parent.E.Rel == null ? name : parent.E.Rel + "/" + name;
            parent.Kids[name] = n;
            return n;
        }

        // Knoten zu rel ("Quelle/a/b.txt"), Ordner auf dem Weg werden angelegt; null bei leerem Pfad
        static Node Get(Node root, string rel)
        {
            string[] parts = Norm(rel).Split('/');
            if (parts.Length == 0 || parts[0].Length == 0) return null;
            Node n = root;
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].Length == 0) return null;
                if (n.Kids == null) n.Kids = Kids();   // Datei auf der einen, Ordner auf der anderen Seite
                n = Child(n, parts[i]);
            }
            return n;
        }

        // Nachschlagen beim Einteilen: nicht lesbare Ordner, übersprungene Pfade und Ausschlussregeln (je Ordner einmal)
        sealed class Ctx
        {
            readonly List<string> unread = new List<string>();
            readonly HashSet<string> skippedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            readonly List<string> skippedDirs = new List<string>();
            readonly ExcludeRules rules;
            readonly Dictionary<string, bool> dirExcluded = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

            public Ctx(IEnumerable<string> unreadable, IEnumerable<string> skipped, ExcludeRules rules)
            {
                this.rules = rules;
                if (unreadable != null) foreach (var u in unreadable) if (Norm(u).Length > 0) unread.Add(Norm(u) + "/");
                if (skipped != null)
                    foreach (var s in skipped)
                    {
                        if (string.IsNullOrEmpty(s)) continue;
                        if (s.EndsWith("/")) skippedDirs.Add(Norm(s) + "/");
                        else skippedFiles.Add(Norm(s));
                    }
            }

            // Liegt rel (Datei oder Ordner) in einem nicht lesbaren Ordner der Quelle (oder ist es einer)?
            public bool Unread(string rel)
            {
                string r = rel + "/";
                foreach (var u in unread) if (r.StartsWith(u, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }

            // Hätte der Lauf rel übergangen? Ausschlussmuster und Systemmüll (für rel und jeden Ordner darüber, relativ zur
            // Quelle wie beim Einlesen) sowie beim Einlesen übersprungene Pfade.
            public bool Excluded(string rel, bool isDir)
            {
                if (!isDir && skippedFiles.Contains(rel)) return true;
                string r = rel + "/";
                foreach (var d in skippedDirs) if (r.StartsWith(d, StringComparison.OrdinalIgnoreCase)) return true;
                int first = rel.IndexOf('/');
                if (first < 0) return false;   // die Quelle selbst
                string inner = rel.Substring(first + 1);
                int i = inner.IndexOf('/');
                while (i >= 0)
                {
                    if (DirExcluded(inner.Substring(0, i))) return true;
                    i = inner.IndexOf('/', i + 1);
                }
                return isDir ? DirExcluded(inner) : rules.Matches(inner, false, null);
            }

            bool DirExcluded(string inner)
            {
                bool x;
                if (!dirExcluded.TryGetValue(inner, out x)) { x = rules.Matches(inner, true, null); dirExcluded[inner] = x; }
                return x;
            }
        }

        // Stellt Zustand, Seiten und Unterschiede eines Knotens (und darunter) fest und zählt die Dateien.
        // Rückgabe: Unterschiede in diesem Knoten und darunter.
        static int Visit(Node n, CompareResult r, Ctx c)
        {
            var e = n.E;
            if (n.Kids == null)
            {
                e.IsDir = false;
                e.InSource = n.SrcFile;
                e.InTarget = n.DstFile;
                if (n.Online) { e.State = TargetCompareState.OnlineOnly; r.OnlineOnly++; return 0; }
                if (n.SrcFile && n.DstFile)
                {
                    if (BackupRunner.SameVersion(e.SrcSize, e.SrcTime, e.DstSize, e.DstTime)) { e.State = TargetCompareState.Same; r.Same++; return 0; }
                    e.State = TargetCompareState.Different; r.Different++; return 1;
                }
                if (n.SrcFile) { e.State = TargetCompareState.OnlySource; r.OnlySource++; return 1; }
                if (c.Unread(e.Rel)) { e.State = TargetCompareState.Unread; r.Unread++; return 0; }
                if (c.Excluded(e.Rel, false)) { e.State = TargetCompareState.Excluded; r.Excluded++; return 0; }
                e.State = TargetCompareState.OnlyTarget; r.OnlyTarget++; return 1;
            }

            int below = 0;
            bool srcBelow = false, dstBelow = false;
            TargetCompareState? quiet = null;   // gezeigte, aber nicht gezählte Zustände darunter (für einseitige Ordner)
            foreach (var k in n.Kids.Values)
            {
                below += Visit(k, r, c);
                srcBelow |= k.E.InSource;
                dstBelow |= k.E.InTarget;
                quiet = Quieter(quiet, k.E.State);
            }
            e.IsDir = true;
            e.InSource = srcBelow || n.SrcFile || (n.JobSource && !c.Unread(e.Rel));
            e.InTarget = dstBelow || n.DstFile;
            int own = 0;
            // eine Datei auf der einen, ein Ordner auf der anderen Seite: verschieden
            if (n.SrcFile || n.DstFile) { own = 1; r.Different++; }
            e.Diffs = below + own;
            if (own > 0) e.State = TargetCompareState.Different;
            else if (e.InSource && e.InTarget || n.Kids.Count == 0) e.State = TargetCompareState.Same;   // auch: leere Quelle, am Ziel nichts
            else if (e.InSource) e.State = below > 0 || quiet == null ? TargetCompareState.OnlySource : quiet.Value;
            else if (e.InTarget)
                e.State = c.Unread(e.Rel) ? TargetCompareState.Unread : c.Excluded(e.Rel, true) ? TargetCompareState.Excluded
                    : below > 0 || quiet == null ? TargetCompareState.OnlyTarget : quiet.Value;
            else e.State = TargetCompareState.Same;   // leere Quelle, am Ziel nichts
            return e.Diffs;
        }

        // Rangfolge der nicht gezählten Zustände: nicht lesbar vor ausgeschlossen vor nur online
        static TargetCompareState? Quieter(TargetCompareState? have, TargetCompareState s)
        {
            int Rank(TargetCompareState x) { return x == TargetCompareState.Unread ? 3 : x == TargetCompareState.Excluded ? 2 : x == TargetCompareState.OnlineOnly ? 1 : 0; }
            if (Rank(s) == 0) return have;
            return have == null || Rank(s) > Rank(have.Value) ? s : have;
        }

        static void Flatten(Node dir, string rel, CompareResult r)
        {
            var l = new List<Node>(dir.Kids.Values);
            l.Sort((a, b) =>
            {
                if (a.Order != b.Order) return a.Order.CompareTo(b.Order);
                bool da = a.Kids != null, db = b.Kids != null;
                if (da != db) return da ? -1 : 1;
                int x = string.Compare(a.E.Name, b.E.Name, StringComparison.CurrentCultureIgnoreCase);
                return x != 0 ? x : string.CompareOrdinal(a.E.Name, b.E.Name);
            });
            var entries = new List<CompareEntry>(l.Count);
            foreach (var k in l) entries.Add(k.E);
            r.Dirs[rel] = entries;
            foreach (var k in l) if (k.Kids != null) Flatten(k, k.E.Rel, r);
        }

        // ---------- Darstellung (Texte, Filter, Orte) ----------

        /// <summary>Wird der Eintrag gezeigt? „Alle“ zeigt alles, „Nur Unterschiede“ alles außer gleichen Dateien und Ordnern
        /// ohne Unterschiede darunter.</summary>
        public static bool Shown(CompareEntry e, bool all)
        {
            return all || e.State != TargetCompareState.Same || e.Diffs > 0;
        }

        /// <summary>Text der Spalte „Zustand“ im Panel der Quelle (target = false) bzw. des Ziels: steht auf der Seite, um die es
        /// geht (nur Quelle links, nur Ziel und ausgeschlossen rechts, Unterschiede eines Ordners auf der Seite mit dem Ordner).</summary>
        public static string StateText(CompareEntry e, bool target)
        {
            switch (e.State)
            {
                case TargetCompareState.OnlySource: return target ? "" : L.T("→ nur Quelle");
                case TargetCompareState.OnlyTarget: return target ? L.T("← nur Ziel") : "";
                case TargetCompareState.Excluded: return target ? L.T("⊘ ausgeschlossen") : "";
                case TargetCompareState.OnlineOnly: return target ? "" : L.T("☁ nur online");
                case TargetCompareState.Unread: return target ? L.T("⚠ Quelle nicht lesbar") : "";
                case TargetCompareState.Different:
                    if (e.IsDir) return target ? "" : DiffsText(e.Diffs);
                    return target ? "" : L.T("≠ verschieden");
                default:
                    if (e.IsDir) return e.Diffs > 0 && !target ? DiffsText(e.Diffs) : "";
                    return target ? "" : L.T("= gleich");
            }
        }

        static string DiffsText(int n)
        {
            return n == 1 ? L.T("⚠ 1 Unterschied") : L.F("⚠ {0} Unterschiede", n.ToString("N0"));
        }

        /// <summary>Zähler für die Fußzeile: „120 gleich · 1 nur Quelle · 1 nur Ziel · 4 verschieden“, dazu nicht gezählte
        /// Zustände, wenn es welche gibt.</summary>
        public static string Counts(CompareResult r)
        {
            var parts = new List<string>
            {
                L.F("{0} gleich", r.Same.ToString("N0")), L.F("{0} nur Quelle", r.OnlySource.ToString("N0")),
                L.F("{0} nur Ziel", r.OnlyTarget.ToString("N0")), L.F("{0} verschieden", r.Different.ToString("N0")),
            };
            if (r.Excluded > 0) parts.Add(L.F("{0} ausgeschlossen", r.Excluded.ToString("N0")));
            if (r.OnlineOnly > 0) parts.Add(L.F("{0} nur online", r.OnlineOnly.ToString("N0")));
            if (r.Unread > 0) parts.Add(L.F("{0} nicht gelesen", r.Unread.ToString("N0")));
            return string.Join(" · ", parts);
        }

        /// <summary>Ort eines Ordners der Ansicht für die Kopfzeile eines Panels: Quelle als lokaler Pfad, Ziel wie
        /// TargetFs.Display (Cloud ohne Remote-Namen). Wurzel: Quelle "" (die Quellen des Auftrags), Ziel der Zielordner
        /// (bei Zeitreise "aktuell"). Ruft rclone nie auf.</summary>
        public static string Place(BackupJob job, BackupTarget t, string rel, bool target)
        {
            if (t.Mode == StoreMode.Encrypted) throw new NotSupportedException(@"Kein Vergleich für StoreMode " + t.Mode);
            rel = Norm(rel);
            var fs = new TargetFs(t, null);   // nur für Display, ohne rclone
            if (rel.Length == 0) return target ? fs.Display(t.Mode == StoreMode.Mirror ? "" : TargetLayout.Current) : "";
            int i = rel.IndexOf('/');
            string name = i < 0 ? rel : rel.Substring(0, i), rest = i < 0 ? "" : rel.Substring(i + 1);
            var s = job.Sources.Find(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (s == null) return "";
            if (target) return fs.Display(TargetDir(t, s) + (rest.Length > 0 ? "/" + rest : ""));
            string p = (s.Path ?? "").TrimEnd('\\', '/');
            return rest.Length == 0 ? p : Native.Join(p, rest.Replace('/', '\\'));
        }

        internal static string Norm(string rel)
        {
            return (rel ?? "").Replace('\\', '/').Trim('/');
        }

        // ---------- Kopie holen ----------

        /// <summary>Darf „Kopie holen“ in localDir schreiben? Nicht in einer Quelle des Auftrags und nicht im Ziel (lokal/Netz),
        /// auch nicht in einem Ordner, der eine Quelle oder das Ziel enthält (dort hinein geholte Ordner lägen sonst darin).
        /// Rückgabe: Meldung oder null. Ruft rclone nie auf; localDir muss noch nicht existieren.</summary>
        public static string CheckFetchDir(BackupJob job, BackupTarget t, string localDir)
        {
            string raw = (localDir ?? "").Trim();
            bool full = false;
            try { full = raw.Length > 0 && Path.IsPathFullyQualified(raw); } catch (Exception) { }
            if (!full) return L.T("Bitte einen vollständigen Ordnerpfad wählen.");
            string d = JobCheck.Canon(raw);
            foreach (var s in job.Sources)
            {
                string sp = JobCheck.Canon(s.Path);
                if (sp.Length == 0) continue;
                if (JobCheck.Inside(d, sp))
                    return L.F("Der Ordner liegt in der Quelle „{0}“. Kopien vom Ziel gehören nicht in eine Quelle – bitte einen Ordner außerhalb der Quellen und des Ziels wählen.", s.Path);
                if (JobCheck.Inside(sp, d))
                    return L.F("Der Ordner enthält die Quelle „{0}“. Bitte einen Ordner außerhalb der Quellen und des Ziels wählen, am besten einen neuen, leeren Ordner.", s.Path);
            }
            if (!t.IsCloud)
            {
                string tp = JobCheck.Canon(t.Path);
                if (tp.Length > 0 && JobCheck.Inside(d, tp))
                    return L.F("Der Ordner liegt im Ziel „{0}“. Bitte einen Ordner außerhalb der Quellen und des Ziels wählen.", t.Path);
                if (tp.Length > 0 && JobCheck.Inside(tp, d))
                    return L.F("Der Ordner enthält das Ziel „{0}“. Bitte einen Ordner außerhalb der Quellen und des Ziels wählen, am besten einen neuen, leeren Ordner.", t.Path);
            }
            return null;
        }

        /// <summary>
        /// Holt Dateien und Ordner des Ziels in localDir: rels sind Namen bzw. Pfade relativ zum Ordner baseRel der Ansicht
        /// ("" = Wurzel mit den Quellordnern; Ordner samt allem darunter, Groß-/Kleinschreibung egal); die Ordnerstruktur ab
        /// baseRel bleibt erhalten. Rückgabe: Zahl der abgelegten Dateien.
        ///
        /// Ablauf: CheckFetchDir (sonst TargetException), Benutzersperre, dann genau ein rclone-Aufruf – copy von der Zielwurzel
        /// mit einem Filter (je Eintrag die Datei und alles darunter; ein Filter statt --files-from-raw, weil eine Dateiliste
        /// weder Ordner noch --ignore-case kennt) in einen temporären Unterordner von localDir. Erst wenn rclone vollständig
        /// fertig ist, werden die Dateien lokal an ihren Platz verschoben (gleiches Laufwerk: Umbenennen). Vorhandenes wird nie
        /// überschrieben: Datei „a.txt“ → „a (2).txt“ (3, …), Ordner, an dessen Stelle eine Datei liegt → „y (2)“; vorhandene
        /// Ordner werden zusammengeführt. Abbruch oder Fehler von rclone: nichts wird abgelegt. Der temporäre Ordner (samt
        /// .partial halber Übertragungen) wird in jedem Fall entfernt; scheitert erst das lokale Ablegen, bleiben die schon
        /// abgelegten Dateien – jede vollständig – liegen (FetchIncompleteException mit ihrer Zahl).
        /// </summary>
        public static int Fetch(BackupJob job, BackupTarget t, string baseRel, IEnumerable<string> rels, string localDir, Progress p)
        {
            if (p == null) p = new Progress();
            job = Prepared(job);
            string bad = CheckFetchDir(job, t, localDir) ?? BackupRunner.InvalidSourceName(job);
            if (bad != null) throw new TargetException(bad, RcloneProblem.None);
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(localDir.Trim()));
            baseRel = Norm(baseRel);
            if (!SafeRel(baseRel, true)) throw new ArgumentException(L.F("Ungültiger Pfad: {0}", baseRel));

            // Filter ab der Zielwurzel: je Eintrag die Datei und alles darunter
            var rules = new List<string>();
            foreach (var rel in rels)
            {
                string r = Norm(rel);
                if (!SafeRel(r, false)) throw new ArgumentException(L.F("Ungültiger Pfad: {0}", rel));
                string tp = TargetPath(job, t, baseRel.Length == 0 ? r : baseRel + "/" + r);
                if (tp == null) throw new ArgumentException(L.F("Diesen Ordner gibt es im Auftrag nicht: {0}", baseRel.Length == 0 ? r : baseRel + "/" + r));
                rules.Add("+ /" + TargetFs.Glob(tp));
                rules.Add("+ /" + TargetFs.Glob(tp) + "/**");
            }
            if (rules.Count == 0) return 0;
            rules.Add(@"- **");

            using (Lock())
            {
                var fs = Open(t, p);
                string from = fs.Address("");   // prüft die Zieladresse (nie rclone mit leerer Wurzel)
                int err;
                if (!Native.EnsureDir(root, out err))
                    throw new IOException(L.F("Der Ordner lässt sich nicht anlegen: {0} ({1})", root, Native.ErrText(err)));
                string tmp = Native.Join(root, TempPrefix + Guid.NewGuid().ToString("N"));
                try
                {
                    if (!Native.EnsureDir(tmp, out err))
                        throw new IOException(L.F("Der Ordner lässt sich nicht anlegen: {0} ({1})", tmp, Native.ErrText(err)));
                    p.Text = L.T("Hole Dateien vom Ziel …");
                    var res = TargetFs.WithList(rules, f => fs.Rc.Run(new List<string> { @"copy", from, tmp, @"--filter-from", f, @"--ignore-case" }, p));
                    if (res.ExitCode == -1 || p.Cancel) throw new OperationCanceledException();
                    if (res.ExitCode == 3) throw new TargetException(L.F("Zielordner fehlt oder ist nicht erreichbar: {0}", fs.Display("")), RcloneProblem.Unreachable);
                    if (res.ExitCode != 0)
                    {
                        var pr = RcloneErrors.Classify(res);
                        throw new TargetException(RcloneErrors.Describe(res, pr, t.Kind), pr);
                    }
                    return PutAll(job, t, tmp, root, baseRel);
                }
                finally { RemoveTemp(tmp); }
            }
        }

        // Ein Pfad aus Namen ohne "." und ".." (sonst landete eine Kopie außerhalb des gewählten Ordners); leer nur, wo erlaubt
        static bool SafeRel(string rel, bool emptyOk)
        {
            if (rel.Length == 0) return emptyOk;
            foreach (var part in rel.Split('/'))
                if (part.Trim().Trim('.').Trim().Length == 0) return false;   // leer, ".", "..", ". " …
            return true;
        }

        // Ansichtspfad "Quelle/…" → Pfad ab der Zielwurzel ("aktuell/Quelle/…" bzw. "Quelle/…"); null, wenn die Quelle fehlt
        static string TargetPath(BackupJob job, BackupTarget t, string rel)
        {
            int i = rel.IndexOf('/');
            string name = i < 0 ? rel : rel.Substring(0, i), rest = i < 0 ? "" : rel.Substring(i);
            var s = job.Sources.Find(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            return s == null ? null : TargetDir(t, s) + rest;
        }

        // Verschiebt die vollständig geholten Dateien aus tmp an ihren Platz unter root (Struktur ab baseRel). Zahl der Dateien.
        // Scheitert das Ablegen (IOException), meldet FetchIncompleteException, wie viele schon abgelegt sind (M1).
        static int PutAll(BackupJob job, BackupTarget t, string tmp, string root, string baseRel)
        {
            // Pfad ab der Zielwurzel → Ansichtspfad: je Quelle ihr Teil am Ziel
            var prefixes = new List<KeyValuePair<string, string>>();
            foreach (var s in job.Sources) prefixes.Add(new KeyValuePair<string, string>(TargetDir(t, s) + "/", s.Name + "/"));
            var dirs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "", root } };
            int n = 0;
            try
            {
                var files = new List<string>();
                Walk(tmp, "", files);
                foreach (var rel in files)
                {
                    string view = null;
                    foreach (var pf in prefixes)
                        if (rel.StartsWith(pf.Key, StringComparison.OrdinalIgnoreCase)) { view = pf.Value + rel.Substring(pf.Key.Length); break; }
                    if (view == null) continue;
                    string local;
                    if (baseRel.Length == 0) local = view;
                    else if (view.StartsWith(baseRel + "/", StringComparison.OrdinalIgnoreCase)) local = view.Substring(baseRel.Length + 1);
                    else continue;
                    int k = local.LastIndexOf('/');
                    string dir = LocalDir(k < 0 ? "" : local.Substring(0, k), dirs);
                    PutFile(Native.Join(tmp, rel.Replace('/', '\\')), dir, local.Substring(k + 1));
                    n++;
                }
            }
            catch (IOException ex) { throw new FetchIncompleteException(ex.Message, n, ex); }
            return n;
        }

        // Alle Dateien unter dir (relativ, '/'), in fester Reihenfolge
        static void Walk(string dir, string rel, List<string> files)
        {
            int err;
            var list = Native.List(dir, out err);
            if (err != 0) throw new IOException(L.F("Ordner nicht lesbar: {0} ({1})", dir, Native.ErrText(err)));
            list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            foreach (var fe in list)
            {
                string r = rel.Length == 0 ? fe.Name : rel + "/" + fe.Name;
                if (fe.IsDir) Walk(Native.Join(dir, fe.Name), r, files);
                else files.Add(r);
            }
        }

        // Lokaler Ordner zu einem Pfad unter root: vorhandene Ordner werden zusammengeführt; liegt dort eine Datei (oder eine
        // Verknüpfung, die woandershin zeigen könnte), bekommt der Ordner einen neuen Namen „y (2)“.
        static string LocalDir(string rel, Dictionary<string, string> dirs)
        {
            string d;
            if (dirs.TryGetValue(rel, out d)) return d;
            int k = rel.LastIndexOf('/');
            string parent = LocalDir(k < 0 ? "" : rel.Substring(0, k), dirs);
            string name = rel.Substring(k + 1);
            for (int i = 1; ; i++)
            {
                string cand = Native.Join(parent, i == 1 ? name : Numbered(name, i, true));
                uint attr; long size, wt; int err;
                if (Native.GetInfo(cand, out attr, out size, out wt, out err))
                {
                    if ((attr & 0x10) != 0 && (attr & 0x400) == 0) { d = cand; break; }
                    continue;
                }
                if (!Native.EnsureDir(cand, out err))
                {
                    if (err == 183) continue;   // gerade entstanden
                    throw new IOException(L.F("Der Ordner lässt sich nicht anlegen: {0} ({1})", cand, Native.ErrText(err)));
                }
                d = cand;
                break;
            }
            dirs[rel] = d;
            return d;
        }

        // Datei ablegen, nie überschreiben: MoveFileEx ohne Ersetzen scheitert, wenn der Name inzwischen vergeben ist
        static void PutFile(string from, string dir, string name)
        {
            for (int i = 1; ; i++)
            {
                string cand = Native.Join(dir, i == 1 ? name : Numbered(name, i, false));
                if (Native.Exists(cand)) continue;
                int err;
                if (Native.Move(from, cand, false, out err)) return;
                if (err == 80 || err == 183 || Native.Exists(cand)) continue;
                throw new IOException(L.F("Die Datei lässt sich nicht ablegen: {0} ({1})", cand, Native.ErrText(err)));
            }
        }

        /// <summary>„a.txt“ → „a (2).txt“, „LIES“ → „LIES (2)“, „.profil“ → „.profil (2)“; Ordner immer am Ende: „v1.2 (2)“.</summary>
        internal static string Numbered(string name, int i, bool isDir)
        {
            string suffix = " (" + i + ")";
            int dot = isDir ? -1 : name.LastIndexOf('.');
            return dot <= 0 ? name + suffix : name.Substring(0, dot) + suffix + name.Substring(dot);
        }

        // Temporären Ordner entfernen (auch halbe Übertragungen *.partial); ein kurz gesperrter Virenscanner darf es verzögern
        static void RemoveTemp(string tmp)
        {
            for (int i = 0; i < 5; i++)
            {
                int err;
                if (!Native.Exists(tmp) || Native.DeleteTree(tmp, out err)) return;
                System.Threading.Thread.Sleep(100);
            }
        }
    }
}
