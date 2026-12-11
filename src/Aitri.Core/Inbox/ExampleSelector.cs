using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Aitri
{
    /// <summary>
    /// Ein Beispiel für die KI: Name (ohne Endung) und Ordner relativ zur Archivwurzel (nie ein vollständiger Pfad). <see cref="FromCorrection"/>:
    /// stammt aus einer Korrektur des Nutzers (Gelerntes).
    /// </summary>
    public sealed record Example(string Name, string Folder, bool FromCorrection);

    /// <summary>
    /// Wählt je Dokument die Beispiele, die mit der Anfrage an die KI gehen (Konzept 5.7) – lokal, aus Archivbestand und Gelerntem, nur Namen
    /// und relative Ordnerpfade, nie Inhalte alter Dateien.
    /// </summary>
    public static class ExampleSelector
    {
        /// <summary>
        /// Höchstens <paramref name="max"/> Beispiele. <b>Kandidaten-Absender</b>: Kurzformen der Liste, deren Lang- oder Kurzform als ganzes Wort
        /// im Text steht (ohne Groß-/Kleinschreibung, Zeilenumbrüche zählen als Leerzeichen). Reihenfolge: (1) Korrekturen mit Kandidaten-Absender,
        /// (2) Archiv und Freigaben mit Kandidaten-Absender, (3) der Rest nach Wortähnlichkeit (Jaccard über die kleingeschriebenen Wörter ab drei
        /// Buchstaben ohne Ziffern: Text gegen Betreff und Ordnernamen; bei Gelerntem gegen den ganzen Namen). Innerhalb einer Stufe (und bei
        /// gleicher Ähnlichkeit) neuere vor älteren: Archivdateien nach Datum im Namen, sonst Änderungszeit, Gelerntes nach dem Zeitpunkt der
        /// Freigabe. Eine Datei kommt höchstens einmal vor (Gelerntes geht der gleichen Datei im Archiv vor). Gelerntes mit anderer
        /// <see cref="LearnedEntry.Root"/> bleibt unberücksichtigt, ebenso Einträge mit Pfadangaben, die nicht relativ zur Wurzel sind.
        /// </summary>
        public static IReadOnlyList<Example> Select(ArchiveIndex index, IReadOnlyList<LearnedEntry> learned, SenderList senders, string documentText, int max)
        {
            ArgumentNullException.ThrowIfNull(index);
            ArgumentNullException.ThrowIfNull(learned);
            ArgumentNullException.ThrowIfNull(senders);
            if (max <= 0) return [];
            string text = Collapse(documentText ?? "");
            HashSet<string> candidates = CandidateSenders(senders, text);
            bool IsCandidate(string? sender)
                => !string.IsNullOrWhiteSpace(sender) && candidates.Contains(SenderSeeding.SenderKey(senders.ShortFor(sender) ?? sender));

            string root = FsPath.Normalize(index.Root);
            var own = new List<Item>();
            foreach (LearnedEntry l in learned)
            {
                if (l == null || !string.Equals(FsPath.Normalize(l.Root ?? ""), root, StringComparison.OrdinalIgnoreCase)) continue;
                string name = SchemaNameParser.StripExtension(l.FinalName ?? "");
                if (!Safe(name, l.FinalFolder, index.Root, out string folder)) continue;
                own.Add(new Item(name, folder, l.Corrected, l.TimeUtc, name, l.Sender, Learned: true));
            }
            var learnedKeys = own.Select(i => i.Key).ToHashSet(StringComparer.Ordinal);

            var archive = new List<Item>();
            foreach (ArchiveFile f in index.Files)
            {
                if (!Safe(f.Name, f.Folder, index.Root, out string folder)) continue;
                var item = new Item(f.Name, folder, false, f.Date is { } d ? d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc) : f.ModifiedUtc, f.Subject ?? f.Name, f.Sender, Learned: false);
                if (!learnedKeys.Contains(item.Key)) archive.Add(item);   // Gelerntes geht der gleichen Datei im Archiv vor
            }

            var result = new List<Example>();
            var taken = new HashSet<string>(StringComparer.Ordinal);
            void Take(IEnumerable<Item> items)
            {
                foreach (Item i in items)
                {
                    if (result.Count >= max) return;
                    if (taken.Add(i.Key)) result.Add(new Example(i.Name, i.Folder, i.Corrected));
                }
            }

            // 1. Korrekturen mit Kandidaten-Absender
            Take(own.Where(i => i.Corrected && IsCandidate(i.Sender)).OrderByDescending(i => i.When).ThenBy(i => i.Name, StringComparer.Ordinal));
            // 2. Archiv und Freigaben mit Kandidaten-Absender
            if (result.Count < max)
                Take(archive.Concat(own.Where(i => !i.Corrected)).Where(i => IsCandidate(i.Sender))
                    .OrderByDescending(i => i.When).ThenBy(i => i.Name, StringComparer.Ordinal));
            // 3. der Rest nach Wortähnlichkeit
            if (result.Count < max)
            {
                HashSet<string> doc = Words(text);
                Take(archive.Concat(own).Where(i => !taken.Contains(i.Key))
                    .Select(i => (Item: i, Score: Jaccard(doc, Words(i.Subject + " " + i.Folder))))
                    .OrderByDescending(x => x.Score).ThenByDescending(x => x.Item.When).ThenBy(x => x.Item.Name, StringComparer.Ordinal)
                    .Select(x => x.Item));
            }
            return result;
        }

        /// <summary>
        /// Die Ordner, die mit der Anfrage gehen (relativ zur Wurzel): alle, wenn es höchstens <paramref name="maxAll"/> sind; sonst die oberste
        /// Ebene plus alle Ordner unter den obersten Ordnern der gewählten Beispiele. Sortiert, die übergeordneten vor den untergeordneten.
        /// </summary>
        public static IReadOnlyList<string> FolderList(ArchiveIndex index, IReadOnlyList<Example> picked, int maxAll = 400)
        {
            ArgumentNullException.ThrowIfNull(index);
            ArgumentNullException.ThrowIfNull(picked);
            var all = new List<string>();
            foreach (string f in index.Folders)
                if (f.Length > 0 && Safe("x", f, index.Root, out string folder)) all.Add(folder);
            IEnumerable<string> list = all;
            if (all.Count > maxAll)
            {
                var tops = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (Example e in picked)
                    if (e.Folder.Length > 0) tops.Add(Top(e.Folder));
                list = all.Where(f => f.IndexOf(Path.DirectorySeparatorChar) < 0 || tops.Contains(Top(f)));
            }
            return list.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static string Top(string folder)
        {
            int i = folder.IndexOf(Path.DirectorySeparatorChar);
            return i < 0 ? folder : folder.Substring(0, i);
        }

        sealed record Item(string Name, string Folder, bool Corrected, DateTime When, string Subject, string? Sender, bool Learned)
        {
            public string Key { get; } = (Folder + "|" + Name).ToUpperInvariant();
        }

        /// <summary>
        /// Name und Ordner dürfen zur KI: der Name ohne Pfadteile, der Ordner relativ (kein Laufwerk, kein UNC, keine Wurzel, kein „..“, nicht
        /// die Archivwurzel selbst). <paramref name="folder"/> mit dem Trennzeichen des Systems, ohne Trennzeichen am Ende.
        /// </summary>
        static bool Safe(string name, string? folderIn, string root, out string folder)
        {
            folder = "";
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['/', '\\', ':']) >= 0 || name.Any(char.IsControl)) return false;
            string f = (folderIn ?? "").Trim().Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            if (f.Length == 0) return true;
            if (f.IndexOf(':') >= 0 || f.Any(char.IsControl) || Path.IsPathRooted(f) || f[0] == Path.DirectorySeparatorChar) return false;
            string[] segs = f.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            if (segs.Any(s => s == "." || s == "..")) return false;
            folder = string.Join(Path.DirectorySeparatorChar, segs);
            return root.Length == 0 || folder.IndexOf(root, StringComparison.OrdinalIgnoreCase) < 0;
        }

        // ---------- Absender im Text ----------

        static HashSet<string> CandidateSenders(SenderList senders, string text)
        {
            var found = new HashSet<string>(StringComparer.Ordinal);
            if (text.Length == 0) return found;
            var seen = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            bool Has(string form)
            {
                string f = Collapse(form);
                if (!seen.TryGetValue(f, out bool v)) seen[f] = v = ContainsWord(text, f);
                return v;
            }
            foreach (var (longForm, shortForm) in senders.Entries)
                if (Has(longForm) || Has(shortForm)) found.Add(SenderSeeding.SenderKey(shortForm));
            return found;
        }

        static bool ContainsWord(string text, string form)
        {
            if (form.Length == 0) return false;
            int from = 0;
            while (from <= text.Length - form.Length)
            {
                int i = text.IndexOf(form, from, StringComparison.OrdinalIgnoreCase);
                if (i < 0) return false;
                int end = i + form.Length;
                bool before = i == 0 || !char.IsLetterOrDigit(text[i - 1]);
                bool after = end >= text.Length || !char.IsLetterOrDigit(text[end]);
                if (before && after) return true;
                from = i + 1;
            }
            return false;
        }

        /// <summary>Jede Folge von Leerraum wird ein Leerzeichen, außen ohne.</summary>
        static string Collapse(string s)
        {
            var sb = new StringBuilder(s.Length);
            bool space = false;
            foreach (char c in s)
            {
                if (char.IsWhiteSpace(c)) { space = true; continue; }
                if (space && sb.Length > 0) sb.Append(' ');
                space = false;
                sb.Append(c);
            }
            return sb.ToString();
        }

        // ---------- Wortähnlichkeit ----------

        /// <summary>Die Wörter: Folgen von Buchstaben, ab drei Zeichen, klein (Ziffern trennen und zählen nie).</summary>
        static HashSet<string> Words(string s)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            int start = -1;
            for (int i = 0; i <= s.Length; i++)
            {
                bool letter = i < s.Length && char.IsLetter(s[i]);
                if (letter)
                {
                    if (start < 0) start = i;
                }
                else if (start >= 0)
                {
                    if (i - start >= 3) set.Add(s.Substring(start, i - start).ToLowerInvariant());
                    start = -1;
                }
            }
            return set;
        }

        static double Jaccard(HashSet<string> a, HashSet<string> b)
        {
            if (a.Count == 0 || b.Count == 0) return 0;
            int common = 0;
            foreach (string w in b) if (a.Contains(w)) common++;
            return common == 0 ? 0 : (double)common / (a.Count + b.Count - common);
        }
    }
}
