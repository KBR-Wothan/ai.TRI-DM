using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

        // ==== Fix-Runde 1 (b) ====

        static CopyRequest ListProposal(string? baseDir, params string[] sources) => ListProposal(ListKind.Flat, baseDir, sources);

        static CopyRequest ListProposal(ListKind kind, string? baseDir, params string[] sources)
            => new(sources, Path.GetTempPath(), new CopyDefaults(), Move: false, StartNow: false, TargetSubdirs: sources.Select(_ => "").ToList(),
                FromList: true) { ListBaseDir = baseDir, FromListKind = kind };

        static string Line(CopyDialog dlg) => dlg.SourceText.Split('\n').Last();

        /// <summary>
        /// Die Zeile „aus …“ für Quellen aus einer Liste: liegen sie nicht in einem Ordner, „aus {Ausgangsordner} und Unterordnern“ (alle unter
        /// dem Ausgangsordner der Liste, z. B. flache Ansicht) bzw. „aus {n} Ordnern“; in einem Ordner wie bisher dieser Ordner. Auch auf Englisch.
        /// </summary>
        [AvaloniaTheory]
        [InlineData("de")]
        [InlineData("en")]
        public void CopyDialog_ListSources_SourceLine(string lang)
        {
            L.Init(lang);
            string a = Path.Combine(Root, "A", "x.pdf"), c = Path.Combine(Root, "B", "C", "y.pdf"), outside = Path.Combine(Path.GetTempPath(), "woanders", "z.pdf");

            var (dlg, w) = Show(ListProposal(Root, a, c));
            Assert.Equal(L.F("aus {0} und Unterordnern", Root), Line(dlg));
            w.Close();

            (dlg, w) = Show(ListProposal(null, a, c));   // Suche über mehrere Orte
            Assert.Equal(L.F("aus {0} Ordnern", 2), Line(dlg));
            w.Close();

            (dlg, w) = Show(ListProposal(Root, a, c, outside));   // ein Eintrag liegt (nach einem Verschieben) außerhalb
            Assert.Equal(L.F("aus {0} Ordnern", 3), Line(dlg));
            w.Close();

            (dlg, w) = Show(ListProposal(Root, a, Path.Combine(Root, "A", "w.pdf")));   // alle in einem Ordner
            Assert.Equal(L.F("aus {0}", Path.Combine(Root, "A")), Line(dlg));
            w.Close();

            if (lang == "en")
            {
                (dlg, w) = Show(ListProposal(Root, a, c));
                Assert.Equal("from " + Root + " and its subfolders", Line(dlg));
                w.Close();
            }
        }

        /// <summary>
        /// Stand 5: „aus {0} und Unterordnern“ gibt es nur in der flachen Ansicht; ein Suchergebnis (auch mit Ausgangsordner, alle Treffer darunter)
        /// sagt immer „aus {n} Ordnern“, ein Treffer-Ordner allein weiter „aus {Ordner}“.
        /// </summary>
        [AvaloniaFact]
        public void CopyDialog_SearchResult_SaysFolderCount_FlatSaysBaseAndSubfolders()
        {
            L.Init("de");
            string a = Path.Combine(Root, "A", "x.pdf"), c = Path.Combine(Root, "B", "C", "y.pdf");

            var (dlg, w) = Show(ListProposal(ListKind.Search, Root, a, c));
            Assert.Equal(L.F("aus {0} Ordnern", 2), Line(dlg));
            w.Close();

            (dlg, w) = Show(ListProposal(ListKind.Flat, Root, a, c));
            Assert.Equal(L.F("aus {0} und Unterordnern", Root), Line(dlg));
            w.Close();

            (dlg, w) = Show(ListProposal(ListKind.Search, Root, a, Path.Combine(Root, "A", "w.pdf")));
            Assert.Equal(L.F("aus {0}", Path.Combine(Root, "A")), Line(dlg));
            w.Close();
        }

        /// <summary>
        /// Relative Ziele: aus einer Liste vom Ausgangsordner der Liste aus (nicht vom Ordner der ersten Quelle); ohne Ausgangsordner (Suche
        /// über mehrere Orte) nur ein vollständiger Pfad, sonst ein Hinweis und der Dialog bleibt offen. Aus einem Ordner-Tab wie bisher.
        /// </summary>
        [AvaloniaFact]
        public void CopyDialog_ListSources_RelativeTarget()
        {
            string a = Path.Combine(Root, "A", "x.pdf"), c = Path.Combine(Root, "B", "C", "y.pdf");

            var (dlg, w) = Show(ListProposal(Root, c, a));
            dlg.TargetBox.Text = "Ziel";
            Assert.Equal(Path.Combine(Root, "Ziel"), Submit(dlg).TargetDir);
            w.Close();

            (dlg, w) = Show(ListProposal(null, c, a));
            foreach (string relative in new[] { "Ziel", Path.Combine("..", "Ziel"), Path.DirectorySeparatorChar + "Ziel" })
            {
                dlg.TargetBox.Text = relative;
                dlg.FindControl<Button>("QueueButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(dlg.Result.IsCompleted, relative);
                Assert.Equal(L.T("Die Liste stammt aus mehreren Orten – bitte einen vollständigen Zielordner angeben."), dlg.TargetErrorText);
            }
            string full = Path.Combine(Path.GetTempPath(), "Ziel");
            dlg.TargetBox.Text = full;
            Assert.Equal(full, Submit(dlg).TargetDir);
            w.Close();

            // Ordner-Tab: vom Ordner der Quellen aus
            (dlg, w) = Show(Proposal(fromList: false) with { Sources = [a] });
            dlg.TargetBox.Text = "Ziel";
            Assert.Equal(Path.Combine(Root, "A", "Ziel"), Submit(dlg).TargetDir);
            w.Close();
        }
    }
}
