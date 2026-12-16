using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Der Job „Spiegeln“ (Daten verteilen, U4): Quellen als genaue Lesekopie in jedes Ziel, einseitig – was in der Quelle verschwindet,
    /// verschwindet auch am Ziel. Ausgeführt vom Lauf <c>TargetJobRunner</c> in Aitri.Resilienz (nur Windows). Quellen, Ziele, Fingerabdruck
    /// und Bestätigung je Ziel (jedes Ziel braucht sie, ein Spiegel löscht am Ziel) aus <see cref="TargetJob"/>. Sendet nichts an eine KI;
    /// Zeitplan und „Beim Öffnen prüfen“ wie bei jedem Job. Ziele haben immer die Ablage-Vorgabe – verschlüsseln lässt sich ein Spiegel nicht.
    /// </summary>
    public sealed class MirrorJob : TargetJob
    {
        /// <summary>Tiefe Kopie mit denselben Ids (über die Job-Datei-Form): das Bearbeiten-Fenster arbeitet auf ihr.</summary>
        public MirrorJob Clone() => (MirrorJob)CloneJob();

        /// <summary>Wie <see cref="TargetJob.Problem"/>, dazu: kein Ziel verschlüsselt (Spec 4.1).</summary>
        public override string? Problem()
        {
            if (base.Problem() is { } p) return p;
            if (Targets.Any(t => t.Store == TargetStore.Encrypted)) return L.T("Spiegel-Ziele lassen sich nicht verschlüsseln.");
            return null;
        }
    }
}
