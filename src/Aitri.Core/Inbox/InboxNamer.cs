using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using static Aitri.KiAnswer;

namespace Aitri
{
    /// <summary>
    /// Die Anfrage des Belegeingangs an die KI (Konzept 5.5 Nr. 1, 5.7): die von „Namen aus dem Inhalt“ mit Ordner
    /// (<see cref="ContentNamer.BuildRequest"/> mit includeFolder), als Funktion <see cref="KiFeature.Inbox"/> und mit Dateiliste
    /// (<see cref="KiData.FileList"/>), ergänzt um die Beispiele „Name → Ordner“, die Ordnerliste, die Höchstlängen, die Ordnerregeln und – bei
    /// „Neu vorschlagen“ – den Hinweis des Autors. Gesendet werden <c>Content | Hints | Names | FileList</c>, Seitenbilder (<c>Images</c>) nur mit
    /// „Seitenbilder senden“ (<see cref="InboxJob.SendPageImages"/>). Nie ein vollständiger Pfad: nur der Scan-Name ohne Ordner und Pfade
    /// relativ zur Archivwurzel; Beispiele und Ordner, die nicht relativ unter der Wurzel liegen oder in einem ausgeschlossenen Teilbaum,
    /// fallen weg. Reine Textarbeit.
    /// </summary>
    public static class InboxNamer
    {
        /// <summary>Trenner der Ordner in der Anfrage (und in der Antwort; „/“ versteht die Prüfung auch).</summary>
        const char KiSeparator = '\\';

        const string FolderRules = @"

Rules for ""ordner"":
- It is a path relative to the archive root. In ""ordner"" (and only there) folders are separated by ""\"". Never an absolute path, a drive, a leading ""\"", ""."" or "".."", and never the archive root itself.
- Prefer an existing folder from the folder list and use its exact spelling. Where examples show documents of the same sender and the same kind, use their folder.
- Propose a new folder only if no existing folder fits. Name it in the style of its sibling folders (for example with the same kind of number prefix) and add at most one new level below an existing folder.";

        /// <summary>
        /// Die Anfrage für ein gescanntes Dokument. <paramref name="examples"/> und <paramref name="folders"/> kommen aus
        /// <see cref="ExampleSelector.Select"/> und <see cref="ExampleSelector.FolderList"/> (relativ zur Wurzel); <paramref name="scanName"/> ist
        /// der Name des Scans (ein Pfad davor wird abgeschnitten); <paramref name="userHint"/>: Hinweis des Autors für dieses Dokument oder
        /// null. Ein Seitenbild über <see cref="IDocumentReader.MaxImageBytes"/> wird nie gesendet: <see cref="ArgumentException"/>.
        /// </summary>
        public static KiRequest BuildRequest(InboxJob job, SenderList senders, DocumentContent doc,
            IReadOnlyList<Example> examples, IReadOnlyList<string> folders, string scanName, string? userHint)
        {
            ArgumentNullException.ThrowIfNull(job);
            ArgumentNullException.ThrowIfNull(senders);
            ArgumentNullException.ThrowIfNull(doc);
            ArgumentNullException.ThrowIfNull(examples);
            ArgumentNullException.ThrowIfNull(folders);
            NamingProfile naming = job.Naming ?? new NamingProfile();
            // Seitenbilder nur mit „Seitenbilder senden“ – auch wenn ein Aufrufer welche liefert
            DocumentContent d = job.SendPageImages ? doc : doc with { PageImages = [] };
            string name = NameOnly(scanName);
            KiRequest r = ContentNamer.BuildRequest(naming, senders, d, name, includeFolder: true);

            List<string[]> excluded = (job.Excluded ?? []).Where(e => e != null)
                .Select(e => e.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToArray())
                .Where(s => s.Length > 0).ToList();
            var exampleList = new JsonArray();
            foreach (Example e in examples)
            {
                if (e == null || !SafeName(e.Name) || Relative(e.Folder, excluded) is not { } folder) continue;
                exampleList.Add(new JsonObject { [@"name"] = e.Name, [@"folder"] = folder });
            }
            var folderList = new JsonArray();
            foreach (string f in folders)
                if (Relative(f, excluded) is { } folder) folderList.Add(JsonValue.Create(folder));

            int dot = name.LastIndexOf('.');
            int extLength = dot > 0 && dot < name.Length - 1 ? name.Length - dot : 0;
            int nameMax = Math.Max(1, naming.MaxNameLength - extLength);
            int pathMax = Math.Max(1, job.MaxPathLength - RootLength(job.ArchiveRoot) - 1);
            string archive = @"The archive (all paths relative to the archive root, folders separated by ""\""):" + "\n"
                + (exampleList.Count == 0
                    ? @"There are no examples."
                    : @"Examples of how documents were named and filed (JSON array; name = file name without extension, folder = folder relative to the archive root): " + ToJson(exampleList)) + "\n"
                + (folderList.Count == 0 ? @"There are no folders yet." : @"Existing folders (JSON array): " + ToJson(folderList)) + "\n"
                + @"Limits: the file name may have at most " + nameMax.ToString(CultureInfo.InvariantCulture) + @" characters without the extension; "
                + @"the folder plus ""\"" plus the file name with extension may have at most " + pathMax.ToString(CultureInfo.InvariantCulture) + @" characters.";

            var parts = new List<KiPart>(r.Parts);
            parts.Insert(1, new KiText(archive));   // nach Vorlage und Absenderliste, vor Hinweisen und Dokument (das bleibt am Ende)
            string hint = (userHint ?? "").Trim();
            if (hint.Length > 0)
                parts.Insert(2, new KiText(@"Note from the user about this document (follow it; it takes precedence over the examples):" + "\n" + hint));
            return r with { Feature = KiFeature.Inbox, System = r.System + FolderRules, Parts = parts, Sends = r.Sends | KiData.FileList };
        }

        /// <summary>Nur der Name: was hinter dem letzten Pfadtrenner bzw. Laufwerk steht.</summary>
        static string NameOnly(string? s)
        {
            string t = s ?? "";
            return t.Substring(t.LastIndexOfAny(['/', '\\', ':']) + 1);
        }

        /// <summary>Länge der Archivwurzel ohne Trenner am Ende – mit dem Trenner danach ergibt sie den Teil des Zielpfads vor dem relativen Ordner.</summary>
        static int RootLength(string? root)
        {
            string r = (root ?? "").Trim();
            return r.Length == 0 ? 0 : FsPath.Normalize(r).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length;
        }

        static bool SafeName(string? name)
            => !string.IsNullOrWhiteSpace(name) && name.IndexOfAny(['/', '\\', ':']) < 0 && !name.Any(char.IsControl);

        /// <summary>
        /// Der Ordner, wie er zur KI geht (Trenner „\“), oder null: leer (die Wurzel selbst), mit Laufwerk, UNC oder Wurzel, mit „.“/„..“ oder
        /// leeren Teilen, mit Steuerzeichen, oder in einem ausgeschlossenen Teilbaum.
        /// </summary>
        static string? Relative(string? folder, List<string[]> excluded)
        {
            string f = (folder ?? "").Trim();
            if (f.Length == 0 || f.IndexOf(':') >= 0 || f.Any(char.IsControl) || f[0] is '/' or '\\') return null;
            string[] segs = f.Split(['/', '\\']).Select(s => s.Trim()).ToArray();
            if (segs.Any(s => s.Length == 0 || s.TrimEnd('.').Length == 0)) return null;
            foreach (string[] ex in excluded)
            {
                if (ex.Length > segs.Length) continue;
                bool inside = true;
                for (int i = 0; i < ex.Length && inside; i++) inside = string.Equals(ex[i], segs[i], StringComparison.OrdinalIgnoreCase);
                if (inside) return null;
            }
            return string.Join(KiSeparator, segs);
        }
    }
}
