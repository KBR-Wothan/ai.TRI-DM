using System;
using System.Collections.Generic;
using System.IO;

namespace Aitri
{
    /// <summary>
    /// Sammelt die Rückgängig-Schritte eines Vorgangs (eines Auftrags, einer Umbenennung …) und schreibt sie am Ende als eine
    /// zusammengesetzte <see cref="UndoAction"/> ins Journal. Ohne Journal (null) wird nichts aufgezeichnet.
    /// Ein überschriebenes Ziel wird nie als Schritt aufgezeichnet (der alte Inhalt ist weg); <see cref="NoteOverwritten"/> hängt dann
    /// den Hinweis „Überschreiben lässt sich nicht rückgängig machen“ an den Titel.
    /// </summary>
    public sealed class UndoRecorder
    {
        readonly object _lock = new();
        readonly UndoJournal? _journal;
        readonly string _title;
        readonly string _origin;
        readonly List<UndoStep> _steps = new();
        bool _overwritten, _committed;

        public UndoRecorder(UndoJournal? journal, string title, string origin)
        {
            _journal = journal;
            _title = title;
            _origin = origin;
        }

        /// <summary>Herkunft der Aktionen, die der Nutzer selbst auslöst (übersetzt).</summary>
        public static string UserOrigin => L.T("Benutzer");

        /// <summary>Übersetzte Meldung, wenn <see cref="Commit"/> das Journal nicht schreiben konnte; sonst null.</summary>
        public string? Failure { get; private set; }

        /// <summary>Fügt einen Schritt hinzu (threadsicher). Ohne Journal oder nach <see cref="Commit"/>: wirkungslos.</summary>
        public void Add(UndoStep s)
        {
            if (_journal == null) return;
            lock (_lock)
                if (!_committed) _steps.Add(s);
        }

        /// <summary>Ein Ziel wurde überschrieben (und deshalb nicht aufgezeichnet): Hinweis im Titel der Aktion.</summary>
        public void NoteOverwritten()
        {
            lock (_lock) _overwritten = true;
        }

        /// <summary>
        /// Schreibt die Aktion, wenn es Schritte gibt; nur der erste Aufruf wirkt. Wirft nicht: lässt sich das Journal nicht schreiben
        /// (Sperre, Datenträger, Rechte), steht der Grund in <see cref="Failure"/> – die Dateioperation selbst ist dann trotzdem erledigt.
        /// Greift auf das Dateisystem zu – nicht auf dem UI-Thread aufrufen.
        /// </summary>
        public void Commit()
        {
            UndoAction action;
            lock (_lock)
            {
                if (_committed) return;
                _committed = true;
                if (_journal == null || _steps.Count == 0) return;
                string title = _overwritten ? _title + " – " + L.T("Überschreiben lässt sich nicht rückgängig machen") : _title;
                action = new UndoAction(Guid.NewGuid(), DateTime.UtcNow, title, _origin, _steps.ToArray());
            }
            try
            {
                _journal.Append(action);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Failure = L.F("Rückgängig konnte nicht aufgezeichnet werden: {0}", e.Message);
            }
        }

        /// <summary>
        /// Schritt für einen Eintrag, den es am Zielort <paramref name="to"/> jetzt gibt, mit dessen Stempel. Ist er schon wieder weg, gibt es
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
            Add(new UndoStep(kind, from, to, stamp));
        }
    }
}
