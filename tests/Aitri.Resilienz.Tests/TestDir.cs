using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;

namespace Aitri.Resilienz.Tests
{
    /// <summary>
    /// Sicherheitsnetz: Bevor irgendein Test läuft, zeigt BackupPaths.DataDirOverride auf einen eigenen Temp-Ordner – kein
    /// Test berührt je den echten Datenordner (%APPDATA%\CSS ArchiveManager), auch nicht einer, der vergisst, einen eigenen
    /// zu setzen. Tests mit eigenem Ordner setzen danach Default zurück (nie null). Der Ordner wird am Ende entfernt.
    /// </summary>
    public static class TestData
    {
        public static readonly string Default = Path.Combine(Path.GetTempPath(), "cssam-tests", "standard-" + Guid.NewGuid().ToString("N"));

#pragma warning disable CA2255   // Modulinitialisierer im Testprojekt gewollt
        [ModuleInitializer]
        internal static void Init()
        {
            BackupPaths.DataDirOverride = Default;
            AppDomain.CurrentDomain.ProcessExit += delegate
            {
                try { if (Directory.Exists(Default)) Directory.Delete(@"\\?\" + Default, true); } catch { }
            };
        }
#pragma warning restore CA2255
    }

    /// <summary>
    /// rclone-Remotes für Tests im Datenordner der Tests (BackupPaths.DataDirOverride und RcloneOverride müssen gesetzt
    /// sein; solche Tests gehören zur Collection "BackupPaths"). Namen mit mehreren Buchstaben: rclone hält unter
    /// Windows einen einbuchstabigen Namen ("t:") für einen Laufwerksbuchstaben.
    /// </summary>
    public static class TestRemote
    {
        public const string Name = "test";

        /// <summary>Kodierung, die rclone 1.76.0 für OneDrive verwendet (rclone help backend onedrive).</summary>
        public const string OneDriveEncoding = "Slash,LtGt,DoubleQuote,Colon,Question,Asterisk,Pipe,BackSlash,Del,Ctl,LeftSpace,LeftTilde,RightSpace,RightPeriod,InvalidUtf8,Dot";

        /// <summary>Legt das alias-Remote "test" auf dir an und liefert ein Ziel darauf mit Pfad path. Art Dropbox:
        /// Cloud-Adressform "test:pfad/…", Rclone.For → ForUser (Konfiguration im Datenordner der Tests).</summary>
        public static BackupTarget Create(string dir, string path)
        {
            Add(Name, dir);
            return new BackupTarget { Name = "Remote", Kind = TargetKind.Dropbox, Remote = Name, Path = path };
        }

        /// <summary>Legt ein alias-Remote auf remote an (Ordner oder rclone-Adresse, z. B. ":local,encoding=…:C:\…").</summary>
        public static void Add(string name, string remote)
        {
            var step = RcloneConfig.Begin(name, "alias", new Dictionary<string, string> { { "remote", remote } }, new Progress());
            if (step.Failed || !step.Done) throw new InvalidOperationException("alias-Remote nicht angelegt: " + step.Error);
        }
    }

    /// <summary>Findet den Wurzelordner des Repos bzw. der Testkopie von tools\test.ps1 (dort liegt "Directory.Build.props").</summary>
    public static class TestEnv
    {
        public static readonly string RepoRoot = FindRoot();

        static string FindRoot()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Directory.Build.props"))) d = d.Parent;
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
