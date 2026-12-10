using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Ein externes Programm für Dateien bestimmter Endungen. <see cref="Extensions"/>: eine oder mehrere Endungen, getrennt durch
    /// <c>;</c>, <c>,</c> oder Leerzeichen ("pdf", "jpg;png;heic"; "*.pdf" und ".pdf" gelten auch), ohne Beachtung der Groß-/Kleinschreibung.
    /// <see cref="Arguments"/>: <c>%1</c> steht für die Datei (in Anführungszeichen); fehlt es, wird sie angehängt (<see cref="IShell.OpenWith"/>).
    /// </summary>
    public sealed class ToolRule
    {
        public string Extensions = "";
        public string Program = "";
        public string Arguments = "%1";

        public ToolRule Clone() => (ToolRule)MemberwiseClone();

        /// <summary>Gehört die Endung (ohne Punkt) zu dieser Regel?</summary>
        public bool Matches(string extension)
        {
            if (extension.Length == 0) return false;
            foreach (string e in SplitExtensions(Extensions))
                if (string.Equals(e, extension, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>Die Endungen einer Regel ohne "*." bzw. "." davor; leere Einträge entfallen.</summary>
        public static IEnumerable<string> SplitExtensions(string extensions)
        {
            foreach (string raw in (extensions ?? "").Split([';', ',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
            {
                string e = raw.TrimStart('*').TrimStart('.');
                if (e.Length > 0) yield return e;
            }
        }
    }

    /// <summary>
    /// Externe Betrachter (F3) und Editoren (F4) je Dateityp, Teil von settings.json. Gilt die erste passende Regel mit Programm; ohne
    /// passende Regel zeigt F3 den eingebauten Betrachter und F4 bearbeitet mit dem Programm des Systems.
    /// </summary>
    public sealed class ExternalTools
    {
        public List<ToolRule> Viewers = [];
        public List<ToolRule> Editors = [];

        /// <summary>Betrachterregel für die Datei (Name oder Pfad; es zählt die Endung des Namens), sonst null.</summary>
        public ToolRule? ViewerFor(string fileName) => Find(Viewers, fileName);

        /// <summary>Editorregel für die Datei (Name oder Pfad; es zählt die Endung des Namens), sonst null.</summary>
        public ToolRule? EditorFor(string fileName) => Find(Editors, fileName);

        /// <summary>Unabhängige Kopie (zum Speichern im Hintergrund).</summary>
        public ExternalTools Clone() => new()
        {
            Viewers = Viewers.Select(r => r.Clone()).ToList(),
            Editors = Editors.Select(r => r.Clone()).ToList(),
        };

        /// <summary>Nach dem Laden einer von Hand bearbeiteten Datei: fehlende Listen, leere Einträge und null-Texte auf die Vorgaben.</summary>
        public void Repair()
        {
            Viewers = RepairList(Viewers);
            Editors = RepairList(Editors);
        }

        static List<ToolRule> RepairList(List<ToolRule>? rules)
        {
            var list = (rules ?? []).Where(r => r != null).ToList();
            foreach (ToolRule r in list)
            {
                r.Extensions ??= "";
                r.Program ??= "";
                r.Arguments ??= "%1";
            }
            return list;
        }

        static ToolRule? Find(List<ToolRule> rules, string fileName)
        {
            string ext = ExtensionOf(FsPath.Name(fileName));
            if (ext.Length == 0) return null;
            foreach (ToolRule r in rules)
                if (!string.IsNullOrWhiteSpace(r.Program) && r.Matches(ext)) return r;
            return null;
        }

        /// <summary>Endung ohne Punkt wie in der Dateiliste: "" ohne Endung (".gitignore" hat keine).</summary>
        static string ExtensionOf(string name)
        {
            int i = name.LastIndexOf('.');
            return i > 0 && i < name.Length - 1 ? name.Substring(i + 1) : "";
        }
    }
}
