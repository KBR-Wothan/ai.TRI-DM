using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace Aitri
{
    /// <summary>Art eines Spiegelziels: Ordner auf diesem Rechner, Netzordner (UNC oder Netzlaufwerk) oder Cloud über ein rclone-Konto.</summary>
    public enum MirrorTargetKind { Local, Network, Dropbox, OneDrive, GoogleDrive }

    /// <summary>Eine Quelle des Spiegels. <see cref="Name"/>: Unterordner am Ziel, fest – er ändert sich nie von selbst (leer = beim Lauf aus dem Ordnernamen).</summary>
    public sealed class MirrorSource
    {
        public string Path = "";
        public string Name = "";
    }

    /// <summary>
    /// Ein Ziel des Spiegels. <see cref="Id"/> bindet den Zielordner an diesen Job (Kennzeichendatei im Ziel) und benennt den lokalen Stand;
    /// sie bleibt beim Umbenennen gleich. <see cref="Path"/>: absoluter lokaler/UNC-Pfad, bei Cloud der Ordner beim Anbieter mit „/“ ohne
    /// führendes „/“. <see cref="Remote"/>: Name des rclone-Kontos (nur Cloud). <see cref="Confirmed"/>: der Fingerabdruck
    /// (<see cref="MirrorJob.Fingerprint"/>), mit dem der Nutzer den ersten Lauf bestätigt hat; leer = nie bestätigt (Spec 4.3).
    /// </summary>
    public sealed class MirrorTarget
    {
        public string Id = Guid.NewGuid().ToString(@"N").Substring(0, 8);
        public string Name = "";
        public MirrorTargetKind Kind = MirrorTargetKind.Local;
        public string Path = "";
        public string Remote = "";
        /// <summary>Fingerabdruck bei der Bestätigung; leer = nie bestätigt. Ein Spiegel löscht am Ziel: ein echter Lauf nur, wenn er noch passt.</summary>
        public string Confirmed = "";

        [JsonIgnore]
        public bool IsCloud => Kind is MirrorTargetKind.Dropbox or MirrorTargetKind.OneDrive or MirrorTargetKind.GoogleDrive;
    }

    /// <summary>
    /// Der Job „Spiegeln“ (Daten verteilen, U4): Quellen als genaue Lesekopie in jedes Ziel, einseitig – was in der Quelle verschwindet,
    /// verschwindet auch am Ziel. Ausgeführt vom Spiegel-Lauf in Aitri.Resilienz (nur Windows). Sendet nichts an eine KI; Zeitplan und „Beim
    /// Öffnen prüfen“ wie bei jedem Job.
    /// </summary>
    public sealed class MirrorJob : JobDefinition
    {
        public List<MirrorSource> Sources = [];
        public List<MirrorTarget> Targets = [];
        /// <summary>Ausschlussmuster (wie im Sicherungskern: Name, Muster mit * und ?, Teilpfad).</summary>
        public List<string> Excludes = [];
        /// <summary>Systemdateien und Ballast (Thumbs.db, desktop.ini, ~$…, .tmp …) nicht spiegeln.</summary>
        public bool ExcludeJunk = true;
        /// <summary>Nach dem Übertragen per Prüfsumme vergleichen (langsamer, sicherer).</summary>
        public bool Hash = true;
        /// <summary>Nur online vorhandene Dateien (OneDrive „Dateien bei Bedarf“) zum Spiegeln herunterladen; sonst übergehen.</summary>
        public bool DownloadOnline;

        /// <summary>Sendet nichts an eine KI: ohne Anbieter, keine Datenarten. Ohne Fenster startet er mit Zeitplan oder „Beim Öffnen prüfen“.</summary>
        public override JobPreauth Needs(KiSettings ki) => new()
        {
            Scheduled = (Schedule?.Kind ?? ScheduleKind.Off) != ScheduleKind.Off || RunOnAppStart,
        };

        /// <summary>Tiefe Kopie mit denselben Ids (über die Job-Datei-Form): das Bearbeiten-Fenster arbeitet auf ihr.</summary>
        public MirrorJob Clone() => (MirrorJob)(System.Text.Json.JsonSerializer.Deserialize<JobDefinition>(
            System.Text.Json.JsonSerializer.Serialize<JobDefinition>(this, JobStore.Json), JobStore.Json) ?? throw new InvalidOperationException());

        /// <summary>Was fehlt, damit der Job laufen kann (übersetzt); null = lauffähig. Ob Ordner da sind, prüft erst der Lauf.</summary>
        public string? Problem()
        {
            if (Sources.Count == 0) return L.T("Der Job braucht mindestens eine Quelle.");
            if (Targets.Count == 0) return L.T("Der Job braucht mindestens ein Ziel.");
            foreach (MirrorSource s in Sources)
                if (string.IsNullOrWhiteSpace(s.Path)) return L.T("Eine Quelle hat keinen Ordner.");
            foreach (MirrorTarget t in Targets)
            {
                if (string.IsNullOrWhiteSpace(t.Id)) return L.F("Das Ziel „{0}“ hat keine Kennung.", t.Name);
                if (!t.IsCloud && string.IsNullOrWhiteSpace(t.Path)) return L.F("Das Ziel „{0}“ hat keinen Ordner.", t.Name);
                if (t.IsCloud && string.IsNullOrWhiteSpace(t.Remote)) return L.F("Das Ziel „{0}“ hat kein Konto.", t.Name);
            }
            // eindeutig: ein einzelnes Ziel wird über die Kennung gefunden, die Zeilen der Meldung des Zustands über den Namen
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (MirrorTarget t in Targets)
            {
                if (!ids.Add(t.Id.Trim())) return L.F("Zwei Ziele haben dieselbe Kennung „{0}“.", t.Id);
                string shown = DisplayName(t);
                if (!names.Add(shown.Trim())) return L.F("Zwei Ziele heißen „{0}“. Jedes Ziel braucht einen eigenen Namen.", shown);
            }
            return null;
        }

        /// <summary>Der angezeigte Name eines Ziels: sein Name, ohne Namen sein Ort.</summary>
        public static string DisplayName(MirrorTarget t) => DisplayName(t.Name, t.Path);

        /// <summary>Der angezeigte Name eines Ziels aus Name und Ort (die eine Regel, auch für den Lauf im Sicherungskern).</summary>
        public static string DisplayName(string name, string path) => name.Length > 0 ? name : path;

        /// <summary>
        /// Fingerabdruck von Ziel und Quellen (Spec 4.3): die ersten 16 Hex-Zeichen von SHA-256 über UTF-8 von „Art|Konto|Ort“ und je Quelle
        /// „Pfad|Name“ (Quellen nach Pfad sortiert, je eine Zeile). Orte und Pfade ohne Rand-Leerraum und ohne Trenner am Ende, lokale und
        /// Netzpfade in Großbuchstaben, Cloud-Ordner mit „/“ und in ihrer Schreibweise; das Konto nur bei Cloud-Zielen. Name, Zeitplan,
        /// Ausschlüsse, Ballast, Prüfsumme und Online-Dateien zählen nicht – ändert sich, was gezählt wird, ist das Ziel wieder unbestätigt.
        /// </summary>
        public string Fingerprint(MirrorTarget t)
        {
            ArgumentNullException.ThrowIfNull(t);
            string place = t.IsCloud ? CloudFolder(t.Path) : LocalPath(t.Path);
            var sb = new StringBuilder();
            sb.Append(t.Kind.ToString()).Append('|').Append(t.IsCloud ? (t.Remote ?? "").Trim() : "").Append('|').Append(place);
            foreach ((string path, string name) in Sources.Select(s => (LocalPath(s.Path), s.Name ?? ""))
                         .OrderBy(s => s.Item1, StringComparer.Ordinal).ThenBy(s => s.Item2, StringComparer.Ordinal))
                sb.Append('\n').Append(path).Append('|').Append(name);
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
            return Convert.ToHexStringLower(hash).Substring(0, 16);
        }

        static string LocalPath(string? p) => (p ?? "").Trim().TrimEnd('\\', '/').ToUpperInvariant();

        static string CloudFolder(string? p) => (p ?? "").Trim().Replace('\\', '/').TrimEnd('/');

        /// <summary>Bestätigt und seither unverändert: <see cref="MirrorTarget.Confirmed"/> ist gesetzt und gleich dem jetzigen Fingerabdruck.</summary>
        public bool IsConfirmed(MirrorTarget t)
        {
            ArgumentNullException.ThrowIfNull(t);
            return !string.IsNullOrEmpty(t.Confirmed) && string.Equals(t.Confirmed, Fingerprint(t), StringComparison.Ordinal);
        }

        /// <summary>Die Ziele, die vor einem echten Lauf (wieder) bestätigt werden müssen, in ihrer Reihenfolge.</summary>
        public IReadOnlyList<MirrorTarget> Unconfirmed() => Targets.Where(t => !IsConfirmed(t)).ToList();

        /// <summary>
        /// Bestätigt das Ziel <paramref name="targetId"/> mit dem Fingerabdruck, den der Probelauf sah – nur, wenn er noch dem jetzigen Stand
        /// entspricht (sonst hat sich Ort oder Quelle seither geändert: false, nichts gesetzt). Speichern ist Sache des Aufrufers.
        /// </summary>
        public bool Confirm(string targetId, string fingerprint)
        {
            if (string.IsNullOrEmpty(targetId) || string.IsNullOrEmpty(fingerprint)) return false;
            MirrorTarget? t = Targets.FirstOrDefault(x => string.Equals(x.Id, targetId, StringComparison.OrdinalIgnoreCase));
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
            foreach (MirrorSource s in Sources)
            {
                s.Path ??= "";
                s.Name ??= "";
            }
            foreach (MirrorTarget t in Targets)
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
