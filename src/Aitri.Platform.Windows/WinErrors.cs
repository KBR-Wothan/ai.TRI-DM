using System.ComponentModel;
using System.Runtime.Versioning;

namespace Aitri.Platform.Windows
{
    /// <summary>Übersetzt Win32-Fehlercodes in <see cref="FsError"/> und eine verständliche, übersetzte Meldung.</summary>
    [SupportedOSPlatform("windows")]
    static class WinErrors
    {
        public static FsError ToFsError(int err) => err switch
        {
            2 or 3 => FsError.NotFound,
            5 => FsError.AccessDenied,
            19 => FsError.ReadOnlyMedia,
            32 or 33 => FsError.InUse,
            53 or 64 or 67 => FsError.NetworkUnreachable,
            80 or 183 => FsError.AlreadyExists,
            112 => FsError.DiskFull,
            123 => FsError.InvalidName,
            145 => FsError.NotEmpty,
            206 => FsError.PathTooLong,
            _ when FsErrors.IsNotSupportedCode(err) => FsError.NotSupported,
            _ => FsError.Other,
        };

        public static string Message(int err) => FsErrors.IsNotSupportedCode(err) ? FsErrors.NotSupportedMessage(err) : L.T(Raw(err));

        public static FsException Make(int err, string path) => new(ToFsError(err), path, Message(err)) { Code = err };

        // Deutsche Texte als Schlüssel für L.T (Fehlernummern ohne eigene Zeile: Text des Systems mit Code)
        static string Raw(int err)
        {
            switch (err)
            {
                case 2:
                case 3: return "Nicht (mehr) vorhanden";
                case 5: return "Zugriff verweigert (fehlende Berechtigung oder schreibgeschützt)";
                case 17: return "Ziel liegt auf einem anderen Laufwerk";
                case 19: return "Datenträger ist schreibgeschützt";
                case 32:
                case 33: return "Wird gerade von einem anderen Programm oder Benutzer verwendet";
                case 53:
                case 64:
                case 67: return "Netzwerkpfad nicht erreichbar";
                case 80:
                case 183: return "Am Ziel existiert bereits ein Element mit diesem Namen";
                case 112: return "Zu wenig freier Speicherplatz";
                case 123: return "Name ist auf diesem Dateisystem nicht zulässig";
                case 145: return "Ordner ist nicht leer";
                case 206: return "Pfad ist zu lang";
                case 1326: return "Anmeldung fehlgeschlagen (Benutzername/Kennwort)";
                default: return new Win32Exception(err).Message + " (Code " + err + ")";
            }
        }
    }
}
