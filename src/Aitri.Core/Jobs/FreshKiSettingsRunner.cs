using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Für Prozesse, die lange laufen (Infobereich): liest vor jedem Lauf die KI-Einstellungen (<see cref="KiSettings.FileName"/>) neu und gibt sie
    /// dem KI-Dienst (<see cref="KiService.UpdateSettings"/>), dann führt <paramref name="inner"/> aus – im Fenster geänderte Anbieter, Routen,
    /// Modelle und Limits gelten so ab dem nächsten Lauf (Konzept 5.1), ein laufender Lauf behält seine Momentaufnahme (nachgeladen wird nur zu
    /// Beginn; der <see cref="JobHost"/> führt nacheinander aus). Neu ausgewertet wird, wenn sich der Inhalt der Datei geändert hat – eine kaputte
    /// Datei sichert der <see cref="SettingsStore"/> so nur einmal, nicht bei jedem Lauf; sie gilt dann wie beim Start als leer (keine KI). Ist
    /// die Datei gerade nicht lesbar (gesperrt), bleiben die bisherigen Einstellungen. Liest beim Anlegen den jetzigen Inhalt als Ausgangsstand
    /// (der Dienst wurde eben daraus gebaut). Dateizugriffe auf dem Thread des Laufs (nie dem UI-Thread).
    /// </summary>
    public sealed class FreshKiSettingsRunner : IJobRunner
    {
        readonly IJobRunner _inner;
        readonly KiService _ki;
        readonly SettingsStore _store;
        readonly object _sync = new();
        string? _loadedText;

        public FreshKiSettingsRunner(IJobRunner inner, KiService ki, SettingsStore store)
        {
            ArgumentNullException.ThrowIfNull(inner);
            ArgumentNullException.ThrowIfNull(ki);
            ArgumentNullException.ThrowIfNull(store);
            _inner = inner;
            _ki = ki;
            _store = store;
            _loadedText = ReadText();
        }

        public string Kind => _inner.Kind;

        public Task<RunResult> RunAsync(JobDefinition job, RunReason reason, CancellationToken ct)
        {
            Refresh();
            return _inner.RunAsync(job, reason, ct);
        }

        /// <summary>Lädt ki.json neu, wenn sich ihr Inhalt seit dem letzten Laden geändert hat.</summary>
        void Refresh()
        {
            lock (_sync)
            {
                string? text = ReadText();
                if (text != null && string.Equals(text, _loadedText, StringComparison.Ordinal)) return;
                KiSettings loaded = _store.Load<KiSettings>(KiSettings.FileName);
                if (_store.Unreadable.Contains(KiSettings.FileName))
                {
                    Trace.TraceWarning(@"FreshKiSettingsRunner: ki.json not readable, keeping the previous settings");
                    return;   // nächster Lauf versucht es wieder
                }
                _ki.UpdateSettings(loaded.Clone());
                _loadedText = text;
            }
        }

        /// <summary>
        /// Inhalt der Datei (null: fehlt oder gerade nicht lesbar). Gelesen mit Freigabe für Schreiben und Löschen, damit das atomare Ersetzen
        /// durch das Fenster nicht an diesem Leser scheitert.
        /// </summary>
        string? ReadText()
        {
            string path = Path.Combine(_store.Place.Dir, KiSettings.FileName);
            try
            {
                if (!File.Exists(path)) return null;
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var r = new StreamReader(fs);
                return r.ReadToEnd();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
