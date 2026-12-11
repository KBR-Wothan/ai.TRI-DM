using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Aitri
{
    /// <summary>
    /// Eine Folge des Speicherns eines Jobs (Konzept 5.1, Hauptkonzept 5.6), übersetzt. <see cref="OldDir"/> gesetzt: im bisherigen Ordner
    /// (Eingang, Transfer, Fehler, Originale) liegen noch Dateien – das Job-Fenster fragt „verschieben“ (nach <see cref="NewDir"/>) oder „liegen
    /// lassen“ (<see cref="JobChanges.Decide"/>: beide vermerken den bisherigen Ordner, der Job arbeitet dort Verbliebenes weiter ab).
    /// </summary>
    public sealed record JobChange(string Message, string? OldDir, string? NewDir);

    /// <summary>
    /// Was eine Änderung an einem Job mit Vorhandenem macht (Konzept 5.1 „Folgen für Vorhandenes“) und ob die Ordner zusammenpassen – für die
    /// Meldung und die Prüfung beim Speichern im Job-Fenster. Bereits abgelegte Dateien werden nie nachträglich umbenannt oder verschoben;
    /// Vorschläge in der Vorschlagsliste bleiben und werden markiert; Dateien in bisherigen Ordnern werden verschoben oder liegen gelassen –
    /// der bisherige Ordner bleibt in beiden Fällen vermerkt, bis er leer ist (wenn für seine Rolle nicht schon ein anderer vermerkt ist);
    /// eine neue Archivwurzel wird neu eingelesen, Gelerntes bleibt. <see cref="Describe"/> liest die bisherigen Ordner (nicht auf dem
    /// UI-Thread), alles andere ist reine Textarbeit.
    /// </summary>
    public static class JobChanges
    {
        /// <summary>Die Ordnerrollen eines Belegeingang-Jobs (ohne die Archivwurzel).</summary>
        enum Role { Input, Transfer, Error, Originals }

        static readonly Role[] Roles = [Role.Input, Role.Transfer, Role.Error, Role.Originals];

        /// <summary>
        /// Die Folgen, wenn <paramref name="after"/> an die Stelle von <paramref name="before"/> tritt (null: neuer Job). Leer, wenn sich nichts
        /// geändert hat. Für jede Ordnerrolle mit anderem Ordner zählt die Methode die Dateien im bisherigen (nur direkt darin, ohne Unterordner,
        /// Teil- und Zwischendateien); liegen dort welche oder ist er nicht lesbar, trägt die Folge <see cref="JobChange.OldDir"/> und
        /// <see cref="JobChange.NewDir"/>. <paramref name="ki"/>: für die Fassung der Einstellungen eines Vorschlags
        /// (<see cref="InboxJob.SettingsVersion"/>). Liest Ordner: nicht auf dem UI-Thread.
        /// </summary>
        public static IReadOnlyList<JobChange> Describe(InboxJob? before, InboxJob after, IFileSystem fs, KiSettings ki)
        {
            ArgumentNullException.ThrowIfNull(after);
            ArgumentNullException.ThrowIfNull(fs);
            ArgumentNullException.ThrowIfNull(ki);
            var list = new List<JobChange>();
            StringComparer names = fs.NameComparer;
            if (before == null)
            {
                list.Add(Note(L.T("Neuer Job: Nach dem Speichern wird der Archivbestand eingelesen; danach lässt sich die Absenderliste aus dem Archiv befüllen – im Archiv wird dabei nichts umbenannt.")));
                return list;
            }

            if (!string.Equals(before.Name, after.Name, StringComparison.Ordinal))
                list.Add(Note(L.F("Der Job heißt künftig „{0}“ – Einstellungsdatei und Ordner des Jobs werden umbenannt.", after.Name)));

            foreach (Role r in Roles)
            {
                string old = PathOf(before, r), now = PathOf(after, r);
                if (old.Trim().Length == 0 || Same(old, now, names)) continue;
                int files;
                try
                {
                    files = FilesIn(fs, old).Count;
                }
                catch (FsException e)
                {
                    list.Add(new JobChange(L.F("{0} „{1}“ ist nicht lesbar ({2}) – falls dort noch Dateien liegen, zeigt der Job sie weiter an, solange sie nicht verschoben werden.",
                        OldName(r), old, e.Message), old, now));
                    continue;
                }
                list.Add(files > 0
                    ? new JobChange(L.F("Im {0} „{1}“ liegen noch {2}.", OldDative(r), old, Format.Counts(files, 0)), old, now)
                    : Note(L.F("{0}: jetzt „{1}“ (bisher „{2}“).", NewName(r), now, old)));
            }

            if (!Same(before.ArchiveRoot, after.ArchiveRoot, names))
                list.Add(Note(L.T("Archivordner geändert: Der Beispielbestand wird neu eingelesen; Gelerntes mit Zielen außerhalb der neuen Wurzel wird nicht mehr verwendet, aber nicht gelöscht.")));
            else if (NeedsReindex(before, after, names))
                list.Add(Note(L.T("Der Archivbestand wird mit den neuen Einstellungen neu eingelesen.")));

            if (!string.Equals(before.SettingsVersion(ki), after.SettingsVersion(ki), StringComparison.Ordinal))
                list.Add(Note(L.T("Vorschläge, die schon in der Vorschlagsliste stehen, bleiben, wie sie sind, und werden als „vor Änderung der Einstellungen erstellt“ markiert; „Neu vorschlagen“ erzeugt sie mit den neuen Einstellungen.")));
            NamingProfile nb = before.Naming ?? new NamingProfile(), na = after.Naming ?? new NamingProfile();
            if (!string.Equals(nb.Template, na.Template, StringComparison.Ordinal) || nb.MaxNameLength != na.MaxNameLength
                || before.MaxPathLength != after.MaxPathLength || !Same(before.ArchiveRoot, after.ArchiveRoot, names))
                list.Add(Note(L.T("Bereits abgelegte Dateien werden nicht nachträglich umbenannt oder verschoben.")));

            if (!string.Equals(before.SendersOf ?? "", after.SendersOf ?? "", StringComparison.OrdinalIgnoreCase))
                list.Add(Note(after.SendersOf is { Length: > 0 } other
                    ? L.F("Absenderliste: Der Job benutzt jetzt die Liste des Jobs „{0}“; seine eigene bleibt erhalten.", other)
                    : L.T("Absenderliste: Der Job benutzt jetzt wieder seine eigene Liste.")));

            if (before.Preauth != null && after.Preauth == null)
                list.Add(Note(L.T("Die Erlaubnis für Läufe ohne Fenster ist entzogen – ohne Fenster sendet der Job nichts.")));
            else if (after.Preauth != null && (before.Preauth == null || before.Preauth.ConfirmedUtc != after.Preauth.ConfirmedUtc))
                list.Add(Note(L.T("Die Erlaubnis für Läufe ohne Fenster gilt ab jetzt für die neuen Einstellungen.")));

            if (list.Count > 0 || !SameSettings(before, after))
                list.Add(Note(L.T("Änderungen gelten ab dem nächsten Lauf; ein laufender Lauf wird nicht verändert.")));
            return list;
        }

        /// <summary>
        /// Muss der Archivbestand nach dem Speichern neu eingelesen werden? Bei einem neuen Job (<paramref name="before"/> null) und wenn sich
        /// Archivwurzel, ausgeschlossene Ordner oder die Vorlage (sie zerlegt die Namen) geändert haben.
        /// </summary>
        public static bool NeedsReindex(InboxJob? before, InboxJob after, StringComparer names)
        {
            ArgumentNullException.ThrowIfNull(after);
            ArgumentNullException.ThrowIfNull(names);
            if (before == null) return true;
            if (!Same(before.ArchiveRoot, after.ArchiveRoot, names)) return true;
            if (!string.Equals(before.Naming?.Template, after.Naming?.Template, StringComparison.Ordinal)) return true;
            static List<string> Excl(InboxJob j) => (j.Excluded ?? []).Select(e => (e ?? "").Trim()).Where(e => e.Length > 0)
                .OrderBy(e => e, StringComparer.OrdinalIgnoreCase).ToList();
            return !Excl(before).SequenceEqual(Excl(after), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Setzt die Wahl zu einer Folge mit <see cref="JobChange.OldDir"/> um und liefert den Satz für die Meldung der Folgen (Folge + Wahl).
        /// Beide Wahlen vermerken den bisherigen Ordner in <see cref="InboxJob.Legacy"/> von <paramref name="after"/>, wenn für seine Rolle kein
        /// anderer vermerkt ist (<see cref="KeepOld"/>): „liegen lassen“, damit der Job die Dateien dort weiter abarbeitet; „verschieben“
        /// (<paramref name="move"/>, Auftrag in der Warteschlange) ebenso (Ruling R37) – was der Auftrag nicht verschiebt (Konflikt, Fehler,
        /// Abbruch), arbeitet der Job dort weiter ab, und ist der Ordner leer, vergisst ihn der nächste Lauf. Ist schon ein anderer vermerkt,
        /// bleibt dieser Vermerk: dann wird nur verschoben, und „liegen lassen“ geht nicht (null, nichts geändert).
        /// </summary>
        public static string? Decide(InboxJob before, InboxJob after, JobChange change, bool move, StringComparer names)
        {
            ArgumentNullException.ThrowIfNull(change);
            bool noted = KeepOld(before, after, change, names);
            if (move)
                return change.Message + " " + (noted
                    ? L.F("Die Dateien werden nach „{0}“ verschoben; was dabei liegen bleibt (Konflikt, Fehler, Abbruch), arbeitet der Job im bisherigen Ordner weiter ab, bis er leer ist.", change.NewDir ?? "")
                    : L.F("Die Dateien werden nach „{0}“ verschoben.", change.NewDir ?? ""));
            return noted ? change.Message + " " + L.T("Die Dateien bleiben dort; der Job arbeitet sie weiter ab.") : null;
        }

        /// <summary>
        /// Vermerkt für eine Folge mit <see cref="JobChange.OldDir"/> den bisherigen Ordner seiner Rolle in <see cref="InboxJob.Legacy"/> von
        /// <paramref name="after"/>, damit der Job die Dateien dort weiter abarbeitet (für „liegen lassen“ und „verschieben“, <see cref="Decide"/>).
        /// False, wenn für diese Rolle schon ein anderer bisheriger Ordner vermerkt ist (er würde sonst vergessen) – dann geht nur „verschieben“
        /// – oder die Folge zu keiner Rolle gehört.
        /// </summary>
        public static bool KeepOld(InboxJob before, InboxJob after, JobChange change, StringComparer names)
        {
            ArgumentNullException.ThrowIfNull(before);
            ArgumentNullException.ThrowIfNull(after);
            ArgumentNullException.ThrowIfNull(change);
            ArgumentNullException.ThrowIfNull(names);
            if (change.OldDir is not { } old) return false;
            foreach (Role r in Roles)
            {
                if (!Same(PathOf(before, r), old, names)) continue;
                string? held = LegacyOf(after, r);
                if (held != null && !Same(held, old, names) && !Same(held, PathOf(after, r), names)) return false;
                SetLegacy(after, r, old);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Die Dateien direkt in <paramref name="dir"/> (vollständige Pfade) – ohne Unterordner, Teil- und Zwischendateien von ai.TRI und
        /// versteckte Systemdateien; fehlt der Ordner: keine. Nicht lesbar: <see cref="FsException"/>. Liest: nicht auf dem UI-Thread.
        /// </summary>
        public static IReadOnlyList<string> FilesIn(IFileSystem fs, string dir)
        {
            ArgumentNullException.ThrowIfNull(fs);
            try
            {
                return fs.Enumerate(dir, CancellationToken.None)
                    .Where(e => !e.IsDir && !(e.IsHidden && e.IsSystem) && !InboxIntake.IsHelperName(e.Name))
                    .Select(e => FsPath.Combine(dir, e.Name))
                    .ToList();
            }
            catch (FsException e) when (e.Error == FsError.NotFound)
            {
                return [];
            }
        }

        /// <summary>
        /// Prüft die Ordner eines Jobs vor dem Speichern; null = in Ordnung, sonst der übersetzte Grund. Eingang und Archivordner sind Pflicht,
        /// alle Ordner vollständige Pfade. Eingang, Transfer-, Fehler- und Originale-Ordner, Archivordner und die bisherigen Ordner
        /// (<see cref="InboxJob.Legacy"/>) sind verschieden und liegen nicht ineinander – außer den Vorgabe-Unterordnern im Eingang
        /// (&lt;Eingang&gt;\Transfer, \Fehler, \Originale für ihre Rolle). Ein bisheriger Ordner darf gleich dem jetzigen seiner Rolle sein.
        /// Reine Textarbeit (<paramref name="names"/>: <see cref="IFileSystem.NameComparer"/>).
        /// </summary>
        public static string? Validate(InboxJob j, StringComparer names)
        {
            ArgumentNullException.ThrowIfNull(j);
            ArgumentNullException.ThrowIfNull(names);
            if (string.IsNullOrWhiteSpace(j.InputDir)) return L.T("Bitte einen Eingangsordner angeben.");
            if (string.IsNullOrWhiteSpace(j.ArchiveRoot)) return L.T("Bitte einen Archivordner angeben.");
            foreach (var (role, path) in new[]
            {
                (L.T("der Eingang"), j.InputDir), (L.T("der Archivordner"), j.ArchiveRoot), (L.T("der Transferordner"), j.TransferDir),
                (L.T("der Fehlerordner"), j.ErrorDir), (L.T("der Ordner der Originale"), j.OriginalsDir),
            })
            {
                if (path.Length > 0 && !FsPath.IsFullyQualified(path))
                    return L.F("Die Ordner des Jobs brauchen vollständige Pfade – {0} „{1}“ ist keiner.", role, path);
            }

            const int Archive = 4;
            var dirs = new List<(int Kind, bool Legacy, string Role, string Path)>
            {
                ((int)Role.Input, false, L.T("der Eingang"), j.InputDir),
                ((int)Role.Transfer, false, L.T("der Transferordner"), j.TransferPath()),
                ((int)Role.Error, false, L.T("der Fehlerordner"), j.ErrorPath()),
                ((int)Role.Originals, false, L.T("der Ordner der Originale"), j.OriginalsPath()),
                (Archive, false, L.T("der Archivordner"), j.ArchiveRoot),
            };
            LegacyDirs l = j.Legacy ?? new LegacyDirs();
            void AddLegacy(Role r, string role, string? dir)
            {
                if (!string.IsNullOrWhiteSpace(dir)) dirs.Add(((int)r, true, role, dir));
            }
            AddLegacy(Role.Input, L.T("der bisherige Eingang"), l.Input);
            AddLegacy(Role.Transfer, L.T("der bisherige Transferordner"), l.Transfer);
            AddLegacy(Role.Error, L.T("der bisherige Fehlerordner"), l.Error);
            AddLegacy(Role.Originals, L.T("der bisherige Ordner der Originale"), l.Originals);

            foreach (var a in dirs)
            {
                foreach (var b in dirs)
                {
                    if (a.Kind == b.Kind) continue;   // dieselbe Rolle (jetzt und bisher) darf gleich sein
                    if (Same(a.Path, b.Path, names))
                        return L.F("Die Ordner des Jobs widersprechen sich: {0} und {1} sind derselbe Ordner ({2}).", a.Role, b.Role, a.Path);
                    if (!FsPath.IsSameOrInside(a.Path, b.Path, names)) continue;
                    // erlaubt: Transfer, Fehler, Originale als Vorgabe-Unterordner ihrer Rolle im Eingang (jetzt oder bisher)
                    if (a.Kind == (int)Role.Input && b.Kind != Archive && Same(b.Path, FsPath.Combine(a.Path, DefaultFolder((Role)b.Kind)), names)) continue;
                    return L.F("Die Ordner des Jobs widersprechen sich: {0} ({1}) liegt in einem anderen Ordner des Jobs – {2} ({3}).", b.Role, b.Path, a.Role, a.Path);
                }
            }
            return null;
        }

        // ---------- Rollen ----------

        static string PathOf(InboxJob j, Role r) => r switch
        {
            Role.Input => j.InputDir ?? "",
            Role.Transfer => j.TransferPath(),
            Role.Error => j.ErrorPath(),
            _ => j.OriginalsPath(),
        };

        static string? LegacyOf(InboxJob j, Role r)
        {
            LegacyDirs l = j.Legacy ?? new LegacyDirs();
            return r switch { Role.Input => l.Input, Role.Transfer => l.Transfer, Role.Error => l.Error, _ => l.Originals };
        }

        static void SetLegacy(InboxJob j, Role r, string dir)
        {
            j.Legacy ??= new LegacyDirs();
            switch (r)
            {
                case Role.Input: j.Legacy.Input = dir; break;
                case Role.Transfer: j.Legacy.Transfer = dir; break;
                case Role.Error: j.Legacy.Error = dir; break;
                default: j.Legacy.Originals = dir; break;
            }
        }

        static string DefaultFolder(Role r) => r switch
        {
            Role.Transfer => InboxJob.TransferFolder,
            Role.Error => InboxJob.ErrorFolder,
            _ => InboxJob.OriginalsFolder,
        };

        static string OldName(Role r) => r switch
        {
            Role.Input => L.T("Der bisherige Eingang"),
            Role.Transfer => L.T("Der bisherige Transferordner"),
            Role.Error => L.T("Der bisherige Fehlerordner"),
            _ => L.T("Der bisherige Ordner der Originale"),
        };

        static string OldDative(Role r) => r switch
        {
            Role.Input => L.T("bisherigen Eingang"),
            Role.Transfer => L.T("bisherigen Transferordner"),
            Role.Error => L.T("bisherigen Fehlerordner"),
            _ => L.T("bisherigen Ordner der Originale"),
        };

        static string NewName(Role r) => r switch
        {
            Role.Input => L.T("Eingang"),
            Role.Transfer => L.T("Transferordner"),
            Role.Error => L.T("Fehlerordner"),
            _ => L.T("Ordner der Originale"),
        };

        static JobChange Note(string message) => new(message, null, null);

        static bool Same(string? a, string? b, StringComparer names)
            => names.Equals(FsPath.Normalize((a ?? "").Trim()), FsPath.Normalize((b ?? "").Trim()));

        /// <summary>Gleiche Einstellungen (über die Form der Job-Datei)?</summary>
        static bool SameSettings(InboxJob a, InboxJob b)
            => string.Equals(System.Text.Json.JsonSerializer.Serialize<JobDefinition>(a, JobStore.Json),
                System.Text.Json.JsonSerializer.Serialize<JobDefinition>(b, JobStore.Json), StringComparison.Ordinal);
    }
}
