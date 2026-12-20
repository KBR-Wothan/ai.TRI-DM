using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace Aitri
{
    /// <summary>
    /// Der Job „sichern“ (Resilienz › Daten sichern, U5; Spec 4.2): Quellen in jedes Ziel, je Ziel als Zeitreise (lesbar; Ersetztes und
    /// Gelöschtes wandert nach „versionen“) oder verschlüsselt (restic, Kennwort je Job). Beide Ablagen dürfen in einem Job gemischt sein.
    /// Ausgeführt vom Lauf <c>TargetJobRunner</c> in Aitri.Resilienz. Quellen, Ziele, Ausschlüsse und die Pflichtangaben aus
    /// <see cref="TargetJob"/>.
    /// <list type="bullet">
    /// <item>Zeitreise-Ziele brauchen keine Bestätigung (U10): sie löschen am Ziel nie, und die Zielbindung (Kennzeichendatei des Jobs) schützt
    /// den Ordner eines anderen Jobs. Einen Ordner ohne diese Kennzeichendatei beansprucht nur ein Lauf von Hand (Lauf, Vorabprüfung F1).</item>
    /// <item>Verschlüsselte Ziele sind bestätigt, wenn das Notfallblatt zum jetzigen Stand bestätigt ist (U11): Fingerabdruck über Art, Konto
    /// (nur Cloud), Ort und <see cref="SecretStamp"/>; die Quellen nur, wenn eine auf einer Netzfreigabe liegt (dann die Menge ihrer Laufwerke
    /// und Freigaben – sie ändert die Befehle des Blatts). Ein Kennwortwechsel setzt einen neuen Stand.</item>
    /// </list>
    /// Sendet nichts an eine KI; ohne Fenster startet er mit Zeitplan, „Beim Öffnen prüfen“ oder beim Anstecken des Laufwerks.
    /// </summary>
    public sealed class BackupJobDefinition : TargetJob
    {
        /// <summary>Wert von „art“ in der Job-Datei.</summary>
        public const string Art = @"sichern";

        /// <summary>„Beim Anstecken des Laufwerks sichern“: ein lokales Ziel läuft, sobald sein Laufwerk (mit seiner Kennzeichendatei) erscheint.</summary>
        public bool RunOnDriveArrival;

        /// <summary>
        /// Kennwortstand des Jobs: 16 Hex-Zeichen, neu bei jedem Kennwortwechsel (<see cref="NewSecretStamp"/>); leer bis zum ersten
        /// verschlüsselten Ziel. Kein Geheimnis – er macht nur alte Bestätigungen (Notfallblätter) ungültig.
        /// </summary>
        public string SecretStamp = "";

        /// <summary>Hat der Job mindestens ein verschlüsseltes Ziel?</summary>
        [JsonIgnore]
        public bool HasEncrypted => Targets.Any(t => t?.Store == TargetStore.Encrypted);

        /// <summary>Ein neuer Kennwortstand: 16 Hex-Zeichen (klein) aus dem Zufallsgenerator des Systems.</summary>
        public static string NewSecretStamp() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

        /// <summary>Tiefe Kopie mit denselben Ids (über die Job-Datei-Form): das Bearbeiten-Fenster arbeitet auf ihr.</summary>
        public BackupJobDefinition Clone() => (BackupJobDefinition)CloneJob();

        /// <summary>Wie bei jedem Job mit Zielen; ohne Fenster startet er zusätzlich beim Anstecken (<see cref="RunOnDriveArrival"/>).</summary>
        public override JobPreauth Needs(KiSettings ki)
        {
            JobPreauth n = base.Needs(ki);
            n.Scheduled |= RunOnDriveArrival;
            return n;
        }

        /// <summary>Wie bei jedem Job, dazu „Beim Anstecken des Laufwerks sichern“ aus.</summary>
        public override bool SwitchUnattendedOff()
        {
            bool changed = base.SwitchUnattendedOff() | RunOnDriveArrival;
            RunOnDriveArrival = false;
            return changed;
        }

        /// <summary>
        /// Wie <see cref="TargetJob.Problem"/>, dazu: Anstecken braucht ein Ziel auf einem Laufwerk dieses Rechners; verschlüsselte Ziele brauchen
        /// einen Kennwortstand (<see cref="SecretStamp"/>).
        /// </summary>
        public override string? Problem()
        {
            if (base.Problem() is { } p) return p;
            if (RunOnDriveArrival && !Targets.Any(t => t.Kind == JobTargetKind.Local))
                return L.T("Beim Anstecken sichern geht nur mit einem Ziel auf einem Laufwerk dieses Rechners.");
            if (HasEncrypted && string.IsNullOrWhiteSpace(SecretStamp))
                return L.T("Für die verschlüsselten Ziele fehlt das Kennwort des Jobs.");
            return null;
        }

        /// <summary>Nur verschlüsselte Ziele brauchen eine Bestätigung (Notfallblatt); Zeitreise-Ziele gelten immer als bestätigt (U10).</summary>
        public override bool NeedsConfirmation(JobTarget t)
        {
            ArgumentNullException.ThrowIfNull(t);
            return t.Store == TargetStore.Encrypted;
        }

        /// <summary>
        /// Verschlüsselt (U11): die ersten 16 Hex-Zeichen (klein) von SHA-256 über UTF-8 von „Encrypted|Art|Konto|Ort|SecretStamp“ – Konto nur bei
        /// Cloud-Zielen, Ort vereinheitlicht wie beim Spiegel; Name und alle übrigen Einstellungen zählen nicht. Die Quellen zählen nur so weit,
        /// wie sie die Befehle des Notfallblatts ändern: Liegt eine Quelle auf einer Netzfreigabe, druckt das Blatt je Laufwerk und Freigabe einen
        /// eigenen Befehl „restore“ – dann kommt „|“ und die Menge der Laufwerke und Freigaben (<see cref="SourceVolume.Subtree"/> in
        /// Großbuchstaben, sortiert, mit „;“ getrennt) dazu. Nur Laufwerke: kein Zusatz, der Wert ist derselbe wie in 0.8.0 (ein damals
        /// bestätigtes Blatt bleibt bestätigt). Zeitreise: wie <see cref="TargetJob.Fingerprint"/> (ohne Wirkung, das Ziel braucht keine
        /// Bestätigung).
        /// </summary>
        public override string Fingerprint(JobTarget t)
        {
            ArgumentNullException.ThrowIfNull(t);
            if (t.Store != TargetStore.Encrypted) return base.Fingerprint(t);
            string text = string.Join('|', TargetStore.Encrypted.ToString(), t.Kind.ToString(), t.IsCloud ? (t.Remote ?? "").Trim() : "",
                PlaceOf(t), SecretStamp ?? "");
            IReadOnlyList<SourceVolume> volumes = SourceVolumes.Of(Sources.Select(s => s?.Path));
            if (volumes.Any(v => v.IsShare))
                text += "|" + string.Join(';', volumes.Select(v => v.Subtree.ToUpperInvariant()).OrderBy(x => x, StringComparer.Ordinal));
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))).Substring(0, 16);
        }

        internal override void Normalize()
        {
            base.Normalize();
            SecretStamp ??= "";
        }
    }
}
