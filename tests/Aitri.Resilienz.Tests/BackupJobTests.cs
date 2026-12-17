using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    [CollectionDefinition("BackupPaths", DisableParallelization = true)]
    public class BackupPathsCollection { }

    /// <summary>Aufträge des Sicherungskerns: Quellnamen, Normalisieren, Konfliktliste (seit Stand 8 ohne eigene Auftragsdatei, U13), Datenordner.</summary>
    [Collection("BackupPaths")]
    public class BackupJobTests : IDisposable
    {
        readonly TestDir dir = new TestDir();
        public BackupJobTests() { BackupPaths.DataDirOverride = dir.Path; }

        public void Dispose()
        {
            BackupJobStore.OtherJobs = null;
            BackupPaths.DataDirOverride = TestData.Default;
            dir.Dispose();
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

            // ebenso beim Normalisieren (vergibt fehlende Namen)
            var old = new BackupJob();
            old.Sources.Add(new BackupSource { Path = @"D:\Daten\Fotos\.." });
            BackupJobStore.Normalize(old);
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

        // Normalize: fehlende Quellnamen in Listenreihenfolge, UNC-Ziele werden Netzziele; Pfade, Ids und Ablage bleiben
        [Fact]
        public void Normalize_NamesAndUncTarget_PathAndIdUnchanged()
        {
            var j = new BackupJob { Id = "j1" };
            j.Sources.Add(new BackupSource { Path = @"C:\a\Docs" });
            j.Sources.Add(new BackupSource { Path = @"D:\b\Docs" });
            j.Targets.Add(new BackupTarget { Id = "t1", Path = @"\\srv\f\z" });
            BackupJobStore.Normalize(j);
            Assert.Equal(new[] { "Docs", "Docs (2)" }, j.Sources.ConvertAll(x => x.Name));
            Assert.Equal(new[] { @"C:\a\Docs", @"D:\b\Docs" }, j.Sources.ConvertAll(x => x.Path));
            var t = j.Targets[0];
            Assert.Equal(TargetKind.Network, t.Kind);
            Assert.Equal("t1", t.Id);
            Assert.Equal(@"\\srv\f\z", t.Path);
            Assert.Equal(StoreMode.TimeTravel, t.Mode);
        }

        // U13: die Konfliktliste besteht nur aus OtherJobs (den Jobs mit Zielen von ai.TRI); eine eigene Auftragsdatei gibt es nicht mehr
        [Fact]
        public void LoadForConflicts_OnlyOtherJobs()
        {
            Assert.Empty(BackupJobStore.LoadForConflicts());
            Assert.Empty(Directory.GetFileSystemEntries(dir.Path));

            var a = new BackupJob { Id = "a1", Name = "A" };
            BackupJobStore.OtherJobs = () => new[] { a, null };
            Assert.Equal(new[] { "a1" }, BackupJobStore.LoadForConflicts().ConvertAll(x => x.Id));
            BackupJobStore.OtherJobs = () => null;
            Assert.Empty(BackupJobStore.LoadForConflicts());
            // ein Fehler beim Nachschlagen kommt durch (der Lauf warnt dann)
            BackupJobStore.OtherJobs = () => throw new IOException("gesperrt");
            Assert.Throws<IOException>(() => BackupJobStore.LoadForConflicts());
            Assert.Empty(Directory.GetFileSystemEntries(dir.Path));
        }

        [Fact]
        public void DataDir_UsesOverride()
        {
            Assert.Equal(dir.Path, BackupPaths.DataDir);
            var s = BackupPaths.TargetState("j1", "t1");
            Assert.Equal(Path.Combine(dir.Path, "stand", "j1", "t1"), s);
            Assert.True(Directory.Exists(s));
        }
    }
}
