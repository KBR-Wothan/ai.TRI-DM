using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.Versioning;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Arbeitsordner der Hilfsprozesse (<see cref="WorkDirs"/>): Löschen folgt nie einer Verknüpfung. Legt ein (übernommener) Hilfsprozess im
    /// Arbeitsordner eine Junction auf Daten des Nutzers an, entfernt <see cref="WorkDirs.Delete"/> nur die Verknüpfung – das Ziel bleibt samt
    /// Inhalt und Attributen, auch auf dem zweiten Weg (schreibgeschützte Dateien im Arbeitsordner). Echte Junction (mklink /J, geht ohne
    /// Administratorrechte) in einem Temp-Ordner.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class WorkDirsTests
    {
        /// <summary>Ordnerverzweigung (Junction) – geht ohne Administratorrechte.</summary>
        static void Junction(string link, string target)
        {
            var psi = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            Assert.True(p.ExitCode == 0 && Directory.Exists(link), "mklink /J fehlgeschlagen: " + output);
        }

        /// <summary>Minor 6: eine Junction im Arbeitsordner wird entfernt, nie verfolgt – mit und ohne schreibgeschützte Dateien darin.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Delete_JunctionInWorkDir_RemovesLinkOnly_TargetIntact(bool readOnlyInWorkDir)
        {
            using var t = new TempTree("aitri-workdirs-");
            string target = t.Dir("Nutzerdaten");
            string precious = t.File("Nutzerdaten/wichtig.txt", "bleibt");
            string guarded = t.File("Nutzerdaten/Unterordner/schreibgeschützt.txt", "bleibt auch");
            File.SetAttributes(guarded, FileAttributes.ReadOnly);
            string name = WorkDirs.NewName();
            string work = t.Dir(name);
            string own = t.File(name + "/eigene.txt", "weg damit");
            if (readOnlyInWorkDir) File.SetAttributes(own, FileAttributes.ReadOnly);   // erzwingt den zweiten Weg (Schreibschutz aufheben)
            Junction(Path.Combine(work, "verknuepfung"), target);

            Assert.True(WorkDirs.Delete(work));

            Assert.False(Directory.Exists(work));
            Assert.Equal("bleibt", File.ReadAllText(precious));
            Assert.Equal("bleibt auch", File.ReadAllText(guarded));
            Assert.True((File.GetAttributes(guarded) & FileAttributes.ReadOnly) != 0, "Schreibschutz im Ziel verändert");
            File.SetAttributes(guarded, FileAttributes.Normal);   // damit der Temp-Ordner sich wieder löschen lässt
        }
    }
}
