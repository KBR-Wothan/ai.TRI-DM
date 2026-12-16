using System;

namespace Aitri
{
    /// <summary>
    /// Wie ein Lauf laufen soll (Spec 4.1, R12): <see cref="DryRun"/> Probelauf (nur zeigen, was geschähe, nichts ändern), <see cref="Full"/>
    /// Abgleichlauf (alles neu vergleichen statt nur Änderungen), <see cref="TargetId"/> nur dieses Ziel (Id des Ziels, leer oder nur Leerraum = alle).
    /// <see cref="Default"/> = echter Lauf aller Ziele. Probelauf und Abgleichlauf schließen sich aus (<see cref="Problem"/>).
    /// </summary>
    public sealed record JobRunOptions(bool DryRun = false, bool Full = false, string? TargetId = null)
    {
        /// <summary>Höchstlänge einer Ziel-Id in Zeichen.</summary>
        public const int MaxTargetId = 200;

        /// <summary>Der echte Lauf aller Ziele.</summary>
        public static readonly JobRunOptions Default = new();

        /// <summary>Kein Probelauf, kein Abgleichlauf, alle Ziele.</summary>
        public bool IsDefault => !DryRun && !Full && string.IsNullOrWhiteSpace(TargetId);

        /// <summary>Warum die Optionen so nicht gehen (übersetzt); null = in Ordnung.</summary>
        public string? Problem()
        {
            if (DryRun && Full) return L.T("Probelauf und Abgleichlauf gehen nicht zusammen.");
            if (TargetId != null)
            {
                if (TargetId.Length > MaxTargetId) return L.F("Die Kennung des Ziels ist zu lang (höchstens {0} Zeichen).", MaxTargetId);
                foreach (char c in TargetId)
                    if (char.IsControl(c)) return L.T("Die Kennung des Ziels enthält Steuerzeichen.");
            }
            return null;
        }

        /// <summary>Gleiche Optionen gelten als gleich, auch wenn die Ziel-Id einmal leer (oder nur Leerraum) und einmal null ist.</summary>
        internal JobRunOptions Normalized() => TargetId != null && string.IsNullOrWhiteSpace(TargetId) ? this with { TargetId = null } : this;
    }

    /// <summary>
    /// Fortschritt eines Laufs mit Zielen: <see cref="TargetName"/> und <see cref="TargetIndex"/> (ab 1) von <see cref="TargetCount"/>, was
    /// gerade geschieht (<see cref="Text"/>, übersetzt), Bytes des Ziels, die Restzeit (null = unbekannt) und ob der Lauf auf einen anderen Lauf
    /// wartet (<see cref="WaitingForOther"/>; dann zählen die übrigen Angaben nicht).
    /// </summary>
    public sealed record JobRunProgress(string TargetName, int TargetIndex, int TargetCount, string Text, long BytesDone, long BytesTotal,
        TimeSpan? Remaining, bool WaitingForOther);
}
