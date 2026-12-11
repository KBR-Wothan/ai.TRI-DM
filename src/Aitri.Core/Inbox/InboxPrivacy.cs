namespace Aitri
{
    /// <summary>
    /// Der Text „Was gesendet wird“ des Belegeingangs (Konzept 5.9): im Job-Fenster dauerhaft sichtbar und in der Nachfrage vor dem ersten
    /// Lauf. „Lokal“ sagt er nur über <see cref="KiProviderConfig.StaysLocal"/> (als lokal eingerichtet und mit Adresse im eigenen Rechner
    /// bzw. Netz), nie nach <see cref="KiProviderConfig.IsLocal"/> allein. Reine Textarbeit.
    /// </summary>
    public static class InboxPrivacy
    {
        /// <summary>
        /// „An {Anbieter} gehen: Text der gescannten Dokumente (höchstens {N} Seiten) bzw. Seitenbilder, die Absenderliste, Ihre Hinweise für
        /// die KI, Namen und Ordnerpfade aus dem Archiv (relativ zur Wurzel). Darunter können Arztbriefe, Gehalts- und Steuerunterlagen sein.“ –
        /// ohne <paramref name="images"/> ohne „bzw. Seitenbilder“; mit <paramref name="staysLocal"/> (nur aus
        /// <see cref="KiProviderConfig.StaysLocal"/>) dahinter „{Anbieter} ist als lokal eingerichtet – die Daten bleiben im eigenen Rechner bzw.
        /// Netz.“
        /// </summary>
        public static string Describe(string providerName, bool staysLocal, int maxPages, bool images)
        {
            string name = providerName ?? "";
            string pages = maxPages == 1 ? L.T("höchstens 1 Seite") : L.F("höchstens {0} Seiten", maxPages);
            string text = images
                ? L.F("An {0} gehen: Text der gescannten Dokumente ({1}) bzw. Seitenbilder, die Absenderliste, Ihre Hinweise für die KI, Namen und Ordnerpfade aus dem Archiv (relativ zur Wurzel). Darunter können Arztbriefe, Gehalts- und Steuerunterlagen sein.", name, pages)
                : L.F("An {0} gehen: Text der gescannten Dokumente ({1}), die Absenderliste, Ihre Hinweise für die KI, Namen und Ordnerpfade aus dem Archiv (relativ zur Wurzel). Darunter können Arztbriefe, Gehalts- und Steuerunterlagen sein.", name, pages);
            return staysLocal ? text + " " + L.F("{0} ist als lokal eingerichtet – die Daten bleiben im eigenen Rechner bzw. Netz.", name) : text;
        }

        /// <summary>
        /// Wie <see cref="Describe(string, bool, int, bool)"/> für einen eingerichteten Anbieter: sein Name (ohne Namen die Id) und „lokal“ nur
        /// nach <see cref="KiProviderConfig.StaysLocal"/>.
        /// </summary>
        public static string Describe(KiProviderConfig provider, int maxPages, bool images)
        {
            System.ArgumentNullException.ThrowIfNull(provider);
            string name = string.IsNullOrWhiteSpace(provider.Name) ? provider.Id ?? "" : provider.Name;
            return Describe(name, provider.StaysLocal(), maxPages, images);
        }
    }
}
