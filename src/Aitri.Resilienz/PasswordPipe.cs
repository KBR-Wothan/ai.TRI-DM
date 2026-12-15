using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Resilienz
{
    /// <summary>Windows-Fassung von IPasswordHandOver: das Kennwort kommt aus einer PasswordPipe.</summary>
    public sealed class PipePasswordHandOver : IPasswordHandOver
    {
        public IPasswordOffer Offer(string password)
        {
            return new PasswordPipe(password);
        }
    }

    /// <summary>Benannte Pipe, aus der rclones --password-command das Kennwort liest: nur für den aktuellen Benutzer
    /// zugänglich (auch nicht von unten: Bezeichnung mit No-Read-Up), mit zufälligem Namen, bis zur ersten vollständigen
    /// Lesung, höchstens für die Dauer eines rclone-Aufrufs und für höchstens MaxServed Verbindungen.
    /// Das Kennwort steht weder in der Umgebung noch auf der Kommandozeile (dort steht nur der Pipe-Name). Übernommen aus
    /// dem ArchiveManager 1.9.0. Für eine spätere macOS-Portierung: das Gegenstück ist eine FIFO mit Modus 0600 und `cat`.</summary>
    public sealed class PasswordPipe : IPasswordOffer
    {
        /// <summary>Sicherheitsgrenze: so viele Instanzen (Verbindungen) gibt es höchstens, danach gibt es die Pipe nicht mehr.
        /// Gewöhnlich endet das Angebot früher, mit der ersten vollständigen Lesung: "cmd /c type" braucht zwei Verbindungen je
        /// Lesen (Prüfung ohne Lesen, dann Lesen), ein rclone-Aufruf liest einmal.</summary>
        internal const int MaxServed = 16;

        /// <summary>So viele Instanzen hören gleichzeitig zu (dazu kommen die gerade verbundenen).</summary>
        const int Listening = 4;

        /// <summary>Höchstzahl gleichzeitiger Instanzen (hörende und verbundene); muss für alle Instanzen gleich sein.</summary>
        const int MaxInstances = 16;

        readonly string name = "aitri-" + Guid.NewGuid().ToString("N");
        readonly byte[] data;
        readonly CancellationTokenSource stop = new CancellationTokenSource();
        readonly PipeSecurity sec = new PipeSecurity();
        readonly List<Task> listeners = new List<Task>();
        readonly List<NamedPipeServerStream> open = new List<NamedPipeServerStream>();   // noch nicht entsorgte Instanzen
        NamedPipeServerStream probe;   // eine hörende Instanz, nur für ReadSecurity
        int created;
        bool closed;   // Dispose
        bool done;     // einmal vollständig gelesen: keine neuen Instanzen mehr

        public PasswordPipe(string password)
        {
            if (password == null) throw new ArgumentNullException(nameof(password));
            data = Encoding.UTF8.GetBytes(password);
            try
            {
                // Besitzer und einzige Zugriffsregel: der aktuelle Benutzer (geschützt, nichts geerbt). Bezeichnung „mittlere
                // Integrität, kein Lesen, Schreiben, Ausführen von unten“: ein Prozess desselben Benutzers mit niedrigerer
                // Integritätsstufe (z. B. ein Browser-Prozess mit Low-Token) bekommt das Kennwort nicht.
                string sid;
                using (var me = WindowsIdentity.GetCurrent()) sid = me.User.Value;
                sec.SetSecurityDescriptorSddlForm("O:" + sid + "D:P(A;;FA;;;" + sid + ")");
                // die Bezeichnung setzt Listen über das Handle der ersten Instanz (WinIntegrityLabel): PipeSecurity kann sie nicht tragen
                // Mehrere Instanzen hören schon zu, bevor rclone startet: "cmd /c type" öffnet die Pipe zuerst zur Prüfung
                // (diese Verbindung bekommt nichts) und dann zum Lesen; ein Leser, der keine hörende Instanz findet, scheitert
                // mit „alle Pipeinstanzen ausgelastet“. Jede verbrauchte Instanz wird sofort ersetzt, bis einmal vollständig gelesen
                // wurde (Served) oder MaxServed erreicht ist.
                for (int i = 0; i < Listening; i++) Listen(i == 0);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>Der Name der Pipe (ohne \\.\pipe\).</summary>
        public string Name { get { return name; } }

        // first: nur die erste Instanz trägt FirstPipeInstance (der Name ist neu); Ersatzinstanzen dürfen es nicht.
        void Listen(bool first = false)
        {
            lock (listeners)
            {
                if (closed || done || created >= MaxServed) return;
                var opt = PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None);
                // Die Sicherheitsbeschreibung gehört der Pipe, nicht der Instanz: die erste Instanz setzt die Bezeichnung (dafür
                // WRITE_OWNER = TakeOwnership auf ihrem Handle), bevor der Name irgendwo steht; alle weiteren Instanzen haben sie
                // damit auch (PasswordPipe_LowIntegrityProcess_CannotRead prüft das an allen hörenden Instanzen). Weitere
                // Instanzen mit WRITE_OWNER anzulegen, verweigert Windows.
                var pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.Out, MaxInstances, PipeTransmissionMode.Byte, opt, 0, 0, sec,
                    HandleInheritability.None, first ? PipeAccessRights.TakeOwnership : 0);
                if (first)
                {
                    try { global::Aitri.Platform.Windows.WinIntegrityLabel.Apply(pipe.SafePipeHandle, global::Aitri.Platform.Windows.WinIntegrityLabel.MediumNoReadUp); }
                    catch { pipe.Dispose(); throw; }   // ohne Bezeichnung kein Angebot
                }
                created++;
                open.Add(pipe);
                if (first) probe = pipe;
                listeners.Add(Serve(pipe));   // läuft bis zum ersten await: die Instanz hört beim Zurückkehren zu
            }
        }

        async Task Serve(NamedPipeServerStream pipe)
        {
            try
            {
                using (pipe)
                {
                    await pipe.WaitForConnectionAsync(stop.Token);
                    lock (listeners)
                    {
                        if (probe == pipe) probe = null;
                        if (done) return;   // schon einmal vollständig gelesen: nichts mehr abgeben
                    }
                    try { Listen(); } catch (Exception) { }   // scheitert der Ersatz, bekommt dieser Leser das Kennwort trotzdem
                    await pipe.WriteAsync(data, 0, data.Length, stop.Token);
                    await pipe.FlushAsync(stop.Token);
                    // Wartet, bis der Leser alles gelesen hat; schließt er vorher (die Prüfung von "type"), wirft es.
                    pipe.WaitForPipeDrain();
                    Served(pipe);
                }
            }
            catch (Exception) { }   // abgebrochen, oder der Leser war nur die Prüfung von "type" und ist schon weg
            finally
            {
                lock (listeners)
                {
                    if (probe == pipe) probe = null;
                    open.Remove(pipe);
                }
            }
        }

        /// <summary>Ein Leser hat das Kennwort vollständig gelesen: das Angebot endet sofort. Keine Ersatzinstanzen mehr, die
        /// übrigen Instanzen werden gleich hier geschlossen (nicht erst, wenn der Abbruch bei ihnen ankommt): wer sich danach
        /// verbindet, findet keine Pipe mehr. rclone 1.76.0 liest das Kennwort je Aufruf einmal.</summary>
        void Served(NamedPipeServerStream current)
        {
            lock (listeners)
            {
                done = true;
                foreach (var p in open.ToArray())
                    if (p != current) { try { p.Dispose(); } catch (Exception) { } }
                probe = null;
            }
            try { stop.Cancel(); } catch (ObjectDisposedException) { }
        }

        /// <summary>Für Tests: die Sicherheitsbeschreibung, mit der jede Instanz angelegt wird (SDDL).</summary>
        internal string DescriptorSddl
        {
            get { return sec.GetSecurityDescriptorSddlForm(AccessControlSections.All); }
        }

        /// <summary>Für Tests: die Bezeichnung der wirklich angelegten Pipe (aus dem Kernobjekt gelesen), null ohne hörende Instanz.</summary>
        internal string ReadLabel()
        {
            lock (listeners)
            {
                if (probe == null) return null;
                return global::Aitri.Platform.Windows.WinIntegrityLabel.Read(probe.SafePipeHandle);
            }
        }

        /// <summary>Für Tests: die Zugriffsregeln der wirklich angelegten Pipe (aus dem Kernobjekt gelesen). Null, wenn keine
        /// Instanz mehr zuhört.</summary>
        internal PipeSecurity ReadSecurity()
        {
            lock (listeners)
            {
                if (probe == null) return null;
                return probe.GetAccessControl();
            }
        }

        /// <summary>Der Befehl für --password-command: cmd gibt den Inhalt der Pipe auf der Standardausgabe aus.</summary>
        public string Command
        {
            get
            {
                string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
                if (cmd.IndexOf(' ') >= 0) cmd = "\"" + cmd + "\"";
                return cmd + " /d /c type \\\\.\\pipe\\" + name;
            }
        }

        /// <summary>Beendet das Angebot: keine Instanz hört mehr zu; wartet höchstens 2 s auf laufende Verbindungen.</summary>
        public void Dispose()
        {
            Task[] all;
            lock (listeners)
            {
                if (closed) return;
                closed = true;
                all = listeners.ToArray();
            }
            stop.Cancel();
            try { Task.WaitAll(all, 2000); } catch (Exception) { }
            Array.Clear(data, 0, data.Length);
            stop.Dispose();
        }
    }
}
