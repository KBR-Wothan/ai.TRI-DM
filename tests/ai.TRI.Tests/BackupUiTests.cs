using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Views;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// „Resilienz › Daten sichern“ (Stand 8, Task 9): dasselbe Fenster und derselbe Job-Dialog wie bei „Spiegeln“, nach Art „sichern“ –
    /// Titel, Ablage je Ziel, Zeitreise-Ziele ohne Probelauf und Bestätigung, Anstecken, was das Speichern bewirkt, Befehle.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public sealed class BackupUiTests : IDisposable
    {
        readonly FakeTargetJobHost _host = new(BackupJobDefinition.Art);

        public BackupUiTests() => L.Init("de");

        public void Dispose()
        {
            _host.Dispose();
            L.Init(L.Detect());
        }

        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        static Button Find(Control root, string text) =>
            root.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == L.T(text));

        TargetJobWindow Open()
        {
            var w = new TargetJobWindow(_host);
            w.Show();
            Pump.Until(() => !w.Loading && w.IsVisible);
            Pump.Until(() => !w.Loading);
            return w;
        }

        TargetJobDialog Dialog(TargetJob? job)
        {
            var d = new TargetJobDialog(job, _host);
            d.Show();
            return d;
        }

        [AvaloniaFact]
        public void BackupWindow_OpensOnce_TitleAndButtons()
        {
            using var env = new TestEnv();
            AppRuntime rt = env.Start();
            MainWindow main = App.CreateMainWindow(rt);
            main.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            CommandContext c = main.NewContext();
            Assert.True(rt.Commands.CanExecute("backup.open", c));
            _ = rt.Commands.ExecuteAsync("backup.open", c);
            TargetJobWindow? first = null;
            Pump.Until(() => (first = main.Host.TargetJobWindowOf(BackupJobDefinition.Art)) != null);
            Task<bool> again = rt.Commands.ExecuteAsync("backup.open", main.NewContext());
            Pump.Until(() => again.IsCompleted);
            Assert.True(again.Result);
            Assert.Same(first, main.Host.TargetJobWindowOf(BackupJobDefinition.Art));
            Assert.Equal("Daten sichern (Resilienz)", first!.Title);
            foreach (string b in new[] { "_Neu …", "_Bearbeiten …", "_Jetzt ausführen", "_Probelauf", "_Abgleichlauf", "_Löschen …", "_Schließen" }) Find(first, b);
            Pump.Until(() => !first.Loading);
            Assert.Contains("Noch kein Sicherungs-Job", first.Parts.Status.Text);

            _ = rt.Commands.ExecuteAsync("mirror.open", main.NewContext());
            TargetJobWindow? mirror = null;
            Pump.Until(() => (mirror = main.Host.TargetJobWindowOf("spiegeln")) != null);
            Assert.NotSame(first, mirror);
            Assert.Equal("Spiegeln (Daten verteilen)", mirror!.Title);
            mirror.Close();
            first.Close();
            main.Close();
        }

        [AvaloniaFact]
        public void BackupDialog_AddTarget_StoreDefaultTimeTravel()
        {
            TargetJobDialog d = Dialog(null);
            Assert.IsType<BackupJobDefinition>(d.Draft);
            Assert.Equal("Neuer Sicherungs-Job", d.Title);
            var o = d.Options;
            Assert.True(o.TimeTravel.IsEffectivelyVisible && o.TimeTravel.IsChecked == true);
            Assert.True(o.Encrypted.IsEnabled && o.Encrypted.IsChecked == false);   // Task 10: wählbar
            _host.Folders.Enqueue(Path.Combine(_host.Root, "Platte", "Sicherung"));
            Click(Find(d, "_Ordner als Ziel …"));
            Pump.Until(() => d.Draft.Targets.Count == 1);
            Assert.Equal(TargetStore.TimeTravel, d.Draft.Targets[0].Store);
            Assert.Contains("mit Zeitreise", Assert.Single(d.Parts.Targets.ItemsSource!.Cast<string>()));
            d.Close();

            // der Spiegel-Dialog kennt keine Ablage und kein Anstecken
            using var mirror = new FakeTargetJobHost();
            var m = new TargetJobDialog(null, mirror);
            m.Show();
            Assert.IsType<MirrorJob>(m.Draft);
            Assert.False(m.Options.TimeTravel.IsEffectivelyVisible);
            Assert.False(m.Options.DriveArrival.IsEffectivelyVisible);
            Assert.False(m.Options.OtherStore.IsEffectivelyVisible);
            m.Close();
        }

        [AvaloniaFact]
        public void BackupDialog_ExistingTarget_StoreNotSwitchable_OffersNewTarget()
        {
            var j = new BackupJobDefinition
            {
                Name = "Tresor", SecretStamp = "0123456789abcdef",
                Sources = [new JobSource { Path = Path.Combine(_host.Root, "Quelle"), Name = "Quelle" }],
                Targets =
                [
                    new JobTarget { Name = "Geheim", Path = Path.Combine(_host.Root, "geheim"), Store = TargetStore.Encrypted },
                    new JobTarget { Name = "Platte", Path = Path.Combine(_host.Root, "platte") },
                ],
            };
            _host.Jobs.Save(j, null);
            TargetJobDialog d = Dialog(j);
            string[] rows = d.Parts.Targets.ItemsSource!.Cast<string>().ToArray();
            Assert.Contains("verschlüsselt", rows[0]);
            Assert.Contains("mit Zeitreise", rows[1]);
            // keine Wahl ändert die Ablage eines vorhandenen Ziels: es gibt nur die Ablage für neue Ziele
            Assert.DoesNotContain(d.GetLogicalDescendants().OfType<ComboBox>(), c => AutomationProperties.GetName(c) == L.T("Ablage"));
            Assert.False(d.Options.OtherStore.IsEnabled);   // kein Ziel gewählt

            // verschlüsseltes Ziel gewählt: neues Ziel mit Zeitreise an einem neuen Ort, das alte bleibt
            d.Parts.Targets.SelectedIndex = 0;
            Pump.Until(() => d.Options.OtherStore.IsEnabled);
            _host.Folders.Enqueue(Path.Combine(_host.Root, "neu"));
            Click(d.Options.OtherStore);
            Pump.Until(() => d.Draft.Targets.Count == 3);
            JobTarget added = d.Draft.Targets[2];
            Assert.Equal(TargetStore.TimeTravel, added.Store);
            Assert.DoesNotContain(added.Id, j.Targets.Select(t => t.Id));
            Assert.Equal((TargetStore.Encrypted, j.Targets[0].Id), (d.Draft.Targets[0].Store, d.Draft.Targets[0].Id));

            // Zeitreise-Ziel gewählt: „Ablage neuer Ziele“ wird verschlüsselt, die Ordnerwahl geht auf (hier abgebrochen) – nichts hinzugefügt
            d.Parts.Targets.SelectedIndex = 1;
            Pump.Until(() => d.Options.OtherStore.IsEnabled);
            Click(d.Options.OtherStore);
            Pump.Until(() => d.Options.Encrypted.IsChecked == true);
            Assert.Equal(3, d.Draft.Targets.Count);

            // Hinweis zur Prüfsumme, weil ein Ziel verschlüsselt ist
            Assert.True(d.Options.HashHint.IsVisible);
            Assert.Equal("Prüfsumme wirkt bei verschlüsselten Zielen nicht (restic vergleicht Inhalte ohnehin).", d.Options.HashHint.Text);
            d.Close();
        }

        [AvaloniaFact]
        public void BackupDialog_DriveArrival_HintAboutTray()
        {
            TargetJobDialog d = Dialog(null);
            var o = d.Options;
            Assert.True(o.DriveArrival.IsVisible);
            Assert.Equal("Beim Anstecken des Laufwerks s_ichern", o.DriveArrival.Content);
            Assert.False(o.DriveHint.IsVisible);
            Assert.False(o.HashHint.IsVisible);   // kein verschlüsseltes Ziel
            o.DriveArrival.IsChecked = true;
            Pump.Until(() => o.DriveHint.IsVisible);
            Assert.Equal("Dafür muss ai.TRI im Infobereich laufen.", o.DriveHint.Text);
            o.DriveArrival.IsChecked = false;
            Pump.Until(() => !o.DriveHint.IsVisible);
            d.Close();
        }

        [AvaloniaFact]
        public void BackupDialog_SaveSaysWhatChanges()
        {
            BackupJobDefinition j = _host.SaveBackup("Platte", Path.Combine(_host.Root, "alt"));
            string id = j.Targets[0].Id;
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && Find(w, "_Bearbeiten …").IsEnabled);
            Click(Find(w, "_Bearbeiten …"));
            TargetJobDialog? d = null;
            Pump.Until(() => (d = w.OwnedWindows.OfType<TargetJobDialog>().FirstOrDefault(x => x.IsVisible)) != null);
            Assert.Equal("", d!.Options.Effects.Text ?? "");
            d.Parts.Targets.SelectedIndex = 0;
            Pump.Until(() => d.Options.Relocate.IsEnabled);
            _host.Folders.Enqueue(Path.Combine(_host.Root, "neu"));
            Click(d.Options.Relocate);
            Pump.Until(() => d.Draft.Targets[0].Path == Path.Combine(_host.Root, "neu"));
            Assert.Equal(id, d.Draft.Targets[0].Id);
            Assert.Contains("bleibt am alten Ort", d.Options.Effects.Text);
            Click(d.Parts.Save);
            Pump.Until(() => !d.IsVisible);
            Pump.Until(() => (w.Parts.Status.Text ?? "").Contains("bleibt am alten Ort"));
            Assert.Equal(Path.Combine(_host.Root, "neu"), _host.LoadBackup("Platte").Targets[0].Path);
            w.Close();
        }

        [AvaloniaFact]
        public void BackupWindow_RunTimeTravel_NoConfirmDialog()
        {
            _host.SaveBackup("Platte", Path.Combine(_host.Root, "platte"), Path.Combine(_host.Root, "stick"));
            TargetJobWindow w = Open();
            Assert.Equal("Daten sichern (Resilienz)", w.Title);
            Pump.Until(() => w.Rows.Count == 1 && w.Parts.Run.IsEnabled);
            Assert.Empty(w.Rows[0].Unconfirmed);   // Zeitreise braucht keine Bestätigung
            Click(w.Parts.Run);
            Pump.Until(() => _host.Calls.Contains("run:Platte:noclaim"));
            Assert.Equal(["run:Platte:noclaim"], _host.Calls);   // kein Probelauf; ohne Übernahme eines neuen Zielordners (Ruling T3)
            Assert.DoesNotContain(w.OwnedWindows.OfType<TargetConfirmDialog>(), x => x.IsVisible);
            Pump.Until(() => w.Parts.Full.IsEnabled);
            Click(w.Parts.Full);
            Pump.Until(() => _host.Calls.Contains("run:Platte:full:noclaim"));
            Assert.Equal(["run:Platte:noclaim", "run:Platte:full:noclaim"], _host.Calls);
            Assert.DoesNotContain(w.OwnedWindows.OfType<Aitri.Dialogs.ConfirmDialog>(), x => x.IsVisible);   // alles eingerichtet: keine Rückfrage
            w.Close();
        }

        // die Liste zeigt nur Jobs ihrer Art; die Zielzeile nennt die Ablage und bei verschlüsselten Zielen die Stände
        [AvaloniaFact]
        public void BackupWindow_OnlyBackupJobs_TargetLineShowsStore()
        {
            BackupJobDefinition b = _host.SaveBackup("Platte", Path.Combine(_host.Root, "platte"));
            b.SecretStamp = "0123456789abcdef";
            b.Targets.Add(new JobTarget { Name = "Geheim", Path = Path.Combine(_host.Root, "geheim"), Store = TargetStore.Encrypted });
            _host.Jobs.Save(b, "Platte");
            _host.Save("Spiegel", Path.Combine(_host.Root, "spiegel"));
            _host.States[b.Targets[1].Id] = new TargetRunState(b.Targets[1].Id, "Fehlerfrei", new DateTime(2026, 12, 16, 10, 0, 0), null, true,
                TargetRunState.StandsText(12, new DateTime(2026, 12, 16, 10, 0, 0)));
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1);
            Assert.Equal("Platte", w.Rows[0].Job.Name);
            Pump.Until(() => (w.Parts.Detail.Text ?? "").Contains("Geheim"));
            string[] lines = w.Parts.Detail.Text!.Split(Environment.NewLine);
            Assert.Contains("mit Zeitreise", lines[0]);
            Assert.Contains("noch nie gesichert", lines[0]);
            Assert.Contains("verschlüsselt", lines[1]);
            Assert.Contains("12 Stände, letzter 2026-12-16 10:00", lines[1]);
            // das verschlüsselte Ziel ohne bestätigtes Notfallblatt: Grund vom Host (Text des Laufs)
            TargetUnconfirmed u = Assert.Single(w.Rows[0].Unconfirmed);
            Assert.Equal("Geheim: Notfallblatt nicht bestätigt", u.Text);
            Assert.Equal("Grund Geheim", u.Why);
            w.Close();
        }

        // Jetzt ausführen mit nur einem verschlüsselten Ziel ohne bestätigtes Notfallblatt: kein Lauf, der Grund steht im Fenster
        [AvaloniaFact]
        public void BackupWindow_OnlyUnconfirmedEncrypted_NotStarted_ReasonShown()
        {
            var j = new BackupJobDefinition
            {
                Name = "Tresor", SecretStamp = "0123456789abcdef",
                Sources = [new JobSource { Path = Path.Combine(_host.Root, "Quelle"), Name = "Quelle" }],
                Targets = [new JobTarget { Name = "Geheim", Path = Path.Combine(_host.Root, "geheim"), Store = TargetStore.Encrypted }],
            };
            _host.Jobs.Save(j, null);
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && w.Parts.Run.IsEnabled);
            Click(w.Parts.Run);
            Pump.Until(() => (w.Parts.Status.Text ?? "").Contains("Grund Geheim") && w.Parts.Run.IsEnabled);
            Assert.Empty(_host.Calls);
            w.Close();
        }

        [AvaloniaFact]
        public void BackupWindow_EditJobRoundTrip_AllSettingsChangeable()
        {
            string q1 = Path.Combine(_host.Root, "Q1"), q2 = Path.Combine(_host.Root, "Q2");
            var j = new BackupJobDefinition
            {
                Name = "Alt",
                Sources = [new JobSource { Path = q1, Name = "Q1" }],
                Targets = [new JobTarget { Name = "A", Path = Path.Combine(_host.Root, "A") }],
                Excludes = ["*.tmp"], ExcludeJunk = true, Hash = true, DownloadOnline = false, RunOnAppStart = false, RunOnDriveArrival = false,
            };
            _host.Jobs.Save(j, null);

            TargetJobDialog d = Dialog(_host.LoadBackup("Alt"));
            var p = d.Parts;
            var o = d.Options;
            p.Name.Text = "Neu";
            _host.Folders.Enqueue(q2);
            Click(Find(d, "_Quelle hinzufügen …"));
            Pump.Until(() => d.Draft.Sources.Count == 2);
            p.Sources.SelectedIndex = 0;
            Click(Find(d, "Quelle _entfernen"));
            Pump.Until(() => d.Draft.Sources.Count == 1);
            _host.Folders.Enqueue(Path.Combine(_host.Root, "B"));
            Click(Find(d, "_Ordner als Ziel …"));
            Pump.Until(() => d.Draft.Targets.Count == 2);
            p.Targets.SelectedIndex = 0;
            Click(Find(d, "Ziel ent_fernen"));
            Pump.Until(() => d.Draft.Targets.Count == 1);
            p.Excludes.Text = "Cache";
            o.Junk.IsChecked = false;
            o.Hash.IsChecked = false;
            o.Online.IsChecked = true;
            p.Schedule.SelectedIndex = (int)ScheduleKind.DailyAt;
            p.At.Text = "21:30";
            o.OnStart.IsChecked = true;
            o.DriveArrival.IsChecked = true;
            Click(p.Save);
            Pump.Until(() => !d.IsVisible);

            BackupJobDefinition saved = Assert.IsType<BackupJobDefinition>(Assert.Single(_host.Jobs.All()));
            Assert.Equal(j.Id, saved.Id);
            TargetJobDialog again = Dialog(saved);
            Assert.Equal("Neu", again.Parts.Name.Text);
            Assert.Equal([L.F("{0}  ←  {1}", "Q2", q2)], again.Parts.Sources.ItemsSource!.Cast<string>());
            Assert.Single(again.Parts.Targets.ItemsSource!.Cast<string>(), t => t.StartsWith("B ", StringComparison.Ordinal));
            Assert.Equal("Cache", again.Parts.Excludes.Text);
            Assert.False(again.Options.Junk.IsChecked);
            Assert.False(again.Options.Hash.IsChecked);
            Assert.True(again.Options.Online.IsChecked);
            Assert.Equal((int)ScheduleKind.DailyAt, again.Parts.Schedule.SelectedIndex);
            Assert.Equal("21:30", again.Parts.At.Text);
            Assert.True(again.Options.OnStart.IsChecked);
            Assert.True(again.Options.DriveArrival.IsChecked);

            // und zurück: alle Schalter wieder aus, Zeitplan alle 45 Minuten
            again.Options.OnStart.IsChecked = false;
            again.Options.DriveArrival.IsChecked = false;
            again.Options.Hash.IsChecked = true;
            again.Parts.Schedule.SelectedIndex = (int)ScheduleKind.EveryMinutes;
            again.Options.Minutes.Value = 45;
            Click(again.Parts.Save);
            Pump.Until(() => !again.IsVisible);
            BackupJobDefinition back = _host.LoadBackup("Neu");
            Assert.False(back.RunOnAppStart || back.RunOnDriveArrival);
            Assert.True(back.Hash);
            Assert.Equal(new Schedule(ScheduleKind.EveryMinutes, 45, new TimeOnly(21, 30)), back.Schedule);
        }

        // T8: das Kennwort kann sich ändern, während der Dialog offen ist – Speichern schreibt nie den alten Kennwortstand zurück
        [AvaloniaFact]
        public void BackupDialog_Save_KeepsStoredSecretStampAndConfirmation()
        {
            var j = new BackupJobDefinition
            {
                Name = "Tresor", SecretStamp = "0123456789abcdef",
                Sources = [new JobSource { Path = Path.Combine(_host.Root, "Quelle"), Name = "Quelle" }],
                Targets = [new JobTarget { Name = "Geheim", Path = Path.Combine(_host.Root, "geheim"), Store = TargetStore.Encrypted }],
            };
            j.Confirm(j.Targets[0].Id, j.Fingerprint(j.Targets[0]));
            _host.Jobs.Save(j, null);
            TargetJobDialog d = Dialog(_host.LoadBackup("Tresor"));
            // inzwischen: Kennwort gewechselt (neuer Stand, Notfallblatt unbestätigt)
            Assert.True(_host.Jobs.Update(j.Id, x =>
            {
                ((BackupJobDefinition)x).SecretStamp = "fedcba9876543210";
                return true;
            }));
            d.Options.OnStart.IsChecked = true;
            Click(d.Parts.Save);
            Pump.Until(() => !d.IsVisible);
            BackupJobDefinition saved = _host.LoadBackup("Tresor");
            Assert.Equal("fedcba9876543210", saved.SecretStamp);
            Assert.True(saved.RunOnAppStart);
            Assert.False(saved.IsConfirmed(saved.Targets[0]));
        }

        [AvaloniaFact]
        public void BackupCommands_NotAvailableWithoutJobs_Reason()
        {
            var r = new CommandRegistry();
            BackupCommands.Register(r);
            CommandDef open = r.All.Single(x => x.Id == "backup.open");
            CommandDef create = r.All.Single(x => x.Id == "backup.new");
            Assert.Equal(("Daten sichern …", "Resilienz"), (open.Name, open.Category));
            Assert.Equal(("Daten sichern: neuer Job …", "Resilienz"), (create.Name, create.Category));

            var ui = new FakeUiHost();
            var services = new AppServices { Visits = new VisitStore(), Favorites = new Favorites(), Keys = KeyMap.FromTemplate("commander") };
            var c = new CommandContext { Ws = null!, Platform = new FakePlatform(), Ui = ui, Services = services };
            Assert.False(r.CanExecute("backup.open", c));
            Assert.False(r.CanExecute("backup.new", c));
            Assert.Equal("Jobs lassen sich hier nicht einrichten.", r.WhyNot("backup.open", c));

            services.Jobs = _host.Jobs;
            Assert.True(r.CanExecute("backup.open", c));
            Task<bool> run = r.ExecuteAsync("backup.new", c);
            Pump.Until(() => run.IsCompleted);
            Assert.True(run.Result);
            Assert.Equal(["OpenBackupAsync:neu"], ui.Calls);
        }

        [AvaloniaFact]
        public void BackupWindowAndDialog_AccessKeysUnique_AutomationNames()
        {
            var encrypted = new BackupJobDefinition
            {
                Name = "Tresor", SecretStamp = "0123456789abcdef",
                Sources = [new JobSource { Path = Path.Combine(_host.Root, "Quelle"), Name = "Quelle" }],
                Targets = [new JobTarget { Name = "Geheim", Path = Path.Combine(_host.Root, "geheim"), Store = TargetStore.Encrypted }],
            };
            var counts = new Dictionary<string, int>();
            foreach (string lang in new[] { "de", "en" })
            {
                L.Init(lang);
                foreach ((string name, Control dialog) in new (string, Control)[]
                {
                    ("Fenster", new TargetJobWindow(_host)), ("Dialog neu", new TargetJobDialog(null, _host)),
                    ("Dialog verschlüsselt", new TargetJobDialog(encrypted, _host)),
                })
                {
                    var keys = dialog.GetLogicalDescendants().OfType<ContentControl>().Select(c => c.Content).OfType<string>()
                        .Where(t => t.Contains('_')).Select(t => char.ToUpperInvariant(t[t.IndexOf('_') + 1])).ToList();
                    Assert.True(keys.Count == keys.Distinct().Count(), lang + " " + name + ": " + string.Join(",", keys));
                    if (lang == "de") counts[name] = keys.Count;
                    else Assert.True(counts[name] == keys.Count, name + ": de " + counts[name] + ", en " + keys.Count);

                    // jedes Eingabefeld hat einen Namen für Bildschirmleser (eigener Name oder eine Beschriftung, die auf es zeigt)
                    var labelled = dialog.GetLogicalDescendants().OfType<Label>().Select(l => l.Target).OfType<Control>().ToHashSet();
                    foreach (Control input in dialog.GetLogicalDescendants().OfType<Control>()
                                 .Where(x => x is TextBox or ComboBox or ListBox or NumericUpDown))
                        Assert.True(labelled.Contains(input) || !string.IsNullOrEmpty(AutomationProperties.GetName(input)),
                            lang + " " + name + ": " + input.GetType().Name + " ohne Namen");
                    // Knöpfe ohne sichtbaren Text gibt es nicht
                    foreach (Button b in dialog.GetLogicalDescendants().OfType<Button>())
                        Assert.True(b.Content is string { Length: > 0 } || !string.IsNullOrEmpty(AutomationProperties.GetName(b)), lang + " " + name);
                }
            }
        }

        // ---------- Ruling T3: das Fenster richtet ein neues bzw. nicht wiedererkanntes Ziel erst nach einer Rückfrage ein ----------

        /// <summary>Der erste Lauf ohne Übernahme meldet „stick“ als nicht eingerichtet (wie der Lauf: NotConfirmed), „platte“ lief.</summary>
        BackupJobDefinition ClaimSetup()
        {
            BackupJobDefinition j = _host.SaveBackup("Platte", Path.Combine(_host.Root, "platte"), Path.Combine(_host.Root, "stick"));
            _host.RunResult = (_, o) => !o.NoClaim ? null : new RunResult(RunOutcome.DoneWithErrors, 0, 0, 0, 0, 0, 0, 0, 0m, "", null, Targets:
            [
                new TargetResult(j.Targets[0].Id, "platte", TargetOutcome.Ok, 1, 0, 0, 0, 10, "", null),
                new TargetResult(j.Targets[1].Id, "stick", TargetOutcome.NotConfirmed, 0, 0, 0, 0, 0, "nicht eingerichtet", null),
            ]);
            return j;
        }

        Aitri.Dialogs.ConfirmDialog RunAndWaitForClaimQuestion(TargetJobWindow w)
        {
            Pump.Until(() => w.Rows.Count == 1 && w.Parts.Run.IsEnabled);
            Click(w.Parts.Run);
            Aitri.Dialogs.ConfirmDialog? d = null;
            Pump.Until(() => (d = w.OwnedWindows.OfType<Aitri.Dialogs.ConfirmDialog>().FirstOrDefault(x => x.IsVisible)) != null);
            return d!;
        }

        [AvaloniaFact]
        public void BackupWindow_NewTarget_NoClaimWithoutConfirmation_NoMeansNothingWritten()
        {
            BackupJobDefinition j = ClaimSetup();
            TargetJobWindow w = Open();
            Aitri.Dialogs.ConfirmDialog d = RunAndWaitForClaimQuestion(w);
            Assert.Equal(["run:Platte:noclaim"], _host.Calls);   // der erste Lauf übernimmt nichts
            Assert.Contains("„stick“", d.Message);
            Assert.Contains(j.Targets[1].Path, d.Message);
            Assert.DoesNotContain("„platte“", d.Message);
            Assert.True(d.FindControl<Button>("NoButton")!.IsDefault);
            Click(d.FindControl<Button>("NoButton")!);
            Pump.Until(() => w.ClaimOffer.IsCompleted);
            Assert.Equal(["run:Platte:noclaim"], _host.Calls);   // Nein: kein Lauf mit Übernahme
            Assert.Contains("nichts geschrieben", w.Parts.Status.Text);
            w.Close();
        }

        [AvaloniaFact]
        public void BackupWindow_NewTarget_YesClaimsOnlyThatTarget()
        {
            BackupJobDefinition j = ClaimSetup();
            TargetJobWindow w = Open();
            Aitri.Dialogs.ConfirmDialog d = RunAndWaitForClaimQuestion(w);
            Click(d.FindControl<Button>("YesButton")!);
            Pump.Until(() => w.ClaimOffer.IsCompleted);
            // genau ein weiterer Lauf: nur das nachgefragte Ziel, mit Übernahme (ohne NoClaim)
            Assert.Equal(["run:Platte:noclaim", "run:Platte:" + j.Targets[1].Id], _host.Calls);
            Assert.DoesNotContain(w.OwnedWindows.OfType<Aitri.Dialogs.ConfirmDialog>(), x => x.IsVisible);
            w.Close();
        }

        // ein verschlüsseltes Ziel ohne bestätigtes Notfallblatt ist kein „nicht eingerichtet“: keine Rückfrage, keine Übernahme
        [AvaloniaFact]
        public void BackupWindow_UnconfirmedEncrypted_NoClaimQuestion()
        {
            BackupJobDefinition j = _host.SaveBackup("Platte", Path.Combine(_host.Root, "platte"));
            j.SecretStamp = "0123456789abcdef";
            j.Targets.Add(new JobTarget { Name = "Geheim", Path = Path.Combine(_host.Root, "geheim"), Store = TargetStore.Encrypted });
            _host.Jobs.Save(j, "Platte");
            _host.RunResult = (_, _) => new RunResult(RunOutcome.DoneWithErrors, 0, 0, 0, 0, 0, 0, 0, 0m, "", null,
                Targets: [new TargetResult(j.Targets[1].Id, "Geheim", TargetOutcome.NotConfirmed, 0, 0, 0, 0, 0, "Notfallblatt", null)]);
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && w.Parts.Run.IsEnabled);
            Task before = w.ClaimOffer;   // anfangs schon erledigt: gewartet wird auf die Rückfrage dieses Laufs (Nachprüfung T9)
            Click(w.Parts.Run);
            Pump.Until(() => _host.Calls.Count == 1 && !ReferenceEquals(w.ClaimOffer, before) && w.ClaimOffer.IsCompleted);
            Assert.Equal(["run:Platte:noclaim"], _host.Calls);
            Assert.DoesNotContain(w.OwnedWindows.OfType<Aitri.Dialogs.ConfirmDialog>(), x => x.IsVisible);
            w.Close();
        }

        // M1: Löschen eines Jobs mit gespeichertem Kennwort, auch ohne verschlüsseltes Ziel: die Frage sagt, dass das Kennwort mitgeht
        [AvaloniaFact]
        public void BackupWindow_Delete_PasswordStoredWithoutEncryptedTarget_Warns()
        {
            BackupJobDefinition j = _host.SaveBackup("Platte", Path.Combine(_host.Root, "platte"));
            j.SecretStamp = "0123456789abcdef";
            _host.Jobs.Save(j, "Platte");
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && w.Parts.Delete.IsEnabled);
            Click(w.Parts.Delete);
            Aitri.Dialogs.ConfirmDialog? d = null;
            Pump.Until(() => (d = w.OwnedWindows.OfType<Aitri.Dialogs.ConfirmDialog>().FirstOrDefault(x => x.IsVisible)) != null);
            Assert.Contains("nur noch mit dem Notfallblatt lesbar", d!.Message);
            Click(d.FindControl<Button>("NoButton")!);
            Pump.Until(() => !d.IsVisible);
            Assert.NotNull(_host.Jobs.Get("Platte"));
            w.Close();
        }

        // Ruling T2 (M4): hat das gespeicherte Ziel inzwischen eine andere Ablage, bekommt das Ziel des Entwurfs beim Speichern eine neue Id
        [AvaloniaFact]
        public void BackupDialog_Save_StoreChangedMeanwhile_NewTargetId()
        {
            BackupJobDefinition j = _host.SaveBackup("Platte", Path.Combine(_host.Root, "platte"));
            string id = j.Targets[0].Id;
            TargetJobDialog d = Dialog(_host.LoadBackup("Platte"));
            Assert.True(_host.Jobs.Update(j.Id, x =>
            {
                var b = (BackupJobDefinition)x;
                b.SecretStamp = "0123456789abcdef";
                b.Targets[0].Store = TargetStore.Encrypted;
                b.Targets[0].Confirmed = "abcdef0123456789";
                return true;
            }));
            Click(d.Parts.Save);
            Pump.Until(() => !d.IsVisible);
            JobTarget saved = Assert.Single(_host.LoadBackup("Platte").Targets);
            Assert.NotEqual(id, saved.Id);
            Assert.Equal((TargetStore.TimeTravel, ""), (saved.Store, saved.Confirmed));
        }

        // „Ort des Ziels ändern“ bei einem Cloud-Ziel: Konto und Ordner aus den Feldern, Id bleibt; ein leeres Ordnerfeld wird abgelehnt (M5)
        [AvaloniaFact]
        public void BackupDialog_RelocateCloudTarget_AccountAndFolder_EmptyRefused()
        {
            var j = new BackupJobDefinition
            {
                Name = "Wolke",
                Sources = [new JobSource { Path = Path.Combine(_host.Root, "Quelle"), Name = "Quelle" }],
                Targets = [new JobTarget { Name = "Dropbox", Kind = JobTargetKind.Dropbox, Remote = "dropbox-1", Path = "Sicherung/Alt" }],
            };
            _host.Jobs.Save(j, null);
            _host.AccountList.Add(new CloudAccount("OneDrive", JobTargetKind.OneDrive, "onedrive-1"));
            TargetJobDialog d = Dialog(_host.LoadBackup("Wolke"));
            Pump.Until(() => Find(d, "Clou_d-Ziel hinzufügen").IsEnabled);
            TextBox folder = d.GetLogicalDescendants().OfType<TextBox>().Single(t => t.PlaceholderText == L.T("z. B. Sicherung/Archiv"));
            d.Parts.Targets.SelectedIndex = 0;
            Pump.Until(() => d.Options.Relocate.IsEnabled);

            folder.Text = "";
            Click(d.Options.Relocate);
            Pump.Until(() => (d.Parts.Error.Text ?? "").Contains("oberste Ebene des Kontos"));
            Assert.Equal(("dropbox-1", "Sicherung/Alt"), (d.Draft.Targets[0].Remote, d.Draft.Targets[0].Path));

            folder.Text = "/Sicherung/Neu/";
            Click(d.Options.Relocate);
            Pump.Until(() => d.Draft.Targets[0].Path == "Sicherung/Neu");
            JobTarget t = d.Draft.Targets[0];
            Assert.Equal((j.Targets[0].Id, JobTargetKind.OneDrive, "onedrive-1"), (t.Id, t.Kind, t.Remote));
            Assert.Contains("bleibt am alten Ort", d.Options.Effects.Text);
            d.Close();
        }

        // ---------- U6: Übernahme aus dem CSS ArchiveManager (Spec 4.14) ----------

        static string MessageOf(Window w) => w.FindControl<TextBlock>("MessageText")!.Text ?? "";

        /// <summary>
        /// Eine ArchiveManager-Installation zum Übernehmen unter <paramref name="env"/>: ini mit drei eigenen Abkürzungen (eine davon schon in
        /// Benennung), einer ab Werk und zwei ausgeschalteten (eine eigene, eine ab Werk); Ideenspeicher mit zwei Dateien (eine davon gibt es am Ziel schon).
        /// </summary>
        static (string Ini, string Ideas) Legacy(TestEnv env)
        {
            string dir = Directory.CreateDirectory(Path.Combine(env.Root, "archivemanager")).FullName;
            string ini = Path.Combine(dir, "CSS ArchiveManager.ini");
            File.WriteAllText(ini, "Sprache=de\r\nAbkuerzungen=Auftragsbestätigung=AB|Mietvertrag=MV|Versicherungsschein=VS|Lieferschein=LS|Kaufvertrag=KV|Nebenkostenabrechnung=NKA\r\n"
                + "AbkuerzungenAus=Lieferschein|Kaufvertrag\r\nAbkuerzungenGespeichert=1\r\n", new System.Text.UTF8Encoding(true));
            string ideas = Directory.CreateDirectory(Path.Combine(dir, "Woerter")).FullName;
            File.WriteAllText(Path.Combine(ideas, "eins.words"), "alt eins");
            File.WriteAllText(Path.Combine(ideas, "zwei.words"), "alt zwei");
            return (ini, ideas);
        }

        static MainWindow StartWithNaming(TestEnv env, AppRuntime rt)
        {
            MainWindow main = App.CreateMainWindow(rt);
            main.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            return main;
        }

        static IReadOnlyList<(string Long, string Short)> Terms(TestEnv env, AppRuntime rt)
        {
            Pump.Until(() => rt.Saver.Pending == 0);
            return new NamingStore(env.Store).Load().Senders.Terms;
        }

        [AvaloniaFact]
        public void ImportLegacy_AddsTermsToNaming_Message()
        {
            using var env = new TestEnv();
            var before = new SenderList();
            before.Add("Mietvertrag", "MVtr", term: true);
            before.Add("Stadtwerke Musterstadt", "SWM");
            new NamingStore(env.Store).Save(new NamingProfile(), before);
            (string ini, string ideas) = Legacy(env);
            AppRuntime rt = env.Start();
            MainWindow main = StartWithNaming(env, rt);
            string woerter = Path.Combine(Resilienz.ResilienzPaths.Check, "Woerter");
            Directory.CreateDirectory(woerter);
            File.WriteAllText(Path.Combine(woerter, "zwei.words"), "neu zwei");
            byte[] iniBytes = File.ReadAllBytes(ini);
            int picks = 0;
            main.Host.PickLegacyIni = () => { picks++; return Task.FromResult<string?>(ini); };
            main.Host.LegacyIdeasDir = ideas;

            Assert.True(rt.Commands.CanExecute("resilienz.importLegacy", main.NewContext()));
            _ = rt.Commands.ExecuteAsync("resilienz.importLegacy", main.NewContext());
            Pump.Until(() => MessageOf(main).Contains("Abkürzungen übernommen"));
            Assert.Equal("2 Abkürzungen übernommen, 1 schon vorhanden; 1 Dateien des Ideenspeichers übernommen, 1 schon vorhanden.", MessageOf(main));
            Assert.Equal(1, picks);

            IReadOnlyList<(string Long, string Short)> terms = Terms(env, rt);
            // vorhandene Langform bleibt mit ihrer Kurzform; neu als Begriffe: die eigenen, nicht die ab Werk und nicht die ausgeschaltete
            Assert.Contains(("Mietvertrag", "MVtr"), terms);
            Assert.Contains(("Versicherungsschein", "VS"), terms);
            Assert.Contains(("Nebenkostenabrechnung", "NKA"), terms);
            Assert.DoesNotContain(terms, t => t.Long is "Auftragsbestätigung" or "Lieferschein" or "Kaufvertrag");
            Assert.Equal("SWM", new NamingStore(env.Store).Load().Senders.ShortFor("Stadtwerke Musterstadt"));
            // Ideenspeicher: fehlende Datei kopiert, vorhandene bleibt; Originale unverändert
            Assert.Equal("alt eins", File.ReadAllText(Path.Combine(woerter, "eins.words")));
            Assert.Equal("neu zwei", File.ReadAllText(Path.Combine(woerter, "zwei.words")));
            Assert.Equal("alt zwei", File.ReadAllText(Path.Combine(ideas, "zwei.words")));
            Assert.Equal(iniBytes, File.ReadAllBytes(ini));
        }

        [AvaloniaFact]
        public void ImportLegacy_Repeat_AddsNothing()
        {
            using var env = new TestEnv();
            (string ini, string ideas) = Legacy(env);
            AppRuntime rt = env.Start();
            MainWindow main = StartWithNaming(env, rt);
            string? picked = ini;
            main.Host.PickLegacyIni = () => Task.FromResult<string?>(picked);
            main.Host.LegacyIdeasDir = ideas;

            _ = rt.Commands.ExecuteAsync("resilienz.importLegacy", main.NewContext());
            Pump.Until(() => MessageOf(main).Contains("Abkürzungen übernommen"));
            Assert.Equal("3 Abkürzungen übernommen, 0 schon vorhanden; 2 Dateien des Ideenspeichers übernommen, 0 schon vorhanden.", MessageOf(main));
            IReadOnlyList<(string Long, string Short)> first = Terms(env, rt);

            _ = rt.Commands.ExecuteAsync("resilienz.importLegacy", main.NewContext());
            Pump.Until(() => MessageOf(main).StartsWith("0 Abkürzungen"));
            Assert.Equal("0 Abkürzungen übernommen, 3 schon vorhanden; 0 Dateien des Ideenspeichers übernommen, 2 schon vorhanden.", MessageOf(main));
            Assert.Equal(first, Terms(env, rt));

            // abgebrochene Dateiwahl: nichts geschieht; fehlende ini: Meldung mit dem Pfad, nichts übernommen
            picked = null;
            Task<bool> none = rt.Commands.ExecuteAsync("resilienz.importLegacy", main.NewContext());
            Pump.Until(() => none.IsCompleted);
            Assert.StartsWith("0 Abkürzungen", MessageOf(main));
            picked = Path.Combine(env.Root, "fehlt", "CSS ArchiveManager.ini");
            _ = rt.Commands.ExecuteAsync("resilienz.importLegacy", main.NewContext());
            Pump.Until(() => MessageOf(main).Contains(picked));
            Assert.Equal(first, Terms(env, rt));
        }

        /// <summary>0.8.1 (Review T15 M3): Ein zweiter Aufruf, solange der erste läuft (Dateiwahl offen), startet keine zweite Übernahme.</summary>
        [AvaloniaFact]
        public void ImportLegacy_WhileRunning_SecondRefused()
        {
            using var env = new TestEnv();
            (string ini, string ideas) = Legacy(env);
            AppRuntime rt = env.Start();
            MainWindow main = StartWithNaming(env, rt);
            var pick = new TaskCompletionSource<string?>();
            int picks = 0;
            main.Host.PickLegacyIni = () => { picks++; return pick.Task; };
            main.Host.LegacyIdeasDir = ideas;

            Task<bool> first = rt.Commands.ExecuteAsync("resilienz.importLegacy", main.NewContext());
            Pump.Until(() => picks == 1);
            Task<bool> second = rt.Commands.ExecuteAsync("resilienz.importLegacy", main.NewContext());
            Pump.Until(() => second.IsCompleted);
            Assert.Equal(1, picks);
            Assert.Contains("läuft schon", MessageOf(main));

            pick.SetResult(ini);
            Pump.Until(() => first.IsCompleted && MessageOf(main).Contains("Abkürzungen übernommen"));
            Assert.Equal("3 Abkürzungen übernommen, 0 schon vorhanden; 2 Dateien des Ideenspeichers übernommen, 0 schon vorhanden.", MessageOf(main));
        }

        [AvaloniaFact]
        public void ImportLegacyCommand_PaletteOnly_Resilienz()
        {
            var r = new CommandRegistry();
            BackupCommands.Register(r);
            CommandDef import = r.All.Single(x => x.Id == "resilienz.importLegacy");
            Assert.Equal(("Aus dem CSS ArchiveManager übernehmen …", "Resilienz"), (import.Name, import.Category));
            var ui = new FakeUiHost();
            var services = new AppServices { Visits = new VisitStore(), Favorites = new Favorites(), Keys = KeyMap.FromTemplate("commander") };
            var c = new CommandContext { Ws = null!, Platform = new FakePlatform(), Ui = ui, Services = services };
            Assert.True(r.CanExecute("resilienz.importLegacy", c));   // braucht keine Jobs
            Task<bool> run = r.ExecuteAsync("resilienz.importLegacy", c);
            Pump.Until(() => run.IsCompleted);
            Assert.Equal(["ImportLegacyAsync"], ui.Calls);
            // nur in der Befehlspalette, nicht im Menü
            Assert.DoesNotContain(MainWindow.MenuBarMenus.SelectMany(a => a.Items), x => x.CommandId == "resilienz.importLegacy");
        }
    }
}
