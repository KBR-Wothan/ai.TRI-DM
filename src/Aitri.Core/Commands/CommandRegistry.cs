using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Alle Befehle des Programms. Tasten (<see cref="KeyMap"/>), Befehlspalette und Oberfläche führen Befehle nur hierüber aus.
    /// Aufrufe kommen vom UI-Thread.
    /// </summary>
    public sealed class CommandRegistry
    {
        public const int MaxRecent = 10;

        sealed record Entry(CommandDef Def, Func<CommandContext, bool> CanExecute, Func<CommandContext, Task> Execute);

        readonly List<CommandDef> _all = new();
        readonly Dictionary<string, Entry> _byId = new(StringComparer.Ordinal);
        readonly List<string> _recent = new();

        /// <summary>Wirft <see cref="ArgumentException"/>, wenn die Id schon vergeben ist.</summary>
        public void Add(CommandDef def, Func<CommandContext, bool> canExecute, Func<CommandContext, Task> execute)
        {
            if (_byId.ContainsKey(def.Id)) throw new ArgumentException(L.F("Befehl {0} ist schon registriert.", def.Id), nameof(def));
            _byId[def.Id] = new Entry(def, canExecute, execute);
            _all.Add(def);
        }

        /// <summary>Alle Befehle in der Reihenfolge der Registrierung.</summary>
        public IReadOnlyList<CommandDef> All => _all;

        /// <summary>Ist der Befehl jetzt ausführbar? Unbekannte Ids und eine scheiternde Prüfung ergeben false.</summary>
        public bool CanExecute(string id, CommandContext c)
            => _byId.TryGetValue(id, out var e) && Check(e, c);

        static bool Check(Entry e, CommandContext c)
        {
            try { return e.CanExecute(c); }
            catch (Exception ex)
            {
                Trace.TraceError("Befehl " + e.Def.Id + ": Prüfung warf " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Führt den Befehl aus, wenn er verfügbar ist (sonst false). Ein Fehler beim Ausführen wird als Meldung über
        /// <see cref="IUiHost.Notify"/> gezeigt, nicht weitergeworfen; der Befehl gilt dann trotzdem als ausgeführt.
        /// </summary>
        public async Task<bool> ExecuteAsync(string id, CommandContext c)
        {
            if (!_byId.TryGetValue(id, out var e) || !Check(e, c)) return false;
            Remember(e.Def);
            try
            {
                await e.Execute(c);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Trace.TraceError("Befehl " + id + " warf " + ex.GetType().Name + ": " + ex.Message);
                c.Ui.Notify(ex.Message, error: true);
            }
            return true;
        }

        /// <summary>Zuletzt ausgeführte Befehle, der neueste zuerst, ohne Doppelte, höchstens <see cref="MaxRecent"/>. Nur Befehle der Palette.</summary>
        public IReadOnlyList<string> Recent => _recent;

        void Remember(CommandDef d)
        {
            if (!d.InPalette) return;    // erscheint ohnehin nicht in der Palette
            _recent.Remove(d.Id);
            _recent.Insert(0, d.Id);
            if (_recent.Count > MaxRecent) _recent.RemoveAt(_recent.Count - 1);
        }
    }
}
