using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ToxArchiv
{
    /// <summary>Ein Eintrag am Ziel (Datei oder Ordner).</summary>
    public sealed class TargetEntry
    {
        /// <summary>Pfad relativ zum aufgelisteten Ordner, '/' als Trenner, mit dem Originalnamen (wie in der Quelle).</summary>
        public string Rel;
        public long Size;
        /// <summary>Änderungszeit als FILETIME (UTC, 100 ns seit 1601) wie Native.GetInfo und IndexEntry.WriteTime.</summary>
        public long WriteTime;
        public bool IsDir;
        /// <summary>Prüfsummen (Art → Hex), nur wenn angefordert und vorhanden; sonst null.</summary>
        public Dictionary<string, string> Hashes;
    }

    /// <summary>Ergebnis von TargetFs.Check.</summary>
    public sealed class TargetCheck
    {
        public bool Ok;
        public RcloneProblem Problem;
        public string Message;
    }

    /// <summary>Zugriff aufs Ziel gescheitert. Problem: erkannte Fehlerart (None = sonstiger Fehler).</summary>
    public sealed class TargetException : Exception
    {
        public RcloneProblem Problem { get; }
        public TargetException(string message, RcloneProblem problem) : base(message) { Problem = problem; }
    }

    /// <summary>
    /// Zugriff aufs Ziel – lokal, UNC oder Cloud – ausschließlich über rclone. rel ist relativ zur Zielwurzel, mit '/'.
    /// Keine rclone-Aufrufe je Datei: Stat und Delete erledigen beliebig viele Dateien in einem Aufruf.
    ///
    /// Namen mit Leerzeichen oder Punkt am Ende (mit rclone 1.76.0 geprüft): Einen lokalen Pfad, der rclone als
    /// Wurzel übergeben wird, kürzt rclone um solche Zeichen ("C:\…\Ende " oder "C:\…\Ordner.\x" findet es nicht,
    /// auch nicht mit \\?\). Innerhalb einer Wurzel – in Auflistungen, Dateilisten (--files-from-raw) und Filtern –
    /// bleiben sie unverändert. Deshalb gehen Stat, Delete, Read und SameContent immer von der Zielwurzel aus über eine
    /// Dateiliste, List und Exists bei solchen Namen über einen Filter bzw. den übergeordneten Ordner. WriteAtomic und
    /// Mkdir sind für Verwaltungsdateien und -ordner mit festen Namen gedacht und lehnen solche Namen bei lokalen Zielen
    /// ab. Address(rel) als Wurzel für copy/move/sync taugt ebenso nur für feste Namen (aktuell/&lt;Quelle&gt; …).
    /// </summary>
    public sealed class TargetFs
    {
        readonly BackupTarget target;
        readonly Rclone rc;

        /// <summary>Bis zu so vielen Dateien schlägt Stat bei Cloud-Zielen jede einzeln nach (lsjson --no-traverse: je
        /// Datei eine Anfrage, keine Auflistung). Bei mehr listet rclone nur die Ordner auf dem Weg zu den gesuchten
        /// Dateien (nicht den ganzen Baum) – bei vielen Dateien sind das weniger Anfragen. Lokal immer einzeln.</summary>
        internal static int NoTraverseMax = 100;

        /// <summary>Wird an jeden rclone-Aufruf weitergegeben; Cancel beendet ihn (OperationCanceledException).</summary>
        public Progress Progress = new Progress();

        /// <summary>Pfade (wie die Schlüssel des Ergebnisses), die die letzte Auflistung (List, Stat) mehrfach geliefert
        /// hat – Google Drive erlaubt doppelte Namen. Der erste Eintrag gilt.</summary>
        public List<string> Duplicates = new List<string>();

        /// <summary>Wurzel des Ziels: lokaler bzw. UNC-Pfad oder "remote:pfad".</summary>
        public string Root { get; }
        /// <summary>Lokales oder Netzziel (rclones lokales Backend, --local-encoding None).</summary>
        public bool IsLocal { get; }

        /// <summary>rc: von Rclone.For(t) – die Konfiguration wählt der Aufrufer.</summary>
        public TargetFs(BackupTarget t, Rclone rc)
        {
            target = t;
            this.rc = rc;
            IsLocal = !t.IsCloud;
            if (IsLocal)
            {
                string p = t.Path ?? "";
                try { p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)); }
                catch (Exception) { }   // ungültig oder leer: Check meldet es
                Root = p;
            }
            else Root = (t.Remote ?? "") + ":" + (t.Path ?? "").Trim('/');
        }

        /// <summary>rclone-Adresse von rel: lokal mit '\' an die Wurzel gehängt, Cloud "remote:pfad/rel".</summary>
        public string Address(string rel)
        {
            rel = Norm(rel);
            if (rel.Length == 0) return Root;
            if (IsLocal) return Native.Join(Root, rel.Replace('/', '\\'));
            return Root.EndsWith(":") ? Root + rel : Root + "/" + rel;
        }

        // ---------- Prüfen ----------

        /// <summary>Gibt es die Zielwurzel als Ordner, und ist sie beschreibbar? Legt nichts an: der Schreibtest entfernt
        /// seine Datei wieder. Fehlt die Wurzel (rclone: Rückgabewert 3 "directory not found" – lokal auch bei nicht
        /// erreichbarer Freigabe), ist das Unreachable. Drei rclone-Aufrufe.</summary>
        public TargetCheck Check()
        {
            string shown = IsLocal ? Root : "/" + (target.Path ?? "").Trim('/');
            string missing = L.F("Zielordner fehlt oder ist nicht erreichbar: {0}", shown);
            if (Root.Length == 0 || (!IsLocal && string.IsNullOrEmpty(target.Remote)))
                return NotOk(RcloneProblem.Unreachable, missing);

            var r = Call(new List<string> { "lsjson", "--stat", "--no-mimetype", Root });
            if (r.ExitCode == 3 || r.ExitCode == 4) return NotOk(RcloneProblem.Unreachable, missing);
            if (r.ExitCode != 0) return NotOk(r, L.F("Ziel nicht erreichbar: {0} ({1})", shown, Detail(r)));
            List<TargetEntry> root;
            try { root = ParseLsjson(r.StdOut, null); }
            catch (TargetException ex) { return NotOk(RcloneProblem.Unreachable, ex.Message); }
            if (root.Count == 0 || !root[0].IsDir) return NotOk(RcloneProblem.Unreachable, missing);

            // Schreibtest: leere Datei mit eigenem Namen anlegen und wieder entfernen
            string probe = Address("~cssam-schreibtest-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
            string local = TempPath(".tmp");
            try
            {
                File.WriteAllBytes(local, new byte[0]);
                r = Call(new List<string> { "copyto", local, probe });
            }
            finally { TryDelete(local); }
            if (r.ExitCode == 0) r = Call(new List<string> { "deletefile", probe });
            if (r.ExitCode != 0) return NotOk(r, L.F("Zielordner ist nicht beschreibbar: {0} ({1})", shown, Detail(r)));
            return new TargetCheck { Ok = true, Problem = RcloneProblem.None, Message = "" };
        }

        static TargetCheck NotOk(RcloneProblem p, string msg)
        {
            return new TargetCheck { Ok = false, Problem = p, Message = msg };
        }

        // Erkannte Fehlerart mit ihrem Text vorneweg; sonst gilt das Ziel als nicht erreichbar.
        TargetCheck NotOk(RcloneResult r, string msg)
        {
            var p = RcloneErrors.Classify(r);
            if (p == RcloneProblem.None) return NotOk(RcloneProblem.Unreachable, msg);
            return NotOk(p, RcloneErrors.Text(p, target.Kind) + " " + msg);
        }

        // ---------- Auflisten ----------

        /// <summary>Einträge (Dateien und Ordner) in relDir, mit recursive auch darunter. Schlüssel relativ zu relDir,
        /// '/' als Trenner, ohne Groß-/Kleinschreibung. Fehlt der Ordner, ist das Ergebnis leer. Ein rclone-Aufruf.</summary>
        public Dictionary<string, TargetEntry> List(string relDir, bool recursive)
        {
            relDir = Norm(relDir);
            var args = new List<string> { "lsjson", "--no-mimetype" };
            string prefix = "";
            if (IsLocal && Odd(relDir))
            {
                // als Wurzel würde rclone den Namen kürzen: von der Zielwurzel aus, nur dieser Ordner (Filter)
                prefix = relDir + "/";
                args.AddRange(new[] { Root, "-R", "--ignore-case", "--include", "/" + Glob(relDir) + "/**" });
                if (!recursive)
                {
                    args.Add("--max-depth");
                    args.Add((relDir.Split('/').Length + 1).ToString(CultureInfo.InvariantCulture));
                }
            }
            else
            {
                args.Add(Address(relDir));
                if (recursive) args.Add("-R");
            }
            var r = Call(args);
            if (r.ExitCode == 3)
            {
                Duplicates = new List<string>();
                return NewMap();   // Ordner fehlt
            }
            if (r.ExitCode != 0) throw Fail(r);
            return ToMap(r.StdOut, prefix);
        }

        /// <summary>Größe und Zeit der genannten Dateien (rels relativ zu relDir) in einem rclone-Aufruf. Fehlende Dateien –
        /// auch Ordner unter einem der Namen – fehlen im Ergebnis. Lokal und bis NoTraverseMax Dateien schlägt rclone jede
        /// einzeln nach (--no-traverse); sonst listet es nur die Ordner auf dem Weg zu den gesuchten Dateien.</summary>
        public Dictionary<string, TargetEntry> Stat(string relDir, IEnumerable<string> rels)
        {
            return StatFiles(relDir, rels, false);
        }

        // Stat, mit hash auch die Prüfsummen (lokal nur SHA-256: sonst berechnete rclone alle Arten aus der Datei).
        // Ausgangspunkt ist immer die Zielwurzel, die Dateien stehen in einer Dateiliste (Namen mit Leerzeichen/Punkt am Ende).
        Dictionary<string, TargetEntry> StatFiles(string relDir, IEnumerable<string> rels, bool hash)
        {
            relDir = Norm(relDir);
            string prefix = relDir.Length == 0 ? "" : relDir + "/";
            var lines = new List<string>();
            var asked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rel in rels)
            {
                string n = Norm(rel);
                if (n.Length > 0 && asked.Add(prefix + n)) lines.Add(prefix + n);
            }
            Duplicates = new List<string>();
            if (lines.Count == 0) return NewMap();

            var args = new List<string> { "lsjson", Root, "-R", "--files-only", "--no-mimetype" };
            // einzeln nachschlagen geht nur mit -R (ohne liefert lsjson nichts aus Unterordnern)
            if (IsLocal || lines.Count <= NoTraverseMax) args.Add("--no-traverse");
            if (hash)
            {
                args.Add("--hash");
                if (IsLocal) { args.Add("--hash-type"); args.Add("sha256"); }
            }
            var r = WithList(lines, f => { args.Add("--files-from-raw"); args.Add(f); return Call(args); });
            if (r.ExitCode == 3) return NewMap();   // Wurzel fehlt (beim Auflisten der Ordner)
            // Fehler, die rclone einer gesuchten Datei zuordnet (z. B. dort liegt ein Ordner: "is a directory not a
            // file"), heißen: keine lesbare Datei – sie fehlt im Ergebnis. Erkannte Fehlerarten (Anmeldung …) und Fehler
            // ohne Dateibezug sind ein Fehler des ganzen Aufrufs.
            if (r.ExitCode != 0 && (RcloneErrors.Classify(r) != RcloneProblem.None || !Attributed(r, asked))) throw Fail(r);
            return ToMap(r.StdOut, prefix);
        }

        // Hat rclone jeden Fehler einer der gefragten Dateien zugeordnet?
        static bool Attributed(RcloneResult r, HashSet<string> asked)
        {
            if (r.ErrorEntries.Count == 0) return false;
            foreach (var e in r.ErrorEntries)
                if (!asked.Contains(e.Key ?? "")) return false;
            return true;
        }

        /// <summary>Gibt es rel (Datei oder Ordner)? Ein rclone-Aufruf.</summary>
        public bool Exists(string rel)
        {
            rel = Norm(rel);
            if (Odd(rel))
            {
                // als Adresse würde rclone den Namen kürzen: im übergeordneten Ordner nachsehen
                int i = rel.LastIndexOf('/');
                return List(i < 0 ? "" : rel.Substring(0, i), false).ContainsKey(rel.Substring(i + 1));
            }
            var r = Call(new List<string> { "lsjson", "--stat", "--no-mimetype", Address(rel) });
            if (r.ExitCode == 0) return true;
            if (r.ExitCode == 3 || r.ExitCode == 4) return false;
            throw Fail(r);
        }

        // ---------- Lesen und Schreiben ----------

        /// <summary>Inhalt einer (kleinen) Datei; null, wenn es sie nicht gibt. Ein rclone-Aufruf: copy über eine
        /// Dateiliste in einen temporären Ordner (Bytes unverändert; rclone cat ginge über die Textausgabe).</summary>
        public byte[] Read(string rel)
        {
            rel = Norm(rel);
            string tmp = TempPath("");
            try
            {
                var r = WithList(new[] { rel }, f => Call(new List<string> { "copy", Root, tmp, "--files-from-raw", f, "--no-traverse" }));
                if (r.ExitCode != 0) throw Fail(r);
                string local = Native.Join(tmp, rel.Replace('/', '\\'));
                if (!Native.Exists(local)) return null;
                using (var s = Native.OpenRead(local))
                using (var m = new MemoryStream())
                {
                    s.CopyTo(m);
                    return m.ToArray();
                }
            }
            finally
            {
                try { if (Directory.Exists(tmp)) Directory.Delete(@"\\?\" + tmp, true); } catch (Exception) { }
            }
        }

        /// <summary>
        /// Schreibt eine (kleine) Verwaltungsdatei so, dass sie nie halb geschrieben am Ziel liegt: erst als
        /// "&lt;rel&gt;.tmp" im selben Ordner hochladen (copyto, fehlende Ordner legt rclone an), dann umbenennen (moveto).
        /// --ignore-times bei beiden: rclone übergeht sonst eine Datei gleicher Größe und Zeit stillschweigend – moveto
        /// löschte dann die neue temporäre Datei und ließe die alte stehen (mit rclone 1.76.0 geprüft; bei Cloud-Zielen
        /// mit Zeit in ganzen Sekunden möglich). Gibt es rel schon, entfernt moveto sie unmittelbar vor dem Umbenennen
        /// (kein atomares Ersetzen): bricht es genau dazwischen ab, fehlt rel, und rel.tmp ist vollständig.
        /// </summary>
        public void WriteAtomic(string rel, byte[] data)
        {
            rel = Norm(rel);
            RequireFixedName(rel);
            string tmp = Address(rel + ".tmp"), local = TempPath(".tmp");
            try
            {
                File.WriteAllBytes(local, data ?? new byte[0]);
                var r = Call(new List<string> { "copyto", local, tmp, "--ignore-times" });
                if (r.ExitCode != 0) throw Fail(r);
            }
            finally { TryDelete(local); }
            var m = Call(new List<string> { "moveto", tmp, Address(rel), "--ignore-times" });
            if (m.ExitCode != 0) throw Fail(m);
        }

        /// <summary>Entfernt eine Datei; fehlt sie, geschieht nichts.</summary>
        public void Delete(string rel)
        {
            Delete(new[] { rel });
        }

        /// <summary>Entfernt Dateien in einem rclone-Aufruf (delete über eine Dateiliste, jede Datei einzeln
        /// angesprochen, keine Auflistung); fehlende werden übergangen.</summary>
        public void Delete(IEnumerable<string> rels)
        {
            var lines = new List<string>();
            foreach (var rel in rels)
            {
                string n = Norm(rel);
                if (n.Length > 0) lines.Add(n);
            }
            if (lines.Count == 0) return;
            var r = WithList(lines, f => Call(new List<string> { "delete", Root, "--files-from-raw", f, "--no-traverse" }));
            if (r.ExitCode != 0) throw Fail(r);
        }

        /// <summary>Legt einen (Verwaltungs-)Ordner samt fehlender übergeordneter an.</summary>
        public void Mkdir(string rel)
        {
            rel = Norm(rel);
            RequireFixedName(rel);
            var r = Call(new List<string> { "mkdir", Address(rel) });
            if (r.ExitCode != 0) throw Fail(r);
        }

        // ---------- Inhaltsvergleich ----------

        // Bevorzugte gemeinsame Prüfsummenart; danach jede andere, die der Anbieter liefert (rclone hashsum kennt alle).
        static readonly string[] HashOrder = { "sha256", "sha1", "md5", "quickxor", "dropbox" };

        /// <summary>
        /// Hat die Zieldatei rel denselben Inhalt wie localFile (absoluter lokaler Pfad, z. B. die Quelldatei)? Ohne
        /// Herunterladen: Größe und Prüfsumme am Ziel (lsjson --hash; lokal/UNC berechnet rclone SHA-256 aus der Datei –
        /// exakt; Cloud liefert die gespeicherten des Anbieters) gegen dieselbe Prüfsummenart von localFile (rclone
        /// hashsum). Keine gemeinsame Prüfsummenart, Datei fehlt oder ist nicht lesbar: false („verschieden“ ist sicher –
        /// die Fassung wird versioniert statt verworfen). Erkannte Fehlerarten (Anmeldung …) werfen TargetException.
        /// Zwei rclone-Aufrufe (einer, wenn schon die Größe abweicht).
        /// </summary>
        public bool SameContent(string rel, string localFile)
        {
            TargetEntry e;
            try
            {
                if (!StatFiles("", new[] { rel }, true).TryGetValue(Norm(rel), out e)) return false;
            }
            catch (TargetException ex) when (ex.Problem == RcloneProblem.None) { return false; }
            string type = e.Hashes != null ? HashType(e.Hashes) : null;
            if (type == null) return false;

            string file = Plain(localFile);
            uint attr; long size, wt; int err;
            if (!Native.GetInfo(file, out attr, out size, out wt, out err) || (attr & 0x10) != 0 || size != e.Size) return false;

            // Wurzel = Laufwerk bzw. Freigabe, der Rest über die Dateiliste (Namen mit Leerzeichen/Punkt am Ende)
            string vol = Native.VolumeRoot(file);
            string rest = file.Substring(vol.Length).TrimStart('\\').Replace('\\', '/');
            var r = WithList(new[] { rest }, f => Call(new List<string> { "hashsum", type, vol, "--files-from-raw", f, "--no-traverse" }));
            if (r.ExitCode != 0) return false;
            // Ausgabe: "<prüfsumme>  <pfad>"
            string line = r.StdOut.TrimStart();
            int sp = line.IndexOfAny(new[] { ' ', '\n', '\r' });
            string h = sp < 0 ? line : line.Substring(0, sp);
            return h.Length > 0 && string.Equals(h, e.Hashes[type], StringComparison.OrdinalIgnoreCase);
        }

        static string HashType(Dictionary<string, string> hashes)
        {
            foreach (var t in HashOrder)
                if (hashes.TryGetValue(t, out var v) && !string.IsNullOrEmpty(v)) return t;
            string best = null;
            foreach (var kv in hashes)
                if (!string.IsNullOrEmpty(kv.Value) && (best == null || string.CompareOrdinal(kv.Key, best) < 0)) best = kv.Key;
            return best;
        }

        // ---------- Auswertung von lsjson ----------

        /// <summary>Wertet die Ausgabe von rclone lsjson aus (Liste, mit --stat ein einzelnes Objekt). Liefert rclone einen
        /// Pfad mehrfach (ohne Groß-/Kleinschreibung), gilt der erste Eintrag; der Pfad kommt einmal nach duplicates.</summary>
        internal static List<TargetEntry> ParseLsjson(string json, List<string> duplicates)
        {
            var res = new List<TargetEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "[]" : json))
                {
                    var root = doc.RootElement;
                    var items = new List<JsonElement>();
                    if (root.ValueKind == JsonValueKind.Array) items.AddRange(root.EnumerateArray());
                    else if (root.ValueKind == JsonValueKind.Object) items.Add(root);
                    else throw new JsonException();
                    foreach (var e in items)
                    {
                        if (e.ValueKind != JsonValueKind.Object) continue;
                        var t = new TargetEntry
                        {
                            Rel = e.TryGetProperty("Path", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : "",
                            Size = e.TryGetProperty("Size", out var s) && s.TryGetInt64(out long sv) ? sv : 0,
                            WriteTime = ParseTime(e.TryGetProperty("ModTime", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null),
                            IsDir = e.TryGetProperty("IsDir", out var d) && d.ValueKind == JsonValueKind.True,
                        };
                        if (e.TryGetProperty("Hashes", out var h) && h.ValueKind == JsonValueKind.Object)
                        {
                            t.Hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            foreach (var kv in h.EnumerateObject())
                                if (kv.Value.ValueKind == JsonValueKind.String) t.Hashes[kv.Name] = kv.Value.GetString();
                        }
                        if (!seen.Add(t.Rel))
                        {
                            if (dup.Add(t.Rel) && duplicates != null) duplicates.Add(t.Rel);
                            continue;
                        }
                        res.Add(t);
                    }
                }
            }
            catch (JsonException)
            {
                throw new TargetException(L.T("rclone hat eine unverständliche Antwort geliefert."), RcloneProblem.None);
            }
            return res;
        }

        static readonly long FileTimeEpoch = new DateTime(1601, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

        /// <summary>Zeit von rclone (RFC 3339, z. B. "2026-12-09T13:25:55.2153703+01:00" oder "…Z", 0 bis 9 Nachkommastellen)
        /// → FILETIME UTC wie Native.GetInfo. Genau: Stellen unter 100 ns werden abgeschnitten, nicht gerundet (bei lokalen
        /// Dateien unter Windows sind sie ohnehin 0). Unlesbar oder vor 1601: 0.</summary>
        internal static long ParseTime(string s)
        {
            if (s == null || s.Length < 20 || s[4] != '-' || s[7] != '-' || (s[10] != 'T' && s[10] != 't') || s[13] != ':' || s[16] != ':')
                return 0;
            try
            {
                int i = 19;
                long frac = 0;
                int digits = 0;
                if (s[i] == '.')
                {
                    for (i++; i < s.Length && s[i] >= '0' && s[i] <= '9'; i++)
                        if (digits < 7) { frac = frac * 10 + (s[i] - '0'); digits++; }
                }
                for (; digits < 7; digits++) frac *= 10;
                long offset = 0;
                if (s[i] == '+' || s[i] == '-')
                {
                    offset = (Num(s, i + 1, 2) * 60L + Num(s, i + 4, 2)) * TimeSpan.TicksPerMinute;
                    if (s[i] == '-') offset = -offset;
                }
                else if (s[i] != 'Z' && s[i] != 'z') return 0;
                var t = new DateTime(Num(s, 0, 4), Num(s, 5, 2), Num(s, 8, 2), Num(s, 11, 2), Num(s, 14, 2), Num(s, 17, 2), DateTimeKind.Utc);
                long ft = t.Ticks + frac - offset - FileTimeEpoch;
                return ft < 0 ? 0 : ft;
            }
            catch (Exception ex) when (ex is FormatException || ex is ArgumentOutOfRangeException || ex is IndexOutOfRangeException)
            {
                return 0;
            }
        }

        static int Num(string s, int start, int len)
        {
            int n = 0;
            for (int k = start; k < start + len; k++)
            {
                char c = s[k];
                if (c < '0' || c > '9') throw new FormatException();
                n = n * 10 + (c - '0');
            }
            return n;
        }

        // Einträge unterhalb von prefix (Pfade relativ zur Wurzel des Aufrufs) als Ergebnis; Doppelte nach Duplicates.
        Dictionary<string, TargetEntry> ToMap(string json, string prefix)
        {
            var dup = new List<string>();
            var map = NewMap();
            foreach (var e in ParseLsjson(json, dup))
            {
                string rel = Under(e.Rel, prefix);
                if (rel == null) continue;   // Ordner auf dem Weg zu relDir
                e.Rel = rel;
                map[rel] = e;
            }
            Duplicates = new List<string>();
            foreach (var d in dup)
            {
                string rel = Under(d, prefix);
                if (rel != null) Duplicates.Add(rel);
            }
            return map;
        }

        static string Under(string path, string prefix)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (prefix.Length == 0) return path;
            if (path.Length <= prefix.Length || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            return path.Substring(prefix.Length);
        }

        static Dictionary<string, TargetEntry> NewMap()
        {
            return new Dictionary<string, TargetEntry>(StringComparer.OrdinalIgnoreCase);
        }

        // ---------- Helfer ----------

        RcloneResult Call(List<string> args)
        {
            if (Progress.Cancel) throw new OperationCanceledException();
            var r = rc.Run(args, Progress);
            if (r.ExitCode == -1) throw new OperationCanceledException();
            return r;
        }

        TargetException Fail(RcloneResult r)
        {
            var p = RcloneErrors.Classify(r);
            string msg = L.F("rclone meldet einen Fehler ({0}): {1}", r.ExitCode, Detail(r));
            if (p != RcloneProblem.None) msg = RcloneErrors.Text(p, target.Kind) + " " + msg;
            return new TargetException(msg, p);
        }

        static readonly Regex AttemptLine = new Regex(@"^Attempt \d+/\d+ failed with \d+ errors", RegexOptions.CultureInvariant);

        static string Detail(RcloneResult r)
        {
            var msgs = new List<string>();
            foreach (var e in r.Errors) if (!AttemptLine.IsMatch(e)) msgs.Add(e);
            return msgs.Count > 0 ? string.Join(" | ", msgs) : L.T("ohne Meldung");
        }

        // Dateiliste für --files-from-raw (UTF-8 ohne BOM, eine Zeile je Pfad, unverändert)
        static T WithList<T>(IEnumerable<string> lines, Func<string, T> use)
        {
            string file = TempPath(".txt");
            var sb = new StringBuilder();
            foreach (var l in lines) sb.Append(l).Append('\n');
            File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
            try { return use(file); }
            finally { TryDelete(file); }
        }

        static string TempPath(string suffix)
        {
            return Path.Combine(Path.GetTempPath(), "cssam-" + Guid.NewGuid().ToString("N") + suffix);
        }

        static void TryDelete(string file)
        {
            try { File.Delete(file); } catch (Exception) { }
        }

        static string Norm(string rel)
        {
            return (rel ?? "").Replace('\\', '/').Trim('/');
        }

        // Endet ein Namensteil mit Leerzeichen oder Punkt? Solche Pfade kürzt rclone, wenn sie lokal Wurzel sind.
        static bool Odd(string rel)
        {
            foreach (var part in rel.Split('/'))
                if (part.Length > 0 && (part[part.Length - 1] == ' ' || part[part.Length - 1] == '.')) return true;
            return false;
        }

        void RequireFixedName(string rel)
        {
            if (IsLocal && Odd(rel))
                throw new ArgumentException(L.F("Verwaltungsname am Ziel darf nicht mit Leerzeichen oder Punkt enden: {0}", rel));
        }

        // Muster für rclone-Filter: Zeichen mit Bedeutung mit \ schützen
        static string Glob(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s)
            {
                if (c == '\\' || c == '*' || c == '?' || c == '[' || c == ']' || c == '{' || c == '}') sb.Append('\\');
                sb.Append(c);
            }
            return sb.ToString();
        }

        // Pfad ohne \\?\ (bzw. \\?\UNC\), damit Native.VolumeRoot Laufwerk oder Freigabe findet
        static string Plain(string path)
        {
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + path.Substring(8);
            if (path.StartsWith(@"\\?\")) return path.Substring(4);
            return path;
        }
    }
}
