using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Ergebnis der Vorprüfung einer Rücknahme. <see cref="Problems"/>: je betroffenem Pfad eine übersetzte Zeile „Grund: Pfad“;
    /// <see cref="CanUndo"/> genau dann, wenn es keine gibt.
    /// </summary>
    public sealed record UndoCheck(bool CanUndo, IReadOnlyList<string> Problems);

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
    /// Ein Schritt ohne Stempel (Ziel war beim Aufzeichnen nicht lesbar) ist nicht prüfbar und damit ein Problem. Ordner-Stempel erkennen
    /// nur direkte Änderungen (Einträge im Ordner selbst hinzu oder weg), nicht solche tiefer darin. Schritte, die eine frühere, nur
    /// teilweise gelungene Rücknahme schon zurückgenommen hat (<see cref="UndoAction.UndoneSteps"/>), werden übergangen.
    /// Nur lesend; greift auf das Dateisystem zu – nie auf dem UI-Thread aufrufen.
    /// </summary>
    public static class UndoPlanner
    {
        public static UndoCheck Check(IPlatform p, UndoAction a)
        {
            IReadOnlyList<UndoProblem> problems = Inspect(p, a);
            return new UndoCheck(problems.Count == 0, problems.Select(x => x.ToString()).ToArray());
        }

        /// <summary>Die Hindernisse einzeln (Pfad und Grund) – für die Issues des Rücknahme-Auftrags.</summary>
        internal static IReadOnlyList<UndoProblem> Inspect(IPlatform p, UndoAction a)
        {
            var problems = new List<UndoProblem>();
            var state = new State(p.Fs);
            var done = new HashSet<int>(a.UndoneSteps);      // von einer früheren Teilrücknahme schon erledigt: nichts mehr zu prüfen
            bool renamesChecked = false;
            for (int i = a.Steps.Count - 1; i >= 0; i--)
            {
                if (done.Contains(i)) continue;
                if (a.Steps[i].Kind == UndoStepKind.Renamed)
                {
                    if (!renamesChecked)
                        problems.AddRange(CheckRenames(p.Fs, state,
                            a.Steps.Where((s, k) => s.Kind == UndoStepKind.Renamed && !done.Contains(k)).ToArray()));
                    renamesChecked = true;
                    continue;
                }
                UndoProblem? problem = CheckStep(p, state, a.Steps[i]);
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

        static UndoProblem? CheckStep(IPlatform p, State state, UndoStep s)
        {
            IFileSystem fs = p.Fs;
            switch (s.Kind)
            {
                case UndoStepKind.Moved:
                {
                    if (CheckPresent(state, s) is { } missing) return missing;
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
                    if (!Ask(() => p.Shell.CanRecycle(s.To))) return new UndoProblem(s.To, L.T("Kein Papierkorb – würde endgültig gelöscht"));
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

            public void Free(string path) => _virtual[FsPath.Normalize(path)] = (false, null);

            public void Occupy(string path, FileStamp? stamp) => _virtual[FsPath.Normalize(path)] = (true, stamp);
        }
    }
}
