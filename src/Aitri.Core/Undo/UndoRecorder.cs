using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace Aitri
{
    /// <summary>
    /// Sammelt die Rückgängig-Schritte eines Vorgangs (eines Auftrags, einer Umbenennung …) und schreibt sie am Ende als eine
    /// zusammengesetzte <see cref="UndoAction"/> ins Journal. Ohne Journal (null) wird nichts aufgezeichnet.
    /// Ein überschriebenes Ziel wird nie als Schritt aufgezeichnet (der alte Inhalt ist weg); <see cref="NoteOverwritten"/> hängt dann
    /// den Hinweis „Überschreiben lässt sich nicht rückgängig machen“ an den Titel. Für jeden über <see cref="AddAt"/> aufgezeichneten Ordner
    /// (Copied, Created, Moved) bekommt der Schritt beim Schreiben seinen Stempel neu und die Zusammenfassung seines Inhalts
    /// (<see cref="TreeStamp"/>, Ruling R39) – so, wie der Ordner am Ende des ganzen Vorgangs ist. Ein Ordner, der früh im Vorgang angelegt und
    /// danach lange gefüllt wird (Ablage auf ein NAS, langsames Kopieren), passt so beim Zurücknehmen noch zu seinem Stempel.
    /// </summary>
    public sealed class UndoRecorder
    {
        /// <summary>
        /// Herkunft der Aktionen, die der Nutzer selbst auslöst – ein fester Schlüssel im Journal, nicht übersetzt (andere Herkünfte sind z. B.
        /// Jobnamen). Für die Anzeige: <see cref="DisplayOrigin"/>.
        /// </summary>
        public const string UserOrigin = "user";

        readonly object _lock = new();
        readonly UndoJournal? _journal;
        string _title;
        readonly string _origin;
        readonly List<UndoStep> _steps = new();
        readonly List<(int Index, IFileSystem Fs)> _folders = new();   // Ordner-Schritte, die beim Schreiben ihre Zusammenfassung bekommen
        bool _overwritten, _committed;

        public UndoRecorder(UndoJournal? journal, string title, string origin)
        {
            _journal = journal;
            _title = title;
            _origin = origin;
        }

        /// <summary>Herkunft einer Aktion zum Anzeigen: <see cref="UserOrigin"/> übersetzt („Benutzer“), alles andere unverändert.</summary>
        public static string DisplayOrigin(string origin) => origin == UserOrigin ? L.T("Benutzer") : origin;

        /// <summary>Fügt einen Schritt hinzu (threadsicher). Ohne Journal oder nach <see cref="Commit()"/>: wirkungslos.</summary>
        public void Add(UndoStep s)
        {
            if (_journal == null) return;
            lock (_lock)
                if (!_committed) _steps.Add(s);
        }

        /// <summary>
        /// Neuer Titel der Aktion, solange sie nicht geschrieben ist – für Vorgänge, deren Titel erst am Ende feststeht (z. B. die Zahl der
        /// abgelegten Belege).
        /// </summary>
        internal void Retitle(string title)
        {
            ArgumentNullException.ThrowIfNull(title);
            lock (_lock)
                if (!_committed) _title = title;
        }

        /// <summary>Ein Ziel wurde überschrieben (und deshalb nicht aufgezeichnet): Hinweis im Titel der Aktion.</summary>
        public void NoteOverwritten()
        {
            lock (_lock) _overwritten = true;
        }

        /// <summary>Wie <see cref="Commit(Action{string}?)"/>; ein Scheitern wird nur protokolliert (Trace).</summary>
        public void Commit() => Commit(null);

        /// <summary>Kennung der geschriebenen Aktion nach <see cref="Commit(Action{string}?)"/>; null, solange (oder wenn) nichts geschrieben ist.</summary>
        public Guid? CommittedId { get; private set; }

        /// <summary>
        /// Schreibt die Aktion, wenn es Schritte gibt; nur der erste Aufruf wirkt. Vorher bekommt jeder Ordner-Schritt seinen Stempel neu, so
        /// wie der Ordner jetzt ist (lässt er sich nicht lesen, bleibt der beim Aufzeichnen genommene), und die Zusammenfassung seines Inhalts
        /// (lässt sich der Ordner nicht ganz lesen, bleibt sie leer – die Rückfrage nennt dann die Zahl der Einträge). Wirft
        /// nicht: lässt sich das Journal nicht schreiben (Sperre, Datenträger, Rechte), bekommt <paramref name="failed"/> die übersetzte
        /// Meldung „Rückgängig konnte nicht aufgezeichnet werden“ – die Dateioperation selbst ist trotzdem erledigt. Greift auf das
        /// Dateisystem zu – nicht auf dem UI-Thread aufrufen.
        /// </summary>
        public void Commit(Action<string>? failed)
        {
            UndoStep[] steps;
            (int Index, IFileSystem Fs)[] folders;
            string title;
            lock (_lock)
            {
                if (_committed) return;
                _committed = true;
                if (_journal == null || _steps.Count == 0) return;
                title = _overwritten ? _title + " – " + L.T("Überschreiben lässt sich nicht rückgängig machen") : _title;
                steps = _steps.ToArray();
                folders = _folders.ToArray();
            }
            foreach (var (i, fs) in folders)
            {
                var (stamp, tree) = StampFolder(fs, steps[i].To);
                steps[i] = steps[i] with { Stamp = stamp ?? steps[i].Stamp, Tree = tree };
            }
            var action = new UndoAction(Guid.NewGuid(), DateTime.UtcNow, title, _origin, steps);
            try
            {
                _journal.Append(action);
                CommittedId = action.Id;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Trace.TraceWarning("UndoRecorder: " + e.GetType().Name + ": " + e.Message);
                failed?.Invoke(L.F("Rückgängig konnte nicht aufgezeichnet werden: {0}", e.Message));
            }
        }

        /// <summary>Schreibt die Aktion eines Auftrags; ein Scheitern wird zum Issue des Auftrags (bei <paramref name="issuePath"/>).</summary>
        internal void Commit(Job job, string issuePath) => Commit(m => job.AddIssue(new JobIssue(issuePath, m)));

        /// <summary>
        /// Schritt für einen Eintrag, den es am Zielort <paramref name="to"/> jetzt gibt, mit dessen Stempel (ein Ordner, der zurückgenommen
        /// würde, bekommt ihn beim Schreiben neu – <see cref="Commit(Action{string}?)"/>). Ist er schon wieder weg, gibt es
        /// nichts zurückzunehmen (kein Schritt); lässt er sich nicht lesen, wird ohne Stempel aufgezeichnet – die Vorprüfung der Rücknahme
        /// lehnt ihn dann ab, statt etwas Unbekanntes anzufassen.
        /// </summary>
        internal void AddAt(IFileSystem fs, UndoStepKind kind, string from, string to)
        {
            if (_journal == null) return;
            FileStamp? stamp;
            try
            {
                FileEntry? e = fs.Stat(to);
                if (e == null) return;
                stamp = FileStamp.From(e);
            }
            catch (Exception ex) when (JobErrors.Classify(ex, to) != null)
            {
                stamp = null;
            }
            lock (_lock)
            {
                if (_committed) return;
                // ein Ordner, der zurückgenommen würde (Papierkorb bzw. zurückverschieben): sein Inhalt wird beim Schreiben zusammengefasst
                if (stamp is { IsDir: true } && kind is UndoStepKind.Copied or UndoStepKind.Created or UndoStepKind.Moved) _folders.Add((_steps.Count, fs));
                _steps.Add(new UndoStep(kind, from, to, stamp));
            }
        }

        /// <summary>
        /// Stempel und Zusammenfassung des Ordners <paramref name="dir"/>, wie er jetzt ist (auch für <see cref="UndoJob"/> nach einer
        /// Teilrücknahme). Stamp null, wenn er sich nicht lesen lässt, nicht mehr da oder kein Ordner ist; Tree null, wenn er sich nicht (ganz)
        /// lesen lässt.
        /// </summary>
        internal static (FileStamp? Stamp, TreeStamp? Tree) StampFolder(IFileSystem fs, string dir)
        {
            FileStamp? stamp = null;
            try
            {
                if (fs.Stat(dir) is { IsDir: true } e) stamp = FileStamp.From(e);
            }
            catch (Exception e) when (JobErrors.Classify(e, dir) != null)
            {
                Trace.TraceWarning("UndoRecorder: " + e.GetType().Name + ": " + e.Message);
            }
            return (stamp, Summarize(fs, dir));
        }

        /// <summary>Zusammenfassung des Ordners <paramref name="dir"/>; null, wenn er sich nicht (ganz) lesen lässt oder nicht mehr da ist.</summary>
        static TreeStamp? Summarize(IFileSystem fs, string dir)
        {
            try
            {
                return TreeStamp.Of(fs, dir);
            }
            catch (Exception e) when (JobErrors.Classify(e, dir) != null)
            {
                Trace.TraceWarning("UndoRecorder: " + e.GetType().Name + ": " + e.Message);
                return null;
            }
        }
    }
}
