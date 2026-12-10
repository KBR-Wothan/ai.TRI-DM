using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using Aitri.Dialogs;
using Aitri.Views;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Eingetippte Pfade (Pfadleiste, Kopierdialog): ein Laufwerk ohne Trennzeichen ("D:backup", "D:") meint die Wurzel des Laufwerks,
    /// "\Daten" die Wurzel des aktuellen Laufwerks – nie geht dabei ein Zeichen verloren ("D:backup" wurde früher zu "D:\ackup").
    /// </summary>
    public class PathInputTests
    {
        [Fact]
        public void Resolve_DriveWithoutSeparator_IsDriveRoot()
        {
            Assert.Equal(@"D:\backup", PathBar.Resolve("D:backup", @"C:\Daten"));
            Assert.Equal(@"D:\backup\x", PathBar.Resolve(@"D:backup\x\", @"C:\Daten"));
            Assert.Equal(@"D:\", PathBar.Resolve("D:", @"C:\Daten"));
            Assert.Equal(@"D:\neu", PathBar.Resolve(@"D:backup\..\neu", @"C:\Daten"));
            Assert.Equal(@"D:\backup", PathBar.Resolve("\"D:backup\"", @"C:\Daten"));
        }

        [Fact]
        public void Resolve_RootedWithoutDrive_UsesDriveOfCurrentFolder()
        {
            Assert.Equal(@"E:\Ablage", PathBar.Resolve(@"\Ablage", @"E:\Daten\Sich"));
            Assert.Equal(@"E:\", PathBar.Resolve(@"\", @"E:\Daten"));
            Assert.Equal(@"\\server\share\Ablage", PathBar.Resolve(@"\Ablage", @"\\server\share\x"));
        }

        [Fact]
        public void Resolve_RelativeAndAbsolute_Unchanged()
        {
            Assert.Equal(@"C:\Daten\sub", PathBar.Resolve("sub", @"C:\Daten"));
            Assert.Equal(@"C:\", PathBar.Resolve("..", @"C:\Daten"));
            Assert.Equal(@"C:\a\b", PathBar.Resolve(@"C:\a\.\b\", @"E:\x"));
            Assert.Equal(@"\\server\share\x", PathBar.Resolve(@"\\server\share\x\", @"E:\x"));
            Assert.Null(PathBar.Resolve("  ", @"E:\x"));
        }

        [Fact]
        public void CompletionQuery_DriveWithoutSeparator_SearchesDriveRoot()
        {
            Assert.True(PathBar.CompletionQuery("D:ba", out string dir, out string prefix));
            Assert.Equal((@"D:\", "ba"), (dir, prefix));
            Assert.True(PathBar.CompletionQuery("D:", out dir, out prefix));
            Assert.Equal((@"D:\", ""), (dir, prefix));
            Assert.True(PathBar.CompletionQuery(@"D:backup\Ar", out dir, out prefix));
            Assert.Equal((@"D:\backup", "Ar"), (dir, prefix));
            Assert.False(PathBar.CompletionQuery(@"\Daten", out _, out _));   // ohne Laufwerk: keine Vorschläge
        }

        /// <summary>Kopierdialog: Ziel "X:backup" (X = Laufwerk des Testordners) wird zu "X:\backup", nicht zu "X:\ackup".</summary>
        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void CopyDialog_TargetDriveWithoutSeparator_BecomesDriveRoot()
        {
            using var env = new TestEnv();
            string source = env.Folder("a", "eins.txt");
            string drive = env.Data.Substring(0, 2);
            var proposal = new CopyRequest(new List<string> { Path.Combine(source, "eins.txt") }, env.Data, new CopyDefaults(), Move: false, StartNow: false);
            var dlg = new CopyDialog(proposal, new FakePlatform().Fs, showHidden: false);
            var w = new Window { Width = 800, Height = 500, Content = dlg };
            w.Show();
            Pump.Until(() => true);

            dlg.TargetBox.Text = drive + "backup";
            dlg.FindControl<Button>("QueueButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => dlg.IsClosed);

            var request = Assert.IsType<CopyRequest>(dlg.Result.Result);
            Assert.Equal(drive + @"\backup", request.TargetDir);
            w.Close();
        }
    }
}
