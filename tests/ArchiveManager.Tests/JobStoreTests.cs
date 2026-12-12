using System;
using System.Collections.Generic;
using Xunit;

namespace ToxArchiv.Tests
{
    [CollectionDefinition("BackupPaths", DisableParallelization = true)]
    public class BackupPathsCollection { }

    [Collection("BackupPaths")]
    public class JobStoreTests : IDisposable
    {
        readonly TestDir dir = new TestDir();
        public JobStoreTests() { BackupPaths.DataDirOverride = dir.Path; }
        public void Dispose() { BackupPaths.DataDirOverride = TestData.Default; dir.Dispose(); }

        static BackupJob Sample()
        {
            return new BackupJob
            {
                Id = "j1", Name = "Dokumente",
                Sources = new List<BackupSource> { new BackupSource { Path = @"C:\Daten\A", Name = "A" }, new BackupSource { Path = @"C:\Daten\B", Name = "B" } },
                Targets = new List<BackupTarget>
                {
                    new BackupTarget { Id = "t1", Name = "USB", Path = @"E:\Sicherung" },
                    new BackupTarget { Id = "t2", Name = "NAS", Path = @"\nas\sicherung" }
                },
                Excludes = new List<string> { "*.tmp", "Thumbs.db" },
                ExcludeJunk = false, DownloadOnline = true, Hash = false, Active = false
            };
        }

        [Fact]
        public void SaveLoad_RoundTrip()
        {
            JobStore.Save(new List<BackupJob> { Sample() });
            var l = JobStore.Load();
            Assert.Single(l);
            var j = l[0];
            Assert.Equal("j1", j.Id);
            Assert.Equal("Dokumente", j.Name);
            Assert.Equal(new[] { @"C:\Daten\A", @"C:\Daten\B" }, j.Sources.ConvertAll(x => x.Path));
            Assert.Equal(2, j.Targets.Count);
            Assert.Equal("t2", j.Targets[1].Id);
            Assert.Equal("NAS", j.Targets[1].Name);
            Assert.Equal(@"\nas\sicherung", j.Targets[1].Path);
            Assert.Equal(new[] { "*.tmp", "Thumbs.db" }, j.Excludes);
            Assert.Equal(BackupDirection.OneWay, j.Direction);
            Assert.False(j.ExcludeJunk);
            Assert.True(j.DownloadOnline);
            Assert.False(j.Hash);
            Assert.False(j.Active);
        }

        [Fact]
        public void SaveLoad_RoundTrip_EncryptedTarget_KeepsConfirmedAndOldKeyId()
        {
            var j = Sample();
            j.Targets[0].Mode = StoreMode.Encrypted;
            j.Targets[0].SheetConfirmed = true;
            j.Targets[0].OldKeyId = "abc123";
            JobStore.Save(new List<BackupJob> { j });
            var l = JobStore.Load()[0];
            Assert.Equal(StoreMode.Encrypted, l.Targets[0].Mode);
            Assert.True(l.Targets[0].SheetConfirmed);
            Assert.Equal("abc123", l.Targets[0].OldKeyId);
            Assert.False(l.Targets[1].SheetConfirmed);
            Assert.Equal("", l.Targets[1].OldKeyId);
        }

        [Fact]
        public void Save_NeverWritesPendingFields()
        {
            var j = Sample();
            j.Targets[0].Mode = StoreMode.Encrypted;
            j.PendingPassword = "Geheim-Wert-4711";
            j.Targets[0].PendingRepoId = "repo-kennung-0815";
            j.Targets[0].PendingTag = "csam-j1";
            JobStore.Save(new List<BackupJob> { j });
            string json = System.IO.File.ReadAllText(System.IO.Path.Combine(dir.Path, "jobs.json"));
            Assert.DoesNotContain("Pending", json);
            Assert.DoesNotContain("Geheim-Wert-4711", json);
            Assert.DoesNotContain("repo-kennung-0815", json);
            var l = JobStore.Load()[0];
            Assert.Null(l.PendingPassword);
            Assert.Null(l.Targets[0].PendingRepoId);
        }

        [Fact]
        public void HasEncrypted_TrueOnlyWithEncryptedTarget()
        {
            var j = Sample();
            Assert.False(j.HasEncrypted);
            j.Targets[1].Mode = StoreMode.Encrypted;
            Assert.True(j.HasEncrypted);
        }

        void WriteJobs(string json)
        {
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir.Path, "jobs.json"), json);
        }

        [Fact]
        public void Load_OldSourcesAsStrings_AssignsNamesLikeStage1()
        {
            WriteJobs(@"[{ ""Id"":""j1"", ""Name"":""X"", ""Sources"": [ ""C:\\a\\Docs"", ""D:\\b\\Docs"" ] }]");
            var j = JobStore.Load()[0];
            Assert.Equal(new[] { @"C:\a\Docs", @"D:\b\Docs" }, j.Sources.ConvertAll(x => x.Path));
            Assert.Equal(new[] { "Docs", "Docs (2)" }, j.Sources.ConvertAll(x => x.Name));
        }

        [Fact]
        public void Load_OldTarget_Unc_BecomesNetwork_PathAndIdUnchanged()
        {
            WriteJobs(@"[{ ""Id"":""j1"", ""Targets"": [ { ""Id"":""t1"", ""Path"":""\\\\srv\\f\\z"" } ] }]");
            var t = JobStore.Load()[0].Targets[0];
            Assert.Equal(TargetKind.Network, t.Kind);
            Assert.Equal("t1", t.Id);
            Assert.Equal(@"\\srv\f\z", t.Path);
            Assert.Equal(StoreMode.TimeTravel, t.Mode);
        }

        [Fact]
        public void SaveLoad_RoundTrip_KeepsNamesKindRemoteMode()
        {
            var j = Sample();
            j.Sources[0].Name = "Eigen";
            j.Targets.Add(new BackupTarget { Id = "t3", Name = "Cloud", Kind = TargetKind.Dropbox, Remote = "dropbox-1a2b3c4d", Path = "Archiv/Sich", Mode = StoreMode.Mirror });
            JobStore.Save(new List<BackupJob> { j });
            var l = JobStore.Load()[0];
            Assert.Equal(new[] { "Eigen", "B" }, l.Sources.ConvertAll(x => x.Name));
            var t = l.Targets[2];
            Assert.Equal(TargetKind.Dropbox, t.Kind);
            Assert.Equal("dropbox-1a2b3c4d", t.Remote);
            Assert.Equal("Archiv/Sich", t.Path);
            Assert.Equal(StoreMode.Mirror, t.Mode);
            Assert.True(t.IsCloud);
            Assert.False(l.Targets[0].IsCloud);
        }

        // R26: ein Pfad, der auf "." oder ".." endet, ergibt den Namen des Ordners, auf den er zeigt – nie "." oder ".."
        [Fact]
        public void AddSource_PathEndingInDotOrDotDot_UsesRealFolderName()
        {
            var j = new BackupJob();
            Assert.Equal("Fotos", j.AddSource(@"D:\Daten\Fotos\.").Name);
            Assert.Equal("Daten", j.AddSource(@"D:\Daten\Fotos\..").Name);
            Assert.Equal("D", j.AddSource(@"D:\Fotos\..").Name);
            Assert.Equal("Fotos (2)", j.AddSource(@"E:\Fotos\...\").Name);
            Assert.Equal("Bilder", j.AddSource(@"\\server\freigabe\Bilder\.\").Name);

            // ebenso beim Laden alter Aufträge (Normalize vergibt fehlende Namen)
            var old = new BackupJob();
            old.Sources.Add(new BackupSource { Path = @"D:\Daten\Fotos\.." });
            JobStore.Normalize(old);
            Assert.Equal("Daten", old.Sources[0].Name);
        }

        [Fact]
        public void AddSource_AfterRemovingOther_KeepsExistingNames()
        {
            var j = new BackupJob();
            j.AddSource(@"C:\a\Docs");
            j.AddSource(@"D:\b\Docs");
            Assert.Equal("Docs (2)", j.Sources[1].Name);
            j.Sources.RemoveAt(0);
            var n = j.AddSource(@"E:\Docs");
            Assert.Equal("Docs", n.Name);
            Assert.Equal("Docs (2)", j.Sources[0].Name);
        }

        [Fact]
        public void Load_MissingFile_ReturnsEmpty()
        {
            Assert.Empty(JobStore.Load());
        }

        [Fact]
        public void Find_ByNameIgnoresCase_AndById()
        {
            JobStore.Save(new List<BackupJob> { Sample() });
            Assert.Equal("j1", JobStore.Find("dOKUMENTE").Id);
            Assert.Equal("Dokumente", JobStore.Find("j1").Name);
            Assert.Null(JobStore.Find("gibtsnicht"));
        }

        [Fact]
        public void DataDir_UsesOverride()
        {
            Assert.Equal(dir.Path, BackupPaths.DataDir);
            var s = BackupPaths.TargetState("j1", "t1");
            Assert.Equal(System.IO.Path.Combine(dir.Path, "stand", "j1", "t1"), s);
            Assert.True(System.IO.Directory.Exists(s));
        }
    }
}
