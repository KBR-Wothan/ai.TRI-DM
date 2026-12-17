using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aitri.Resilienz
{
    /// <summary>Was am Zielordner liegt: leer, ein restic-Repository, etwas anderes oder nicht erreichbar.</summary>
    public enum RepoPlace { Empty, Repository, Foreign, Unreachable }

    /// <summary>Die Zuordnung eines Ziels zu seinem Repository: dessen Kennung und die Marke der Stände dieses Auftrags.</summary>
    public sealed class RepoBinding { public string RepoId = ""; public string Tag = ""; }

    /// <summary>Stände einer Marke im Repository.</summary>
    public sealed class RepoInfo { public int Snapshots; public DateTime? Last; }

    /// <summary>Die gemerkte Zuordnung eines Ziels zu seinem Repository (repo.txt) ist vorhanden, aber nicht lesbar als Bindung.</summary>
    public sealed class BindingDamagedException : Exception
    {
        public BindingDamagedException(string file)
            : base(L.F("Die gemerkte Verbindung dieses Ziels zu seiner Sicherung ist beschädigt: {0}", file)) { }
    }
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
    /// des Kindprozesses (Parameter stdin von Restic.Run); weder Datei noch Argument noch CallLog enthalten es.
    ///
    /// Übernommen aus ArchiveManager v1.9.0. Abweichungen: Marke neuer Stände „aitri-“ und die ersten 16 Hex-Zeichen der Job-Id;
    /// <see cref="Tags"/> nennt auch die Marken „csam-…“ des ArchiveManagers (eine dort angelegte Sicherung lässt sich
    /// verbinden); neutraler Name der Schlüsseldateien „aitri“. Namen wie v1.9.0: <see cref="Open"/> (öffnen und Kennung lesen)
    /// und <see cref="KeyIds"/> (Kennungen der Schlüssel).
    /// </summary>
    public static class ResticRepo
    {
        /// <summary>Vorsilbe der Marken, die ai.TRI an die Stände eines Jobs hängt.</summary>
        public const string TagPrefix = @"aitri-";

        /// <summary>Vorsilbe der Marken aus dem ArchiveManager (Sicherungen von dort lassen sich verbinden).</summary>
        public const string LegacyTagPrefix = @"csam-";

        /// <summary>Nur für Tests: wird mit jedem erzeugten Restic-Aufrufer aufgerufen (um CallLog und Ergebnisse zu prüfen).</summary>
        internal static Action<Restic> Created;

        /// <summary>Ein Restic-Aufrufer für das Ziel (auch für den Lauf, ResticRunner); ruft den Testhaken Created auf.</summary>
        internal static Restic New(BackupTarget t, string password)
        {
            var r = Restic.For(t, password);
            var hook = Created;
            if (hook != null) hook(r);
            return r;
        }

        /// <summary>Die Marke, mit der die Stände eines Auftrags gekennzeichnet sind, solange keine übernommen wurde: „aitri-“ und
        /// die ersten 16 Hex-Zeichen der Job-Id (klein; Bindestriche einer Guid zählen nicht).</summary>
        public static string DefaultTag(BackupJob job)
        {
            if (job == null) throw new ArgumentNullException(@"job");
            var hex = new StringBuilder();
            foreach (char c in job.Id ?? "")
            {
                if (!Uri.IsHexDigit(c)) continue;
                hex.Append(char.ToLowerInvariant(c));
                if (hex.Length == 16) break;
            }
            return TagPrefix + hex;
        }

        // ---------- Erkennen ----------

        /// <summary>Was liegt am Ziel? Nur Lesen über rclone (TargetFs). Leerer Ordner: Empty; Datei "config" und Ordner "keys":
        /// Repository; alles andere, auch Sicherungen anderer Art (aktuell, versionen, Verwaltungsdateien): Foreign mit Text;
        /// nicht erreichbar (auch Cloud ohne nutzbare Anmeldung): Unreachable mit dem Text der Zielprüfung.</summary>
        public static RepoPlace Probe(BackupTarget t, Progress p, out string message)
        {
            message = "";
            Rclone rc;
            TargetFs fs;
            // Konfiguration oder ihr Kennwort gerade nicht lesbar (gesperrt, Zugriff verweigert): nicht erreichbar, nichts ersetzt
            try { fs = BackupRunner.OpenTarget(t, p, out rc); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { message = ex.Message; return RepoPlace.Unreachable; }
            if (fs == null) { message = RcloneErrors.MissingText(t.Kind); return RepoPlace.Unreachable; }
            return Probe(fs, out message);
        }

        // Ordner eines restic-Repositorys neben "config"
        static readonly HashSet<string> Skeleton = new HashSet<string>(new[] { @"data", @"index", @"keys", @"locks", @"snapshots" }, StringComparer.Ordinal);

        /// <summary>Wie <see cref="Probe(BackupTarget, Progress, out string)"/> über einen schon geöffneten Zugang zum Ziel (der
        /// Zielassistent arbeitet auf einer Kopie der rclone-Konfiguration, TargetSetup.Probe).</summary>
        public static RepoPlace Probe(TargetFs fs, out string message)
        {
            message = "";
            var check = fs.Check();
            if (!check.Ok) { message = check.Message; return RepoPlace.Unreachable; }
            Dictionary<string, TargetEntry> list;
            try { list = fs.List("", false); }
            catch (TargetException ex) { message = ex.Message; return RepoPlace.Unreachable; }
            if (list.Count == 0) return RepoPlace.Empty;
            TargetEntry cfg, keys;
            if (list.TryGetValue(@"config", out cfg) && !cfg.IsDir && list.TryGetValue(@"keys", out keys) && keys.IsDir)
                return RepoPlace.Repository;
            // nur Ordner, wie "restic init" sie vor der Datei "config" anlegt: ein Anlegen wurde unterbrochen
            if (!list.ContainsKey(@"config") && list.All(e => e.Value.IsDir && Skeleton.Contains(e.Key)))
            {
                message = L.T("Das Anlegen der verschlüsselten Sicherung in diesem Ordner wurde unterbrochen. Bitte den Ordner leeren und erneut starten.");
                return RepoPlace.Foreign;
            }
            bool old = list.ContainsKey(TargetLayout.Current) || list.ContainsKey(TargetLayout.Versions) || list.ContainsKey(TargetLayout.Meta)
                || list.ContainsKey(TargetLayout.MirrorMarker);
            message = old
                ? L.T("Im Zielordner liegt schon eine Sicherung ohne Verschlüsselung. Bitte einen leeren Ordner wählen.")
                : L.T("Der Zielordner ist nicht leer und enthält keine verschlüsselte Sicherung. Bitte einen leeren Ordner wählen.");
            return RepoPlace.Foreign;
        }

        // ---------- Anlegen und Öffnen ----------

        /// <summary>Legt am Ziel ein neues Repository an (der Aufrufer hat mit <see cref="Probe"/> geprüft, dass der Ordner leer
        /// ist und das Ziel keine gemerkte Kennung hat) und liefert dessen Kennung. Ein Hinweis aus <see cref="Neutralize"/>
        /// geht verloren; der Lauf nimmt die Fassung mit warning.</summary>
        public static string Init(BackupTarget t, string password, Progress p)
        {
            string warning;
            return Init(t, password, p, out warning);
        }

        /// <summary>Wie <see cref="Init(BackupTarget, string, Progress)"/>. warning: null, oder ein Text, wenn der Schlüssel
        /// von "restic init" (er nennt Windows-Benutzer und Rechner im Klartext) nicht ersetzt werden konnte; das Repository
        /// ist trotzdem angelegt und mit dem Kennwort nutzbar.</summary>
        public static string Init(BackupTarget t, string password, Progress p, out string warning)
        {
            Call(t, password, p, null, @"init");
            string id = Open(t, password, p);
            warning = Neutralize(t, password, p);
            return id;
        }

        /// <summary>Benutzer- und Rechnername, die in den Schlüsseldateien am Ziel stehen. Diese Dateien sind unverschlüsselt
        /// (JSON mit username, hostname, created); restic füllt die beiden Namen sonst mit Windows-Benutzer und Rechnername.</summary>
        public const string NeutralName = @"aitri";

        // Den Schlüssel von "restic init" (Klartext-Namen, s. NeutralName) gegen einen gleichwertigen mit neutralen Namen und
        // demselben Kennwort tauschen: erst hinzufügen, dann den alten entfernen – nie bleibt das Repository ohne Schlüssel.
        // Entfernt wird mit --key-hint auf den neuen Schlüssel: Öffnet er nicht, nimmt restic den alten und verweigert dessen
        // Entfernen ("currently used"). Scheitert etwas, bleibt das Repository mit dem Kennwort nutzbar; zurück kommt ein Hinweis.
        static string Neutralize(BackupTarget t, string password, Progress p)
        {
            try
            {
                string original = CurrentKey(t, password, p);
                string neutral = AddKey(t, password, password, p);
                RemoveKey(t, password, original, p, neutral);
                return null;
            }
            catch (Exception ex) when (ex is ResticException || ex is ArgumentException)
            {
                return L.F("Die Sicherung ist angelegt, aber ihre Schlüsseldatei am Ziel nennt noch Windows-Benutzer und Rechnername im Klartext: {0}", ex.Message);
            }
        }

        /// <summary>Öffnet das Repository mit dem Kennwort und liefert dessen Kennung (Inhalt von "cat config").</summary>
        public static string Open(BackupTarget t, string password, Progress p)
        {
            var r = Call(t, password, p, null, @"cat", @"config");
            try
            {
                using (var doc = JsonDocument.Parse(r.StdOut))
                {
                    string id = doc.RootElement.TryGetProperty(@"id", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
                    if (!string.IsNullOrEmpty(id)) return id;
                }
            }
            catch (JsonException) { /* nicht lesbar: unten wie eine fehlende Kennung */ }
            throw new ResticException(L.F("Die Antwort der Sicherung am Ziel ist nicht lesbar: {0}", ResticErrors.Detail(r)), ResticProblem.None, RcloneProblem.None);
        }

        // ---------- Stände ----------

        /// <summary>Die verschiedenen Marken "aitri-…" (und "csam-…" aus dem ArchiveManager) der vorhandenen Stände, sortiert.</summary>
        public static List<string> Tags(BackupTarget t, string password, Progress p)
        {
            var tags = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var s in Snapshots(t, password, p, null))
                foreach (string tag in s.Tags)
                    if (tag.StartsWith(TagPrefix, StringComparison.Ordinal) || tag.StartsWith(LegacyTagPrefix, StringComparison.Ordinal)) tags.Add(tag);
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
            var args = new List<string> { @"snapshots" };
            if (!string.IsNullOrEmpty(tag)) { args.Add(@"--tag"); args.Add(tag); }
            var r = Call(t, password, p, null, args.ToArray());
            var list = new List<Snap>();
            try
            {
                using (var doc = JsonDocument.Parse(r.StdOut.Trim().Length == 0 ? @"[]" : r.StdOut))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException();
                    foreach (var e in doc.RootElement.EnumerateArray())
                    {
                        var s = new Snap();
                        if (e.TryGetProperty(@"tags", out var tg) && tg.ValueKind == JsonValueKind.Array)
                            foreach (var x in tg.EnumerateArray())
                                if (x.ValueKind == JsonValueKind.String) s.Tags.Add(x.GetString());
                        if (e.TryGetProperty(@"time", out var tm) && tm.ValueKind == JsonValueKind.String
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
        /// ausgibt. Das neue Kennwort geht über die Standardeingabe des Kindprozesses. Benutzer und Rechner der Schlüsseldatei
        /// sind immer <see cref="NeutralName"/>.</summary>
        public static string AddKey(BackupTarget t, string password, string newPassword, Progress p)
        {
            if (string.IsNullOrEmpty(newPassword) || newPassword.IndexOfAny(new[] { '\r', '\n' }) >= 0)
                throw new ArgumentException(@"Kennwort leer oder mit Zeilenumbruch", @"newPassword");
            var before = new HashSet<string>(Keys(t, password, p).Select(k => k.Id), StringComparer.Ordinal);
            Call(t, password, p, newPassword + "\n", @"key", @"add", @"--host", NeutralName, @"--user", NeutralName);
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

        /// <summary>Entfernt einen Schlüssel; restic erlaubt nur einen anderen als den, mit dem geöffnet wurde. hint: Kennung des
        /// Schlüssels, mit dem restic zuerst zu öffnen versucht (--key-hint), wenn mehrere zum Kennwort passen. "key remove"
        /// braucht eine exklusive Sperre: Die Sperre eines hart beendeten Laufs blockiert es (Rückgabewert 11), bis
        /// <see cref="Unlock"/> sie abgeräumt hat.</summary>
        public static void RemoveKey(BackupTarget t, string password, string keyId, Progress p, string hint = null)
        {
            if (string.IsNullOrEmpty(keyId)) throw new ArgumentException(@"Schlüsselkennung fehlt", @"keyId");
            if (string.IsNullOrEmpty(hint)) Call(t, password, p, null, @"key", @"remove", keyId);
            else Call(t, password, p, null, @"key", @"remove", keyId, @"--key-hint", hint);
        }

        /// <summary>Gibt es im Repository einen Schlüssel mit dieser Kennung (oder diesem Anfang einer Kennung)?</summary>
        public static bool HasKey(BackupTarget t, string password, string keyId, Progress p)
        {
            if (string.IsNullOrEmpty(keyId)) return false;
            return Keys(t, password, p).Any(k => k.Id.StartsWith(keyId, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Kennungen aller Schlüssel des Repositorys (vor und nach einem Hinzufügen verglichen: was neu ist, gehört zu
        /// diesem Vorgang).</summary>
        public static List<string> KeyIds(BackupTarget t, string password, Progress p)
        {
            return Keys(t, password, p).Select(k => k.Id).ToList();
        }

        sealed class Key { public string Id = ""; public bool Current; }

        static List<Key> Keys(BackupTarget t, string password, Progress p)
        {
            var r = Call(t, password, p, null, @"key", @"list");
            var list = new List<Key>();
            try
            {
                using (var doc = JsonDocument.Parse(r.StdOut))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException();
                    foreach (var e in doc.RootElement.EnumerateArray())
                    {
                        var k = new Key();
                        if (e.TryGetProperty(@"id", out var id) && id.ValueKind == JsonValueKind.String) k.Id = id.GetString();
                        if (e.TryGetProperty(@"current", out var c) && c.ValueKind == JsonValueKind.True) k.Current = true;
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

        /// <summary>Räumt Sperren ab, die ein hart beendeter Lauf zurückgelassen hat: das gewöhnliche "restic unlock", sonst nichts
        /// (nie "--remove-all": es löschte auch die Sperre eines lebenden restic, z. B. einer von Hand gestarteten Wiederherstellung).
        /// Es entfernt die Sperre eines nicht mehr vorhandenen Prozesses sofort und lässt die eines lebenden Laufs liegen. Bleibt
        /// eine Sperre, arbeitet ein anderes restic am Repository; der Lauf meldet dann "gesperrt" (ResticProblem.Locked).</summary>
        public static void Unlock(BackupTarget t, string password, Progress p)
        {
            Call(t, password, p, null, @"unlock");
        }

        // ---------- Bindung des Ziels an sein Repository ----------

        static string BindingFile(string jobId, string targetId) { return Path.Combine(BackupPaths.TargetState(jobId, targetId), @"repo.txt"); }

        static readonly Regex RepoIdPattern = new Regex(@"\A[0-9a-fA-F]{64}\z",RegexOptions.CultureInvariant);

        // Gültig: Kennung genau 64 Hexzeichen, Marke nicht leer und ohne Zeilenumbruch
        static bool ValidBinding(string repoId, string tag)
        {
            return repoId != null && RepoIdPattern.IsMatch(repoId) && !string.IsNullOrWhiteSpace(tag) && tag.IndexOfAny(new[] { '\r', '\n' }) < 0;
        }

        /// <summary>Kennung und Marke, die dieses Ziel gemerkt hat; null nur, wenn es noch keine gemerkt hat (Datei fehlt). Ist die
        /// Datei da, aber keine gültige Bindung (leer, abgeschnitten, Kennung nicht 64 Hexzeichen, Marke fehlt), wirft das
        /// <see cref="BindingDamagedException"/>: "beschädigt" ist weder "keine Bindung" (das ließe ein Repository still neu anlegen)
        /// noch eine fremde Sicherung. Ein Lesefehler (Datei gesperrt, Zugriff verweigert …) geht unverändert an den Aufrufer, wie
        /// bei IJobSecrets.Read: Er ist weder beschädigt noch fehlend.</summary>
        public static RepoBinding ReadBinding(string jobId, string targetId)
        {
            string f = BindingFile(jobId, targetId);
            string text;
            try { text = File.ReadAllText(f, Encoding.UTF8); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            string[] lines = text.Split('\n');
            string id = lines[0].Trim();
            string tag = lines.Length > 1 ? lines[1].Trim() : "";
            bool rest = true;                                   // dahinter nur Leerzeilen
            for (int i = 2; i < lines.Length; i++) if (lines[i].Trim().Length > 0) rest = false;
            if (!rest || !ValidBinding(id, tag)) throw new BindingDamagedException(f);
            return new RepoBinding { RepoId = id, Tag = tag };
        }

        /// <summary>Merkt Kennung (Zeile 1) und Marke (Zeile 2), atomar über eine Zwischendatei im selben Ordner. Eine ungültige
        /// Bindung (Kennung nicht 64 Hexzeichen, Marke leer) wird nie geschrieben: ArgumentException.</summary>
        public static void WriteBinding(string jobId, string targetId, RepoBinding b)
        {
            if (b == null) throw new ArgumentNullException(@"b");
            if (!ValidBinding(b.RepoId, b.Tag)) throw new ArgumentException(@"Kennung oder Marke der Bindung ungültig", @"b");
            string f = BindingFile(jobId, targetId);
            string tmp = f + "." + Guid.NewGuid().ToString(@"N") + @".tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] bytes = new UTF8Encoding(false).GetBytes(b.RepoId + "\n" + b.Tag + "\n");
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);   // erst auf dem Datenträger, dann an ihren Platz (Stromausfall: alte oder neue Bindung, nie eine leere)
                }
                File.Move(tmp, f, true);
            }
            catch (Exception)
            {
                try { File.Delete(tmp); } catch (Exception) { /* Zwischendatei bleibt liegen; der eigentliche Fehler zählt */ }
                throw;
            }
        }
        // ---------- Aufruf ----------

        /// <summary>Ein restic-Aufruf; Rückgabewert ungleich 0 wird zur ResticException mit fertigem Text (auch für ResticRestore).</summary>
        internal static ResticResult Call(BackupTarget t, string password, Progress p, string stdin, params string[] args)
        {
            var r = New(t, password).Run(args, p, stdin);
            if (r.ExitCode == 0) return r;
            throw Error(r, t);
        }

        /// <summary>Die <see cref="ResticException"/> zu einem gescheiterten Aufruf, mit fertigem Text: nicht gestartet (mit Grund), erkannte
        /// Fehlerart, Fehler des Übertragungswegs (Cloud) oder sonst Rückgabewert und Meldungen.</summary>
        internal static ResticException Error(ResticResult r, BackupTarget t)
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
    }
}
