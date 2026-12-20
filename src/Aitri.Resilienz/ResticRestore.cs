using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aitri.Resilienz
{
    /// <summary>
    /// Wiederherstellen aus einem verschlüsselten Ziel (Spec 4.9, U15), ohne Oberfläche: die Stände mit der Marke des Ziels, dann „alles“ oder
    /// eine Quelle eines Stands in einen neuen oder leeren Ordner außerhalb der Quellen und des Ziels. Die Ordnerstruktur ist die der Sicherung:
    /// restic legt unter dem gewählten Ordner das Laufwerk als ersten Ordner an („C\Daten\Docs\…“, <see cref="RestoredPath"/>).
    /// <para>Nie überschreiben: <see cref="Restore"/> prüft den Ordner unmittelbar vor dem Start erneut (<see cref="CheckDestination"/>) und
    /// ruft restic mit <c>--overwrite never</c> auf (F4) – füllt sich der Ordner zwischen Prüfung und Schreiben, bleibt Vorhandenes trotzdem
    /// unverändert. Am Ziel wird nichts geschrieben (restic liest nur; keine Schlüssel, kein „unlock“). Das Kennwort geht nur über die Umgebung
    /// an restic (<see cref="Restic"/>). Abbruch beendet restic; was schon geholt ist, bleibt liegen.</para>
    /// </summary>
    public static class ResticRestore
    {
        /// <summary>Nur für Tests: wird nach der letzten Prüfung des Ordners unmittelbar vor dem Start von restic aufgerufen. Statisch: Tests, die
        /// ihn setzen, gehören zur Sammlung „BackupPaths“.</summary>
        internal static Action TestBeforeRestore;

        /// <summary>Nur für Tests: zusätzliche Argumente für "restore" (z. B. --limit-download, damit das Holen lange genug dauert).</summary>
        internal static string[] TestRestoreArgs;

        /// <summary>Höchstens so viele Pfade je Stand in <see cref="SnapshotInfo.Paths"/>: Der Lauf übergibt restic eine Dateiliste, und restic nennt
        /// dann jede Datei als Pfad des Stands.</summary>
        public const int MaxPaths = 50;

        static readonly Regex SnapshotId = new Regex(@"\A[0-9a-fA-F]{8,64}\z", RegexOptions.CultureInvariant);

        /// <summary>Die Marke der Stände dieses Ziels: die gemerkte (Bindung), sonst die eigene des Jobs. Eine beschädigte Bindung ist kein
        /// „keine Bindung“: <see cref="TargetException"/> mit ihrem Text.</summary>
        static string TagOf(BackupJob job, BackupTarget t)
        {
            RepoBinding b;
            try { b = ResticRepo.ReadBinding(job.Id, t.Id); }
            catch (BindingDamagedException ex) { throw new TargetException(ex.Message, RcloneProblem.None); }
            return b != null && !string.IsNullOrEmpty(b.Tag) ? b.Tag : ResticRepo.DefaultTag(job);
        }

        static void Encrypted(BackupJob job, BackupTarget t)
        {
            if (job == null) throw new ArgumentNullException(@"job");
            if (t == null) throw new ArgumentNullException(@"t");
            if (t.Mode != StoreMode.Encrypted) throw new NotSupportedException(@"Wiederherstellen nur aus verschlüsselten Zielen, nicht " + t.Mode);
        }

        /// <summary>
        /// Die Stände mit der Marke des Ziels, neueste zuerst (ein Aufruf "snapshots --tag"). Stände anderer Jobs im selben Repository fehlen. Pfade:
        /// die ersten <see cref="MaxPaths"/>. Fehler von restic: <see cref="ResticException"/> mit fertigem Text (abgebrochen: Problem Cancelled).
        /// </summary>
        public static IReadOnlyList<SnapshotInfo> Snapshots(BackupJob job, BackupTarget t, string password, Progress p)
        {
            Encrypted(job, t);
            string tag = TagOf(job, t);
            ResticResult r = ResticRepo.Call(t, password, p ?? new Progress(), null, @"snapshots", @"--tag", tag);
            var list = new List<SnapshotInfo>();
            try
            {
                using (var doc = JsonDocument.Parse(r.StdOut.Trim().Length == 0 ? @"[]" : r.StdOut))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException();
                    foreach (var e in doc.RootElement.EnumerateArray())
                    {
                        string id = Str(e, @"id");
                        if (!SnapshotId.IsMatch(id)) continue;
                        DateTime time = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
                        if (DateTimeOffset.TryParse(Str(e, @"time"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto)) time = dto.UtcDateTime;
                        var paths = new List<string>();
                        if (e.TryGetProperty(@"paths", out var ps) && ps.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var x in ps.EnumerateArray())
                            {
                                if (paths.Count >= MaxPaths) break;
                                if (x.ValueKind == JsonValueKind.String) paths.Add(x.GetString());
                            }
                        }
                        list.Add(new SnapshotInfo(id, time, Str(e, @"hostname"), paths));
                    }
                }
            }
            catch (JsonException)
            {
                throw new ResticException(L.F("Die Antwort der Sicherung am Ziel ist nicht lesbar: {0}", ResticErrors.Detail(r)), ResticProblem.None, RcloneProblem.None);
            }
            return list.OrderByDescending(s => s.TimeUtc).ThenBy(s => s.Id, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// Darf das Wiederherstellen in <paramref name="dir"/> schreiben? Regeln von „Kopie holen“ (<see cref="TargetCompare.CheckFetchDir"/>:
        /// vollständiger Pfad, nicht in oder über einer Quelle, nicht in oder über dem Ziel), dazu: den Ordner gibt es noch nicht, oder er ist leer.
        /// Rückgabe: Grund oder null. Ruft restic nie auf, schreibt nichts.
        /// </summary>
        public static string CheckDestination(BackupJob job, BackupTarget t, string dir)
        {
            Encrypted(job, t);
            string bad = TargetCompare.CheckFetchDir(job, t, dir);
            if (bad != null) return bad;
            string d = Path.GetFullPath(dir.Trim());
            try
            {
                if (File.Exists(d)) return L.F("An dieser Stelle liegt eine Datei: {0}. Bitte einen neuen oder leeren Ordner wählen.", d);
                if (!Directory.Exists(d)) return null;
                using (var e = Directory.EnumerateFileSystemEntries(d).GetEnumerator())
                    if (e.MoveNext()) return L.F("Der Ordner ist nicht leer: {0}. Wiederhergestellt wird nur in einen neuen oder leeren Ordner – so wird nichts überschrieben.", d);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return L.F("Der Ordner lässt sich nicht lesen: {0} ({1})", d, ex.Message);
            }
            return null;
        }

        /// <summary>
        /// Holt den Stand <paramref name="snapshotId"/> – ganz oder nur die Quelle <paramref name="includePath"/> (ein Pfad aus den Quellen des
        /// Jobs) – nach <paramref name="dir"/>. Prüft den Ordner unmittelbar davor erneut (<see cref="CheckDestination"/>; sonst
        /// <see cref="TargetException"/>, restic startet nicht) und überschreibt nie (--overwrite never). Rückgabe: Zahl der Dateien in den
        /// Ordnern der geholten Quellen. Nicht wiederherstellbare Einzelheiten (restic meldet Fehler, hat aber geholt) kommen nach <paramref name="warnings"/>, sonst
        /// mit in die Ausnahme. Eine Quelle, von der der Stand nichts enthält: <see cref="TargetException"/> (kein „fertig“ mit 0 Dateien).
        /// Abbruch: <see cref="OperationCanceledException"/>, Geholtes bleibt. Fehler von restic: <see cref="ResticException"/>. Alles holen über
        /// mehrere Laufwerke (mit <paramref name="warnings"/>): Ein Laufwerk, das in den Pfaden des Stands nicht vorkommt, wird ausgelassen und als
        /// „kam später dazu“ gemeldet; scheitert der Aufruf eines Laufwerks aus einem anderen Grund, steht der Text von restic als Hinweis da und
        /// die übrigen werden geholt (gesperrt, falsches Kennwort, Zeitgrenze, nicht gestartet: sofort die Ausnahme).
        /// <para>Je Laufwerk bzw. Netzfreigabe ein Aufruf "restore &lt;Stand&gt;:/&lt;Laufwerk&gt;" in den Unterordner gleichen Namens: restic 0.20.0
        /// kann einen Stand mit einer Netzfreigabe als oberstem Eintrag ("\\server\freigabe") nicht als Ganzes holen („invalid child node name“),
        /// den Teilbaum darunter schon (mit restic geprüft). Eine Quelle wählt --iinclude mit dem Pfad im Teilbaum: ohne Rücksicht auf
        /// Groß-/Kleinschreibung (Windows), Musterzeichen ([, *, ?) als Zeichenklasse maskiert ("Fotos [2020]").</para>
        /// </summary>
        public static int Restore(BackupJob job, BackupTarget t, string password, string snapshotId, string includePath, string dir, Progress p,
            List<string> warnings = null)
        {
            Encrypted(job, t);
            if (p == null) p = new Progress();
            if (string.IsNullOrEmpty(snapshotId) || !SnapshotId.IsMatch(snapshotId))
                throw new ArgumentException(L.F("Ungültige Kennung eines Stands: {0}", snapshotId ?? ""), @"snapshotId");
            BackupSource only = null;
            if (!string.IsNullOrWhiteSpace(includePath))
            {
                only = job.Sources.Find(s => string.Equals(JobCheck.Canon(s.Path), JobCheck.Canon(includePath), StringComparison.OrdinalIgnoreCase));
                if (only == null) throw new ArgumentException(L.F("Diese Quelle gehört nicht zum Job: {0}", includePath), @"includePath");
            }
            // je Laufwerk bzw. Freigabe ein Aufruf; die Quellen darin für die Ordner über ihnen (Gerüst)
            var volumes = new List<KeyValuePair<SourceVolume, List<string>>>();
            foreach (var s in only != null ? new List<BackupSource> { only } : job.Sources)
            {
                SourceVolume v = Locate(s.Path);
                var group = volumes.Find(x => string.Equals(x.Key.Subtree, v.Subtree, StringComparison.OrdinalIgnoreCase));
                if (group.Key == null) volumes.Add(group = new KeyValuePair<SourceVolume, List<string>>(v, new List<string>()));
                group.Value.Add(v.Rel);
            }

            // unmittelbar vor dem Start erneut: ein inzwischen gefüllter Ordner wird abgelehnt, ohne restic
            string bad = CheckDestination(job, t, dir);
            if (bad != null) throw new TargetException(bad, RcloneProblem.None);
            string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir.Trim()));
            if (p.Cancel) throw new OperationCanceledException();
            TestBeforeRestore?.Invoke();

            // alles holen über mehrere Laufwerke: welche kommen im Stand überhaupt vor? Aus den Pfaden des Stands (vor dem Holen, nicht aus einer
            // Fehlermeldung) – ein Laufwerk, das dort fehlt, wird ausgelassen und als „kam später dazu“ gemeldet
            if (only == null && volumes.Count > 1 && warnings != null)
            {
                HashSet<string> present;
                try { present = SnapshotVolumes(t, password, snapshotId, p); }
                catch (ResticException ex) when (ex.Problem == ResticProblem.Cancelled) { throw new OperationCanceledException(); }
                DropAbsent(volumes, present, warnings);
            }

            ResticException firstFailure = null;
            int found = 0;
            foreach (var group in volumes)
            {
                SourceVolume v = group.Key;
                var args = new List<string> { @"restore", snapshotId + @":" + v.Subtree, @"--target", Path.Combine(target, v.Folder), @"--overwrite", @"never" };
                if (only != null && v.Rel.Length > 0) { args.Add(@"--iinclude"); args.Add(Escape(v.Rel)); }
                var extra = TestRestoreArgs;
                if (extra != null) args.AddRange(extra);
                p.Text = L.T("Hole Dateien aus der verschlüsselten Sicherung …");
                // "restore" gehört zu den langen Befehlen (Gesamtgrenze eine Woche). Mit --json und RESTIC_PROGRESS_FPS meldet restic 0.20.0 auch beim
                // Holen mehrmals je Sekunde eine Statuszeile (mit restic geprüft) – die Grenze ohne Ausgabe (30 Minuten) trifft nur einen hängenden Aufruf.
                ResticResult r = ResticRepo.New(t, password).Run(args, p);
                if (r.ExitCode == -1) throw new OperationCanceledException();
                if (r.ExitCode == 0)
                {
                    found++;
                    continue;
                }
                if (r.ExitCode == 1 && r.FailedPaths.Count > 0 && !Fatal(r))
                {
                    // Fehler einzelner Einträge: restic hat geholt, was ging. Zeitstempel und Merkmale der Ordner über den Quellen (z. B. ein
                    // schreibgeschützter Benutzerordner) zählen nicht: Sie sind nur das Gerüst der Struktur.
                    found++;
                    var real = r.Errors.Where(e => !AboutScaffold(e, group.Value) && !e.StartsWith(@"Fatal: There were", StringComparison.Ordinal)).ToList();
                    if (real.Count > 0 && warnings == null) throw ResticRepo.Error(r, t);
                    if (warnings != null) warnings.AddRange(real);
                    continue;
                }
                // der ganze Aufruf ist gescheitert. Gesperrt, falsches Kennwort, Zeitgrenze, nicht gestartet: für alle Laufwerke gleich – sofort mit
                // diesem Grund. Sonst (holt alles über mehrere Laufwerke): dieses Laufwerk mit dem Text von restic als Hinweis, die übrigen holen.
                ResticException ex = ResticRepo.Error(r, t);
                if (only != null || volumes.Count == 1 || warnings == null || ex.Problem != ResticProblem.None) throw ex;
                firstFailure = firstFailure ?? ex;
                warnings.Add(L.F("„{0}“ wurde nicht wiederhergestellt: {1}", v.Shown, ex.Message));
            }
            if (found == 0 && firstFailure != null) throw firstFailure;
            int n = CountRestored(target, only != null ? [only.Path] : job.Sources.Select(s => s.Path));
            // eine Quelle, von der im Stand nichts liegt (später hinzugekommen, Name nicht gefunden): kein „fertig“ mit 0 Dateien
            if (only != null && n == 0)
                throw new TargetException(L.F("Der gewählte Stand enthält keine Dateien der Quelle „{0}“ – es wurde nichts wiederhergestellt. Vielleicht kam die Quelle erst nach diesem Stand zum Job.", only.Path), RcloneProblem.None);
            return n;
        }

        /// <summary>Die Laufwerke bzw. Freigaben (<see cref="SourceVolume.Subtree"/>), die in den Pfaden des Stands vorkommen ("snapshots &lt;Stand&gt;").
        /// Fehler von restic: <see cref="ResticException"/>; ein nicht lesbarer Pfad zählt nicht.</summary>
        static HashSet<string> SnapshotVolumes(BackupTarget t, string password, string snapshotId, Progress p)
        {
            ResticResult r = ResticRepo.Call(t, password, p, null, @"snapshots", snapshotId);
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var doc = JsonDocument.Parse(r.StdOut.Trim().Length == 0 ? @"[]" : r.StdOut))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException();
                    foreach (var e in doc.RootElement.EnumerateArray())
                        if (e.TryGetProperty(@"paths", out var ps) && ps.ValueKind == JsonValueKind.Array)
                            foreach (var x in ps.EnumerateArray())
                            {
                                if (x.ValueKind != JsonValueKind.String) continue;
                                try { set.Add(Locate(x.GetString()).Subtree); }
                                catch (ArgumentException) { /* kein Laufwerks- oder Netzpfad: zählt nicht */ }
                            }
                }
            }
            catch (JsonException)
            {
                throw new ResticException(L.F("Die Antwort der Sicherung am Ziel ist nicht lesbar: {0}", ResticErrors.Detail(r)), ResticProblem.None, RcloneProblem.None);
            }
            return set;

        }

        /// <summary>Wo restic einen Pfad unter Windows führt (<see cref="SourceVolumes.Locate"/> – dieselbe Regel für Dialog und Notfallblatt).</summary>
        internal static SourceVolume Locate(string windowsPath) => SourceVolumes.Locate(windowsPath);

        /// <summary>Ein Pfad als Muster für --iinclude: [, * und ? als Zeichenklasse ("[[]"), damit ein Ordnername wie „Fotos [2020]“ sich selbst
        /// meint. Ein "\" ist unter Windows kein Maskierzeichen; "]" außerhalb einer Klasse steht für sich.</summary>
        internal static string Escape(string rel)
        {
            var sb = new System.Text.StringBuilder(rel.Length + 8);
            foreach (char c in rel)
            {
                if (c == '[' || c == '*' || c == '?') sb.Append('[').Append(c).Append(']');
                else sb.Append(c);
            }
            return sb.ToString();
        }

        // Eine Fehlermeldung zu einem Ordner, der nur über den Quellen liegt ("\Users" im Teilbaum "/C": Gerüst der Struktur, keine gesicherte Datei)?
        // rels: die Pfade der Quellen im Teilbaum ("/Users/…/Docs").
        static bool AboutScaffold(string error, List<string> rels)
        {
            int colon = error.IndexOf(@": ", StringComparison.Ordinal);
            if (colon <= 0) return false;
            string item = error.Substring(0, colon).Replace('\\', '/').TrimEnd('/');
            if (item.Length > 0 && item[0] != '/') return false;
            foreach (string rel in rels)
                if ((rel + "/").StartsWith(item + "/", StringComparison.OrdinalIgnoreCase) && rel.Length > item.Length) return true;
            return false;
        }

        /// <summary>Wo eine Quelle nach dem Wiederherstellen unter <paramref name="dir"/> liegt: das Laufwerk bzw. die Freigabe als erster Ordner
        /// ("&lt;dir&gt;\C\Daten\Docs", "&lt;dir&gt;\server\freigabe\Docs"); <see cref="SourceVolumes.RestoredPath"/>.</summary>
        public static string RestoredPath(string dir, string sourcePath) => SourceVolumes.RestoredPath(dir, sourcePath);

        /// <summary>
        /// Alles holen über mehrere Laufwerke: Laufwerke, die in den Pfaden des Stands (<paramref name="present"/>, leer = unbekannt) fehlen,
        /// auslassen und als „kam später dazu“ melden. Fehlen alle, gibt es nichts zu holen: <see cref="TargetException"/> statt „fertig“ mit
        /// 0 Dateien und nur Hinweisen (Nachprüfung T11).
        /// </summary>
        internal static void DropAbsent(List<KeyValuePair<SourceVolume, List<string>>> volumes, HashSet<string> present, List<string> warnings)
        {
            if (present.Count == 0) return;
            foreach (var group in volumes.Where(x => !present.Contains(x.Key.Subtree)).ToList())
            {
                warnings.Add(L.F("Der Stand enthält nichts von „{0}“ – vermutlich kam diese Quelle erst später zum Job.", group.Key.Shown));
                volumes.Remove(group);
            }
            if (volumes.Count == 0)
                throw new TargetException(L.T("Der gewählte Stand enthält nichts von den Quellen dieses Jobs – es wurde nichts wiederhergestellt. Vielleicht wurden die Quellen nach diesem Stand geändert."), RcloneProblem.None);
        }

        /// <summary>
        /// Endete ein Aufruf mit Fehlern einzelner Einträge (Rückgabewert 1) zusätzlich mit einem Abbruch (eine Meldung "exit_error" außer „There
        /// were N errors“, z. B. Laufwerk abgezogen)? Dann ist das Holen gescheitert, nicht „bis auf einige Einträge fertig“ (Review T11 M2).
        /// </summary>
        internal static bool Fatal(ResticResult r) => r.ExitErrors.Any(m => !ErrorCount.IsMatch(m ?? ""));

        // So endet restic 0.20.0 nach Fehlern einzelner Einträge: {"message_type":"exit_error","code":1,"message":"Fatal: There were 1 errors"}
        static readonly Regex ErrorCount = new Regex(@"^\s*(Fatal:\s*)?There were \d+ errors?\s*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        /// <summary>
        /// Die wiederhergestellten Dateien: gezählt nur in den Ordnern der geholten Quellen (<see cref="RestoredPath"/>, ein Ordner in einem
        /// anderen nur einmal) – nicht, was sonst im Zielordner liegt (Review T11 M5). Nicht lesbar: 0.
        /// </summary>
        static int CountRestored(string target, IEnumerable<string> sources)
        {
            var roots = new List<string>();
            foreach (string s in sources)
            {
                string d;
                try { d = Path.TrimEndingDirectorySeparator(RestoredPath(target, s)); }
                catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException) { continue; }
                roots.Add(d);
            }
            int n = 0;
            foreach (string d in roots.Distinct(StringComparer.OrdinalIgnoreCase))
                if (!roots.Any(o => d.Length > o.Length && d.StartsWith(o + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                    n += CountFiles(d);
            return n;
        }

        static int CountFiles(string dir)
        {
            try { return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, @"*", SearchOption.AllDirectories).Count() : 0; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return 0; }
        }

        static string Str(JsonElement e, string name)
        {
            return e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
        }
    }
}
