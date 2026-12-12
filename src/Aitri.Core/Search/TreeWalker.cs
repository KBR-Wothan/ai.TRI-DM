using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace Aitri
{
    /// <summary>
    /// Regeln eines Ordnerdurchlaufs (Konzept 5.2, 5.4). <paramref name="SkipHidden"/>: versteckte und Systemordner samt den Papierkörben von
    /// Laufwerken und NAS-Geräten (<see cref="ArchiveIndex.IsHiddenFolder"/>) werden übersprungen – versteckte Dateien nicht, die zeigt bzw.
    /// verbirgt die Ansicht. <paramref name="ExcludedDirs"/>: volle Pfade von Ordnern, die nie betreten werden (verglichen nach
    /// <see cref="IFileSystem.NameComparer"/>; ein Trennzeichen am Ende ist egal).
    /// </summary>
    public sealed record WalkRules(bool SkipHidden, IReadOnlyList<string> ExcludedDirs)
    {
        /// <summary>Überspringt der Durchlauf diesen Ordner wegen <see cref="SkipHidden"/> (versteckt, System, Papierkorb)? Ausschlüsse zählen hier nicht.</summary>
        public bool Skips(FileEntry dir)
        {
            ArgumentNullException.ThrowIfNull(dir);
            return SkipHidden && ArchiveIndex.IsHiddenFolder(dir.Name, dir);
        }
    }

    /// <summary>Ein Eintrag des Durchlaufs: der Ordner, in dem er liegt (voller Pfad), und der Eintrag selbst.</summary>
    public sealed record WalkItem(string Dir, FileEntry Entry);

    /// <summary>
    /// Der gemeinsame Ordnerdurchlauf für flache Ansicht, Index, Suche ohne Index und Vergleich: alle Dateien unter einem Ordner und – mit
    /// <c>includeDirs</c> – die Ordner selbst, jeder Ordner vor seinem Inhalt, die Einträge eines Ordners einzeln, sobald sie gelesen sind (ein
    /// großer oder langsamer Ordner liefert nicht erst am Ende).
    /// <list type="bullet">
    /// <item>Verknüpfungen, symbolische Links und Junctions (<see cref="FileEntry.IsLink"/>) werden nie betreten; mit <c>includeDirs</c> erscheinen
    /// sie selbst als Eintrag (der Aufrufer sieht <see cref="FileEntry.IsLink"/>).</item>
    /// <item>Versteckte und Systemordner und ausgeschlossene Ordner nach <see cref="WalkRules"/> erscheinen nicht und werden nicht betreten; der
    /// Ausgangsordner selbst wird immer gelesen.</item>
    /// <item>Lässt sich ein Ordner (auch der Ausgangsordner) nicht oder nur zum Teil lesen, bekommt <c>onError</c> ihn mit dem Fehler, was schon
    /// gelesen war, bleibt, und der Durchlauf geht mit dem nächsten Ordner weiter – nie still übergangen: ohne <c>onError</c> wird der Fehler
    /// geworfen.</item>
    /// <item>Abbruch über <c>ct</c> wirft <see cref="OperationCanceledException"/>, auch mitten im Lesen eines Ordners.</item>
    /// </list>
    /// Liest das Dateisystem beim Aufzählen (träge): nie auf dem UI-Thread aufzählen. Reihenfolge der Ordner: in die Tiefe, Unterordner in der
    /// Reihenfolge, in der das Dateisystem sie liefert.
    /// </summary>
    public static class TreeWalker
    {
        public static IEnumerable<WalkItem> Walk(IFileSystem fs, string root, WalkRules rules, bool includeDirs, Action<string, FsException>? onError,
            CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(fs);
            ArgumentException.ThrowIfNullOrEmpty(root);
            ArgumentNullException.ThrowIfNull(rules);
            var excluded = new HashSet<string>(fs.NameComparer);
            foreach (string dir in rules.ExcludedDirs ?? Array.Empty<string>())
                if (!string.IsNullOrEmpty(dir)) excluded.Add(FsPath.Normalize(dir));
            return Run(fs, FsPath.Normalize(root), rules, excluded, includeDirs, onError, ct);
        }

        static IEnumerable<WalkItem> Run(IFileSystem fs, string root, WalkRules rules, HashSet<string> excluded, bool includeDirs,
            Action<string, FsException>? onError, CancellationToken ct)
        {
            var pending = new Stack<string>();
            pending.Push(root);
            var subdirs = new List<string>();
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                string dir = pending.Pop();
                subdirs.Clear();
                IEnumerator<FileEntry>? entries = Open(fs, dir, onError, ct);
                if (entries == null) continue;
                try
                {
                    while (Next(entries, dir, onError, out FileEntry? e))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!e.IsDir)
                        {
                            yield return new WalkItem(dir, e);
                            continue;
                        }
                        if (rules.Skips(e)) continue;
                        string path = FsPath.Combine(dir, e.Name);
                        if (excluded.Contains(path)) continue;
                        if (includeDirs) yield return new WalkItem(dir, e);
                        if (!e.IsLink) subdirs.Add(path);   // Links und Junctions nie betreten
                    }
                }
                finally
                {
                    entries.Dispose();
                }
                // in die Tiefe; der erste Unterordner kommt als nächster dran
                for (int i = subdirs.Count - 1; i >= 0; i--) pending.Push(subdirs[i]);
            }
        }

        /// <summary>Beginnt das Lesen eines Ordners; null, wenn das schon scheitert (gemeldet).</summary>
        static IEnumerator<FileEntry>? Open(IFileSystem fs, string dir, Action<string, FsException>? onError, CancellationToken ct)
        {
            try
            {
                return fs.Enumerate(dir, ct).GetEnumerator();
            }
            catch (Exception ex) when (IsReadError(ex, dir))
            {
                Report(ex, dir, onError);
                return null;
            }
        }

        /// <summary>Der nächste Eintrag; false am Ende des Ordners oder bei einem Lesefehler mittendrin (gemeldet).</summary>
        static bool Next(IEnumerator<FileEntry> entries, string dir, Action<string, FsException>? onError, [NotNullWhen(true)] out FileEntry? entry)
        {
            try
            {
                if (entries.MoveNext())
                {
                    entry = entries.Current;
                    return true;
                }
            }
            catch (Exception ex) when (IsReadError(ex, dir))
            {
                Report(ex, dir, onError);
            }
            entry = null;
            return false;
        }

        /// <summary>Ein Fehler des Dateisystems – kein Abbruch und kein Programmfehler (die gehen weiter nach oben).</summary>
        static bool IsReadError(Exception ex, string dir) => ex is not OperationCanceledException && JobErrors.Classify(ex, dir) != null;

        /// <summary>Meldet den Lesefehler an <paramref name="onError"/>; ohne Empfänger wird er geworfen (als <see cref="FsException"/>).</summary>
        static void Report(Exception ex, string dir, Action<string, FsException>? onError)
        {
            FsException fe = JobErrors.Classify(ex, dir)!;
            if (onError == null)
            {
                if (ReferenceEquals(fe, ex)) ExceptionDispatchInfo.Throw(ex);
                throw fe;
            }
            onError(dir, fe);
        }
    }
}
