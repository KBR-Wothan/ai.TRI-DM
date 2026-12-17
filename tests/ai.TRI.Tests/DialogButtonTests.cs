using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Aitri.Views;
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

        // ein leerer Einstellungsort für die Spiegel-Fenster (nur ihre Knöpfe zählen hier)
        static FakeTargetJobHost? _mirror;
        static FakeTargetJobHost Mirror => _mirror ??= new FakeTargetJobHost();
        static FakeTargetJobHost? _backup;
        static FakeTargetJobHost Backup => _backup ??= new FakeTargetJobHost(BackupJobDefinition.Art);

        static IEnumerable<Button> Buttons(Control root) => root.GetLogicalDescendants().OfType<Button>();

        /// <summary>Abbrechen-/Nein-Knopf (an <see cref="Button.IsCancel"/> erkannt, nicht am Namen): bleibt als Standardknopf neutral.</summary>
        static bool IsCancelRole(Button b) => b.IsCancel;

        static CopyDialog Copy(bool move, bool fromList = false)
        {
            var proposal = new CopyRequest(new List<string> { Path.Combine(Path.GetTempPath(), "x", "eins.txt") }, Path.GetTempPath(), new CopyDefaults(), Move: move, StartNow: false,
                TargetSubdirs: fromList ? new List<string> { "x" } : null, FromList: fromList);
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
                // aus einem Listen-Tab mit dem Schalter „Ordnerstruktur beibehalten“
                ("CopyDialog Kopieren aus Liste", Copy(move: false, fromList: true)),
                ("CopyDialog Verschieben aus Liste", Copy(move: true, fromList: true)),
                // Stand 5: Packen und Entpacken
                ("PackDialog", new PackDialog(new PackRequest([Path.Combine(Path.GetTempPath(), "x", "eins.txt")], Path.Combine(Path.GetTempPath(), "x"),
                    Path.Combine(Path.GetTempPath(), "eins.zip"), ZipCompression.Normal))),
                ("UnpackDialog", new UnpackDialog(new UnpackRequest([new UnpackSource(Path.Combine(Path.GetTempPath(), "Archiv.zip"),
                    Path.Combine(Path.GetTempPath(), "Archiv.zip"), null)], Path.GetTempPath(), IntoSubfolder: true), new FakePlatform().Fs)),
                ("UnpackDialog aus zip", new UnpackDialog(new UnpackRequest([new UnpackSource(Path.Combine(Path.GetTempPath(), "Archiv.zip"),
                    Path.Combine(Path.GetTempPath(), "Archiv.zip"), [1, 2])], Path.GetTempPath(), IntoSubfolder: false), new FakePlatform().Fs)),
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
                ("UpdateDialog", new UpdateDialog()),
                // Stand 4: Suche
                ("SearchDialog", new SearchDialog()),
                ("GapListDialog", new GapListDialog()),
                // Stand 3 (R50): dieselben Regeln
                ("JobWindow", new Aitri.Inbox.JobWindow()),
                ("SenderSeedDialog", new Aitri.Inbox.SenderSeedDialog()),
                ("LearnedWindow", new Aitri.Inbox.LearnedWindow()),
                ("InboxWindow", new Aitri.Inbox.InboxWindow()),
                // Stand 5: KI-Programme (MCP) und MCP-Verlauf (Überlagerungen aus Code)
                ("McpSettingsWindow", new McpSettingsWindow(new FakeMcpSettingsHost())),
                ("McpHistoryWindow", new McpHistoryWindow(new McpHistory(Path.Combine(Path.GetTempPath(), "aitri-kein-verlauf-" + Guid.NewGuid().ToString("N")),
                    () => DateTime.UtcNow), () => DateTime.UtcNow, _ => Task.FromResult<string?>(null))),
                ("ChecksumOpenDialog", new ChecksumOpenDialog("a.sha256")),
                // U4: Daten verteilen › Spiegeln
                ("TargetJobWindow", new TargetJobWindow(Mirror)),
                ("TargetJobDialog", new TargetJobDialog(null, Mirror)),
                ("AccountDialog", new AccountDialog(Mirror, null, [])),
                ("AccountsWindow", new AccountsWindow(Mirror)),
                // Stand 8: dieselben Fenster nach Art „sichern“
                ("TargetJobWindow sichern", new TargetJobWindow(Backup)),
                ("TargetJobDialog sichern", new TargetJobDialog(null, Backup)),
                // Stand 8, Task 10: Verschlüsselung
                ("EncryptedTargetDialog neu", new EncryptedTargetDialog()),
                ("EncryptedTargetDialog verbinden", new EncryptedTargetDialog(Backup.BackupFake!,
                    new JobTarget { Name = "x", Path = Path.Combine(Path.GetTempPath(), "x"), Store = TargetStore.Encrypted }, null)),
                ("EmergencySheetDialog", new EmergencySheetDialog(Backup.BackupFake!, Backup, Guid.NewGuid(), null)),
                ("PasswordChangeDialog", new PasswordChangeDialog(Backup.BackupFake!, new BackupJobDefinition { Name = "x" })),
                ("PasswordEntryDialog", new PasswordEntryDialog(Backup.BackupFake!, new BackupJobDefinition { Name = "x" })),
                // Stand 8, Task 11: Wiederherstellen
                ("RestoreDialog", new RestoreDialog(Backup)),
                // Stand 8, Task 12: Kopie holen aus dem Zielvergleich
                ("FetchDialog", new FetchDialog(new TargetCompareUiTests.FakeSource(Path.Combine(Path.GetTempPath(), "Quelle")), "Docs/a.txt", "")),
                // R4: Bestätigung vor dem ersten Lauf (ein Ziel bestätigbar, eines nicht)
                ("TargetConfirmDialog", new TargetConfirmDialog("NAS", [
                    new TargetPreview("a", "Platte", "0123456789abcdef", "in Ordnung", true, 1, 2, 1, ["Docs/alt.txt"], []),
                    new TargetPreview("b", "NAS", "fedcba9876543210", "Ziel nicht erreichbar", false, 0, 0, 0, [], [])])),
            };
            // alle Textpaare, mit denen das Programm Rückfragen stellt (Text aus dem Code, daher hier über L.T)
            (string, string)[] pairs =
            {
                ("Abbrechen und _beenden", "_Weiterlaufen lassen"), ("_Ausführen", "Abbrechen"), ("_Verwerfen und laden", "_Behalten"),
                ("_Ersetzen", "_Behalten"), ("_Entfernen", "_Behalten"), ("_Trotzdem", "Abbrechen"),
                // Stand 5: MCP
                ("MCP-Server _erlauben", "Abbrechen"), ("_Eintragen", "Abbrechen"), ("_Austragen", "Abbrechen"), ("Verlauf _leeren", "Abbrechen"),
                ("_Korrigieren", "_Nein"),
                // U4: Spiegel-Job löschen
                ("_Löschen", "B_ehalten"), ("Ab_melden", "B_ehalten"),
                // Stand 8: Ziel erst nach Rückfrage einrichten (Ruling T3)
                ("_Einrichten und sichern", "Abbrechen"),
            };
            foreach ((string yes, string no) in pairs)
            {
                list.Add(("ConfirmDialog " + yes + " (Nein ist Standard)", Confirm(L.T(yes), L.T(no), yesIsDefault: false)));
                list.Add(("ConfirmDialog " + yes + " (Ja ist Standard)", Confirm(L.T(yes), L.T(no), yesIsDefault: true)));
            }
            return list;
        }

        /// <summary>„…“ (Ordner wählen) und Bausteine wie „{Absender}“: ohne Buchstaben bzw. in geschweiften Klammern.</summary>
        static bool IsSymbolOrToken(string text)
            => text.Length > 0 && (!text.Any(char.IsLetter) || (text.StartsWith('{') && text.EndsWith('}')));

        [AvaloniaFact]
        public void DialogButtons_DefaultIsAccent_UnlessCancel()
        {
            foreach ((string name, Control dialog) in All())
                foreach (Button b in Buttons(dialog).Where(b => b.IsDefault))
                    Assert.True(b.Classes.Contains("accent") == !IsCancelRole(b), $"{name}: {b.Name} (Standardknopf)");
        }

        /// <summary>
        /// R50: Die Fenster aus Stand 3 folgen den Knopfregeln von 3.1 – Standardknopf in Akzentfarbe (Job-Fenster „Speichern“, Erstbefüllung
        /// „Übernehmen“, Gelernt „Schließen“), „Freigeben“ im Belegeingang in Akzentfarbe, „Schließen“ und „Einlesen abbrechen“ mit Zugriffstaste,
        /// „Abbrechen“ der Erstbefüllung als Abbrechen-Knopf. Auf Deutsch und Englisch.
        /// </summary>
        [AvaloniaTheory]
        [InlineData("de")]
        [InlineData("en")]
        public void Stand3Dialogs_ButtonRules(string lang)
        {
            L.Init(lang);
            var job = new Aitri.Inbox.JobWindow();
            Assert.True(job.SaveButton.IsDefault);
            Assert.Contains("accent", job.SaveButton.Classes);
            Assert.Equal(L.T("S_chließen"), job.CloseButton.Content);
            Assert.Contains('_', job.CancelReadButton.Content as string ?? "");
            var seed = new Aitri.Inbox.SenderSeedDialog();
            Assert.Contains("accent", seed.ApplyButton.Classes);
            Assert.True(seed.CancelButton.IsCancel);
            var learned = new Aitri.Inbox.LearnedWindow();
            Assert.Contains("accent", learned.CloseButton.Classes);
            Assert.Contains('_', learned.CloseButton.Content as string ?? "");
            Assert.Contains("accent", new Aitri.Inbox.InboxWindow().ApproveButton.Classes);
        }

        /// <summary>
        /// Rückfrage auf einer Prüfsummendatei: die Zugriffstasten von „Prüfen“ und „Öffnen“ stehen so im Hinweis („Alt+P/Ö“ bzw. „Alt+V/O“),
        /// und der Knopf sagt dasselbe wie der Hinweis – auf Deutsch und Englisch.
        /// </summary>
        [AvaloniaTheory]
        [InlineData("de", "Alt+P/Ö", "prüfen")]
        [InlineData("en", "Alt+V/O", "verify")]
        public void ChecksumOpenDialog_AccessKeysMatchHint(string lang, string keys, string verb)
        {
            L.Init(lang);
            var dialog = new ChecksumOpenDialog("a.sha256");
            static char Key(Button b)
            {
                string text = b.Content as string ?? "";
                int at = text.IndexOf('_');
                Assert.True(at >= 0 && at + 1 < text.Length, text);
                return char.ToUpper(text[at + 1], System.Globalization.CultureInfo.InvariantCulture);
            }
            string hint = dialog.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").Single(t => t.Contains("Alt+", StringComparison.Ordinal));
            Assert.Equal(keys, $"Alt+{Key(dialog.VerifyButton)}/{Key(dialog.OpenButton)}");
            Assert.Contains(keys, hint, StringComparison.Ordinal);
            Assert.Contains(verb, ((string)dialog.VerifyButton.Content!).Replace("_", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
            Assert.Contains(verb, hint, StringComparison.Ordinal);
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
                // alle sichtbaren Bedienelemente mit Zugriffstaste, auch Kästchen. Sichtbar heißt mit allen Vorfahren (ShownInDialog): ein
                // Knopf in einem ausgeblendeten Bereich (z. B. die Felder der KI-Quelle im Mehrfach-Umbenennen) kann gerade nicht mit einem
                // sichtbaren zusammenstoßen
                var visibleKeys = new List<char>();
                foreach (Button b in Buttons(dialog))
                {
                    string text = b.Content as string ?? "";
                    // Symbol- und Bausteinknöpfe („…“ neben einem Feld mit beschrifteter Taste, „{Absender}“) tragen keine Zugriffstaste
                    if (IsSymbolOrToken(text)) continue;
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
                    if (ShownInDialog(b)) visibleKeys.Add(key);
                }
                Assert.True(keys.Distinct().Count() == keys.Count, $"{lang} {name}: doppelte Zugriffstaste bei Knöpfen ({string.Join(" ", keys)})");
                Assert.True(visibleKeys.Distinct().Count() == visibleKeys.Count, $"{lang} {name}: doppelte Zugriffstaste ({string.Join(" ", visibleKeys)})");
            }

            // die Prüfung unterscheidet wirklich: im Mehrfach-Umbenennen ist der Bereich der KI-Quelle ausgeblendet, sein Knopf selbst nicht
            var rename = new MultiRenameDialog();
            Button fetch = rename.FindControl<Button>("FetchButton")!;
            Assert.True(fetch.IsVisible);
            Assert.False(ShownInDialog(fetch));
            Assert.True(ShownInDialog(rename.FindControl<Button>("ExecuteButton")!));
        }

        /// <summary>
        /// Sichtbar samt allen Vorfahren im Dialog. Nicht <c>IsEffectivelyVisible</c>: das folgt den Vorfahren erst, wenn der
        /// Dialog in einem Fenster hängt – hier wird er nur angelegt, nicht gezeigt.
        /// </summary>
        static bool ShownInDialog(Control c) => c.GetSelfAndLogicalAncestors().OfType<Control>().All(x => x.IsVisible);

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

        /// <summary>„Kopieren“ reiht in die Warteschlange ein (StartNow false), „Sofort starten“ startet gleich (StartNow true).</summary>
        [AvaloniaFact]
        public void CopyDialog_QueueButton_Queues_ParallelButton_StartsNow()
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
            // die Abfrage je Thema liest wirklich das Thema: eine bekannte Ressource ist hell und dunkel verschieden
            ISolidColorBrush Panel(Avalonia.Styling.ThemeVariant theme)
            {
                Assert.True(w.TryFindResource("AitriPanelBackground", theme, out object? v));
                return Assert.IsAssignableFrom<ISolidColorBrush>(v);
            }
            Assert.Equal(Color.Parse("#FFFFFF"), Panel(Avalonia.Styling.ThemeVariant.Light).Color);
            Assert.Equal(Color.Parse("#181818"), Panel(Avalonia.Styling.ThemeVariant.Dark).Color);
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
                Assert.True(d.CancelButton.IsCancel);
                Assert.Equal(permanent ? L.T("Abbrechen") : L.T("_Nein"), d.CancelButton.Content);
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
