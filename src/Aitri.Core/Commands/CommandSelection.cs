using System;
using System.Collections.Generic;

namespace Aitri
{
    /// <summary>
    /// Worauf ein Auswahlbefehl (Kopieren, Verschieben, Löschen, Mehrfach-Umbenennen, Pfad kopieren) wirkt – die eine Stelle dafür, für die
    /// Prüfung der Verfügbarkeit (samt Grund) genauso wie für die Ausführung (R1): mit <see cref="CommandContext.CurrentOnly"/> nur die
    /// Zeile unter dem Cursor (nicht ".."), sonst die sichtbaren Markierten bzw. ohne Markierung die Cursorzeile
    /// (<see cref="DirectoryView.MarkedOrCurrent"/>). Pfade kommen immer vom Eintrag (<see cref="PanelTab.PathOf"/>): in einem Listen-Tab hat
    /// jeder seinen eigenen Ordner. Liest nur die Ansicht, nie das Dateisystem.
    /// </summary>
    public static class CommandSelection
    {
        public static IReadOnlyList<FileItem> Items(CommandContext c)
        {
            DirectoryView view = c.Ws.Active.Active.View;
            if (!c.CurrentOnly) return view.MarkedOrCurrent();
            return view.Current is { IsParent: false } cur ? new[] { cur } : Array.Empty<FileItem>();
        }

        /// <summary>Die vollen Pfade von <see cref="Items"/> (leer, wenn nichts gewählt ist).</summary>
        public static IReadOnlyList<string> Paths(CommandContext c)
        {
            PanelTab tab = c.Ws.Active.Active;
            IReadOnlyList<FileItem> items = Items(c);
            var paths = new string[items.Count];
            for (int i = 0; i < paths.Length; i++) paths[i] = tab.PathOf(items[i]);
            return paths;
        }

        /// <summary>Voller Pfad des Eintrags unter dem Cursor; null bei "..", leerer Liste.</summary>
        public static string? CurrentPath(CommandContext c)
        {
            PanelTab tab = c.Ws.Active.Active;
            return tab.View.Current is { IsParent: false } cur ? tab.PathOf(cur) : null;
        }

        /// <summary>
        /// Wie ein Eintrag in Rückfragen und Titeln heißt: sein Name – in einer Liste, in der der Name mehrmals vorkommt (gleiche Namen aus
        /// verschiedenen Ordnern), mit dem Text der Spalte „Ordner“ davor (z. B. „B\Rechnung.pdf“), damit klar ist, welcher gemeint ist.
        /// </summary>
        public static string DisplayName(PanelTab tab, FileItem item) => DisplayNames(tab, [item])[0];

        /// <summary><see cref="DisplayName"/> für mehrere Einträge (die Namen der Liste werden einmal gezählt).</summary>
        public static IReadOnlyList<string> DisplayNames(PanelTab tab, IReadOnlyList<FileItem> items)
        {
            var names = new string[items.Count];
            IReadOnlySet<string> twice = tab.View.AmbiguousNames();
            for (int i = 0; i < names.Length; i++)
            {
                FileItem item = items[i];
                string name = item.Entry.Name;
                names[i] = twice.Contains(name) && item.FolderText is { } folder ? FsPath.Combine(folder, name) : name;
            }
            return names;
        }

        /// <summary>
        /// Grund, warum Kopieren und Verschieben kein Ziel haben: das inaktive Panel zeigt eine Liste (Suchergebnis, flache Ansicht), keinen
        /// Ordner. Sonst null.
        /// </summary>
        public static string? NoTargetReason(CommandContext c)
            => c.Ws.Inactive.Active.IsList ? L.T("Das andere Panel zeigt eine Liste – dort zuerst einen Ordner öffnen.") : null;

        /// <summary>
        /// Grund, warum ein Befehl, der den Ordner des Tabs als Ziel braucht (Neuer Ordner, Neue Datei), im aktiven Tab nicht geht: er zeigt
        /// eine Liste. Nennt die Taste von „Gehe zu Ordner des Eintrags“ (<c>nav.gotoFolder</c>). Sonst null.
        /// </summary>
        public static string? NoFolderReason(CommandContext c)
        {
            if (c.Ws.Active.Active.List is not { } list) return null;
            IReadOnlyList<KeyChord> keys = c.Services.Keys.Effective(GotoFolderCommand);
            bool flat = list.Kind == ListKind.Flat;
            if (keys.Count == 0)
            {
                // ohne Taste: der Befehl beim Namen, ganz in der Sprache übersetzt (samt deren Anführungszeichen)
                return flat
                    ? L.T("In der flachen Ansicht gibt es keinen Zielordner – mit „Gehe zu Ordner des Eintrags“ in den Ordner des Eintrags wechseln.")
                    : L.T("Im Suchergebnis gibt es keinen Zielordner – mit „Gehe zu Ordner des Eintrags“ in den Ordner des Eintrags wechseln.");
            }
            string key = keys[0].Display(OperatingSystem.IsMacOS());
            return flat
                ? L.F("In der flachen Ansicht gibt es keinen Zielordner – mit {0} in den Ordner des Eintrags wechseln.", key)
                : L.F("Im Suchergebnis gibt es keinen Zielordner – mit {0} in den Ordner des Eintrags wechseln.", key);
        }

        /// <summary>„Gehe zu Ordner des Eintrags“: seine Taste nennt <see cref="NoFolderReason"/>.</summary>
        const string GotoFolderCommand = @"nav.gotoFolder";

        // ---- zip (Konzept 5.1: ein geöffnetes zip ist nur lesbar) ----

        /// <summary>„Packen“: seine Taste nennt <see cref="ZipReadOnlyReason"/> (Task 4 registriert den Befehl, die Tasten stehen schon in den Vorlagen).</summary>
        const string PackCommand = @"zip.pack";

        /// <summary>„Entpacken“: seine Taste nennt <see cref="FromZipReason"/>.</summary>
        const string UnpackCommand = @"zip.unpack";

        /// <summary>
        /// Grund, warum ein ändernder Befehl hier nicht geht: der aktive Tab zeigt ein zip-Archiv – bzw. mit <paramref name="target"/> (Kopieren,
        /// Verschieben, Ablegen) auch, wenn das andere Panel, das Ziel, eins zeigt. „zip-Archive lassen sich nicht ändern – neu packen (Alt+F5).“
        /// mit der Taste von <c>zip.pack</c>. Sonst null.
        /// </summary>
        public static string? ZipReadOnlyReason(CommandContext c, bool target = false)
            => c.Ws.Active.Active.List is ZipSource || (target && c.Ws.Inactive.Active.List is ZipSource) ? ZipReadOnlyText(c.Services.Keys) : null;

        /// <summary>Der Text von <see cref="ZipReadOnlyReason"/> (auch für das Ablegen auf einem zip-Tab).</summary>
        public static string ZipReadOnlyText(KeyMap keys)
            => KeyOf(keys, PackCommand) is { } key
                ? L.F("zip-Archive lassen sich nicht ändern – neu packen ({0}).", key)
                : L.T("zip-Archive lassen sich nicht ändern – neu packen.");

        /// <summary>
        /// Kopieren (F5) und Ziehen aus einem zip-Tab: das ist Entpacken. Bis es das gibt (Task 4: <c>ZipExtractJob</c>), die eine Stelle mit
        /// dem Grund – „Einträge aus einem zip werden entpackt – mit {0} entpacken.“. Sonst null.
        /// </summary>
        public static string? FromZipReason(CommandContext c) => c.Ws.Active.Active.List is ZipSource ? FromZipText(c.Services.Keys) : null;

        /// <summary>Der Text von <see cref="FromZipReason"/> (auch für das Ziehen aus einem zip-Tab).</summary>
        public static string FromZipText(KeyMap keys)
            => KeyOf(keys, UnpackCommand) is { } key
                ? L.F("Einträge aus einem zip werden entpackt – mit {0} entpacken.", key)
                : L.T("Einträge aus einem zip werden entpackt – mit „Entpacken“.");

        static string? KeyOf(KeyMap keys, string command)
            => keys.Effective(command) is { Count: > 0 } k ? k[0].Display(OperatingSystem.IsMacOS()) : null;
    }
}
