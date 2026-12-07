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
            if (args.Length >= 3 && args[0] == "--cli") return Cli(args);
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate (object s, System.Threading.ThreadExceptionEventArgs e)
            {
                MessageBox.Show(L.T("Unerwarteter Fehler:") + "\r\n\r\n" + e.Exception.Message, "CSS ArchiveManager", MessageBoxButtons.OK, MessageBoxIcon.Error);
            };
            // Testmodus: --shot <Ordner> <png> [Sprache] [settings|info]  – speichert ein Bildschirmfoto und beendet sich
            bool shot = args.Length >= 3 && args[0] == "--shot";
            // Dialog-Angabe "cachesave"/"cached": Test des Speicherns und Wiederladens der Befundliste (schreibt dann wirklich)
            if (shot && !(args.Length >= 5 && args[4].StartsWith("cache"))) Settings.ReadOnly = true;
            string forced = shot && args.Length >= 4 ? args[3] : null;
            MainForm f;
            do
            {
                // Sprache: gespeicherte Einstellung, sonst die Sprache von Windows
                L.Init(forced ?? Settings.Get("Sprache", L.Detect()));
                f = new MainForm();
                if (shot) { f.AutoPath = args[1]; f.ShotFile = args[2]; f.ShotDialog = args.Length >= 5 ? args[4] : null; }
                Application.Run(f);
            } while (f.RestartRequested);
            return 0;
        }

        // Automatischer Modus ohne Oberfläche (für Tests und Skripte):
        //   --cli <toxic|deep|delete|repair|paths|names|undo> <Ordner bzw. CSV> [csv=Datei] [maxpath=N] [maxname=N] [maxsize=Bytes] [maxitems=N] [permanent=1] [zero=1]
        static int Cli(string[] a)
        {
            string fn = a[1];
            var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string s in a.Skip(3)) { int i = s.IndexOf('='); if (i > 0) kv[s.Substring(0, i)] = s.Substring(i + 1); }
            string csv = kv.ContainsKey("csv") ? kv["csv"] : null;
            L.Init(kv.ContainsKey("lang") ? kv["lang"] : Settings.Get("Sprache", "de"));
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
                var abbr = Rules.LoadAbbr(exeDir);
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
                                string err = Claude.Shorten(ai, L.Current, p);
                                if (err != null) { Console.Error.WriteLine(err); return 7; }
                                ai.Collecting = false;
                                props = plan();
                            }
                            if (kv.ContainsKey("plan"))
                            {
                                File.WriteAllLines(csv ?? Path.Combine(exeDir, "plan.txt"), props.Select(x => x.OldName + "\t" + x.NewName + "\t" + x.Reason));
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
                    List<Rec> merged = Scanner.Merge(sc.Recs, res.Where(r => r.Cat != C.ResSkip).ToList(), o, p);
                    var fresh = new Scanner(o, new Progress());
                    fresh.Run();
                    Csv.Write(fn, res, exeDir, csv);
                    if (merged == null) return 6;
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
    }
}
