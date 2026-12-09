using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Xunit;

namespace Aitri.Platform.Windows.Tests
{
    public class ShellTests
    {
        readonly WinShell shell = new();

        [Fact]
        public void Recycle_FileIsGoneFromFolder()
        {
            using var t = new TempDir();
            // Landet im echten Papierkorb des Benutzers; der Name macht die Testdatei dort erkennbar.
            string f = t.P("aitri-test-" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(f, "x");
            shell.Recycle(new[] { f });
            Assert.False(File.Exists(f));
        }

        [Fact]
        public void Recycle_MissingFile_ThrowsNotFound()
        {
            using var t = new TempDir();
            var ex = Assert.Throws<FsException>(() => shell.Recycle(new[] { t.P("aitri-test-" + Guid.NewGuid().ToString("N") + ".txt") }));
            Assert.Equal(FsError.NotFound, ex.Error);
        }

        [Fact]
        public void Recycle_NotRecyclable_ThrowsInsteadOfDeleting()
        {
            string longPath = Path.Combine(Path.GetTempPath(), new string('a', 300));
            Assert.Throws<FsException>(() => shell.Recycle(new[] { longPath }));
        }

        [Fact]
        public void CanRecycle_LocalFile_True()
        {
            using var t = new TempDir();
            Assert.True(shell.CanRecycle(t.P("a.txt")));
        }

        [Fact]
        public void CanRecycle_LongPath_False()
        {
            Assert.False(shell.CanRecycle(Path.Combine(Path.GetTempPath(), new string('a', 300))));
        }

        [Fact]
        public void CanRecycle_UncPath_False()
        {
            Assert.False(shell.CanRecycle(@"\\server\share\a.txt"));
        }

        [Fact]
        public void WhoLocks_FileOpenedByTest_ContainsCurrentProcessName()
        {
            using var t = new TempDir();
            string f = t.P("locked.txt");
            using var fs = new FileStream(f, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            string me = Process.GetCurrentProcess().ProcessName;
            var names = shell.WhoLocks(f);
            Assert.Contains(names, n => n.Contains(me, StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void WhoLocks_FreeFile_Empty()
        {
            using var t = new TempDir();
            string f = t.P("free.txt");
            File.WriteAllText(f, "x");
            Assert.Empty(shell.WhoLocks(f));
        }

        [Fact]
        public void IconPng_TxtExtension_IsPng()
        {
            using var t = new TempDir();
            string f = t.P("a.txt");
            File.WriteAllText(f, "x");
            byte[]? png = shell.IconPng(f, false, 32);
            Assert.NotNull(png);
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png!.Take(4).ToArray());
        }

        [Fact]
        public void IconPng_Directory_IsPng_AndSecondCallIsCached()
        {
            using var t = new TempDir();
            byte[]? a = shell.IconPng(t.Path, true, 16);
            Assert.NotNull(a);
            Assert.Same(a, shell.IconPng(t.Path, true, 16));
        }

        [Fact]
        public void IconPng_MissingPath_Null()
        {
            using var t = new TempDir();
            Assert.Null(shell.IconPng(t.P("nope.txt"), false, 32));
        }

        [Fact]
        public void PngEncoder_ProducesValidHeaderAndEnd()
        {
            byte[] png = PngEncoder.Encode(2, 1, new byte[] { 255, 0, 0, 255, 0, 255, 0, 128 });
            Assert.Equal(new byte[] { 0, 0, 0, 2, 0, 0, 0, 1, 8, 6 }, png.Skip(16).Take(10).ToArray());   // IHDR: Breite 2, Höhe 1, 8 Bit, RGBA
            Assert.Equal(new byte[] { 0xAE, 0x42, 0x60, 0x82 }, png.TakeLast(4).ToArray());              // CRC von IEND
        }

        [Fact]
        public void Watch_CreateFile_RaisesCreatedWithin1s()
        {
            using var t = new TempDir();
            using var w = shell.Watch(t.Path);
            using var got = new ManualResetEventSlim();
            var seen = new List<DirChange>();
            w.Changed += list => { lock (seen) seen.AddRange(list); if (list.Any(c => c.Kind == DirChangeKind.Created && c.Name == "neu.txt")) got.Set(); };
            File.WriteAllText(t.P("neu.txt"), "x");
            Assert.True(got.Wait(1000, TestContext.Current.CancellationToken), "kein Created-Ereignis");
        }

        [Fact]
        public void Watch_Rename_ReportsOldName()
        {
            using var t = new TempDir();
            File.WriteAllText(t.P("alt.txt"), "x");
            using var w = shell.Watch(t.Path);
            using var got = new ManualResetEventSlim();
            DirChange? rename = null;
            w.Changed += list => { var r = list.FirstOrDefault(c => c.Kind == DirChangeKind.Renamed); if (r != null) { rename = r; got.Set(); } };
            File.Move(t.P("alt.txt"), t.P("neu.txt"));
            Assert.True(got.Wait(1000, TestContext.Current.CancellationToken));
            Assert.Equal("neu.txt", rename!.Name);
            Assert.Equal("alt.txt", rename.OldName);
        }

        [Fact]
        public void Watch_ManyChanges_AreBatched()
        {
            using var t = new TempDir();
            using var w = shell.Watch(t.Path);
            int calls = 0, created = 0;
            w.Changed += list => { Interlocked.Increment(ref calls); Interlocked.Add(ref created, list.Count(c => c.Kind == DirChangeKind.Created)); };
            for (int i = 0; i < 100; i++) File.WriteAllText(t.P("f" + i + ".txt"), "x");
            Thread.Sleep(1000);   // alles ausliefern lassen
            Assert.InRange(calls, 1, 10);
            Assert.Equal(100, created);
        }

        [Fact]
        public void Watch_AfterDispose_RaisesNothing()
        {
            using var t = new TempDir();
            var w = shell.Watch(t.Path);
            int calls = 0;
            w.Changed += _ => Interlocked.Increment(ref calls);
            w.Dispose();
            File.WriteAllText(t.P("x.txt"), "x");
            Thread.Sleep(500);
            Assert.Equal(0, calls);
        }

        [Fact]
        public void Watch_MissingFolder_ThrowsNotFound()
        {
            using var t = new TempDir();
            var ex = Assert.Throws<FsException>(() => shell.Watch(t.P("gibt-es-nicht")));
            Assert.Equal(FsError.NotFound, ex.Error);
        }

        [Fact]
        public void BuildTerminalStart_WithWindowsTerminal_UsesWtAndCmdK()
        {
            var psi = WinShell.BuildTerminalStart("dir /b & echo \"x\"; pause", @"C:\Work Dir", @"C:\wt.exe");
            Assert.Equal(@"C:\wt.exe", psi.FileName);
            Assert.Equal("-d \"C:\\Work Dir\" cmd /k \"dir /b & echo \\\"x\\\"\\; pause\"", psi.Arguments);
        }

        [Fact]
        public void BuildTerminalStart_WithoutWindowsTerminal_UsesCmdK()
        {
            var psi = WinShell.BuildTerminalStart("dir \"a b\"", @"C:\Work", null);
            Assert.Equal("cmd.exe", psi.FileName);
            Assert.Equal("/k \"dir \"a b\"\"", psi.Arguments);
            Assert.Equal(@"C:\Work", psi.WorkingDirectory);
        }

        [Fact]
        public void BuildTerminalStart_NoCommand_OnlyOpensPrompt()
        {
            Assert.Equal("/k", WinShell.BuildTerminalStart(null, @"C:\Work", null).Arguments);
            Assert.Equal("-d \"C:\\Work\"", WinShell.BuildTerminalStart(" ", @"C:\Work", @"C:\wt.exe").Arguments);
        }
    }
}
