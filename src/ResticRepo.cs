using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace ToxArchiv
{
    /// <summary>Was am Zielordner liegt: leer, ein restic-Repository, etwas anderes oder nicht erreichbar.</summary>
    public enum RepoPlace { Empty, Repository, Foreign, Unreachable }

    /// <summary>Die Zuordnung eines Ziels zu seinem Repository: dessen Kennung und die Marke der Stände dieses Auftrags.</summary>
    public sealed class RepoBinding { public string RepoId = ""; public string Tag = ""; }

    /// <summary>Stände einer Marke im Repository.</summary>
    public sealed class RepoInfo { public int Snapshots; public DateTime? Last; }

    /// <summary>Ein restic-Aufruf gegen das Repository ist gescheitert. Problem: Fehlerart nach Rückgabewert (None = sonstiger
    /// Fehler), Transport: Fehlerart des Übertragungswegs (Cloud). Die Meldung ist ein fertiger Text für den Benutzer.</summary>
    public sealed class ResticException : Exception
    {
        public ResticProblem Problem;
        public RcloneProblem Transport;
        public ResticException(string message, ResticProblem problem, RcloneProblem transport) : base(message)
        {
            Problem = problem;
            Transport = transport;
        }
    }

    /// <summary>
    /// Alles, was Lauf, Assistent und Kennwortwechsel über das restic-Repository an einem Ziel wissen müssen: erkennen, anlegen,
    /// öffnen, Marken und Stände, Schlüssel, Sperren und die Bindung des Ziels an sein Repository. Ohne Oberfläche.
    ///
    /// Das Kennwort geht nie als Argument an restic, nur über die Umgebung des Kindprozesses (<see cref="Restic"/>). Das neue
    /// Kennwort bei "key add" gibt es für restic 0.20.0 nur als Datei (--new-password-file) oder über die Standardeingabe: Es
    /// gibt keine zweite Umgebungsvariable dafür. Darum schreibt <see cref="AddKey"/> es als eine Zeile auf die Standardeingabe
    /// des Kindprozesses (Parameter stdin von Restic.Run); weder Datei noch Argument noch CallLog enthalten es. Siehe "Abweichungen"
    /// im Plan 2026-12-12-sicherung-stufe-3-verschluesselung.md.
    /// </summary>
    public static class ResticRepo
    {
        /// <summary>Nur für Tests: der Rechnername, den <see cref="Unlock"/> als „dieser Rechner“ ansieht (sonst der des Systems).</summary>
        internal static string OwnHost;

        /// <summary>Nur für Tests: wird mit jedem erzeugten Restic-Aufrufer aufgerufen (um CallLog und Ergebnisse zu prüfen).</summary>
        internal static Action<Restic> Created;

        static Restic New(BackupTarget t, string password)
        {
            var r = Restic.For(t, password);
            var hook = Created;
            if (hook != null) hook(r);
            return r;
        }

        /// <summary>Die Marke, mit der die Stände eines Auftrags gekennzeichnet sind, solange keine übernommen wurde.</summary>
        public static string DefaultTag(BackupJob job)
        {
            return "csam-" + job.Id;
        }

        // ---------- Erkennen ----------

        /// <summary>Was liegt am Ziel? Nur Lesen über rclone (TargetFs). Leerer Ordner: Empty; Datei "config" und Ordner "keys":
        /// Repository; alles andere, auch Sicherungen anderer Art (aktuell, versionen, Verwaltungsdateien): Foreign mit Text;
        /// nicht erreichbar (auch Cloud ohne nutzbare Anmeldung): Unreachable mit dem Text der Zielprüfung.</summary>
        public static RepoPlace Probe(BackupTarget t, Progress p, out string message)
        {
            message = "";
            Rclone rc;
            var fs = BackupRunner.OpenTarget(t, p, out rc);
            if (fs == null) { message = RcloneErrors.MissingText(t.Kind); return RepoPlace.Unreachable; }
            var check = fs.Check();
            if (!check.Ok) { message = check.Message; return RepoPlace.Unreachable; }
            Dictionary<string, TargetEntry> list;
            try { list = fs.List("", false); }
            catch (TargetException ex) { message = ex.Message; return RepoPlace.Unreachable; }
            if (list.Count == 0) return RepoPlace.Empty;
            TargetEntry cfg, keys;
            if (list.TryGetValue("config", out cfg) && !cfg.IsDir && list.TryGetValue("keys", out keys) && keys.IsDir)
                return RepoPlace.Repository;
            bool old = list.ContainsKey("aktuell") || list.ContainsKey("versionen") || list.ContainsKey("_archivemanager")
                || list.ContainsKey("_ArchiveManager-Spiegel.txt");
            message = old
                ? L.T("Im Zielordner liegt schon eine Sicherung ohne Verschlüsselung. Bitte einen leeren Ordner wählen.")
                : L.T("Der Zielordner ist nicht leer und enthält keine verschlüsselte Sicherung. Bitte einen leeren Ordner wählen.");
            return RepoPlace.Foreign;
        }

        // ---------- Anlegen und Öffnen ----------

        /// <summary>Legt am Ziel ein neues Repository an (der Aufrufer hat mit <see cref="Probe"/> geprüft, dass der Ordner leer
        /// ist und das Ziel keine gemerkte Kennung hat) und liefert dessen Kennung.</summary>
        public static string Init(BackupTarget t, string password, Progress p)
        {
            Call(t, password, p, null, "init");
            return Open(t, password, p);
        }

        /// <summary>Öffnet das Repository mit dem Kennwort und liefert dessen Kennung (Inhalt von "cat config").</summary>
        public static string Open(BackupTarget t, string password, Progress p)
        {
            var r = Call(t, password, p, null, "cat", "config");
            try
            {
                using (var doc = JsonDocument.Parse(r.StdOut))
                {
                    string id = doc.RootElement.TryGetProperty("id", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
                    if (!string.IsNullOrEmpty(id)) return id;
                }
            }
            catch (JsonException) { }
            throw new ResticException(L.F("Die Antwort der Sicherung am Ziel ist nicht lesbar: {0}", ResticErrors.Detail(r)), ResticProblem.None, RcloneProblem.None);
        }

        // ---------- Stände ----------

        /// <summary>Die verschiedenen Marken "csam-…" der vorhandenen Stände, sortiert.</summary>
        public static List<string> Tags(BackupTarget t, string password, Progress p)
        {
            var tags = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var s in Snapshots(t, password, p, null))
                foreach (string tag in s.Tags)
                    if (tag.StartsWith("csam-", StringComparison.Ordinal)) tags.Add(tag);
            return tags.ToList();
        }

        /// <summary>Anzahl und Zeit des letzten Stands mit dieser Marke.</summary>
        public static RepoInfo Info(BackupTarget t, string password, string tag, Progress p)
        {
            var info = new RepoInfo();
            foreach (var s in Snapshots(t, password, p, tag))
            {
                info.Snapshots++;
                if (s.Time.HasValue && (!info.Last.HasValue || s.Time.Value > info.Last.Value)) info.Last = s.Time;
            }
            return info;
        }

        sealed class Snap { public List<string> Tags = new List<string>(); public DateTime? Time; }

        static List<Snap> Snapshots(BackupTarget t, string password, Progress p, string tag)
        {
            var args = new List<string> { "snapshots" };
            if (!string.IsNullOrEmpty(tag)) { args.Add("--tag"); args.Add(tag); }
            var r = Call(t, password, p, null, args.ToArray());
            var list = new List<Snap>();
            try
            {
                using (var doc = JsonDocument.Parse(r.StdOut.Trim().Length == 0 ? "[]" : r.StdOut))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException();
                    foreach (var e in doc.RootElement.EnumerateArray())
                    {
                        var s = new Snap();
                        if (e.TryGetProperty("tags", out var tg) && tg.ValueKind == JsonValueKind.Array)
                            foreach (var x in tg.EnumerateArray())
                                if (x.ValueKind == JsonValueKind.String) s.Tags.Add(x.GetString());
                        if (e.TryGetProperty("time", out var tm) && tm.ValueKind == JsonValueKind.String
                            && DateTimeOffset.TryParse(tm.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto))
                            s.Time = dto.LocalDateTime;
                        list.Add(s);
                    }
                }
            }
            catch (JsonException)
            {
                throw new ResticException(L.F("Die Antwort der Sicherung am Ziel ist nicht lesbar: {0}", ResticErrors.Detail(r)), ResticProblem.None, RcloneProblem.None);
            }
            return list;
        }

        // ---------- Schlüssel ----------

        /// <summary>Fügt dem Repository einen Schlüssel mit dem neuen Kennwort hinzu (das bisherige bleibt gültig) und liefert
        /// dessen Kennung: die Schlüssel vor und nach dem Hinzufügen verglichen, weil restic die Kennung nicht verlässlich
        /// ausgibt. Das neue Kennwort geht über die Standardeingabe des Kindprozesses.</summary>
        public static string AddKey(BackupTarget t, string password, string newPassword, Progress p)
        {
            if (string.IsNullOrEmpty(newPassword) || newPassword.IndexOfAny(new[] { '\r', '\n' }) >= 0)
                throw new ArgumentException("Kennwort leer oder mit Zeilenumbruch", "newPassword");
            var before = new HashSet<string>(Keys(t, password, p).Select(k => k.Id), StringComparer.Ordinal);
            Call(t, password, p, newPassword + "\n", "key", "add");
            foreach (var k in Keys(t, password, p))
                if (!before.Contains(k.Id)) return k.Id;
            throw new ResticException(L.T("Der neue Schlüssel wurde nicht gefunden."), ResticProblem.None, RcloneProblem.None);
        }

        /// <summary>Kennung des Schlüssels, mit dem das Repository gerade geöffnet wurde (in "key list" mit current).</summary>
        public static string CurrentKey(BackupTarget t, string password, Progress p)
        {
            foreach (var k in Keys(t, password, p))
                if (k.Current) return k.Id;
            throw new ResticException(L.T("Der Schlüssel der Sicherung wurde nicht gefunden."), ResticProblem.None, RcloneProblem.None);
        }

        /// <summary>Entfernt einen Schlüssel; restic erlaubt nur einen anderen als den, mit dem geöffnet wurde.</summary>
        public static void RemoveKey(BackupTarget t, string password, string keyId, Progress p)
        {
            if (string.IsNullOrEmpty(keyId)) throw new ArgumentException("Schlüsselkennung fehlt", "keyId");
            Call(t, password, p, null, "key", "remove", keyId);
        }

        sealed class Key { public string Id = ""; public bool Current; }

        static List<Key> Keys(BackupTarget t, string password, Progress p)
        {
            var r = Call(t, password, p, null, "key", "list");
            var list = new List<Key>();
            try
            {
                using (var doc = JsonDocument.Parse(r.StdOut))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException();
                    foreach (var e in doc.RootElement.EnumerateArray())
                    {
                        var k = new Key();
                        if (e.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String) k.Id = id.GetString();
                        if (e.TryGetProperty("current", out var c) && c.ValueKind == JsonValueKind.True) k.Current = true;
                        if (k.Id.Length > 0) list.Add(k);
                    }
                }
            }
            catch (JsonException)
            {
                throw new ResticException(L.F("Die Antwort der Sicherung am Ziel ist nicht lesbar: {0}", ResticErrors.Detail(r)), ResticProblem.None, RcloneProblem.None);
            }
            return list;
        }

        // ---------- Sperren ----------

        /// <summary>Räumt Sperren ab, die ein hart beendeter Lauf zurückgelassen hat. Der Aufrufer hält die Sperre des Programms
        /// (RunLock): Es läuft kein restic von uns. restic selbst räumt unter Windows eine solche Sperre erst nach 30 Minuten ab
        /// (Abweichung 1 im Plan). Darum: Gibt es keine Sperre, geschieht nichts. Tragen alle den Rechnernamen dieses Rechners,
        /// stammen sie von uns und werden mit "unlock --remove-all" entfernt. Gehört auch nur eine zu einem anderen Rechner (oder
        /// ist sie nicht lesbar), läuft nur das gewöhnliche "unlock" (entfernt nur wirklich veraltete) und der Rest bleibt.</summary>
        public static void Unlock(BackupTarget t, string password, Progress p)
        {
            var ids = new List<string>();
            var list = Call(t, password, p, null, "list", "locks");
            foreach (string line in list.StdOut.Split('\n'))
            {
                string id = line.Trim();
                if (id.Length > 0) ids.Add(id);
            }
            if (ids.Count == 0) return;

            bool allOwn = true;
            foreach (string id in ids)
            {
                string host = LockHost(t, password, p, id);
                if (host == null || !IsOwnHost(host)) { allOwn = false; break; }
            }
            Call(t, password, p, null, allOwn ? new[] { "unlock", "--remove-all" } : new[] { "unlock" });
        }

        // Rechnername aus "cat lock <Kennung>"; null, wenn die Sperre nicht (mehr) lesbar ist
        static string LockHost(BackupTarget t, string password, Progress p, string id)
        {
            var r = New(t, password).Run(new[] { "cat", "lock", id }, p);
            if (r.ExitCode != 0) return null;
            try
            {
                using (var doc = JsonDocument.Parse(r.StdOut))
                    return doc.RootElement.TryGetProperty("hostname", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() : null;
            }
            catch (JsonException) { return null; }
        }

        // restic schreibt den Rechnernamen des Betriebssystems, nicht unbedingt in der Schreibweise von Environment.MachineName
        static bool IsOwnHost(string host)
        {
            string own = OwnHost;
            if (!string.IsNullOrEmpty(own)) return string.Equals(host, own, StringComparison.OrdinalIgnoreCase);
            if (string.Equals(host, Environment.MachineName, StringComparison.OrdinalIgnoreCase)) return true;
            try { return string.Equals(host, System.Net.Dns.GetHostName(), StringComparison.OrdinalIgnoreCase); }
            catch (Exception) { return false; }
        }

        // ---------- Bindung des Ziels an sein Repository ----------

        static string BindingFile(string jobId, string targetId) { return Path.Combine(BackupPaths.TargetState(jobId, targetId), "repo.txt"); }

        /// <summary>Kennung und Marke, die dieses Ziel gemerkt hat; null, wenn es noch keine gemerkt hat (Datei fehlt).</summary>
        public static RepoBinding ReadBinding(string jobId, string targetId)
        {
            string f = BindingFile(jobId, targetId);
            string[] lines;
            try { lines = File.ReadAllText(f, Encoding.UTF8).Split('\n'); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            return new RepoBinding
            {
                RepoId = lines.Length > 0 ? lines[0].Trim() : "",
                Tag = lines.Length > 1 ? lines[1].Trim() : ""
            };
        }

        /// <summary>Merkt Kennung (Zeile 1) und Marke (Zeile 2), atomar über eine Zwischendatei im selben Ordner.</summary>
        public static void WriteBinding(string jobId, string targetId, RepoBinding b)
        {
            if (b == null) throw new ArgumentNullException("b");
            string f = BindingFile(jobId, targetId);
            string tmp = f + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, (b.RepoId ?? "") + "\n" + (b.Tag ?? "") + "\n", new UTF8Encoding(false));
                File.Move(tmp, f, true);
            }
            catch (Exception)
            {
                try { File.Delete(tmp); } catch (Exception) { }
                throw;
            }
        }

        // ---------- Aufruf ----------

        // Ein restic-Aufruf; Rückgabewert ungleich 0 wird zur ResticException mit fertigem Text
        static ResticResult Call(BackupTarget t, string password, Progress p, string stdin, params string[] args)
        {
            var r = New(t, password).Run(args, p, stdin);
            if (r.ExitCode == 0) return r;
            var problem = ResticErrors.Classify(r);
            var transport = ResticErrors.Transport(r);
            string text;
            if (problem == ResticProblem.NotStarted) text = ResticErrors.Text(problem) + " " + ResticErrors.Detail(r);
            else if (problem != ResticProblem.None) text = ResticErrors.Text(problem);
            else if (transport != RcloneProblem.None) text = RcloneErrors.Text(transport, t.Kind) + " " + ResticErrors.Detail(r);
            else text = L.F("restic meldet einen Fehler ({0}): {1}", r.ExitCode, ResticErrors.Detail(r));
            throw new ResticException(text, problem, transport);
        }
    }
}
