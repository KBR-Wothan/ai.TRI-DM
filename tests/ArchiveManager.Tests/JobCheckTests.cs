using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace ToxArchiv.Tests
{
    /// <summary>Prüfungen beim Speichern eines Auftrags (JobCheck) und Kopie des Auftrags für das Auftragsfenster. In der
    /// Collection "BackupPaths": Validate liest für die Prüfung der Ablageart jobs.json aus dem Datenordner.</summary>
    [Collection("BackupPaths")]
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

        // M9: Leerzeichen oder Punkt am Ende – rclone kürzte einen solchen Wurzelnamen bei lokalen Zielen (Address zeigte auf
        // einen anderen Ordner)
        [Theory]
        [InlineData("Daten ")]
        [InlineData("Daten.")]
        [InlineData("Daten. ")]
        public void SourceNameEndingInSpaceOrDot_Rejected(string name)
        {
            var j = Valid();
            j.Sources[0].Name = name;
            Assert.Equal(new[] { L.F("Der Name der Quelle „{0}“ ist als Ordnername am Ziel nicht zulässig – bitte die Quelle im Auftrag entfernen und neu hinzufügen.", name) },
                JobCheck.Validate(j, None()).ToArray());
            Assert.NotNull(BackupRunner.InvalidSourceName(j));
        }

        // ---------- I1: Ziele, die ineinanderliegen ----------

        // Auftrag A spiegelt nach E:\ (also E:\Daten\…); ein Ziel E:\Daten\Backup läge in A's Spiegel – A's nächster Abgleich
        // löschte es. Ebenso umgekehrt (ein Ziel, das ein fremdes enthält).
        [Fact]
        public void LocalTargetInsideOrAroundTargetOfOtherJob_Rejected()
        {
            var other = new BackupJob { Name = "Spiegel" };
            other.Targets.Add(new BackupTarget { Name = "E", Kind = TargetKind.Local, Path = Path.Combine(dir.Path, "Ziel") });
            var j = Valid();
            j.Targets[0].Path = Path.Combine(dir.Path, "ziel", "Daten", "Backup");   // darin, andere Schreibweise
            var m = JobCheck.Validate(j, new[] { other });
            Assert.Equal(new[] { L.F("Das Ziel „{0}“ und das Ziel „{1}“ des Auftrags „{2}“ liegen ineinander. Jedes Ziel braucht einen eigenen Ordner, der weder in einem anderen Ziel liegt noch eines enthält.", "USB", "E", "Spiegel") }, m.ToArray());

            other.Targets[0].Path = Path.Combine(dir.Path, "Ziel", "Daten", "Backup", "tief");   // darunter
            j.Targets[0].Path = Path.Combine(dir.Path, "Ziel", "Daten") + "\\";
            Assert.Single(JobCheck.Validate(j, new[] { other }));
        }

        [Fact]
        public void LocalTargetsInsideEachOtherInSameJob_Rejected()
        {
            var j = Valid();
            j.Targets.Add(new BackupTarget { Name = "Innen", Kind = TargetKind.Local, Path = Path.Combine(j.Targets[0].Path, "innen") });
            Assert.Equal(new[] { L.F("Die Ziele „{0}“ und „{1}“ liegen ineinander. Jedes Ziel braucht einen eigenen Ordner, der weder in einem anderen Ziel liegt noch eines enthält.", "Innen", "USB") },
                JobCheck.Validate(j, None()).ToArray());
        }

        [Fact]
        public void SiblingFolderWithSamePrefix_Accepted()
        {
            var other = new BackupJob { Name = "Fotos" };
            other.Targets.Add(new BackupTarget { Name = "E", Kind = TargetKind.Local, Path = Path.Combine(dir.Path, "Ziel2") });
            other.Targets.Add(new BackupTarget { Name = "C", Kind = TargetKind.Dropbox, Remote = "dropbox-1", Path = "Ziel" });
            Assert.Empty(JobCheck.Validate(Valid(), new[] { other }));   // „Ziel2“ liegt nicht in „Ziel“; Cloud ≠ lokal
        }

        [Fact]
        public void CloudTargetsNestedOnSameRemote_Rejected_FolderwiseIgnoringCase()
        {
            var other = new BackupJob { Name = "Spiegel" };
            other.Targets.Add(new BackupTarget { Name = "D", Kind = TargetKind.Dropbox, Remote = "dropbox-1", Path = "Archiv" });
            var j = Valid();
            j.Targets[0] = new BackupTarget { Name = "Dropbox", Kind = TargetKind.Dropbox, Remote = "DROPBOX-1", Path = "/archiv/Daten/Backup/" };
            Assert.Single(JobCheck.Validate(j, new[] { other }));

            other.Targets[0].Path = "archiv/daten/backup/tief";   // ein fremdes Ziel darin
            Assert.Single(JobCheck.Validate(j, new[] { other }));

            other.Targets[0].Path = "Archiv2";                    // nur gleicher Anfang: kein Ordner des anderen
            Assert.Empty(JobCheck.Validate(j, new[] { other }));

            other.Targets[0].Path = "Archiv";
            other.Targets[0].Remote = "dropbox-2";                // anderes Konto
            Assert.Empty(JobCheck.Validate(j, new[] { other }));

            // im selben Auftrag ebenso
            j.Targets.Add(new BackupTarget { Name = "Innen", Kind = TargetKind.Dropbox, Remote = "dropbox-1", Path = "Archiv/Daten/Backup/x" });
            Assert.Single(JobCheck.Validate(j, None()));
        }

        // M10: dieselben Prüfungen für den Lauf (zweite Verteidigungslinie für --cli job und handgeschriebene jobs.json)
        [Fact]
        public void RunConflict_TargetInSource_NestedTargets()
        {
            var j = Valid();
            var t = j.Targets[0];
            Assert.Null(JobCheck.RunConflict(j, t, None()));

            t.Path = Path.Combine(j.Sources[0].Path, "Sicherung");
            Assert.Equal(L.F("Das Ziel „{0}“ liegt in einer Quelle des Auftrags. Dort würde die Sicherung sich selbst mitsichern – bitte einen Ordner außerhalb der Quellen wählen.", "USB"), JobCheck.RunConflict(j, t, None()));
            t.Path = dir.Path;
            Assert.Equal(L.F("Eine Quelle des Auftrags liegt im Ziel „{0}“. Bitte einen anderen Zielordner wählen.", "USB"), JobCheck.RunConflict(j, t, None()));

            t.Path = Path.Combine(dir.Path, "Ziel");
            var other = new BackupJob { Name = "Spiegel" };
            other.Targets.Add(new BackupTarget { Name = "E", Kind = TargetKind.Local, Path = Path.Combine(dir.Path, "Ziel", "x") });
            Assert.NotNull(JobCheck.RunConflict(j, t, new[] { other }));
            other.Id = j.Id;                                      // der Auftrag selbst (gespeicherte Fassung) zählt nicht als fremd
            Assert.Null(JobCheck.RunConflict(j, t, new[] { other }));
            // derselbe Ordner wie ein fremdes Ziel: regelt im Lauf die Bindung (job.txt) – der Besitzer läuft weiter
            var same = new BackupJob { Name = "Gleich" };
            same.Targets.Add(new BackupTarget { Name = "G", Kind = TargetKind.Local, Path = t.Path.ToUpperInvariant() + "\\" });
            Assert.Null(JobCheck.RunConflict(j, t, new[] { same }));
            Assert.NotEmpty(JobCheck.Validate(j, new[] { same }));   // beim Speichern aber abgelehnt

            j.Targets.Add(new BackupTarget { Name = "Gleich", Kind = TargetKind.Local, Path = t.Path });
            Assert.NotNull(JobCheck.RunConflict(j, t, None()));
            Assert.NotNull(JobCheck.RunConflict(j, j.Targets[1], None()));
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

        [Fact]
        public void Validate_ModeChangedForStoredTarget_Refused()
        {
            string text = L.T("Die Ablageart eines Ziels lässt sich nicht ändern.");
            var stored = Valid();
            stored.Targets[0].Mode = StoreMode.Encrypted;
            var j = stored.Clone();
            j.Targets[0].Mode = StoreMode.TimeTravel;   // von Hand geändert
            Assert.Contains(text, JobCheck.Validate(j, new[] { stored }));
            // unverändert, und ein neues Ziel hat noch keine gespeicherte Ablageart
            Assert.Empty(JobCheck.Validate(stored.Clone(), new[] { stored }));
            var added = stored.Clone();
            added.Targets.Add(new BackupTarget { Name = "Neu", Kind = TargetKind.Local, Path = Path.Combine(dir.Path, "Neu"), Mode = StoreMode.Mirror });
            Assert.Empty(JobCheck.Validate(added, new[] { stored }));

            // fehlt der Auftrag in others, gilt der gespeicherte (jobs.json)
            BackupPaths.DataDirOverride = Path.Combine(dir.Path, "daten");
            try
            {
                JobStore.Save(new List<BackupJob> { stored });
                Assert.Contains(text, JobCheck.Validate(j, None()));
                // nicht lesbar: diese eine Prüfung entfällt (der Lauf prüft das Ziel weiter selbst)
                File.WriteAllText(Path.Combine(dir.Path, "daten", "jobs.json"), "kaputt");
                Assert.Empty(JobCheck.Validate(j, None()));
            }
            finally { BackupPaths.DataDirOverride = TestData.Default; }
        }
    }
}
