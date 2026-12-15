using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace Aitri.Resilienz
{
    /// <summary>Sorgt dafür, dass neue Namen im jeweiligen Ordner eindeutig sind (unabhängig von Groß-/Kleinschreibung und Umlaut-Kodierung).</summary>
    class Uniquer
    {
        readonly Dictionary<string, Dictionary<string, int>> dirs = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);

        Dictionary<string, int> Get(string dir)
        {
            Dictionary<string, int> m;
            if (dirs.TryGetValue(dir, out m)) return m;
            m = new Dictionary<string, int>(StringComparer.Ordinal);
            int err;
            foreach (FsEntry e in Native.List(dir, out err))
            {
                string k = Rules.Key(e.Name); int c;
                m.TryGetValue(k, out c); m[k] = c + 1;
            }
            dirs[dir] = m;
            return m;
        }

        public string Make(string dir, string currentName, string candidate, bool isDir)
        {
            var m = Get(dir);
            string ck = Rules.Key(currentName); int c;
            if (m.TryGetValue(ck, out c) && c > 0) m[ck] = c - 1;
            string stem, ext;
            Rules.SplitExt(candidate, isDir, out stem, out ext);
            string cand = candidate; int n = 2;
            while (m.TryGetValue(Rules.Key(cand), out c) && c > 0) cand = stem + " (" + (n++) + ")" + ext;
            string nk = Rules.Key(cand);
            m.TryGetValue(nk, out c); m[nk] = c + 1;
            return cand;
        }
    }

    public static partial class Engine
    {
        const int Floor = 12;
        /// <summary>Interne Kennung für „vom Benutzer abgebrochen“ (wird nie angezeigt).</summary>
        const string Cancelled = "#cancel";
        /// <summary>Leere Unterordner der Quarantäne nach „Rückgängig“ entfernen (Einstellung).</summary>
        public static bool CleanupQuarantine = true;

        static string Skip(string why) { return L.T("Übersprungen") + ": " + L.T(why); }

        /// <summary>Ergebniszeile „Quarantäne übersprungen“ mit Grund <paramref name="why"/> (deutscher Schlüssel) – für Einträge, die gar nicht erst verschoben werden.</summary>
        public static Rec SkippedQuarantine(Rec r, string why)
            => Result(C.ResSkip, "Quarantäne", r.Dir, r.Name, r.IsDir, r.Size, L.T(r.Problem), "", Skip(why));

        static Rec Result(string cat, string action, string dir, string name, bool isDir, long size, string detail, string newPath, string status)
        {
            var r = new Rec();
            r.Cat = cat; r.Problem = action; r.Action = action; r.Dir = dir; r.Name = name; r.IsDir = isDir; r.Size = size;
            r.Detail = detail ?? ""; r.NewPath = newPath ?? ""; r.Status = status;
            return r;
        }

        // ================= Planung =================
        public static List<RenameProposal> PlanRepair(List<Rec> recs, Progress p)
        {
            var res = new List<RenameProposal>();
            var uniq = new Uniquer();
            var groups = recs.Where(r => r.Cat == C.Name).GroupBy(r => r.FullPath, StringComparer.Ordinal);
            int i = 0;
            foreach (var g in groups)
            {
                if (p.Cancel) break;
                Rec r = g.First();
                if ((++i & 255) == 0) p.Text = L.T("Erzeuge Vorschläge …") + " " + i.ToString("N0");
                string fixedName = Rules.RepairName(r.Name, r.IsDir);
                string nn = uniq.Make(r.Dir, r.Name, fixedName, r.IsDir);
                if (string.Equals(nn, r.Name, StringComparison.Ordinal)) continue;
                var pr = new RenameProposal();
                pr.Dir = r.Dir; pr.OldName = r.Name; pr.NewName = nn; pr.IsDir = r.IsDir; pr.Size = r.Size;
                pr.Reason = string.Join(", ", g.Select(x => L.T(x.Problem)).Distinct());
                pr.Origin = Origin.Rules;
                pr.Steps.Add(L.T("Unzulässige Zeichen ersetzt (z. B. : → -, ? → _) bzw. Leerzeichen und Punkte am Rand entfernt"));
                if (!string.Equals(nn, fixedName, StringComparison.Ordinal)) pr.Steps.Add(L.T("Zähler angehängt – der Name ist im Ordner schon vergeben"));
                res.Add(pr);
            }
            return res;
        }

        public static List<RenameProposal> PlanShortNames(List<Rec> recs, Options o, List<KeyValuePair<string, string>> abbr, Progress p)
        {
            return PlanShortNames(recs, o, abbr, p, null);
        }

        public static List<RenameProposal> PlanShortNames(List<Rec> recs, Options o, List<KeyValuePair<string, string>> abbr, Progress p, AiNames ai)
        {
            var res = new List<RenameProposal>();
            var uniq = new Uniquer();
            int i = 0;
            foreach (Rec r in recs.Where(x => x.Problem == P.LongName))
            {
                if (p.Cancel) break;
                if ((++i & 255) == 0) p.Text = L.T("Erzeuge Vorschläge …") + " " + i.ToString("N0");
                string stem, ext;
                Rules.SplitExt(r.Name, false, out stem, out ext);
                if (ai != null) ai.Hit = null;
                var log = new Rules.ShortenLog();
                string cand = Rules.Shorten(stem, o.MaxName, Native.NameOf(r.Dir), abbr, true, ai, log) + ext;
                string aiNote = ai != null ? ai.Hit : null;
                string nn = uniq.Make(r.Dir, r.Name, cand, false);
                bool counter = nn.Length != cand.Length;
                if (nn.Length != cand.Length)
                {
                    // Platz für den Zähler schaffen, damit die Grenze eingehalten bleibt
                    int extra = nn.Length - cand.Length;
                    string s2, e2;
                    Rules.SplitExt(cand, false, out s2, out e2);
                    if (s2.Length - extra >= 4)
                        nn = uniq.Make(r.Dir, nn, s2.Substring(0, s2.Length - extra).TrimEnd(' ', '_', '-', '.') + e2, false);
                }
                var pr = new RenameProposal();
                pr.Dir = r.Dir; pr.OldName = r.Name; pr.NewName = nn; pr.IsDir = false; pr.Size = r.Size;
                pr.Reason = L.F("{0} ({1} → {2} Zeichen)", L.T(P.LongName), stem.Length, nn.Length - ext.Length);
                pr.Origin = aiNote != null ? Origin.Ai : log.Cut ? Origin.Cut : Origin.Rules;
                pr.AiNote = aiNote;
                pr.Steps.AddRange(log.Steps);
                if (counter) pr.Steps.Add(L.T("Zähler angehängt – der Name ist im Ordner schon vergeben"));
                if (string.Equals(nn, r.Name, StringComparison.Ordinal)) { pr.Manual = true; pr.Checked = false; pr.Reason = L.T("Nicht automatisch kürzbar – bitte manuell anpassen"); pr.Origin = Origin.None; pr.Steps.Clear(); }
                res.Add(pr);
            }
            return res;
        }

        public static List<RenameProposal> PlanShortPaths(List<Rec> recs, Options o, List<KeyValuePair<string, string>> abbr, Progress p)
        {
            return PlanShortPaths(recs, o, abbr, p, null);
        }

        public static List<RenameProposal> PlanShortPaths(List<Rec> recs, Options o, List<KeyValuePair<string, string>> abbr, Progress p, AiNames ai)
        {
            var res = new List<RenameProposal>();
            var planned = new Dictionary<string, RenameProposal>(StringComparer.Ordinal);
            var uniq = new Uniquer();
            int rootLen = o.RootLen, cnt = 0;
            foreach (Rec r in recs.Where(x => x.Problem == P.LongPath).OrderBy(x => x.FullPath, StringComparer.Ordinal))
            {
                if (p.Cancel) break;
                if ((++cnt & 127) == 0) p.Text = L.T("Erzeuge Vorschläge …") + " " + cnt.ToString("N0");
                string full = r.FullPath;
                string[] comps = full.Substring(rootLen).Split('\\');
                int n = comps.Length;
                var orig = new string[n];
                var now = new string[n];
                string cur = o.Root;
                int len = o.PrefixLen + n - 1;
                for (int i = 0; i < n; i++)
                {
                    cur = Native.Join(cur, comps[i]);
                    orig[i] = cur;
                    RenameProposal ex;
                    now[i] = planned.TryGetValue(cur, out ex) ? ex.NewName : comps[i];
                    len += now[i].Length;
                }
                // 1. Durchgang: sinnerhaltend kürzen (Abkürzungen, Datum, Füllwörter), verteilt über alle Ebenen
                // 2. Durchgang: nur wenn nötig Namen abschneiden
                for (int pass = 0; pass < 2 && len > o.MaxPath; pass++)
                {
                var tried = new bool[n];
                while (len > o.MaxPath)
                {
                    int best = -1, bestLen = 0;
                    for (int i = 0; i < n; i++)
                    {
                        if (tried[i]) continue;
                        string s0, e0;
                        Rules.SplitExt(now[i], i < n - 1 || r.IsDir, out s0, out e0);
                        if (s0.Length > Floor && s0.Length > bestLen) { best = i; bestLen = s0.Length; }
                    }
                    if (best < 0) break;
                    tried[best] = true;
                    bool isDir = best < n - 1 || r.IsDir;
                    string stem, ext;
                    Rules.SplitExt(now[best], isDir, out stem, out ext);
                    int target = Math.Max(Floor, stem.Length - (len - o.MaxPath));
                    if (ai != null) ai.Hit = null;
                    var log = new Rules.ShortenLog();
                    string cand = Rules.Shorten(stem, target, best > 0 ? now[best - 1] : "", abbr, pass == 1, ai, log) + ext;
                    string aiNote = ai != null ? ai.Hit : null;
                    if (cand.Length >= now[best].Length) continue;
                    string parentDir = best == 0 ? o.Root : orig[best - 1];
                    string unique = uniq.Make(parentDir, now[best], cand, isDir);
                    if (!string.Equals(unique, cand, StringComparison.Ordinal)) log.Steps.Add(L.T("Zähler angehängt – der Name ist im Ordner schon vergeben"));
                    cand = unique;
                    len -= now[best].Length - cand.Length;
                    now[best] = cand;
                    RenameProposal pr;
                    if (!planned.TryGetValue(orig[best], out pr))
                    {
                        pr = new RenameProposal();
                        pr.Dir = parentDir; pr.OldName = comps[best]; pr.IsDir = isDir;
                        pr.Size = best == n - 1 ? r.Size : 0;
                        pr.Reason = isDir ? L.T("Ordner gekürzt, um überlange Pfade darunter zu verkürzen") : L.T(P.LongPath);
                        planned[orig[best]] = pr;
                        res.Add(pr);
                    }
                    pr.NewName = cand;
                    // ein Name kann mehrfach gekürzt werden: KI hat Vorrang, dann „abgeschnitten“, sonst Regeln
                    if (aiNote != null) { pr.Origin = Origin.Ai; pr.AiNote = aiNote; }
                    else if (log.Cut && pr.Origin != Origin.Ai) pr.Origin = Origin.Cut;
                    else if (pr.Origin == Origin.None) pr.Origin = Origin.Rules;
                    foreach (string st in log.Steps) if (!pr.Steps.Contains(st)) pr.Steps.Add(st);
                }
                }
                if (len > o.MaxPath)
                {
                    var pr = new RenameProposal();
                    pr.Dir = r.Dir; pr.OldName = r.Name; pr.NewName = r.Name; pr.IsDir = r.IsDir; pr.Size = r.Size;
                    pr.Checked = false; pr.Manual = true;
                    pr.Reason = L.F("Nicht automatisch kürzbar (noch {0} Zeichen) – bitte Ordnerstruktur manuell anpassen", len);
                    res.Add(pr);
                }
            }
            return res;
        }

        // ================= Ausführung =================
        static int Depth(string s) { int d = 0; foreach (char c in s) if (c == '\\') d++; return d; }

        public static List<Rec> ExecRenames(List<RenameProposal> props, Progress p)
        {
            var res = new List<Rec>();
            int i = 0;
            // tiefste Ebene zuerst: so bleiben die Pfade der übergeordneten Ordner bis zum Schluss gültig
            foreach (RenameProposal pr in props.OrderByDescending(x => Depth(x.Dir)))
            {
                string src = Native.Join(pr.Dir, pr.OldName), dst = Native.Join(pr.Dir, pr.NewName);
                // Ergebnisdatei: Grund und Herkunft des neuen Namens (KI, Regeln, abgeschnitten, von Hand)
                string why = pr.Origin == Origin.None || string.Equals(pr.OldName, pr.NewName, StringComparison.Ordinal) ? pr.Reason : pr.Reason + " · " + pr.OriginShort();
                if (p.Cancel) { res.Add(Result(C.ResSkip, "Umbenennen", pr.Dir, pr.OldName, pr.IsDir, pr.Size, why, "", L.T("Abgebrochen"))); continue; }
                if ((++i & 63) == 0) p.Text = L.T("Benenne um …") + " " + L.F("{0} von {1}", i.ToString("N0"), props.Count.ToString("N0"));
                if (string.Equals(pr.OldName, pr.NewName, StringComparison.Ordinal))
                {
                    res.Add(Result(C.ResSkip, "Umbenennen", pr.Dir, pr.OldName, pr.IsDir, pr.Size, why, "", pr.Manual ? L.T("Manuell zu bearbeiten") : L.T("Keine Änderung")));
                    continue;
                }
                if (!pr.Checked) { res.Add(Result(C.ResSkip, "Umbenennen", pr.Dir, pr.OldName, pr.IsDir, pr.Size, why, dst, L.T("Nicht bestätigt"))); continue; }
                if (!Native.Exists(src)) { res.Add(Result(C.ResSkip, "Umbenennen", pr.Dir, pr.OldName, pr.IsDir, pr.Size, why, dst, Skip("nicht mehr vorhanden"))); continue; }
                if (Rules.Key(pr.OldName) != Rules.Key(pr.NewName) && Native.Exists(dst))
                {
                    res.Add(Result(C.ResSkip, "Umbenennen", pr.Dir, pr.OldName, pr.IsDir, pr.Size, why, dst, Skip("Zielname inzwischen vergeben")));
                    continue;
                }
                int err;
                if (Native.Move(src, dst, false, out err)) res.Add(Result(C.ResOk, "Umbenannt", pr.Dir, pr.OldName, pr.IsDir, pr.Size, why, dst, "OK"));
                else res.Add(Result(C.ResErr, "Umbenennen", pr.Dir, pr.OldName, pr.IsDir, pr.Size, why, dst, L.T("Fehler") + ": " + Native.ErrText(err)));
            }
            return res;
        }

        /// <summary>Freier Zielpfad in der Quarantäne: hängt bei Namensgleichheit " (2)", " (3)" … vor die Endung.</summary>
        static string FreeTarget(string dir, string name)
        {
            string dst = Native.Join(dir, name);
            if (!Native.Exists(dst)) return dst;
            int dot = name.LastIndexOf('.');
            string stem = dot > 0 ? name.Substring(0, dot) : name, ext = dot > 0 ? name.Substring(dot) : "";
            for (int n = 2; ; n++)
            {
                dst = Native.Join(dir, stem + " (" + n + ")" + ext);
                if (!Native.Exists(dst)) return dst;
            }
        }

        /// <summary>Verschiebt Datei oder Ordner; über Laufwerksgrenzen per Kopie mit Prüfsummenvergleich.</summary>
        static bool MoveAny(string src, string dst, bool isDir, Progress p, out string error)
        {
            error = null;
            int err;
            if (string.Equals(Native.VolumeRoot(src), Native.VolumeRoot(dst), StringComparison.OrdinalIgnoreCase))
            {
                if (Native.Move(src, dst, false, out err)) return true;
                if (err != 17) { error = Native.ErrText(err); return false; }   // 17 = anderes Laufwerk
            }
            if (!isDir)
            {
                uint attr; long size, wt;
                if (!Native.GetInfo(src, out attr, out size, out wt, out err)) { error = Native.ErrText(err); return false; }
                long free = Native.FreeSpace(Native.ParentOf(dst));
                if (free >= 0 && free < size) { error = L.F("zu wenig Platz am Ziel (frei {0}, benötigt {1})", Fmt.Size(free), Fmt.Size(size)); return false; }
                if (!CopyVerified(src, dst, size, p, out error)) { if (error != Cancelled) error += " – " + L.T("Original unverändert"); return false; }
                Native.SetWriteTime(dst, wt);
                if (!Native.DeleteFile(src, out err)) { error = L.F("kopiert und geprüft, aber Original konnte nicht gelöscht werden: {0}", Native.ErrText(err)); return false; }
                return true;
            }
            if (!Native.EnsureDir(dst, out err)) { error = Native.ErrText(err); return false; }
            List<FsEntry> list = Native.List(src, out err);
            if (err != 0) { error = Native.ErrText(err); return false; }
            foreach (FsEntry fe in list)
            {
                if (fe.IsLink) { error = L.F("enthält eine Verknüpfung ({0}), die nicht über Laufwerksgrenzen verschoben werden kann", fe.Name); return false; }
                if (!MoveAny(Native.Join(src, fe.Name), Native.Join(dst, fe.Name), fe.IsDir, p, out error)) return false;
            }
            if (!Native.RemoveEmptyDir(src)) { error = L.T("Inhalt verschoben, aber der leere Ordner konnte nicht entfernt werden"); return false; }
            return true;
        }

        /// <summary>Löscht endgültig oder verschiebt in den zentralen Quarantäne-Ordner qDir; der Ursprungspfad wird dort nachgebildet
        /// ("X:\A\B\x.tmp" -> qDir\X\A\B\x.tmp). Liefert genau ein Ergebnis je Eintrag, in derselben Reihenfolge. KI-Hinweise
        /// (<see cref="C.KiHint"/>), deren Datei sich seit dem Hinweis in Größe oder Änderungszeit geändert hat, werden übersprungen.</summary>
        public static List<Rec> ExecDelete(List<Rec> items, string qDir, bool permanent, Progress p)
        {
            var res = new List<Rec>();
            int i = 0;
            foreach (Rec r in items)
            {
                string src = r.FullPath;
                string what = permanent ? "Löschen" : "Quarantäne";
                if (p.Cancel) { res.Add(Result(C.ResSkip, what, r.Dir, r.Name, r.IsDir, r.Size, L.T(r.Problem), "", L.T("Abgebrochen"))); continue; }
                if ((++i & 63) == 0) p.Text = (permanent ? L.T("Lösche …") : L.T("Verschiebe in Quarantäne …")) + " " + L.F("{0} von {1}", i.ToString("N0"), items.Count.ToString("N0"));
                uint attr; long size, wt; int err;
                if (!Native.GetInfo(src, out attr, out size, out wt, out err))
                {
                    res.Add(Result(C.ResSkip, what, r.Dir, r.Name, r.IsDir, r.Size, L.T(r.Problem), "", Skip("nicht mehr vorhanden"))); continue;
                }
                if (r.Problem == P.Zero && size != 0)
                {
                    res.Add(Result(C.ResSkip, what, r.Dir, r.Name, r.IsDir, size, L.T(r.Problem), "", Skip("Datei ist inzwischen nicht mehr leer"))); continue;
                }
                // KI-Hinweise beruhen nur auf Name und Merkmalen: hat sich die Datei seither geändert, gilt der Hinweis nicht mehr
                if (r.Cat == C.KiHint && CleanupHints.Changed(r, size, wt))
                {
                    res.Add(Result(C.ResSkip, what, r.Dir, r.Name, r.IsDir, size, L.T(r.Problem), "", Skip(CleanupHints.ChangedReason))); continue;
                }
                if (permanent)
                {
                    bool ok = r.IsDir ? Native.DeleteTree(src, out err) : Native.DeleteFile(src, out err);
                    if (ok) res.Add(Result(C.ResOk, "Gelöscht", r.Dir, r.Name, r.IsDir, r.Size, L.T(r.Problem), "", "OK"));
                    else res.Add(Result(C.ResErr, what, r.Dir, r.Name, r.IsDir, r.Size, L.T(r.Problem), "", L.T("Fehler") + ": " + Native.ErrText(err)));
                }
                else
                {
                    string dstDir = Native.Join(qDir, SourcePathAsFolders(r.Dir));
                    string error;
                    if (!Native.EnsureDir(dstDir, out err))
                    {
                        res.Add(Result(C.ResErr, what, r.Dir, r.Name, r.IsDir, r.Size, L.T(r.Problem), dstDir, L.T("Fehler") + ": " + L.T("Quarantäne-Ordner kann nicht angelegt werden") + " – " + Native.ErrText(err))); continue;
                    }
                    string dst = FreeTarget(dstDir, r.Name);
                    if (MoveAny(src, dst, r.IsDir, p, out error)) res.Add(Result(C.ResOk, "Quarantäne", r.Dir, r.Name, r.IsDir, r.Size, L.T(r.Problem), dst, "OK"));
                    else if (error == Cancelled) res.Add(Result(C.ResSkip, what, r.Dir, r.Name, r.IsDir, r.Size, L.T(r.Problem), "", L.T("Abgebrochen")));
                    else res.Add(Result(C.ResErr, what, r.Dir, r.Name, r.IsDir, r.Size, L.T(r.Problem), dst, L.T("Fehler") + ": " + error));
                }
            }
            return res;
        }

        static string SourcePathAsFolders(string dir)
        {
            // kompletter Ursprungspfad als Unterordner: "D:\A\B" -> "D\A\B", "\\nas\share\A" -> "nas\share\A"
            string s = dir.TrimStart('\\').Replace(":", "");
            return s.TrimEnd('\\');
        }

        public static List<Rec> ExecBig(List<BigItem> items, string qDir, bool permanent, Progress p)
        {
            var res = new List<Rec>();
            var dels = items.Where(x => x.Delete).Select(x => x.R).ToList();
            if (dels.Count > 0) res.AddRange(ExecDelete(dels, qDir, permanent, p));
            foreach (BigItem it in items.Where(x => x.Move))
            {
                Rec r = it.R;
                string src = r.FullPath;
                if (p.Cancel) { res.Add(Result(C.ResSkip, "Verschieben", r.Dir, r.Name, false, r.Size, L.T(r.Problem), "", L.T("Abgebrochen"))); continue; }
                string target = (it.Target ?? "").Trim().Trim('"');
                while (target.Length > 3 && target.EndsWith("\\")) target = target.Substring(0, target.Length - 1);
                string destDir = it.KeepPath ? Native.Join(target, SourcePathAsFolders(r.Dir)) : target;
                string dst = Native.Join(destDir, r.Name);
                p.Text = L.F("Verschiebe {0} …", r.Name);
                uint attr; long size, wt; int err;
                if (!Native.GetInfo(src, out attr, out size, out wt, out err))
                {
                    res.Add(Result(C.ResSkip, "Verschieben", r.Dir, r.Name, false, r.Size, L.T(r.Problem), dst, Skip("nicht mehr vorhanden"))); continue;
                }
                if (Native.Exists(dst))
                {
                    res.Add(Result(C.ResSkip, "Verschieben", r.Dir, r.Name, false, size, L.T(r.Problem), dst, Skip("am Ziel existiert bereits eine Datei mit diesem Namen"))); continue;
                }
                if (!Native.EnsureDir(destDir, out err))
                {
                    res.Add(Result(C.ResErr, "Verschieben", r.Dir, r.Name, false, size, L.T(r.Problem), dst, L.T("Fehler") + ": " + L.T("Zielordner kann nicht angelegt werden") + " – " + Native.ErrText(err))); continue;
                }
                bool sameVol = string.Equals(Native.VolumeRoot(src), Native.VolumeRoot(dst), StringComparison.OrdinalIgnoreCase);
                if (sameVol && Native.Move(src, dst, false, out err))
                {
                    res.Add(Result(C.ResOk, "Verschoben", r.Dir, r.Name, false, size, L.T(r.Problem), dst, "OK")); continue;
                }
                long free = Native.FreeSpace(destDir);
                if (free >= 0 && free < size)
                {
                    res.Add(Result(C.ResErr, "Verschieben", r.Dir, r.Name, false, size, L.T(r.Problem), dst,
                        L.T("Fehler") + ": " + L.F("zu wenig Platz am Ziel (frei {0}, benötigt {1})", Fmt.Size(free), Fmt.Size(size)))); continue;
                }
                string error;
                if (!CopyVerified(src, dst, size, p, out error))
                {
                    res.Add(Result(error == Cancelled ? C.ResSkip : C.ResErr, "Verschieben", r.Dir, r.Name, false, size, L.T(r.Problem), dst,
                        (error == Cancelled ? L.T("Abgebrochen") : L.T("Fehler") + ": " + error) + " – " + L.T("Original unverändert"))); continue;
                }
                Native.SetWriteTime(dst, wt);
                if (Native.DeleteFile(src, out err)) res.Add(Result(C.ResOk, "Verschoben", r.Dir, r.Name, false, size, L.T("Kopie per Prüfsumme bestätigt"), dst, "OK"));
                else res.Add(Result(C.ResErr, "Verschieben", r.Dir, r.Name, false, size, L.T(r.Problem), dst, L.F("Kopiert und geprüft, aber Original konnte nicht gelöscht werden: {0}", Native.ErrText(err))));
            }
            return res;
        }

        static bool CopyVerified(string src, string dst, long size, Progress p, out string error)
        {
            error = null;
            var buf = new byte[4 << 20];
            try
            {
                byte[] h1, h2;
                using (var sha = SHA256.Create())
                {
                    using (var fi = Native.OpenRead(src))
                    using (var fo = Native.OpenCreate(dst))
                    {
                        long done = 0; int n;
                        while ((n = fi.Read(buf, 0, buf.Length)) > 0)
                        {
                            if (p.Cancel) throw new OperationCanceledException();
                            fo.Write(buf, 0, n);
                            sha.TransformBlock(buf, 0, n, null, 0);
                            done += n;
                            p.Text = L.F("Kopiere {0} … {1} % ({2})", Native.NameOf(src), size > 0 ? (done * 100 / size) : 100, Fmt.Size(done));
                        }
                        sha.TransformFinalBlock(buf, 0, 0);
                        h1 = sha.Hash;
                        fo.Flush(true);
                    }
                }
                using (var sha = SHA256.Create())
                using (var fi = Native.OpenRead(dst))
                {
                    long done = 0; int n;
                    while ((n = fi.Read(buf, 0, buf.Length)) > 0)
                    {
                        if (p.Cancel) throw new OperationCanceledException();
                        sha.TransformBlock(buf, 0, n, null, 0);
                        done += n;
                        p.Text = L.F("Prüfe Kopie von {0} … {1} %", Native.NameOf(src), size > 0 ? (done * 100 / size) : 100);
                    }
                    sha.TransformFinalBlock(buf, 0, 0);
                    h2 = sha.Hash;
                }
                if (!h1.SequenceEqual(h2))
                {
                    int e; Native.DeleteFile(dst, out e);
                    error = L.T("Prüfsumme der Kopie stimmt nicht mit dem Original überein");
                    return false;
                }
                return true;
            }
            catch (OperationCanceledException)
            {
                int e; Native.DeleteFile(dst, out e);
                error = Cancelled;
                return false;
            }
            catch (Exception ex)
            {
                int e; Native.DeleteFile(dst, out e);
                error = ex.Message;
                return false;
            }
        }

        static bool InQuarantine(string d, string qDir)
        {
            if (d.IndexOf("\\" + Rules.QuarantinePrefix, StringComparison.Ordinal) >= 0) return true;   // Ordner früherer Programmversionen
            return qDir != null && d.Length > qDir.Length + 1 && d.StartsWith(qDir + "\\", StringComparison.OrdinalIgnoreCase);
        }

        // ================= Rückgängig =================
        public static List<Rec> Undo(string csvFile, string qDir, Progress p)
        {
            var res = new List<Rec>();
            List<string[]> rows = Csv.Read(csvFile);
            if (rows.Count == 0) throw new InvalidOperationException(L.T("Die Datei ist leer."));
            string[] h = rows[0];
            if (h.Length > 0 && h[0].Length > 0 && h[0][0] == '\uFEFF') h[0] = h[0].Substring(1);
            // Überschriften können in jeder Programmsprache geschrieben sein – auf die deutschen Schlüssel zurückführen
            for (int k = 0; k < h.Length; k++) h[k] = L.Canon(h[k]);
            int iOld = Array.IndexOf(h, "Alter Pfad"), iNew = Array.IndexOf(h, "Neuer Pfad"), iAct = Array.IndexOf(h, "Aktion"), iSt = Array.IndexOf(h, "Status"),
                iDir = Array.IndexOf(h, "Typ"), iSize = Array.IndexOf(h, "Größe (Bytes)");
            if (iOld < 0 || iNew < 0 || iAct < 0 || iSt < 0) throw new InvalidOperationException(L.T("Das ist keine Ergebnisdatei dieses Programms (Spalten fehlen)."));
            var qDirs = new HashSet<string>(StringComparer.Ordinal);
            int n = 0;
            for (int i = rows.Count - 1; i >= 1; i--)
            {
                string[] r = rows[i];
                if (r.Length <= Math.Max(Math.Max(iOld, iNew), Math.Max(iAct, iSt))) continue;
                string actShown = r[iAct], act = L.Canon(actShown);
                if (r[iSt] != "OK" || (act != "Umbenannt" && act != "Verschoben" && act != "Quarantäne" && act != "Verweis angepasst")) continue;
                actShown = L.T(act);
                string oldP = r[iOld], newP = r[iNew];
                if (oldP.Length == 0 || newP.Length == 0) continue;
                bool isDir = iDir >= 0 && L.Canon(r[iDir]) == "(Ordner)";
                long size = 0;
                if (iSize >= 0) long.TryParse(r[iSize], out size);
                string dir = Native.ParentOf(oldP) ?? "", name = Native.NameOf(oldP);
                if (p.Cancel) { res.Add(Result(C.ResSkip, "Rückgängig", dir, name, isDir, size, actShown, newP, L.T("Abgebrochen"))); continue; }
                if ((++n & 63) == 0) p.Text = L.T("Mache rückgängig …") + " " + n.ToString("N0");
                if (!Native.Exists(newP)) { res.Add(Result(C.ResSkip, "Rückgängig", dir, name, isDir, size, actShown, newP, Skip("am neuen Ort nicht mehr vorhanden"))); continue; }
                if (act == "Verweis angepasst")
                {
                    // Sicherung aus der Quarantäne zurückholen; die geänderte Fassung wird ersetzt
                    int e1; string err1;
                    if (Native.Exists(oldP) && !Native.DeleteFile(oldP, out e1))
                        res.Add(Result(C.ResErr, "Rückgängig", dir, name, false, size, actShown, newP, L.T("Fehler") + ": " + Native.ErrText(e1)));
                    else if (!MoveAny(newP, oldP, false, p, out err1))
                        res.Add(Result(err1 == Cancelled ? C.ResSkip : C.ResErr, "Rückgängig", dir, name, false, size, actShown, newP, err1 == Cancelled ? L.T("Abgebrochen") : L.T("Fehler") + ": " + err1));
                    else
                    {
                        res.Add(Result(C.ResOk, "Rückgängig", dir, name, false, size, L.F("{0} zurückgenommen", actShown), newP, L.T("Wiederhergestellt")));
                        qDirs.Add(Native.ParentOf(newP));
                    }
                    continue;
                }
                bool sameKey = string.Equals(Native.ParentOf(oldP), Native.ParentOf(newP), StringComparison.Ordinal) && Rules.Key(Native.NameOf(oldP)) == Rules.Key(Native.NameOf(newP));
                if (!sameKey && Native.Exists(oldP)) { res.Add(Result(C.ResSkip, "Rückgängig", dir, name, isDir, size, actShown, newP, Skip("ursprünglicher Ort ist inzwischen belegt"))); continue; }
                int err; string error;
                if (!Native.EnsureDir(Native.ParentOf(oldP), out err))
                    res.Add(Result(C.ResErr, "Rückgängig", dir, name, isDir, size, actShown, newP, L.T("Fehler") + ": " + Native.ErrText(err)));
                else if (!MoveAny(newP, oldP, isDir, p, out error))
                    res.Add(Result(error == Cancelled ? C.ResSkip : C.ResErr, "Rückgängig", dir, name, isDir, size, actShown, newP, error == Cancelled ? L.T("Abgebrochen") : L.T("Fehler") + ": " + error));
                else
                {
                    res.Add(Result(C.ResOk, "Rückgängig", dir, name, isDir, size, L.F("{0} zurückgenommen", actShown), newP, L.T("Wiederhergestellt")));
                    if (act == "Quarantäne") qDirs.Add(Native.ParentOf(newP));
                }
            }
            // leere Quarantäne-Ordner aufräumen
            if (CleanupQuarantine) foreach (string d0 in qDirs.OrderByDescending(x => x.Length))
            {
                string d = d0;
                // nur Unterordner der Quarantäne entfernen, nie den Quarantäne-Ordner selbst oder etwas außerhalb
                while (d != null && InQuarantine(d, qDir) && Native.RemoveEmptyDir(d)) d = Native.ParentOf(d);
            }
            return res;
        }
    }
}
