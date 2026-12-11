using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Aitri
{
    /// <summary>
    /// Ergebnis der Vorprüfung einer Rücknahme. <see cref="Problems"/>: je betroffenem Pfad eine übersetzte Zeile „Grund: Pfad“;
    /// <see cref="CanUndo"/> genau dann, wenn es keine gibt.
    /// </summary>
    public sealed record UndoCheck(bool CanUndo, IReadOnlyList<string> Problems)
    {
        /// <summary>
        /// Hinweise für die Rückfrage, die die Rücknahme nicht verhindern – bei einem Ordner ohne aufgezeichnete Zusammenfassung seines
        /// Inhalts (ältere Aufzeichnung) z. B. „Ordner „X“ mit n Einträgen wandert in den Papierkorb.“ Übersetzt, je Ordner eine Zeile.
        /// </summary>
        public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();

        /// <summary>
        /// So viele neuere offene Aktionen hat Strg+Z übersprungen, um diese anzubieten (die Hinweise nennen sie). Dann ist in der Rückfrage
        /// „Abbrechen“ der Standard – ein gewohntes Strg+Z, Eingabe nimmt nie unbemerkt eine ältere Aktion zurück.
        /// </summary>
        public int Skipped { get; init; }
    }

    /// <summary>Ein Hindernis der Rücknahme: der betroffene Pfad und der übersetzte Grund.</summary>
    internal sealed record UndoProblem(string Path, string Reason)
    {
        /// <summary>„Grund: Pfad“, wie es die Rückfrage zeigt.</summary>
        public override string ToString() => Reason + ": " + Path;
    }

    /// <summary>
    /// Vorprüfung einer Rücknahme – <b>alles oder nichts</b>: Jeder Schritt muss sich zurücknehmen lassen, sonst wird gar nichts
    /// zurückgenommen. Geprüft wird rückwärts (in der Reihenfolge der Rücknahme), mit dem Zustand, den die schon geprüften Schritte
    /// hinterließen (so gehen auch Ketten und Tausch über Zwischennamen durch):
    /// <list type="bullet">
    /// <item>Renamed/Moved: am Zielort liegt der Eintrag mit gleichem Stempel (<see cref="FileStamp.Matches"/>), der Ursprungsort ist frei
    /// (nur Groß-/Kleinschreibung: es ist derselbe Eintrag). Alle Renamed-Schritte einer Aktion gehen gemeinsam zurück (wie im Auftrag über
    /// <see cref="RenameBatch"/>, an der Stelle des letzten): ihr Ursprungsort darf auch belegt sein, wenn er das Ziel eines anderen
    /// Renamed-Schritts derselben Aktion ist – er wird im selben Lauf frei (Tausch, Ringe).</item>
    /// <item>Copied/Created: der Eintrag liegt mit gleichem Stempel da und kann in den Papierkorb (<see cref="IShell.CanRecycle"/>) –
    /// endgültig gelöscht wird bei einer Rücknahme nie.</item>
    /// <item>Recycled: der Originalpfad ist frei und das Element liegt noch im Papierkorb (<see cref="IShell.CanRestoreFromRecycleBin"/>).</item>
    /// </list>
    /// Ein Schritt ohne Stempel (Ziel war beim Aufzeichnen nicht lesbar) ist nicht prüfbar und damit ein Problem. Der Stempel eines Ordners
    /// erkennt nur direkte Änderungen (Einträge im Ordner selbst hinzu oder weg); bei Copied, Created und Moved vergleicht die Prüfung
    /// deshalb zusätzlich die Zusammenfassung seines Inhalts (<see cref="UndoStep.Tree"/>, Ruling R39): weicht sie ab, ist er „seither
    /// verändert“ – sonst wanderte neue Arbeit mit in den Papierkorb bzw. an den alten Ort. Fehlt sie (ältere Aufzeichnung), nennt die
    /// Rückfrage bei Copied/Created die Zahl der Einträge, die mit in den Papierkorb wandern (<see cref="UndoCheck.Notes"/>). Schritte, die
    /// eine frühere, nur teilweise gelungene Rücknahme schon zurückgenommen hat (<see cref="UndoAction.UndoneSteps"/>), werden übergangen.
    /// Nur lesend; greift auf das Dateisystem zu – nie auf dem UI-Thread aufrufen. Abbrechbar (<see cref="Check(IPlatform, UndoAction, CancellationToken)"/>)
    /// bis in die Zusammenfassung großer Ordner.
    /// </summary>
    public static class UndoPlanner
    {
        public static UndoCheck Check(IPlatform p, UndoAction a) => Check(p, a, CancellationToken.None);

        /// <summary>
        /// Wie <see cref="Check(IPlatform, UndoAction)"/>, abbrechbar: der Abbruch wird je Schritt geprüft und reicht bis in den Baumdurchlauf der
        /// Zusammenfassung (<see cref="TreeStamp.Of(IFileSystem, string, CancellationToken)"/>). Abgebrochen: <see cref="OperationCanceledException"/>.
        /// </summary>
        public static UndoCheck Check(IPlatform p, UndoAction a, CancellationToken ct)
        {
            var notes = new List<string>();
            IReadOnlyList<UndoProblem> problems = Inspect(p, a, notes, ct);
            return new UndoCheck(problems.Count == 0, problems.Select(x => x.ToString()).ToArray()) { Notes = notes };
        }

        /// <summary>
        /// Die Hindernisse einzeln (Pfad und Grund) – für die Issues des Rücknahme-Auftrags. Mit <paramref name="notes"/> kommen die Hinweise
        /// für die Rückfrage dazu (sonst werden sie gar nicht erst ermittelt).
        /// </summary>
        internal static IReadOnlyList<UndoProblem> Inspect(IPlatform p, UndoAction a, List<string>? notes = null, CancellationToken ct = default)
        {
            var problems = new List<UndoProblem>();
            var state = new State(p.Fs);
            var done = new HashSet<int>(a.UndoneSteps);      // von einer früheren Teilrücknahme schon erledigt: nichts mehr zu prüfen
            bool renamesChecked = false;
            for (int i = a.Steps.Count - 1; i >= 0; i--)
            {
                ct.ThrowIfCancellationRequested();
                if (done.Contains(i)) continue;
                if (a.Steps[i].Kind == UndoStepKind.Renamed)
                {
                    if (!renamesChecked)
                        problems.AddRange(CheckRenames(p.Fs, state,
                            a.Steps.Where((s, k) => s.Kind == UndoStepKind.Renamed && !done.Contains(k)).ToArray()));
                    renamesChecked = true;
                    continue;
                }
                UndoProblem? problem = CheckStep(p, state, a.Steps[i], notes, ct);
                if (problem != null) problems.Add(problem);
            }
            return problems;
        }

        /// <summary>
        /// Alle Renamed-Schritte einer Aktion als ein Lauf: erst jeden gegen den Zustand davor prüfen (ein belegter Ursprungsort ist kein
        /// Problem, wenn er Ziel eines anderen dieser Schritte ist), dann alle Ziele freigeben und alle Ursprungsorte belegen.
        /// </summary>
        static IReadOnlyList<UndoProblem> CheckRenames(IFileSystem fs, State state, IReadOnlyList<UndoStep> steps)
        {
            var problems = new List<UndoProblem>();
            var freed = new HashSet<string>(steps.Select(s => FsPath.Normalize(s.To)), fs.NameComparer);
            var ok = new List<(UndoStep Step, FileStamp Stamp)>();
            foreach (UndoStep s in steps)
            {
                if (CheckPresent(state, s) is { } missing)
                {
                    problems.Add(missing);
                    continue;
                }
                // nur andere Groß-/Kleinschreibung: der Ursprungsort ist der Eintrag selbst
                if (!fs.NameComparer.Equals(FsPath.Normalize(s.From), FsPath.Normalize(s.To)))
                {
                    bool? occupied = state.Look(s.From, out string? unreadable);
                    if (occupied is null)
                    {
                        problems.Add(new UndoProblem(s.From, unreadable!));
                        continue;
                    }
                    if (occupied == true && !freed.Contains(FsPath.Normalize(s.From)))
                    {
                        problems.Add(new UndoProblem(s.From, L.T("Ursprungsort ist belegt")));
                        continue;
                    }
                }
                ok.Add((s, state.StampOf(s.To)));
            }
            foreach (var (s, _) in ok) state.Free(s.To);
            foreach (var (s, stamp) in ok) state.Occupy(s.From, stamp);
            return problems;
        }

        static UndoProblem? CheckStep(IPlatform p, State state, UndoStep s, List<string>? notes, CancellationToken ct)
        {
            IFileSystem fs = p.Fs;
            switch (s.Kind)
            {
                case UndoStepKind.Moved:
                {
                    if (CheckPresent(state, s) is { } missing) return missing;
                    // ein Ordner, in dem seither gearbeitet wurde: die neue Arbeit ginge mit an den alten Ort (wie bei einer bearbeiteten Datei)
                    if (CheckContent(fs, state, s, null, ct) is { } changed) return changed;
                    // nur andere Groß-/Kleinschreibung: der Ursprungsort ist der Eintrag selbst
                    if (!fs.NameComparer.Equals(FsPath.Normalize(s.From), FsPath.Normalize(s.To)))
                    {
                        bool? occupied = state.Look(s.From, out string? unreadable);
                        if (occupied is null) return new UndoProblem(s.From, unreadable!);
                        if (occupied == true) return new UndoProblem(s.From, L.T("Ursprungsort ist belegt"));
                    }
                    FileStamp stamp = state.StampOf(s.To);
                    state.Free(s.To);
                    state.Occupy(s.From, stamp);
                    return null;
                }
                case UndoStepKind.Copied:
                case UndoStepKind.Created:
                {
                    if (CheckPresent(state, s) is { } missing) return missing;
                    // die billige Frage zuerst: ohne Papierkorb muss niemand den ganzen Baum (womöglich auf einem NAS) durchlaufen
                    if (!Ask(() => p.Shell.CanRecycle(s.To))) return new UndoProblem(s.To, L.T("Kein Papierkorb – würde endgültig gelöscht"));
                    if (CheckContent(fs, state, s, notes, ct) is { } changed) return changed;
                    state.Free(s.To);
                    return null;
                }
                case UndoStepKind.Recycled:
                {
                    if (s.RecycledUtc is not DateTime after) return new UndoProblem(s.From, L.T("Nicht prüfbar (Zeitpunkt des Löschens fehlt)"));
                    bool? occupied = state.Look(s.From, out string? unreadable);
                    if (occupied is null) return new UndoProblem(s.From, unreadable!);
                    if (occupied == true) return new UndoProblem(s.From, L.T("Ursprungsort ist belegt"));
                    if (!Ask(() => p.Shell.CanRestoreFromRecycleBin(s.From, after))) return new UndoProblem(s.From, L.T("Nicht mehr im Papierkorb"));
                    state.Occupy(s.From, null);
                    return null;
                }
                default:
                    throw new ArgumentOutOfRangeException(nameof(s), s.Kind, null);   // das Journal liest nur bekannte Arten
            }
        }

        /// <summary>Am Zielort liegt der Eintrag mit dem aufgezeichneten Stempel? Sonst das Problem.</summary>
        static UndoProblem? CheckPresent(State state, UndoStep s)
        {
            if (s.Stamp == null) return new UndoProblem(s.To, L.T("Nicht prüfbar (beim Aufzeichnen nicht lesbar)"));
            bool? present = state.Look(s.To, out string? unreadable);
            if (present is null) return new UndoProblem(s.To, unreadable!);
            if (present == false) return new UndoProblem(s.To, L.T("Nicht mehr vorhanden"));
            FileStamp? now = state.StampOrNull(s.To);
            if (now == null || !now.Matches(s.Stamp)) return new UndoProblem(s.To, L.T("Seither verändert"));
            return null;
        }

        /// <summary>
        /// Inhalt eines Ordners (nach <see cref="CheckPresent"/>): mit Zusammenfassung (<see cref="UndoStep.Tree"/>) muss er jetzt gleich sein,
        /// sonst „Seither verändert“. Ohne (ältere Aufzeichnung) bekommt <paramref name="notes"/> – falls angegeben – die Zahl der Einträge, die
        /// mit in den Papierkorb wandern. Gelesen wird die Platte: sie muss so sein wie am Ende der Aktion, als die Zusammenfassung entstand.
        /// Liegt der Ordner nur in der gedachten Lage der Prüfung dort (ein späterer Schritt der Aktion brächte ihn erst zurück), gibt es auf
        /// der Platte nichts zu vergleichen.
        /// </summary>
        static UndoProblem? CheckContent(IFileSystem fs, State state, UndoStep s, List<string>? notes, CancellationToken ct)
        {
            if (s.Stamp is not { IsDir: true } || state.IsVirtual(s.To)) return null;
            if (s.Tree == null && notes == null) return null;
            try
            {
                TreeStamp now = TreeStamp.Of(fs, s.To, ct);
                if (s.Tree is { } recorded) return now.Matches(recorded) ? null : new UndoProblem(s.To, L.T("Seither verändert"));
                notes!.Add(now.Entries == 1
                    ? L.F("Ordner „{0}“ mit 1 Eintrag wandert in den Papierkorb.", s.To)
                    : L.F("Ordner „{0}“ mit {1} Einträgen wandert in den Papierkorb.", s.To, now.Entries));
                return null;
            }
            catch (Exception e) when (JobErrors.Classify(e, s.To) is { } fe)
            {
                return new UndoProblem(s.To, L.F("Nicht lesbar ({0})", fe.Message));
            }
        }

        /// <summary>Fragt die Shell; scheitert die Frage mit einem Dateifehler, gilt die Antwort als nein.</summary>
        static bool Ask(Func<bool> question)
        {
            try { return question(); }
            catch (Exception e) when (JobErrors.Classify(e, "") != null) { return false; }
        }

        /// <summary>
        /// Zustand der Pfade während der Prüfung: zuerst das, was schon geprüfte Schritte hinterlassen würden, sonst das Dateisystem.
        /// Belegt ohne Stempel = zurückgeholt aus dem Papierkorb (Merkmale unbekannt).
        /// </summary>
        sealed class State(IFileSystem fs)
        {
            readonly Dictionary<string, (bool Present, FileStamp? Stamp)> _virtual = new(fs.NameComparer);
            readonly Dictionary<string, (bool Present, FileStamp? Stamp)> _disk = new(fs.NameComparer);

            /// <summary>True = belegt, false = frei, null = nicht lesbar (<paramref name="error"/> ist dann der übersetzte Grund).</summary>
            public bool? Look(string path, out string? error)
            {
                error = null;
                string key = FsPath.Normalize(path);
                if (_virtual.TryGetValue(key, out var v)) return v.Present;
                if (_disk.TryGetValue(key, out var d)) return d.Present;
                try
                {
                    FileEntry? e = fs.Stat(path);
                    _disk[key] = e == null ? (false, null) : (true, FileStamp.From(e));
                    return e != null;
                }
                catch (Exception ex) when (JobErrors.Classify(ex, path) is { } fe)
                {
                    if (fe.Error == FsError.NotFound) return false;
                    error = L.F("Nicht lesbar ({0})", fe.Message);
                    return null;
                }
            }

            /// <summary>Stempel eines belegten Pfads (nach <see cref="Look"/>); null, wenn unbekannt oder frei.</summary>
            public FileStamp? StampOrNull(string path)
            {
                string key = FsPath.Normalize(path);
                if (_virtual.TryGetValue(key, out var v)) return v.Stamp;
                return _disk.TryGetValue(key, out var d) ? d.Stamp : null;
            }

            /// <summary>Stempel eines belegten Pfads, dessen Stempel geprüft wurde.</summary>
            public FileStamp StampOf(string path) => StampOrNull(path) ?? throw new InvalidOperationException(path);

            /// <summary>Hat ein schon geprüfter Schritt den Pfad belegt oder freigegeben (gilt er also nur in der gedachten Lage)?</summary>
            public bool IsVirtual(string path) => _virtual.ContainsKey(FsPath.Normalize(path));

            public void Free(string path) => _virtual[FsPath.Normalize(path)] = (false, null);

            public void Occupy(string path, FileStamp? stamp) => _virtual[FsPath.Normalize(path)] = (true, stamp);
        }
    }
}
