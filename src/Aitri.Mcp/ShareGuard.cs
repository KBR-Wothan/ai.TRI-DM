using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri
{
    /// <summary>Eine erreichbare Freigabe: <see cref="Root"/> ist ihr aufgelöster Pfad (<see cref="IFileSystem.FinalPath"/>), <see cref="Name"/> eindeutig.</summary>
    public sealed record ShareView(McpShare Share, string Root, string Name);

    /// <summary>
    /// Ein Pfad in einer Freigabe: <see cref="FullPath"/> aufgelöst (vorhandener Teil über <see cref="IFileSystem.FinalPath"/>),
    /// <see cref="Display"/> die einzige Schreibweise für Antworten („Archiv/2025/Rechnung.pdf“), <see cref="Exists"/> false bei einem noch
    /// nicht vorhandenen Ziel.
    /// </summary>
    public sealed record ResolvedPath(ShareView Share, string FullPath, string Display, bool Exists);

    /// <summary>
    /// Sichtbarkeit für KI-Programme (Konzept 5.6.3): nur, was nach Auflösung von Verknüpfungen, Verzweigungen, Kurznamen und
    /// Laufwerkszuordnungen in einer Freigabe liegt. Freigabewurzeln und Anfragen werden gleich aufgelöst; alles andere – außerhalb, nicht
    /// vorhanden, „..“, ungültig, ohne nötiges Recht – ist ununterscheidbar „nicht gefunden“ (null). Alle MCP-Werkzeuge lösen Pfade hierüber auf.
    /// Nach dem Anlegen unveränderlich (fragt das Dateisystem bei jeder Anfrage neu).
    /// </summary>
    public sealed class ShareGuard
    {
        /// <summary>Trenner der Anzeigeschreibweise (unabhängig von der Plattform).</summary>
        const char DisplaySep = '/';

        readonly IFileSystem _fs;
        readonly StringComparer _cmp;

        /// <summary>UNC-Wurzeln (\\Server\Freigabe) der eingetragenen und der aufgelösten Freigabepfade.</summary>
        readonly HashSet<string> _uncRoots;

        /// <summary>Eingetragene Freigabepfade in Geräte-/Namensraumform (\\?\ bzw. \\.\) – nur solche Anfragen dürfen diese Form haben.</summary>
        readonly List<string> _namespacePrefixes;

        /// <summary>Löst die Freigaben auf; nicht erreichbare (fehlt, kein Zugriff, kein Ordner, kein vollständiger Pfad) fehlen, ihr Grund steht in <see cref="Problems"/>.</summary>
        public ShareGuard(IFileSystem fs, IReadOnlyList<McpShare> shares)
        {
            _fs = fs;
            _cmp = fs.NameComparer;
            var views = new List<ShareView>();
            var problems = new List<string>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (McpShare share in shares)
            {
                string? root = Root(share.Path, out string? problem);
                if (root == null)
                {
                    problems.Add(problem!);
                    continue;
                }
                string name = CleanName(share.Name) ?? FolderName(root);
                string unique = name;
                for (int i = 2; !names.Add(unique); i++) unique = name + " (" + i + ")";
                views.Add(new ShareView(share, root, unique));
            }
            Shares = views;
            Problems = problems;
            _uncRoots = new HashSet<string>(views.SelectMany(v => new[] { v.Share.Path, v.Root }).Where(IsDoubleSep).Select(p => FsPath.Normalize(FsPath.Root(p))), StringComparer.OrdinalIgnoreCase);
            _namespacePrefixes = views.SelectMany(v => new[] { v.Share.Path, v.Root }).Where(p => IsDoubleSep(p) && IsNamespace(p)).ToList();
        }

        public IReadOnlyList<ShareView> Shares { get; }

        /// <summary>Warum eine Freigabe fehlt (übersetzt, für das Einstellungsfenster – nie für KI-Programme).</summary>
        public IReadOnlyList<string> Problems { get; }

        /// <summary>
        /// Löst eine Anfrage auf: Anzeigeschreibweise (erstes Segment = Freigabename ohne Groß/Klein, „/“ oder Trenner der Plattform) oder
        /// vollständiger Pfad. Ohne <paramref name="mustExist"/> darf das Ziel fehlen: dann wird der längste vorhandene Elternpfad aufgelöst
        /// und jeder weitere Name geprüft. <paramref name="need"/> = Propose verlangt eine Freigabe „lesen und Pläne vorschlagen“.
        /// Null = „nicht gefunden“ – gleich, warum.
        /// </summary>
        public ResolvedPath? Resolve(string request, bool mustExist, McpAccess need)
        {
            string? candidate = Candidate(request);
            if (candidate == null) return null;
            (string Full, bool Exists)? loc = Locate(candidate, validate: true);
            if (loc == null || (mustExist && !loc.Value.Exists)) return null;
            ShareView? share = Owner(loc.Value.Full, need);
            return share == null ? null : new ResolvedPath(share, loc.Value.Full, DisplayOf(share, loc.Value.Full), loc.Value.Exists);
        }

        /// <summary>Anzeigeschreibweise eines vollständigen Pfads (aufgelöst wie in <see cref="Resolve"/>); null = außerhalb aller Freigaben.</summary>
        public string? Display(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath) || !FsPath.IsFullyQualified(fullPath)) return null;
            string? candidate = Candidate(fullPath);
            if (candidate == null) return null;
            (string Full, bool Exists)? loc = Locate(candidate, validate: false);
            if (loc == null) return null;
            ShareView? share = Owner(loc.Value.Full, McpAccess.Read);
            return share == null ? null : DisplayOf(share, loc.Value.Full);
        }

        /// <summary>Liegt der Pfad nach Auflösung in einer Freigabe?</summary>
        public bool IsInside(string fullPath) => Display(fullPath) != null;

        // ---------- Freigaben ----------

        string? Root(string path, out string? problem)
        {
            problem = null;
            if (string.IsNullOrEmpty(path) || !FsPath.IsFullyQualified(path))
            {
                problem = L.F("Freigabe „{0}“: kein vollständiger Pfad", path);
                return null;
            }
            try
            {
                string? root = _fs.FinalPath(path);
                if (root == null) problem = L.F("Freigabe „{0}“: nicht erreichbar (fehlt oder kein Zugriff)", path);
                else if (_fs.Stat(root) is not { IsDir: true }) problem = L.F("Freigabe „{0}“: kein Ordner", path);
                else return root;
            }
            catch (FsException ex)
            {
                problem = L.F("Freigabe „{0}“: {1}", path, ex.Message);
            }
            return null;
        }

        /// <summary>
        /// Ein selbst vergebener Name taugt als erstes Segment: ohne Doppelpunkt (sonst hielte „C:“ oder „C:/x“ ihn für einen Laufwerkspfad –
        /// die Freigabe wäre nicht ansprechbar), nicht leer, kein Trenner, nicht „.“ oder „..“.
        /// </summary>
        static string? CleanName(string? name)
        {
            string n = (name ?? "").Replace(@":", "").Trim();
            if (n.Length == 0 || n == @"." || n == @".." || n.Any(c => c == DisplaySep || FsPath.IsSeparator(c))) return null;
            return n;
        }

        /// <summary>Letzter Namensteil der Wurzel; bei einem Laufwerk oder einer UNC-Wurzel ohne Trenner und Doppelpunkt („F“, „freigabe“).</summary>
        static string FolderName(string root)
        {
            string last = FsPath.Split(root).LastOrDefault(s => s.Length > 0) ?? "";
            return CleanName(last.Replace(@":", "")) ?? L.T("Freigabe");
        }

        // ---------- Auflösen ----------

        static bool IsDoubleSep(string p) => p.Length >= 2 && FsPath.IsSeparator(p[0]) && FsPath.IsSeparator(p[1]);

        /// <summary>Geräte- oder Namensraumform (\\?\…, \\.\…): der „Server“ ist „?“ oder „.“.</summary>
        static bool IsNamespace(string p)
        {
            string server = FsPath.Split(p).Skip(2).FirstOrDefault() ?? "";
            return server is @"?" or @".";
        }

        /// <summary>
        /// Textprüfung eines vollständigen Pfads, bevor das Dateisystem ihn sieht: ein Laufwerkspfad ist erlaubt (Verzweigungen, subst und
        /// Kurznamen löst danach <see cref="IFileSystem.FinalPath"/> auf); UNC nur mit der Wurzel (\\Server\Freigabe) einer Freigabe – sonst
        /// würde schon das Öffnen eine Anmeldung bei einem fremden Rechner auslösen; Geräte- und Namensraumformen nur, wenn eine Freigabe
        /// genau so eingetragen ist.
        /// </summary>
        bool AllowedText(string path)
        {
            if (!IsDoubleSep(path)) return path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':';
            if (IsNamespace(path)) return _namespacePrefixes.Any(prefix => FsPath.IsSameOrInside(prefix, path, StringComparer.OrdinalIgnoreCase));
            string root = FsPath.Normalize(FsPath.Root(path));
            return FsPath.Split(root).Count(s => s.Length > 0) >= 2 && _uncRoots.Contains(root);
        }

        static bool BadSegment(string s) => s.Length == 0 || s == @"." || s == @"..";

        /// <summary>
        /// Der gemeinte Pfad vor der Auflösung; null bei leeren Segmenten, „.“, „..“ oder unbekanntem Freigabenamen. Ein vollständiger Pfad
        /// wird zuerst auf den Trenner der Plattform gebracht (<see cref="FsPath.UnifySeparators"/>); geprüft und weitergegeben wird dieselbe
        /// Schreibweise – geöffnet wird genau, was geprüft wurde (auch bei „\\Server/Freigabe\…“ oder „\\?\C:\…/…“).
        /// </summary>
        string? Candidate(string request)
        {
            if (string.IsNullOrEmpty(request)) return null;
            if (FsPath.IsFullyQualified(request))
            {
                string full = FsPath.UnifySeparators(request);
                if (!AllowedText(full)) return null;   // vor jedem Dateisystemaufruf: kein fremder Rechner, kein Gerät
                string root = FsPath.Root(full);
                if (full.Length <= root.Length) return full;
                return FsPath.Split(full.Substring(root.Length)).Any(BadSegment) ? null : full;
            }
            string[] segs = request.Split(DisplaySep).SelectMany(FsPath.Split).ToArray();
            if (segs.Any(BadSegment)) return null;
            ShareView? share = Shares.FirstOrDefault(s => string.Equals(s.Name, segs[0], StringComparison.OrdinalIgnoreCase));
            if (share == null) return null;
            string path = share.Root;
            foreach (string s in segs.Skip(1)) path = FsPath.Combine(path, s);
            return path;
        }

        /// <summary>
        /// Löst den vorhandenen Teil auf; fehlende Namen am Ende werden angehängt (mit <paramref name="validate"/> geprüft). Null, wenn nichts
        /// auflösbar ist, ein vorhandener Eintrag sich nicht auflösen lässt (Verknüpfung ins Leere: Anlegen folgte ihr) oder der vorhandene
        /// Teil kein Ordner ist.
        /// </summary>
        (string Full, bool Exists)? Locate(string path, bool validate)
        {
            var missing = new List<string>();
            string p = path;
            try
            {
                while (true)
                {
                    string? final = _fs.FinalPath(p);
                    if (final != null)
                    {
                        if (missing.Count > 0 && _fs.Stat(final) is not { IsDir: true }) return null;
                        for (int i = missing.Count - 1; i >= 0; i--) final = FsPath.Combine(final, missing[i]);
                        return (final, missing.Count == 0);
                    }
                    if (_fs.Stat(p) != null) return null;
                    string? parent = FsPath.Parent(p);
                    if (parent == null) return null;
                    string name = FsPath.Name(p);
                    if (validate && _fs.ValidateName(name) != null) return null;
                    missing.Add(name);
                    p = parent;
                }
            }
            catch (FsException)
            {
                return null;   // nicht erreichbar o. Ä.: wie nicht vorhanden
            }
        }

        /// <summary>Die tiefste Freigabe, in der der aufgelöste Pfad liegt und die das nötige Recht gibt.</summary>
        ShareView? Owner(string full, McpAccess need)
            => Shares.Where(s => FsPath.IsSameOrInside(s.Root, full, _cmp) && (need == McpAccess.Read || s.Share.Access == McpAccess.Propose))
                .OrderByDescending(s => s.Root.Length)
                .FirstOrDefault();

        string DisplayOf(ShareView share, string full)
        {
            string rel = FsPath.RelativeTo(share.Root, full, _cmp) ?? "";
            return rel.Length == 0 ? share.Name : share.Name + DisplaySep + rel.Replace(FsPath.Separator, DisplaySep);
        }
    }
}
