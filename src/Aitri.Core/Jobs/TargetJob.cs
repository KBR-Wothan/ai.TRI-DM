using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace Aitri
{
    /// <summary>Art eines Ziels: Ordner auf diesem Rechner, Netzordner (UNC oder Netzlaufwerk) oder Cloud über ein rclone-Konto.</summary>
    public enum JobTargetKind { Local, Network, Dropbox, OneDrive, GoogleDrive }

    /// <summary>
    /// Ablage eines Ziels eines Jobs „sichern“ (<see cref="BackupJobDefinition"/>): Zeitreise (lesbar; Ersetztes und Gelöschtes wandert nach
    /// „versionen“) oder verschlüsselt (restic). Spiegel-Ziele haben immer die Vorgabe. Neue Werte nur am Ende.
    /// </summary>
    public enum TargetStore { TimeTravel, Encrypted }

    /// <summary>Eine Quelle eines Jobs mit Zielen. <see cref="Name"/>: Unterordner am Ziel, fest – er ändert sich nie von selbst (leer = beim Lauf aus dem Ordnernamen).</summary>
    public sealed class JobSource
    {
        public string Path = "";
        public string Name = "";
    }

    /// <summary>
    /// Ein Ziel eines Jobs mit Zielen. <see cref="Id"/> bindet den Zielordner an diesen Job (Kennzeichendatei im Ziel) und benennt den lokalen
    /// Stand; sie bleibt beim Umbenennen gleich. <see cref="Path"/>: absoluter lokaler/UNC-Pfad, bei Cloud der Ordner beim Anbieter mit „/“ ohne
    /// führendes „/“. <see cref="Remote"/>: Name des rclone-Kontos (nur Cloud). <see cref="Confirmed"/>: der Fingerabdruck
    /// (<see cref="TargetJob.Fingerprint"/>), mit dem der Nutzer das Ziel bestätigt hat (Spiegel: erster Lauf; verschlüsselt: Notfallblatt);
    /// leer = nie bestätigt. <see cref="Store"/>: Ablage (nur bei „sichern“ von Belang; in der Datei nur, wenn nicht Zeitreise).
    /// </summary>
    public sealed class JobTarget
    {
        public string Id = Guid.NewGuid().ToString(@"N").Substring(0, 8);
        public string Name = "";
        public JobTargetKind Kind = JobTargetKind.Local;
        public string Path = "";
        public string Remote = "";
        /// <summary>
        /// Fingerabdruck bei der Bestätigung; leer = nie bestätigt. Braucht das Ziel eine Bestätigung (<see cref="TargetJob.NeedsConfirmation"/>),
        /// läuft es echt nur, wenn er noch passt.
        /// </summary>
        public string Confirmed = "";
        /// <summary>Ablage des Ziels; Vorgabe Zeitreise – dann nicht in der Datei (Spiegel-Jobs schreiben es also nie).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public TargetStore Store;

        [JsonIgnore]
        public bool IsCloud => Kind is JobTargetKind.Dropbox or JobTargetKind.OneDrive or JobTargetKind.GoogleDrive;
    }

    /// <summary>
    /// Gemeinsame Basis der Jobs mit Quellen und Zielen (Spiegeln, Sichern): Quellen, Ziele, Ausschlüsse, Ballast, Prüfsumme,
    /// Online-Dateien, Prüfung der Pflichtangaben, Fingerabdruck und Bestätigung je Ziel. Die Feldnamen sind die der Job-Datei (seit 0.7.x);
    /// was nur eine Art braucht, steht in ihrer Klasse (<see cref="MirrorJob"/>, <see cref="BackupJobDefinition"/>). Sendet nichts an eine KI.
    /// </summary>
    public abstract class TargetJob : JobDefinition
    {
        public List<JobSource> Sources = [];
        public List<JobTarget> Targets = [];
        /// <summary>Ausschlussmuster (wie im Sicherungskern: Name, Muster mit * und ?, Teilpfad).</summary>
        public List<string> Excludes = [];
        /// <summary>Systemdateien und Ballast (Thumbs.db, desktop.ini, ~$…, .tmp …) nicht übertragen.</summary>
        public bool ExcludeJunk = true;
        /// <summary>Nach dem Übertragen per Prüfsumme vergleichen (langsamer, sicherer).</summary>
        public bool Hash = true;
        /// <summary>Nur online vorhandene Dateien (OneDrive „Dateien bei Bedarf“) zum Übertragen herunterladen; sonst übergehen.</summary>
        public bool DownloadOnline;

        /// <summary>Sendet nichts an eine KI: ohne Anbieter, keine Datenarten. Ohne Fenster startet er mit Zeitplan oder „Beim Öffnen prüfen“.</summary>
        public override JobPreauth Needs(KiSettings ki) => new()
        {
            Scheduled = (Schedule?.Kind ?? ScheduleKind.Off) != ScheduleKind.Off || RunOnAppStart,
        };

        /// <summary>Tiefe Kopie mit denselben Ids und derselben Art (über die Job-Datei-Form): das Bearbeiten-Fenster arbeitet auf ihr.</summary>
        public TargetJob CloneJob() => (TargetJob)(System.Text.Json.JsonSerializer.Deserialize<JobDefinition>(
            System.Text.Json.JsonSerializer.Serialize<JobDefinition>(this, JobStore.Json), JobStore.Json) ?? throw new InvalidOperationException());

        /// <summary>Was fehlt, damit der Job laufen kann (übersetzt); null = lauffähig. Ob Ordner da sind, prüft erst der Lauf.</summary>
        public virtual string? Problem()
        {
            if (Sources.Count == 0) return L.T("Der Job braucht mindestens eine Quelle.");
            if (Targets.Count == 0) return L.T("Der Job braucht mindestens ein Ziel.");
            foreach (JobSource s in Sources)
                if (string.IsNullOrWhiteSpace(s.Path)) return L.T("Eine Quelle hat keinen Ordner.");
            foreach (JobTarget t in Targets)
            {
                if (string.IsNullOrWhiteSpace(t.Id)) return L.F("Das Ziel „{0}“ hat keine Kennung.", t.Name);
                if (!t.IsCloud && string.IsNullOrWhiteSpace(t.Path)) return L.F("Das Ziel „{0}“ hat keinen Ordner.", t.Name);
                if (t.IsCloud && string.IsNullOrWhiteSpace(t.Remote)) return L.F("Das Ziel „{0}“ hat kein Konto.", t.Name);
                // von Hand eingetragene Zahl: nie still als Zeitreise (lesbar) behandeln
                if (!Enum.IsDefined(t.Store)) return L.F("Das Ziel „{0}“ hat eine unbekannte Ablage.", t.Name);
            }
            // eindeutig: ein einzelnes Ziel wird über die Kennung gefunden, die Zeilen der Meldung des Zustands über den Namen
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JobTarget t in Targets)
            {
                if (!ids.Add(t.Id.Trim())) return L.F("Zwei Ziele haben dieselbe Kennung „{0}“.", t.Id);
                string shown = DisplayName(t);
                if (!names.Add(shown.Trim())) return L.F("Zwei Ziele heißen „{0}“. Jedes Ziel braucht einen eigenen Namen.", shown);
            }
            return null;
        }

        /// <summary>Der angezeigte Name eines Ziels: sein Name, ohne Namen sein Ort.</summary>
        public static string DisplayName(JobTarget t) => DisplayName(t.Name, t.Path);

        /// <summary>Der angezeigte Name eines Ziels aus Name und Ort (die eine Regel, auch für den Lauf im Sicherungskern).</summary>
        public static string DisplayName(string name, string path) => name.Length > 0 ? name : path;

        /// <summary>
        /// Fingerabdruck von Ziel und Quellen (Spec 4.3): die ersten 16 Hex-Zeichen von SHA-256 über UTF-8 von „Art|Konto|Ort“ und je Quelle
        /// „Pfad|Name“ (Quellen nach Pfad sortiert, je eine Zeile). Orte und Pfade ohne Rand-Leerraum und ohne Trenner am Ende, lokale und
        /// Netzpfade in Großbuchstaben, Cloud-Ordner mit „/“ und in ihrer Schreibweise; das Konto nur bei Cloud-Zielen. Name, Zeitplan,
        /// Ausschlüsse, Ballast, Prüfsumme und Online-Dateien zählen nicht – ändert sich, was gezählt wird, ist das Ziel wieder unbestätigt.
        /// Eine Art kann es anders festlegen (überschreiben: <see cref="BackupJobDefinition"/> für verschlüsselte Ziele).
        /// </summary>
        public virtual string Fingerprint(JobTarget t)
        {
            ArgumentNullException.ThrowIfNull(t);
            string place = PlaceOf(t);
            var sb = new StringBuilder();
            sb.Append(t.Kind.ToString()).Append('|').Append(t.IsCloud ? (t.Remote ?? "").Trim() : "").Append('|').Append(place);
            foreach ((string path, string name) in Sources.Select(s => (LocalPath(s.Path), s.Name ?? ""))
                         .OrderBy(s => s.Item1, StringComparer.Ordinal).ThenBy(s => s.Item2, StringComparer.Ordinal))
                sb.Append('\n').Append(path).Append('|').Append(name);
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
            return Convert.ToHexStringLower(hash).Substring(0, 16);
        }

        /// <summary>Der Ort eines Ziels für den Fingerabdruck, vereinheitlicht (Cloud-Ordner bzw. lokaler oder Netzpfad).</summary>
        protected static string PlaceOf(JobTarget t) => t.IsCloud ? CloudFolder(t.Path) : LocalPath(t.Path);

        /// <summary>Lokaler oder Netzpfad für den Fingerabdruck: ohne Rand-Leerraum und Trenner am Ende, in Großbuchstaben.</summary>
        protected static string LocalPath(string? p) => (p ?? "").Trim().TrimEnd('\\', '/').ToUpperInvariant();

        /// <summary>Cloud-Ordner für den Fingerabdruck: ohne Rand-Leerraum, mit „/“ und ohne „/“ am Ende, in seiner Schreibweise.</summary>
        protected static string CloudFolder(string? p) => (p ?? "").Trim().Replace('\\', '/').TrimEnd('/');

        /// <summary>
        /// Braucht das Ziel vor einem echten Lauf die Bestätigung des Nutzers? Hier (und bei <see cref="MirrorJob"/>, ein Spiegel löscht am Ziel)
        /// immer; <see cref="BackupJobDefinition"/> nur bei verschlüsselten Zielen.
        /// </summary>
        public virtual bool NeedsConfirmation(JobTarget t)
        {
            ArgumentNullException.ThrowIfNull(t);
            return true;
        }

        /// <summary>
        /// Darf das Ziel ohne (neue) Bestätigung laufen: braucht es keine (<see cref="NeedsConfirmation"/>), oder ist
        /// <see cref="JobTarget.Confirmed"/> gesetzt und gleich dem jetzigen Fingerabdruck.
        /// </summary>
        public bool IsConfirmed(JobTarget t)
        {
            ArgumentNullException.ThrowIfNull(t);
            return !NeedsConfirmation(t)
                || (!string.IsNullOrEmpty(t.Confirmed) && string.Equals(t.Confirmed, Fingerprint(t), StringComparison.Ordinal));
        }

        /// <summary>Die Ziele, die vor einem echten Lauf (wieder) bestätigt werden müssen, in ihrer Reihenfolge.</summary>
        public IReadOnlyList<JobTarget> Unconfirmed() => Targets.Where(t => !IsConfirmed(t)).ToList();

        /// <summary>
        /// Bestätigt das Ziel <paramref name="targetId"/> mit dem Fingerabdruck, den der Probelauf sah – nur, wenn er noch dem jetzigen Stand
        /// entspricht (sonst hat sich Ort oder Quelle seither geändert: false, nichts gesetzt). Speichern ist Sache des Aufrufers.
        /// </summary>
        public bool Confirm(string targetId, string fingerprint)
        {
            if (string.IsNullOrEmpty(targetId) || string.IsNullOrEmpty(fingerprint)) return false;
            JobTarget? t = Targets.FirstOrDefault(x => string.Equals(x.Id, targetId, StringComparison.OrdinalIgnoreCase));
            if (t == null || !string.Equals(Fingerprint(t), fingerprint, StringComparison.Ordinal)) return false;
            t.Confirmed = fingerprint;
            return true;
        }

        internal override void Normalize()
        {
            base.Normalize();
            Sources ??= [];
            Targets ??= [];
            Excludes ??= [];
            Sources.RemoveAll(s => s == null);
            Targets.RemoveAll(t => t == null);
            Excludes.RemoveAll(e => e == null);
            foreach (JobSource s in Sources)
            {
                s.Path ??= "";
                s.Name ??= "";
            }
            foreach (JobTarget t in Targets)
            {
                t.Id ??= "";
                t.Name ??= "";
                t.Path ??= "";
                t.Remote ??= "";
                t.Confirmed ??= "";
            }
        }
    }
}
