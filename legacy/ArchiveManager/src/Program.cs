using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace ToxArchiv
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Settings.Load(Application.StartupPath);
            // Testmodus: --shot <Ordner> <png> [Sprache] [settings|info|crit|critedit|status|…] [data=<Testordner>]  – speichert ein Bildschirmfoto und beendet sich
            bool shot = args.Length >= 3 && args[0] == "--shot";
            // Dialog-Angabe "cachesave"/"cached": Test des Speicherns und Wiederladens der Befundliste (schreibt dann wirklich)
            if (shot && !(args.Length >= 5 && args[4].StartsWith("cache"))) Settings.ReadOnly = true;
            bool cli = args.Length >= 3 && args[0] == "--cli";
            // Abkürzungsliste anlegen bzw. alte abkuerzungen.txt übernehmen (erst nach ReadOnly; die Selbsttests nutzen eigene Ordner,
            // die Sicherung braucht keine Abkürzungen und schreibt die ini nicht)
            if (!(cli && (args[1] == "selftest" || args[1] == "job"))) Abbr.Init(Application.StartupPath);
            if (cli) return Cli(args);
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate (object s, System.Threading.ThreadExceptionEventArgs e)
            {
                MessageBox.Show(L.T("Unerwarteter Fehler:") + "\r\n\r\n" + e.Exception.Message, "CSS ArchiveManager", MessageBoxButtons.OK, MessageBoxIcon.Error);
            };
            string forced = shot && args.Length >= 4 ? args[3] : null;
            string shotMode = shot && args.Length >= 5 && !args[4].StartsWith(@"data=", StringComparison.OrdinalIgnoreCase) ? args[4] : null;
            if (shot)
            {
                // Testdatenordner der Sicherung: data=<Ordner> (Aufträge, Konten, rclone-Konfiguration nur von dort)
                string data = null;
                for (int i = 3; i < args.Length; i++)
                    if (args[i].StartsWith(@"data=", StringComparison.OrdinalIgnoreCase)) data = args[i].Substring(5);
                if (!string.IsNullOrWhiteSpace(data)) BackupPaths.DataDirOverride = Path.GetFullPath(data);
                else if (IsBackupShot(shotMode))
                {
                    // nie die echten Konten oder Aufträge des Benutzers in einem Bildschirmfoto
                    Console.Error.WriteLine(@"--shot " + shotMode + @": data=<Testordner> fehlt");
                    return 2;
                }
            }
            MainForm f;
            do
            {
                // Sprache: gespeicherte Einstellung, sonst die Sprache von Windows
                L.Init(forced ?? Settings.Get("Sprache", L.Detect()));
                f = new MainForm();
                if (shot) { f.AutoPath = args[1]; f.ShotFile = args[2]; f.ShotDialog = shotMode; }
                Application.Run(f);
            } while (f.RestartRequested);
            return 0;
        }

        /// <summary>Shot-Modi der Sicherung (Zielassistent, Konten, Auftragsfenster, Bereich „Sichern“, Vergleich): laufen nur
        /// mit data=&lt;Testordner&gt;, damit ein Bildschirmfoto nie die echten Konten oder Aufträge des Benutzers zeigt.</summary>
        internal static bool IsBackupShot(string mode)
        {
            if (string.IsNullOrEmpty(mode)) return false;
            foreach (string m in new[] { @"ziel", @"konten", @"auftrag", @"sichern", @"vergleich" })
                if (mode == m || mode.StartsWith(m + ":", StringComparison.Ordinal)) return true;
            return false;
        }

        // Automatischer Modus ohne Oberfläche (für Tests und Skripte):
        //   --cli <toxic|deep|delete|repair|paths|names|undo|job> <Ordner bzw. CSV> [csv=Datei] [maxpath=N] [maxname=N] [maxsize=Bytes] [maxitems=N] [permanent=1] [zero=1]
        static int Cli(string[] a)
        {
            string fn = a[1];
            var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string s in a.Skip(3)) { int i = s.IndexOf('='); if (i > 0) kv[s.Substring(0, i)] = s.Substring(i + 1); }
            string csv = kv.ContainsKey("csv") ? kv["csv"] : null;
            L.Init(kv.ContainsKey("lang") ? kv["lang"] : Settings.Get("Sprache", "de"));
            // Test: --cli selftest <Bereich> [csv=Ausgabedatei] – Rückgabe = Anzahl der Fehler
            if (fn == "selftest") return SelfTest.Run(a[2], csv);
            // Test: --cli keycheck <Schlüssel> [model=…] [csv=Datei für die Meldung] – Rückgabe 0 = gültig, 11 = abgelehnt, 12 = nicht prüfbar
            if (fn == "keycheck")
            {
                Claude.KeyCheck r = Claude.CheckKey(a[2], kv.ContainsKey("model") ? kv["model"] : Claude.Model);
                if (csv != null) System.IO.File.WriteAllText(csv, r.Message);
                return r.Ok ? 0 : r.Offline ? 12 : 11;
            }
            // Sicherung: --cli job <Name|Id> [ziel=<Name|Id>] [full=1] [dryrun=1] [data=<Ordner>] [lang=de|en]
            if (fn == "job") return BackupCli.Run(a[2], kv);
            var p = new Progress();
            string exeDir = Application.StartupPath;
            List<Rec> res;
            string quar = kv.ContainsKey("quar") ? kv["quar"] : System.IO.Path.Combine(exeDir, "Quarantäne");
            if (fn == "undo") res = Engine.Undo(a[2], quar, p);
            else
            {
                PathCheck pc = PathCheck.Validate(a[2]);
                if (!pc.CanScan) return 2;
                var o = new Options();
                o.Root = pc.Path;
                if (kv.ContainsKey("maxpath")) o.MaxPath = int.Parse(kv["maxpath"]);
                if (kv.ContainsKey("maxname")) o.MaxName = int.Parse(kv["maxname"]);
                if (kv.ContainsKey("maxsize")) o.MaxSize = long.Parse(kv["maxsize"]);
                if (kv.ContainsKey("maxitems")) o.MaxItems = int.Parse(kv["maxitems"]);
                if (kv.ContainsKey("maxdepth")) o.MaxDepth = int.Parse(kv["maxdepth"]);
                o.Deep = fn == "deep" || kv.ContainsKey("deep");
                o.ICloud = kv.ContainsKey("icloud");
                o.Exclude = quar;
                var sc = new Scanner(o, p);
                sc.Collect = true;
                sc.Run();
                // Ideenspeicher: --cli wordcount <Ordner> [maxname=N] – Wörter des Ordners zählen (wie nach dem Speichern einer Befundliste)
                if (fn == "wordcount") { WordStats.Update(o.Root, sc); return 0; }
                // Test: reeval=maxname:60,maxpath:200,… berechnet die Befunde mit anderen Grenzwerten neu und vergleicht mit frischem Einlesen
                // (Rückgabe 8 = Abweichung, Unterschiede in <csv>.diff)
                if (kv.ContainsKey("reeval"))
                {
                    var o2 = new Options { Root = o.Root, MaxPath = o.MaxPath, MaxName = o.MaxName, MaxItems = o.MaxItems, MaxDepth = o.MaxDepth, MaxSize = o.MaxSize,
                        PrefixLen = o.PrefixLen, ICloud = o.ICloud, ByteNames = o.ByteNames, Exclude = o.Exclude };
                    foreach (string part in kv["reeval"].Split(','))
                    {
                        string[] x = part.Split(':');
                        switch (x[0])
                        {
                            case "maxpath": o2.MaxPath = int.Parse(x[1]); break;
                            case "maxname": o2.MaxName = int.Parse(x[1]); break;
                            case "maxitems": o2.MaxItems = int.Parse(x[1]); break;
                            case "maxdepth": o2.MaxDepth = int.Parse(x[1]); break;
                            case "maxsize": o2.MaxSize = long.Parse(x[1]); break;
                            case "prefix": o2.PrefixLen = int.Parse(x[1]); break;
                            case "icloud": o2.ICloud = x[1] == "1"; break;
                            case "bytes": o2.ByteNames = x[1] == "1"; break;
                        }
                    }
                    Scanner basis = sc;
                    if (kv.ContainsKey("viacache"))
                    {
                        // über die gespeicherte Befundliste: speichern, wieder laden und mit dem geladenen Verzeichnis neu bewerten
                        ScanCache.Save(sc, o, DateTime.Now);
                        CachedScan cs = ScanCache.Load(o.Root);
                        if (cs == null || cs.Scan.Index == null || cs.Opt == null || cs.Opt.Key() != o.Key()) return 10;
                        basis = cs.Scan;
                    }
                    List<Rec> re = Scanner.Reevaluate(basis.Recs, basis.Index, o2);
                    var fresh2 = new Scanner(o2, new Progress()); fresh2.Run();
                    Csv.Write("reeval", re, exeDir, csv);
                    return SameRecs(re, fresh2.Recs, csv ?? Path.Combine(exeDir, "reeval")) ? 0 : 8;
                }
                var abbr = Abbr.Active();
                bool online = kv.ContainsKey("online");
                var probs = new List<Rec>();
                switch (fn)
                {
                    case "dups":
                        {
                            var groups = Engine.FindDuplicates(sc.AllFiles, online, p, probs);
                            if (kv.ContainsKey("remove"))
                                res = Engine.ExecDelete(groups.SelectMany(g => g.Files.Skip(1)).Select(f => Engine.FileRec(C.Dup, P.Same, f, "")).ToList(), quar, kv.ContainsKey("permanent"), p);
                            else res = Engine.DupRecs(groups).Concat(probs).ToList();
                            break;
                        }
                    case "locked":
                        { int skipped; res = Engine.CheckContent(sc.AllFiles, online, p, out skipped); break; }
                    case "refs":
                        {
                            var refs = Engine.FindRefs(sc.AllFiles, online, p, probs);
                            if (kv.ContainsKey("fix")) res = Engine.ExecRefFixes(Engine.PlanRefFixes(refs, sc.AllFiles), quar, p);
                            else res = Engine.RefRecs(refs, o.Root).Concat(probs).ToList();
                            break;
                        }
                    case "manifest":
                        { int n; long b; res = Engine.WriteManifest(sc.AllFiles, o.Root, kv["out"], online, p, out n, out b); break; }
                    case "verify":
                        { int ok, listed; res = Engine.VerifyManifest(sc.AllFiles, o.Root, kv["manifest"], online, p, out ok, out listed); break; }
                    case "empty":
                        res = Engine.ExecEmptyDirs(sc.Recs.Where(r => r.Problem == P.EmptyDir).ToList(), o.Root, quar, kv.ContainsKey("permanent"), p);
                        break;
                    case "delete":
                        res = Engine.ExecDelete(sc.Recs.Where(r => r.Cat == C.Junk || (kv.ContainsKey("zero") && r.Problem == P.Zero)).ToList(),
                            quar, kv.ContainsKey("permanent"), p);
                        break;
                    case "repair": res = Engine.ExecRenames(Engine.PlanRepair(sc.Recs, p), p); break;
                    case "names":
                    case "paths":
                        {
                            // ai=1: Namen, die sonst abgeschnitten würden, von Claude kürzen lassen; plan=1: nur planen, nicht umbenennen
                            AiNames ai = kv.ContainsKey("ai") ? new AiNames() : null;
                            Func<List<Proposal>> plan = () => fn == "names" ? Engine.PlanShortNames(sc.Recs, o, abbr, p, ai) : Engine.PlanShortPaths(sc.Recs, o, abbr, p, ai);
                            List<Proposal> props = plan();
                            if (ai != null && ai.Pending.Count > 0)
                            {
                                string err = Claude.Shorten(ai, L.Current, abbr, p);
                                if (err != null) { Console.Error.WriteLine(err); return 7; }
                                ai.Collecting = false;
                                props = plan();
                            }
                            if (kv.ContainsKey("plan"))
                            {
                                File.WriteAllLines(csv ?? Path.Combine(exeDir, "plan.txt"), props.Select(x => x.OldName + "\t" + x.NewName + "\t" + x.Reason + "\t" + x.OriginText() + "\t" + x.OriginDetail().Replace("\n", " | ")));
                                return 0;
                            }
                            res = Engine.ExecRenames(props, p);
                            break;
                        }
                    default: res = sc.Recs; break;
                }
                if (kv.ContainsKey("refs") && (fn == "repair" || fn == "names" || fn == "paths"))
                    res.AddRange(Engine.UpdateRefsAfterRename(o, res, quar, p));
                // Test: verify=1 vergleicht die fortgeschriebene Befundliste mit einem vollständigen Neu-Einlesen (Rückgabe 5 = Abweichung, 6 = nicht fortschreibbar)
                if (kv.ContainsKey("verify") && !object.ReferenceEquals(res, sc.Recs))
                {
                    MetaIndex mergedIdx;
                    List<Rec> merged = Scanner.Merge(sc.Recs, sc.Index, res.Where(r => r.Cat != C.ResSkip).ToList(), o, p, out mergedIdx);
                    var fresh = new Scanner(o, new Progress());
                    fresh.Run();
                    Csv.Write(fn, res, exeDir, csv);
                    if (merged == null) return 6;
                    // das fortgeschriebene Verzeichnis muss dieselben Befunde ergeben wie frisches Einlesen (Rückgabe 9 = Abweichung)
                    if (mergedIdx == null || !SameRecs(Scanner.Reevaluate(merged, mergedIdx, o), fresh.Recs, (csv ?? Path.Combine(exeDir, "verify")) + ".idx")) return 9;
                    Func<Rec, string> key = r => r.Cat + "\t" + r.Problem + "\t" + r.Dir + "\t" + r.Name + "\t" + r.IsDir + "\t" + r.Size + "\t" + r.Detail;
                    List<string> ma = merged.Select(key).ToList(), fb = fresh.Recs.Select(key).ToList();
                    if (!ma.SequenceEqual(fb))
                    {
                        var d = ma.Except(fb).Select(s => "- " + s).Concat(fb.Except(ma).Select(s => "+ " + s)).ToList();
                        d.Insert(0, ma.Count + " / " + fb.Count);
                        System.IO.File.WriteAllLines((csv ?? System.IO.Path.Combine(exeDir, "verify")) + ".diff", d.ToArray());
                        return 5;
                    }
                    return 0;
                }
            }
            Csv.Write(fn, res, exeDir, csv);
            return 0;
        }

        /// <summary>Vergleicht zwei Befundlisten unabhängig von der Reihenfolge; Unterschiede landen in &lt;file&gt;.diff.</summary>
        static bool SameRecs(List<Rec> a, List<Rec> b, string file)
        {
            Func<Rec, string> key = r => r.Cat + "\t" + r.Problem + "\t" + r.Dir + "\t" + r.Name + "\t" + r.IsDir + "\t" + r.Size + "\t" + r.Detail;
            List<string> ka = a.Select(key).OrderBy(s => s, StringComparer.Ordinal).ToList(), kb = b.Select(key).OrderBy(s => s, StringComparer.Ordinal).ToList();
            if (ka.SequenceEqual(kb)) return true;
            var d = ka.Except(kb).Select(s => "- " + s).Concat(kb.Except(ka).Select(s => "+ " + s)).ToList();
            d.Insert(0, ka.Count + " / " + kb.Count);
            File.WriteAllLines(file + ".diff", d.ToArray());
            return false;
        }
    }
}
