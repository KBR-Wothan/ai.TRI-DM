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
    sealed class FakeMirrorHost : IMirrorHost, IDisposable
    {
        public readonly string Root = Path.Combine(Path.GetTempPath(), "aitri-mirrorui-" + Guid.NewGuid().ToString("N"));
        public readonly List<string> Calls = [];
        public readonly Queue<string?> Folders = new();
        public readonly List<MirrorAccount> AccountList = [];
        public readonly List<string> CheckResult = [];
        public readonly Dictionary<string, MirrorTargetState> States = [];
        public IReadOnlyList<string> DryLines = ["— NAS: in Ordnung – 1 neu, 0 geändert, 1 gelöscht", "+ Docs/a.txt", "- Docs/alt.txt"];

        public FakeMirrorHost()
        {
            Directory.CreateDirectory(Root);
            Jobs = new JobStore(Root);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, true); } catch (IOException) { }
        }

        public JobStore Jobs { get; }
        public event Action<string>? RunChanged;
        public void Raise(string name) => RunChanged?.Invoke(name);
        public bool IsBusy(string jobName) => false;

        public Task StartRunAsync(string jobName)
        {
            Calls.Add("run:" + jobName);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<string>> DryRunAsync(MirrorJob job, Action<string> progress, CancellationToken ct)
        {
            Calls.Add("dry:" + job.Name);
            return Task.FromResult(DryLines);
        }

        public IReadOnlyList<MirrorTargetState> History(MirrorJob job) => job.Targets.Where(t => States.ContainsKey(t.Id)).Select(t => States[t.Id]).ToList();
        public IReadOnlyList<MirrorAccount> Accounts() => AccountList;
        public IReadOnlyList<string> Check(MirrorJob job) => CheckResult;
        public string SourceName(string path, IEnumerable<string> taken) => Path.GetFileName(path.TrimEnd('/', '\\'));
        public void Forget(MirrorJob job) => Calls.Add("forget:" + job.Name);
        public Task<string?> PickFolderAsync(Window owner, string title) => Task.FromResult(Folders.Count > 0 ? Folders.Dequeue() : null);
        public void Open(string path) => Calls.Add("open:" + path);
        public void Notify(string text, bool error) => Calls.Add("notify:" + text);

        public bool Pending;
        public readonly Queue<FakeLogin> Logins = new();
        public string? SignOutReason;

        public void RequestFull(MirrorJob job)
        {
            Calls.Add("full:" + job.Name);
            Pending = true;
        }

        public bool FullPending(MirrorJob job) => Pending;

        public IMirrorLogin NewLogin(MirrorTargetKind kind, string name, string? clientId, string? clientSecret)
        {
            Calls.Add($"login:{kind}:{name}:{clientId}:{clientSecret}");
            FakeLogin l = Logins.Dequeue();
            l.Account = new MirrorAccount(name, kind, "remote-neu");
            return l;
        }

        public IMirrorLogin Relogin(MirrorAccount account)
        {
            Calls.Add("relogin:" + account.Name);
            FakeLogin l = Logins.Dequeue();
            l.Account = account;
            return l;
        }

        public string? SignOut(MirrorAccount account)
        {
            Calls.Add("signout:" + account.Name);
            return SignOutReason;
        }

        public string LoginHint(MirrorTargetKind kind) => "Hinweis " + kind;

        public MirrorJob Save(string name, params string[] targets)
        {
            var j = new MirrorJob { Name = name, Sources = [new MirrorSource { Path = Path.Combine(Root, "Quelle"), Name = "Quelle" }] };
            foreach (string t in targets) j.Targets.Add(new MirrorTarget { Name = Path.GetFileName(t), Path = t });
            Jobs.Save(j, null);
            return j;
        }
    }

    /// <summary>Anmeldung nach Drehbuch: jeder Start/Send geht zum nächsten Schritt (Phase, Auswahl); merkt Antworten, Abbruch, Aufräumen.</summary>
    sealed class FakeLogin : IMirrorLogin
    {
        public readonly Queue<(MirrorLoginPhase Phase, string[] Choices, bool Browser)> Script = new();
        public readonly List<string?> Answers = [];
        public bool Cancelled, CleanedUp;
        public ManualResetEventSlim? Gate;

        public MirrorAccount Account { get; set; } = new("", MirrorTargetKind.Dropbox, "");
        public MirrorLoginPhase Phase { get; private set; } = MirrorLoginPhase.Auto;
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
                Phase = MirrorLoginPhase.Cancelled;
                return;
            }
            Next();
        }

        public void Cancel()
        {
            Cancelled = true;
            Gate?.Set();
            if (Phase is MirrorLoginPhase.Ask or MirrorLoginPhase.Auto) Phase = MirrorLoginPhase.Cancelled;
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
        readonly FakeMirrorHost _host = new();

        public MirrorUiTests() => L.Init("de");

        public void Dispose()
        {
            _host.Dispose();
            L.Init(L.Detect());
        }

        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        MirrorWindow Open()
        {
            var w = new MirrorWindow(_host);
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
            _host.States[a.Targets[0].Id] = new MirrorTargetState(a.Targets[0].Id, "in Ordnung", new DateTime(2026, 12, 15, 22, 0, 0), "log.txt", true);
            MirrorWindow w = Open();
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
            MirrorWindow w = Open();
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
            MirrorWindow w = Open();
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
            MirrorWindow w = Open();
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
            var d = new MirrorJobDialog(null, _host);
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
            Assert.Equal(("Spiegel", MirrorTargetKind.Local), (d.Draft.Targets[0].Name, d.Draft.Targets[0].Kind));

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
            _host.AccountList.Add(new MirrorAccount("Meine Dropbox", MirrorTargetKind.Dropbox, "dropbox-1a2b3c4d"));
            var d = new MirrorJobDialog(j, _host);
            d.Show();
            Pump.Until(() => Find(d, "Clou_d-Ziel hinzufügen").IsEnabled);
            d.GetLogicalDescendants().OfType<TextBox>().Single(t => t.PlaceholderText == L.T("z. B. Spiegel/Archiv")).Text = "/Spiegel/NAS/";
            Click(Find(d, "Clou_d-Ziel hinzufügen"));
            Pump.Until(() => d.Draft.Targets.Count == 2);
            MirrorTarget cloud = d.Draft.Targets[1];
            Assert.Equal(("Meine Dropbox", MirrorTargetKind.Dropbox, "dropbox-1a2b3c4d", "Spiegel/NAS"), (cloud.Name, cloud.Kind, cloud.Remote, cloud.Path));
            d.Parts.Name.Text = "NAS neu";
            Click(d.Parts.Save);
            Pump.Until(() => !d.IsVisible);
            MirrorJob saved = Assert.IsType<MirrorJob>(Assert.Single(_host.Jobs.All()));
            Assert.Equal(("NAS neu", j.Id, id), (saved.Name, saved.Id, saved.Targets[0].Id));
            Assert.Equal(2, saved.Targets.Count);
            Assert.Equal("NAS", j.Name);   // das Original bleibt unberührt
        }

        [AvaloniaFact]
        public void FullRun_RequestsAndRuns_ShowsPending()
        {
            _host.Save("NAS", Path.Combine(_host.Root, "nas"));
            MirrorWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && w.Parts.Full.IsEnabled);
            Assert.DoesNotContain("Abgleichlauf", w.Parts.Detail.Text);
            Click(w.Parts.Full);
            Pump.Until(() => _host.Calls.Contains("run:NAS"));
            Assert.Equal(["full:NAS", "run:NAS"], _host.Calls);
            Pump.Until(() => (w.Parts.Detail.Text ?? "").Contains("nächste Lauf ist ein Abgleichlauf"));
            w.Close();
        }

        static FakeLogin Login(params (MirrorLoginPhase, string[], bool)[] steps)
        {
            var l = new FakeLogin();
            foreach (var s in steps) l.Script.Enqueue(s);
            return l;
        }

        [AvaloniaFact]
        public void AccountDialog_NewDropbox_AutoBrowserThenQuestion_Done()
        {
            FakeLogin l = Login((MirrorLoginPhase.Auto, [], true), (MirrorLoginPhase.Ask, ["a", "b"], false), (MirrorLoginPhase.Done, [], false));
            _host.Logins.Enqueue(l);
            _host.AccountList.Add(new MirrorAccount("Dropbox", MirrorTargetKind.Dropbox, "dropbox-1"));
            var owner = new Window();
            owner.Show();
            var d = new MirrorAccountDialog(_host, null, _host.AccountList);
            Task<MirrorAccount?> result = d.ShowDialog<MirrorAccount?>(owner);
            Pump.Until(() => d.IsVisible);
            Assert.Equal("Dropbox 2", d.Parts.Name.Text);   // freier Name
            Click(d.Parts.Login);
            Pump.Until(() => d.Parts.Next.IsVisible);
            Assert.Equal(["A", "B"], d.Parts.Choice.ItemsSource!.Cast<string>());
            Assert.Equal(1, d.Parts.Choice.SelectedIndex);   // Vorgabe
            d.Parts.Choice.SelectedIndex = 0;
            Click(d.Parts.Next);
            Pump.Until(() => result.IsCompleted);
            Assert.Equal(new MirrorAccount("Dropbox 2", MirrorTargetKind.Dropbox, "remote-neu"), result.Result);
            Assert.Equal([null, "a"], l.Answers);
            Assert.Contains("login:Dropbox:Dropbox 2::", _host.Calls);
            Assert.False(l.CleanedUp);
            owner.Close();
        }

        [AvaloniaFact]
        public void AccountDialog_Google_PassesOwnClientId()
        {
            _host.Logins.Enqueue(Login((MirrorLoginPhase.Done, [], false)));
            var owner = new Window();
            owner.Show();
            var d = new MirrorAccountDialog(_host, null, []);
            Task<MirrorAccount?> result = d.ShowDialog<MirrorAccount?>(owner);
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
            FakeLogin l = Login((MirrorLoginPhase.Failed, [], false));
            _host.Logins.Enqueue(l);
            var owner = new Window();
            owner.Show();
            var d = new MirrorAccountDialog(_host, null, []);
            Task<MirrorAccount?> result = d.ShowDialog<MirrorAccount?>(owner);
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
            FakeLogin l = Login((MirrorLoginPhase.Auto, [], true), (MirrorLoginPhase.Done, [], false));
            l.Gate = new ManualResetEventSlim(false);
            _host.Logins.Enqueue(l);
            var owner = new Window();
            owner.Show();
            var d = new MirrorAccountDialog(_host, null, []);
            Task<MirrorAccount?> result = d.ShowDialog<MirrorAccount?>(owner);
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
            var acc = new MirrorAccount("OneDrive privat", MirrorTargetKind.OneDrive, "onedrive-1");
            _host.Logins.Enqueue(Login((MirrorLoginPhase.Done, [], false)));
            var owner = new Window();
            owner.Show();
            var d = new MirrorAccountDialog(_host, acc, [acc]);
            Task<MirrorAccount?> result = d.ShowDialog<MirrorAccount?>(owner);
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
            var w = new MirrorAccountsWindow(_host);
            _ = w.ShowDialog(owner);
            Pump.Until(() => w.IsVisible);
            Assert.False(w.Parts.Relogin.IsEnabled);
            _host.AccountList.Add(new MirrorAccount("Dropbox", MirrorTargetKind.Dropbox, "dropbox-1"));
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
            Assert.Equal("Dropbox", MirrorAccountDialog.FreeName("Dropbox", ["OneDrive"]));
            Assert.Equal("Dropbox 3", MirrorAccountDialog.FreeName("Dropbox", ["dropbox", "Dropbox 2"]));
        }

        static Button Find(Control root, string text) =>
            root.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == L.T(text));
    }
}
