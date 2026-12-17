using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;

namespace Aitri.Resilienz
{
    public enum BackupDirection { OneWay }
    public enum TargetKind { Local, Network, Dropbox, OneDrive, GoogleDrive }
    /// <summary>Ablageart am Ziel: Zeitreise, Spiegel oder verschlüsselt (restic-Repository, <see cref="ResticRunner"/>). Neue Werte nur am
    /// Ende.</summary>
    public enum StoreMode { TimeTravel, Mirror, Encrypted }

    /// <summary>Eine Quelle mit festem Namen (Unterordner am Ziel); der Name ändert sich nie von selbst.</summary>
    public class BackupSource
    {
        public string Path = "";
        public string Name = "";
    }

    /// <summary>Ein Sicherungsziel: lokaler Pfad, Netzpfad oder Cloud-Ordner.</summary>
    public class BackupTarget
    {
        public string Id = Guid.NewGuid().ToString("N").Substring(0, 8);
        public string Name = "";
        /// <summary>Absoluter lokaler/UNC-Pfad; bei Cloud der Ordner beim Anbieter mit "/", ohne führendes "/".</summary>
        public string Path = "";
        public TargetKind Kind = TargetKind.Local;
        /// <summary>Name des rclone-Remotes (nur Cloud).</summary>
        public string Remote = "";
        public StoreMode Mode = StoreMode.TimeTravel;

        [JsonIgnore]
        public bool IsCloud { get { return Kind == TargetKind.Dropbox || Kind == TargetKind.OneDrive || Kind == TargetKind.GoogleDrive; } }
    }

    /// <summary>Ein Sicherungsauftrag: Quellen, Ziele und Optionen.</summary>
    public class BackupJob
    {
        public string Id = Guid.NewGuid().ToString("N").Substring(0, 8);
        public string Name = "";
        public List<BackupSource> Sources = new List<BackupSource>();
        public List<BackupTarget> Targets = new List<BackupTarget>();
        public BackupDirection Direction = BackupDirection.OneWay;
        public List<string> Excludes = new List<string>();
        public bool ExcludeJunk = true;
        public bool DownloadOnline = false;
        public bool Hash = true;
        public bool Active = true;

        /// <summary>Fügt eine Quelle hinzu; der Name folgt dem Ordnernamen, vorhandene Namen bleiben unverändert.</summary>
        public BackupSource AddSource(string path)
        {
            var taken = new List<string>();
            foreach (var s in Sources) taken.Add(s.Name);
            var src = new BackupSource { Path = path, Name = SourceScan.SourceName(path, taken) };
            Sources.Add(src);
            return src;
        }

        /// <summary>Tiefe Kopie mit denselben Ids und Namen (Quellnamen bleiben stabil): Das Auftragsfenster arbeitet auf der
        /// Kopie, damit ein wartender Lauf, der das lebende Objekt hält, nichts Halbfertiges sieht.</summary>
        public BackupJob Clone()
        {
            var c = new BackupJob
            {
                Id = Id, Name = Name, Direction = Direction, Excludes = new List<string>(Excludes),
                ExcludeJunk = ExcludeJunk, DownloadOnline = DownloadOnline, Hash = Hash, Active = Active,
            };
            foreach (var s in Sources) c.Sources.Add(new BackupSource { Path = s.Path, Name = s.Name });
            foreach (var t in Targets)
                c.Targets.Add(new BackupTarget { Id = t.Id, Name = t.Name, Path = t.Path, Kind = t.Kind, Remote = t.Remote, Mode = t.Mode });
            return c;
        }
    }

    /// <summary>Ablageorte der Sicherung (Datenordner, rclone, Stand je Ziel).</summary>
    public static class BackupPaths
    {
        public static string DataDirOverride;
        public static string RcloneOverride;
        public static string ResticOverride;
        public static string ResticCacheOverride;

        public static string DataDir
        {
            get
            {
                string d = DataDirOverride;
                if (string.IsNullOrEmpty(d))
                    d = ResilienzPaths.Backup;
                Directory.CreateDirectory(d);
                return d;
            }
        }

        public static string Rclone
        {
            get
            {
                if (!string.IsNullOrEmpty(RcloneOverride)) return RcloneOverride;
                // Ordner der exe (auch bei der veröffentlichten Einzeldatei), ohne Bezug zur Oberfläche
                return System.IO.Path.Combine(AppContext.BaseDirectory, "tools", "rclone.exe");
            }
        }

        /// <summary>restic (verschlüsselte Ziele): &lt;Programmordner&gt;\tools\restic.exe, sonst <see cref="ResticOverride"/>.</summary>
        public static string Restic
        {
            get
            {
                if (!string.IsNullOrEmpty(ResticOverride)) return ResticOverride;
                return System.IO.Path.Combine(AppContext.BaseDirectory, @"tools", @"restic.exe");
            }
        }

        /// <summary>Zwischenspeicher von restic (--cache-dir): %LOCALAPPDATA%\ai.TRI\restic-cache – lokal, nicht im wandernden
        /// Profil; sonst <see cref="ResticCacheOverride"/>.</summary>
        public static string ResticCache
        {
            get
            {
                if (!string.IsNullOrEmpty(ResticCacheOverride)) return ResticCacheOverride;
                return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    SettingsLocation.AppFolder, @"restic-cache");
            }
        }

        /// <summary>Lokaler Zustandsordner je Auftrag und Ziel, ohne ihn anzulegen (zum Lesen).</summary>
        public static string TargetStatePath(string jobId, string targetId)
        {
            return System.IO.Path.Combine(DataDir, "stand", jobId, targetId);
        }

        /// <summary>Lokaler Zustandsordner je Auftrag und Ziel; wird angelegt.</summary>
        public static string TargetState(string jobId, string targetId)
        {
            string d = TargetStatePath(jobId, targetId);
            Directory.CreateDirectory(d);
            return d;
        }
    }

    /// <summary>
    /// Die Aufträge des Sicherungskerns, gegen deren Ziele ein Lauf prüft (keine Ziele ineinander). Seit Stand 8 ohne eigene Datei: die Jobs mit
    /// Zielen von ai.TRI kommen über <see cref="OtherJobs"/> (TargetJobRunner.Register); Aufträge des ArchiveManagers werden nicht mehr
    /// gelesen (U13).
    /// </summary>
    public static class BackupJobStore
    {
        /// <summary>Die Aufträge, die ein Lauf beim Prüfen der Ziele mit ansieht (ai.TRI: die Jobs mit Zielen, TargetJobRunner.Register);
        /// null = keine. Nur gelesen, nie gespeichert.</summary>
        public static Func<IEnumerable<BackupJob>> OtherJobs;

        /// <summary>Alle Aufträge, deren Ziele ein Lauf auf Überschneidungen prüft (<see cref="OtherJobs"/>); eine Ausnahme dort kommt durch.</summary>
        public static List<BackupJob> LoadForConflicts()
        {
            var all = new List<BackupJob>();
            var more = OtherJobs;
            if (more != null)
                foreach (var j in more() ?? Array.Empty<BackupJob>())
                    if (j != null) all.Add(j);
            return all;
        }

        /// <summary>Hebt einen Auftrag auf den heutigen Stand: fehlende Quellnamen (in Listenreihenfolge) und Netzziele (UNC oder
        /// Netzlaufwerk). Pfade und Ids bleiben unverändert.</summary>
        public static void Normalize(BackupJob job)
        {
            var taken = new List<string>();
            foreach (var s in job.Sources) if (!string.IsNullOrEmpty(s.Name)) taken.Add(s.Name);
            foreach (var s in job.Sources)
                if (string.IsNullOrEmpty(s.Name)) { s.Name = SourceScan.SourceName(s.Path, taken); taken.Add(s.Name); }
            foreach (var t in job.Targets)
                if (t.Kind == TargetKind.Local && IsNetworkPath(t.Path)) t.Kind = TargetKind.Network;
        }

        static bool IsNetworkPath(string p)
        {
            if (string.IsNullOrEmpty(p)) return false;
            if (p.StartsWith(@"\\") || p.StartsWith("//")) return true;
            try { return p.Length >= 2 && p[1] == ':' && new DriveInfo(p.Substring(0, 1)).DriveType == DriveType.Network; }
            catch (Exception) { return false; }
        }
    }
}
