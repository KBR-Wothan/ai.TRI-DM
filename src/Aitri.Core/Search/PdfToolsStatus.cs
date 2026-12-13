using System;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Ob die Werkzeuge der Texterkennung bereitliegen (<see cref="IPdfTools.Unavailable"/>), als Zwischenspeicher für die Oberfläche (F15):
    /// die Frage selbst legt einen Arbeitsordner an und löscht ihn wieder – nie auf dem UI-Thread. <see cref="RefreshAsync"/> fragt im
    /// Hintergrund (beim Start und wenn die Lückenliste aufgeht); <see cref="Known"/> und <see cref="Reason"/> lesen nur den Speicher.
    /// Der Auftrag fragt vor der Arbeit noch einmal selbst (<see cref="OcrIndexJob"/>).
    /// </summary>
    public sealed class PdfToolsStatus(IPdfTools pdf)
    {
        readonly object _lock = new();
        bool _known;
        string? _reason;

        /// <summary>Die Antwort ist da (bis dahin gilt „wird noch geprüft“).</summary>
        public bool Known
        {
            get { lock (_lock) return _known; }
        }

        /// <summary>Warum die Werkzeuge fehlen (übersetzt); null = bereit (nur sinnvoll, wenn <see cref="Known"/>).</summary>
        public string? Reason
        {
            get { lock (_lock) return _reason; }
        }

        /// <summary>Die Antwort hat sich geändert (aus einem Hintergrundthread).</summary>
        public event Action? Changed;

        /// <summary>Fragt im Hintergrund (Thread-Pool); fertig, wenn die Antwort gespeichert ist. Scheitert die Frage, gilt das als Grund.</summary>
        public Task RefreshAsync() => Task.Run(() =>
        {
            string? reason;
            try
            {
                reason = pdf.Unavailable();
            }
            catch (Exception e)
            {
                reason = L.F("Die Werkzeuge der Texterkennung lassen sich nicht prüfen: {0}", e.Message);
            }
            bool changed;
            lock (_lock)
            {
                changed = !_known || _reason != reason;
                _known = true;
                _reason = reason;
            }
            if (changed) Changed?.Invoke();
        });

        /// <summary>Der Grund für „nicht verfügbar“ aus dem Speicher: noch nicht geprüft oder <see cref="Reason"/>; null = bereit.</summary>
        public string? WhyNot()
        {
            lock (_lock) return !_known ? L.T("Die Werkzeuge der Texterkennung werden noch geprüft.") : _reason;
        }
    }
}
