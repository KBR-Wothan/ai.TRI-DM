using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;

namespace Aitri
{
    /// <summary>
    /// Fehlertexte rund um KI-Anfragen für Meldungen und Protokolle: was ein Anbieter oder das Netz meldet, kann Geheimes enthalten (Schlüssel,
    /// Adressen, Inhalte). Gezeigt bzw. protokolliert wird es nur über <see cref="For"/> – im Fenster (<c>KiUi</c>) wie in Läufen ohne Fenster.
    /// </summary>
    public static class KiSafeMessage
    {
        /// <summary>
        /// Meldung zu einer Ablehnung der KI: ein fester Text, mit der Kategorie des Anbieters nur, wenn sie ein schlichtes Kennwort ist
        /// (Buchstaben, Ziffern, „_“, „-“, „.“, höchstens 40 Zeichen). Nie der Text der Antwort – er kann Inhalt des Dokuments wiedergeben
        /// (Minor 15). Übersetzt.
        /// </summary>
        public static string Refused(string? category)
            => category is { Length: > 0 and <= 40 } c && c.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.')
                ? L.F("Die KI hat die Anfrage abgelehnt (Kategorie: {0}).", c)
                : L.T("Die KI hat die Anfrage abgelehnt.");

        /// <summary>
        /// Text einer Ausnahme für eine Meldung: bei bekannten Arten (Datei, Sperre, Ablage, Schutz, Netz, KI) ihre übersetzte Meldung, sonst nur
        /// die Art des Fehlers (ein unbekannter Text könnte Geheimes enthalten); ein bekannter Schlüssel <paramref name="secret"/> wird nie
        /// wiedergegeben.
        /// </summary>
        public static string For(Exception ex, string? secret)
        {
            ArgumentNullException.ThrowIfNull(ex);
            string text = ex is FsException or IOException or UnauthorizedAccessException or CryptographicException or HttpRequestException
                or KiBlockedException
                ? ex.Message
                : ex.GetType().Name;
            return Scrub(text, secret);
        }

        /// <summary>Entfernt einen bekannten Schlüssel aus einem Text.</summary>
        public static string Scrub(string text, string? secret)
            => string.IsNullOrEmpty(secret) ? text : text.Replace(secret, @"…", StringComparison.Ordinal);

        /// <summary>
        /// Trifft der Fehler jede weitere Anfrage eines Durchgangs genauso? Ja bei nicht eingerichtet/gesperrt (<see cref="KiBlockedException"/>),
        /// Netz und Zeitüberschreitung (ohne Status), Umleitung, abgelehntem Schlüssel oder fehlender Berechtigung, unbekanntem Modell bzw.
        /// falscher Adresse, Ratenlimit und Störung; nein bei einer Abweisung nur dieser Anfrage (z. B. 400, 413 – etwa ein zu großes Bild).
        /// </summary>
        public static bool StopsRun(Exception ex) => ex is KiBlockedException
            || ex is HttpRequestException h && (h.StatusCode is not { } s || (int)s is < 400 or 401 or 403 or 404 or 407 or 429 or >= 500);
    }
}
