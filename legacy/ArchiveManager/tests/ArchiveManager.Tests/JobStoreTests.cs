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
        public void Dispose() { BackupPaths.DataDirOverride = null; dir.Dispose(); }

        static BackupJob Sample()
        {
            return new BackupJob
            {
                Id = "j1", Name = "Dokumente",
                Sources = new List<string> { @"C:\Daten\A", @"C:\Daten\B" },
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
            Assert.Equal(new[] { @"C:\Daten\A", @"C:\Daten\B" }, j.Sources);
            Assert.Equal(2, j.Targets.Count);
            Assert.Equal("t2", j.Targets[1].Id);
            Assert.Equal("NAS", j.Targets[1].Name);
            Assert.Equal(@"\nas\sicherung", j.Targets[1].Path);
            Assert.Equal(new[] { "*.tmp", "Thumbs.db" }, j.Excludes);
            Assert.Equal(BackupFormat.Files, j.Format);
            Assert.Equal(BackupDirection.OneWay, j.Direction);
            Assert.False(j.ExcludeJunk);
            Assert.True(j.DownloadOnline);
            Assert.False(j.Hash);
            Assert.False(j.Active);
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
