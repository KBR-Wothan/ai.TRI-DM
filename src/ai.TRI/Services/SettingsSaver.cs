using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Speichert Einstellungsdateien gleich nach einer Änderung im Hintergrund – nie auf dem UI-Thread, und immer eine Datei nach der anderen:
    /// zwei Schreibvorgänge dürfen sich weder überholen noch gleichzeitig dieselbe Zwischendatei benutzen. Kommt für eine Datei ein neuer
    /// Stand, bevor der vorige an der Reihe war, wird nur der neueste geschrieben. Ein Fehler erreicht <c>failed</c> (auf dem UI-Thread)
    /// und hält die Reihe nicht an. Aufrufe vom UI-Thread.
    /// </summary>
    public sealed class SettingsSaver
    {
        readonly Action<string, Exception> _failed;
        readonly Dictionary<string, int> _latest = new(StringComparer.Ordinal);
        Task _tail = Task.CompletedTask;

        /// <param name="failed">Datei und Fehler, wenn das Schreiben scheitert.</param>
        public SettingsSaver(Action<string, Exception> failed) { _failed = failed; }

        /// <summary>
        /// Reiht das Schreiben ein; fertig, wenn dieser Stand geschrieben (oder von einem neueren abgelöst) ist. <paramref name="write"/> läuft
        /// auf dem Thread-Pool und darf nur einen Schnappschuss anfassen, den die Oberfläche nicht mehr ändert.
        /// </summary>
        public Task SaveAsync(string file, Action write)
        {
            int version = _latest.TryGetValue(file, out int v) ? v + 1 : 1;
            _latest[file] = version;
            Task task = RunAsync(_tail, file, version, write);
            _tail = task;
            return task;
        }

        async Task RunAsync(Task previous, string file, int version, Action write)
        {
            await previous;                            // wirft nie (siehe unten)
            if (_latest[file] != version) return;      // ein neuerer Stand folgt und wird geschrieben
            try
            {
                await Task.Run(write);
            }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: ein gescheitertes Speichern darf weder das Programm noch die folgenden Dateien aufhalten
                Trace.TraceError("Speichern von " + file + " scheiterte: " + ex);
                Report(file, ex);
            }
        }

        void Report(string file, Exception error)
        {
            try { _failed(file, error); }
            catch (Exception ex)
            {
                // die Meldung selbst scheiterte: protokolliert, die Reihe läuft weiter
                Trace.TraceError("Meldung zum Speichern von " + file + " scheiterte: " + ex);
            }
        }
    }
}
