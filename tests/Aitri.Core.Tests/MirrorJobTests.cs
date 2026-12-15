using System;
using System.IO;
using System.Text.Json;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Job „Spiegeln“ (U4 Daten verteilen): Ablage als Job-Datei, Art, Prüfung der Pflichtangaben, keine KI.</summary>
    [Collection(LanguageCollection.Name)]
    public class MirrorJobTests : IDisposable
    {
        readonly TempTree _t = new("aitri-mirrorjob-");

        public MirrorJobTests() => L.Init("de");

        public void Dispose() => _t.Dispose();

        static MirrorJob Sample() => new()
        {
            Name = "NAS spiegeln",
            Sources = [new MirrorSource { Path = Path.Combine("Daten", "Archiv"), Name = "Archiv" }],
            Targets =
            [
                new MirrorTarget { Id = "a1b2c3d4", Name = "NAS", Kind = MirrorTargetKind.Network, Path = @"\\nas\spiegel" },
                new MirrorTarget { Id = "e5f6a7b8", Name = "Dropbox", Kind = MirrorTargetKind.Dropbox, Remote = "dropbox", Path = "Spiegel/Archiv" },
            ],
            Excludes = ["*.tmp", "Cache"],
            Schedule = new Schedule(ScheduleKind.DailyAt, At: new TimeOnly(22, 0)),
        };

        [Fact]
        public void Defaults()
        {
            var j = new MirrorJob();
            Assert.True(j.ExcludeJunk);
            Assert.True(j.Hash);
            Assert.False(j.DownloadOnline);
            Assert.Empty(j.Sources);
            Assert.Empty(j.Targets);
            var t = new MirrorTarget();
            Assert.Equal(8, t.Id.Length);
            Assert.NotEqual(t.Id, new MirrorTarget().Id);
            Assert.Equal(MirrorTargetKind.Local, t.Kind);
            Assert.False(t.IsCloud);
        }

        [Fact]
        public void SaveAndLoad_RoundTrip()
        {
            MirrorJob j = Sample();
            var store = new JobStore(_t.Root);
            Assert.Null(store.Validate(j, null));
            store.Save(j, null);
            string text = File.ReadAllText(Path.Combine(_t.P("Jobs"), "NAS spiegeln.json"));
            Assert.Contains("\"art\": \"spiegeln\"", text);
            Assert.Contains("\"Network\"", text);   // Aufzählungen als Text
            Assert.DoesNotContain("IsCloud", text);

            MirrorJob back = Assert.IsType<MirrorJob>(Assert.Single(new JobStore(_t.Root).All()));
            Assert.Equal(JsonSerializer.Serialize<JobDefinition>(j, JobStore.Json), JsonSerializer.Serialize<JobDefinition>(back, JobStore.Json));
            Assert.Equal("e5f6a7b8", back.Targets[1].Id);
            Assert.True(back.Targets[1].IsCloud);
            Assert.Equal(new TimeOnly(22, 0), back.Schedule.At);
        }

        [Fact]
        public void Kind_IsSpiegeln() => Assert.Equal("spiegeln", JobHost.KindOf(typeof(MirrorJob)));

        [Fact]
        public void HandWritten_MissingLists_Normalized()
        {
            Directory.CreateDirectory(_t.P("Jobs"));
            File.WriteAllText(Path.Combine(_t.P("Jobs"), "Kurz.json"),
                "{\"art\":\"spiegeln\",\"Id\":\"0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0\",\"Name\":\"Kurz\",\"Sources\":null,\"Targets\":[{\"Path\":null,\"Name\":\"X\"}]}");
            var store = new JobStore(_t.Root);
            MirrorJob j = Assert.IsType<MirrorJob>(Assert.Single(store.All()));
            Assert.Empty(store.Problems);
            Assert.Empty(j.Sources);
            Assert.NotNull(j.Excludes);
            Assert.Equal("", Assert.Single(j.Targets).Path);
            Assert.Equal("Der Job braucht mindestens eine Quelle.", j.Problem());
        }

        [Fact]
        public void Problem_RequiredParts()
        {
            Assert.Null(Sample().Problem());
            Assert.Equal("Der Job braucht mindestens eine Quelle.", new MirrorJob { Targets = [new MirrorTarget { Path = "x" }] }.Problem());
            Assert.Equal("Der Job braucht mindestens ein Ziel.", new MirrorJob { Sources = [new MirrorSource { Path = "x" }] }.Problem());

            MirrorJob j = Sample();
            j.Sources[0].Path = " ";
            Assert.Equal("Eine Quelle hat keinen Ordner.", j.Problem());

            j = Sample();
            j.Targets[0].Path = "";
            Assert.Equal("Das Ziel „NAS“ hat keinen Ordner.", j.Problem());

            j = Sample();
            j.Targets[1].Remote = "";
            Assert.Equal("Das Ziel „Dropbox“ hat kein Konto.", j.Problem());

            j = Sample();
            j.Targets[1].Path = "";   // Cloud: leerer Pfad = Wurzel des Kontos, erlaubt
            Assert.Null(j.Problem());
        }

        [Fact]
        public void Needs_NoKi_ScheduledOnlyWithSchedule()
        {
            var ki = new KiSettings();
            MirrorJob j = Sample();
            JobPreauth n = j.Needs(ki);
            Assert.Equal(KiData.None, n.Sends);
            Assert.Equal("", n.ProviderId);
            Assert.True(n.Scheduled);
            Assert.Null(j.EffectiveRoute(ki));

            j.Schedule = new Schedule(ScheduleKind.Off);
            Assert.False(j.Needs(ki).Scheduled);
            j.RunOnAppStart = true;
            Assert.True(j.Needs(ki).Scheduled);
        }

        [Fact]
        public void Delete_RemovesFileAndFolder_NotWhileRunning()
        {
            var store = new JobStore(_t.Root);
            MirrorJob j = Sample();
            store.Save(j, null);
            string dir = store.DirOf(j.Name);
            Directory.CreateDirectory(Path.Combine(dir, "Protokolle"));
            using (RunLock.TryAcquire(dir))
            {
                IOException e = Assert.Throws<IOException>(() => store.Delete(j));
                Assert.Equal("Der Job „NAS spiegeln“ läuft gerade – löschen geht erst nach dem Lauf.", e.Message);
            }
            Assert.Single(store.All());

            var other = Sample();   // gleicher Name, andere Id: gehört nicht diesem Job
            Assert.Throws<IOException>(() => store.Delete(other));

            store.Delete(j);
            Assert.Empty(store.All());
            Assert.False(Directory.Exists(dir));
            Assert.Throws<IOException>(() => store.Delete(j));
        }

        [Fact]
        public void Clone_Deep_SameIds()
        {
            MirrorJob j = Sample();
            MirrorJob c = j.Clone();
            Assert.Equal(j.Id, c.Id);
            Assert.Equal(j.Targets[1].Id, c.Targets[1].Id);
            c.Targets.Clear();
            c.Sources[0].Path = "anders";
            Assert.Equal(2, j.Targets.Count);
            Assert.Equal(Path.Combine("Daten", "Archiv"), j.Sources[0].Path);
        }

        [Fact]
        public void RunReasonText()
        {
            Assert.Equal("nach Zeitplan", RunReason.Schedule.Text());
            Assert.Equal("von Hand", RunReason.Manual.Text());
        }
    }
}
