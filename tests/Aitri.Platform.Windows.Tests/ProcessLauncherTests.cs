using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Platform.Windows.Tests
{
    /// <summary>Allein (nie parallel zu anderen Tests): gemessen wird, wie viel der ganze Testprozess anlegt.</summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class ProcessLauncherCollection
    {
        public const string Name = "Hilfsprozesse (Speichermessung)";
    }

    /// <summary>Hilfsprozesse mit Grenzen (<see cref="WinProcessLauncher"/>).</summary>
    [Collection(ProcessLauncherCollection.Name)]
    public class ProcessLauncherTests
    {
        /// <summary>
        /// Ein Kindprozess schreibt 64 MB Fehlerausgabe ohne Zeilenumbruch: sie wird gelesen (das Kind läuft durch, statt an der vollen Leitung
        /// zu hängen) und als Rohbytes verworfen. Zeilenweise gelesen sammelte ai.TRI die ganze „Zeile“ im Speicher (≥ 128 MB als Text).
        /// </summary>
        [Fact]
        public async Task StandardError_HugeLineWithoutBreak_DrainedWithoutGrowing()
        {
            using var t = new TempDir();
            string big = t.P("ohne-umbruch.txt");
            using (FileStream f = File.Create(big))
            {
                byte[] block = new byte[1 << 20];
                Array.Fill(block, (byte)'x');
                for (int i = 0; i < 64; i++) f.Write(block);
            }
            string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            long before = GC.GetTotalAllocatedBytes(precise: true);

            // „type Datei 1>&2“: die ganze Datei auf die Fehlerausgabe (die Argumente einzeln, damit cmd keine Anführungszeichen umdeuten muss)
            using ILimitedProcess p = new WinProcessLauncher().Start(cmd, ["/d", "/c", "type", big, "1>&2"], new ProcessLimits(256L << 20));
            p.Input.Dispose();
            int exit = await p.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

            long allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
            Assert.Equal(0, exit);
            Assert.True(allocated < 16L << 20, $"angelegt: {allocated >> 20} MB");
        }
    }
}
