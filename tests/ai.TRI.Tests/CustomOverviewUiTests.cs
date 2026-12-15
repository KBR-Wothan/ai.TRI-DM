using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using Aitri.Dialogs;
using Aitri.Reports;
using Aitri.Testing;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Eigene Übersichten in der Oberfläche (Konzept Stand 5, 5.5) durch das echte Hauptfenster: die Gruppe „Eigene Übersichten“ im
    /// Übersichtsfenster, Neu/Bearbeiten im Formular mit Vorschau, Kopieren, Umbenennen, Löschen, Strg+Z, Probleme oben, „inzwischen geändert“
    /// mit „Neu laden“, Prüfung im Formular, alles per Tastatur. Belegdaten und Übersichten im Einstellungsort der Testumgebung; der
    /// Papierkorb ist ein Ersatz-Ordner. Texte auf Deutsch, neutrale Testdaten.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class CustomOverviewUiTests : IDisposable
    {
        readonly TestEnv _env = new();
        readonly FakePlatform _platform = new();
        MainWindow? _main;
        string _settingsDir = "";

        public CustomOverviewUiTests() => L.Init("de");

        public void Dispose()
        {
            _main?.Close();
            L.Init(L.Detect());
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            _env.Dispose();
        }

        static DocField F(string name, string value) => new() { Name = name, Value = value, Certainty = Certainty.High, Page = 1, Excerpt = "Beleg" };

        string Pdf(string name) => Path.Combine(_env.Root, "Archiv", name);

        /// <summary>Hauptfenster mit drei Belegen: zwei Rechnungen (privat, Beispiel GmbH) und eine Gesundheitsrechnung (privat).</summary>
        MainWindow Open(params OverviewDef[] customs)
        {
            var s = new AppSettings { Language = "de" };
            s.Tools.Viewers.Add(new ToolRule { Extensions = "pdf", Program = Path.Combine(_env.Root, "Betrachter", "ansicht.exe"), Arguments = "%1" });
            _env.Store.Save(SettingsStore.SettingsFile, s);
            _platform.BinDir = Path.Combine(_env.Root, "Papierkorb");
            _platform.CanRecycleResult = true;
            AppRuntime rt = _env.Start(_platform, kiProviders: (_, _) => throw new InvalidOperationException("dieser Test sendet nie"));
            MainWindow w = App.CreateMainWindow(rt);
            _main = w;
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Until(() => w.StartJobs is { IsCompleted: true });
            _settingsDir = rt.Services.Jobs?.SettingsDir ?? throw new InvalidOperationException("Jobs");
            var docs = new DocStore(_settingsDir);
            var a = new DocData { Type = "rechnung", Client = "privat" };
            a.Fields.AddRange([F("belegdatum", "2025-03-01"), F("brutto", "119.00")]);
            docs.Save("aa01", Pdf("R-1043.pdf"), a, "Stadtwerke Musterstadt", "Belege");
            var b = new DocData { Type = "rechnung", Client = "Beispiel GmbH" };
            b.Fields.AddRange([F("belegdatum", "2026-02-10"), F("brutto", "50.00")]);
            docs.Save("aa02", Pdf("R-2044.pdf"), b, "Malerbetrieb Beispiel", "Belege");
            var c = new DocData { Type = "gesundheitsrechnung", Client = "privat" };
            c.Fields.AddRange([F("belegdatum", "2026-05-01"), F("brutto", "30.00")]);
            docs.Save("aa03", Pdf("R-3045.pdf"), c, "Praxis Musterstadt", "Belege");
            foreach (OverviewDef d in customs) Store().Save(d, null, "Test", null);
            return w;
        }

        /// <summary>Ein zweiter Speicher – wie ein anderer Prozess (Infobereich, MCP-Plan).</summary>
        OverviewStore Store() => new(_settingsDir, null);

        string Folder => Path.Combine(_settingsDir, OverviewStore.FolderName);

        static OverviewDef ListDef(string name, string description = "", params OverviewCondition[] filters) => new()
        {
            Name = name,
            Description = description,
            Layout = OverviewLayout.List,
            Columns = [OverviewFields.Datum, OverviewFields.Absender, OverviewFields.Betrag],
            Filters = [.. filters],
        };

        static OverviewWindow Overviews(MainWindow w)
        {
            _ = w.NewContext().Ui.OpenOverviewsAsync();
            OverviewWindow? ow = null;
            Pump.Until(() => (ow = w.OverviewWindow) is { Idle: true });
            return ow ?? throw new InvalidOperationException("Übersichtsfenster");
        }

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None, string? symbol = null)
        {
            w.KeyPress(key, mods, physical, symbol);
            if (w.IsVisible) w.KeyRelease(key, mods, physical, symbol);
            Pump.Until(() => true);
        }

        static void Alt(Window w, Key key, PhysicalKey physical, string symbol) => Press(w, key, physical, RawInputModifiers.Alt, symbol);

        static void Click(Button b)
        {
            Assert.True(b.IsEnabled && b.IsEffectivelyVisible, (b.Content as string) + " ist nicht bedienbar");
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => true);
        }

        static OverviewEditorWindow Editor(OverviewWindow ow)
        {
            OverviewEditorWindow? e = null;
            Pump.Until(() => (e = ow.Editor) is { Idle: true });
            return e ?? throw new InvalidOperationException("Formular");
        }

        static ConfirmDialog Confirm(Window owner)
        {
            ConfirmDialog? d = null;
            Pump.Until(() => (d = owner.OwnedWindows.OfType<ConfirmDialog>().FirstOrDefault(x => x.IsVisible)) != null);
            return d ?? throw new InvalidOperationException("Rückfrage");
        }

        static void Answer(ConfirmDialog d, bool yes)
        {
            Button b = d.FindControl<Button>(yes ? "YesButton" : "NoButton") ?? throw new InvalidOperationException("Knopf");
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => !d.IsVisible);
        }

        static void WaitIdle(OverviewWindow ow) => Pump.Until(() => ow.Idle);

        static IInputElement? Focused(Window w) => w.FocusManager?.GetFocusedElement();

        /// <summary>Die Texte der Tabelle (je Zeile die Zellen mit „|“).</summary>
        static List<string> Rows(ReportTable? t) => t == null ? [] : [.. t.Rows.Select(r => string.Join("|", r.Cells))];

        /// <summary>
        /// Zahleneingabe im Formular: in einer Kultur mit Dezimalkomma (de-DE) ist „1.234“ das Tausendertrennzeichen (1234) und „1.234,5“ = 1234.5;
        /// „1.5“ bleibt der Punkt der Datei, „40,5“ ein Dezimalkomma. In en-US bleibt alles wie bisher.
        /// </summary>
        [Theory]
        [InlineData("de-DE", "1.234", "1234")]
        [InlineData("de-DE", "1.234,5", "1234.5")]
        [InlineData("de-DE", "-1.234.567,50", "-1234567.50")]
        [InlineData("de-DE", "1.5", "1.5")]
        [InlineData("de-DE", "40,5", "40.5")]
        [InlineData("de-DE", "1.23", "1.23")]
        [InlineData("de-DE", "1234,50", "1234.50")]
        [InlineData("de-DE", "0.500", "0.500")]   // eine führende Null ist nie eine Tausendergruppe
        [InlineData("de-DE", "0.001", "0.001")]
        [InlineData("de-DE", "-0.500", "-0.500")]
        [InlineData("en-US", "1.234", "1.234")]
        [InlineData("en-US", "1.5", "1.5")]
        [InlineData("en-US", "40,5", "40.5")]
        public void Editor_NumberInput_ThousandsSeparatorByCulture(string culture, string input, string raw)
        {
            var before = System.Globalization.CultureInfo.CurrentCulture;
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(culture);
            try
            {
                Assert.Equal(raw, OverviewEditorWindow.RawForTest(OverviewFields.Betrag, input));
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = before;
            }
        }

        /// <summary>
        /// Öffnen und Speichern ohne Änderung lässt jeden gespeicherten Zahlenwert unverändert – auch mit Dezimalkomma (de-DE), wo „1.234“ beim
        /// Tippen 1234 heißt: „2.500“ aus der Datei (2,5) wird nicht 2500. Ein getipptes „2,500“ wird als 2.500 gespeichert und kommt beim
        /// nächsten Öffnen als derselbe Wert zurück (kein stilles 2500).
        /// </summary>
        [AvaloniaFact]
        public void Editor_StoredNumbers_RoundTripUnchanged_DecimalCommaCulture()
        {
            var before = System.Globalization.CultureInfo.CurrentCulture;
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            try
            {
                OverviewDef def = ListDef("Zahlen", "",
                    new OverviewCondition { Field = OverviewFields.Betrag, Op = FilterOp.Gt, Values = ["2.500"] },
                    new OverviewCondition { Field = OverviewFields.Betrag, Op = FilterOp.In, Values = ["1.234", "0.500", "1234.50", ".5", "+12.500"] },
                    new OverviewCondition { Field = OverviewFields.Betrag, Op = FilterOp.Between, Values = ["1.000", "12.500"] });
                MainWindow w = Open(def);
                OverviewWindow ow = Overviews(w);
                ow.SelectCustom("Zahlen");
                WaitIdle(ow);
                Click(ow.EditButton);
                OverviewEditorWindow ed = Editor(ow);
                Assert.False(ed.Dirty);
                Assert.Equal(["2.500"], ed.Current.Filters[0].Values);
                Assert.Equal(["1.234", "0.500", "1234.50", ".5", "+12.500"], ed.Current.Filters[1].Values);
                Assert.Equal(["1.000", "12.500"], ed.Current.Filters[2].Values);
                Assert.Equal("2,500", ed.FilterRows[0].Value.Text);   // in der Schreibweise, die auch gelesen wird

                // getippt „2,500“ (zweieinhalb): gespeichert als 2.500, beim nächsten Öffnen derselbe Wert
                ed.FilterRows[2].Value.Text = "2,500";
                Pump.Until(() => ed.Idle && ed.Dirty && ed.SaveButton.IsEnabled);
                Click(ed.SaveButton);
                Pump.Until(() => !ed.IsVisible);
                WaitIdle(ow);
                Assert.Equal(["2.500", "12.500"], Store().LoadAll().Single().Def!.Filters[2].Values);
                Click(ow.EditButton);
                ed = Editor(ow);
                Assert.False(ed.Dirty);
                Assert.Equal(["2.500", "12.500"], ed.Current.Filters[2].Values);
                Assert.Equal(["2.500"], ed.Current.Filters[0].Values);
                ed.Close();
                Pump.Until(() => !ed.IsVisible);
                ow.Close();
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = before;
            }
        }

        // ---------- Übersichtsfenster ----------

        /// <summary>Unter den eingebauten die Gruppe „Eigene Übersichten“: Kopf nicht wählbar, je Eintrag Name mit Beschreibung als Tooltip; ↓ springt über den Kopf.</summary>
        [AvaloniaFact]
        public void Window_CustomGroupListed_AfterBuiltins()
        {
            MainWindow w = Open(ListDef("Strom", "Nur Energie"), ListDef("Handwerker"));
            OverviewWindow ow = Overviews(w);

            int builtins = Aitri.Overviews.Kinds.Count;
            Assert.Equal(Aitri.Overviews.Kinds.Select(k => k.Name), ow.KindTexts.Take(builtins));
            Assert.Equal(["Eigene Übersichten", "Handwerker", "Strom"], ow.KindTexts.Skip(builtins));
            var items = ow.KindBox.Items.OfType<ComboBoxItem>().ToList();
            Assert.False(items[builtins].IsEnabled);                       // der Kopf ist nicht wählbar
            Assert.Equal("Nur Energie", ToolTip.GetTip(items[builtins + 2]));

            // per Tastatur: vom letzten eingebauten mit ↓ über den Kopf hinweg auf die erste eigene
            ow.KindBox.SelectedIndex = builtins - 1;
            WaitIdle(ow);
            ow.KindBox.Focus(NavigationMethod.Tab);
            Press(ow, Key.Down, PhysicalKey.ArrowDown);
            WaitIdle(ow);
            Assert.Equal("Handwerker", ow.CurrentCustomName);
            Assert.Equal(3, ow.Table?.Rows.Count(r => !r.Total));
            // der Kopf selbst gewählt (z. B. per Programm): die Wahl springt weiter, nie auf den Kopf
            ow.KindBox.SelectedIndex = builtins;
            WaitIdle(ow);
            Assert.NotEqual(builtins, ow.KindBox.SelectedIndex);
            ow.Close();
        }

        /// <summary>Eine nicht lesbare Datei steht als „… (nicht lesbar)“ mit Fehlertext oben und lässt sich (nur) löschen.</summary>
        [AvaloniaFact]
        public void Window_CorruptCustom_ShownWithError_Deletable()
        {
            MainWindow w = Open(ListDef("Strom"));
            File.WriteAllText(Path.Combine(Folder, "Kaputt.json"), "{ \"name\": \"Kaputt\", ");
            OverviewWindow ow = Overviews(w);

            Assert.Contains("Kaputt (nicht lesbar)", ow.KindTexts);
            ow.SelectCustom("Kaputt (nicht lesbar)");
            WaitIdle(ow);
            Assert.True(ow.ProblemsShown);
            Assert.Contains("lässt sich nicht lesen", ow.ProblemsText);
            Assert.Contains("keine gültige Übersicht", ow.ProblemsText);
            Assert.False(ow.ProblemsEditButton.IsVisible);
            Assert.False(ow.EditButton.IsEnabled);
            Assert.False(ow.RenameButton.IsEnabled);
            Assert.True(ow.DeleteButton.IsEnabled);

            Press(ow, Key.Delete, PhysicalKey.Delete);
            ConfirmDialog ask = Confirm(ow);
            Assert.Contains("„Kaputt (nicht lesbar)“ löschen", ask.Message);
            Answer(ask, yes: true);
            Pump.Until(() => ow.Idle && !ow.KindTexts.Contains("Kaputt (nicht lesbar)"));
            Assert.False(File.Exists(Path.Combine(Folder, "Kaputt.json")));
            Assert.Contains(_platform.Recycled, p => p.EndsWith("Kaputt.json", StringComparison.Ordinal));
            Assert.Equal("Strom", ow.CurrentCustomName);                    // die Nachbarin ist gewählt
            ow.Close();
        }

        /// <summary>Strg+N: Formular, Vorschau rechnet live (gedrosselt), Speichern legt an; die neue steht in der Gruppe und ist gewählt.</summary>
        [AvaloniaFact]
        public void New_Editor_LivePreview_Save_AppearsAndSelected()
        {
            MainWindow w = Open();
            OverviewWindow ow = Overviews(w);
            Assert.Contains("(noch keine – Strg+N: neu)", ow.KindTexts);

            Press(ow, Key.N, PhysicalKey.N, RawInputModifiers.Control, "n");
            OverviewEditorWindow ed = Editor(ow);
            Assert.Equal("Neue eigene Übersicht", ed.Heading);
            Assert.True(ed.NameBox.IsFocused);
            Assert.False(ed.SaveButton.IsEnabled);                         // ohne Namen gesperrt, mit Grund
            Assert.Contains("braucht einen Namen", ed.SaveReason);
            Assert.Equal(3, ed.PreviewTable?.Rows.Count(r => !r.Total));   // alle drei Belege

            // mehrere Änderungen kurz hintereinander: gerechnet wird gedrosselt, nicht je Tastendruck
            int runs = ed.PreviewRuns;
            ed.NameBox.Text = "R";
            ed.NameBox.Text = "Rechnungen privat";
            ed.ClientsBox.Text = "p";
            ed.ClientsBox.Text = "pri";
            ed.ClientsBox.Text = "privat";
            Pump.Until(() => ed.Idle && ed.PreviewTable?.Rows.Count(r => !r.Total) == 2);
            Assert.InRange(ed.PreviewRuns - runs, 1, 2);
            Assert.True(ed.SaveButton.IsEnabled);
            Assert.Equal("", ed.SaveReason);

            Click(ed.SaveButton);
            Pump.Until(() => !ed.IsVisible);
            Assert.NotNull(ed.Saved);
            Pump.Until(() => ow.Idle && ow.CurrentCustomName == "Rechnungen privat");
            Assert.Contains("Rechnungen privat", ow.KindTexts);
            Assert.DoesNotContain("(noch keine – Strg+N: neu)", ow.KindTexts);
            Assert.Equal(2, ow.Table?.Rows.Count(r => !r.Total));
            Assert.True(File.Exists(Path.Combine(Folder, "Rechnungen privat.json")));
            OverviewChange change = Assert.Single(Store().History());
            Assert.Equal((OverviewChangeKind.Created, "ai.TRI"), (change.Kind, change.Origin));
            Assert.Contains("„Rechnungen privat“ angelegt", ow.Status);
            ow.Close();
        }

        /// <summary>F4 öffnet die gewählte im Formular; den Filterwert ändern rechnet die Vorschau neu; Strg+S speichert.</summary>
        [AvaloniaFact]
        public void Edit_ChangeFilter_PreviewUpdates_Save()
        {
            MainWindow w = Open(ListDef("Handwerker", "", new OverviewCondition { Field = OverviewFields.Absender, Op = FilterOp.Contains, Values = ["Maler"] }));
            OverviewWindow ow = Overviews(w);
            ow.SelectCustom("Handwerker");
            WaitIdle(ow);
            Assert.Single(ow.Table?.Rows ?? [], r => !r.Total);

            Press(ow, Key.F4, PhysicalKey.F4);
            OverviewEditorWindow ed = Editor(ow);
            Assert.Equal("Eigene Übersicht „Handwerker“ bearbeiten", ed.Heading);
            var row = Assert.Single(ed.FilterRows);
            Assert.Equal(OverviewFields.Absender, OverviewEditorWindow.FieldOf(row.Field));
            Assert.Equal("Maler", row.Value.Text);
            Assert.Single(ed.PreviewTable?.Rows ?? [], r => !r.Total);
            Assert.False(ed.Dirty);

            row.Value.Text = "Musterstadt";
            Pump.Until(() => ed.Idle && ed.PreviewTable?.Rows.Count(r => !r.Total) == 2);
            Assert.True(ed.Dirty);
            Assert.All(ed.PreviewTable?.Rows.Where(r => !r.Total) ?? [], r => Assert.Contains("Musterstadt", r.Cells[1]));

            Press(ed, Key.S, PhysicalKey.S, RawInputModifiers.Control, "s");
            Pump.Until(() => !ed.IsVisible);
            Pump.Until(() => ow.Idle && ow.Table?.Rows.Count(r => !r.Total) == 2);
            Assert.Equal("Handwerker", ow.CurrentCustomName);
            Assert.Equal(["Musterstadt"], Store().LoadAll().Single().Def?.Filters.Single().Values);
            ow.Close();
        }

        /// <summary>Strg+D auf „Rechnungen je Jahr nach Absender“: das Formular mit der Vorlage „Kopie von …“ (noch nicht gespeichert).</summary>
        [AvaloniaFact]
        public void CopyBuiltinInvoicesBySender_OpensEditorWithTemplate()
        {
            MainWindow w = Open();
            OverviewWindow ow = Overviews(w);
            ow.SetKind(OverviewKind.InvoicesBySender);
            WaitIdle(ow);
            Assert.True(ow.CopyButton.IsEnabled);

            Press(ow, Key.D, PhysicalKey.D, RawInputModifiers.Control, "d");
            OverviewEditorWindow ed = Editor(ow);
            Assert.Equal("Neue eigene Übersicht", ed.Heading);
            Assert.Equal("Kopie von Rechnungen je Jahr nach Absender", ed.NameBox.Text);
            Assert.Equal(OverviewLayout.Crosstab, ed.Current.Layout);
            Assert.Equal(OverviewFields.Absender, OverviewEditorWindow.FieldOf(ed.Group1Box));
            Assert.Equal(OverviewFields.Jahr, OverviewEditorWindow.FieldOf(ed.ColumnsByBox));
            var m = Assert.Single(ed.MeasureRows);
            Assert.Equal(OverviewFields.Betrag, OverviewEditorWindow.FieldOf(m.Field));
            Assert.True(ed.Group1Box.IsEffectivelyVisible && ed.ColumnsByBox.IsEffectivelyVisible && !ed.Group2Box.IsEffectivelyVisible);
            Assert.False(ed.AddColumnButton.IsEffectivelyVisible);   // Spalten gibt es nur bei der Liste
            Assert.Equal(6, ed.TypeBoxes.Count(b => b.IsChecked == true));
            Assert.Contains(ed.PreviewTable?.Columns ?? [], c => c.Name == "2025");
            Assert.Contains(ed.PreviewTable?.Columns ?? [], c => c.Name == "2026");
            Assert.Empty(Store().LoadAll());                       // erst Speichern legt an

            Click(ed.SaveButton);
            Pump.Until(() => !ed.IsVisible);
            Pump.Until(() => ow.Idle && ow.CurrentCustomName == "Kopie von Rechnungen je Jahr nach Absender");

            // ein zweites Mal: der Name ist vergeben → „(2)“; Esc ohne Änderung schließt ohne Rückfrage, gespeichert wird nichts
            ow.SetKind(OverviewKind.InvoicesBySender);
            WaitIdle(ow);
            Click(ow.CopyButton);
            ed = Editor(ow);
            Assert.Equal("Kopie von Rechnungen je Jahr nach Absender (2)", ed.NameBox.Text);
            Press(ed, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !ed.IsVisible);
            Assert.Null(ed.Saved);
            Assert.Single(Store().LoadAll());
            ow.Close();
        }

        /// <summary>Eingebaute, die sich nicht mit Bausteinen beschreiben lassen (Fixkosten, Zähler …): Kopieren gibt es nicht.</summary>
        [AvaloniaFact]
        public void Copy_NotOfferedForFixedCosts()
        {
            MainWindow w = Open();
            OverviewWindow ow = Overviews(w);
            foreach (OverviewKind k in new[] { OverviewKind.FixedCosts, OverviewKind.Meters, OverviewKind.Contracts })
            {
                ow.SetKind(k);
                WaitIdle(ow);
                Assert.False(ow.CopyButton.IsEnabled);
                Assert.Contains("nur für die Rechnungsübersichten", ToolTip.GetTip(ow.CopyButton) as string ?? "");
            }
            Press(ow, Key.D, PhysicalKey.D, RawInputModifiers.Control, "d");
            Pump.Until(() => ow.Idle);
            Assert.Null(ow.Editor);
            Assert.Contains("nur für die Rechnungsübersichten", ow.Status);
            ow.Close();
        }

        /// <summary>F2 benennt um (Name prüfen wie beim Speichern); in der Vorlage „mac“ Cmd+R statt F2.</summary>
        [AvaloniaFact]
        public void Rename_F2()
        {
            MainWindow w = Open(ListDef("Strom"), ListDef("Wasser"));
            OverviewWindow ow = Overviews(w);
            ow.SelectCustom("Strom");
            WaitIdle(ow);

            Press(ow, Key.F2, PhysicalKey.F2);
            OverlayWindow ov = WaitOverlay(ow);
            var dialog = Assert.IsType<NameDialog>(ov.Overlay);
            Assert.Equal("Strom", dialog.NameBox.Text);
            dialog.NameBox.Text = "wasser";
            Press(ov, Key.Enter, PhysicalKey.Enter);
            Assert.Equal("Ein ähnlicher Name ist schon vergeben.", dialog.ErrorText);   // bleibt offen
            dialog.NameBox.Text = "Energie";
            Press(ov, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => !ov.IsVisible);
            Pump.Until(() => ow.Idle && ow.CurrentCustomName == "Energie");
            Assert.DoesNotContain("Strom", ow.KindTexts);
            Assert.True(File.Exists(Path.Combine(Folder, "Energie.json")));
            Assert.False(File.Exists(Path.Combine(Folder, "Strom.json")));
            OverviewChange c = Store().History()[0];
            Assert.Equal((OverviewChangeKind.Renamed, "Energie", "Strom"), (c.Kind, c.Name, c.OldName));

            // Vorlage „mac“: F2 tut nichts, Cmd+R fragt den Namen
            w.SetKeys(KeyMap.FromTemplate(KeyMapTemplates.Mac));
            Press(ow, Key.F2, PhysicalKey.F2);
            Assert.Empty(ow.OwnedWindows.OfType<OverlayWindow>().Where(x => x.IsVisible));
            Press(ow, Key.R, PhysicalKey.R, RawInputModifiers.Meta, "r");
            ov = WaitOverlay(ow);
            Press(ov, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !ov.IsVisible);
            Assert.Equal("Energie", ow.CurrentCustomName);
            ow.Close();
        }

        static OverlayWindow WaitOverlay(Window owner)
        {
            OverlayWindow? o = null;
            Pump.Until(() => (o = owner.OwnedWindows.OfType<OverlayWindow>().FirstOrDefault(x => x.IsVisible)) != null && o.Overlay.AcceptsInput);
            return o ?? throw new InvalidOperationException("Namensfrage");
        }

        /// <summary>Entf fragt (Nein: bleibt), Ja: in den Papierkorb und weg; Strg+Z holt sie zurück.</summary>
        [AvaloniaFact]
        public void Delete_AsksThenGone_CtrlZ_Back()
        {
            MainWindow w = Open(ListDef("Strom", "Nur Energie"));
            OverviewWindow ow = Overviews(w);
            ow.SelectCustom("Strom");
            WaitIdle(ow);

            Press(ow, Key.Delete, PhysicalKey.Delete);
            Answer(Confirm(ow), yes: false);
            Assert.Equal("Strom", ow.CurrentCustomName);
            Assert.True(File.Exists(Path.Combine(Folder, "Strom.json")));

            Press(ow, Key.Delete, PhysicalKey.Delete);
            ConfirmDialog ask = Confirm(ow);
            Assert.Contains("Papierkorb", ask.Message);
            Answer(ask, yes: true);
            Pump.Until(() => ow.Idle && !ow.KindTexts.Contains("Strom"));
            Assert.False(File.Exists(Path.Combine(Folder, "Strom.json")));
            Assert.Single(_platform.Recycled);
            Assert.True(ow.UndoButton.IsVisible);
            Assert.Equal("_Rückgängig: „Strom“ gelöscht", ow.UndoButton.Content);

            Press(ow, Key.Z, PhysicalKey.Z, RawInputModifiers.Control, "z");
            Pump.Until(() => ow.Idle && ow.CurrentCustomName == "Strom");
            Assert.Equal("Nur Energie", Store().LoadAll().Single().Def?.Description);
            Assert.Contains("Rückgängig gemacht: „Strom“ gelöscht", ow.Status);
            ow.Close();
        }

        /// <summary>Strg+Z nimmt eine Änderung aus dem Formular zurück (die vorige Fassung kommt wieder).</summary>
        [AvaloniaFact]
        public void CtrlZ_UndoesEdit()
        {
            MainWindow w = Open(ListDef("Strom", "alt"));
            OverviewWindow ow = Overviews(w);
            ow.SelectCustom("Strom");
            WaitIdle(ow);
            Click(ow.EditButton);
            OverviewEditorWindow ed = Editor(ow);
            ed.DescriptionBox.Text = "neu";
            Pump.Until(() => ed.Idle && ed.Dirty);
            Click(ed.SaveButton);
            Pump.Until(() => !ed.IsVisible);
            Pump.Until(() => ow.Idle && ow.UndoButton.IsVisible && (ow.UndoButton.Content as string ?? "").Contains("geändert"));
            Assert.Equal("neu", Store().LoadAll().Single().Def?.Description);
            Assert.Equal("neu", ToolTip.GetTip(ow.KindBox.Items.OfType<ComboBoxItem>().Last()));

            Press(ow, Key.Z, PhysicalKey.Z, RawInputModifiers.Control, "z");
            Pump.Until(() => ow.Idle && ow.Status.StartsWith("Rückgängig gemacht", StringComparison.Ordinal));
            Assert.Equal("alt", Store().LoadAll().Single().Def?.Description);
            Assert.Equal("Strom", ow.CurrentCustomName);
            Assert.Equal("_Rückgängig: „Strom“ angelegt (von Test)", ow.UndoButton.Content);   // der nächste Schritt stammt nicht aus dem Fenster
            ow.Close();
        }

        /// <summary>Probleme einer eigenen Übersicht (Feld oder Typ entfallen) stehen oben über der Tabelle mit „Bearbeiten“.</summary>
        [AvaloniaFact]
        public void Problems_ShownOnTop_WithEditButton()
        {
            OverviewDef def = ListDef("Alt", "", new OverviewCondition { Field = "xyz", Op = FilterOp.Eq, Values = ["1"] });
            def.Types = ["rechnung", "gibtsnicht"];
            MainWindow w = Open(def);
            OverviewWindow ow = Overviews(w);
            ow.SelectCustom("Alt");
            WaitIdle(ow);
            Assert.True(ow.ProblemsShown);
            Assert.Contains("Feld ‚xyz‘ gibt es nicht mehr – Filter ignoriert.", ow.ProblemsText);
            Assert.Contains("Belegtyp ‚gibtsnicht‘ gibt es nicht mehr – ignoriert.", ow.ProblemsText);
            Assert.Equal(2, ow.Table?.Rows.Count(r => !r.Total));        // gerechnet wird, was sich rechnen lässt
            double problemsTop = ow.ProblemsEditButton.TranslatePoint(new Point(0, 0), ow)?.Y ?? double.MaxValue;
            double tableTop = ow.List.TranslatePoint(new Point(0, 0), ow)?.Y ?? double.MinValue;
            Assert.True(problemsTop < tableTop, "Probleme stehen über der Tabelle");

            Click(ow.ProblemsEditButton);
            OverviewEditorWindow ed = Editor(ow);
            // Unbekanntes bleibt im Formular sichtbar (nicht still weg) und sperrt Speichern
            Assert.Equal("xyz", OverviewEditorWindow.FieldOf(Assert.Single(ed.FilterRows).Field));
            Assert.Contains(ed.TypeBoxes, b => b.Tag as string == "gibtsnicht" && b.IsChecked == true);
            Assert.Contains("Feld ‚xyz‘ gibt es nicht.", ed.ErrorsAtBlocks["filters"]);
            Assert.Contains("Belegtyp ‚gibtsnicht‘ gibt es nicht.", ed.ErrorsAtBlocks["types"]);
            Assert.False(ed.SaveButton.IsEnabled);

            // ausbessern: Filter entfernen, Typ abwählen → speicherbar, Probleme weg
            Click(Assert.Single(ed.FilterRows).Remove);
            ed.TypeBoxes.Single(b => b.Tag as string == "gibtsnicht").IsChecked = false;
            Pump.Until(() => ed.Idle && ed.SaveButton.IsEnabled);
            Click(ed.SaveButton);
            Pump.Until(() => !ed.IsVisible);
            Pump.Until(() => ow.Idle && !ow.ProblemsShown && ow.Table?.Rows.Count(r => !r.Total) == 2);
            ow.Close();
        }

        /// <summary>
        /// Review Focus 4: die Übersicht wird geändert, während sie im Formular offen ist – Speichern überschreibt nicht, sagt „inzwischen
        /// geändert“ und bietet „Neu laden“ (fragt, weil das Formular Änderungen hat); danach lässt sich wieder speichern.
        /// </summary>
        [AvaloniaFact]
        public void Save_ExternalChange_ShowsMessage_ReloadOffered()
        {
            MainWindow w = Open(ListDef("Strom", "eins"));
            OverviewWindow ow = Overviews(w);
            ow.SelectCustom("Strom");
            WaitIdle(ow);
            Press(ow, Key.F4, PhysicalKey.F4);
            OverviewEditorWindow ed = Editor(ow);

            OverviewStore other = Store();
            other.Save(ListDef("Strom", "vom Plan"), "Strom", "MCP: Claude Desktop", other.LoadAll().Single().ChangedUtc);

            ed.DescriptionBox.Text = "vom Fenster";
            Pump.Until(() => ed.Idle && ed.Dirty);
            Click(ed.SaveButton);
            Pump.Until(() => ed.Idle && ed.ReloadButton.IsVisible);
            Assert.True(ed.IsVisible);
            Assert.Contains("inzwischen geändert", ed.Status);
            Assert.Contains("Neu laden", ed.Status);
            Assert.Equal("vom Plan", Store().LoadAll().Single().Def?.Description);   // nicht überschrieben
            Assert.True(ed.DescriptionBox.IsEffectivelyEnabled && ed.CancelButton.IsEnabled);   // nach dem Fehlschlag wieder bedienbar

            Click(ed.ReloadButton);
            Answer(Confirm(ed), yes: true);
            Pump.Until(() => ed.Idle && ed.DescriptionBox.Text == "vom Plan");
            Assert.False(ed.Dirty);
            Assert.False(ed.ReloadButton.IsVisible);

            ed.DescriptionBox.Text = "zweiter Versuch";
            Pump.Until(() => ed.Idle && ed.Dirty);
            Click(ed.SaveButton);
            Pump.Until(() => !ed.IsVisible);
            Assert.Equal("zweiter Versuch", Store().LoadAll().Single().Def?.Description);
            ow.Close();
        }

        /// <summary>
        /// Während des Speicherns (hier wartet der Speicher auf seine Sperre, die ein anderer Prozess hält) ist das Formular gesperrt: was
        /// in dieser Zeit getippt würde, ginge mit dem Schließen verloren. Gespeichert wird genau, was beim Klick im Formular stand.
        /// </summary>
        [AvaloniaFact]
        public void Save_WhileStoreLocked_FormLocked_NothingTypedLost()
        {
            MainWindow w = Open(ListDef("Strom", "eins"));
            OverviewWindow ow = Overviews(w);
            ow.SelectCustom("Strom");
            WaitIdle(ow);
            Press(ow, Key.F4, PhysicalKey.F4);
            OverviewEditorWindow ed = Editor(ow);
            ed.DescriptionBox.Text = "zwei";
            ed.DescriptionBox.Focus(NavigationMethod.Tab);
            Pump.Until(() => ed.Idle && ed.Dirty);

            using (FileLock.Acquire(Path.Combine(Folder, OverviewStore.HistoryFolder, "lock"), TimeSpan.FromSeconds(5)))
            {
                Click(ed.SaveButton);
                Pump.Until(() => ed.Saving);
                Assert.False(ed.DescriptionBox.IsEffectivelyEnabled);
                Assert.False(ed.NameBox.IsEffectivelyEnabled);
                Assert.False(ed.AddFilterButton.IsEffectivelyEnabled);
                Assert.False(ed.SaveButton.IsEnabled);
                Assert.False(ed.CancelButton.IsEnabled);
                Assert.Equal("Wird gespeichert …", ed.Status);
                ed.KeyTextInput(" und mehr");                               // kommt nicht an
                Pump.Until(() => true);
                Assert.Equal("zwei", ed.DescriptionBox.Text);
                Press(ed, Key.Escape, PhysicalKey.Escape);                    // schließt während des Speicherns nicht
                Assert.True(ed.IsVisible);
            }
            Pump.Until(() => !ed.IsVisible);
            Assert.NotNull(ed.Saved);
            Assert.Equal("zwei", Store().LoadAll().Single().Def?.Description);
            ow.Close();
        }

        /// <summary>
        /// Strg+Z nimmt nur die Änderung zurück, die „Rückgängig: …“ zeigt: kam inzwischen eine andere dazu (ein zweiter Prozess, z. B. ein
        /// MCP-Plan), wird nichts zurückgenommen, die Liste und der Knopf zeigen den neuen Stand; das nächste Strg+Z betrifft dann diese.
        /// </summary>
        [AvaloniaFact]
        public void CtrlZ_AfterExternalChange_Refused_LabelUpdated()
        {
            MainWindow w = Open(ListDef("Strom"));
            OverviewWindow ow = Overviews(w);
            Assert.Equal("_Rückgängig: „Strom“ angelegt (von Test)", ow.UndoButton.Content);

            Store().Save(ListDef("Wasser"), null, "MCP: Claude Desktop", null);   // nach dem Laden, von anderswo
            Press(ow, Key.Z, PhysicalKey.Z, RawInputModifiers.Control, "z");
            Pump.Until(() => ow.Idle && ow.Status.StartsWith("Nicht rückgängig gemacht", StringComparison.Ordinal));
            Assert.Contains("Inzwischen geändert", ow.Status);
            Assert.Contains("„Wasser“ angelegt (von MCP: Claude Desktop)", ow.Status);
            Assert.Equal(["Strom", "Wasser"], Store().LoadAll().Select(s => s.Def?.Name));   // nichts zurückgenommen
            Assert.DoesNotContain(Store().History(), h => h.Undone);
            Assert.Equal("_Rückgängig: „Wasser“ angelegt (von MCP: Claude Desktop)", ow.UndoButton.Content);
            Assert.Contains("Wasser", ow.KindTexts);

            // jetzt betrifft Strg+Z das Angezeigte: „Wasser“ geht in den Papierkorb, eine Kopie bleibt im Verlauf
            Press(ow, Key.Z, PhysicalKey.Z, RawInputModifiers.Control, "z");
            Pump.Until(() => ow.Idle && ow.Status.StartsWith("Rückgängig gemacht", StringComparison.Ordinal));
            Assert.Equal(["Strom"], Store().LoadAll().Select(s => s.Def?.Name));
            Assert.Contains(_platform.Recycled, p => p.EndsWith("Wasser.json", StringComparison.Ordinal));
            Assert.Single(Directory.GetFiles(Path.Combine(Folder, OverviewStore.HistoryFolder), "*.json"));
            ow.Close();
        }

        /// <summary>Fehler aus der Prüfung stehen am Baustein; Speichern ist gesperrt und nennt den Grund – auch Strg+S speichert nicht.</summary>
        [AvaloniaFact]
        public void Editor_ValidateErrors_SaveDisabledWithReason()
        {
            MainWindow w = Open();
            OverviewWindow ow = Overviews(w);
            Click(ow.NewButton);
            OverviewEditorWindow ed = Editor(ow);
            ed.NameBox.Text = "Prüfung";
            Pump.Until(() => ed.Idle && ed.SaveButton.IsEnabled);

            // Gruppiert ohne Gruppierfeld und ohne Kennzahl
            Assert.True(OverviewEditorWindowSelect(ed.LayoutBox, (int)OverviewLayout.Grouped));
            Pump.Until(() => ed.Idle && !ed.SaveButton.IsEnabled);
            Assert.Contains("Gruppiert braucht ein oder zwei Gruppierfelder.", ed.ErrorsAtBlocks["layout"]);
            Assert.Contains("Mindestens eine Kennzahl.", ed.ErrorsAtBlocks["measures"]);
            Assert.Contains("Sortierung nach ‚Datum‘ geht hier nur nach einem Gruppierfeld oder der Kennzahl.", ed.ErrorsAtBlocks["sort"]);
            Assert.StartsWith("Speichern gesperrt: ", ed.SaveReason, StringComparison.Ordinal);
            Assert.Equal(ed.SaveReason, ToolTip.GetTip(ed.SaveButton));

            // Filter „Betrag größer abc“ und „letzte zwei Jahre“ als Text
            Click(ed.AddFilterButton);
            var f = ed.FilterRows.Single();
            Assert.True(OverviewEditorWindow.SelectField(f.Field, OverviewFields.Betrag));
            Assert.True(OverviewEditorWindowSelect(f.Op, (int)FilterOp.Gt));
            // welches Format erwartet wird – das Beispiel in der Schreibweise der Ländereinstellung, die auch gelesen wird
            Assert.Equal("Wert (Zahl wie " + 1234.50m.ToString("0.00", System.Globalization.CultureInfo.CurrentCulture) + ")", f.Value.PlaceholderText);
            f.Value.Text = "abc";
            ed.LastYearsBox.Text = "zwei";
            Pump.Until(() => ed.Idle && ed.ErrorsAtBlocks["filters"].Length > 0 && ed.ErrorsAtBlocks["period"].Length > 0);
            Assert.Contains("‚abc‘ ist keine Zahl", ed.ErrorsAtBlocks["filters"]);
            Assert.Contains("„letzte n Jahre“ braucht eine ganze Zahl", ed.ErrorsAtBlocks["period"]);
            Press(ed, Key.S, PhysicalKey.S, RawInputModifiers.Control, "s");
            Assert.True(ed.IsVisible);
            Assert.StartsWith("Speichern gesperrt", ed.Status, StringComparison.Ordinal);
            Assert.Empty(Store().LoadAll());

            // ausbessern: Zahl mit Komma, 2 Jahre, Gruppierfeld, Kennzahl → speicherbar
            f.Value.Text = "40,5";
            ed.LastYearsBox.Text = "2";
            Assert.True(OverviewEditorWindow.SelectField(ed.Group1Box, OverviewFields.Absender));
            Assert.True(OverviewEditorWindow.SelectField(ed.SortRows.Single().By, OverviewDef.ByMeasure));
            Click(ed.AddMeasureButton);
            Pump.Until(() => ed.Idle && ed.SaveButton.IsEnabled);
            Assert.Empty(ed.Errors);
            Assert.All(ed.ErrorsAtBlocks.Values, v => Assert.Equal("", v));
            OverviewDef d = ed.Current;
            Assert.Equal(["40.5"], d.Filters.Single().Values);
            Assert.Equal(2, d.Period.LastYears);
            Assert.Equal([OverviewFields.Absender], d.GroupBy);
            Assert.Equal((MeasureFn.Sum, OverviewFields.Betrag), (d.Measures.Single().Fn, d.Measures.Single().Field));
            ed.Close();
            Answer(Confirm(ed), yes: true);   // Titelleiste mit Änderungen: erst fragen
            Pump.Until(() => !ed.IsVisible);
            Assert.Empty(Store().LoadAll());
            ow.Close();
        }

        static bool OverviewEditorWindowSelect(ComboBox box, int tag)
        {
            for (int i = 0; i < box.Items.Count; i++)
                if (box.Items[i] is ComboBoxItem { Tag: int t } && t == tag)
                {
                    box.SelectedIndex = i;
                    return true;
                }
            return false;
        }

        /// <summary>
        /// Ganz per Tastatur: Strg+N, Tab erreicht jeden Baustein (je Darstellung), Zugriffstasten springen hin, Enter auf „hinzufügen“ legt
        /// eine Zeile an und setzt den Fokus hinein, ↓ wechselt die Darstellung, Esc fragt bei Änderungen (Alt+V verwirft).
        /// </summary>
        [AvaloniaFact]
        public void Editor_KeyboardOnly_AllBuildingBlocksReachable()
        {
            MainWindow w = Open();
            OverviewWindow ow = Overviews(w);
            Press(ow, Key.N, PhysicalKey.N, RawInputModifiers.Control, "n");
            OverviewEditorWindow ed = Editor(ow);
            Assert.True(ed.NameBox.IsFocused);
            ed.KeyTextInput("Tastatur");
            Pump.Until(() => ed.NameBox.Text == "Tastatur");

            // Liste: Tab rundherum
            HashSet<IInputElement> ring = TabRing(ed);
            var listBlocks = new List<IInputElement> { ed.NameBox, ed.DescriptionBox, ed.ClientsBox, ed.FromBox, ed.ToBox, ed.LastYearsBox, ed.AddFilterButton,
                ed.LayoutBox, ed.AddColumnButton, ed.AddSortButton, ed.TotalsBox, ed.PreviewList, ed.SaveButton, ed.CancelButton };
            listBlocks.AddRange(ed.TypeBoxes);
            listBlocks.AddRange(ed.ColumnRows.SelectMany(c => new IInputElement[] { c.Field, c.Remove }));
            listBlocks.AddRange(ed.SortRows.SelectMany(s => new IInputElement[] { s.By, s.Desc, s.Remove }));
            Assert.All(listBlocks, b => Assert.True(Reached(ring, b), AutomationName(b) + " ist per Tab nicht erreichbar"));
            Assert.DoesNotContain(ed.Group1Box, ring);                       // nicht sichtbar, nicht im Weg

            // Alt+F ohne Filter: „Filter hinzufügen“ legt die erste Zeile an, der Fokus steht in ihrem Feld; Tab erreicht Vergleich, Wert,
            // Entfernen; Enter auf „Filter hinzufügen“ legt eine weitere an; jetzt springt Alt+F in die erste Zeile
            Alt(ed, Key.F, PhysicalKey.F, "f");
            Pump.Until(() => ed.FilterRows.Count == 1 && ed.FilterRows[0].Field.IsFocused);
            ring = TabRing(ed);
            var filter = ed.FilterRows[0];
            Assert.All(new IInputElement[] { filter.Field, filter.Op, filter.Value, filter.Remove }, b => Assert.Contains(b, ring));
            ed.AddFilterButton.Focus(NavigationMethod.Tab);
            Press(ed, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => ed.FilterRows.Count == 2 && ed.FilterRows[1].Field.IsFocused);
            Alt(ed, Key.F, PhysicalKey.F, "f");
            Pump.Until(() => ed.FilterRows.Count == 2 && ed.FilterRows[0].Field.IsFocused);
            // Entfernen per Leertaste: der Fokus geht auf „Filter hinzufügen“
            ed.FilterRows[1].Remove.Focus(NavigationMethod.Tab);
            Press(ed, Key.Space, PhysicalKey.Space, symbol: " ");
            Pump.Until(() => ed.FilterRows.Count == 1 && ed.AddFilterButton.IsFocused);

            // Alt+D: Darstellung, ↓ → Gruppiert: Gruppierung, zweite Gruppe, Kennzahl hinzufügen erreichbar
            Alt(ed, Key.D, PhysicalKey.D, "d");
            Pump.Until(() => ed.LayoutBox.IsFocused);
            Press(ed, Key.Down, PhysicalKey.ArrowDown);
            Pump.Until(() => ed.Current.Layout == OverviewLayout.Grouped);
            ring = TabRing(ed);
            Assert.All(new IInputElement[] { ed.Group1Box, ed.Group2Box, ed.AddMeasureButton }, b => Assert.Contains(b, ring));
            Assert.DoesNotContain(ed.AddColumnButton, ring);
            Alt(ed, Key.K, PhysicalKey.K, "k");
            Pump.Until(() => ed.MeasureRows.Count == 1 && ed.MeasureRows[0].Fn.IsFocused);
            ring = TabRing(ed);
            Assert.All(new IInputElement[] { ed.MeasureRows[0].Fn, ed.MeasureRows[0].Field, ed.MeasureRows[0].Remove }, b => Assert.Contains(b, ring));

            // ↓ → Kreuztabelle: Spalten nach erreichbar, zweite Gruppe nicht
            Alt(ed, Key.D, PhysicalKey.D, "d");
            Pump.Until(() => ed.LayoutBox.IsFocused);
            Press(ed, Key.Down, PhysicalKey.ArrowDown);
            Pump.Until(() => ed.Current.Layout == OverviewLayout.Crosstab);
            ring = TabRing(ed);
            Assert.Contains(ed.ColumnsByBox, ring);
            Assert.DoesNotContain(ed.Group2Box, ring);
            Alt(ed, Key.P, PhysicalKey.P, "p");
            Pump.Until(() => ed.ColumnsByBox.IsFocused);
            Alt(ed, Key.N, PhysicalKey.N, "n");
            Pump.Until(() => ed.NameBox.IsFocused);

            // Esc mit Änderungen: Rückfrage, Standard „Zurück“; Alt+V verwirft
            Press(ed, Key.Escape, PhysicalKey.Escape);
            ConfirmDialog ask = Confirm(ed);
            Assert.Contains("nicht gespeichert", ask.Message);
            Press(ask, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !ask.IsVisible);
            Assert.True(ed.IsVisible);
            Press(ed, Key.Escape, PhysicalKey.Escape);
            ask = Confirm(ed);
            Alt(ask, Key.V, PhysicalKey.V, "v");
            Pump.Until(() => !ed.IsVisible);
            Assert.Null(ed.Saved);
            Assert.Empty(Store().LoadAll());
            ow.Close();
        }

        /// <summary>Erreicht Tab das Element selbst oder etwas darin (eine Liste gibt den Fokus an ihre Zeile)?</summary>
        static bool Reached(HashSet<IInputElement> ring, IInputElement target)
            => ring.Contains(target) || ring.OfType<Visual>().Any(v => Avalonia.VisualTree.VisualExtensions.GetVisualAncestors(v).Contains(target as Visual));

        static string AutomationName(IInputElement e) => e is Control c ? Avalonia.Automation.AutomationProperties.GetName(c) ?? c.GetType().Name : e.ToString() ?? "";

        /// <summary>Tab von dort, wo der Fokus steht, bis er wieder dort ist: alle Elemente, die Tab erreicht.</summary>
        static HashSet<IInputElement> TabRing(Window w)
        {
            var seen = new HashSet<IInputElement>();
            IInputElement? start = Focused(w);
            if (start != null) seen.Add(start);
            for (int i = 0; i < 300; i++)
            {
                Press(w, Key.Tab, PhysicalKey.Tab);
                IInputElement? now = Focused(w);
                if (now == null) break;
                if (!seen.Add(now) || ReferenceEquals(now, start)) break;
            }
            return seen;
        }

        /// <summary>Mandantenfilter, F3 (Beleg ansehen) und CSV-Export wirken bei eigenen Übersichten wie bei den eingebauten.</summary>
        [AvaloniaFact]
        public void ClientFilter_F3_CsvExport_WorkForCustom()
        {
            MainWindow w = Open(ListDef("Alle Belege"));
            OverviewWindow ow = Overviews(w);
            ow.SelectCustom("Alle Belege");
            WaitIdle(ow);
            Assert.Equal(3, ow.Table?.Rows.Count(r => !r.Total));

            ow.ClientBox.SelectedItem = "Beispiel GmbH";
            Pump.Until(() => ow.Idle && ow.Table?.Rows.Count(r => !r.Total) == 1);
            Assert.Contains("Malerbetrieb Beispiel", Rows(ow.Table)[0]);

            ow.List.SelectedIndex = 0;
            ow.List.Focus(NavigationMethod.Tab);
            Press(ow, Key.F3, PhysicalKey.F3);
            Pump.Until(() => _platform.OpenWithCalls.Count == 1);
            Assert.Equal(Pdf("R-2044.pdf"), _platform.OpenWithCalls.Single().Path);

            string csv = Path.Combine(_env.Root, "eigene.csv");
            ow.PickFile = _ => System.Threading.Tasks.Task.FromResult<string?>(csv);
            Click(TasksButton(ow, "CSV exportieren"));
            Pump.Until(() => File.Exists(csv) && ow.Status.StartsWith("Exportiert", StringComparison.Ordinal));
            string text = File.ReadAllText(csv);
            Assert.Contains("Malerbetrieb Beispiel", text);
            Assert.DoesNotContain("Stadtwerke Musterstadt", text);
            ow.Close();
        }

        static Button TasksButton(Window w, string text)
            => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(w).OfType<Button>()
                .First(b => (b.Content as string ?? "").Replace("_", "").StartsWith(text, StringComparison.Ordinal));
    }
}
