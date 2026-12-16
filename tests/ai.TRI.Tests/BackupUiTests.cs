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
            _ = rt.Commands.ExecuteAsync("backup.open", main.NewContext());
            Pump.Until(() => true);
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
            Assert.False(o.Encrypted.IsEnabled);
            Assert.Contains("kommt mit dem nächsten Schritt", ToolTip.GetTip(o.Encrypted) as string);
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

            // Zeitreise-Ziel gewählt: verschlüsselt kommt erst mit dem nächsten Schritt – nichts hinzugefügt
            d.Parts.Targets.SelectedIndex = 1;
            Pump.Until(() => d.Options.OtherStore.IsEnabled);
            Click(d.Options.OtherStore);
            Pump.Until(() => (d.Parts.Error.Text ?? "").Contains("kommt mit dem nächsten Schritt"));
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
            Pump.Until(() => _host.Calls.Contains("run:Platte"));
            Assert.Equal(["run:Platte"], _host.Calls);   // kein Probelauf
            Assert.DoesNotContain(w.OwnedWindows.OfType<TargetConfirmDialog>(), x => x.IsVisible);
            Pump.Until(() => w.Parts.Full.IsEnabled);
            Click(w.Parts.Full);
            Pump.Until(() => _host.Calls.Contains("run:Platte:full"));
            Assert.Equal(["run:Platte", "run:Platte:full"], _host.Calls);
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
            Assert.True(r.ExecuteAsync("backup.new", c).Result);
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
    }
}
