using System;
using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Tastenkürzel von Befehlen für die Anzeige (Befehlspalette, Rechtsklickmenü, Titelleiste, Pfadleiste, Infofenster, Favoriten, F-Tasten-Leiste)
    /// in der eingestellten Sprache. Gezeigt werden nur Tasten, die beim Drücken auch zum Befehl führen (<see cref="KeyMap.Effective"/>): eine
    /// Taste, die eine eigene Änderung eines anderen Befehls verdeckt, erscheint nirgends.
    /// </summary>
    public static class KeyDisplay
    {
        /// <summary>Symbolschreibweise (⌘⇧P) nur auf dem Mac, sonst ausgeschrieben ("Strg+Umschalt+P").</summary>
        public static bool Mac => OperatingSystem.IsMacOS();

        /// <summary>Alle wirksamen Tasten des Befehls, z. B. "F8, Entf"; "" ohne Taste (nur über die Befehlspalette).</summary>
        public static string Of(KeyMap keys, string commandId) => string.Join(", ", keys.Effective(commandId).Select(k => k.Display(Mac)));

        /// <summary>Die erste wirksame Taste des Befehls, sonst null.</summary>
        public static string? First(KeyMap keys, string commandId) => keys.Effective(commandId) is { Count: > 0 } k ? k[0].Display(Mac) : null;
    }
}
