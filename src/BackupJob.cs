using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ToxArchiv
{
    public enum BackupDirection { OneWay }
    public enum TargetKind { Local, Network, Dropbox, OneDrive, GoogleDrive }
    /// <summary>Ablageart am Ziel: Zeitreise, Spiegel oder verschlüsselt (restic-Repository).</summary>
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
        /// <summary>Verschlüsselt: Das Notfallblatt wurde als gesichert bestätigt (ohne Bestätigung läuft nichts).</summary>
        public bool SheetConfirmed;
        /// <summary>Verschlüsselt: Schlüssel, der nach einem Kennwortwechsel noch zu entfernen ist (leer: keiner).</summary>
        public string OldKeyId = "";
        /// <summary>Vom Assistenten beim Verbinden einer vorhandenen Sicherung gesetzt (Repository-Kennung, Marke) und beim
        /// Speichern des Auftrags abgelegt (JobSecret.ApplyPending); nie in jobs.json.</summary>
        [JsonIgnore] public string PendingRepoId, PendingTag;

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
        /// <summary>Neues Kennwort des Auftrags, solange der Auftrag noch nicht gespeichert ist (JobSecret.ApplyPending legt
        /// es ab und leert das Feld); nie in jobs.json.</summary>
        [JsonIgnore] public string PendingPassword;

        /// <summary>Hat der Auftrag mindestens ein verschlüsseltes Ziel?</summary>
        [JsonIgnore]
        public bool HasEncrypted
        {
            get { foreach (var t in Targets) if (t.Mode == StoreMode.Encrypted) return true; return false; }
        }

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
                PendingPassword = PendingPassword,
            };
            foreach (var s in Sources) c.Sources.Add(new BackupSource { Path = s.Path, Name = s.Name });
            foreach (var t in Targets)
                c.Targets.Add(new BackupTarget
                {
                    Id = t.Id, Name = t.Name, Path = t.Path, Kind = t.Kind, Remote = t.Remote, Mode = t.Mode,
                    SheetConfirmed = t.SheetConfirmed, OldKeyId = t.OldKeyId, PendingRepoId = t.PendingRepoId, PendingTag = t.PendingTag,
                });
            return c;
        }
    }

    /// <summary>Liest Quellen als Objekte oder (alte Dateien) als einfache Pfadtexte.</summary>
    sealed class BackupSourceListConverter : JsonConverter<List<BackupSource>>
    {
        public override List<BackupSource> Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
        {
            var l = new List<BackupSource>();
            if (r.TokenType == JsonTokenType.Null) return l;
            if (r.TokenType != JsonTokenType.StartArray) throw new JsonException();
            while (r.Read() && r.TokenType != JsonTokenType.EndArray)
            {
                if (r.TokenType == JsonTokenType.String) l.Add(new BackupSource { Path = r.GetString() ?? "" });
                else l.Add(JsonSerializer.Deserialize<BackupSource>(ref r, o) ?? new BackupSource());
            }
            return l;
        }

        public override void Write(Utf8JsonWriter w, List<BackupSource> v, JsonSerializerOptions o)
        {
            w.WriteStartArray();
            foreach (var s in v) JsonSerializer.Serialize(w, s, o);
            w.WriteEndArray();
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
                // Ordner der exe (auch bei der veröffentlichten Einzeldatei), ohne Bezug zur Oberfläche
                return System.IO.Path.Combine(AppContext.BaseDirectory, "tools", "rclone.exe");
            }
        }

        public static string Restic
        {
            get
            {
                if (!string.IsNullOrEmpty(ResticOverride)) return ResticOverride;
                return System.IO.Path.Combine(AppContext.BaseDirectory, "tools", "restic.exe");
            }
        }

        /// <summary>Zwischenspeicher von restic: lokal, nicht im wandernden Profil (Roaming).</summary>
        public static string ResticCache
        {
            get
            {
                if (!string.IsNullOrEmpty(ResticCacheOverride)) return ResticCacheOverride;
                return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CSS ArchiveManager", "restic-cache");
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

    /// <summary>Lädt und speichert die Aufträge in &lt;DataDir&gt;\jobs.json.</summary>
    public static class JobStore
    {
        static readonly JsonSerializerOptions Opt = new JsonSerializerOptions
        {
            IncludeFields = true,
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter(), new BackupSourceListConverter() }
        };

        static string FilePath { get { return System.IO.Path.Combine(BackupPaths.DataDir, "jobs.json"); } }

        public static List<BackupJob> Load()
        {
            string f = FilePath;
            if (!File.Exists(f)) return new List<BackupJob>();
            var jobs = JsonSerializer.Deserialize<List<BackupJob>>(File.ReadAllText(f, Encoding.UTF8), Opt);
            jobs = jobs ?? new List<BackupJob>();
            foreach (var j in jobs) Normalize(j);
            return jobs;
        }

        /// <summary>Hebt alte Dateien auf den heutigen Stand: fehlende Quellnamen (wie Stufe 1 zur Laufzeit, in
        /// Listenreihenfolge) und Netzziele (UNC oder Netzlaufwerk). Pfade und Ids bleiben unverändert.</summary>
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
