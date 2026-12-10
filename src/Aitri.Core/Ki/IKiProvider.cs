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

        /// <summary>Kleinste Probeanfrage: null = in Ordnung, sonst die übersetzte Meldung.</summary>
        Task<string?> TestAsync(string model, CancellationToken ct);
    }
}
