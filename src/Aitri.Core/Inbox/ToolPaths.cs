using System;
using System.IO;

namespace Aitri
{
    /// <summary>
    /// Wo die mitgelieferten Werkzeuge liegen (Tesseract für den Belegeingang): <c>&lt;exeDir&gt;/tools/tesseract</c>.
    /// Die Umgebungsvariable <c>AITRI_TESSERACT_DIR</c> hat Vorrang (Tests, Entwicklung). Tesseract wird immer mit
    /// <c>--tessdata-dir</c> auf <see cref="TessdataDir"/> aufgerufen (kein eingebauter Pfad, kein TESSDATA_PREFIX) – relativ zu seinem
    /// Arbeitsordner, da es nur Pfade in der ANSI-Codepage verarbeitet (Ruling R19).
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

        public static string TesseractExe(string exeDir) => TesseractExeIn(TesseractDir(exeDir));

        public static string TessdataDir(string exeDir) => TessdataIn(TesseractDir(exeDir));

        /// <summary>Das Programm Tesseract im Tesseract-Ordner <paramref name="tesseractDir"/>.</summary>
        public static string TesseractExeIn(string tesseractDir)
            => Path.Combine(tesseractDir, OperatingSystem.IsWindows() ? @"tesseract.exe" : @"tesseract");

        /// <summary>Der Ordner der Sprachdaten im Tesseract-Ordner <paramref name="tesseractDir"/>.</summary>
        public static string TessdataIn(string tesseractDir) => Path.Combine(tesseractDir, @"tessdata");
    }
}
