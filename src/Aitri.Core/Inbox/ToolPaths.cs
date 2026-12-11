using System;
using System.IO;

namespace Aitri
{
    /// <summary>
    /// Wo die mitgelieferten Werkzeuge liegen (Tesseract für den Belegeingang): <c>&lt;exeDir&gt;/tools/tesseract</c>.
    /// Die Umgebungsvariable <c>AITRI_TESSERACT_DIR</c> hat Vorrang (Tests, Entwicklung). Tesseract wird immer mit
    /// <c>--tessdata-dir</c> <see cref="TessdataDir"/> aufgerufen (kein eingebauter Pfad, kein TESSDATA_PREFIX).
    /// </summary>
    public static class ToolPaths
    {
        /// <summary>Name der Umgebungsvariable, die den Tesseract-Ordner festlegt.</summary>
        public const string TesseractDirVariable = @"AITRI_TESSERACT_DIR";

        public static string TesseractDir(string exeDir)
        {
            string? overrideDir = Environment.GetEnvironmentVariable(TesseractDirVariable);
            if (!string.IsNullOrWhiteSpace(overrideDir)) return overrideDir;
            return Path.Combine(exeDir, @"tools", @"tesseract");
        }

        public static string TesseractExe(string exeDir) =>
            Path.Combine(TesseractDir(exeDir), OperatingSystem.IsWindows() ? @"tesseract.exe" : @"tesseract");

        public static string TessdataDir(string exeDir) => Path.Combine(TesseractDir(exeDir), @"tessdata");
    }
}
