using System;
using System.Collections.Generic;

namespace Aitri
{
    /// <summary>
    /// Die eine Prüfung, ob die Ordner eines Belegeingang-Jobs zusammenpassen – für den Lauf (<see cref="InboxIntake"/>, Ruling R22) und
    /// strenger für das Job-Fenster (<see cref="JobChanges.Validate"/>). Reine Textarbeit.
    /// </summary>
    internal static class JobFolders
    {
        /// <summary>Rolle eines Ordners; Ordner derselben Rolle (der jetzige und der bisherige) dürfen gleich sein.</summary>
        internal enum Kind { Input, Transfer, Error, Originals, Archive }

        /// <summary>Ein eingestellter Ordner: Rolle, ob bisheriger (<see cref="InboxJob.Legacy"/>), Name der Rolle für Meldungen (übersetzt), Pfad.</summary>
        internal readonly record struct Dir(Kind Kind, bool Legacy, string Role, string Path);

        /// <summary>
        /// Die eingestellten Ordner des Jobs: Eingang, Transfer, Fehler, Originale (wirksame Pfade) samt bisherigen und – mit
        /// <paramref name="archive"/> – die Archivwurzel. Leere Angaben fehlen.
        /// </summary>
        internal static List<Dir> Of(InboxJob j, bool archive)
        {
            var dirs = new List<Dir>();
            void Add(Kind kind, bool legacy, string role, string? path)
            {
                if (!string.IsNullOrWhiteSpace(path)) dirs.Add(new Dir(kind, legacy, role, path));
            }
            LegacyDirs l = j.Legacy ?? new LegacyDirs();
            Add(Kind.Input, false, L.T("der Eingang"), j.InputDir);
            Add(Kind.Input, true, L.T("der bisherige Eingang"), l.Input);
            Add(Kind.Transfer, false, L.T("der Transferordner"), j.TransferPath());
            Add(Kind.Transfer, true, L.T("der bisherige Transferordner"), l.Transfer);
            Add(Kind.Error, false, L.T("der Fehlerordner"), j.ErrorPath());
            Add(Kind.Error, true, L.T("der bisherige Fehlerordner"), l.Error);
            Add(Kind.Originals, false, L.T("der Ordner der Originale"), j.OriginalsPath());
            Add(Kind.Originals, true, L.T("der bisherige Ordner der Originale"), l.Originals);
            if (archive) Add(Kind.Archive, false, L.T("der Archivordner"), j.ArchiveRoot);
            return dirs;
        }

        /// <summary>
        /// Der erste Widerspruch zwischen Ordnern verschiedener Rollen als übersetzter Satz, sonst null:
        /// <list type="bullet">
        /// <item>immer: zwei Rollen auf demselben Ordner; ein Eingang (jetzt oder bisher) innerhalb eines Ordners einer anderen Rolle – dann
        /// würden Dateien der einen Rolle als die andere behandelt;</item>
        /// <item>mit <paramref name="strict"/> (Job-Fenster): jeder Ordner innerhalb eines anderen – außer Transfer, Fehler und Originale als
        /// Vorgabe-Unterordner ihrer Rolle im Eingang (&lt;Eingang&gt;\Transfer, \Fehler, \Originale).</item>
        /// </list>
        /// </summary>
        internal static string? Conflict(IReadOnlyList<Dir> dirs, StringComparer names, bool strict)
        {
            foreach (Dir outer in dirs)
            {
                foreach (Dir inner in dirs)
                {
                    if (outer.Kind == inner.Kind) continue;
                    if (Same(outer.Path, inner.Path, names))
                        return L.F("Die Ordner des Jobs widersprechen sich: {0} und {1} sind derselbe Ordner ({2}).", outer.Role, inner.Role, outer.Path);
                    if (!FsPath.IsSameOrInside(outer.Path, inner.Path, names)) continue;
                    if (!strict && inner.Kind != Kind.Input) continue;
                    if (strict && outer.Kind == Kind.Input && inner.Kind != Kind.Archive
                        && Same(inner.Path, FsPath.Combine(outer.Path, DefaultFolder(inner.Kind)), names)) continue;
                    return L.F("Die Ordner des Jobs widersprechen sich: {0} ({1}) liegt in einem anderen Ordner des Jobs – {2} ({3}).",
                        inner.Role, inner.Path, outer.Role, outer.Path);
                }
            }
            return null;
        }

        static string DefaultFolder(Kind k) => k switch
        {
            Kind.Transfer => InboxJob.TransferFolder,
            Kind.Error => InboxJob.ErrorFolder,
            _ => InboxJob.OriginalsFolder,
        };

        static bool Same(string a, string b, StringComparer names)
            => names.Equals(FsPath.Normalize(a.Trim()), FsPath.Normalize(b.Trim()));
    }
}
