namespace Aitri
{
    /// <summary>
    /// Der Job „Spiegeln“ (Daten verteilen, U4): Quellen als genaue Lesekopie in jedes Ziel, einseitig – was in der Quelle verschwindet,
    /// verschwindet auch am Ziel. Ausgeführt vom Lauf <c>TargetJobRunner</c> in Aitri.Resilienz (nur Windows). Quellen, Ziele, Fingerabdruck
    /// und Bestätigung je Ziel (jedes Ziel braucht sie, ein Spiegel löscht am Ziel) aus <see cref="TargetJob"/>. Sendet nichts an eine KI;
    /// Zeitplan und „Beim Öffnen prüfen“ wie bei jedem Job.
    /// </summary>
    public sealed class MirrorJob : TargetJob
    {
        /// <summary>Tiefe Kopie mit denselben Ids (über die Job-Datei-Form): das Bearbeiten-Fenster arbeitet auf ihr.</summary>
        public MirrorJob Clone() => (MirrorJob)CloneJob();
    }
}
