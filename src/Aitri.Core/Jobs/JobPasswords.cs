using System.Security.Cryptography;
using System.Text;

namespace Aitri
{
    /// <summary>Kennwörter verschlüsselter Ziele: erzeugen und eingegebene prüfen (übernommen aus ArchiveManager v1.9.0).</summary>
    public static class JobPasswords
    {
        /// <summary>32 Zeichen ohne I, O, 0, 1: gut lesbar und abzuschreiben.</summary>
        public const string Alphabet = @"ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

        const int Groups = 6, GroupLength = 5;   // 30 Zeichen zu je 5 Bit = 150 Bit
        /// <summary>Mindestlänge eines eingegebenen Kennworts.</summary>
        public const int MinLength = 12;

        /// <summary>Ein neues Kennwort: 6 Gruppen zu 5 Zeichen aus <see cref="Alphabet"/>, mit „-“ verbunden, aus dem Zufallsgenerator des Systems.</summary>
        public static string Generate()
        {
            var sb = new StringBuilder(Groups * (GroupLength + 1));
            for (int g = 0; g < Groups; g++)
            {
                if (g > 0) sb.Append('-');
                for (int i = 0; i < GroupLength; i++) sb.Append(Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Prüft ein eingegebenes Kennwort: was nicht stimmt (ohne das Kennwort selbst), sonst null. Verlangt mindestens <see cref="MinLength"/>
        /// Zeichen, keinen Leerraum am Anfang oder Ende (er fiele beim Abtippen nicht auf), keine Steuerzeichen und nur druckbares ASCII (Umlaute
        /// ließen sich an der Konsole von restic im Notfall nicht sicher eintippen).
        /// </summary>
        public static string? EntryError(string password)
        {
            if (password == null || password.Length < MinLength)
                return L.F("Das Kennwort muss mindestens {0} Zeichen lang sein.", MinLength);
            if (char.IsWhiteSpace(password[0]) || char.IsWhiteSpace(password[^1]))
                return L.T("Das Kennwort darf nicht mit einem Leerzeichen beginnen oder enden.");
            foreach (char c in password)
                if (char.IsControl(c)) return L.T("Das Kennwort darf keine Steuerzeichen enthalten.");
            foreach (char c in password)
                if (c > '~')
                    return L.T("Bitte nur Buchstaben ohne Umlaute, Ziffern und gängige Satzzeichen verwenden – sonst lässt sich das Kennwort im Notfall nicht sicher eintippen.");
            return null;
        }
    }
}
