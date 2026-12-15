using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Programmprotokoll (<see cref="AppLog"/>, <see cref="FileLog"/>): Zeilen, Fehler sofort, Weiterreichen der Dateien, Flutgrenze, Trace.</summary>
    [Collection(AppLogCollection.Name)]
    public sealed class AppLogTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "aitri-log-" + Guid.NewGuid().ToString("N"));
        DateTimeOffset _now = new(2026, 12, 15, 6, 0, 0, TimeSpan.FromHours(1));

        FileLog Create(long maxBytes = FileLog.MaxBytes, int keep = FileLog.Keep, int burst = FileLog.Burst)
            => new(_dir, "Test", () => _now, maxBytes, keep, burst, timer: false);

        string Text => File.ReadAllText(Path.Combine(_dir, AppLog.FileName));

        public void Dispose()
        {
            AppLog.Use(null);
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        [Fact]
        public void Write_Flush_LineWithTimeLevelProcess()
        {
            using FileLog log = Create();
            log.Write(LogLevel.Info, "Hallo");
            log.Write(LogLevel.Warning, "Achtung");
            Assert.False(File.Exists(Path.Combine(_dir, AppLog.FileName)));   // noch im Puffer
            log.Flush();
            string[] lines = File.ReadAllLines(Path.Combine(_dir, AppLog.FileName));
            Assert.Equal(2, lines.Length);
            Assert.StartsWith("2026-12-15 06:00:00.000 +01:00 INFO    Test[", lines[0]);
            Assert.EndsWith("] Hallo", lines[0]);
            Assert.Contains(" WARNUNG Test[", lines[1]);
        }

        [Fact]
        public void Error_WrittenAtOnce()
        {
            using FileLog log = Create();
            log.Write(LogLevel.Info, "vorher");
            log.Write(LogLevel.Error, "kaputt");
            Assert.Contains("vorher", Text);
            Assert.Contains(" FEHLER  Test[", Text);
        }

        [Fact]
        public void Multiline_ContinuationIndented()
        {
            using FileLog log = Create();
            log.Write(LogLevel.Error, "eins\nzwei\r\ndrei");
            string[] lines = File.ReadAllLines(Path.Combine(_dir, AppLog.FileName));
            Assert.Equal(3, lines.Length);
            Assert.Equal("\tzwei", lines[1]);
            Assert.Equal("\tdrei", lines[2]);
        }

        [Fact]
        public void Rotate_KeepsAtMostKeepFiles()
        {
            using FileLog log = Create(maxBytes: 1024, keep: 3);
            string chunk = new('x', 300);
            for (int i = 0; i < 40; i++) log.Write(LogLevel.Error, chunk);
            string[] files = Directory.GetFiles(_dir).Select(Path.GetFileName).OrderBy(f => f).ToArray()!;
            Assert.Equal(new[] { "ai.TRI.1.log", "ai.TRI.2.log", "ai.TRI.log" }, files);
            Assert.All(Directory.GetFiles(_dir), f => Assert.True(new FileInfo(f).Length < 1024 + 400));
        }

        [Fact]
        public void Burst_DropsAndReportsCount()
        {
            using FileLog log = Create(burst: 3);
            for (int i = 0; i < 5; i++) log.Write(LogLevel.Info, "Zeile " + i);
            _now = _now.AddSeconds(61);
            log.Write(LogLevel.Info, "danach");
            log.Flush();
            string t = Text;
            Assert.Contains("Zeile 2", t);
            Assert.DoesNotContain("Zeile 3", t);
            Assert.Contains("2 Zeilen in der Minute davor nicht protokolliert", t);
            Assert.Contains("danach", t);
        }

        [Fact]
        public void Dispose_FlushesAndIgnoresLaterWrites()
        {
            FileLog log = Create();
            log.Write(LogLevel.Info, "zuletzt");
            log.Dispose();
            log.Write(LogLevel.Error, "zu spät");
            Assert.Contains("zuletzt", Text);
            Assert.DoesNotContain("zu spät", Text);
        }

        [Fact]
        public void AppLog_WithoutLog_DoesNothing()
        {
            AppLog.Use(null);
            Assert.Null(AppLog.Folder);
            Assert.Null(AppLog.FilePath);
            AppLog.Info("x");
            AppLog.Error("y", new InvalidOperationException());
            AppLog.Flush();
        }

        [Fact]
        public void Listener_WarningsAndErrors_NotInformation()
        {
            using FileLog log = Create();
            AppLog.Use(log);
            var listener = new AppLogListener();
            listener.TraceEvent(null, "t", TraceEventType.Error, 0, "Fehler-a1b2");
            listener.TraceEvent(null, "t", TraceEventType.Warning, 0, "Warnung {0}", "c3d4");
            listener.TraceEvent(null, "t", TraceEventType.Information, 0, "Info-e5f6");
            listener.WriteLine("Zeile-g7h8");
            log.Flush();
            string t = Text;
            Assert.Contains("FEHLER  Test[", t);
            Assert.Contains("Fehler-a1b2", t);
            Assert.Contains("Warnung c3d4", t);
            Assert.Contains("Zeile-g7h8", t);
            Assert.DoesNotContain("Info-e5f6", t);
            Assert.Equal(Path.Combine(_dir, AppLog.FileName), AppLog.FilePath);
        }

        [Fact]
        public void MutexName_SameFile_SameName()
        {
            string a = FileLog.MutexName(Path.Combine(_dir, "ai.TRI.log"));
            string b = FileLog.MutexName(Path.Combine(_dir.ToUpperInvariant(), "AI.TRI.LOG"));
            Assert.Equal(a, b);
            Assert.StartsWith(@"Local\aitri-log-", a);
        }
    }

    /// <summary>Tests, die das gemeinsame <see cref="AppLog"/> setzen, laufen nicht parallel zueinander.</summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class AppLogCollection
    {
        public const string Name = "AppLog";
    }
}
