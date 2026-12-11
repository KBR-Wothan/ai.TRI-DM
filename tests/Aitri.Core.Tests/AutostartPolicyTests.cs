using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Autostart des Infobereichs (Konzept 5.1, Hauptkonzept 2 „Ausnahme“): ein Eintrag je Einstellungsort, nur wenn der Nutzer ihn will und ein
    /// Job einen Zeitplan hat; sonst wird er entfernt. Nie die echte Registry – die Plattform ist ein Ersatz im Speicher. In der Sprach-Sammlung,
    /// weil Hinweise wörtlich verglichen werden.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public sealed class AutostartPolicyTests : IDisposable
    {
        // Sprache selbst setzen und wiederherstellen – nie, was eine andere Klasse der Sammlung hinterließ oder das System vorgibt
        public AutostartPolicyTests() => L.Init("de");

        public void Dispose() => L.Init("de");

        static InboxJob Job(string name, ScheduleKind kind) => new() { Name = name, Schedule = new Schedule(kind) };

        [Fact]
        public void Autostart_OnlyWithScheduledJob_RemovedOtherwise()
        {
            string settings = Path.Combine(Path.GetTempPath(), "aitri-autostart", "Einstellungen");
            string exe = Path.Combine(Path.GetTempPath(), "aitri-autostart", "ai.TRI.exe");

            // Name: „ai.TRI (<8 Hex-Ziffern aus SHA-256 des Einstellungsortes>)“ – derselbe Ort ergibt denselben Namen
            string name = AutostartPolicy.EntryName(settings);
            string place = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings)).ToUpperInvariant();
            string hex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(place)), 0, 4).ToLowerInvariant();
            Assert.Equal("ai.TRI (" + hex + ")", name);
            Assert.Matches(@"^ai\.TRI \([0-9a-f]{8}\)$", name);
            Assert.Equal(name, AutostartPolicy.EntryName(settings + Path.DirectorySeparatorChar));
            Assert.Equal(name, AutostartPolicy.EntryName(settings.ToUpperInvariant()));
            Assert.NotEqual(name, AutostartPolicy.EntryName(settings + "2"));

            // Wert: "<exe>" --tray --autostart
            Assert.Equal("\"" + exe + "\" --tray --autostart", AutostartPolicy.CommandLine(exe));

            // nur, wenn der Nutzer es will und mindestens ein Job einen Zeitplan hat (auch „beim Anmelden“)
            InboxJob off = Job("Aus", ScheduleKind.Off), every = Job("Stündlich", ScheduleKind.EveryMinutes),
                daily = Job("Täglich", ScheduleKind.DailyAt), logon = Job("Anmeldung", ScheduleKind.AtLogon);
            Assert.False(AutostartPolicy.ShouldExist(true, []));
            Assert.False(AutostartPolicy.ShouldExist(true, [off]));
            Assert.True(AutostartPolicy.ShouldExist(true, [off, every]));
            Assert.True(AutostartPolicy.ShouldExist(true, [daily]));
            Assert.True(AutostartPolicy.ShouldExist(true, [logon]));
            Assert.False(AutostartPolicy.ShouldExist(false, [every, daily, logon]));

            var sys = new MemorySystemIntegration();
            AutostartPolicy.Apply(sys, settings, exe, AutostartPolicy.ShouldExist(true, [off, every]));
            Assert.True(sys.GetAutostart(name));
            Assert.Equal("\"" + exe + "\" --tray --autostart", sys.ValueOf(name));

            // die exe liegt jetzt woanders (Programmordner verschoben): der Eintrag zeigt auf die neue
            string moved = Path.Combine(Path.GetTempPath(), "aitri-autostart-neu", "ai.TRI.exe");
            AutostartPolicy.Apply(sys, settings, moved, true);
            Assert.Equal("\"" + moved + "\" --tray --autostart", sys.ValueOf(name));

            // kein Job mehr mit Zeitplan (oder ausgeschaltet): der Eintrag wird entfernt
            AutostartPolicy.Apply(sys, settings, moved, AutostartPolicy.ShouldExist(true, [off]));
            Assert.False(sys.GetAutostart(name));
            Assert.Null(sys.ValueOf(name));

            // fehlt er schon, wird nichts geschrieben (auch kein Entfernen)
            int writes = sys.Writes;
            AutostartPolicy.Apply(sys, settings, moved, false);
            Assert.Equal(writes, sys.Writes);

            // ein anderer Einstellungsort hat seinen eigenen Eintrag – der bleibt unberührt
            string other = settings + "2";
            AutostartPolicy.Apply(sys, other, exe, true);
            AutostartPolicy.Apply(sys, settings, exe, false);
            Assert.True(sys.GetAutostart(AutostartPolicy.EntryName(other)));
        }

        /// <summary>
        /// Liegt die exe auf einem Netzlaufwerk oder Wechseldatenträger, sagt der Schalter das beim Einschalten und empfiehlt einen lokalen
        /// Programmordner (das Laufwerk ist bei der Anmeldung evtl. noch nicht verbunden).
        /// </summary>
        [Fact]
        public void Autostart_ExeOnNetwork_ShowsHint()
        {
            L.Init("de");
            var fs = new FakeFileSystem
            {
                DriveList =
                [
                    new DriveEntry(@"C:\", "System", DriveKind.Fixed, 1, 2),
                    new DriveEntry(@"E:\", "Stick", DriveKind.Removable, 1, 2),
                    new DriveEntry(@"Z:\", "NAS", DriveKind.Network, 1, 2),
                ],
                NetworkTest = p => p.StartsWith(@"\\", StringComparison.Ordinal),
            };

            string? unc = AutostartPolicy.LocationHint(fs, @"\\nas\programme\ai.TRI\ai.TRI.exe");
            Assert.NotNull(unc);
            Assert.Contains("Netzlaufwerk", unc);
            Assert.Contains("lokalen Programmordner", unc);

            string? mapped = AutostartPolicy.LocationHint(fs, @"Z:\Programme\ai.TRI\ai.TRI.exe");
            Assert.Equal(unc, mapped);

            string? stick = AutostartPolicy.LocationHint(fs, @"e:\ai.TRI\ai.TRI.exe");
            Assert.NotNull(stick);
            Assert.Contains("Wechseldatenträger", stick);
            Assert.Contains("lokalen Programmordner", stick);

            Assert.Null(AutostartPolicy.LocationHint(fs, @"C:\Programme\ai.TRI\ai.TRI.exe"));
            Assert.Null(AutostartPolicy.LocationHint(fs, @"D:\unbekannt\ai.TRI.exe"));   // Laufwerk nicht in der Liste: kein Hinweis

            L.Init("en");
            Assert.Contains("network drive", AutostartPolicy.LocationHint(fs, @"\\nas\programme\ai.TRI\ai.TRI.exe"));
        }
    }
}
