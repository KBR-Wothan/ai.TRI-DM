using System;
using System.IO;
using System.Linq;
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
}
