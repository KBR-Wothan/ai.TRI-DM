using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Die mitgelieferten Tastenbelegungen. "commander": Standard unter Windows (F-Tasten, Strg). "explorer": wie der Windows Explorer
    /// (F2, F3/Strg+F, F4/Alt+D, F5, Entf, Strg+Umschalt+N, Rücktaste, Alt+↑, Strg+X/C/V). "mac": Cmd-Kürzel, keine F-Tasten.
    /// Strg+1 … Strg+6 und Cmd+1 … Cmd+6 gehören den Bereichsmenüs der Menüleiste. Befehle ohne Zeile sind nur über die Befehlspalette erreichbar (Ausnahme cmdline.run: Enter in der
    /// Befehlszeile, von der Oberfläche ausgelöst).
    /// <para>
    /// Die Mac-Kürzel aus dem Konzept 5.3 (Cmd+F Suchen, Cmd+Alt+Y Schnellansicht) sind vergeben.
    /// </para>
    /// </summary>
    public static class KeyMapTemplates
    {
        public const string Commander = "commander";
        public const string Mac = "mac";
        public const string Explorer = "explorer";
        public static readonly string[] Names = { Commander, Mac, Explorer };

        // Tabellen als @"…": technische Angaben, die tools\lang.ps1 nicht als zu übersetzenden Text sammeln soll.
        // Je Zeile: Befehl, dann die Tasten durch Komma getrennt.
        const string CommanderTable = @"
nav.open            Enter
nav.parent          Back, Ctrl+PageUp
nav.root            Ctrl+OemPipe
nav.back            Alt+Left
nav.forward         Alt+Right
nav.refresh         Ctrl+R
nav.drivesLeft      Alt+F1
nav.drivesRight     Alt+F2
nav.quickJump       Ctrl+G
nav.favorites       Ctrl+D
nav.favorite1       Alt+D1
nav.favorite2       Alt+D2
nav.favorite3       Alt+D3
nav.favorite4       Alt+D4
nav.favorite5       Alt+D5
nav.favorite6       Alt+D6
nav.favorite7       Alt+D7
nav.favorite8       Alt+D8
nav.favorite9       Alt+D9
nav.openInLeft      Ctrl+Left
nav.openInRight     Ctrl+Right
nav.editPath        Ctrl+L
nav.copyPath        Ctrl+Shift+C
nav.gotoFolder      Shift+Enter
nav.openArchive     Ctrl+PageDown
panel.switch        Tab
panel.swap          Ctrl+U
panel.sameFolder    Ctrl+Shift+U
tab.new             Ctrl+T
tab.close           Ctrl+W
tab.next            Ctrl+Tab
tab.prev            Ctrl+Shift+Tab
view.hidden         Ctrl+H
view.sortName       Ctrl+F3
view.sortExt        Ctrl+F4
view.sortDate       Ctrl+F5
view.sortSize       Ctrl+F6
view.sortCreated    Ctrl+F7
view.sortFolder     Ctrl+F8
view.flat           Ctrl+B
compare.folders     Shift+F2
search.open         Alt+F7
sel.toggle          Insert
sel.toggleSize      Space
search.box          Ctrl+F, Ctrl+E
sel.pattern         Add
sel.unpattern       Subtract
sel.invert          Multiply
sel.all             Ctrl+A
sel.none            Ctrl+Shift+A
cmdline.focus       Ctrl+K
cmdline.insertName  Ctrl+Enter
cmdline.insertPath  Ctrl+Shift+Enter
app.palette         Ctrl+P
app.settings        Ctrl+OemComma
app.queue           Ctrl+J
app.quit            Alt+F4
file.copy           F5
file.move           F6
clip.cut            Ctrl+X
clip.copy           Ctrl+C
clip.paste          Ctrl+V
file.delete         F8, Delete
file.deletePermanent Shift+F8, Shift+Delete
file.mkdir          F7
file.newFile        Shift+F4
file.rename         F2, Shift+F6
file.multiRename    Ctrl+M
undo.last           Ctrl+Z
view.file           F3
view.fileBuiltin    Shift+F3
view.quick          Ctrl+Q
edit.file           F4
app.contextMenu     Apps, Shift+F10
file.properties     Alt+Enter
" +
            // KI (Stand 4.1)
            @"
ki.summarize        Ctrl+Shift+Q
ki.organize         Ctrl+Shift+O
ki.explainError     Ctrl+Shift+E
" +
            // zip und Werkzeuge (Stand 5): Packen und Entpacken (ArchiveCommands); die Taste von zip.pack nennen auch die Gründe im zip
            // (CommandSelection.ZipReadOnlyReason). Windows-Anbindung (ShellCommands): Kontextmenü-Taste und Umschalt+F10 bleiben beim eigenen
            // Menü, das Windows-Menü hat Strg+Umschalt+F10
            @"
nav.terminal        Ctrl+Shift+T
shell.systemMenu    Ctrl+Shift+F10
zip.pack            Alt+F5
zip.unpack          Alt+F9
dir.sizesAll        Alt+Shift+Enter
";

        // Wie der Windows Explorer: F2 umbenennen, F3/Strg+F/Strg+E suchen, F4/Strg+L/Alt+D Adressleiste, F5 neu laden, F6 nächster Bereich
        // (hier: anderes Panel), Entf/Strg+D Papierkorb, Strg+Umschalt+N neuer Ordner, Rücktaste zurück, Alt+↑ übergeordneter Ordner,
        // Alt+P Vorschau, Alt+Enter Eigenschaften, Strg+Umschalt+C als Pfad kopieren. Was der Explorer nicht kennt, liegt wie im Commander,
        // soweit frei: ins andere Panel kopieren/verschieben Umschalt+F5/F6, Favoriten Strg+Umschalt+D; Ansehen, Bearbeiten und Neue Datei
        // mit Alt und Buchstabe (Alt+V, Alt+E, Alt+N) – die Zugriffstasten der Menüleiste meiden Alt+D/E/N/P/V –, F3/F4 gehören hier Suche
        // und Adressleiste.
        const string ExplorerTable = @"
nav.open            Enter
nav.parent          Alt+Up, Ctrl+PageUp
nav.root            Ctrl+OemPipe
nav.back            Back, Alt+Left
nav.forward         Alt+Right
nav.refresh         F5, Ctrl+R
nav.drivesLeft      Alt+F1
nav.drivesRight     Alt+F2
nav.quickJump       Ctrl+G
nav.favorites       Ctrl+Shift+D
nav.favorite1       Alt+D1
nav.favorite2       Alt+D2
nav.favorite3       Alt+D3
nav.favorite4       Alt+D4
nav.favorite5       Alt+D5
nav.favorite6       Alt+D6
nav.favorite7       Alt+D7
nav.favorite8       Alt+D8
nav.favorite9       Alt+D9
nav.openInLeft      Ctrl+Left
nav.openInRight     Ctrl+Right
nav.editPath        F4, Ctrl+L, Alt+D
nav.copyPath        Ctrl+Shift+C
nav.gotoFolder      Shift+Enter
panel.switch        Tab, F6
panel.swap          Ctrl+U
panel.sameFolder    Ctrl+Shift+U
tab.new             Ctrl+T
tab.close           Ctrl+W
tab.next            Ctrl+Tab
tab.prev            Ctrl+Shift+Tab
view.hidden         Ctrl+H
view.sortName       Ctrl+F3
view.sortExt        Ctrl+F4
view.sortDate       Ctrl+F5
view.sortSize       Ctrl+F6
view.sortCreated    Ctrl+F7
view.sortFolder     Ctrl+F8
view.flat           Ctrl+B
compare.folders     Shift+F2
search.open         Alt+F7
search.box          F3, Ctrl+F, Ctrl+E
sel.toggle          Insert, Ctrl+Space
sel.pattern         Add
sel.unpattern       Subtract
sel.invert          Multiply
sel.all             Ctrl+A
sel.none            Ctrl+Shift+A
cmdline.focus       Ctrl+K
cmdline.insertName  Ctrl+Enter
cmdline.insertPath  Ctrl+Shift+Enter
app.palette         Ctrl+P
app.settings        Ctrl+OemComma
app.queue           Ctrl+J
app.quit            Alt+F4
clip.cut            Ctrl+X
clip.copy           Ctrl+C
clip.paste          Ctrl+V
file.copy           Shift+F5
file.move           Shift+F6
file.delete         Delete, Ctrl+D
file.deletePermanent Shift+Delete
file.mkdir          Ctrl+Shift+N
file.rename         F2
file.multiRename    Ctrl+M
undo.last           Ctrl+Z
file.newFile        Alt+N
view.file           Alt+V
view.fileBuiltin    Alt+Shift+V
view.quick          Alt+P
edit.file           Alt+E
app.contextMenu     Apps, Shift+F10
file.properties     Alt+Enter
ki.summarize        Ctrl+Shift+Q
ki.organize         Ctrl+Shift+O
ki.explainError     Ctrl+Shift+E
" +
            // zip und Werkzeuge (Stand 5) wie im Commander; Strg+Bild↓ öffnet ein zip als Ordner (Gegenstück zu Strg+Bild↑), die Leertaste
            // markiert mit Ordnergröße (der Explorer belegt sie nicht), Strg+Leertaste bleibt beim Markieren
            @"
nav.openArchive     Ctrl+PageDown
sel.toggleSize      Space
nav.terminal        Ctrl+Shift+T
shell.systemMenu    Ctrl+Shift+F10
zip.pack            Alt+F5
zip.unpack          Alt+F9
dir.sizesAll        Alt+Shift+Enter
";

        // Anlehnung an den Finder: Cmd+↓ öffnen, Cmd+↑ hoch, Cmd+[ / Cmd+] zurück/vor, Cmd+Umschalt+. versteckte Dateien,
        // Cmd+Alt+A nichts markieren, Ctrl+Alt+Cmd+1/2/5/6 sortieren (3: Ordner, nur Listen; 4: Erstellt). Strg+←/→ (Mission Control) und
        // Cmd+H/M (System) sind gemieden.
        // „Gehe zu Ordner des Eintrags“: Umschalt+Enter wie unter Windows, dazu Cmd+Umschalt+↑ (der umschließende Ordner, wie Cmd+↑ im Finder).
        // „Flache Ansicht“: Cmd+B wie Strg+B unter Windows. „Ordner vergleichen“: Cmd+Umschalt+K (Windows Umschalt+F2).
        const string MacTable = @"
nav.open            Meta+Down, Meta+O
nav.parent          Meta+Up, Back
nav.root            Meta+OemPipe
nav.back            Meta+OemOpenBrackets
nav.forward         Meta+OemCloseBrackets
nav.refresh         Meta+Alt+R
nav.drivesLeft      Meta+Alt+Left
nav.drivesRight     Meta+Alt+Right
nav.quickJump       Meta+G
nav.favorites       Meta+D
nav.favorite1       Meta+Alt+D1
nav.favorite2       Meta+Alt+D2
nav.favorite3       Meta+Alt+D3
nav.favorite4       Meta+Alt+D4
nav.favorite5       Meta+Alt+D5
nav.favorite6       Meta+Alt+D6
nav.favorite7       Meta+Alt+D7
nav.favorite8       Meta+Alt+D8
nav.favorite9       Meta+Alt+D9
nav.openInLeft      Meta+Left
nav.openInRight     Meta+Right
nav.editPath        Meta+L
nav.copyPath        Meta+Alt+C
nav.gotoFolder      Shift+Enter, Meta+Shift+Up
nav.openArchive     Meta+Alt+Down
panel.switch        Tab
panel.swap          Meta+U
panel.sameFolder    Meta+Shift+U
tab.new             Meta+T
tab.close           Meta+W
tab.next            Meta+Shift+OemCloseBrackets, Ctrl+Tab
tab.prev            Meta+Shift+OemOpenBrackets, Ctrl+Shift+Tab
view.hidden         Meta+Shift+OemPeriod
view.sortName       Ctrl+Alt+Meta+D1
view.sortExt        Ctrl+Alt+Meta+D2
view.sortDate       Ctrl+Alt+Meta+D5
view.sortSize       Ctrl+Alt+Meta+D6
view.sortCreated    Ctrl+Alt+Meta+D4
view.sortFolder     Ctrl+Alt+Meta+D3
view.flat           Meta+B
compare.folders     Meta+Shift+K
search.open         Meta+F
sel.toggle          Meta+Shift+Space
sel.toggleSize      Space
search.box          Meta+Alt+F
sel.pattern         Add, Meta+Alt+OemPlus
sel.unpattern       Subtract, Meta+Alt+OemMinus
sel.invert          Multiply, Meta+Shift+I
sel.all             Meta+A
sel.none            Meta+Alt+A
cmdline.focus       Meta+K
cmdline.insertName  Meta+Enter
cmdline.insertPath  Meta+Shift+Enter
app.palette         Meta+Shift+P
app.settings        Meta+OemComma
app.queue           Meta+J
app.quit            Meta+Q
file.copy           Meta+Shift+C
file.move           Meta+Shift+M
clip.cut            Meta+X
clip.copy           Meta+C
clip.paste          Meta+V
file.delete         Meta+Back
file.deletePermanent Meta+Alt+Back
file.mkdir          Meta+Shift+N
file.newFile        Meta+Alt+N
file.rename         Enter, Meta+R
file.multiRename    Meta+Shift+R
undo.last           Meta+Z
view.file           Meta+Y
view.fileBuiltin    Meta+Shift+Y
view.quick          Meta+Alt+Y
edit.file           Meta+E
app.contextMenu     Ctrl+Meta+M
file.properties     Meta+I
" +
            // KI (Stand 4.1): Cmd+Alt statt Cmd+Umschalt (Cmd+Umschalt+Q meldet unter macOS ab)
            @"
ki.summarize        Meta+Alt+U
ki.organize         Meta+Alt+O
ki.explainError     Meta+Alt+E
" +
            // zip und Werkzeuge (Stand 5): Cmd+I wie „Informationen“ im Finder; Terminal hier Cmd+Alt+T; Packen Cmd+Alt+P, Entpacken Cmd+Alt+X.
            // „Weitere Optionen (Windows)“ gibt es auf dem Mac nicht (keine Zeile)
            @"
nav.terminal        Meta+Alt+T
zip.pack            Meta+Alt+P
zip.unpack          Meta+Alt+X
dir.sizesAll        Meta+Alt+S
";

        static readonly IReadOnlyDictionary<string, IReadOnlyList<KeyChord>> CommanderMap = ParseTable(CommanderTable);
        static readonly IReadOnlyDictionary<string, IReadOnlyList<KeyChord>> ExplorerMap = ParseTable(ExplorerTable);
        static readonly IReadOnlyDictionary<string, IReadOnlyList<KeyChord>> MacMap = ParseTable(MacTable);

        /// <summary>Belegung einer Vorlage (Befehl → Tasten); wirft <see cref="ArgumentException"/> bei unbekanntem Namen.</summary>
        public static IReadOnlyDictionary<string, IReadOnlyList<KeyChord>> Get(string name) => name switch
        {
            Commander => CommanderMap,
            Explorer => ExplorerMap,
            Mac => MacMap,
            _ => throw new ArgumentException(L.F("Unbekannte Vorlage für die Tastenbelegung: {0}", name), nameof(name)),
        };

        /// <summary>Zusätzlich zu <see cref="KeyMap.Reserved"/> reservierte Tasten einer Vorlage (Mac: Cmd+1 … Cmd+6 für die Bereiche).</summary>
        internal static IReadOnlyList<KeyChord> ExtraReserved(string name) => name == Mac
            ? Enumerable.Range(1, KeyMap.AreaKeys).Select(n => new KeyChord(Mods.Meta, "D" + n)).ToArray()
            : Array.Empty<KeyChord>();

        static IReadOnlyDictionary<string, IReadOnlyList<KeyChord>> ParseTable(string table)
        {
            var d = new Dictionary<string, IReadOnlyList<KeyChord>>(StringComparer.Ordinal);
            foreach (string raw in table.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                int sp = line.IndexOf(' ');
                string id = line.Substring(0, sp);
                var chords = new List<KeyChord>();
                foreach (string k in line.Substring(sp + 1).Split(','))
                    chords.Add(KeyChord.Parse(k.Trim()));
                d.Add(id, chords.ToArray());
            }
            return d;
        }
    }
}
