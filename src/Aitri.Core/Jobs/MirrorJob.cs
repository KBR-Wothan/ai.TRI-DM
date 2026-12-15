using System;
using System.Collections.Generic;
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
    /// führendes „/“. <see cref="Remote"/>: Name des rclone-Kontos (nur Cloud).
    /// </summary>
    public sealed class MirrorTarget
    {
        public string Id = Guid.NewGuid().ToString(@"N").Substring(0, 8);
        public string Name = "";
        public MirrorTargetKind Kind = MirrorTargetKind.Local;
        public string Path = "";
        public string Remote = "";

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
            return null;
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
            }
        }
    }
}
