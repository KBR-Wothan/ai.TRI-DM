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
        /// <see cref="TargetException"/>, restic startet nicht) und überschreibt nie (--overwrite never). Rückgabe: Zahl der Dateien im Ordner
        /// danach. Nicht wiederherstellbare Einzelheiten (restic meldet Fehler, hat aber geholt) kommen nach <paramref name="warnings"/>, sonst
        /// mit in die Ausnahme. Abbruch: <see cref="OperationCanceledException"/>, Geholtes bleibt. Fehler von restic: <see cref="ResticException"/>.
        /// </summary>
        public static int Restore(BackupJob job, BackupTarget t, string password, string snapshotId, string includePath, string dir, Progress p,
            List<string> warnings = null)
        {
            Encrypted(job, t);
            if (p == null) p = new Progress();
            if (string.IsNullOrEmpty(snapshotId) || !SnapshotId.IsMatch(snapshotId))
                throw new ArgumentException(L.F("Ungültige Kennung eines Stands: {0}", snapshotId ?? ""), @"snapshotId");
            string include = null;
            if (!string.IsNullOrWhiteSpace(includePath))
            {
                BackupSource src = job.Sources.Find(s => string.Equals(JobCheck.Canon(s.Path), JobCheck.Canon(includePath), StringComparison.OrdinalIgnoreCase));
                if (src == null) throw new ArgumentException(L.F("Diese Quelle gehört nicht zum Job: {0}", includePath), @"includePath");
                include = ResticPath(src.Path);
            }

            // unmittelbar vor dem Start erneut: ein inzwischen gefüllter Ordner wird abgelehnt, ohne restic
            string bad = CheckDestination(job, t, dir);
            if (bad != null) throw new TargetException(bad, RcloneProblem.None);
            string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir.Trim()));
            if (p.Cancel) throw new OperationCanceledException();
            TestBeforeRestore?.Invoke();

            var args = new List<string> { @"restore", snapshotId, @"--target", target, @"--overwrite", @"never" };
            if (include != null) { args.Add(@"--include"); args.Add(include); }
            var extra = TestRestoreArgs;
            if (extra != null) args.AddRange(extra);
            p.Text = L.T("Hole Dateien aus der verschlüsselten Sicherung …");
            // "restore" gehört zu den langen Befehlen (Gesamtgrenze eine Woche). Mit --json und RESTIC_PROGRESS_FPS meldet restic 0.20.0 auch beim
            // Holen mehrmals je Sekunde eine Statuszeile (mit restic geprüft) – die Grenze ohne Ausgabe (30 Minuten) trifft nur einen hängenden Aufruf.
            ResticResult r = ResticRepo.New(t, password).Run(args, p);

            switch (r.ExitCode)
            {
                case 0: break;
                case -1: throw new OperationCanceledException();
                case 1:
                    {
                        // Fehler einzelner Einträge (JSON mit "item"): restic hat geholt, was ging. Ohne solche Einträge ist es ein Fehler des
                        // ganzen Aufrufs (Stand nicht gefunden …). Zeitstempel und Merkmale der Ordner über den Quellen (z. B. ein schreibgeschützter
                        // Benutzerordner) zählen nicht: Sie sind nur das Gerüst der Struktur.
                        if (r.FailedPaths.Count == 0) throw Failed(r, t);
                        var real = r.Errors.Where(e => !AboutScaffold(e, job) && !e.StartsWith(@"Fatal: There were", StringComparison.Ordinal)).ToList();
                        if (real.Count > 0 && warnings == null) throw Failed(r, t);
                        if (warnings != null) warnings.AddRange(real);
                        break;
                    }
                default: throw Failed(r, t);
            }
            return CountFiles(target);
        }

        static Exception Failed(ResticResult r, BackupTarget t)
        {
            var problem = ResticErrors.Classify(r);
            var transport = ResticErrors.Transport(r);
            string text;
            if (problem == ResticProblem.NotStarted) text = ResticErrors.Text(problem) + " " + ResticErrors.Detail(r);
            else if (problem != ResticProblem.None) text = ResticErrors.Text(problem);
            else if (transport != RcloneProblem.None) text = RcloneErrors.Text(transport, t.Kind) + " " + ResticErrors.Detail(r);
            else text = L.F("restic meldet einen Fehler ({0}): {1}", r.ExitCode, ResticErrors.Detail(r));
            return new ResticException(text, problem, transport);
        }

        // Eine Fehlermeldung zu einem Ordner, der nur über den Quellen liegt ("\C\Users": Gerüst der Struktur, keine gesicherte Datei)?
        static bool AboutScaffold(string error, BackupJob job)
        {
            int colon = error.IndexOf(@": ", StringComparison.Ordinal);
            if (colon <= 0) return false;
            string item = error.Substring(0, colon).Replace('\\', '/').TrimEnd('/');
            if (item.Length == 0 || item[0] != '/') return false;
            foreach (var s in job.Sources)
            {
                string sp = ResticPath(s.Path);
                if (sp.StartsWith(item + "/", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>Der Pfad, unter dem restic eine Datei oder einen Ordner führt: "C:\Daten\Docs" → "/C/Daten/Docs"; Netzpfad
        /// "\\server\freigabe\x" → "/server/freigabe/x" (wie restic ihn unter Windows ablegt, nicht mit echtem Netzpfad geprüft).</summary>
        internal static string ResticPath(string windowsPath)
        {
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(windowsPath));
            if (full.Length >= 2 && full[1] == ':' && char.IsLetter(full[0]))
                return @"/" + char.ToUpperInvariant(full[0]) + full.Substring(2).Replace('\\', '/');
            return @"/" + full.TrimStart('\\').Replace('\\', '/');
        }

        /// <summary>Wo eine Quelle nach dem Wiederherstellen unter <paramref name="dir"/> liegt: das Laufwerk als erster Ordner
        /// ("&lt;dir&gt;\C\Daten\Docs").</summary>
        public static string RestoredPath(string dir, string sourcePath)
        {
            string rel = ResticPath(sourcePath).TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            return Path.Combine(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir.Trim())), rel);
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
