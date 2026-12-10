using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Speichert die Einstellungsdateien – gleich nach einer Änderung im Hintergrund (<see cref="SaveAsync"/>) und beim Beenden
    /// (<see cref="SaveNow"/>) – immer eine nach der anderen: zwei Schreibvorgänge benutzen nie gleichzeitig dieselbe Zwischendatei, und
    /// je Datei gewinnt der neueste Stand (ein älterer, der noch wartet, entfällt). Ein Fehler beim Speichern im Hintergrund erreicht
    /// <see cref="Failed"/> und hält die Reihe nicht an.
    /// </summary>
    public sealed class SettingsSaver
    {
        readonly object _lock = new();
        readonly Dictionary<string, int> _latest = new(StringComparer.Ordinal);   // neuester Stand je Datei (unter _lock)
        readonly SemaphoreSlim _gate = new(1, 1);                                  // wer gerade schreibt
        int _pending;

        /// <summary>Datei und Fehler, wenn ein Speichern im Hintergrund scheitert (im Kontext dessen, der gespeichert hat – UI-Thread).</summary>
        public event Action<string, Exception>? Failed;

        /// <summary>Speichervorgänge im Hintergrund, die noch nicht fertig sind (0: gerade schreibt niemand und niemand wartet darauf).</summary>
        public int Pending => Volatile.Read(ref _pending);

        /// <summary>
        /// Schreibt im Hintergrund, sobald kein anderer Schreibvorgang läuft; fertig, wenn dieser Stand geschrieben oder von einem neueren
        /// abgelöst ist. Wirft nie. <paramref name="write"/> läuft auf dem Thread-Pool und darf nur einen Schnappschuss anfassen, den die
        /// Oberfläche nicht mehr ändert.
        /// </summary>
        public async Task SaveAsync(string file, Action write)
        {
            int version = Next(file);
            Interlocked.Increment(ref _pending);
            try
            {
                await Task.Run(() =>
                {
                    try { WriteIfLatest(file, version, write); }
                    finally { Interlocked.Decrement(ref _pending); }
                });
            }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: ein gescheitertes Speichern darf weder das Programm noch die folgenden Dateien aufhalten
                Trace.TraceError("Speichern von " + file + " scheiterte: " + ex);
                Report(file, ex);
            }
        }

        /// <summary>
        /// Beim Beenden: schreibt die Dateien sofort auf dem aufrufenden Thread. Ältere Stände, die noch warten, entfallen; ein laufender
        /// Schreibvorgang wird höchstens <paramref name="timeout"/> lang abgewartet – hängt er länger, wird nichts geschrieben (false; nie
        /// neben einem anderen Schreibvorgang). Scheitert eine Datei, werden die übrigen trotzdem geschrieben (nur protokolliert – beim
        /// Beenden liest niemand mehr eine Meldung).
        /// </summary>
        public bool SaveNow(IReadOnlyList<(string File, Action Write)> files, TimeSpan timeout)
        {
            foreach ((string file, _) in files) Next(file);
            if (!_gate.Wait(timeout))
            {
                Trace.TraceError("Speichern beim Beenden übersprungen: ein Schreibvorgang läuft seit über " + timeout.TotalSeconds + " s.");
                return false;
            }
            try
            {
                foreach ((string file, Action write) in files)
                {
                    try { write(); }
                    catch (Exception ex)
                    {
                        // bewusst jede Ausnahme: eine Datei, die nicht gespeichert werden kann, darf die anderen nicht verhindern
                        Trace.TraceError("Speichern von " + file + " scheiterte: " + ex);
                    }
                }
            }
            finally { _gate.Release(); }
            return true;
        }

        int Next(string file)
        {
            lock (_lock)
            {
                int version = _latest.TryGetValue(file, out int v) ? v + 1 : 1;
                _latest[file] = version;
                return version;
            }
        }

        /// <summary>Thread-Pool: wartet, bis niemand schreibt; schreibt nur, wenn inzwischen kein neuerer Stand derselben Datei kam.</summary>
        void WriteIfLatest(string file, int version, Action write)
        {
            _gate.Wait();
            try
            {
                lock (_lock)
                {
                    if (_latest[file] != version) return;   // ein neuerer Stand folgt (oder wurde beim Beenden schon geschrieben)
                }
                write();
            }
            finally { _gate.Release(); }
        }

        void Report(string file, Exception error)
        {
            try { Failed?.Invoke(file, error); }
            catch (Exception ex)
            {
                // die Meldung selbst scheiterte: protokolliert, die Reihe läuft weiter
                Trace.TraceError("Meldung zum Speichern von " + file + " scheiterte: " + ex);
            }
        }
    }
}
