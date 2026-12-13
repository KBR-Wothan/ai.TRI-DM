using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    [Collection("BackupPaths")]
    public class RcloneTests : IDisposable
    {
        readonly TestDir dir = new TestDir();
        readonly string exe = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");

        public void Dispose() { dir.Dispose(); }

        Rclone Make() { return new Rclone(exe, Path.Combine(dir.Path, "rclone.conf")); }

        [Fact]
        public void Copy_TwoFiles_ReportsTransfers()
        {
            dir.Make(@"src\a.txt", "eins");
            dir.Make(@"src\sub\b.txt", "zwei");
            string dst = Path.Combine(dir.Path, "dst");
            var r = Make().Run(new List<string> { "copy", Path.Combine(dir.Path, "src"), dst }, new Progress());
            Assert.Equal(0, r.ExitCode);
            Assert.Equal(2, r.Transfers);
            Assert.True(File.Exists(Path.Combine(dst, "a.txt")));
            Assert.True(File.Exists(Path.Combine(dst, "sub", "b.txt")));
        }

        [Fact]
        public void Error_IsCollected()
        {
            var r = Make().Run(new List<string> { "copy", Path.Combine(dir.Path, "gibt-es-nicht"), Path.Combine(dir.Path, "dst") }, new Progress());
            Assert.NotEqual(0, r.ExitCode);
            Assert.NotEmpty(r.Errors);
        }

        [Fact]
        public void NonZeroExit_AlwaysHasErrors()
        {
            var r = Make().Run(new List<string> { "lsd", "nosuchremote:x" }, new Progress());
            Assert.NotEqual(0, r.ExitCode);
            Assert.NotEmpty(r.Errors);
        }

        [Fact]
        public void Cancel_KillsProcess()
        {
            string big = Path.Combine(dir.Path, "src", "big.bin");
            Directory.CreateDirectory(Path.GetDirectoryName(big));
            File.WriteAllBytes(big, new byte[2 * 1024 * 1024]);
            var p = new Progress();
            var t = new Thread(() => { Thread.Sleep(1000); p.Cancel = true; });
            t.Start();
            var sw = Stopwatch.StartNew();
            var r = Make().Run(new List<string> { "copy", Path.Combine(dir.Path, "src"), Path.Combine(dir.Path, "dst"), "--bwlimit", "1k" }, p);
            t.Join();
            Assert.Equal(-1, r.ExitCode);
            Assert.True(sw.Elapsed.TotalSeconds < 6, "Abbruch dauerte " + sw.Elapsed);
        }
    }
}
