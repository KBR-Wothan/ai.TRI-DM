using System.IO;

namespace Aitri
{
    public enum FsError
    {
        None, NotFound, AccessDenied, InUse, PathTooLong, DiskFull, AlreadyExists, InvalidName,
        NetworkUnreachable, NotEmpty, ReadOnlyMedia, Other,
        /// <summary>
        /// Das Laufwerk kann den Vorgang nicht (Windows: Fehler 1 „Unzulässige Funktion“, 50, 120) – typisch für Laufwerke eines virtuellen
        /// Dateisystems (Cloud-Einbindungen wie CloudMounter). Am Ende angefügt, damit die Zahlenwerte der anderen bleiben.
        /// </summary>
        NotSupported
    }

    /// <summary>Gemeinsame Bausteine für <see cref="FsError.NotSupported"/> (Plattform und Core erkennen dieselben Codes).</summary>
    public static class FsErrors
    {
        /// <summary>
        /// Win32-Codes, die „vom Laufwerk nicht unterstützt“ bedeuten: 1 (ERROR_INVALID_FUNCTION), 50 (ERROR_NOT_SUPPORTED), 120
        /// (ERROR_CALL_NOT_IMPLEMENTED). 87 (ERROR_INVALID_PARAMETER) bewusst nicht: zu allgemein, er meldet auch echte Fehler.
        /// </summary>
        public static bool IsNotSupportedCode(int win32) => win32 is 1 or 50 or 120;

        /// <summary>Win32-Code einer <see cref="IOException"/> (HRESULT 0x8007xxxx), sonst 0.</summary>
        public static int Win32Code(int hresult) => (hresult & unchecked((int)0xFFFF0000)) == unchecked((int)0x80070000) ? hresult & 0xFFFF : 0;

        /// <summary>
        /// Neutrale, übersetzte Meldung für <see cref="FsError.NotSupported"/> statt „Unzulässige Funktion“ – für alle Stellen außer
        /// Kopieren/Verschieben (dort <see cref="CopyNotSupportedMessage"/>).
        /// </summary>
        public static string NotSupportedMessage(int code)
            => L.F("Funktion wird von diesem Laufwerk nicht unterstützt (Code {0})", code);

        /// <summary>Meldung beim Kopieren/Verschieben: nennt die typische Ursache (virtuelles oder Cloud-Laufwerk).</summary>
        public static string CopyNotSupportedMessage(int code)
            => L.F("Das Laufwerk unterstützt diesen Vorgang nicht (Code {0}) – etwa ein virtuelles oder Cloud-Laufwerk.", code);

        public static FsException NotSupported(string path, int code) => new(FsError.NotSupported, path, NotSupportedMessage(code)) { Code = code };
    }

    /// <summary>
    /// Fehler einer Dateisystemoperation. <see cref="Exception.Message"/> ist bereits übersetzt. Nicht versiegelt: Unterarten wie
    /// <see cref="PdfToolsUnavailableException"/> sind für alle, die nur <see cref="FsException"/> kennen, weiter ein Dateifehler.
    /// </summary>
    public class FsException(FsError error, string path, string message) : IOException(message)
    {
        public FsError Error { get; } = error;
        public string Path { get; } = path;

        /// <summary>Zusatzangabe für die Rückfrage (z. B. welcher Schritt des Kopierens scheiterte); null = keine.</summary>
        public string? Detail { get; init; }

        /// <summary>Fehlercode des Systems (Windows: Win32-Code), 0 = unbekannt.</summary>
        public int Code { get; init; }
    }
}
