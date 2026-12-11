using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Xunit;

namespace Aitri.Platform.Windows.Tests
{
    public class SystemIntegrationTests
    {
        readonly WinSystemIntegration sys = new();

        [Fact]
        public void Autostart_SetGetRemove()
        {
            string name = "ai.TRI-test-" + Guid.NewGuid().ToString("N");
            try
            {
                Assert.False(sys.GetAutostart(name));
                sys.SetAutostart(name, "\"C:\\Programme\\aitri.exe\" --tray --autostart");
                Assert.True(sys.GetAutostart(name));
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                    Assert.Equal("\"C:\\Programme\\aitri.exe\" --tray --autostart", k!.GetValue(name) as string);
                sys.SetAutostart(name, null);
                Assert.False(sys.GetAutostart(name));
                sys.SetAutostart(name, null);   // Entfernen eines fehlenden Eintrags ist kein Fehler
            }
            finally
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                k?.DeleteValue(name, false);
            }
        }

        [Fact]
        public void ToUnc_LocalAndUnc_Unchanged()
        {
            string local = Path.Combine(Path.GetTempPath(), "x.txt");
            Assert.Equal(local, sys.ToUncPath(local));
            Assert.Equal(@"\\server\share\dir\a.pdf", sys.ToUncPath(@"\\server\share\dir\a.pdf"));
            Assert.Equal(@"Relativ\a.pdf", sys.ToUncPath(@"Relativ\a.pdf"));
        }

        [Fact]
        public void ToUnc_MappedDrive_Resolved()
        {
            var net = DriveInfo.GetDrives().FirstOrDefault(d => d.DriveType == DriveType.Network);
            if (net == null) { Assert.Skip("Kein Netzlaufwerk verbunden"); return; }
            string unc = sys.ToUncPath(net.RootDirectory.FullName);
            Assert.StartsWith(@"\\", unc);
            string sub = sys.ToUncPath(Path.Combine(net.RootDirectory.FullName, "abc", "d.txt"));
            Assert.StartsWith(@"\\", sub);
            Assert.EndsWith(@"abc\d.txt", sub);
        }
    }

    /// <summary>
    /// <see cref="WinSystemIntegration.StartProgram"/> (Infobereich startet ai.TRI mit <c>--inbox</c>, während Läufe Hilfsprozesse starten): ohne
    /// Shell vererbt der Start alle vererbbaren Griffe – deshalb unter <see cref="WinProcessLauncher.StartLock"/>. Echte Kindprozesse (cmd.exe ohne
    /// Fenster); allein in der Sammlung der Hilfsprozesse, weil die Gegenprobe ohne Sperre startet und sonst Leitungen anderer Tests erben könnte.
    /// </summary>
    [Collection(ProcessLauncherCollection.Name)]
    public class StartProgramTests
    {
        static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");

        /// <summary>Läuft gut 2 s, ohne Fenster und ohne Ausgabe.</summary>
        static readonly string[] Waiting = ["/c", "ping -n 3 127.0.0.1 >nul"];

        static CancellationToken Ct => TestContext.Current.CancellationToken;

        /// <summary>
        /// Eine vererbbare Leitung, die – wie beim Start eines Hilfsprozesses – unter der Sperre entsteht und vor ihrem Ende wieder zu ist, bekommt
        /// das neue Programm nie: StartProgram wartet auf die Sperre, und das Ende der Ausgabe kommt sofort, obwohl das Programm noch läuft.
        /// Gegenprobe: ein Start ohne Sperre, während die Leitung offen ist, hält sie bis zu seinem Ende (so würde ein Lauf hängen).
        /// </summary>
        [Fact]
        public void StartProgram_WaitsForHelperStart_ChildInheritsNoHelperPipe()
        {
            using (var open = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable))
            {
                var psi = new ProcessStartInfo(Cmd) { UseShellExecute = false, CreateNoWindow = true };
                foreach (string a in Waiting) psi.ArgumentList.Add(a);
                using Process child = Process.Start(psi)!;
                open.DisposeLocalCopyOfClientHandle();
                var sw = Stopwatch.StartNew();
                Assert.Equal(-1, open.ReadByte());   // das Kind hält die geerbte Leitung: Dateiende erst mit seinem Ende
                Assert.True(sw.Elapsed > TimeSpan.FromSeconds(1), sw.Elapsed.ToString());
                child.WaitForExit(30000);
            }

            var sys = new WinSystemIntegration();
            AnonymousPipeServerStream helper;
            Task started;
            lock (WinProcessLauncher.StartLock)
            {
                helper = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
                started = Task.Run(() => sys.StartProgram(Cmd, Waiting), Ct);
                Assert.False(started.Wait(300, Ct));   // wartet, bis der „Hilfsprozess“ seine Leitungen hat
                helper.DisposeLocalCopyOfClientHandle();
            }
            using (helper)
            {
                Assert.True(started.Wait(TimeSpan.FromSeconds(30), Ct));
                var sw = Stopwatch.StartNew();
                Assert.Equal(-1, helper.ReadByte());   // nichts geerbt: sofort Dateiende, obwohl das neue Programm noch läuft
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), sw.Elapsed.ToString());
            }
        }

        [Fact]
        public void StartProgram_Missing_FsException()
        {
            string missing = Path.Combine(Path.GetTempPath(), "aitri-gibt-es-nicht-" + Guid.NewGuid().ToString("N"), "ai.TRI.exe");
            Assert.Throws<FsException>(() => new WinSystemIntegration().StartProgram(missing, ["--inbox", "Belege privat"]));
        }
    }
}
