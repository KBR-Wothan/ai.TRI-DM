using System;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Die eine Stelle, über die die Oberfläche Befehle ausführt (Tasten, Befehlszeile, F-Tasten-Leiste, Befehlspalette, Titelleiste, später
    /// Rechtsklickmenü). Ist der Befehl gerade nicht verfügbar, meldet sie den Grund (<see cref="CommandRegistry.WhyNot"/>) über die
    /// Meldungszeile, statt still nichts zu tun – außer der Aufrufer verzichtet darauf (Ruling R4: einfache Tasten ohne Strg/Alt/Cmd, die keine
    /// F-Tasten sind, bleiben still); sonst führt sie ihn über <see cref="CommandRegistry.ExecuteAsync"/> aus. Läuft auf dem UI-Thread.
    /// </summary>
    public sealed class CommandRunner
    {
        readonly Func<CommandContext> _context;
        readonly Action<string> _notify;

        /// <param name="context">Frischer Kontext je Aufruf.</param>
        /// <param name="notify">Zeigt den (übersetzten) Grund, z. B. <see cref="IUiHost.Notify"/>.</param>
        public CommandRunner(CommandRegistry commands, Func<CommandContext> context, Action<string> notify)
        {
            Commands = commands;
            _context = context;
            _notify = notify;
        }

        public CommandRegistry Commands { get; }

        /// <summary>Ein frischer Kontext (für Prüfungen der Oberfläche, z. B. welche F-Tasten verfügbar sind).</summary>
        public CommandContext NewContext() => _context();

        /// <summary>
        /// Führt den Befehl aus; true = ausgeführt, false = nicht verfügbar. <paramref name="reportReason"/>: dann den Grund melden (Klicks,
        /// F-Tasten, Kombinationen); false = still (einfache Tasten wie Leertaste, Rücktaste, Enter).
        /// </summary>
        public Task<bool> RunAsync(string id, bool reportReason = true) => RunAsync(id, _context(), reportReason);

        /// <summary>Wie <see cref="RunAsync(string, bool)"/> mit einem schon erzeugten Kontext (der Tastendruck hat ihn für das Lostippen gebraucht).</summary>
        public async Task<bool> RunAsync(string id, CommandContext c, bool reportReason = true)
        {
            if (Commands.WhyNot(id, c) is { } why)
            {
                if (reportReason) _notify(why);
                return false;
            }
            return await Commands.ExecuteAsync(id, c);
        }
    }
}
