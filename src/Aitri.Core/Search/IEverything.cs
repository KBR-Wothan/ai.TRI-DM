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
        /// Kennt Everything diesen Ordner (liegt er auf einem Laufwerk, das Everything erfasst – meist nur lokale NTFS-Laufwerke)? Nein: die
        /// Suche durchläuft den Ordner selbst – eine leere Antwort für einen unbekannten Ordner wäre still falsch. Darf das System fragen.
        /// </summary>
        bool Covers(string dir);

        /// <summary>
        /// Volle Pfade der Dateien und Ordner, deren Name <paramref name="pattern"/> erfüllt, in <paramref name="scopes"/> samt Unterordnern.
        /// <paramref name="pattern"/> ist <b>ein</b> Muster mit <c>*</c>/<c>?</c> (ohne Groß/Klein, ohne <c>;</c> – mehrere Muster fragt die Suche
        /// einzeln); alle übrigen Zeichen, auch Leerzeichen, sind wörtlich gemeint: die Umsetzung setzt das Muster für Everything in
        /// Anführungszeichen.
        /// </summary>
        IAsyncEnumerable<string> FindNamesAsync(string pattern, IReadOnlyList<string> scopes, CancellationToken ct);
    }
}
