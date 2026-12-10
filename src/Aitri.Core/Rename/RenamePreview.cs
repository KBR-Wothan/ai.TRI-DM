using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Aitri
{
    /// <summary>Ein Eintrag, der umbenannt werden soll: vollständiger Pfad und seine Angaben (Art, Änderungszeit).</summary>
    public sealed record RenameItem(string Path, FileEntry Entry);

    /// <summary>
    /// Unchanged: neuer Name = alter Name. Ok: wird umbenannt. Invalid: Name unzulässig (oder Vorlage/Suchausdruck fehlerhaft).
    /// Duplicate: eine andere Zeile will denselben Namen. Exists: den Namen hat schon ein Eintrag, der nicht mit umbenannt wird.
    /// </summary>
    public enum RenameState { Unchanged, Ok, Invalid, Duplicate, Exists }

    /// <summary>Eine Zeile der Vorschau: Eintrag, neuer Name, Zustand und – bei Konflikten – die übersetzte Meldung.</summary>
    public sealed record RenameRow(RenameItem Item, string NewName, RenameState State, string? Message);

    /// <summary>
    /// Vorschau des Mehrfach-Umbenennens: berechnet je Eintrag den neuen Namen und prüft auf Konflikte. Reine Rechnung, liest nichts vom
    /// Datenträger.
    /// <list type="number">
    /// <item>Neuer Name: Namens- und Endungsvorlage (<see cref="RenameTemplate"/>) → Name + „.“ + Endung (leere Endung: ohne Punkt) →
    /// Suchen/Ersetzen über den ganzen Namen (so wird auch „.jpeg“ zu „.jpg“) → Groß-/Kleinschreibung, dafür am letzten Punkt wieder in Name und
    /// Endung getrennt (FirstUpper: Name mit großem Anfang, Endung klein). Ordner haben keine Endung (<c>[N]</c> = ganzer Name, <c>[E]</c> leer),
    /// Dateien die nach dem letzten Punkt (nicht bei „.gitignore“). Der Zähler <c>[C]</c> folgt der Reihenfolge der Einträge.
    /// Von Hand gesetzte Namen (<c>overrides</c>: Pfad → Name) gelten genau so.</item>
    /// <item>Zustände: <see cref="RenameState.Invalid"/> (<see cref="IFileSystem.ValidateName"/>, leer, Pfad statt Name, bei Dateien auch ein
    /// leerer Name vor der Endung wie „.pdf“ – außer der Eintrag hieß schon so, z. B. „.gitignore“),
    /// <see cref="RenameState.Duplicate"/> (gleicher Zielpfad nach <see cref="IFileSystem.NameComparer"/>, auch mit einer Zeile, die ihren Namen
    /// behält), <see cref="RenameState.Exists"/> (<c>existsInFolder</c> meldet den Zielpfad und er gehört keiner umbenannten Zeile – Tausch und
    /// Ringe sind also kein Konflikt). Nur andere Groß-/Kleinschreibung ist Ok.</item>
    /// </list>
    /// Eine fehlerhafte Vorlage oder ein ungültiger regulärer Ausdruck macht alle Zeilen ungültig (mit dieser Meldung).
    /// </summary>
    public static class RenamePreview
    {
        static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

        /// <param name="existsInFolder">Bekommt den Zielpfad (Ordner der Zeile + neuer Name): gibt es ihn dort schon? Liefert der Aufrufer, z. B.
        /// aus der Liste des Panels.</param>
        /// <param name="overrides">Pfad → von Hand gesetzter Name.</param>
        public static IReadOnlyList<RenameRow> Build(IReadOnlyList<RenameItem> items, RenameOptions o, IFileSystem fs,
            Func<string, bool> existsInFolder, IReadOnlyDictionary<string, string>? overrides = null)
        {
            int n = items.Count;
            var names = new string[n];
            for (int i = 0; i < n; i++)
                names[i] = overrides != null && overrides.TryGetValue(items[i].Path, out string? manual) ? manual ?? "" : FsPath.Name(items[i].Path);

            string? broken = Prepare(o, out RenameTemplate? nameTemplate, out RenameTemplate? extTemplate, out Regex? regex);
            if (broken != null) return items.Select((it, i) => new RenameRow(it, names[i], RenameState.Invalid, broken)).ToArray();

            // 1. neue Namen
            var messages = new string?[n];
            for (int i = 0; i < n; i++)
            {
                if (overrides != null && overrides.ContainsKey(items[i].Path)) continue;
                try
                {
                    names[i] = Compose(items[i], i, o, nameTemplate!, extTemplate!, regex);
                }
                catch (FormatException e)
                {
                    messages[i] = L.F("Ungültiges Format für Datum oder Zeit: {0}", e.Message);
                }
                catch (RegexMatchTimeoutException)
                {
                    messages[i] = L.T("Der reguläre Ausdruck braucht zu lange");
                }
            }

            // 2. Zustände: ungültig
            var states = new RenameState[n];
            var targets = new string[n];
            var renamedFrom = new HashSet<string>(fs.NameComparer);
            for (int i = 0; i < n; i++)
            {
                string old = FsPath.Name(items[i].Path);
                bool changed = !string.Equals(old, names[i], StringComparison.Ordinal);
                string? dir = FsPath.Parent(items[i].Path);
                bool isDir = items[i].Entry.IsDir;
                if (messages[i] == null && changed)
                {
                    messages[i] = dir == null ? L.T("Ein Laufwerk kann nicht umbenannt werden.")
                        : FileOps.CheckName(fs, names[i])
                        ?? (OnlyExtension(names[i], isDir) && !OnlyExtension(old, isDir) ? L.T("Der Name vor der Endung ist leer") : null);
                }
                states[i] = messages[i] != null ? RenameState.Invalid : changed ? RenameState.Ok : RenameState.Unchanged;
                targets[i] = FsPath.Normalize(dir == null ? items[i].Path : FsPath.Combine(dir, names[i]));
                if (changed) renamedFrom.Add(FsPath.Normalize(items[i].Path));
            }

            // doppelt: gleicher Zielpfad in mehreren Zeilen (auch einer, die ihren Namen behält)
            foreach (var group in Enumerable.Range(0, n).Where(i => states[i] != RenameState.Invalid).GroupBy(i => targets[i], fs.NameComparer))
            {
                if (group.Count() < 2) continue;
                foreach (int i in group)
                {
                    states[i] = RenameState.Duplicate;
                    messages[i] = L.T("Gleicher neuer Name wie in einer anderen Zeile");
                }
            }

            // vorhanden: das Ziel gibt es im Ordner, und es wird nicht selbst umbenannt (nur Groß-/Kleinschreibung: es ist der Eintrag selbst)
            for (int i = 0; i < n; i++)
            {
                if (states[i] != RenameState.Ok || fs.NameComparer.Equals(targets[i], FsPath.Normalize(items[i].Path))) continue;
                if (!renamedFrom.Contains(targets[i]) && existsInFolder(FsPath.Combine(FsPath.Parent(items[i].Path)!, names[i])))
                {
                    states[i] = RenameState.Exists;
                    messages[i] = L.F("„{0}“ gibt es hier schon.", names[i]);
                }
            }

            var rows = new RenameRow[n];
            for (int i = 0; i < n; i++) rows[i] = new RenameRow(items[i], names[i], states[i], messages[i]);
            return rows;
        }

        /// <summary>Prüft Vorlagen und Suchausdruck einmal für alle Zeilen; null = in Ordnung, sonst die Meldung.</summary>
        static string? Prepare(RenameOptions o, out RenameTemplate? name, out RenameTemplate? ext, out Regex? regex)
        {
            name = ext = null;
            regex = null;
            try
            {
                name = RenameTemplate.Parse(o.NameTemplate ?? "");
                ext = RenameTemplate.Parse(o.ExtTemplate ?? "");
            }
            catch (FormatException e)
            {
                return e.Message;
            }
            if (!o.UseRegex || string.IsNullOrEmpty(o.Search)) return null;
            try
            {
                var options = RegexOptions.CultureInvariant | (o.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase);
                regex = new Regex(o.Search, options, RegexTimeout);
                return null;
            }
            catch (ArgumentException e)
            {
                return L.F("Ungültiger regulärer Ausdruck: {0}", e.Message);
            }
        }

        /// <summary>
        /// Trefferzahl des Suchfelds: wie viele Zeilen der Regel (ohne die von Hand gesetzten) enthalten im Namen nach den Vorlagen – dort, wo
        /// Suchen/Ersetzen wirkt – den Suchtext bzw. einen Treffer des regulären Ausdrucks; dazu die Zahl dieser Zeilen. Null ohne Suchtext,
        /// bei fehlerhafter Vorlage, ungültigem Ausdruck oder wenn der Ausdruck zu lange braucht. Reine Rechnung wie <see cref="Build"/>.
        /// </summary>
        public static (int Hits, int Of)? SearchHits(IReadOnlyList<RenameItem> items, RenameOptions o, IReadOnlyDictionary<string, string>? overrides = null)
        {
            if (string.IsNullOrEmpty(o.Search) || Prepare(o, out RenameTemplate? nameTemplate, out RenameTemplate? extTemplate, out Regex? regex) != null)
                return null;
            int hits = 0, of = 0;
            try
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if (overrides != null && overrides.ContainsKey(items[i].Path)) continue;
                    of++;
                    string full;
                    try
                    {
                        full = Expand(items[i], i, o, nameTemplate!, extTemplate!);
                    }
                    catch (FormatException)
                    {
                        continue;   // ungültiges Datums-/Zeitformat: die Zeile ist ungültig, kein Treffer
                    }
                    bool hit = regex != null
                        ? regex.IsMatch(full)
                        : full.Contains(o.Search, o.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
                    if (hit) hits++;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return null;
            }
            return (hits, of);
        }

        /// <summary>Neuer Name einer Zeile nach Vorlage, Suchen/Ersetzen (über den ganzen Namen) und Schreibweise.</summary>
        static string Compose(RenameItem item, int position, RenameOptions o, RenameTemplate nameTemplate, RenameTemplate extTemplate, Regex? regex)
        {
            string full = Expand(item, position, o, nameTemplate, extTemplate);
            if (regex != null) full = regex.Replace(full, o.Replace ?? "");
            else if (!string.IsNullOrEmpty(o.Search))
                full = full.Replace(o.Search, o.Replace ?? "", o.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
            return ApplyCase(full, o.Case, item.Entry.IsDir);
        }

        /// <summary>Name einer Zeile nach Namen- und Endungsvorlage: Name + „.“ + Endung (leere Endung: ohne Punkt).</summary>
        static string Expand(RenameItem item, int position, RenameOptions o, RenameTemplate nameTemplate, RenameTemplate extTemplate)
        {
            string old = FsPath.Name(item.Path);
            bool isDir = item.Entry.IsDir;
            int dot = ExtensionDot(old, isDir);
            long counter = o.CounterStart + (long)position * o.CounterStep;
            int digits = Math.Clamp(o.CounterDigits, 1, 20);
            var values = new RenameTemplate.Values(
                dot > 0 ? old.Substring(0, dot) : old,
                dot > 0 ? old.Substring(dot + 1) : "",
                counter.ToString("D" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture),
                DateTime.SpecifyKind(item.Entry.ModifiedUtc, DateTimeKind.Utc).ToLocalTime(),
                o.DateFormat ?? "",
                o.TimeFormat ?? "");

            string name = nameTemplate.Expand(values), ext = extTemplate.Expand(values);
            return ext.Length == 0 ? name : name + "." + ext;
        }

        /// <summary>Stelle des Punkts vor der Endung; -1 ohne Endung (Ordner, kein Punkt, „.gitignore“, Punkt am Ende).</summary>
        static int ExtensionDot(string name, bool isDir)
        {
            int dot = isDir ? -1 : name.LastIndexOf('.');
            return dot > 0 && dot < name.Length - 1 ? dot : -1;
        }

        /// <summary>Datei, deren Name nur aus Punkt und Endung besteht („.pdf“): vor der Endung steht nichts.</summary>
        static bool OnlyExtension(string name, bool isDir) => !isDir && name.Length > 1 && name[0] == '.' && name.IndexOf('.', 1) < 0;

        /// <summary>Schreibweise des ganzen Namens; FirstUpper trennt am Punkt vor der Endung: Name mit großem Anfang, Endung klein.</summary>
        static string ApplyCase(string s, CaseMode mode, bool isDir)
        {
            switch (mode)
            {
                case CaseMode.Upper:
                    return s.ToUpperInvariant();
                case CaseMode.Lower:
                    return s.ToLowerInvariant();
                case CaseMode.FirstUpper:
                    int dot = ExtensionDot(s, isDir);
                    return dot < 0 ? FirstUpper(s) : FirstUpper(s.Substring(0, dot)) + s.Substring(dot).ToLowerInvariant();
                default:
                    return s;
            }
        }

        static string FirstUpper(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1).ToLowerInvariant();
    }
}
