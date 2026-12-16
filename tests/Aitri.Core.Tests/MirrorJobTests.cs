using System;
using System.IO;
using System.Linq;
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

        // Meldungszeilen gehen nach dem Namen, Einzelziele nach der Kennung: beides muss eindeutig sein
        [Fact]
        public void Problem_DuplicateTargetIdsOrNames_Refused()
        {
            MirrorJob j = Sample();
            j.Targets[1].Id = j.Targets[0].Id.ToUpperInvariant();
            Assert.Equal("Zwei Ziele haben dieselbe Kennung „A1B2C3D4“.", j.Problem());

            j = Sample();
            j.Targets[1].Name = " nas";
            Assert.Equal("Zwei Ziele heißen „ nas“. Jedes Ziel braucht einen eigenen Namen.", j.Problem());

            // ohne Namen zählt der Ort als Name
            j = Sample();
            j.Targets[0].Name = "";
            j.Targets[1] = new MirrorTarget { Id = "c0c0c0c0", Name = @"\\NAS\Spiegel", Kind = MirrorTargetKind.Local, Path = @"D:\x" };
            Assert.Equal(@"Zwei Ziele heißen „\\NAS\Spiegel“. Jedes Ziel braucht einen eigenen Namen.", j.Problem());

            j = Sample();
            j.Targets[1].Name = "NAS 2";
            Assert.Null(j.Problem());
        }

        /// <summary>Ein Job mit einem lokalen, einem Netz- und einem Cloud-Ziel und zwei Quellen.</summary>
        static MirrorJob Prints() => new()
        {
            Name = "Abdruck",
            Sources =
            [
                new MirrorSource { Path = @"D:\Daten\Belege", Name = "Belege" },
                new MirrorSource { Path = @"D:\Daten\Archiv", Name = "Archiv" },
            ],
            Targets =
            [
                new MirrorTarget { Id = "11111111", Name = "Platte", Kind = MirrorTargetKind.Local, Path = @"E:\Spiegel" },
                new MirrorTarget { Id = "22222222", Name = "NAS", Kind = MirrorTargetKind.Network, Path = @"\\nas\spiegel" },
                new MirrorTarget { Id = "33333333", Name = "Wolke", Kind = MirrorTargetKind.Dropbox, Remote = "dropbox", Path = "Spiegel/Archiv" },
            ],
        };

        [Fact]
        public void Fingerprint_ChangesWithPlaceKindRemoteOrSources()
        {
            MirrorJob j = Prints();
            string[] before = [.. j.Targets.Select(j.Fingerprint)];
            Assert.All(before, f => Assert.Matches("^[0-9a-f]{16}$", f));
            Assert.Equal(3, before.Distinct().Count());

            void Changed(Action<MirrorJob> change, int target)
            {
                MirrorJob k = Prints();
                change(k);
                Assert.NotEqual(before[target], k.Fingerprint(k.Targets[target]));
            }
            Changed(k => k.Targets[0].Path = @"E:\Anders", 0);
            Changed(k => k.Targets[1].Kind = MirrorTargetKind.Local, 1);
            Changed(k => k.Targets[2].Remote = "dropbox2", 2);
            Changed(k => k.Targets[2].Kind = MirrorTargetKind.OneDrive, 2);
            Changed(k => k.Targets[2].Path = "Spiegel/Anders", 2);
            for (int i = 0; i < 3; i++)
            {
                Changed(k => k.Sources[0].Path = @"D:\Daten\Andere", i);
                Changed(k => k.Sources[1].Name = "Altes Archiv", i);
                Changed(k => k.Sources.Add(new MirrorSource { Path = @"D:\Mehr" }), i);
                Changed(k => k.Sources.RemoveAt(1), i);
            }
        }

        [Fact]
        public void Fingerprint_SameForNameScheduleExcludesHash()
        {
            MirrorJob j = Prints();
            string[] before = [.. j.Targets.Select(j.Fingerprint)];
            MirrorJob k = Prints();
            k.Name = "Anders";
            k.Schedule = new Schedule(ScheduleKind.DailyAt, At: new TimeOnly(3, 0));
            k.RunOnAppStart = true;
            k.Excludes = ["*.bak"];
            k.ExcludeJunk = false;
            k.Hash = false;
            k.DownloadOnline = true;
            foreach (MirrorTarget t in k.Targets) t.Name += " neu";
            k.Sources.Reverse();   // die Reihenfolge der Quellen zählt nicht
            Assert.Equal(before, k.Targets.Select(k.Fingerprint));
            k.Targets[0].Confirmed = "0123456789abcdef";   // die Bestätigung selbst zählt nicht
            Assert.Equal(before[0], k.Fingerprint(k.Targets[0]));
        }

        [Fact]
        public void Fingerprint_LocalCaseAndTrailingSeparator_Same()
        {
            MirrorJob j = Prints();
            string[] before = [.. j.Targets.Select(j.Fingerprint)];
            MirrorJob k = Prints();
            k.Targets[0].Path = @" e:\spiegel\ ";
            k.Targets[1].Path = @"\\NAS\Spiegel/";
            k.Sources[0].Path = @"d:\daten\belege\";
            k.Sources[1].Path = @"  D:\DATEN\ARCHIV/";
            Assert.Equal(before, k.Targets.Select(k.Fingerprint));   // Quellen gelten auch für das Cloud-Ziel

            // Cloud: Rand-Leerraum, Trenner am Ende und „\“ statt „/“ zählen nicht
            k.Targets[2].Path = @" Spiegel\Archiv/ ";
            Assert.Equal(before[2], k.Fingerprint(k.Targets[2]));
        }

        [Fact]
        public void Fingerprint_CloudFolderCaseMatters()
        {
            MirrorJob j = Prints();
            string before = j.Fingerprint(j.Targets[2]);
            j.Targets[2].Path = "spiegel/archiv";
            Assert.NotEqual(before, j.Fingerprint(j.Targets[2]));
        }

        [Fact]
        public void Confirm_StaleFingerprint_False_NothingSet()
        {
            MirrorJob j = Prints();
            MirrorTarget t = j.Targets[0];
            Assert.Equal("", t.Confirmed);
            Assert.False(j.IsConfirmed(t));
            Assert.Equal(j.Targets, j.Unconfirmed());
            string fp = j.Fingerprint(t);

            j.Sources[0].Path = @"D:\Daten\Anders";   // seit dem Probelauf geändert
            Assert.False(j.Confirm(t.Id, fp));
            Assert.Equal("", t.Confirmed);
            Assert.False(j.Confirm("unbekannt", j.Fingerprint(t)));
            Assert.False(j.Confirm(t.Id, ""));
            Assert.Equal("", t.Confirmed);

            Assert.True(j.Confirm(t.Id, j.Fingerprint(t)));
            Assert.Equal(j.Fingerprint(t), t.Confirmed);
            Assert.True(j.IsConfirmed(t));
            Assert.Equal([j.Targets[1], j.Targets[2]], j.Unconfirmed());

            // später geändert: nicht mehr bestätigt
            t.Path = @"E:\Woanders";
            Assert.False(j.IsConfirmed(t));
            Assert.Equal(3, j.Unconfirmed().Count);
        }

        [Fact]
        public void Confirmed_SurvivesSaveAndLoad()
        {
            MirrorJob j = Sample();
            Assert.True(j.Confirm(j.Targets[1].Id, j.Fingerprint(j.Targets[1])));
            var store = new JobStore(_t.Root);
            store.Save(j, null);
            MirrorJob back = Assert.IsType<MirrorJob>(Assert.Single(new JobStore(_t.Root).All()));
            Assert.Equal("", back.Targets[0].Confirmed);
            Assert.Equal(j.Targets[1].Confirmed, back.Targets[1].Confirmed);
            Assert.False(back.IsConfirmed(back.Targets[0]));
            Assert.True(back.IsConfirmed(back.Targets[1]));
        }

        [Fact]
        public void HandWritten_ConfirmedNull_Normalized()
        {
            Directory.CreateDirectory(_t.P("Jobs"));
            File.WriteAllText(Path.Combine(_t.P("Jobs"), "Kurz.json"),
                "{\"art\":\"spiegeln\",\"Id\":\"0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0\",\"Name\":\"Kurz\",\"Targets\":[{\"Path\":\"x\",\"Confirmed\":null}]}");
            MirrorJob j = Assert.IsType<MirrorJob>(Assert.Single(new JobStore(_t.Root).All()));
            Assert.Equal("", j.Targets[0].Confirmed);
            Assert.False(j.IsConfirmed(j.Targets[0]));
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
