using System.Collections.Generic;
using System.Threading;

namespace Aitri
{
    /// <summary>
    /// Die Namenssuche von Everything (Konzept 5.3, Hauptkonzept 5.11), wenn installiert und gestartet: beantwortet reine Namenssuchen an Orten
    /// ohne Index sofort; die Inhaltssuche prüft dann nur diese Treffer. Nur über die Plattform (Windows); ohne Everything geht alles, nur
    /// langsamer.
    /// </summary>
    public interface IEverything
    {
        /// <summary>Läuft Everything gerade (und antwortet)? Darf das System fragen: nicht auf dem UI-Thread.</summary>
        bool IsRunning();

        /// <summary>
        /// Volle Pfade der Dateien und Ordner, deren Name <paramref name="pattern"/> erfüllt (Muster mit <c>*</c>/<c>?</c>, ohne Groß/Klein), in
        /// <paramref name="scopes"/> samt Unterordnern.
        /// </summary>
        IAsyncEnumerable<string> FindNamesAsync(string pattern, IReadOnlyList<string> scopes, CancellationToken ct);
    }
}
