namespace Aitri
{
    /// <summary>
    /// Wie aus dem Inhalt benannt wird – gemeinsam für „Namen aus dem Inhalt“ im Mehrfach-Umbenennen und den Belegeingang (Stand 3: je Job ein
    /// eigenes Profil): Vorlage mit Bausteinen (<see cref="NamingTemplate"/>), Hinweise für die KI (Freitext), höchstens so viele Seiten lesen,
    /// höchstens so viele Zeichen im fertigen Namen (mit Endung) und ob bei fehlendem Text Seitenbilder gesendet werden. Gespeichert in
    /// naming.json (<see cref="NamingStore"/>).
    /// </summary>
    public sealed class NamingProfile
    {
        public string Template = "{Absender} - {Betreff} - {Datum:yyMMdd}";
        public string Hints = "";
        public int MaxPages = 5;
        public int MaxNameLength = 120;
        public bool ImagesIfNoText = true;

        /// <summary>Grenzen für <see cref="MaxPages"/> und <see cref="MaxNameLength"/> (eine von Hand bearbeitete Datei wird darauf gebracht).</summary>
        public const int MinPages = 1, MaxPagesLimit = 50, MinNameLength = 20, MaxNameLengthLimit = 255;

        public NamingProfile Clone() => (NamingProfile)MemberwiseClone();
    }
}
