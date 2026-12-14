using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>
    /// Der eingebaute Selbsttest des früheren ArchiveManagers (Ideenspeicher, KI-Kürzung, Vorschläge zusammenführen, Abkürzungen) als
    /// xUnit-Test: hält das Verhalten des Prüfkerns fest, bevor er an ai.TRI angebunden wird (Plan U1). Ein Fehlschlag zeigt alle Zeilen
    /// mit „FEHLER“.
    /// </summary>
    [Collection("BackupPaths")]
    public class SelfTestTests
    {
        [Theory]
        [InlineData("words")]
        [InlineData("ai")]
        [InlineData("merge")]
        [InlineData("abbr")]
        public void Area_HasNoFailures(string area)
        {
            string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aitri-selftest-" + area + "-" + System.Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                int failures = SelfTest.Run(area, file);
                string text = System.IO.File.ReadAllText(file);
                Assert.True(failures == 0, area + ": " + failures + " Fehler\n" + text);
                Assert.Contains("OK ", text);
            }
            finally { try { System.IO.File.Delete(file); } catch (System.IO.IOException) { } }
        }
    }
}
