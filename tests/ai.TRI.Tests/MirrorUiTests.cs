using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Views;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>Ersatz des Sicherungskerns für die Spiegel-Fenster: Jobs in einem Temp-Einstellungsort, Ordnerwahl aus einer Liste, Aufrufe mitgeschrieben.</summary>
    sealed class FakeTargetJobHost : ITargetJobHost, IDisposable
    {
        public readonly string Root = Path.Combine(Path.GetTempPath(), "aitri-mirrorui-" + Guid.NewGuid().ToString("N"));
        public readonly List<string> Calls = [];
        public readonly Queue<string?> Folders = new();
        public readonly List<CloudAccount> AccountList = [];
        public readonly List<string> CheckResult = [];
        public readonly Dictionary<string, TargetRunState> States = [];
        /// <summary>Probelauf: je Ziel diese Vorschau (Fingerabdruck wie der echte Ersatz aus dem übergebenen Job); null = Standard.</summary>
        public Func<TargetJob, JobTarget, TargetPreview>? Preview;
        /// <summary>Probelauf hängt, bis abgebrochen (Test des Abbruchs).</summary>
        public bool DryHangs;
        /// <summary>Wird nach dem Probelauf aufgerufen (z. B. um den Job inzwischen zu ändern).</summary>
        public Action? AfterDry;

        /// <summary><paramref name="kind"/>: „spiegeln“ (Vorgabe) oder „sichern“ – welche Jobs die Fenster zeigen und anlegen. <paramref name="secrets"/>:
        /// „sichern“ mit Kennwortspeicher (sonst ohne <see cref="Backup"/>, wie eine Fassung ohne geschützten Ort für Kennwörter).</summary>
        public FakeTargetJobHost(string kind = "spiegeln", bool secrets = true)
        {
            Kind = kind;
            Directory.CreateDirectory(Root);
            Jobs = new JobStore(Root);
            if (kind == BackupJobDefinition.Art && secrets) BackupFake = new FakeBackupHost(Jobs);
        }

        public string Kind { get; }

        /// <summary>Bei „sichern“: der Ersatz des Sicherungskerns für die Verschlüsselung (Task 10).</summary>
        public FakeBackupHost? BackupFake { get; }
        public IBackupHost? Backup => BackupFake;
        public TargetJob NewJob() => Kind == BackupJobDefinition.Art ? new BackupJobDefinition() : new MirrorJob();
        public string NotConfirmedText(TargetJob job, JobTarget t) => "Grund " + t.Name;

        public void Dispose()
        {
            try { Directory.Delete(Root, true); } catch (IOException) { }
        }

        public JobStore Jobs { get; }
        public event Action<string>? RunChanged;
        public void Raise(string name) => RunChanged?.Invoke(name);
        /// <summary>Jobs, die hier gerade laufen (für „läuft …“ und Abbrechen).</summary>
        public readonly HashSet<string> Busy = new(StringComparer.OrdinalIgnoreCase);
        public bool IsBusy(string jobName) => Busy.Contains(jobName);

        /// <summary>Ergebnis eines echten Laufs (z. B. ein Ziel noch nicht eingerichtet); null = kein Ergebnis.</summary>
        public Func<string, JobRunOptions, RunResult?>? RunResult;

        public Task<RunResult?> StartRunAsync(string jobName, JobRunOptions options)
        {
            Calls.Add("run:" + jobName + (options.Full ? ":full" : "") + (options.DryRun ? ":dry" : "") + (options.NoClaim ? ":noclaim" : "")
                + (options.TargetId is { } t ? ":" + t : ""));
            return Task.FromResult(RunResult?.Invoke(jobName, options));
        }

        public void CancelRun(string jobName) => Calls.Add("cancel:" + jobName);

        public async Task<IReadOnlyList<TargetPreview>> DryRunAsync(TargetJob job, IReadOnlyCollection<string>? targets, bool full, Action<string> progress,
            CancellationToken ct)
        {
            Calls.Add("dry:" + job.Name + (full ? ":full" : "") + (targets == null ? "" : ":" + string.Join(",", targets.Select(id => job.Targets.First(t => t.Id == id).Name))));
            if (DryHangs) await Task.Delay(Timeout.Infinite, ct);
            var list = job.Targets.Where(t => targets == null || targets.Contains(t.Id))
                .Select(t => Preview?.Invoke(job, t) ?? Ok(job, t, 1, 0, ["Docs/alt.txt"])).ToList();
            AfterDry?.Invoke();
            return list;
        }

        /// <summary>Eine gelungene Vorschau mit dem Fingerabdruck des übergebenen Jobs.</summary>
        public static TargetPreview Ok(TargetJob job, JobTarget t, int copy, int change, string[] deletes) =>
            new(t.Id, t.Name, job.Fingerprint(t), "in Ordnung", true, copy, change, deletes.Length, deletes.Take(TargetPreview.MaxShown).ToList(),
                [$"— {t.Name}: in Ordnung – {copy} neu, {change} geändert, {deletes.Length} gelöscht", "+ Docs/a.txt", .. deletes.Select(d => "- " + d)]);

        public IReadOnlyList<TargetRunState> History(TargetJob job) => job.Targets.Where(t => States.ContainsKey(t.Id)).Select(t => States[t.Id]).ToList();
        public IReadOnlyList<CloudAccount> Accounts() => AccountList;
        public IReadOnlyList<string> Check(TargetJob job) => CheckResult;
        public string SourceName(string path, IEnumerable<string> taken) => Path.GetFileName(path.TrimEnd('/', '\\'));
        public void Forget(TargetJob job) => Calls.Add("forget:" + job.Name);
        public Task<string?> PickFolderAsync(Window owner, string title) => Task.FromResult(Folders.Count > 0 ? Folders.Dequeue() : null);
        public void Open(string path) => Calls.Add("open:" + path);
        public void Notify(string text, bool error) => Calls.Add("notify:" + text);

        public bool Pending;
        public readonly Queue<FakeLogin> Logins = new();
        public string? SignOutReason;

        public bool FullPending(TargetJob job) => Pending;

        public IAccountLogin NewLogin(JobTargetKind kind, string name, string? clientId, string? clientSecret)
        {
            Calls.Add($"login:{kind}:{name}:{clientId}:{clientSecret}");
            FakeLogin l = Logins.Dequeue();
            l.Account = new CloudAccount(name, kind, "remote-neu");
            return l;
        }

        public IAccountLogin Relogin(CloudAccount account)
        {
            Calls.Add("relogin:" + account.Name);
            FakeLogin l = Logins.Dequeue();
            l.Account = account;
            return l;
        }

        public string? SignOut(CloudAccount account)
        {
            Calls.Add("signout:" + account.Name);
            return SignOutReason;
        }

        public string LoginHint(JobTargetKind kind) => "Hinweis " + kind;

        /// <summary>Zielvergleich: diese Quelle (null = keine, Grund „nicht vergleichbar“); verschlüsselt immer null mit dem Grund des Fensters.</summary>
        public Func<TargetJob, JobTarget, ITargetCompareSource?>? Compare;
        /// <summary>Geöffnete Zielvergleiche.</summary>
        public readonly List<ITargetCompareSource> Opened = [];

        public ITargetCompareSource? CompareSource(TargetJob job, JobTarget t, out string? whyNot)
        {
            Calls.Add("compare:" + job.Name + ":" + t.Name);
            if (!TargetJobTexts.Comparable(t))
            {
                whyNot = TargetJobTexts.CompareEncrypted;
                return null;
            }
            ITargetCompareSource? s = Compare?.Invoke(job, t);
            whyNot = s == null ? "nicht vergleichbar" : null;
            return s;
        }

        public void OpenCompare(ITargetCompareSource source) => Opened.Add(source);

        /// <summary>Ein gespeicherter Job, alle Ziele bestätigt.</summary>
        public MirrorJob Save(string name, params string[] targets) => Save(name, true, targets);

        public MirrorJob Save(string name, bool confirmed, params string[] targets)
        {
            var j = new MirrorJob { Name = name, Sources = [new JobSource { Path = Path.Combine(Root, "Quelle"), Name = "Quelle" }] };
            foreach (string t in targets) j.Targets.Add(new JobTarget { Name = Path.GetFileName(t), Path = t });
            if (confirmed) foreach (JobTarget t in j.Targets) j.Confirm(t.Id, j.Fingerprint(t));
            Jobs.Save(j, null);
            return j;
        }

        public MirrorJob Load(string name) => (MirrorJob)Jobs.Get(name)!;

        /// <summary>Ein gespeicherter Job „sichern“ mit Zeitreise-Zielen (Ordner) und einer Quelle.</summary>
        public BackupJobDefinition SaveBackup(string name, params string[] targets)
        {
            var j = new BackupJobDefinition { Name = name, Sources = [new JobSource { Path = Path.Combine(Root, "Quelle"), Name = "Quelle" }] };
            foreach (string t in targets) j.Targets.Add(new JobTarget { Name = Path.GetFileName(t), Path = t });
            Jobs.Save(j, null);
            return j;
        }

        public BackupJobDefinition LoadBackup(string name) => (BackupJobDefinition)Jobs.Get(name)!;
    }

    /// <summary>Anmeldung nach Drehbuch: jeder Start/Send geht zum nächsten Schritt (Phase, Auswahl); merkt Antworten, Abbruch, Aufräumen.</summary>
    sealed class FakeLogin : IAccountLogin
    {
        public readonly Queue<(AccountLoginPhase Phase, string[] Choices, bool Browser)> Script = new();
        public readonly List<string?> Answers = [];
        public bool Cancelled, CleanedUp;
        public ManualResetEventSlim? Gate;

        public CloudAccount Account { get; set; } = new("", JobTargetKind.Dropbox, "");
        public AccountLoginPhase Phase { get; private set; } = AccountLoginPhase.Auto;
        public string Error { get; set; } = "Anmeldung abgelehnt";
        public string Question => "Frage?";
        public IReadOnlyList<KeyValuePair<string, string>> Choices { get; private set; } = [];
        public string? Default => Choices.Count > 0 ? Choices[^1].Key : null;
        public bool Secret => false;
        public bool OpensBrowser { get; private set; }

        public void Start() => Next();

        public void Send(string? answer)
        {
            Answers.Add(answer);
            Gate?.Wait(TimeSpan.FromSeconds(10));
            if (Cancelled)
            {
                Phase = AccountLoginPhase.Cancelled;
                return;
            }
            Next();
        }

        public void Cancel()
        {
            Cancelled = true;
            Gate?.Set();
            if (Phase is AccountLoginPhase.Ask or AccountLoginPhase.Auto) Phase = AccountLoginPhase.Cancelled;
        }

        public void CleanUp() => CleanedUp = true;

        void Next()
        {
            var (phase, choices, browser) = Script.Dequeue();
            Phase = phase;
            Choices = choices.Select(c => new KeyValuePair<string, string>(c, c.ToUpperInvariant())).ToList();
            OpensBrowser = browser;
        }
    }

    /// <summary>„Daten verteilen › Spiegeln“ (U4 Teil 2): Liste der Spiegel-Jobs, Probelauf, Jetzt ausführen, Job-Dialog.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public sealed class MirrorUiTests : IDisposable
    {
        readonly FakeTargetJobHost _host = new();

        public MirrorUiTests() => L.Init("de");

        public void Dispose()
        {
            _host.Dispose();
            L.Init(L.Detect());
        }

        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        TargetJobWindow Open()
        {
            var w = new TargetJobWindow(_host);
            w.Show();
            Pump.Until(() => !w.Loading && w.IsVisible);
            Pump.Until(() => !w.Loading);
            return w;
        }

        [AvaloniaFact]
        public void List_ShowsJobs_DetailPerTarget()
        {
            MirrorJob a = _host.Save("NAS", Path.Combine(_host.Root, "nas"));
            _host.Save("Zweiter", Path.Combine(_host.Root, "z1"), Path.Combine(_host.Root, "z2"));
            _host.States[a.Targets[0].Id] = new TargetRunState(a.Targets[0].Id, "in Ordnung", new DateTime(2026, 12, 15, 22, 0, 0), "log.txt", true);
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 2);
            Assert.Equal(["NAS", "Zweiter"], w.Rows.Select(r => r.Job.Name));
            Assert.Contains("noch nie gelaufen", w.Rows[0].Last);
            Assert.Contains("ohne Zeitplan", w.Rows[0].Last);
            Assert.Equal("Quelle  →  nas", w.Rows[0].Route);
            Assert.Equal(0, w.Parts.List.SelectedIndex);
            Assert.Contains("in Ordnung", w.Parts.Detail.Text);

            w.Parts.List.SelectedIndex = 1;
            Pump.Until(() => (w.Parts.Detail.Text ?? "").Contains("noch nie gespiegelt"));
            w.Close();
        }

        [AvaloniaFact]
        public void Empty_Hint()
        {
            TargetJobWindow w = Open();
            Assert.Empty(w.Rows);
            Assert.Contains("Noch kein Spiegel-Job", w.Parts.Status.Text);
            Assert.False(w.Parts.Run.IsEnabled);
            Assert.False(w.Parts.DryRunButton.IsEnabled);
            w.Close();
        }

        [AvaloniaFact]
        public void Run_And_DryRun()
        {
            _host.Save("NAS", Path.Combine(_host.Root, "nas"));
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && w.Parts.Run.IsEnabled);
            Click(w.Parts.Run);
            Pump.Until(() => _host.Calls.Contains("run:NAS"));

            Click(w.Parts.DryRunButton);
            Pump.Until(() => (w.Parts.Status.Text ?? "").Contains("Probelauf fertig"));
            Assert.True(w.Parts.DryRun.IsVisible);
            Assert.Contains("+ Docs/a.txt", w.Parts.DryRun.Text);
            Assert.Contains("dry:NAS", _host.Calls);
            w.Close();
        }

        [AvaloniaFact]
        public void ReloadsWhenRunChanges()
        {
            TargetJobWindow w = Open();
            Assert.Empty(w.Rows);
            _host.Save("Neu", Path.Combine(_host.Root, "n"));
            _host.Raise("Neu");
            Pump.Until(() => w.Rows.Count == 1);
            w.Close();
        }

        [AvaloniaFact]
        public void Dialog_NewJob_Saves()
        {
            string src = Path.Combine(_host.Root, "Daten", "Archiv");
            string dst = Path.Combine(_host.Root, "Stick", "Spiegel");
            var d = new TargetJobDialog(null, _host);
            d.Show();
            var p = d.Parts;
            p.Name.Text = "Stick";

            // ohne Quelle und Ziel: Grund, nichts gespeichert
            Click(p.Save);
            Pump.Until(() => (p.Error.Text ?? "").Length > 0);
            Assert.Equal("Der Job braucht mindestens eine Quelle.", p.Error.Text);

            _host.Folders.Enqueue(src);
            Click(Find(d, "_Quelle hinzufügen …"));
            Pump.Until(() => d.Draft.Sources.Count == 1);
            Assert.Equal("Archiv", d.Draft.Sources[0].Name);
            _host.Folders.Enqueue(dst);
            Click(Find(d, "_Ordner als Ziel …"));
            Pump.Until(() => d.Draft.Targets.Count == 1);
            Assert.Equal(("Spiegel", JobTargetKind.Local), (d.Draft.Targets[0].Name, d.Draft.Targets[0].Kind));

            // täglich ohne gültige Uhrzeit
            p.Schedule.SelectedIndex = (int)ScheduleKind.DailyAt;
            p.At.Text = "25:99";
            Click(p.Save);
            Pump.Until(() => (p.Error.Text ?? "").Contains("Uhrzeit"));

            // Einwand des Kerns (z. B. Ziel in der Quelle)
            p.At.Text = "22:15";
            _host.CheckResult.Add("Das Ziel liegt in einer Quelle.");
            Click(p.Save);
            Pump.Until(() => p.Error.Text == "Das Ziel liegt in einer Quelle.");
            Assert.Empty(_host.Jobs.All());

            _host.CheckResult.Clear();
            p.Excludes.Text = "*.tmp\nCache\n";
            Click(p.Save);
            Pump.Until(() => !d.IsVisible);
            MirrorJob saved = Assert.IsType<MirrorJob>(Assert.Single(_host.Jobs.All()));
            Assert.Equal("Stick", saved.Name);
            Assert.Equal(src, saved.Sources[0].Path);
            Assert.Equal(dst, saved.Targets[0].Path);
            Assert.Equal(new Schedule(ScheduleKind.DailyAt, 60, new TimeOnly(22, 15)), saved.Schedule);
            Assert.Equal(["*.tmp", "Cache"], saved.Excludes);
        }

        [AvaloniaFact]
        public void Dialog_Edit_KeepsTargetIds_CloudFromAccount()
        {
            MirrorJob j = _host.Save("NAS", Path.Combine(_host.Root, "nas"));
            string id = j.Targets[0].Id;
            _host.AccountList.Add(new CloudAccount("Meine Dropbox", JobTargetKind.Dropbox, "dropbox-1a2b3c4d"));
            var d = new TargetJobDialog(j, _host);
            d.Show();
            Pump.Until(() => Find(d, "Clou_d-Ziel hinzufügen").IsEnabled);
            d.GetLogicalDescendants().OfType<TextBox>().Single(t => t.PlaceholderText == L.T("z. B. Spiegel/Archiv")).Text = "/Spiegel/NAS/";
            Click(Find(d, "Clou_d-Ziel hinzufügen"));
            Pump.Until(() => d.Draft.Targets.Count == 2);
            JobTarget cloud = d.Draft.Targets[1];
            Assert.Equal(("Meine Dropbox", JobTargetKind.Dropbox, "dropbox-1a2b3c4d", "Spiegel/NAS"), (cloud.Name, cloud.Kind, cloud.Remote, cloud.Path));
            d.Parts.Name.Text = "NAS neu";
            Click(d.Parts.Save);
            Pump.Until(() => !d.IsVisible);
            MirrorJob saved = Assert.IsType<MirrorJob>(Assert.Single(_host.Jobs.All()));
            Assert.Equal(("NAS neu", j.Id, id), (saved.Name, saved.Id, saved.Targets[0].Id));
            Assert.Equal(2, saved.Targets.Count);
            Assert.Equal("NAS", j.Name);   // das Original bleibt unberührt
        }

        [AvaloniaFact]
        public void FullRun_RunsWithFullOption()
        {
            _host.Save("NAS", Path.Combine(_host.Root, "nas"));
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && w.Parts.Full.IsEnabled);
            Assert.DoesNotContain("Abgleichlauf", w.Parts.Detail.Text);
            Click(w.Parts.Full);
            Pump.Until(() => _host.Calls.Contains("run:NAS:full"));
            Assert.Equal(["run:NAS:full"], _host.Calls);   // keine Anforderungsdatei mehr: der Lauf selbst ist der Abgleich
            Pump.Until(() => w.Parts.Run.IsEnabled);
            Click(w.Parts.Run);
            Pump.Until(() => _host.Calls.Contains("run:NAS"));
            Assert.Equal(["run:NAS:full", "run:NAS"], _host.Calls);
            w.Close();
        }

        // ein abgebrochener Abgleichlauf hinterlässt seine Marke: die Liste sagt, dass der nächste Lauf abgleicht
        [AvaloniaFact]
        public void FullPending_ShownInDetail()
        {
            _host.Save("NAS", Path.Combine(_host.Root, "nas"));
            _host.Pending = true;
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && (w.Parts.Detail.Text ?? "").Contains("nächste Lauf ist ein Abgleichlauf"));
            w.Close();
        }

        // Abbrechen bricht einen Lauf des gewählten Jobs ab, der hier läuft (Token des Laufs)
        [AvaloniaFact]
        public void Cancel_RunningJob_CancelsRun()
        {
            _host.Save("NAS", Path.Combine(_host.Root, "nas"));
            _host.Busy.Add("NAS");
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && w.Parts.Cancel.IsEnabled);
            Assert.False(w.Parts.Run.IsEnabled);
            Click(w.Parts.Cancel);
            Assert.Equal(["cancel:NAS"], _host.Calls);
            Assert.Contains("wird abgebrochen", w.Parts.Status.Text);
            _host.Busy.Clear();
            _host.Raise("NAS");
            Pump.Until(() => !w.Parts.Cancel.IsEnabled && w.Parts.Run.IsEnabled);
            w.Close();
        }

        // ---------- Erstlauf-Bestätigung (R4) ----------

        static TargetConfirmDialog WaitConfirm(Window owner)
        {
            TargetConfirmDialog? d = null;
            Pump.Until(() => (d = owner.OwnedWindows.OfType<TargetConfirmDialog>().FirstOrDefault(x => x.IsVisible)) != null);
            return d!;
        }

        [AvaloniaFact]
        public void RunNow_Unconfirmed_DryRunFirst_ConfirmStoresThenRuns()
        {
            MirrorJob j = _host.Save("NAS", false, Path.Combine(_host.Root, "nas"), Path.Combine(_host.Root, "platte"));
            j.Confirm(j.Targets[1].Id, j.Fingerprint(j.Targets[1]));   // nur „platte“ ist schon bestätigt
            _host.Jobs.Save(j, "NAS");
            _host.Preview = (job, t) => FakeTargetJobHost.Ok(job, t, 3, 1, [.. Enumerable.Range(1, 25).Select(i => $"Docs/alt{i:00}.txt")]);
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && w.Parts.Run.IsEnabled);
            Click(w.Parts.Run);
            TargetConfirmDialog d = WaitConfirm(w);
            Assert.Equal(["dry:NAS:nas"], _host.Calls);   // nur das unbestätigte Ziel, kein Abgleich
            Assert.False(w.Parts.Run.IsEnabled || w.Parts.Full.IsEnabled || w.Parts.DryRunButton.IsEnabled);   // kein zweiter Start dazwischen
            Assert.Equal("Bestätigen und _spiegeln", d.Parts.Confirm.Content);
            Assert.Equal("Ab_brechen", d.Parts.Cancel.Content);
            string text = string.Join("\n", d.Texts);
            Assert.Contains("nas", text);
            Assert.Contains("3 kopieren, 1 ändern, 25 löschen", text);
            Assert.Contains("Docs/alt01.txt", text);
            Assert.Contains("Docs/alt20.txt", text);
            Assert.DoesNotContain("Docs/alt21.txt", text);   // die ersten 20
            Assert.Contains(L.F("… und {0} weitere", 5), text);
            Assert.True(d.Parts.Confirm.IsEnabled);
            Assert.True(d.Parts.Cancel.IsDefault);   // Vorgabe: Abbrechen
            Assert.True(w.Parts.DryRun.IsVisible);   // was der Probelauf zeigte, steht auch im Fenster
            Click(d.Parts.Confirm);
            Pump.Until(() => _host.Calls.Contains("run:NAS"));
            MirrorJob back = _host.Load("NAS");
            Assert.All(back.Targets, t => Assert.True(back.IsConfirmed(t)));
            w.Close();
        }

        [AvaloniaFact]
        public void RunNow_Unconfirmed_Cancel_NothingStoredNothingRun()
        {
            _host.Save("NAS", false, Path.Combine(_host.Root, "nas"));
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && w.Parts.Run.IsEnabled);
            Click(w.Parts.Run);
            TargetConfirmDialog d = WaitConfirm(w);
            Click(d.Parts.Cancel);
            Pump.Until(() => !d.IsVisible && w.Parts.Run.IsEnabled);
            Assert.DoesNotContain("run:NAS", _host.Calls);
            Assert.Equal("", _host.Load("NAS").Targets[0].Confirmed);
            w.Close();
        }

        [AvaloniaFact]
        public void RunNow_DryRunCancelled_NoDialogNothingRun()
        {
            _host.Save("NAS", false, Path.Combine(_host.Root, "nas"));
            _host.DryHangs = true;
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && w.Parts.Run.IsEnabled);
            Click(w.Parts.Run);
            Pump.Until(() => w.Parts.Cancel.IsEnabled);
            Assert.False(w.Parts.Run.IsEnabled);
            Click(w.Parts.Cancel);
            Pump.Until(() => (w.Parts.Status.Text ?? "").Contains("abgebrochen") && w.Parts.Run.IsEnabled);
            Assert.DoesNotContain(w.OwnedWindows.OfType<TargetConfirmDialog>(), x => x.IsVisible);
            Assert.DoesNotContain("run:NAS", _host.Calls);
            Assert.Equal("", _host.Load("NAS").Targets[0].Confirmed);
            w.Close();
        }

        // E15: bestätigt wird nur, was der Probelauf sah – hat sich der Ort seither geändert, nichts speichern und nicht laufen
        [AvaloniaFact]
        public void RunNow_ChangedSinceDryRun_NothingStoredNothingRun()
        {
            _host.Save("NAS", false, Path.Combine(_host.Root, "nas"));
            _host.AfterDry = () =>
            {
                MirrorJob k = _host.Load("NAS");
                k.Targets[0].Path = Path.Combine(_host.Root, "anders");
                _host.Jobs.Save(k, "NAS");
            };
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && w.Parts.Run.IsEnabled);
            Click(w.Parts.Run);
            TargetConfirmDialog d = WaitConfirm(w);
            Click(d.Parts.Confirm);
            Pump.Until(() => (w.Parts.Status.Text ?? "").Contains("seit dem Probelauf geändert"));
            Assert.DoesNotContain("run:NAS", _host.Calls);
            Assert.Equal("", _host.Load("NAS").Targets[0].Confirmed);
            w.Close();
        }

        // Nur Ziele, deren Probelauf gelang, lassen sich bestätigen
        [AvaloniaFact]
        public void RunNow_DryRunFailed_CannotConfirm()
        {
            _host.Save("NAS", false, Path.Combine(_host.Root, "nas"));
            _host.Preview = (job, t) => new TargetPreview(t.Id, t.Name, job.Fingerprint(t), "Ziel nicht erreichbar", false, 0, 0, 0, [], []);
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && w.Parts.Run.IsEnabled);
            Click(w.Parts.Run);
            TargetConfirmDialog d = WaitConfirm(w);
            Assert.False(d.Parts.Confirm.IsEnabled);
            Assert.Contains("Ziel nicht erreichbar", string.Join("\n", d.Texts));
            Click(d.Parts.Cancel);
            Pump.Until(() => !d.IsVisible);
            Assert.DoesNotContain("run:NAS", _host.Calls);
            w.Close();
        }

        [AvaloniaFact]
        // vor einem Abgleichlauf zeigt die Bestätigung den Probelauf des Abgleichs (was er wirklich löschen würde), danach der Abgleichlauf
        public void FullRun_Unconfirmed_FullDryRun_ThenFullRun()
        {
            _host.Save("NAS", false, Path.Combine(_host.Root, "nas"));
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && w.Parts.Full.IsEnabled);
            Click(w.Parts.Full);
            TargetConfirmDialog d = WaitConfirm(w);
            Assert.Equal(["dry:NAS:full:nas"], _host.Calls);
            Click(d.Parts.Confirm);
            Pump.Until(() => _host.Calls.Contains("run:NAS:full"));
            Assert.Equal(["dry:NAS:full:nas", "run:NAS:full"], _host.Calls);
            w.Close();
        }

        // Die Liste sagt, welches Ziel nicht bestätigt ist und warum – so versteht man, warum ein Zeitplan-Lauf es ausließ
        [AvaloniaFact]
        public void List_MarksUnconfirmedTargets_WithReason()
        {
            MirrorJob j = _host.Save("NAS", false, Path.Combine(_host.Root, "nas"), Path.Combine(_host.Root, "platte"));
            j.Confirm(j.Targets[1].Id, j.Fingerprint(j.Targets[1]));
            j.Targets[1].Path = Path.Combine(_host.Root, "platte-neu");   // nach der Bestätigung geändert
            _host.Jobs.Save(j, "NAS");
            _host.Save("Fertig", Path.Combine(_host.Root, "fertig"));
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 2);
            TargetJobRow nas = w.Rows.Single(r => r.Job.Name == "NAS");
            Assert.Equal(["nas: nicht bestätigt", "platte: nicht bestätigt"], nas.Unconfirmed.Select(u => u.Text));
            Assert.Contains("Neues Ziel", nas.Unconfirmed[0].Why);
            Assert.Contains("geändert", nas.Unconfirmed[1].Why);
            Assert.Empty(w.Rows.Single(r => r.Job.Name == "Fertig").Unconfirmed);

            // im Fenster: Zeile mit Tooltip und Hilfetext für Bildschirmleser, Detail mit Grund
            TextBlock mark = w.Parts.List.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Text == "nas: nicht bestätigt");
            Assert.Equal(nas.Unconfirmed[0].Why, ToolTip.GetTip(mark));
            Assert.Equal(nas.Unconfirmed[0].Why, Avalonia.Automation.AutomationProperties.GetHelpText(mark));
            w.Parts.List.SelectedIndex = w.Rows.ToList().IndexOf(nas);
            Pump.Until(() => (w.Parts.Detail.Text ?? "").Contains("nicht bestätigt"));
            Assert.Contains(nas.Unconfirmed[1].Why, w.Parts.Detail.Text);
            w.Close();
        }

        [AvaloniaFact]
        public void Dialog_DuplicateTargetNames_RefusedBeforeSave()
        {
            var j = new MirrorJob
            {
                Name = "Doppelt",
                Sources = [new JobSource { Path = Path.Combine(_host.Root, "Quelle"), Name = "Quelle" }],
                Targets = [new JobTarget { Name = "NAS", Path = Path.Combine(_host.Root, "a") }, new JobTarget { Name = " nas", Path = Path.Combine(_host.Root, "b") }],
            };
            var d = new TargetJobDialog(j, _host);
            d.Show();
            Click(d.Parts.Save);
            Pump.Until(() => (d.Parts.Error.Text ?? "").Length > 0);
            Assert.Contains("Zwei Ziele heißen", d.Parts.Error.Text);
            Assert.Empty(_host.Jobs.All());
            d.Close();
        }

        // Der Job-Editor zeigt je Ziel „bestätigt“ bzw. „nicht bestätigt“ – auch gleich nach einer Änderung der Quellen
        [AvaloniaFact]
        public void Dialog_ShowsConfirmationPerTarget()
        {
            MirrorJob j = _host.Save("NAS", Path.Combine(_host.Root, "nas"));
            var d = new TargetJobDialog(j, _host);
            d.Show();
            Assert.EndsWith("– bestätigt", Assert.Single(d.Parts.Targets.ItemsSource!.Cast<string>()));
            _host.Folders.Enqueue(Path.Combine(_host.Root, "Mehr"));
            Click(Find(d, "_Quelle hinzufügen …"));
            Pump.Until(() => d.Draft.Sources.Count == 2);
            Assert.EndsWith("– nicht bestätigt", Assert.Single(d.Parts.Targets.ItemsSource!.Cast<string>()));
            d.Close();
        }

        [AvaloniaFact]
        public void ConfirmDialog_TextsAndKeys_English()
        {
            L.Init("en");
            var t = new JobTarget { Name = "NAS", Path = "x" };
            var job = new MirrorJob { Targets = [t] };
            var d = new TargetConfirmDialog("Job", [FakeTargetJobHost.Ok(job, t, 2, 0, ["Docs/x.txt"])]);
            Assert.Equal("Confirm and _mirror", d.Parts.Confirm.Content);
            Assert.Equal("Can_cel", d.Parts.Cancel.Content);
            Assert.True(d.Parts.Cancel.IsCancel);
            Assert.Contains("2 to copy, 0 to change, 1 to delete", string.Join("\n", d.Texts));
            Assert.Contains("Docs/x.txt", string.Join("\n", d.Texts));
        }

        static FakeLogin Login(params (AccountLoginPhase, string[], bool)[] steps)
        {
            var l = new FakeLogin();
            foreach (var s in steps) l.Script.Enqueue(s);
            return l;
        }

        [AvaloniaFact]
        public void AccountDialog_NewDropbox_AutoBrowserThenQuestion_Done()
        {
            FakeLogin l = Login((AccountLoginPhase.Auto, [], true), (AccountLoginPhase.Ask, ["a", "b"], false), (AccountLoginPhase.Done, [], false));
            _host.Logins.Enqueue(l);
            _host.AccountList.Add(new CloudAccount("Dropbox", JobTargetKind.Dropbox, "dropbox-1"));
            var owner = new Window();
            owner.Show();
            var d = new AccountDialog(_host, null, _host.AccountList);
            Task<CloudAccount?> result = d.ShowDialog<CloudAccount?>(owner);
            Pump.Until(() => d.IsVisible);
            Assert.Equal("Dropbox 2", d.Parts.Name.Text);   // freier Name
            Click(d.Parts.Login);
            Pump.Until(() => d.Parts.Next.IsVisible);
            Assert.Equal(["A", "B"], d.Parts.Choice.ItemsSource!.Cast<string>());
            Assert.Equal(1, d.Parts.Choice.SelectedIndex);   // Vorgabe
            d.Parts.Choice.SelectedIndex = 0;
            Click(d.Parts.Next);
            Pump.Until(() => result.IsCompleted);
            Assert.Equal(new CloudAccount("Dropbox 2", JobTargetKind.Dropbox, "remote-neu"), result.Result);
            Assert.Equal([null, "a"], l.Answers);
            Assert.Contains("login:Dropbox:Dropbox 2::", _host.Calls);
            Assert.False(l.CleanedUp);
            owner.Close();
        }

        [AvaloniaFact]
        public void AccountDialog_Google_PassesOwnClientId()
        {
            _host.Logins.Enqueue(Login((AccountLoginPhase.Done, [], false)));
            var owner = new Window();
            owner.Show();
            var d = new AccountDialog(_host, null, []);
            Task<CloudAccount?> result = d.ShowDialog<CloudAccount?>(owner);
            Pump.Until(() => d.IsVisible);
            d.Parts.Kind.SelectedIndex = 2;
            Assert.Equal("Google Drive", d.Parts.Name.Text);
            TextBox[] boxes = d.GetLogicalDescendants().OfType<TextBox>().Where(t => t.IsEffectivelyVisible && t != d.Parts.Name).ToArray();
            boxes[0].Text = "id-1";
            Click(d.Parts.Login);
            Assert.Contains("Client-Geheimnis", d.Parts.Error.Text);   // ohne Geheimnis nicht
            Assert.False(result.IsCompleted);
            boxes[1].Text = "geheim";
            Click(d.Parts.Login);
            Pump.Until(() => result.IsCompleted);
            Assert.Contains("login:GoogleDrive:Google Drive:id-1:geheim", _host.Calls);
            owner.Close();
        }

        [AvaloniaFact]
        public void AccountDialog_Failed_CleansUp_OffersRetry()
        {
            FakeLogin l = Login((AccountLoginPhase.Failed, [], false));
            _host.Logins.Enqueue(l);
            var owner = new Window();
            owner.Show();
            var d = new AccountDialog(_host, null, []);
            Task<CloudAccount?> result = d.ShowDialog<CloudAccount?>(owner);
            Pump.Until(() => d.IsVisible);
            Click(d.Parts.Login);
            Pump.Until(() => l.CleanedUp && d.Parts.Login.IsVisible);
            Assert.Contains("Anmeldung abgelehnt", d.Parts.Error.Text);
            Assert.Equal(L.T("Noch ein_mal"), d.Parts.Login.Content);
            Assert.False(result.IsCompleted);
            Click(d.Parts.Cancel);
            Pump.Until(() => result.IsCompleted);
            Assert.Null(result.Result);
            owner.Close();
        }

        [AvaloniaFact]
        public void AccountDialog_CancelWhileWaitingForBrowser_CleansUp()
        {
            FakeLogin l = Login((AccountLoginPhase.Auto, [], true), (AccountLoginPhase.Done, [], false));
            l.Gate = new ManualResetEventSlim(false);
            _host.Logins.Enqueue(l);
            var owner = new Window();
            owner.Show();
            var d = new AccountDialog(_host, null, []);
            Task<CloudAccount?> result = d.ShowDialog<CloudAccount?>(owner);
            Pump.Until(() => d.IsVisible);
            Click(d.Parts.Login);
            Pump.Until(() => (d.Parts.Status.Text ?? "").Contains("Browser") && d.Busy != null);
            Click(d.Parts.Cancel);
            Pump.Until(() => result.IsCompleted);
            Assert.Null(result.Result);
            Assert.True(l.Cancelled);
            Assert.True(l.CleanedUp);
            owner.Close();
        }

        [AvaloniaFact]
        public void AccountDialog_Relogin_StartsAtOnce()
        {
            var acc = new CloudAccount("OneDrive privat", JobTargetKind.OneDrive, "onedrive-1");
            _host.Logins.Enqueue(Login((AccountLoginPhase.Done, [], false)));
            var owner = new Window();
            owner.Show();
            var d = new AccountDialog(_host, acc, [acc]);
            Task<CloudAccount?> result = d.ShowDialog<CloudAccount?>(owner);
            Pump.Until(() => result.IsCompleted);
            Assert.Equal(acc, result.Result);
            Assert.Contains("relogin:OneDrive privat", _host.Calls);
            owner.Close();
        }

        [AvaloniaFact]
        public void AccountsWindow_ListsAccounts()
        {
            var owner = new Window();
            owner.Show();
            var w = new AccountsWindow(_host);
            _ = w.ShowDialog(owner);
            Pump.Until(() => w.IsVisible);
            Assert.False(w.Parts.Relogin.IsEnabled);
            _host.AccountList.Add(new CloudAccount("Dropbox", JobTargetKind.Dropbox, "dropbox-1"));
            _ = w.LoadAsync("dropbox-1");
            Pump.Until(() => w.Accounts.Count == 1);
            Assert.Equal(0, w.Parts.List.SelectedIndex);
            Assert.True(w.Parts.Relogin.IsEnabled && w.Parts.SignOut.IsEnabled);
            w.Close();
            owner.Close();
        }

        [Fact]
        public void FreeName_Numbers()
        {
            Assert.Equal("Dropbox", AccountDialog.FreeName("Dropbox", ["OneDrive"]));
            Assert.Equal("Dropbox 3", AccountDialog.FreeName("Dropbox", ["dropbox", "Dropbox 2"]));
        }

        static Button Find(Control root, string text) =>
            root.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == L.T(text));
    }
}
