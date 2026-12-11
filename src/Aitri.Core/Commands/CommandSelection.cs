using System;
using System.Collections.Generic;

namespace Aitri
{
    /// <summary>
    /// Worauf ein Auswahlbefehl (Kopieren, Verschieben, Löschen, Mehrfach-Umbenennen, Pfad kopieren) wirkt – die eine Stelle dafür, für die
    /// Prüfung der Verfügbarkeit (samt Grund) genauso wie für die Ausführung (R1): mit <see cref="CommandContext.CurrentOnly"/> nur die
    /// Zeile unter dem Cursor (nicht ".."), sonst die sichtbaren Markierten bzw. ohne Markierung die Cursorzeile
    /// (<see cref="DirectoryView.MarkedOrCurrent"/>). Liest nur die Ansicht, nie das Dateisystem.
    /// </summary>
    public static class CommandSelection
    {
        public static IReadOnlyList<FileItem> Items(CommandContext c)
        {
            DirectoryView view = c.Ws.Active.Active.View;
            if (!c.CurrentOnly) return view.MarkedOrCurrent();
            return view.Current is { IsParent: false } cur ? new[] { cur } : Array.Empty<FileItem>();
        }
    }
}
