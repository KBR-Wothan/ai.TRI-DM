using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Job-Art „sichern“ (Spec 4.2, U10, U11): Ablage je Ziel (Zeitreise oder verschlüsselt), Bestätigung nur verschlüsselter Ziele über
    /// Art, Konto, Ort und Kennwortstand, Anstecken, Pflichtangaben, Job-Datei mit „art“: „sichern“. Dazu „Spiegel-Ziele lassen sich nicht
    /// verschlüsseln“, der Auslöser „beim Anstecken“ und der Autostart.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public sealed class BackupJobDefinitionTests : IDisposable
    {
        readonly TempTree _t = new("aitri-backupjob-");

        public BackupJobDefinitionTests() => L.Init("de");

        public void Dispose()
        {
            L.Init("de");
            _t.Dispose();
        }

        static BackupJobDefinition Sample() => new()
        {
            Name = "Archiv sichern",
            Sources = [new JobSource { Path = Path.Combine("Daten", "Archiv"), Name = "Archiv" }],
            Targets =
            [
                new JobTarget { Id = "a1b2c3d4", Name = "Platte", Kind = JobTargetKind.Local, Path = @"E:\Sicherung" },
                new JobTarget { Id = "e5f6a7b8", Name = "Tresor", Kind = JobTargetKind.Local, Path = @"F:\Tresor", Store = TargetStore.Encrypted },
                new JobTarget { Id = "c9d0e1f2", Name = "Wolke", Kind = JobTargetKind.Dropbox, Remote = "dropbox", Path = "Sicherung/Archiv", Store = TargetStore.Encrypted },
            ],
            SecretStamp = "0123456789abcdef",
        };

        static string Hex16(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s))).Substring(0, 16);

        [Fact]
        public void Backup_Defaults_And_Kind()
        {
            var j = new BackupJobDefinition();
            Assert.False(j.RunOnDriveArrival);
            Assert.Equal("", j.SecretStamp);
            Assert.False(j.HasEncrypted);
            Assert.Equal(TargetStore.TimeTravel, new JobTarget().Store);
            Assert.Equal("sichern", BackupJobDefinition.Art);
            Assert.Equal("sichern", JobHost.KindOf(typeof(BackupJobDefinition)));
            Assert.True(Sample().HasEncrypted);
        }

        /// <summary>U10: ein Zeitreise-Ziel braucht keine Erstlauf-Bestätigung, es gilt immer als bestätigt.</summary>
        [Fact]
        public void Backup_TimeTravelTarget_AlwaysConfirmed()
        {
            var j = new BackupJobDefinition
            {
                Sources = [new JobSource { Path = @"C:\Daten" }],
                Targets = [new JobTarget { Name = "Platte", Path = @"E:\Sicherung" }],
            };
            JobTarget t = j.Targets[0];
            Assert.Equal("", t.Confirmed);
            Assert.False(j.NeedsConfirmation(t));
            Assert.True(j.IsConfirmed(t));
            Assert.Empty(j.Unconfirmed());

            // auch nach Ortswechsel: die Bindung am Ziel (job.txt) schützt, nicht die Bestätigung
            t.Path = @"G:\Anderswo";
            Assert.True(j.IsConfirmed(t));

            // ein verschlüsseltes Ziel daneben braucht sie
            j.SecretStamp = BackupJobDefinition.NewSecretStamp();
            j.Targets.Add(new JobTarget { Name = "Tresor", Path = @"F:\Tresor", Store = TargetStore.Encrypted });
            Assert.True(j.NeedsConfirmation(j.Targets[1]));
            Assert.Same(j.Targets[1], Assert.Single(j.Unconfirmed()));
        }

        /// <summary>U11: Fingerabdruck verschlüsselt = Art, Konto (nur Cloud), Ort und Kennwortstand – nicht Quellen oder Name.</summary>
        [Fact]
        public void Backup_Encrypted_Fingerprint()
        {
            BackupJobDefinition j = Sample();
            JobTarget local = j.Targets[1], cloud = j.Targets[2];

            // Festlegung: erste 16 Hex-Zeichen (klein) von SHA-256 über UTF-8 von „Encrypted|Art|Konto|Ort|SecretStamp“
            Assert.Equal(Hex16(@"Encrypted|Local||F:\TRESOR|0123456789abcdef"), j.Fingerprint(local));
            Assert.Equal(Hex16("Encrypted|Dropbox|dropbox|Sicherung/Archiv|0123456789abcdef"), j.Fingerprint(cloud));

            string fl = j.Fingerprint(local), fc = j.Fingerprint(cloud);

            // unabhängig von Quellen, Job-Name, Zielname, Zeitplan, Ausschlüssen, Prüfsumme
            BackupJobDefinition k = j.Clone();
            k.Name = "Anders";
            k.Sources.Add(new JobSource { Path = @"D:\Mehr", Name = "Mehr" });
            k.Sources[0].Path = @"C:\Woanders";
            k.Targets[1].Name = "Neu";
            k.Schedule = new Schedule(ScheduleKind.DailyAt, At: new TimeOnly(3, 0));
            k.Excludes.Add("*.tmp");
            k.Hash = false;
            k.RunOnDriveArrival = true;
            Assert.Equal(fl, k.Fingerprint(k.Targets[1]));
            Assert.Equal(fc, k.Fingerprint(k.Targets[2]));

            // Ort vereinheitlicht wie beim Spiegel: Groß-/Kleinschreibung und Trenner am Ende zählen lokal nicht
            k.Targets[1].Path = @"f:\tresor\";
            Assert.Equal(fl, k.Fingerprint(k.Targets[1]));

            // ändert sich mit Ort, Konto (Cloud) und SecretStamp
            k.Targets[1].Path = @"F:\Tresor2";
            Assert.NotEqual(fl, k.Fingerprint(k.Targets[1]));
            k.Targets[2].Remote = "dropbox2";
            Assert.NotEqual(fc, k.Fingerprint(k.Targets[2]));
            k = j.Clone();
            k.Targets[2].Path = "Sicherung/archiv";   // Cloud-Ordner in ihrer Schreibweise
            Assert.NotEqual(fc, k.Fingerprint(k.Targets[2]));
            k = j.Clone();
            k.Targets[1].Remote = "egal";   // Konto zählt nur bei Cloud
            Assert.Equal(fl, k.Fingerprint(k.Targets[1]));
            k.SecretStamp = "fedcba9876543210";
            Assert.NotEqual(fl, k.Fingerprint(k.Targets[1]));
            Assert.NotEqual(fc, k.Fingerprint(k.Targets[2]));

            // bestätigt – nach neuem Kennwortstand wieder unbestätigt
            Assert.True(j.Confirm(local.Id, fl));
            Assert.True(j.Confirm(cloud.Id, fc));
            Assert.Empty(j.Unconfirmed());
            j.SecretStamp = BackupJobDefinition.NewSecretStamp();
            Assert.False(j.IsConfirmed(local));
            Assert.False(j.IsConfirmed(cloud));
            Assert.Equal(new[] { local, cloud }, j.Unconfirmed());
        }

        /// <summary>
        /// 0.8.1 (Nachprüfung, Notfallblatt veraltet): Liegt eine Quelle auf einer Netzfreigabe, druckt das Blatt je Laufwerk und Freigabe einen
        /// Befehl – dann zählt die Menge der Laufwerke und Freigaben im Fingerabdruck. Kommt eine Freigabe dazu, ist das Blatt wieder unbestätigt.
        /// </summary>
        [Fact]
        public void Backup_Encrypted_Fingerprint_ShareSources_Count()
        {
            BackupJobDefinition j = Sample();
            j.Sources = [new JobSource { Path = @"C:\Daten", Name = "Daten" }];
            JobTarget local = j.Targets[1];
            string before = j.Fingerprint(local);
            Assert.True(j.Confirm(local.Id, before));

            // eine Freigabe kommt dazu: anderer Fingerabdruck (Laufwerke und Freigaben in Großbuchstaben, sortiert), Blatt unbestätigt
            j.Sources.Add(new JobSource { Path = @"\\server\Share\Fotos", Name = "Fotos" });
            Assert.Equal(Hex16(@"Encrypted|Local||F:\TRESOR|0123456789abcdef|/C;/\\SERVER\SHARE"), j.Fingerprint(local));
            Assert.False(j.IsConfirmed(local));
            Assert.Contains(local, j.Unconfirmed());
            string withShare = j.Fingerprint(local);
            Assert.True(j.Confirm(local.Id, withShare));

            // weitere Ordner auf denselben Laufwerken und Freigaben, andere Schreibweise oder Reihenfolge: dieselben Befehle, bleibt bestätigt
            j.Sources.Add(new JobSource { Path = @"\\SERVER\share\Musik", Name = "Musik" });
            j.Sources.Insert(0, new JobSource { Path = @"c:\Mehr", Name = "Mehr" });
            Assert.Equal(withShare, j.Fingerprint(local));
            Assert.True(j.IsConfirmed(local));

            // noch ein Laufwerk neben der Freigabe: ein Befehl mehr, unbestätigt
            j.Sources.Add(new JobSource { Path = @"D:\Noch", Name = "Noch" });
            Assert.NotEqual(withShare, j.Fingerprint(local));

            // die Freigabe wieder weg: nur Laufwerke, wieder der Wert ohne Quellen
            j.Sources.RemoveAll(s => s.Path.StartsWith(@"\\", StringComparison.Ordinal));
            Assert.Equal(before, j.Fingerprint(local));
        }

        /// <summary>
        /// 0.8.1: Ein unter 0.8.0 bestätigtes Blatt (Fingerabdruck ohne Quellen) bleibt bestätigt, solange die Quellen nur auf Laufwerken liegen –
        /// auch wenn Laufwerke dazukommen; mit einer Netzfreigabe ist es neu zu bestätigen.
        /// </summary>
        [Fact]
        public void Backup_Encrypted_ConfirmedUnder080_DrivesOnly_StaysConfirmed()
        {
            BackupJobDefinition j = Sample();
            j.Sources = [new JobSource { Path = @"C:\Daten", Name = "Daten" }, new JobSource { Path = @"D:\Fotos", Name = "Fotos" }];
            JobTarget local = j.Targets[1], cloud = j.Targets[2];
            // so stand der Fingerabdruck in 0.8.0 in der Job-Datei
            local.Confirmed = Hex16(@"Encrypted|Local||F:\TRESOR|0123456789abcdef");
            cloud.Confirmed = Hex16("Encrypted|Dropbox|dropbox|Sicherung/Archiv|0123456789abcdef");
            Assert.True(j.IsConfirmed(local));
            Assert.True(j.IsConfirmed(cloud));
            j.Sources.Add(new JobSource { Path = @"E:\Neu", Name = "Neu" });
            Assert.Empty(j.Unconfirmed());

            j.Sources.Add(new JobSource { Path = @"\\cloud\remote", Name = "NAS" });
            Assert.False(j.IsConfirmed(local));
            Assert.False(j.IsConfirmed(cloud));
            Assert.True(j.IsConfirmed(j.Targets[0]));   // Zeitreise braucht keine Bestätigung
        }

        [Fact]
        public void Backup_NewSecretStamp_16LowerHex_Random()
        {
            string a = BackupJobDefinition.NewSecretStamp(), b = BackupJobDefinition.NewSecretStamp();
            Assert.Matches("^[0-9a-f]{16}$", a);
            Assert.Matches("^[0-9a-f]{16}$", b);
            Assert.NotEqual(a, b);
        }

        [Fact]
        public void Backup_RoundTrip_ArtSichern()
        {
            BackupJobDefinition j = Sample();
            j.RunOnDriveArrival = true;
            Assert.True(j.Confirm(j.Targets[1].Id, j.Fingerprint(j.Targets[1])));
            var store = new JobStore(_t.Root);
            Assert.Null(store.Validate(j, null));
            store.Save(j, null);
            string text = File.ReadAllText(Path.Combine(_t.P("Jobs"), "Archiv sichern.json"));
            Assert.Contains("\"art\": \"sichern\"", text);
            Assert.Contains("\"RunOnDriveArrival\": true", text);
            Assert.Contains("\"SecretStamp\": \"0123456789abcdef\"", text);
            Assert.DoesNotContain("HasEncrypted", text);

            using (JsonDocument doc = JsonDocument.Parse(text))
            {
                JsonElement[] targets = [.. doc.RootElement.GetProperty("Targets").EnumerateArray()];
                Assert.False(targets[0].TryGetProperty("Store", out _));   // Zeitreise = Vorgabe: nicht geschrieben
                Assert.Equal("Encrypted", targets[1].GetProperty("Store").GetString());
                Assert.Equal("Encrypted", targets[2].GetProperty("Store").GetString());
            }

            BackupJobDefinition back = Assert.IsType<BackupJobDefinition>(Assert.Single(new JobStore(_t.Root).All()));
            Assert.Equal(JsonSerializer.Serialize<JobDefinition>(j, JobStore.Json), JsonSerializer.Serialize<JobDefinition>(back, JobStore.Json));
            Assert.True(back.RunOnDriveArrival);
            Assert.Equal("0123456789abcdef", back.SecretStamp);
            Assert.Equal(TargetStore.TimeTravel, back.Targets[0].Store);
            Assert.Equal(TargetStore.Encrypted, back.Targets[1].Store);
            Assert.True(back.IsConfirmed(back.Targets[1]));
            Assert.False(back.IsConfirmed(back.Targets[2]));

            // Spiegel-Jobs schreiben nie „Store“
            var m = new MirrorJob
            {
                Name = "Spiegel",
                Sources = [new JobSource { Path = @"C:\Daten" }],
                Targets = [new JobTarget { Name = "NAS", Kind = JobTargetKind.Network, Path = @"\\nas\spiegel" }],
            };
            store.Save(m, null);
            string mirror = File.ReadAllText(Path.Combine(_t.P("Jobs"), "Spiegel.json"));
            Assert.Contains("\"art\": \"spiegeln\"", mirror);
            Assert.DoesNotContain("Store", mirror);
            Assert.DoesNotContain("SecretStamp", mirror);
            Assert.DoesNotContain("RunOnDriveArrival", mirror);
        }

        [Fact]
        public void Backup_HandWritten_SecretStampNull_Normalized()
        {
            Directory.CreateDirectory(_t.P("Jobs"));
            File.WriteAllText(Path.Combine(_t.P("Jobs"), "Kurz.json"),
                "{\"art\":\"sichern\",\"Id\":\"0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0\",\"Name\":\"Kurz\",\"SecretStamp\":null,"
                + "\"Targets\":[{\"Path\":\"E:\\\\S\",\"Name\":\"X\"},{\"Path\":\"F:\\\\T\",\"Name\":\"Y\",\"Store\":\"Encrypted\"}]}");
            var store = new JobStore(_t.Root);
            BackupJobDefinition j = Assert.IsType<BackupJobDefinition>(Assert.Single(store.All()));
            Assert.Empty(store.Problems);
            Assert.Equal("", j.SecretStamp);
            Assert.Equal(TargetStore.TimeTravel, j.Targets[0].Store);
            Assert.Equal(TargetStore.Encrypted, j.Targets[1].Store);
        }

        [Fact]
        public void Backup_Clone_Deep_SameType()
        {
            BackupJobDefinition j = Sample();
            j.RunOnDriveArrival = true;
            BackupJobDefinition c = j.Clone();
            Assert.IsType<BackupJobDefinition>(c);
            Assert.NotSame(j, c);
            Assert.NotSame(j.Targets[1], c.Targets[1]);
            Assert.Equal(j.Id, c.Id);
            Assert.Equal(TargetStore.Encrypted, c.Targets[1].Store);
            Assert.Equal(j.SecretStamp, c.SecretStamp);
            Assert.True(c.RunOnDriveArrival);
            Assert.IsType<BackupJobDefinition>(j.CloneJob());
        }

        [Fact]
        public void Mirror_EncryptedTarget_Problem()
        {
            var m = new MirrorJob
            {
                Sources = [new JobSource { Path = @"C:\Daten" }],
                Targets = [new JobTarget { Name = "NAS", Kind = JobTargetKind.Network, Path = @"\\nas\spiegel" }],
            };
            Assert.Null(m.Problem());
            m.Targets[0].Store = TargetStore.Encrypted;
            Assert.Equal("Spiegel-Ziele lassen sich nicht verschlüsseln.", m.Problem());
        }

        [Fact]
        public void Backup_Problem_BaseChecksApply()
        {
            Assert.Null(Sample().Problem());
            Assert.Equal("Der Job braucht mindestens eine Quelle.", new BackupJobDefinition { Targets = [new JobTarget { Path = "x" }] }.Problem());
            Assert.Equal("Der Job braucht mindestens ein Ziel.", new BackupJobDefinition { Sources = [new JobSource { Path = "x" }] }.Problem());
        }

        /// <summary>Eine von Hand eingetragene unbekannte Ablage (Zahl) wird nie still als Zeitreise behandelt.</summary>
        [Fact]
        public void Target_UnknownStore_Problem()
        {
            BackupJobDefinition j = Sample();
            j.Targets[0].Store = (TargetStore)7;
            Assert.Equal("Das Ziel „Platte“ hat eine unbekannte Ablage.", j.Problem());
        }

        [Fact]
        public void Backup_DriveArrivalWithoutLocalTarget_Problem()
        {
            var j = new BackupJobDefinition
            {
                Sources = [new JobSource { Path = @"C:\Daten" }],
                Targets =
                [
                    new JobTarget { Name = "NAS", Kind = JobTargetKind.Network, Path = @"\\nas\sicherung" },
                    new JobTarget { Name = "Wolke", Kind = JobTargetKind.OneDrive, Remote = "onedrive", Path = "Sicherung" },
                ],
                RunOnDriveArrival = true,
            };
            Assert.Equal("Beim Anstecken sichern geht nur mit einem Ziel auf einem Laufwerk dieses Rechners.", j.Problem());
            j.RunOnDriveArrival = false;
            Assert.Null(j.Problem());
            j.RunOnDriveArrival = true;
            j.Targets.Add(new JobTarget { Name = "Platte", Path = @"E:\Sicherung" });
            Assert.Null(j.Problem());
        }

        [Fact]
        public void Backup_EncryptedWithoutStamp_Problem()
        {
            BackupJobDefinition j = Sample();
            j.SecretStamp = "";
            Assert.Equal("Für die verschlüsselten Ziele fehlt das Kennwort des Jobs.", j.Problem());
            j.SecretStamp = "  ";
            Assert.Equal("Für die verschlüsselten Ziele fehlt das Kennwort des Jobs.", j.Problem());

            // ohne verschlüsseltes Ziel braucht es keinen Kennwortstand
            j.Targets.RemoveAll(t => t.Store == TargetStore.Encrypted);
            j.SecretStamp = "";
            Assert.False(j.HasEncrypted);
            Assert.Null(j.Problem());
        }

        [Fact]
        public void Backup_SwitchUnattendedOff_ClearsDriveArrival()
        {
            BackupJobDefinition j = Sample();
            j.RunOnDriveArrival = true;
            Assert.True(j.SwitchUnattendedOff());   // nur Anstecken war an
            Assert.False(j.RunOnDriveArrival);
            Assert.False(j.SwitchUnattendedOff());

            j.RunOnDriveArrival = true;
            j.Schedule = new Schedule(ScheduleKind.DailyAt, At: new TimeOnly(22, 0));
            j.RunOnAppStart = true;
            Assert.True(j.WithdrawPreauth());
            Assert.False(j.RunOnDriveArrival);
            Assert.False(j.RunOnAppStart);
            Assert.Equal(ScheduleKind.Off, j.Schedule.Kind);
            Assert.Equal(new TimeOnly(22, 0), j.Schedule.At);   // bleibt für ein späteres Einschalten
        }

        [Fact]
        public void Backup_Needs_ScheduledWhenDriveArrival()
        {
            var ki = new KiSettings();
            BackupJobDefinition j = Sample();
            JobPreauth n = j.Needs(ki);
            Assert.False(n.Scheduled);
            Assert.Equal(KiData.None, n.Sends);
            Assert.Equal("", n.ProviderId);
            Assert.False(n.AutoChanges);

            j.RunOnDriveArrival = true;
            Assert.True(j.Needs(ki).Scheduled);
            j.RunOnDriveArrival = false;
            j.RunOnAppStart = true;
            Assert.True(j.Needs(ki).Scheduled);
            j.RunOnAppStart = false;
            j.Schedule = new Schedule(ScheduleKind.AtLogon);
            Assert.True(j.Needs(ki).Scheduled);
        }

        [Fact]
        public void Autostart_DriveArrivalJob_CountsAsScheduled()
        {
            var off = new BackupJobDefinition { Name = "Aus" };
            var arrival = new BackupJobDefinition { Name = "Anstecken", RunOnDriveArrival = true };
            Assert.False(AutostartPolicy.ShouldExist(true, [off]));
            Assert.True(AutostartPolicy.ShouldExist(true, [off, arrival]));
            Assert.False(AutostartPolicy.ShouldExist(false, [arrival]));
        }

        [Fact]
        public void RunReason_DriveArrived_Text()
        {
            Assert.Equal("beim Anstecken", RunReason.DriveArrived.Text());
            // neue Werte nur am Ende (Kompatibilität)
            Assert.Equal(RunReason.DriveArrived, Enum.GetValues<RunReason>().Last());
            Assert.Equal(5, (int)RunReason.DriveArrived);
            Assert.Equal(1, (int)TargetStore.Encrypted);
        }
    }
}
