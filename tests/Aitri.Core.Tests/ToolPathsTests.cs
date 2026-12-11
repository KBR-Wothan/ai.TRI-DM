using System;
using System.IO;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Ablageort der mitgelieferten Werkzeuge; die Umgebungsvariable wird gesetzt und danach wiederhergestellt.</summary>
    [Collection("ToolPathsEnvironment")]
    public class ToolPathsTests
    {
        const string Var = "AITRI_TESSERACT_DIR";

        static void WithVariable(string? value, Action body)
        {
            string? old = Environment.GetEnvironmentVariable(Var);
            Environment.SetEnvironmentVariable(Var, value);
            try { body(); } finally { Environment.SetEnvironmentVariable(Var, old); }
        }

        [Fact]
        public void DefaultLayout_UnderToolsTesseract()
        {
            WithVariable(null, () =>
            {
                string exeDir = Path.Combine(Path.GetTempPath(), "aitri-exe");
                string dir = Path.Combine(exeDir, "tools", "tesseract");
                Assert.Equal(dir, ToolPaths.TesseractDir(exeDir));
                Assert.Equal(Path.Combine(dir, OperatingSystem.IsWindows() ? "tesseract.exe" : "tesseract"), ToolPaths.TesseractExe(exeDir));
                Assert.Equal(Path.Combine(dir, "tessdata"), ToolPaths.TessdataDir(exeDir));
            });
        }

        [Fact]
        public void EnvironmentVariable_TakesPrecedence()
        {
            string custom = Path.Combine(Path.GetTempPath(), "aitri-custom-tess");
            WithVariable(custom, () =>
            {
                string exeDir = Path.Combine(Path.GetTempPath(), "aitri-exe");
                Assert.Equal(custom, ToolPaths.TesseractDir(exeDir));
                Assert.Equal(Path.Combine(custom, "tessdata"), ToolPaths.TessdataDir(exeDir));
                Assert.StartsWith(custom, ToolPaths.TesseractExe(exeDir));
            });
        }

        [Fact]
        public void EmptyVariable_UsesDefault()
        {
            WithVariable("  ", () =>
            {
                string exeDir = Path.Combine(Path.GetTempPath(), "aitri-exe");
                Assert.Equal(Path.Combine(exeDir, "tools", "tesseract"), ToolPaths.TesseractDir(exeDir));
            });
        }
    }
}
