using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Aitri.Resilienz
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
    /// Keine rclone-Aufrufe je Datei: Stat, Delete und SameContent erledigen beliebig viele Dateien auf einmal.
    ///
    /// Namen mit Leerzeichen oder Punkt am Ende (mit rclone 1.76.0 geprüft): Einen lokalen Pfad, der rclone als
    /// Wurzel übergeben wird, kürzt rclone um solche Zeichen ("C:\…\Ende " oder "C:\…\Ordner.\x" findet es nicht,
    /// auch nicht mit \\?\). Innerhalb einer Wurzel – in Auflistungen, Dateilisten (--files-from-raw) und Filtern –
    /// bleiben sie unverändert. Deshalb gehen Stat, Exists, Delete, Read und SameContent immer von der Zielwurzel aus
    /// über eine Dateiliste bzw. einen Filter, List bei solchen Ordnern über einen Filter. WriteAtomic und Mkdir sind für
    /// Verwaltungsdateien und -ordner mit festen Namen gedacht und lehnen solche Namen bei lokalen Zielen ab.
    /// Address(rel) als Wurzel für copy/move/sync taugt ebenso nur für feste Namen (aktuell/&lt;Quelle&gt; …).
    ///
    /// Eine ungültige Zieladresse (lokal leer oder nicht vollständig, Cloud ohne Remote-Namen) ruft rclone nie auf:
    /// jede Methode wirft dann TargetException (Unreachable), Check liefert Ok = false.
    /// </summary>
    public sealed class TargetFs
    {
        readonly BackupTarget target;
        readonly Rclone rc;
        readonly bool valid;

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
        /// <summary>Art des Ziels (für Fehlertexte wie „Anmeldung bei Dropbox abgelaufen“).</summary>
        public TargetKind Kind { get { return target.Kind; } }
        /// <summary>Das rclone dieses Zugriffs – für Übertragungen mit Address() als Wurzel (copy, sync), mit derselben
        /// Konfiguration und demselben Testhaken wie die Zugriffe hier.</summary>
        internal Rclone Rc { get { return rc; } }
        /// <summary>Der Pfad des Ziels, wie im Auftrag (lokal, UNC; bei Cloud-Zielen der Ordner beim Anbieter) – für den freien Platz.</summary>
        internal string TargetPath { get { return target.Path; } }

        /// <summary>rc: von Rclone.For(t) – die Konfiguration wählt der Aufrufer.</summary>
        public TargetFs(BackupTarget t, Rclone rc)
        {
            target = t;
            this.rc = rc;
            IsLocal = !t.IsCloud;
            if (IsLocal)
            {
                string p = t.Path ?? "";
                Root = p;
                // nur vollständige Pfade: ein leerer oder relativer hinge vom Arbeitsordner ab
                try
                {
                    if (p.Trim().Length > 0 && Path.IsPathFullyQualified(p))
                    {
                        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));
                        valid = true;
                    }
                }
                catch (Exception) { }
            }
            else
            {
                string remote = t.Remote ?? "";
                Root = remote + ":" + (t.Path ?? "").Trim('/');
                valid = remote.Trim().Length > 0 && remote.IndexOfAny(new[] { ':', '/', '\\' }) < 0;
            }
        }

        // Für Meldungen: lokaler Pfad bzw. Ordner beim Anbieter
        string Shown { get { return Display(""); } }

        /// <summary>rel für Meldungen und Protokolle: lokal der volle Pfad, bei Cloud-Zielen der Ordner beim Anbieter
        /// ("/pfad/rel") – ohne Remote-Namen, der in geteilten Texten nicht erscheinen soll. Ruft rclone nie auf.</summary>
        public string Display(string rel)
        {
            rel = Norm(rel);
            if (IsLocal) return rel.Length == 0 ? Root : Native.Join(Root, rel.Replace('/', '\\'));
            string dir = "/" + (target.Path ?? "").Trim('/');
            return rel.Length == 0 ? dir : dir.TrimEnd('/') + "/" + rel;
        }

        string InvalidMessage { get { return L.F("Ziel nicht erreichbar: {0} ({1})", Shown, L.T("ungültiger Pfad")); } }

        // Ungültige Zieladresse: nie rclone aufrufen (z. B. "delete" mit leerer Wurzel wirkte im Arbeitsordner)
        void RequireValid()
        {
            if (!valid) throw new TargetException(InvalidMessage, RcloneProblem.Unreachable);
        }

        /// <summary>rclone-Adresse von rel: lokal mit '\' an die Wurzel gehängt, Cloud "remote:pfad/rel".</summary>
        public string Address(string rel)
        {
            RequireValid();
            rel = Norm(rel);
            if (rel.Length == 0) return Root;
            if (IsLocal) return Native.Join(Root, rel.Replace('/', '\\'));
            return Root.EndsWith(":") ? Root + rel : Root + "/" + rel;
        }

        // ---------- Prüfen ----------

        /// <summary>Gibt es die Zielwurzel als Ordner? Schreibt nichts (R12) – ob geschrieben werden darf, zeigt der Lauf.
        /// Fehlt die Wurzel (rclone: Rückgabewert 3 "directory not found" – lokal auch bei nicht erreichbarer Freigabe),
        /// ist das Unreachable; andere Fehler nach RcloneErrors.Classify, sonst Unreachable. Ein rclone-Aufruf
        /// (lsjson --stat); bei ungültiger Zieladresse keiner.</summary>
        public TargetCheck Check()
        {
            if (!valid) return NotOk(RcloneProblem.Unreachable, InvalidMessage);
            string missing = L.F("Zielordner fehlt oder ist nicht erreichbar: {0}", Shown);
            var r = Call(new List<string> { "lsjson", "--stat", "--no-mimetype", Root });
            if (r.ExitCode == 3 || r.ExitCode == 4) return NotOk(RcloneProblem.Unreachable, missing);
            if (r.ExitCode != 0) return NotOk(r, L.F("Ziel nicht erreichbar: {0} ({1})", Shown, RcloneErrors.Detail(r)));
            List<TargetEntry> root;
            try { root = ParseLsjson(r.StdOut, null); }
            catch (TargetException ex) { return NotOk(RcloneProblem.Unreachable, ex.Message); }
            if (root.Count == 0 || !root[0].IsDir) return NotOk(RcloneProblem.Unreachable, missing);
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

        /// <summary>
        /// Vergleicht rclone am Ziel Namen ohne Groß-/Kleinschreibung (Funktion „CaseInsensitive“ des Backends)? Davon hängt ab, ob ein
        /// Abgleich eine Datei, die es in der Quelle nur in anderer Schreibweise gibt, umbenennt (--fix-case) oder löscht. Lokal und im Netz
        /// (rclones lokales Backend unter Windows) ja, ohne Aufruf; sonst fragt ein rclone-Aufruf das Backend (Google Drive: nein, OneDrive und
        /// Dropbox: ja). Lässt es sich nicht feststellen: nein – dann zählt ein Probelauf eher zu viel als zu wenig.
        /// </summary>
        public bool CaseInsensitive()
        {
            RequireValid();
            if (IsLocal) return true;
            try
            {
                var r = Call(new List<string> { @"backend", @"features", Root });
                if (r.ExitCode != 0) return false;
                using (var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(r.StdOut) ? "{}" : r.StdOut))
                {
                    JsonElement f, ci;
                    return doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty(@"Features", out f) && f.ValueKind == JsonValueKind.Object
                        && f.TryGetProperty(@"CaseInsensitive", out ci) && ci.ValueKind == JsonValueKind.True;
                }
            }
            catch (JsonException) { return false; }
        }

        // ---------- Auflisten ----------

        /// <summary>Einträge (Dateien und Ordner) in relDir, mit recursive auch darunter. Schlüssel relativ zu relDir,
        /// '/' als Trenner, ohne Groß-/Kleinschreibung. Fehlt der Ordner, ist das Ergebnis leer. Ein rclone-Aufruf.</summary>
        public Dictionary<string, TargetEntry> List(string relDir, bool recursive)
        {
            RequireValid();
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

        /// <summary>Größe und Zeit der genannten Dateien (rels relativ zu relDir) in einem rclone-Aufruf, ohne
        /// Groß-/Kleinschreibung (einzeln nachgeschlagen so wie das Ziel: nur Google Drive unterscheidet). Fehlende Dateien – auch Ordner unter einem der Namen – fehlen im Ergebnis. Lokal und bis
        /// NoTraverseMax Dateien schlägt rclone jede einzeln nach (--no-traverse); sonst listet es nur die Ordner auf dem
        /// Weg zu den gesuchten Dateien (Filter mit einer Regel je Datei).</summary>
        public Dictionary<string, TargetEntry> Stat(string relDir, IEnumerable<string> rels)
        {
            RequireValid();
            return StatFiles(relDir, rels, false);
        }

        // Stat, mit hash auch die Prüfsummen (lokal nur SHA-256: sonst berechnete rclone alle Arten aus der Datei).
        // Ausgangspunkt ist immer die Zielwurzel (Namen mit Leerzeichen/Punkt am Ende).
        //  - einzeln (--no-traverse, Dateiliste): Groß-/Kleinschreibung wie das Ziel (Windows, Dropbox, OneDrive: egal)
        //  - Ordner auflisten: eine Dateiliste vergliche genau (--ignore-case wirkt darauf nicht, mit 1.76.0 geprüft),
        //    deshalb ein Filter "+ /<pfad>" je Datei, "- **" und --ignore-case. rclone betritt nur Ordner, in denen eine
        //    Regel treffen kann.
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

            // einzeln nachschlagen geht nur mit -R (ohne liefert lsjson nichts aus Unterordnern)
            var args = new List<string> { "lsjson", Root, "-R", "--files-only", "--no-mimetype" };
            if (hash)
            {
                args.Add("--hash");
                if (IsLocal) { args.Add("--hash-type"); args.Add("sha256"); }
            }
            bool single = IsLocal || lines.Count <= NoTraverseMax;
            var list = lines;
            if (single) args.AddRange(new[] { "--no-traverse", "--files-from-raw" });
            else
            {
                list = new List<string>();
                foreach (var l in lines) list.Add("+ /" + Glob(l));
                list.Add("- **");
                args.AddRange(new[] { "--ignore-case", "--filter-from" });
            }
            var r = WithList(list, f => { args.Add(f); return Call(args); });
            if (r.ExitCode == 3) return NewMap();   // Wurzel fehlt (beim Auflisten der Ordner)
            if (r.ExitCode != 0 && !OnlyNoFile(r, asked)) throw Fail(r);
            return ToMap(r.StdOut, prefix);
        }

        /// <summary>Heißen alle Fehler eines Stat-Aufrufs nur „dort liegt keine Datei“? Das gilt, wenn rclone jeden Fehler
        /// einer gesuchten Datei zuordnet und die Meldung „fehlt“ oder „ist ein Ordner“ bedeutet (lokal z. B.
        /// "--files-from failed to read file: is a directory not a file") – dann fehlt sie im Ergebnis. Jeder andere Fehler
        /// (keine Berechtigung, Drosselung, Anmeldung …) ist ein Fehler des ganzen Aufrufs: Als „fehlt“ gelesen, würde
        /// sonst eine Fassung am Ziel nicht versioniert, sondern überschrieben.</summary>
        internal static bool OnlyNoFile(RcloneResult r, ICollection<string> asked)
        {
            if (r.ErrorEntries.Count == 0 || RcloneErrors.Classify(r) != RcloneProblem.None) return false;
            foreach (var e in r.ErrorEntries)
            {
                string msg = e.Value ?? "";
                if (!asked.Contains(e.Key ?? "")) return false;
                if (msg.IndexOf("is a directory", StringComparison.OrdinalIgnoreCase) < 0
                    && msg.IndexOf("not found", StringComparison.OrdinalIgnoreCase) < 0) return false;
            }
            return true;
        }

        /// <summary>Gibt es rel (Datei oder Ordner, ohne Groß-/Kleinschreibung)? Fehlt rel, aber liegt die Datei
        /// "&lt;rel&gt;.tmp" von WriteAtomic da (Abbruch zwischen Löschen und Umbenennen, R13), gilt rel als vorhanden.
        /// Ein rclone-Aufruf: lsjson von der Zielwurzel aus mit Filter auf rel, rel.tmp und rel als Ordner, nur bis zur
        /// Tiefe von rel (rclone liest nur die Ordner auf dem Weg dorthin). Für viele Dateien: Stat oder List.</summary>
        public bool Exists(string rel)
        {
            RequireValid();
            rel = Norm(rel);
            if (rel.Length == 0)
            {
                var s = Call(new List<string> { "lsjson", "--stat", "--no-mimetype", Root });
                if (s.ExitCode == 0) return true;
                if (s.ExitCode == 3 || s.ExitCode == 4) return false;
                throw Fail(s);
            }
            string tmp = rel + ".tmp";
            var rules = new[] { "+ /" + Glob(rel), "+ /" + Glob(tmp), "+ /" + Glob(rel) + "/**", "- **" };
            string depth = rel.Split('/').Length.ToString(CultureInfo.InvariantCulture);
            var r = WithList(rules, f => Call(new List<string> { "lsjson", Root, "-R", "--no-mimetype", "--ignore-case",
                "--max-depth", depth, "--filter-from", f }));
            if (r.ExitCode == 3) return false;   // Wurzel fehlt
            if (r.ExitCode != 0) throw Fail(r);
            foreach (var e in ParseLsjson(r.StdOut, null))
                if (string.Equals(e.Rel, rel, StringComparison.OrdinalIgnoreCase)
                    || !e.IsDir && string.Equals(e.Rel, tmp, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // ---------- Lesen und Schreiben ----------

        /// <summary>Inhalt einer (kleinen) Datei; null, wenn es sie nicht gibt. Fehlt rel, aber liegt "&lt;rel&gt;.tmp" von
        /// WriteAtomic da (Abbruch zwischen Löschen und Umbenennen; die .tmp ist immer vollständig), gilt deren Inhalt
        /// (R13); liegen beide da, gilt rel. Ein rclone-Aufruf: copy beider Namen über eine Dateiliste in einen
        /// temporären Ordner (Bytes unverändert; rclone cat ginge über die Textausgabe).</summary>
        public byte[] Read(string rel)
        {
            RequireValid();
            rel = Norm(rel);
            string tmp = TempPath("");
            try
            {
                var r = WithList(new[] { rel, rel + ".tmp" }, f => Call(new List<string> { "copy", Root, tmp, "--files-from-raw", f, "--no-traverse" }));
                if (r.ExitCode != 0) throw Fail(r);
                string local = Native.Join(tmp, rel.Replace('/', '\\'));
                if (!Native.Exists(local)) local += ".tmp";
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
        /// (kein atomares Ersetzen): bricht es genau dazwischen ab, fehlt rel, und rel.tmp ist vollständig – Read und
        /// Exists greifen dann auf rel.tmp zurück (R13), der nächste WriteAtomic überschreibt sie.
        /// </summary>
        public void WriteAtomic(string rel, byte[] data)
        {
            RequireValid();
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
            RequireValid();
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
            RequireValid();
            rel = Norm(rel);
            RequireFixedName(rel);
            var r = Call(new List<string> { "mkdir", Address(rel) });
            if (r.ExitCode != 0) throw Fail(r);
        }

        // ---------- Inhaltsvergleich ----------

        // Bevorzugte gemeinsame Prüfsummenart; danach jede andere, die der Anbieter liefert (rclone hashsum kennt alle).
        static readonly string[] HashOrder = { "sha256", "sha1", "md5", "quickxor", "dropbox" };

        /// <summary>Wie SameContent für viele Paare, hier für eines.</summary>
        public bool SameContent(string rel, string localFile)
        {
            return SameContent(new[] { new KeyValuePair<string, string>(rel, localFile) }).TryGetValue(Norm(rel), out bool same) && same;
        }

        /// <summary>
        /// Haben die Zieldateien (Schlüssel: rel) denselben Inhalt wie die lokalen Dateien (Wert: absoluter Pfad, z. B. die
        /// Quelldatei)? Ohne Herunterladen: Größe und Prüfsumme am Ziel (lsjson --hash in einem Aufruf für alle;
        /// lokal/UNC berechnet rclone SHA-256 aus der Datei – mit SHA-256 der lokalen Datei gilt das als exakt; Cloud
        /// liefert die gespeicherten des Anbieters) gegen dieselbe Prüfsummenart der lokalen Dateien (rclone hashsum,
        /// ein Aufruf je Laufwerk bzw. Freigabe und Prüfsummenart, also höchstens einer je Quellordner). Keine gemeinsame
        /// Prüfsummenart, Datei fehlt, Größe weicht ab oder nicht lesbar: false („verschieden“ ist sicher – die Fassung
        /// wird versioniert statt verworfen). Erkannte Fehlerarten (Anmeldung …) werfen TargetException.
        /// </summary>
        public Dictionary<string, bool> SameContent(IEnumerable<KeyValuePair<string, string>> relToLocal)
        {
            RequireValid();
            var res = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var pairs = new List<KeyValuePair<string, string>>();
            foreach (var kv in relToLocal)
            {
                string rel = Norm(kv.Key);
                if (rel.Length == 0) continue;
                res[rel] = false;
                pairs.Add(new KeyValuePair<string, string>(rel, kv.Value));
            }
            if (pairs.Count == 0) return res;

            Dictionary<string, TargetEntry> at;
            try { at = StatFiles("", pairs.ConvertAll(p => p.Key), true); }
            catch (TargetException ex) when (ex.Problem == RcloneProblem.None) { return res; }

            // je Laufwerk/Freigabe und Prüfsummenart: lokaler Restpfad → (rel, erwartete Prüfsumme)
            var groups = new Dictionary<string, Dictionary<string, List<KeyValuePair<string, string>>>>(StringComparer.OrdinalIgnoreCase);
            var groupArgs = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in pairs)
            {
                TargetEntry e;
                if (!at.TryGetValue(p.Key, out e) || e.Hashes == null) continue;
                string type = HashType(e.Hashes);
                string file = Plain(p.Value ?? "");
                uint attr; long size, wt; int err;
                if (type == null || !Path.IsPathFullyQualified(file)
                    || !Native.GetInfo(file, out attr, out size, out wt, out err) || (attr & 0x10) != 0 || size != e.Size) continue;
                // Wurzel = Laufwerk bzw. Freigabe, der Rest über die Dateiliste (Namen mit Leerzeichen/Punkt am Ende)
                string vol = Native.VolumeRoot(file);
                string rest = file.Substring(vol.Length).TrimStart('\\').Replace('\\', '/');
                string key = type + "|" + vol;
                if (!groups.TryGetValue(key, out var g))
                {
                    g = new Dictionary<string, List<KeyValuePair<string, string>>>(StringComparer.OrdinalIgnoreCase);
                    groups[key] = g;
                    groupArgs[key] = new[] { type, vol };
                }
                if (!g.TryGetValue(rest, out var l)) { l = new List<KeyValuePair<string, string>>(); g[rest] = l; }
                l.Add(new KeyValuePair<string, string>(p.Key, e.Hashes[type]));
            }
            foreach (var kv in groups)
            {
                string type = groupArgs[kv.Key][0], vol = groupArgs[kv.Key][1];
                var r = WithList(kv.Value.Keys, f => Call(new List<string> { "hashsum", type, vol, "--files-from-raw", f, "--no-traverse" }));
                // auch bei Fehlern auswerten: was rclone nicht berechnen konnte, fehlt in der Ausgabe und bleibt false
                var got = ParseHashsum(r.StdOut);
                foreach (var file in kv.Value)
                {
                    string h;
                    if (!got.TryGetValue(file.Key, out h) || h.Length == 0) continue;
                    foreach (var want in file.Value)
                        if (string.Equals(h, want.Value, StringComparison.OrdinalIgnoreCase)) res[want.Key] = true;
                }
            }
            return res;
        }

        // Ausgabe von rclone hashsum: je Zeile "<prüfsumme>  <pfad>" (Pfad unverändert, auch mit Leerzeichen am Ende)
        static Dictionary<string, string> ParseHashsum(string stdout)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in (stdout ?? "").Split('\n'))
            {
                string line = raw.EndsWith("\r") ? raw.Substring(0, raw.Length - 1) : raw;
                int i = line.IndexOf("  ", StringComparison.Ordinal);
                if (i > 0) d[line.Substring(i + 2)] = line.Substring(0, i);
            }
            return d;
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
            return new TargetException(RcloneErrors.Describe(r, p, target.Kind), p);
        }

        // Dateiliste für --files-from-raw bzw. Filterdatei (UTF-8 ohne BOM, eine Zeile je Pfad, unverändert); auch für
        // TargetCompare.Fetch
        internal static T WithList<T>(IEnumerable<string> lines, Func<string, T> use)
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

        // Muster für rclone-Filter: Zeichen mit Bedeutung mit \ schützen. Ein Leerraum-Zeichen am Ende steht in [ ]:
        // rclone entfernt Leerraum am Zeilenende einer Filterdatei (mit 1.76.0 geprüft: "+ /flat/ENDE[ ]" findet "Ende ").
        internal static string Glob(string s)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' || c == '*' || c == '?' || c == '[' || c == ']' || c == '{' || c == '}') sb.Append('\\').Append(c);
                else if (i == s.Length - 1 && char.IsWhiteSpace(c)) sb.Append('[').Append(c).Append(']');
                else sb.Append(c);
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
