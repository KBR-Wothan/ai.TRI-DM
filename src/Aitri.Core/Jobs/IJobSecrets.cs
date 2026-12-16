using System;

namespace Aitri
{
    /// <summary>Zustand des abgelegten Kennworts eines Jobs.</summary>
    public enum SecretState
    {
        /// <summary>Abgelegt und lesbar.</summary>
        Ok,
        /// <summary>Kein Kennwort abgelegt (Datei fehlt).</summary>
        Missing,
        /// <summary>Abgelegt, aber nicht zu entschlüsseln (anderer Benutzer, anderer Rechner, beschädigt) – kein „fehlt“, nie stillschweigend
        /// ersetzen.</summary>
        Unreadable,
    }

    /// <summary>Das gelesene Kennwort eines Jobs; <see cref="Value"/> nur bei <see cref="SecretState.Ok"/>.</summary>
    public sealed record JobSecret(SecretState State, string? Value)
    {
        /// <summary>Ohne das Kennwort: ein Record gäbe es sonst in Protokollen und Meldungen aus.</summary>
        public override string ToString() => State.ToString();
    }

    /// <summary>
    /// Das Kennwort je Job für verschlüsselte Ziele (Spec S5, U20). Es steht nie in der Job-Datei, in Protokollen oder Meldungen; jede
    /// Plattform legt es geschützt für den angemeldeten Benutzer ab (Windows: <c>WinJobSecrets</c> mit DPAPI).
    /// </summary>
    public interface IJobSecrets
    {
        /// <summary>
        /// Liest das Kennwort des Jobs. Ein Lesefehler (Datei gesperrt, Zugriff verweigert) ist kein Verlust: <see cref="System.IO.IOException"/>.
        /// Aufrufer fangen dazu auch <see cref="UnauthorizedAccessException"/> (andere Fassungen könnten sie werfen).
        /// </summary>
        JobSecret Read(Guid jobId);

        /// <summary>Legt das Kennwort ab (ersetzt ein vorhandenes), atomar; <see cref="System.IO.IOException"/>, wenn das nicht geht.</summary>
        void Write(Guid jobId, string password);

        /// <summary>Entfernt das Kennwort des Jobs; fehlt es, geschieht nichts.</summary>
        void Delete(Guid jobId);
    }
}
