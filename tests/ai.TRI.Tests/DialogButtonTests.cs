using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using Aitri.Dialogs;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Knöpfe der Dialoge (B7): der Standardknopf in Akzentfarbe (außer Abbrechen/Nein), unwiderrufliche Knöpfe in Rot, einheitliche
    /// Zugriffstasten (genau eine je Knopf, keine Klammerform, innerhalb eines Dialogs keine doppelt) und die Texte des Kopierdialogs.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class DialogButtonTests : IDisposable
    {
        public DialogButtonTests() => L.Init("de");
        public void Dispose() => L.Init(L.Detect());

        static IEnumerable<Button> Buttons(Control root) => root.GetLogicalDescendants().OfType<Button>();

        /// <summary>Abbrechen-/Nein-/Nicht-beginnen-Knopf: bleibt als Standardknopf neutral.</summary>
        static bool IsCancelRole(Button b)
        {
            string n = b.Name ?? "";
            return b.IsCancel || n.StartsWith("Cancel", StringComparison.Ordinal) || n.StartsWith("No", StringComparison.Ordinal) || n.StartsWith("DontStart", StringComparison.Ordinal);
        }

        static CopyDialog Copy(bool move)
        {
            var proposal = new CopyRequest(new List<string> { Path.Combine(Path.GetTempPath(), "x", "eins.txt") }, Path.GetTempPath(), new CopyDefaults(), Move: move, StartNow: false);
            return new CopyDialog(proposal, new FakePlatform().Fs, showHidden: false);
        }

        static ConfirmDialog Confirm(string yes, string no, bool yesIsDefault) => ConfirmDialog.Create("Frage?", yes, no, yesIsDefault);

        static DeleteDialog Delete(bool permanent, bool noRecycle)
            => new(new DeleteSummary(1, 0, 5, new[] { "a.txt" }), permanent, noRecycle);

        /// <summary>Alle Dialoge der Liste in allen Varianten, mit Namen für die Meldung (die Texte kommen in der aktuellen Sprache).</summary>
        static List<(string Name, Control Dialog)> All()
        {
            var list = new List<(string, Control)>
            {
                ("CopyDialog Kopieren", Copy(move: false)),
                ("CopyDialog Verschieben", Copy(move: true)),
                ("NameDialog", new NameDialog("Titel", "", _ => null)),
                ("PatternPrompt", new PatternPrompt("Titel", "*.txt")),
                ("ConflictDialog", new ConflictDialog()),
                ("DeleteDialog Papierkorb", Delete(permanent: false, noRecycle: false)),
                ("DeleteDialog endgültig", Delete(permanent: true, noRecycle: false)),
                ("DeleteDialog ohne Papierkorb", Delete(permanent: false, noRecycle: true)),
                ("MultiRenameDialog", new MultiRenameDialog()),
                ("ColumnsDialog", new ColumnsDialog(new[] { "Name" }, _ => { })),
                ("FavoritesDialog", new FavoritesDialog()),
                ("KiProviderDialog", new KiProviderDialog()),
                ("KeyMapWindow", new KeyMapWindow()),
                ("InfoDialog", new InfoDialog()),
            };
            // alle Textpaare, mit denen das Programm Rückfragen stellt (Text aus dem Code, daher hier über L.T)
            (string, string)[] pairs =
            {
                ("Abbrechen und _beenden", "_Weiterlaufen lassen"), ("_Ausführen", "Abbrechen"), ("_Verwerfen und laden", "_Behalten"),
                ("_Ersetzen", "_Behalten"), ("_Entfernen", "_Behalten"), ("_Trotzdem", "Abbrechen"),
            };
            foreach ((string yes, string no) in pairs)
            {
                list.Add(("ConfirmDialog " + yes + " (Nein ist Standard)", Confirm(L.T(yes), L.T(no), yesIsDefault: false)));
                list.Add(("ConfirmDialog " + yes + " (Ja ist Standard)", Confirm(L.T(yes), L.T(no), yesIsDefault: true)));
            }
            return list;
        }

        [AvaloniaFact]
        public void DialogButtons_DefaultIsAccent_UnlessCancel()
        {
            foreach ((string name, Control dialog) in All())
                foreach (Button b in Buttons(dialog).Where(b => b.IsDefault))
                    Assert.True(b.Classes.Contains("accent") == !IsCancelRole(b), $"{name}: {b.Name} (Standardknopf)");
        }

        [AvaloniaFact]
        public void DialogButtons_Destructive_HaveDanger()
        {
            Assert.Contains("danger", Delete(permanent: true, noRecycle: false).DeleteButton.Classes);
            Assert.Contains("danger", Delete(permanent: false, noRecycle: true).DeleteButton.Classes);
            Assert.DoesNotContain("danger", Delete(permanent: false, noRecycle: false).DeleteButton.Classes);   // Papierkorb lässt sich zurückholen
            var conflict = new ConflictDialog();
            Assert.Contains("danger", conflict.OverwriteButton.Classes);
            Assert.DoesNotContain("danger", conflict.SkipButton.Classes);
            Assert.DoesNotContain("danger", conflict.RenameButton.Classes);
        }

        [AvaloniaTheory]
        [InlineData("de")]
        [InlineData("en")]
        public void DialogButtons_AccessKeys_OnePerButton_Unique_NoParenthesisForm(string lang)
        {
            L.Init(lang);
            foreach ((string name, Control dialog) in All())
            {
                var keys = new List<char>();          // Knöpfe (auch die zunächst unsichtbaren)
                var visibleKeys = new List<char>();   // alle sichtbaren Bedienelemente mit Zugriffstaste, auch Kästchen
                foreach (Button b in Buttons(dialog))
                {
                    string text = b.Content as string ?? "";
                    int count = text.Count(c => c == '_');
                    bool toggle = b is Avalonia.Controls.Primitives.ToggleButton;
                    if (toggle) Assert.True(count <= 1, $"{lang} {name}: {text}");   // Kästchen/Wahlknöpfe: „(_KI)“ ist dort geduldet
                    else   // Knöpfe: genau eine Zugriffstaste, nie die Klammerform wie „Umbenennen (_R)“
                    {
                        Assert.True(text.Length > 0, $"{lang} {name}: {b.Name} ohne Text");
                        Assert.DoesNotContain("(_", text);
                        if (IsCancelRole(b)) { Assert.True(count <= 1, $"{lang} {name}: {text}"); if (text == L.T("Abbrechen")) Assert.Equal(0, count); }
                        else Assert.True(count == 1, $"{lang} {name}: „{text}“ braucht genau eine Zugriffstaste");
                    }
                    int at = text.IndexOf('_');
                    if (at < 0 || at + 1 >= text.Length) continue;
                    char key = char.ToLowerInvariant(text[at + 1]);
                    if (!toggle) keys.Add(key);
                    if (b.IsVisible) visibleKeys.Add(key);
                }
                Assert.True(keys.Distinct().Count() == keys.Count, $"{lang} {name}: doppelte Zugriffstaste bei Knöpfen ({string.Join(" ", keys)})");
                Assert.True(visibleKeys.Distinct().Count() == visibleKeys.Count, $"{lang} {name}: doppelte Zugriffstaste ({string.Join(" ", visibleKeys)})");
            }
        }

        [AvaloniaFact]
        public void CopyDialog_ButtonTexts_CopyAndStartNow()
        {
            CopyDialog copy = Copy(move: false);
            Assert.Equal("_Kopieren", copy.FindControl<Button>("QueueButton")!.Content);
            Assert.Equal("_Sofort starten", copy.FindControl<Button>("ParallelButton")!.Content);
            Assert.Contains("Kopieren reiht den Auftrag in die Warteschlange ein; Sofort starten läuft gleich und parallel zu anderen.", copy.HelpText);

            CopyDialog move = Copy(move: true);
            Assert.Equal("_Verschieben", move.FindControl<Button>("QueueButton")!.Content);
            Assert.Equal("_Sofort starten", move.FindControl<Button>("ParallelButton")!.Content);
            Assert.Contains("Verschieben reiht den Auftrag in die Warteschlange ein; Sofort starten läuft gleich und parallel zu anderen.", move.HelpText);
        }

        [AvaloniaFact]
        public void CopyDialog_Buttons_StillQueueAndParallel()
        {
            foreach (bool startNow in new[] { false, true })
            {
                CopyDialog dlg = Copy(move: false);
                var w = new Window { Width = 800, Height = 500, Content = dlg };
                w.Show();
                Pump.Until(() => true);
                dlg.TargetBox.Text = Path.GetTempPath();
                dlg.FindControl<Button>(startNow ? "ParallelButton" : "QueueButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.True(dlg.Result.IsCompleted);
                CopyRequest? r = dlg.Result.Result as CopyRequest;
                Assert.NotNull(r);
                Assert.Equal(startNow, r!.StartNow);
                w.Close();
            }
        }


        static double Lum(Avalonia.Media.Color c)
        {
            static double Ch(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
        }

        /// <summary>Weiße Schrift auf dem Gefahr-Rot (Grund, Überfahren, Gedrückt) hat in beiden Themen mindestens 4,5:1 (WCAG AA).</summary>
        [AvaloniaFact]
        public void DangerBackground_WhiteText_ContrastAtLeast4_5_InBothThemes()
        {
            var w = new Window();
            foreach (Avalonia.Styling.ThemeVariant theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
                foreach (string key in new[] { "AitriDangerBackground", "AitriDangerBackgroundPointerOver", "AitriDangerBackgroundPressed" })
                {
                    Assert.True(w.TryFindResource(key, theme, out object? v), key);
                    var back = Assert.IsAssignableFrom<ISolidColorBrush>(v).Color;
                    double ratio = 1.05 / (Lum(back) + 0.05);
                    Assert.True(ratio >= 4.5, $"{theme} {key}: {ratio:0.00}:1");
                }
        }

        /// <summary>Endgültig löschen und ohne Papierkorb: „Abbrechen“ bzw. „Nein“ ist der Standardknopf, weder Akzent noch Gefahr (bewährt).</summary>
        [AvaloniaFact]
        public void DeleteDialog_Permanent_CancelIsNeutralDefault()
        {
            foreach ((bool permanent, bool noRecycle) in new[] { (true, false), (false, true) })
            {
                var d = new DeleteDialog(new DeleteSummary(1, 0, 5, new[] { "a.txt" }), permanent, noRecycle);
                Assert.True(d.CancelButton.IsDefault);
                Assert.DoesNotContain("accent", d.CancelButton.Classes);
                Assert.DoesNotContain("danger", d.CancelButton.Classes);
                Assert.False(d.DeleteButton.IsDefault);
                Assert.Equal(permanent ? "Abbrechen" : "_Nein", d.CancelButton.Content);
            }
        }
        /// <summary>Rot (Gefahr) und Akzent (Hauptknopf) kommen wirklich in der Darstellung an: Hintergrund der Knopffläche.</summary>
        [AvaloniaFact]
        public void DangerAndAccent_PaintBackground()
        {
            var danger = new Button { Content = "x", Width = 120, Height = 32 };
            danger.Classes.Add("danger");
            var accent = new Button { Content = "x", Width = 120, Height = 32 };
            accent.Classes.Add("accent");
            var plain = new Button { Content = "x", Width = 120, Height = 32 };
            var panel = new StackPanel();
            panel.Children.Add(danger);
            panel.Children.Add(accent);
            panel.Children.Add(plain);
            var w = new Window { Width = 400, Height = 300, Content = panel };
            w.Show();
            Pump.Until(() => true);
            static IBrush? Back(Button b) => b.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter").Background;
            var dangerBrush = Assert.IsAssignableFrom<ISolidColorBrush>(Back(danger));
            Assert.Equal(Color.Parse("#C42B1C"), dangerBrush.Color);
            var accentBrush = Assert.IsAssignableFrom<ISolidColorBrush>(Back(accent));
            Assert.NotEqual(Back(plain) is ISolidColorBrush p ? p.Color : default, accentBrush.Color);
            Assert.Equal(Colors.White, Assert.IsAssignableFrom<ISolidColorBrush>(danger.GetVisualDescendants().OfType<ContentPresenter>().First(p2 => p2.Name == "PART_ContentPresenter").Foreground).Color);
            w.Close();
        }
    }
}
