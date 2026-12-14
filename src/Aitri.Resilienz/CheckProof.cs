using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Aitri.Resilienz
{
    /// <summary>
    /// Prüfungen des Dateiinhalts auf einer Auswahl aus dem Dateimanager (Plan U3, Teil 3): geschützte oder beschädigte Dateien finden und
    /// der Nachweis über eine SHA-256-Prüfsummenliste (erstellen, später damit vergleichen). Pfade in der Liste zählen ab dem gemeinsamen
    /// Ordner der Auswahl – bei einem gewählten Ordner ab ihm selbst. Nur online vorhandene Dateien werden nicht gelesen (kein Download).
    /// </summary>
    public static class CheckProof
    {
        /// <summary>Alle Dateien der Auswahl (Ordner mit allem darunter) und der gemeinsame Ordner, ab dem Pfade zählen.</summary>
        public static List<ScanItem> Files(IReadOnlyList<string> paths, Func<string, Options> options, Progress p, List<string> problems, out string root)
        {
            List<string> folders;
            Dictionary<string, HashSet<string>> files;
            CheckRun.Split(paths, problems, out folders, out files);
            root = CommonRoot(folders.Count == 1 && files.Count == 0 ? folders : folders.Select(Parent).Concat(files.Keys).ToList());
            var res = new List<ScanItem>();
            foreach (string folder in folders)
            {
                if (p.Cancel) break;
                var s = new Scanner(options(folder), p) { Collect = true };
                try { s.Run(); }
                catch (Exception e) { problems.Add(folder + ": " + e.Message); continue; }
                res.AddRange(s.AllFiles);
            }
            foreach (string f in files.Values.SelectMany(x => x))
            {
                try
                {
                    var fi = new FileInfo(f);
                    res.Add(new ScanItem { Path = f, Size = fi.Length, WriteTime = fi.LastWriteTimeUtc.ToFileTimeUtc(), Attr = (uint)fi.Attributes });
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { problems.Add(f + ": " + e.Message); }
            }
            return res;
        }

        static string Parent(string folder) { return Path.GetDirectoryName(folder) ?? folder; }

        /// <summary>Längster gemeinsamer Ordner (ganze Ordnernamen, Groß-/Kleinschreibung egal); leer, wenn die Laufwerke verschieden sind.</summary>
        public static string CommonRoot(IReadOnlyList<string> dirs)
        {
            if (dirs.Count == 0) return "";
            string[] first = dirs[0].TrimEnd('\\').Split('\\');
            int n = first.Length;
            foreach (string d in dirs.Skip(1))
            {
                string[] parts = d.TrimEnd('\\').Split('\\');
                int i = 0;
                while (i < n && i < parts.Length && string.Equals(first[i], parts[i], StringComparison.OrdinalIgnoreCase)) i++;
                n = i;
            }
            if (n == 0) return "";
            string r = string.Join("\\", first.Take(n));
            return r.EndsWith(":") ? r + "\\" : r;
        }

        /// <summary>„Geschützte oder beschädigte Dateien finden“: Kennwort, verschlüsselte PDFs, beschädigt, Inhalt passt nicht zur Endung.</summary>
        public static CheckResult Content(IReadOnlyList<string> paths, Func<string, Options> options, Progress p)
        {
            var result = new CheckResult();
            DateTime start = DateTime.UtcNow;
            string root;
            List<ScanItem> files = Files(paths, options, p, result.Problems, out root);
            if (!p.Cancel)
            {
                int skipped;
                result.Recs = Engine.CheckContent(files, false, p, out skipped);
                result.Heading = L.F("Inhalt geprüft: {0} Dateien, {1} · {2} Befunde", N(files.Count), Fmt.Size(files.Sum(f => f.Size)), N(result.Recs.Count));
                if (skipped > 0) result.Heading += " · " + L.F("{0} nur online vorhandene Dateien nicht gelesen", N(skipped));
            }
            Finish(result, files, p, start);
            return result;
        }

        /// <summary>Schreibt die Prüfsummenliste der Auswahl nach <paramref name="file"/>; Befunde = Dateien, die nicht aufgenommen wurden.</summary>
        public static CheckResult Manifest(IReadOnlyList<string> paths, Func<string, Options> options, string file, Progress p)
        {
            var result = new CheckResult();
            DateTime start = DateTime.UtcNow;
            string root;
            List<ScanItem> files = Files(paths, options, p, result.Problems, out root);
            if (root.Length == 0) throw new InvalidOperationException(L.T("Die Auswahl liegt auf verschiedenen Laufwerken – dafür lässt sich keine gemeinsame Prüfsummenliste erstellen."));
            if (!p.Cancel)
            {
                int count;
                long bytes;
                string manFull = Path.GetFullPath(file);
                files = files.Where(f => !string.Equals(f.Path, manFull, StringComparison.OrdinalIgnoreCase)).ToList();
                result.Recs = Engine.WriteManifest(files, root, file, false, p, out count, out bytes);
                result.Heading = L.F("Prüfsummenliste gespeichert: {0} · {1} Dateien, {2} · Pfade ab {3}", file, N(count), Fmt.Size(bytes), root);
            }
            Finish(result, files, p, start);
            return result;
        }

        /// <summary>Vergleicht die Auswahl mit einer früher erstellten Prüfsummenliste: fehlend, verändert, neu hinzugekommen.</summary>
        public static CheckResult Verify(IReadOnlyList<string> paths, Func<string, Options> options, string manifest, Progress p)
        {
            var result = new CheckResult();
            DateTime start = DateTime.UtcNow;
            string root;
            List<ScanItem> files = Files(paths, options, p, result.Problems, out root);
            if (root.Length == 0) throw new InvalidOperationException(L.T("Die Auswahl liegt auf verschiedenen Laufwerken – dafür lässt sich keine gemeinsame Prüfsummenliste prüfen."));
            if (!p.Cancel)
            {
                int ok, listed;
                result.Recs = Engine.VerifyManifest(files, root, manifest, false, p, out ok, out listed);
                result.Heading = L.F("Verglichen mit {0}: {1} von {2} Dateien unverändert · {3} Abweichungen · Pfade ab {4}", Path.GetFileName(manifest), N(ok), N(listed), N(result.Recs.Count), root);
            }
            Finish(result, files, p, start);
            return result;
        }

        /// <summary>„Inhaltlich gleiche Dateien finden“: Größe, dann Anfang/Ende, zuletzt SHA-256; je Datei ein Befund mit ihrer Gruppe.</summary>
        public static CheckResult Duplicates(IReadOnlyList<string> paths, Func<string, Options> options, Progress p)
        {
            var result = new CheckResult();
            DateTime start = DateTime.UtcNow;
            string root;
            List<ScanItem> files = Files(paths, options, p, result.Problems, out root);
            if (!p.Cancel)
            {
                var problems = new List<Rec>();
                result.Dups = Engine.FindDuplicates(files, false, p, problems);
                result.Recs = Engine.DupRecs(result.Dups);
                result.Recs.AddRange(problems);
                long waste = result.Dups.Sum(g => g.Size * (g.Files.Count - 1));
                result.Heading = L.F("Inhaltlich gleich: {0} Gruppen, {1} überzählige Kopien, {2} doppelt belegt · geprüft {3} Dateien",
                    N(result.Dups.Count), N(result.Dups.Sum(g => g.Files.Count - 1)), Fmt.Size(waste), N(files.Count));
            }
            Finish(result, files, p, start);
            return result;
        }

        /// <summary>„Verweise auf Dateien auflisten“: Excel-Verknüpfungen, Hyperlinks, .lnk/.url – ins Leere, im Ordner, außerhalb. Ändert nichts.</summary>
        public static CheckResult References(IReadOnlyList<string> paths, Func<string, Options> options, Progress p)
        {
            var result = new CheckResult();
            DateTime start = DateTime.UtcNow;
            string root;
            List<ScanItem> files = Files(paths, options, p, result.Problems, out root);
            if (!p.Cancel)
            {
                var problems = new List<Rec>();
                List<RefInfo> refs = Engine.FindRefs(files, false, p, problems);
                result.Recs = Engine.RefRecs(refs, root.Length > 0 ? root : "?");
                result.Recs.AddRange(problems);
                result.Heading = L.F("Verweise: {0} gefunden, davon {1} ins Leere · geprüft {2} Dateien", N(refs.Count), N(refs.Count(x => !x.Exists)), N(files.Count));
            }
            Finish(result, files, p, start);
            return result;
        }

        static void Finish(CheckResult result, List<ScanItem> files, Progress p, DateTime start)
        {
            result.Files = files.Count;
            result.Bytes = files.Sum(f => f.Size);
            result.Cancelled = p.Cancel;
            result.Duration = DateTime.UtcNow - start;
        }

        static string N(long n) { return n.ToString("N0", CultureInfo.CurrentCulture); }
    }
}
