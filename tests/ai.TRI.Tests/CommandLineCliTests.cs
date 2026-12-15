using System;
using System.Collections.Generic;
using System.IO;
using Aitri.Testing;
using Xunit;

namespace Aitri.Tests
{
    /// <summary><c>ai.TRI.exe --cli job …</c> (Kommandozeile des ArchiveManagers, Plan U4): Aufruf zerlegen, Job finden, Fehlfälle.</summary>
    [Collection(CommandLineCollection.Name)]
    public sealed class CommandLineCliTests : IDisposable
    {
        readonly TestEnv _env = new();

        public CommandLineCliTests() => L.Init("de");

        public void Dispose()
        {
            L.Init(L.Detect());
            _env.Dispose();
        }

        [Fact]
        public void TryParse_JobWithOptions()
        {
            Assert.True(CommandLineCli.TryParse(["--cli", "job", "NAS", "ziel=Platte", "full=1", "dryrun=1"], out string name, out Dictionary<string, string> o));
            Assert.Equal("NAS", name);
            Assert.Equal(("Platte", "1", "1"), (o["ziel"], o["FULL"], o["dryrun"]));
        }

        [Theory]
        [InlineData("--cli")]
        [InlineData("--cli job")]
        [InlineData("--cli lauf NAS")]
        [InlineData("--cli job NAS ohnewert")]
        public void TryParse_Wrong(string line) =>
            Assert.False(CommandLineCli.TryParse(line.Split(' '), out _, out _));

        [Fact]
        public void Find_ByNameOrId()
        {
            var store = new JobStore(new SettingsPlace(_env.SettingsDir, true, true, null));
            var j = new MirrorJob { Name = "NAS", Sources = [new MirrorSource { Path = _env.Folder("Q"), Name = "Q" }], Targets = [new MirrorTarget { Name = "Z", Path = _env.Folder("Z") }] };
            store.Save(j, null);
            Assert.Equal(j.Id, CommandLineCli.Find(store, "nas")!.Id);
            Assert.Equal(j.Id, CommandLineCli.Find(store, j.Id.ToString("N"))!.Id);
            Assert.Equal(j.Id, CommandLineCli.Find(store, j.Id.ToString("D"))!.Id);
            Assert.Null(CommandLineCli.Find(store, "Gibt es nicht"));
        }

        [Fact]
        public void Run_NotWindows_Fails()
        {
            if (OperatingSystem.IsWindows()) return;
            var store = new JobStore(new SettingsPlace(_env.SettingsDir, true, true, null));
            var err = new StringWriter();
            Assert.Equal(13, CommandLineCli.Run("NAS", [], store, new StringWriter(), err));
            Assert.Contains("nur unter Windows", err.ToString());
        }

        [Fact]
        public void Run_InboxJob_PointsToJobSwitch()
        {
            if (!OperatingSystem.IsWindows()) return;
            var store = new JobStore(new SettingsPlace(_env.SettingsDir, true, true, null));
            store.Save(new InboxJob { Name = "Belege", InputDir = _env.Folder("E"), ArchiveRoot = _env.Folder("A") }, null);
            var err = new StringWriter();
            Assert.Equal(3, CommandLineCli.Run("Belege", [], store, new StringWriter(), err));
            Assert.Contains("--job", err.ToString());
        }

        [Fact]
        public void Run_UnknownTarget_3()
        {
            if (!OperatingSystem.IsWindows()) return;
            var store = new JobStore(new SettingsPlace(_env.SettingsDir, true, true, null));
            store.Save(new MirrorJob { Name = "NAS", Sources = [new MirrorSource { Path = _env.Folder("Q"), Name = "Q" }], Targets = [new MirrorTarget { Name = "Z", Path = _env.Folder("Z") }] }, null);
            var err = new StringWriter();
            Assert.Equal(3, CommandLineCli.Run("NAS", new() { ["ziel"] = "fehlt" }, store, new StringWriter(), err));
            Assert.Contains("Ziel nicht gefunden: fehlt", err.ToString());
        }
    }
}
