using System.IO;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    public class ToolsTests
    {
        [Fact]
        public void Rclone_IsProvided_AndRuns()
        {
            string exe = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
            Assert.True(File.Exists(exe));
            var r = TestDir.RunProcess(exe, "version");
            Assert.Equal(0, r.ExitCode);
            Assert.StartsWith("rclone v", r.StdOut);
        }
    }
}
