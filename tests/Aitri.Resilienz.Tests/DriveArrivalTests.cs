using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>
    /// Welche Ziele beim Anstecken laufen (<see cref="DriveArrival"/>, Spec 4.11, U19): nur Ziele mit Kennzeichen auf dem Laufwerk (Zeitreise:
    /// job.txt mit der Job-Id; verschlüsselt: Bindung und config/keys), nur Jobs mit „Beim Anstecken sichern“, nie Netz-Ziele; ein Kennzeichen
    /// unter einem anderen Buchstaben wird gemeldet, nicht gesichert. Dateien nur in einem Wörterbuch – kein echtes Laufwerk.
    /// </summary>
    public sealed class DriveArrivalTests
    {
        readonly Dictionary<string, byte[]> _files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<(Guid, string)> _bindings = new HashSet<(Guid, string)>();

        public DriveArrivalTests() { L.Init("de"); }

        static BackupJobDefinition Job(params JobTarget[] targets) => new BackupJobDefinition
        {
            Name = "Sicherung",
            RunOnDriveArrival = true,
            SecretStamp = "0123456789abcdef",
            Sources = { new JobSource { Path = @"C:\Daten", Name = "Daten" } },
            Targets = targets.ToList(),
        };

        static JobTarget Local(string path, TargetStore store = TargetStore.TimeTravel)
            => new JobTarget { Name = "Platte", Kind = JobTargetKind.Local, Path = path, Store = store };

        void Marker(string targetDir, Guid jobId, string name = "Sicherung")
            => _files[targetDir + @"\_archivemanager\job.txt"] = new UTF8Encoding(true).GetBytes("#CSAM-JOB 1\r\n" + jobId.ToString("N") + "\r\n" + name + "\r\n");

        (IReadOnlyList<ArrivalHit> Due, IReadOnlyList<ArrivalMoved> Moved) Check(string root, params BackupJobDefinition[] jobs)
            => DriveArrival.Check(jobs, root, p => _files.TryGetValue(p, out byte[] b) ? b : null, p => _files.ContainsKey(p) || _dirs.Contains(p),
                (j, t) => _bindings.Contains((j, t)));

        [Fact]
        public void DriveArrival_MarkerMatches_Due()
        {
            JobTarget t = Local(@"E:\Sicherung\Daten");
            JobTarget other = Local(@"F:\Zweite");
            BackupJobDefinition j = Job(t, other);
            Marker(@"E:\Sicherung\Daten", j.Id);
            var r = Check(@"E:\", j);
            Assert.Equal(new[] { new ArrivalHit(j.Id, "Sicherung", t.Id, @"E:\") }, r.Due);
            Assert.Empty(r.Moved);
            // Wurzel ohne Trennzeichen, kleiner Buchstabe: dasselbe
            Assert.Single(Check(@"e:", j).Due);
            // ein Ziel direkt in der Wurzel
            JobTarget top = Local(@"G:\");
            BackupJobDefinition j2 = Job(top);
            Marker(@"G:", j2.Id);
            Assert.Single(Check(@"G:\", j2).Due);
        }

        [Fact]
        public void DriveArrival_ForeignDriveSameLetter_NotDue()
        {
            BackupJobDefinition j = Job(Local(@"E:\Sicherung"));
            // ein anderes Laufwerk mit demselben Buchstaben: dort liegt die Kennung eines anderen Jobs
            Marker(@"E:\Sicherung", Guid.NewGuid(), "Fremd");
            var r = Check(@"E:\", j);
            Assert.Empty(r.Due);
            Assert.Empty(r.Moved);
            // eine kaputte Kennung (nur eine Zeile) ebenso
            _files[@"E:\Sicherung\_archivemanager\job.txt"] = Encoding.UTF8.GetBytes("#CSAM-JOB 1");
            Assert.Empty(Check(@"E:\", j).Due);
        }

        [Fact]
        public void DriveArrival_NoMarkerYet_NotDue()
        {
            BackupJobDefinition j = Job(Local(@"E:\Sicherung"));
            _dirs.Add(@"E:\Sicherung");   // der Ordner ist da, aber noch kein echter Lauf hat ihn eingerichtet
            var r = Check(@"E:\", j);
            Assert.Empty(r.Due);
            Assert.Empty(r.Moved);
        }

        [Fact]
        public void DriveArrival_OtherLetter_Moved()
        {
            JobTarget t = Local(@"E:\Sicherung");
            BackupJobDefinition j = Job(t);
            // das Laufwerk kam diesmal als F: – das Kennzeichen liegt unter F:\Sicherung
            Marker(@"F:\Sicherung", j.Id);
            var r = Check(@"F:\", j);
            Assert.Empty(r.Due);
            Assert.Equal(new[] { new ArrivalMoved("Sicherung", "Platte", @"F:\Sicherung") }, r.Moved);
            // unter E: (dem gespeicherten Buchstaben) liegt nichts: dort auch nichts fällig
            Assert.Empty(Check(@"E:\", j).Due);
        }

        [Fact]
        public void DriveArrival_JobWithoutFlag_Ignored()
        {
            BackupJobDefinition j = Job(Local(@"E:\Sicherung"));
            j.RunOnDriveArrival = false;
            Marker(@"E:\Sicherung", j.Id);
            var r = Check(@"E:\", j);
            Assert.Empty(r.Due);
            Assert.Empty(r.Moved);
        }

        [Fact]
        public void DriveArrival_Encrypted_NeedsBindingAndRepoFiles()
        {
            JobTarget t = Local(@"E:\Tresor", TargetStore.Encrypted);
            BackupJobDefinition j = Job(t);
            // job.txt zählt bei verschlüsselten Zielen nicht
            Marker(@"E:\Tresor", j.Id);
            Assert.Empty(Check(@"E:\", j).Due);
            // Repository-Dateien ohne Bindung: nicht fällig
            _files[@"E:\Tresor\config"] = new byte[] { 1 };
            _dirs.Add(@"E:\Tresor\keys");
            Assert.Empty(Check(@"E:\", j).Due);
            // Bindung ohne „keys“: nicht fällig
            _bindings.Add((j.Id, t.Id));
            _dirs.Remove(@"E:\Tresor\keys");
            Assert.Empty(Check(@"E:\", j).Due);
            // alles da: fällig
            _dirs.Add(@"E:\Tresor\keys");
            Assert.Equal(new[] { new ArrivalHit(j.Id, "Sicherung", t.Id, @"E:\") }, Check(@"E:\", j).Due);
            // dieselben Dateien unter einem anderen Buchstaben: gemeldet
            JobTarget g = Local(@"G:\Tresor", TargetStore.Encrypted);
            BackupJobDefinition j2 = Job(g);
            _bindings.Add((j2.Id, g.Id));
            var r = Check(@"E:\", j2);
            Assert.Empty(r.Due);
            Assert.Equal(new[] { new ArrivalMoved("Sicherung", "Platte", @"E:\Tresor") }, r.Moved);
        }

        [Fact]
        public void DriveArrival_NetworkTarget_Ignored()
        {
            var net = new JobTarget { Name = "Netz", Kind = JobTargetKind.Network, Path = @"\\server\freigabe\Sicherung" };
            // auch ein Netz-Ziel mit Laufwerksbuchstaben (verbundenes Netzlaufwerk) läuft nie beim Anstecken
            var mapped = new JobTarget { Name = "Verbunden", Kind = JobTargetKind.Network, Path = @"E:\Sicherung" };
            var cloud = new JobTarget { Name = "Cloud", Kind = JobTargetKind.Dropbox, Path = @"Sicherung", Remote = "dropbox" };
            BackupJobDefinition j = Job(net, mapped, cloud);
            Marker(@"E:\Sicherung", j.Id);
            Marker(@"E:", j.Id);
            var r = Check(@"E:\", j);
            Assert.Empty(r.Due);
            Assert.Empty(r.Moved);
            // eine Wurzel ohne Buchstaben (UNC) wird gar nicht geprüft
            Assert.Empty(Check(@"\\server\freigabe", j).Due);
        }
    }

    /// <summary>
    /// 0.8.1 (Review T13): <see cref="DriveArrival.HasBinding"/>, die echte Prüfung der Bindung im lokalen Zustand: fehlt → nein, vorhanden → ja,
    /// beschädigt → ja (der Lauf meldet sie, statt das Anstecken still zu übergehen); legt nichts an.
    /// </summary>
    [Collection("BackupPaths")]
    public sealed class DriveArrivalBindingTests : IDisposable
    {
        readonly TestDir dir = new TestDir();

        public DriveArrivalBindingTests()
        {
            L.Init("de");
            BackupPaths.DataDirOverride = System.IO.Path.Combine(dir.Path, "daten");
        }

        public void Dispose()
        {
            BackupPaths.DataDirOverride = TestData.Default;
            dir.Dispose();
        }

        [Fact]
        public void HasBinding_MissingPresentDamaged()
        {
            Guid job = Guid.NewGuid();
            const string target = "a1b2c3d4";
            string state = BackupPaths.TargetStatePath(job.ToString("N"), target);
            Assert.False(DriveArrival.HasBinding(job, target));
            Assert.False(System.IO.Directory.Exists(state));   // nichts angelegt

            ResticRepo.WriteBinding(job.ToString("N"), target, new RepoBinding { RepoId = new string('a', 64), Tag = "aitri-x" });
            Assert.True(DriveArrival.HasBinding(job, target));
            Assert.False(DriveArrival.HasBinding(Guid.NewGuid(), target));

            System.IO.File.WriteAllText(System.IO.Path.Combine(state, "repo.txt"), "kaputt");
            Assert.True(DriveArrival.HasBinding(job, target));
        }
    }
}
