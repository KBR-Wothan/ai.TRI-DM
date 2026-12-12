using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using Aitri.Dialogs;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Kopierdialog aus einem Listen-Tab (Konzept 5.1): der Schalter „Ordnerstruktur beibehalten“ erscheint nur dort, ist aus und per
    /// Zugriffstaste bedienbar. Der Vorschlag bringt die Unterordner je Quelle mit (F24); ausgeschaltet liefert der Dialog keine
    /// (<see cref="CopyRequest.TargetSubdirs"/> null = flach), eingeschaltet die des Vorschlags.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class CopyDialogListTests : IDisposable
    {
        public CopyDialogListTests() => L.Init("de");
        public void Dispose() => L.Init(L.Detect());

        static readonly string Root = Path.Combine(Path.GetTempPath(), "aitri-ui-list");
        static readonly IReadOnlyList<string> Subdirs = ["A", Path.Combine("B", "C")];

        static CopyRequest Proposal(bool fromList, bool move = false)
            => new([Path.Combine(Root, "A", "x.pdf"), Path.Combine(Root, "B", "C", "y.pdf")], Path.GetTempPath(), new CopyDefaults(), Move: move,
                StartNow: false, TargetSubdirs: fromList ? Subdirs : null, FromList: fromList);

        static (CopyDialog Dialog, Window Window) Show(CopyRequest proposal)
        {
            var dlg = new CopyDialog(proposal, new FakePlatform().Fs, showHidden: false);
            var w = new Window { Width = 800, Height = 500, Content = dlg };
            w.Show();
            Pump.Until(() => true);
            return (dlg, w);
        }

        static CopyRequest Submit(CopyDialog dlg)
        {
            dlg.FindControl<Button>("QueueButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(dlg.Result.IsCompleted);
            return Assert.IsType<CopyRequest>(dlg.Result.Result);
        }

        [AvaloniaTheory]
        [InlineData(false)]
        [InlineData(true)]
        public void CopyDialog_ListTab_ShowsKeepStructureSwitch_DefaultOff(bool move)
        {
            // aus: flach – keine Unterordner, die Herkunft bleibt vermerkt
            var (dlg, w) = Show(Proposal(fromList: true, move));
            CheckBox box = dlg.KeepStructureBox;
            Assert.True(box.IsVisible);
            Assert.False(box.IsChecked);
            Assert.Equal("Ordnerstruktur _beibehalten", box.Content);
            CopyRequest flat = Submit(dlg);
            Assert.Null(flat.TargetSubdirs);
            Assert.True(flat.FromList);
            Assert.Equal(move, flat.Move);
            w.Close();

            // Alt+B schaltet ein: die Unterordner des Vorschlags, je Quelle
            (dlg, w) = Show(Proposal(fromList: true, move));
            Pump.Until(() => true);
            dlg.TargetBox.Focus();
            w.KeyPress(Key.B, RawInputModifiers.Alt, PhysicalKey.B, "b");
            w.KeyRelease(Key.B, RawInputModifiers.Alt, PhysicalKey.B, "b");
            Pump.Until(() => true);
            Assert.True(dlg.KeepStructureBox.IsChecked);
            CopyRequest keep = Submit(dlg);
            Assert.Equal(Subdirs, keep.TargetSubdirs);
            Assert.True(keep.FromList);
            Assert.Equal(Path.Combine(Path.GetTempPath(), "B", "C"), keep.TargetFor(1));
            w.Close();
        }

        [AvaloniaFact]
        public void CopyDialog_FolderTab_NoSwitch()
        {
            var (dlg, w) = Show(Proposal(fromList: false));
            Assert.False(dlg.KeepStructureBox.IsVisible);
            CopyRequest r = Submit(dlg);
            Assert.Null(r.TargetSubdirs);
            Assert.False(r.FromList);
            w.Close();
        }

        /// <summary>Der Schalter auch auf Englisch, mit eigener Zugriffstaste (die übrigen prüft DialogButtonTests für beide Sprachen).</summary>
        [AvaloniaFact]
        public void CopyDialog_ListTab_Switch_English()
        {
            L.Init("en");
            var (dlg, w) = Show(Proposal(fromList: true));
            Assert.Equal("Keep _folder structure", dlg.KeepStructureBox.Content);
            w.Close();
        }
    }
}
