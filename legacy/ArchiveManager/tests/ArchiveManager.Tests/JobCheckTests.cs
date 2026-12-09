using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace ToxArchiv.Tests
{
    /// <summary>Prüfungen beim Speichern eines Auftrags (JobCheck) und Kopie des Auftrags für das Auftragsfenster.</summary>
    public class JobCheckTests : IDisposable
    {
        readonly TestDir dir = new TestDir();
        readonly Func<string, string> oldResolver = NetPath.DriveToUnc;

        public void Dispose() { NetPath.DriveToUnc = oldResolver; dir.Dispose(); }

        string Folder(string name)
        {
            string p = Path.Combine(dir.Path, name);
            Directory.CreateDirectory(p);
            return p;
        }

        BackupJob Valid(string name = "Archiv")
        {
            var j = new BackupJob { Name = name };
            j.AddSource(Folder("Daten"));
            j.Targets.Add(new BackupTarget { Name = "USB", Kind = TargetKind.Local, Path = Path.Combine(dir.Path, "Ziel") });
            return j;
        }

        static List<BackupJob> None() { return new List<BackupJob>(); }

        [Fact]
        public void ValidJob_NoMessages()
        {
            Assert.Empty(JobCheck.Validate(Valid(), None()));
        }

        [Fact]
        public void EmptyName_Rejected()
        {
            var j = Valid("   ");
            Assert.Single(JobCheck.Validate(j, None()));
        }

        [Fact]
        public void DuplicateNameCaseInsensitive_Rejected()
        {
            var other = Valid("archiv");
            other.Targets[0].Path = Path.Combine(dir.Path, "Anderes");
            var j = Valid("ARCHIV");
            Assert.Single(JobCheck.Validate(j, new[] { other }));
        }

        [Fact]
        public void SameJobInOthers_IsNotItsOwnDuplicate()
        {
            var j = Valid();
            var same = Valid();
            same.Id = j.Id;
            Assert.Empty(JobCheck.Validate(j, new[] { same }));
        }

        [Fact]
        public void NoSource_Rejected()
        {
            var j = Valid();
            j.Sources.Clear();
            Assert.Single(JobCheck.Validate(j, None()));
        }

        [Fact]
        public void NoTarget_Rejected()
        {
            var j = Valid();
            j.Targets.Clear();
            Assert.Single(JobCheck.Validate(j, None()));
        }

        [Fact]
        public void MissingSource_Rejected()
        {
            var j = Valid();
            j.AddSource(Path.Combine(dir.Path, "gibtsnicht"));
            var m = JobCheck.Validate(j, None());
            Assert.Single(m);
            Assert.Contains("gibtsnicht", m[0]);
        }

        [Fact]
        public void TwoEqualSources_Rejected()
        {
            var j = Valid();
            j.AddSource(Path.Combine(dir.Path, "DATEN") + "\\");
            Assert.Single(JobCheck.Validate(j, None()));
        }

        [Fact]
        public void TargetInsideSource_Rejected()
        {
            var j = Valid();
            j.Targets[0].Path = Path.Combine(dir.Path, "Daten", "Sicherung");
            Assert.Single(JobCheck.Validate(j, None()));
        }

        [Fact]
        public void TargetIsSource_Rejected()
        {
            var j = Valid();
            j.Targets[0].Path = Path.Combine(dir.Path, "daten") + "\\";
            Assert.Single(JobCheck.Validate(j, None()));
        }

        [Fact]
        public void SourceInsideTarget_Rejected()
        {
            var j = Valid();
            j.Targets[0].Path = dir.Path;   // die Quelle <tmp>\Daten liegt im Ziel <tmp>
            Assert.Single(JobCheck.Validate(j, None()));
        }

        [Fact]
        public void SimilarPrefixNotInside_Accepted()
        {
            var j = Valid();
            Folder("Daten2");
            j.Targets[0].Path = Path.Combine(dir.Path, "Daten2");
            Assert.Empty(JobCheck.Validate(j, None()));
        }

        [Fact]
        public void NetworkTargetInsideSource_ViaDriveLetter_Rejected()
        {
            // Quelle auf Laufwerk Q: (Netzlaufwerk), Ziel als UNC-Pfad derselben Freigabe
            NetPath.DriveToUnc = d => string.Equals(d, "Q:", StringComparison.OrdinalIgnoreCase) ? @"\\server\freigabe" : null;
            var j = new BackupJob { Name = "Netz" };
            j.Sources.Add(AddOnly(j, @"Q:\Daten"));
            j.Targets.Add(new BackupTarget { Name = "NAS", Kind = TargetKind.Network, Path = @"\\SERVER\freigabe\daten\Sicherung" });
            var m = JobCheck.Validate(j, None());
            Assert.Contains(m, x => x.Contains("Sicherung") || x.Contains("NAS"));
        }

        // Quelle ohne Dateisystemprüfung anlegen: über AddSource, danach wieder aus der Liste nehmen und zurückgeben
        static BackupSource AddOnly(BackupJob j, string path)
        {
            var s = j.AddSource(path);
            j.Sources.Remove(s);
            return s;
        }

        [Fact]
        public void CloudTarget_NotComparedWithLocalSource()
        {
            var j = Valid();
            j.Targets[0] = new BackupTarget { Name = "Dropbox", Kind = TargetKind.Dropbox, Remote = "dropbox-1", Path = "Daten/Sicherung" };
            Assert.Empty(JobCheck.Validate(j, None()));
        }

        [Fact]
        public void SameTargetInOtherJob_Rejected()
        {
            var other = new BackupJob { Name = "Fotos" };
            other.Targets.Add(new BackupTarget { Name = "D", Kind = TargetKind.Dropbox, Remote = "dropbox-1", Path = "archiv/x" });
            var j = Valid();
            j.Targets[0] = new BackupTarget { Name = "Dropbox", Kind = TargetKind.Dropbox, Remote = "Dropbox-1", Path = "Archiv/X" };
            Assert.Single(JobCheck.Validate(j, new[] { other }));
        }

        [Fact]
        public void SameLocalTargetInOtherJob_Rejected()
        {
            var j = Valid();
            var other = new BackupJob { Name = "Fotos" };
            other.Targets.Add(new BackupTarget { Name = "USB2", Kind = TargetKind.Local, Path = j.Targets[0].Path.ToUpperInvariant() + "\\" });
            Assert.Single(JobCheck.Validate(j, new[] { other }));
        }

        [Fact]
        public void SameCloudPathOtherRemote_Accepted()
        {
            var other = new BackupJob { Name = "Fotos" };
            other.Targets.Add(new BackupTarget { Name = "D", Kind = TargetKind.Dropbox, Remote = "dropbox-1", Path = "archiv" });
            var j = Valid();
            j.Targets[0] = new BackupTarget { Name = "D2", Kind = TargetKind.Dropbox, Remote = "dropbox-2", Path = "archiv" };
            Assert.Empty(JobCheck.Validate(j, new[] { other }));
        }

        [Fact]
        public void SameTargetTwiceInJob_Rejected()
        {
            var j = Valid();
            j.Targets.Add(new BackupTarget { Name = "USB-2", Kind = TargetKind.Local, Path = j.Targets[0].Path });
            Assert.Single(JobCheck.Validate(j, None()));
        }

        [Fact]
        public void InvalidSourceName_Rejected()
        {
            var j = Valid();
            j.Sources[0].Name = "..";
            Assert.NotEmpty(JobCheck.Validate(j, None()));
        }

        [Fact]
        public void DuplicateSourceNames_Rejected()
        {
            var j = Valid();
            j.AddSource(Folder("Andere"));
            j.Sources[1].Name = j.Sources[0].Name.ToUpperInvariant();
            Assert.NotEmpty(JobCheck.Validate(j, None()));
        }

        [Fact]
        public void HasTimeTravel_ByTargetMode()
        {
            var j = new BackupJob();
            Assert.False(JobCheck.HasTimeTravel(j));
            j.Targets.Add(new BackupTarget { Mode = StoreMode.Mirror });
            Assert.False(JobCheck.HasTimeTravel(j));
            j.Targets.Add(new BackupTarget { Mode = StoreMode.TimeTravel });
            Assert.True(JobCheck.HasTimeTravel(j));
        }

        [Fact]
        public void Clone_IsIndependent_AndKeepsNamesAndIds()
        {
            var j = Valid();
            j.Excludes.Add("*.tmp");
            j.Targets[0].Mode = StoreMode.Mirror;
            var c = j.Clone();
            Assert.Equal(j.Id, c.Id);
            Assert.Equal(j.Sources[0].Name, c.Sources[0].Name);
            Assert.Equal(j.Targets[0].Id, c.Targets[0].Id);
            Assert.Equal(StoreMode.Mirror, c.Targets[0].Mode);
            c.Name = "x"; c.Sources[0].Path = "y"; c.Targets[0].Name = "z"; c.Excludes.Add("a");
            Assert.NotEqual("x", j.Name);
            Assert.NotEqual("y", j.Sources[0].Path);
            Assert.NotEqual("z", j.Targets[0].Name);
            Assert.Single(j.Excludes);
        }

        [Fact]
        public void RemoveSourceNote_DependsOnStoreMode()
        {
            var j = new BackupJob();
            Assert.Equal("", JobForm.RemoveNote(j));
            j.Targets.Add(new BackupTarget { Mode = StoreMode.TimeTravel });
            string tt = JobForm.RemoveNote(j);
            Assert.Contains("versionen", tt);
            Assert.DoesNotContain("Spiegel", tt);
            j.Targets[0].Mode = StoreMode.Mirror;
            string mi = JobForm.RemoveNote(j);
            Assert.Contains("Spiegel", mi);
            Assert.DoesNotContain("versionen", mi);
            j.Targets.Add(new BackupTarget { Mode = StoreMode.TimeTravel });
            Assert.Contains("versionen", JobForm.RemoveNote(j));
            Assert.Contains("Spiegel", JobForm.RemoveNote(j));
        }


        [Fact]
        public void JobCheck_DoesNotUseWindowsForms()
        {
            string text = File.ReadAllText(Path.Combine(TestEnv.RepoRoot, "src", "JobCheck.cs"));
            Assert.DoesNotContain("System.Windows.Forms", text);
        }
    }
}
