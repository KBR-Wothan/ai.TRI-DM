using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ToxArchiv
{
    public enum BackupFormat { Files, Restic }
    public enum BackupDirection { OneWay }

    /// <summary>Ein Sicherungsziel (lokaler Pfad oder UNC).</summary>
    public class BackupTarget
    {
        public string Id = Guid.NewGuid().ToString("N").Substring(0, 8);
        public string Name = "";
        public string Path = "";
    }

    /// <summary>Ein Sicherungsauftrag: Quellen, Ziele und Optionen.</summary>
    public class BackupJob
    {
        public string Id = Guid.NewGuid().ToString("N").Substring(0, 8);
        public string Name = "";
        public List<string> Sources = new List<string>();
        public List<BackupTarget> Targets = new List<BackupTarget>();
        public BackupFormat Format = BackupFormat.Files;
        public BackupDirection Direction = BackupDirection.OneWay;
        public List<string> Excludes = new List<string>();
        public bool ExcludeJunk = true;
        public bool DownloadOnline = false;
        public bool Hash = true;
        public bool Active = true;
    }

    /// <summary>Ablageorte der Sicherung (Datenordner, rclone, Stand je Ziel).</summary>
    public static class BackupPaths
    {
        public static string DataDirOverride;
        public static string RcloneOverride;

        public static string DataDir
        {
            get
            {
                string d = DataDirOverride;
                if (string.IsNullOrEmpty(d))
                    d = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CSS ArchiveManager");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        public static string Rclone
        {
            get
            {
                if (!string.IsNullOrEmpty(RcloneOverride)) return RcloneOverride;
                return System.IO.Path.Combine(System.Windows.Forms.Application.StartupPath, "tools", "rclone.exe");
            }
        }

        public static string TargetState(string jobId, string targetId)
        {
            string d = System.IO.Path.Combine(DataDir, "stand", jobId, targetId);
            Directory.CreateDirectory(d);
            return d;
        }
    }

    /// <summary>Lädt und speichert die Aufträge in &lt;DataDir&gt;\jobs.json.</summary>
    public static class JobStore
    {
        static readonly JsonSerializerOptions Opt = new JsonSerializerOptions
        {
            IncludeFields = true,
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        static string FilePath { get { return System.IO.Path.Combine(BackupPaths.DataDir, "jobs.json"); } }

        public static List<BackupJob> Load()
        {
            string f = FilePath;
            if (!File.Exists(f)) return new List<BackupJob>();
            var jobs = JsonSerializer.Deserialize<List<BackupJob>>(File.ReadAllText(f, Encoding.UTF8), Opt);
            return jobs ?? new List<BackupJob>();
        }

        public static void Save(List<BackupJob> jobs)
        {
            string f = FilePath, tmp = f + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(jobs, Opt), new UTF8Encoding(false));
            if (File.Exists(f)) File.Replace(tmp, f, null);
            else File.Move(tmp, f);
        }

        public static BackupJob Find(string nameOrId)
        {
            foreach (var j in Load())
                if (string.Equals(j.Id, nameOrId, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(j.Name, nameOrId, StringComparison.OrdinalIgnoreCase)) return j;
            return null;
        }
    }
}
