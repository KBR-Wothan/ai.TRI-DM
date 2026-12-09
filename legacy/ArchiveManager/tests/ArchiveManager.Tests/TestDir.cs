using System;
using System.Diagnostics;
using System.IO;

namespace ToxArchiv.Tests
{
    /// <summary>Findet den Wurzelordner des Repos (dort liegt "CSS ArchiveManager.csproj").</summary>
    public static class TestEnv
    {
        public static readonly string RepoRoot = FindRoot();

        static string FindRoot()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "CSS ArchiveManager.csproj"))) d = d.Parent;
            if (d == null) throw new InvalidOperationException("Repo-Wurzel nicht gefunden");
            return d.FullName;
        }
    }

    /// <summary>Temporärer Ordner unter %TEMP%\cssam-tests\&lt;Guid&gt;, wird beim Dispose gelöscht.</summary>
    public sealed class TestDir : IDisposable
    {
        public string Path { get; }

        public TestDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cssam-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        /// <summary>Legt unterhalb des Ordners eine Datei an und gibt den vollen Pfad zurück.</summary>
        public string Make(string rel, string content, DateTime? mtime = null)
        {
            string full = System.IO.Path.Combine(Path, rel);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full));
            File.WriteAllText(full, content);
            if (mtime.HasValue) File.SetLastWriteTime(full, mtime.Value);
            return full;
        }

        public void Dispose()
        {
            // mit \\?\ auch Namen mit Leerzeichen oder Punkt am Ende
            try { Directory.Delete(@"\\?\" + Path, true); } catch { }
        }

        public static (int ExitCode, string StdOut, string StdErr) RunProcess(string exe, string args)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi);
            var err = p.StandardError.ReadToEndAsync();
            string o = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return (p.ExitCode, o, err.Result);
        }
    }
}
