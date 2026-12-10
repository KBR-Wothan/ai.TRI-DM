using System;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Ein KI-Anbieter (Anthropic, OpenAI-kompatibel, lokal). Aufgerufen wird er nur über <see cref="KiService"/>, der vorher die Zustimmung prüft
    /// und danach den Verbrauch bucht. Netz- und Anmeldefehler kommen als Ausnahme mit übersetzter Meldung.
    /// </summary>
    public interface IKiProvider
    {
        Task<KiResult> SendAsync(KiRequest r, string model, string effort, CancellationToken ct);

        /// <summary>
        /// Kleinste Probeanfrage: null = in Ordnung, sonst die übersetzte Meldung. Hat der Anbieter geantwortet, bekommt
        /// <paramref name="answered"/> das Modell, das geantwortet hat, und den Verbrauch – auch die Probe kostet und wird gebucht
        /// (<see cref="KiService.BookTest"/>); ohne Antwort (kein Schlüssel, Netz, Anmeldung) wird er nicht gerufen.
        /// </summary>
        Task<string?> TestAsync(string model, CancellationToken ct, Action<string, KiUsage>? answered = null);
    }
}
