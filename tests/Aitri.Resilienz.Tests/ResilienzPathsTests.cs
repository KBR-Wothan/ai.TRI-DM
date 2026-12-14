using System;
using System.IO;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>Alle Daten des Resilienz-Kerns liegen im Einstellungsordner von ai.TRI (seit U1): Pruefen\, Sicherung\, resilienz.ini.</summary>
    [Collection("BackupPaths")]
    public class ResilienzPathsTests
    {
        [Fact]
        public void SettingsDir_Set_AllBelowIt()
        {
            string dir = Path.Combine(Path.GetTempPath(), "aitri-paths-" + Guid.NewGuid().ToString("N"));
            string before = Environment.GetEnvironmentVariable(ResilienzPaths.CheckEnv);
            try
            {
                Environment.SetEnvironmentVariable(ResilienzPaths.CheckEnv, null);
                ResilienzPaths.SettingsDir = dir;
                Assert.Equal(dir, ResilienzPaths.Root);
                Assert.Equal(Path.Combine(dir, "Pruefen"), ResilienzPaths.Check);
                Assert.Equal(Path.Combine(dir, "Sicherung"), ResilienzPaths.Backup);
            }
            finally
            {
                ResilienzPaths.SettingsDir = null;
                Environment.SetEnvironmentVariable(ResilienzPaths.CheckEnv, before);
            }
        }

        [Fact]
        public void SettingsDir_Unset_AppDataAiTri()
        {
            Assert.Null(ResilienzPaths.SettingsDir);
            Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ai.TRI"), ResilienzPaths.Root);
        }

        [Fact]
        public void Settings_SaveWritesResilienzIniInDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "aitri-ini-" + Guid.NewGuid().ToString("N"));
            bool ro = Settings.ReadOnly;
            try
            {
                Settings.ReadOnly = false;
                Settings.Load(dir);
                Settings.Set("Probe", "1");
                Assert.True(Settings.Save());
                Assert.Contains("Probe=1", File.ReadAllText(Path.Combine(dir, Settings.FileName)));
            }
            finally
            {
                Settings.ReadOnly = ro;
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }
    }
}
