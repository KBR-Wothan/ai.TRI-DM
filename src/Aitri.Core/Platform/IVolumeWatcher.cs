using System;

namespace Aitri
{
    /// <summary>
    /// Meldet, wenn ein Laufwerk erscheint (Spec 4.11, U20): <see cref="Arrived"/> mit seiner Wurzel (wie <c>E:\</c>), auf einem Thread des
    /// Beobachters – der Empfänger gibt die Arbeit sofort ab. Netzlaufwerke melden sich nicht. <see cref="Start"/> beginnt das Beobachten,
    /// <see cref="Stop"/> beendet es (beides mehrfach unschädlich). Windows: <c>WinVolumeWatcher</c>; sonst <see cref="NullVolumeWatcher"/>.
    /// </summary>
    public interface IVolumeWatcher
    {
        /// <summary>Ein Laufwerk ist erschienen: seine Wurzel (Buchstabe, Doppelpunkt, Trennzeichen).</summary>
        event Action<string>? Arrived;

        /// <summary>Beginnt das Beobachten (kehrt sofort zurück).</summary>
        void Start();

        /// <summary>Beendet das Beobachten; danach kommt kein <see cref="Arrived"/> mehr.</summary>
        void Stop();
    }

    /// <summary>Beobachter ohne Ereignis: für Systeme ohne Laufwerksmeldungen und für Tests, die keine brauchen.</summary>
    public sealed class NullVolumeWatcher : IVolumeWatcher
    {
        /// <summary>Der eine Beobachter ohne Ereignis.</summary>
        public static NullVolumeWatcher Instance { get; } = new();

        /// <summary>Kommt nie.</summary>
        public event Action<string>? Arrived { add { } remove { } }

        public void Start() { }

        public void Stop() { }
    }
}
