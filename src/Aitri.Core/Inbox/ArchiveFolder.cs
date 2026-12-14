using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Aitri
{
    /// <summary>Zustand eines Zielordners unter der Archivwurzel (<see cref="ArchiveFolder.Resolve"/>).</summary>
    internal enum FolderState { Outside, Excluded, Unusable, TooDeep, Existing, New }

    /// <summary>
    /// Ergebnis der Ordnerprüfung: <see cref="Rel"/> relativ zur Wurzel (Trennzeichen des Systems; leer bei <see cref="FolderState.Outside"/>),
    /// <see cref="Full"/> der volle Pfad (leer bei Outside), <see cref="State"/>, <see cref="Problem"/> (übersetzt; null bei
    /// <see cref="FolderState.Existing"/> und <see cref="FolderState.New"/>). <see cref="Repaired"/>: beim Reparieren wurden Zeichen ersetzt
    /// (nur gemeldet, wenn die Prüfung bis hinter die vorhandenen Ebenen kam).
    /// </summary>
    internal sealed record ResolvedFolder(string Rel, string Full, FolderState State, string? Problem, bool Repaired);

    /// <summary>
    /// Die eine Ordnerprüfung des Belegeingangs (Konzept 5.7): für den Vorschlag (<see cref="ProposalCheck"/>) und noch einmal beim Ablegen
    /// (<see cref="Filer"/> – das Archiv kann sich seither geändert haben). Regeln:
    /// <list type="bullet">
    /// <item>Leer, absolut, mit Laufwerk oder UNC, mit „.“, „..“ oder leeren Teilen, außerhalb der Wurzel oder die Wurzel selbst →
    /// <see cref="FolderState.Outside"/> „Ordner außerhalb des Archivs“; keine Wurzel → Outside „Keine Archivwurzel eingestellt.“.</item>
    /// <item>In einem ausgeschlossenen Teilbaum (<see cref="InboxJob.Excluded"/>, verglichen wie das Dateisystem –
    /// <see cref="IFileSystem.NameComparer"/>) → <see cref="FolderState.Excluded"/>.</item>
    /// <item>Vorhandene Ebenen Schritt für Schritt: eine Verknüpfung → Outside; eine Datei → <see cref="FolderState.Unusable"/>; ein
    /// versteckter oder Systemordner (<see cref="ArchiveIndex.IsHiddenFolder"/>) → Excluded.</item>
    /// <item>Alle Ebenen da → <see cref="FolderState.Existing"/>; genau die letzte fehlt → <see cref="FolderState.New"/> (ihr Name gültig und
    /// nicht versteckt, sonst Unusable bzw. Excluded); mehr fehlen → <see cref="FolderState.TooDeep"/>.</item>
    /// </list>
    /// Mit <c>repair</c> werden die Namen vorher repariert (<see cref="NameRepair"/>, für den Vorschlag der KI); ohne (beim Ablegen) gilt der
    /// freigegebene Ordner, wie er ist. <c>spelling</c>: Schreibweise einer vorhandenen Ebene (z. B. aus dem Archivbestand). Liest das
    /// Dateisystem (Stat); lässt sich eine Ebene nicht prüfen, kommt die <see cref="FsException"/> durch. Nie auf dem UI-Thread.
    /// </summary>
    internal static class ArchiveFolder
    {
        static readonly char Sep = Path.DirectorySeparatorChar;

        /// <param name="root">Archivwurzel, normalisiert (<see cref="FsPath.Normalize"/>); leer = keine eingestellt.</param>
        /// <param name="text">Ordner relativ zur Wurzel, Trenner „\“ oder „/“.</param>
        /// <param name="folderOnly">Ordner, die selbst ausgeschlossen sind, ihre Unterordner aber nicht (<see cref="InboxJob.ExcludedFolderOnly"/>).</param>
        internal static ResolvedFolder Resolve(IFileSystem fs, string root, IReadOnlyList<string>? excluded, string? text, bool repair,
            Func<string[], int, string>? spelling = null, IReadOnlyList<string>? folderOnly = null)
        {
            ArgumentNullException.ThrowIfNull(fs);
            if (string.IsNullOrEmpty(root)) return new ResolvedFolder("", "", FolderState.Outside, L.T("Keine Archivwurzel eingestellt."), false);
            string raw = (text ?? "").Trim();
            if (raw.Length == 0 || raw.Any(char.IsControl) || raw.IndexOf(':') >= 0 || raw[0] is '/' or '\\') return Outside();
            string[] segs = raw.Split(['/', '\\']).Select(s => s.Trim()).ToArray();
            if (segs.Any(s => s.TrimEnd('.').Length == 0)) return Outside();   // leer, „.“, „..“, „...“
            string[] names = repair ? segs.Select(s => NameRepair.Repair(s, true)).ToArray() : segs;
            bool repaired = repair && !names.SequenceEqual(segs, StringComparer.Ordinal);
            StringComparer cmp = fs.NameComparer;
            string rel = string.Join(Sep, names);
            string full = FsPath.Combine(root, rel);
            if (FsPath.Root(rel).Length > 0 || !FsPath.IsSameOrInside(root, full, cmp) || cmp.Equals(FsPath.Normalize(full), root)) return Outside();
            if (IsExcluded(names, excluded, cmp, folderOnly)) return Bad(FolderState.Excluded, L.T("Ordner ist vom Archiv ausgeschlossen"));

            // Schritt für Schritt: vorhandene Ebenen (nie über eine Verknüpfung, nie versteckt), dann höchstens eine neue
            string cur = root;
            int existing = 0;
            for (; existing < names.Length; existing++)
            {
                string next = FsPath.Combine(cur, names[existing]);
                FileEntry? st = fs.Stat(next);
                if (st == null) break;
                if (st.IsLink) return Outside();
                if (!st.IsDir) return Bad(FolderState.Unusable, L.T("Im Ordnerpfad liegt eine Datei statt eines Ordners"));
                if (ArchiveIndex.IsHiddenFolder(names[existing], st)) return Bad(FolderState.Excluded, L.T("Ordner ist vom Archiv ausgeschlossen"));
                if (spelling != null) names[existing] = spelling(names, existing);
                cur = next;
            }
            rel = string.Join(Sep, names);
            full = FsPath.Combine(root, rel);
            int missing = names.Length - existing;
            if (missing == 0) return new ResolvedFolder(rel, full, FolderState.Existing, null, repaired);
            if (missing > 1) return new ResolvedFolder(rel, full, FolderState.TooDeep, L.T("Mehr als eine neue Ordnerebene"), repaired);
            string created = names[^1];
            if (ArchiveIndex.IsHiddenFolder(created, null))
                return new ResolvedFolder(rel, full, FolderState.Excluded, L.T("Ordner ist vom Archiv ausgeschlossen"), repaired);
            if (FileOps.CheckName(fs, created) is { } invalid) return new ResolvedFolder(rel, full, FolderState.Unusable, invalid, repaired);
            return new ResolvedFolder(rel, full, FolderState.New, null, repaired);

            static ResolvedFolder Outside() => new("", "", FolderState.Outside, L.T("Ordner außerhalb des Archivs"), false);
            ResolvedFolder Bad(FolderState state, string problem) => new(rel, full, state, problem, false);
        }

        /// <summary>
        /// Ausgeschlossen? In einem ausgeschlossenen Teilbaum (<paramref name="excluded"/>: der Ordner selbst oder darunter) oder genau ein
        /// Ordner aus <paramref name="folderOnly"/> (nur der Ordner selbst, seine Unterordner nicht); verglichen mit <paramref name="cmp"/>.
        /// </summary>
        internal static bool IsExcluded(string[] names, IReadOnlyList<string>? excluded, StringComparer cmp, IReadOnlyList<string>? folderOnly = null)
        {
            foreach (string e in excluded ?? [])
                if (Matches(names, e, cmp, exact: false)) return true;
            foreach (string e in folderOnly ?? [])
                if (Matches(names, e, cmp, exact: true)) return true;
            return false;
        }

        static bool Matches(string[] names, string? entry, StringComparer cmp, bool exact)
        {
            if (entry == null) return false;
            string[] ex = entry.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
            if (ex.Length == 0 || ex.Length > names.Length || (exact && ex.Length != names.Length)) return false;
            for (int i = 0; i < ex.Length; i++)
                if (!cmp.Equals(ex[i], names[i])) return false;
            return true;
        }
    }
}
