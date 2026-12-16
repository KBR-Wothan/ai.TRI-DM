using System;

namespace Aitri
{
    /// <summary>
    /// Übergibt ein Kennwort an ein Kindprogramm (rclone, <c>--password-command</c>), ohne dass es in der Umgebung oder auf der
    /// Kommandozeile steht: Programme, die das Kind startet (bei der Cloud-Anmeldung der Browser), erben es so nicht.
    /// Windows: benannte Pipe nur für den aktuellen Benutzer; macOS später: FIFO mit Modus 0600 und <c>cat</c>.
    /// </summary>
    public interface IPasswordHandOver
    {
        /// <summary>Bietet das Kennwort für die Dauer eines Aufrufs an. Das Angebot muss nach dem Aufruf entsorgt werden.</summary>
        IPasswordOffer Offer(string password);
    }

    /// <summary>Ein angebotenes Kennwort. <see cref="IDisposable.Dispose"/> beendet das Angebot (auch bei Abbruch oder Fehler).</summary>
    public interface IPasswordOffer : IDisposable
    {
        /// <summary>Der Befehl für <c>--password-command</c>: gibt das Kennwort auf der Standardausgabe aus. Enthält das Kennwort nie.</summary>
        string Command { get; }
    }
}
